namespace confuscsharpnator.Core.Abstractions
{
    /// <summary>
    /// Defines the main orchestration service for loading, obfuscating, and saving a C# solution.
    /// </summary>
    public interface IObfuscationService : IDisposable
    {
        /// <summary>
        /// Asynchronously loads the target C# solution from disk.
        /// </summary>
        /// <param name="solutionFilePath">The absolute path to the <c>.sln</c> or <c>.slnx</c> file.</param>
        Task InitializeAsync(string solutionFilePath);

        /// <summary>
        /// Executes the selected obfuscation steps on the loaded solution.
        /// </summary>
        /// <param name="selectedStepNames">The names of the obfuscation steps selected by the user.</param>
        void Obfuscate(IEnumerable<string> selectedStepNames);

        /// <summary>
        /// Asynchronously writes the obfuscated solution and executes any selected post-save steps.
        /// </summary>
        /// <param name="targetDirectoryPath">The absolute path to the output directory.</param>
        Task SaveAsync(string targetDirectoryPath);

        /// <summary>
        /// Returns all non-blocking warnings collected during the current obfuscation run, grouped by pass name.
        /// </summary>
        /// <returns>A read-only dictionary mapping each pass name to its recorded warning messages.</returns>
        IReadOnlyDictionary<string, IReadOnlyList<string>> GetWarnings();
    }
}
