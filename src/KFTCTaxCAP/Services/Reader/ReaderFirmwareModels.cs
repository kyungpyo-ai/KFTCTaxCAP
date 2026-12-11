using System;
using System.Collections.Generic;
using System.Linq;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary>
    /// 리더기 펌웨어 정보(`0D "CKMOD"` → `1D` 응답, docs/reader_update/PRD.md §2·§5.2, development_plan.md 계약 C2).
    /// 버전은 전부 문자열이다 — 리더기 버전 = F/W 버전 4자리(1D 인증식별번호 끝 4자리, PRD §9 #13 확정 2026-12-09).
    /// 프로그램 버전은 화면·서버 요청 어디에도 쓰지 않아 담지 않는다(P55-4 사용자 피드백 2026-12-09). WPF 타입을 참조하지 않는다.
    /// </summary>
    internal sealed class ReaderFirmwareInfo
    {
        /// <summary>모델코드 길이 — 리더기 고유번호(모델코드 3 + YYMM 4 + 일련 4) 앞 3자리(PRD §2 표).</summary>
        internal const int ModelCodeLength = 3;

        /// <param name="firmwareVersionRaw">리더기가 준 F/W 4자리 그대로(로그용, Phase 56 P56-2). 생략하면 <paramref name="firmwareVersion"/>과 같다.</param>
        internal ReaderFirmwareInfo(string modelName, string serialNumber, string firmwareVersion, bool supportsXmodem, string? firmwareVersionRaw = null)
        {
            ModelName = modelName ?? string.Empty;
            SerialNumber = serialNumber ?? string.Empty;
            FirmwareVersion = firmwareVersion ?? string.Empty;
            SupportsXmodem = supportsXmodem;
            FirmwareVersionRaw = firmwareVersionRaw ?? FirmwareVersion;
        }

        /// <summary>H/W 모델명(인증식별번호 앞 12자리에서 '#' 패딩을 뗀 값).</summary>
        internal string ModelName { get; }

        /// <summary>리더기 고유번호 11자리(모델코드 3 + YYMM 4 + 일련 4).</summary>
        internal string SerialNumber { get; }

        /// <summary>모델코드 = 고유번호 앞 3자리(계산은 여기 한 곳, 2026-12-09 사용자 확정). 화면에 보이지 않는다 — Phase 56 서버 요청 <c>model_code</c>용. 고유번호가 3자리보다 짧으면 있는 만큼.</summary>
        internal string ModelCode => SerialNumber.Length <= ModelCodeLength ? SerialNumber : SerialNumber.Substring(0, ModelCodeLength);

        /// <summary>F/W 버전 4자리 — 리더기 버전(비교 기준). **앱 값**(첫째 자리 영문 → <c>0</c>, 예 <c>K212</c>→<c>0212</c> — <c>Protocol.Reader.ReaderFirmwareVersion</c>).</summary>
        internal string FirmwareVersion { get; }

        /// <summary>리더기가 준 F/W 4자리 원래 값(예 <c>K212</c>). 로그용 — 화면·서버·비교에는 <see cref="FirmwareVersion"/>을 쓴다.</summary>
        internal string FirmwareVersionRaw { get; }

        /// <summary>`CKMOD` 설정 결과에 'X'가 있으면 true(PRD §2 "'X' 방식 판정").</summary>
        internal bool SupportsXmodem { get; }
    }

    /// <summary>서버 내역 한 버전(PRD §5.2 — 버전·요약·상세).</summary>
    internal sealed class ReaderFirmwareVersionEntry
    {
        internal ReaderFirmwareVersionEntry(string version, string? summary, string? detail)
        {
            Version = version ?? string.Empty;
            Summary = summary;
            Detail = detail;
        }

        internal string Version { get; }

        internal string? Summary { get; }

        internal string? Detail { get; }
    }

    /// <summary>서버 ①② 결과(계약 C2) — 최신 버전 문자열 + 내역(최신순).</summary>
    internal sealed class ReaderFirmwareVersions
    {
        internal ReaderFirmwareVersions(string latestVersion, IEnumerable<ReaderFirmwareVersionEntry> entriesNewestFirst)
        {
            LatestVersion = latestVersion ?? string.Empty;
            Entries = (entriesNewestFirst ?? Enumerable.Empty<ReaderFirmwareVersionEntry>()).ToArray();
        }

        internal string LatestVersion { get; }

        /// <summary>서버 내역 전부, 최신순(맨 앞 최신). 입력칸은 이 목록의 문자열과 일치해야 한다(PRD §5.2).</summary>
        internal IReadOnlyList<ReaderFirmwareVersionEntry> Entries { get; }
    }

    /// <summary>업데이트 진행 단계(계약 C3). 순서가 의미 있다 — <see cref="Transferring"/> 이상이면 취소 불가.</summary>
    internal enum ReaderFirmwareUpdateStage
    {
        Checking = 0,
        Downloading = 1,
        Transferring = 2,
        Verifying = 3,
    }

    /// <summary>진행 보고(계약 C3). 바이트를 모르면 <see cref="TotalBytes"/>가 null(흐르는 막대).</summary>
    internal sealed class ReaderFirmwareUpdateProgress
    {
        internal ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage stage, long? doneBytes = null, long? totalBytes = null)
        {
            Stage = stage;
            DoneBytes = doneBytes;
            TotalBytes = totalBytes;
        }

        internal ReaderFirmwareUpdateStage Stage { get; }

        internal long? DoneBytes { get; }

        internal long? TotalBytes { get; }

        /// <summary>취소할 수 있는 단계인가(확인·내려받기만, PRD §5.4).</summary>
        internal bool IsCancellable => Stage < ReaderFirmwareUpdateStage.Transferring;

        public override string ToString() =>
            $"{Stage}{(DoneBytes.HasValue ? $" {DoneBytes}/{(TotalBytes.HasValue ? TotalBytes.ToString() : "?")}" : string.Empty)}";
    }

    /// <summary>결과 종류(계약 C4). 문구 매핑은 ViewModel 쪽 메시지 클래스 한 곳(<c>ReaderUpdateMessages</c>).</summary>
    internal enum ReaderFirmwareUpdateOutcomeKind
    {
        Success,
        Cancelled,
        NotSupported,
        ReaderNoResponse,
        /// <summary>리더기 거절 — <see cref="ReaderFirmwareUpdateOutcome.ResponseCode"/>에 응답코드.</summary>
        ReaderRejected,
        /// <summary>서버 오류 — 코드·메시지.</summary>
        ServerError,
        DownloadFailed,
        /// <summary>내려받은 파일 크기·해시 불일치.</summary>
        VerifyMismatch,
        /// <summary>리더기 전송 실패 — <see cref="ReaderFirmwareUpdateOutcome.Detail"/>에 상세(로그용).</summary>
        TransferFailed,
        /// <summary>전송 뒤 리더기 버전이 목표와 다름.</summary>
        VersionMismatch,
        /// <summary>
        /// 전송은 끝났지만 재부팅 확인 시간(<see cref="ReaderRestartWait.DefaultTimeout"/>) 안에 리더기가 재부팅을 마친 것을 확인하지 못함(마지막이 무응답, PRD §4-7).
        /// 알림창 대신 업데이트 창의 오류 블록(다시 시도 = 같은 반복 조회)으로 보인다.
        /// </summary>
        RestartNoResponse,
        /// <summary>
        /// 키오스크 고유번호(④ <c>term_unique_no</c>)가 없어 업데이트를 시작하지 않음(계약 C21, 사용자 확정 2026-12-10 — 앱 업데이트처럼 막는다).
        /// 화면은 업데이트 명령 시작 때 먼저 막으므로 보통 오지 않는다(서비스의 방어선).
        /// </summary>
        NoKioskId,
    }

    /// <summary>결과(계약 C4) — 세 메서드가 같은 모양을 쓴다.</summary>
    internal sealed class ReaderFirmwareUpdateOutcome
    {
        private ReaderFirmwareUpdateOutcome(ReaderFirmwareUpdateOutcomeKind kind, string? responseCode, string? message, string? detail, bool isNetworkError = false)
        {
            Kind = kind;
            ResponseCode = responseCode;
            Message = message;
            Detail = detail;
            IsNetworkError = isNetworkError;
        }

        internal ReaderFirmwareUpdateOutcomeKind Kind { get; }

        internal bool IsSuccess => Kind == ReaderFirmwareUpdateOutcomeKind.Success;

        /// <summary>리더기 응답코드(거절) 또는 서버 응답코드(서버 오류). 없으면 null.</summary>
        internal string? ResponseCode { get; }

        /// <summary>서버 응답 메시지(서버 오류). 없으면 null.</summary>
        internal string? Message { get; }

        /// <summary>로그용 상세(화면 문구에 쓰지 않는다).</summary>
        internal string? Detail { get; }

        internal static ReaderFirmwareUpdateOutcome Success() => new(ReaderFirmwareUpdateOutcomeKind.Success, null, null, null);

        internal static ReaderFirmwareUpdateOutcome Of(ReaderFirmwareUpdateOutcomeKind kind, string? detail = null) => new(kind, null, null, detail);

        internal static ReaderFirmwareUpdateOutcome ReaderRejected(string responseCode, string? detail = null) =>
            new(ReaderFirmwareUpdateOutcomeKind.ReaderRejected, responseCode, null, detail);

        internal static ReaderFirmwareUpdateOutcome ServerError(string? code, string? message, string? detail = null) =>
            new(ReaderFirmwareUpdateOutcomeKind.ServerError, code, message, detail);

        /// <summary>
        /// 서버에 연결하지 못함(RTMS 시간 초과·연결 불가 — <c>RtmsOutcomeKind.Timeout</c>/<c>NetworkError</c>, 계약 C29). 종류는 그대로 두고(①② 버전 조회 =
        /// <see cref="ReaderFirmwareUpdateOutcomeKind.ServerError"/>, 업데이트 중 ①③ = <see cref="ReaderFirmwareUpdateOutcomeKind.DownloadFailed"/>)
        /// <see cref="IsNetworkError"/>만 켠다 — 화면은 앱 업데이트 창과 같은 연결 실패 문구를 보인다.
        /// </summary>
        internal static ReaderFirmwareUpdateOutcome NetworkFailure(ReaderFirmwareUpdateOutcomeKind kind, string? detail = null) =>
            new(kind, null, null, detail, isNetworkError: true);

        /// <summary>서버에 연결하지 못한 실패(시간 초과·연결 불가, 계약 C29). 서버 거절·형식 오류는 false.</summary>
        internal bool IsNetworkError { get; }

        public override string ToString() =>
            Kind + (IsNetworkError ? " 연결 실패" : string.Empty) + (ResponseCode is null ? string.Empty : $" code={ResponseCode}") + (Detail is null ? string.Empty : $" ({Detail})");
    }

    /// <summary>`CKMOD` 결과(계약 C1). 성공이면 <see cref="Info"/>가 있다 — 'X' 미지원도 성공(정보는 있음, <see cref="ReaderFirmwareInfo.SupportsXmodem"/> false).</summary>
    internal sealed class ReaderFirmwareInfoResult
    {
        internal ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome outcome, ReaderFirmwareInfo? info)
        {
            Outcome = outcome ?? throw new ArgumentNullException(nameof(outcome));
            Info = info;
        }

        internal ReaderFirmwareUpdateOutcome Outcome { get; }

        internal ReaderFirmwareInfo? Info { get; }
    }

    /// <summary>서버 ①② 결과(계약 C1).</summary>
    internal sealed class ReaderFirmwareVersionsResult
    {
        internal ReaderFirmwareVersionsResult(ReaderFirmwareUpdateOutcome outcome, ReaderFirmwareVersions? versions)
        {
            Outcome = outcome ?? throw new ArgumentNullException(nameof(outcome));
            Versions = versions;
        }

        internal ReaderFirmwareUpdateOutcome Outcome { get; }

        internal ReaderFirmwareVersions? Versions { get; }
    }

    /// <summary>업데이트 결과(계약 C1). 성공이면 <see cref="NewFirmwareVersion"/>에 확인된 새 F/W 버전.</summary>
    internal sealed class ReaderFirmwareUpdateResult
    {
        internal ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome outcome, string? newFirmwareVersion = null)
        {
            Outcome = outcome ?? throw new ArgumentNullException(nameof(outcome));
            NewFirmwareVersion = newFirmwareVersion;
        }

        internal ReaderFirmwareUpdateOutcome Outcome { get; }

        internal string? NewFirmwareVersion { get; }
    }
}
