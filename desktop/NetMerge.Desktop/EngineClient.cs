using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NetMerge.Desktop;

public sealed class EngineClient : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true, WriteIndented = true };
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };
    readonly string directory;
    readonly bool inspect;
    Uri? baseURL;
    Task<Process?>? launch;
    public EngineClient(string dir, bool readOnly) { directory = dir; inspect = readOnly; }
    public async Task ConnectAsync()
    {
        if (await TryAttach()) return;
        string engine = Path.Combine(AppContext.BaseDirectory, "net-merge.exe");
        if (!File.Exists(engine)) throw new FileNotFoundException("通信エンジン net-merge.exe が見つかりません。同じフォルダーに配置してください。", engine);
        Directory.CreateDirectory(directory);
        string arguments = $"desktop-engine -state-dir \"{directory}\"" + (inspect ? " -read-only" : "");
        // ShellExecute may wait for Windows elevation or reputation checks. Keep
        // it off the UI dispatcher so loading feedback and navigation can run.
        if(launch==null||launch.IsCompleted)launch=Task.Run(()=>Process.Start(new ProcessStartInfo(engine, arguments) { UseShellExecute = !inspect, Verb = inspect ? "" : "runas", WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = inspect }));
        try {await launch.WaitAsync(TimeSpan.FromSeconds(30));}
        catch(TimeoutException){throw new InvalidOperationException("Windowsへの起動要求がまだ完了していません。確認画面がない場合は、しばらく待って「再接続」を押してください。");}
        for (int i = 0; i < 100; i++) { await Task.Delay(150); if (await TryAttach()) return; }
        string log = Path.Combine(directory, "desktop-engine.log");
        throw new InvalidOperationException("通信エンジンに接続できません。既存のnet-mergeトレイを終了して再接続してください。" + (File.Exists(log) ? " ログ: " + log : ""));
    }
    async Task<bool> TryAttach()
    {
        try
        {
            string file = Path.Combine(directory, "desktop-session.json");
            if (!File.Exists(file)) return false;
            var s = JsonSerializer.Deserialize<Session>(await File.ReadAllTextAsync(file), Json);
            if (s == null || !Uri.TryCreate(s.URL, UriKind.Absolute, out var url) || url.Scheme != "http" || url.Host != "127.0.0.1" || s.Token.Length != 64 || s.ReadOnly != inspect) return false;
            using var process = Process.GetProcessById(s.PID); if (process.HasExited) return false;
            baseURL = url; http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", s.Token);
            using var timeout = new CancellationTokenSource(1000);
            using var response = await http.GetAsync(Endpoint("/api/status"), timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch { return false; }
    }
    Uri Endpoint(string path) => new(baseURL ?? throw new InvalidOperationException("エンジンに接続してください。"), path);
    public async Task<T> Get<T>(string path) { using var response = await http.GetAsync(Endpoint(path)); await Check(response); return (await response.Content.ReadFromJsonAsync<T>(Json))!; }
    public async Task Put<T>(string path, T value) { using var response = await http.PutAsJsonAsync(Endpoint(path), value, Json); await Check(response); }
    public async Task Post(string path, object value) { using var response = await http.PostAsJsonAsync(Endpoint(path), value, Json); await Check(response); }
    public async Task Delete(string path) {using var response=await http.DeleteAsync(Endpoint(path));await Check(response);}
    public async Task<T> Post<T>(string path) { using var response = await http.PostAsJsonAsync(Endpoint(path), new { }, Json); await Check(response); return (await response.Content.ReadFromJsonAsync<T>(Json))!; }
    public async Task<byte[]> Report(bool includePrivate) { using var response = await http.GetAsync(Endpoint("/api/report?private=" + includePrivate.ToString().ToLowerInvariant())); await Check(response); return await response.Content.ReadAsByteArrayAsync(); }
    static async Task Check(HttpResponseMessage response) { if (response.IsSuccessStatusCode) return; string text = await response.Content.ReadAsStringAsync(); try { using var json = JsonDocument.Parse(text); if (json.RootElement.TryGetProperty("error", out var e)) text = e.GetString() ?? text; } catch { } throw new InvalidOperationException(text); }
    public void Dispose() => http.Dispose();
}
