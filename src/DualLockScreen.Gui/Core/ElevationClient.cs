using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DualLockScreen.Core;

public sealed record ElevationResult(bool Ok, bool Cancelled, string Detail);

/// <summary>
/// 只在「确实需要写受保护的 VoidVolker 配置」时，通过 UAC 拉起一次提权子进程。
/// 用户拒绝授权返回 Cancelled，调用方据此保持原配置与壁纸不变。
/// </summary>
internal static class ElevationClient
{
    private const int ErrorCancelled = 1223;

    public static ElevationResult Write(ConfigContext context, string targetPath, string expectedContent, string newContent)
    {
        string directory = Path.Combine(Path.GetTempPath(), "DualLockScreen-" + Guid.NewGuid().ToString("N"));
        string planPath = Path.Combine(directory, "plan.json");
        string resultPath = Path.Combine(directory, "result.json");

        try
        {
            Directory.CreateDirectory(directory);

            var plan = new JsonObject
            {
                ["target"] = targetPath,
                ["expectedContent"] = expectedContent,
                ["newContent"] = newContent,
                ["resultPath"] = resultPath,
            };
            File.WriteAllText(planPath, plan.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

            string? executable = Environment.ProcessPath;
            if (string.IsNullOrEmpty(executable))
            {
                return new ElevationResult(false, false, "无法定位当前可执行文件，未发起提权。");
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            startInfo.ArgumentList.Add(ElevatedConfigWriter.Argument);
            startInfo.ArgumentList.Add(planPath);
            if (context.IsTemporary)
            {
                startInfo.ArgumentList.Add("--config-root");
                startInfo.ArgumentList.Add(context.RootOverride!);
            }

            Process? process;
            try
            {
                process = Process.Start(startInfo);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                return new ElevationResult(false, true, "用户拒绝了管理员授权");
            }

            if (process is null)
            {
                return new ElevationResult(false, false, "无法启动提权进程。");
            }

            using (process)
            {
                if (!process.WaitForExit(120_000))
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch
                    {
                        // 忽略：超时已经是失败结论。
                    }
                    return new ElevationResult(false, false, "提权进程超时未返回。");
                }

                if (!File.Exists(resultPath))
                {
                    return new ElevationResult(false, false, $"提权进程未返回结果（退出码 {process.ExitCode}）。");
                }

                JsonObject? result = JsonNode.Parse(File.ReadAllText(resultPath)) as JsonObject;
                bool ok = result?["ok"]?.GetValue<bool>() == true;
                string detail = result?["detail"]?.GetValue<string>() ?? string.Empty;
                return new ElevationResult(ok, false, detail);
            }
        }
        catch (Exception ex)
        {
            return new ElevationResult(false, false, "提权写入异常：" + ex.Message);
        }
        finally
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch
            {
                // 临时目录清理失败不影响结果。
            }
        }
    }
}
