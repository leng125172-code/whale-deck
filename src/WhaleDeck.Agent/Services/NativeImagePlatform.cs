using System.Runtime.InteropServices;

namespace WhaleDeck.Agent.Services;

internal static class NativeImagePlatform
{
    internal static bool Matches(string? operatingSystem, string? architecture) =>
        OperatingSystem.IsLinux() && MatchesLinux(architecture, RuntimeInformation.OSArchitecture) &&
        string.Equals(operatingSystem, "linux", StringComparison.Ordinal);

    internal static bool MatchesLinux(string? imageArchitecture, Architecture hostArchitecture) =>
        (imageArchitecture, hostArchitecture) is ("amd64", Architecture.X64) or ("arm64", Architecture.Arm64);
}
