using EffectiveLocCounter.Core.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace EffectiveLocCounter.WinForms;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        var logDirectoryPath = GetDefaultLogDirectory();
        var logFilePath = Path.Combine(logDirectoryPath, "app-.log");
        string logLocationGuide;

        try
        {
            Log.Logger = WinFormsLoggingConfigurator
                .BuildLoggerConfiguration(
                    AppContext.BaseDirectory,
                    logFilePath,
                    out _,
                    out logLocationGuide,
                    configureAdditionalDefaultSinks: static cfg => cfg.WriteTo.Debug())
                .CreateLogger();
        }
        catch (Exception ex)
        {
            var settingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            MessageBox.Show(
                $"ログ設定の初期化に失敗しました。\nappsettings.json の内容を確認してください。\n\n設定ファイル:\n{settingsPath}\n\n詳細: {ex.Message}",
                "起動エラー",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        var startupFolder = ResolveStartupFolder(args);

        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(LogLevel.Trace);
            builder.AddSerilog(Log.Logger, dispose: false);
        });
        services.AddEffectiveLocCounterCore();
        services.AddSingleton(new StartupOptions(startupFolder));
        services.AddSingleton<IFormFactory, FormFactory>();
        services.AddTransient<ScanLifecycleCoordinator>();
        services.AddSingleton(sp => new UnhandledExceptionCoordinator(
            sp.GetRequiredService<ILogger<UnhandledExceptionCoordinator>>(),
            logLocationGuide,
            flushLogs: Log.CloseAndFlush,
            showErrorDialog: static (message, _) =>
                MessageBox.Show(message, "致命的エラー", MessageBoxButtons.OK, MessageBoxIcon.Error),
            exitProcess: Environment.Exit));

        ServiceProvider? provider = null;
        UnhandledExceptionCoordinator? exceptionCoordinator = null;

        ThreadExceptionEventHandler threadExceptionHandler = (_, e) =>
            exceptionCoordinator?.HandleFatalException(e.Exception, "Application.ThreadException");
        UnhandledExceptionEventHandler domainExceptionHandler = (_, e) =>
        {
            var ex = e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "不明な例外");
            exceptionCoordinator?.HandleFatalException(ex, "AppDomain.UnhandledException");
        };
        EventHandler<UnobservedTaskExceptionEventArgs> unobservedTaskHandler = (_, e) =>
        {
            exceptionCoordinator?.HandleUnobservedTaskException(e.Exception);
            e.SetObserved();
        };

        try
        {
            provider = services.BuildServiceProvider();
            exceptionCoordinator = provider.GetRequiredService<UnhandledExceptionCoordinator>();

            Application.ThreadException += threadExceptionHandler;
            AppDomain.CurrentDomain.UnhandledException += domainExceptionHandler;
            TaskScheduler.UnobservedTaskException += unobservedTaskHandler;

            Log.Information("EffectiveLocCounter.WinForms を起動します (StartupFolder={StartupFolder})。", startupFolder ?? "(なし)");

            var formFactory = provider.GetRequiredService<IFormFactory>();
            using var mainForm = formFactory.Create<MainForm>();
            Application.Run(mainForm);
        }
        catch (Exception ex)
        {
            if (exceptionCoordinator is not null)
            {
                exceptionCoordinator.HandleFatalException(ex, "Program.Main");
            }
            else
            {
                Log.Fatal(ex, "アプリケーション初期化中に致命的エラーが発生しました。");
                Log.CloseAndFlush();
                MessageBox.Show(
                    $"アプリケーションの初期化に失敗しました。\n\n詳細: {ex.Message}\n\nログ保存先:\n{logLocationGuide}",
                    "起動エラー",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
        finally
        {
            Application.ThreadException -= threadExceptionHandler;
            AppDomain.CurrentDomain.UnhandledException -= domainExceptionHandler;
            TaskScheduler.UnobservedTaskException -= unobservedTaskHandler;
            provider?.Dispose();
            Log.CloseAndFlush();
        }
    }

    internal static string GetDefaultLogDirectory()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }

        return Path.Combine(baseDir, "EffectiveLocCounter", "logs");
    }

    private static string? ResolveStartupFolder(string[] args)
    {
        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            return null;
        }

        var candidate = args[0].Trim().Trim('"');
        if (Directory.Exists(candidate))
        {
            return candidate;
        }

        if (File.Exists(candidate))
        {
            return Path.GetDirectoryName(candidate);
        }

        return null;
    }
}
