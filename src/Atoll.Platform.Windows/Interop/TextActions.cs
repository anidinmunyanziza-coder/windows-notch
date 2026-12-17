using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// Paste and Match Style and reading the selected text in another app, for
/// Look Up. Both briefly borrow the clipboard and put back what was on it;
/// that temporary content is marked so Windows' clipboard history and Atoll's
/// own clipboard tab skip it. UI-thread only.
/// </summary>
public static class TextActions
{
    /// <summary>Registered format that tells clipboard watchers (Windows'
    /// history, cloud sync, Atoll's clipboard tab) to ignore this content.</summary>
    public const string ExcludeFormat = "ExcludeClipboardContentFromMonitorProcessing";

    private static DateTime _quietUntil;

    /// <summary>True while Atoll is borrowing the clipboard; Atoll's clipboard
    /// history skips changes during this window.</summary>
    public static bool ClipboardQuiet => DateTime.UtcNow < _quietUntil;

    /// <summary>Pastes the clipboard's text without its formatting, then puts
    /// the original clipboard back. Returns false when the clipboard holds no
    /// text, after a normal paste.</summary>
    public static async Task<bool> PastePlainAsync()
    {
        await WaitForKeysReleasedAsync();
        string? text = null;
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
        if (string.IsNullOrEmpty(text))
        {
            SendCtrl(0x56); // nothing to strip: paste as usual
            return false;
        }

        _quietUntil = DateTime.UtcNow.AddSeconds(2);
        var saved = Snapshot();
        if (!TrySet(Marked(new DataObject(DataFormats.UnicodeText, text)))) return false;
        SendCtrl(0x56);
        await Task.Delay(400); // the target app reads the clipboard asynchronously
        Restore(saved);
        return true;
    }

    /// <summary>The text selected in the app in front, or null. Asks UI
    /// Automation first (no clipboard involved); falls back to Ctrl+C.</summary>
    public static async Task<string?> GetSelectedTextAsync()
    {
        await WaitForKeysReleasedAsync();
        var viaUia = await Task.Run(ReadSelectionViaUia).WaitAsync(TimeSpan.FromMilliseconds(800))
            .ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : null);
        if (!string.IsNullOrWhiteSpace(viaUia)) return viaUia.Trim();

        _quietUntil = DateTime.UtcNow.AddSeconds(2);
        var saved = Snapshot();
        var before = GetClipboardSequenceNumber();
        SendCtrl(0x43);
        string? text = null;
        for (var i = 0; i < 12 && text is null; i++)
        {
            await Task.Delay(40);
            if (GetClipboardSequenceNumber() == before) continue;
            try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
        }
        if (GetClipboardSequenceNumber() != before) Restore(saved);
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static string? ReadSelectionViaUia()
    {
        try
        {
            var el = AutomationElement.FocusedElement;
            if (el is null || el.Current.ProcessId == Environment.ProcessId) return null;
            if (el.TryGetCurrentPattern(TextPattern.Pattern, out var p) && p is TextPattern tp)
            {
                var sel = tp.GetSelection();
                if (sel.Length > 0) return sel[0].GetText(500);
            }
        }
        catch { }
        return null;
    }

    // ------------------------------------------------------------------
    // Clipboard snapshot: the common formats, copied out so they survive
    // ------------------------------------------------------------------

    private static readonly string[] SavedFormats =
    {
        DataFormats.UnicodeText, DataFormats.Text, DataFormats.Rtf, DataFormats.Html,
        DataFormats.FileDrop, DataFormats.Bitmap,
    };

    private static DataObject? Snapshot()
    {
        try
        {
            var src = Clipboard.GetDataObject();
            if (src is null) return null;
            var copy = new DataObject();
            var any = false;
            foreach (var f in SavedFormats)
            {
                if (!src.GetDataPresent(f, false)) continue;
                var v = src.GetData(f, false);
                if (v is null) continue;
                copy.SetData(f, v);
                any = true;
            }
            return any ? Marked(copy) : null;
        }
        catch { return null; }
    }

    private static void Restore(DataObject? saved)
    {
        _quietUntil = DateTime.UtcNow.AddSeconds(1.5);
        if (saved is not null) TrySet(saved);
        else try { Clipboard.Clear(); } catch { }
    }

    private static DataObject Marked(DataObject d)
    {
        d.SetData(ExcludeFormat, new System.IO.MemoryStream(BitConverter.GetBytes(0)));
        return d;
    }

    private static bool TrySet(DataObject d)
    {
        for (var i = 0; i < 5; i++)
        {
            try { Clipboard.SetDataObject(d, copy: true); return true; }
            catch (COMException) { System.Threading.Thread.Sleep(30); }
            catch (ExternalException) { System.Threading.Thread.Sleep(30); }
        }
        return false;
    }

    // ------------------------------------------------------------------
    // Keys
    // ------------------------------------------------------------------

    private static readonly int[] Modifiers = { 0x10, 0x11, 0x12, 0x5B, 0x5C }; // Shift, Ctrl, Alt, LWin, RWin

    /// <summary>Waits (up to 1.5 s) until the hotkey's keys are up, so the
    /// keys we send aren't mixed with the ones still held.</summary>
    private static async Task WaitForKeysReleasedAsync()
    {
        for (var i = 0; i < 75; i++)
        {
            var held = false;
            foreach (var vk in Modifiers) held |= (GetAsyncKeyState(vk) & 0x8000) != 0;
            for (var vk = 0x41; vk <= 0x5A && !held; vk++) held |= (GetAsyncKeyState(vk) & 0x8000) != 0;
            if (!held) return;
            await Task.Delay(20);
        }
    }

    /// <summary>Sends Ctrl + the given key.</summary>
    private static void SendCtrl(ushort vk)
    {
        var inputs = new List<INPUT>
        {
            Key(0x11, false), Key(vk, false), Key(vk, true), Key(0x11, true),
        };
        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }

    private static INPUT Key(ushort vk, bool up) => new()
    {
        type = 1,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 2u : 0u } },
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
}
