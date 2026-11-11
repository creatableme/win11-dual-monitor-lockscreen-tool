namespace DualLockScreen.Core;

/// <summary>配置文件的可写性探测与回滚工具。</summary>
internal static class ConfigFiles
{
    /// <summary>
    /// 探测当前进程能否写入该文件。以 FileAccess.Write 打开但不截断内容，
    /// 仅用于判断是否需要提权；不会改变文件。
    /// </summary>
    public static bool CanWrite(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 把配置恢复为原文（content 为 null 表示原本不存在，需删除）。
    /// 失败时返回 false，并给出错误信息，调用方据此点名"未恢复"的文件。
    /// </summary>
    public static bool TryRestore(string path, string? originalContent, out string error)
    {
        try
        {
            if (originalContent is null)
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            else
            {
                JsonConfigDocument.WriteAtomic(path, originalContent);
            }

            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>配置里是否仍引用某个图片路径（解析失败时按"引用"处理，避免误删）。</summary>
    public static bool References(string configPath, string imagePath)
    {
        try
        {
            string? raw = JsonConfigDocument.ReadRaw(configPath);
            if (raw is null)
            {
                return false;
            }

            var node = JsonConfigDocument.Parse(raw, configPath);

            if (string.Equals(node["wallpaper"]?.GetValue<string>(), imagePath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (node["PerMonitorImages"] is System.Text.Json.Nodes.JsonObject perMonitor)
            {
                foreach (var pair in perMonitor)
                {
                    if (string.Equals(pair.Value?.GetValue<string>(), imagePath, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            if (node["screens"] is System.Text.Json.Nodes.JsonArray screens)
            {
                foreach (var item in screens)
                {
                    if (string.Equals(item?["wallpaper"]?.GetValue<string>(), imagePath, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        catch
        {
            return true;
        }
    }
}
