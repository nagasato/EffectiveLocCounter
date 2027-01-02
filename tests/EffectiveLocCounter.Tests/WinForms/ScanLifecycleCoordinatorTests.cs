using EffectiveLocCounter.WinForms;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace EffectiveLocCounter.Tests.WinForms;

public sealed class ScanLifecycleCoordinatorTests
{
    [Fact]
    public void TryBeginScan_RejectsReentrancyWithoutCancelingActiveScan()
    {
        var coordinator = new ScanLifecycleCoordinator();

        var first = coordinator.TryBeginScan();
        Assert.NotNull(first);
        Assert.True(coordinator.IsScanning);
        Assert.False(coordinator.CanStartScan);
        Assert.True(coordinator.IsActiveScan(first));

        var second = coordinator.TryBeginScan();
        Assert.Null(second);
        Assert.False(first.Token.IsCancellationRequested);
        Assert.True(coordinator.IsActiveScan(first));

        Assert.True(coordinator.CompleteScan(first));
    }

    [Fact]
    public void CompleteScan_AllowsUiRestoreAndIgnoresStaleOperation()
    {
        var coordinator = new ScanLifecycleCoordinator();

        var first = coordinator.TryBeginScan();
        Assert.NotNull(first);
        Assert.True(coordinator.CompleteScan(first));
        Assert.False(coordinator.IsScanning);
        Assert.True(coordinator.CanStartScan);

        var second = coordinator.TryBeginScan();
        Assert.NotNull(second);
        Assert.True(coordinator.IsActiveScan(second));

        // 既に完了した旧インスタンスの再完了が、現行のアクティブスキャンに影響しないこと
        Assert.False(coordinator.CompleteScan(first));
        Assert.True(coordinator.IsScanning);
        Assert.True(coordinator.IsActiveScan(second));
        Assert.False(second.Token.IsCancellationRequested);

        Assert.True(coordinator.CompleteScan(second));
        Assert.False(coordinator.IsScanning);
    }

    [Fact]
    public void CancelActiveScan_CancelsTokenButKeepsScanActiveUntilComplete()
    {
        var coordinator = new ScanLifecycleCoordinator();

        var scan = coordinator.TryBeginScan();
        Assert.NotNull(scan);

        coordinator.CancelActiveScan();
        Assert.True(scan.Token.IsCancellationRequested);
        Assert.True(coordinator.IsScanning);
        Assert.True(coordinator.IsActiveScan(scan));
        Assert.False(coordinator.CanStartScan);

        // 重複キャンセルでも例外が出ないこと
        var ex = Record.Exception(coordinator.CancelActiveScan);
        Assert.Null(ex);

        Assert.True(coordinator.CompleteScan(scan));
        Assert.False(coordinator.IsScanning);
        Assert.True(coordinator.CanStartScan);
    }

    [Fact]
    public void BeginClosing_CancelsActiveOperationsBlocksNewStartsAndIsIdempotent()
    {
        var coordinator = new ScanLifecycleCoordinator();

        var scan = coordinator.TryBeginScan();
        Assert.NotNull(scan);
        Assert.True(coordinator.CompleteScan(scan));

        var previewBeforeScan = coordinator.TryBeginPreview();
        Assert.NotNull(previewBeforeScan);

        var activeScan = coordinator.TryBeginScan();
        Assert.NotNull(activeScan);
        Assert.True(previewBeforeScan.Token.IsCancellationRequested);
        coordinator.CompletePreview(previewBeforeScan);

        var activePreview = coordinator.TryBeginPreview();
        Assert.NotNull(activePreview);

        coordinator.BeginClosing();

        Assert.True(coordinator.IsClosing);
        Assert.False(coordinator.CanStartScan);
        Assert.False(coordinator.IsScanning);
        Assert.True(activeScan.Token.IsCancellationRequested);
        Assert.True(activePreview.Token.IsCancellationRequested);
        Assert.False(coordinator.IsActiveScan(activeScan));
        Assert.False(coordinator.IsActivePreview(activePreview));
        Assert.Null(coordinator.TryBeginScan());
        Assert.Null(coordinator.TryBeginPreview());

        // 終了処理中は UI 復帰を行わない（false を返す）
        Assert.False(coordinator.CompleteScan(activeScan));
        coordinator.CompletePreview(activePreview);

        // 破棄後の再 BeginClosing（FormClosing と Disposed の両方など）でも ObjectDisposedException にならないこと
        var ex = Record.Exception(coordinator.BeginClosing);
        Assert.Null(ex);
    }

    [Fact]
    public void TryBeginPreview_CancelsPreviousPreviewAndStaleCompletionKeepsCurrent()
    {
        var coordinator = new ScanLifecycleCoordinator();

        var first = coordinator.TryBeginPreview();
        Assert.NotNull(first);
        Assert.True(coordinator.IsActivePreview(first));

        var second = coordinator.TryBeginPreview();
        Assert.NotNull(second);
        Assert.True(first.Token.IsCancellationRequested);
        Assert.False(coordinator.IsActivePreview(first));
        Assert.True(coordinator.IsActivePreview(second));

        coordinator.CompletePreview(first);
        Assert.True(coordinator.IsActivePreview(second));
        Assert.False(second.Token.IsCancellationRequested);

        coordinator.CompletePreview(second);
        Assert.False(coordinator.IsActivePreview(second));
    }

    [Fact]
    public void TryBeginScan_CancelsInFlightPreview()
    {
        var coordinator = new ScanLifecycleCoordinator();

        var preview = coordinator.TryBeginPreview();
        Assert.NotNull(preview);
        Assert.False(preview.Token.IsCancellationRequested);

        var scan = coordinator.TryBeginScan();
        Assert.NotNull(scan);
        Assert.True(preview.Token.IsCancellationRequested);
        Assert.False(coordinator.IsActivePreview(preview));
        Assert.True(coordinator.IsActiveScan(scan));

        coordinator.CompletePreview(preview);
        Assert.True(coordinator.CompleteScan(scan));
    }

    [Fact]
    public void ScanOperation_TokenRemainsAccessibleAfterDispose()
    {
        var coordinator = new ScanLifecycleCoordinator();

        var scan = coordinator.TryBeginScan();
        Assert.NotNull(scan);
        Assert.False(scan.Token.IsCancellationRequested);

        Assert.True(coordinator.CompleteScan(scan));

        var ex = Record.Exception(() => _ = scan.Token.IsCancellationRequested);
        Assert.Null(ex);
        Assert.False(scan.Token.IsCancellationRequested);

        var canceledScan = coordinator.TryBeginScan();
        Assert.NotNull(canceledScan);
        coordinator.CancelActiveScan();
        Assert.True(coordinator.CompleteScan(canceledScan));

        var canceledEx = Record.Exception(() => Assert.True(canceledScan.Token.IsCancellationRequested));
        Assert.Null(canceledEx);
    }

    [Fact]
    public void Coordinator_LogsLifecycleTransitionsAndReentrancyRejection()
    {
        var logger = new FakeLogger<ScanLifecycleCoordinator>();
        var coordinator = new ScanLifecycleCoordinator(logger);

        var first = coordinator.TryBeginScan();
        Assert.NotNull(first);
        Assert.Null(coordinator.TryBeginScan());
        coordinator.CancelActiveScan();
        Assert.True(coordinator.CompleteScan(first));
        coordinator.BeginClosing();

        var records = logger.Collector.GetSnapshot();
        Assert.All(records, r => Assert.Equal(LogLevel.Debug, r.Level));
        Assert.True(records.Count >= 4);
    }
}
