using System.Security.Cryptography;

namespace AuroraAssetTool.AssetFormat;

/// <summary>
/// Computes a content fingerprint for optimistic checks around long-running file operations.
/// </summary>
internal static class FileFingerprint
{
    public static string? Compute(string path)
    {
        if (!File.Exists(path))
            return null;

        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
