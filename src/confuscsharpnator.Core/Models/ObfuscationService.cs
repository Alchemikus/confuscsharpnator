using confuscsharpnator.Core.Abstractions;
using confuscsharpnator.Core.Infrastructure;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace confuscsharpnator.Core.Models
{
    /// <summary>
    /// Provides the core implementation for the obfuscation process.
    /// Handles the lifecycle of a C# solution: loading via MSBuild, applying obfuscation passes,
    /// saving mutated syntax trees and optional additional resources, and orchestrating post-save steps.
    /// </summary>
    public class ObfuscationService : IObfuscationService
    {
        private readonly IFileWriter _fileWriter;
        private readonly IAdditionalFileSelector _additionalFileSelector;
        private readonly IEnumerable<IObfuscatorStep> _csharpSteps;
        private readonly IEnumerable<IPostSaveObfuscatorStep> _postSaveSteps;
        private readonly SourceDocumentFilter _documentFilter;

        private MSBuildWorkspace? _workspace;
        private Solution? _roslynSolution;
        private ObfuscationContext _context;
        private List<IPostSaveObfuscatorStep> _selectedPostSaveSteps;
        private IReadOnlyList<string> _solutionNuGetPackageRoots;
        private string _solutionRootPath;
        private bool _disposed = false;

        private bool IsInitialized => _roslynSolution != null;

        /// <summary>
        /// Initializes a new instance of the <see cref="ObfuscationService"/> class.
        /// </summary>
        /// <param name="fileWriter">The service responsible for writing text files and copying binary files to disk.</param>
        /// <param name="additionalFileSelector">The service responsible for selecting additional files from <c>confuscsharpnator.copy</c>.</param>
        /// <param name="csharpSteps">The collection of available Roslyn obfuscation steps (passes) injected via dependency injection.</param>
        /// <param name="postSaveSteps">The optional collection of final post-save steps (such as packing and compression).</param>
        /// <param name="documentFilter">The optional document filter used to exclude NuGet package files and build artifacts from obfuscation and saving.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0290:Użyj konstruktora podstawowego", Justification = "<Oczekujące>")]
        public ObfuscationService(
            IFileWriter fileWriter,
            IAdditionalFileSelector additionalFileSelector,
            IEnumerable<IObfuscatorStep> csharpSteps,
            IEnumerable<IPostSaveObfuscatorStep>? postSaveSteps = null,
            SourceDocumentFilter? documentFilter = null)
        {
            _fileWriter = fileWriter ?? throw new ArgumentNullException(nameof(fileWriter));
            _additionalFileSelector = additionalFileSelector ?? throw new ArgumentNullException(nameof(additionalFileSelector));
            _csharpSteps = csharpSteps ?? throw new ArgumentNullException(nameof(csharpSteps));
            _postSaveSteps = postSaveSteps ?? [];
            _documentFilter = documentFilter ?? new SourceDocumentFilter(new PathValidator());

            _context = new ObfuscationContext();
            _selectedPostSaveSteps = [];
            _solutionNuGetPackageRoots = [];
            _solutionRootPath = string.Empty;
        }

        /// <summary>
        /// Asynchronously loads and parses the target C# solution using MSBuild tools.
        /// This method must be called before attempting to obfuscate or save.
        /// </summary>
        /// <param name="solutionFilePath">The absolute path to the .sln or .slnx file.</param>
        /// <exception cref="ArgumentException">Thrown when the <paramref name="solutionFilePath"/> is null, empty, or points to a non-existent file.</exception>
        public async Task InitializeAsync(string solutionFilePath)
        {
            if (string.IsNullOrWhiteSpace(solutionFilePath) || !File.Exists(solutionFilePath))
                throw new ArgumentException("Nieprawidłowa ścieżka pliku rozwiązania.", nameof(solutionFilePath));
            solutionFilePath = Path.GetFullPath(solutionFilePath);

            // If there exists a previously loaded workspace, dispose it to free resources before loading a new solution.
            _roslynSolution = null;
            _workspace?.Dispose();
            _workspace = null;

            // Store the root path to calculate relative paths later during the save phase.
            _solutionRootPath = Path.GetDirectoryName(solutionFilePath)!;
            _context = new ObfuscationContext();
            _selectedPostSaveSteps = [];
            _solutionNuGetPackageRoots = [];

            // Load the target solution (via MSBuildWorkspace by default).
            _roslynSolution = await LoadSolutionAsync(solutionFilePath);

            _solutionNuGetPackageRoots = _documentFilter.DiscoverNuGetPackageRoots(_roslynSolution);
            _context = new ObfuscationContext(document => _documentFilter.ShouldProcessDocument(document, _solutionNuGetPackageRoots));
        }

        /// <summary>
        /// Loads the Roslyn <see cref="Solution"/> for the specified solution file path using <see cref="MSBuildWorkspace"/>.
        /// Can be overridden in derived test doubles to supply an in-memory workspace without spawning an MSBuild host process.
        /// </summary>
        /// <param name="solutionFilePath">The normalized absolute path to the <c>.sln</c> or <c>.slnx</c> file.</param>
        /// <returns>The loaded Roslyn <see cref="Solution"/>.</returns>
        protected virtual async Task<Solution> LoadSolutionAsync(string solutionFilePath)
        {
            // MSBuildWorkspace automatically resolves project dependencies, NuGet packages,
            // and preprocessor directives to build a complete semantic model.
            _workspace = MSBuildWorkspace.Create();
            var solution = await _workspace.OpenSolutionAsync(solutionFilePath);

            if (!solution.Projects.Any())
            {
                var errors = string.Join(
                    Environment.NewLine,
                    _workspace.Diagnostics
                        .Where(d => d.Kind == WorkspaceDiagnosticKind.Failure)
                        .Select(d => d.Message));

                throw new InvalidOperationException(
                    string.IsNullOrWhiteSpace(errors)
                        ? "Nie załadowano żadnego projektu z pliku rozwiązania."
                        : $"MSBuild nie załadował projektów:{Environment.NewLine}{errors}");
            }

            return solution;
        }

        /// <summary>
        /// Executes the specified Roslyn obfuscation steps on the currently loaded solution
        /// and records any selected post-save steps for execution during <see cref="SaveAsync"/>.
        /// </summary>
        /// <param name="selectedStepNames">A collection of obfuscation step names that the user opted to execute.</param>
        /// <exception cref="InvalidOperationException">Thrown when the service has not been initialized via <see cref="InitializeAsync"/>.</exception>
        public void Obfuscate(IEnumerable<string> selectedStepNames)
        {
            if (!IsInitialized)
                throw new InvalidOperationException("Usługa nie została zainicjalizowana. Najpierw wywołaj jej inicjalizację.");

            var selectedSet = new HashSet<string>(selectedStepNames, StringComparer.OrdinalIgnoreCase);

            // Filter the injected Roslyn steps to run only those explicitly requested by the user in the UI,
            // ordered by ExecutionOrder (ascending) with a deterministic name tie-breaker.
            var stepsToExecute = _csharpSteps
                .Where(s => selectedSet.Contains(s.Name))
                .OrderBy(s => s.ExecutionOrder)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Record only post-save steps explicitly requested by the user in the UI,
            // preserving the same ExecutionOrder + Name ascending ordering.
            _selectedPostSaveSteps = _postSaveSteps
                .Where(s => selectedSet.Contains(s.Name))
                .OrderBy(s => s.ExecutionOrder)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var baselineSolution = _roslynSolution!;
            var currentSolution = baselineSolution;
            var protectedDocumentIds = baselineSolution.Projects
                .SelectMany(project => project.Documents)
                .Where(document => !_documentFilter.ShouldProcessDocument(document, _solutionNuGetPackageRoots))
                .Select(document => document.Id)
                .ToHashSet();

            foreach (var step in stepsToExecute)
            {
                // Roslyn models are completely immutable.
                // Each step execution must return a brand new Solution instance containing the applied mutations.
                currentSolution = step.Process(currentSolution, _context);

                // Defense-in-depth: guarantee that NuGet package content files and build artifacts
                // remain unmodified even if an individual step forgets to filter via IObfuscationContext.
                currentSolution = RestoreProtectedDocuments(baselineSolution, currentSolution, protectedDocumentIds);
            }

            _roslynSolution = currentSolution;
        }

        /// <summary>
        /// Asynchronously saves the obfuscated solution and optional additional files.
        /// When no post-save step is selected, files are written directly to <paramref name="targetDirectoryPath"/>.
        /// When post-save steps (such as packing) are selected, the full solution is staged in a managed temporary directory
        /// and each post-save step writes its final output to <paramref name="targetDirectoryPath"/>.
        /// </summary>
        /// <param name="targetDirectoryPath">The absolute path to the directory where the final output should be saved.</param>
        /// <exception cref="InvalidOperationException">Thrown when there is no loaded solution to save.</exception>
        /// <exception cref="ArgumentException">Thrown when <paramref name="targetDirectoryPath"/> is null or whitespace.</exception>
        public async Task SaveAsync(string targetDirectoryPath)
        {
            if (!IsInitialized)
                throw new InvalidOperationException("Brak rozwiązania do zapisania. Najpierw wywołaj inicjalizację.");
            if (string.IsNullOrWhiteSpace(targetDirectoryPath))
                throw new ArgumentException("Ścieżka katalogu docelowego nie może być pusta.", nameof(targetDirectoryPath));

            if (_selectedPostSaveSteps.Count == 0)
            {
                // Standard flow: write Roslyn files + additional .copy files directly to the target directory.
                await SaveSolutionToDirectoryAsync(targetDirectoryPath);
                return;
            }

            // Post-save flow (e.g., packing and compression):
            // Stage the complete obfuscated solution (Roslyn + .copy) in a temporary directory,
            // then invoke each UI-selected post-save step in ExecutionOrder + Name order targeting targetDirectoryPath.
            // Do not manually copy .copy or temp files to targetDirectoryPath; dotnet publish handles runtime distribution.
            using var tempDirectory = new TemporaryDirectory();
            await SaveSolutionToDirectoryAsync(tempDirectory.DirectoryPath);

            foreach (var postSaveStep in _selectedPostSaveSteps)
            {
                await postSaveStep.ProcessAsync(
                    _roslynSolution!,
                    _solutionRootPath,
                    tempDirectory.DirectoryPath,
                    targetDirectoryPath,
                    _context);
            }
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<string, IReadOnlyList<string>> GetWarnings()
        {
            return _context.GetGroupedWarnings();
        }

        /// <summary>
        /// Writes all structural files, mutated C# syntax trees (text track),
        /// and non-overlapping <c>confuscsharpnator.copy</c> resources (binary 1:1 track) to the specified directory.
        /// </summary>
        /// <param name="destinationDirectoryPath">The destination directory (either final output or temporary staging directory).</param>
        private async Task SaveSolutionToDirectoryAsync(string destinationDirectoryPath)
        {
            StringComparer pathComparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;

            var outputFiles = new Dictionary<string, string>(pathComparer);

            // 1. Prepare to save the master solution file (.sln or .slnx).
            if (!string.IsNullOrWhiteSpace(_roslynSolution!.FilePath))
            {
                string slnRelativePath = GetSafeRelativePath(_roslynSolution.FilePath);
                outputFiles[slnRelativePath] = await File.ReadAllTextAsync(_roslynSolution.FilePath);
            }

            foreach (var project in _roslynSolution.Projects)
            {
                // Skip in-memory projects that don't have a physical .csproj representation on disk.
                if (string.IsNullOrWhiteSpace(project.FilePath))
                    continue;

                // 2. Prepare to save the project file (.csproj).
                // In multi-targeting solutions, Roslyn creates multiple Project instances for the same .csproj;
                // avoid reading the same file redundantly.
                string csprojRelativePath = GetSafeRelativePath(project.FilePath);
                if (!outputFiles.ContainsKey(csprojRelativePath))
                {
                    outputFiles[csprojRelativePath] = await File.ReadAllTextAsync(project.FilePath);
                }

                // 3. Prepare to save the mutated C# syntax trees from Roslyn's memory.
                foreach (var document in project.Documents)
                {
                    // Skip source-generated/in-memory documents, NuGet package content files,
                    // and SDK-generated build artifacts inside obj/ and bin/ that do not belong to user source code.
                    if (!_documentFilter.ShouldProcessDocument(document, _solutionNuGetPackageRoots))
                        continue;

                    // Calculate the relative path so the directory structure is perfectly mirrored in the output folder.
                    string relativePath = GetSafeRelativePath(document.FilePath!);

                    // Multi-targeting projects expose the same physical .cs file across multiple TFM Project instances.
                    // Keep the first mutated copy to avoid redundant reads and duplicate keys.
                    if (outputFiles.ContainsKey(relativePath))
                        continue;

                    var text = await document.GetTextAsync();
                    outputFiles[relativePath] = text.ToString();
                }
            }

            // Track 1: Flush Roslyn and structural text files to disk concurrently.
            await _fileWriter.WriteAllFilesAsync(destinationDirectoryPath, outputFiles);

            // Track 2: Select additional files from confuscsharpnator.copy and copy them in binary 1:1 mode.
            // Enforce strict Roslyn priority: exclude any path already written from Roslyn's memory
            // so broad glob patterns (e.g., **/*) can never overwrite obfuscated source or project files.
            var additionalFiles = _additionalFileSelector.SelectAdditionalFiles(_solutionRootPath);
            var filteredAdditionalFiles = additionalFiles
                .Select(NormalizeRelativePath)
                .Where(relativePath => !outputFiles.ContainsKey(relativePath))
                .Distinct(pathComparer)
                .ToList();

            if (filteredAdditionalFiles.Count > 0)
            {
                await _fileWriter.CopyFilesAsync(_solutionRootPath, destinationDirectoryPath, filteredAdditionalFiles);
            }
        }

        /// <summary>
        /// Normalizes directory separators in a relative path to the platform's native separator
        /// so dictionary lookups match paths produced by <see cref="Path.GetRelativePath(string, string)"/>.
        /// </summary>
        /// <param name="relativePath">The relative path to normalize.</param>
        /// <returns>The normalized relative path.</returns>
        private static string NormalizeRelativePath(string relativePath)
        {
            return relativePath
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);
        }

        /// <summary>
        /// Restores any protected documents (such as NuGet package content files or <c>bin/</c>/<c>obj/</c> artifacts)
        /// that may have been modified or removed by an obfuscation step, preserving semantic model integrity
        /// without allowing external package code to be obfuscated.
        /// </summary>
        private static Solution RestoreProtectedDocuments(
            Solution baselineSolution,
            Solution mutatedSolution,
            HashSet<DocumentId> protectedDocumentIds)
        {
            if (protectedDocumentIds.Count == 0 || ReferenceEquals(baselineSolution, mutatedSolution))
            {
                return mutatedSolution;
            }

            SolutionChanges changes = mutatedSolution.GetChanges(baselineSolution);
            foreach (ProjectChanges projectChanges in changes.GetProjectChanges())
            {
                foreach (DocumentId changedDocId in projectChanges.GetChangedDocuments())
                {
                    if (!protectedDocumentIds.Contains(changedDocId))
                    {
                        continue;
                    }

                    Document? originalDoc = baselineSolution.GetDocument(changedDocId);
                    if (originalDoc == null)
                    {
                        continue;
                    }

                    var originalText = originalDoc.TryGetText(out var cachedText)
                        ? cachedText
                        : originalDoc.GetTextAsync().GetAwaiter().GetResult();

                    mutatedSolution = mutatedSolution.WithDocumentText(changedDocId, originalText);
                }

                foreach (DocumentId removedDocId in projectChanges.GetRemovedDocuments())
                {
                    if (!protectedDocumentIds.Contains(removedDocId))
                    {
                        continue;
                    }

                    Document? originalDoc = baselineSolution.GetDocument(removedDocId);
                    if (originalDoc == null)
                    {
                        continue;
                    }

                    var originalText = originalDoc.TryGetText(out var cachedText)
                        ? cachedText
                        : originalDoc.GetTextAsync().GetAwaiter().GetResult();

                    var docInfo = DocumentInfo.Create(
                        originalDoc.Id,
                        originalDoc.Name,
                        originalDoc.Folders,
                        originalDoc.SourceCodeKind,
                        TextLoader.From(TextAndVersion.Create(originalText, VersionStamp.Create(), originalDoc.FilePath)),
                        originalDoc.FilePath);

                    mutatedSolution = mutatedSolution.AddDocument(docInfo);
                }
            }

            return mutatedSolution;
        }

        /// <summary>
        /// Calculates a path relative to the solution root and ensures it does not escape outside that directory.
        /// </summary>
        /// <param name="fullPath">The absolute path of the file to map.</param>
        /// <returns>A safe relative path inside the solution root directory.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the file resides outside the solution root directory.</exception>
        private string GetSafeRelativePath(string fullPath)
        {
            string relativePath = Path.GetRelativePath(_solutionRootPath, fullPath);

            bool escapesRoot = relativePath == ".."
                || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || relativePath.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal)
                || Path.IsPathRooted(relativePath);

            if (escapesRoot)
                throw new InvalidOperationException($"Plik '{fullPath}' znajduje się poza głównym katalogiem rozwiązania.");

            return relativePath;
        }

        /// <summary>
        /// Releases all resources used by the <see cref="ObfuscationService"/>.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);

            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Protected implementation of Dispose pattern.
        /// </summary>
        /// <param name="disposing">True if called from Dispose(), false if called from a finalizer.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    _workspace?.Dispose();
                    _workspace = null;

                    _roslynSolution = null;
                }

                _disposed = true;
            }
        }
    }
}
