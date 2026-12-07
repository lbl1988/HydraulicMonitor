using HydraulicMonitor.Contracts.Plc;

namespace HydraulicMonitor.IntegrationTests.Fakes;

/// <summary>
/// 按脚本回放采样值的 PLC 驱动，用于无硬件联调。
/// 脚本用尽后重复最后一次采样。
/// </summary>
public sealed class FakePlcDriver : IPlcDriver
{
    private readonly IReadOnlyList<PlcSnapshot> _script;
    private int _index;

    public FakePlcDriver(IEnumerable<PlcSnapshot> script, PlcThresholds? thresholds = null)
    {
        _script = script?.ToList() ?? throw new ArgumentNullException(nameof(script));
        if (_script.Count == 0)
        {
            throw new ArgumentException("脚本不能为空。", nameof(script));
        }

        Thresholds = thresholds ?? PlcThresholds.Default;
        ConnectionState = PlcConnectionState.Disconnected;
    }

    public PlcConnectionState ConnectionState { get; private set; }

    public PlcThresholds Thresholds { get; private set; }

    public int ReadCount { get; private set; }

    public event EventHandler<PlcConnectionState>? ConnectionStateChanged;

    public Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        SetConnectionState(PlcConnectionState.Connected);
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        SetConnectionState(PlcConnectionState.Disconnected);
        return Task.CompletedTask;
    }

    public Task<PlcSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();

        var snapshot = _index < _script.Count ? _script[_index] : _script[^1];
        _index++;
        ReadCount++;
        return Task.FromResult(snapshot);
    }

    public Task<PlcThresholds> ReadThresholdsAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        return Task.FromResult(Thresholds);
    }

    public Task WriteThresholdsAsync(PlcThresholds thresholds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        EnsureConnected();

        // ConfigVersion 由调用方（ThresholdWriteService）管理，不再自动 +1
        Thresholds = thresholds;
        return Task.CompletedTask;
    }

    public void SetConnectionState(PlcConnectionState state)
    {
        if (ConnectionState == state)
        {
            return;
        }

        ConnectionState = state;
        ConnectionStateChanged?.Invoke(this, state);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private void EnsureConnected()
    {
        if (ConnectionState != PlcConnectionState.Connected)
        {
            throw new InvalidOperationException("PLC 通信中断（模拟）。");
        }
    }
}
