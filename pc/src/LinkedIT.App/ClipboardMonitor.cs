using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LinkedIT.App;

/// <summary>
/// Watches the Windows clipboard with the Win32 AddClipboardFormatListener API
/// (no polling): the window receives WM_CLIPBOARDUPDATE whenever any app copies
/// text, then <see cref="ClipboardChanged"/> fires on the UI thread.
/// </summary>
public sealed class ClipboardMonitor : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private readonly IntPtr _handle;
    private readonly HwndSource _source;
    private bool _registered;
    private bool _disposed;

    public ClipboardMonitor(Window window)
    {
        _handle = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_handle)
                  ?? throw new InvalidOperationException("The window has no message source.");
        _source.AddHook(WndProc);
        _registered = AddClipboardFormatListener(_handle);
    }

    public event Action? ClipboardChanged;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate)
        {
            ClipboardChanged?.Invoke();
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_registered)
        {
            RemoveClipboardFormatListener(_handle);
            _registered = false;
        }

        _source.RemoveHook(WndProc);
    }
}
