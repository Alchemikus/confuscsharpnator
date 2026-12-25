namespace confuscsharpnator.Core.Models
{
    /// <summary>
    /// Represents MSBuild metadata extracted from a <c>.csproj</c> file relevant to publishing.
    /// </summary>
    /// <param name="TargetFrameworks">The list of declared target framework monikers (TFMs).</param>
    /// <param name="ExplicitSelfContained">
    /// The explicit <c>&lt;SelfContained&gt;</c> value if set in the project file; otherwise, <see langword="null"/>.
    /// </param>
    public sealed record ProjectPublishMetadata(
        IReadOnlyList<string> TargetFrameworks,
        bool? ExplicitSelfContained);

    /// <summary>
    /// Represents the validation and Runtime Identifier (RID) resolution result for a single Target Framework Moniker (TFM).
    /// </summary>
    /// <param name="IsSupported">Whether the TFM is supported for single-file publishing (minimum .NET 6.0, non-mobile).</param>
    /// <param name="TargetFramework">The normalized TFM string.</param>
    /// <param name="RuntimeIdentifier">The selected Runtime Identifier (RID) when supported; otherwise, <see langword="null"/>.</param>
    /// <param name="EnableWindowsTargeting">Whether <c>EnableWindowsTargeting=true</c> must be passed (Windows TFM on non-Windows host).</param>
    /// <param name="UnsupportedReason">A localized explanation when <paramref name="IsSupported"/> is <see langword="false"/>.</param>
    public sealed record PublishTargetResolution(
        bool IsSupported,
        string TargetFramework,
        string? RuntimeIdentifier,
        bool EnableWindowsTargeting,
        string? UnsupportedReason);
}
