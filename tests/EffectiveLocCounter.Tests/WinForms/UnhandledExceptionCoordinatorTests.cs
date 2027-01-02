using EffectiveLocCounter.WinForms;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace EffectiveLocCounter.Tests.WinForms;

public sealed class UnhandledExceptionCoordinatorTests
{
    [Fact]
    public void HandleFatalException_FlushesBeforeDialog_ExitsOnce_AndGuardsReentrancy()
    {
        var calls = new List<string>();
        var logger = new FakeLogger<UnhandledExceptionCoordinator>();
        string? dialogMessage = null;
        int? exitCode = null;

        var coordinator = new UnhandledExceptionCoordinator(
            logger,
            @"C:\Logs\EffectiveLocCounter",
            flushLogs: () => calls.Add("flush"),
            showErrorDialog: (msg, _) =>
            {
                calls.Add("dialog");
                dialogMessage = msg;
            },
            exitProcess: code =>
            {
                calls.Add("exit");
                exitCode = code;
            });

        var ex = new InvalidOperationException("致命テスト");
        var firstHandled = coordinator.HandleFatalException(ex, "Application.ThreadException");
        var secondHandled = coordinator.HandleFatalException(new Exception("二重例外"), "AppDomain.UnhandledException");

        Assert.True(firstHandled);
        Assert.False(secondHandled);
        Assert.Equal(["flush", "dialog", "exit"], calls);
        Assert.Equal(1, exitCode);
        Assert.Contains(@"C:\Logs\EffectiveLocCounter", dialogMessage);
        Assert.Contains("致命テスト", dialogMessage);

        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Critical, record.Level);
        Assert.Same(ex, record.Exception);
    }

    [Fact]
    public void HandleUnobservedTaskException_LogsErrorAndDoesNotTerminate()
    {
        var logger = new FakeLogger<UnhandledExceptionCoordinator>();
        var flushCalled = false;
        var dialogCalled = false;
        var exitCalled = false;

        var coordinator = new UnhandledExceptionCoordinator(
            logger,
            @"C:\Logs\EffectiveLocCounter",
            flushLogs: () => flushCalled = true,
            showErrorDialog: (_, _) => dialogCalled = true,
            exitProcess: _ => exitCalled = true);

        var ex = new AggregateException("タスク例外");
        coordinator.HandleUnobservedTaskException(ex);

        Assert.False(flushCalled);
        Assert.False(dialogCalled);
        Assert.False(exitCalled);

        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Same(ex, record.Exception);
    }

    [Fact]
    public void HandleFatalException_GuaranteesExitEvenWhenFlushOrDialogThrows()
    {
        var logger = new FakeLogger<UnhandledExceptionCoordinator>();
        var exitCodes = new List<int>();
        var dialogAttempted = false;

        var coordinator = new UnhandledExceptionCoordinator(
            logger,
            @"C:\Logs\EffectiveLocCounter",
            flushLogs: () => throw new IOException("flush 失敗"),
            showErrorDialog: (_, _) =>
            {
                dialogAttempted = true;
                throw new InvalidOperationException("dialog 失敗");
            },
            exitProcess: code => exitCodes.Add(code));

        var handled = coordinator.HandleFatalException(new Exception("元例外"), "Application.ThreadException");

        Assert.True(handled);
        Assert.True(dialogAttempted);
        Assert.Equal([1], exitCodes);
    }
}
