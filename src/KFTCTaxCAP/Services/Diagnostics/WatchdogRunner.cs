using System;
using System.Globalization;
using System.Threading;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>감시 프로세스 한 번의 결말(로그·E2E 하네스용).</summary>
internal enum WatchdogOutcome
{
    /// <summary>인자 형식 오류 — 아무것도 안 함(로그 없음, 남이 실행한 경우).</summary>
    InvalidArguments,

    /// <summary>대상 프로세스를 열지 못함(이미 없음·권한) — 표시 파일이 그 pid·<c>run</c>이고 프로세스가 없을 때만 <c>ERROR</c>(위험 #5).</summary>
    OpenFailed,

    /// <summary>기동 시각 불일치(pid 재사용) — 아무것도 안 함.</summary>
    StartTimeMismatch,

    /// <summary>판정 결과 다시 켜지 않음(1차 또는 3초 뒤 2차). <see cref="WatchdogRunResult.FinalDecision"/> 참고.</summary>
    NotRestarted,

    /// <summary>반복 제한 — <c>S14</c> <c>ALERT</c>.</summary>
    LimitReached,

    /// <summary>다시 켰음.</summary>
    Restarted,

    /// <summary>다시 켜기 실패 — <c>ERROR</c>.</summary>
    RestartFailed,

    /// <summary>감시 중 예외(실제로는 나지 않아야 함) — <c>ERROR</c>.</summary>
    Error,
}

/// <summary>감시 프로세스 한 번의 결과.</summary>
internal sealed class WatchdogRunResult
{
    public WatchdogOutcome Outcome { get; set; }

    /// <summary>앱 종료 코드(알 수 없으면 null).</summary>
    public uint? ExitCode { get; set; }

    /// <summary>1차 판정(앱 종료 직후). 프로세스를 열지 못했으면 종료 코드 모름으로 내린 판정.</summary>
    public AutoRestartDecision? FirstDecision { get; set; }

    /// <summary>2차 판정(3초 뒤 표시 파일을 다시 읽고). 1차가 Restart일 때만.</summary>
    public AutoRestartDecision? SecondDecision { get; set; }

    /// <summary>다시 켠 앱 pid(<see cref="WatchdogOutcome.Restarted"/>일 때).</summary>
    public int RestartedPid { get; set; }

    /// <summary>사람이 읽는 한 줄.</summary>
    public string Detail { get; set; } = string.Empty;

    /// <summary>마지막으로 결정에 쓴 판정.</summary>
    public AutoRestartDecision? FinalDecision => SecondDecision ?? FirstDecision;
}

/// <summary>감시 실행 옵션 — 기본값이 실제 동작이고, E2E 하네스(P60-3)가 표시 파일 경로·대기·켜기를 바꿔 끼운다.</summary>
internal sealed class WatchdogRunOptions
{
    /// <summary>표시 파일 경로(null = 실제 <see cref="AbnormalExitMarkerFile.DefaultPath"/>). 감시는 <b>읽기만</b> 한다.</summary>
    public string? MarkerPath { get; set; }

    /// <summary>앱 종료 뒤 재확인 전 대기(기본 <see cref="AutoRestartPolicy.RecheckDelay"/> 3초).</summary>
    public TimeSpan RecheckDelay { get; set; } = AutoRestartPolicy.RecheckDelay;

    /// <summary>받은 이력 환경 변수 값(null = 이 프로세스의 <see cref="RestartHistory.EnvironmentVariableName"/>).</summary>
    public string? HistoryEnvOverride { get; set; }

    /// <summary>앱 켜기(인자: 이력 환경 변수 값 → 성공 여부, pid, 오류). null = <see cref="WatchdogLauncher.TryStartApp"/>.</summary>
    public StartAppDelegate? StartApp { get; set; }

    /// <summary>현재 UTC(null = <see cref="DateTime.UtcNow"/>).</summary>
    public Func<DateTime>? UtcNow { get; set; }

    /// <summary>
    /// true면 로그를 쓸 때 싱크를 구성하지 않고 지금 <see cref="FileLogger"/>에 걸린 싱크를 그대로 쓴다(E2E 하네스가 캡처 싱크를 걸어 둔다 —
    /// 시험 줄이 실제 앱 로그에 남아 실제 장애와 섞이지 않게, CP2 L-1). 기본 false = 실제 감시 프로세스 동작(<c>new FileLogSink()</c>로 한 번 구성).
    /// </summary>
    public bool UseCurrentSinks { get; set; }
}

internal delegate bool StartAppDelegate(string historyEnv, out int appPid, out string error);

/// <summary>
/// Phase 60 P60-2(docs/operations/development_plan.md, PRD §8.2·§8.4) — 감시 모드(<c>--watchdog &lt;pid&gt; &lt;기동 시각&gt;</c>) 본체.
/// <c>App.OnStartup</c> 맨 앞(배포본 인자 버리기·<c>--tray</c> 처리·뮤텍스보다 먼저, 착수 전 확정 #5)에서 갈라져 이것만 돌고 끝난다.
///
/// 흐름: 인자 검사 → <c>OpenProcess(SYNCHRONIZE|PROCESS_QUERY_LIMITED_INFORMATION)</c> → <c>GetProcessTimes</c> 기동 시각 <b>정확히</b> 대조(pid 재사용 방지)
/// → <b>백그라운드 스레드</b>에서 무한 대기(UI 스레드는 디스패처를 돌려 로그오프를 막지 않는다) → <c>GetExitCodeProcess</c> → 표시 파일 읽기 →
/// <see cref="AutoRestartPolicy.Decide(int, uint?, AbnormalExitMarker?, RestartHistory?, DateTime)"/> → Restart면 3초 뒤 표시 파일을 <b>다시 읽어</b> 다시 판정 →
/// 둘 다 Restart일 때만 <c>--tray</c>로 켠다.
///
/// <b>앱이 살아 있는 동안 아무것도 쓰지 않는다</b>(뮤텍스·표시 파일·로그·레지스트리). 로그는 앱이 끝난 뒤 기록할 것이 생겼을 때만
/// <c>FileLogger.ConfigureSinks(new FileLogSink())</c> 후 쓴다. 표시 파일은 읽기만 한다. WPF를 참조하지 않는다(종료는 호출부 콜백).
/// </summary>
internal static class WatchdogRunner
{
    private const string Tag = "[자동 재시작]";

    private static int _sinksConfigured;

    /// <summary>첫 인자가 <c>--watchdog</c>인가(대소문자 무시).</summary>
    public static bool IsWatchdogArgs(string[]? args) =>
        args is not null && args.Length > 0 && string.Equals(args[0], WatchdogLauncher.WatchdogArg, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>--watchdog &lt;pid 양의 10진&gt; &lt;FILETIME 양의 10진&gt;</c> 정확히 3개.</summary>
    public static bool TryParseArgs(string[]? args, out int pid, out long startFileTimeUtc)
    {
        pid = 0;
        startFileTimeUtc = 0;
        if (!IsWatchdogArgs(args) || args!.Length != 3)
            return false;
        return int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out pid) && pid > 0
               && long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out startFileTimeUtc) && startFileTimeUtc > 0;
    }

    /// <summary>
    /// 감시를 백그라운드 스레드로 시작하고 곧바로 돌아온다. 끝나면 <paramref name="onFinished"/>(종료 코드 0)를 부른다 — 호출부가 디스패처로 <c>Shutdown</c>.
    /// 인자 오류면 스레드 없이 바로 <paramref name="onFinished"/>.
    /// </summary>
    public static void Start(string[] args, Action<int> onFinished)
    {
        if (!TryParseArgs(args, out int pid, out long startFileTime))
        {
            onFinished(0);
            return;
        }

        var thread = new Thread(() =>
        {
            try
            {
                Execute(pid, startFileTime, null);
            }
            catch (Exception)
            {
                // Execute는 던지지 않는다 — 이중 방어.
            }
            finally
            {
                onFinished(0);
            }
        })
        {
            IsBackground = true,
            Name = "KFTCTaxCAP watchdog",
        };
        thread.Start();
    }

    /// <summary>감시 한 번(블로킹 — 대상이 끝날 때까지 기다린다). 던지지 않는다.</summary>
    public static WatchdogRunResult Execute(int targetPid, long startFileTimeUtc, WatchdogRunOptions? options)
    {
        options ??= new WatchdogRunOptions();
        var result = new WatchdogRunResult();
        IntPtr handle = IntPtr.Zero;
        try
        {
            string pidText = targetPid.ToString(CultureInfo.InvariantCulture);
            RestartHistory history = RestartHistory.Parse(options.HistoryEnvOverride
                                                          ?? SafeGetEnv(RestartHistory.EnvironmentVariableName));

            handle = WatchdogLauncher.Native.OpenProcess(
                WatchdogLauncher.Native.SYNCHRONIZE | WatchdogLauncher.Native.PROCESS_QUERY_LIMITED_INFORMATION, false, targetPid);
            if (handle == IntPtr.Zero)
            {
                int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                result.Outcome = WatchdogOutcome.OpenFailed;
                result.Detail = $"대상 pid {pidText}를 열지 못함(Win32 오류 {err.ToString(CultureInfo.InvariantCulture)})";

                // 위험 #5: 프로세스가 이미 없을 때(ERROR_INVALID_PARAMETER)만 표시 파일을 본다 — 권한 문제 등으로 못 연 경우는 앱이 살아 있을 수 있어
                // 아무것도 읽거나 쓰지 않는다.
                if (err == WatchdogLauncher.Native.ERROR_INVALID_PARAMETER)
                {
                    AbnormalExitMarker? marker = ReadMarker(options);
                    AutoRestartDecision d = AutoRestartPolicy.Decide(targetPid, null, marker, history, Now(options));
                    result.FirstDecision = d;
                    if (IsOwnRunMarker(marker, targetPid))
                        LogError(options, $"{Tag} 자동 재시작 실패 — 감시 시작 전 종료(대상 pid {pidText}, 종료 코드를 알 수 없음)");
                }
                return result;
            }

            if (!WatchdogLauncher.Native.GetProcessTimes(handle, out long creation, out _, out _, out _) || creation != startFileTimeUtc)
            {
                result.Outcome = WatchdogOutcome.StartTimeMismatch;
                result.Detail = $"대상 pid {pidText}의 기동 시각 불일치(받은 값 {startFileTimeUtc.ToString(CultureInfo.InvariantCulture)}, 실제 {creation.ToString(CultureInfo.InvariantCulture)}) — pid 재사용으로 보고 감시하지 않음";
                return result;
            }

            uint wait = WatchdogLauncher.Native.WaitForSingleObject(handle, WatchdogLauncher.Native.INFINITE);

            // 대기가 실패(WAIT_FAILED)했으면 앱이 아직 살아 있을 수 있다 — 표시 파일·로그를 건드리지 않고 끝낸다.
            if (wait != WatchdogLauncher.Native.WAIT_OBJECT_0)
            {
                result.Outcome = WatchdogOutcome.Error;
                result.Detail = $"대상 pid {pidText} 대기 실패(WaitForSingleObject 0x{wait.ToString("X8", CultureInfo.InvariantCulture)})";
                return result;
            }

            // 끝난 뒤 값은 259(STILL_ACTIVE)여도 실제 종료 코드다. 읽지 못하면 종료 코드 모름(규칙 1).
            uint? exitCode = WatchdogLauncher.Native.GetExitCodeProcess(handle, out uint code) ? code : null;
            result.ExitCode = exitCode;
            WatchdogLauncher.Native.CloseHandle(handle);
            handle = IntPtr.Zero;

            // ── 여기부터 앱은 끝났다 — 표시 파일 읽기·로그 쓰기 가능 ──
            AbnormalExitMarker? first = ReadMarker(options);
            AutoRestartDecision firstDecision = AutoRestartPolicy.Decide(targetPid, exitCode, first, history, Now(options));
            result.FirstDecision = firstDecision;

            if (!firstDecision.IsRestart)
                return Finish(result, firstDecision, first, targetPid, options);

            // 실수 ⑧: 3초 대기 뒤 표시 파일을 다시 읽어 다시 판정(그사이 설치 프로그램이 지웠거나 다른 인스턴스가 떴으면 켜지 않는다).
            if (options.RecheckDelay > TimeSpan.Zero)
                Thread.Sleep(options.RecheckDelay);

            AbnormalExitMarker? second = ReadMarker(options);
            AutoRestartDecision secondDecision = AutoRestartPolicy.Decide(targetPid, exitCode, second, history, Now(options));
            result.SecondDecision = secondDecision;

            if (!secondDecision.IsRestart)
                return Finish(result, secondDecision, second, targetPid, options);

            string env = secondDecision.NewHistory!.Format();
            StartAppDelegate start = options.StartApp ?? WatchdogLauncher.TryStartApp;
            if (start(env, out int appPid, out string error))
            {
                result.Outcome = WatchdogOutcome.Restarted;
                result.RestartedPid = appPid;
                result.Detail = $"다시 켬 — 새 앱 pid {appPid.ToString(CultureInfo.InvariantCulture)}, 이력 {env}";
                // 감시 쪽 로그 없음 — 다시 켜진 앱이 "자동 재시작으로 기동" 줄을 쓴다(P60-2).
            }
            else
            {
                result.Outcome = WatchdogOutcome.RestartFailed;
                result.Detail = $"다시 켜기 실패 — {error}";
                LogError(options, $"{Tag} 자동 재시작 실패 — {error} (이전 실행 pid {pidText}, 종료 코드 {AutoRestartPolicy.FormatExitCode(exitCode)})");
            }
            return result;
        }
        catch (Exception ex)
        {
            result.Outcome = WatchdogOutcome.Error;
            result.Detail = $"감시 중 예외 — {ex.GetType().Name}: {ex.Message}";
            // 예외 시점에 앱이 살아 있을 수도 있으므로(대기 전 예외) 로그를 쓰지 않는다 — 결과 객체로만 돌려준다.
            return result;
        }
        finally
        {
            if (handle != IntPtr.Zero)
                WatchdogLauncher.Native.CloseHandle(handle);
        }
    }

    private static WatchdogRunResult Finish(WatchdogRunResult result, AutoRestartDecision decision, AbnormalExitMarker? marker, int targetPid, WatchdogRunOptions options)
    {
        result.Detail = decision.Reason;
        switch (decision.Kind)
        {
            case AutoRestartDecisionKind.StopLimitReached:
                result.Outcome = WatchdogOutcome.LimitReached;
                EnsureSinks(options);
                FileLogger.Error(LogCategory.App, $"{Tag} {decision.Reason}", InternalFaultCodes.AutoRestartLimit, null);
                try
                {
                    FaultAlertJudge.OnCodeObserved(InternalFaultCodes.AutoRestartLimit, LogCategory.App, null);
                }
                catch
                {
                    // OnCodeObserved는 던지지 않는다 — 이중 방어.
                }
                break;

            case AutoRestartDecisionKind.SkipExitCodeUnknown:
                result.Outcome = WatchdogOutcome.NotRestarted;
                // 위험 #5와 같은 처리 — 표시 파일이 그 pid·run일 때만 ERROR.
                if (IsOwnRunMarker(marker, targetPid))
                    LogError(options, $"{Tag} 자동 재시작 실패 — {decision.Reason}");
                break;

            default:
                result.Outcome = WatchdogOutcome.NotRestarted;
                break;
        }
        return result;
    }

    private static bool IsOwnRunMarker(AbnormalExitMarker? marker, int targetPid) =>
        marker is not null && !marker.IsMalformed && marker.ProcessId == targetPid && marker.State == AbnormalExitMarkerState.Run;

    /// <summary>앱이 끝난 뒤에만 부른다. 읽기만 한다(실패하면 WARN 한 줄 후 null — 없음으로 보고 켜지 않는 쪽).</summary>
    private static AbnormalExitMarker? ReadMarker(WatchdogRunOptions options)
    {
        EnsureSinks(options);
        return new AbnormalExitMarkerFile(options.MarkerPath).ReadPrevious();
    }

    private static void LogError(WatchdogRunOptions options, string message)
    {
        EnsureSinks(options);
        FileLogger.Error(LogCategory.App, message);
    }

    /// <summary>앱 기동 때와 같은 싱크 구성(한 번만). 앱이 끝난 뒤에만 불린다. <see cref="WatchdogRunOptions.UseCurrentSinks"/>면 아무것도 안 한다.</summary>
    private static void EnsureSinks(WatchdogRunOptions options)
    {
        if (options.UseCurrentSinks)
            return;
        if (Interlocked.Exchange(ref _sinksConfigured, 1) == 0)
            FileLogger.ConfigureSinks(new FileLogSink());
    }

    private static DateTime Now(WatchdogRunOptions options) => options.UtcNow?.Invoke() ?? DateTime.UtcNow;

    private static string? SafeGetEnv(string name)
    {
        try
        {
            return Environment.GetEnvironmentVariable(name);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
