using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 60 P60-3 E2E 하네스(<c>--watchdog-test e2e</c>, docs/operations/development_plan.md) — <b>실제 자식 프로세스</b>와 <b>실제</b>
/// <see cref="WatchdogRunner.Execute"/>로 감시의 열기·기동 시각 대조·대기·종료 코드 읽기·판정·3초 뒤 재확인 경로를 돌린다.
/// 바꿔 끼우는 것은 <see cref="WatchdogRunOptions"/>의 세 자리뿐이다 — 켜기(가짜 실행기: 호출 횟수·받은 이력 값만 기록, 실제 앱을 띄우지 않음),
/// 표시 파일 경로(임시 폴더), 받은 이력 값(시나리오별). 판정 규칙은 이 하네스에 복제하지 않는다 — 기대값은 PRD §8.1 결과(켬/안 켬/중단)만 적는다.
///
/// 자식: <c>cmd /c ping -n 2 127.0.0.1 &gt;nul &amp; exit /b &lt;부호 있는 10진 코드&gt;</c>(약 1초 살아 있다가 지정 종료 코드로 끝남 — 감시가 열기 전에 끝나지 않게).
/// <see cref="WatchdogLauncher.TryCreateProcess"/>(핸들 상속 없음)로 띄우고, 하네스가 자식 핸들을 따로 열어 두어 시험 동안 pid가 재사용되지 않게 한다.
/// 기동 시각은 그 핸들의 <c>GetProcessTimes</c> 원값(FILETIME UTC) — 감시가 비교하는 값과 같은 출처다.
///
/// 감시가 쓰는 줄(<c>S14</c> 판정·<c>ALERT</c>, <c>ERROR</c>)은 <b>캡처 싱크</b>로 받는다 — <see cref="WatchdogRunOptions.UseCurrentSinks"/>를 켜고
/// 감시 실행 동안만 <see cref="FileLogger"/>를 메모리 싱크로 바꿨다가 끝나면 <c>new FileLogSink()</c>로 되돌린다(CP2 L-1 — 시험 줄이 실제 앱 로그에
/// 남아 실제 장애와 구별되지 않던 문제). 하네스의 PASS/FAIL 줄은 캡처 구간 밖에서 실제 로그에 쓰고, 캡처한 줄은 레벨·코드만 요약한다(코드 슬롯 없이).
/// 창을 띄우지 않는다. Release 빌드 결과만 완료 조건 증적으로 삼는다. 예외를 밖으로 던지지 않는다.
/// </summary>
internal static class AutoRestartE2ETest
{
    private const string Tag = "[watchdog-test e2e]";

    private const uint ExitAccessViolation = 0xC0000005u;
    private const uint ExitClrException = 0xE0434352u;
    private const uint ExitKillAll = 0xFFFFFFFFu;

    /// <summary>3초 대기 실측 허용 범위(자식 종료 시각 → 가짜 실행기 호출).</summary>
    private static readonly TimeSpan DelayMin = TimeSpan.FromSeconds(2.95);
    private static readonly TimeSpan DelayMax = TimeSpan.FromSeconds(4.0);

    /// <summary>모두 통과하면 <see langword="true"/>. 예외를 던지지 않는다.</summary>
    public static bool RunAll()
    {
        string? tempDir = null;
        var c = new Counter();
        try
        {
            FileLogger.Info(LogCategory.App, $"{Tag} 시작");
            tempDir = Path.Combine(Path.GetTempPath(), "KFTCTaxCAP_watchdog_e2e_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string markerPath = Path.Combine(tempDir, AbnormalExitMarkerFile.FileName);
            FileLogger.Info(LogCategory.App, $"{Tag} 임시 표시 파일 {markerPath}");

            ScenarioRestart(c, "1 종료 코드 0xC0000005 → 켬", ExitAccessViolation, markerPath);
            ScenarioRestart(c, "2 종료 코드 0xE0434352 → 켬", ExitClrException, markerPath);
            ScenarioRestart(c, "3 종료 코드 0x00000003(DLL exit(3)) → 켬", 3u, markerPath);
            ScenarioNoRestart(c, "4 종료 코드 0x00000000 → 안 켬", 0u, markerPath);
            ScenarioNoRestart(c, "5 종료 코드 0x00000001(taskkill /f) → 안 켬", 1u, markerPath);
            ScenarioNoRestart(c, "6 종료 코드 0xFFFFFFFF(Process.Kill) → 안 켬", ExitKillAll, markerPath);
            ScenarioMarkerDeletedDuringWait(c, "7 대기 중 표시 파일 삭제 → 안 켬", markerPath);
            ScenarioStartTimeMismatch(c, "8 틀린 기동 시각 → StartTimeMismatch", markerPath);
            ScenarioLimitReached(c, "9 이력 3개(10분 안) + 0xC0000005 → LimitReached", markerPath);
            ScenarioAlreadyExited(c, "10 이미 끝난 pid → OpenFailed(위험 #5)", markerPath);

            bool ok = c.Failed == 0 && c.Passed > 0;
            FileLogger.Info(LogCategory.App,
                $"{Tag} 완료 — 확인 {N(c.Passed)}/{N(c.Passed + c.Failed)}, 시나리오 {N(c.ScenariosPassed)}/{N(c.Scenarios)}, 종합={(ok ? "통과" : "실패")}");
            return ok;
        }
        catch (Exception ex)
        {
            FileLogger.Error(LogCategory.App, $"{Tag} 예외로 중단 — {ex.GetType().Name}: {ex.Message}");
            return false;
        }
        finally
        {
            if (tempDir is not null)
            {
                try
                {
                    Directory.Delete(tempDir, recursive: true);
                }
                catch (Exception)
                {
                    // 임시 폴더 정리 실패는 결과와 무관.
                }
            }
        }
    }

    // ================================================================ 시나리오

    /// <summary>켜야 하는 종료 코드 — Restarted, 가짜 실행기 1회, 받은 이력 exit=코드·at 1개, 3초 대기 실측.</summary>
    private static void ScenarioRestart(Counter c, string name, uint exitCode, string markerPath)
    {
        using var s = new Scenario(c, name);
        var fake = new FakeStarter();
        using ChildProcess? child = SpawnAndMark(s, exitCode, markerPath);
        if (child is null)
            return;

        WatchdogRunResult r = RunCaptured(child.Pid, child.StartFileTimeUtc, Options(markerPath, string.Empty, fake), out List<LogRecord> captured);
        LogResult(r, fake, captured);

        s.Check("결과 Restarted", r.Outcome == WatchdogOutcome.Restarted, $"Outcome={r.Outcome}, {r.Detail}");
        s.Check("종료 코드", r.ExitCode == exitCode, $"기대 {Hex(exitCode)}, 실제 {Hex(r.ExitCode)}");
        s.Check("1차·2차 판정 모두 Restart", r.FirstDecision?.IsRestart == true && r.SecondDecision?.IsRestart == true,
            $"1차={r.FirstDecision?.Kind}, 2차={r.SecondDecision?.Kind}");
        s.Check("가짜 실행기 1회", fake.Calls == 1, $"호출 {N(fake.Calls)}회");
        if (fake.Calls >= 1)
        {
            RestartHistory h = RestartHistory.Parse(fake.LastEnv);
            s.Check("받은 이력 exit·at 1개", h.IsValid && h.LastExitCode == exitCode && h.TimesUtc.Count == 1,
                $"받은 값 \"{fake.LastEnv}\" → exit={Hex(h.LastExitCode)}, at {N(h.TimesUtc.Count)}개");
            CheckDelay(s, child, fake.FirstCallUtc);
        }
        s.Check("감시 로그 0줄", captured.Count == 0, $"캡처 {N(captured.Count)}줄 {Summarize(captured)}");
    }

    /// <summary>일부러 끈 종료 코드 — NotRestarted, 2차 판정 없음, 가짜 실행기 0회, 감시 로그 없음.</summary>
    private static void ScenarioNoRestart(Counter c, string name, uint exitCode, string markerPath)
    {
        using var s = new Scenario(c, name);
        var fake = new FakeStarter();
        using ChildProcess? child = SpawnAndMark(s, exitCode, markerPath);
        if (child is null)
            return;

        DateTime begin = DateTime.UtcNow;
        WatchdogRunResult r = RunCaptured(child.Pid, child.StartFileTimeUtc, Options(markerPath, string.Empty, fake), out List<LogRecord> captured);
        TimeSpan took = DateTime.UtcNow - begin;
        LogResult(r, fake, captured);

        s.Check("결과 NotRestarted", r.Outcome == WatchdogOutcome.NotRestarted, $"Outcome={r.Outcome}, {r.Detail}");
        s.Check("종료 코드", r.ExitCode == exitCode, $"기대 {Hex(exitCode)}, 실제 {Hex(r.ExitCode)}");
        s.Check("1차에서 끝남(대기·2차 없음)", r.FirstDecision is not null && !r.FirstDecision.IsRestart && r.SecondDecision is null,
            $"1차={r.FirstDecision?.Kind}, 2차={(r.SecondDecision is null ? "없음" : r.SecondDecision.Kind.ToString())}");
        s.Check("가짜 실행기 0회", fake.Calls == 0, $"호출 {N(fake.Calls)}회");
        s.Check("감시 로그 0줄", captured.Count == 0, $"캡처 {N(captured.Count)}줄 {Summarize(captured)}");
        FileLogger.Info(LogCategory.App, $"{Tag}   (감시 소요 {Sec(took)} — 자식 대기 포함)");
    }

    /// <summary>실수 ⑧: 1차는 켬인데 3초 대기 중 표시 파일이 지워짐 → 2차에서 안 켬.</summary>
    private static void ScenarioMarkerDeletedDuringWait(Counter c, string name, string markerPath)
    {
        using var s = new Scenario(c, name);
        var fake = new FakeStarter();
        using ChildProcess? child = SpawnAndMark(s, ExitAccessViolation, markerPath);
        if (child is null)
            return;

        DateTime? deletedUtc = null;
        TimeSpan? deletedAfterExit = null;
        var deleter = new Thread(() =>
        {
            // 자식이 끝나기를 하네스 핸들로 기다렸다가 1초 뒤 지운다(감시의 3초 대기 한가운데).
            WatchdogLauncher.Native.WaitForSingleObject(child.Handle, 10000);
            Thread.Sleep(1000);
            try
            {
                File.Delete(markerPath);
                deletedUtc = DateTime.UtcNow;
                if (child.TryGetExitTimeUtc(out DateTime exitUtc))
                    deletedAfterExit = deletedUtc.Value - exitUtc;
            }
            catch (Exception)
            {
                // 아래 확인에서 드러난다.
            }
        }) { IsBackground = true, Name = "watchdog-e2e marker deleter" };
        deleter.Start();

        WatchdogRunResult r = RunCaptured(child.Pid, child.StartFileTimeUtc, Options(markerPath, string.Empty, fake), out List<LogRecord> captured);
        deleter.Join(15000);
        LogResult(r, fake, captured);

        s.Check("표시 파일을 대기 중에 지움", deletedUtc is not null && deletedAfterExit is not null && deletedAfterExit.Value < TimeSpan.FromSeconds(3),
            $"자식 종료 뒤 {(deletedAfterExit is null ? "(못 지움)" : Sec(deletedAfterExit.Value))}에 삭제");
        s.Check("결과 NotRestarted", r.Outcome == WatchdogOutcome.NotRestarted, $"Outcome={r.Outcome}, {r.Detail}");
        s.Check("1차 Restart → 2차 안 켬(표시 파일 없음)",
            r.FirstDecision?.IsRestart == true && r.SecondDecision is not null && r.SecondDecision.Kind == AutoRestartDecisionKind.SkipNoMarker,
            $"1차={r.FirstDecision?.Kind}, 2차={r.SecondDecision?.Kind}");
        s.Check("가짜 실행기 0회", fake.Calls == 0, $"호출 {N(fake.Calls)}회");
        s.Check("감시 로그 0줄", captured.Count == 0, $"캡처 {N(captured.Count)}줄 {Summarize(captured)}");
    }

    /// <summary>pid 재사용 방어: 기동 시각이 1틱이라도 다르면 감시하지 않는다(종료를 기다리지 않고 바로 돌아옴).</summary>
    private static void ScenarioStartTimeMismatch(Counter c, string name, string markerPath)
    {
        using var s = new Scenario(c, name);
        var fake = new FakeStarter();
        using ChildProcess? child = SpawnAndMark(s, ExitAccessViolation, markerPath);
        if (child is null)
            return;

        DateTime begin = DateTime.UtcNow;
        WatchdogRunResult r = RunCaptured(child.Pid, child.StartFileTimeUtc + 1, Options(markerPath, string.Empty, fake), out List<LogRecord> captured);
        TimeSpan took = DateTime.UtcNow - begin;
        bool childAliveAtReturn = WatchdogLauncher.Native.WaitForSingleObject(child.Handle, 0) != WatchdogLauncher.Native.WAIT_OBJECT_0;
        LogResult(r, fake, captured);

        s.Check("결과 StartTimeMismatch", r.Outcome == WatchdogOutcome.StartTimeMismatch, $"Outcome={r.Outcome}, {r.Detail}");
        s.Check("기다리지 않고 바로 돌아옴(자식 살아 있음)", childAliveAtReturn, $"소요 {Sec(took)}, 반환 시 자식 {(childAliveAtReturn ? "살아 있음" : "이미 끝남")}");
        s.Check("판정·종료 코드 없음", r.FirstDecision is null && r.ExitCode is null, $"1차={r.FirstDecision?.Kind.ToString() ?? "없음"}, 종료 코드={Hex(r.ExitCode)}");
        s.Check("가짜 실행기 0회", fake.Calls == 0, $"호출 {N(fake.Calls)}회");
        s.Check("감시 로그 0줄", captured.Count == 0, $"캡처 {N(captured.Count)}줄 {Summarize(captured)}");
        WatchdogLauncher.Native.WaitForSingleObject(child.Handle, 10000);
    }

    /// <summary>반복 제한: 10분 안 이력 3개 + 0xC0000005 → LimitReached, 앱 로그에 S14 ERROR + ALERT.</summary>
    private static void ScenarioLimitReached(Counter c, string name, string markerPath)
    {
        using var s = new Scenario(c, name);
        var fake = new FakeStarter();
        DateTime now = DateTime.UtcNow;
        string history = RestartHistory.Format(ExitAccessViolation, new[] { now.AddMinutes(-7), now.AddMinutes(-4), now.AddMinutes(-1) });
        FileLogger.Info(LogCategory.App, $"{Tag}   받은 이력(가정) {history}");
        using ChildProcess? child = SpawnAndMark(s, ExitAccessViolation, markerPath);
        if (child is null)
            return;

        WatchdogRunResult r = RunCaptured(child.Pid, child.StartFileTimeUtc, Options(markerPath, history, fake), out List<LogRecord> captured);
        LogResult(r, fake, captured);

        s.Check("결과 LimitReached", r.Outcome == WatchdogOutcome.LimitReached, $"Outcome={r.Outcome}, {r.Detail}");
        s.Check("판정 StopLimitReached·2차 없음", r.FirstDecision?.Kind == AutoRestartDecisionKind.StopLimitReached && r.SecondDecision is null,
            $"1차={r.FirstDecision?.Kind}, 2차={(r.SecondDecision is null ? "없음" : r.SecondDecision.Kind.ToString())}");
        s.Check("가짜 실행기 0회", fake.Calls == 0, $"호출 {N(fake.Calls)}회");
        int errS14 = Count(captured, LogLevel.Error, InternalFaultCodes.AutoRestartLimit);
        int alertS14 = Count(captured, LogLevel.Alert, InternalFaultCodes.AutoRestartLimit);
        s.Check("캡처 싱크에 S14 ERROR 판정 줄 1개", errS14 == 1, $"{N(errS14)}개 {Summarize(captured)}");
        s.Check("캡처 싱크에 S14 ALERT 줄 1개(FaultAlertJudge)", alertS14 == 1, $"{N(alertS14)}개");
        s.Check("캡처 줄은 이 둘뿐", captured.Count == 2, $"캡처 {N(captured.Count)}줄");
    }

    /// <summary>위험 #5: 감시가 열기 전에 대상이 이미 끝남(표시 파일은 그 pid·run) → OpenFailed, ERROR "감시 시작 전 종료", 안 켬.</summary>
    private static void ScenarioAlreadyExited(Counter c, string name, string markerPath)
    {
        using var s = new Scenario(c, name);
        var fake = new FakeStarter();
        ChildProcess? child = SpawnAndMark(s, ExitAccessViolation, markerPath);
        if (child is null)
            return;

        int pid = child.Pid;
        long start = child.StartFileTimeUtc;
        WatchdogLauncher.Native.WaitForSingleObject(child.Handle, 10000);
        child.Dispose(); // 하네스 핸들을 닫아 프로세스 개체가 사라지게 한다.

        // 다른 곳(콘솔 호스트 등)이 핸들을 잠깐 쥐고 있을 수 있어 열리지 않을 때까지 최대 3초 기다린다.
        bool gone = false;
        for (int i = 0; i < 30 && !gone; i++)
        {
            IntPtr h = WatchdogLauncher.Native.OpenProcess(WatchdogLauncher.Native.SYNCHRONIZE, false, pid);
            if (h == IntPtr.Zero)
                gone = true;
            else
            {
                WatchdogLauncher.Native.CloseHandle(h);
                Thread.Sleep(100);
            }
        }
        s.Check("대상 pid가 더는 열리지 않음", gone, $"pid {N(pid)}");

        WatchdogRunResult r = RunCaptured(pid, start, Options(markerPath, string.Empty, fake), out List<LogRecord> captured);
        LogResult(r, fake, captured);

        s.Check("결과 OpenFailed", r.Outcome == WatchdogOutcome.OpenFailed, $"Outcome={r.Outcome}, {r.Detail}");
        s.Check("판정 SkipExitCodeUnknown", r.FirstDecision?.Kind == AutoRestartDecisionKind.SkipExitCodeUnknown, $"1차={r.FirstDecision?.Kind}");
        s.Check("가짜 실행기 0회", fake.Calls == 0, $"호출 {N(fake.Calls)}회");
        // 감시 문구("감시 시작 전 종료")를 실제 로그에 옮겨 적지 않는다 — 판정만 기록한다.
        bool hasOpenFailedError = captured.Exists(x => x.Level == LogLevel.Error && x.Code is null && x.Message.Contains("감시 시작 전"));
        s.Check("캡처 싱크에 위험 #5 ERROR 줄", hasOpenFailedError && captured.Count == 1, $"캡처 {N(captured.Count)}줄 {Summarize(captured)}");
    }

    // ================================================================ 도구

    private static WatchdogRunOptions Options(string markerPath, string historyEnv, FakeStarter fake) => new()
    {
        MarkerPath = markerPath,
        HistoryEnvOverride = historyEnv,
        StartApp = fake.Start,
        UseCurrentSinks = true,
    };

    /// <summary>감시 한 번을 캡처 싱크 아래에서 돌린다 — 끝나면(예외여도) 실제 싱크(<c>new FileLogSink()</c>, 앱 기동 때와 같은 구성)로 되돌린다.</summary>
    private static WatchdogRunResult RunCaptured(int pid, long startFileTimeUtc, WatchdogRunOptions options, out List<LogRecord> captured)
    {
        var sink = new CapturingSink();
        FileLogger.ConfigureSinks(sink);
        try
        {
            return WatchdogRunner.Execute(pid, startFileTimeUtc, options);
        }
        finally
        {
            FileLogger.ConfigureSinks(new FileLogSink());
            captured = sink.Snapshot();
        }
    }

    private static int Count(List<LogRecord> records, LogLevel level, string code) =>
        records.FindAll(x => x.Level == level && string.Equals(x.Code, code, StringComparison.Ordinal)).Count;

    /// <summary>캡처한 줄 요약 — 레벨·코드만(문구·코드 슬롯은 실제 로그에 옮기지 않는다).</summary>
    private static string Summarize(List<LogRecord> records)
    {
        if (records.Count == 0)
            return "(없음)";
        var parts = new List<string>();
        foreach (LogRecord x in records)
            parts.Add($"{x.Level.ToString().ToUpperInvariant()}/{x.Code ?? "코드없음"}");
        return "(" + string.Join(", ", parts) + ")";
    }

    /// <summary>자식을 띄우고 그 pid·기동 시각으로 임시 표시 파일(<c>state=run</c>)을 쓴다. 실패하면 FAIL 기록 후 null.</summary>
    private static ChildProcess? SpawnAndMark(Scenario s, uint exitCode, string markerPath)
    {
        ChildProcess? child = ChildProcess.Start(exitCode, out string error);
        if (child is null)
        {
            s.Check("자식 프로세스 시작", false, error);
            return null;
        }

        try
        {
            DateTime startLocal = DateTime.FromFileTimeUtc(child.StartFileTimeUtc).ToLocalTime();
            string line = AbnormalExitMarker.Format(child.Pid, startLocal, AppVersionInfo.InformationalVersion, AbnormalExitMarkerState.Run);
            File.WriteAllText(markerPath, line, new UTF8Encoding(false));
            FileLogger.Info(LogCategory.App,
                $"{Tag}   자식 pid {N(child.Pid)}(종료 코드 {Hex(exitCode)} 예정), 기동 FILETIME {child.StartFileTimeUtc.ToString(CultureInfo.InvariantCulture)}, 표시 파일 \"{line}\"");
            return child;
        }
        catch (Exception ex)
        {
            s.Check("임시 표시 파일 쓰기", false, $"{ex.GetType().Name}: {ex.Message}");
            child.Dispose();
            return null;
        }
    }

    private static void CheckDelay(Scenario s, ChildProcess child, DateTime? callUtc)
    {
        if (callUtc is null || !child.TryGetExitTimeUtc(out DateTime exitUtc))
        {
            s.Check("3초 대기 실측", false, "자식 종료 시각 또는 실행기 호출 시각을 얻지 못함");
            return;
        }

        TimeSpan delay = callUtc.Value - exitUtc;
        s.Check("3초 대기 실측", delay >= DelayMin && delay <= DelayMax,
            $"자식 종료 {exitUtc.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} → 실행기 호출 " +
            $"{callUtc.Value.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} = {Sec(delay)}(허용 {Sec(DelayMin)}~{Sec(DelayMax)})");
    }

    private static void LogResult(WatchdogRunResult r, FakeStarter fake, List<LogRecord> captured)
    {
        if (fake.Calls > 0)
            FileLogger.Info(LogCategory.App,
                $"{Tag}   가짜 실행기 호출 {N(fake.Calls)}회 — 받은 이력 \"{fake.LastEnv}\"(실제로 띄우지 않음)");
        FileLogger.Info(LogCategory.App,
            $"{Tag}   감시 결과 Outcome={r.Outcome}, 종료 코드={Hex(r.ExitCode)}, 1차={r.FirstDecision?.Kind.ToString() ?? "없음"}, " +
            $"2차={r.SecondDecision?.Kind.ToString() ?? "없음"} — {r.Detail} | 감시 로그(캡처) {N(captured.Count)}줄 {Summarize(captured)}");
    }

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static string Hex(uint? v) => v is uint x ? "0x" + x.ToString("X8", CultureInfo.InvariantCulture) : "(모름)";

    private static string Sec(TimeSpan t) => t.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + "초";

    private sealed class Counter
    {
        public int Passed;
        public int Failed;
        public int Scenarios;
        public int ScenariosPassed;
    }

    /// <summary>시나리오 하나 — 확인 결과를 실제 로그에 PASS/FAIL로 남긴다(캡처 구간 밖에서만 부른다).</summary>
    private sealed class Scenario : IDisposable
    {
        private readonly Counter _counter;
        private readonly string _name;
        private int _failed;

        public Scenario(Counter counter, string name)
        {
            _counter = counter;
            _name = name;
            _counter.Scenarios++;
            FileLogger.Info(LogCategory.App, $"{Tag} ── {name}");
        }

        public void Check(string label, bool ok, string detail)
        {
            if (ok)
            {
                _counter.Passed++;
                FileLogger.Info(LogCategory.App, $"{Tag} {_name} / {label} PASS — {detail}");
            }
            else
            {
                _counter.Failed++;
                _failed++;
                FileLogger.Error(LogCategory.App, $"{Tag} {_name} / {label} FAIL — {detail}");
            }
        }

        public void Dispose()
        {
            if (_failed == 0)
                _counter.ScenariosPassed++;
            FileLogger.Info(LogCategory.App, $"{Tag} ── {_name} → {(_failed == 0 ? "PASS" : "FAIL")}");
        }
    }

    /// <summary>캡처 싱크 — 받은 기록을 메모리에만 모은다(파일·화면에 쓰지 않음).</summary>
    private sealed class CapturingSink : ILogSink
    {
        private readonly object _gate = new();
        private readonly List<LogRecord> _records = new();

        public void Write(LogRecord record)
        {
            lock (_gate)
                _records.Add(record);
        }

        public void WriteThenBoundary(LogRecord record, string boundaryLabel) => Write(record);

        public void WriteBoundaryThenWrite(LogRecord record, string boundaryLabel) => Write(record);

        public void WriteStartupBanner()
        {
        }

        public List<LogRecord> Snapshot()
        {
            lock (_gate)
                return new List<LogRecord>(_records);
        }
    }

    /// <summary>가짜 실행기 — 호출 횟수·받은 이력 값·첫 호출 시각만 기록하고 실제로는 아무것도 띄우지 않는다.</summary>
    private sealed class FakeStarter
    {
        public int Calls;
        public string? LastEnv;
        public DateTime? FirstCallUtc;

        public bool Start(string historyEnv, out int appPid, out string error)
        {
            DateTime now = DateTime.UtcNow;
            Calls++;
            FirstCallUtc ??= now;
            LastEnv = historyEnv;
            appPid = 99999;
            error = string.Empty;
            // 여기서는 로그를 쓰지 않는다(캡처 구간 안) — 호출 결과는 감시가 끝난 뒤 LogResult가 남긴다.
            return true;
        }
    }

    /// <summary>시험용 자식 프로세스 — 하네스가 핸들(SYNCHRONIZE·조회)을 쥐고 있어 pid가 재사용되지 않는다.</summary>
    private sealed class ChildProcess : IDisposable
    {
        private ChildProcess(int pid, IntPtr handle, long startFileTimeUtc)
        {
            Pid = pid;
            Handle = handle;
            StartFileTimeUtc = startFileTimeUtc;
        }

        public int Pid { get; }

        public IntPtr Handle { get; private set; }

        public long StartFileTimeUtc { get; }

        public static ChildProcess? Start(uint exitCode, out string error)
        {
            string cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            string code = unchecked((int)exitCode).ToString(CultureInfo.InvariantCulture); // cmd exit /b는 부호 있는 32비트 10진
            string arguments = "/c ping -n 2 127.0.0.1 >nul & exit /b " + code;
            if (!WatchdogLauncher.TryCreateProcess(cmd, arguments, null, WatchdogLauncher.Native.CREATE_NO_WINDOW, out int pid, out error))
                return null;

            IntPtr h = WatchdogLauncher.Native.OpenProcess(
                WatchdogLauncher.Native.SYNCHRONIZE | WatchdogLauncher.Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero)
            {
                error = $"자식 pid {pid.ToString(CultureInfo.InvariantCulture)}를 열지 못함(Win32 오류 {System.Runtime.InteropServices.Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture)})";
                return null;
            }

            if (!WatchdogLauncher.Native.GetProcessTimes(h, out long creation, out _, out _, out _) || creation <= 0)
            {
                WatchdogLauncher.Native.CloseHandle(h);
                error = "자식 기동 시각(GetProcessTimes)을 읽지 못함";
                return null;
            }

            error = string.Empty;
            return new ChildProcess(pid, h, creation);
        }

        /// <summary>끝난 자식의 종료 시각(커널 기록, UTC).</summary>
        public bool TryGetExitTimeUtc(out DateTime exitUtc)
        {
            exitUtc = default;
            if (Handle == IntPtr.Zero || !WatchdogLauncher.Native.GetProcessTimes(Handle, out _, out long exit, out _, out _) || exit <= 0)
                return false;
            exitUtc = DateTime.FromFileTimeUtc(exit);
            return true;
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                WatchdogLauncher.Native.CloseHandle(Handle);
                Handle = IntPtr.Zero;
            }
        }
    }
}
