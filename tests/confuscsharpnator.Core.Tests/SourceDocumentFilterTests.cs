using confuscsharpnator.Core.Abstractions;
using confuscsharpnator.Core.Extensions;
using confuscsharpnator.Core.Infrastructure;
using confuscsharpnator.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Moq;

namespace confuscsharpnator.Core.Tests
{
    /// <summary>
    /// Unit tests for <see cref="SourceDocumentFilter"/>, <see cref="SolutionDocumentExtensions"/>,
    /// NuGet exclusion in <see cref="ObfuscationService"/>, and directory blocking in <see cref="AdditionalFileSelector"/>.
    /// </summary>
    public class SourceDocumentFilterTests : IDisposable
    {
        private readonly List<string> _tempDirectories = [];

        private sealed class InMemoryObfuscationService(
            IFileWriter fileWriter,
            IAdditionalFileSelector additionalFileSelector,
            IEnumerable<IObfuscatorStep> csharpSteps,
            Solution preloadedSolution,
            SourceDocumentFilter documentFilter)
            : ObfuscationService(fileWriter, additionalFileSelector, csharpSteps, postSaveSteps: null, documentFilter: documentFilter)
        {
            protected override Task<Solution> LoadSolutionAsync(string solutionFilePath) =>
                Task.FromResult(preloadedSolution);
        }

        #region Happy Path

        [Fact]
        [Trait("Category", "HappyPath")]
        public void HappyPath_ShouldProcessDocument_ReturnsTrueForRegularUserSourceFiles()
        {
            string root = CreateTempDir();
            string projectDir = Path.Combine(root, "App");
            string programPath = Path.Combine(projectDir, "Program.cs");
            string nestedServicePath = Path.Combine(projectDir, "Services", "AuthService.cs");

            using var workspace = new AdhocWorkspace();
            var projectId = ProjectId.CreateNewId();
            var solution = workspace.CurrentSolution
                .AddProject(ProjectInfo.Create(
                    projectId,
                    VersionStamp.Create(),
                    "App",
                    "App",
                    LanguageNames.CSharp,
                    filePath: Path.Combine(projectDir, "App.csproj")))
                .AddDocument(DocumentId.CreateNewId(projectId), "Program.cs", SourceText.From("class Program {}"), filePath: programPath)
                .AddDocument(DocumentId.CreateNewId(projectId), "AuthService.cs", SourceText.From("class AuthService {}"), filePath: nestedServicePath);

            var filter = new SourceDocumentFilter(new PathValidator());
            var context = new ObfuscationContext(doc => filter.ShouldProcessDocument(doc));

            var eligibleDocs = solution.GetProject(projectId)!.GetObfuscatableDocuments(context).ToList();

            Assert.Equal(2, eligibleDocs.Count);
            Assert.Contains(eligibleDocs, d => d.FilePath == programPath);
            Assert.Contains(eligibleDocs, d => d.FilePath == nestedServicePath);
        }

        [Fact]
        [Trait("Category", "HappyPath")]
        public async Task HappyPath_SolutionWithNuGetContentFiles_ObfuscatesUserCodeAndSkipsNuGetDuringObfuscationAndSave()
        {
            string workspaceRoot = CreateTempDir();
            string solutionDir = Path.Combine(workspaceRoot, "Solution");
            string projectDir = Path.Combine(solutionDir, "App");
            string nugetPackageDir = Path.Combine(workspaceRoot, "fake-home", ".nuget", "packages", "xunit.v3.core.mtp-v2", "4.0.3", "_content");
            Directory.CreateDirectory(projectDir);
            Directory.CreateDirectory(nugetPackageDir);

            string nugetSourcePath = Path.Combine(nugetPackageDir, "DefaultRunnerReporters.cs");
            const string originalNuGetSource = "public class DefaultRunnerReporters { }";
            await File.WriteAllTextAsync(nugetSourcePath, originalNuGetSource, TestContext.Current.CancellationToken);

            string userSourcePath = Path.Combine(projectDir, "Program.cs");
            await File.WriteAllTextAsync(userSourcePath, "public class Program { public static void Main() { } }", TestContext.Current.CancellationToken);

            string csprojPath = Path.Combine(projectDir, "App.csproj");
            await File.WriteAllTextAsync(csprojPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />", TestContext.Current.CancellationToken);

            string slnPath = Path.Combine(solutionDir, "App.sln");
            await File.WriteAllTextAsync(slnPath, "Microsoft Visual Studio Solution File, Format Version 12.00", TestContext.Current.CancellationToken);

            using var workspace = new AdhocWorkspace();
            var projectId = ProjectId.CreateNewId();
            var preloadedSolution = workspace.AddSolution(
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
                                    loader: TextLoader.From(TextAndVersion.Create(SourceText.From("public class Program { public static void Main() { } }"), VersionStamp.Create(), userSourcePath)),
                                    filePath: userSourcePath),
                                DocumentInfo.Create(
                                    DocumentId.CreateNewId(projectId),
                                    "DefaultRunnerReporters.cs",
                                    loader: TextLoader.From(TextAndVersion.Create(SourceText.From(originalNuGetSource), VersionStamp.Create(), nugetSourcePath)),
                                    filePath: nugetSourcePath)
                            ])
                    ]));

            bool? userDocEligible = null;
            bool? nugetDocEligible = null;
            string? nugetTextSeenBySecondPass = null;

            // Step 1 intentionally attempts to mutate EVERY document (including NuGet) to verify defense-in-depth protection.
            var aggressiveStep = new Mock<IObfuscatorStep>();
            aggressiveStep.Setup(s => s.Name).Returns("AggressiveStep");
            aggressiveStep.Setup(s => s.ExecutionOrder).Returns(10);
            aggressiveStep
                .Setup(s => s.Process(It.IsAny<Solution>(), It.IsAny<IObfuscationContext>()))
                .Returns((Solution sol, IObfuscationContext ctx) =>
                {
                    var updated = sol;
                    foreach (var doc in sol.Projects.SelectMany(p => p.Documents))
                    {
                        if (string.Equals(doc.FilePath, userSourcePath, StringComparison.OrdinalIgnoreCase))
                        {
                            userDocEligible = ctx.ShouldObfuscateDocument(doc);
                            updated = updated.WithDocumentText(doc.Id, SourceText.From("public class Program { /* obfuscated */ }"));
                        }
                        else if (string.Equals(doc.FilePath, nugetSourcePath, StringComparison.OrdinalIgnoreCase))
                        {
                            nugetDocEligible = ctx.ShouldObfuscateDocument(doc);
                            updated = updated.WithDocumentText(doc.Id, SourceText.From("// MUTATED NUGET FILE"));
                        }
                    }

                    return updated;
                });

            // Step 2 inspects what text the NuGet document has after Step 1.
            var verifierStep = new Mock<IObfuscatorStep>();
            verifierStep.Setup(s => s.Name).Returns("VerifierStep");
            verifierStep.Setup(s => s.ExecutionOrder).Returns(20);
            verifierStep
                .Setup(s => s.Process(It.IsAny<Solution>(), It.IsAny<IObfuscationContext>()))
                .Returns((Solution sol, IObfuscationContext _) =>
                {
                    var nugetDoc = sol.Projects
                        .SelectMany(p => p.Documents)
                        .Single(d => string.Equals(d.FilePath, nugetSourcePath, StringComparison.OrdinalIgnoreCase));
                    nugetTextSeenBySecondPass = nugetDoc.GetTextAsync().GetAwaiter().GetResult().ToString();
                    return sol;
                });

            Dictionary<string, string>? savedFiles = null;
            var fileWriterMock = new Mock<IFileWriter>();
            fileWriterMock
                .Setup(fw => fw.WriteAllFilesAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, string>>()))
                .Callback<string, Dictionary<string, string>>((_, files) => savedFiles = files)
                .Returns(Task.CompletedTask);

            var additionalSelectorMock = new Mock<IAdditionalFileSelector>();
            additionalSelectorMock
                .Setup(s => s.SelectAdditionalFiles(It.IsAny<string>()))
                .Returns([]);

            using var service = new InMemoryObfuscationService(
                fileWriterMock.Object,
                additionalSelectorMock.Object,
                [aggressiveStep.Object, verifierStep.Object],
                preloadedSolution,
                new SourceDocumentFilter(new PathValidator()));

            await service.InitializeAsync(slnPath);
            service.Obfuscate(["AggressiveStep", "VerifierStep"]);
            await service.SaveAsync(Path.Combine(workspaceRoot, "Output"));

            Assert.True(userDocEligible);
            Assert.False(nugetDocEligible);
            Assert.Equal(originalNuGetSource, nugetTextSeenBySecondPass);

            Assert.NotNull(savedFiles);
            Assert.True(savedFiles.ContainsKey("App.sln"));
            Assert.True(savedFiles.ContainsKey(Path.Combine("App", "App.csproj")));
            Assert.True(savedFiles.ContainsKey(Path.Combine("App", "Program.cs")));
            Assert.Contains("/* obfuscated */", savedFiles[Path.Combine("App", "Program.cs")]);
            Assert.DoesNotContain(savedFiles.Keys, k => k.Contains("DefaultRunnerReporters", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        [Trait("Category", "HappyPath")]
        public void HappyPath_GetObfuscatableDocuments_ExcludesNuGetArtifactsAndInMemoryDocuments()
        {
            string root = CreateTempDir();
            string projectDir = Path.Combine(root, "App");
            string nugetRoot = Path.Combine(root, "custom-cache");

            string userFile = Path.Combine(projectDir, "Program.cs");
            string objFile = Path.Combine(projectDir, "obj", "Debug", "net10.0", "App.AssemblyInfo.cs");
            string nugetFile = Path.Combine(nugetRoot, "xunit.v3.core.mtp-v2", "4.0.3", "_content", "DefaultRunnerReporters.cs");

            using var workspace = new AdhocWorkspace();
            var projectId = ProjectId.CreateNewId();
            var solution = workspace.CurrentSolution.AddProject(
                ProjectInfo.Create(
                    projectId,
                    VersionStamp.Create(),
                    "App",
                    "App",
                    LanguageNames.CSharp,
                    filePath: Path.Combine(projectDir, "App.csproj")));

            solution = solution
                .AddDocument(DocumentId.CreateNewId(projectId), "Program.cs", SourceText.From("class Program {}"), filePath: userFile)
                .AddDocument(DocumentId.CreateNewId(projectId), "App.AssemblyInfo.cs", SourceText.From("// generated"), filePath: objFile)
                .AddDocument(DocumentId.CreateNewId(projectId), "DefaultRunnerReporters.cs", SourceText.From("class DefaultRunnerReporters {}"), filePath: nugetFile)
                .AddDocument(DocumentId.CreateNewId(projectId), "InMemory.cs", SourceText.From("class InMemory {}"));

            var filter = new SourceDocumentFilter(new PathValidator(), [nugetRoot]);
            var context = new ObfuscationContext(doc => filter.ShouldProcessDocument(doc));

            var project = solution.GetProject(projectId)!;
            var obfuscatableDocs = project.GetObfuscatableDocuments(context).ToList();

            var single = Assert.Single(obfuscatableDocs);
            Assert.Equal(userFile, single.FilePath);
        }

        #endregion

        #region Edge Cases & Security

        [Fact]
        public void IsNuGetPackageFile_WhenInsideConfiguredNuGetRoot_ReturnsTrue()
        {
            string fakeNuGetRoot = Path.Combine(CreateTempDir(), "custom-nuget-cache");
            string packageFile = Path.Combine(fakeNuGetRoot, "xunit.v3.core.mtp-v2", "4.0.3", "_content", "DefaultRunnerReporters.cs");

            var filter = new SourceDocumentFilter(new PathValidator(), [fakeNuGetRoot]);

            Assert.True(filter.IsNuGetPackageFile(packageFile));
        }

        [Fact]
        public void IsNuGetPackageFile_WhenInsideDotNuGetPackagesSegments_ReturnsTrue()
        {
            string filePath = Path.Combine(
                CreateTempDir(),
                "fake-home",
                ".nuget",
                "packages",
                "xunit.v3.core.mtp-v2",
                "4.0.3",
                "_content",
                "DefaultRunnerReporters.cs");

            var filter = new SourceDocumentFilter(new PathValidator());

            Assert.True(filter.IsNuGetPackageFile(filePath));
        }

        [Fact]
        public void IsNuGetPackageFile_WhenSiblingDirectorySharesPrefix_ReturnsFalse()
        {
            string root = CreateTempDir();
            string nugetRoot = Path.Combine(root, "nuget_cache");
            string siblingFile = Path.Combine(root, "nuget_cache_extra", "Program.cs");

            var filter = new SourceDocumentFilter(new PathValidator(), [nugetRoot]);

            Assert.False(filter.IsNuGetPackageFile(siblingFile));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void IsNuGetPackageFile_WhenNullOrWhitespace_ReturnsFalse(string? invalidPath)
        {
            var filter = new SourceDocumentFilter(new PathValidator());

            Assert.False(filter.IsNuGetPackageFile(invalidPath));
        }

        [Fact]
        public void IsBuildArtifact_DetectsObjAndBinOnly()
        {
            string projectDir = Path.Combine(CreateTempDir(), "MyApp");
            var filter = new SourceDocumentFilter(new PathValidator());

            Assert.True(filter.IsBuildArtifact(projectDir, Path.Combine(projectDir, "obj", "Debug", "net10.0", "GlobalUsings.g.cs")));
            Assert.True(filter.IsBuildArtifact(projectDir, Path.Combine(projectDir, "bin", "Release", "Generated.cs")));
            Assert.False(filter.IsBuildArtifact(projectDir, Path.Combine(projectDir, "Program.cs")));
            Assert.False(filter.IsBuildArtifact(projectDir, Path.Combine(projectDir, "objHelper", "Program.cs")));
            Assert.False(filter.IsBuildArtifact(null, Path.Combine(projectDir, "obj", "Test.cs")));
        }

        [Fact]
        public void DiscoverNuGetPackageRoots_ReadsPackageFoldersFromProjectAssetsJson()
        {
            string root = CreateTempDir();
            string projectDir = Path.Combine(root, "App");
            string customPackagesDir = Path.Combine(root, "shared-packages-store");
            string objDir = Path.Combine(projectDir, "obj");
            Directory.CreateDirectory(objDir);

            string escapedDir = customPackagesDir.Replace("\\", "\\\\");
            File.WriteAllText(
                Path.Combine(objDir, "project.assets.json"),
                $$"""
                {
                  "version": 3,
                  "packageFolders": {
                    "{{escapedDir}}": {}
                  }
                }
                """);

            using var workspace = new AdhocWorkspace();
            var projectId = ProjectId.CreateNewId();
            var solution = workspace.CurrentSolution.AddProject(
                ProjectInfo.Create(
                    projectId,
                    VersionStamp.Create(),
                    "App",
                    "App",
                    LanguageNames.CSharp,
                    filePath: Path.Combine(projectDir, "App.csproj")));

            var filter = new SourceDocumentFilter(new PathValidator());
            var discoveredRoots = filter.DiscoverNuGetPackageRoots(solution);

            string packageFile = Path.Combine(customPackagesDir, "some.pkg", "1.0.0", "contentFiles", "Foo.cs");
            Assert.True(filter.IsNuGetPackageFile(packageFile, discoveredRoots));
        }

        [Fact]
        public void DiscoverNuGetPackageRoots_WhenProjectAssetsJsonMalformed_GracefullyIgnoresAndDoesNotThrow()
        {
            string root = CreateTempDir();
            string projectDir = Path.Combine(root, "App");
            string objDir = Path.Combine(projectDir, "obj");
            Directory.CreateDirectory(objDir);
            File.WriteAllText(Path.Combine(objDir, "project.assets.json"), "{ invalid json !!!");

            using var workspace = new AdhocWorkspace();
            var projectId = ProjectId.CreateNewId();
            var solution = workspace.CurrentSolution.AddProject(
                ProjectInfo.Create(
                    projectId,
                    VersionStamp.Create(),
                    "App",
                    "App",
                    LanguageNames.CSharp,
                    filePath: Path.Combine(projectDir, "App.csproj")));

            var filter = new SourceDocumentFilter(new PathValidator());
            var exception = Record.Exception(() => filter.DiscoverNuGetPackageRoots(solution));

            Assert.Null(exception);
        }

        [Fact]
        public async Task ObfuscationService_WhenStepRemovesNuGetDocument_RestoresItForSubsequentPasses()
        {
            string workspaceRoot = CreateTempDir();
            string solutionDir = Path.Combine(workspaceRoot, "Solution");
            string projectDir = Path.Combine(solutionDir, "App");
            string nugetPackageDir = Path.Combine(workspaceRoot, "fake-home", ".nuget", "packages", "pkg", "1.0.0", "_content");
            Directory.CreateDirectory(projectDir);
            Directory.CreateDirectory(nugetPackageDir);

            string nugetSourcePath = Path.Combine(nugetPackageDir, "PackageHelper.cs");
            const string originalNuGetSource = "public static class PackageHelper { }";
            await File.WriteAllTextAsync(nugetSourcePath, originalNuGetSource, TestContext.Current.CancellationToken);

            string csprojPath = Path.Combine(projectDir, "App.csproj");
            await File.WriteAllTextAsync(csprojPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />", TestContext.Current.CancellationToken);

            string slnPath = Path.Combine(solutionDir, "App.sln");
            await File.WriteAllTextAsync(slnPath, "Microsoft Visual Studio Solution File, Format Version 12.00", TestContext.Current.CancellationToken);

            using var workspace = new AdhocWorkspace();
            var projectId = ProjectId.CreateNewId();
            var nugetDocId = DocumentId.CreateNewId(projectId);
            var preloadedSolution = workspace.AddSolution(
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
                                    nugetDocId,
                                    "PackageHelper.cs",
                                    loader: TextLoader.From(TextAndVersion.Create(SourceText.From(originalNuGetSource), VersionStamp.Create(), nugetSourcePath)),
                                    filePath: nugetSourcePath)
                            ])
                    ]));

            var removingStep = new Mock<IObfuscatorStep>();
            removingStep.Setup(s => s.Name).Returns("RemoveStep");
            removingStep.Setup(s => s.ExecutionOrder).Returns(10);
            removingStep
                .Setup(s => s.Process(It.IsAny<Solution>(), It.IsAny<IObfuscationContext>()))
                .Returns((Solution sol, IObfuscationContext _) => sol.RemoveDocument(nugetDocId));

            bool nugetDocumentStillPresent = false;
            var checkingStep = new Mock<IObfuscatorStep>();
            checkingStep.Setup(s => s.Name).Returns("CheckStep");
            checkingStep.Setup(s => s.ExecutionOrder).Returns(20);
            checkingStep
                .Setup(s => s.Process(It.IsAny<Solution>(), It.IsAny<IObfuscationContext>()))
                .Returns((Solution sol, IObfuscationContext _) =>
                {
                    var doc = sol.GetDocument(nugetDocId);
                    nugetDocumentStillPresent = doc != null &&
                        doc.GetTextAsync().GetAwaiter().GetResult().ToString() == originalNuGetSource;
                    return sol;
                });

            var fileWriterMock = new Mock<IFileWriter>();
            var additionalSelectorMock = new Mock<IAdditionalFileSelector>();
            additionalSelectorMock.Setup(s => s.SelectAdditionalFiles(It.IsAny<string>())).Returns([]);

            using var service = new InMemoryObfuscationService(
                fileWriterMock.Object,
                additionalSelectorMock.Object,
                [removingStep.Object, checkingStep.Object],
                preloadedSolution,
                new SourceDocumentFilter(new PathValidator()));

            await service.InitializeAsync(slnPath);
            service.Obfuscate(["RemoveStep", "CheckStep"]);

            Assert.True(nugetDocumentStillPresent);
        }

        [Fact]
        public async Task ObfuscationService_NonNuGetExternalDocument_StillThrowsOutsideSolutionRoot()
        {
            string workspaceRoot = CreateTempDir();
            string solutionDir = Path.Combine(workspaceRoot, "Solution");
            string projectDir = Path.Combine(solutionDir, "App");
            string outsideDir = Path.Combine(workspaceRoot, "OutsideShared");
            Directory.CreateDirectory(projectDir);
            Directory.CreateDirectory(outsideDir);

            string outsideSourcePath = Path.Combine(outsideDir, "SharedSecret.cs");
            await File.WriteAllTextAsync(outsideSourcePath, "public class SharedSecret { }", TestContext.Current.CancellationToken);

            string csprojPath = Path.Combine(projectDir, "App.csproj");
            await File.WriteAllTextAsync(csprojPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />", TestContext.Current.CancellationToken);

            string slnPath = Path.Combine(solutionDir, "App.sln");
            await File.WriteAllTextAsync(slnPath, "Microsoft Visual Studio Solution File, Format Version 12.00", TestContext.Current.CancellationToken);

            using var workspace = new AdhocWorkspace();
            var projectId = ProjectId.CreateNewId();
            var preloadedSolution = workspace.AddSolution(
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
                                    "SharedSecret.cs",
                                    loader: TextLoader.From(TextAndVersion.Create(SourceText.From("public class SharedSecret { }"), VersionStamp.Create(), outsideSourcePath)),
                                    filePath: outsideSourcePath)
                            ])
                    ]));

            var fileWriterMock = new Mock<IFileWriter>();
            var additionalSelectorMock = new Mock<IAdditionalFileSelector>();
            additionalSelectorMock
                .Setup(s => s.SelectAdditionalFiles(It.IsAny<string>()))
                .Returns([]);

            using var service = new InMemoryObfuscationService(
                fileWriterMock.Object,
                additionalSelectorMock.Object,
                [],
                preloadedSolution,
                new SourceDocumentFilter(new PathValidator()));

            await service.InitializeAsync(slnPath);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.SaveAsync(Path.Combine(workspaceRoot, "Output")));

            Assert.Contains("znajduje się poza głównym katalogiem rozwiązania", ex.Message);
        }

        [Fact]
        public void AdditionalFileSelector_BlocksProtectedDirsAndPathTraversal_WhileAllowingNuGetConfigAndValidGlobs()
        {
            string parentDir = CreateTempDir();
            File.WriteAllText(Path.Combine(parentDir, "outside.secret"), "top-secret");

            string root = Path.Combine(parentDir, "Solution");
            Directory.CreateDirectory(root);

            File.WriteAllText(
                Path.Combine(root, AdditionalFileSelector.CopyConfigFileName),
                """
                # Comment line should be ignored
                ../outside.secret
                ./nuget.config
                **/*
                """);

            File.WriteAllText(Path.Combine(root, "nuget.config"), "<configuration />");

            string[] blockedPaths =
            [
                Path.Combine(root, ".nuget", "packages", "pkg", "1.0.0", "file.cs"),
                Path.Combine(root, "bin", "Debug", "app.dll"),
                Path.Combine(root, "obj", "Debug", "generated.cs"),
                Path.Combine(root, ".git", "config")
            ];

            foreach (string blocked in blockedPaths)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(blocked)!);
                File.WriteAllText(blocked, "blocked");
            }

            var pathValidator = new PathValidator();
            var selector = new AdditionalFileSelector(
                new GlobMatcher(),
                pathValidator,
                new SafeFileEnumerator(pathValidator));

            var selected = selector.SelectAdditionalFiles(root);

            Assert.Contains("nuget.config", selected);
            Assert.DoesNotContain(selected, p => p.Contains("outside.secret", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(selected, p => p.Contains(".nuget", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(selected, p => p.StartsWith("bin", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(selected, p => p.StartsWith("obj", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(selected, p => p.Contains(".git", StringComparison.OrdinalIgnoreCase));
        }

        #endregion

        #region Helper Methods

        private string CreateTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "confuscsharpnator_tests", "filter", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            _tempDirectories.Add(dir);
            return dir;
        }

        public void Dispose()
        {
            foreach (string dir in _tempDirectories)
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
