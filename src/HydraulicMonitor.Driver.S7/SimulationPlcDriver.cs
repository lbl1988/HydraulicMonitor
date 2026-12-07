using HydraulicMonitor.Contracts.Plc;

namespace HydraulicMonitor.Driver.S7;

/// <summary>
/// 模拟 PLC 驱动（开发/演示用）：产生正弦波压力/温度、缓慢变化液位、自增心跳。
/// 行为与 S7PlcDriver 对齐：Connect 后 Connected，Disconnect 后 Disconnected。
/// </summary>
public sealed class SimulationPlcDriver : IPlcDriver
{
    private readonly object _stateLock = new();
    private PlcConnectionState _connectionState = PlcConnectionState.Disconnected;
    private PlcThresholds _thresholds = PlcThresholds.Default;
    private int _tick;
    private bool _disposed;

    public PlcConnectionState ConnectionState
    {
        get { lock (_stateLock) return _connectionState; }
    }

    public event EventHandler<PlcConnectionState>? ConnectionStateChanged;

    public Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        EnsureNotDisposed();
        SetState(PlcConnectionState.Connected);
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        SetState(PlcConnectionState.Disconnected);
        return Task.CompletedTask;
    }

    public Task<PlcSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();

        // 每次读取 tick+1，保证心跳递增；用三角波+噪声模拟真实数据
        var t = ++_tick;
        var pressure = 15.0 + 5.0 * Math.Sin(t / 30.0) + (t % 7) * 0.05;
        var temp = 45.0 + 3.0 * Math.Sin(t / 60.0);
        var level = 80 - (t / 200) % 40;
        var snapshot = new PlcSnapshot(
            PressureMpa: Math.Round(pressure, 2),
            TemperatureC: Math.Round(temp, 2),
            LevelPercent: (short)level,
            PumpRunning: true,
            PumpFault: false,
            Heartbeat: (short)(t % short.MaxValue),
            Quality: PlcSampleQuality.Good,
            TimestampUtc: DateTimeOffset.UtcNow);

        return Task.FromResult(snapshot);
    }

    public Task<PlcThresholds> ReadThresholdsAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        return Task.FromResult(_thresholds);
    }

    public Task WriteThresholdsAsync(PlcThresholds thresholds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        EnsureConnected();

        // ConfigVersion 由 ThresholdWriteService 管理，这里直接接受传入值
        _thresholds = thresholds;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        SetState(PlcConnectionState.Disconnected);
        return ValueTask.CompletedTask;
    }

    private void EnsureConnected()
    {
        if (ConnectionState != PlcConnectionState.Connected)
        {
            throw new InvalidOperationException("模拟 PLC 未连接。");
        }
    }

    private void EnsureNotDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SimulationPlcDriver));
    }

    private void SetState(PlcConnectionState next)
    {
        PlcConnectionState prev;
        lock (_stateLock)
        {
            prev = _connectionState;
            if (prev == next) return;
            _connectionState = next;
        }
        ConnectionStateChanged?.Invoke(this, next);
    }
}
