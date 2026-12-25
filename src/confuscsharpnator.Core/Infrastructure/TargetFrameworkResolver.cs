using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using confuscsharpnator.Core.Models;

namespace confuscsharpnator.Core.Infrastructure
{
    /// <summary>
    /// Validates Target Framework Monikers (TFMs) against minimum .NET 6.0 and desktop/server platform requirements,
    /// and resolves the appropriate Runtime Identifier (RID) for single-file publishing.
    /// </summary>
    public sealed partial class TargetFrameworkResolver
    {
        private const int MinimumSupportedDotNetMajorVersion = 6;

        private static readonly HashSet<string> UnsupportedMobilePlatforms = new(StringComparer.OrdinalIgnoreCase)
        {
            "android",
            "ios",
            "maccatalyst",
            "tvos",
            "tizen",
            "browser"
        };

        /// <summary>
        /// Validates the given TFM and resolves its target RID and Windows targeting requirement.
        /// </summary>
        /// <param name="targetFramework">The TFM string (e.g., <c>net8.0</c>, <c>net10.0-windows</c>).</param>
        /// <returns>A <see cref="PublishTargetResolution"/> describing whether the TFM is supported and which RID to use.</returns>
        public PublishTargetResolution Resolve(string targetFramework)
        {
            if (string.IsNullOrWhiteSpace(targetFramework))
            {
                return Unsupported(string.Empty, "Pusty identyfikator TFM (TargetFramework).");
            }

            string tfm = targetFramework.Trim();

            if (tfm.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase))
            {
                return Unsupported(tfm, $"TFM '{tfm}' dotyczy biblioteki .NET Standard i nie obsługuje pakowania pojedynczego pliku.");
            }

            if (tfm.StartsWith("netcoreapp", StringComparison.OrdinalIgnoreCase))
            {
                return Unsupported(tfm, $"TFM '{tfm}' (.NET Core) jest starszy niż minimalna wymagana wersja .NET {MinimumSupportedDotNetMajorVersion}.0.");
            }

            if (LegacyNetFrameworkRegex().IsMatch(tfm))
            {
                return Unsupported(tfm, $"TFM '{tfm}' (.NET Framework) jest starszy niż minimalna wymagana wersja .NET {MinimumSupportedDotNetMajorVersion}.0.");
            }

            Match match = ModernNetTfmRegex().Match(tfm);
            if (!match.Success)
            {
                return Unsupported(tfm, $"Nierozpoznany lub nieobsługiwany TFM '{tfm}'.");
            }

            int majorVersion = int.Parse(match.Groups["major"].Value);
            if (majorVersion < MinimumSupportedDotNetMajorVersion)
            {
                return Unsupported(tfm, $"TFM '{tfm}' jest poniżej minimalnej wymaganej wersji .NET {MinimumSupportedDotNetMajorVersion}.0 (kompresja pojedynczego pliku nie jest wspierana).");
            }

            return ResolvePlatformRid(tfm, match.Groups["platform"].Value);
        }

        private static PublishTargetResolution ResolvePlatformRid(string tfm, string platform)
        {
            if (string.IsNullOrEmpty(platform))
            {
                return new PublishTargetResolution(true, tfm, GetCurrentHostRid(), false, null);
            }

            if (UnsupportedMobilePlatforms.Contains(platform))
            {
                return Unsupported(tfm, $"TFM '{tfm}' dotyczy platformy mobilnej/nieobsługiwanej ('{platform}') i został pominięty.");
            }

            if (platform.Equals("windows", StringComparison.OrdinalIgnoreCase))
            {
                return new PublishTargetResolution(true, tfm, GetWindowsRid(), !OperatingSystem.IsWindows(), null);
            }

            if (platform.Equals("macos", StringComparison.OrdinalIgnoreCase))
            {
                string macRid = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
                return new PublishTargetResolution(true, tfm, macRid, false, null);
            }

            if (platform.Equals("linux", StringComparison.OrdinalIgnoreCase))
            {
                string linuxRid = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";
                return new PublishTargetResolution(true, tfm, linuxRid, false, null);
            }

            return Unsupported(tfm, $"TFM '{tfm}' dotyczy nieobsługiwanej platformy docelowej ('{platform}').");
        }

        private static PublishTargetResolution Unsupported(string tfm, string reason) =>
            new(IsSupported: false, TargetFramework: tfm, RuntimeIdentifier: null, EnableWindowsTargeting: false, UnsupportedReason: reason);

        private static string GetCurrentHostRid()
        {
            string arch = RuntimeInformation.OSArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                Architecture.X86 => "x86",
                Architecture.Arm => "arm",
                _ => "x64"
            };

            if (OperatingSystem.IsWindows()) return $"win-{arch}";
            if (OperatingSystem.IsMacOS()) return $"osx-{arch}";
            return $"linux-{arch}";
        }

        private static string GetWindowsRid() =>
            RuntimeInformation.OSArchitecture switch
            {
                Architecture.Arm64 => "win-arm64",
                Architecture.X86 => "win-x86",
                _ => "win-x64"
            };

        [GeneratedRegex(@"^net\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex LegacyNetFrameworkRegex();

        [GeneratedRegex(@"^net(?<major>\d+)\.(?<minor>\d+)(?:-(?<platform>[a-zA-Z]+)(?<platformVer>[\d.]*))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex ModernNetTfmRegex();
    }
}
