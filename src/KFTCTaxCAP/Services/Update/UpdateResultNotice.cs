using KFTCTaxCAP.Protocol.Rtms;

namespace KFTCTaxCAP.Services.Update;

/// <summary>업데이트 결과 알림 종류(계약 C11).</summary>
internal enum UpdateResultNoticeKind
{
    /// <summary>알림 없음 — <c>INSTALL_RESULT</c> 없음·형식 오류·실행 버전을 알 수 없음.</summary>
    None,

    /// <summary>종료 코드 <c>0</c> 그리고 실행 버전 = 목표.</summary>
    Success,

    /// <summary>그 밖(종료 코드 ≠ 0·<c>TIMEOUT</c>·<c>START_FAILED</c>·버전 불일치) — 이전 버전으로 다시 뜬 것.</summary>
    Failure,
}

/// <summary>결과 알림 모양(계약 C24, 2026-11-10 통신 PC 실기 개선).</summary>
internal enum UpdateResultNoticePresentation
{
    /// <summary>오른쪽 아래 카드(5초 뒤 사라짐) — 자동 업데이트·시작 경로 없음·트레이 기동.</summary>
    Card,

    /// <summary>알림창(<c>AlertDialog</c>, 확인 버튼) — 수동 업데이트 뒤 홈 창 위.</summary>
    Alert,
}

/// <summary>판정 결과 — 종류 + 알림에 쓸 실행 버전 + 로그용 사유.</summary>
internal sealed class UpdateResultNoticeDecision
{
    internal UpdateResultNoticeDecision(UpdateResultNoticeKind kind, RtmsVersion? runningVersion, string reason)
    {
        Kind = kind;
        RunningVersion = runningVersion;
        Reason = reason;
    }

    internal UpdateResultNoticeKind Kind { get; }

    /// <summary>실행 중(새로 뜬) 버전 — 문구 "Ver {실행 버전}…"에 쓴다. <see cref="UpdateResultNoticeKind.None"/>이면 null일 수 있다.</summary>
    internal RtmsVersion? RunningVersion { get; }

    internal string Reason { get; }

    public override string ToString() => $"{Kind} — {Reason}";
}

/// <summary>
/// 업데이트 결과 알림 판정(7차 Phase 49 P49-2, docs/app_update/development_plan.md 계약 C11, PRD §5.6 "업데이트 결과 알림"). WPF를 참조하지 않는다.
/// 입력은 기동 때 ④ 보고기 시작 <b>전에</b> 읽어 둔 <c>INSTALL_RESULT</c>(보고기가 읽고 지우므로)와 실행 중 버전 4자리다.
/// 수동·자동, 홈·트레이 구분 없이 같은 판정·같은 문구다.
/// </summary>
internal static class UpdateResultNotice
{
    /// <param name="installResult">기동 때 읽은 값(없으면 null).</param>
    /// <param name="runningVerCode">실행 중 버전 4자리(앱 버전 변환 실패면 null).</param>
    internal static UpdateResultNoticeDecision Evaluate(InstallResultRecord? installResult, string? runningVerCode)
    {
        if (installResult is null)
            return new UpdateResultNoticeDecision(UpdateResultNoticeKind.None, null, "INSTALL_RESULT 없음");
        if (!installResult.IsWellFormed)
            return new UpdateResultNoticeDecision(UpdateResultNoticeKind.None, null, "INSTALL_RESULT 형식 오류(보고기가 로그로 남김)");
        if (runningVerCode is null || !RtmsVersion.TryParseCode(runningVerCode, out RtmsVersion running))
            return new UpdateResultNoticeDecision(UpdateResultNoticeKind.None, null, $"실행 버전을 알 수 없음(\"{runningVerCode ?? "-"}\")");

        bool exitZero = installResult.IsExitCodeZero;
        bool sameVersion = installResult.TargetVerCode == runningVerCode;
        string detail = $"목표 {installResult.TargetVerCode}, 결과 {installResult.ResultCode}, 실행 {runningVerCode}";
        return exitZero && sameVersion
            ? new UpdateResultNoticeDecision(UpdateResultNoticeKind.Success, running, detail)
            : new UpdateResultNoticeDecision(UpdateResultNoticeKind.Failure, running,
                detail + (exitZero ? " — 버전 불일치" : " — 설치 실패"));
    }

    /// <summary>
    /// 결과 알림 모양(계약 C24) — 성공·실패 같은 규칙. 수동(<c>PENDING_TRIGGER=manual</c>)이고 홈 창으로 뜬 기동이면 알림창, 그 밖(자동·값 없음·알 수 없는 값,
    /// 트레이 기동 — 알림창을 얹을 홈 창이 없음)은 지금처럼 카드. 수동 업데이트는 늘 홈 창으로 다시 뜬다(<c>relaunchInTray=false</c>, D11).
    /// </summary>
    internal static UpdateResultNoticePresentation ChoosePresentation(UpdateTrigger trigger, bool inTray) =>
        trigger == UpdateTrigger.Manual && !inTray ? UpdateResultNoticePresentation.Alert : UpdateResultNoticePresentation.Card;
}
