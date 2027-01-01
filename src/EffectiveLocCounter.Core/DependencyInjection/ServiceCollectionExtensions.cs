using EffectiveLocCounter.Core.Analyzers;
using EffectiveLocCounter.Core.Analyzers.CSharp;
using EffectiveLocCounter.Core.IO;
using Microsoft.Extensions.DependencyInjection;

namespace EffectiveLocCounter.Core.DependencyInjection;

/// <summary>
/// EffectiveLocCounter.Core の DI 登録拡張メソッド。
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddEffectiveLocCounterCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<ISourceLineAnalyzer, CSharpLineAnalyzer>();
        services.AddSingleton<AnalyzerRegistry>();
        services.AddSingleton<TextEncodingDetector>();
        services.AddSingleton<DirectoryScanner>();
        services.AddSingleton<SettingsStore>();
        services.AddSingleton<TabularExporter>();

        return services;
    }
}
