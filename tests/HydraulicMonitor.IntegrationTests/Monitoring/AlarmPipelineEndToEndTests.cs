using HydraulicMonitor.Application.Monitoring;
using HydraulicMonitor.Contracts.Plc;
using HydraulicMonitor.Domain.Alarms;
using HydraulicMonitor.IntegrationTests.Fakes;

namespace HydraulicMonitor.IntegrationTests.Monitoring;

public class AlarmPipelineEndToEndTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task 压力超限与恢复_端到端产生一对报警()
    {
        var snapshots = new List<PlcSnapshot>();
        for (var i = 0; i < 40; i++)
        {
            var pressure = i < 5 ? 24.0 : i < 20 ? 25.5 : 23.0;
            snapshots.Add(Sample(i, pressure));
        }

        var driver = new FakePlcDriver(snapshots);
        var engine = new AlarmEngine(AlarmRuleSet.CreateDefault());
        var now = T0;
        var service = new MonitorService(driver, engine, () => now);
        var transitions = new List<AlarmTransition>();
        service.AlarmTransitioned += (_, transition) => transitions.Add(transition);

        await driver.ConnectAsync();
        for (var i = 0; i < snapshots.Count; i++)
        {
            now = T0.AddSeconds(i);
            await service.PollOnceAsync();
        }

        var raised = transitions.Single(t => t.Kind == AlarmTransitionKind.Raised);
        var cleared = transitions.Single(t => t.Kind == AlarmTransitionKind.Cleared);

        Assert.Equal(AlarmCodes.PressureHigh, raised.AlarmCode);
        Assert.Equal(T0.AddSeconds(8), raised.OccurredAtUtc);
        Assert.Equal(AlarmCodes.PressureHigh, cleared.AlarmCode);
        Assert.Equal(T0.AddSeconds(25), cleared.OccurredAtUtc);
        Assert.Equal(AlarmState.Normal, engine.GetState(AlarmCodes.PressureHigh));
    }

    [Fact]
    public async Task 通信中断触发通信报警_恢复后立即清除()
    {
        var snapshots = Enumerable.Range(0, 20).Select(i => Sample(i, 20.0)).ToList();
        var driver = new FakePlcDriver(snapshots);
        var engine = new AlarmEngine(AlarmRuleSet.CreateDefault());
        var now = T0;
        var service = new MonitorService(driver, engine, () => now);
        var transitions = new List<AlarmTransition>();
        service.AlarmTransitioned += (_, transition) => transitions.Add(transition);

        await driver.ConnectAsync();
        now = T0;
        Assert.NotNull(await service.PollOnceAsync());

        driver.SetConnectionState(PlcConnectionState.Faulted);
        for (var i = 1; i <= 3; i++)
        {
            now = T0.AddSeconds(i);
            Assert.Null(await service.PollOnceAsync());
        }

        var raised = transitions.Single(t => t.Kind == AlarmTransitionKind.Raised);
        Assert.Equal(AlarmCodes.CommunicationLoss, raised.AlarmCode);
        Assert.Equal(T0.AddSeconds(3), raised.OccurredAtUtc);
        Assert.All(transitions, t => Assert.Equal(AlarmCodes.CommunicationLoss, t.AlarmCode));

        driver.SetConnectionState(PlcConnectionState.Connected);
        now = T0.AddSeconds(4);
        Assert.NotNull(await service.PollOnceAsync());

        var cleared = transitions.Single(t => t.Kind == AlarmTransitionKind.Cleared);
        Assert.Equal(AlarmCodes.CommunicationLoss, cleared.AlarmCode);
        Assert.Equal(T0.AddSeconds(4), cleared.OccurredAtUtc);
    }

    [Fact]
    public async Task 心跳停滞触发PLC停机报警_心跳恢复后清除()
    {
        var snapshots = new List<PlcSnapshot>();
        for (var i = 0; i < 20; i++)
        {
            var heartbeat = i < 8 ? (short)1 : (short)(i - 6);
            snapshots.Add(Sample(i, 20.0) with { Heartbeat = heartbeat });
        }

        var driver = new FakePlcDriver(snapshots);
        var engine = new AlarmEngine(AlarmRuleSet.CreateDefault());
        var now = T0;
        var service = new MonitorService(driver, engine, () => now);
        var transitions = new List<AlarmTransition>();
        service.AlarmTransitioned += (_, transition) => transitions.Add(transition);

        await driver.ConnectAsync();
        for (var i = 0; i < 15; i++)
        {
            now = T0.AddSeconds(i);
            await service.PollOnceAsync();
        }

        var raised = transitions.Single(t => t.Kind == AlarmTransitionKind.Raised);
        var cleared = transitions.Single(t => t.Kind == AlarmTransitionKind.Cleared);

        Assert.Equal(AlarmCodes.PlcStopped, raised.AlarmCode);
        Assert.Equal(T0.AddSeconds(5), raised.OccurredAtUtc);
        Assert.Equal(AlarmCodes.PlcStopped, cleared.AlarmCode);
        Assert.Equal(T0.AddSeconds(10), cleared.OccurredAtUtc);
        Assert.Equal(AlarmState.Normal, engine.GetState(AlarmCodes.PlcStopped));
    }

    private static PlcSnapshot Sample(int second, double pressure) => new(
        PressureMpa: pressure,
        TemperatureC: 40.0,
        LevelPercent: 60,
        PumpRunning: true,
        PumpFault: false,
        Heartbeat: (short)(second + 1),
        Quality: PlcSampleQuality.Good,
        TimestampUtc: T0.AddSeconds(second));
}
