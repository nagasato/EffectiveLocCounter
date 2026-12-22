using System.Text.RegularExpressions;

namespace EffectiveLocCounter.Core.IO;

/// <summary>
/// 簡易グロブパターン（* および ?）の大文字小文字を区別しないマッチャー。
/// </summary>
public static class GlobMatcher
{
    public static bool IsMatch(string input, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        var trimmed = pattern.Trim();
        var regexPattern = "^" + Regex.Escape(trimmed)
            .Replace("\\*", ".*")
            .Replace("\\?", ".") + "$";

        return Regex.IsMatch(input, regexPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static bool MatchesAny(string fileName, string relativePath, IReadOnlyList<string> patterns)
    {
        if (patterns.Count == 0)
        {
            return false;
        }

        var normalizedRelative = relativePath.Replace('\\', '/');
        foreach (var raw in patterns)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var pattern = raw.Trim().Replace('\\', '/');

            if (pattern.Contains('/'))
            {
                if (IsMatch(normalizedRelative, pattern))
                {
                    return true;
                }
            }
            else
            {
                if (IsMatch(fileName, pattern))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
