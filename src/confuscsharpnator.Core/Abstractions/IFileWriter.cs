namespace confuscsharpnator.Core.Abstractions
{
    /// <summary>
    /// Defines physical file system write and copy operations for the obfuscator output.
    /// </summary>
    public interface IFileWriter
    {
        /// <summary>
        /// Asynchronously and concurrently writes a collection of text files to the specified directory.
        /// </summary>
        /// <param name="targetDirectoryPath">The absolute path to the root output directory.</param>
        /// <param name="files">A dictionary where the key is the relative file path and the value is the text content.</param>
        /// <returns>A task that represents the asynchronous write operation.</returns>
        Task WriteAllFilesAsync(string targetDirectoryPath, Dictionary<string, string> files);

        /// <summary>
        /// Asynchronously and concurrently copies files in binary 1:1 mode from the source root directory
        /// to the target directory, preserving relative paths without altering file encoding.
        /// </summary>
        /// <param name="sourceRootDirectoryPath">The absolute path to the source root directory.</param>
        /// <param name="targetDirectoryPath">The absolute path to the root output directory.</param>
        /// <param name="relativeFilePaths">The collection of relative file paths to copy.</param>
        /// <returns>A task that represents the asynchronous copy operation.</returns>
        Task CopyFilesAsync(string sourceRootDirectoryPath, string targetDirectoryPath, IEnumerable<string> relativeFilePaths);
    }
}
