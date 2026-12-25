namespace confuscsharpnator.Core.Abstractions
{
    /// <summary>
    /// Defines safe file enumeration within a root directory, excluding specified directory names
    /// and avoiding directory reparse points.
    /// </summary>
    public interface ISafeFileEnumerator
    {
        /// <summary>
        /// Enumerates all files under <paramref name="rootPath"/> while pruning excluded directories
        /// and verifying that all traversed paths remain within <paramref name="rootPath"/>.
        /// </summary>
        /// <param name="rootPath">The absolute path to the root directory to traverse.</param>
        /// <param name="excludedDirectoryNames">A set of directory names to skip during traversal.</param>
        /// <returns>An enumerable of full file paths contained within <paramref name="rootPath"/>.</returns>
        IEnumerable<string> EnumerateFiles(string rootPath, IReadOnlySet<string> excludedDirectoryNames);
    }
}
