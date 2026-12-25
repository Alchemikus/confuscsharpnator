using confuscsharpnator.Core.Abstractions;
using Microsoft.CodeAnalysis;

namespace confuscsharpnator.Core.Extensions
{
    /// <summary>
    /// Extension methods for selecting obfuscatable source documents from Roslyn projects.
    /// </summary>
    public static class SolutionDocumentExtensions
    {
        /// <summary>
        /// Returns only the documents in <paramref name="project"/> that are eligible for obfuscation,
        /// excluding NuGet package content files, <c>bin/</c> and <c>obj/</c> build artifacts,
        /// and in-memory generated documents.
        /// </summary>
        /// <param name="project">The Roslyn project whose documents should be filtered.</param>
        /// <param name="context">The active obfuscation context providing document eligibility rules.</param>
        /// <returns>An enumerable of user-authored project documents eligible for obfuscation.</returns>
        public static IEnumerable<Document> GetObfuscatableDocuments(
            this Project project,
            IObfuscationContext context)
        {
            ArgumentNullException.ThrowIfNull(project);
            ArgumentNullException.ThrowIfNull(context);

            return project.Documents.Where(context.ShouldObfuscateDocument);
        }
    }
}
