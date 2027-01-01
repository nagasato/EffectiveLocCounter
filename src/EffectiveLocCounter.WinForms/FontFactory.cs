using System.Drawing.Text;
using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.WinForms;

/// <summary>
/// インストール済みフォントの取得と、フォールバック付きの安全な <see cref="Font"/> 生成ファクトリ。
/// </summary>
internal static class FontFactory
{
    private static readonly object CacheLock = new();
    private static readonly string CachedDefaultUiFamilyName = ResolveDefaultUiFamilyNameOnce();
    private static readonly string CachedGenericMonospaceFamilyName = ResolveGenericMonospaceFamilyNameOnce();
    private static IReadOnlyList<string>? _cachedInstalledFamilies;

    public static IReadOnlyList<string> GetInstalledFontFamilyNames()
    {
        if (_cachedInstalledFamilies is not null)
        {
            return _cachedInstalledFamilies;
        }

        lock (CacheLock)
        {
            if (_cachedInstalledFamilies is not null)
            {
                return _cachedInstalledFamilies;
            }

            using var collection = new InstalledFontCollection();
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var family in collection.Families)
            {
                if (!string.IsNullOrWhiteSpace(family.Name))
                {
                    names.Add(family.Name);
                }
                family.Dispose();
            }

            _cachedInstalledFamilies = names.ToArray();
            return _cachedInstalledFamilies;
        }
    }

    public static string ResolveDisplayFamilyName(FontSetting setting, FontTargetKind kind)
    {
        var installed = GetInstalledFontFamilyNames();
        var fallbackChain = FontSettingsHelper.GetFallbackChain(kind);
        var finalFallback = GetFinalFallbackFamilyName(kind);
        return FontSettingsHelper.ResolveInstalledFamily(setting.FamilyName, installed, fallbackChain, finalFallback);
    }

    public static Font CreateFont(
        FontSetting setting,
        FontTargetKind kind,
        bool forceBold = false,
        float? sizeOverride = null)
    {
        var size = sizeOverride.HasValue
            ? Math.Max(6.0f, sizeOverride.Value)
            : FontSettingsHelper.NormalizeSize(setting.Size, kind);

        var requestedStyle = FontStyle.Regular;
        if (setting.Bold || forceBold)
        {
            requestedStyle |= FontStyle.Bold;
        }
        if (setting.Italic)
        {
            requestedStyle |= FontStyle.Italic;
        }

        var resolvedName = ResolveDisplayFamilyName(setting, kind);
        using var family = TryCreateFontFamily(resolvedName, kind);
        var availableStyle = ResolveAvailableStyle(family, requestedStyle);
        return new Font(family, size, availableStyle, GraphicsUnit.Point);
    }

    public static bool ShouldReplaceFont(Font? current, Font candidate)
        => current is null || !current.Equals(candidate);

    public static void DisposeIfUnused(Font? oldFont, Control control)
    {
        if (oldFont is null)
        {
            return;
        }

        if (!control.IsDisposed && ReferenceEquals(control.Font, oldFont))
        {
            return;
        }

        oldFont.Dispose();
    }

    public static void DisposeIfUnused(Font? oldFont, IEnumerable<Control> controls)
    {
        if (oldFont is null)
        {
            return;
        }

        foreach (var control in controls)
        {
            if (!control.IsDisposed && ReferenceEquals(control.Font, oldFont))
            {
                return;
            }
        }

        oldFont.Dispose();
    }

    private static string ResolveDefaultUiFamilyNameOnce()
    {
        using var defaultFont = SystemFonts.DefaultFont;
        return defaultFont.Name;
    }

    private static string ResolveGenericMonospaceFamilyNameOnce()
    {
        using var monoFamily = FontFamily.GenericMonospace;
        return monoFamily.Name;
    }

    private static string GetFinalFallbackFamilyName(FontTargetKind kind) =>
        kind == FontTargetKind.CodePreview
            ? CachedGenericMonospaceFamilyName
            : CachedDefaultUiFamilyName;

    private static FontFamily TryCreateFontFamily(string familyName, FontTargetKind kind)
    {
        try
        {
            return new FontFamily(familyName);
        }
        catch (ArgumentException)
        {
            try
            {
                return new FontFamily(GetFinalFallbackFamilyName(kind));
            }
            catch (ArgumentException)
            {
                return kind == FontTargetKind.CodePreview
                    ? FontFamily.GenericMonospace
                    : FontFamily.GenericSansSerif;
            }
        }
    }

    private static FontStyle ResolveAvailableStyle(FontFamily family, FontStyle requestedStyle)
    {
        FontStyle[] candidates =
        [
            requestedStyle,
            requestedStyle & ~FontStyle.Italic,
            requestedStyle & ~FontStyle.Bold,
            FontStyle.Regular,
            FontStyle.Bold,
            FontStyle.Italic,
            FontStyle.Bold | FontStyle.Italic
        ];

        foreach (var style in candidates)
        {
            if (family.IsStyleAvailable(style))
            {
                return style;
            }
        }

        return FontStyle.Regular;
    }
}
