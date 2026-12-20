using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace NetMerge.Desktop;

public sealed partial class MainWindow
{
    UIElement? overviewPage, diagnosticsPage;
    ObservableCollection<AdapterEdit>? adapterRows;
    ObservableCollection<AppRule>? ruleRows;
    UIElement OverviewPage()
    {
        if (overviewPage != null) return overviewPage;
        var page = Page("概況");
        if(!inspect&&current.CalibrationAvailable&&!settings.CalibrationPrompted)page.Children.Add(CalibrationCard(true));
        var metrics = new Grid { Margin = new Thickness(0, 0, 0, 4) }; for (int i = 0; i < 4; i++) metrics.ColumnDefinitions.Add(new ColumnDefinition());
        var labels = new[] { ("ダウンロード", totalDown, "Mbps"), ("アップロード", totalUp, "Mbps"), ("今期の通信量", totalUsage, "GB"), ("エンジンのメモリ", memory, "MB") };
        for (int i = 0; i < labels.Length; i++) { var (title, value, unit) = labels[i]; value.FontSize = 34; value.FontWeight = FontWeights.SemiBold; value.Foreground = i == 0 ? Accent : Ink; if(!connected)value.Text = "—"; var p = Stack(Text(title, 12, Muted), value, Text(unit, 12, Muted)); var c = Card(p, new Thickness(18)); c.Margin = new Thickness(i == 0 ? 0 : 10, 0, 0, 18); Grid.SetColumn(c, i); metrics.Children.Add(c); }
        page.Children.Add(metrics);
        page.Children.Add(Card(Stack(Text("通信速度の推移", 16, Ink, FontWeights.SemiBold), Text("青：ダウンロード   緑：アップロード", 12, Muted), new Border { Child = chart, Margin = new Thickness(0, 22, 0, 0) })));
        var table = Table(); table.IsReadOnly = true; table.ItemsSource = links; Column(table, "回線", "Name", 1.4); Column(table, "状態", "State", 1.1); Column(table, "↓ ダウンロード", "Down"); Column(table, "↑ アップロード", "Up"); Column(table, "遅延", "Latency", 0.8); Column(table,"通信量","Usage",0.95); Column(table, "稼働 / 保持", "Activity", 0.95);
        page.Children.Add(Card(Stack(Text("接続している回線", 17, Ink, FontWeights.SemiBold), new Border { Child = table, Margin = new Thickness(0, 12, 0, 0) }), new Thickness(18)));
        var presets = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var (id, title) in new[] { ("speed", "速度優先"), ("latency", "低遅延優先"), ("save-data", "モバイル通信節約") }) { var b = Button(title, async () => { var candidate = CloneSettings(); candidate.Preset = id; await engine.Put("/api/settings", candidate); settings = candidate; ShowMessage("プリセットを保存しました。新しい通信から適用します。"); await Refresh(); }); b.Margin = new Thickness(0, 0, 10, 8); presetButtons[id] = b; presets.Children.Add(b); }
        page.Children.Add(Card(Stack(Text("振り分け方",17,Ink,FontWeights.SemiBold),presets)));
        overviewPage = Scroll(page); return overviewPage;
    }
    UIElement LinksPage()
    {
        var page = Page("回線・通信量");
        page.Children.Add(CalibrationCard(false));
        var usageTable = Table(); usageTable.ItemsSource = links; usageTable.IsReadOnly = true; Column(usageTable, "回線", "Name", 1.5); Column(usageTable, "状態", "State", 1.2); Column(usageTable, "参加", "Mode", 0.65); Column(usageTable, "今期の使用量", "Usage"); Column(usageTable, "残量 / 上限", "Quota", 1.5); page.Children.Add(Card(usageTable, new Thickness(14)));
        adapterRows ??= new ObservableCollection<AdapterEdit>();
        foreach (string name in current.Links.Select(l => l.Name).Concat(settings.Adapters.Keys).Distinct())
        {
            if (adapterRows.Any(x => x.Name == name)) continue; var c = settings.Adapters.GetValueOrDefault(name) ?? new AdapterConfig(); adapterRows.Add(new AdapterEdit { Name = name, Mode = c.Mode, Metered = c.Metered, LimitMbps = c.LimitMbps, DownloadMbps=c.DownloadMbps,UploadMbps=c.UploadMbps,MonthlyGB = c.MonthlyGB, ResetDay = c.ResetDay, NotifyPercent = c.NotifyPercent });
        }
        var grid = Table(); grid.ItemsSource = adapterRows; Column(grid, "回線", "Name", 1.6); ChoiceColumn(grid, "参加", "Mode", Modes, 0.8); CheckColumn(grid, "従量制", "Metered"); Column(grid, "上限 Mbps", "LimitMbps", 0.9, false); Column(grid, "月次 GB", "MonthlyGB", 0.8, false); Column(grid, "毎月の開始日", "ResetDay", 0.9, false); Column(grid, "通知 %", "NotifyPercent", 0.7, false);
        var reference=Table();reference.ItemsSource=adapterRows;Column(reference,"回線","Name",1.6);Column(reference,"下りの基準 Mbps","DownloadMbps",1,false,"N1");Column(reference,"上りの基準 Mbps","UploadMbps",1,false,"N1");
        Func<Task> saveAdapters=async () =>
        {
            if (!grid.CommitEdit(DataGridEditingUnit.Cell, true) || !grid.CommitEdit(DataGridEditingUnit.Row, true)) throw new InvalidOperationException("入力欄の数値を確認してください。");
            if (!reference.CommitEdit(DataGridEditingUnit.Cell,true)||!reference.CommitEdit(DataGridEditingUnit.Row,true))throw new InvalidOperationException("基準速度の数値を確認してください。");
            var candidate = CloneSettings(); candidate.Adapters = adapterRows.ToDictionary(r => r.Name, r => r.ToConfig()); await engine.Put("/api/settings", candidate); settings = candidate; ShowMessage("回線設定を保存しました。新しい通信から適用します。"); await Refresh();
        };
        var apply=Button("回線設定を保存",saveAdapters,true);apply.HorizontalAlignment = HorizontalAlignment.Right; apply.Margin = new Thickness(0, 16, 0, 0);
        page.Children.Add(Card(Stack(Text("回線ごとの設定", 17, Ink, FontWeights.SemiBold), new Border { Child = grid, Margin = new Thickness(0, 14, 0, 0) }, apply)));
        var saveReferences=Button("基準速度を保存",saveAdapters,true);saveReferences.HorizontalAlignment=HorizontalAlignment.Right;saveReferences.Margin=new Thickness(0,14,0,0);
        page.Children.Add(Card(Stack(Text("基準速度",17,Ink,FontWeights.SemiBold),Text("0は自動学習。速度制限は「上限 Mbps」で指定します。",13,Muted),new Border{Child=reference,Margin=new Thickness(0,14,0,0)},saveReferences)));
        page.Children.Add(HelpCard("通信量管理について", Text("「予備」は通常回線が使えないときに参加します。「除外」と月次上限は新規割り当てを停止します。\nMbps・GBの0は上限なし。集計は回線全体の上下合計です。既存接続や回線への直接通信は停止しません。",13,Muted)));
        return Scroll(page);
    }
    Config CloneSettings() => JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(settings, EngineClient.Json), EngineClient.Json)!;
    UIElement RulesPage()
    {
        var page = Page("アプリ別ルール");
        if(ruleRows==null){ruleRows=new ObservableCollection<AppRule>(CloneSettings().Rules);foreach(var rule in ruleRows)rule.SavedExecutable=rule.Executable;}
        var apps = new ComboBox { Width = 320, DisplayMemberPath = "DisplayName", Margin = new Thickness(0, 0, 10, 8) };
        apps.SelectionChanged += (sender, args) => apps.ToolTip = (apps.SelectedItem as Owner)?.Executable;
        System.Windows.Automation.AutomationProperties.SetName(apps, "通信中のアプリ");
        var tools = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) }; tools.Children.Add(apps);
        var reload = Button("通信中のアプリを取得", async () => { apps.ItemsSource = (await engine.Get<List<Owner>>("/api/apps")).OrderBy(o => o.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(); if (apps.Items.Count > 0) apps.SelectedIndex = 0; }); reload.Margin = new Thickness(0, 0, 10, 8); tools.Children.Add(reload);
        var add = Button("選択したアプリを追加", () => { if (apps.SelectedItem is Owner o) AddRule(o.Executable); else throw new InvalidOperationException("先に通信中のアプリを取得して選択してください。"); return Task.CompletedTask; }); add.Margin = new Thickness(0, 0, 10, 8); tools.Children.Add(add);
        var browse = Button("実行ファイルを選ぶ…", () => { var dialog = new OpenFileDialog { Filter = "アプリケーション (*.exe)|*.exe", Title = "ルールを設定するアプリを選択" }; if (dialog.ShowDialog(this) == true) AddRule(dialog.FileName); return Task.CompletedTask; }); browse.Margin = new Thickness(0, 0, 0, 8); tools.Children.Add(browse);
        page.Children.Add(Card(Stack(Text("ルールにアプリを追加", 16, Ink, FontWeights.SemiBold), tools)));
        var grid = Table(); grid.ItemsSource = ruleRows; CheckColumn(grid, "有効", "Enabled"); Column(grid, "実行ファイル", "Executable", 2.4, false); ChoiceColumn(grid, "振り分け", "Mode", RuleModes, 1.1);
        var adapterNames = current.Links.Select(l => l.Name).Concat(settings.Adapters.Keys).Concat(ruleRows.Select(r => r.Adapter)).Where(x => !string.IsNullOrEmpty(x)).Distinct().Select(x => new Choice(x, x)).ToList(); adapterNames.Insert(0, new Choice("", "未指定")); ChoiceColumn(grid, "指定回線", "Adapter", adapterNames, 1.1); CheckColumn(grid, "代替許可", "Fallback");
        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0) }; var save = Button("ルールを保存", async () =>
        {
            if (!grid.CommitEdit(DataGridEditingUnit.Cell, true) || !grid.CommitEdit(DataGridEditingUnit.Row, true)) throw new InvalidOperationException("入力欄を確認してください。");
            var candidate = CloneSettings(); candidate.Rules = ruleRows.ToList(); await engine.Put("/api/settings", candidate); settings = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(candidate,EngineClient.Json),EngineClient.Json)!; foreach(var rule in ruleRows)rule.SavedExecutable=rule.Executable;ShowMessage("ルールを保存しました。新しい接続から適用します。"); await Refresh();
        }, true); DockPanel.SetDock(save, Dock.Right); footer.Children.Add(save); var remove = Button("選択したルールを削除", async () => {
            if(grid.SelectedItem is not AppRule rule)throw new InvalidOperationException("削除するルールを選択してください。");
            if(!string.IsNullOrEmpty(rule.SavedExecutable))await engine.Delete("/api/rules?executable="+Uri.EscapeDataString(rule.SavedExecutable));
            ruleRows.Remove(rule);settings=await engine.Get<Config>("/api/settings");ShowMessage("ルールを削除し、保存しました。新しい接続から共通設定に戻ります。");await Refresh();
        }); remove.HorizontalAlignment = HorizontalAlignment.Left; footer.Children.Add(remove);
        page.Children.Add(Card(Stack(Text("振り分けルール", 17, Ink, FontWeights.SemiBold), new Border { Child = grid, Margin = new Thickness(0, 14, 0, 0) }, footer)));
        page.Children.Add(HelpCard("ルールの適用について",Text("削除はすぐに保存され、新しい接続から共通設定へ戻ります。既存接続への反映には対象アプリの再接続が必要です。\n「代替許可」を外すと、指定回線が使えない場合は接続できません。NetMergeを通らない通信には適用されません。",13,Muted)));
        var hitText = string.Join("\n", current.RuleHits.Select(h => $"{Path.GetFileName(h.Executable)}  ·  {h.Matches:N0} 件に適用  ·  最終 {h.LastMatch.LocalDateTime:t}")); page.Children.Add(Card(Stack(Text("適用状況", 16, Ink, FontWeights.SemiBold), Text(string.IsNullOrEmpty(hitText) ? "まだルールに一致した新規通信はありません。診断画面でも適用状況を確認できます。" : hitText, 13, Muted))));
        return Scroll(page);
    }
    void AddRule(string executable) { ruleRows ??= new(); if (ruleRows.Any(r => r.Executable.Equals(executable, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("このアプリのルールは既にあります。"); ruleRows.Add(new AppRule { Executable = executable }); }
    UIElement DiagnosticsPage()
    {
        if (diagnosticsPage != null) return diagnosticsPage;
        var page = Page("診断・レポート");
        var balancing=Table();balancing.IsReadOnly=true;balancing.ItemsSource=links;Column(balancing,"回線","Name",1.2);Column(balancing,"基準・学習 Mbps","Capacities",1.4);Column(balancing,"推定の空き Mbps","Headroom",1.4);Column(balancing,"下り / 上りの重み","Weights",1.4);Column(balancing,"現在の方向","Direction",1);Column(balancing,"稼働 / 保持","Activity",1);
        var reset=Button("自動学習をリセット",async()=>{await engine.Post("/api/balancing/reset",new{});ShowMessage("自動学習をリセットしました。入力済みの基準速度と、既存の接続は維持しています。");await Refresh();});reset.HorizontalAlignment=HorizontalAlignment.Left;reset.Margin=new Thickness(0,14,0,0);
        page.Children.Add(Card(Stack(Text("回線の割り当て状況",17,Ink,FontWeights.SemiBold),Text("稼働は直近にデータが流れた通信、保持はアイドル状態を含む接続数です。片方だけに流れる場合は、現在の方向・上下の重み・稼働数を確認できます。",13,Muted),new Border{Child=balancing,Margin=new Thickness(0,14,0,0)},reset)));
        runtimeInfo.Foreground=Muted;runtimeInfo.FontSize=14;runtimeInfo.LineHeight=23;
        page.Children.Add(HelpCard("通信エンジンの詳細",runtimeInfo));
        var detailResults = new StackPanel(); var run = Button("回線ごとの詳細診断を実行", async () => { ShowMessage("各回線のHTTP到達性と、認証ページの可能性を検査しています。"); var result = await engine.Post<List<Diagnosis>>("/api/diagnose"); detailResults.Children.Clear(); foreach (var item in result) detailResults.Children.Add(DiagnosticItem(item)); ShowMessage("詳細診断が完了しました。"); });
        page.Children.Add(Card(Stack(Text("接続状態の診断", 17, Ink, FontWeights.SemiBold), new Border { Child = diagnoses, Margin = new Thickness(0, 14, 0, 0) }, new Border { Child = run, Margin = new Thickness(0, 14, 0, 0) }, detailResults)));
        var privateDetails = new CheckBox { Content = "IPアドレス・実行ファイルのパス・エンジンログを含める", Margin = new Thickness(0, 12, 0, 6) };
        var report = Button("診断レポートを保存…", async () => { var dialog = new SaveFileDialog { Filter = "ZIPアーカイブ (*.zip)|*.zip", FileName = $"net-merge-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip" }; if (dialog.ShowDialog(this) != true) return; byte[] data = await engine.Report(privateDetails.IsChecked == true); await File.WriteAllBytesAsync(dialog.FileName, data); ShowMessage("診断レポートを保存しました: " + dialog.FileName); }, true); report.HorizontalAlignment = HorizontalAlignment.Left;
        page.Children.Add(Card(Stack(Text("診断レポート", 17, Ink, FontWeights.SemiBold), Text("バージョン、回線状態、設定、通知履歴をZIPにまとめます。標準ではIPアドレスと実行ファイルのディレクトリを除外します。", 13, Muted), privateDetails, report)));
        page.Children.Add(Card(Stack(Text("通知・ルールの適用状況", 17, Ink, FontWeights.SemiBold), eventsPanel)));
        diagnosticsPage = Scroll(page); return diagnosticsPage;
    }
    UIElement DiagnosticItem(Diagnosis item) { var p = Stack(Text(item.Message, 14, Ink, FontWeights.SemiBold), Text(item.Action, 12, Muted)); return new Border { Child = p, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 10, 0, 12) }; }
    void UpdateDiagnoses() { if (selectedPage != "diagnostics") return; diagnoses.Children.Clear(); foreach (var d in current.Diagnoses) diagnoses.Children.Add(DiagnosticItem(d)); if (current.Diagnoses.Count == 0) diagnoses.Children.Add(Text(connected ? "接続状態に関する通知はありません。" : "エンジンへの接続後に表示します。", 13, Muted)); eventsPanel.Children.Clear(); foreach (var n in current.Notices.TakeLast(8).Reverse()) eventsPanel.Children.Add(Text($"{n.At.LocalDateTime:g}  {n.Message}", 13, Muted)); foreach (var h in current.RuleHits) eventsPanel.Children.Add(Text($"{Path.GetFileName(h.Executable)}  ·  {h.Matches:N0} 件にルール適用", 13, Muted)); if (current.Notices.Count == 0 && current.RuleHits.Count == 0) eventsPanel.Children.Add(Text("通知やルールへの一致が発生すると、ここに表示します。", 13, Muted)); }
    UIElement SettingsPage()
    {
        var page = Page("設定");
        page.Children.Add(UpdateCard());
        var glass = new CheckBox {Content="半透明のガラス表示を使う",IsChecked=windowMaterial?.Enabled??true,IsEnabled=!SystemParameters.HighContrast,Margin=new Thickness(0,12,0,8)};
        glass.Click += (s,e) => { try { windowMaterial?.SetEnabled(glass.IsChecked==true); ShowMessage(glass.IsChecked==true ? "ガラス表示を有効にしました。Windowsの透明効果設定に従って表示します。" : "不透明表示に切り替えました。"); } catch(Exception error) { ShowMessage(error.Message,true); } };
        page.Children.Add(Card(Stack(Text("画面の外観",17,Ink,FontWeights.SemiBold),glass,Text("対応するWindows 11では、ウィンドウの背後をぼかした半透明表示になります。透明効果が使えない環境や高コントラストでは、読みやすい不透明表示へ切り替わります。",13,Muted))));
        var preset = new ComboBox { ItemsSource = new[] { new Choice("speed", "速度優先"), new Choice("latency", "低遅延優先"), new Choice("save-data", "モバイル通信節約") }, DisplayMemberPath = "Title", SelectedValuePath = "Id", SelectedValue = settings.Preset, Width = 300, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 18) };
        var v6 = new ComboBox { ItemsSource = new[] { new Choice("auto", "自動：すべての回線で使える場合に許可"), new Choice("on", "常に許可：IPv6対応回線へ割り当て"), new Choice("off", "IPv6を拒否") }, DisplayMemberPath = "Title", SelectedValuePath = "Id", SelectedValue = settings.IPv6, Width = 410, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 18) };
        System.Windows.Automation.AutomationProperties.SetName(preset, "共通の振り分け方");
        System.Windows.Automation.AutomationProperties.SetName(v6, "IPv6の扱い");
        var save = Button("共通設定を保存", async () => { var candidate = CloneSettings(); candidate.Preset = preset.SelectedValue as string ?? "speed"; candidate.IPv6 = v6.SelectedValue as string ?? "auto"; await engine.Put("/api/settings", candidate); settings = candidate; ShowMessage("共通設定を保存しました。"); await Refresh(); }, true); save.HorizontalAlignment = HorizontalAlignment.Left;
        page.Children.Add(Card(Stack(Text("共通の振り分け方", 17, Ink, FontWeights.SemiBold), preset, Text("IPv6の扱い", 15, Ink, FontWeights.SemiBold), v6, Text("自動設定ではIPv6対応が揃わないときIPv4へ切り替えます。IPv6専用サイトが必要な場合は「常に許可」を選んでください。", 13, Muted), new Border { Child = save, Margin = new Thickness(0, 18, 0, 0) })));
        var startup = new CheckBox { Content = "Windowsへのサインイン時にNetMergeを起動する", IsChecked = AutostartEnabled(), Margin = new Thickness(0, 12, 0, 8) };
        startup.Click += (s, e) => { try { using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"); if (startup.IsChecked == true) key.SetValue("NetMerge.Desktop", $"\"{Environment.ProcessPath}\""); else key.DeleteValue("NetMerge.Desktop", false); ShowMessage("起動時の設定を保存しました。通信は開始ボタンから有効にできます。"); } catch (Exception err) { ShowMessage(err.Message, true); } };
        page.Children.Add(Card(Stack(Text("起動と常駐", 17, Ink, FontWeights.SemiBold), startup, Text("画面を閉じても通知領域で動作を続けます。非表示中はグラフの更新を停止し、通信量の通知だけを定期的に確認します。通信エンジンは画面とは独立して動作します。", 13, Muted))));
        page.Children.Add(Card(Stack(Text("NetMerge Desktop", 17, Ink, FontWeights.SemiBold), Text($"エンジン {current.Version}\nWindows専用のデスクトップGUI · MIT License\nアプリ別ルールはWindowsの接続元プロセス情報を利用します。", 13, Muted))));
        return Scroll(page);
    }
    static bool AutostartEnabled() { using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"); return key?.GetValue("NetMerge.Desktop") is string; }
}
