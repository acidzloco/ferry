using Avalonia.Input;

namespace Ferry.App.Services;

/// <summary>
/// Avalonia keys → Windows virtual-key codes for remote control. The host replays the VK with its own keyboard
/// layout. <c>Extended</c> marks the keys SendInput needs KEYEVENTF_EXTENDEDKEY for (arrows, Home/End, PgUp/PgDn,
/// Insert/Delete, right Ctrl/Alt, numpad Enter and divide, NumLock, PrintScreen, Windows/menu keys) — without it
/// navigation keys turn into numpad digits on the host.
/// </summary>
public static class KeyMap
{
    public static (int Vk, bool Extended)? ToWindows(Key key, PhysicalKey physical)
    {
        if (key is >= Key.A and <= Key.Z) return (0x41 + (key - Key.A), false);
        if (key is >= Key.D0 and <= Key.D9) return (0x30 + (key - Key.D0), false);
        if (key is >= Key.F1 and <= Key.F24) return (0x70 + (key - Key.F1), false);
        if (key is >= Key.NumPad0 and <= Key.NumPad9) return (0x60 + (key - Key.NumPad0), false);
        return key switch
        {
            Key.Back => (0x08, false),
            Key.Tab => (0x09, false),
            Key.Enter => (0x0D, physical == PhysicalKey.NumPadEnter),
            Key.Pause => (0x13, false),
            Key.CapsLock => (0x14, false),
            Key.Escape => (0x1B, false),
            Key.Space => (0x20, false),
            Key.PageUp => (0x21, true),
            Key.PageDown => (0x22, true),
            Key.End => (0x23, true),
            Key.Home => (0x24, true),
            Key.Left => (0x25, true),
            Key.Up => (0x26, true),
            Key.Right => (0x27, true),
            Key.Down => (0x28, true),
            Key.PrintScreen => (0x2C, true),
            Key.Insert => (0x2D, true),
            Key.Delete => (0x2E, true),
            Key.LWin => (0x5B, true),
            Key.RWin => (0x5C, true),
            Key.Apps => (0x5D, true),
            Key.Multiply => (0x6A, false),
            Key.Add => (0x6B, false),
            Key.Separator => (0x6C, false),
            Key.Subtract => (0x6D, false),
            Key.Decimal => (0x6E, false),
            Key.Divide => (0x6F, true),
            Key.NumLock => (0x90, true),
            Key.Scroll => (0x91, false),
            Key.LeftShift => (0xA0, false),
            Key.RightShift => (0xA1, false),
            Key.LeftCtrl => (0xA2, false),
            Key.RightCtrl => (0xA3, true),
            Key.LeftAlt => (0xA4, false),
            Key.RightAlt => (0xA5, true),
            Key.OemSemicolon => (0xBA, false),
            Key.OemPlus => (0xBB, false),
            Key.OemComma => (0xBC, false),
            Key.OemMinus => (0xBD, false),
            Key.OemPeriod => (0xBE, false),
            Key.OemQuestion => (0xBF, false),
            Key.OemTilde => (0xC0, false),
            Key.OemOpenBrackets => (0xDB, false),
            Key.OemPipe => (0xDC, false),
            Key.OemCloseBrackets => (0xDD, false),
            Key.OemQuotes => (0xDE, false),
            Key.OemBackslash => (0xE2, false),
            _ => null,
        };
    }
}
