using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;

namespace confuscsharpnator.Core.Abstractions
{
    /// <summary>
    /// Defines the shared state contract passed through obfuscation steps during a single obfuscation run,
    /// enabling cross-pass data sharing, document eligibility checks, and thread-safe warning collection.
    /// </summary>
    public interface IObfuscationContext
    {
        /// <summary>
        /// Gets a thread-safe dictionary mapping original symbol names to their newly generated obfuscated names.
        /// </summary>
        ConcurrentDictionary<string, string> RenamedSymbols { get; }

        /// <summary>
        /// Gets a value indicating whether any non-blocking warnings have been recorded during the obfuscation run.
        /// </summary>
        bool HasWarnings { get; }

        /// <summary>
        /// Determines whether the specified Roslyn document is eligible for obfuscation.
        /// Returns <see langword="false"/> for NuGet package content files, build artifacts (<c>bin/</c>, <c>obj/</c>),
        /// and in-memory generated documents.
        /// </summary>
        /// <param name="document">The Roslyn document to evaluate.</param>
        /// <returns><see langword="true"/> if obfuscation passes may modify <paramref name="document"/>; otherwise, <see langword="false"/>.</returns>
        bool ShouldObfuscateDocument(Document document);

        /// <summary>
        /// Records a non-blocking warning associated with a specific obfuscation pass.
        /// </summary>
        /// <param name="passName">The display name or identifier of the pass reporting the warning.</param>
        /// <param name="message">The warning message to display to the user.</param>
        void AddWarning(string passName, string message);

        /// <summary>
        /// Returns a snapshot of all recorded warnings grouped by pass name.
        /// </summary>
        /// <returns>A read-only dictionary mapping each pass name to a read-only list of warning messages.</returns>
        IReadOnlyDictionary<string, IReadOnlyList<string>> GetGroupedWarnings();
    }
}
