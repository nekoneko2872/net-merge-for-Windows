using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace NetMerge.Desktop;

public static class App
{
    [STAThread]
    public static void Main(string[] args)
    {
        bool inspect = args.Contains("--inspect");
        using var mutex = new Mutex(true, "Local\\NetMerge.Desktop" + (inspect ? ".Inspect" : "") + (args.Contains("--preview") ? ".Preview" : ""), out bool first);
        if (!first) { MessageBox.Show("NetMergeは既に起動しています。通知領域のアイコンから開いてください。", "NetMerge"); return; }
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "net-merge", "desktop" + (inspect ? "-inspect" : ""));
        int pos = Array.IndexOf(args, "--state-dir"); if (pos >= 0 && pos + 1 < args.Length) dir = Path.GetFullPath(args[pos + 1]);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (s, e) => { MessageBox.Show(e.Exception.Message, "NetMerge"); e.Handled = true; };
        var window = new MainWindow(new EngineClient(dir, inspect), inspect,args.Contains("--merge"));
        window.AllowOneClickUpdates = !inspect && !args.Contains("--preview") && pos < 0;
        app.MainWindow = window; app.Run(window);
        using var update = window.PendingUpdate;
        if (update != null)
        {
            // Release the installer AppMutex before handing off. The setup then
            // waits for this exact UI process to exit before replacing its files.
            mutex.ReleaseMutex();
            mutex.Dispose();
            update.Start();
        }
    }
}
