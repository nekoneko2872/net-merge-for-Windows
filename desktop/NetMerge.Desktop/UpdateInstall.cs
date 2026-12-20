using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace NetMerge.Desktop;

internal sealed class UpdateInstall : IDisposable
{
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{DC066D36-62B9-41D2-873D-98F21204B80E}_is1";
    internal static readonly string? PinnedKey = typeof(UpdateInstall).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleUpdateKey();
    readonly string file;
    readonly string directory;
    readonly FileStream readLock;

    internal static string? FindInstalledDirectory()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return null;
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var app = baseKey.OpenSubKey(UninstallKey);
            if (app?.GetValue("InstallLocation") is not string path || !Path.IsPathFullyQualified(path)
                || path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return string.Equals(Path.Combine(path, "NetMerge.Desktop.exe"), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(path, "unins000.exe")) && File.Exists(Path.Combine(path, "net-merge.exe"))
                ? path : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { return null; }
    }

    // Deny writes and replacement from the final verification through ShellExecute.
    internal static async Task<UpdateInstall> PrepareAsync(string file, string directory, byte[] digest, CancellationToken token)
    {
        var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536, useAsync: true);
        try
        {
            byte[] actual = await SHA256.HashDataAsync(hold, token).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(actual, digest))
                throw new InvalidDataException("保存後に更新ファイルが変更されたため、実行しません。");
            return new UpdateInstall(file, directory, hold);
        }
        catch { hold.Dispose(); throw; }
    }

    UpdateInstall(string file, string directory, FileStream readLock) =>
        (this.file, this.directory, this.readLock) = (file, directory, readLock);

    internal void Start()
    {
        string pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        try
        {
            // No runas; ShellExecute preserves the Windows internet-file/security prompts.
            using var process = Process.Start(new ProcessStartInfo(file)
            {
                UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file)!,
                Arguments = $"/SP- /SILENT /NORESTART /RESTARTEXITCODE=3010 /LANG=japanese /NETMERGEUPDATEPID={pid} /DIR=\"{directory}\""
            });
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            string reason = e is Win32Exception w && w.NativeErrorCode == 1223 ? "インストーラーの起動をキャンセルしました。" : "インストーラーを開始できませんでした。";
            MessageBox.Show($"{reason}\nNetMergeを開き直すか、保存済みのファイルを確認してください。\n{file}", "NetMergeの更新", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    public void Dispose() => readLock.Dispose();
}

internal static class UpdateAssemblyMetadata
{
    internal static string? SingleUpdateKey(this System.Collections.Generic.IEnumerable<AssemblyMetadataAttribute> metadata)
    {
        string? key = null;
        foreach (var item in metadata)
        {
            if (item.Key != "NetMergeUpdatePublicKey") continue;
            if (key != null || !UpdateTrust.HasKey(item.Value)) return null;
            key = item.Value;
        }
        return key;
    }
}
