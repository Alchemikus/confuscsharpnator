using confuscsharpnator.Core.Abstractions;

namespace confuscsharpnator.Core.Infrastructure
{
    /// <summary>
    /// Selects additional files from a target solution directory for copying during obfuscation,
    /// driven by an optional <c>confuscsharpnator.copy</c> manifest with glob matching,
    /// directory exclusions, and path traversal protection.
    /// </summary>
    /// <remarks>
    /// Initializes a new instance of the <see cref="AdditionalFileSelector"/> class.
    /// </remarks>
    /// <param name="globMatcher">The matcher used to evaluate relative file paths against glob patterns.</param>
    /// <param name="pathValidator">The validator used to enforce path traversal and pattern safety rules.</param>
    /// <param name="fileEnumerator">The enumerator used to safely traverse files under the solution root directory.</param>
    public class AdditionalFileSelector(
        GlobMatcher globMatcher,
        PathValidator pathValidator,
        ISafeFileEnumerator fileEnumerator) : IAdditionalFileSelector
    {
        /// <summary>
        /// The name of the optional configuration file located in the target solution root directory.
        /// </summary>
        public const string CopyConfigFileName = "confuscsharpnator.copy";

        private const char CommentPrefix = '#';

        private static readonly HashSet<string> BlockedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "bin",
            "obj",
            ".git",
            ".nuget"
        };

        private readonly GlobMatcher _globMatcher = globMatcher ?? throw new ArgumentNullException(nameof(globMatcher));
        private readonly PathValidator _pathValidator = pathValidator ?? throw new ArgumentNullException(nameof(pathValidator));
        private readonly ISafeFileEnumerator _fileEnumerator = fileEnumerator ?? throw new ArgumentNullException(nameof(fileEnumerator));

        /// <summary>
        /// Selects additional files to copy from the specified target solution root directory
        /// based on the optional <c>confuscsharpnator.copy</c> file.
        /// </summary>
        /// <param name="solutionRootPath">
        /// The absolute path to the root directory of the target solution (where the <c>.sln</c> or <c>.slnx</c> file resides).
        /// </param>
        /// <returns>
        /// A deduplicated, read-only list of relative file paths (relative to <paramref name="solutionRootPath"/>)
        /// matching the configured patterns and passing security and directory-exclusion checks.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="solutionRootPath"/> is null, empty, or does not point to an existing directory.
        /// </exception>
        public IReadOnlyList<string> SelectAdditionalFiles(string solutionRootPath)
        {
            if (string.IsNullOrWhiteSpace(solutionRootPath) || !Directory.Exists(solutionRootPath))
            {
                throw new ArgumentException("Nieprawidłowa ścieżka głównego katalogu rozwiązania.", nameof(solutionRootPath));
            }

            string normalizedRoot = Path.GetFullPath(solutionRootPath);
            string configFilePath = Path.Combine(normalizedRoot, CopyConfigFileName);

            if (!File.Exists(configFilePath))
            {
                return [];
            }

            List<string> safePatterns = [.. ParsePatterns(configFilePath).Where(_pathValidator.IsSafeRelativePattern)];

            if (safePatterns.Count == 0)
            {
                return [];
            }

            StringComparer pathComparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;

            var selectedFiles = new HashSet<string>(pathComparer);

            foreach (string fullFilePath in _fileEnumerator.EnumerateFiles(normalizedRoot, BlockedDirectoryNames))
            {
                if (!_pathValidator.IsPathWithinRoot(normalizedRoot, fullFilePath))
                {
                    continue;
                }

                string relativePath = Path.GetRelativePath(normalizedRoot, fullFilePath);
                if (IsInBlockedDirectory(relativePath))
                {
                    continue;
                }

                string normalizedRelativePath = relativePath.Replace('\\', '/');
                if (safePatterns.Any(pattern => _globMatcher.IsMatch(normalizedRelativePath, pattern)))
                {
                    selectedFiles.Add(relativePath);
                }
            }

            return [.. selectedFiles.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Reads and parses inclusion glob patterns from the <c>confuscsharpnator.copy</c> file.
        /// </summary>
        /// <param name="configFilePath">The full path to the <c>confuscsharpnator.copy</c> file.</param>
        /// <returns>A list of normalized, non-empty pattern strings.</returns>
        private static List<string> ParsePatterns(string configFilePath)
        {
            var patterns = new List<string>();

            foreach (string rawLine in File.ReadLines(configFilePath))
            {
                string trimmed = rawLine.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith(CommentPrefix))
                {
                    continue;
                }

                string normalized = trimmed.Replace('\\', '/');
                while (normalized.StartsWith("./", StringComparison.Ordinal))
                {
                    normalized = normalized[2..];
                }

                if (!string.IsNullOrEmpty(normalized))
                {
                    patterns.Add(normalized);
                }
            }

            return patterns;
        }

        /// <summary>
        /// Determines whether a relative path resides inside any hard-blocked directory
        /// (<c>bin</c>, <c>obj</c>, <c>.git</c>, or <c>.nuget</c>).
        /// </summary>
        /// <param name="relativePath">The path relative to the target solution root directory.</param>
        /// <returns><see langword="true"/> if any path segment matches a blocked directory name; otherwise, <see langword="false"/>.</returns>
        private static bool IsInBlockedDirectory(string relativePath)
        {
            string[] segments = relativePath.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);

            // Check all directory segments (excluding the file name itself).
            for (int i = 0; i < segments.Length - 1; i++)
            {
                if (BlockedDirectoryNames.Contains(segments[i]))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
