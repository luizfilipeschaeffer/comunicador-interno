using System.Runtime.InteropServices;

namespace ComunicadorInterno.Shared;

public static class NativeWindowChrome
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Arredonda cantos no Windows 11 (DWM). No-op se falhar.</summary>
    public static void TryEnableRoundedCorners(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return;
        try
        {
            var pref = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref pref, sizeof(int));
        }
        catch
        {
            // Win10 / ambiente sem DWM — ignora
        }
    }
}
