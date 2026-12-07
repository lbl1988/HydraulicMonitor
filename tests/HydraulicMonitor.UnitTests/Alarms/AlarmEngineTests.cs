using HydraulicMonitor.Domain.Alarms;

namespace HydraulicMonitor.UnitTests.Alarms;

public class AlarmEngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    private static HydraulicSnapshot Snapshot(
        double pressure = 20.0,
        double temperature = 40.0,
        int level = 60,
        bool pumpFault = false)
        => new(pressure, temperature, level, PumpRunning: true, pumpFault);

    [Fact]
    public void 压力达到阈值并持续确认延时后触发()
    {
        var engine = new AlarmEngine(AlarmRuleSet.CreateDefault());

        Assert.Empty(engine.Evaluate(Snapshot(pressure: 25.0), HydraulicThresholds.Default, PlcHealth.Good, T0));
        Assert.Empty(engine.Evaluate(Snapshot(pressure: 25.0), HydraulicThresholds.Default, PlcHealth.Good, T0.AddSeconds(2)));

        var raised = Assert.Single(
            engine.Evaluate(Snapshot(pressure: 25.0), HydraulicThresholds.Default, PlcHealth.Good, T0.AddSeconds(3)));

        Assert.Equal(AlarmCodes.PressureHigh, raised.AlarmCode);
        Assert.Equal(AlarmTransitionKind.Raised, raised.Kind);
        Assert.Equal(AlarmState.Active, engine.GetState(AlarmCodes.PressureHigh));
    }

    [Fact]
    public void 液位低为二级报警()
    {
        var engine = new AlarmEngine(AlarmRuleSet.CreateDefault());

        engine.Evaluate(Snapshot(level: 10), HydraulicThresholds.Default, PlcHealth.Good, T0);
        var raised = Assert.Single(
            engine.Evaluate(Snapshot(level: 10), HydraulicThresholds.Default, PlcHealth.Good, T0.AddSeconds(5)));

        Assert.Equal(AlarmCodes.LevelLow, raised.AlarmCode);
        Assert.Equal(AlarmLevel.Level2, raised.Level);
    }

    [Fact]
    public void 通信故障时触发通信报警并冻结工艺报警计时()
    {
        var engine = new AlarmEngine(AlarmRuleSet.CreateDefault());
        var hot = Snapshot(pressure: 26.0);

        // 工艺条件成立但只持续了 1 秒，尚未确认
        Assert.Empty(engine.Evaluate(hot, HydraulicThresholds.Default, PlcHealth.Good, T0));

        // 通信中断：通信报警累计 2 秒后触发，工艺报警保持 PendingOn 并暂停计时
        Assert.Empty(engine.Evaluate(hot, HydraulicThresholds.Default, PlcHealth.CommunicationFault, T0.AddSeconds(1)));
        Assert.Empty(engine.Evaluate(hot, HydraulicThresholds.Default, PlcHealth.CommunicationFault, T0.AddSeconds(2)));

        var commRaised = Assert.Single(
            engine.Evaluate(hot, HydraulicThresholds.Default, PlcHealth.CommunicationFault, T0.AddSeconds(3)));
        Assert.Equal(AlarmCodes.CommunicationLoss, commRaised.AlarmCode);
        Assert.Equal(AlarmState.PendingOn, engine.GetState(AlarmCodes.PressureHigh));

        // 通信恢复后通信报警立即清除
        var commCleared = Assert.Single(
            engine.Evaluate(hot, HydraulicThresholds.Default, PlcHealth.Good, T0.AddSeconds(4)));
        Assert.Equal(AlarmTransitionKind.Cleared, commCleared.Kind);

        // 工艺报警需要用恢复后的有效数据重新累计满 3 秒
        Assert.Empty(engine.Evaluate(hot, HydraulicThresholds.Default, PlcHealth.Good, T0.AddSeconds(5)));

        var pressureRaised = Assert.Single(
            engine.Evaluate(hot, HydraulicThresholds.Default, PlcHealth.Good, T0.AddSeconds(6)));
        Assert.Equal(AlarmCodes.PressureHigh, pressureRaised.AlarmCode);
    }

    [Fact]
    public void 未知或重复的报警代码被拒绝()
    {
        Assert.Throws<ArgumentException>(() => new AlarmEngine(new[]
        {
            new AlarmRule("ALM-UNKNOWN", AlarmLevel.Level1, TimeSpan.Zero, TimeSpan.Zero),
        }));

        var duplicated = new[]
        {
            new AlarmRule(AlarmCodes.PressureHigh, AlarmLevel.Level1, TimeSpan.Zero, TimeSpan.Zero),
            new AlarmRule(AlarmCodes.PressureHigh, AlarmLevel.Level1, TimeSpan.Zero, TimeSpan.Zero),
        };

        Assert.Throws<ArgumentException>(() => new AlarmEngine(duplicated));
    }
}
