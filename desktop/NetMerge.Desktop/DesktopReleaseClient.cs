using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NetMerge.Desktop;

// No engine session token, updater credentials, repository-supplied commands or arbitrary file names.
internal sealed class DesktopReleaseClient : IDisposable
{
    internal const string Repository = "https://github.com/nekoneko2872/net-merge-for-Windows";
    internal const string Latest = Repository + "/releases/latest";
    const string Api = "https://api.github.com/repos/nekoneko2872/net-merge-for-Windows/releases/latest";
    const int MetadataLimit = 512 * 1024;
    internal const long AssetLimit = 256L * 1024 * 1024;
    internal sealed record Release(Version Version, string Tag, string Name, Uri Url, long Size, byte[]? Digest, Uri? SignatureUrl);
    readonly HttpClient http;

    internal DesktopReleaseClient(HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NetMerge-Desktop-UpdateChecker/1");
    }

    internal async Task<Release> CheckAsync(CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var r = await http.GetAsync(Api, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        if (r.Content.Headers.ContentLength > MetadataLimit) throw new InvalidDataException("更新情報が大きすぎます。");
        using var body = new MemoryStream();
        await CopyBounded(r, body, MetadataLimit, null, timeout.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body.ToArray());
        return Parse(doc.RootElement);
    }

    internal static Release Parse(JsonElement root)
    {
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException("安定版リリースではありません。");
        string? tag = root.GetProperty("tag_name").GetString();
        string? number = tag?.StartsWith("windows-v", StringComparison.Ordinal) == true ? tag[9..]
            : tag?.StartsWith("v", StringComparison.Ordinal) == true ? tag[1..] : null;
        if (!Version.TryParse(number, out var v) || v.Build < 0 || v.Revision >= 0 || v.ToString() != number)
            throw new InvalidDataException("Windows版のバージョンを判別できません。");
        string name = $"net-merge-desktop-setup-{number}-win-x64.exe";
        var uri = new Uri($"{Repository}/releases/download/{tag}/{name}");
        var signatureUri = new Uri(uri.AbsoluteUri + ".update-sig");
        Uri? foundSignature = null;
        bool seenSignature = false;
        Release? found = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            string? assetName = a.GetProperty("name").GetString();
            if (assetName == name + ".update-sig")
            {
                // A broken optional signature must disable install, not break manual save.
                foundSignature = !seenSignature && a.TryGetProperty("size", out var signatureSize) &&
                    signatureSize.ValueKind == JsonValueKind.Number && signatureSize.TryGetInt64(out long count) && count > 0 && count <= UpdateTrust.SignatureLimit &&
                    a.TryGetProperty("state", out var state) && state.ValueKind == JsonValueKind.String && state.GetString() == "uploaded" &&
                    a.TryGetProperty("browser_download_url", out var signatureUrl) && signatureUrl.ValueKind == JsonValueKind.String &&
                    signatureUrl.GetString() == signatureUri.AbsoluteUri ? signatureUri : null;
                seenSignature = true;
                continue;
            }
            if (assetName != name) continue;
            long size = a.GetProperty("size").GetInt64();
            if (found != null || a.GetProperty("browser_download_url").GetString() != uri.AbsoluteUri
                || size <= 0 || size > AssetLimit || a.GetProperty("state").GetString() != "uploaded")
                throw new InvalidDataException("配布ファイルの情報が不正です。");
            byte[]? hash = null;
            if (a.TryGetProperty("digest", out var d) && d.ValueKind != JsonValueKind.Null)
            {
                var digest = d.GetString();
                if (digest?.Length != 71 || !digest.StartsWith("sha256:", StringComparison.Ordinal))
                    throw new InvalidDataException("SHA-256情報が不正です。");
                hash = Convert.FromHexString(digest[7..]);
            }
            found = new Release(v, tag!, name, uri, size, hash, null);
        }
        return (found ?? throw new InvalidDataException("Windows x64 Desktopの配布ファイルが見つかりません。")) with { SignatureUrl = foundSignature };
    }

    internal async Task<string> DownloadForInstallAsync(Release release, Version installed, string pinnedKey, string directory, CancellationToken cancel)
    {
        if (release.Version <= installed || release.Digest == null || release.SignatureUrl == null || !UpdateTrust.HasKey(pinnedKey))
            throw new InvalidDataException("配布元の署名がある新しいバージョンのみ、ここから更新できます。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using (var r = await GetAsset(release.SignatureUrl, timeout.Token).ConfigureAwait(false))
        {
            r.EnsureSuccessStatusCode();
            if (r.Content.Headers.ContentLength > UpdateTrust.SignatureLimit) throw new InvalidDataException("配布元の署名が大きすぎます。");
            using var body = new MemoryStream();
            await CopyBounded(r, body, UpdateTrust.SignatureLimit, null, timeout.Token).ConfigureAwait(false);
            // Fail before downloading the large installer if the independent trust proof is bad.
            UpdateTrust.Verify(release, pinnedKey, body.ToArray());
        }
        return await DownloadAsync(release, directory, cancel).ConfigureAwait(false);
    }

    internal async Task<string> DownloadAsync(Release release, string directory, CancellationToken cancel)
    {
        if (release.Digest == null) throw new InvalidDataException("SHA-256がないため自動取得できません。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        var token = deadline.Token;
        using var r = await GetAsset(release.Url, token).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        if (r.Content.Headers.ContentLength is long len && len != release.Size)
            throw new InvalidDataException("ファイルサイズが一致しません。");
        // Never replace an existing installer. Publish only after verification. Keep OS reputation checks intact.
        string final = Path.Combine(directory, release.Name);
        string tmp = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".partial");
        bool created = false;
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                created = true;
                long copied = await CopyBounded(r, output, release.Size, hash, token).ConfigureAwait(false);
                if (copied != release.Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), release.Digest))
                    throw new InvalidDataException("サイズまたはSHA-256が一致しません。保存しませんでした。");
            }
            if (OperatingSystem.IsWindows())
                await File.WriteAllTextAsync(tmp + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n", token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(tmp, final);
            created = false;
            return final;
        }
        finally { if (created) File.Delete(tmp); }
    }

    async Task<HttpResponseMessage> GetAsset(Uri url, CancellationToken token)
    {
        for (int hops = 0; ; hops++)
        {
            var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (r.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)) return r;
            var next = r.Headers.Location;
            r.Dispose();
            if (hops >= 3 || next == null || !next.IsAbsoluteUri || next.Scheme != "https" || !next.IsDefaultPort
                || next.UserInfo.Length != 0 || next.Fragment.Length != 0
                || next.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("GitHub以外の配布先、または不正な転送を拒否しました。");
            url = next;
        }
    }

    static async Task<long> CopyBounded(HttpResponseMessage r, Stream destination, long limit, IncrementalHash? hash, CancellationToken token)
    {
        using var src = await r.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buf = new byte[65536]; long count = 0;
        while (true)
        {
            int n = await src.ReadAsync(buf, token).ConfigureAwait(false);
            if (n == 0) return count;
            count += n;
            if (count > limit) throw new InvalidDataException("サイズ上限を超えました。");
            hash?.AppendData(buf, 0, n);
            await destination.WriteAsync(buf.AsMemory(0, n), token).ConfigureAwait(false);
        }
    }
    public void Dispose() => http.Dispose();
}
