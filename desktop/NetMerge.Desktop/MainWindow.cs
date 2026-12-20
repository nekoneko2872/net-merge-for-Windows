using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace NetMerge.Desktop;

public sealed partial class MainWindow : Window
{
    readonly EngineClient engine;
    readonly bool inspect;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer messageTimer = new() {Interval=TimeSpan.FromSeconds(6)};
    readonly ObservableCollection<LinkView> links = new();
    readonly HashSet<string> notified = new();
    readonly ContentControl content = new();
    readonly TextBlock banner = new();
    readonly TextBlock stateText = new();
    readonly TextBlock totalDown = new();
    readonly TextBlock totalUp = new();
    readonly TextBlock totalUsage = new();
    readonly TextBlock memory = new();
    readonly TextBlock sidebarStatus = new();
    readonly TextBlock runtimeInfo = new(){TextWrapping=TextWrapping.Wrap};
    readonly StackPanel diagnoses = new();
    readonly StackPanel eventsPanel = new();
    readonly SpeedChart chart = new();
    readonly Button mergeButton;
    readonly Forms.NotifyIcon tray;
    WindowMaterial? windowMaterial;
    Button? reconnectButton;
    readonly BusyIndicator busyIndicator = new();
    readonly Dictionary<string, Button> nav = new();
    readonly Dictionary<string, Button> presetButtons = new();
    Config settings = new();
    Status current = new();
    bool connected, refreshing, working, quitting;
    bool resumeMerging;
    string selectedPage = "overview";
    static readonly Brush Ink = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : BrushOf("#172B49"), Muted = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : BrushOf("#2E4764"), Accent = BrushOf("#245CC8"), Line = BrushOf("#D3E0F0");
    public MainWindow(EngineClient client, bool readOnly, bool startMerging=false)
    {
        resumeMerging=startMerging;
        engine = client; inspect = readOnly; Title = "NetMerge" + (inspect ? " · 確認モード" : ""); Width = 1380; Height = 920; MinWidth = 1120; MinHeight = 760; WindowStartupLocation = WindowStartupLocation.CenterScreen; Background = BrushOf("#F5F8FC"); FontFamily = new FontFamily("Yu Gothic UI, Segoe UI"); FontSize = 15; Foreground = Ink;
        BuildStyles();
        mergeButton = BuildShell();
        messageTimer.Tick+=(s,e)=>{messageTimer.Stop();banner.Visibility=Visibility.Collapsed;};
        SourceInitialized += (s, e) => windowMaterial = new WindowMaterial(this);
        Closed += (s, e) => windowMaterial?.Dispose();
        tray = new Forms.NotifyIcon { Icon = System.Drawing.SystemIcons.Application, Text = "NetMerge", Visible = true };
        var menu = new Forms.ContextMenuStrip(); menu.Items.Add("NetMergeを開く", null, (s, e) => Dispatcher.Invoke(ShowWindow)); menu.Items.Add("一時停止 / 再開", null, (s, e) => Dispatcher.InvokeAsync(async () => await Run(ToggleMerging))); menu.Items.Add("エンジンも終了", null, (s, e) => Dispatcher.InvokeAsync(async () => await Run(Quit))); tray.ContextMenuStrip = menu; tray.DoubleClick += (s, e) => Dispatcher.Invoke(ShowWindow);
        InitializeUpdates();
        Loaded += async (s, e) => await Run(Connect); timer.Tick += async (s, e) => await Refresh(); IsVisibleChanged += (s, e) => timer.Interval = TimeSpan.FromSeconds(IsVisible && WindowState != WindowState.Minimized ? 2 : 15); StateChanged += (s, e) => timer.Interval = TimeSpan.FromSeconds(IsVisible && WindowState != WindowState.Minimized ? 2 : 15);
        Closing += (s, e) => { if (!quitting) { e.Cancel = true; Hide(); tray.ShowBalloonTip(2500, "NetMerge", "通知領域で動作を続けます。終了するには「エンジンも終了」を選んでください。", Forms.ToolTipIcon.Info); } };
        content.Content=Text("接続を準備しています…",14,Muted);
    }
    static SolidColorBrush BrushOf(string color) { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); brush.Freeze(); return brush; }
    static TextBlock Text(string text, double size = 14, Brush? brush = null, FontWeight? weight = null) => new() { Text = text, FontSize = size, Foreground = brush ?? Ink, FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap };
    Button Button(string title, Func<Task> action, bool primary = false) { var b = new Button { Content = title }; AutomationProperties.SetName(b, title); if (primary) b.Tag = "primary"; b.Click += async (s, e) => await Run(action); return b; }
    async Task Run(Func<Task> action)
    {
        if(working)return;
        working=true;SetBusy(true,"処理中…");
        try {await action();}catch(Exception e){ShowMessage(e.Message,true);}
        finally {working=false;SetBusy(false,"");}
    }
    void SetBusy(bool busy,string message)
    {
        busyIndicator.SetBusy(busy,message);content.IsEnabled=!busy;
        if(reconnectButton!=null)reconnectButton.IsEnabled=!busy;
        mergeButton.IsEnabled=!busy&&!inspect;
        if(busy)mergeButton.Content=current.Mode=="merging"?"停止しています…":"接続しています…";
        else mergeButton.Content=current.Mode=="merging"?"通信を一時停止":"通信を開始";
        AutomationProperties.SetName(mergeButton,mergeButton.Content.ToString());
    }
    void ShowMessage(string message, bool error = false) { messageTimer.Stop();banner.Text = message; banner.Background = BrushOf(error ? "#FFF0EF" : "#EDF5FF"); banner.Foreground = BrushOf(error ? "#9A2D26" : "#234C77"); banner.Visibility = Visibility.Visible;if(!error)messageTimer.Start(); }
    async Task Connect()
    {
        ShowMessage(inspect ? "確認モードで実際の回線情報を読み込みます。通信経路は変更しません。" : "通信エンジンへ接続しています。");
        await engine.ConnectAsync();
        settings = await engine.Get<Config>("/api/settings"); connected = true;
        await Refresh();
        if(resumeMerging&&!inspect) { resumeMerging=false; await engine.Post("/api/merging",new{on=true}); await Refresh(); }
        if(current.BalancingVersion>=2 && string.IsNullOrEmpty(current.LastError)) ShowMessage(inspect ? "確認モード · 回線情報は実データです。通信を開始するには通常起動してください。" : current.Mode=="merging" ? "通信中です。回線の割り当て状況は「診断・レポート」で確認できます。" : "接続しました。回線設定を確認してから通信を開始できます。");
        Navigate(selectedPage); timer.Start();
    }
    async Task ToggleMerging() { if (!connected) throw new InvalidOperationException("先にエンジンへ接続してください。"); bool on=current.Mode!="merging";SetBusy(true,on?"接続しています…":"停止しています…");await engine.Post("/api/merging",new{on});await Refresh();ShowMessage(on?"通信を開始しました。":"通信を一時停止しました。"); }
    async Task Refresh()
    {
        if (!connected || refreshing) return; refreshing = true;
        try
        {
            current = await engine.Get<Status>("/api/status");
            if(current.CalibrationAvailable)await RefreshCalibration();
            if(current.BalancingVersion<2)ShowMessage("以前の通信エンジンが動作しています。上下別の重み付けを利用するには、既存のエンジンを終了して更新版を通常起動してください。",true);
            foreach (var notice in current.Notices) { if (notified.Add(notice.ID)) tray.ShowBalloonTip(5000, "NetMerge · 通信量のお知らせ", notice.Message, Forms.ToolTipIcon.Warning); }
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            stateText.Text=current.ConnectionLabel;stateText.Foreground = current.Mode == "merging" ? BrushOf("#087F6D") : Muted;
            if(!working)mergeButton.Content=current.Mode=="merging"?"通信を一時停止":"通信を開始"; mergeButton.IsEnabled=!inspect&&!working;
            AutomationProperties.SetName(mergeButton, mergeButton.Content.ToString());
            sidebarStatus.Text = $"ENGINE {current.Version}\n{current.Links.Count} 本の回線を検出\nCPU {current.CPUPercent:N1}% · {current.MemoryMB:N1} MB";
            runtimeInfo.Text=$"通信判断・中継：CPU {current.CPUThreads} スレッド / {current.CPUCount} 論理CPU\n通信先の転送履歴：{current.WorkloadModels:N0} 件（最大4,096件・メモリ内）\n画面のGPU描画：Tier {RenderCapability.Tier>>16}\n新規接続の予測には上下の空き帯域と過去の転送量を使います。既存のTCP接続は元の回線を維持します。";
            totalDown.Text = $"{current.DownMbps:N1}"; totalUp.Text = $"{current.UpMbps:N1}"; totalUsage.Text = $"{current.Links.Sum(l => l.UsageGB):N2}"; memory.Text = $"{current.MemoryMB:N1}";
            if (selectedPage == "overview") chart.Add(current.DownMbps, current.UpMbps);
            foreach (var preset in presetButtons) preset.Value.Tag = preset.Key == current.Preset ? "primary" : null;
            foreach (var stale in links.Where(x => !current.Links.Any(l => l.Name == x.Name)).ToList()) links.Remove(stale);
            foreach (var link in current.Links) { var row = links.FirstOrDefault(x => x.Name == link.Name); if (row == null) { row = new LinkView(); row.Update(link); links.Add(row); } else row.Update(link); }
            UpdateDiagnoses(); if (!string.IsNullOrEmpty(current.LastError)) ShowMessage(current.LastError, true);
        }
        catch (Exception e) { ShowMessage("エンジンとの通信が途切れました。「再接続」で復旧できます。 " + e.Message, true); }
        finally { refreshing = false; }
    }
    void ShowWindow() { Show(); WindowState = WindowState.Normal; Activate(); _ = Refresh(); }
    async Task Save() { await engine.Put("/api/settings", settings); ShowMessage("設定を保存しました。新しい通信から適用します。"); await Refresh(); }
    async Task Quit() { if (connected) await engine.Post("/api/shutdown", new { }); CloseApplication(); }
    void CloseApplication() { quitting = true; timer.Stop(); tray.Visible = false; tray.Dispose(); engine.Dispose(); Close(); Application.Current.Shutdown(); }
    void Navigate(string page)
    {
        selectedPage = page;
        foreach (var item in nav) item.Value.Tag = item.Key == page ? "selected" : null;
        content.Content = page switch { "links" => LinksPage(), "rules" => RulesPage(), "diagnostics" => DiagnosticsPage(), "settings" => SettingsPage(), _ => OverviewPage() };
        UpdateDiagnoses();
    }
    static Border Card(UIElement child, Thickness? padding = null) => new GlassSurface { Child = child, Padding = padding ?? new Thickness(21), Margin = new Thickness(0, 0, 0, 18) };
    static Border HelpCard(string title,UIElement body)=>Card(new Expander{Header=title,Content=new Border{Child=body,Margin=new Thickness(0,12,0,0)},IsExpanded=false});
    static StackPanel Stack(params UIElement[] children) { var p = new StackPanel(); foreach (var c in children) p.Children.Add(c); return p; }
    static ScrollViewer Scroll(UIElement child) => new PageScrollViewer {Content=child};
    static StackPanel Page(string title) { var p = new StackPanel();var heading=Text(title,27,Ink,FontWeights.SemiBold);heading.Margin=new Thickness(0,0,0,20);p.Children.Add(heading);return p; }
    static DataGrid Table() { return new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, CanUserReorderColumns = false, HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush = Line, BorderThickness = new Thickness(0), RowHeaderWidth = 0, RowHeight = 42, ColumnHeaderHeight = 40, Background = Brushes.Transparent, AlternatingRowBackground = BrushOf("#68F3F7FF"), MinHeight = 100, MaxHeight = 460, Foreground = Ink, FontSize = 14, CanUserResizeColumns = false, SelectionMode = DataGridSelectionMode.Single }; }
    static void Column(DataGrid grid, string title, string path, double width = 1, bool readOnly = true,string? format=null)
    {
        var textStyle=new Style(typeof(TextBlock));
        textStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        textStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding(path)));
        grid.Columns.Add(new DataGridTextColumn {Header=title,Binding=new Binding(path){UpdateSourceTrigger=UpdateSourceTrigger.LostFocus,ValidatesOnExceptions=true,StringFormat=format},ElementStyle=textStyle,Width=new DataGridLength(width,DataGridLengthUnitType.Star),IsReadOnly=readOnly});
    }
    static void ChoiceColumn(DataGrid grid, string title, string path, IEnumerable<Choice> choices, double width = 1) { grid.Columns.Add(new DataGridComboBoxColumn { Header = title, SelectedValueBinding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, ItemsSource = choices, SelectedValuePath = "Id", DisplayMemberPath = "Title", Width = new DataGridLength(width, DataGridLengthUnitType.Star) }); }
    static void CheckColumn(DataGrid grid, string title, string path) { grid.Columns.Add(new DataGridCheckBoxColumn { Header = title, Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 80 }); }
    static readonly Choice[] Modes = { new("primary", "通常"), new("backup", "予備"), new("excluded", "除外") };
    static readonly Choice[] RuleModes = { new("auto", "共通設定"), new("pin", "回線を指定"), new("latency", "低遅延"), new("save-data", "通信量節約") };
}
