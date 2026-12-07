using HydraulicMonitor.Domain.Alarms;

namespace HydraulicMonitor.UnitTests.Alarms;

public class AlarmStateMachineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 8, 0, 0, TimeSpan.Zero);

    private static AlarmRule CreateRule(
        TimeSpan? delayOn = null,
        TimeSpan? delayOff = null,
        bool enabled = true,
        AlarmLevel level = AlarmLevel.Level1)
        => new(
            "ALM-PRESS-HI",
            level,
            delayOn ?? TimeSpan.FromSeconds(3),
            delayOff ?? TimeSpan.FromSeconds(5),
            enabled: enabled);

    private static AlarmStateMachine CreateActiveMachine()
    {
        var machine = new AlarmStateMachine(CreateRule());
        machine.Evaluate(true, T0);
        machine.Evaluate(true, T0.AddSeconds(3));
        return machine;
    }

    [Fact]
    public void 初始状态为Normal()
    {
        var machine = new AlarmStateMachine(CreateRule());

        Assert.Equal(AlarmState.Normal, machine.State);
        Assert.Null(machine.ConditionSinceUtc);
        Assert.Null(machine.ActiveSinceUtc);
    }

    [Fact]
    public void 确认延时未到时不触发()
    {
        var machine = new AlarmStateMachine(CreateRule());

        Assert.Null(machine.Evaluate(true, T0));
        Assert.Equal(AlarmState.PendingOn, machine.State);
        Assert.Equal(T0, machine.ConditionSinceUtc);

        // 2.9 秒未达到 3 秒确认延时
        Assert.Null(machine.Evaluate(true, T0.AddSeconds(2.9)));
        Assert.Equal(AlarmState.PendingOn, machine.State);
    }

    [Fact]
    public void 达到确认延时时触发一次并记录时间()
    {
        var machine = new AlarmStateMachine(CreateRule());
        machine.Evaluate(true, T0);

        var transition = machine.Evaluate(true, T0.AddSeconds(3));

        Assert.NotNull(transition);
        Assert.Equal(AlarmTransitionKind.Raised, transition!.Kind);
        Assert.Equal(AlarmState.PendingOn, transition.PreviousState);
        Assert.Equal(T0.AddSeconds(3), transition.OccurredAtUtc);
        Assert.Equal(AlarmState.Active, machine.State);
        Assert.Equal(T0.AddSeconds(3), machine.ActiveSinceUtc);
        Assert.Null(machine.ConditionSinceUtc);
    }

    [Fact]
    public void 确认延时内条件消失回到Normal且不产生事件()
    {
        var machine = new AlarmStateMachine(CreateRule());
        machine.Evaluate(true, T0);

        Assert.Null(machine.Evaluate(false, T0.AddSeconds(2)));
        Assert.Equal(AlarmState.Normal, machine.State);
        Assert.Null(machine.ConditionSinceUtc);

        // 重新计时：从 T0+2.5 起持续 3 秒才应触发
        Assert.Null(machine.Evaluate(true, T0.AddSeconds(2.5)));
        Assert.Null(machine.Evaluate(true, T0.AddSeconds(5.4)));
        Assert.Equal(AlarmState.PendingOn, machine.State);
        Assert.NotNull(machine.Evaluate(true, T0.AddSeconds(5.5)));
    }

    [Fact]
    public void 触发后条件持续满足不重复触发()
    {
        var machine = CreateActiveMachine();

        Assert.Null(machine.Evaluate(true, T0.AddSeconds(4)));
        Assert.Null(machine.Evaluate(true, T0.AddSeconds(30)));
        Assert.Equal(AlarmState.Active, machine.State);
    }

    [Fact]
    public void 条件消失后进入PendingOff且恢复延时未到不清除()
    {
        var machine = CreateActiveMachine();

        Assert.Null(machine.Evaluate(false, T0.AddSeconds(10)));
        Assert.Equal(AlarmState.PendingOff, machine.State);
        Assert.Equal(T0.AddSeconds(10), machine.ConditionSinceUtc);

        Assert.Null(machine.Evaluate(false, T0.AddSeconds(14.9)));
        Assert.Equal(AlarmState.PendingOff, machine.State);
        Assert.Equal(T0.AddSeconds(3), machine.ActiveSinceUtc);
    }

    [Fact]
    public void 恢复延时到达时产生Cleared并回到Normal()
    {
        var machine = CreateActiveMachine();
        machine.Evaluate(false, T0.AddSeconds(10));

        var transition = machine.Evaluate(false, T0.AddSeconds(15));

        Assert.NotNull(transition);
        Assert.Equal(AlarmTransitionKind.Cleared, transition!.Kind);
        Assert.Equal(AlarmState.PendingOff, transition.PreviousState);
        Assert.Equal(T0.AddSeconds(15), transition.OccurredAtUtc);
        Assert.Equal(AlarmState.Normal, machine.State);
        Assert.Null(machine.ActiveSinceUtc);
        Assert.Null(machine.ConditionSinceUtc);
    }

    [Fact]
    public void 恢复延时内条件重新成立时回到Active且不产生事件()
    {
        var machine = CreateActiveMachine();
        machine.Evaluate(false, T0.AddSeconds(10));

        Assert.Null(machine.Evaluate(true, T0.AddSeconds(12)));
        Assert.Equal(AlarmState.Active, machine.State);
        Assert.Equal(T0.AddSeconds(3), machine.ActiveSinceUtc);

        // 再次消失后，恢复延时必须重新累计
        Assert.Null(machine.Evaluate(false, T0.AddSeconds(20)));
        Assert.Null(machine.Evaluate(false, T0.AddSeconds(24.9)));
        Assert.NotNull(machine.Evaluate(false, T0.AddSeconds(25)));
        Assert.Equal(AlarmState.Normal, machine.State);
    }

    [Fact]
    public void 延时为零时立即触发与立即清除()
    {
        var machine = new AlarmStateMachine(CreateRule(TimeSpan.Zero, TimeSpan.Zero));

        var raised = machine.Evaluate(true, T0);
        Assert.NotNull(raised);
        Assert.Equal(AlarmTransitionKind.Raised, raised!.Kind);
        Assert.Equal(AlarmState.Active, machine.State);

        var cleared = machine.Evaluate(false, T0.AddSeconds(1));
        Assert.NotNull(cleared);
        Assert.Equal(AlarmTransitionKind.Cleared, cleared!.Kind);
        Assert.Equal(AlarmState.Normal, machine.State);
    }

    [Fact]
    public void 规则禁用时不产生任何状态迁移()
    {
        var machine = new AlarmStateMachine(CreateRule(enabled: false));

        Assert.Null(machine.Evaluate(true, T0));
        Assert.Null(machine.Evaluate(true, T0.AddSeconds(100)));
        Assert.Equal(AlarmState.Normal, machine.State);
        Assert.Null(machine.ConditionSinceUtc);
    }

    [Fact]
    public void 条件抖动时只触发一次()
    {
        // 真 2 秒、假 2 秒交替，模拟阈值附近的来回波动
        var conditions = new[] { true, true, false, false, true, true, false, false, true, true, false, false };
        var machine = new AlarmStateMachine(CreateRule());

        AlarmTransition? lastTransition = null;
        for (var i = 0; i < conditions.Length; i++)
        {
            lastTransition = machine.Evaluate(conditions[i], T0.AddSeconds(i)) ?? lastTransition;
        }

        Assert.Null(lastTransition);
        Assert.Equal(AlarmState.Normal, machine.State);
    }

    [Fact]
    public void 事件携带报警代码与级别()
    {
        var machine = new AlarmStateMachine(CreateRule(level: AlarmLevel.Level2));
        machine.Evaluate(true, T0);

        var transition = machine.Evaluate(true, T0.AddSeconds(3));

        Assert.NotNull(transition);
        Assert.Equal("ALM-PRESS-HI", transition!.AlarmCode);
        Assert.Equal(AlarmLevel.Level2, transition.Level);
    }

    [Fact]
    public void 负延时被拒绝()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => CreateRule(delayOn: TimeSpan.FromSeconds(-1)));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => CreateRule(delayOff: TimeSpan.FromSeconds(-1)));
    }
}
