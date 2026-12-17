using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace ComunicadorInterno.Shared;

/// <summary>
/// Lança processos na sessão interativa do console a partir do SYSTEM (Session 0 não mostra UI).
/// Usado pelo serviço do Client e pelo Install.exe quiet (tarefa SYSTEM).
/// </summary>
public static class SessionProcessLauncher
{
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const uint CREATE_NEW_PROCESS_GROUP = 0x00000200;
    private const short SW_HIDE = 0;

    public static int? FindActiveSessionId()
    {
        var console = WTSGetActiveConsoleSessionId();
        if (console != 0xFFFFFFFF && IsSessionActive(console))
            return (int)console;

        if (WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var ptr, out var count) == 0)
            return null;

        try
        {
            var size = Marshal.SizeOf<WTS_SESSION_INFO>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WTS_SESSION_INFO>(ptr + i * size);
                if (info.State == WTS_CONNECTSTATE_CLASS.WTSActive && info.SessionId != 0)
                    return info.SessionId;
            }
        }
        finally
        {
            WTSFreeMemory(ptr);
        }

        return null;
    }

    public static bool IsAgentRunning(string exePath) =>
        TryFindAgentPid(exePath, out _);

    public static bool TryFindAgentPid(string exePath, out int processId)
    {
        processId = 0;
        var name = Path.GetFileNameWithoutExtension(exePath);
        var fullTarget = Path.GetFullPath(exePath);
        foreach (var p in Process.GetProcessesByName(name))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                // Serviço Windows (--service) roda em Session 0 — não conta como agente
                if (ProcessIdToSessionId((uint)p.Id, out var sessionId) && sessionId == 0)
                    continue;

                string? path = null;
                try { path = p.MainModule?.FileName; } catch { /* ignore */ }

                // Single-file às vezes não expõe MainModule — aceita mesmo nome
                if (path is null ||
                    string.Equals(Path.GetFullPath(path), fullTarget, StringComparison.OrdinalIgnoreCase))
                {
                    if (!p.HasExited)
                    {
                        processId = p.Id;
                        return true;
                    }
                }
            }
            catch
            {
                // access denied / exited
            }
        }
        return false;
    }

    public static void KillAgents(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return;

        var fullTarget = Path.GetFullPath(exePath);
        var name = Path.GetFileNameWithoutExtension(exePath);
        foreach (var p in Process.GetProcessesByName(name))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                if (ProcessIdToSessionId((uint)p.Id, out var sessionId) && sessionId == 0)
                    continue;

                string? path = null;
                try { path = p.MainModule?.FileName; } catch { /* ignore */ }

                // Single-file às vezes não expõe MainModule — mata outros com o mesmo nome
                if (path is null ||
                    string.Equals(Path.GetFullPath(path), fullTarget, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(3000);
                }
            }
            catch
            {
                // ignore
            }
        }
    }

    /// <summary>Mata todo processo com o mesmo nome do .exe (serviço, agente, cópia LocalAppData), exceto o atual.</summary>
    public static void KillAllByName(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return;

        var name = Path.GetFileNameWithoutExtension(exePath);
        foreach (var p in Process.GetProcessesByName(name))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                p.Kill(entireProcessTree: true);
                p.WaitForExit(5000);
            }
            catch
            {
                // ignore
            }
        }
    }

    public static bool TryLaunchAgent(string exePath, out int processId, out string error) =>
        TryLaunchInActiveSession(exePath, "--agent", out processId, out error);

    /// <summary>Inicia exePath com o token do usuário da sessão ativa (requer SYSTEM).</summary>
    public static bool TryLaunchInActiveSession(string exePath, string? arguments, out int processId, out string error)
    {
        processId = 0;
        error = "";
        var sessionId = FindActiveSessionId();
        if (sessionId is null)
        {
            error = "Nenhuma sessão interativa ativa.";
            return false;
        }

        if (WTSQueryUserToken((uint)sessionId.Value, out var userToken) == 0)
        {
            error = "WTSQueryUserToken falhou: " + Marshal.GetLastWin32Error();
            return false;
        }

        try
        {
            if (!DuplicateTokenEx(userToken, 0x10000000, IntPtr.Zero,
                    SECURITY_IMPERSONATION_LEVEL.SecurityImpersonation,
                    TOKEN_TYPE.TokenPrimary, out var primaryToken))
            {
                error = "DuplicateTokenEx falhou: " + Marshal.GetLastWin32Error();
                return false;
            }

            try
            {
                if (!CreateEnvironmentBlock(out var env, primaryToken, false))
                {
                    error = "CreateEnvironmentBlock falhou: " + Marshal.GetLastWin32Error();
                    return false;
                }

                try
                {
                    var si = new STARTUPINFO
                    {
                        cb = Marshal.SizeOf<STARTUPINFO>(),
                        lpDesktop = @"winsta0\default",
                        dwFlags = 0x00000001, // STARTF_USESHOWWINDOW
                        wShowWindow = SW_HIDE
                    };
                    var cmd = string.IsNullOrWhiteSpace(arguments) ? $"\"{exePath}\"" : $"\"{exePath}\" {arguments}";
                    var created = CreateProcessAsUser(
                        primaryToken,
                        null,
                        cmd,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        false,
                        CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW | CREATE_NEW_PROCESS_GROUP,
                        env,
                        Path.GetDirectoryName(exePath),
                        ref si,
                        out var pi);

                    if (!created)
                    {
                        error = "CreateProcessAsUser falhou: " + Marshal.GetLastWin32Error();
                        return false;
                    }

                    processId = pi.dwProcessId;
                    CloseHandle(pi.hThread);
                    CloseHandle(pi.hProcess);
                    return true;
                }
                finally
                {
                    DestroyEnvironmentBlock(env);
                }
            }
            finally
            {
                CloseHandle(primaryToken);
            }
        }
        finally
        {
            CloseHandle(userToken);
        }
    }

    private static bool IsSessionActive(uint sessionId)
    {
        if (WTSQuerySessionInformation(IntPtr.Zero, sessionId, WTS_INFO_CLASS.WTSConnectState,
                out var buffer, out _) == 0)
            return false;
        try
        {
            var state = (WTS_CONNECTSTATE_CLASS)Marshal.ReadInt32(buffer);
            return state == WTS_CONNECTSTATE_CLASS.WTSActive;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    private enum WTS_CONNECTSTATE_CLASS
    {
        WTSActive = 0,
        WTSConnected = 1,
        WTSConnectQuery = 2,
        WTSShadow = 3,
        WTSDisconnected = 4,
        WTSIdle = 5,
        WTSListen = 6,
        WTSReset = 7,
        WTSDown = 8,
        WTSInit = 9
    }

    private enum WTS_INFO_CLASS
    {
        WTSConnectState = 8
    }

    private enum SECURITY_IMPERSONATION_LEVEL
    {
        SecurityImpersonation = 2
    }

    private enum TOKEN_TYPE
    {
        TokenPrimary = 1
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFO
    {
        public int SessionId;
        public IntPtr pWinStationName;
        public WTS_CONNECTSTATE_CLASS State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll")]
    private static extern bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern int WTSEnumerateSessions(
        IntPtr hServer, int Reserved, int Version, out IntPtr ppSessionInfo, out int pCount);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern int WTSQueryUserToken(uint sessionId, out IntPtr phToken);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern int WTSQuerySessionInformation(
        IntPtr hServer, uint sessionId, WTS_INFO_CLASS wtsInfoClass, out IntPtr ppBuffer, out int pBytesReturned);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken, uint dwDesiredAccess, IntPtr lpTokenAttributes,
        SECURITY_IMPERSONATION_LEVEL impersonationLevel, TOKEN_TYPE tokenType, out IntPtr phNewToken);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUser(
        IntPtr hToken,
        string? lpApplicationName,
        string lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
