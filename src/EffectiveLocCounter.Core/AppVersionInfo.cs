using System.Reflection;

namespace EffectiveLocCounter.Core;

/// <summary>
/// アセンブリ属性から表示用・詳細用のバージョン文字列を取得・整形するヘルパー。
/// </summary>
public static class AppVersionInfo
{
    public static string GetDisplayVersion(Assembly? assembly = null)
    {
        var target = assembly ?? typeof(AppVersionInfo).Assembly;
        var informational = target.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return FormatDisplayVersion(informational, target.GetName().Version);
    }

    public static string GetDetailedVersion(Assembly? assembly = null)
    {
        var target = assembly ?? typeof(AppVersionInfo).Assembly;
        var informational = target.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return FormatDetailedVersion(informational, target.GetName().Version);
    }

    public static string FormatDisplayVersion(string? informationalVersion, Version? fallbackAssemblyVersion = null)
    {
        if (!string.IsNullOrWhiteSpace(informationalVersion))
        {
            var trimmed = informationalVersion.Trim();
            var plusIndex = trimmed.IndexOf('+');
            var basePart = (plusIndex >= 0 ? trimmed[..plusIndex] : trimmed).Trim();
            if (basePart.Length > 0)
            {
                return basePart;
            }
        }

        return FormatFallbackVersion(fallbackAssemblyVersion);
    }

    public static string FormatDetailedVersion(string? informationalVersion, Version? fallbackAssemblyVersion = null)
    {
        if (!string.IsNullOrWhiteSpace(informationalVersion))
        {
            var trimmed = informationalVersion.Trim();
            var plusIndex = trimmed.IndexOf('+');
            if (plusIndex < 0)
            {
                return trimmed;
            }

            var basePart = trimmed[..plusIndex].Trim();
            if (basePart.Length == 0)
            {
                return FormatFallbackVersion(fallbackAssemblyVersion);
            }

            var metadata = trimmed[(plusIndex + 1)..].Trim();
            if (metadata.Length == 0)
            {
                return basePart;
            }

            if (metadata.Length >= 8 && IsAllAsciiHexDigits(metadata))
            {
                return $"{basePart}+{metadata[..7]}";
            }

            return $"{basePart}+{metadata}";
        }

        return FormatFallbackVersion(fallbackAssemblyVersion);
    }

    private static bool IsAllAsciiHexDigits(string value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private static string FormatFallbackVersion(Version? fallbackAssemblyVersion)
    {
        if (fallbackAssemblyVersion is null)
        {
            return "0.0.0";
        }

        var build = fallbackAssemblyVersion.Build >= 0 ? fallbackAssemblyVersion.Build : 0;
        return $"{fallbackAssemblyVersion.Major}.{fallbackAssemblyVersion.Minor}.{build}";
    }
}
