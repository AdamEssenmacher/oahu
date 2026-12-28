// Linked into the two Windows checks only. The native fixture is built by their PowerShell runners.
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinUITests;

internal static partial class TextInput
{
    private enum InputMode { CheckFocus = -1, Insert, Compose }

    [LibraryImport("OahuTestInput.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int Input(string? value, InputMode mode);

    internal static void TypeText(string? text, bool composing = false)
    {
        int hr = Input(text, composing ? InputMode.Compose : InputMode.Insert);
        if (hr != 0) throw new InvalidOperationException($"Text Services edit failed (0x{hr:X8})");
    }

    internal static async Task Focus(TextBox box)
    {
        if (!box.Focus(FocusState.Programmatic)) throw new InvalidOperationException("Editor focus failed.");
        // WinUI can report keyboard focus before Text Services has a document.
        for (int i = 0; i < 100; i++)
        {
            await Task.Delay(16);
            if (box.FocusState != FocusState.Unfocused && Input(box.Text, InputMode.CheckFocus) == 0) return;
        }
        throw new InvalidOperationException($"Text Services did not focus '{box.Text}'");
    }
}
