namespace confuscsharpnator.Core.Abstractions
{
    /// <summary>
    /// Defines a service for selecting additional non-C# files from a target solution directory
    /// that should be copied alongside the obfuscated output.
    /// </summary>
    public interface IAdditionalFileSelector
    {
        /// <summary>
        /// Selects additional files to copy from the specified target solution root directory
        /// based on an optional <c>confuscsharpnator.copy</c> configuration file.
        /// </summary>
        /// <param name="solutionRootPath">
        /// The absolute path to the root directory of the target solution (where the <c>.sln</c> or <c>.slnx</c> file resides).
        /// </param>
        /// <returns>
        /// A read-only list of relative file paths (relative to <paramref name="solutionRootPath"/>)
        /// representing the additional files to copy, or an empty list if no configuration file is present.
        /// </returns>
        IReadOnlyList<string> SelectAdditionalFiles(string solutionRootPath);
    }
}
