using HydraulicMonitor.Application.Thresholds;
using HydraulicMonitor.Contracts.Infrastructure;
using HydraulicMonitor.Contracts.Plc;
using HydraulicMonitor.Infrastructure.Database;
using HydraulicMonitor.Infrastructure.Repositories;
using HydraulicMonitor.IntegrationTests.Fakes;
using Serilog;

namespace HydraulicMonitor.IntegrationTests.Thresholds;

/// <summary>
/// ThresholdWriteService 端到端集成测试（FakePlcDriver + SQLite 内存库）。
/// </summary>
public sealed class ThresholdWriteEndToEndTests : IAsyncLifetime
{
    private SqliteDatabase _db = null!;
    private SqliteAuditLogRepository _auditRepo = null!;
    private ThresholdWriteService _service = null!;
    private FakePlcDriver _driver = null!;
    private ILogger _log = null!;

    public async Task InitializeAsync()
    {
        _db = new SqliteDatabase(SqliteDatabase.InMemoryPath);
        await _db.InitializeAsync();
        _auditRepo = new SqliteAuditLogRepository(_db);

        _driver = new FakePlcDriver(
            script: new[]
            {
                new PlcSnapshot(0, 0, 0, false, false, 0, PlcSampleQuality.Good, DateTimeOffset.UtcNow),
            },
            thresholds: PlcThresholds.Default);
        await _driver.ConnectAsync();

        _log = new LoggerConfiguration().CreateLogger();
        _service = new ThresholdWriteService(_driver, _auditRepo, _log);
    }

    public async Task DisposeAsync()
    {
        if (_db is not null) await _db.DisposeAsync();
    }

    // ----------------------------------------------------------------
    // 成功路径
    // ----------------------------------------------------------------

    [Fact]
    public async Task WriteAsync_Success_ConfigVersionIncreased()
    {
        var old = await _driver.ReadThresholdsAsync();
        Assert.Equal((short)1, old.ConfigVersion);

        var desired = PlcThresholds.Default with
        {
            PressureHi = 26.0,
            PressureHiClear = 25.0,
            ConfigVersion = old.ConfigVersion // 调用方传的 ConfigVersion 会被忽略
        };

        var actual = await _service.WriteAsync(desired, operatorName: "engineer");

        // ConfigVersion 自增
        Assert.Equal((short)2, actual.ConfigVersion);
        Assert.Equal((short)2, _driver.Thresholds.ConfigVersion);

        // 新值生效
        Assert.Equal(26.0, actual.PressureHi);
        Assert.Equal(25.0, actual.PressureHiClear);

        // 审计日志写入
        var audit = (await _auditRepo.QueryRangeAsync(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddMinutes(5))).ToList();
        Assert.Single(audit);
        Assert.Equal("ThresholdWrite", audit[0].Action);
        Assert.Equal("engineer", audit[0].UserName);
        Assert.Equal("Success", audit[0].Result);
    }

    [Fact]
    public async Task WriteAsync_ForceIgnoreWarnings_OverridesHysteresisWarning()
    {
        // PressureHi=25, PressureHiClear=24.8 → 回差 0.2 MPa（警告）
        var desired = PlcThresholds.Default with { PressureHiClear = 24.8 };

        // 默认应抛 NeedsConfirmation=true
        var ex = await Assert.ThrowsAsync<ThresholdValidationException>(
            () => _service.WriteAsync(desired, operatorName: "engineer"));
        Assert.True(ex.NeedsConfirmation);
        Assert.NotEmpty(ex.Warnings);

        // 强制忽略警告应成功
        var actual = await _service.WriteAsync(
            desired, operatorName: "admin", forceIgnoreWarnings: true);
        Assert.Equal((short)2, actual.ConfigVersion);
    }

    // ----------------------------------------------------------------
    // 失败路径
    // ----------------------------------------------------------------

    [Fact]
    public async Task WriteAsync_ValidationError_ThrowsWithoutTouchingPlc()
    {
        var old = await _driver.ReadThresholdsAsync();
        var desired = PlcThresholds.Default with { PressureHi = 50.0 }; // 超 40

        await Assert.ThrowsAsync<ThresholdValidationException>(
            () => _service.WriteAsync(desired, operatorName: "engineer"));

        // PLC 阈值未变
        var after = await _driver.ReadThresholdsAsync();
        Assert.Equal(old.ConfigVersion, after.ConfigVersion);

        // 审计日志为空（校验阶段就拒绝了）
        var audit = await _auditRepo.QueryRangeAsync(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.Empty(audit);
    }

    [Fact]
    public async Task WriteAsync_PlcNotConnected_Throws()
    {
        await _driver.DisconnectAsync();

        var desired = PlcThresholds.Default with { PressureHi = 26.0 };

        await Assert.ThrowsAsync<PlcNotConnectedException>(
            () => _service.WriteAsync(desired, operatorName: "engineer"));
    }
}
