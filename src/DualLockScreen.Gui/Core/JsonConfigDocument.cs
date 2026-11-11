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

/// <summary>多文件写入事务：提交前快照，任一步失败可整体回滚到原配置。</summary>
internal sealed class ConfigTransaction
{
    private readonly List<Entry> _entries = new();

    private sealed record Entry(string Path, string? Before, string After);

    public IReadOnlyList<string> Paths => _entries.Select(e => e.Path).ToList();

    public void Stage(string path, string after)
    {
        string? before = JsonConfigDocument.ReadRaw(path);
        _entries.Add(new Entry(path, before, after));
    }

    public void Commit()
    {
        foreach (Entry entry in _entries)
        {
            JsonConfigDocument.WriteAtomic(entry.Path, entry.After);
        }
    }

    /// <summary>把已写入的文件恢复为提交前的内容；提交前不存在的文件会被删除。</summary>
    public void Rollback()
    {
        foreach (Entry entry in Enumerable.Reverse(_entries))
        {
            try
            {
                if (entry.Before is null)
                {
                    if (File.Exists(entry.Path))
                    {
                        File.Delete(entry.Path);
                    }
                }
                else
                {
                    JsonConfigDocument.WriteAtomic(entry.Path, entry.Before);
                }
            }
            catch
            {
                // 回滚尽力而为：单个文件恢复失败不阻断其它文件的恢复。
            }
        }
    }
}
