using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ComunicadorInterno.Client;

/// <summary>
/// Detecta se a sessão local está no desktop desbloqueado (disponível) ou lock/logon.
/// </summary>
internal static class SessionAvailability
{
    public static bool IsDesktopUnlocked()
    {
        // OpenInputDesktop falha no Secure Desktop (Win+L / logon)
        var h = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
        if (h == IntPtr.Zero)
            return false;
        CloseDesktop(h);
        return true;
    }

    public static void Subscribe(Action<bool> onAvailableChanged)
    {
        SystemEvents.SessionSwitch += (_, e) =>
        {
            switch (e.Reason)
            {
                case SessionSwitchReason.SessionLock:
                case SessionSwitchReason.SessionLogoff:
                    onAvailableChanged(false);
                    break;
                case SessionSwitchReason.SessionUnlock:
                case SessionSwitchReason.SessionLogon:
                    onAvailableChanged(true);
                    break;
            }
        };
    }

    private const uint DESKTOP_READOBJECTS = 0x0001;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr hDesktop);
}
