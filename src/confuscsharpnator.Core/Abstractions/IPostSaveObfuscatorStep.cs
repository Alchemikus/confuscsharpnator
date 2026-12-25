using confuscsharpnator.Shared;
using Microsoft.CodeAnalysis;

namespace confuscsharpnator.Core.Abstractions
{
    /// <summary>
    /// Defines a final post-save obfuscation step (such as packing and compression)
    /// that runs after the obfuscated solution has been written to a temporary working directory.
    /// </summary>
    public interface IPostSaveObfuscatorStep : IObfuscationFeatureInfo
    {
        /// <summary>
        /// Gets the execution priority for post-save steps.
        /// Steps are executed in ascending order of <see cref="ExecutionOrder"/>,
        /// with <see cref="IObfuscationFeatureInfo.Name"/> (ascending, case-insensitive) as a deterministic tie-breaker.
        /// </summary>
        uint ExecutionOrder { get; }

        /// <summary>
        /// Asynchronously processes the obfuscated solution written on disk in <paramref name="workingSolutionDirectory"/>
        /// and produces the final artifacts in <paramref name="outputDirectory"/>.
        /// </summary>
        /// <param name="solution">The mutated Roslyn <see cref="Solution"/> instance (for project metadata inspection).</param>
        /// <param name="originalSolutionRootPath">The absolute root directory of the original input solution.</param>
        /// <param name="workingSolutionDirectory">The temporary directory containing the saved obfuscated solution and copied resources.</param>
        /// <param name="outputDirectory">The final target output directory requested by the user.</param>
        /// <param name="context">The shared obfuscation context used to record non-blocking warnings.</param>
        /// <param name="cancellationToken">A token to observe while waiting for the operation to complete.</param>
        /// <returns>A task representing the asynchronous post-save operation.</returns>
        Task ProcessAsync(
            Solution solution,
            string originalSolutionRootPath,
            string workingSolutionDirectory,
            string outputDirectory,
            IObfuscationContext context,
            CancellationToken cancellationToken = default);
    }
}
