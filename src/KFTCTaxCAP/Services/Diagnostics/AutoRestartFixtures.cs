using System;
using System.Collections.Generic;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 60 P60-1(docs/operations/development_plan.md, PRD §8.1·§8.2·§8.5) — 자동 재시작 판정·이력 해석의 <b>기대값 표</b>.
/// 에이전트 A'가 판정 구현(AutoRestartPolicy)을 보지 않고 PRD와 실행계획서 규칙만으로 만들었다(S2).
/// 모든 시각은 고정 리터럴이다(<c>DateTime.Now</c> 사용 금지).
/// </summary>
internal static class AutoRestartFixtures
{
    // ── 공통 상수 ──────────────────────────────────────────────────────────

    private const int Pid = 4321;
    private const int OtherPid = 4322;

    /// <summary>판정 시각: 2026-12-07 01:15:00 UTC.</summary>
    private static readonly DateTime Now = new(2026, 12, 7, 1, 15, 0, DateTimeKind.Utc);

    /// <summary>표시 파일의 기동 시각(로컬).</summary>
    private static readonly DateTime StartLocal = new(2026, 12, 7, 10, 0, 0, DateTimeKind.Local);

    // at 목록 항목(UTC, yyyyMMddTHHmmssZ). Now 기준 경과.
    private const string T1m = "20261207T011400Z";      // 1분 전
    private const string T3m = "20261207T011200Z";      // 3분 전
    private const string T5m = "20261207T011000Z";      // 5분 전
    private const string T8m = "20261207T010700Z";      // 8분 전
    private const string T9m59s = "20261207T010501Z";   // 9분 59초 전 — 남음
    private const string T10m = "20261207T010500Z";     // 정확히 10분 0초 전 — 버림
    private const string T10m1s = "20261207T010459Z";   // 10분 1초 전 — 버림
    private const string T1h = "20261207T001500Z";      // 1시간 전 — 버림
    private const string TNow = "20261207T011500Z";     // 판정 시각과 같음 — 남음(now - t = 0 < 10분, 미래 아님)
    private const string TFuture1s = "20261207T011501Z";// 1초 뒤 — 버림
    private const string TFuture5m = "20261207T012000Z";// 5분 뒤 — 버림

    private static readonly string MarkerRun = AbnormalExitMarker.Format(Pid, StartLocal, "1.0.1", AbnormalExitMarkerState.Run);
    private static readonly string MarkerRunOtherPid = AbnormalExitMarker.Format(OtherPid, StartLocal, "1.0.1", AbnormalExitMarkerState.Run);
    private static readonly string MarkerSessionEnding = AbnormalExitMarker.Format(Pid, StartLocal, "1.0.1", AbnormalExitMarkerState.SessionEnding);
    private static readonly string MarkerSessionEndingOtherPid = AbnormalExitMarker.Format(OtherPid, StartLocal, "1.0.1", AbnormalExitMarkerState.SessionEnding);

    private const string Hist3 = "v1;at=" + T1m + "," + T3m + "," + T5m;

    // ── 판정 기대값 ────────────────────────────────────────────────────────

    public static IReadOnlyList<AutoRestartFixture> Decisions { get; } = BuildDecisions();

    private static AutoRestartFixture D(string name, uint? exit, string? marker, string? history, AutoRestartDecisionKind expected, int? countAfter = null, int pid = Pid) =>
        new()
        {
            Name = name,
            TargetPid = pid,
            ExitCode = exit,
            MarkerText = marker,
            HistoryEnv = history,
            NowUtc = Now,
            Expected = expected,
            ExpectedHistoryCountAfter = expected == AutoRestartDecisionKind.Restart ? countAfter : null,
        };

    private static List<AutoRestartFixture> BuildDecisions()
    {
        const AutoRestartDecisionKind R = AutoRestartDecisionKind.Restart;

        return new List<AutoRestartFixture>
        {
            // ① 종료 코드 × 표시 파일 run(같은 pid) × 이력 없음 — 안 켜는 코드는 0·1·0xFFFFFFFF 셋뿐(블랙리스트, 2026-12-07)
            D("①-1 0xC0000005(접근 위반) + run + 이력 없음 → 재시작(이력 1)", 0xC0000005, MarkerRun, null, R, 1),
            D("①-2 0xC00000FD(스택 오버플로) + run + 이력 없음 → 재시작(이력 1)", 0xC00000FD, MarkerRun, null, R, 1),
            D("①-3 0xE0434352(CLR 예외) + run + 이력 없음 → 재시작(이력 1)", 0xE0434352, MarkerRun, null, R, 1),
            D("①-4 0x80131623(FailFast) + run + 이력 없음 → 재시작(이력 1)", 0x80131623, MarkerRun, null, R, 1),
            D("①-5 종료 코드 0 + run → 일부러 끈 종료(안 켬)", 0u, MarkerRun, null, AutoRestartDecisionKind.SkipNotCrash),
            D("①-6 종료 코드 1(작업 관리자·taskkill /f) + run → 일부러 끈 종료(안 켬)", 1u, MarkerRun, null, AutoRestartDecisionKind.SkipNotCrash),
            D("①-7 0x7FFFFFFF + run → 안 켜는 코드(0·1·0xFFFFFFFF) 아님 → 재시작(이력 1)", 0x7FFFFFFF, MarkerRun, null, R, 1),
            D("①-8 0x80000000 + run → 재시작(이력 1)", 0x80000000, MarkerRun, null, R, 1),
            D("①-9 0xFFFFFFFF(Stop-Process·Process.Kill) + run → 일부러 끈 종료(안 켬)", 0xFFFFFFFF, MarkerRun, null, AutoRestartDecisionKind.SkipNotCrash),
            D("①-10 종료 코드 2 + run → 안 켜는 코드 아님 → 재시작(이력 1)", 2u, MarkerRun, null, R, 1),
            D("①-11 종료 코드 3(DLL exit(3)) + run → 재시작(이력 1)", 3u, MarkerRun, null, R, 1),
            D("①-12 0x40010004(작은 양수 NTSTATUS) + run → 재시작(이력 1)", 0x40010004, MarkerRun, null, R, 1),
            D("①-13 0xFFFFFFFE(0xFFFFFFFF 바로 아래) + run → 재시작(이력 1)", 0xFFFFFFFE, MarkerRun, null, R, 1),

            // ② 표시 파일 상태 × 0xC0000005
            D("②-1 표시 파일 없음 + 0xC0000005 → 정상 종료로 봄(안 켬)", 0xC0000005, null, null, AutoRestartDecisionKind.SkipNoMarker),
            D("②-2 표시 파일 깨짐(쓰레기 문자열) + 0xC0000005 → 다른 실행의 것(안 켬)", 0xC0000005, "garbage", null, AutoRestartDecisionKind.SkipMarkerMismatch),
            D("②-3 표시 파일 빈 내용 + 0xC0000005 → 깨짐(안 켬)", 0xC0000005, "", null, AutoRestartDecisionKind.SkipMarkerMismatch),
            D("②-4 표시 파일 start 없음 + 0xC0000005 → 깨짐(안 켬)", 0xC0000005, "pid=4321;ver=1.0.1;state=run", null, AutoRestartDecisionKind.SkipMarkerMismatch),
            D("②-5 표시 파일 pid 숫자 아님 + 0xC0000005 → 깨짐(안 켬)", 0xC0000005, "pid=abc;start=2026-12-07T10:00:00;ver=1.0.1;state=run", null, AutoRestartDecisionKind.SkipMarkerMismatch),
            D("②-6 표시 파일 다른 pid + 0xC0000005 → 다른 실행의 것(안 켬)", 0xC0000005, MarkerRunOtherPid, null, AutoRestartDecisionKind.SkipMarkerMismatch),
            D("②-7 표시 파일 session-ending(같은 pid) + 0xC0000005 → 로그오프·Windows 종료(안 켬)", 0xC0000005, MarkerSessionEnding, null, AutoRestartDecisionKind.SkipSessionEnding),
            D("②-8 session-ending이지만 다른 pid → pid 불일치가 먼저(안 켬)", 0xC0000005, MarkerSessionEndingOtherPid, null, AutoRestartDecisionKind.SkipMarkerMismatch),
            D("②-9 대상 pid가 표시 파일 pid와 다름(감시 대상 4322) → 불일치(안 켬)", 0xC0000005, MarkerRun, null, AutoRestartDecisionKind.SkipMarkerMismatch, pid: OtherPid),

            // ③ 이력 개수(모두 10분 안) × 0xC0000005 + run
            D("③-1 이력 0개(v1;at= 빈 값) → 재시작(이력 1)", 0xC0000005, MarkerRun, "v1;at=", R, 1),
            D("③-2 이력 1개(10분 안) → 재시작(이력 2)", 0xC0000005, MarkerRun, "v1;at=" + T3m, R, 2),
            D("③-3 이력 2개(10분 안) → 재시작(이력 3, 세 번째 재시작)", 0xC0000005, MarkerRun, "v1;at=" + T3m + "," + T8m, R, 3),
            D("③-4 이력 3개(10분 안) → 4번째 비정상 종료라 중단(S14)", 0xC0000005, MarkerRun, Hist3, AutoRestartDecisionKind.StopLimitReached),
            D("③-5 이력 4개(10분 안) → 중단(S14)", 0xC0000005, MarkerRun, "v1;at=" + T1m + "," + T3m + "," + T5m + "," + T8m, AutoRestartDecisionKind.StopLimitReached),
            D("③-6 이력 3개 + exit 키 포함(앱→감시에 exit가 남아도) → 중단", 0xC0000005, MarkerRun, "v1;exit=C0000005;at=" + T1m + "," + T3m + "," + T5m, AutoRestartDecisionKind.StopLimitReached),

            // ④ 10분 경계
            D("④-1 2개 + 정확히 10분 0초 전 1개 → 경계 항목 버림 → 재시작(이력 3)", 0xC0000005, MarkerRun, "v1;at=" + T1m + "," + T3m + "," + T10m, R, 3),
            D("④-2 2개 + 9분 59초 전 1개 → 3개 남음 → 중단", 0xC0000005, MarkerRun, "v1;at=" + T1m + "," + T3m + "," + T9m59s, AutoRestartDecisionKind.StopLimitReached),
            D("④-3 3개 모두 10분 이상 전(10분0초·10분1초·1시간) → 전부 버림 → 재시작(이력 1)", 0xC0000005, MarkerRun, "v1;at=" + T10m + "," + T10m1s + "," + T1h, R, 1),
            D("④-4 9분59초 1개 + 10분0초 1개 → 1개 남음 → 재시작(이력 2)", 0xC0000005, MarkerRun, "v1;at=" + T9m59s + "," + T10m, R, 2),

            // ⑤ 미래 시각
            D("⑤-1 2개 + 미래 1초 뒤 1개 → 미래 버림 → 재시작(이력 3)", 0xC0000005, MarkerRun, "v1;at=" + T1m + "," + T3m + "," + TFuture1s, R, 3),
            D("⑤-2 3개 모두 미래 → 전부 버림 → 재시작(이력 1)", 0xC0000005, MarkerRun, "v1;at=" + TFuture1s + "," + TFuture5m + "," + "20261207T013000Z", R, 1),
            D("⑤-3 2개 + 판정 시각과 같은 1개 → 3개 남음(같은 시각은 미래 아님) → 중단", 0xC0000005, MarkerRun, "v1;at=" + T1m + "," + T3m + "," + TNow, AutoRestartDecisionKind.StopLimitReached),

            // ⑥ 이력 형식 오류 → 없는 것(0개)으로 봄. 유효했다면 3개(중단)였을 값을 넣어 차이가 드러나게 한다.
            D("⑥-1 첫 토큰 v2(모르는 버전) + 3개 → 이력 없음 → 재시작(이력 1)", 0xC0000005, MarkerRun, "v2;at=" + T1m + "," + T3m + "," + T5m, R, 1),
            D("⑥-2 첫 토큰이 v1 아님(at가 먼저) → 이력 없음 → 재시작(이력 1)", 0xC0000005, MarkerRun, "at=" + T1m + "," + T3m + "," + T5m + ";v1", R, 1),
            D("⑥-3 exit 7자리 16진 + 3개 → 전체 무효 → 재시작(이력 1)", 0xC0000005, MarkerRun, "v1;exit=C000005;at=" + T1m + "," + T3m + "," + T5m, R, 1),
            D("⑥-4 exit 0x 접두어 + 3개 → 전체 무효 → 재시작(이력 1)", 0xC0000005, MarkerRun, "v1;exit=0xC0000005;at=" + T1m + "," + T3m + "," + T5m, R, 1),
            D("⑥-5 exit 16진 아닌 문자(G) + 3개 → 전체 무효 → 재시작(이력 1)", 0xC0000005, MarkerRun, "v1;exit=C000000G;at=" + T1m + "," + T3m + "," + T5m, R, 1),
            D("⑥-6 at 항목 하나가 형식 밖(구분자 포함 ISO) + 나머지 3개 → 전체 무효 → 재시작(이력 1)", 0xC0000005, MarkerRun, "v1;at=" + T1m + "," + T3m + "," + T5m + ",2026-12-07T01:10:00Z", R, 1),
            D("⑥-7 at 항목 하나가 Z 없음 + 나머지 → 전체 무효 → 재시작(이력 1)", 0xC0000005, MarkerRun, "v1;at=" + T1m + "," + T3m + "," + T5m + ",20261207T011000", R, 1),
            D("⑥-8 이력 빈 문자열 → 이력 없음 → 재시작(이력 1)", 0xC0000005, MarkerRun, "", R, 1),

            // ⑦ 종료 코드 모름
            D("⑦-1 종료 코드 모름 + run → 안 켬(감시 시작 전 종료)", null, MarkerRun, null, AutoRestartDecisionKind.SkipExitCodeUnknown),
            D("⑦-2 종료 코드 모름 + 표시 파일 없음 → 종료 코드 모름이 먼저", null, null, null, AutoRestartDecisionKind.SkipExitCodeUnknown),
            D("⑦-3 종료 코드 모름 + run + 이력 3개 → 종료 코드 모름이 먼저(중단 아님)", null, MarkerRun, Hist3, AutoRestartDecisionKind.SkipExitCodeUnknown),
            D("⑦-4 종료 코드 모름 + session-ending → 종료 코드 모름이 먼저", null, MarkerSessionEnding, null, AutoRestartDecisionKind.SkipExitCodeUnknown),

            // 규칙 순서(정상·강제·세션 종료가 반복 제한보다 먼저 — 정상 종료에 S14가 나가면 안 됨)
            D("순서-1 표시 파일 없음 + 0xC0000005 + 이력 3개 → SkipNoMarker(중단 아님)", 0xC0000005, null, Hist3, AutoRestartDecisionKind.SkipNoMarker),
            D("순서-2 종료 코드 0 + 표시 파일 없음 + 이력 3개 → SkipNoMarker", 0u, null, Hist3, AutoRestartDecisionKind.SkipNoMarker),
            D("순서-3 종료 코드 1 + run + 이력 3개 → SkipNotCrash(중단 아님)", 1u, MarkerRun, Hist3, AutoRestartDecisionKind.SkipNotCrash),
            D("순서-4 종료 코드 0 + run + 이력 3개 → SkipNotCrash", 0u, MarkerRun, Hist3, AutoRestartDecisionKind.SkipNotCrash),
            D("순서-4a 0xFFFFFFFF + run + 이력 3개 → SkipNotCrash(반복 제한보다 먼저)", 0xFFFFFFFF, MarkerRun, Hist3, AutoRestartDecisionKind.SkipNotCrash),
            D("순서-4b 종료 코드 2 + run + 이력 3개 → 켜는 코드라 반복 제한에 걸려 중단", 2u, MarkerRun, Hist3, AutoRestartDecisionKind.StopLimitReached),
            D("순서-4c 0xFFFFFFFF + 표시 파일 없음 → SkipNoMarker가 먼저", 0xFFFFFFFF, null, null, AutoRestartDecisionKind.SkipNoMarker),
            D("순서-5 session-ending + 0xC0000005 + 이력 3개 → SkipSessionEnding", 0xC0000005, MarkerSessionEnding, Hist3, AutoRestartDecisionKind.SkipSessionEnding),
            D("순서-6 표시 파일 깨짐 + 0xC0000005 + 이력 3개 → SkipMarkerMismatch", 0xC0000005, "garbage", Hist3, AutoRestartDecisionKind.SkipMarkerMismatch),
            D("순서-7 session-ending + 종료 코드 1 → session-ending이 먼저", 1u, MarkerSessionEnding, null, AutoRestartDecisionKind.SkipSessionEnding),
            D("순서-8 다른 pid + 종료 코드 0 → pid 불일치가 먼저", 0u, MarkerRunOtherPid, null, AutoRestartDecisionKind.SkipMarkerMismatch),

            // ⑧ 관대한 해석
            D("⑧-1 모르는 키 foo=bar 무시 + 2개 → 유효 → 재시작(이력 3)", 0xC0000005, MarkerRun, "v1;foo=bar;at=" + T1m + "," + T3m, R, 3),
            D("⑧-2 모르는 키 foo=bar 무시 + 3개 → 유효 → 중단", 0xC0000005, MarkerRun, "v1;foo=bar;at=" + T1m + "," + T3m + "," + T5m, AutoRestartDecisionKind.StopLimitReached),
            D("⑧-3 exit 소문자 16진 + 3개 → 유효 → 중단", 0xC0000005, MarkerRun, "v1;exit=c0000005;at=" + T1m + "," + T3m + "," + T5m, AutoRestartDecisionKind.StopLimitReached),
            D("⑧-4 버전 대문자 V1 + 3개 → 유효 → 중단", 0xC0000005, MarkerRun, "V1;at=" + T1m + "," + T3m + "," + T5m, AutoRestartDecisionKind.StopLimitReached),
            D("⑧-5 키 순서 at 다음 exit + 3개 → 유효 → 중단", 0xC0000005, MarkerRun, "v1;at=" + T1m + "," + T3m + "," + T5m + ";exit=C0000005", AutoRestartDecisionKind.StopLimitReached),
            D("⑧-6 v1만(at 생략) → 이력 0 → 재시작(이력 1)", 0xC0000005, MarkerRun, "v1", R, 1),
        };
    }

    // ── 이력 해석 기대값 ────────────────────────────────────────────────────

    public static IReadOnlyList<RestartHistoryFixture> Histories { get; } = BuildHistories();

    private static RestartHistoryFixture H(string name, string? env, uint? exit, int timesAfterPrune) =>
        new()
        {
            Name = name,
            Env = env,
            NowUtc = Now,
            ExpectedExitCode = exit,
            ExpectedTimesAfterPrune = timesAfterPrune,
        };

    private static List<RestartHistoryFixture> BuildHistories() => new()
    {
        // 없음·빈 값
        H("변수 없음(null) → 종료 코드 없음·0개", null, null, 0),
        H("빈 문자열 → 종료 코드 없음·0개", "", null, 0),
        H("v1만 → 유효, 종료 코드 없음·0개", "v1", null, 0),
        H("v1;at= 빈 값 → 유효, 0개", "v1;at=", null, 0),
        H("exit만(at 생략) → 종료 코드 0x80131623·0개", "v1;exit=80131623", 0x80131623, 0),

        // 정상 해석
        H("exit + at 2개(10분 안) → 0xC0000005·2개", "v1;exit=C0000005;at=" + T1m + "," + T5m, 0xC0000005, 2),
        H("at 3개(10분 안), exit 없음 → 3개", Hist3, null, 3),

        // ④ 10분 경계
        H("④ 9분59초 전 남고 10분0초 전 버림 → 1개", "v1;at=" + T9m59s + "," + T10m, null, 1),
        H("④ 2개 + 10분0초 전 1개 → 2개", "v1;exit=C0000005;at=" + T1m + "," + T3m + "," + T10m, 0xC0000005, 2),
        H("④ 10분1초·1시간 전 → 0개(종료 코드는 그대로)", "v1;exit=E0434352;at=" + T10m1s + "," + T1h, 0xE0434352, 0),

        // ⑤ 미래 시각
        H("⑤ 미래 1초 뒤 버림 + 1분 전 남음 → 1개", "v1;at=" + T1m + "," + TFuture1s, null, 1),
        H("⑤ 판정 시각과 같은 항목은 남음, 미래 5분 뒤 버림 → 1개", "v1;at=" + TNow + "," + TFuture5m, null, 1),

        // ⑥ 형식 오류 → 전체 없음
        H("⑥ 첫 토큰 v2 → 없음", "v2;exit=C0000005;at=" + T1m, null, 0),
        H("⑥ 첫 토큰 x1 → 없음", "x1;exit=C0000005;at=" + T1m, null, 0),
        H("⑥ 첫 토큰이 exit(v1 뒤에 있음) → 없음", "exit=C0000005;v1;at=" + T1m, null, 0),
        H("⑥ exit 7자리 → 없음", "v1;exit=C000005;at=" + T1m, null, 0),
        H("⑥ exit 9자리 → 없음", "v1;exit=C00000005;at=" + T1m, null, 0),
        H("⑥ exit 0x 접두어 → 없음", "v1;exit=0xC0000005;at=" + T1m, null, 0),
        H("⑥ exit 16진 아닌 문자 → 없음", "v1;exit=C000000G;at=" + T1m, null, 0),
        H("⑥ at 항목 하나가 ISO 구분자 형식 → 없음", "v1;exit=C0000005;at=" + T1m + ",2026-12-07T01:10:00Z", null, 0),
        H("⑥ at 항목 하나가 Z 없음 → 없음", "v1;at=" + T1m + "," + T3m + ",20261207T011000", null, 0),
        H("⑥ at 항목 하나가 없는 날짜(13월) → 없음", "v1;at=" + T1m + ",20261307T011000Z", null, 0),
        H("⑥ at 항목 하나가 초 없음 → 없음", "v1;at=" + T1m + ",20261207T0110Z", null, 0),

        // ⑧ 관대한 해석
        H("⑧ 모르는 키 무시 → 0xC0000005·2개", "v1;foo=bar;exit=C0000005;at=" + T1m + "," + T3m, 0xC0000005, 2),
        H("⑧ exit 소문자 → 0xC00000FD", "v1;exit=c00000fd;at=" + T1m, 0xC00000FD, 1),
        H("⑧ 버전 대문자 V1 → 유효", "V1;exit=80131623;at=" + T1m, 0x80131623, 1),
        H("⑧ 키 순서 at 다음 exit → 유효", "v1;at=" + T1m + "," + T3m + ";exit=C0000005", 0xC0000005, 2),
        H("⑧ exit=00000000 → 종료 코드 0(없음과 구별)", "v1;exit=00000000;at=", 0u, 0),
    };
}
