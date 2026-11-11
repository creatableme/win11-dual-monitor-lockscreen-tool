using System.Security.Cryptography;
using System.Text;

namespace DualLockScreen.Core;

/// <summary>SHA-256 工具，用于裁切图去重与配置文件内容比对。</summary>
public static class Hashing
{
    public static string Sha256File(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static string ShortSha256File(string path, int length = 8)
    {
        string full = Sha256File(path);
        return full.Length <= length ? full : full[..length];
    }

    public static string Sha256Text(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
