using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace NetMerge.Desktop;

public sealed partial class MainWindow
{
    void BuildStyles()
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/NetMerge.Desktop;component/GlassTheme.xaml", UriKind.Relative) });
        if (SystemParameters.HighContrast)
        {
            Resources["InkBrush"] = SystemColors.WindowTextBrush;
            Resources["MutedBrush"] = SystemColors.WindowTextBrush;
            Resources["ControlBrush"] = SystemColors.WindowBrush;
            Resources["ControlHoverBrush"] = SystemColors.ControlBrush;
            Resources["ControlPressedBrush"] = SystemColors.ControlBrush;
            Resources["StrokeBrush"] = SystemColors.WindowTextBrush;
            Resources["PrimaryBrush"] = SystemColors.HighlightBrush;
            Resources["PrimaryHoverBrush"] = SystemColors.HighlightBrush;
            Resources["PrimaryPressedBrush"] = SystemColors.HighlightBrush;
            Resources["PrimaryTextBrush"] = SystemColors.HighlightTextBrush;
            Resources["FocusBrush"] = SystemColors.HighlightBrush;
            Resources["TableHeaderBrush"] = SystemColors.ControlBrush;
        }
    }

    Button BuildShell()
    {
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(264) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Content = root;
        var backdrop = new GlassBackdrop { IsHitTestVisible = false }; Grid.SetColumnSpan(backdrop, 2); root.Children.Add(backdrop);
        var sidebar = new GlassSurface {NavigationMaterial=true,CornerRadius = new CornerRadius(27), Padding = new Thickness(16, 24, 16, 18), Margin = new Thickness(16, 16, 8, 16) };
        root.Children.Add(sidebar);
        var side = new DockPanel(); sidebar.Child = side;
        var bottom = new StackPanel(); DockPanel.SetDock(bottom, Dock.Bottom); side.Children.Add(bottom);
        sidebarStatus.Text = "エンジンを起動しています"; sidebarStatus.Foreground = Muted; sidebarStatus.FontSize = 13; sidebarStatus.LineHeight = 21; sidebarStatus.TextWrapping = TextWrapping.Wrap;
        bottom.Children.Add(new Border { Child = sidebarStatus, Background = BrushOf("#8AFFFFFF"), BorderBrush = BrushOf("#B8FFFFFF"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 14) });
        var quit = Button("エンジンも終了", Quit); bottom.Children.Add(quit);
        var navigation = new StackPanel(); side.Children.Add(navigation);
        var brandRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 8) };
        var mark = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(14), Background = (Brush)FindResource("PrimaryBrush"), Child = new TextBlock { Text = "↗", FontFamily = new FontFamily("Segoe UI"), FontSize = 28, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        brandRow.Children.Add(mark); brandRow.Children.Add(new TextBlock { Text = "NetMerge", FontFamily = new FontFamily("Segoe UI"), FontSize = 25, FontWeight = FontWeights.SemiBold, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 0, 0) }); navigation.Children.Add(brandRow);
        brandRow.Margin=new Thickness(4,0,0,34);
        foreach (var (id, label, icon) in new[] { ("overview", "概況", "\uE80F"), ("links", "回線・通信量", "\uE701"), ("rules", "アプリ別ルール", "\uE8A5"), ("diagnostics", "診断・レポート", "\uE9D9"), ("settings", "設定", "\uE713") })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = icon, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 18, Width = 30, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = row, Style = (Style)FindResource("NavigationButton") }; AutomationProperties.SetName(b, label);
            b.Click += (sender, args) => Navigate(id);
            nav[id] = b; navigation.Children.Add(b);
        }
        var main = new DockPanel { Margin = new Thickness(22, 24, 24, 20) }; Grid.SetColumn(main, 1); root.Children.Add(main);
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 14) }; DockPanel.SetDock(top, Dock.Top); main.Children.Add(top);
        var merge = Button("通信を開始", ToggleMerging, true); DockPanel.SetDock(merge, Dock.Right); top.Children.Add(merge);
        var retry = Button("再接続", Connect); retry.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(retry, Dock.Right); top.Children.Add(retry);
        reconnectButton=retry;
        stateText.Text = "接続を準備しています"; stateText.FontSize = 13; stateText.FontWeight = FontWeights.SemiBold; stateText.Foreground = Muted; stateText.VerticalAlignment = VerticalAlignment.Center;
        busyIndicator.Margin=new Thickness(14,0,10,0);DockPanel.SetDock(busyIndicator,Dock.Right);top.Children.Add(busyIndicator);
        var stateChip = new GlassSurface {NavigationMaterial=true,Child = stateText, CornerRadius = new CornerRadius(18), Padding = new Thickness(14, 9, 14, 9), HorizontalAlignment = HorizontalAlignment.Left, Effect = null }; top.Children.Add(stateChip);
        banner.TextWrapping = TextWrapping.Wrap; banner.Padding = new Thickness(14, 10, 14, 10); banner.Background = BrushOf("#DCEBFAFF"); banner.Foreground = Ink; banner.Visibility = Visibility.Collapsed; banner.Margin = new Thickness(0, 0, 0, 16); banner.FontSize = 13; AutomationProperties.SetLiveSetting(banner, AutomationLiveSetting.Polite); DockPanel.SetDock(banner, Dock.Top); main.Children.Add(banner);
        main.Children.Add(content);
        return merge;
    }
}
