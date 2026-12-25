using System.Collections.Concurrent;
using confuscsharpnator.Core.Abstractions;
using confuscsharpnator.Core.Infrastructure;
using Microsoft.CodeAnalysis;

namespace confuscsharpnator.Core.Models
{
    /// <summary>
    /// Holds the shared state and metadata during a single obfuscation run.
    /// Passed along to each obfuscation step to allow data sharing (e.g., mapping old names to new names),
    /// document eligibility filtering, and collecting non-blocking warnings.
    /// </summary>
    public class ObfuscationContext : IObfuscationContext
    {
        private static readonly SourceDocumentFilter DefaultDocumentFilter = new(new PathValidator());

        private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _warnings = new(StringComparer.OrdinalIgnoreCase);
        private readonly Func<Document, bool> _documentEligibilityPredicate;

        /// <summary>
        /// Initializes a new instance of the <see cref="ObfuscationContext"/> class.
        /// </summary>
        /// <param name="documentEligibilityPredicate">
        /// Optional predicate determining whether a Roslyn <see cref="Document"/> may be obfuscated.
        /// When omitted, defaults to <see cref="SourceDocumentFilter.ShouldProcessDocument"/>.
        /// </param>
        public ObfuscationContext(Func<Document, bool>? documentEligibilityPredicate = null)
        {
            _documentEligibilityPredicate = documentEligibilityPredicate
                ?? (doc => DefaultDocumentFilter.ShouldProcessDocument(doc));
        }

        /// <summary>
        /// A thread-safe dictionary that maps original symbol names to their newly generated obfuscated names.
        /// Useful for subsequent passes that need to know how a symbol was renamed.
        /// </summary>
        public ConcurrentDictionary<string, string> RenamedSymbols { get; } = new();

        /// <summary>
        /// Gets a value indicating whether any non-blocking warnings have been recorded during the obfuscation run.
        /// </summary>
        public bool HasWarnings => _warnings.Values.Any(queue => !queue.IsEmpty);

        /// <inheritdoc />
        public bool ShouldObfuscateDocument(Document document)
        {
            return document != null && _documentEligibilityPredicate(document);
        }

        /// <summary>
        /// Records a non-blocking warning associated with a specific obfuscation pass.
        /// Multiple warnings from the same pass are preserved in FIFO order.
        /// </summary>
        /// <param name="passName">The display name or identifier of the pass reporting the warning.</param>
        /// <param name="message">The warning message to display to the user.</param>
        /// <exception cref="ArgumentException">Thrown when <paramref name="passName"/> or <paramref name="message"/> is null or whitespace.</exception>
        public void AddWarning(string passName, string message)
        {
            if (string.IsNullOrWhiteSpace(passName))
                throw new ArgumentException("Nazwa kroku obfuskacji nie może być pusta.", nameof(passName));
            if (string.IsNullOrWhiteSpace(message))
                throw new ArgumentException("Treść ostrzeżenia nie może być pusta.", nameof(message));

            var queue = _warnings.GetOrAdd(passName, _ => new ConcurrentQueue<string>());
            queue.Enqueue(message);
        }

        /// <summary>
        /// Returns a snapshot of all recorded warnings grouped by pass name.
        /// </summary>
        /// <returns>
        /// A read-only dictionary mapping each pass name to a read-only list of warning messages.
        /// </returns>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> GetGroupedWarnings()
        {
            var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (var kvp in _warnings)
            {
                var messages = kvp.Value.ToArray();
                if (messages.Length > 0)
                {
                    result[kvp.Key] = messages;
                }
            }

            return result;
        }
    }
}
