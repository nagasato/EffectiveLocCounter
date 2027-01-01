using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.WinForms;

/// <summary>
/// フォント設定の適用先区分。
/// </summary>
internal enum FontTargetKind
{
    CodePreview,
    Grid,
    Ui
}

/// <summary>
/// UI・GDI 非依存のフォント設定正規化・解決・レイアウト計算ヘルパー。
/// </summary>
internal static class FontSettingsHelper
{
    public const float CodePreviewMinSize = 6.0f;
    public const float CodePreviewMaxSize = 36.0f;
    public const float CodePreviewDefaultSize = 9.5f;
    public const float CodePreviewZoomStep = 0.5f;

    public const float GridMinSize = 6.0f;
    public const float GridMaxSize = 24.0f;
    public const float GridDefaultSize = 9.0f;

    public const float UiMinSize = 7.0f;
    public const float UiMaxSize = 18.0f;
    public const float UiDefaultSize = 9.0f;

    public const int GridHeaderHorizontalPadding = 38;
    public const int GridMaxAutoColumnWidth = 220;

    public static readonly IReadOnlyList<string> DefaultCodePreviewFamilies =
        ["Cascadia Mono", "Consolas", "BIZ UDGothic", "MS Gothic"];

    public static readonly IReadOnlyList<string> DefaultUiFamilies =
        ["Yu Gothic UI"];

    public static (float Min, float Max, float DefaultSize) GetSizeBounds(FontTargetKind kind) => kind switch
    {
        FontTargetKind.CodePreview => (CodePreviewMinSize, CodePreviewMaxSize, CodePreviewDefaultSize),
        FontTargetKind.Grid => (GridMinSize, GridMaxSize, GridDefaultSize),
        FontTargetKind.Ui => (UiMinSize, UiMaxSize, UiDefaultSize),
        _ => (UiMinSize, UiMaxSize, UiDefaultSize)
    };

    public static FontSetting CreateDefaultFontSetting(FontTargetKind kind) => kind switch
    {
        FontTargetKind.CodePreview => FontSetting.CreateDefaultCodePreview(),
        FontTargetKind.Grid => FontSetting.CreateDefaultGrid(),
        FontTargetKind.Ui => FontSetting.CreateDefaultUi(),
        _ => FontSetting.CreateDefaultUi()
    };

    public static IReadOnlyList<string> GetFallbackChain(FontTargetKind kind) => kind switch
    {
        FontTargetKind.CodePreview => DefaultCodePreviewFamilies,
        FontTargetKind.Grid => DefaultUiFamilies,
        FontTargetKind.Ui => DefaultUiFamilies,
        _ => DefaultUiFamilies
    };

    public static float NormalizeSize(float size, FontTargetKind kind)
    {
        var (min, max, defaultSize) = GetSizeBounds(kind);
        if (float.IsNaN(size) || float.IsInfinity(size) || size <= 0f)
        {
            return defaultSize;
        }

        var rounded = MathF.Round(size * 2f, MidpointRounding.AwayFromZero) / 2f;
        return Math.Clamp(rounded, min, max);
    }

    public static FontSetting NormalizeFontSetting(FontSetting? setting, FontTargetKind kind)
    {
        if (setting is null)
        {
            return CreateDefaultFontSetting(kind);
        }

        return new FontSetting
        {
            FamilyName = (setting.FamilyName ?? string.Empty).Trim(),
            Size = NormalizeSize(setting.Size, kind),
            Bold = setting.Bold,
            Italic = setting.Italic
        };
    }

    public static DisplaySettings NormalizeDisplaySettings(DisplaySettings? settings) => new()
    {
        CodePreviewFont = NormalizeFontSetting(settings?.CodePreviewFont, FontTargetKind.CodePreview),
        GridFont = NormalizeFontSetting(settings?.GridFont, FontTargetKind.Grid),
        UiFont = NormalizeFontSetting(settings?.UiFont, FontTargetKind.Ui)
    };

    public static DisplaySettings MergeImportedDisplaySettings(DisplaySettings current, DisplaySettings? imported)
        => imported is null
            ? NormalizeDisplaySettings(current)
            : NormalizeDisplaySettings(imported);

    public static string ResolveInstalledFamily(
        string? requestedFamily,
        IReadOnlyCollection<string> installedFamilies,
        IReadOnlyList<string> fallbackChain,
        string finalFallback)
    {
        if (!string.IsNullOrWhiteSpace(requestedFamily))
        {
            var matched = FindInstalledFamily(requestedFamily.Trim(), installedFamilies);
            if (matched is not null)
            {
                return matched;
            }
        }

        foreach (var candidate in fallbackChain)
        {
            var matched = FindInstalledFamily(candidate, installedFamilies);
            if (matched is not null)
            {
                return matched;
            }
        }

        return finalFallback;
    }

    private static string? FindInstalledFamily(string target, IReadOnlyCollection<string> installedFamilies)
    {
        foreach (var installed in installedFamilies)
        {
            if (string.Equals(installed, target, StringComparison.OrdinalIgnoreCase))
            {
                return installed;
            }
        }

        return null;
    }

    public static float ComputeZoomedCodePreviewSize(float currentSize, int deltaSteps)
    {
        var normalized = NormalizeSize(currentSize, FontTargetKind.CodePreview);
        var raw = normalized + (deltaSteps * CodePreviewZoomStep);
        var clamped = Math.Clamp(raw, CodePreviewMinSize, CodePreviewMaxSize);
        return NormalizeSize(clamped, FontTargetKind.CodePreview);
    }

    public static (int Steps, int NewRemainder) ConsumeZoomWheelDelta(
        int currentRemainder,
        int delta,
        int wheelDelta = 120)
    {
        if (delta == 0)
        {
            return (0, currentRemainder);
        }

        var unit = wheelDelta > 0 ? wheelDelta : 120;
        var accumulated = (currentRemainder != 0 && Math.Sign(currentRemainder) != Math.Sign(delta))
            ? (long)delta
            : (long)currentRemainder + delta;

        var steps = (int)(accumulated / unit);
        var newRemainder = (int)(accumulated % unit);
        return (steps, newRemainder);
    }

    public static float NormalizeFontDialogSize(float dialogSizeInPoints, FontTargetKind kind)
    {
        if (float.IsNaN(dialogSizeInPoints) || float.IsInfinity(dialogSizeInPoints) || dialogSizeInPoints <= 0f)
        {
            return NormalizeSize(dialogSizeInPoints, kind);
        }

        // 144 DPI 等で 0.5pt 刻みの値（例: 9.5pt）が誤差なく返る場合はそのまま保持する。
        // 96/120/192 DPI での整数ポイント量子化誤差では小数部が 0.5 にならないため、最近傍整数へ復元する。
        var fractional = dialogSizeInPoints - MathF.Floor(dialogSizeInPoints);
        if (MathF.Abs(fractional - 0.5f) < 0.01f)
        {
            return NormalizeSize(dialogSizeInPoints, kind);
        }

        var roundedPoint = MathF.Round(dialogSizeInPoints, MidpointRounding.AwayFromZero);
        return NormalizeSize(roundedPoint, kind);
    }

    public static FontSetting ResetCodePreviewSize(FontSetting current)
    {
        var normalized = NormalizeFontSetting(current, FontTargetKind.CodePreview);
        normalized.Size = CodePreviewDefaultSize;
        return normalized;
    }

    public static float ComputeBadgeFontSize(float codeFontSize)
    {
        var normalized = NormalizeSize(codeFontSize, FontTargetKind.CodePreview);
        var scaled = MathF.Round(normalized * 0.86f * 2f, MidpointRounding.AwayFromZero) / 2f;
        var upper = Math.Max(6.5f, normalized - 0.5f);
        var clamped = Math.Clamp(scaled, 6.5f, upper);
        return Math.Min(normalized, clamped);
    }

    public static float ComputeSummaryEffectiveFontSize(float uiFontSize)
        => NormalizeSize(uiFontSize, FontTargetKind.Ui) + 0.5f;

    public static int ComputeGridRowHeight(int fontHeight)
        => Math.Max(22, fontHeight + 8);

    public static int ComputeGridColumnWidth(int baseWidth, int measuredHeaderTextWidth)
    {
        var required = Math.Max(0, measuredHeaderTextWidth) + GridHeaderHorizontalPadding;
        var clampedRequired = Math.Min(required, GridMaxAutoColumnWidth);
        return Math.Max(baseWidth, clampedRequired);
    }
}
