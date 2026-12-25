using confuscsharpnator.Core.Abstractions;

namespace confuscsharpnator.Core.Workers
{
    /// <summary>
    /// Builds <c>dotnet publish</c> arguments for single-file packing and compression
    /// and delegates process execution to <see cref="IProcessRunner"/>.
    /// </summary>
    public sealed class DotNetPublishWorker : IDotNetPublishWorker
    {
        private readonly IProcessRunner _processRunner;

        /// <summary>
        /// Initializes a new instance of the <see cref="DotNetPublishWorker"/> class.
        /// </summary>
        /// <param name="processRunner">The process runner used to invoke the <c>dotnet</c> CLI.</param>
        public DotNetPublishWorker(IProcessRunner processRunner)
        {
            _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        }

        /// <inheritdoc />
        public async Task PublishAsync(
            string projectFilePath,
            string targetFramework,
            string runtimeIdentifier,
            string outputDirectory,
            bool selfContained,
            bool enableCompression,
            bool enableWindowsTargeting,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(projectFilePath))
                throw new ArgumentException("Ścieżka pliku projektu nie może być pusta.", nameof(projectFilePath));
            if (string.IsNullOrWhiteSpace(outputDirectory))
                throw new ArgumentException("Ścieżka katalogu wyjściowego nie może być pusta.", nameof(outputDirectory));

            Directory.CreateDirectory(outputDirectory);

            var arguments = BuildPublishArguments(
                projectFilePath,
                targetFramework,
                runtimeIdentifier,
                outputDirectory,
                selfContained,
                enableCompression,
                enableWindowsTargeting);

            var (exitCode, standardOutput, standardError) = await _processRunner.RunAsync(
                "dotnet",
                arguments,
                Path.GetDirectoryName(projectFilePath),
                cancellationToken);

            if (exitCode != 0)
            {
                string diagnostics = CombineDiagnostics(standardOutput, standardError);
                string projectName = Path.GetFileNameWithoutExtension(projectFilePath);

                throw new InvalidOperationException(
                    $"Publikacja projektu '{projectName}' ({targetFramework}, {runtimeIdentifier}) zakończyła się błędem (kod wyjścia: {exitCode})." +
                    (string.IsNullOrWhiteSpace(diagnostics) ? string.Empty : $"{Environment.NewLine}{Environment.NewLine}{diagnostics}"));
            }
        }

        private static List<string> BuildPublishArguments(
            string projectFilePath,
            string targetFramework,
            string runtimeIdentifier,
            string outputDirectory,
            bool selfContained,
            bool enableCompression,
            bool enableWindowsTargeting)
        {
            var arguments = new List<string>
            {
                "publish",
                projectFilePath,
                "-c", "Release",
                "-f", targetFramework,
                "-r", runtimeIdentifier,
                "-o", outputDirectory,
                "-nr:false",
                "--self-contained", selfContained ? "true" : "false",
                "-p:PublishSingleFile=true",
                $"-p:EnableCompressionInSingleFile={(enableCompression ? "true" : "false")}"
            };

            if (enableWindowsTargeting)
            {
                arguments.Add("-p:EnableWindowsTargeting=true");
            }

            return arguments;
        }

        private static string CombineDiagnostics(string stdout, string stderr)
        {
            var parts = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(stdout)) parts.Add(stdout.Trim());
            if (!string.IsNullOrWhiteSpace(stderr)) parts.Add(stderr.Trim());
            return string.Join(Environment.NewLine, parts);
        }
    }
}
