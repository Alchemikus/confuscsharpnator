using confuscsharpnator.Core.Abstractions;

namespace confuscsharpnator.Core.Infrastructure
{
    /// <summary>
    /// Traverses a directory tree safely, pruning excluded directories and directory reparse points
    /// while enforcing root boundary checks.
    /// </summary>
    public class SafeFileEnumerator : ISafeFileEnumerator
    {
        private readonly PathValidator _pathValidator;

        /// <summary>
        /// Initializes a new instance of the <see cref="SafeFileEnumerator"/> class.
        /// </summary>
        /// <param name="pathValidator">The validator used to ensure enumerated paths stay within the root directory.</param>
        public SafeFileEnumerator(PathValidator pathValidator)
        {
            _pathValidator = pathValidator ?? throw new ArgumentNullException(nameof(pathValidator));
        }

        /// <inheritdoc />
        public IEnumerable<string> EnumerateFiles(string rootPath, IReadOnlySet<string> excludedDirectoryNames)
        {
            string normalizedRoot = Path.GetFullPath(rootPath);
            var pendingDirectories = new Stack<string>();
            pendingDirectories.Push(normalizedRoot);

            while (pendingDirectories.Count > 0)
            {
                string currentDirectory = pendingDirectories.Pop();

                foreach (string filePath in Directory.EnumerateFiles(currentDirectory))
                {
                    if (_pathValidator.IsPathWithinRoot(normalizedRoot, filePath))
                    {
                        yield return filePath;
                    }
                }

                foreach (string subDirectory in Directory.EnumerateDirectories(currentDirectory))
                {
                    string directoryName = Path.GetFileName(subDirectory);
                    if (excludedDirectoryNames.Contains(directoryName))
                    {
                        continue;
                    }

                    // Skip directory symlinks/junctions to prevent escaping rootPath.
                    var attributes = File.GetAttributes(subDirectory);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    if (_pathValidator.IsPathWithinRoot(normalizedRoot, subDirectory))
                    {
                        pendingDirectories.Push(subDirectory);
                    }
                }
            }
        }
    }
}
