using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 60 P60-1 자가검사(<c>--watchdog-test self</c>, docs/operations/development_plan.md) — 프로세스·파일·리더기·소켓 불필요.
///
/// A. 판정 기대값 표: <see cref="AutoRestartFixtures.Decisions"/>를 <see cref="AutoRestartPolicy.Decide(int, uint?, string?, RestartHistory?, DateTime)"/>에 넣어
///    기대 종류·새 이력 개수를 대조한다. <b>표는 판정 구현을 보지 않은 다른 에이전트(A')가 만들었다(S2)</b> — 이 클래스는 순회만 한다.
/// B. 이력 기대값 표: <see cref="AutoRestartFixtures.Histories"/>를 <see cref="RestartHistory.Parse"/> → <see cref="RestartHistory.Prune"/>로 대조.
/// C. 보충(표에 없는 것): ⑧ <c>Format → Parse</c> 왕복, 새 이력 내용(정리 이력 + 현재 시각·종료 코드), <c>WithoutExitCode</c>,
///    대기 뒤 재확인(두 번째 호출에서 표시 파일이 사라짐 → 안 켬), 연속 4회 시뮬레이션(3회 켜고 4번째 중단), 표시 파일 객체 오버로드,
///    예외가 새지 않음(극단 입력).
/// 표가 0건이면 실패다(데이터를 아직 채우지 않은 상태가 통과로 보이지 않게). Release 빌드 결과만 완료 조건 증적으로 삼는다.
/// </summary>
internal static class AutoRestartSelfTest
{
    private const string Tag = "[watchdog-test self]";

    /// <summary>모두 통과하면 <see langword="true"/>. 예외를 던지지 않는다.</summary>
    public static bool RunAll()
    {
        try
        {
            FileLogger.Info(LogCategory.App, $"{Tag} 시작");

            var counter = new Counter();
            bool decisionsOk = RunDecisionFixtures(counter, out int dPass, out int dTotal);
            bool historiesOk = RunHistoryFixtures(counter, out int hPass, out int hTotal);
            int suppBefore = counter.Passed + counter.Failed;
            int suppFailBefore = counter.Failed;
            RunSupplements(counter);
            int suppTotal = counter.Passed + counter.Failed - suppBefore;
            int suppFail = counter.Failed - suppFailBefore;
            bool suppOk = suppFail == 0;

            bool all = decisionsOk && historiesOk && suppOk;
            FileLogger.Info(LogCategory.App,
                $"{Tag} 완료 — A.판정 표 {N(dPass)}/{N(dTotal)} {Mark(decisionsOk)}, B.이력 표 {N(hPass)}/{N(hTotal)} {Mark(historiesOk)}, " +
                $"C.보충 {N(suppTotal - suppFail)}/{N(suppTotal)} {Mark(suppOk)}, 전체 {N(counter.Passed)}/{N(counter.Passed + counter.Failed)}, 종합={Mark(all)}");
            return all;
        }
        catch (Exception ex)
        {
            FileLogger.Error(LogCategory.App, $"{Tag} 예외로 중단 — {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private sealed class Counter
    {
        public int Passed;
        public int Failed;
    }

    private static string Mark(bool ok) => ok ? "통과" : "실패";

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static void Check(Counter c, string label, bool ok, string detail)
    {
        if (ok)
        {
            c.Passed++;
            FileLogger.Info(LogCategory.App, $"{Tag} {label} PASS — {detail}");
        }
        else
        {
            c.Failed++;
            FileLogger.Error(LogCategory.App, $"{Tag} {label} FAIL — {detail}");
        }
    }

    // ================================================================ A. 판정 표

    private static bool RunDecisionFixtures(Counter c, out int passed, out int total)
    {
        IReadOnlyList<AutoRestartFixture> fixtures = AutoRestartFixtures.Decisions;
        total = fixtures.Count;
        passed = 0;
        if (total == 0)
        {
            c.Failed++;
            FileLogger.Error(LogCategory.App, $"{Tag} A FAIL — 판정 기대값 0건(AutoRestartFixtures.Decisions가 비어 있음)");
            return false;
        }

        int index = 0;
        foreach (AutoRestartFixture f in fixtures)
        {
            index++;
            string label = $"A {N(index)}/{N(total)} \"{f.Name}\"";
            try
            {
                RestartHistory history = RestartHistory.Parse(f.HistoryEnv);
                AutoRestartDecision d = AutoRestartPolicy.Decide(f.TargetPid, f.ExitCode, f.MarkerText, history, f.NowUtc);

                int? actualCount = d.NewHistory?.TimesUtc.Count;
                bool kindOk = d.Kind == f.Expected;
                bool countOk = f.Expected != AutoRestartDecisionKind.Restart
                    ? d.NewHistory is null
                    : f.ExpectedHistoryCountAfter is null || actualCount == f.ExpectedHistoryCountAfter;

                bool ok = kindOk && countOk;
                if (ok)
                    passed++;
                Check(c, label, ok,
                    $"기대 {f.Expected}{CountText(f.ExpectedHistoryCountAfter)}, 실제 {d.Kind}{CountText(actualCount)} — {d.Reason}");
            }
            catch (Exception ex)
            {
                Check(c, label, false, $"예외 {ex.GetType().Name}: {ex.Message}");
            }
        }
        return passed == total;
    }

    private static string CountText(int? n) => n is int v ? $"(이력 {N(v)})" : string.Empty;

    // ================================================================ B. 이력 표

    private static bool RunHistoryFixtures(Counter c, out int passed, out int total)
    {
        IReadOnlyList<RestartHistoryFixture> fixtures = AutoRestartFixtures.Histories;
        total = fixtures.Count;
        passed = 0;
        if (total == 0)
        {
            c.Failed++;
            FileLogger.Error(LogCategory.App, $"{Tag} B FAIL — 이력 기대값 0건(AutoRestartFixtures.Histories가 비어 있음)");
            return false;
        }

        int index = 0;
        foreach (RestartHistoryFixture f in fixtures)
        {
            index++;
            string label = $"B {N(index)}/{N(total)} \"{f.Name}\"";
            try
            {
                RestartHistory h = RestartHistory.Parse(f.Env).Prune(f.NowUtc);
                bool ok = h.LastExitCode == f.ExpectedExitCode && h.TimesUtc.Count == f.ExpectedTimesAfterPrune;
                if (ok)
                    passed++;
                Check(c, label, ok,
                    $"기대 exit={AutoRestartPolicy.FormatExitCode(f.ExpectedExitCode)}·{N(f.ExpectedTimesAfterPrune)}개, " +
                    $"실제 exit={AutoRestartPolicy.FormatExitCode(h.LastExitCode)}·{N(h.TimesUtc.Count)}개 (valid={h.IsValid})");
            }
            catch (Exception ex)
            {
                Check(c, label, false, $"예외 {ex.GetType().Name}: {ex.Message}");
            }
        }
        return passed == total;
    }

    // ================================================================ C. 보충

    private static readonly DateTime Now = new(2026, 12, 7, 1, 15, 0, DateTimeKind.Utc);
    private const int Pid = 777;

    private static string MarkerRun(int pid) =>
        AbnormalExitMarker.Format(pid, new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Local), "1.0.1", AbnormalExitMarkerState.Run);

    private static void RunSupplements(Counter c)
    {
        Guard(c, "C-⑧ Format→Parse 왕복", () => RoundTrip(c));
        Guard(c, "C-새 이력 내용", () => NewHistoryContent(c));
        Guard(c, "C-대기 뒤 재확인", () => RecheckAfterWait(c));
        Guard(c, "C-연속 비정상 종료", () => ConsecutiveCrashes(c));
        Guard(c, "C-표시 파일 객체 오버로드", () => MarkerObjectOverload(c));
        Guard(c, "C-예외 없음", () => NoThrow(c));
        Guard(c, "C-종료 코드 부호", () => UnsignedExitCode(c));
    }

    private static void Guard(Counter c, string label, Action body)
    {
        try
        {
            body();
        }
        catch (Exception ex)
        {
            Check(c, label, false, $"예외 {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void RoundTrip(Counter c)
    {
        var cases = new (string Name, uint? Exit, DateTime[] Times)[]
        {
            ("exit 없음·0개", null, Array.Empty<DateTime>()),
            ("exit 0·0개", 0u, Array.Empty<DateTime>()),
            ("exit C0000005·1개", 0xC0000005, new[] { Now }),
            ("exit FFFFFFFF·3개", 0xFFFFFFFF, new[] { Now.AddMinutes(-9), Now.AddMinutes(-5), Now }),
            ("exit 80131623·밀리초 포함(초 절사)", 0x80131623, new[] { Now.AddMilliseconds(999) }),
            ("exit 없음·Local 시각(UTC로 변환)", null, new[] { Now.ToLocalTime() }),
        };

        foreach (var (name, exit, times) in cases)
        {
            string env = RestartHistory.Format(exit, times);
            RestartHistory back = RestartHistory.Parse(env);
            DateTime[] expected = times.Select(t =>
            {
                DateTime u = t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : t;
                return new DateTime(u.Ticks - u.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
            }).ToArray();
            bool ok = back.IsValid && back.LastExitCode == exit
                      && back.TimesUtc.SequenceEqual(expected)
                      && back.TimesUtc.All(t => t.Kind == DateTimeKind.Utc);
            Check(c, $"C-⑧ 왕복 \"{name}\"", ok, $"\"{env}\" → exit={AutoRestartPolicy.FormatExitCode(back.LastExitCode)}·{N(back.TimesUtc.Count)}개");
        }

        // exit는 대문자 8자리
        string upper = RestartHistory.Format(0xc00000fd, new[] { Now });
        Check(c, "C-⑧ exit 대문자 8자리", upper == "v1;exit=C00000FD;at=20261207T011500Z", $"\"{upper}\"");

        string small = RestartHistory.Format(0x1, null);
        Check(c, "C-⑧ exit 앞자리 0 채움·빈 at", small == "v1;exit=00000001;at=", $"\"{small}\"");

        // 인스턴스 Format == 정적 Format
        RestartHistory h = RestartHistory.Create(0xE0434352, new[] { Now });
        Check(c, "C-⑧ 인스턴스 Format", h.Format() == RestartHistory.Format(0xE0434352, new[] { Now }), h.Format());

        // 형식 오류 추가: exit= 빈 값, at 빈 항목, 키 중복, exit 키 대문자 허용
        Check(c, "C-⑥ exit= 빈 값 → 없음", !RestartHistory.Parse("v1;exit=;at=20261207T011400Z").IsValid, "빈 exit");
        Check(c, "C-⑥ at 빈 항목 → 없음", !RestartHistory.Parse("v1;at=20261207T011400Z,").IsValid, "at=A,");
        Check(c, "C-⑥ at 키 중복 → 없음", !RestartHistory.Parse("v1;at=20261207T011400Z;at=20261207T011300Z").IsValid, "at 두 번");
        RestartHistory upperKey = RestartHistory.Parse("v1;EXIT=C0000005;AT=20261207T011400Z");
        Check(c, "C-⑧ 키 이름 대문자 허용", upperKey.IsValid && upperKey.LastExitCode == 0xC0000005 && upperKey.TimesUtc.Count == 1, upperKey.ToString());
    }

    private static void NewHistoryContent(Counter c)
    {
        string env = "v1;exit=C0000005;at=20261207T011400Z,20261207T010000Z"; // 1분 전(남음), 15분 전(버림)
        AutoRestartDecision d = AutoRestartPolicy.Decide(Pid, 0x80131623, MarkerRun(Pid), RestartHistory.Parse(env), Now);
        RestartHistory? n = d.NewHistory;
        bool ok = d.IsRestart && n is not null
                  && n.LastExitCode == 0x80131623
                  && n.TimesUtc.Count == 2
                  && n.TimesUtc[0] == new DateTime(2026, 12, 7, 1, 14, 0, DateTimeKind.Utc)
                  && n.TimesUtc[1] == Now;
        Check(c, "C-새 이력 = 정리한 이력 + 현재 시각, exit = 이번 종료 코드", ok, n?.Format() ?? "(null)");

        string expectedEnv = "v1;exit=80131623;at=20261207T011400Z,20261207T011500Z";
        Check(c, "C-새 이력 환경 변수 값", n?.Format() == expectedEnv, n?.Format() ?? "(null)");

        RestartHistory? forWatchdog = n?.WithoutExitCode();
        Check(c, "C-WithoutExitCode(앱→감시는 at만)", forWatchdog?.Format() == "v1;at=20261207T011400Z,20261207T011500Z", forWatchdog?.Format() ?? "(null)");
        Check(c, "C-WithoutExitCode(없음은 없음 그대로)", !RestartHistory.Empty.WithoutExitCode().IsValid, "Empty");

        Check(c, "C-PrunedHistory 횟수", d.PrunedHistory.TimesUtc.Count == 1, $"{N(d.PrunedHistory.TimesUtc.Count)}개");
    }

    private static void RecheckAfterWait(Counter c)
    {
        // 감시 프로세스 흐름(P60-2): 1차 판정 Restart → 3초 뒤 표시 파일을 다시 읽어 2차 판정. 그사이 설치 프로그램이 지웠으면 안 켬.
        RestartHistory h = RestartHistory.Parse(null);
        AutoRestartDecision first = AutoRestartPolicy.Decide(Pid, 0xC0000005, MarkerRun(Pid), h, Now);
        AutoRestartDecision secondGone = AutoRestartPolicy.Decide(Pid, 0xC0000005, (string?)null, h, Now.AddSeconds(3));
        Check(c, "C-재확인: 대기 뒤 표시 파일 사라짐 → 안 켬", first.IsRestart && secondGone.Kind == AutoRestartDecisionKind.SkipNoMarker,
            $"1차 {first.Kind}, 2차 {secondGone.Kind}");

        AutoRestartDecision secondOther = AutoRestartPolicy.Decide(Pid, 0xC0000005, MarkerRun(Pid + 1), h, Now.AddSeconds(3));
        Check(c, "C-재확인: 대기 뒤 다른 인스턴스가 표시 파일 씀 → 안 켬", secondOther.Kind == AutoRestartDecisionKind.SkipMarkerMismatch, $"2차 {secondOther.Kind}");

        AutoRestartDecision secondSame = AutoRestartPolicy.Decide(Pid, 0xC0000005, MarkerRun(Pid), h, Now.AddSeconds(3));
        Check(c, "C-재확인: 그대로면 켬", secondSame.IsRestart && secondSame.NewHistory?.TimesUtc.Count == 1, $"2차 {secondSame.Kind}");
    }

    private static void ConsecutiveCrashes(Counter c)
    {
        // 감시 → 앱 → 감시로 이력을 넘기며 1분 간격 연속 충돌. 3번 켜고 4번째에서 중단(PRD §8.5).
        RestartHistory carried = RestartHistory.Parse(null);
        var kinds = new List<AutoRestartDecisionKind>();
        for (int i = 0; i < 5; i++)
        {
            DateTime t = Now.AddMinutes(i);
            AutoRestartDecision d = AutoRestartPolicy.Decide(Pid, 0xC0000005, MarkerRun(Pid), carried, t);
            kinds.Add(d.Kind);
            if (!d.IsRestart)
                break;
            // 감시 → 앱(exit 포함) → 앱이 자기 감시에 at만 넘김
            RestartHistory atApp = RestartHistory.Parse(d.NewHistory!.Format());
            carried = RestartHistory.Parse(atApp.WithoutExitCode().Format());
        }
        bool ok = kinds.Count == 4
                  && kinds.Take(3).All(k => k == AutoRestartDecisionKind.Restart)
                  && kinds[3] == AutoRestartDecisionKind.StopLimitReached;
        Check(c, "C-연속 충돌: 3회 켜고 4번째 중단", ok, string.Join(" → ", kinds));

        // 10분이 지나면 다시 켤 수 있다
        AutoRestartDecision later = AutoRestartPolicy.Decide(Pid, 0xC0000005, MarkerRun(Pid), carried, Now.AddMinutes(12).AddSeconds(1));
        Check(c, "C-연속 충돌: 오래된 항목이 창을 벗어나면 다시 켬", later.IsRestart, $"{later.Kind} {later.NewHistory}");
    }

    private static void MarkerObjectOverload(Counter c)
    {
        AbnormalExitMarker m = AbnormalExitMarker.Parse(MarkerRun(Pid));
        AutoRestartDecision a = AutoRestartPolicy.Decide(Pid, 0xC0000005, m, RestartHistory.Empty, Now);
        AutoRestartDecision b = AutoRestartPolicy.Decide(Pid, 0xC0000005, (AbnormalExitMarker?)null, RestartHistory.Empty, Now);
        Check(c, "C-표시 파일 객체 오버로드", a.IsRestart && b.Kind == AutoRestartDecisionKind.SkipNoMarker, $"{a.Kind}, null → {b.Kind}");
    }

    private static void NoThrow(Counter c)
    {
        bool ok = true;
        var notes = new List<string>();
        void Try(string name, Func<object?> f)
        {
            try
            {
                f();
            }
            catch (Exception ex)
            {
                ok = false;
                notes.Add($"{name}: {ex.GetType().Name}");
            }
        }

        Try("Decide 이력 null", () => AutoRestartPolicy.Decide(Pid, 0xC0000005, MarkerRun(Pid), (RestartHistory?)null, Now));
        Try("Decide now MinValue", () => AutoRestartPolicy.Decide(Pid, 0xC0000005, MarkerRun(Pid), RestartHistory.Parse("v1;at=20261207T011400Z"), DateTime.MinValue));
        Try("Decide now MaxValue", () => AutoRestartPolicy.Decide(Pid, 0xC0000005, MarkerRun(Pid), RestartHistory.Parse("v1;at=20261207T011400Z"), DateTime.MaxValue));
        Try("Decide now Unspecified", () => AutoRestartPolicy.Decide(Pid, 0xC0000005, MarkerRun(Pid), RestartHistory.Empty, new DateTime(2026, 12, 7)));
        Try("Decide pid 음수", () => AutoRestartPolicy.Decide(-1, 0xC0000005, MarkerRun(Pid), RestartHistory.Empty, Now));
        Try("Parse 긴 문자열", () => RestartHistory.Parse("v1;at=" + string.Join(",", Enumerable.Repeat("20261207T011400Z", 5000))));
        Try("Parse 이상한 문자", () => RestartHistory.Parse("v1;\0;=;==;exit=￿￿￿￿￿￿￿￿"));
        Try("Parse 연도 0001·9999", () => RestartHistory.Parse("v1;at=00010101T000000Z,99991231T235959Z").Prune(Now));
        Try("Format null 목록", () => RestartHistory.Format(null, null));
        Try("Format MinValue Local", () => RestartHistory.Format(null, new[] { DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Local) }));
        Try("Append MaxValue", () => RestartHistory.Empty.Append(DateTime.MaxValue, null));

        Check(c, "C-예외 없음(극단 입력 11종)", ok, ok ? "새는 예외 없음" : string.Join(", ", notes));

        AutoRestartDecision unspecified = AutoRestartPolicy.Decide(Pid, 0xC0000005, MarkerRun(Pid), RestartHistory.Parse("v1;at=20261207T011400Z"), DateTime.SpecifyKind(Now, DateTimeKind.Unspecified));
        Check(c, "C-now Unspecified는 UTC로 봄", unspecified.IsRestart && unspecified.NewHistory?.TimesUtc.Count == 2, unspecified.ToString());
    }

    private static void UnsignedExitCode(Counter c)
    {
        // 블랙리스트(2026-12-07): 정확히 0·1·0xFFFFFFFF만 일부러 끈 종료. 경계 바로 옆 값은 켜는 쪽.
        uint[] deliberate = { 0u, 1u, 0xFFFFFFFFu };
        uint[] restartable = { 2u, 3u, 0x7FFFFFFF, 0x80000000, 0xC0000005, 0xC00000FD, 0xE0434352, 0x80131623, 0x40010004, 0xFFFFFFFE };
        bool ok = deliberate.All(AutoRestartPolicy.IsDeliberateExitCode) && !restartable.Any(AutoRestartPolicy.IsDeliberateExitCode)
                  && AutoRestartPolicy.DeliberateExitCodes.OrderBy(x => x).SequenceEqual(deliberate.OrderBy(x => x));
        Check(c, "C-IsDeliberateExitCode 정확히 0·1·0xFFFFFFFF", ok, "0·1·0xFFFFFFFF true, 2·3·0x7FFFFFFF·0x80000000·예외 코드·0x40010004·0xFFFFFFFE false");

        // GetExitCodeProcess 값을 int로 받은 경우(unchecked): -1 → 0xFFFFFFFF(일부러 끈 종료), 0xC0000005 음수 → 켜는 쪽
        int minusOne = -1;
        Check(c, "C-int -1 → uint 0xFFFFFFFF = 일부러 끈 종료", AutoRestartPolicy.IsDeliberateExitCode(unchecked((uint)minusOne)), "int -1");
        int asInt = unchecked((int)0xC0000005);
        Check(c, "C-int 음수 0xC0000005 → uint 변환 뒤 켜는 쪽", !AutoRestartPolicy.IsDeliberateExitCode(unchecked((uint)asInt)), $"int {N(asInt)}");

        AutoRestartDecision kill = AutoRestartPolicy.Decide(Pid, 0xFFFFFFFF, MarkerRun(Pid), RestartHistory.Empty, Now);
        Check(c, "C-Decide 0xFFFFFFFF 사유 문구", kill.Kind == AutoRestartDecisionKind.SkipNotCrash && kill.Reason.Contains("일부러 끈 종료 코드"), kill.Reason);
        Check(c, "C-FormatExitCode", AutoRestartPolicy.FormatExitCode(0x80131623) == "0x80131623" && AutoRestartPolicy.FormatExitCode(null) == "(모름)",
            AutoRestartPolicy.FormatExitCode(0x80131623));
    }
}
