using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace KFTCTaxCAP.Updater;

/// <summary>
/// 로딩창 exe 동작 순서 2~6단계(실행계획서 Phase 47 계약 C3, PRD §4.2 5·7단계). 1단계(인자 검사 → 창 표시 → 준비됨 Set)는
/// <see cref="Program"/>·<see cref="UpdaterWindow"/>가 맡고, 준비됨을 보낸 뒤 이 클래스를 백그라운드 스레드에서 돌린다.
/// <list type="number">
/// <item>2. 앱 PID 종료 대기 최대 30초 — 넘으면 WARN 후 진행(설치 파일의 <c>taskkill</c>이 정리).</item>
/// <item>3. 설치 파일 무인 실행, 종료 대기 최대 5분 — 실행 실패 <c>START_FAILED</c>, 초과 <c>TIMEOUT</c>(설치 파일은 죽이지 않음).</item>
/// <item>4. <c>INSTALL_RESULT</c> 기록(계약 C1).</item>
/// <item>5. 성공·실패와 관계없이 앱 재실행(작업 폴더 = 앱 폴더) — <c>finally</c>에서 반드시 시도.</item>
/// <item>6. 새 앱의 단일 인스턴스 Mutex가 생길 때까지 최대 60초 확인 — 넘으면 WARN 후 종료.</item>
/// </list>
/// 성공·실패 판정은 하지 않는다 — 새 앱이 자기 버전 = 목표 버전으로 판정한다(PRD §4.2 8단계).
/// </summary>
internal sealed class UpdaterFlow
{
#if UPDATER_SELFTEST
    // 자체 검사 전용 빌드(-p:UpdaterSelfTest=true) — 시간 초과 경로를 몇 초 안에 돌려 보고, 실행 중인 실제 앱의 Mutex와
    // 겹치지 않게 이름을 바꾼다. 일반·배포 빌드에는 들어가지 않는다.
    private static readonly TimeSpan AppExitTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SetupTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan MutexTimeout = TimeSpan.FromSeconds(5);
#else
    // 계약 C3의 시간 제한
    private static readonly TimeSpan AppExitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SetupTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MutexTimeout = TimeSpan.FromSeconds(60);
#endif
    private static readonly TimeSpan MutexPollInterval = TimeSpan.FromMilliseconds(250);

    // 계약 C1 — HKCU 아래(앱·로딩창 exe·설치 파일이 같은 사용자 계정의 승격이라 HKCU가 같다)
    private const string UpdateRegistryKey = @"Software\KFTC_VAN\KFTCTaxCAP\UPDATE";
    private const string InstallResultValue = "INSTALL_RESULT";
    private const string ResultTimeout = "TIMEOUT";
    private const string ResultStartFailed = "START_FAILED";
    private const string NoInstallLogPath = "-";

    // 설치 실패 때 updater 로그에 옮길 설치 로그 상한 — 넘으면 마지막 1MB만(CP1 M-1)
    private const int InstallLogTailLimit = 1024 * 1024;

    // 계약 C3 6단계 — 앱의 단일 인스턴스 Mutex(Global이 없으면 Local)
    private static readonly string[] AppMutexNames =
    {
#if UPDATER_SELFTEST
        @"Global\KFTCTaxCAP_SingleInstance_UpdaterSelfTest",
        @"Local\KFTCTaxCAP_SingleInstance_UpdaterSelfTest",
#else
        @"Global\KFTCTaxCAP_SingleInstance",
        @"Local\KFTCTaxCAP_SingleInstance",
#endif
    };

    // 계약 C2 — 로딩창 exe 사본이 놓이는 곳 %TEMP%\KFTCTaxCAP_update\<yyyyMMddHHmmss>\
    private const string TempRootName = "KFTCTaxCAP_update";

    // CreateProcess가 "권한 상승 필요"로 실패할 때의 Win32 오류 코드
    private const int ErrorElevationRequired = 740;

    private readonly UpdaterArguments _args;

    public UpdaterFlow(UpdaterArguments args) => _args = args;

    public void Run()
    {
        string installLogPath = "";
        string result = ResultStartFailed;
        try
        {
            try
            {
                installLogPath = ResolveInstallLogPath();
                WaitForAppExit();
                result = RunSetup(installLogPath);
            }
            catch (Exception ex)
            {
                // 설치 파일을 띄우기 전 예외면 result는 START_FAILED로 남는다.
                UpdaterLog.Error($"설치 단계 예외 — {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                WriteInstallResult(result, installLogPath);

                // 설치 실패(종료 코드 ≠ 0·TIMEOUT)면 설치 로그를 updater 로그에 옮긴다 — %TEMP%는 정리되므로 원인 자료를
                // 로그 폴더에 남긴다(계약 C3 4단계, CP1 M-1). 성공(0)·START_FAILED(로그 파일 없음)는 붙이지 않는다.
                if (result != "0" && result != ResultStartFailed && installLogPath.Length > 0)
                {
                    try { AppendInstallLog(installLogPath); }
                    catch (Exception ex) { UpdaterLog.Warn($"설치 로그 옮기기 예외 — {ex.GetType().Name}: {ex.Message}"); }
                }
            }
        }
        finally
        {
            // 5단계 — 무슨 일이 있어도 앱 재실행은 시도한다(계약 C3).
            bool started = false;
            try
            {
                started = RelaunchApp();
            }
            catch (Exception ex)
            {
                UpdaterLog.Error($"앱 재실행 예외 — {ex.GetType().Name}: {ex.Message}");
            }

            if (started)
            {
                try { WaitForAppMutex(); }
                catch (Exception ex) { UpdaterLog.Warn($"새 앱 Mutex 확인 예외 — {ex.GetType().Name}: {ex.Message}"); }
            }
        }
    }

    /// <summary>
    /// 설치 로그 경로 <c>%TEMP%\KFTCTaxCAP_update\&lt;폴더&gt;\install_&lt;4자리&gt;.log</c>(계약 C3).
    /// &lt;폴더&gt;는 이 exe 사본이 놓인 폴더다. 그 밖에서 실행됐으면(직접 실행 등) 같은 규칙으로 새 폴더를 만든다.
    /// </summary>
    private string ResolveInstallLogPath()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), TempRootName);
        string ownDir = Path.GetDirectoryName(Path.GetFullPath(Process.GetCurrentProcess().MainModule!.FileName))!;
        string appDir = Path.GetDirectoryName(Path.GetFullPath(_args.AppPath))!;

        if (string.Equals(ownDir.TrimEnd('\\'), appDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            // 실행계획서 Phase 47 실수 ④ — {app}에서 바로 실행되면 설치 파일이 이 exe를 교체하지 못한다.
            UpdaterLog.Warn($"로딩창 exe가 앱 폴더에서 실행됐습니다(%TEMP% 사본이 아님) — {ownDir}");
        }

        string folder;
        string? parent = Path.GetDirectoryName(ownDir.TrimEnd('\\'));
        if (parent != null && string.Equals(parent.TrimEnd('\\'), tempRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            folder = ownDir;
        }
        else
        {
            folder = Path.Combine(tempRoot, DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture));
            UpdaterLog.Warn($"로딩창 exe가 {tempRoot} 아래가 아닌 곳에서 실행됐습니다 — 설치 로그 폴더를 새로 만듭니다: {folder}");
        }

        Directory.CreateDirectory(folder);
        return Path.Combine(folder, "install_" + _args.Target + ".log");
    }

    /// <summary>2단계 — 앱 PID 종료 대기 최대 30초. 넘거나 확인할 수 없으면 WARN 후 진행.</summary>
    private void WaitForAppExit()
    {
        Process process;
        try
        {
            process = Process.GetProcessById(_args.AppPid);
        }
        catch (ArgumentException)
        {
            UpdaterLog.Info($"앱(PID {_args.AppPid})이 이미 종료돼 있습니다");
            return;
        }

        using (process)
        {
            var sw = Stopwatch.StartNew();
            bool exited;
            try
            {
                exited = process.WaitForExit((int)AppExitTimeout.TotalMilliseconds);
            }
            catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException)
            {
                UpdaterLog.Warn($"앱(PID {_args.AppPid}) 종료를 확인할 수 없습니다 — {ex.Message}. 그대로 진행합니다");
                return;
            }

            if (exited)
                UpdaterLog.Info($"앱(PID {_args.AppPid}) 종료 확인 — {sw.ElapsedMilliseconds}ms");
            else
                UpdaterLog.Warn($"앱(PID {_args.AppPid})이 {Describe(AppExitTimeout)} 안에 종료되지 않았습니다 — 설치 파일이 정리하도록 그대로 진행합니다");
        }
    }

    /// <summary>3단계 — 설치 파일 무인 실행. 종료 코드 문자열·<c>TIMEOUT</c>·<c>START_FAILED</c>를 돌려준다.</summary>
    private string RunSetup(string installLogPath)
    {
        // /LOG= 경로는 사용자 폴더(%TEMP%)라 공백이 있을 수 있어 큰따옴표로 감싼다.
        string arguments = $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=\"{installLogPath}\"";
        var psi = new ProcessStartInfo(_args.SetupPath, arguments)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(_args.SetupPath) ?? "",
        };

        UpdaterLog.Info($"설치 파일 실행 — \"{_args.SetupPath}\" {arguments}");

        Process? setup;
        try
        {
            setup = Process.Start(psi);
        }
        catch (Exception ex)
        {
            UpdaterLog.Error($"설치 파일 실행 실패 — {ex.GetType().Name}: {ex.Message}");
            return ResultStartFailed;
        }
        if (setup == null)
        {
            UpdaterLog.Error("설치 파일 실행 실패 — 프로세스가 만들어지지 않았습니다");
            return ResultStartFailed;
        }

        using (setup)
        {
            var sw = Stopwatch.StartNew();
            if (!setup.WaitForExit((int)SetupTimeout.TotalMilliseconds))
            {
                // 설치 파일은 죽이지 않는다(PRD §4.3 — 기다림만 멈춘다). 판정은 새 앱의 버전 비교로.
                UpdaterLog.Error($"설치 파일이 {Describe(SetupTimeout)} 안에 끝나지 않았습니다(PID {setup.Id}) — 기다림을 멈추고 앱을 다시 실행합니다");
                return ResultTimeout;
            }

            int code = setup.ExitCode;
            string text = code.ToString(CultureInfo.InvariantCulture);
            if (code == 0)
                UpdaterLog.Info($"설치 파일 종료 — 종료 코드 0, {sw.Elapsed.TotalSeconds:0.0}초");
            else
                UpdaterLog.Error($"설치 파일 종료 — 종료 코드 {text}, {sw.Elapsed.TotalSeconds:0.0}초. 설치 로그: {installLogPath}");
            return text;
        }
    }

    /// <summary>4단계 — <c>INSTALL_RESULT</c> = <c>&lt;목표 4자리&gt;|&lt;결과&gt;|&lt;yyyyMMddHHmmss&gt;|&lt;설치 로그 전체 경로&gt;</c>(계약 C1).</summary>
    private void WriteInstallResult(string result, string installLogPath)
    {
        // 설치 로그 경로를 정하지 못했으면 4번째 칸은 "-"(빈 값 금지, 계약 C1 — CP1 L-1).
        string value = string.Join("|",
            _args.Target,
            result,
            DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),
            installLogPath.Length > 0 ? installLogPath : NoInstallLogPath);
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(UpdateRegistryKey);
            key.SetValue(InstallResultValue, value, RegistryValueKind.String);
            UpdaterLog.Info($"{InstallResultValue} 기록 — {value}");
        }
        catch (Exception ex)
        {
            UpdaterLog.Error($"{InstallResultValue} 기록 실패 — {ex.GetType().Name}: {ex.Message} (값: {value})");
        }
    }

    /// <summary>
    /// 4단계(실패 시) — Inno 설치 로그를 updater 로그에 시작·끝 표시 줄과 함께 이어 붙인다.
    /// TIMEOUT이면 설치 파일이 아직 쓰는 중일 수 있어 공유 읽기로 그때까지의 내용만 읽는다. 1MB를 넘으면 마지막 1MB만
    /// (줄 중간에서 자르지 않도록 첫 줄바꿈 뒤부터) 옮기고 잘랐다고 표시한다.
    /// </summary>
    private static void AppendInstallLog(string installLogPath)
    {
        byte[] bytes;
        long totalLength;
        try
        {
            using var stream = new FileStream(installLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            totalLength = stream.Length;
            long start = Math.Max(0, totalLength - InstallLogTailLimit);
            stream.Seek(start, SeekOrigin.Begin);
            bytes = new byte[totalLength - start];
            int read = 0;
            while (read < bytes.Length)
            {
                int n = stream.Read(bytes, read, bytes.Length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read < bytes.Length) Array.Resize(ref bytes, read);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            UpdaterLog.Warn($"설치 로그를 읽을 수 없어 옮기지 못했습니다 — {installLogPath} ({ex.GetType().Name}: {ex.Message})");
            return;
        }

        bool truncated = totalLength > InstallLogTailLimit;
        int offset = 0;
        if (truncated)
        {
            // 0x0A는 UTF-8·CP949 어느 쪽에서도 다른 문자의 일부가 아니므로 여기서 자르면 글자가 깨지지 않는다.
            int newline = Array.IndexOf(bytes, (byte)0x0A);
            offset = newline >= 0 ? newline + 1 : 0;
        }

        string body = DecodeInstallLog(bytes, offset, bytes.Length - offset);
        string header = truncated
            ? $"----- 설치 로그 시작: {installLogPath} (전체 {totalLength}바이트 중 마지막 {bytes.Length - offset}바이트만) -----"
            : $"----- 설치 로그 시작: {installLogPath} -----";
        UpdaterLog.InfoBlock(header, body, "----- 설치 로그 끝 -----");
    }

    /// <summary>
    /// 설치 로그 인코딩 판별. Inno Setup 6(6.7.1 실측)은 UTF-8 + BOM으로 쓰지만 방어적으로 BOM → 엄격한 UTF-8 → CP949 순으로 본다.
    /// </summary>
    private static string DecodeInstallLog(byte[] bytes, int offset, int count)
    {
        if (count >= 3 && bytes[offset] == 0xEF && bytes[offset + 1] == 0xBB && bytes[offset + 2] == 0xBF)
            return new UTF8Encoding(false).GetString(bytes, offset + 3, count - 3);
        if (count >= 2 && bytes[offset] == 0xFF && bytes[offset + 1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, offset + 2, count - 2);

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, offset, count);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(949).GetString(bytes, offset, count);
        }
    }

    /// <summary>
    /// 5단계 — 앱 재실행. 작업 폴더는 앱 폴더(<c>{app}</c>) — 아니면 KFTC_GIRO.dll이 작업 폴더 기준으로 엉뚱한 곳에
    /// <c>log\</c>를 만든다(설치 스크립트 주석, 실행계획서 실수 ⑤). <c>--mode tray</c>면 인자 <c>--tray</c>, normal이면 인자 없음.
    /// </summary>
    private bool RelaunchApp()
    {
        string arguments = _args.TrayMode ? "--tray" : "";
        string workingDir = Path.GetDirectoryName(_args.AppPath) ?? "";
        UpdaterLog.Info($"앱 재실행 — \"{_args.AppPath}\" {(arguments.Length == 0 ? "(인자 없음)" : arguments)}, 작업 폴더 {workingDir}");

        var psi = new ProcessStartInfo(_args.AppPath, arguments)
        {
            UseShellExecute = false,
            WorkingDirectory = workingDir,
        };

        try
        {
            using Process? p = Process.Start(psi);
            UpdaterLog.Info($"앱 재실행됨 — PID {p?.Id.ToString(CultureInfo.InvariantCulture) ?? "?"}");
            return p != null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorElevationRequired)
        {
            // 이 exe가 관리자 권한 없이 떴는데(정상 경로에서는 앱에게서 이어받음) 앱이 requireAdministrator인 경우.
            // ShellExecute로 다시 시도한다 — UAC 창이 뜰 수 있지만 앱이 아예 안 뜨는 것보다 낫다.
            UpdaterLog.Warn("앱 재실행에 관리자 권한이 필요합니다 — ShellExecute로 다시 시도합니다");
            psi.UseShellExecute = true;
            using Process? p = Process.Start(psi);
            UpdaterLog.Info($"앱 재실행됨(ShellExecute) — PID {p?.Id.ToString(CultureInfo.InvariantCulture) ?? "?"}");
            return true;
        }
        catch (Exception ex)
        {
            UpdaterLog.Error($"앱 재실행 실패 — {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>6단계 — 새 앱의 단일 인스턴스 Mutex가 생길 때까지 최대 60초.</summary>
    private void WaitForAppMutex()
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < MutexTimeout)
        {
            string? found = FindAppMutex();
            if (found != null)
            {
                UpdaterLog.Info($"새 앱 기동 확인({found}) — {sw.ElapsedMilliseconds}ms. 로딩창을 닫습니다");
                return;
            }
            Thread.Sleep(MutexPollInterval);
        }
        UpdaterLog.Warn($"새 앱의 단일 인스턴스 Mutex가 {Describe(MutexTimeout)} 안에 생기지 않았습니다 — 로딩창을 닫고 종료합니다");
    }

    private static string? FindAppMutex()
    {
        foreach (string name in AppMutexNames)
        {
            try
            {
                if (Mutex.TryOpenExisting(name, MutexRights.Synchronize, out Mutex? m))
                {
                    m.Dispose();
                    return name;
                }
            }
            catch (UnauthorizedAccessException)
            {
                // 있지만 열 권한이 없음 — 존재는 확인된 것이다.
                return name;
            }
        }
        return null;
    }

    /// <summary>로그용 시간 표기 — 분 단위로 떨어지면 "5분", 아니면 "30초".</summary>
    private static string Describe(TimeSpan span) =>
        span.TotalSeconds >= 60 && span.TotalSeconds % 60 == 0
            ? $"{span.TotalMinutes:0}분"
            : $"{span.TotalSeconds:0}초";
}
