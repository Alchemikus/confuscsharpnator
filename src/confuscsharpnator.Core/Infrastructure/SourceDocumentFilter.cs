using System.Text.Json;
using Microsoft.CodeAnalysis;

namespace confuscsharpnator.Core.Infrastructure
{
    /// <summary>
    /// Classifies Roslyn documents and file paths to distinguish user-authored project source files
    /// from NuGet package content files and compiler/SDK build artifacts (<c>bin/</c>, <c>obj/</c>).
    /// </summary>
    public class SourceDocumentFilter
    {
        private readonly PathValidator _pathValidator;
        private readonly IReadOnlyList<string> _baseNuGetPackageRoots;

        /// <summary>
        /// Initializes a new instance of the <see cref="SourceDocumentFilter"/> class.
        /// </summary>
        /// <param name="pathValidator">The path validator used for canonical root containment checks.</param>
        /// <param name="additionalNuGetPackageRoots">Optional extra NuGet package cache directories to treat as external package roots.</param>
        public SourceDocumentFilter(
            PathValidator pathValidator,
            IEnumerable<string>? additionalNuGetPackageRoots = null)
        {
            _pathValidator = pathValidator ?? throw new ArgumentNullException(nameof(pathValidator));
            _baseNuGetPackageRoots = CollectDefaultNuGetPackageRoots(additionalNuGetPackageRoots);
        }

        /// <summary>
        /// Discovers NuGet package folders declared in each project's <c>obj/project.assets.json</c>
        /// and combines them with the default environment/machine NuGet cache locations.
        /// </summary>
        /// <param name="solution">The loaded Roslyn solution.</param>
        /// <returns>A deduplicated list of normalized absolute NuGet package root directory paths.</returns>
        public IReadOnlyList<string> DiscoverNuGetPackageRoots(Solution solution)
        {
            ArgumentNullException.ThrowIfNull(solution);

            StringComparer pathComparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;

            var roots = new HashSet<string>(_baseNuGetPackageRoots, pathComparer);
            var inspectedProjectDirs = new HashSet<string>(pathComparer);

            foreach (var project in solution.Projects)
            {
                if (string.IsNullOrWhiteSpace(project.FilePath))
                {
                    continue;
                }

                string? projectDir = Path.GetDirectoryName(project.FilePath);
                if (string.IsNullOrWhiteSpace(projectDir) || !inspectedProjectDirs.Add(projectDir))
                {
                    continue;
                }

                string assetsFilePath = Path.Combine(projectDir, "obj", "project.assets.json");
                foreach (string folder in ReadPackageFoldersFromAssetsFile(assetsFilePath))
                {
                    TryAddNormalizedRoot(roots, folder);
                }
            }

            return [.. roots];
        }

        /// <summary>
        /// Determines whether the specified file path belongs to a NuGet package cache directory
        /// (such as <c>%USERPROFILE%\.nuget\packages</c>, <c>NUGET_PACKAGES</c>, fallback package caches,
        /// or folders listed in <c>project.assets.json</c>).
        /// </summary>
        /// <param name="filePath">The absolute or relative file path to inspect.</param>
        /// <param name="extraPackageRoots">Optional additional NuGet package root paths (e.g., discovered from the solution).</param>
        /// <returns><see langword="true"/> if the file resides inside a NuGet package directory; otherwise, <see langword="false"/>.</returns>
        public bool IsNuGetPackageFile(string? filePath, IEnumerable<string>? extraPackageRoots = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            foreach (string root in _baseNuGetPackageRoots)
            {
                if (_pathValidator.IsPathWithinRoot(root, filePath))
                {
                    return true;
                }
            }

            if (extraPackageRoots != null)
            {
                foreach (string root in extraPackageRoots)
                {
                    if (!string.IsNullOrWhiteSpace(root) && _pathValidator.IsPathWithinRoot(root, filePath))
                    {
                        return true;
                    }
                }
            }

            return HasNuGetPackagesDirectorySegments(filePath);
        }

        /// <summary>
        /// Determines whether a document file path resides within the owning project's
        /// intermediate or output build directories (<c>obj</c> or <c>bin</c>).
        /// </summary>
        /// <param name="projectDirectory">The root directory of the owning project.</param>
        /// <param name="filePath">The full file path of the document to check.</param>
        /// <returns><see langword="true"/> if the file is located inside <c>obj</c> or <c>bin</c>; otherwise, <see langword="false"/>.</returns>
        public bool IsBuildArtifact(string? projectDirectory, string? filePath)
        {
            if (string.IsNullOrWhiteSpace(projectDirectory) || string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            string relativeToProject = Path.GetRelativePath(projectDirectory, filePath);
            string[] segments = relativeToProject.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);

            return segments.Length > 0 &&
                   (segments[0].Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                    segments[0].Equals("bin", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Determines whether a Roslyn document represents user-owned project source code
        /// that should be obfuscated and written to disk.
        /// Excludes in-memory/source-generated documents, NuGet package content files, and <c>bin/</c>/<c>obj/</c> artifacts.
        /// </summary>
        /// <param name="document">The Roslyn document to evaluate.</param>
        /// <param name="extraPackageRoots">Optional additional NuGet package root paths discovered for the solution.</param>
        /// <returns><see langword="true"/> if the document should be processed and saved; otherwise, <see langword="false"/>.</returns>
        public bool ShouldProcessDocument(Document? document, IEnumerable<string>? extraPackageRoots = null)
        {
            if (document == null || string.IsNullOrWhiteSpace(document.FilePath))
            {
                return false;
            }

            if (IsNuGetPackageFile(document.FilePath, extraPackageRoots))
            {
                return false;
            }

            string? projectDir = string.IsNullOrWhiteSpace(document.Project.FilePath)
                ? null
                : Path.GetDirectoryName(document.Project.FilePath);

            if (IsBuildArtifact(projectDir, document.FilePath))
            {
                return false;
            }

            return true;
        }

        private static IReadOnlyList<string> CollectDefaultNuGetPackageRoots(IEnumerable<string>? additionalRoots)
        {
            StringComparer pathComparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;

            var roots = new HashSet<string>(pathComparer);

            TryAddNormalizedRoot(roots, Environment.GetEnvironmentVariable("NUGET_PACKAGES"));

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                TryAddNormalizedRoot(roots, Path.Combine(userProfile, ".nuget", "packages"));
            }

            string? fallbackEnv = Environment.GetEnvironmentVariable("NUGET_FALLBACK_PACKAGES");
            if (!string.IsNullOrWhiteSpace(fallbackEnv))
            {
                foreach (string segment in fallbackEnv.Split([';', Path.PathSeparator], StringSplitOptions.RemoveEmptyEntries))
                {
                    TryAddNormalizedRoot(roots, segment.Trim());
                }
            }

            if (OperatingSystem.IsWindows())
            {
                string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (!string.IsNullOrWhiteSpace(programFilesX86))
                {
                    TryAddNormalizedRoot(roots, Path.Combine(programFilesX86, "Microsoft SDKs", "NuGetPackages"));
                    TryAddNormalizedRoot(roots, Path.Combine(programFilesX86, "Microsoft Visual Studio", "Shared", "NuGetPackages"));
                }
            }

            if (additionalRoots != null)
            {
                foreach (string root in additionalRoots)
                {
                    TryAddNormalizedRoot(roots, root);
                }
            }

            return [.. roots];
        }

        private static void TryAddNormalizedRoot(HashSet<string> roots, string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return;
            }

            try
            {
                string fullPath = Path.GetFullPath(candidate.Trim())
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.IsNullOrWhiteSpace(fullPath))
                {
                    roots.Add(fullPath);
                }
            }
            catch (Exception)
            {
                // Ignore malformed environment variable or assets paths.
            }
        }

        private static List<string> ReadPackageFoldersFromAssetsFile(string assetsFilePath)
        {
            if (!File.Exists(assetsFilePath))
            {
                return [];
            }

            try
            {
                using var stream = File.OpenRead(assetsFilePath);
                using var json = JsonDocument.Parse(stream);

                if (!json.RootElement.TryGetProperty("packageFolders", out JsonElement packageFoldersElement) ||
                    packageFoldersElement.ValueKind != JsonValueKind.Object)
                {
                    return [];
                }

                var folders = new List<string>();
                foreach (JsonProperty property in packageFoldersElement.EnumerateObject())
                {
                    if (!string.IsNullOrWhiteSpace(property.Name))
                    {
                        folders.Add(property.Name);
                    }
                }

                return folders;
            }
            catch (Exception)
            {
                return [];
            }
        }

        private static bool HasNuGetPackagesDirectorySegments(string filePath)
        {
            string normalized;
            try
            {
                normalized = Path.GetFullPath(filePath);
            }
            catch (Exception)
            {
                normalized = filePath;
            }

            string[] segments = normalized.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);

            // Check directory segments only (exclude the trailing file name segment).
            for (int i = 0; i < segments.Length - 2; i++)
            {
                if (segments[i].Equals(".nuget", StringComparison.OrdinalIgnoreCase) &&
                    segments[i + 1].Equals("packages", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
