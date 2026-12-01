using System.Runtime.InteropServices;

namespace LopHoc.Agent;

/// <summary>
/// Hook bàn phím cấp thấp: chặn phím Windows, Alt+Tab, Alt+F4, Ctrl+Esc khi đang khóa / trình chiếu toàn màn hình.
/// Lưu ý: Windows không cho phép chặn Ctrl+Alt+Del (đây là thiết kế bảo mật của Windows).
/// </summary>
sealed class KeyboardBlocker : IDisposable
{
    const int VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_F4 = 0x73, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_APPS = 0x5D, VK_CONTROL = 0x11;
    const uint LLKHF_ALTDOWN = 0x20;
    const uint LLKHF_INJECTED = 0x10;

    readonly Native.LowLevelKeyboardProc _proc;
    IntPtr _hook;

    /// <summary>Chặn mọi phím (khi khóa màn hình).</summary>
    public bool BlockAll { get; set; }
    /// <summary>Chỉ chặn phím hệ thống (khi trình chiếu toàn màn hình).</summary>
    public bool BlockSystemKeys { get; set; }

    public KeyboardBlocker()
    {
        _proc = HookProc; // giữ tham chiếu để GC không thu hồi delegate
        _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
    }

    IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (BlockAll || BlockSystemKeys))
        {
            var kb = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            var injected = (kb.flags & LLKHF_INJECTED) != 0; // phím Alt giả lập của chính agent
            if (!injected)
            {
                if (BlockAll) return 1;
                var vk = kb.vkCode;
                var alt = (kb.flags & LLKHF_ALTDOWN) != 0;
                var ctrl = Native.GetAsyncKeyState(VK_CONTROL) < 0;
                if (vk is VK_LWIN or VK_RWIN or VK_APPS) return 1;
                if (alt && vk is VK_TAB or VK_ESCAPE or VK_F4) return 1;
                if (ctrl && vk == VK_ESCAPE) return 1;
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }
}
