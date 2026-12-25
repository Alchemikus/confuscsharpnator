namespace confuscsharpnator.Core.Infrastructure
{
    /// <summary>
    /// Provides path traversal protection and pattern safety validation for file system operations.
    /// </summary>
    public class PathValidator
    {
        /// <summary>
        /// Verifies that a candidate path resolves strictly inside the specified root directory
        /// to prevent path traversal attacks.
        /// </summary>
        /// <param name="rootPath">The normalized absolute path to the root directory.</param>
        /// <param name="candidatePath">The candidate file or directory path to validate.</param>
        /// <returns><see langword="true"/> if <paramref name="candidatePath"/> is contained within <paramref name="rootPath"/>; otherwise, <see langword="false"/>.</returns>
        public bool IsPathWithinRoot(string rootPath, string candidatePath)
        {
            if (string.IsNullOrWhiteSpace(rootPath) || string.IsNullOrWhiteSpace(candidatePath))
            {
                return false;
            }

            string normalizedRoot = Path.GetFullPath(rootPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string normalizedCandidate = Path.GetFullPath(candidatePath);

            StringComparison comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            return normalizedCandidate.StartsWith(normalizedRoot, comparison);
        }

        /// <summary>
        /// Verifies that a relative pattern does not attempt path traversal or reference a rooted path.
        /// </summary>
        /// <param name="pattern">The normalized pattern string using forward slashes (<c>/</c>).</param>
        /// <returns><see langword="true"/> if the pattern is safe to evaluate relative to a root directory; otherwise, <see langword="false"/>.</returns>
        public bool IsSafeRelativePattern(string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern) ||
                pattern.StartsWith('/') ||
                pattern.StartsWith('\\') ||
                Path.IsPathRooted(pattern) ||
                (pattern.Length >= 2 && pattern[1] == ':'))
            {
                return false;
            }

            string[] segments = pattern.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            return !segments.Any(segment => segment == "..");
        }
    }
}
