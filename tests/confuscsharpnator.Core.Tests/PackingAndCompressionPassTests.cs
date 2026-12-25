using confuscsharpnator.Core.Abstractions;
using confuscsharpnator.Core.Infrastructure;
using confuscsharpnator.Core.Models;
using confuscsharpnator.Core.Passes;
using confuscsharpnator.Core.Workers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Moq;

namespace confuscsharpnator.Core.Tests
{
    /// <summary>
    /// Unit tests for <see cref="PackingAndCompressionPass"/> and its collaborating components
    /// (<see cref="TargetFrameworkResolver"/>, <see cref="ProjectMetadataReader"/>, <see cref="DotNetPublishWorker"/>).
    /// </summary>
    public class PackingAndCompressionPassTests : IDisposable
    {
        private readonly List<string> _tempDirectories = [];

        private sealed record CapturedPublishCall(
            string ProjectFilePath,
            string TargetFramework,
            string RuntimeIdentifier,
            string OutputDirectory,
            bool SelfContained,
            bool EnableCompression,
            bool EnableWindowsTargeting);

        #region Happy Path

        [Fact]
        [Trait("Category", "HappyPath")]
        public async Task HappyPath_SingleAppAndSingleTfm_RemapsPathAndPublishesDirectlyToOutputDir()
        {
            string origRoot = CreateTempDir();
            string workRoot = CreateTempDir();
            string outRoot = CreateTempDir();

            string origCsproj = Path.Combine(origRoot, "App", "App.csproj");
            string stagedCsproj = CreateCsprojFile(
                Path.Combine(workRoot, "App", "App.csproj"),
                "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

            using var workspace = new AdhocWorkspace();
            var solution = AddProject(
                workspace.CurrentSolution,
                "App",
                origCsproj,
                OutputKind.ConsoleApplication,
                "public class Program { public static void Main() { } }");

            var capturedCalls = new List<CapturedPublishCall>();
            var workerMock = CreateCapturingPublishWorkerMock(capturedCalls);

            var pass = CreatePass(workerMock.Object);
            var context = new ObfuscationContext();

            await pass.ProcessAsync(solution, origRoot, workRoot, outRoot, context, TestContext.Current.CancellationToken);

            Assert.False(context.HasWarnings);
            var call = Assert.Single(capturedCalls);
            Assert.Equal(stagedCsproj, call.ProjectFilePath);
            Assert.Equal("net10.0", call.TargetFramework);
            Assert.Equal(outRoot, call.OutputDirectory);
            Assert.True(call.SelfContained);
            Assert.True(call.EnableCompression);
        }

        [Fact]
        [Trait("Category", "HappyPath")]
        public async Task HappyPath_WindowsWinExeApp_PublishesWithWindowsRidAndCompression()
        {
            string origRoot = CreateTempDir();
            string workRoot = CreateTempDir();
            string outRoot = CreateTempDir();

            string origCsproj = Path.Combine(origRoot, "DesktopApp", "DesktopApp.csproj");
            string stagedCsproj = CreateCsprojFile(
                Path.Combine(workRoot, "DesktopApp", "DesktopApp.csproj"),
                "<Project><PropertyGroup><TargetFramework>net10.0-windows</TargetFramework></PropertyGroup></Project>");

            using var workspace = new AdhocWorkspace();
            var solution = AddProject(
                workspace.CurrentSolution,
                "DesktopApp",
                origCsproj,
                OutputKind.WindowsApplication,
                "public class Program { public static void Main() { } }");

            var capturedCalls = new List<CapturedPublishCall>();
            var workerMock = CreateCapturingPublishWorkerMock(capturedCalls);

            var pass = CreatePass(workerMock.Object);
            var context = new ObfuscationContext();

            await pass.ProcessAsync(solution, origRoot, workRoot, outRoot, context, TestContext.Current.CancellationToken);

            Assert.False(context.HasWarnings);
            var call = Assert.Single(capturedCalls);
            Assert.Equal(stagedCsproj, call.ProjectFilePath);
            Assert.StartsWith("win-", call.RuntimeIdentifier);
            Assert.Equal(outRoot, call.OutputDirectory);
            Assert.True(call.SelfContained);
            Assert.True(call.EnableCompression);
            Assert.Equal(!OperatingSystem.IsWindows(), call.EnableWindowsTargeting);
        }

        [Fact]
        [Trait("Category", "HappyPath")]
        public async Task HappyPath_MultipleExecutableProjects_PublishesToNestedDirectoriesAndIgnoresLibraries()
        {
            string origRoot = CreateTempDir();
            string workRoot = CreateTempDir();
            string outRoot = CreateTempDir();

            string appACsproj = Path.Combine(origRoot, "AppA", "AppA.csproj");
            string appBCsproj = Path.Combine(origRoot, "AppB", "AppB.csproj");
            string libCsproj = Path.Combine(origRoot, "CoreLib", "CoreLib.csproj");

            CreateCsprojFile(
                Path.Combine(workRoot, "AppA", "AppA.csproj"),
                "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
            CreateCsprojFile(
                Path.Combine(workRoot, "AppB", "AppB.csproj"),
                "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

            using var workspace = new AdhocWorkspace();
            var solution = AddProject(workspace.CurrentSolution, "AppA", appACsproj, OutputKind.ConsoleApplication, "public class A { public static void Main() { } }");
            solution = AddProject(solution, "AppB", appBCsproj, OutputKind.WindowsApplication, "public class B { public static void Main() { } }");
            solution = AddProject(solution, "CoreLib", libCsproj, OutputKind.DynamicallyLinkedLibrary, "public class Lib { }");

            var capturedCalls = new List<CapturedPublishCall>();
            var workerMock = CreateCapturingPublishWorkerMock(capturedCalls);

            var pass = CreatePass(workerMock.Object);
            var context = new ObfuscationContext();

            await pass.ProcessAsync(solution, origRoot, workRoot, outRoot, context, TestContext.Current.CancellationToken);

            Assert.False(context.HasWarnings);
            Assert.Equal(2, capturedCalls.Count);
            Assert.Contains(capturedCalls, c => c.OutputDirectory == Path.Combine(outRoot, "AppA", "net8.0"));
            Assert.Contains(capturedCalls, c => c.OutputDirectory == Path.Combine(outRoot, "AppB", "net10.0"));
        }

        [Fact]
        [Trait("Category", "HappyPath")]
        public async Task HappyPath_DotNetPublishWorker_PassesExpectedSingleFileAndCompressionArguments()
        {
            IReadOnlyList<string>? capturedArgs = null;
            string? capturedWorkingDir = null;

            var processRunnerMock = new Mock<IProcessRunner>();
            processRunnerMock
                .Setup(r => r.RunAsync("dotnet", It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Callback<string, IReadOnlyList<string>, string?, CancellationToken>((_, args, workDir, _) =>
                {
                    capturedArgs = args;
                    capturedWorkingDir = workDir;
                })
                .ReturnsAsync((0, "Published successfully", string.Empty));

            var worker = new DotNetPublishWorker(processRunnerMock.Object);
            string tempDir = CreateTempDir();
            string projectDir = Path.Combine(tempDir, "App");
            string csprojPath = Path.Combine(projectDir, "App.csproj");
            string outDir = Path.Combine(tempDir, "Out");

            await worker.PublishAsync(
                csprojPath,
                "net10.0-windows",
                "win-x64",
                outDir,
                selfContained: true,
                enableCompression: true,
                enableWindowsTargeting: true,
                TestContext.Current.CancellationToken);

            Assert.True(Directory.Exists(outDir));
            Assert.Equal(projectDir, capturedWorkingDir);
            Assert.NotNull(capturedArgs);
            Assert.Equal(
                [
                    "publish",
                    csprojPath,
                    "-c", "Release",
                    "-f", "net10.0-windows",
                    "-r", "win-x64",
                    "-o", outDir,
                    "-nr:false",
                    "--self-contained", "true",
                    "-p:PublishSingleFile=true",
                    "-p:EnableCompressionInSingleFile=true",
                    "-p:EnableWindowsTargeting=true"
                ],
                capturedArgs);
        }

        [Fact]
        [Trait("Category", "HappyPath")]
        public async Task HappyPath_ProjectMetadataReader_ParsesMsBuildJsonEvenWithLeadingWarnings()
        {
            var processRunnerMock = new Mock<IProcessRunner>();
            processRunnerMock
                .Setup(r => r.RunAsync("dotnet", It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((
                    0,
                    """
                    warning MSB9999: Some non-fatal MSBuild warning before JSON payload
                    {
                      "Properties": {
                        "TargetFramework": "",
                        "TargetFrameworks": "net8.0;net10.0-windows",
                        "SelfContained": "false"
                      }
                    }
                    """,
                    string.Empty));

            var reader = new ProjectMetadataReader(processRunnerMock.Object);
            string csprojPath = CreateCsprojFile(Path.Combine(CreateTempDir(), "App.csproj"), "<Project />");

            var metadata = await reader.ReadAsync(csprojPath, TestContext.Current.CancellationToken);

            Assert.Equal(["net8.0", "net10.0-windows"], metadata.TargetFrameworks);
            Assert.False(metadata.ExplicitSelfContained);
        }

        [Theory]
        [Trait("Category", "HappyPath")]
        [InlineData("net6.0")]
        [InlineData("net8.0")]
        [InlineData("net10.0")]
        [InlineData("net11.0")]
        public void HappyPath_TargetFrameworkResolver_UniversalSupportedTfm_ReturnsHostRid(string tfm)
        {
            var resolver = new TargetFrameworkResolver();

            var result = resolver.Resolve(tfm);

            Assert.True(result.IsSupported);
            Assert.Equal(tfm, result.TargetFramework);
            Assert.False(string.IsNullOrWhiteSpace(result.RuntimeIdentifier));
            Assert.False(result.EnableWindowsTargeting);
        }

        [Theory]
        [Trait("Category", "HappyPath")]
        [InlineData("net8.0-windows")]
        [InlineData("net10.0-windows7.0")]
        public void HappyPath_TargetFrameworkResolver_WindowsTfm_ReturnsWindowsRid(string tfm)
        {
            var resolver = new TargetFrameworkResolver();

            var result = resolver.Resolve(tfm);

            Assert.True(result.IsSupported);
            Assert.StartsWith("win-", result.RuntimeIdentifier);
            Assert.Equal(!OperatingSystem.IsWindows(), result.EnableWindowsTargeting);
        }

        #endregion

        #region Edge Cases & Error Handling

        [Theory]
        [InlineData("net48")]
        [InlineData("net472")]
        [InlineData("netcoreapp3.1")]
        [InlineData("net5.0")]
        [InlineData("netstandard2.1")]
        [InlineData("net8.0-android")]
        [InlineData("net8.0-ios")]
        [InlineData("net8.0-maccatalyst")]
        [InlineData("net8.0-tizen")]
        [InlineData("")]
        public void TargetFrameworkResolver_UnsupportedTfm_ReturnsUnsupportedWithReason(string tfm)
        {
            var resolver = new TargetFrameworkResolver();

            var result = resolver.Resolve(tfm);

            Assert.False(result.IsSupported);
            Assert.Null(result.RuntimeIdentifier);
            Assert.False(string.IsNullOrWhiteSpace(result.UnsupportedReason));
        }

        [Fact]
        public async Task DotNetPublishWorker_WhenDotNetFails_ThrowsWithFullDiagnostics()
        {
            var processRunnerMock = new Mock<IProcessRunner>();
            processRunnerMock
                .Setup(r => r.RunAsync("dotnet", It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((1, "CS1002: ; expected", "Build FAILED."));

            var worker = new DotNetPublishWorker(processRunnerMock.Object);
            string outDir = CreateTempDir();

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                worker.PublishAsync(
                    Path.Combine(outDir, "Broken.csproj"),
                    "net10.0",
                    "win-x64",
                    outDir,
                    selfContained: true,
                    enableCompression: true,
                    enableWindowsTargeting: false,
                    TestContext.Current.CancellationToken));

            Assert.Contains("CS1002", ex.Message);
            Assert.Contains("Build FAILED.", ex.Message);
        }

        [Fact]
        public async Task ProcessAsync_NoExecutableProjects_AddsWarningAndSkipsPublish()
        {
            string origRoot = CreateTempDir();
            string workRoot = CreateTempDir();
            string outRoot = CreateTempDir();

            using var workspace = new AdhocWorkspace();
            var solution = AddProject(
                workspace.CurrentSolution,
                "MyLib",
                Path.Combine(origRoot, "MyLib", "MyLib.csproj"),
                OutputKind.DynamicallyLinkedLibrary,
                "public class Lib { }");

            var workerMock = new Mock<IDotNetPublishWorker>();
            var pass = CreatePass(workerMock.Object);
            var context = new ObfuscationContext();

            await pass.ProcessAsync(solution, origRoot, workRoot, outRoot, context, TestContext.Current.CancellationToken);

            Assert.True(context.HasWarnings);
            Assert.True(context.GetGroupedWarnings().ContainsKey(pass.DisplayName));
            workerMock.Verify(
                w => w.PublishAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<bool>(),
                    It.IsAny<bool>(),
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task ProcessAsync_WhenProjectExcludedByAttribute_SkipsOnlyExcludedProjectWithWarning()
        {
            string origRoot = CreateTempDir();
            string workRoot = CreateTempDir();
            string outRoot = CreateTempDir();

            string appACsproj = Path.Combine(origRoot, "AppA", "AppA.csproj");
            string appBCsproj = Path.Combine(origRoot, "AppB", "AppB.csproj");
            CreateCsprojFile(
                Path.Combine(workRoot, "AppA", "AppA.csproj"),
                "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
            string stagedAppB = CreateCsprojFile(
                Path.Combine(workRoot, "AppB", "AppB.csproj"),
                "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");

            using var workspace = new AdhocWorkspace();
            var solution = AddProject(
                workspace.CurrentSolution,
                "AppA",
                appACsproj,
                OutputKind.ConsoleApplication,
                """
                using System.Reflection;
                [assembly: Obfuscation(Feature = "Packing_and_Compression", Exclude = true)]
                public class ProgramA { public static void Main() { } }
                """);
            solution = AddProject(
                solution,
                "AppB",
                appBCsproj,
                OutputKind.ConsoleApplication,
                "public class ProgramB { public static void Main() { } }");

            var capturedCalls = new List<CapturedPublishCall>();
            var workerMock = CreateCapturingPublishWorkerMock(capturedCalls);

            var pass = CreatePass(workerMock.Object);
            var context = new ObfuscationContext();

            await pass.ProcessAsync(solution, origRoot, workRoot, outRoot, context, TestContext.Current.CancellationToken);

            var call = Assert.Single(capturedCalls);
            Assert.Equal(stagedAppB, call.ProjectFilePath);
            Assert.True(context.HasWarnings);
        }

        [Fact]
        public async Task ProcessAsync_WhenSelfContainedFalseViaAttribute_DisablesCompressionAndAddsWarning()
        {
            string origRoot = CreateTempDir();
            string workRoot = CreateTempDir();
            string outRoot = CreateTempDir();

            string origCsproj = Path.Combine(origRoot, "DockerApp", "DockerApp.csproj");
            CreateCsprojFile(
                Path.Combine(workRoot, "DockerApp", "DockerApp.csproj"),
                "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");

            using var workspace = new AdhocWorkspace();
            var solution = AddProject(
                workspace.CurrentSolution,
                "DockerApp",
                origCsproj,
                OutputKind.ConsoleApplication,
                """
                using System.Reflection;
                [assembly: Obfuscation(Feature = "Packing_and_Compression:SelfContained=false")]
                public class Program { public static void Main() { } }
                """);

            var capturedCalls = new List<CapturedPublishCall>();
            var workerMock = CreateCapturingPublishWorkerMock(capturedCalls);

            var pass = CreatePass(workerMock.Object);
            var context = new ObfuscationContext();

            await pass.ProcessAsync(solution, origRoot, workRoot, outRoot, context, TestContext.Current.CancellationToken);

            var call = Assert.Single(capturedCalls);
            Assert.False(call.SelfContained);
            Assert.False(call.EnableCompression);
            Assert.True(context.HasWarnings);
        }

        [Fact]
        public async Task ProcessAsync_WhenSelfContainedFalseInCsproj_RespectsCsprojAndAllowsAttributeOverrideToTrue()
        {
            string origRoot = CreateTempDir();
            string workRoot = CreateTempDir();
            string outRoot = CreateTempDir();

            string appCsproj = Path.Combine(origRoot, "FromCsproj", "FromCsproj.csproj");
            string overrideCsproj = Path.Combine(origRoot, "AttrOverride", "AttrOverride.csproj");

            CreateCsprojFile(
                Path.Combine(workRoot, "FromCsproj", "FromCsproj.csproj"),
                "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework><SelfContained>false</SelfContained></PropertyGroup></Project>");
            CreateCsprojFile(
                Path.Combine(workRoot, "AttrOverride", "AttrOverride.csproj"),
                "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework><SelfContained>false</SelfContained></PropertyGroup></Project>");

            using var workspace = new AdhocWorkspace();
            var solution = AddProject(
                workspace.CurrentSolution,
                "FromCsproj",
                appCsproj,
                OutputKind.ConsoleApplication,
                "public class ProgramA { public static void Main() { } }");
            solution = AddProject(
                solution,
                "AttrOverride",
                overrideCsproj,
                OutputKind.ConsoleApplication,
                """
                using System.Reflection;
                [assembly: Obfuscation(Feature = "Packing_and_Compression:SelfContained=true")]
                public class ProgramB { public static void Main() { } }
                """);

            var capturedCalls = new List<CapturedPublishCall>();
            var workerMock = CreateCapturingPublishWorkerMock(capturedCalls);

            var pass = CreatePass(workerMock.Object);
            var context = new ObfuscationContext();

            await pass.ProcessAsync(solution, origRoot, workRoot, outRoot, context, TestContext.Current.CancellationToken);

            Assert.Equal(2, capturedCalls.Count);
            var fromCsprojCall = capturedCalls.Single(c => c.ProjectFilePath.Contains("FromCsproj"));
            var overrideCall = capturedCalls.Single(c => c.ProjectFilePath.Contains("AttrOverride"));

            Assert.False(fromCsprojCall.SelfContained);
            Assert.False(fromCsprojCall.EnableCompression);
            Assert.True(overrideCall.SelfContained);
            Assert.True(overrideCall.EnableCompression);
            Assert.True(context.HasWarnings);
        }

        [Fact]
        public async Task ProcessAsync_WhenProjectHasNoTargetFramework_AddsWarningAndSkipsPublish()
        {
            string origRoot = CreateTempDir();
            string workRoot = CreateTempDir();
            string outRoot = CreateTempDir();

            string origCsproj = Path.Combine(origRoot, "NoTfmApp", "NoTfmApp.csproj");
            CreateCsprojFile(
                Path.Combine(workRoot, "NoTfmApp", "NoTfmApp.csproj"),
                "<Project><PropertyGroup></PropertyGroup></Project>");

            using var workspace = new AdhocWorkspace();
            var solution = AddProject(
                workspace.CurrentSolution,
                "NoTfmApp",
                origCsproj,
                OutputKind.ConsoleApplication,
                "public class Program { public static void Main() { } }");

            var capturedCalls = new List<CapturedPublishCall>();
            var workerMock = CreateCapturingPublishWorkerMock(capturedCalls);

            var pass = CreatePass(workerMock.Object);
            var context = new ObfuscationContext();

            await pass.ProcessAsync(solution, origRoot, workRoot, outRoot, context, TestContext.Current.CancellationToken);

            Assert.Empty(capturedCalls);
            Assert.True(context.HasWarnings);
        }

        [Fact]
        public async Task ProcessAsync_WhenStagedCsprojIsMissing_ThrowsInvalidOperationException()
        {
            string origRoot = CreateTempDir();
            string workRoot = CreateTempDir();
            string outRoot = CreateTempDir();

            string origCsproj = Path.Combine(origRoot, "MissingApp", "MissingApp.csproj");

            using var workspace = new AdhocWorkspace();
            var solution = AddProject(
                workspace.CurrentSolution,
                "MissingApp",
                origCsproj,
                OutputKind.ConsoleApplication,
                "public class Program { public static void Main() { } }");

            var workerMock = new Mock<IDotNetPublishWorker>();
            var pass = CreatePass(workerMock.Object);
            var context = new ObfuscationContext();

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                pass.ProcessAsync(solution, origRoot, workRoot, outRoot, context, TestContext.Current.CancellationToken));

            Assert.Contains("Nie znaleziono zapisanego pliku projektu", ex.Message);
        }

        [Fact]
        public async Task ProcessAsync_MultiTargetingProject_DeduplicatesCsprojSkipsUnsupportedTfmAndUsesNestedOutputDirs()
        {
            string origRoot = CreateTempDir();
            string workRoot = CreateTempDir();
            string outRoot = CreateTempDir();

            string origCsproj = Path.Combine(origRoot, "MultiApp", "MultiApp.csproj");
            CreateCsprojFile(
                Path.Combine(workRoot, "MultiApp", "MultiApp.csproj"),
                "<Project><PropertyGroup><TargetFrameworks>net8.0;net10.0;net48</TargetFrameworks></PropertyGroup></Project>");

            using var workspace = new AdhocWorkspace();
            // Simulate Roslyn multi-targeting: two Project instances pointing to the exact same .csproj path.
            var solution = AddProject(
                workspace.CurrentSolution,
                "MultiApp (net8.0)",
                origCsproj,
                OutputKind.ConsoleApplication,
                "public class Program { public static void Main() { } }");
            solution = AddProject(
                solution,
                "MultiApp (net10.0)",
                origCsproj,
                OutputKind.ConsoleApplication,
                "public class Program { public static void Main() { } }");

            var capturedCalls = new List<CapturedPublishCall>();
            var workerMock = CreateCapturingPublishWorkerMock(capturedCalls);

            var processRunnerMock = CreateXmlFallbackProcessRunnerMock();
            var pass = new PackingAndCompressionPass(
                workerMock.Object,
                new ProjectMetadataReader(processRunnerMock.Object),
                new TargetFrameworkResolver());
            var context = new ObfuscationContext();

            await pass.ProcessAsync(solution, origRoot, workRoot, outRoot, context, TestContext.Current.CancellationToken);

            // MSBuild metadata lookup should be executed ONCE thanks to deduplication by FilePath.
            processRunnerMock.Verify(
                r => r.RunAsync("dotnet", It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
                Times.Once);

            Assert.Equal(2, capturedCalls.Count);
            Assert.Contains(capturedCalls, r => r.TargetFramework == "net8.0" && r.OutputDirectory == Path.Combine(outRoot, "MultiApp", "net8.0"));
            Assert.Contains(capturedCalls, r => r.TargetFramework == "net10.0" && r.OutputDirectory == Path.Combine(outRoot, "MultiApp", "net10.0"));
            Assert.True(context.HasWarnings);
        }

        #endregion

        #region Helper Methods

        private static PackingAndCompressionPass CreatePass(IDotNetPublishWorker publishWorker)
        {
            var processRunnerMock = CreateXmlFallbackProcessRunnerMock();
            return new PackingAndCompressionPass(
                publishWorker,
                new ProjectMetadataReader(processRunnerMock.Object),
                new TargetFrameworkResolver());
        }

        private static Mock<IDotNetPublishWorker> CreateCapturingPublishWorkerMock(List<CapturedPublishCall> capturedCalls)
        {
            var mock = new Mock<IDotNetPublishWorker>();
            mock.Setup(w => w.PublishAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<bool>(),
                    It.IsAny<bool>(),
                    It.IsAny<bool>(),
                    It.IsAny<CancellationToken>()))
                .Callback<string, string, string, string, bool, bool, bool, CancellationToken>(
                    (csproj, tfm, rid, outDir, sc, comp, winTarget, _) =>
                        capturedCalls.Add(new CapturedPublishCall(csproj, tfm, rid, outDir, sc, comp, winTarget)))
                .Returns(Task.CompletedTask);
            return mock;
        }

        private static Mock<IProcessRunner> CreateXmlFallbackProcessRunnerMock()
        {
            // Return non-zero exit code so ProjectMetadataReader cleanly falls back to parsing the test's .csproj XML without invoking real dotnet.
            var mock = new Mock<IProcessRunner>();
            mock.Setup(r => r.RunAsync("dotnet", It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((1, string.Empty, string.Empty));
            return mock;
        }

        private static Solution AddProject(
            Solution solution,
            string projectName,
            string csprojFilePath,
            OutputKind outputKind,
            string sourceCode)
        {
            var projectId = ProjectId.CreateNewId();
            var references = new MetadataReference[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(System.Reflection.ObfuscationAttribute).Assembly.Location)
            };

            var projectInfo = ProjectInfo.Create(
                projectId,
                VersionStamp.Create(),
                projectName,
                Path.GetFileNameWithoutExtension(csprojFilePath),
                LanguageNames.CSharp,
                filePath: csprojFilePath,
                compilationOptions: new CSharpCompilationOptions(outputKind),
                metadataReferences: references);

            solution = solution.AddProject(projectInfo);
            var docId = DocumentId.CreateNewId(projectId);
            return solution.AddDocument(docId, "Program.cs", SourceText.From(sourceCode));
        }

        private string CreateTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "confuscsharpnator_tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            _tempDirectories.Add(dir);
            return dir;
        }

        private static string CreateCsprojFile(string fullPath, string xmlContent)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, xmlContent);
            return fullPath;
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
