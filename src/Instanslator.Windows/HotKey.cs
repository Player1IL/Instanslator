using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Instanslator.Windows;

[Flags]
public enum HotKeyModifiers : uint
{
    None = 0,
    Alt = 0x1,
    Control = 0x2,
    Shift = 0x4,
    Windows = 0x8,
    NoRepeat = 0x4000,
}

/// <summary>
/// A system-wide hotkey bound to a window. Windows posts WM_HOTKEY (<see cref="Message"/>) with
/// <see cref="Id"/> to that window; the UI layer listens for it.
/// </summary>
public sealed class HotKey : IDisposable
{
    public const int Message = 0x0312;

    private readonly nint _window;

    /// <param name="virtualKey">A Win32 virtual-key code, e.g. 0x54 for T.</param>
    /// <exception cref="Win32Exception">The combination is already taken by another application.</exception>
    public HotKey(nint window, int id, HotKeyModifiers modifiers, uint virtualKey)
    {
        if (!Native.RegisterHotKey(window, id, (uint)(modifiers | HotKeyModifiers.NoRepeat), virtualKey))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        _window = window;
        Id = id;
    }

    public int Id { get; }

    public void Dispose() => Native.UnregisterHotKey(_window, Id);
}

public static class WindowPosition
{
    /// <summary>Moves a window's top-left corner to a point in physical screen pixels, keeping its size.</summary>
    public static void MoveTo(nint window, int x, int y) =>
        Native.SetWindowPos(window, 0, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
}
