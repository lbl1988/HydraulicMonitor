using System.Buffers.Binary;
using System.Net.Sockets;
using HydraulicMonitor.Contracts.Plc;

namespace HydraulicMonitor.Driver.S7;

/// <summary>
/// S7-1200/S7-1500 驱动，基于 S7netplus 0.20.0。
/// 保证所有对 global::S7.Net.Plc 的调用串行执行，ConnectionState 由驱动内部维护。
/// </summary>
public sealed class S7PlcDriver : IPlcDriver
{
    /// <summary>DB1 HydroData，14 字节。</summary>
    public const int HydroDataDbNumber = 1;
    public const int HydroDataByteLength = 14;

    /// <summary>DB2 HmiConfig，22 字节，全部 Retain。</summary>
    public const int HmiConfigDbNumber = 2;
    public const int HmiConfigByteLength = 22;

    // 物理量程：用于判定 SampleQuality.Bad
    private const double PressureMinMpa = 0.0;
    private const double PressureMaxMpa = 40.0;
    private const double TempMinC = 0.0;
    private const double TempMaxC = 100.0;
    private const int LevelMinPct = 0;
    private const int LevelMaxPct = 100;

    private readonly global::S7.Net.CpuType _cpuType;
    private readonly string _ipAddress;
    private readonly int _rack;
    private readonly int _slot;

    private readonly SemaphoreSlim _ioLock = new(initialCount: 1, maxCount: 1);
    private readonly object _stateLock = new();

    private global::S7.Net.Plc? _plc;
    private PlcConnectionState _connectionState;
    private bool _disposed;

    /// <summary>初始状态为 Disconnected，必须显式调用 ConnectAsync。</summary>
    public S7PlcDriver(
        string ipAddress,
        global::S7.Net.CpuType cpuType = global::S7.Net.CpuType.S71200,
        int rack = 0,
        int slot = 1)
    {
        if (string.IsNullOrWhiteSpace(ipAddress))
        {
            throw new ArgumentException("PLC IP 地址不能为空。", nameof(ipAddress));
        }

        _ipAddress = ipAddress;
        _cpuType = cpuType;
        _rack = rack;
        _slot = slot;
        _connectionState = PlcConnectionState.Disconnected;
    }

    public PlcConnectionState ConnectionState
    {
        get
        {
            lock (_stateLock)
            {
                return _connectionState;
            }
        }
    }

    public event EventHandler<PlcConnectionState>? ConnectionStateChanged;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        EnsureNotDisposed();

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_plc?.IsConnected == true)
            {
                SetConnectionState(PlcConnectionState.Connected);
                return;
            }

            SetConnectionState(PlcConnectionState.Connecting);

            try
            {
                _plc?.Close();
                if (_plc is System.IDisposable plcDisp) plcDisp.Dispose();

                _plc = new global::S7.Net.Plc(_cpuType, _ipAddress, (short)_rack, (short)_slot);

                // global::S7.Net.Plc.Open() 是同步阻塞（底层 Socket Connect），用 Task.Run 卸载到线程池
                await Task.Run(() => _plc.Open(), cancellationToken).ConfigureAwait(false);

                SetConnectionState(PlcConnectionState.Connected);
            }
            catch (OperationCanceledException)
            {
                SetConnectionState(PlcConnectionState.Disconnected);
                throw;
            }
            catch (Exception ex)
            {
                SetConnectionState(PlcConnectionState.Faulted);
                throw new PlcConnectionException(
                    $"连接 S7 PLC 失败 ({_ipAddress})：{ex.Message}", ex);
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        EnsureNotDisposed();

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            try
            {
                _plc?.Close();
            }
            catch
            {
                // 断线清理不向外抛
            }

            SetConnectionState(PlcConnectionState.Disconnected);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<PlcSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default)
    {
        EnsureNotDisposed();

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsurePlcConnected();

            var bytes = await _plc!.ReadBytesAsync(
                global::S7.Net.DataType.DataBlock,
                HydroDataDbNumber,
                startByteAdr: 0,
                count: HydroDataByteLength,
                cancellationToken).ConfigureAwait(false);

            var snapshot = ParseSnapshot(bytes);
            var quality = EvaluateQuality(snapshot);

            return snapshot with
            {
                Quality = quality,
                TimestampUtc = DateTimeOffset.UtcNow,
            };
        }
        catch (Exception ex)
        {
            HandleCommFailure(ex);
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<PlcThresholds> ReadThresholdsAsync(CancellationToken cancellationToken = default)
    {
        EnsureNotDisposed();

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsurePlcConnected();

            var bytes = await _plc!.ReadBytesAsync(
                global::S7.Net.DataType.DataBlock,
                HmiConfigDbNumber,
                startByteAdr: 0,
                count: HmiConfigByteLength,
                cancellationToken).ConfigureAwait(false);

            return ParseThresholds(bytes);
        }
        catch (Exception ex)
        {
            HandleCommFailure(ex);
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task WriteThresholdsAsync(PlcThresholds thresholds, CancellationToken cancellationToken = default)
    {
        EnsureNotDisposed();
        ArgumentNullException.ThrowIfNull(thresholds);

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsurePlcConnected();

            // ConfigVersion 管理由调用方（ThresholdWriteService）负责，
            // 这里不再自动 +1，让重试时版本号稳定。
            var bytes = BuildThresholdBytes(thresholds);

            await _plc!.WriteBytesAsync(
                global::S7.Net.DataType.DataBlock,
                HmiConfigDbNumber,
                startByteAdr: 0,
                bytes,
                cancellationToken).ConfigureAwait(false);

            // 回读校验
            var readBackBytes = await _plc.ReadBytesAsync(
                global::S7.Net.DataType.DataBlock,
                HmiConfigDbNumber,
                startByteAdr: 0,
                count: HmiConfigByteLength,
                cancellationToken).ConfigureAwait(false);

            var readBack = ParseThresholds(readBackBytes);
            ValidateThresholdRoundTrip(thresholds, readBack);
        }
        catch (Exception ex)
        {
            HandleCommFailure(ex);
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        try
        {
            _plc?.Close();
            if (_plc is System.IDisposable plcDisp) plcDisp.Dispose();
        }
        catch
        {
        }

        _ioLock.Dispose();
        SetConnectionState(PlcConnectionState.Disconnected);
        return ValueTask.CompletedTask;
    }

    // ----------------------------------------------------------------
    // 内部辅助
    // ----------------------------------------------------------------

    private void SetConnectionState(PlcConnectionState next)
    {
        PlcConnectionState prev;
        lock (_stateLock)
        {
            prev = _connectionState;
            if (prev == next)
            {
                return;
            }

            _connectionState = next;
        }

        ConnectionStateChanged?.Invoke(this, next);
    }

    private void EnsurePlcConnected()
    {
        if (_plc is null || !_plc.IsConnected)
        {
            SetConnectionState(PlcConnectionState.Disconnected);
            throw new PlcConnectionException("PLC 未连接，无法执行读写。");
        }
    }

    private void EnsureNotDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(S7PlcDriver));
        }
    }

    private void HandleCommFailure(Exception ex)
    {
        try
        {
            _plc?.Close();
        }
        catch
        {
        }

        SetConnectionState(IsSocketLike(ex)
            ? PlcConnectionState.Disconnected
            : PlcConnectionState.Faulted);
    }

    private static bool IsSocketLike(Exception ex)
    {
        return ex is SocketException
               || ex is System.IO.IOException
               || ex.InnerException is SocketException
               || ex.InnerException is System.IO.IOException;
    }

    /// <summary>DB1 14B 大端解析。</summary>
    private static PlcSnapshot ParseSnapshot(byte[] bytes)
    {
        if (bytes is null || bytes.Length < HydroDataByteLength)
        {
            throw new InvalidDataException(
                $"DB1 返回字节数不足 {HydroDataByteLength}，实际 {bytes?.Length ?? 0}。");
        }

        var pressure = BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(0, 4));
        var temp = BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(4, 4));
        var level = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(8, 2));
        var byte10 = bytes[10];
        var pumpRunning = (byte10 & 0x01) != 0;
        var pumpFault = (byte10 & 0x02) != 0;
        var heartbeat = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(12, 2));

        return new PlcSnapshot(
            PressureMpa: pressure,
            TemperatureC: temp,
            LevelPercent: level,
            PumpRunning: pumpRunning,
            PumpFault: pumpFault,
            Heartbeat: heartbeat,
            Quality: PlcSampleQuality.Good,
            TimestampUtc: DateTimeOffset.UtcNow);
    }

    /// <summary>DB2 22B 大端解析。</summary>
    private static PlcThresholds ParseThresholds(byte[] bytes)
    {
        if (bytes is null || bytes.Length < HmiConfigByteLength)
        {
            throw new InvalidDataException(
                $"DB2 返回字节数不足 {HmiConfigByteLength}，实际 {bytes?.Length ?? 0}。");
        }

        return new PlcThresholds(
            PressureHi: BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(0, 4)),
            PressureHiClear: BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(4, 4)),
            TemperatureHi: BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(8, 4)),
            TemperatureHiClear: BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(12, 4)),
            LevelLo: BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(16, 2)),
            LevelLoClear: BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(18, 2)),
            ConfigVersion: BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(20, 2)));
    }

    /// <summary>将 PlcThresholds 编码为 DB2 22 字节（大端）。</summary>
    private static byte[] BuildThresholdBytes(PlcThresholds thresholds)
    {
        var bytes = new byte[HmiConfigByteLength];
        BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(0, 4), (float)thresholds.PressureHi);
        BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(4, 4), (float)thresholds.PressureHiClear);
        BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(8, 4), (float)thresholds.TemperatureHi);
        BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(12, 4), (float)thresholds.TemperatureHiClear);
        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(16, 2), (short)thresholds.LevelLo);
        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(18, 2), (short)thresholds.LevelLoClear);
        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(20, 2), thresholds.ConfigVersion);
        return bytes;
    }

    private static PlcSampleQuality EvaluateQuality(PlcSnapshot s)
    {
        if (double.IsNaN(s.PressureMpa) || double.IsNaN(s.TemperatureC)
            || double.IsInfinity(s.PressureMpa) || double.IsInfinity(s.TemperatureC))
        {
            return PlcSampleQuality.Bad;
        }

        if (s.PressureMpa < PressureMinMpa || s.PressureMpa > PressureMaxMpa
            || s.TemperatureC < TempMinC || s.TemperatureC > TempMaxC
            || s.LevelPercent < LevelMinPct || s.LevelPercent > LevelMaxPct)
        {
            return PlcSampleQuality.Bad;
        }

        return PlcSampleQuality.Good;
    }

    private static void ValidateThresholdRoundTrip(PlcThresholds expected, PlcThresholds actual)
    {
        // Real 允许 1e-3 误差（S7 Real 精度 ~7 位有效数字，往返不会丢）
        const double realEps = 1e-3;
        static bool Near(double a, double b) => Math.Abs(a - b) <= realEps;

        if (!Near(expected.PressureHi, actual.PressureHi)
            || !Near(expected.PressureHiClear, actual.PressureHiClear)
            || !Near(expected.TemperatureHi, actual.TemperatureHi)
            || !Near(expected.TemperatureHiClear, actual.TemperatureHiClear)
            || expected.LevelLo != actual.LevelLo
            || expected.LevelLoClear != actual.LevelLoClear
            || expected.ConfigVersion != actual.ConfigVersion)
        {
            throw new PlcWriteValidationException(
                $"阈值写入回读校验失败。期望 ConfigVersion={expected.ConfigVersion}，实际={actual.ConfigVersion}。");
        }
    }
}

/// <summary>PLC 连接异常（无法建立或已断开）。</summary>
public sealed class PlcConnectionException : Exception
{
    public PlcConnectionException(string message) : base(message)
    {
    }

    public PlcConnectionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>阈值写入后回读校验未通过。</summary>
public sealed class PlcWriteValidationException : Exception
{
    public PlcWriteValidationException(string message) : base(message)
    {
    }
}
