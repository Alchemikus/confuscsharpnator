namespace confuscsharpnator.Core.Abstractions
{
    /// <summary>
    /// Defines an external OS process execution boundary with captured standard output and error streams.
    /// </summary>
    public interface IProcessRunner
    {
        /// <summary>
        /// Asynchronously executes an external process and returns its exit code and captured streams.
        /// </summary>
        /// <param name="fileName">The executable name or path (e.g., <c>"dotnet"</c>).</param>
        /// <param name="arguments">The argument list passed safely without shell interpolation.</param>
        /// <param name="workingDirectory">The optional working directory for the process.</param>
        /// <param name="cancellationToken">A token to observe while waiting for the process to exit.</param>
        /// <returns>A tuple containing the exit code, standard output, and standard error text.</returns>
        Task<(int ExitCode, string StandardOutput, string StandardError)> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default);
    }
}
