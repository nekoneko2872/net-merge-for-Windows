using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace NetMerge.Desktop;

internal static class UpdateTrust
{
    internal const int SignatureLimit = 256;
    const string P256 = "1.2.840.10045.3.1.7";

    internal static ECDsa ReadKey(string pinnedKey)
    {
        var key = ECDsa.Create();
        try
        {
            byte[] spki = Convert.FromBase64String(pinnedKey);
            key.ImportSubjectPublicKeyInfo(spki, out int read);
            if (read != spki.Length || key.ExportParameters(false).Curve.Oid.Value != P256)
                throw new CryptographicException("Invalid NetMerge update public key.");
            return key;
        }
        catch { key.Dispose(); throw; }
    }

    internal static bool HasKey(string? pinnedKey)
    {
        if (string.IsNullOrEmpty(pinnedKey)) return false;
        try { using var key = ReadKey(pinnedKey); return true; }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException) { return false; }
    }

    internal static byte[] Payload(DesktopReleaseClient.Release release)
    {
        if (release.Digest is not { Length: 32 }) throw new InvalidDataException("配布元の署名を照合するためのSHA-256がありません。");
        string hash = Convert.ToHexString(release.Digest).ToLowerInvariant();
        return Encoding.UTF8.GetBytes($"NetMerge Desktop update v1\n{release.Tag}\n{release.Name}\n{release.Size.ToString(CultureInfo.InvariantCulture)}\n{hash}\n");
    }

    internal static void Verify(DesktopReleaseClient.Release release, string pinnedKey, byte[] signature)
    {
        try
        {
            using var key = ReadKey(pinnedKey);
            if (signature.Length == 0 || signature.Length > SignatureLimit ||
                !key.VerifyData(Payload(release), Convert.FromBase64String(Encoding.UTF8.GetString(signature)),
                    HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
                throw new CryptographicException("Signature did not match release.");
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("NetMergeの配布元署名を確認できなかったため、更新は実行しません。", e);
        }
    }
}
