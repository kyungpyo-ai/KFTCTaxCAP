// SignpadFieldSpecs.cs — 사인패드 명령별 Data 필드 스펙 테이블 (P25-4).
//
// DOC/개발문서/실행계획서_사인패드.md의 P25-1(MFC 예제) 절에 실측 확정된
// 표를 그대로 C#으로 옮긴 것이다 — 두 예제가 같은 필드/순서/폭/기본값으로
// 같은 전문을 만들어야 어느 쪽이 맞는지 판단할 기준이 생긴다("완료 조건:
// 두 예제가 같은 전문을 만드는가"). MFC 쪽(SignpadFieldSpecs.h/.cpp)은 이
// Task와 병렬로 별도 세션이 작업 중이므로 이 파일은 그 코드가 아니라
// 실행계획서 표를 직접 옮긴 것이다.
//
// PinpadFieldSpecs.cs(핀패드)와 다른 점: 핀패드는 DLL이 고정 필드를 채워줘서
// 입력 필드가 1~4개뿐이지만, 사인패드는 POS가 SPEC Data를 전부 채우는
// 방식이라(PRD_사인패드.md §7.3) 필드 종류가 다르다.
using System.Collections.Generic;

namespace ReaderSerialCSharpSample
{
    internal enum SignpadFieldKind
    {
        // 사용자가 입력한 텍스트를 CP949(완성형)로 인코딩해 width byte
        // 고정폭으로 만든다. 부족분은 오른쪽 공백(0x20) 패딩(FieldPad.RIGHT_SPACE,
        // CommandFieldSpecs.cs 공용 enum 재사용 — 리더기/핀패드/사인패드가
        // 각자 다른 FieldPad enum을 두면 §0.6 "표시명/조회 테이블 중복 금지"
        // 원칙에 어긋난다). 정렬(우측 정렬 등)은 POS 몫이라 기본값 문자열
        // 자체에 앞 공백을 넣어 표현한다(예: 0xA1 메시지3).
        CHAR_FIXED,

        // hex 문자열(2문자=1byte) -> width byte로 변환. 핀패드 HEX_BINARY와
        // 동일한 규칙(FieldEncoding.TryParseHexString 재사용).
        HEX_BINARY,

        // 입력 컨트롤이 없는 상수 1byte. SPEC Data의 일부(FS 구분자 0x1C)라
        // POS가 넣어야 하지만, 사용자가 매번 타이핑하게 하면 오입력을 부를
        // 뿐이므로 스펙에 값을 박아 둔다. "필드 스펙 순서대로 concat"이라는
        // 기존 buffer 구성 계약을 깨지 않으면서 상수를 끼워 넣는 최소 수단.
        LITERAL_BYTE,
    }

    internal sealed class SignpadFieldSpec
    {
        internal string Label;
        internal SignpadFieldKind Kind;
        internal int Width;          // CHAR_FIXED/HEX_BINARY: byte 폭. LITERAL_BYTE: 항상 1.
        internal string DefaultValue; // CHAR_FIXED: 표시 텍스트. HEX_BINARY: hex 문자열. LITERAL_BYTE에서는 미사용.
        internal byte LiteralValue;   // LITERAL_BYTE에서만 사용.
        internal string Note;
    }

    internal static class SignpadFieldSpecs
    {
        // FS(File Separator, 0x1C) — 0xA1/0xA6 Data의 메시지 필드 구분자.
        private const byte FieldSeparator = 0x1C;

        private static SignpadFieldSpec CharFixed(string label, int width, string defaultValue, string note = "")
        {
            return new SignpadFieldSpec { Label = label, Kind = SignpadFieldKind.CHAR_FIXED, Width = width, DefaultValue = defaultValue, Note = note };
        }

        private static SignpadFieldSpec HexBinary(string label, int width, string defaultValue, string note = "")
        {
            return new SignpadFieldSpec { Label = label, Kind = SignpadFieldKind.HEX_BINARY, Width = width, DefaultValue = defaultValue, Note = note };
        }

        private static SignpadFieldSpec Fs(string note = "")
        {
            return new SignpadFieldSpec { Label = "FS 구분자", Kind = SignpadFieldKind.LITERAL_BYTE, Width = 1, LiteralValue = FieldSeparator, Note = note };
        }

        // commandCode(SignpadCommandCode)에 대한 필드 스펙 목록을 반환한다.
        // Data가 없는 명령(0xA2/0xAC)이나 정의되지 않은 코드는 빈 목록을 반환한다.
        internal static List<SignpadFieldSpec> GetSignpadCommandFieldSpecs(SignpadCommandCode commandCode)
        {
            switch (commandCode)
            {
                case SignpadCommandCode.SIGNPAD_CMD_INIT:
                    // Data 길이 2 (실행계획서_사인패드.md P25-1 표).
                    return new List<SignpadFieldSpec>
                    {
                        CharFixed("VAN코드 X(2)", 2, "01"),
                    };

                case SignpadCommandCode.SIGNPAD_CMD_SIGN_INPUT:
                    // Data 길이 77. FS가 3개(메시지4가 Data의 끝이라 뒤에 FS 없음) —
                    // 0xA6의 FS 4개와 다른 것은 SPEC 그대로이며 오타가 아니다.
                    return new List<SignpadFieldSpec>
                    {
                        CharFixed("해쉬코드 생성여부 X(1)", 1, "0"),
                        CharFixed("치환방식 X(1)", 1, "B"),
                        HexBinary("DES TPK X(8) — hex 16자리", 8, "3456260907130200"),
                        CharFixed("메시지1 X(16)", 16, "서명을입력하세요"),
                        Fs(),
                        CharFixed("메시지2 X(16)", 16, "금액:"),
                        Fs(),
                        CharFixed("메시지3 X(16) — 정렬은 POS 몫(예시: 우측 정렬용 앞 공백 7칸)", 16, "       100,000원"),
                        Fs(),
                        CharFixed("메시지4 X(16)", 16, ""),
                    };

                case SignpadCommandCode.SIGNPAD_CMD_SIGN_SEND:
                    // Data 없음 — 0xA1 진행 중에만 허용되는 "찌르기" 명령.
                    return new List<SignpadFieldSpec>();

                case SignpadCommandCode.SIGNPAD_CMD_SIGN_CANCEL:
                    // Data 없음 — 0xA1 진행 중에만 허용되는 "찌르기" 명령.
                    return new List<SignpadFieldSpec>();

                case SignpadCommandCode.SIGNPAD_CMD_CASH_RANDOM:
                    // Data 길이 117. 메시지4 뒤에도 FS가 있다(뒤에 난수가 이어지므로) —
                    // FS 4개, 0xA1의 3개와 다른 것은 SPEC 그대로다.
                    return new List<SignpadFieldSpec>
                    {
                        CharFixed("요청구분 X(1)", 1, "0"),
                        CharFixed("Working_Key X(16)", 16, "2609071307220000"),
                        CharFixed("메시지1 X(16)", 16, ""),
                        Fs(),
                        CharFixed("메시지2 X(16)", 16, "현금카드삽입요망"),
                        Fs(),
                        CharFixed("메시지3 X(16)", 16, ""),
                        Fs(),
                        CharFixed("메시지4 X(16)", 16, ""),
                        Fs(),
                        CharFixed("난수 X(32)", 32, "B713408AD6497A323AA7C2F26D59537E"),
                    };

                default:
                    return new List<SignpadFieldSpec>();
            }
        }

        // 필드 스펙 목록을 순서대로 concat해 SPEC Data byte[]를 만든다.
        // values는 CHAR_FIXED/HEX_BINARY 필드에 한해 GetSignpadCommandFieldSpecs와
        // 같은 순서로 사용자 입력 문자열을 담아야 한다(LITERAL_BYTE는 입력이
        // 없으므로 targetIndex를 건너뛴다). HEX_BINARY 파싱 실패 시 false를
        // 반환하고 실패 사유를 채운다.
        internal static bool TryBuildDataBytes(List<SignpadFieldSpec> specs, List<string> values, out byte[] data, out string failReason)
        {
            var buffer = new List<byte>();
            int valueIndex = 0;
            failReason = null;

            foreach (SignpadFieldSpec spec in specs)
            {
                switch (spec.Kind)
                {
                    case SignpadFieldKind.LITERAL_BYTE:
                        buffer.Add(spec.LiteralValue);
                        break;

                    case SignpadFieldKind.CHAR_FIXED:
                    {
                        string text = valueIndex < values.Count ? values[valueIndex] : spec.DefaultValue;
                        ++valueIndex;
                        buffer.AddRange(FieldEncoding.PadFixedFieldBytes(text, spec.Width, FieldPad.RIGHT_SPACE));
                        break;
                    }

                    case SignpadFieldKind.HEX_BINARY:
                    {
                        string text = valueIndex < values.Count ? values[valueIndex] : spec.DefaultValue;
                        ++valueIndex;
                        if (!FieldEncoding.TryParseHexString(text, spec.Width, out byte[] hexBytes, out string hexFailReason))
                        {
                            data = null;
                            failReason = $"{spec.Label}: {hexFailReason}";
                            return false;
                        }
                        buffer.AddRange(hexBytes);
                        break;
                    }
                }
            }

            data = buffer.ToArray();
            return true;
        }

        internal static List<SignpadCommandCode> GetAllSignpadCommandCodes()
        {
            return new List<SignpadCommandCode>
            {
                SignpadCommandCode.SIGNPAD_CMD_INIT,
                SignpadCommandCode.SIGNPAD_CMD_SIGN_INPUT,
                SignpadCommandCode.SIGNPAD_CMD_SIGN_SEND,
                SignpadCommandCode.SIGNPAD_CMD_SIGN_CANCEL,
                SignpadCommandCode.SIGNPAD_CMD_CASH_RANDOM,
            };
        }
    }

    // 사인패드 명령 한글 명칭 — 정본은 src/ReaderSerial/SignpadCommandNames.h
    // (P25-1, MFC 세션이 병렬로 신설 중)이다. C#은 P/Invoke로 그 헤더의 문자열을
    // 직접 가져올 수 없으므로, CommandNames.cs/PinpadFieldSpecs.cs의 기존
    // 타협(정본을 옮겨 적었다는 주석과 함께 복제)을 그대로 따른다 — 정본이
    // 바뀌면 이 테이블도 같은 커밋에서 갱신해야 한다.
    internal static class SignpadCommandNames
    {
        internal static string KoreanName(SignpadCommandCode code)
        {
            switch (code)
            {
                case SignpadCommandCode.SIGNPAD_CMD_INIT: return "사인패드 초기화";
                case SignpadCommandCode.SIGNPAD_CMD_SIGN_INPUT: return "서명 입력 요청";
                case SignpadCommandCode.SIGNPAD_CMD_SIGN_SEND: return "서명 전송 요청";
                case SignpadCommandCode.SIGNPAD_CMD_SIGN_CANCEL: return "서명 취소 요청";
                case SignpadCommandCode.SIGNPAD_CMD_CASH_RANDOM: return "현금카드 입력 요청(난수)";
                default: return "알 수 없는 사인패드 명령";
            }
        }

        internal static string DisplayName(SignpadCommandCode code)
        {
            return $"{KoreanName(code)}(0x{(int)code:X2})";
        }
    }
}
