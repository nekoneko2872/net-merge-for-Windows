using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace NetMerge.Desktop;

public sealed partial class MainWindow
{
    const string UpdatePrefs = @"Software\NetMerge\Desktop\Updates";
    static readonly TimeSpan UpdatePeriod = TimeSpan.FromHours(12);
    static readonly Version InstalledVersion = new(typeof(MainWindow).Assembly.GetName().Version!.ToString(3));
    readonly DesktopReleaseClient releases = new();
    readonly DispatcherTimer updateTimer = new();
    CancellationTokenSource? updateOperation;
    DesktopReleaseClient.Release? available;
    TextBlock? updateDescription;
    Button? checkButton, downloadButton, cancelButton;
    bool autoUpdateCheck = true, updateClosed, downloading;
    DateTimeOffset lastAttempt;
    string updateStatus = "まだ確認していません。";

    void InitializeUpdates()
    {
        try
        {
            using var prefs = Registry.CurrentUser.OpenSubKey(UpdatePrefs);
            autoUpdateCheck = (prefs?.GetValue("AutoCheck") as int? ?? 1) != 0;
            if (prefs?.GetValue("LastAttempt") is long unix) lastAttempt = DateTimeOffset.FromUnixTimeSeconds(unix);
            if (lastAttempt != default) updateStatus = $"前回の確認要求：{lastAttempt.LocalDateTime:g}。最新版は「今すぐ確認」で確認できます。";
        }
        catch (Exception) { /* Read-only environments retain session defaults. */ }
        updateTimer.Tick += async (_, _) => { updateTimer.Stop(); await CheckRelease(false); ScheduleCheck(); };
        Loaded += (_, _) => ScheduleCheck();
        Closed += (_, _) =>
        {
            updateClosed = true; updateTimer.Stop(); updateOperation?.Cancel(); releases.Dispose();
        };
    }

    void ScheduleCheck()
    {
        updateTimer.Stop();
        if (inspect || !autoUpdateCheck || updateClosed) return;
        var age = DateTimeOffset.UtcNow - lastAttempt;
        updateTimer.Interval = age < TimeSpan.Zero || age >= UpdatePeriod ? TimeSpan.FromSeconds(2) : UpdatePeriod - age;
        updateTimer.Start();
    }

    UIElement UpdateCard()
    {
        var auto = new CheckBox { Content = "起動中は12時間ごとにGitHubの安定版を確認する", IsChecked = autoUpdateCheck && !inspect, IsEnabled = !inspect };
        auto.Click += (_, _) =>
        {
            bool enabled = auto.IsChecked == true;
            try
            {
                using var prefs = Registry.CurrentUser.CreateSubKey(UpdatePrefs);
                prefs.SetValue("AutoCheck", enabled ? 1 : 0, RegistryValueKind.DWord);
                autoUpdateCheck = enabled; ScheduleCheck();
            }
            catch (Exception) { auto.IsChecked = autoUpdateCheck; ShowMessage("自動確認の設定を保存できませんでした。", true); }
        };
        updateDescription = Text(updateStatus, 13, Muted);
        checkButton = UpdateButton("今すぐ確認", () => CheckRelease(true));
        downloadButton = UpdateButton("最新版のインストーラーを保存…", SaveUpdate);
        cancelButton = UpdateButton("中止", () => { updateOperation?.Cancel(); return Task.CompletedTask; });
        var official = UpdateButton("公式リリースをブラウザーで開く", () =>
        {
            try { Process.Start(new ProcessStartInfo(DesktopReleaseClient.Latest) { UseShellExecute = true }); }
            catch (Exception) { ShowMessage("ブラウザーを開けませんでした。", true); }
            return Task.CompletedTask;
        });
        var actions = new WrapPanel();
        foreach (var b in new[] { checkButton, downloadButton, cancelButton, official }) actions.Children.Add(b);
        PaintUpdateStatus();
        return Card(Stack(Text($"アプリの更新 · 現在 {InstalledVersion}", 17, Ink, FontWeights.SemiBold),
            auto, updateDescription, actions, Text("自動でダウンロード・実行・インストールはしません。保存時にGitHubのSHA-256と照合しますが、発行元のコード署名の検証ではありません。", 13, Muted)));
    }

    static Button UpdateButton(string label, Func<Task> click)
    {
        var b = new Button { Content = label, Margin = new Thickness(0, 8, 8, 8) };
        AutomationProperties.SetName(b, label);
        b.Click += async (_, _) => await click();
        return b;
    }

    void PaintUpdateStatus()
    {
        if (updateDescription == null || checkButton == null || downloadButton == null || cancelButton == null) return;
        updateDescription.Text = updateStatus;
        checkButton.IsEnabled = updateOperation == null;
        downloadButton.IsEnabled = updateOperation == null && available?.Digest != null;
        cancelButton.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task CheckRelease(bool manual)
    {
        if (updateOperation != null || updateClosed) return;
        using var op = new CancellationTokenSource();
        updateOperation = op; available = null;
        updateStatus = "GitHubでWindows版を確認中…"; PaintUpdateStatus();
        lastAttempt = DateTimeOffset.UtcNow;
        try
        {
            if (!inspect)
            {
                try { using var prefs = Registry.CurrentUser.CreateSubKey(UpdatePrefs); prefs.SetValue("LastAttempt", lastAttempt.ToUnixTimeSeconds(), RegistryValueKind.QWord); }
                catch (Exception) { /* Still throttle for this session. */ }
            }
            var latest = await releases.CheckAsync(op.Token);
            if (updateClosed) return;
            if (latest.Version > InstalledVersion)
            {
                available = latest;
                updateStatus = $"新しいWindows版 {latest.Version}（{latest.Size / 1048576.0:F1} MiB）を取得できます。"
                    + (latest.Digest == null ? " SHA-256情報がないため、公式リリースを確認してください。" : "");
                if (!manual) tray.ShowBalloonTip(5000, "NetMergeの更新", $"{latest.Version} が公開されました。「設定」で確認できます。", System.Windows.Forms.ToolTipIcon.Info);
            }
            else updateStatus = latest.Version == InstalledVersion ? $"最新版です（{latest.Version}）。" : $"現在のバージョンは公開安定版 {latest.Version} より新しいため、更新は不要です。";
        }
        catch (Exception e) { updateStatus = ErrorText(e); }
        finally { updateOperation = null; PaintUpdateStatus(); ScheduleCheck(); }
    }

    async Task SaveUpdate()
    {
        var release = available;
        if (updateClosed || updateOperation != null || release?.Digest == null) return;
        using var op = new CancellationTokenSource();
        updateOperation = op; PaintUpdateStatus();
        try
        {
            var picker = new OpenFolderDialog { Title = "インストーラーの保存先を選んでください（既存ファイルは上書きしません）" };
            if (picker.ShowDialog(this) != true) return;
            downloading = true; updateStatus = $"{release.Name} を取得・検証しています…"; PaintUpdateStatus();
            string path = await releases.DownloadAsync(release, picker.FolderName, op.Token);
            updateStatus = $"SHA-256一致。保存先：{path}（未実行）";
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { updateStatus = "ダウンロードを中止しました。"; }
        catch (Exception e) { updateStatus = ErrorText(e); }
        finally { updateOperation = null; downloading = false; PaintUpdateStatus(); ScheduleCheck(); }
    }

    static string ErrorText(Exception e) => e switch
    {
        InvalidDataException => e.Message,
        OperationCanceledException => "通信がタイムアウトしました。あとで再度お試しください。",
        HttpRequestException h when (h.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests) => "GitHubのアクセス制限で確認できません。時間をおいて再試行してください。",
        HttpRequestException => "GitHubに接続できませんでした。通信状況と公式リリースを確認してください。",
        UnauthorizedAccessException or IOException => "保存できません。既存の同名ファイル、空き容量、保存先のアクセス権やNTFS対応を確認してください。",
        _ => "更新情報を処理できませんでした。公式リリースを確認してください。"
    };
}
