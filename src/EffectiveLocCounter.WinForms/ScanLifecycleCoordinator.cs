using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EffectiveLocCounter.WinForms;

/// <summary>
/// 1 回分のスキャンまたはプレビュー処理のキャンセル・破棄ライフサイクルを保持する。
/// </summary>
internal sealed class ScanOperation : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    public ScanOperation()
    {
        // Dispose() 後の Token 参照による ObjectDisposedException を防ぐため事前取得する
        Token = _cts.Token;
    }

    public CancellationToken Token { get; }

    internal void Cancel()
    {
        if (!_disposed)
        {
            _cts.Cancel();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Dispose();
    }
}

/// <summary>
/// WinForms のスキャン再入防止・プレビュー世代管理・フォーム終了時キャンセルを統括する。
/// 進行中操作の CancellationTokenSource は Cancel() のみ行い、Dispose() は各非同期処理の finally に委ねる。
/// </summary>
internal sealed class ScanLifecycleCoordinator
{
    private readonly ILogger<ScanLifecycleCoordinator> _logger;
    private ScanOperation? _activeScan;
    private ScanOperation? _activePreview;
    private bool _isClosing;

    public ScanLifecycleCoordinator(ILogger<ScanLifecycleCoordinator>? logger = null)
    {
        _logger = logger ?? NullLogger<ScanLifecycleCoordinator>.Instance;
    }

    public bool IsScanning => _activeScan is not null;

    public bool IsClosing => _isClosing;

    public bool CanStartScan => !_isClosing && _activeScan is null;

    public ScanOperation? TryBeginScan()
    {
        if (!CanStartScan)
        {
            _logger.LogDebug("スキャン開始を拒否しました (IsClosing={IsClosing}, IsScanning={IsScanning})。", _isClosing, IsScanning);
            return null;
        }

        CancelPreview();
        var op = new ScanOperation();
        _activeScan = op;
        _logger.LogDebug("スキャン操作を開始しました。");
        return op;
    }

    public bool IsActiveScan(ScanOperation op) => !_isClosing && ReferenceEquals(_activeScan, op);

    public void CancelActiveScan()
    {
        if (_activeScan is not null)
        {
            _logger.LogDebug("進行中のスキャンにキャンセルを要求しました。");
            _activeScan.Cancel();
        }
    }

    /// <summary>
    /// スキャン操作を終了・破棄し、UI を非スキャン状態へ戻すべきかどうかを返す。
    /// </summary>
    public bool CompleteScan(ScanOperation op)
    {
        var wasActive = ReferenceEquals(_activeScan, op);
        if (wasActive)
        {
            _activeScan = null;
        }

        op.Dispose();
        return wasActive && !_isClosing;
    }

    public ScanOperation? TryBeginPreview()
    {
        CancelPreview();
        if (_isClosing)
        {
            return null;
        }

        var op = new ScanOperation();
        _activePreview = op;
        return op;
    }

    public bool IsActivePreview(ScanOperation op) => !_isClosing && ReferenceEquals(_activePreview, op);

    public void CancelPreview()
    {
        var previous = _activePreview;
        _activePreview = null;
        previous?.Cancel();
    }

    public void CompletePreview(ScanOperation op)
    {
        if (ReferenceEquals(_activePreview, op))
        {
            _activePreview = null;
        }

        op.Dispose();
    }

    /// <summary>
    /// フォーム終了開始を記録し、進行中のスキャン・プレビューへキャンセルのみ通知する。
    /// </summary>
    public void BeginClosing()
    {
        if (!_isClosing)
        {
            _logger.LogDebug("フォーム終了に伴う進行中操作のキャンセルを開始しました。");
        }

        _isClosing = true;

        var scan = _activeScan;
        _activeScan = null;

        var preview = _activePreview;
        _activePreview = null;

        scan?.Cancel();
        preview?.Cancel();
    }
}
