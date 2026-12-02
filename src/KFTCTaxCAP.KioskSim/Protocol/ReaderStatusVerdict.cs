using System;
using System.Collections.Generic;
using System.Text;

namespace KFTCTaxCAP.KioskSim.Protocol
{
    /// <summary>리더기 한 대의 상태 판정(PRD §19.7 3번).</summary>
    public enum ReaderSlotState
    {
        /// <summary>상태 코드 <c>R00</c>·<c>R08</c>.</summary>
        Normal,

        /// <summary>상태 코드가 space(리더기 설정의 포트가 미사용).</summary>
        Unused,

        /// <summary>그 외 값(원인은 응답코드 표).</summary>
        Failed,
    }

    /// <summary><c>#7</c> 판정(PRD §19.7 1·2번).</summary>
    public enum ReaderStatusOverall
    {
        /// <summary><c>#7=000</c> — 응답한 리더기가 있다(정상인지는 리더기별 상태로 본다).</summary>
        Responded,

        /// <summary><c>#7</c>이 <c>R</c> 코드 — 설정된 리더기 모두와 통신이 안 된다.</summary>
        NoReaderResponded,

        /// <summary><c>#7</c>이 <c>E</c> 코드 — 상태 확인을 하지 못했다. 정보부를 읽지 않는다.</summary>
        NotPerformed,

        /// <summary>PRD §19.5에 없는 형태의 값.</summary>
        Unknown,
    }

    /// <summary>
    /// 리더기 상태 확인(999998) 응답을 키오스크(POS) 입장에서 해석한다 — PRD §19.7 "POS 측 동작 규칙"의 판정 순서를
    /// 그대로 옮긴 것이다. 화면(<c>MainForm</c>)은 이 클래스가 만든 문구를 보여 주기만 한다.
    ///
    /// 판정 순서:
    /// <list type="number">
    /// <item><c>#7</c>이 <c>E</c> 코드면 상태 확인을 하지 못한 것이다. 정보부를 읽지 않는다.</item>
    /// <item><c>#7=000</c>이면 응답한 리더기가 있다. <c>#7</c>이 <c>R</c> 코드면 설정된 리더기 모두와 통신이 안 된다.</item>
    /// <item>리더기별로는 <c>#14</c>/<c>#17</c>이 <c>R00</c>·<c>R08</c>이면 정상, space면 미사용, 그 외는 실패.</item>
    /// </list>
    /// </summary>
    public static class ReaderStatusVerdict
    {
        public static ReaderStatusOverall ClassifyOverall(string? code7)
        {
            string code = (code7 ?? string.Empty).Trim();
            if (code == "000")
                return ReaderStatusOverall.Responded;
            if (code.Length == 3 && code[0] == 'E')
                return ReaderStatusOverall.NotPerformed;
            if (code.Length == 3 && code[0] == 'R')
                return ReaderStatusOverall.NoReaderResponded;
            return ReaderStatusOverall.Unknown;
        }

        /// <summary>상태 코드 원문(3바이트, 공백 포함 가능)을 판정한다. 전부 공백(또는 빈 값)이면 미사용.</summary>
        public static ReaderSlotState ClassifySlot(string? rawStatusCode)
        {
            string code = (rawStatusCode ?? string.Empty).Trim();
            if (code.Length == 0)
                return ReaderSlotState.Unused;
            if (code == "R00" || code == "R08")
                return ReaderSlotState.Normal;
            return ReaderSlotState.Failed;
        }

        public static string DescribeOverall(string? code7)
        {
            switch (ClassifyOverall(code7))
            {
                case ReaderStatusOverall.Responded:
                    return "응답한 리더기 있음(정상 여부는 리더기별 상태 코드로 판정)";
                case ReaderStatusOverall.NoReaderResponded:
                    return "설정된 리더기 모두와 통신 불가";
                case ReaderStatusOverall.NotPerformed:
                    return "상태 확인을 하지 못함 — 정보부를 읽지 않음";
                default:
                    return "PRD §19.5에 없는 #7 값";
            }
        }

        public static string DescribeSlotState(ReaderSlotState state)
        {
            switch (state)
            {
                case ReaderSlotState.Normal: return "정상";
                case ReaderSlotState.Unused: return "미사용";
                default: return "실패";
            }
        }

        /// <summary>
        /// 리더기 한 대의 표시 문구. 예: <c>리더기1 #14="R00" 정상 — 리더기 상태 정상 · 원캡 응답 · 리더기 /
        /// 인증 식별 번호="…" 모듈 ID="…"</c>. 상태 코드가 space면 <c>미사용</c>.
        /// </summary>
        public static string DescribeSlot(int readerNumber, int codeFieldNumber, string? rawStatusCode, string? authId, string? moduleId)
        {
            var state = ClassifySlot(rawStatusCode);
            string code = (rawStatusCode ?? string.Empty).Trim();
            if (state == ReaderSlotState.Unused)
                return $"리더기{readerNumber} #{codeFieldNumber}=space → 미사용";

            var sb = new StringBuilder();
            sb.Append($"리더기{readerNumber} #{codeFieldNumber}=\"{code}\" → {DescribeSlotState(state)} — {ResponseCodeCatalog.Describe(code)}");
            string auth = (authId ?? string.Empty).Trim();
            string module = (moduleId ?? string.Empty).Trim();
            sb.Append(auth.Length == 0 && module.Length == 0
                ? " / 인증 식별 번호·모듈 ID 없음(space)"
                : $" / 인증 식별 번호=\"{auth}\" 모듈 ID=\"{module}\"");
            return sb.ToString();
        }

        /// <summary>해석 결과(화면 표시용 줄 목록 + 경고 여부).</summary>
        public sealed class Result
        {
            public ReaderStatusOverall Overall { get; }
            public IReadOnlyList<string> Lines { get; }

            /// <summary>길이 불일치 등 PRD §19.4와 어긋나는 점이 있으면 true.</summary>
            public bool HasWarning { get; }

            /// <summary>리더기별 판정(판정 순서 3)에서 "실패"인 리더기가 1대 이상이면 true. 정보부를 읽지 않은 경우 false.</summary>
            public bool AnyReaderFailed { get; }

            internal Result(ReaderStatusOverall overall, IReadOnlyList<string> lines, bool hasWarning, bool anyReaderFailed = false)
            {
                Overall = overall;
                Lines = lines;
                HasWarning = hasWarning;
                AnyReaderFailed = anyReaderFailed;
            }
        }

        /// <summary>
        /// 응답 본문 전체를 해석한다. 길이가 128이 아니면 첫 줄에 경고를 넣고, <c>#7</c>을 읽을 수 있으면(23바이트 이상)
        /// <c>#7</c>만 해설한다(정보부 위치를 믿을 수 없으므로 리더기별 판정은 하지 않는다).
        /// </summary>
        public static Result Interpret(byte[] responseBody)
        {
            if (responseBody == null)
                throw new ArgumentNullException(nameof(responseBody));

            var lines = new List<string>();
            var schema = TelegramSchemas.ReaderStatusResponse;
            var cp949 = Encoding.GetEncoding(949);

            if (responseBody.Length != schema.TotalLength)
            {
                lines.Add($"[경고] 응답 길이 {responseBody.Length}바이트 — 999998 응답은 #7과 관계없이 항상 {schema.TotalLength}바이트여야 한다" +
                          "(예외는 원캡 파싱 단계 오류 E40~E43뿐). 정보부를 해석하지 않는다.");
                const int codePosition = 20;
                const int codeLength = 3;
                if (responseBody.Length >= codePosition + codeLength)
                {
                    string rawCode = cp949.GetString(responseBody, codePosition, codeLength).TrimEnd(' ');
                    lines.Add($"#7=\"{rawCode}\" — {ResponseCodeCatalog.Describe(rawCode)} → {DescribeOverall(rawCode)}");
                    return new Result(ClassifyOverall(rawCode), lines, hasWarning: true);
                }
                lines.Add("#7 위치(20~22)조차 읽을 수 없음.");
                return new Result(ReaderStatusOverall.Unknown, lines, hasWarning: true);
            }

            var buffer = new TelegramBuffer(schema, responseBody);
            string code7 = buffer.Read(7);
            var overall = ClassifyOverall(code7);
            bool warning = false;

            lines.Add($"#7=\"{code7}\" — {ResponseCodeCatalog.Describe(code7)} → {DescribeOverall(code7)}");

            if (overall == ReaderStatusOverall.NotPerformed)
            {
                // 판정 순서 1: 정보부를 읽지 않는다. 다만 PRD §19.4 "E03/E04/E99면 정보부 전체가 space"를 어겼는지는 알려 준다.
                bool infoBlank = true;
                for (int i = TelegramSchemas.ReaderStatusRequestLength; i < responseBody.Length; i++)
                {
                    if (responseBody[i] != 0x20)
                    {
                        infoBlank = false;
                        break;
                    }
                }
                lines.Add(infoBlank
                    ? "정보부(#14~#19): 읽지 않음(#7이 E 코드) — 전부 space 확인"
                    : "[경고] 정보부(#14~#19): #7이 E 코드인데 space가 아닌 바이트가 있음(PRD §19.4 위반) — 판정에는 쓰지 않음");
                warning = !infoBlank;
                return new Result(overall, lines, warning);
            }

            lines.Add(DescribeSlot(1, TelegramSchemas.ReaderStatusReader1CodeFieldNumber,
                buffer.Read(TelegramSchemas.ReaderStatusReader1CodeFieldNumber),
                buffer.Read(TelegramSchemas.ReaderStatusReader1AuthIdFieldNumber),
                buffer.Read(TelegramSchemas.ReaderStatusReader1ModuleIdFieldNumber)));
            lines.Add(DescribeSlot(2, TelegramSchemas.ReaderStatusReader2CodeFieldNumber,
                buffer.Read(TelegramSchemas.ReaderStatusReader2CodeFieldNumber),
                buffer.Read(TelegramSchemas.ReaderStatusReader2AuthIdFieldNumber),
                buffer.Read(TelegramSchemas.ReaderStatusReader2ModuleIdFieldNumber)));

            if (Array.IndexOf(responseBody, (byte)0x00) >= 0)
            {
                lines.Add("[경고] 응답에 0x00 바이트가 있음 — 빈 칸은 space여야 한다(PRD §19.4).");
                warning = true;
            }

            bool anyFailed =
                ClassifySlot(buffer.Read(TelegramSchemas.ReaderStatusReader1CodeFieldNumber)) == ReaderSlotState.Failed
                || ClassifySlot(buffer.Read(TelegramSchemas.ReaderStatusReader2CodeFieldNumber)) == ReaderSlotState.Failed;

            return new Result(overall, lines, warning, anyFailed);
        }
    }
}
