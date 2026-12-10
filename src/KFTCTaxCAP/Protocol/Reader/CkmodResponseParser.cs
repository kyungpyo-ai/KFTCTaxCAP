using System.Text;

namespace KFTCTaxCAP.Protocol.Reader
{
    /// <summary>`CKMOD` 응답(0x1D) 파싱 결과의 종류.</summary>
    internal enum CkmodResponseKind
    {
        /// <summary>응답코드 <c>00</c> + 42바이트 — 정보 있음(XMODEM 미지원도 여기, <see cref="CkmodResponseResult.SupportsXmodem"/> false).</summary>
        Ok,

        /// <summary>응답코드가 <c>00</c>이 아님 — 리더기 거절. <see cref="CkmodResponseResult.ResponseCode"/>에 그 코드.</summary>
        Rejected,

        /// <summary>길이·문자·버전 형식이 SPEC과 다름.</summary>
        ParseFailed,
    }

    /// <summary>`CKMOD` 응답(0x1D) 파싱 결과. 하드웨어 데이터는 언제든 깨질 수 있어 예외 대신 결과 값으로 표현한다(StatusResponseParser 관례).</summary>
    internal sealed class CkmodResponseResult
    {
        private CkmodResponseResult(CkmodResponseKind kind, string responseCode, string readerAuthId, string modelName,
            string firmwareVersionRaw, string firmwareVersion, string serialNumber, string programType, string programVersion,
            string settingResult, string failReason)
        {
            Kind = kind;
            ResponseCode = responseCode;
            ReaderAuthId = readerAuthId;
            ModelName = modelName;
            FirmwareVersionRaw = firmwareVersionRaw;
            FirmwareVersion = firmwareVersion;
            SerialNumber = serialNumber;
            ProgramType = programType;
            ProgramVersion = programVersion;
            SettingResult = settingResult;
            FailReason = failReason;
        }

        internal CkmodResponseKind Kind { get; }

        internal string ResponseCode { get; }

        /// <summary>인증 식별 번호 16자리 원문.</summary>
        internal string ReaderAuthId { get; }

        /// <summary>H/W 모델명('#' 왼쪽 패딩 제거).</summary>
        internal string ModelName { get; }

        /// <summary>리더기가 준 F/W 4자리 그대로(로그용, 예 <c>K212</c>).</summary>
        internal string FirmwareVersionRaw { get; }

        /// <summary>앱 값 — 첫째 자리 영문 → <c>0</c>(예 <c>0212</c>, <see cref="ReaderFirmwareVersion"/>).</summary>
        internal string FirmwareVersion { get; }

        /// <summary>리더기 고유번호 11자리(모델코드 3 + YYMM 4 + 일련 4).</summary>
        internal string SerialNumber { get; }

        internal string ProgramType { get; }

        internal string ProgramVersion { get; }

        /// <summary>설정 결과 5자리 원문(예 <c>"X    "</c>, <c>"XD   "</c>, 공백 5).</summary>
        internal string SettingResult { get; }

        /// <summary>설정 결과에 'X'가 있으면 XMODEM 지원(PRD §2 "'X' 방식 판정").</summary>
        internal bool SupportsXmodem => Kind == CkmodResponseKind.Ok && SettingResult.IndexOf('X') >= 0;

        /// <summary>파싱 실패 사유(로그용).</summary>
        internal string FailReason { get; }

        internal static CkmodResponseResult Failed(string reason, string responseCode = "", string firmwareVersionRaw = "") =>
            new(CkmodResponseKind.ParseFailed, responseCode, string.Empty, string.Empty, firmwareVersionRaw, string.Empty,
                string.Empty, string.Empty, string.Empty, string.Empty, reason);

        internal static CkmodResponseResult Rejected(string responseCode) =>
            new(CkmodResponseKind.Rejected, responseCode, string.Empty, string.Empty, string.Empty, string.Empty,
                string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);

        internal static CkmodResponseResult Ok(string responseCode, string readerAuthId, string modelName, string firmwareVersionRaw,
            string firmwareVersion, string serialNumber, string programType, string programVersion, string settingResult) =>
            new(CkmodResponseKind.Ok, responseCode, readerAuthId, modelName, firmwareVersionRaw, firmwareVersion, serialNumber,
                programType, programVersion, settingResult, string.Empty);
    }

    /// <summary>
    /// `CKMOD` 응답(0x1D) 파서(docs/reader_update/development_plan.md 계약 C10). 필드 출처(reader-pinpad-spec-expert 확인 2026-12-10):
    /// `암호화리더기설계서_20250122.pdf` §3.36 `[1D]` 표(PDF p.85, 문서 p.80) — 응답 코드 X(2) @0, 리더기 인증 식별 번호 X(16) @2,
    /// 리더기 고유번호 X(11) @18, 프로그램 종류 X(4) @29, 프로그램 버전 X(4) @33, 설정 결과 X(5) @37 = 42바이트.
    /// 거절: 공통 사항 2(PDF p.15) — 응답코드가 <c>00</c>이 아니면 응답코드 2바이트만 온다([71]만 예외, [1D]는 예외 아님).
    ///
    /// <para>판정: 2바이트 + 코드≠<c>00</c> → <see cref="CkmodResponseKind.Rejected"/>. 42바이트 + 코드=<c>00</c> → 필드 검사 뒤 <see cref="CkmodResponseKind.Ok"/>.
    /// 42바이트인데 코드≠<c>00</c>(SPEC엔 없는 모양)도 응답코드를 살려 <see cref="CkmodResponseKind.Rejected"/>로 본다 — 리더기가 거절한 사실이 더 중요하다.
    /// 그 밖 길이(코드 <c>00</c>인 2바이트 포함)·비-ASCII·F/W 버전 변환 실패는 <see cref="CkmodResponseKind.ParseFailed"/>.</para>
    /// </summary>
    internal static class CkmodResponseParser
    {
        internal const int ResponseCodeLength = 2;
        internal const int SerialNumberLength = 11;
        internal const int ProgramTypeLength = 4;
        internal const int ProgramVersionLength = 4;
        internal const int SettingResultLength = 5;

        internal const int AuthIdOffset = ResponseCodeLength;                                       // 2
        internal const int SerialNumberOffset = AuthIdOffset + ReaderFirmwareVersion.AuthIdLength;   // 18
        internal const int ProgramTypeOffset = SerialNumberOffset + SerialNumberLength;             // 29
        internal const int ProgramVersionOffset = ProgramTypeOffset + ProgramTypeLength;            // 33
        internal const int SettingResultOffset = ProgramVersionOffset + ProgramVersionLength;       // 37
        internal const int TotalLength = SettingResultOffset + SettingResultLength;                 // 42

        internal const string SuccessCode = "00";

        internal static CkmodResponseResult Parse(byte[]? data)
        {
            if (data is null || data.Length < ResponseCodeLength)
                return CkmodResponseResult.Failed($"길이 {data?.Length ?? 0}(2 미만)");
            if (ContainsNonAscii(data))
                return CkmodResponseResult.Failed("비-ASCII 바이트");

            string code = Encoding.ASCII.GetString(data, 0, ResponseCodeLength);
            if (code != SuccessCode)
            {
                if (data.Length == ResponseCodeLength || data.Length == TotalLength)
                    return CkmodResponseResult.Rejected(code);
                return CkmodResponseResult.Failed($"거절 응답 길이 {data.Length}(2 아님)", code);
            }

            if (data.Length != TotalLength)
                return CkmodResponseResult.Failed($"정상 응답 길이 {data.Length}({TotalLength} 아님)", code);

            string authId = Encoding.ASCII.GetString(data, AuthIdOffset, ReaderFirmwareVersion.AuthIdLength);
            if (!ReaderFirmwareVersion.TryFromAuthId(authId, out string raw, out string app))
                return CkmodResponseResult.Failed($"F/W 버전 형식 오류(원래 값 '{raw}')", code, raw);

            string serial = Encoding.ASCII.GetString(data, SerialNumberOffset, SerialNumberLength);
            string programType = Encoding.ASCII.GetString(data, ProgramTypeOffset, ProgramTypeLength);
            string programVersion = Encoding.ASCII.GetString(data, ProgramVersionOffset, ProgramVersionLength);
            string setting = Encoding.ASCII.GetString(data, SettingResultOffset, SettingResultLength);

            return CkmodResponseResult.Ok(code, authId, ReaderFirmwareVersion.ModelNameFromAuthId(authId), raw, app,
                serial, programType, programVersion, setting);
        }

        private static bool ContainsNonAscii(byte[] data)
        {
            foreach (byte b in data)
            {
                if (b >= 0x80)
                    return true;
            }

            return false;
        }
    }
}
