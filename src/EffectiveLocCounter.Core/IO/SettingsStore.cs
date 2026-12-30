using System.Text.Json;
using EffectiveLocCounter.Core.Logging;
using EffectiveLocCounter.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EffectiveLocCounter.Core.IO;

/// <summary>
/// WinForms / CLI 共通の JSON 設定ファイルの読込・保存。
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly ILogger<SettingsStore> _logger;

    public SettingsStore(ILogger<SettingsStore>? logger = null)
    {
        _logger = logger ?? NullLogger<SettingsStore>.Instance;
    }

    public static string GetDefaultSettingsPath()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }
        return Path.Combine(baseDir, "EffectiveLocCounter", "settings.json");
    }

    public AppSettings LoadOrDefault(string? filePath = null)
    {
        var path = string.IsNullOrWhiteSpace(filePath) ? GetDefaultSettingsPath() : filePath;
        if (!File.Exists(path))
        {
            _logger.SettingsNotFoundUsingDefaults(path);
            return new AppSettings();
        }

        try
        {
            var json = File.ReadAllText(path);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
            _logger.SettingsLoaded(path);
            return Normalize(settings ?? new AppSettings());
        }
        catch (Exception ex)
        {
            _logger.SettingsLoadFailedUsingDefaults(path, ex);
            return new AppSettings();
        }
    }

    public AppSettings LoadStrict(string filePath)
    {
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"設定ファイルが見つかりません: {filePath}", filePath);
        }

        var json = File.ReadAllText(filePath);
        var settings = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions)
            ?? throw new InvalidDataException($"設定ファイルの形式が不正です: {filePath}");

        _logger.SettingsLoaded(filePath);
        return Normalize(settings);
    }

    public void Save(AppSettings settings, string? filePath = null)
    {
        var path = string.IsNullOrWhiteSpace(filePath) ? GetDefaultSettingsPath() : filePath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(settings, SerializerOptions);
        File.WriteAllText(path, json, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        _logger.SettingsSaved(path);
    }

    private static AppSettings Normalize(AppSettings settings)
    {
        settings.Rules ??= new RuleSettings();
        settings.Filters ??= new FilterSettings();
        settings.Export ??= new ExportSettings();
        settings.Filters.IgnoredDirectoryNames ??= [.. AnalysisOptions.DefaultIgnoredDirectoryNames];
        settings.Filters.IgnoredFilePatterns ??= [.. AnalysisOptions.DefaultIgnoredFilePatterns];
        settings.Filters.DiTypeSuffixes ??= [.. AnalysisOptions.DefaultDiTypeSuffixes];
        if (settings.Display is not null)
        {
            settings.Display.CodePreviewFont ??= FontSetting.CreateDefaultCodePreview();
            settings.Display.GridFont ??= FontSetting.CreateDefaultGrid();
            settings.Display.UiFont ??= FontSetting.CreateDefaultUi();
            settings.Display.CodePreviewFont.FamilyName ??= string.Empty;
            settings.Display.GridFont.FamilyName ??= string.Empty;
            settings.Display.UiFont.FamilyName ??= string.Empty;
        }
        return settings;
    }
}
