using confuscsharpnator.Core.Abstractions;
using confuscsharpnator.Core.Models;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Moq;

namespace confuscsharpnator.Core.Tests
{
    /// <summary>
    /// Unit tests for <see cref="ObfuscationService"/> covering standard and post-save happy paths,
    /// deterministic step ordering, multi-targeting deduplication, guard clauses, and resource cleanup.
    /// </summary>
    public class ObfuscationServiceTests : IDisposable
    {
        private readonly Mock<IFileWriter> _fileWriterMock;
        private readonly Mock<IAdditionalFileSelector> _additionalFileSelectorMock;
        private readonly Mock<IObfuscatorStep> _dummyStepMock;
        private readonly List<IObfuscatorStep> _injectedSteps;
        private readonly List<string> _tempDirectories = [];
        private readonly List<AdhocWorkspace> _workspaces = [];

        static ObfuscationServiceTests()
        {
            if (!MSBuildLocator.IsRegistered)
            {
                MSBuildLocator.RegisterDefaults();
            }
        }

        public ObfuscationServiceTests()
        {
            _fileWriterMock = new Mock<IFileWriter>();
            _fileWriterMock
                .Setup(fw => fw.WriteAllFilesAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, string>>()))
                .Returns(Task.CompletedTask);
            _fileWriterMock
                .Setup(fw => fw.CopyFilesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>>()))
                .Returns(Task.CompletedTask);

            _additionalFileSelectorMock = new Mock<IAdditionalFileSelector>();
            _additionalFileSelectorMock
                .Setup(s => s.SelectAdditionalFiles(It.IsAny<string>()))
                .Returns([]);

            _dummyStepMock = CreateStepMock("Rename", executionOrder: 40);
            _injectedSteps = [_dummyStepMock.Object];
        }

        private sealed class InMemoryObfuscationService(
            IFileWriter fileWriter,
            IAdditionalFileSelector additionalFileSelector,
            IEnumerable<IObfuscatorStep> csharpSteps,
            Solution preloadedSolution,
            IEnumerable<IPostSaveObfuscatorStep>? postSaveSteps = null)
            : ObfuscationService(fileWriter, additionalFileSelector, csharpSteps, postSaveSteps)
        {
            protected override Task<Solution> LoadSolutionAsync(string solutionFilePath) =>
                Task.FromResult(preloadedSolution);
        }

        #region Happy Path

        [Fact]
        [Trait("Category", "HappyPath")]
        public async Task HappyPath_StandardPipeline_ObfuscatesSavesRoslynAndCopiesAdditionalFilesWithRoslynPriority()
        {
            // Arrange
            var fixture = await CreateSampleSolutionAsync(TestContext.Current.CancellationToken);
            string outputDir = Path.Combine(fixture.SolutionDir, "Output");

            var mutatingStep = new Mock<IObfuscatorStep>();
            mutatingStep.Setup(s => s.Name).Returns("Rename");
            mutatingStep.Setup(s => s.ExecutionOrder).Returns(40);
            mutatingStep
                .Setup(s => s.Process(It.IsAny<Solution>(), It.IsAny<IObfuscationContext>()))
                .Returns((Solution sol, IObfuscationContext _) =>
                {
                    var doc = sol.Projects.Single().Documents.Single();
                    return sol.WithDocumentText(doc.Id, SourceText.From("public class _a { public static void Main() { } }"));
                });

            // Simulate a broad **/* confuscsharpnator.copy rule that also matches Program.cs and App.csproj.
            // Roslyn's obfuscated output must take strict priority and exclude overlapping paths from binary copy.
            _additionalFileSelectorMock
                .Setup(s => s.SelectAdditionalFiles(fixture.SolutionDir))
                .Returns([
                    "App/Program.cs",
                    "App/App.csproj",
                    "appsettings.json",
                    "Assets/logo.png",
                    "appsettings.json"
                ]);

            Dictionary<string, string>? savedTextFiles = null;
            List<string>? copiedAdditionalFiles = null;

            _fileWriterMock
                .Setup(fw => fw.WriteAllFilesAsync(outputDir, It.IsAny<Dictionary<string, string>>()))
                .Callback<string, Dictionary<string, string>>((_, files) => savedTextFiles = files)
                .Returns(Task.CompletedTask);

            _fileWriterMock
                .Setup(fw => fw.CopyFilesAsync(fixture.SolutionDir, outputDir, It.IsAny<IEnumerable<string>>()))
                .Callback<string, string, IEnumerable<string>>((_, _, paths) => copiedAdditionalFiles = [.. paths])
                .Returns(Task.CompletedTask);

            using var service = new InMemoryObfuscationService(
                _fileWriterMock.Object,
                _additionalFileSelectorMock.Object,
                [mutatingStep.Object],
                fixture.Solution);

            // Act
            await service.InitializeAsync(fixture.SolutionPath);
            service.Obfuscate(["Rename"]);
            await service.SaveAsync(outputDir);

            // Assert - Track 1 (Roslyn + structural files)
            mutatingStep.Verify(s => s.Process(It.IsAny<Solution>(), It.IsAny<IObfuscationContext>()), Times.Once);
            Assert.NotNull(savedTextFiles);
            Assert.True(savedTextFiles.ContainsKey("Sample.sln"));
            Assert.True(savedTextFiles.ContainsKey(Path.Combine("App", "App.csproj")));
            Assert.Equal("public class _a { public static void Main() { } }", savedTextFiles[Path.Combine("App", "Program.cs")]);

            // Assert - Track 2 (binary copy excludes Roslyn-managed files and deduplicates)
            Assert.NotNull(copiedAdditionalFiles);
            Assert.Equal(2, copiedAdditionalFiles.Count);
            Assert.Contains("appsettings.json", copiedAdditionalFiles);
            Assert.Contains(Path.Combine("Assets", "logo.png"), copiedAdditionalFiles);
            Assert.DoesNotContain(Path.Combine("App", "Program.cs"), copiedAdditionalFiles);
            Assert.DoesNotContain(Path.Combine("App", "App.csproj"), copiedAdditionalFiles);
        }

        [Fact]
        [Trait("Category", "HappyPath")]
        public async Task HappyPath_PostSavePipeline_StagesInTemporaryDirectoryExecutesPostSaveAndCleansUpTemp()
        {
            // Arrange
            var fixture = await CreateSampleSolutionAsync(TestContext.Current.CancellationToken);
            string outputDir = Path.Combine(fixture.SolutionDir, "PublishedOutput");
            string? capturedStagedDir = null;
            string? capturedOutputDir = null;
            bool tempDirExistedDuringPostSave = false;

            var postSaveStep = new Mock<IPostSaveObfuscatorStep>();
            postSaveStep.Setup(s => s.Name).Returns("Packing_and_Compression");
            postSaveStep.Setup(s => s.ExecutionOrder).Returns(1000);
            postSaveStep
                .Setup(s => s.ProcessAsync(
                    It.IsAny<Solution>(),
                    fixture.SolutionDir,
                    It.IsAny<string>(),
                    outputDir,
                    It.IsAny<IObfuscationContext>(),
                    It.IsAny<CancellationToken>()))
                .Callback<Solution, string, string, string, IObfuscationContext, CancellationToken>((_, _, workingDir, targetDir, _, _) =>
                {
                    capturedStagedDir = workingDir;
                    capturedOutputDir = targetDir;
                    tempDirExistedDuringPostSave = Directory.Exists(workingDir);
                })
                .Returns(Task.CompletedTask);

            string? writtenDestinationDir = null;
            _fileWriterMock
                .Setup(fw => fw.WriteAllFilesAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, string>>()))
                .Callback<string, Dictionary<string, string>>((destDir, _) => writtenDestinationDir = destDir)
                .Returns(Task.CompletedTask);

            using var service = new InMemoryObfuscationService(
                _fileWriterMock.Object,
                _additionalFileSelectorMock.Object,
                _injectedSteps,
                fixture.Solution,
                [postSaveStep.Object]);

            // Act
            await service.InitializeAsync(fixture.SolutionPath);
            service.Obfuscate(["Rename", "Packing_and_Compression"]);
            await service.SaveAsync(outputDir);

            // Assert
            Assert.NotNull(capturedStagedDir);
            Assert.NotEqual(outputDir, capturedStagedDir);
            Assert.Equal(capturedStagedDir, writtenDestinationDir);
            Assert.Equal(outputDir, capturedOutputDir);
            Assert.True(tempDirExistedDuringPostSave);
            Assert.False(Directory.Exists(capturedStagedDir));
            postSaveStep.Verify(
                s => s.ProcessAsync(
                    It.IsAny<Solution>(),
                    fixture.SolutionDir,
                    capturedStagedDir,
                    outputDir,
                    It.IsAny<IObfuscationContext>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        [Trait("Category", "HappyPath")]
        public async Task HappyPath_MultiTargetingSolution_DeduplicatesCsprojAndDocumentsWithoutError()
        {
            // Arrange - Two Roslyn Project instances pointing to the exact same .csproj and Program.cs
            string solutionDir = CreateTempDir();
            string projectDir = Path.Combine(solutionDir, "App");
            Directory.CreateDirectory(projectDir);

            string slnPath = Path.Combine(solutionDir, "Multi.sln");
            string csprojPath = Path.Combine(projectDir, "App.csproj");
            string programPath = Path.Combine(projectDir, "Program.cs");

            await File.WriteAllTextAsync(slnPath, "Microsoft Visual Studio Solution File, Format Version 12.00", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(csprojPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net8.0;net10.0</TargetFrameworks></PropertyGroup></Project>", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(programPath, "public class Program { }", TestContext.Current.CancellationToken);

            var workspace = CreateWorkspace();
            var projectNet8Id = ProjectId.CreateNewId();
            var projectNet10Id = ProjectId.CreateNewId();
            var solution = workspace.AddSolution(
                SolutionInfo.Create(
                    SolutionId.CreateNewId(),
                    VersionStamp.Create(),
                    filePath: slnPath,
                    projects:
                    [
                        ProjectInfo.Create(
                            projectNet8Id,
                            VersionStamp.Create(),
                            "App (net8.0)",
                            "App",
                            LanguageNames.CSharp,
                            filePath: csprojPath,
                            documents:
                            [
                                DocumentInfo.Create(
                                    DocumentId.CreateNewId(projectNet8Id),
                                    "Program.cs",
                                    loader: TextLoader.From(TextAndVersion.Create(SourceText.From("public class Program { /* net8 */ }"), VersionStamp.Create(), programPath)),
                                    filePath: programPath)
                            ]),
                        ProjectInfo.Create(
                            projectNet10Id,
                            VersionStamp.Create(),
                            "App (net10.0)",
                            "App",
                            LanguageNames.CSharp,
                            filePath: csprojPath,
                            documents:
                            [
                                DocumentInfo.Create(
                                    DocumentId.CreateNewId(projectNet10Id),
                                    "Program.cs",
                                    loader: TextLoader.From(TextAndVersion.Create(SourceText.From("public class Program { /* net10 */ }"), VersionStamp.Create(), programPath)),
                                    filePath: programPath)
                            ])
                    ]));

            Dictionary<string, string>? savedFiles = null;
            _fileWriterMock
                .Setup(fw => fw.WriteAllFilesAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, string>>()))
                .Callback<string, Dictionary<string, string>>((_, files) => savedFiles = files)
                .Returns(Task.CompletedTask);

            using var service = new InMemoryObfuscationService(
                _fileWriterMock.Object,
                _additionalFileSelectorMock.Object,
                _injectedSteps,
                solution);

            // Act
            await service.InitializeAsync(slnPath);
            service.Obfuscate(["Rename"]);
            await service.SaveAsync(Path.Combine(solutionDir, "Output"));

            // Assert
            Assert.NotNull(savedFiles);
            Assert.Equal(3, savedFiles.Count);
            Assert.True(savedFiles.ContainsKey("Multi.sln"));
            Assert.True(savedFiles.ContainsKey(Path.Combine("App", "App.csproj")));
            Assert.True(savedFiles.ContainsKey(Path.Combine("App", "Program.cs")));
        }

        #endregion

        #region Step Selection & Execution Ordering

        [Fact]
        public async Task Obfuscate_ExecutesOnlySelectedSteps_CaseInsensitive()
        {
            // Arrange
            var fixture = await CreateSampleSolutionAsync(TestContext.Current.CancellationToken);
            var selectedStep = CreateStepMock("StringEncryption", executionOrder: 10);
            var unselectedStep = CreateStepMock("AntiDebug", executionOrder: 0);

            using var service = new InMemoryObfuscationService(
                _fileWriterMock.Object,
                _additionalFileSelectorMock.Object,
                [selectedStep.Object, unselectedStep.Object],
                fixture.Solution);
            await service.InitializeAsync(fixture.SolutionPath);

            // Act
            service.Obfuscate(["stringencryption"]);

            // Assert
            selectedStep.Verify(s => s.Process(It.IsAny<Solution>(), It.IsAny<IObfuscationContext>()), Times.Once);
            unselectedStep.Verify(s => s.Process(It.IsAny<Solution>(), It.IsAny<IObfuscationContext>()), Times.Never);
        }

        [Fact]
        public async Task Obfuscate_RespectsExecutionOrderAndNameTieBreaker()
        {
            // Arrange
            var fixture = await CreateSampleSolutionAsync(TestContext.Current.CancellationToken);
            var executionLog = new List<string>();

            var stepLast = CreateStepMock("ControlFlow", executionOrder: 30, onProcess: () => executionLog.Add("ControlFlow"));
            var stepTieB = CreateStepMock("MathObfuscation", executionOrder: 20, onProcess: () => executionLog.Add("MathObfuscation"));
            var stepTieA = CreateStepMock("callsHiding", executionOrder: 20, onProcess: () => executionLog.Add("callsHiding"));
            var stepFirst = CreateStepMock("AntiDebug", executionOrder: 0, onProcess: () => executionLog.Add("AntiDebug"));

            // Intentionally inject steps in shuffled order.
            var steps = new[] { stepLast.Object, stepTieB.Object, stepTieA.Object, stepFirst.Object };
            using var service = new InMemoryObfuscationService(
                _fileWriterMock.Object,
                _additionalFileSelectorMock.Object,
                steps,
                fixture.Solution);

            await service.InitializeAsync(fixture.SolutionPath);

            // Act
            service.Obfuscate(["ControlFlow", "MathObfuscation", "callsHiding", "AntiDebug"]);

            // Assert
            Assert.Equal(["AntiDebug", "callsHiding", "MathObfuscation", "ControlFlow"], executionLog);
        }

        [Fact]
        public async Task SaveAsync_MultiplePostSaveSteps_ExecutesOnlySelectedInExecutionOrderAndNameOrder()
        {
            // Arrange
            var fixture = await CreateSampleSolutionAsync(TestContext.Current.CancellationToken);
            var executionLog = new List<string>();

            var postStepLast = CreatePostSaveStepMock("Zip", executionOrder: 2000, () => executionLog.Add("Zip"));
            var postStepTieB = CreatePostSaveStepMock("PackB", executionOrder: 1000, () => executionLog.Add("PackB"));
            var postStepTieA = CreatePostSaveStepMock("packA", executionOrder: 1000, () => executionLog.Add("packA"));
            var postStepUnselected = CreatePostSaveStepMock("Skipped", executionOrder: 1, () => executionLog.Add("Skipped"));

            using var service = new InMemoryObfuscationService(
                _fileWriterMock.Object,
                _additionalFileSelectorMock.Object,
                [],
                fixture.Solution,
                [postStepLast.Object, postStepTieB.Object, postStepTieA.Object, postStepUnselected.Object]);

            await service.InitializeAsync(fixture.SolutionPath);
            service.Obfuscate(["Zip", "PackB", "packA"]);

            // Act
            await service.SaveAsync(Path.Combine(fixture.SolutionDir, "Output"));

            // Assert
            Assert.Equal(["packA", "PackB", "Zip"], executionLog);
        }

        #endregion

        #region Edge Cases, Guard Clauses & Error Handling

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public async Task InitializeAsync_WithNullOrEmptyPath_ThrowsArgumentException(string? invalidPath)
        {
            // Arrange
            using var service = new ObfuscationService(_fileWriterMock.Object, _additionalFileSelectorMock.Object, _injectedSteps);

            // Act & Assert
            var exception = await Assert.ThrowsAsync<ArgumentException>(() => service.InitializeAsync(invalidPath!));
            Assert.Contains("Nieprawidłowa ścieżka pliku rozwiązania", exception.Message);
        }

        [Fact]
        public async Task InitializeAsync_WhenFileDoesNotExist_ThrowsArgumentException()
        {
            // Arrange
            using var service = new ObfuscationService(_fileWriterMock.Object, _additionalFileSelectorMock.Object, _injectedSteps);
            string nonExistentPath = Path.Combine(Path.GetTempPath(), "confuscsharpnator_tests", "service", Guid.NewGuid().ToString("N"), "missing.sln");

            // Act & Assert
            await Assert.ThrowsAsync<ArgumentException>(() => service.InitializeAsync(nonExistentPath));
        }

        [Fact]
        public async Task InitializeAsync_WhenSolutionHasNoProjects_ThrowsInvalidOperationException()
        {
            // Arrange
            string tempDir = CreateTempDir();
            string emptySlnPath = Path.Combine(tempDir, "Empty.sln");
            await File.WriteAllTextAsync(
                emptySlnPath,
                "Microsoft Visual Studio Solution File, Format Version 12.00",
                TestContext.Current.CancellationToken);

            using var service = new ObfuscationService(_fileWriterMock.Object, _additionalFileSelectorMock.Object, _injectedSteps);

            // Act & Assert
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.InitializeAsync(emptySlnPath));
            Assert.Contains("Nie załadowano żadnego projektu z pliku rozwiązania", exception.Message);
        }

        [Fact]
        public void Obfuscate_WhenNotInitialized_ThrowsInvalidOperationException()
        {
            // Arrange
            using var service = new ObfuscationService(_fileWriterMock.Object, _additionalFileSelectorMock.Object, _injectedSteps);

            // Act & Assert
            var exception = Assert.Throws<InvalidOperationException>(() => service.Obfuscate(["Rename"]));
            Assert.Contains("Usługa nie została zainicjalizowana", exception.Message);
        }

        [Fact]
        public async Task SaveAsync_WhenNotInitialized_ThrowsInvalidOperationException()
        {
            // Arrange
            using var service = new ObfuscationService(_fileWriterMock.Object, _additionalFileSelectorMock.Object, _injectedSteps);
            string targetPath = Path.Combine(Path.GetTempPath(), "confuscsharpnator_tests", "service", "output");

            // Act & Assert
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(targetPath));
            Assert.Contains("Brak rozwiązania do zapisania", exception.Message);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public async Task SaveAsync_WithNullOrEmptyTargetDirectory_ThrowsArgumentException(string? invalidTargetDir)
        {
            // Arrange
            var fixture = await CreateSampleSolutionAsync(TestContext.Current.CancellationToken);
            using var service = new InMemoryObfuscationService(
                _fileWriterMock.Object,
                _additionalFileSelectorMock.Object,
                _injectedSteps,
                fixture.Solution);
            await service.InitializeAsync(fixture.SolutionPath);

            // Act & Assert
            var exception = await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(invalidTargetDir!));
            Assert.Contains("Ścieżka katalogu docelowego nie może być pusta", exception.Message);
        }

        [Fact]
        public async Task SaveAsync_WhenPostSaveStepThrows_PropagatesExceptionAndCleansUpTemporaryDirectory()
        {
            // Arrange
            var fixture = await CreateSampleSolutionAsync(TestContext.Current.CancellationToken);
            string? capturedTempDir = null;

            var failingPostSaveStep = new Mock<IPostSaveObfuscatorStep>();
            failingPostSaveStep.Setup(s => s.Name).Returns("Packing_and_Compression");
            failingPostSaveStep.Setup(s => s.ExecutionOrder).Returns(1000);
            failingPostSaveStep
                .Setup(s => s.ProcessAsync(
                    It.IsAny<Solution>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<IObfuscationContext>(),
                    It.IsAny<CancellationToken>()))
                .Callback<Solution, string, string, string, IObfuscationContext, CancellationToken>((_, _, workingDir, _, _, _) =>
                    capturedTempDir = workingDir)
                .ThrowsAsync(new InvalidOperationException("dotnet publish failed"));

            using var service = new InMemoryObfuscationService(
                _fileWriterMock.Object,
                _additionalFileSelectorMock.Object,
                [],
                fixture.Solution,
                [failingPostSaveStep.Object]);

            await service.InitializeAsync(fixture.SolutionPath);
            service.Obfuscate(["Packing_and_Compression"]);

            // Act & Assert
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.SaveAsync(Path.Combine(fixture.SolutionDir, "Output")));

            Assert.Contains("dotnet publish failed", ex.Message);
            Assert.NotNull(capturedTempDir);
            Assert.False(Directory.Exists(capturedTempDir));
        }

        [Fact]
        public void Dispose_WhenCalledMultipleTimes_DoesNotThrowException()
        {
            // Arrange
            var service = new ObfuscationService(_fileWriterMock.Object, _additionalFileSelectorMock.Object, _injectedSteps);

            // Act
            service.Dispose();
            var exception = Record.Exception(() => service.Dispose());

            // Assert
            Assert.Null(exception);
        }

        #endregion

        #region Helper Methods

        private sealed record SampleSolutionFixture(string SolutionDir, string SolutionPath, Solution Solution);

        private static Mock<IObfuscatorStep> CreateStepMock(string name, uint executionOrder, Action? onProcess = null)
        {
            var mock = new Mock<IObfuscatorStep>();
            mock.Setup(s => s.Name).Returns(name);
            mock.Setup(s => s.ExecutionOrder).Returns(executionOrder);
            mock.Setup(s => s.Process(It.IsAny<Solution>(), It.IsAny<IObfuscationContext>()))
                .Returns((Solution sol, IObfuscationContext _) =>
                {
                    onProcess?.Invoke();
                    return sol;
                });

            return mock;
        }

        private static Mock<IPostSaveObfuscatorStep> CreatePostSaveStepMock(string name, uint executionOrder, Action onProcess)
        {
            var mock = new Mock<IPostSaveObfuscatorStep>();
            mock.Setup(s => s.Name).Returns(name);
            mock.Setup(s => s.ExecutionOrder).Returns(executionOrder);
            mock.Setup(s => s.ProcessAsync(
                    It.IsAny<Solution>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<IObfuscationContext>(),
                    It.IsAny<CancellationToken>()))
                .Callback(onProcess)
                .Returns(Task.CompletedTask);

            return mock;
        }

        private async Task<SampleSolutionFixture> CreateSampleSolutionAsync(CancellationToken cancellationToken)
        {
            string solutionDir = CreateTempDir();
            string projectDir = Path.Combine(solutionDir, "App");
            Directory.CreateDirectory(projectDir);

            string slnPath = Path.Combine(solutionDir, "Sample.sln");
            string csprojPath = Path.Combine(projectDir, "App.csproj");
            string programPath = Path.Combine(projectDir, "Program.cs");

            await File.WriteAllTextAsync(slnPath, "Microsoft Visual Studio Solution File, Format Version 12.00", cancellationToken);
            await File.WriteAllTextAsync(csprojPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>", cancellationToken);
            await File.WriteAllTextAsync(programPath, "public class Program { public static void Main() { } }", cancellationToken);

            var workspace = CreateWorkspace();
            var projectId = ProjectId.CreateNewId();
            var solution = workspace.AddSolution(
                SolutionInfo.Create(
                    SolutionId.CreateNewId(),
                    VersionStamp.Create(),
                    filePath: slnPath,
                    projects:
                    [
                        ProjectInfo.Create(
                            projectId,
                            VersionStamp.Create(),
                            "App",
                            "App",
                            LanguageNames.CSharp,
                            filePath: csprojPath,
                            documents:
                            [
                                DocumentInfo.Create(
                                    DocumentId.CreateNewId(projectId),
                                    "Program.cs",
                                    loader: TextLoader.From(TextAndVersion.Create(SourceText.From("public class Program { public static void Main() { } }"), VersionStamp.Create(), programPath)),
                                    filePath: programPath)
                            ])
                    ]));

            return new SampleSolutionFixture(solutionDir, slnPath, solution);
        }

        private AdhocWorkspace CreateWorkspace()
        {
            var workspace = new AdhocWorkspace();
            _workspaces.Add(workspace);
            return workspace;
        }

        private string CreateTempDir()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "confuscsharpnator_tests", "service", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            _tempDirectories.Add(tempDir);
            return tempDir;
        }

        public void Dispose()
        {
            foreach (var workspace in _workspaces)
            {
                workspace.Dispose();
            }

            foreach (var dir in _tempDirectories)
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }

            GC.SuppressFinalize(this);
        }

        #endregion
    }
}
