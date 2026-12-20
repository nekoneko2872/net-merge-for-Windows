using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using NetMerge.Desktop;

string dir = Directory.CreateTempSubdirectory("netmerge-update-checks-").FullName;
try
{
    if (args is ["--live"] or ["--live-download"])
    {
        using var client = new DesktopReleaseClient();
        var liveRelease = await client.CheckAsync(default);
        Console.WriteLine($"GitHub: {liveRelease.Version} {liveRelease.Name} {liveRelease.Size} bytes");
        if (args[0] == "--live-download")
        {
            _ = await client.DownloadAsync(liveRelease, dir, default);
            Console.WriteLine("Verified actual released installer; never executed. Removing temp directory.");
        }
        return;
    }
    int passed = 0;
    void Check(bool result, string name) { if (!result) throw new Exception(name); passed++; }
    async Task Reject(Func<Task> action, string name)
    {
        try { await action(); }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or IOException or HttpRequestException or OperationCanceledException) { passed++; return; }
        throw new Exception("should have rejected " + name);
    }
    string version = "0.10.0";
    string name = $"net-merge-desktop-setup-{version}-win-x64.exe";
    string tag = $"windows-v{version}";
    string url = $"{DesktopReleaseClient.Repository}/releases/download/{tag}/{name}";
    byte[] bytes = "sample installer bytes"u8.ToArray();
    string digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes));
    object Asset(string? hash, string? filename = null, string? uri = null, long? size = null) => new { name = filename ?? name, state = "uploaded", size = size ?? bytes.Length, digest = hash, browser_download_url = uri ?? url };
    string Meta(object[] assets, string? t = null, bool pre = false, bool draft = false) => JsonSerializer.Serialize(new { tag_name = t ?? tag, draft, prerelease = pre, assets });
    string good = Meta([Asset(null, "something.zip"), Asset(digest)]);
    static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    static HttpResponseMessage Payload(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    static HttpResponseMessage Redirect(string to)
    {
        var r = new HttpResponseMessage(HttpStatusCode.Redirect);
        r.Headers.Location = new Uri(to); return r;
    }
    DesktopReleaseClient Fake(params Func<HttpRequestMessage,HttpResponseMessage>[] steps) => new(new Steps(steps));
    using var valid = Fake(req => { Check(req.RequestUri!.Host == "api.github.com" && req.Headers.Authorization == null, "metadata origin"); return Json(good); },
        req => { Check(req.RequestUri!.AbsoluteUri == url, "installer origin"); return Redirect("https://release-assets.githubusercontent.com/download"); },
        _ => Payload(bytes), _ => Payload(bytes));
    var rel = await valid.CheckAsync(default);
    Check(rel.Version > new Version("0.9.99") && rel.Name == name, "numeric version and exact filename");
    Check((await File.ReadAllBytesAsync(await valid.DownloadAsync(rel, dir, default))).SequenceEqual(bytes), "published after digest check");
    await Reject(() => valid.DownloadAsync(rel, dir, default), "existing destination");
    Check(Directory.GetFiles(dir).Length == 1, "no stray staging file");
    if (OperatingSystem.IsWindows())
        Check((await File.ReadAllTextAsync(Path.Combine(dir, name) + ":Zone.Identifier")).Contains("ZoneId=3"), "Windows internet zone");
    File.Delete(Path.Combine(dir, name));

    foreach (var metadata in new[] { Meta([Asset(digest)], pre:true), Meta([Asset(digest)], draft:true), Meta([Asset(digest)],"windows-v0.10.0-rc1"),
        Meta([Asset(digest)],"windows-v00.10.0"), Meta([Asset(digest)],"windows-v1.2"), Meta([Asset(digest, "../" + name)]),
        Meta([Asset(digest, uri:"https://example.com/" + name)]), Meta([Asset(digest), Asset(digest)]), Meta([Asset("sha256:abcd")]),
        Meta([Asset(digest, size: DesktopReleaseClient.AssetLimit + 1)]), new string(' ', 512 * 1024 + 1) })
    {
        using var invalid = Fake(_ => Json(metadata));
        await Reject(() => invalid.CheckAsync(default), "invalid metadata");
    }
    using var noDigest = Fake(_ => Json(Meta([Asset(null)])));
    var fallback = await noDigest.CheckAsync(default);
    Check(fallback.Digest == null, "manual browser fallback only");
    await Reject(() => noDigest.DownloadAsync(fallback,dir,default), "missing digest");
    foreach (var target in new[] { "https://evil.invalid/", "http://release-assets.githubusercontent.com/p", "https://release-assets.githubusercontent.com:8081/p", "https://a@release-assets.githubusercontent.com/p", "https://release-assets.githubusercontent.com.evil.invalid/" })
    {
        using var redirected = Fake(_ => Redirect(target));
        await Reject(() => redirected.DownloadAsync(rel, dir, default), "untrusted redirect");
    }
    using var badHash = Fake(_ => Payload(new byte[bytes.Length]));
    await Reject(() => badHash.DownloadAsync(rel,dir,default), "digest mismatch");
    using var badSize = Fake(_ => Payload(new byte[bytes.Length + 1]));
    await Reject(() => badSize.DownloadAsync(rel,dir,default), "size mismatch");
    using var shortBody = Fake(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekStream(new byte[1])) });
    await Reject(() => shortBody.DownloadAsync(rel,dir,default), "truncated chunked transfer");
    using var longBody = Fake(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekStream(new byte[bytes.Length + 1])) });
    await Reject(() => longBody.DownloadAsync(rel,dir,default), "oversized chunked transfer");
    using var noRelease = Fake(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
    await Reject(() => noRelease.CheckAsync(default), "unavailable release");
    Check(Directory.GetFiles(dir).Length == 0, "failure never publishes or leaves a partial");
    Console.WriteLine($"PASS: {passed} release/update checks");
}
finally { Directory.Delete(dir,true); }

sealed class Steps(IEnumerable<Func<HttpRequestMessage,HttpResponseMessage>> steps) : HttpMessageHandler
{
    readonly Queue<Func<HttpRequestMessage,HttpResponseMessage>> queue = new(steps);
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested(); return Task.FromResult(queue.Dequeue()(req));
    }
}
sealed class NonSeekStream(byte[] data) : MemoryStream(data) { public override bool CanSeek => false; }
