using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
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
/// <item>3. 설치 파일 무인 실행, 종료 대기 최대 5분 — 실행 실패 <c>START_FAILED</c>, 초과 <c>TIMEOUT</c>(설치 파일은 죽이지 않음).
/// 기다리는 동안 설치 로그를 250ms마다 읽어 진행을 창에 알린다(P50-13·계약 C23, <see cref="InstallLogTracker"/>).</item>
/// <item>4. <c>INSTALL_RESULT</c> 기록(계약 C1).</item>
/// <item>5. 성공·실패와 관계없이 앱 재실행(작업 폴더 = 앱 폴더) — <c>finally</c>에서 반드시 시도. 실행 직전에 창을 4단계 "다시 시작"으로 넘기고,
/// 새 앱 준비됨 이벤트를 만들어 이름을 환경 변수로 넘긴다. 실행 직후 <c>AllowSetForegroundWindow</c>(Phase 49 계약 C13).</item>
/// <item>6. 새 앱이 준비됨 이벤트를 Set할 때까지 최대 60초 — 단 새 앱 Mutex가 보인 뒤로는 최대 10초만 더 기다린다(이벤트를 모르는 옛 앱으로
/// 하향했을 때·ShellExecute 대체 경로). Phase 47은 Mutex가 보이면 바로 닫아 새 앱 홈 창이 뜨기 전에 로딩창이 사라지는 빈 틈이 있었다(계약 C13).</item>
/// </list>
/// 성공·실패 판정은 하지 않는다 — 새 앱이 자기 버전 = 목표 버전으로 판정한다(PRD §4.2 8단계).
/// </summary>
internal sealed class UpdaterFlow
{
#if UPDATER_SELFTEST
    // 자체 검사 전용 빌드(-p:UpdaterSelfTest=true) — 시간 초과 경로를 몇 초 안에 돌려 보고, 실행 중인 실제 앱의 Mutex와
    // 겹치지 않게 이름을 바꾼다. 일반·배포 빌드에는 들어가지 않는다.
    // 준비됨 전체 상한만 줄인다. Mutex 뒤 추가 대기(10초)는 운영 값 그대로 — 그 값 자체를 확인하려고.
    private static readonly TimeSpan AppExitTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SetupTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan AppReadyTimeout = TimeSpan.FromSeconds(20);
#else
    // 계약 C3의 시간 제한
    private static readonly TimeSpan AppExitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SetupTimeout = TimeSpan.FromMinutes(5);
    // 계약 C13 — 새 앱 준비됨 대기 전체 상한(Phase 47 Mutex 대기와 같은 60초)
    private static readonly TimeSpan AppReadyTimeout = TimeSpan.FromSeconds(60);
#endif
    // 계약 C13 — 새 앱 Mutex가 보인 뒤 준비됨을 더 기다리는 상한(옛 앱으로 하향 — 준비됨 신호가 오지 않는 경로)
    private static readonly TimeSpan AfterMutexGrace = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MutexPollInterval = TimeSpan.FromMilliseconds(250);

    // 계약 C1 — HKCU 아래(앱·로딩창 exe·설치 파일이 같은 사용자 계정의 승격이라 HKCU가 같다)
#if UPDATER_SELFTEST
    // 자체 검사 빌드는 앱 키를 건드리지 않는다(앱·하네스가 같은 시각에 UPDATE 키를 쓸 수 있음 — Phase 49 병행 작업). 검사 뒤 키를 지운다.
    private const string UpdateRegistryKey = @"Software\KFTC_VAN\KFTCTaxCAP_UpdaterSelfTest\UPDATE";
#else
    private const string UpdateRegistryKey = @"Software\KFTC_VAN\KFTCTaxCAP\UPDATE";
#endif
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

    /// <summary>새 앱 준비됨 이벤트 이름을 넘기는 환경 변수(계약 C13). 배포본은 실행 인자를 무시하므로 인자 대신 환경 변수로 넘긴다.</summary>
    internal const string AppReadyEnvironmentVariable = "KFTCTAXCAP_APP_READY_EVENT";

    /// <summary>새 앱 준비됨 이벤트 이름 접두사(계약 C13) — 뒤에 이 exe의 PID. 새 앱은 <c>Local\KFTCTaxCAP_AppReady_&lt;숫자&gt;</c> 형식일 때만 열어 Set한다.</summary>
    internal const string AppReadyEventPrefix = @"Local\KFTCTaxCAP_AppReady_";

    // AllowSetForegroundWindow(ASFW_ANY) — 특정 PID에 넘기지 못했을 때 모든 프로세스에 허용(계약 C13·D23)
    private const uint AsfwAny = unchecked((uint)-1);

    // 계약 C2 — 로딩창 exe 사본이 놓이는 곳 %TEMP%\KFTCTaxCAP_update\<yyyyMMddHHmmss>\
    private const string TempRootName = "KFTCTaxCAP_update";

    // CreateProcess가 "권한 상승 필요"로 실패할 때의 Win32 오류 코드
    private const int ErrorElevationRequired = 740;

    private readonly UpdaterArguments _args;
    private readonly Action? _onRestartStage;
    private readonly Action<InstallProgressSnapshot>? _onInstallProgress;

    /// <param name="args">검사한 인자.</param>
    /// <param name="onRestartStage">앱을 다시 실행하기 직전에 부른다(창을 4단계 "다시 시작"으로 — 계약 C13). 이 흐름의 스레드(백그라운드)에서 부르므로 UI로 넘기는 것은 호출자 몫.</param>
    /// <param name="onInstallProgress">설치 파일이 도는 동안 약 250ms마다 부른다(계약 C23). 역시 백그라운드 스레드 — UI로 넘기는 것은 호출자 몫. 예외는 삼킨다.</param>
    public UpdaterFlow(UpdaterArguments args, Action? onRestartStage = null, Action<InstallProgressSnapshot>? onInstallProgress = null)
    {
        _args = args;
        _onRestartStage = onRestartStage;
        _onInstallProgress = onInstallProgress;
    }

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
            // 5단계 — 무슨 일이 있어도 앱 재실행은 시도한다(계약 C3). 화면 전환·이벤트 준비가 실패해도 재실행은 한다.
            try { _onRestartStage?.Invoke(); }
            catch (Exception ex) { UpdaterLog.Warn($"4단계 화면 전환 예외 — {ex.GetType().Name}: {ex.Message}"); }

            EventWaitHandle? appReady = null;
            string? appReadyName = null;
            try { appReady = CreateAppReadyEvent(out appReadyName); }
            catch (Exception ex) { UpdaterLog.Warn($"새 앱 준비됨 이벤트 준비 예외 — {ex.GetType().Name}: {ex.Message}"); }

            try
            {
                bool started = false;
                try
                {
                    started = RelaunchApp(appReadyName);
                }
                catch (Exception ex)
                {
                    UpdaterLog.Error($"앱 재실행 예외 — {ex.GetType().Name}: {ex.Message}");
                }

                if (started)
                {
                    try { WaitForAppReady(appReady); }
                    catch (Exception ex) { UpdaterLog.Warn($"새 앱 준비됨 확인 예외 — {ex.GetType().Name}: {ex.Message}"); }
                }
            }
            finally
            {
                appReady?.Dispose();
            }
        }
    }

    /// <summary>
    /// 새 앱 준비됨 이벤트 <c>Local\KFTCTaxCAP_AppReady_&lt;이 exe PID&gt;</c>(수동 재설정, 처음 꺼짐)를 앱 실행 <b>전에</b> 만든다(계약 C13 — 새 앱이 열 때 이미 있어야 함).
    /// 이름은 이 exe가 자기 PID로 정한다(인자로 받지 않음 — 계약 C13의 값 형식 그대로이고, 동시에 뜬 로딩창 exe끼리도 겹치지 않는다).
    /// 만들지 못하면 null — 환경 변수를 넘기지 않고 Mutex 대체 방식으로 닫힌다.
    /// </summary>
    private static EventWaitHandle? CreateAppReadyEvent(out string? name)
    {
        string candidate = AppReadyEventPrefix + CurrentProcessId().ToString(CultureInfo.InvariantCulture);
        try
        {
            var handle = new EventWaitHandle(false, EventResetMode.ManualReset, candidate, out bool createdNew);
            if (!createdNew)
                handle.Reset();
            name = candidate;
            UpdaterLog.Info($"새 앱 준비됨 이벤트 만듦 — {candidate}{(createdNew ? "" : "(이미 있어 꺼 둠)")}");
            return handle;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is WaitHandleCannotBeOpenedException || ex is ArgumentException)
        {
            UpdaterLog.Warn($"새 앱 준비됨 이벤트를 만들지 못했습니다({candidate}) — {ex.GetType().Name}: {ex.Message}. 새 앱 Mutex 뒤 {Describe(AfterMutexGrace)}에 닫습니다");
            name = null;
            return null;
        }
    }

    private static int CurrentProcessId()
    {
        using Process p = Process.GetCurrentProcess();
        return p.Id;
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

        // 계약 C23 — 진행률 기준 = 설치 전 앱 폴더 파일 수(unins???.dat 제외, Assets\Fonts\*.ttf 포함 — 2026-11-18, 0이면 진행률 없이 문구만).
        string appDir = Path.GetDirectoryName(Path.GetFullPath(_args.AppPath)) ?? "";
        int expectedFiles = InstallLogTracker.CountExpectedFiles(appDir);
        UpdaterLog.Info($"설치 진행률 기준 — 앱 폴더 파일 {expectedFiles}개({appDir}, unins*.dat 제외·Assets\\Fonts\\ 글꼴 포함){(expectedFiles == 0 ? " — 진행률 없이 문구만 보입니다" : "")}");

        UpdaterLog.Info($"설치 파일 실행 — \"{_args.SetupPath}\" {arguments}");

        Process? setup;
        var sw = Stopwatch.StartNew();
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
            // 계약 C23 — 기다리는 동안 설치 로그를 읽어 진행을 화면에 알린다. 로그 읽기·화면 알림 실패는 설치를 막지 않는다.
            var tracker = new InstallLogTracker(installLogPath);
            bool exited;
            try
            {
                exited = InstallProgressPump.WaitForExit(setup, sw, SetupTimeout, tracker, expectedFiles, _onInstallProgress);
            }
            catch (Exception ex)
            {
                // 진행 표시 쪽 예외(예상 밖) — 진행 표시 없이 원래처럼 남은 시간만큼 기다린다.
                UpdaterLog.Warn($"설치 진행 표시 예외 — {ex.GetType().Name}: {ex.Message}. 진행 표시 없이 기다립니다");
                int left = (int)Math.Max(0, (SetupTimeout - sw.Elapsed).TotalMilliseconds);
                exited = setup.WaitForExit(left);
            }
            UpdaterLog.Info(tracker.Summarize(expectedFiles, sw.Elapsed));

            if (!exited)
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
    private bool RelaunchApp(string? appReadyName)
    {
        string arguments = _args.TrayMode ? "--tray" : "";
        string workingDir = Path.GetDirectoryName(_args.AppPath) ?? "";
        UpdaterLog.Info($"앱 재실행 — \"{_args.AppPath}\" {(arguments.Length == 0 ? "(인자 없음)" : arguments)}, 작업 폴더 {workingDir}");

        var psi = new ProcessStartInfo(_args.AppPath, arguments)
        {
            UseShellExecute = false,
            WorkingDirectory = workingDir,
        };
        // 계약 C13 — 준비됨 이벤트 이름을 환경 변수로 넘긴다(UseShellExecute=false 경로만 가능).
        if (appReadyName != null)
        {
            psi.EnvironmentVariables[AppReadyEnvironmentVariable] = appReadyName;
            UpdaterLog.Info($"새 앱에 준비됨 이벤트 이름 전달 — 환경 변수 {AppReadyEnvironmentVariable}={appReadyName}");
        }

        try
        {
            using Process? p = Process.Start(psi);
            UpdaterLog.Info($"앱 재실행됨 — PID {p?.Id.ToString(CultureInfo.InvariantCulture) ?? "?"}");
            GrantForeground(p);
            return p != null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorElevationRequired)
        {
            // 이 exe가 관리자 권한 없이 떴는데(정상 경로에서는 앱에게서 이어받음) 앱이 requireAdministrator인 경우.
            // ShellExecute로 다시 시도한다 — UAC 창이 뜰 수 있지만 앱이 아예 안 뜨는 것보다 낫다.
            // ShellExecute는 환경 변수를 따로 줄 수 없다(.NET Framework는 EnvironmentVariables를 건드린 ProcessStartInfo로 ShellExecute하면 예외) —
            // 그래서 새 ProcessStartInfo로 실행하고, 새 앱은 준비됨 이벤트를 모르므로 Mutex 대체 방식으로 닫힌다(계약 C13).
            // 이 exe 자신의 환경에서는 시작할 때 같은 변수를 지워 두어(Program) 옛 이름이 상속되지 않는다.
            UpdaterLog.Warn("앱 재실행에 관리자 권한이 필요합니다 — ShellExecute로 다시 시도합니다(준비됨 이벤트 이름은 넘기지 못함 — Mutex 대체 방식으로 닫힘)");
            var shell = new ProcessStartInfo(_args.AppPath, arguments)
            {
                UseShellExecute = true,
                WorkingDirectory = workingDir,
            };
            using Process? p = Process.Start(shell);
            UpdaterLog.Info($"앱 재실행됨(ShellExecute) — PID {p?.Id.ToString(CultureInfo.InvariantCulture) ?? "?"}");
            GrantForeground(p);
            return true;
        }
        catch (Exception ex)
        {
            UpdaterLog.Error($"앱 재실행 실패 — {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 새 앱에 앞으로 올 권한을 넘긴다(계약 C13·D23 — 새 앱 홈 창을 맨 앞으로). 이 exe의 로딩창이 지금 앞 창이라 넘길 수 있다.
    /// 특정 PID로 실패하면(PID 모름·거부) <c>ASFW_ANY</c>로 한 번 더. 결과만 로그에 남기고 흐름은 막지 않는다.
    /// </summary>
    private static void GrantForeground(Process? process)
    {
        try
        {
            int? pid = null;
            try { pid = process?.Id; }
            catch (InvalidOperationException) { pid = null; }

            if (pid is int id && id > 0)
            {
                if (NativeMethods.AllowSetForegroundWindow((uint)id))
                {
                    UpdaterLog.Info($"AllowSetForegroundWindow(PID {id}) 성공");
                    return;
                }
                UpdaterLog.Warn($"AllowSetForegroundWindow(PID {id}) 실패 — Win32 오류 {Marshal.GetLastWin32Error()}. ASFW_ANY로 다시 시도합니다");
            }
            else
            {
                UpdaterLog.Warn("새 앱 PID를 알 수 없습니다 — AllowSetForegroundWindow(ASFW_ANY)로 시도합니다");
            }

            if (NativeMethods.AllowSetForegroundWindow(AsfwAny))
                UpdaterLog.Info("AllowSetForegroundWindow(ASFW_ANY) 성공");
            else
                UpdaterLog.Warn($"AllowSetForegroundWindow(ASFW_ANY) 실패 — Win32 오류 {Marshal.GetLastWin32Error()}(새 앱 쪽 활성화에 맡깁니다)");
        }
        catch (Exception ex)
        {
            UpdaterLog.Warn($"AllowSetForegroundWindow 예외 — {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// 6단계(계약 C13) — 새 앱이 준비됨 이벤트를 Set할 때까지 최대 60초. 새 앱 Mutex가 보이면 그때부터 최대 10초만 더 기다린다
    /// (이벤트를 모르는 옛 앱으로 하향·ShellExecute 대체 경로·이벤트를 만들지 못한 경우 — 로딩창이 오래 남지 않게).
    /// </summary>
    private static void WaitForAppReady(EventWaitHandle? appReady)
    {
        var sw = Stopwatch.StartNew();
        TimeSpan? mutexSeenAt = null;
        while (sw.Elapsed < AppReadyTimeout)
        {
            if (appReady != null)
            {
                if (appReady.WaitOne(MutexPollInterval))
                {
                    UpdaterLog.Info($"새 앱 준비됨 수신 — {sw.ElapsedMilliseconds}ms" +
                                    (mutexSeenAt is TimeSpan m ? $"(Mutex 뒤 {(sw.Elapsed - m).TotalMilliseconds:0}ms)" : "") + ". 로딩창을 닫습니다");
                    return;
                }
            }
            else
            {
                Thread.Sleep(MutexPollInterval);
            }

            if (mutexSeenAt == null)
            {
                string? found = FindAppMutex();
                if (found != null)
                {
                    mutexSeenAt = sw.Elapsed;
                    UpdaterLog.Info($"새 앱 기동 확인({found}) — {sw.ElapsedMilliseconds}ms. 준비됨을 최대 {Describe(AfterMutexGrace)} 더 기다립니다");
                }
            }
            else if (sw.Elapsed - mutexSeenAt.Value >= AfterMutexGrace)
            {
                UpdaterLog.Info($"새 앱 Mutex 뒤 {Describe(AfterMutexGrace)} 동안 준비됨 신호가 없습니다(신호를 모르는 앱 — 하향·대체 경로) — {sw.ElapsedMilliseconds}ms. 로딩창을 닫습니다");
                return;
            }
        }

        UpdaterLog.Warn(mutexSeenAt == null
            ? $"새 앱의 단일 인스턴스 Mutex도 준비됨 신호도 {Describe(AppReadyTimeout)} 안에 오지 않았습니다 — 로딩창을 닫고 종료합니다"
            : $"새 앱 준비됨 신호가 {Describe(AppReadyTimeout)} 안에 오지 않았습니다 — 로딩창을 닫고 종료합니다");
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

internal static class NativeMethods
{
    /// <summary>user32 <c>AllowSetForegroundWindow</c> — 지정 프로세스(또는 <c>ASFW_ANY</c>)가 앞 창을 정할 수 있게 허용한다(Win7 포함 지원).</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AllowSetForegroundWindow(uint dwProcessId);
}
