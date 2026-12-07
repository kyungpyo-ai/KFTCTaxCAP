using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 60 P60-2(docs/operations/development_plan.md, PRD §8.2) — 자동 재시작 감시 프로세스 띄우기(앱 → 감시)와 앱 다시 켜기(감시 → 앱).
///
/// 두 방향 모두 <c>CreateProcess</c>를 직접 부르고 <c>bInheritHandles=FALSE</c>다(착수 전 확정 #2) — <c>Process.Start(UseShellExecute=false)</c>는
/// .NET Framework에서 <c>bInheritHandles=TRUE</c>로 불러 상속 가능한 핸들(리스닝 소켓 등)이 넘어간다(Phase 49 8002 미개방 결함과 같은 종류).
/// 환경 블록은 현재 환경 + <see cref="RestartHistory.EnvironmentVariableName"/>을 직접 만든다(<c>CREATE_UNICODE_ENVIRONMENT</c>, 이중 널 끝).
/// 받은 프로세스·스레드 핸들은 바로 닫는다. WPF를 참조하지 않는다. 어떤 메서드도 예외를 밖으로 던지지 않는다.
/// </summary>
internal static class WatchdogLauncher
{
    /// <summary>감시 모드 인자(<c>KFTCTaxCAP.exe --watchdog &lt;pid&gt; &lt;기동 시각 UTC FILETIME 10진&gt;</c>). 배포본에서도 받는다.</summary>
    public const string WatchdogArg = "--watchdog";

    /// <summary>감시 → 앱 다시 켜기 인자(트레이 모드, PRD §8.1).</summary>
    public const string TrayArg = "--tray";

    /// <summary>
    /// 앱 기동 직후 한 번 — <see cref="RestartHistory.EnvironmentVariableName"/>을 읽고 <b>이 프로세스 환경에서 곧바로 지운다</b>
    /// (실수 ② — 이 앱이 띄우는 다른 자식, 예: 업데이트 로딩창 exe → 새 앱이 물려받지 않게. <c>AppReadySignal.TakeFromEnvironment</c>와 같은 처리).
    /// 변수가 없거나 형식이 틀리면 <see cref="RestartHistory.Empty"/>.
    /// </summary>
    public static RestartHistory TakeRestartHistoryFromEnvironment()
    {
        try
        {
            string? value = Environment.GetEnvironmentVariable(RestartHistory.EnvironmentVariableName);
            if (value is null)
                return RestartHistory.Empty;
            Environment.SetEnvironmentVariable(RestartHistory.EnvironmentVariableName, null);
            return RestartHistory.Parse(value);
        }
        catch (Exception)
        {
            return RestartHistory.Empty;
        }
    }

    /// <summary>이 프로세스의 기동 시각(UTC FILETIME, <c>GetProcessTimes</c> 원값 — 감시 쪽도 같은 API로 얻어 정확히 비교한다).</summary>
    public static bool TryGetCurrentProcessStartFileTime(out long creationFileTimeUtc)
    {
        creationFileTimeUtc = 0;
        try
        {
            return Native.GetProcessTimes(Native.GetCurrentProcess(), out creationFileTimeUtc, out _, out _, out _) && creationFileTimeUtc > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 정식 인스턴스가 표시 파일을 쓴 직후 부른다 — 자기 자신을 <c>--watchdog &lt;pid&gt; &lt;기동 시각&gt;</c>로 띄운다.
    /// <paramref name="historyForWatchdog"/>가 유효하고 시각이 1개 이상일 때만 환경 변수(<c>exit</c> 없이 — <see cref="RestartHistory.WithoutExitCode"/>)를 싣는다.
    /// 실패하면 <c>WARN</c>(PRD §8.4 첫 줄) 한 줄 후 <see langword="false"/> — 앱은 그대로 동작한다.
    /// </summary>
    public static bool StartWatchdog(int processId, RestartHistory? historyForWatchdog)
    {
        try
        {
            if (!TryGetCurrentProcessStartFileTime(out long startFileTime))
            {
                WarnStartFailed("기동 시각을 읽지 못함(GetProcessTimes)");
                return false;
            }

            string? exe = GetOwnExePath();
            if (exe is null)
            {
                WarnStartFailed("실행 파일 경로를 읽지 못함");
                return false;
            }

            string? env = null;
            if (historyForWatchdog is not null && historyForWatchdog.IsValid && historyForWatchdog.TimesUtc.Count > 0)
                env = historyForWatchdog.WithoutExitCode().Format();

            string arguments = WatchdogArg + " " + processId.ToString(CultureInfo.InvariantCulture) + " " + startFileTime.ToString(CultureInfo.InvariantCulture);
            if (!TryCreateProcess(exe, arguments, env, Native.CREATE_NO_WINDOW, out int watchdogPid, out string error))
            {
                WarnStartFailed(error);
                return false;
            }

            FileLogger.Info(LogCategory.App,
                $"[자동 재시작] 감시 프로세스 시작 — pid {watchdogPid.ToString(CultureInfo.InvariantCulture)}" +
                (env is null ? string.Empty : $", 이력 전달 {env}"));
            return true;
        }
        catch (Exception ex)
        {
            WarnStartFailed($"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>감시 → 앱: <c>"&lt;exe&gt;" --tray</c>, 작업 폴더 = exe 폴더, 환경 = 현재 환경 + 이력(<paramref name="historyEnv"/>, <c>v1;exit=…;at=…</c>).</summary>
    public static bool TryStartApp(string historyEnv, out int appPid, out string error)
    {
        appPid = 0;
        string? exe = GetOwnExePath();
        if (exe is null)
        {
            error = "실행 파일 경로를 읽지 못함";
            return false;
        }
        return TryCreateProcess(exe, TrayArg, historyEnv, 0, out appPid, out error);
    }

    /// <summary>이 프로세스의 exe 전체 경로(<c>GetModuleFileName(NULL)</c>). 실패하면 null.</summary>
    public static string? GetOwnExePath()
    {
        try
        {
            var sb = new StringBuilder(32768);
            int len = Native.GetModuleFileName(IntPtr.Zero, sb, sb.Capacity);
            return len > 0 && len < sb.Capacity ? sb.ToString(0, len) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// <c>CreateProcessW</c>(<c>bInheritHandles=FALSE</c>, <c>CREATE_UNICODE_ENVIRONMENT | extraFlags</c>, 작업 폴더 = exe 폴더).
    /// <paramref name="historyEnv"/>가 null이면 환경 블록에서 <see cref="RestartHistory.EnvironmentVariableName"/>을 <b>뺀다</b>(남은 값이 넘어가지 않게).
    /// 받은 핸들은 바로 닫는다.
    /// </summary>
    internal static bool TryCreateProcess(string exePath, string arguments, string? historyEnv, uint extraFlags, out int pid, out string error)
    {
        pid = 0;
        error = string.Empty;
        IntPtr envBlock = IntPtr.Zero;
        try
        {
            string block = BuildEnvironmentBlock(historyEnv);
            envBlock = Marshal.StringToHGlobalUni(block); // block 끝 "\0\0" + 마샬러가 붙이는 널 — 이중 널 끝 보장

            // lpCommandLine은 CreateProcessW가 고쳐 쓸 수 있어야 한다 — StringBuilder(쓰기 가능 버퍼)로 넘긴다.
            var commandLine = new StringBuilder("\"" + exePath + "\" " + arguments);
            commandLine.EnsureCapacity(commandLine.Length + 1);

            var si = new Native.STARTUPINFO { cb = Marshal.SizeOf(typeof(Native.STARTUPINFO)) };
            string? workDir = Path.GetDirectoryName(exePath);

            bool ok = Native.CreateProcess(
                exePath, commandLine, IntPtr.Zero, IntPtr.Zero,
                bInheritHandles: false,
                Native.CREATE_UNICODE_ENVIRONMENT | extraFlags,
                envBlock, string.IsNullOrEmpty(workDir) ? null : workDir,
                ref si, out Native.PROCESS_INFORMATION pi);
            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                error = $"CreateProcess 실패(Win32 오류 {err.ToString(CultureInfo.InvariantCulture)})";
                return false;
            }

            pid = pi.dwProcessId;
            if (pi.hThread != IntPtr.Zero)
                Native.CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero)
                Native.CloseHandle(pi.hProcess);
            return true;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
        finally
        {
            if (envBlock != IntPtr.Zero)
                Marshal.FreeHGlobal(envBlock);
        }
    }

    /// <summary>현재 환경(이름 대소문자 무시 정렬) + 이력 변수. 각 항목 뒤 널, 끝에 널 하나 더.</summary>
    internal static string BuildEnvironmentBlock(string? historyEnv)
    {
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is not string key || key.Length == 0 || key.IndexOf('=') >= 0 || key.IndexOf('\0') >= 0)
                continue;
            string value = entry.Value as string ?? string.Empty;
            if (value.IndexOf('\0') >= 0)
                continue;
            vars[key] = value;
        }

        vars.Remove(RestartHistory.EnvironmentVariableName);
        if (historyEnv is not null)
            vars[RestartHistory.EnvironmentVariableName] = historyEnv;

        var sb = new StringBuilder();
        foreach (KeyValuePair<string, string> kv in vars)
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        if (vars.Count == 0)
            sb.Append('\0');
        sb.Append('\0');
        return sb.ToString();
    }

    private static void WarnStartFailed(string reason) =>
        FileLogger.Warn(LogCategory.App, $"자동 재시작 감시 프로세스를 띄우지 못함 — 이번 실행은 자동 재시작 없음 ({reason})");

    /// <summary>감시 프로세스·런처가 쓰는 Win32 선언(x86/x64 공용 — 포인터는 <see cref="IntPtr"/>).</summary>
    internal static class Native
    {
        public const uint CREATE_NO_WINDOW = 0x08000000;
        public const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        public const uint SYNCHRONIZE = 0x00100000;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x00001000;
        public const uint INFINITE = 0xFFFFFFFF;
        public const uint WAIT_OBJECT_0 = 0;
        public const int ERROR_INVALID_PARAMETER = 87;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct STARTUPINFO
        {
            public int cb;
            public string? lpReserved;
            public string? lpDesktop;
            public string? lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CreateProcess(
            string lpApplicationName,
            StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string? lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetProcessTimes(IntPtr hProcess, out long lpCreationTime, out long lpExitTime, out long lpKernelTime, out long lpUserTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", EntryPoint = "GetModuleFileNameW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern int GetModuleFileName(IntPtr hModule, StringBuilder lpFilename, int nSize);
    }
}
