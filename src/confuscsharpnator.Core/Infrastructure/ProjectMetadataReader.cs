using System.Text.Json;
using System.Xml.Linq;
using confuscsharpnator.Core.Abstractions;
using confuscsharpnator.Core.Models;

namespace confuscsharpnator.Core.Infrastructure
{
    /// <summary>
    /// Reads publish-relevant MSBuild properties (<c>TargetFramework</c>, <c>TargetFrameworks</c>, and <c>SelfContained</c>)
    /// from a <c>.csproj</c> file via <c>dotnet msbuild -getProperty</c> with an XML fallback.
    /// </summary>
    public sealed class ProjectMetadataReader
    {
        private readonly IProcessRunner _processRunner;

        /// <summary>
        /// Initializes a new instance of the <see cref="ProjectMetadataReader"/> class.
        /// </summary>
        /// <param name="processRunner">The process runner used to invoke <c>dotnet msbuild</c>.</param>
        public ProjectMetadataReader(IProcessRunner processRunner)
        {
            _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        }

        /// <summary>
        /// Asynchronously reads target frameworks and explicit <c>SelfContained</c> configuration from a <c>.csproj</c> file.
        /// </summary>
        /// <param name="csprojFilePath">The absolute path to the <c>.csproj</c> file.</param>
        /// <param name="cancellationToken">A token to cancel the operation.</param>
        /// <returns>The extracted <see cref="ProjectPublishMetadata"/>.</returns>
        public async Task<ProjectPublishMetadata> ReadAsync(
            string csprojFilePath,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(csprojFilePath) || !File.Exists(csprojFilePath))
            {
                throw new ArgumentException("Nieprawidłowa ścieżka pliku projektu (.csproj).", nameof(csprojFilePath));
            }

            var msbuildResult = await TryReadViaMsBuildAsync(csprojFilePath, cancellationToken);
            return msbuildResult ?? ReadViaXml(csprojFilePath);
        }

        private async Task<ProjectPublishMetadata?> TryReadViaMsBuildAsync(
            string csprojFilePath,
            CancellationToken cancellationToken)
        {
            var arguments = new[]
            {
                "msbuild",
                csprojFilePath,
                "-nologo",
                "-nr:false",
                "-getProperty:TargetFramework",
                "-getProperty:TargetFrameworks",
                "-getProperty:SelfContained"
            };

            var result = await _processRunner.RunAsync(
                "dotnet",
                arguments,
                Path.GetDirectoryName(csprojFilePath),
                cancellationToken);

            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                return null;
            }

            return TryParseMsBuildJson(result.StandardOutput);
        }

        private static ProjectPublishMetadata? TryParseMsBuildJson(string stdout)
        {
            int firstBrace = stdout.IndexOf('{');
            int lastBrace = stdout.LastIndexOf('}');
            if (firstBrace < 0 || lastBrace <= firstBrace)
            {
                return null;
            }

            try
            {
                using JsonDocument document = JsonDocument.Parse(stdout[firstBrace..(lastBrace + 1)]);
                if (!document.RootElement.TryGetProperty("Properties", out JsonElement properties))
                {
                    return null;
                }

                string singleTfm = GetJsonString(properties, "TargetFramework");
                string multiTfm = GetJsonString(properties, "TargetFrameworks");
                string selfContainedRaw = GetJsonString(properties, "SelfContained");

                bool? explicitSelfContained = bool.TryParse(selfContainedRaw.Trim(), out bool parsedSc)
                    ? parsedSc
                    : null;

                return new ProjectPublishMetadata(ParseTargetFrameworks(singleTfm, multiTfm), explicitSelfContained);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static ProjectPublishMetadata ReadViaXml(string csprojFilePath)
        {
            XDocument doc = XDocument.Load(csprojFilePath);
            var propertyGroups = doc.Root?.Elements().Where(e => e.Name.LocalName == "PropertyGroup") ?? [];

            string singleTfm = string.Empty;
            string multiTfm = string.Empty;
            bool? explicitSelfContained = null;

            foreach (var element in propertyGroups.SelectMany(g => g.Elements()))
            {
                if (element.Name.LocalName == "TargetFrameworks" && !string.IsNullOrWhiteSpace(element.Value))
                {
                    multiTfm = element.Value;
                }
                else if (element.Name.LocalName == "TargetFramework" && !string.IsNullOrWhiteSpace(element.Value))
                {
                    singleTfm = element.Value;
                }
                else if (element.Name.LocalName == "SelfContained" && bool.TryParse(element.Value.Trim(), out bool parsed))
                {
                    explicitSelfContained = parsed;
                }
            }

            return new ProjectPublishMetadata(ParseTargetFrameworks(singleTfm, multiTfm), explicitSelfContained);
        }

        private static string GetJsonString(JsonElement element, string propertyName) =>
            element.TryGetProperty(propertyName, out var prop) ? prop.GetString() ?? string.Empty : string.Empty;

        private static IReadOnlyList<string> ParseTargetFrameworks(string singleTfm, string multiTfm)
        {
            string raw = !string.IsNullOrWhiteSpace(multiTfm) ? multiTfm : singleTfm;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return [];
            }

            return [.. raw
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)];
        }
    }
}
