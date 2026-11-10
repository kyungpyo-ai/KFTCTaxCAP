using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Update;

namespace KFTCTaxCAP.ViewModels.Update;

/// <summary>
/// 수동 업데이트(업데이트 창·로딩창) 문구 한 곳(docs/app_update/PRD.md §5.1·§5.4·§7, development_plan.md 계약 C8·D10·D13).
/// 알림창 문구는 "첫 줄 = 제목, 나머지 = 본문"(5차 <see cref="Alerts.AlertTextSplitter"/>)이고 줄 폭은
/// <c>AlertFixedPhraseSelfTest</c>가 검증한다. 화면 안 문구(입력칸 안내·상태 제목)는 시안
/// (<c>docs/app_update/mockups/update_ui_mockup.html</c>) 스크립트·마크업 그대로다. WPF 타입을 참조하지 않는다.
/// </summary>
public static class UpdateMessages
{
    // ===================== 창 머리·상태 (시안 ①②) =====================

    /// <summary>창 제목·머리 제목.</summary>
    public const string WindowTitle = "최신 버전 업데이트";

    /// <summary>머리 부제(불러오는 중).</summary>
    public const string SubtitleLoading = "서버에서 버전 정보를 확인하고 있습니다…";

    /// <summary>머리 부제(그 밖 상태).</summary>
    public const string SubtitleDefault = "서버에 등록된 새 버전으로 프로그램을 업데이트합니다";

    /// <summary>최신 상태 제목(PRD §5.2).</summary>
    public const string UpToDateTitle = "최신 버전을 사용 중입니다";

    /// <summary>오류 상태 제목(계약 C6).</summary>
    public const string LoadErrorTitle = "버전 정보를 가져오지 못했습니다";

    /// <summary>오류 상태 아래 안내(시안 ② — 거절·형식 오류 뒤).</summary>
    public const string RetryLaterHint = "잠시 후 다시 시도해 주세요.";

    /// <summary>입력칸 오른쪽 안내(최신 상태, 시안 ②).</summary>
    public const string UpToDateInputHint = "비워 두면 업데이트하지 않습니다";

    /// <summary>"업데이트할 버전" 섹션 보조 문구(최신 상태, 시안 ②).</summary>
    public const string UpToDateInputSectionNote = "이전 버전으로 되돌릴 때만 입력";

    // ===================== 입력칸 아래 실시간 안내 (시안 ① 스크립트, 계약 C6) =====================

    public const string InputInvalidFormat = "버전 형식이 올바르지 않습니다. 예) 1.0.4 (부·수정 번호는 0~9)";

    public const string InputSameAsCurrent = "현재 사용 중인 버전입니다.";

    internal static string InputAboveLatest(RtmsVersion latest) =>
        $"최신 버전({latest.ToDisplay()})보다 높은 버전은 입력할 수 없습니다.";

    internal static string InputDowngrade(RtmsVersion current) =>
        $"현재({current.ToDisplay()})보다 이전 버전입니다. 업데이트를 누르면 한 번 더 확인합니다.";

    internal static string InputLatest(RtmsVersion latest) =>
        $"최신 버전({latest.ToDisplay()})으로 업데이트합니다.";

    internal static string InputUpgrade(RtmsVersion target, RtmsVersion latest) =>
        $"Ver {target.ToDisplay()}{EuroParticle(target)} 업데이트합니다. 최신 버전은 {latest.ToDisplay()}입니다.";

    /// <summary>
    /// 버전 뒤 조사 "으로"/"로" — 끝 숫자(수정 번호)의 한국어 읽기 받침으로 고른다(2026-11-03 메인 지시). 0 영·3 삼·6 육은 받침이 있어
    /// "으로", 그 밖(1 일·2 이·4 사·5 오·7 칠·8 팔·9 구)은 "로"(ㄹ 받침 일·칠·팔도 "로").
    /// </summary>
    internal static string EuroParticle(RtmsVersion version) =>
        version.Patch is 0 or 3 or 6 ? "으로" : "로";

    // ===================== 업데이트 결과 알림 (PRD §5.6, 계약 C11 — 수동·자동·홈·트레이 공통) =====================

    /// <summary>성공 제목.</summary>
    public const string ResultSuccessTitle = "업데이트 완료";

    /// <summary>실패(설치 실패·롤백) 제목.</summary>
    public const string ResultFailureTitle = "업데이트에 실패했습니다";

    /// <summary>성공 본문 — "Ver 1.0.4로 업데이트했습니다"(조사 <see cref="EuroParticle"/>).</summary>
    internal static string ResultSuccessBody(RtmsVersion running) =>
        $"Ver {running.ToDisplay()}{EuroParticle(running)} 업데이트했습니다";

    /// <summary>실패 본문 — "Ver 1.0.3으로 계속 사용합니다"(조사 <see cref="EuroParticle"/>).</summary>
    internal static string ResultFailureBody(RtmsVersion running) =>
        $"Ver {running.ToDisplay()}{EuroParticle(running)} 계속 사용합니다";

    /// <summary>
    /// 수동 업데이트 뒤 알림창 문구(계약 C24, PRD §5.6 "업데이트 결과 알림 — 수동 업데이트(실기 개선)") — 카드와 같은 제목·본문을 알림창 형식
    /// ("첫 줄 = 제목, 나머지 = 본문")으로. 성공 <c>AlertKind.Success</c>.
    /// </summary>
    internal static string ResultSuccessAlert(RtmsVersion running) => ResultSuccessTitle + "\n" + ResultSuccessBody(running);

    /// <summary>수동 업데이트 뒤 설치 실패(롤백) 알림창 문구(계약 C24). <c>AlertKind.Error</c>.</summary>
    internal static string ResultFailureAlert(RtmsVersion running) => ResultFailureTitle + "\n" + ResultFailureBody(running);

    // ===================== 알림창 고정 문구 (PRD §5.1·§5.4·§7) =====================

    /// <summary>엔진 최신 모드가 "받을 새 버전 없음"으로 끝났을 때(화면 검증이 막는 상황이라 드묾, Phase 48 CP2 L-5).</summary>
    public const string NoNewerVersionMessage = UpToDateTitle + ".";

    /// <summary>결제 진행 중 — 창 열기·업데이트 버튼(PRD §5.1·§5.4-2, Warning). 한 줄이면 맑은 고딕(컴팩트) 제목 폭 285 &gt; 272라
    /// 줄 나눔만 넣었다(문장은 PRD 그대로).</summary>
    public const string PaymentInProgressMessage = "결제 진행 중에는\n업데이트할 수 없습니다.";

    /// <summary>키오스크 고유번호 빈 값(PRD §5.4-1·§7, Error). 문장은 PRD 그대로, 줄 나눔만 알림창 줄 폭(제목 272·본문 271)에 맞췄다.</summary>
    public const string NoKioskIdMessage =
        "키오스크 고유번호가 설정되지 않아\n업데이트할 수 없습니다.\n가맹점 설정에서 키오스크 고유번호를\n입력해 주세요.";

    /// <summary>업데이트 준비 실패 공통(D10 — 압축 해제·대기 기록·핸드오프 실패, 예기치 못한 예외). 원인은 로그만.</summary>
    public const string PrepareFailedMessage =
        "업데이트를 준비하지 못했습니다.\n현재 버전으로 계속 사용할 수 있습니다.\n잠시 후 다시 시도해 주세요.";

    /// <summary>응답 형식 오류(PRD §7).</summary>
    public const string MalformedMessage = "서버 응답을 해석할 수 없습니다.";

    /// <summary>크기·해시 불일치(PRD §7).</summary>
    public const string VerificationFailedMessage = "내려받은 파일이 올바르지 않습니다.";

    /// <summary>네트워크 오류·시간 초과(계약 C8 초안 — P48-4에서 사용자 확정 후 PRD §7 기록).</summary>
    public const string NetworkErrorMessage = "서버에 연결하지 못했습니다.\n네트워크 상태를 확인한 뒤\n다시 시도해 주세요.";

    /// <summary>네트워크 오류 — 업데이트 창 오류 상태용(제목 아래 두 줄로 나눠 쓴다).</summary>
    public const string NetworkErrorTitleLine = "서버에 연결하지 못했습니다.";

    public const string NetworkErrorHintLine = "네트워크 상태를 확인한 뒤 다시 시도해 주세요.";

    /// <summary>거절인데 <c>respMessage</c>가 비었을 때(서버가 문구를 안 준 드문 경우) — 응답코드를 함께 보인다.</summary>
    internal static string RejectedWithoutMessage(string? respCode) =>
        $"서버가 요청을 처리하지 못했습니다.\n(응답코드 {(string.IsNullOrEmpty(respCode) ? "-" : respCode)})";

    /// <summary>
    /// 확인창(D15 — 상향·하향 공통 1개, 하향은 첫 문장만 다름, PRD §5.4-3). 문장은 PRD 그대로이고 줄 나눔만 알림창 줄 폭에 맞췄다 —
    /// 첫 문장이 한 줄이면 제목 폭이 맑은 고딕 297(상향)·328(하향) &gt; 272라 마지막 어절을 본문 첫 줄로 내렸다(PRD §5.4-3 "줄 나눔은 조정할 수 있다").
    /// </summary>
    internal static string ConfirmQuestion(RtmsVersion target, bool isDowngrade) =>
        (isDowngrade
            ? $"현재보다 이전 버전(Ver {target.ToDisplay()})으로\n되돌립니다."
            : $"프로그램을 Ver {target.ToDisplay()}{EuroParticle(target)}\n업데이트합니다.")
        + "\n" + ConfirmQuestionBody;

    internal const string ConfirmQuestionBody =
        "업데이트하는 동안 결제를 받을 수 없으며,\n끝나면 프로그램이 다시 시작됩니다.";

    /// <summary>
    /// 엔진 결과 → 알림창 문구(PRD §7·D10·D16). 성공(<see cref="UpdateRunResultKind.HandedOff"/>)이면 null. 판정은
    /// <see cref="UpdateRunResult.Kind"/>로만 한다(<c>RespCode == "000"</c> 판정 금지 — 형식 오류에도 <c>000</c>이 담길 수 있다).
    /// </summary>
    internal static string? ForRunResult(UpdateRunResult result) =>
        result.Kind switch
        {
            UpdateRunResultKind.HandedOff => null,
            UpdateRunResultKind.NoKioskId => NoKioskIdMessage,
            UpdateRunResultKind.Rejected => ForRejected(result.Outcome),
            UpdateRunResultKind.Malformed => MalformedMessage,
            UpdateRunResultKind.NetworkError => NetworkErrorMessage,
            UpdateRunResultKind.Timeout => NetworkErrorMessage,
            UpdateRunResultKind.VerificationFailed => VerificationFailedMessage,
            // 화면 검증이 막는 상황(D13·§9 #10) — 엔진까지 왔다면 같은 뜻의 문구로 알린다.
            UpdateRunResultKind.SameVersion => InputSameAsCurrent,
            UpdateRunResultKind.NoNewerVersion => NoNewerVersionMessage,
            // ExtractFailed·PendingWriteFailed·HandoffFailed(D10 공통)와 앞으로 생길 종류.
            _ => PrepareFailedMessage,
        };

    /// <summary>거절 — 정리된 <c>respMessage</c> 그대로(계약 C8 — 한 줄·200자 정리값, 여러 줄 규칙은 바꾸지 않음).</summary>
    internal static string ForRejected(RtmsOutcome? outcome) =>
        string.IsNullOrWhiteSpace(outcome?.RespMessage) ? RejectedWithoutMessage(outcome?.RespCode) : outcome!.RespMessage!;
}
