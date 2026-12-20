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
    Button? checkButton, installButton, downloadButton, cancelButton;
    internal bool AllowOneClickUpdates { get; set; }
    internal UpdateInstall? PendingUpdate { get; private set; }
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
        installButton = UpdateButton("更新して再起動", InstallUpdate);
        installButton.Tag = "primary";
        downloadButton = UpdateButton("最新版のインストーラーを保存…", SaveUpdate);
        cancelButton = UpdateButton("中止", () => { updateOperation?.Cancel(); return Task.CompletedTask; });
        var official = UpdateButton("公式リリースをブラウザーで開く", () =>
        {
            try { Process.Start(new ProcessStartInfo(DesktopReleaseClient.Latest) { UseShellExecute = true }); }
            catch (Exception) { ShowMessage("ブラウザーを開けませんでした。", true); }
            return Task.CompletedTask;
        });
        var actions = new WrapPanel();
        foreach (var b in new[] { checkButton, installButton, downloadButton, cancelButton, official }) actions.Children.Add(b);
        PaintUpdateStatus();
        return Card(Stack(Text($"アプリの更新 · 現在 {InstalledVersion}", 17, Ink, FontWeights.SemiBold),
            auto, updateDescription, actions, Text("「更新して再起動」は署名付きの公式版のみ。押すと、検証後に通信エンジンを終了するため接続が一時的に切れます。更新後は管理者確認や「通信を開始」が必要な場合があります。自動確認だけではダウンロードも実行もしません。", 13, Muted)));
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
        if (updateDescription == null || checkButton == null || installButton == null || downloadButton == null || cancelButton == null) return;
        updateDescription.Text = updateStatus;
        checkButton.IsEnabled = updateOperation == null;
        installButton.IsEnabled = updateOperation == null && AllowOneClickUpdates && connected &&
            UpdateInstall.PinnedKey != null && available is { Digest: not null, SignatureUrl: not null } &&
            UpdateInstall.FindInstalledDirectory() != null;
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
                    + (latest.Digest == null ? " SHA-256情報がないため、公式リリースを確認してください。"
                        : latest.SignatureUrl == null ? " 配布元の署名がないため、保存のみ可能です。"
                        : !AllowOneClickUpdates || UpdateInstall.PinnedKey == null || UpdateInstall.FindInstalledDirectory() == null
                        ? " この起動方法・インストールでは、保存のみ可能です。" : "");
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

    async Task InstallUpdate()
    {
        var release = available;
        var key = UpdateInstall.PinnedKey;
        if (updateClosed || updateOperation != null || working || !connected || !AllowOneClickUpdates ||
            key == null || release is not { Digest: not null, SignatureUrl: not null } || release.Version <= InstalledVersion) return;
        var installedDirectory = UpdateInstall.FindInstalledDirectory();
        if (installedDirectory == null) return;
        using var op = new CancellationTokenSource();
        updateOperation = op;
        downloading = true;
        updateStatus = $"{release.Version} の配布元署名を確認してダウンロード中…";
        PaintUpdateStatus();
        DirectoryInfo? stage = null;
        UpdateInstall? prepared = null;
        bool closingForInstall = false;
        try
        {
            stage = Directory.CreateTempSubdirectory("netmerge-update-");
            var path = await releases.DownloadForInstallAsync(release, InstalledVersion, key, stage.FullName, op.Token);
            prepared = await UpdateInstall.PrepareAsync(path, installedDirectory, release.Digest, op.Token);
            op.Token.ThrowIfCancellationRequested();
            if (updateClosed || working || !connected || UpdateInstall.FindInstalledDirectory() != installedDirectory)
                throw new InvalidOperationException("別の操作が実行中かインストール先が変わりました。操作完了後にもう一度更新してください。");
            // No user-network disruption until both the payload and independent signature have been verified.
            closingForInstall = true;
            downloading = false;
            working = true;
            SetBusy(true, "通信エンジンの終了を待っています…");
            updateStatus = "通信エンジンの終了を待っています…";
            PaintUpdateStatus();
            await engine.StopForUpdate();
            PendingUpdate = prepared;
            prepared = null;
            CloseApplication();
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { updateStatus = "ダウンロードを中止しました。"; }
        catch (Exception e)
        {
            updateStatus = closingForInstall ? "通信エンジンの終了を確認できなかったため、更新を中止しました。「再接続」して再試行してください。"
                : e is InvalidOperationException ? e.Message : ErrorText(e);
        }
        finally
        {
            prepared?.Dispose();
            if (PendingUpdate == null && stage != null)
            {
                try { stage.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            updateOperation = null;
            downloading = false;
            if (!updateClosed && closingForInstall) { working = false; SetBusy(false, ""); }
            PaintUpdateStatus();
            ScheduleCheck();
        }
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
