using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace NetMerge.Desktop;

// A tinted material with a clear edge and restrained specular light. No continuous
// animation or full-window blur is needed while network monitoring is idle.
public class GlassSurface : Border
{
    public bool NavigationMaterial {get;set;}
    public GlassSurface()
    {
        CornerRadius = new CornerRadius(23);
        BorderThickness = new Thickness(1);
        UpdateMaterial();
        SnapsToDevicePixels = true;
    }
    public void UpdateMaterial()
    {
        if (SystemParameters.HighContrast)
        {
            Background = SystemColors.WindowBrush;
            BorderBrush = SystemColors.WindowTextBrush;
            Effect = null;
            return;
        }
        bool glass = GlassMaterial.GetIsTranslucent(this);
        Background = new LinearGradientBrush(new GradientStopCollection {
            new(Color.FromArgb((byte)(glass ? NavigationMaterial?174:224 : 246),255,255,255),0),
            new(Color.FromArgb((byte)(glass ? NavigationMaterial?136:202 : 229),246,252,255),0.45),
            new(Color.FromArgb((byte)(glass ? NavigationMaterial?154:215 : 239),238,248,255),1)
        }, new Point(0, 0), new Point(1, 1));
        BorderBrush = new LinearGradientBrush(new GradientStopCollection {
            new(Colors.White,0),new(Color.FromArgb(220,255,255,255),0.4),
            new(Color.FromArgb(150,169,192,224),1)
        }, new Point(0, 0), new Point(0.8, 1));
        Effect = new DropShadowEffect { Color = Color.FromRgb(91, 119, 166), BlurRadius = 16, ShadowDepth = 4, Opacity = 0.09, RenderingBias = RenderingBias.Performance };
    }
}

public sealed class GlassBackdrop : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var rect = new Rect(0, 0, ActualWidth, ActualHeight);
        if (SystemParameters.HighContrast) { dc.DrawRectangle(SystemColors.WindowBrush, null, rect); return; }
        bool glass = GlassMaterial.GetIsTranslucent(this);
        dc.DrawRectangle(glass ? new SolidColorBrush(Color.FromArgb(136,241,248,255)) : new LinearGradientBrush(Color.FromRgb(225, 237, 253), Color.FromRgb(241, 241, 252), 35), null, rect);
        DrawGlow(dc, new Point(ActualWidth * 0.04, ActualHeight * 0.32), ActualWidth * 0.56, ActualHeight * 0.75, Color.FromArgb((byte)(glass ? 78 : 155), 163, 210, 255));
        DrawGlow(dc, new Point(ActualWidth * 0.9, ActualHeight * 0.06), ActualWidth * 0.48, ActualHeight * 0.66, Color.FromArgb((byte)(glass ? 68 : 135), 213, 191, 251));
        DrawGlow(dc, new Point(ActualWidth * 0.6, ActualHeight * 1.08), ActualWidth * 0.6, ActualHeight * 0.64, Color.FromArgb((byte)(glass ? 68 : 135), 173, 231, 219));
    }
    static void DrawGlow(DrawingContext dc, Point center, double rx, double ry, Color color)
    {
        dc.DrawEllipse(new RadialGradientBrush(color, Color.FromArgb(0, color.R, color.G, color.B)), null, center, rx, ry);
    }
}
