using Microsoft.Extensions.Logging;

namespace EffectiveLocCounter.WinForms;

/// <summary>
/// WinForms の未処理例外 3 種に対するログ記録・フラッシュ・二重終了ガード・通知を統括する。
/// </summary>
internal sealed class UnhandledExceptionCoordinator
{
    private readonly ILogger<UnhandledExceptionCoordinator> _logger;
    private readonly string _logDirectoryPath;
    private readonly Action _flushLogs;
    private readonly Action<string, Exception> _showErrorDialog;
    private readonly Action<int> _exitProcess;
    private int _isTerminating;

    public UnhandledExceptionCoordinator(
        ILogger<UnhandledExceptionCoordinator> logger,
        string logDirectoryPath,
        Action flushLogs,
        Action<string, Exception> showErrorDialog,
        Action<int> exitProcess)
    {
        _logger = logger;
        _logDirectoryPath = logDirectoryPath;
        _flushLogs = flushLogs;
        _showErrorDialog = showErrorDialog;
        _exitProcess = exitProcess;
    }

    /// <summary>
    /// 致命的な未処理例外（ThreadException / AppDomain.UnhandledException）を処理し、
    /// 最初の 1 回のみログフラッシュ→ダイアログ表示→プロセス終了を行う。
    /// </summary>
    public bool HandleFatalException(Exception exception, string source)
    {
        if (Interlocked.Exchange(ref _isTerminating, 1) != 0)
        {
            return false;
        }

        try
        {
            try
            {
                _logger.LogCritical(
                    exception,
                    "未処理例外が発生したためアプリケーションを終了します ({ExceptionSource})。",
                    source);
            }
            catch
            {
                // ログ記録失敗時も後続の通知・終了処理を続行する
            }

            try
            {
                _flushLogs();
            }
            catch
            {
                // フラッシュ失敗時も後続の通知・終了処理を続行する
            }

            try
            {
                var message =
                    $"予期しないエラーが発生したため、アプリケーションを終了します。\n\n" +
                    $"詳細: {exception.Message}\n\n" +
                    $"ログ保存先:\n{_logDirectoryPath}";

                _showErrorDialog(message, exception);
            }
            catch
            {
                // ダイアログ表示失敗時も必ずプロセスを終了する
            }
        }
        finally
        {
            _exitProcess(1);
        }

        return true;
    }

    /// <summary>
    /// 未観測タスク例外（TaskScheduler.UnobservedTaskException）を Error として記録し、アプリは継続する。
    /// </summary>
    public void HandleUnobservedTaskException(Exception exception)
    {
        _logger.LogError(exception, "未観測の非同期タスク例外が発生しました。");
    }
}
