namespace confuscsharpnator.Core.Abstractions
{
    /// <summary>
    /// Defines a focused worker responsible for executing <c>dotnet publish</c> commands
    /// for single-file packing and compression.
    /// </summary>
    public interface IDotNetPublishWorker
    {
        /// <summary>
        /// Publishes a single target framework of a .NET project as a single-file executable.
        /// </summary>
        /// <param name="projectFilePath">The path to the staged obfuscated <c>.csproj</c> file.</param>
        /// <param name="targetFramework">The target framework moniker (TFM) to publish.</param>
        /// <param name="runtimeIdentifier">The target runtime identifier (RID).</param>
        /// <param name="outputDirectory">The destination output directory for the published artifacts.</param>
        /// <param name="selfContained">Whether to publish as self-contained (<c>true</c>) or framework-dependent (<c>false</c>).</param>
        /// <param name="enableCompression">Whether to enable single-file compression (<c>EnableCompressionInSingleFile</c>).</param>
        /// <param name="enableWindowsTargeting">Whether to pass <c>EnableWindowsTargeting=true</c>.</param>
        /// <param name="cancellationToken">A token to cancel the operation.</param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when <c>dotnet publish</c> fails with a non-zero exit code.
        /// </exception>
        Task PublishAsync(
            string projectFilePath,
            string targetFramework,
            string runtimeIdentifier,
            string outputDirectory,
            bool selfContained,
            bool enableCompression,
            bool enableWindowsTargeting,
            CancellationToken cancellationToken = default);
    }
}
