// ReaderSerialNative.cs — ReaderSerial.dll P/Invoke 바인딩 (Phase 9, P9-1)
//
// vendor/ReaderSerial/CSharpSample/ReaderSerialNative.cs를 그대로 포팅한 것이다. 새로 설계하지
// 않았다 — development_plan.md P9-1 지시대로 네임스페이스/접근 제한자만 이 프로젝트에 맞춰 조정했고,
// 시그니처·특성([UnmanagedFunctionPointer(StdCall)], CallingConvention.StdCall)·enum 값은 한 글자도
// 바꾸지 않았다.
//
// 2026-09-16 재대조(원본 저장소 C:\Project\KFTCReaderDLL의 사인패드 지원 개정판, reader-pinpad-spec-expert
// 확인) — 이 프로젝트가 배포하는 ReaderSerial.dll이 사인패드 지원 빌드로 교체되면서 Reader_OpenPort의
// 시그니처가 바뀌었다(EntryPointNotFoundException으로 실제 크래시 재현·확인). 이번 재대조에서 바뀐 것과
// 안 바뀐 것:
//   - Reader_OpenPort: 5번째 자리에 SignpadCallback이 추가돼 6인자에서 7인자로 늘었다(아래 참고).
//   - PinpadCommandCode 값이 0xA0~0xA4에서 0xD0~0xD4로 재번호됐다(사인패드가 0xA0~0xAC 대역을
//     새로 점유해서 충돌 회피). 이 프로젝트는 Pinpad_SendCommand를 아직 어디서도 호출하지 않아
//     (ReaderService에 호출부 없음) 지금 당장 동작에 영향은 없지만, 값 자체는 DLL 계약이므로
//     맞춰 둔다 — 나중에 이 값을 그대로 갖다 쓰다 조용히 틀리는 것을 막기 위함.
//   - 그 외(ReaderEventType/PinpadEventType/ReaderCallback/PinpadCallback/Reader_ClosePort/
//     Reader_IsPortOpen/Reader_SendCommand/Pinpad_SendCommand 시그니처)는 이번 개정으로 바뀌지 않았다
//     (그 뒤 Reader_IsPortOpen은 2026-11-16 공개 API에서 제거됐다 — 아래 항목 참고).
//   - 사인패드 콜백(SignpadCallback)이 실제로 이벤트를 받아 처리하는 로직(SignpadEventType 분기 등)은
//     이번 범위에 없다 — 이 앱에 사인패드를 쓰는 기능 자체가 아직 없어서, 지금은 Reader_OpenPort
//     시그니처를 맞추기 위해 델리게이트 타입만 선언하고 항상 null을 넘긴다(ReaderService.OpenPort).
//
// 원래(2026-08-19) 1:1 대조 결과, 위에서 바뀌지 않았다고 확인된 항목은 그대로 유효하다:
//   - ReaderEventType: RESPONSE=0/TIMEOUT=1/LRC_ERROR=2/RECEIVE_ERROR=3/UNSOLICITED=4/FRAME_STALL=5
//     — 헤더 enum 선언 순서·값과 정확히 일치. (2026-10-08 DLL 개정으로 NAK=6 추가 — 새 헤더는
//     아직 받지 못해 연동 SPEC docx 기준으로 맞췄다.)
//   - PinpadEventType: RESPONSE=0/TIMEOUT=1/NAK=2/LRC_ERROR=3/TAMPER=4/SEND_FAIL=5/RECEIVE_ERROR=6/
//     FRAME_STALL=7 — 헤더와 정확히 일치.
//   - READER_CALLBACK(int readerId, int eventType, unsigned char commandCode,
//     const unsigned char* data, int dataLength, void* userContext) — ReaderCallback 델리게이트가
//     동일 순서로 int/int/byte/IntPtr/int/IntPtr을 선언, [UnmanagedFunctionPointer(StdCall)] 부착.
//   - PINPAD_CALLBACK/SIGNPAD_CALLBACK — READER_CALLBACK과 동일한 파라미터 목록(3번째가 commandCode,
//     resultCode 없음) — PinpadCallback/SignpadCallback 델리게이트와 일치.
//   - Reader_OpenPort(int portNumber, int baudRate, READER_CALLBACK, PINPAD_CALLBACK,
//     SIGNPAD_CALLBACK, void* userContext, int* outReaderId) — 6인자 + out(7번째)인 최신 시그니처.
//     DllImport 선언이 동일한 순서·타입으로 일치.
//   - Reader_ClosePort(int readerId) — 일치.
//   - Reader_IsPortOpen — 2026-11-16 DLL 공개 API에서 제거됐다(원본 저장소 ac962de). 이 앱은 호출한 적이 없어
//     선언과 ReaderService.IsPortOpen()만 지웠다. 포트 상태는 OpenPort 성공·SendCommand의 PORT_NOT_OPEN·
//     RECEIVE_ERROR 콜백으로 안다.
//   - Reader_SendCommand(int readerId, unsigned char commandCode, const unsigned char* data,
//     int dataLength) — commandCode가 byte(헤더의 unsigned char와 대응, 과거 int 아님) — 일치.
//   - Pinpad_SendCommand(int readerId, unsigned char commandCode, const unsigned char* data,
//     int dataLength) — commandCode가 byte — 2026-08-13 변경 반영, 일치.
//   => (IsPortOpen 제거 전 기준) 5개 함수·3개 CALLBACK·3개 enum 모두 헤더와 선언이 정확히 일치함을 확인했다.
using System;
using System.Runtime.InteropServices;

namespace KFTCTaxCAP.Interop
{
    // CALLBACK eventType 값. ReaderSerial.h의 ReaderEventType과 값이 완전히
    // 동일해야 한다 — 외부 연동 프로그램과의 계약이므로 순서/값을 바꾸지 않는다.
    internal enum ReaderEventType
    {
        READER_EVENT_RESPONSE = 0,
        READER_EVENT_TIMEOUT = 1,
        READER_EVENT_LRC_ERROR = 2,
        READER_EVENT_RECEIVE_ERROR = 3,
        READER_EVENT_UNSOLICITED = 4,
        READER_EVENT_FRAME_STALL = 5,
        // 2026-10-08 DLL 개정 — 응답 대기 중 리더기가 NAK(0x15)를 보내면 DLL이 요청을 즉시 종료하고
        // 통지한다. commandCode는 받은 0x15가 아니라 기다리던 응답 코드, data 없음.
        READER_EVENT_NAK = 6,
    }

    // ReaderErrors.h의 ReaderResult(DLL 오류 코드, docs/reader_dll/DLL연동가이드.md §4)를 그대로
    // 옮긴 것이다. SPEC 업무 응답 코드(00~23, CALLBACK의 data 첫 2byte에 실려 옴)와는 완전히 별개
    // 체계다 — 이 enum과 혼동하지 않는다.
    internal enum ReaderResult
    {
        READER_OK = 0,

        READER_ERR_INVALID_ARGUMENT = -1001,
        READER_ERR_MAX_READER_COUNT = -1002,
        READER_ERR_INVALID_READER_ID = -1003,
        READER_ERR_BUSY = -1004,
        READER_ERR_COMMAND_NOT_ALLOWED = -1005,

        READER_ERR_PORT_NOT_FOUND = -1100,
        READER_ERR_PORT_OPEN_FAIL = -1101,
        READER_ERR_PORT_ALREADY_OPEN = -1102,
        READER_ERR_PORT_NOT_OPEN = -1103,
        READER_ERR_PORT_CONFIG_FAIL = -1104,
        READER_ERR_PORT_CLOSING = -1105,

        READER_ERR_SEND_FAIL = -1200,

        READER_ERR_INVALID_LENGTH = -1300,
        READER_ERR_BUFFER_OVERFLOW = -1301,

        READER_ERR_INTERNAL = -1900,

        READER_ERR_PINPAD_NOT_SUPPORTED = -1400,

        // Phase 56(P56-2) — vendor 샘플(ReaderSerialNative.cs)과 값을 맞춰 추가. -1500/-1600은 원래 DLL에 있던 값인데
        // 이 enum에 빠져 로그 이름이 "UNKNOWN"으로 나가던 것이다(동작 영향 없음 — 이름 변환만 바뀐다).
        // -1600은 Reader_FirmwareUpdateXmodem의 시작 전 거절(readerCallback 미등록)에도 쓰인다.
        READER_ERR_SIGNPAD_NOT_SUPPORTED = -1500,
        READER_ERR_READER_NOT_SUPPORTED = -1600,

        // 2026-12-03 DLL — 펌웨어 업데이트(XMODEM). Reader_FirmwareUpdateXmodem만 반환한다
        // (ReaderSerial.h, docs/reader_dll/오류코드정의서.md §3.10, API명세서.md §17).
        READER_ERR_FW_MODE_REJECTED = -1700,       // 리더기가 XMMOD 거절 — outDetail = 1D 응답코드(숫자 아니면 -1)
        READER_ERR_FW_TRANSFER_FAILED = -1701,     // 전송 실패(1D 무응답·'C' 없음·재전송 초과·리더기 CAN·포트 오류)
        READER_ERR_FW_RESULT_UNCONFIRMED = -1702,  // 데이터는 다 보냈으나 EOT ACK 미확인 — 0x61로 버전 확인
        READER_ERR_FW_USER_CANCELLED = -1703,      // Reader_FirmwareUpdateCancel로 취소
    }

    // ReaderSerial.h의 PinpadEventType과 값이 완전히 동일해야 한다.
    internal enum PinpadEventType
    {
        PINPAD_EVENT_RESPONSE = 0,
        PINPAD_EVENT_TIMEOUT = 1,
        PINPAD_EVENT_NAK = 2,
        PINPAD_EVENT_LRC_ERROR = 3,
        PINPAD_EVENT_TAMPER = 4,
        PINPAD_EVENT_SEND_FAIL = 5,
        PINPAD_EVENT_RECEIVE_ERROR = 6,
        PINPAD_EVENT_FRAME_STALL = 7,
    }

    // ReaderSerial.h의 PinpadCommandCode와 값이 완전히 동일해야 한다.
    // 2026-09-16 재번호(사인패드 지원 개정) — 0xA0~0xA4에서 0xD0~0xD4로 바뀌었다(사인패드가
    // 0xA0~0xAC 대역을 새로 점유해서 충돌 회피). 이 프로젝트는 아직 Pinpad_SendCommand를
    // 어디서도 호출하지 않아 지금 당장 동작 영향은 없다.
    internal enum PinpadCommandCode
    {
        PINPAD_CMD_INIT = 0xD0,
        PINPAD_CMD_PIN_PASSWORD = 0xD1,
        PINPAD_CMD_PIN_NUMBER = 0xD2,
        PINPAD_CMD_PIN_DES = 0xD3,
        PINPAD_CMD_PIN_SEED = 0xD4,
    }

    // ReaderSerial.h의 READER_CALLBACK과 동일한 시그니처. StdCall 지정이
    // 없으면 기본값(Winapi, 이 플랫폼에서는 사실상 stdcall)에 기대게 되어
    // 위험하므로 명시한다 — DLL이 실제로 stdcall로 호출하는데 여기서
    // 어긋나면 스택이 깨진다.
    //
    // data는 unsigned char* 그대로 IntPtr로 받는다(byte[]로 선언하면 마샬러가
    // 그 시점에 배열 전체를 자동 복사하긴 하지만, "언제 복사가 일어나는지"를
    // 코드에서 명시적으로 통제하기 위해 일부러 IntPtr + Marshal.Copy를 쓴다 —
    // CALLBACK 데이터 수명 규칙: data는 이 호출이 실행되는 동안에만 유효하고,
    // DLL이 호출 직후 내부 버퍼를 0으로 지우므로 반드시 콜백 안에서 즉시
    // 복사해야 한다는 점을 코드로도 드러내기 위함 — Services/Reader/ReaderService 참고).
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate void ReaderCallback(
        int readerId,
        int eventType,
        byte commandCode,
        IntPtr data,
        int dataLength,
        IntPtr userContext);

    // ReaderSerial.h의 PINPAD_CALLBACK과 동일한 시그니처. ReaderCallback과
    // 마찬가지로 data는 IntPtr + Marshal.Copy로 받아 복사 시점을 코드로
    // 명시한다. 이번 Phase(9)에서는 핀패드를 쓰지 않지만(PRD §10), Reader_OpenPort
    // 시그니처와 헤더를 맞추기 위해 선언 자체는 함께 가져온다.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate void PinpadCallback(
        int readerId,
        int eventType,
        byte commandCode,
        IntPtr data,
        int dataLength,
        IntPtr userContext);

    // ReaderSerial.h의 SIGNPAD_CALLBACK과 동일한 시그니처(2026-09-16 사인패드 지원 개정,
    // reader-pinpad-spec-expert 확인 — 헤더/SPEC PDF §3.1 원문 일치). ReaderCallback/PinpadCallback과
    // 파라미터 목록이 완전히 동일하다. 이 프로젝트는 아직 사인패드를 쓰는 기능이 없어(핀패드와 마찬가지
    // 이유) Reader_OpenPort 시그니처를 맞추기 위해 델리게이트 타입만 선언하고 항상 null을 넘긴다
    // (ReaderService.OpenPort 참고).
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate void SignpadCallback(
        int readerId,
        int eventType,
        byte commandCode,
        IntPtr data,
        int dataLength,
        IntPtr userContext);

    // ReaderSerial.h의 XMODEM_PROGRESS_CALLBACK과 동일(2026-12-03 DLL, Phase 56 P56-2에서 vendor 샘플 그대로 포팅).
    // Reader_FirmwareUpdateXmodem을 호출한 스레드에서 DLL 락 없이 불린다 — 첫 통지 0, 마지막 통지 totalBytes,
    // 그 사이 약 0.2초 이상 간격. 그 함수가 반환할 때까지 이 델리게이트 인스턴스를 필드에 붙잡아 둘 것
    // (GC가 수거하면 네이티브 쪽이 해제된 thunk를 호출한다 — ReaderService._xmodemProgressCallback 참고).
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate void XmodemProgressCallback(
        int readerId,
        int sentBytes,
        int totalBytes,
        IntPtr userContext);

    internal static class ReaderSerialNative
    {
        private const string DllName = "ReaderSerial.dll";

        // readerCallback/pinpadCallback/signpadCallback의 `?`도 위 data 파라미터와 동일한 이유의
        // nullable 참조 형식 주석이다(ABI 영향 없음) — DLL연동가이드.md §1.1: "셋 다 동시에 nullptr인
        // 경우에만 거부됨"(2026-09-16 사인패드 지원 개정으로 "둘 다"에서 "셋 다"로 바뀜), 이 프로젝트는
        // pinpadCallback/signpadCallback에 항상 null을 넘긴다(PRD §2.2.1/§10, 핀패드·사인패드 미사용).
        [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
        internal static extern int Reader_OpenPort(
            int portNumber,
            int baudRate,
            ReaderCallback? readerCallback,
            PinpadCallback? pinpadCallback,
            SignpadCallback? signpadCallback,
            IntPtr userContext,
            out int outReaderId);

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
        internal static extern int Reader_ClosePort(int readerId);

        // data는 dataLength==0일 때 null을 그대로 넘길 수 있다(마샬러가
        // null 배열을 IntPtr.Zero로 전달함 — ReaderSerial.h의 data==nullptr
        // 허용 규칙과 일치).
        // data 파라미터의 `?`는 이 프로젝트(<Nullable>enable</Nullable>)의 C# nullable 참조 형식
        // 주석일 뿐이다 — vendor 샘플은 Nullable을 켜지 않아 이 표기가 없었다. 마샬링/ABI에는
        // 아무 영향이 없다(P/Invoke 시그니처 자체는 샘플과 완전히 동일) — dataLength==0일 때 null
        // 배열을 그대로 넘길 수 있다는 기존 동작도 그대로다.
        [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
        internal static extern int Reader_SendCommand(
            int readerId,
            byte commandCode,
            byte[]? data,
            int dataLength);

        // 2026-08-13: commandCode를 int에서 byte로 통일했다 — PinpadCommandCode
        // 값(0xA0~0xA4)이 Reader_SendCommand의 commandCode(byte)와 마찬가지로
        // 1byte 범위 안에 들어가는데도 타입이 달랐던 것은 근거 없는 불일치였다.
        // 이번 Phase(9)에서는 호출하지 않지만 헤더 대조를 위해 선언은 유지한다.
        [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
        internal static extern int Pinpad_SendCommand(
            int readerId,
            byte commandCode,
            byte[]? data,
            int dataLength);

        // 2026-12-03 DLL — 리더기 펌웨어 업데이트(XMODEM). vendor 샘플과 한 글자도 다르지 않다(Phase 56 P56-2 대조).
        // 블로킹 — UI 스레드가 아닌 작업 스레드에서 호출할 것(ReaderService.FirmwareUpdateXmodemAsync). firmware 배열은
        // 호출 동안 마샬러가 고정(pin)한다. 0D "05XMMOD" 송신부터 EOT까지 이 함수가 한다 — 앱은 XMMOD를
        // Reader_SendCommand로 보내지 않는다. outDetail: -1700이면 1D 응답코드(숫자 아니면 -1), 그 외 0.
        [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
        internal static extern int Reader_FirmwareUpdateXmodem(
            int readerId,
            byte[] firmware,
            int firmwareLength,
            XmodemProgressCallback progress,
            IntPtr userContext,
            out int outDetail);

        // 진행 중 업데이트 취소(즉시 반환, 업데이트 함수가 CAN 뒤 -1703). 진행 중이 아니면 COMMAND_NOT_ALLOWED.
        // 전송 중 취소는 쓰지 않기로 했다(PRD §3.6, 2026-12-10) — 선언·래퍼만 두고 화면에 연결하지 않는다.
        [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
        internal static extern int Reader_FirmwareUpdateCancel(int readerId);
    }

    // vendor/ReaderSerial/CSharpSample의 ReaderResultToString/ReaderEventTypeToString을 그대로
    // 포팅한 것 — 로그에 정수값과 심볼릭 이름을 함께 병기하기 위함이다.
    internal static class ReaderNames
    {
        internal static string ReaderResultToString(int result)
        {
            switch ((ReaderResult)result)
            {
                case ReaderResult.READER_OK: return nameof(ReaderResult.READER_OK);
                case ReaderResult.READER_ERR_INVALID_ARGUMENT: return nameof(ReaderResult.READER_ERR_INVALID_ARGUMENT);
                case ReaderResult.READER_ERR_MAX_READER_COUNT: return nameof(ReaderResult.READER_ERR_MAX_READER_COUNT);
                case ReaderResult.READER_ERR_INVALID_READER_ID: return nameof(ReaderResult.READER_ERR_INVALID_READER_ID);
                case ReaderResult.READER_ERR_BUSY: return nameof(ReaderResult.READER_ERR_BUSY);
                case ReaderResult.READER_ERR_COMMAND_NOT_ALLOWED: return nameof(ReaderResult.READER_ERR_COMMAND_NOT_ALLOWED);
                case ReaderResult.READER_ERR_PORT_NOT_FOUND: return nameof(ReaderResult.READER_ERR_PORT_NOT_FOUND);
                case ReaderResult.READER_ERR_PORT_OPEN_FAIL: return nameof(ReaderResult.READER_ERR_PORT_OPEN_FAIL);
                case ReaderResult.READER_ERR_PORT_ALREADY_OPEN: return nameof(ReaderResult.READER_ERR_PORT_ALREADY_OPEN);
                case ReaderResult.READER_ERR_PORT_NOT_OPEN: return nameof(ReaderResult.READER_ERR_PORT_NOT_OPEN);
                case ReaderResult.READER_ERR_PORT_CONFIG_FAIL: return nameof(ReaderResult.READER_ERR_PORT_CONFIG_FAIL);
                case ReaderResult.READER_ERR_PORT_CLOSING: return nameof(ReaderResult.READER_ERR_PORT_CLOSING);
                case ReaderResult.READER_ERR_SEND_FAIL: return nameof(ReaderResult.READER_ERR_SEND_FAIL);
                case ReaderResult.READER_ERR_INVALID_LENGTH: return nameof(ReaderResult.READER_ERR_INVALID_LENGTH);
                case ReaderResult.READER_ERR_BUFFER_OVERFLOW: return nameof(ReaderResult.READER_ERR_BUFFER_OVERFLOW);
                case ReaderResult.READER_ERR_INTERNAL: return nameof(ReaderResult.READER_ERR_INTERNAL);
                case ReaderResult.READER_ERR_PINPAD_NOT_SUPPORTED: return nameof(ReaderResult.READER_ERR_PINPAD_NOT_SUPPORTED);
                case ReaderResult.READER_ERR_SIGNPAD_NOT_SUPPORTED: return nameof(ReaderResult.READER_ERR_SIGNPAD_NOT_SUPPORTED);
                case ReaderResult.READER_ERR_READER_NOT_SUPPORTED: return nameof(ReaderResult.READER_ERR_READER_NOT_SUPPORTED);
                case ReaderResult.READER_ERR_FW_MODE_REJECTED: return nameof(ReaderResult.READER_ERR_FW_MODE_REJECTED);
                case ReaderResult.READER_ERR_FW_TRANSFER_FAILED: return nameof(ReaderResult.READER_ERR_FW_TRANSFER_FAILED);
                case ReaderResult.READER_ERR_FW_RESULT_UNCONFIRMED: return nameof(ReaderResult.READER_ERR_FW_RESULT_UNCONFIRMED);
                case ReaderResult.READER_ERR_FW_USER_CANCELLED: return nameof(ReaderResult.READER_ERR_FW_USER_CANCELLED);
                default: return "UNKNOWN";
            }
        }

        internal static string ReaderEventTypeToString(int eventType)
        {
            switch ((ReaderEventType)eventType)
            {
                case ReaderEventType.READER_EVENT_RESPONSE: return nameof(ReaderEventType.READER_EVENT_RESPONSE);
                case ReaderEventType.READER_EVENT_TIMEOUT: return nameof(ReaderEventType.READER_EVENT_TIMEOUT);
                case ReaderEventType.READER_EVENT_LRC_ERROR: return nameof(ReaderEventType.READER_EVENT_LRC_ERROR);
                case ReaderEventType.READER_EVENT_RECEIVE_ERROR: return nameof(ReaderEventType.READER_EVENT_RECEIVE_ERROR);
                case ReaderEventType.READER_EVENT_UNSOLICITED: return nameof(ReaderEventType.READER_EVENT_UNSOLICITED);
                case ReaderEventType.READER_EVENT_FRAME_STALL: return nameof(ReaderEventType.READER_EVENT_FRAME_STALL);
                case ReaderEventType.READER_EVENT_NAK: return nameof(ReaderEventType.READER_EVENT_NAK);
                default: return "UNKNOWN";
            }
        }

        internal static string FormatResult(int result)
        {
            return $"{result} ({ReaderResultToString(result)})";
        }

        internal static string FormatEventType(int eventType)
        {
            return $"{eventType} ({ReaderEventTypeToString(eventType)})";
        }
    }
}
