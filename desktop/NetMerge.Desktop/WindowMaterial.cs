using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace NetMerge.Desktop;

public static class GlassMaterial
{
    public static readonly DependencyProperty IsTranslucentProperty = DependencyProperty.RegisterAttached(
        "IsTranslucent", typeof(bool), typeof(GlassMaterial),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits, Changed));
    public static bool GetIsTranslucent(DependencyObject element) => (bool)element.GetValue(IsTranslucentProperty);
    public static void SetIsTranslucent(DependencyObject element, bool value) => element.SetValue(IsTranslucentProperty, value);
    static void Changed(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is GlassSurface surface) surface.UpdateMaterial();
        if (element is GlassBackdrop backdrop) backdrop.InvalidateVisual();
    }
}

// Keep the normal, hardware-composited WPF window: no layered-window opacity or
// software BlurEffect on the text. DWM supplies the blur behind the client area.
public sealed class WindowMaterial : IDisposable
{
    readonly Window window;
    readonly HwndSource source;
    public bool Enabled { get; private set; }
    public bool Active { get; private set; }
    const string PreferenceKey = @"Software\NetMerge\Desktop";
    public WindowMaterial(Window target)
    {
        window = target;
        source = HwndSource.FromHwnd(new WindowInteropHelper(target).Handle);
        using var key = Registry.CurrentUser.OpenSubKey(PreferenceKey);
        Enabled = key?.GetValue("GlassEnabled") is not int value || value != 0;
        source.AddHook(Message);
        Update();
    }
    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(PreferenceKey);
        key.SetValue("GlassEnabled", enabled ? 1 : 0, RegistryValueKind.DWord);
        Enabled = enabled;
        Update();
    }
    static bool SystemTransparencyEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("EnableTransparency") is not int value || value != 0;
    }
    void Update()
    {
        bool supported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);
        bool desired = supported && Enabled && !SystemParameters.HighContrast && SystemTransparencyEnabled();
        Active = false;
        if (supported)
        {
            int material = desired ? 3 : 1; // DWMSBT_TRANSIENTWINDOW / DWMSBT_NONE
            int light = 0;
            DwmSetWindowAttribute(source.Handle, 20, ref light, sizeof(int));
            if (DwmSetWindowAttribute(source.Handle, 38, ref material, sizeof(int)) >= 0 && desired)
            {
                var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                Active = DwmExtendFrameIntoClientArea(source.Handle, ref margins) >= 0;
            }
            if (!Active)
            {
                var margins = new Margins();
                DwmExtendFrameIntoClientArea(source.Handle, ref margins);
            }
        }
        source.CompositionTarget.BackgroundColor = Active ? Colors.Transparent : Color.FromRgb(241, 246, 253);
        window.Background = Active ? Brushes.Transparent : SystemParameters.HighContrast ? SystemColors.WindowBrush : new SolidColorBrush(Color.FromRgb(241, 246, 253));
        GlassMaterial.SetIsTranslucent(window, Active);
    }
    IntPtr Message(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message is 0x001A or 0x0320 or 0x031E) window.Dispatcher.BeginInvoke((Action)Update);
        return IntPtr.Zero;
    }
    public void Dispose() => source.RemoveHook(Message);
    [StructLayout(LayoutKind.Sequential)] struct Margins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
}
