using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace DualLockScreen.Core;

/// <summary>
/// 以“实际登录用户”身份执行的安装后置步骤。
/// 安装器是提权的，HKCU 与 %APPDATA% 可能指向管理员账户而不是桌面上的那个人；
/// 这里由安装器用 Explorer 以当前用户启动本程序，再由本程序写配置、启动项并拉起托盘进程。
/// 结果写入 JSON，供提权端核对“配置 / 自启动项 / 进程”三者确实属于同一个登录用户。
/// </summary>
public static class UserStateSetup
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "LockScreenWallpaper";

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(
        IntPtr process, uint flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private static string? GetProcessPath(int processId)
    {
        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new StringBuilder(1024);
            int size = buffer.Capacity;
            return QueryFullProcessImageNameW(handle, 0, buffer, ref size)
                ? buffer.ToString(0, size)
                : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static int Run(string resultPath, string microExe)
    {
        var errors = new List<string>();
        var result = new Dictionary<string, object?>
        {
            ["timestamp"] = DateTimeOffset.Now.ToString("o"),
            ["userName"] = Environment.UserName,
            ["userSid"] = WindowsIdentity.GetCurrent().User?.Value ?? string.Empty,
            ["profilePath"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ["microExe"] = microExe,
            ["configPath"] = string.Empty,
            ["configPresent"] = false,
            ["configCreated"] = false,
            ["runKeyName"] = RunValueName,
            ["runKeyValue"] = string.Empty,
            ["processId"] = 0,
            ["processPath"] = string.Empty,
            ["started"] = false,
            ["errors"] = errors,
        };

        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string configDir = Path.Combine(appData, "LockScreenWallpaper");
            string configPath = Path.Combine(configDir, "settings.json");
            result["configPath"] = configPath;

            if (!File.Exists(configPath))
            {
                Directory.CreateDirectory(configDir);
                const string defaultJson = """
                {
                  "DefaultImagePath": "",
                  "PerMonitorImages": {},
                  "RunAtStartup": true
                }
                """;
                File.WriteAllText(configPath, defaultJson, new UTF8Encoding(false));
                result["configCreated"] = true;
            }
            result["configPresent"] = File.Exists(configPath);

            if (!File.Exists(microExe))
            {
                throw new FileNotFoundException("Microzello executable is missing.", microExe);
            }

            string runValue = "\"" + microExe + "\"";
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                ?? throw new InvalidOperationException("Cannot open HKCU Run key."))
            {
                key.SetValue(RunValueName, runValue, RegistryValueKind.String);
            }
            result["runKeyValue"] = runValue;

            Process? running = FindByPath(microExe);
            if (running is null)
            {
                string? dir = Path.GetDirectoryName(microExe);
                var startInfo = new ProcessStartInfo(microExe)
                {
                    UseShellExecute = true,
                    WorkingDirectory = dir ?? string.Empty,
                };
                Process? started = Process.Start(startInfo);
                result["started"] = true;

                // uiAccess 进程即使以当前用户启动，普通权限也读不到 MainModule；
                // 这里以“启动后 3 秒仍存活”为准，路径与属主由提权端用 CIM 复核。
                if (started is not null)
                {
                    for (int i = 0; i < 12; i++)
                    {
                        Thread.Sleep(250);
                        if (started.HasExited)
                        {
                            break;
                        }
                    }

                    if (!started.HasExited)
                    {
                        running = started;
                    }
                    else
                    {
                        result["processExitCode"] = started.ExitCode;
                    }
                }

                if (running is null)
                {
                    // 可能被已有单实例接管，或 MainModule 读不到：再按进程名和路径找一次。
                    for (int i = 0; i < 20 && running is null; i++)
                    {
                        Thread.Sleep(250);
                        running = FindByPath(microExe);
                    }
                }
            }

            if (running is null)
            {
                errors.Add("Microzello tray process did not stay running.");
            }
            else
            {
                result["processId"] = running.Id;
                string path;
                try
                {
                    path = running.MainModule?.FileName ?? microExe;
                }
                catch
                {
                    path = microExe;
                }
                result["processPath"] = path;
            }
        }
        catch (Exception ex)
        {
            errors.Add(ex.GetType().Name + ": " + ex.Message);
        }

        try
        {
            string? dir = Path.GetDirectoryName(resultPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(resultPath, json, new UTF8Encoding(false));
        }
        catch
        {
            // 写不出结果时只能靠退出码告知提权端。
        }

        return errors.Count == 0 ? 0 : 1;
    }

    private static Process? FindByPath(string path)
    {
        string full = Path.GetFullPath(path);
        foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
        {
            bool match = false;
            try
            {
                // uiAccess 进程对普通权限隐藏 MainModule；优先用内核查询完整路径。
                string? module = GetProcessPath(process.Id);
                if (module is null)
                {
                    module = process.MainModule?.FileName;
                }
                match = module is not null
                    && string.Equals(Path.GetFullPath(module), full, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                // 读不到路径的进程一律不当成目标，避免按名字误伤。
            }

            if (match)
            {
                return process;
            }
            process.Dispose();
        }
        return null;
    }
}
