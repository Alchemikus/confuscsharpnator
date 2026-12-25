using confuscsharpnator.Core.Abstractions;

namespace confuscsharpnator.Core.Infrastructure
{
    /// <summary>
    /// Provides physical file system operations for the obfuscator,
    /// executing file writes and binary copies concurrently for maximum I/O performance.
    /// </summary>
    public class FileWriter : IFileWriter
    {
        /// <summary>
        /// Asynchronously and concurrently writes a collection of text files to the specified directory.
        /// </summary>
        /// <param name="targetDirectoryPath">The absolute path to the root output directory.</param>
        /// <param name="files">A dictionary where the key is the relative file path and the value is the text content.</param>
        /// <returns>A task that represents the asynchronous write operation.</returns>
        public async Task WriteAllFilesAsync(string targetDirectoryPath, Dictionary<string, string> files)
        {
            var writeTasks = files.Select(async kvp =>
            {
                string relativePath = kvp.Key;
                string content = kvp.Value;

                string fullPath = Path.Combine(targetDirectoryPath, relativePath);
                string directory = Path.GetDirectoryName(fullPath)!;

                Directory.CreateDirectory(directory);

                await File.WriteAllTextAsync(fullPath, content);
            });

            await Task.WhenAll(writeTasks);
        }

        /// <summary>
        /// Asynchronously and concurrently copies files in binary 1:1 mode from the source root directory
        /// to the target directory, preserving relative paths without altering file encoding.
        /// </summary>
        /// <param name="sourceRootDirectoryPath">The absolute path to the source root directory.</param>
        /// <param name="targetDirectoryPath">The absolute path to the root output directory.</param>
        /// <param name="relativeFilePaths">The collection of relative file paths to copy.</param>
        /// <returns>A task that represents the asynchronous copy operation.</returns>
        public async Task CopyFilesAsync(string sourceRootDirectoryPath, string targetDirectoryPath, IEnumerable<string> relativeFilePaths)
        {
            StringComparison pathComparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            var copyTasks = relativeFilePaths.Select(async relativePath =>
            {
                string sourceFullPath = Path.GetFullPath(Path.Combine(sourceRootDirectoryPath, relativePath));
                string targetFullPath = Path.GetFullPath(Path.Combine(targetDirectoryPath, relativePath));

                // When obfuscating in place (source == target), the file is already at its destination;
                // opening both read and write streams on the same path would fail with IOException or truncate it.
                if (sourceFullPath.Equals(targetFullPath, pathComparison))
                {
                    return;
                }

                string targetDirectory = Path.GetDirectoryName(targetFullPath)!;

                Directory.CreateDirectory(targetDirectory);

                await using var sourceStream = new FileStream(
                    sourceFullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                await using var targetStream = new FileStream(
                    targetFullPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                await sourceStream.CopyToAsync(targetStream);
            });

            await Task.WhenAll(copyTasks);
        }
    }
}
