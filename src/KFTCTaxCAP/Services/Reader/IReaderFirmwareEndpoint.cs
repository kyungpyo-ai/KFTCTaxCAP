using System;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Interop;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary>
    /// 리더기 펌웨어 업데이트가 리더기 한 대에 필요로 하는 것 전부(docs/reader_update/development_plan.md 계약 C12). 업데이트 서비스(P56-4)가
    /// DLL·<see cref="ReaderService"/>를 직접 모르게 하는 경계 — 운영 구현은 <see cref="ReaderFirmwareEndpoint"/>(얇은 어댑터),
    /// 하네스용 가짜는 <c>Services/Diagnostics/FakeReaderFirmwareEndpoint</c>.
    ///
    /// <para>실패는 예외가 아니라 결과 종류로 돌려준다. 단 <see cref="CheckModeAsync"/>·<see cref="ReadFirmwareVersionAsync"/>는 취소 토큰을 당기면
    /// <see cref="OperationCanceledException"/>을 던진다(이미 보낸 리더기 명령은 뒤에서 끝나고 결과는 버려진다). <see cref="TransferAsync"/>는
    /// 취소를 받지 않는다(전송 중 취소 미사용 — PRD §3.6).</para>
    /// </summary>
    internal interface IReaderFirmwareEndpoint
    {
        /// <summary>`0D "CKMOD"` → `1D`. 정보(XMODEM 지원 여부 포함) / 거절(응답코드) / 무응답 / 통신 오류.</summary>
        Task<ReaderCheckModeResult> CheckModeAsync(CancellationToken ct);

        /// <summary>`0x61` → `0x71` F/W 버전. 버전 / 응답코드 실패 / <b>TIMEOUT</b>(재부팅 판정용 — 별도 종류) / 통신 오류.</summary>
        Task<ReaderVersionReadResult> ReadFirmwareVersionAsync(CancellationToken ct);

        /// <summary>
        /// 펌웨어 XMODEM 전송(DLL `Reader_FirmwareUpdateXmodem`) → DLL 반환값·outDetail 원시값 + 이름. 해석(PRD §3.6 표)은 서비스가 한다.
        /// 진행률은 <paramref name="progress"/>로 (보낸 바이트, 전체) — 0으로 시작해 전체로 끝난다. 반환까지 <paramref name="firmware"/>를 지우지 않는다.
        /// </summary>
        Task<ReaderTransferResult> TransferAsync(byte[] firmware, IProgress<(int sent, int total)>? progress);
    }

    /// <summary><see cref="IReaderFirmwareEndpoint.CheckModeAsync"/> 결과 종류.</summary>
    internal enum ReaderCheckModeKind
    {
        /// <summary>정상 응답 — <see cref="ReaderCheckModeResult.Info"/> 있음(XMODEM 미지원이어도 여기, <c>Info.SupportsXmodem</c> false).</summary>
        Info,

        /// <summary>리더기가 응답코드로 거절(2바이트 응답) — <see cref="ReaderCheckModeResult.ResponseCode"/>.</summary>
        Rejected,

        /// <summary>응답 없음(DLL <c>READER_EVENT_TIMEOUT</c> 또는 앱 대기 시간 초과).</summary>
        NoResponse,

        /// <summary>DLL 호출 실패(포트 미개방·BUSY 등)·통신 오류(LRC·수신 오류·NAK)·응답 형식 오류.</summary>
        CommunicationError,
    }

    internal sealed class ReaderCheckModeResult
    {
        private ReaderCheckModeResult(ReaderCheckModeKind kind, ReaderFirmwareInfo? info, string? responseCode, string detail)
        {
            Kind = kind;
            Info = info;
            ResponseCode = responseCode;
            Detail = detail ?? string.Empty;
        }

        internal ReaderCheckModeKind Kind { get; }

        /// <summary><see cref="ReaderCheckModeKind.Info"/>일 때만. <c>FirmwareVersion</c> = 앱 값, <c>FirmwareVersionRaw</c> = 리더기 원래 값.</summary>
        internal ReaderFirmwareInfo? Info { get; }

        /// <summary><see cref="ReaderCheckModeKind.Rejected"/>일 때 리더기 응답코드(2자리).</summary>
        internal string? ResponseCode { get; }

        /// <summary>로그용 상세(DLL 반환값 이름·이벤트 이름·파싱 실패 사유 등).</summary>
        internal string Detail { get; }

        internal static ReaderCheckModeResult FromInfo(ReaderFirmwareInfo info) => new(ReaderCheckModeKind.Info, info ?? throw new ArgumentNullException(nameof(info)), null, string.Empty);

        internal static ReaderCheckModeResult Rejected(string responseCode, string detail = "") => new(ReaderCheckModeKind.Rejected, null, responseCode, detail);

        internal static ReaderCheckModeResult NoResponse(string detail) => new(ReaderCheckModeKind.NoResponse, null, null, detail);

        internal static ReaderCheckModeResult CommunicationError(string detail) => new(ReaderCheckModeKind.CommunicationError, null, null, detail);

        public override string ToString() => Kind switch
        {
            ReaderCheckModeKind.Info => $"Info model={Info!.ModelName} serial={Info.SerialNumber} fw={Info.FirmwareVersion}(raw {Info.FirmwareVersionRaw}) xmodem={Info.SupportsXmodem}",
            ReaderCheckModeKind.Rejected => $"Rejected code={ResponseCode}",
            _ => $"{Kind} ({Detail})",
        };
    }

    /// <summary><see cref="IReaderFirmwareEndpoint.ReadFirmwareVersionAsync"/> 결과 종류.</summary>
    internal enum ReaderVersionReadKind
    {
        /// <summary>응답코드 성공(<c>00</c>/<c>08</c> — 기존 상태체크 판정과 같음) + 버전 형식 정상.</summary>
        Version,

        /// <summary>응답은 왔지만 응답코드가 성공 값이 아님. [71]은 응답코드와 무관하게 인증식별번호가 오므로 버전을 읽을 수 있으면 함께 담는다.</summary>
        ResponseCodeFailure,

        /// <summary>응답 없음 — DLL <c>READER_EVENT_TIMEOUT</c> 또는 앱 대기 시간 초과. 재부팅 판정(PRD §4-7)이 이 종류를 따로 센다.</summary>
        Timeout,

        /// <summary>DLL 호출 실패(포트 미개방·BUSY 등)·통신 오류·응답 형식 오류(길이).</summary>
        CommunicationError,

        /// <summary>
        /// 응답은 왔는데(응답코드 성공) F/W 버전 문자열이 규칙 밖(숫자 4자리로 못 바꿈) — 원래 값은 <see cref="ReaderVersionReadResult.FirmwareVersionRaw"/>.
        /// 재부팅 판정에서는 판정 보류(완료도 무응답도 아님), 전송 직전 0x61이면 전송하지 않는다(계약 C23, PRD §4-7, CP2 L-3).
        /// </summary>
        VersionFormatInvalid,
    }

    internal sealed class ReaderVersionReadResult
    {
        private ReaderVersionReadResult(ReaderVersionReadKind kind, string? firmwareVersion, string? firmwareVersionRaw, string? responseCode, string detail)
        {
            Kind = kind;
            FirmwareVersion = firmwareVersion;
            FirmwareVersionRaw = firmwareVersionRaw;
            ResponseCode = responseCode;
            Detail = detail ?? string.Empty;
        }

        internal ReaderVersionReadKind Kind { get; }

        /// <summary>앱 값(첫째 자리 영문 → <c>0</c>). <see cref="ReaderVersionReadKind.Version"/>이면 항상 있고, <see cref="ReaderVersionReadKind.ResponseCodeFailure"/>면 읽을 수 있을 때만.</summary>
        internal string? FirmwareVersion { get; }

        /// <summary>리더기가 준 원래 값(로그용).</summary>
        internal string? FirmwareVersionRaw { get; }

        /// <summary>응답이 왔을 때 응답코드.</summary>
        internal string? ResponseCode { get; }

        internal string Detail { get; }

        internal static ReaderVersionReadResult Version(string firmwareVersion, string firmwareVersionRaw, string responseCode) =>
            new(ReaderVersionReadKind.Version, firmwareVersion, firmwareVersionRaw, responseCode, string.Empty);

        internal static ReaderVersionReadResult ResponseCodeFailure(string responseCode, string? firmwareVersion, string? firmwareVersionRaw) =>
            new(ReaderVersionReadKind.ResponseCodeFailure, firmwareVersion, firmwareVersionRaw, responseCode, string.Empty);

        internal static ReaderVersionReadResult VersionFormatInvalid(string responseCode, string? firmwareVersionRaw) =>
            new(ReaderVersionReadKind.VersionFormatInvalid, null, firmwareVersionRaw, responseCode, string.Empty);

        internal static ReaderVersionReadResult Timeout(string detail) => new(ReaderVersionReadKind.Timeout, null, null, null, detail);

        internal static ReaderVersionReadResult CommunicationError(string detail) => new(ReaderVersionReadKind.CommunicationError, null, null, null, detail);

        public override string ToString() => Kind switch
        {
            ReaderVersionReadKind.Version => $"Version {FirmwareVersion}(raw {FirmwareVersionRaw})",
            ReaderVersionReadKind.ResponseCodeFailure => $"ResponseCodeFailure code={ResponseCode} fw={FirmwareVersion ?? "-"}",
            ReaderVersionReadKind.VersionFormatInvalid => $"VersionFormatInvalid code={ResponseCode} 원래 값 '{FirmwareVersionRaw ?? string.Empty}'(규칙 밖 — 판정 보류)",
            _ => $"{Kind} ({Detail})",
        };
    }

    /// <summary>
    /// <see cref="ReaderTransferResult.ReturnCode"/> 비교용 상수 — 서비스가 Interop(<c>ReaderResult</c>)를 직접 참조하지 않게(값은 ReaderSerial.h·오류코드정의서.md §3.10).
    /// 여기 없는 값(시작 전 거절: -1001·-1003·-1004·-1005·-1103·-1105·-1600 등)은 PRD §3.6대로 <c>TransferFailed</c>로 묶고 이름은 로그에만.
    /// </summary>
    internal static class ReaderTransferReturnCodes
    {
        internal const int Ok = (int)ReaderResult.READER_OK;                                     // 0 → 재부팅 확인
        internal const int ModeRejected = (int)ReaderResult.READER_ERR_FW_MODE_REJECTED;         // -1700 → ReaderRejected(outDetail)
        internal const int TransferFailed = (int)ReaderResult.READER_ERR_FW_TRANSFER_FAILED;     // -1701 → TransferFailed(알림)
        internal const int ResultUnconfirmed = (int)ReaderResult.READER_ERR_FW_RESULT_UNCONFIRMED; // -1702 → 재부팅 확인으로 진행
        internal const int UserCancelled = (int)ReaderResult.READER_ERR_FW_USER_CANCELLED;       // -1703 → Cancelled(방어)
    }

    /// <summary><see cref="IReaderFirmwareEndpoint.TransferAsync"/> 결과 — DLL 원시값. 해석은 서비스(PRD §3.6 표).</summary>
    internal sealed class ReaderTransferResult
    {
        internal ReaderTransferResult(int returnCode, int detail, TimeSpan elapsed)
        {
            ReturnCode = returnCode;
            Detail = detail;
            Elapsed = elapsed;
        }

        /// <summary>DLL 반환값(0 = <c>READER_OK</c>, -1700~-1703, 시작 전 거절 코드 등).</summary>
        internal int ReturnCode { get; }

        /// <summary>반환값 이름(로그용, 예 <c>READER_ERR_FW_TRANSFER_FAILED</c>).</summary>
        internal string ReturnName => ReaderNames.ReaderResultToString(ReturnCode);

        /// <summary>DLL outDetail — -1700이면 1D 응답코드(숫자 아니면 -1), 그 외 0.</summary>
        internal int Detail { get; }

        internal TimeSpan Elapsed { get; }

        public override string ToString() => $"{ReturnCode}({ReturnName}) outDetail={Detail} {Elapsed.TotalSeconds:0.0}s";
    }
}
