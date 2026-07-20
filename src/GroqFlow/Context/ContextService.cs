using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using GroqFlow.Core;
using GroqFlow.Core.Context;
using AppContext = GroqFlow.Core.AppContext;

namespace GroqFlow.App.Context;

// Snapshots the destination before recording starts: which app has focus
// (style category) and, when context awareness is on, the text before the
// caret (fed to the Whisper vocabulary hint and the formatter's continuation
// logic). Windows analog of the Mac ContextService, built on UI Automation.
public static class ContextService
{
    // The foreground read is synchronous (cheap, and must happen at press time
    // before anything can change focus); the UIA caret read runs in the
    // background so it never delays the recording start — the pipeline awaits
    // the completed task after the user releases the key.
    public static Task<AppContext> SnapshotAsync(bool contextAwareness)
    {
        var processName = ForegroundProcessName();
        var category = ContextClassifier.CategoryForProcess(processName);
        if (!contextAwareness)
            return Task.FromResult(new AppContext(processName, processName, null, category));

        return Task.Run(() =>
        {
            var preceding = ReadPrecedingText();
            return new AppContext(
                processName,
                processName,
                ContextClassifier.TruncatePreceding(preceding),
                category);
        });
    }

    private static string? ForegroundProcessName()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;
            _ = GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return null;
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    // Best-effort read of the text before the caret in the focused element.
    // UIA calls can hang on unresponsive or elevated apps, so the read is
    // time-boxed — losing context beats delaying the recording start.
    private static string? ReadPrecedingText()
    {
        var task = Task.Run(ReadPrecedingTextCore);
        return task.Wait(TimeSpan.FromMilliseconds(300)) ? task.Result : null;
    }

    private static string? ReadPrecedingTextCore()
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused == null) return null;

            // Preferred: TextPattern gives us the caret, so we can take exactly
            // the text before it.
            if (focused.TryGetCurrentPattern(TextPattern.Pattern, out var patternObj) &&
                patternObj is TextPattern textPattern)
            {
                var selection = textPattern.GetSelection();
                if (selection is { Length: > 0 })
                {
                    var range = selection[0].Clone();
                    range.MoveEndpointByRange(TextPatternRangeEndpoint.End,
                                              selection[0], TextPatternRangeEndpoint.Start);
                    range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -300);
                    return range.GetText(-1);
                }
                // No caret info: take the document tail instead of the whole
                // document (which could be huge in an editor).
                var tail = textPattern.DocumentRange.Clone();
                tail.MoveEndpointByRange(TextPatternRangeEndpoint.Start,
                                         textPattern.DocumentRange, TextPatternRangeEndpoint.End);
                tail.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -300);
                return tail.GetText(-1);
            }

            // Fallback: whole-value read (no caret information).
            if (focused.TryGetCurrentPattern(ValuePattern.Pattern, out var valueObj) &&
                valueObj is ValuePattern valuePattern)
            {
                return valuePattern.Current.Value;
            }
        }
        catch
        {
            // Secure fields, elevated windows, and vanished elements all throw;
            // context is optional.
        }
        return null;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
