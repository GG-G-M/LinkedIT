using System.Runtime.InteropServices;
using System.Threading;
using Clipboard = System.Windows.Clipboard;

namespace LinkedIT.App;

/// <summary>
/// Small retry wrapper around the Windows clipboard. Another process can hold
/// the clipboard open for a few milliseconds, which makes WPF throw a
/// COMException; a short retry loop handles that without crashing the app.
/// </summary>
internal static class ClipboardIo
{
    private const int MaxAttempts = 6;

    public static bool TryGetText(out string text)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            try
            {
                if (!Clipboard.ContainsText())
                {
                    text = string.Empty;
                    return false;
                }

                text = Clipboard.GetText();
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(25);
            }
            catch (ExternalException)
            {
                Thread.Sleep(25);
            }
        }

        text = string.Empty;
        return false;
    }

    public static bool TrySetText(string text)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(25);
            }
            catch (ExternalException)
            {
                Thread.Sleep(25);
            }
        }

        return false;
    }
}
