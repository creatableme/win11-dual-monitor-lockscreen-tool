using System.Text.Json;
using System.Text.Json.Nodes;

namespace DualLockScreen.Core;

/// <summary>
/// 提权子进程（--elevated-apply）：只做一件事，把「已确认的 VoidVolker 配置」写成计划里的内容。
///
/// 限制：
/// - 目标路径不取自信任计划，而是由本进程用同一套 ConfigContext 重新解析，必须与计划里的 target 完全一致；
/// - 写入前比对当前内容，避免授权期间配置被别人改过；
/// - 写入后读回校验，不一致立即恢复原文；
/// - 只写这一个文件，不碰 Microzello 配置、不碰壁纸、不启动其它进程。
/// </summary>
public static class ElevatedConfigWriter
{
    public const string Argument = "--elevated-apply";

    public static int Run(string planPath, string? configRoot)
    {
        string? resultPath = null;
        try
        {
            JsonObject plan = JsonConfigDocument.Parse(File.ReadAllText(planPath), planPath);
            resultPath = plan["resultPath"]?.GetValue<string>();
            string target = plan["target"]?.GetValue<string>() ?? string.Empty;
            string expectedContent = plan["expectedContent"]?.GetValue<string>() ?? string.Empty;
            string newContent = plan["newContent"]?.GetValue<string>() ?? string.Empty;

            string confirmed = new ConfigContext(configRoot).VoidVolkerConfigPath;
            if (!string.Equals(Path.GetFullPath(target), Path.GetFullPath(confirmed), StringComparison.OrdinalIgnoreCase))
            {
                return WriteResult(resultPath, false, "目标不是已确认的 VoidVolker 配置路径，已拒绝写入：" + target);
            }

            if (!File.Exists(confirmed))
            {
                return WriteResult(resultPath, false, "配置文件不存在：" + confirmed);
            }

            string current = JsonConfigDocument.ReadRaw(confirmed) ?? string.Empty;
            if (!string.Equals(current, expectedContent, StringComparison.Ordinal))
            {
                return WriteResult(resultPath, false, "配置在授权期间被修改，已放弃写入");
            }

            JsonConfigDocument.WriteAtomic(confirmed, newContent);

            string after = JsonConfigDocument.ReadRaw(confirmed) ?? string.Empty;
            if (!string.Equals(after, newContent, StringComparison.Ordinal))
            {
                try
                {
                    JsonConfigDocument.WriteAtomic(confirmed, current);
                    return WriteResult(resultPath, false, "读回校验失败，已恢复原内容");
                }
                catch (Exception ex)
                {
                    return WriteResult(resultPath, false, "读回校验失败且恢复失败：" + ex.Message);
                }
            }

            return WriteResult(resultPath, true, "已写入并读回校验通过：" + confirmed);
        }
        catch (Exception ex)
        {
            return WriteResult(resultPath, false, "提权写入异常：" + ex.Message);
        }
    }

    private static int WriteResult(string? resultPath, bool ok, string detail)
    {
        if (!string.IsNullOrWhiteSpace(resultPath))
        {
            try
            {
                var result = new JsonObject
                {
                    ["ok"] = ok,
                    ["detail"] = detail,
                };
                JsonConfigDocument.WriteAtomic(resultPath, result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
                // 结果文件写不出去时，调用方会按"没有结果"处理并报错。
            }
        }

        Console.WriteLine((ok ? "[OK] " : "[FAIL] ") + detail);
        return ok ? 0 : 1;
    }
}
