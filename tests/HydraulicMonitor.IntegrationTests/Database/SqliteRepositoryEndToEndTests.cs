using Dapper;
using HydraulicMonitor.Contracts.Infrastructure;
using HydraulicMonitor.Infrastructure.Database;
using HydraulicMonitor.Infrastructure.Repositories;

namespace HydraulicMonitor.IntegrationTests.Database;

internal static class TestTimeFormatter
{
    public static string Iso(this DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
}

/// <summary>
/// SQLite 仓储层端到端测试（内存库，无真实 PLC/文件依赖）。
/// </summary>
public sealed class SqliteRepositoryEndToEndTests : IAsyncLifetime
{
    private SqliteDatabase _db = null!;
    private SqliteRealTimeDataRepository _rtRepo = null!;
    private SqliteAlarmRepository _alarmRepo = null!;
    private SqliteAuditLogRepository _auditRepo = null!;

    public async Task InitializeAsync()
    {
        _db = new SqliteDatabase(SqliteDatabase.InMemoryPath);
        await _db.InitializeAsync();
        _rtRepo = new SqliteRealTimeDataRepository(_db);
        _alarmRepo = new SqliteAlarmRepository(_db);
        _auditRepo = new SqliteAuditLogRepository(_db);
    }

    public async Task DisposeAsync()
    {
        if (_db is not null)
        {
            await _db.DisposeAsync();
        }
    }

    // ----------------------------------------------------------------
    // Schema 迁移
    // ----------------------------------------------------------------

    [Fact]
    public async Task InitializeAsync_Idempotent_SchemaInfoV1()
    {
        // 二次 InitializeAsync 不抛错
        await _db.InitializeAsync();

        using var reader = _db.CreateReader();
        var version = await reader.QueryFirstAsync<int>(
            "SELECT Version FROM SchemaInfo ORDER BY Version DESC LIMIT 1;");
        Assert.Equal(1, version);
    }

    // ----------------------------------------------------------------
    // RealTimeData
    // ----------------------------------------------------------------

    [Fact]
    public async Task RealTimeData_BatchInsert_QueryRange_ReturnsOrdered()
    {
        var now = DateTimeOffset.UtcNow;
        var rows = Enumerable.Range(0, 5)
            .Select(i => new RealTimeDataRow(
                Id: 0,
                TsUtc: now.AddSeconds(-(4 - i) * 5).Iso(),
                Pressure: 20 + i * 0.5,
                Temperature: 40 + i,
                Level: 80 - i * 2,
                PumpRunning: 1,
                Quality: 0))
            .ToList();

        var inserted = await _rtRepo.InsertBatchAsync(rows);
        Assert.Equal(5, inserted);

        var from = now.AddMinutes(-10);
        var to = now.AddMinutes(1);
        var got = await _rtRepo.QueryRangeAsync(from, to);
        Assert.Equal(5, got.Count);
        Assert.True(got[0].TsUtc.CompareTo(got[^1].TsUtc) < 0); // 升序

        var latest = await _rtRepo.QueryLatestAsync();
        Assert.NotNull(latest);
        Assert.Equal(rows[^1].TsUtc, latest.TsUtc);
    }

    // ----------------------------------------------------------------
    // AlarmEvent
    // ----------------------------------------------------------------

    [Fact]
    public async Task AlarmEvent_RaisedThenCleared_OpenListEmpty()
    {
        var raisedAt = DateTimeOffset.UtcNow;
        var row = new AlarmEventRow(
            Id: 0,
            AlarmCode: "ALM-PRESS-HI",
            Level: 1,
            TagName: "Pressure",
            Message: "压力超限",
            Threshold: 25.0,
            TriggerValue: 26.3,
            RaisedAt: raisedAt.Iso(),
            ClearedAt: null,
            ClearValue: null,
            CloseReason: null,
            AckedAt: null,
            AckedBy: null,
            Source: "Runtime");

        var id = await _alarmRepo.InsertRaisedAsync(row);
        Assert.True(id > 0);

        // Open 列表应有这一条
        var open1 = await _alarmRepo.QueryOpenAsync();
        Assert.Single(open1);

        // 清除
        var clearedAt = raisedAt.AddSeconds(10);
        var affected = await _alarmRepo.MarkClearedAsync(
            alarmCode: "ALM-PRESS-HI",
            clearedAt: clearedAt,
            clearValue: 23.5,
            closeReason: "Normal");
        Assert.Equal(1, affected);

        // Open 列表为空
        var open2 = await _alarmRepo.QueryOpenAsync();
        Assert.Empty(open2);

        // 历史查询能拿到
        var hist = await _alarmRepo.QueryHistoryAsync(
            from: raisedAt.AddMinutes(-1),
            to: clearedAt.AddMinutes(1));
        Assert.Single(hist);
        Assert.Equal(clearedAt.Iso(), hist[0].ClearedAt);
        Assert.Equal("Normal", hist[0].CloseReason);
    }

    [Fact]
    public async Task AlarmEvent_UniqueOpenIndex_DuplicateRaiseFails()
    {
        var raisedAt = DateTimeOffset.UtcNow;
        var row = new AlarmEventRow(
            Id: 0,
            AlarmCode: "ALM-TEMP-HI",
            Level: 1,
            TagName: "Temp",
            Message: "温度超限",
            Threshold: 60.0,
            TriggerValue: 62.0,
            RaisedAt: raisedAt.Iso(),
            ClearedAt: null,
            ClearValue: null,
            CloseReason: null,
            AckedAt: null,
            AckedBy: null,
            Source: "Runtime");

        await _alarmRepo.InsertRaisedAsync(row);

        // 同 AlarmCode 再次 Raised（ClearedAt NULL）应违反唯一索引
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await _alarmRepo.InsertRaisedAsync(row with { Id = 0 });
        });
    }

    [Fact]
    public async Task AlarmEvent_MarkAcked_SetsFields()
    {
        var raisedAt = DateTimeOffset.UtcNow;
        var row = new AlarmEventRow(
            Id: 0,
            AlarmCode: "ALM-LEVEL-LO",
            Level: 2,
            TagName: "Level",
            Message: "液位过低",
            Threshold: 10,
            TriggerValue: 8,
            RaisedAt: raisedAt.Iso(),
            ClearedAt: null,
            ClearValue: null,
            CloseReason: null,
            AckedAt: null,
            AckedBy: null,
            Source: "Runtime");

        await _alarmRepo.InsertRaisedAsync(row);

        var ackedAt = raisedAt.AddSeconds(5);
        var affected = await _alarmRepo.MarkAckedAsync(
            alarmCode: "ALM-LEVEL-LO",
            ackedAt: ackedAt,
            ackedBy: "engineer");
        Assert.Equal(1, affected);

        var open = await _alarmRepo.QueryOpenAsync();
        Assert.Single(open);
        Assert.Equal(ackedAt.Iso(), open[0].AckedAt);
        Assert.Equal("engineer", open[0].AckedBy);
    }

    // ----------------------------------------------------------------
    // AuditLog
    // ----------------------------------------------------------------

    [Fact]
    public async Task AuditLog_InsertThenQuery()
    {
        var now = DateTimeOffset.UtcNow;
        var row = new AuditLogRow(
            Id: 0,
            TsUtc: now.Iso(),
            UserName: "engineer",
            Action: "ThresholdWrite",
            Target: "DB2.HmiConfig",
            OldValue: "PressureHi=25.0",
            NewValue: "PressureHi=26.0",
            Result: "Success",
            Message: "阈值已下发并回读校验通过");

        var id = await _auditRepo.InsertAsync(row);
        Assert.True(id > 0);

        var got = await _auditRepo.QueryRangeAsync(
            from: now.AddMinutes(-1),
            to: now.AddMinutes(1));
        Assert.Single(got);
        Assert.Equal("ThresholdWrite", got[0].Action);
        Assert.Equal("Success", got[0].Result);
    }
}
