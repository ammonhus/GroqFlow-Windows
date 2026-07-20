using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GroqFlow.App.Input;

// Global low-level keyboard hook (WH_KEYBOARD_LL) that brackets a hold of the
// push-to-talk key with Down/Up events. RegisterHotKey cannot do this — it only
// fires on press. Must be installed on a thread that pumps messages (the WPF UI
// thread); callbacks then arrive on that thread.
public sealed class KeyboardHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint LLKHF_INJECTED = 0x10;

    public const uint VK_RCONTROL = 0xA3;

    public event Action? HotkeyDown;
    public event Action? HotkeyUp;

    private uint _vkCode;
    private readonly LowLevelKeyboardProc _proc; // kept alive for the unmanaged callback
    private IntPtr _hookId = IntPtr.Zero;
    private bool _held;

    public KeyboardHook(uint vkCode = VK_RCONTROL)
    {
        _vkCode = vkCode;
        _proc = HookCallback;
    }

    // Rebinds the push-to-talk key. If the old key is mid-hold, release it first
    // so the recording session isn't orphaned.
    public void SetKey(uint vkCode)
    {
        if (_vkCode == vkCode) return;
        if (_held)
        {
            _held = false;
            HotkeyUp?.Invoke();
        }
        _vkCode = vkCode;
    }

    public void Install()
    {
        if (_hookId != IntPtr.Zero) return;
        using var module = Process.GetCurrentProcess().MainModule!;
        _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(module.ModuleName), 0);
        if (_hookId == IntPtr.Zero)
            throw new InvalidOperationException("Failed to install the keyboard hook.");
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            // Ignore our own SendInput events (paste keystrokes carry LLKHF_INJECTED).
            if (info.vkCode == _vkCode && (info.flags & LLKHF_INJECTED) == 0)
            {
                var msg = wParam.ToInt64();
                if (msg is WM_KEYDOWN or WM_SYSKEYDOWN)
                {
                    if (!_held) // suppress typematic key repeat
                    {
                        _held = true;
                        HotkeyDown?.Invoke();
                    }
                }
                else if (msg is WM_KEYUP or WM_SYSKEYUP)
                {
                    if (_held)
                    {
                        _held = false;
                        HotkeyUp?.Invoke();
                    }
                }
                // Swallow the dedicated push-to-talk key so the OS and apps never
                // see it — holding Alt would otherwise focus menu bars, Caps Lock
                // would toggle, F-keys would reach the app.
                return (IntPtr)1;
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);
}
