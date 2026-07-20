using System.Runtime.InteropServices;
using Clipboard = System.Windows.Clipboard;

namespace GroqFlow.App.Input;

// Inserts finished text at the current cursor position in the focused app.
// Default path: set the clipboard and synthesize Ctrl+V. Optional path: type
// the text as Unicode keystrokes (typeInsteadOfPaste). Must run on the UI
// thread (clipboard is STA-only).
public static class TextInserter
{
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_RETURN = 0x0D;
    private const ushort VK_V = 0x56;

    public static void Paste(string text, bool typeInstead)
    {
        if (string.IsNullOrEmpty(text)) return;

        if (typeInstead)
        {
            TypeUnicode(text);
            return;
        }

        try
        {
            Clipboard.SetDataObject(text, copy: true);
        }
        catch (COMException)
        {
            // Clipboard briefly locked by another app; one retry after a beat.
            Thread.Sleep(100);
            Clipboard.SetDataObject(text, copy: true);
        }

        // Let the clipboard settle before the destination app reads it.
        Thread.Sleep(50);
        SendCtrlV();
    }

    private static void SendCtrlV()
    {
        var inputs = new[]
        {
            KeyInput(VK_CONTROL, up: false),
            KeyInput(VK_V, up: false),
            KeyInput(VK_V, up: true),
            KeyInput(VK_CONTROL, up: true),
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void TypeUnicode(string text)
    {
        var inputs = new List<INPUT>(text.Length * 2);
        foreach (var c in text)
        {
            if (c == '\r') continue;
            if (c == '\n')
            {
                // Newlines as Enter presses — UNICODE 0x0A is ignored by most apps.
                inputs.Add(KeyInput(VK_RETURN, up: false));
                inputs.Add(KeyInput(VK_RETURN, up: true));
                continue;
            }
            inputs.Add(UnicodeInput(c, up: false));
            inputs.Add(UnicodeInput(c, up: true));
        }
        // Send in modest batches so slow apps keep up.
        const int batch = 64;
        var array = inputs.ToArray();
        for (var i = 0; i < array.Length; i += batch)
        {
            var count = Math.Min(batch, array.Length - i);
            SendInput((uint)count, array.Skip(i).Take(count).ToArray(), Marshal.SizeOf<INPUT>());
            Thread.Sleep(5);
        }
    }

    private static INPUT KeyInput(ushort vk, bool up) => new()
    {
        type = 1, // INPUT_KEYBOARD
        U = new InputUnion
        {
            ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? KEYEVENTF_KEYUP : 0 },
        },
    };

    private static INPUT UnicodeInput(char c, bool up) => new()
    {
        type = 1,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wScan = c,
                dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0),
            },
        },
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi; // sizes the union correctly
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
