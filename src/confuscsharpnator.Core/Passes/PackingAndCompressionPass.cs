using confuscsharpnator.Core.Abstractions;
using confuscsharpnator.Core.Extensions;
using confuscsharpnator.Core.Infrastructure;
using confuscsharpnator.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace confuscsharpnator.Core.Passes
{
    /// <summary>
    /// Final post-save obfuscation step that publishes executable .NET projects (minimum .NET 6.0)
    /// from the temporary staged obfuscated solution as single-file compressed executables via <c>dotnet publish</c>.
    /// </summary>
    public sealed class PackingAndCompressionPass : IPostSaveObfuscatorStep
    {
        private const string SelfContainedOptionKey = "SelfContained";

        private readonly IDotNetPublishWorker _publishWorker;
        private readonly ProjectMetadataReader _metadataReader;
        private readonly TargetFrameworkResolver _targetFrameworkResolver;

        private sealed record ExecutableProjectGroup(
            string ProjectName,
            string OriginalCsprojPath,
            IReadOnlyList<Project> Projects);

        private sealed record PlannedPublishJob(
            string ProjectName,
            string StagedCsprojPath,
            string TargetFramework,
            string RuntimeIdentifier,
            bool SelfContained,
            bool EnableCompression,
            bool EnableWindowsTargeting);

        /// <inheritdoc />
        public string Name => "Packing_and_Compression";

        /// <inheritdoc />
        public string DisplayName => "Pakowanie i Kompresja";

        /// <inheritdoc />
        public bool IsEnabledByDefault => false;

        /// <inheritdoc />
        public uint ExecutionOrder => 1000;

        /// <summary>
        /// Initializes a new instance of the <see cref="PackingAndCompressionPass"/> class.
        /// </summary>
        /// <param name="publishWorker">The worker responsible for running <c>dotnet publish</c>.</param>
        /// <param name="metadataReader">The reader responsible for extracting TFM and <c>SelfContained</c> properties from <c>.csproj</c> files.</param>
        /// <param name="targetFrameworkResolver">The resolver responsible for validating TFMs and selecting target RIDs.</param>
        public PackingAndCompressionPass(
            IDotNetPublishWorker publishWorker,
            ProjectMetadataReader metadataReader,
            TargetFrameworkResolver targetFrameworkResolver)
        {
            _publishWorker = publishWorker ?? throw new ArgumentNullException(nameof(publishWorker));
            _metadataReader = metadataReader ?? throw new ArgumentNullException(nameof(metadataReader));
            _targetFrameworkResolver = targetFrameworkResolver ?? throw new ArgumentNullException(nameof(targetFrameworkResolver));
        }

        /// <inheritdoc />
        public async Task ProcessAsync(
            Solution solution,
            string originalSolutionRootPath,
            string workingSolutionDirectory,
            string outputDirectory,
            IObfuscationContext context,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(solution);
            ArgumentNullException.ThrowIfNull(context);

            var executableGroups = GetGroupedExecutableProjects(solution);
            if (executableGroups.Count == 0)
            {
                context.AddWarning(
                    DisplayName,
                    "W rozwiązaniu nie znaleziono żadnego projektu wykonywalnego (Exe/WinExe) — pominięto pakowanie i kompresję.");
                return;
            }

            var plannedJobs = new List<PlannedPublishJob>();

            foreach (var group in executableGroups)
            {
                var assemblySymbol = await TryGetAssemblySymbolAsync(group.Projects, cancellationToken);
                if (assemblySymbol.IsFeatureExcluded(Name))
                {
                    context.AddWarning(
                        DisplayName,
                        $"Projekt '{group.ProjectName}' został wykluczony z pakowania przez atrybut [Obfuscation].");
                    continue;
                }

                string stagedCsprojPath = RemapProjectPathToWorkingDirectory(
                    originalSolutionRootPath,
                    workingSolutionDirectory,
                    group.OriginalCsprojPath);

                if (!File.Exists(stagedCsprojPath))
                {
                    throw new InvalidOperationException(
                        $"Nie znaleziono zapisanego pliku projektu '{stagedCsprojPath}' w katalogu tymczasowym.");
                }

                ProjectPublishMetadata metadata = await _metadataReader.ReadAsync(stagedCsprojPath, cancellationToken);
                if (metadata.TargetFrameworks.Count == 0)
                {
                    context.AddWarning(
                        DisplayName,
                        $"Projekt '{group.ProjectName}' nie definiuje żadnej docelowej platformy (TargetFramework/TargetFrameworks) — pominięto.");
                    continue;
                }

                bool? attributeSelfContained = TryParseSelfContainedOverride(assemblySymbol);
                bool selfContained = attributeSelfContained ?? metadata.ExplicitSelfContained ?? true;
                bool enableCompression = selfContained;
                bool warnedAboutDisabledCompression = false;

                foreach (string tfm in metadata.TargetFrameworks)
                {
                    PublishTargetResolution resolution = _targetFrameworkResolver.Resolve(tfm);
                    if (!resolution.IsSupported || string.IsNullOrWhiteSpace(resolution.RuntimeIdentifier))
                    {
                        context.AddWarning(
                            DisplayName,
                            $"Projekt '{group.ProjectName}': {resolution.UnsupportedReason}");
                        continue;
                    }

                    if (!selfContained && !warnedAboutDisabledCompression)
                    {
                        warnedAboutDisabledCompression = true;
                        context.AddWarning(
                            DisplayName,
                            $"Projekt '{group.ProjectName}': tryb SelfContained=false nie obsługuje kompresji pojedynczego pliku (EnableCompressionInSingleFile) — opublikowano jako nieskompresowany pojedynczy plik.");
                    }

                    plannedJobs.Add(new PlannedPublishJob(
                        group.ProjectName,
                        stagedCsprojPath,
                        resolution.TargetFramework,
                        resolution.RuntimeIdentifier,
                        selfContained,
                        enableCompression,
                        resolution.EnableWindowsTargeting));
                }
            }

            if (plannedJobs.Count == 0)
            {
                return;
            }

            // Single executable project with a single valid TFM -> {out}/
            // Multiple executable projects or multiple valid TFMs -> {out}/{ProjectName}/{TFM}/
            bool useNestedDirectories = plannedJobs.Count > 1;

            foreach (var job in plannedJobs)
            {
                string jobOutputDirectory = useNestedDirectories
                    ? Path.Combine(outputDirectory, job.ProjectName, job.TargetFramework)
                    : outputDirectory;

                await _publishWorker.PublishAsync(
                    job.StagedCsprojPath,
                    job.TargetFramework,
                    job.RuntimeIdentifier,
                    jobOutputDirectory,
                    job.SelfContained,
                    job.EnableCompression,
                    job.EnableWindowsTargeting,
                    cancellationToken);
            }
        }

        private bool? TryParseSelfContainedOverride(IAssemblySymbol? assemblySymbol)
        {
            string? rawValue = assemblySymbol.GetFeatureOption(Name, SelfContainedOptionKey);
            return bool.TryParse(rawValue, out bool parsed) ? parsed : null;
        }

        private static List<ExecutableProjectGroup> GetGroupedExecutableProjects(Solution solution)
        {
            StringComparer pathComparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;

            return solution.Projects
                .Where(project =>
                    !string.IsNullOrWhiteSpace(project.FilePath) &&
                    project.CompilationOptions?.OutputKind is OutputKind.ConsoleApplication or OutputKind.WindowsApplication)
                .GroupBy(project => Path.GetFullPath(project.FilePath!), pathComparer)
                .Select(group =>
                {
                    string csprojPath = group.Key;
                    string projectName = Path.GetFileNameWithoutExtension(csprojPath);
                    return new ExecutableProjectGroup(projectName, csprojPath, group.ToList());
                })
                .OrderBy(group => group.ProjectName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static async Task<IAssemblySymbol?> TryGetAssemblySymbolAsync(
            IReadOnlyList<Project> projects,
            CancellationToken cancellationToken)
        {
            foreach (var project in projects)
            {
                var compilation = await project.GetCompilationAsync(cancellationToken);
                if (compilation?.Assembly != null)
                {
                    return compilation.Assembly;
                }
            }

            // Fallback when workspace MEF services do not provide C# compilation (e.g., lightweight AdhocWorkspace):
            // build a minimal CSharpCompilation from the project documents to resolve [assembly: Obfuscation] attributes.
            var firstProject = projects.FirstOrDefault();
            if (firstProject == null)
            {
                return null;
            }

            var syntaxTrees = new List<SyntaxTree>();
            foreach (var document in firstProject.Documents)
            {
                var text = await document.GetTextAsync(cancellationToken);
                syntaxTrees.Add(CSharpSyntaxTree.ParseText(text, cancellationToken: cancellationToken));
            }

            if (syntaxTrees.Count == 0)
            {
                return null;
            }

            var metadataReferences = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                typeof(object).Assembly.Location,
                typeof(System.Reflection.ObfuscationAttribute).Assembly.Location
            }
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();

            var fallbackCompilation = CSharpCompilation.Create(
                firstProject.AssemblyName,
                syntaxTrees,
                metadataReferences,
                firstProject.CompilationOptions as CSharpCompilationOptions ?? new CSharpCompilationOptions(OutputKind.ConsoleApplication));

            return fallbackCompilation.Assembly;
        }

        private static string RemapProjectPathToWorkingDirectory(
            string originalSolutionRootPath,
            string workingSolutionDirectory,
            string originalCsprojPath)
        {
            string relativePath = Path.GetRelativePath(originalSolutionRootPath, originalCsprojPath);
            return Path.GetFullPath(Path.Combine(workingSolutionDirectory, relativePath));
        }
    }
}
