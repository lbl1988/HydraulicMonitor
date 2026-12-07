using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace HydraulicMonitor.App.Views;

/// <summary>
/// 自绘双折线趋势图（替代 LiveCharts2——其 SkiaSharp 回退资产在本机运行期渲染崩溃）。
/// 绑定两个 INotifyCollectionChanged 集合（压力/温度），集合变化自动重绘。
/// 支持双 Y 轴量程（左：压力 MPa；右：温度 ℃）、背景网格与最新值标签。
/// </summary>
public sealed class TrendChart : FrameworkElement
{
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0)), 1);
    private static readonly Pen PressurePen = new(new SolidColorBrush(Color.FromRgb(0x19, 0x76, 0xD2)), 2);
    private static readonly Pen TempPen = new(new SolidColorBrush(Color.FromRgb(0xEF, 0x6C, 0x00)), 2);
    private static readonly Typeface LabelFont = new("Segoe UI");

    static TrendChart()
    {
        GridPen.Freeze();
        PressurePen.Freeze();
        TempPen.Freeze();
    }

    public static readonly DependencyProperty PressureValuesProperty =
        DependencyProperty.Register(nameof(PressureValues), typeof(System.Collections.IEnumerable),
            typeof(TrendChart), new FrameworkPropertyMetadata(null, OnSeriesChanged));

    public static readonly DependencyProperty TempValuesProperty =
        DependencyProperty.Register(nameof(TempValues), typeof(System.Collections.IEnumerable),
            typeof(TrendChart), new FrameworkPropertyMetadata(null, OnSeriesChanged));

    public System.Collections.IEnumerable? PressureValues
    {
        get => (System.Collections.IEnumerable?)GetValue(PressureValuesProperty);
        set => SetValue(PressureValuesProperty, value);
    }

    public System.Collections.IEnumerable? TempValues
    {
        get => (System.Collections.IEnumerable?)GetValue(TempValuesProperty);
        set => SetValue(TempValuesProperty, value);
    }

    private static void OnSeriesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (TrendChart)d;
        chart.Unhook(e.OldValue as INotifyCollectionChanged);
        chart.Hook(e.NewValue as INotifyCollectionChanged);
        chart.InvalidateVisual();
    }

    private void Hook(INotifyCollectionChanged? collection)
    {
        if (collection is not null) collection.CollectionChanged += OnCollectionChanged;
    }

    private void Unhook(INotifyCollectionChanged? collection)
    {
        if (collection is not null) collection.CollectionChanged -= OnCollectionChanged;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 40 || h < 40) return;

        // 背景与网格
        dc.DrawRectangle(new SolidColorBrush(Colors.White), null, new Rect(0, 0, w, h));
        const int gridLines = 5;
        for (var i = 1; i < gridLines; i++)
        {
            var y = h * i / gridLines;
            dc.DrawLine(GridPen, new Point(0, y), new Point(w, y));
        }

        var pressure = Snapshot(PressureValues);
        var temp = Snapshot(TempValues);

        // 压力量程 0~40 MPa，温度量程 0~100 ℃（与规格书物理量程一致）
        DrawSeries(dc, pressure, w, h, 0, 40, PressurePen);
        DrawSeries(dc, temp, w, h, 0, 100, TempPen);

        // 最新值标签
        if (pressure.Count > 0)
        {
            DrawLabel(dc, $"压力 {pressure[^1]:F2} MPa", new Point(8, 4), PressurePen.Brush);
        }
        if (temp.Count > 0)
        {
            DrawLabel(dc, $"温度 {temp[^1]:F1} ℃", new Point(8, 22), TempPen.Brush);
        }
    }

    private static List<double> Snapshot(System.Collections.IEnumerable? source)
    {
        var list = new List<double>();
        if (source is null) return list;
        foreach (var item in source)
        {
            if (item is double d) list.Add(d);
            else if (item is float f) list.Add(f);
        }
        return list;
    }

    private static void DrawSeries(
        DrawingContext dc, List<double> values, double w, double h,
        double min, double max, Pen pen)
    {
        if (values.Count < 2) return;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var stepX = w / Math.Max(values.Count - 1, 1);
            for (var i = 0; i < values.Count; i++)
            {
                var normalized = (values[i] - min) / (max - min);
                normalized = Math.Clamp(normalized, 0, 1);
                var x = i * stepX;
                var y = h - normalized * h;
                if (i == 0) ctx.BeginFigure(new Point(x, y), false, false);
                else ctx.LineTo(new Point(x, y), true, false);
            }
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static void DrawLabel(DrawingContext dc, string text, Point pos, Brush brush)
    {
        var formatted = new FormattedText(
            text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            LabelFont, 12, brush, 1.0);
        dc.DrawText(formatted, pos);
    }
}
