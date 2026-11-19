using System.Runtime.InteropServices;

namespace DualLockScreen.Core;

/// <summary>
/// 图形界面的单实例闸门：托盘或快捷方式重复打开时，只广播激活消息，
/// 由已经运行的窗口自己恢复，不再创建第二个 MainForm。
/// </summary>
public static class SingleInstance
{
    private const string MutexName = "DualLockScreen.SingleInstance";
    private const int HwndBroadcast = 0xFFFF;

    public static readonly int ActivateMessage =
        unchecked((int)RegisterWindowMessage("DualLockScreen.Activate"));

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>拿到互斥体返回它；已有实例在运行则返回 null。</summary>
    public static Mutex? TryAcquire()
    {
        var mutex = new Mutex(initiallyOwned: false, MutexName);
        try
        {
            if (mutex.WaitOne(0))
            {
                return mutex;
            }
        }
        catch (AbandonedMutexException)
        {
            // 上一个实例异常退出，互斥体已归当前进程所有。
            return mutex;
        }

        mutex.Dispose();
        return null;
    }

    public static void ActivateExisting()
    {
        var broadcast = new IntPtr(HwndBroadcast);
        // 首个实例可能还在创建窗口，重试几次，避免广播丢失。
        for (int i = 0; i < 5; i++)
        {
            PostMessage(broadcast, ActivateMessage, IntPtr.Zero, IntPtr.Zero);
            Thread.Sleep(100);
        }
    }
}
