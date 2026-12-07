using HydraulicMonitor.Application.Thresholds;
using HydraulicMonitor.Contracts.Plc;

namespace HydraulicMonitor.UnitTests.Thresholds;

public sealed class ThresholdValidationServiceTests
{
    [Fact]
    public void DefaultThresholds_Validate_Valid()
    {
        var result = ThresholdValidationService.Validate(PlcThresholds.Default);
        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void PressureOutOfRange_ReturnsError()
    {
        var t = PlcThresholds.Default with { PressureHi = 50.0 }; // > 40
        var result = ThresholdValidationService.Validate(t);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("压力上限"));
    }

    [Fact]
    public void TempLowerThanRecovery_ReturnsError()
    {
        var t = PlcThresholds.Default with { TemperatureHi = 55.0, TemperatureHiClear = 58.0 };
        var result = ThresholdValidationService.Validate(t);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("温度上限"));
    }

    [Fact]
    public void LevelHigherThanRecovery_ReturnsError()
    {
        var t = PlcThresholds.Default with { LevelLo = 20, LevelLoClear = 15 };
        var result = ThresholdValidationService.Validate(t);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("液位下限"));
    }

    [Fact]
    public void SmallPressureHysteresis_GivesWarning()
    {
        // PressureHi=25, PressureHiClear=24 → 回差 1.0 MPa ≥ 建议 0.5，无警告
        var t = PlcThresholds.Default with { PressureHiClear = 24.8 }; // 回差 0.2 MPa
        var result = ThresholdValidationService.Validate(t);
        Assert.True(result.IsValid); // 警告不算错误
        Assert.NotEmpty(result.Warnings);
        Assert.Contains(result.Warnings, w => w.Contains("压力回差"));
    }

    [Fact]
    public void AllFieldsOutOfRange_MultipleErrors()
    {
        var t = PlcThresholds.Default with
        {
            PressureHi = -5,
            PressureHiClear = -6,
            TemperatureHi = 150,
            TemperatureHiClear = 140,
            LevelLo = 120,
            LevelLoClear = -10
        };
        var result = ThresholdValidationService.Validate(t);
        Assert.False(result.IsValid);
        Assert.True(result.Errors.Count >= 3);
    }
}
