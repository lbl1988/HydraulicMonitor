using ClosedXML.Excel;
using HydraulicMonitor.Application.Archiving;
using HydraulicMonitor.Application.Exporting;
using HydraulicMonitor.Contracts.Infrastructure;
using HydraulicMonitor.Infrastructure.Database;
using HydraulicMonitor.Infrastructure.Repositories;
using Serilog;

namespace HydraulicMonitor.IntegrationTests.Archiving;

/// <summary>复用 Auth 测试里的可控时钟（同程序集 internal）。</summary>
public sealed class ArchiveExportRetentionTests : IAsyncLifetime
{
    private SqliteDatabase _db = null!;
    private SqliteRealTimeDataRepository _rtRepo = null!;
    private SqliteAlarmRepository _alarmRepo = null!;
    private SqliteAuditLogRepository _auditRepo = null!;
    private ILogger _log = null!;
    private string _tempDir = null!;

    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    public async Task InitializeAsync()
    {
        _db = new SqliteDatabase(SqliteDatabase.InMemoryPath);
        await _db.InitializeAsync();
        _rtRepo = new SqliteRealTimeDataRepository(_db);
        _alarmRepo = new SqliteAlarmRepository(_db);
        _auditRepo = new SqliteAuditLogRepository(_db);
        _log = new LoggerConfiguration().CreateLogger();
        _tempDir = Path.Combine(Path.GetTempPath(), "hyd_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public async Task DisposeAsync()
    {
        if (_db is not null) await _db.DisposeAsync();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static RealTimeDataRow RtRow(DateTimeOffset ts) => new(
        Id: 0, TsUtc: ts.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
        Pressure: 15.5, Temperature: 45.0, Level: 80, PumpRunning: 1, Quality: 0);

    private async Task SeedRtAsync(params DateTimeOffset[] timestamps)
    {
        await _rtRepo.InsertBatchAsync(timestamps.Select(RtRow).ToList());
    }

    private async Task SeedClearedAlarmAsync(DateTimeOffset raisedAt, string code)
    {
        await _alarmRepo.InsertFullAsync(new AlarmEventRow(
            Id: 0, AlarmCode: code, Level: 1, TagName: null, Message: "测试报警",
            Threshold: 25, TriggerValue: 26, RaisedAt: raisedAt.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            ClearedAt: raisedAt.AddMinutes(1).ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            ClearValue: 20, CloseReason: "Recovered", AckedAt: null, AckedBy: null, Source: "Runtime"));
    }

    // ----------------------------------------------------------------
    // RetentionService
    // ----------------------------------------------------------------

    [Fact]
    public async Task Retention_DeletesDataOlderThanRetentionDays()
    {
        var time = new Auth.FakeTimeProvider(Now);
        var svc = new RetentionService(_rtRepo, _alarmRepo, _auditRepo, _log, time, retentionDays: 90);

        // 种子：100 天前（应删）、80 天前（保留）、今天（保留）
        await SeedRtAsync(Now.AddDays(-100), Now.AddDays(-80), Now);
        await SeedClearedAlarmAsync(Now.AddDays(-100), "ALM-OLD");
        await SeedClearedAlarmAsync(Now.AddDays(-10), "ALM-NEW");

        var (rtDeleted, alarmDeleted) = await svc.RunOnceAsync();

        Assert.Equal(1, rtDeleted);
        Assert.Equal(1, alarmDeleted);

        var remaining = await _rtRepo.QueryRangeAsync(Now.AddDays(-200), Now.AddDays(1));
        Assert.Equal(2, remaining.Count);

        var alarms = await _alarmRepo.QueryHistoryAsync(Now.AddDays(-200), Now.AddDays(1));
        Assert.Single(alarms);
        Assert.Equal("ALM-NEW", alarms[0].AlarmCode);

        // 审计留痕
        var audit = await _auditRepo.QueryRangeAsync(Now.AddMinutes(-1), Now.AddMinutes(1));
        Assert.Contains(audit, a => a.Action == "Retention");
    }

    [Fact]
    public async Task Retention_NoExpiredData_NoAudit()
    {
        var time = new Auth.FakeTimeProvider(Now);
        var svc = new RetentionService(_rtRepo, _alarmRepo, _auditRepo, _log, time, retentionDays: 90);
        await SeedRtAsync(Now);

        var (rtDeleted, alarmDeleted) = await svc.RunOnceAsync();
        Assert.Equal(0, rtDeleted);
        Assert.Equal(0, alarmDeleted);

        var audit = await _auditRepo.QueryRangeAsync(Now.AddMinutes(-1), Now.AddMinutes(1));
        Assert.Empty(audit); // 无删除不写审计
    }

    // ----------------------------------------------------------------
    // ExportService
    // ----------------------------------------------------------------

    [Fact]
    public async Task Export_WritesExcelWithAllRows()
    {
        var svc = new ExportService(_rtRepo, _auditRepo, _log);
        await SeedRtAsync(Now.AddMinutes(-10), Now.AddMinutes(-5), Now);

        var file = Path.Combine(_tempDir, "export.xlsx");
        var progressValues = new List<double>();
        var progress = new Progress<double>(v => progressValues.Add(v));

        var count = await svc.ExportHistoryAsync(
            Now.AddHours(-1), Now.AddHours(1), file, "tester", progress);

        Assert.Equal(3, count);
        Assert.True(File.Exists(file));

        // 用 ClosedXML 读回校验
        using var wb = new XLWorkbook(file);
        var ws = wb.Worksheets.First();
        Assert.Equal("TsUtc", ws.Cell(1, 1).GetString());
        Assert.Equal(4, ws.LastRowUsed()!.RowNumber()); // 表头 + 3 行数据

        // 审计
        var audit = await _auditRepo.QueryRangeAsync(
            DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Contains(audit, a => a.Action == "Export" && a.Result == "Success");
    }

    [Fact]
    public async Task Export_Cancelled_DeletesPartialFile()
    {
        var svc = new ExportService(_rtRepo, _auditRepo, _log);
        await SeedRtAsync(Now);

        using var cts = new CancellationTokenSource();
        cts.Cancel(); // 立即取消

        var file = Path.Combine(_tempDir, "cancelled.xlsx");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            svc.ExportHistoryAsync(Now.AddHours(-1), Now.AddHours(1), file, "tester", null, cts.Token));

        Assert.False(File.Exists(file)); // 半成品被清理
    }

    // ----------------------------------------------------------------
    // ArchiveService
    // ----------------------------------------------------------------

    [Fact]
    public async Task Archive_MovesMonthDataAndDeletesFromMain()
    {
        var svc = new ArchiveService(
            _rtRepo, _alarmRepo, new SqliteArchiveStoreFactory(), _auditRepo, _log);

        // 种子：10 月 3 条实时 + 1 条已恢复报警；11 月 2 条实时
        var oct1 = new DateTimeOffset(2026, 10, 5, 8, 0, 0, TimeSpan.Zero);
        await SeedRtAsync(oct1, oct1.AddHours(1), oct1.AddHours(2),
            new DateTimeOffset(2026, 11, 3, 8, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 4, 8, 0, 0, TimeSpan.Zero));
        await SeedClearedAlarmAsync(oct1, "ALM-OCT");

        var result = await svc.ArchiveMonthAsync(2026, 10, _tempDir, "engineer");

        Assert.Equal(3, result.RealTimeRows);
        Assert.Equal(1, result.AlarmRows);
        Assert.True(File.Exists(result.ArchiveFilePath));
        Assert.EndsWith("Hydraulic_202610.db", result.ArchiveFilePath);

        // 主库：10 月数据已删，11 月保留
        var remaining = await _rtRepo.QueryRangeAsync(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(2, remaining.Count);
        Assert.All(remaining, r => Assert.StartsWith("2026-11", r.TsUtc));

        var mainAlarms = await _alarmRepo.QueryHistoryAsync(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Empty(mainAlarms);

        // 归档库：10 月 3 条实时 + 1 条报警完整保留（含 ClearedAt）
        await using var archive = new SqliteArchiveStore(result.ArchiveFilePath);
        await archive.InitializeAsync();
        var archivedRt = await archive.RealTime.QueryRangeAsync(
            new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(3, archivedRt.Count);

        var archivedAlarms = await archive.Alarms.QueryHistoryAsync(
            new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Single(archivedAlarms);
        Assert.NotNull(archivedAlarms[0].ClearedAt); // 完整字段保留
        Assert.Equal("Recovered", archivedAlarms[0].CloseReason);

        // 审计
        var audit = await _auditRepo.QueryRangeAsync(
            DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Contains(audit, a => a.Action == "Archive" && a.Result == "Success");
    }

    [Fact]
    public async Task Archive_ExistingFile_ThrowsWithoutTouchingMain()
    {
        var svc = new ArchiveService(
            _rtRepo, _alarmRepo, new SqliteArchiveStoreFactory(), _auditRepo, _log);

        var oct1 = new DateTimeOffset(2026, 10, 5, 8, 0, 0, TimeSpan.Zero);
        await SeedRtAsync(oct1);

        // 预先放一个同名文件
        var existing = Path.Combine(_tempDir, "Hydraulic_202610.db");
        await File.WriteAllTextAsync(existing, "occupied");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.ArchiveMonthAsync(2026, 10, _tempDir, "engineer"));

        // 主库数据未动
        var remaining = await _rtRepo.QueryRangeAsync(
            new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Single(remaining);
    }

    [Fact]
    public async Task Archive_EmptyMonth_Throws()
    {
        var svc = new ArchiveService(
            _rtRepo, _alarmRepo, new SqliteArchiveStoreFactory(), _auditRepo, _log);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.ArchiveMonthAsync(2026, 9, _tempDir, "engineer"));
    }
}
