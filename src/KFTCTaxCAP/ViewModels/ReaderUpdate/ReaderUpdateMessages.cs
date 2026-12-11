using KFTCTaxCAP.Services.Reader;
using KFTCTaxCAP.ViewModels.Alerts;

namespace KFTCTaxCAP.ViewModels.ReaderUpdate;

/// <summary>
/// 리더기 펌웨어 업데이트(업데이트 창·진행 카드·알림창) 문구 한 곳(docs/reader_update/PRD.md §5.2~§5.5, development_plan.md 계약 C4).
/// 결과 종류(<see cref="ReaderFirmwareUpdateOutcomeKind"/>) → 문구 매핑은 <see cref="ForOutcome"/> 하나다. 알림창 문구는 "첫 줄 = 제목, 나머지 = 본문"
/// (5차 <see cref="Alerts.AlertTextSplitter"/>). 문구·줄 나눔은 Phase 55 P55-4 실화면에서 확정한다(PRD §5.6). WPF 타입을 참조하지 않는다.
/// </summary>
public static class ReaderUpdateMessages
{
    /// <summary>버전 앞 접두(칩·문구). "Ver"를 붙일지는 실화면에서 정한다(development_plan.md 위험 — 바꾸려면 이 값 하나만).</summary>
    public const string VersionPrefix = "";

    internal static string FormatVersion(string? version) => string.IsNullOrEmpty(version) ? "—" : VersionPrefix + version;

    // ===================== 창 머리 =====================

    internal static string WindowTitle(int readerNumber) => $"리더기 {readerNumber} 펌웨어 업데이트";

    /// <summary>머리 부제 — "포트 COM 03"(PRD §5.2).</summary>
    internal static string Subtitle(string portLabel) => $"포트 {portLabel}";

    // ===================== 상태 블록 =====================

    public const string UpToDateTitle = "최신 펌웨어를 사용 중입니다";

    internal static string UpToDateDetail(string latest) => $"{FormatVersion(latest)} · 업데이트할 새 버전이 없습니다.";

    public const string NotSupportedTitle = "이 리더기는 펌웨어 업데이트를 지원하지 않습니다";
    public const string NotSupportedBody = "XMODEM 방식 업데이트를 지원하는 리더기만 업데이트할 수 있습니다.";

    // 아래 리더기 오류 문구는 업데이트 성공 뒤 재조회의 리더기 재확인 실패(창 안 오류 블록)와 창을 열기 전 리더기 확인 실패 알림창이 함께 쓴다.
    public const string ReaderErrorTitle = "리더기 정보를 가져오지 못했습니다";
    public const string ReaderNoResponseBody = "리더기가 응답하지 않습니다.";
    public const string ReaderErrorHint = "리더기 연결 상태를 확인한 뒤 다시 시도해 주세요.";
    public const string ReaderCodeLabel = "리더기 응답: ";

    // 업데이트는 끝났지만 재부팅 대기(2초 간격·최대 60초) 안에 리더기가 응답하지 않음 — 창 안 오류 블록(2026-12-10 사용자 확정).
    public const string RestartNoResponseTitle = "업데이트는 완료됐지만 리더기 응답이 없습니다";
    public const string RestartNoResponseBody = "새 펌웨어 버전을 확인하지 못했습니다.";

    public const string ServerErrorTitle = "버전 정보를 가져오지 못했습니다";
    public const string ServerCodeLabel = "서버 응답: ";
    public const string ServerErrorHint = "잠시 후 다시 시도해 주세요.";
    public const string ServerErrorWithoutMessage = "서버가 요청을 처리하지 못했습니다.";

    // 서버 연결 실패(시간 초과·연결 불가 — 계약 C29, Phase 58 실기 F1). 앱 업데이트 창과 같은 문구라 문자열을 새로 쓰지 않고 참조한다.
    // 창 안 오류 블록: 제목은 ServerErrorTitle 그대로, 본문·안내 두 줄. 알림창: 첫 줄 제목 + 이 문구.
    public const string NetworkErrorBody = Update.UpdateMessages.NetworkErrorTitleLine;
    public const string NetworkErrorHint = Update.UpdateMessages.NetworkErrorHintLine;
    public const string NetworkErrorMessage = Update.UpdateMessages.NetworkErrorMessage;

    /// <summary>③(업데이트 중 ①③) 실패 알림 제목 — 서버 거절과 연결 실패가 같은 제목을 쓴다.</summary>
    public const string DownloadServerFailedTitle = "펌웨어를 받지 못했습니다";

    /// <summary>업데이트 중 ①③ 연결 실패 알림(Error, 계약 C29) — 제목 + 앱 업데이트와 같은 연결 실패 문구. 줄 폭은 <c>--alert-dialog-test self</c>.</summary>
    public const string DownloadNetworkErrorAlert = DownloadServerFailedTitle + "\n" + NetworkErrorMessage;

    // ===================== 입력칸 =====================

    public const string UpToDateInputHint = "비워 두면 업데이트하지 않습니다";
    public const string UpToDateInputSectionNote = "이전 버전으로 되돌릴 때만 입력";

    public const string InputEmpty = "업데이트할 버전을 입력해 주세요.";
    public const string InputInvalidFormat = "버전 형식이 올바르지 않습니다. 예) 1008 (숫자 4자리)";
    public const string InputSameAsCurrent = "현재 리더기 펌웨어 버전입니다.";

    internal static string InputAboveLatest(string latest) => $"최신 버전({FormatVersion(latest)})보다 높은 버전은 입력할 수 없습니다.";

    internal static string InputDowngrade(string current) =>
        $"현재({FormatVersion(current)})보다 이전 버전입니다. 업데이트를 누르면 한 번 더 확인합니다.";

    internal static string InputLatest(string latest) => $"최신 버전({FormatVersion(latest)})으로 업데이트합니다.";

    internal static string InputUpgrade(string target, string latest) =>
        $"{FormatVersion(target)}{Particle(target)} 업데이트합니다. 최신 버전은 {FormatVersion(latest)}입니다.";

    /// <summary>
    /// 버전 뒤 조사 — 끝 숫자의 한국어 읽기 받침으로 고른다(앱 업데이트 <c>UpdateMessages.EuroParticle</c>과 같은 규칙: 0 영·3 삼·6 육 → "으로",
    /// 그 밖 숫자 → "로"). 끝이 숫자가 아니면(형식 미정) "(으)로".
    /// </summary>
    internal static string Particle(string? version)
    {
        if (string.IsNullOrEmpty(version))
            return "(으)로";
        char last = version![version.Length - 1];
        if (last is '0' or '3' or '6')
            return "으로";
        return char.IsDigit(last) ? "로" : "(으)로";
    }

    // ===================== 확인창 (PRD §5.3 — 한 번만) =====================

    internal const string ConfirmBody = "업데이트하는 동안 리더기 케이블과\n전원을 분리하지 마세요.";

    internal static string ConfirmQuestion(int readerNumber, string target, bool isDowngrade) =>
        (isDowngrade
            ? $"리더기 {readerNumber} 펌웨어를\n이전 버전({FormatVersion(target)})으로 되돌립니다."
            : $"리더기 {readerNumber} 펌웨어를\n{FormatVersion(target)}{Particle(target)} 업데이트합니다.")
        + "\n" + ConfirmBody;

    // ===================== 진행 카드 (PRD §5.4) =====================

    public const string ProgressTitle = "리더기 펌웨어를 업데이트하고 있습니다";
    public const string ProgressFooter = "리더기 케이블과 전원을 분리하지 마세요.";

    /// <summary>리더기 전송 단계에서만 아래 안내 둘째 줄로 보인다(PRD §5.4, 사용자 확정 2026-12-10 — 경과 시간 표시는 넣지 않음, 계약 C18).</summary>
    public const string TransferDurationHint = "펌웨어 크기에 따라 약 30초~4분 걸립니다";
    public const string CaptionChecking = "업데이트를 준비하는 중";
    public const string CaptionDownloading = "펌웨어 파일을 내려받는 중";
    public const string CaptionTransferring = "리더기로 펌웨어를 보내는 중";
    public const string CaptionVerifying = "리더기 버전을 확인하는 중";
    public const string CaptionCancelling = "취소하는 중";
    public const string CancelButton = "취소";

    internal static string ProgressSubtitle(int readerNumber, string current, string target) =>
        $"리더기 {readerNumber} · {FormatVersion(current)} → {FormatVersion(target)}";

    // ===================== 결과 알림창 (PRD §5.5) =====================

    // 성공 알림(PRD §5.5 "성공:", 계약 C26, 사용자 확정 2026-12-11) — 제목 + 공용 알림창 정보 줄 3개(모델 / 이전 버전 / 현재 버전).
    // "리더기 N"은 넣지 않는다. 하향이면 현재 버전 옆에 주황 보조 문구.
    public const string SuccessTitle = "리더기 펌웨어 업데이트 완료";
    public const string SuccessModelLabel = "모델";
    public const string SuccessPreviousVersionLabel = "이전 버전";
    public const string SuccessCurrentVersionLabel = "현재 버전";
    public const string SuccessDowngradeNote = "(이전 버전으로 되돌림)";

    /// <param name="modelName">H/W 모델명(업데이트 창 "리더기 정보" 카드와 같은 값). 비었으면 "—".</param>
    /// <param name="previousVersion">업데이트 전 F/W 버전.</param>
    /// <param name="newVersion">업데이트 뒤 리더기가 알려 준 F/W 버전.</param>
    /// <param name="isDowngrade">이전 버전으로 되돌렸으면 true — 현재 버전 옆에 <see cref="SuccessDowngradeNote"/>(경고 색).</param>
    internal static AlertMessage SuccessAlert(string? modelName, string? previousVersion, string? newVersion, bool isDowngrade) =>
        new(AlertKind.Success, SuccessTitle, new[]
        {
            new AlertInfoRow(SuccessModelLabel, string.IsNullOrWhiteSpace(modelName) ? "—" : modelName!.Trim()),
            new AlertInfoRow(SuccessPreviousVersionLabel, FormatVersion(previousVersion)),
            isDowngrade
                ? new AlertInfoRow(SuccessCurrentVersionLabel, FormatVersion(newVersion), SuccessDowngradeNote, AlertInfoNoteKind.Warning)
                : new AlertInfoRow(SuccessCurrentVersionLabel, FormatVersion(newVersion)),
        });

    /// <summary>
    /// 펌웨어 전송 중 트레이 "종료"(Warning — PRD §4-7 전송 중 앱 종료, 계약 C20 ①). 종료하지 않는다. 줄 폭은 5차 자동 검증(<c>--alert-dialog-test self</c>).
    /// </summary>
    public const string ExitBlockedDuringTransferMessage = "리더기 펌웨어를 업데이트하는 중입니다\n끝난 뒤 종료해 주세요.";

    /// <summary>포트 "미사용"(PRD §5.1 — 업데이트 창을 열지 않음).</summary>
    public const string PortUnusedMessage = "리더기 포트가 설정되지 않았습니다.\n포트를 선택한 뒤 다시 시도해 주세요.";

    // ===================== 창을 열기 전 리더기 확인(PRD §5.1, 2026-12-09) — 실패하면 창 대신 알림창 =====================

    /// <summary>
    /// XMODEM 미지원(Warning). 요청 문구 "이 리더기는 펌웨어 업데이트를 지원하지 않습니다."를 제목 한 줄에 두면 알림창 폭(제목 한 줄, 넘치면 잘림)을 넘어
    /// 잘려서(2026-12-09 갤러리 확인), 제목을 줄이고 "이 리더기는"을 본문으로 내렸다. 둘째 줄은 창 안 미지원 블록에 있던 본문.
    /// </summary>
    public const string NotSupportedAlert = "펌웨어 업데이트를 지원하지 않습니다\n이 리더기는 XMODEM 방식 업데이트를\n지원하지 않습니다.";

    /// <summary>리더기 응답 없음·그 밖의 확인 실패(Error) — 창 안 리더기 오류 블록과 같은 문구. 리더기가 거절하면 응답코드를 붙인다.</summary>
    internal static string ReaderCheckFailedAlert(ReaderFirmwareUpdateOutcome outcome) =>
        ReaderErrorTitle + "\n"
        + (outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ReaderRejected ? $"리더기가 거절했습니다(응답코드 {Code(outcome.ResponseCode)})." : ReaderNoResponseBody)
        + "\n리더기 연결 상태를 확인한 뒤\n다시 시도해 주세요.";

    internal const string RecoveryHint = "리더기 전원을 껐다 켠 뒤\n다시 시도해 주세요.";

    /// <summary>
    /// 결과 → 알림창 문구(계약 C4 — 매핑은 여기 한 곳). 성공·취소는 null(성공은 <see cref="SuccessAlert"/>, 취소는 알림 없음 — PRD §5.5).
    /// 판정은 <see cref="ReaderFirmwareUpdateOutcome.Kind"/>로만 한다.
    /// </summary>
    internal static string? ForOutcome(ReaderFirmwareUpdateOutcome outcome) =>
        outcome.Kind switch
        {
            // 서버 연결 실패(시간 초과·연결 불가, 계약 C29) — 앱 업데이트와 같은 문구. 서버 거절·형식 오류는 아래 그대로.
            ReaderFirmwareUpdateOutcomeKind.ServerError or ReaderFirmwareUpdateOutcomeKind.DownloadFailed when outcome.IsNetworkError => DownloadNetworkErrorAlert,
            ReaderFirmwareUpdateOutcomeKind.Success => null,
            ReaderFirmwareUpdateOutcomeKind.Cancelled => null,
            ReaderFirmwareUpdateOutcomeKind.RestartNoResponse => null, // 알림창 없이 창 안 오류 블록(업데이트 창 ViewModel)
            ReaderFirmwareUpdateOutcomeKind.NotSupported => "펌웨어를 업데이트할 수 없습니다\n이 리더기는 XMODEM 업데이트를\n지원하지 않습니다.",
            ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse => "리더기가 응답하지 않습니다\n리더기 연결 상태를 확인한 뒤\n다시 시도해 주세요.",
            ReaderFirmwareUpdateOutcomeKind.ReaderRejected => $"리더기가 업데이트를 거절했습니다\n(응답코드 {Code(outcome.ResponseCode)})",
            ReaderFirmwareUpdateOutcomeKind.ServerError =>
                DownloadServerFailedTitle + "\n"
                + (string.IsNullOrWhiteSpace(outcome.Message) ? ServerErrorWithoutMessage : outcome.Message!.Trim())
                + $"\n(응답코드 {Code(outcome.ResponseCode)})",
            ReaderFirmwareUpdateOutcomeKind.DownloadFailed => "펌웨어 파일을 내려받지 못했습니다\n네트워크 상태를 확인한 뒤\n다시 시도해 주세요.",
            ReaderFirmwareUpdateOutcomeKind.VerifyMismatch => "내려받은 파일이 올바르지 않습니다\n잠시 후 다시 시도해 주세요.",
            ReaderFirmwareUpdateOutcomeKind.TransferFailed => "리더기로 펌웨어를 보내지 못했습니다\n" + RecoveryHint,
            ReaderFirmwareUpdateOutcomeKind.VersionMismatch => "업데이트 뒤 버전이 맞지 않습니다\n" + RecoveryHint,
            // 키오스크 고유번호 없음(계약 C21) — 앱 업데이트와 같은 문구(새 문구 없음).
            ReaderFirmwareUpdateOutcomeKind.NoKioskId => Update.UpdateMessages.NoKioskIdMessage,
            _ => "펌웨어를 업데이트하지 못했습니다\n잠시 후 다시 시도해 주세요.",
        };

    private static string Code(string? code) => string.IsNullOrEmpty(code) ? "-" : code!;
}
