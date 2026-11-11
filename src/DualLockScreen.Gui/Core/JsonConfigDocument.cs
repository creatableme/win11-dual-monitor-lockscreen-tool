using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DualLockScreen.Core;

/// <summary>两个上游程序的配置都是 JSON，统一用 JsonNode 编辑，保留未知字段与原有顺序。</summary>
internal static class JsonConfigDocument
{
    internal static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
    };

    public static JsonObject Parse(string raw, string path)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(raw, documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"配置文件不是合法 JSON：{path}（{ex.Message}）", ex);
        }

        return node as JsonObject
            ?? throw new InvalidDataException($"配置文件根节点不是对象：{path}");
    }

    public static string Serialize(JsonObject node) => node.ToJsonString(WriteOptions);

    /// <summary>读取文件原文；文件不存在返回 null。</summary>
    public static string? ReadRaw(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>先写同目录临时文件再替换，单文件级别不会留下半截 JSON。</summary>
    public static void WriteAtomic(string path, string content)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // 目标被标记为只读时明确拒绝，而不是靠 Move 覆盖把它绕过去。
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
        {
            throw new UnauthorizedAccessException("目标文件为只读，未写入：" + path);
        }

        string temp = path + ".dls-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}
