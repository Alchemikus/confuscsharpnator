namespace confuscsharpnator.Core.Infrastructure
{
    /// <summary>
    /// Manages a unique temporary working directory (<c>{temp}/confuscsharpnator/{guid}</c>)
    /// and guarantees automatic recursive cleanup upon disposal unless explicitly preserved for debugging.
    /// </summary>
    public sealed class TemporaryDirectory : IDisposable
    {
        private bool _disposed;

        /// <summary>
        /// Gets the full path to the managed temporary directory.
        /// </summary>
        public string DirectoryPath { get; }

        /// <summary>
        /// Gets or sets a value indicating whether the temporary directory should be preserved on disk
        /// instead of deleted when this instance is disposed (useful for diagnostics on failure).
        /// </summary>
        public bool KeepOnDispose { get; set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="TemporaryDirectory"/> class and creates the directory on disk.
        /// </summary>
        /// <param name="keepOnDispose">
        /// If <see langword="true"/>, the directory will not be deleted when <see cref="Dispose"/> is called.
        /// </param>
        public TemporaryDirectory(bool keepOnDispose = false)
        {
            KeepOnDispose = keepOnDispose;
            DirectoryPath = Path.Combine(Path.GetTempPath(), "confuscsharpnator", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
        }

        /// <summary>
        /// Deletes the temporary directory recursively unless <see cref="KeepOnDispose"/> is <see langword="true"/>.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (KeepOnDispose || !Directory.Exists(DirectoryPath))
            {
                return;
            }

            try
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup: avoid masking an upstream exception if a file handle is still releasing.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort cleanup: ignore read-only/locked temp artifacts during disposal.
            }
        }
    }
}
