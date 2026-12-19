using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace NetMerge.Desktop;

public sealed class SpeedChart : FrameworkElement
{
    readonly Queue<(double Down, double Up)> samples = new();
    public SpeedChart() { Height = 140; MinWidth = 300; System.Windows.Automation.AutomationProperties.SetName(this, "直近4分間の通信速度グラフ"); }
    public void Add(double down, double up) { samples.Enqueue((down, up)); while (samples.Count > 120) samples.Dequeue(); InvalidateVisual(); }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc); double w = ActualWidth, h = ActualHeight - 22; if (w <= 60 || h <= 20) return;
        double peak = 1; foreach (var p in samples) peak = Math.Max(peak, Math.Max(p.Down, p.Up)); peak = Math.Ceiling(peak / 10) * 10;
        var muted = new SolidColorBrush(Color.FromRgb(76, 99, 128)); var grid = new Pen(new SolidColorBrush(Color.FromRgb(224, 232, 239)), 1);
        for (int i = 0; i < 4; i++) { double y = h * i / 3; dc.DrawLine(grid, new Point(48, y), new Point(w, y)); var label = new FormattedText((peak * (1 - i / 3.0)).ToString("0", CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, muted, VisualTreeHelper.GetDpi(this).PixelsPerDip); dc.DrawText(label, new Point(0, y - 5)); }
        var data = samples.ToArray(); if (data.Length > 1) { Draw(dc, data, w, h, peak, true, Color.FromRgb(37, 99, 235)); Draw(dc, data, w, h, peak, false, Color.FromRgb(13, 148, 136)); }
        var caption = new FormattedText("Mbps     ·     2秒ごとに更新                                     最新 →", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Yu Gothic UI"), 11, muted, VisualTreeHelper.GetDpi(this).PixelsPerDip); dc.DrawText(caption, new Point(0, h + 6));
    }
    static void Draw(DrawingContext dc, (double Down, double Up)[] data, double w, double h, double peak, bool down, Color color)
    {
        var geometry = new StreamGeometry(); using (var c = geometry.Open()) { for (int i = 0; i < data.Length; i++) { double x = 48 + (w - 48) * (120 - data.Length + i) / 119; var p = new Point(x, h * (1 - (down ? data[i].Down : data[i].Up) / peak)); if (i == 0) c.BeginFigure(p, false, false); else c.LineTo(p, true, false); } }
        geometry.Freeze(); dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), 2), geometry);
    }
}
