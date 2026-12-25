using System.ComponentModel;
using System.Diagnostics;
using confuscsharpnator.Core.Abstractions;

namespace confuscsharpnator.Core.Infrastructure
{
    /// <summary>
    /// Executes external OS processes asynchronously while capturing stdout and stderr concurrently
    /// to prevent pipe deadlocks.
    /// </summary>
    public sealed class ProcessRunner : IProcessRunner
    {
        /// <inheritdoc />
        public async Task<(int ExitCode, string StandardOutput, string StandardError)> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                throw new ArgumentException("Nazwa pliku wykonywalnego nie może być pusta.", nameof(fileName));
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = new Process { StartInfo = startInfo };

            try
            {
                if (!process.Start())
                {
                    throw new InvalidOperationException($"Nie udało się uruchomić procesu '{fileName}'.");
                }
            }
            catch (Win32Exception ex)
            {
                throw new InvalidOperationException(
                    $"Nie znaleziono narzędzia '{fileName}' w zmiennej środowiskowej PATH. Upewnij się, że wymagane SDK jest zainstalowane.",
                    ex);
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            await process.WaitForExitAsync(cancellationToken);

            return (process.ExitCode, await stdoutTask, await stderrTask);
        }
    }
}
