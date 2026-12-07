using System;

namespace KFTCTaxCAP.Services.Diagnostics;

// Phase 60 P60-1(docs/operations/development_plan.md, PRD §8) — 재시작 판정(AutoRestartPolicy, 에이전트 A)과
// 판정 기대값 표(AutoRestartFixtures, 에이전트 A' — 판정 구현 열람 금지, S2)가 함께 쓰는 계약. 메인 세션 작성.
// 이 파일의 이름·의미를 바꾸려면 메인과 먼저 확인한다(한쪽만 바꾸면 S2 대조가 무의미해진다).

/// <summary>앱이 끝난 뒤 감시 프로세스가 내리는 결정(PRD §8.1). 규칙은 위에서부터 먼저 맞는 것 하나.</summary>
internal enum AutoRestartDecisionKind
{
    /// <summary>1. 종료 코드를 알 수 없음(감시가 프로세스를 열기 전에 끝남 등) — 다시 켜지 않음.</summary>
    SkipExitCodeUnknown,

    /// <summary>2. 앱 종료 뒤 표시 파일이 없음 — 정상 종료. 다시 켜지 않음.</summary>
    SkipNoMarker,

    /// <summary>3. 표시 파일이 깨졌거나 pid가 감시 대상과 다름 — 다른 실행의 것. 다시 켜지 않음.</summary>
    SkipMarkerMismatch,

    /// <summary>4. 표시 파일 상태가 <c>session-ending</c> — Windows 종료·로그오프. 다시 켜지 않음.</summary>
    SkipSessionEnding,

    /// <summary>
    /// 5. 종료 코드가 "일부러 끈 종료 코드" — <c>0</c>, <c>1</c>(작업 관리자·<c>taskkill /f</c>), <c>0xFFFFFFFF</c>(<c>Stop-Process</c>·<c>Process.Kill</c>). 다시 켜지 않음.
    /// 그 밖의 종료 코드는 모두 켠다(블랙리스트, 2026-12-07 사용자 확정 — 처음엔 0x80000000 미만이면 안 켜는 화이트리스트였다).
    /// </summary>
    SkipNotCrash,

    /// <summary>6. 최근 10분 재시작 이력(정리 뒤)이 이미 3개 이상 — 중단, <c>S14</c> <c>ALERT</c>.</summary>
    StopLimitReached,

    /// <summary>7. 그 밖 — 다시 켠다. 새 이력 = 정리한 이력 + 현재 시각.</summary>
    Restart,
}

/// <summary>판정 기대값 한 줄(입력 조합 → 기대 결정). 에이전트 A'가 PRD만 보고 채운다.</summary>
internal sealed class AutoRestartFixture
{
    /// <summary>시나리오 이름(실패 보고용).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>감시 대상 pid.</summary>
    public int TargetPid { get; set; }

    /// <summary>앱 종료 코드(부호 없는 값). null = 알 수 없음.</summary>
    public uint? ExitCode { get; set; }

    /// <summary>앱 종료 뒤 표시 파일 원문 한 줄(<see cref="AbnormalExitMarker.Format"/> 형식). null = 파일 없음.</summary>
    public string? MarkerText { get; set; }

    /// <summary>감시 프로세스가 받은 <c>KFTCTAXCAP_RESTART_HISTORY</c> 값. null = 변수 없음.</summary>
    public string? HistoryEnv { get; set; }

    /// <summary>판정 시각(UTC, <see cref="DateTimeKind.Utc"/>).</summary>
    public DateTime NowUtc { get; set; }

    /// <summary>기대 결정.</summary>
    public AutoRestartDecisionKind Expected { get; set; }

    /// <summary><see cref="AutoRestartDecisionKind.Restart"/>일 때 새 이력의 시각 개수(그 밖에는 null).</summary>
    public int? ExpectedHistoryCountAfter { get; set; }
}

/// <summary>이력 환경 변수 해석 기대값 한 줄. 에이전트 A'가 채운다.</summary>
internal sealed class RestartHistoryFixture
{
    public string Name { get; set; } = string.Empty;

    /// <summary><c>KFTCTAXCAP_RESTART_HISTORY</c> 값. null = 변수 없음.</summary>
    public string? Env { get; set; }

    /// <summary>정리(10분) 기준 시각(UTC).</summary>
    public DateTime NowUtc { get; set; }

    /// <summary>기대 직전 종료 코드. null = 없음(생략·형식 오류).</summary>
    public uint? ExpectedExitCode { get; set; }

    /// <summary>정리 뒤 남는 시각 개수(형식 오류면 0).</summary>
    public int ExpectedTimesAfterPrune { get; set; }
}
