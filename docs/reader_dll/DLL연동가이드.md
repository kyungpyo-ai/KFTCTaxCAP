# ReaderSerial.dll 연동 가이드

암호화 리더기 시리얼 통신 제어 DLL — POS 연동 개발자를 위한 안내서

문서 버전: 2.5 (2026-09-08) · 대상 DLL: `ReaderSerial.dll` (x86 / x64) · 대상 플랫폼: MFC / C·C++ / C#(P/Invoke)

샘플 프로젝트(MFC/C#)를 함께 제공합니다. 이 문서는 그 샘플과 함께 볼 최소한의 API 계약만 다룹니다.

**2026-12-03 추가**: 리더기 펌웨어 업데이트(XMODEM) 함수 `Reader_FirmwareUpdateXmodem`/`Reader_FirmwareUpdateCancel`과 오류코드 `-1700`~`-1703`을 추가했습니다(§9 신설, §4). 기존 함수·CALLBACK·이벤트 값은 바뀌지 않습니다.

**2026-09-08 갱신**: 3차 개발(사인패드 SPEC 연동)로 추가된 `Signpad_SendCommand`/`SIGNPAD_CALLBACK`과, `Reader_OpenPort`에 추가된 `signpadCallback` 인자를 반영했습니다(§1.1, §8 신설). 기존 리더기/핀패드 전용 연동(사인패드 미사용)은 `signpadCallback`에 `nullptr`을 넘기면 이전과 동일하게 동작합니다 — 이 갱신으로 인한 기존 연동 쪽 동작 변경은 없습니다. `Reader_OpenPort`가 6개에서 **7개** 파라미터로 바뀌었으니, 이 함수를 직접 호출하는 기존 연동 코드는 재빌드 전 시그니처를 반드시 갱신하세요.

**2026-09-07 갱신**: 3차 개발(사인패드) 착수를 위해 `PinpadCommandCode` 값을 `0xA0`~`0xA4`에서 `0xD0`~`0xD4`로 재번호했습니다(Phase 18) — 사인패드 SPEC 실제 명령 코드가 `0xA0`~`0xAC`를 점유해 충돌하기 때문입니다. 이 문서 및 모든 코드 샘플의 `PinpadCommandCode` 값 표기가 갱신됐습니다. 이 값을 문자열/숫자 리터럴로 하드코딩해 둔 POS 연동 코드가 있다면 재빌드 전에 반드시 값을 갱신하십시오.

**2026-08-13 갱신 (같은 날, 이어서)**: `Pinpad_SendCommand`의 `commandCode` 파라미터 타입이 `int`에서 `unsigned char`로 바뀌었습니다(§6.3) — `Reader_SendCommand`의 `commandCode`와 타입을 통일했습니다. `PinpadCommandCode` 값(`0xD0`~`0xD4`)은 원래도 1byte 범위였으므로 실질적인 값 범위 변경은 없습니다. C#에서 P/Invoke를 직접 선언한 경우 `int` → `byte`로 갱신하세요.

**2026-08-13 갱신**: `READER_ERR_RECEIVE_FAIL`(-1201)/`READER_ERR_TIMEOUT`(-1202)/`READER_ERR_FRAME_STALL`(-1203)/`READER_ERR_LRC_MISMATCH`(-1301)이 `ReaderResult`에서 제거됐습니다(§4) — `resultCode`가 `READER_CALLBACK`에서 빠진 2026-08-12 이후로 실제 반환/전달 경로가 없는 죽은 값이었습니다. 해당 상황은 항상 `eventType`(`READER_EVENT_RECEIVE_ERROR`/`TIMEOUT`/`FRAME_STALL`/`LRC_ERROR`)으로만 통지됩니다 — `READER_ERR_BUFFER_OVERFLOW`는 -1302에서 -1301로 재번호됐습니다.

**2026-08-12 갱신 (이번 세션 중 가장 큰 변경)**: (1) `READER_CALLBACK`의 `commandCode` 파라미터가 "그 자리는 항상 응답 코드"라는 원칙으로 통일됐습니다(§2) — `READER_EVENT_TIMEOUT`이 더 이상 요청 코드가 아니라 기다리던 응답 코드를 담습니다. (2) `PINPAD_CALLBACK` 시그니처가 전면 재설계됐습니다(§7) — 3번째 파라미터가 `result`에서 `commandCode`로 바뀌었고, `PinpadEventType`이 3종에서 8종으로 세분화되어 `failInfo`(3byte payload) 개념이 완전히 제거됐습니다. 기존에 이 콜백을 연동한 코드가 있다면 반드시 §7을 다시 읽고 갱신하세요.

**2026-08-11 갱신**: 2차 개발(핀패드 SPEC 연동)로 추가된 `Pinpad_SendCommand`/`PINPAD_CALLBACK`과, `Reader_OpenPort`에 추가된 `pinpadCallback` 인자를 반영했습니다(§1.1, §6~§8). 기존 리더기 전용 연동(핀패드 미사용)은 `pinpadCallback`에 `nullptr`을 넘기면 이전과 동일하게 동작합니다 — 이 갱신으로 인한 리더기 전용 연동 쪽 동작 변경은 없습니다.

**2026-08-11 재번호**: 핀패드 오류 코드 중 코드상 실제로 발생하지 않는 죽은 값 3종(`READER_ERR_PINPAD_NAK`, `READER_ERR_PINPAD_TAMPER`, `READER_ERR_FRAME_AMBIGUOUS`)을 제거하고, `READER_ERR_PINPAD_TIMEOUT`을 -1406에서 -1402로 재번호했습니다. 외부 배포 전이라 하위 호환 문제는 없습니다.

**2026-11-16 삭제**: `Reader_IsPortOpen`을 제거했습니다. 포트 열림만 알려 줄 뿐 장비 연결 여부는 알 수 없어 오해 소지가 컸고, 같은 정보는 `Reader_OpenPort`/`Reader_SendCommand` 반환값과 `RECEIVE_ERROR` CALLBACK으로 얻을 수 있습니다.

---

## 1. 공개 API 7종

모두 C ABI + `__stdcall`. 최초 `Reader_OpenPort()` 호출이 초기화를 겸하며, `Reader_Initialize`/`Shutdown`/`GetLastError` 류는 없습니다. 리더기 전용 3종(`Reader_OpenPort`/`Reader_ClosePort`/`Reader_SendCommand`)에 핀패드 전용 1종(`Pinpad_SendCommand`), 사인패드 전용 1종(`Signpad_SendCommand`), 리더기 펌웨어 업데이트 2종(`Reader_FirmwareUpdateXmodem`/`Reader_FirmwareUpdateCancel`, §9)이 더해졌습니다.

**기본 흐름(리더기)**: `OpenPort` → `SendCommand(0x60 초기화)` → CALLBACK으로 응답 수신 → 업무 명령 반복 → `ClosePort`.

**기본 흐름(핀패드)**: `OpenPort(pinpadCallback 등록)` → `Pinpad_SendCommand(PINPAD_CMD_INIT)` → `PINPAD_CALLBACK`으로 완료 수신 → PIN 입력 명령(§6) 반복 → `ClosePort`.

**기본 흐름(사인패드)**: `OpenPort(signpadCallback 등록)` → `Signpad_SendCommand(SIGNPAD_CMD_SIGN_INPUT, ...)` 하나만 호출(§8.3 "자동 체이닝" 참고 — `0xA0`을 미리 보낼 필요 없음) → `SIGNPAD_EVENT_COORD`로 실시간 좌표 수신 → 고객이 확인/정정 버튼을 누르면 `0xB2`(자동) 또는 POS가 `Signpad_SendCommand(SIGNPAD_CMD_SIGN_SEND, ...)` 호출 → `SIGNPAD_CALLBACK`으로 완료 수신 → `ClosePort`.

### 1.1 Reader_OpenPort — 포트 열기

```cpp
int __stdcall Reader_OpenPort(int portNumber, int baudRate,
    READER_CALLBACK readerCallback, PINPAD_CALLBACK pinpadCallback,
    SIGNPAD_CALLBACK signpadCallback, void* userContext, int* outReaderId);
```

동기 함수입니다. 반환 시점에 포트/수신 스레드/내부 버퍼가 모두 준비 완료 상태입니다.

| 인자 | 의미 |
|---|---|
| `portNumber` | COM 포트 번호(예: `3` → `COM3`). `1` 이상이어야 함 |
| `baudRate` | 통신 속도. 리더기/핀패드/사인패드 SPEC에 맞는 값을 그대로 설정(양수여야 함) — §6.1 "포트 구성" 참고 |
| `readerCallback` | 리더기 응답/이벤트 CALLBACK 함수 포인터. `pinpadCallback`/`signpadCallback` 중 하나라도 지정했다면 `nullptr`도 허용됨 |
| `pinpadCallback` | 핀패드 응답/이벤트 CALLBACK 함수 포인터(§7). 핀패드를 쓰지 않으면 `nullptr` |
| `signpadCallback` | 사인패드 응답/이벤트 CALLBACK 함수 포인터(§8.5). 사인패드를 쓰지 않으면 `nullptr` (2026-09-08 추가) |
| `userContext` | CALLBACK 호출 시 그대로 돌려받을 임의 포인터(DLL은 해석하지 않음). 세 CALLBACK 모두에 동일하게 전달됨 |
| `outReaderId` | 성공 시 발급되는 `readerId`를 받을 출력 포인터. `nullptr` 불가 |

`readerCallback`/`pinpadCallback`/`signpadCallback`은 **셋 다 동시에 `nullptr`인 경우에만** 거부됩니다(2026-09-08부터 3자 조건) — 필요 없는 장비에는 해당 CALLBACK에 `nullptr`을 넘기면 됩니다.

| 반환값 | 의미 |
|---|---|
| `READER_OK` | 성공. `*outReaderId`에 유효한 식별자 채워짐 |
| `READER_ERR_INVALID_ARGUMENT` | `portNumber`/`baudRate`/`outReaderId`가 유효하지 않거나, `readerCallback`/`pinpadCallback`/`signpadCallback`이 셋 다 `nullptr` |
| `READER_ERR_PORT_NOT_FOUND` | 지정한 COM 포트 장치 없음 |
| `READER_ERR_PORT_ALREADY_OPEN` | 동일 포트가 이미 열려 있음(DLL 내부 또는 다른 프로세스) |
| `READER_ERR_PORT_OPEN_FAIL` / `READER_ERR_PORT_CONFIG_FAIL` | 그 외 포트 열기/통신 파라미터 설정 실패 |
| `READER_ERR_MAX_READER_COUNT` | 리더기 슬롯(최대 8개, 장비 종류 무관) 모두 사용 중 |

실패 시 CALLBACK은 호출되지 않고 `*outReaderId`도 쓰이지 않습니다 — 실패는 반환값으로만 확인하세요.

### 1.2 Reader_ClosePort — 포트 닫기

```cpp
int __stdcall Reader_ClosePort(int readerId);
```

포트와 관련 자원(수신 스레드, 핸들 등)을 정리합니다. 반환된 시점 이후로는 해당 리더기의 CALLBACK이 더 이상 발생하지 않습니다.

| 반환값 | 의미 |
|---|---|
| `READER_OK` | 성공. 이미 닫혀 있던 포트를 다시 닫아도 오류가 아니라 이 값(멱등) |
| `READER_ERR_INVALID_READER_ID` | 유효하지 않은 `readerId`(범위 밖 또는 사용 중이 아닌 슬롯) |
| `READER_ERR_COMMAND_NOT_ALLOWED` | 그 포트의 CALLBACK 안에서 호출함(아래 주의) — 포트는 닫히지 않고 그대로 열려 있음 |

> **주의 — CALLBACK 안에서는 어떤 포트도 닫지 마세요.** CALLBACK(리더기·핀패드·사인패드 모두)은 그 포트의 수신 스레드에서 호출됩니다. CALLBACK 안에서 `Reader_ClosePort`를 부르면 — 같은 포트든 다른 포트든 — DLL은 닫지 않고 즉시 `READER_ERR_COMMAND_NOT_ALLOWED`로 거부합니다. 같은 포트를 닫으면 DLL이 자기 자신(수신 스레드)의 종료를 기다리게 되고, 두 포트의 CALLBACK이 서로 상대 포트를 동시에 닫으면 서로의 종료를 기다려 둘 다 멈추기 때문입니다. 예를 들어 `READER_EVENT_RECEIVE_ERROR`를 받고 재연결(`Reader_ClosePort` → `Reader_OpenPort`)하려면, CALLBACK에서는 POS 쪽 플래그만 세우거나 메시지를 보내고, 실제 닫기·열기는 CALLBACK이 반환된 뒤 다른 스레드(예: UI 스레드)에서 하세요.

### 1.3 Reader_SendCommand — 명령 송신

```cpp
int __stdcall Reader_SendCommand(int readerId, unsigned char commandCode,
    const unsigned char* data, int dataLength);
```

전문을 조립해 송신합니다. **반환값은 "송신을 시작할 수 있었는지"에 대한 즉시 결과일 뿐, 리더기의 실제 업무 처리 결과가 아닙니다** — 업무 응답은 이후 CALLBACK(`READER_EVENT_RESPONSE`)으로 비동기 전달됩니다.

| 인자 | 의미 |
|---|---|
| `readerId` | 대상 리더기 식별자 |
| `commandCode` | 전문 구분 코드 1byte. `0x60`(초기화 요청)은 특별 취급됨(아래 참고) |
| `data` | 업무 Data 영역 포인터. `nullptr`이면 `dataLength`는 반드시 `0` |
| `dataLength` | `data`의 byte 길이(STX/Length/CommandCode/ETX/LRC 제외) |

| 반환값 | 의미 |
|---|---|
| `READER_OK` | 송신 성공(업무 처리 성공을 의미하지 않음) |
| `READER_ERR_BUSY` | 이미 다른 명령이 응답 대기 중. 멀티패드(리더기+핀패드가 같은 포트를 공유하는 장비) 구성에서는 핀패드 명령이 진행 중일 때도 이 코드로 거절됩니다(§6.4 "리더기/핀패드 크로스 BUSY" 참고) |
| `READER_ERR_COMMAND_NOT_ALLOWED` | 이미 초기화 진행 중에 또 초기화 요청 |
| `READER_ERR_PORT_NOT_OPEN` / `READER_ERR_PORT_CLOSING` | 포트가 열려 있지 않거나 닫히는 중 |
| `READER_ERR_SEND_FAIL` | 실제 송신 단계 실패(즉시 IDLE 복귀, §5 참고) |
| `READER_ERR_INVALID_ARGUMENT` / `READER_ERR_INVALID_LENGTH` / `READER_ERR_BUFFER_OVERFLOW` | 인자·프레임 길이 문제 |

**`0x60`(초기화 요청) 특별 취급**: `IDLE`/`WAITING_RESPONSE` 어느 상태에서든 항상 허용되며, 응답 대기 중이던 다른 명령이 있었다면 그 명령을 무효화합니다. `INITIALIZING` 상태에서만 거부됩니다.

### 핵심 제약

- 리더기·핀패드 슬롯 **최대 8개**(장비 종류 무관, 2026-08-06 2 → 8 확대), 서로 완전히 독립(한쪽 오류가 다른 쪽에 영향 없음).
- **자동 재연결 없음.** 케이블 분리 후에는 POS가 `Reader_ClosePort()` → `Reader_OpenPort()`를 명시적으로 다시 호출해야 합니다(§5).
- 핀패드를 함께 쓰는 경우의 추가 제약(크로스 BUSY, 응답 유실 트레이드오프)은 §6을 반드시 읽으세요.

---

## 2. CALLBACK

```cpp
typedef void (__stdcall *READER_CALLBACK)(
    int readerId, int eventType,
    unsigned char commandCode, const unsigned char* data,
    int dataLength, void* userContext);
```

> 2026-08-12: `resultCode` 파라미터를 제거했습니다 — `eventType`에서 항상
> 유도 가능한 중복 정보였기 때문입니다. `PINPAD_CALLBACK`의 3번째 파라미터는
> 같은 날 별도로 `result`에서 `commandCode`로 바뀌었습니다 — §7 참고.
>
> **2026-08-12 추가 — `commandCode`는 "그 자리는 항상 응답 코드"**: 과거
> `READER_EVENT_TIMEOUT`만 예외적으로 요청의 `commandCode`(예: `0x60`)를
> 담았으나, 이제 그 요청이 **기다리고 있던 응답 코드**(예: `0x70`)를 담도록
> 통일됐습니다. `READER_EVENT_FRAME_STALL`도 과거 항상 `0`이었으나, 정체된
> 프레임이 지금 기다리는 응답과 일치해 즉시 실패 처리된 경우에는 그 응답
> 코드가 실립니다(그 외에는 여전히 `0`).

> **2026-10-08 정리 — 이벤트별 `commandCode` 값**: 응답/프레임을 **받은** 이벤트(`RESPONSE`, `UNSOLICITED`, `LRC_ERROR`)는 **실제로 수신한 프레임의 코드**를 싣고, 응답을 **받지 못한** 이벤트(`TIMEOUT`, `FRAME_STALL`, `NAK`, `RECEIVE_ERROR`)는 POS가 **기다리던 응답 코드**(예: `0x2B` 요청이면 `0x3B`, 대기 중인 요청이 없으면 `0`)를 싣습니다. 후자는 모두 `commandCode`로 "내 요청이 실패했다"를 식별할 수 있습니다.

| 파라미터 | 의미 |
|---|---|
| `readerId` | 이벤트를 유발한 리더기 식별자 |
| `eventType` | 아래 이벤트 표 참고 |
| `commandCode` | 응답 전문 구분 코드(예: `0x70`). 없으면 `0`. `TIMEOUT`/`FRAME_STALL`/`NAK`/`RECEIVE_ERROR`는 기다리던 응답 코드(대기 중인 요청이 없으면 `0`)가, `RESPONSE`/`UNSOLICITED`/`LRC_ERROR`는 받은 프레임의 코드가 실립니다(위 안내 참고) |
| `data` | 응답 Data 시작 포인터. **첫 2byte가 SPEC 업무 응답 코드(00~23, ASCII)** — §3 참고. `RESPONSE`/`UNSOLICITED`일 때만 실리고 그 외 이벤트는 `nullptr` |
| `dataLength` | `data` byte 길이. 없으면 `0`이고 `data`는 `nullptr` |
| `userContext` | `Reader_OpenPort` 호출 시 넘긴 값 그대로 |

### 이벤트 종류 (`eventType`)

| 값 | 이름 | 발생 시점 |
|---:|---|---|
| 0 | `READER_EVENT_RESPONSE` | 명령의 최종 응답 정상 수신 |
| 1 | `READER_EVENT_TIMEOUT` | 응답 없이 타임아웃(일반 3초 / 거래 200초) — 즉시 IDLE 복귀. `commandCode`는 기다리던 응답 코드(2026-08-12부터) |
| 2 | `READER_EVENT_LRC_ERROR` | 수신 프레임 LRC 검증 실패. 손상된 프레임이 지금 기다리던 명령의 응답이 확실하면(2026-08-12부터) 명령 상태가 Timeout을 기다리지 않고 즉시 IDLE로 복귀하므로, 다음 명령을 곧바로 보내도 된다 — 무관한 프레임(예: 카드 감지 `0x76`이 손상된 경우)이면 기존처럼 원래 Timeout까지 대기한다 |
| 3 | `READER_EVENT_RECEIVE_ERROR` | 수신 오류(케이블 분리 등 포트 장애). `commandCode`는 기다리던 응답 코드(없으면 `0`) |
| 4 | `READER_EVENT_UNSOLICITED` | 리더기가 자발적으로 보낸 전문(카드 감지 `0x76` 등) |
| 5 | `READER_EVENT_FRAME_STALL` | 미완성 프레임이 1초간 정체되어 폐기(내부 재동기화 목적). 정체된 프레임이 지금 기다리던 명령의 응답이 확실하면(2026-08-12부터) 명령 상태가 즉시 IDLE로 복귀하고 `commandCode`에 그 응답 코드가 실린다 — 그렇지 않으면 기존처럼 명령 상태에 영향 없고 `commandCode = 0` |
| 6 | `READER_EVENT_NAK` | 요청 응답을 기다리는 중 리더기가 응답 대신 NAK(`0x15`) 프레임을 보냄(2026-10-08 추가, SPEC 미정의지만 실장비 관측). 해당 요청은 즉시 종료(IDLE 복귀)되어 바로 다음 명령을 보낼 수 있다. `data`는 없음 |

### 데이터 수명 규칙 (중요)

`data`는 **CALLBACK 함수가 실행되는 동안에만 유효**합니다. 반환 즉시 DLL이 버퍼를 0으로 지웁니다. 이후에도 필요하면 **콜백 내부에서 즉시 복사**하세요. CALLBACK은 리더기별 수신 스레드에서 동기 호출되므로, 내부에서 UI를 직접 건드리지 말고 복사한 데이터를 `PostMessage` 등으로 넘기세요.

---

## 3. 두 가지 응답 코드 체계 — 혼동 주의

| 구분 | `ReaderResult` (DLL 오류 코드) | SPEC 업무 응답 코드 |
|---|---|---|
| 전달 위치 | 함수 반환값, CALLBACK의 `eventType`(§2 참고) | `data`의 **첫 2byte** |
| 형식 | `int`, 음수(성공만 0) | ASCII 2문자(`"00"`~`"23"`) |
| 의미 | 포트 상태/BUSY 등 **통신 레벨** | 카드 오류/취소 등 **리더기 업무 레벨** |
| 해석 | DLL이 정의 | 리더기 SPEC — DLL은 그대로 전달만 함 |

`00`(정상) 외의 값이면 응답 Data에는 이 2byte만 담기고 나머지 업무 필드는 생략되는 것이 일반적입니다(상태확인 응답은 예외). 00~23 전체 코드 의미는 리더기 SPEC 문서를 참고하세요.

---

## 4. 오류 코드 (`ReaderResult`)

| 값 | 이름 | 의미 |
|---:|---|---|
| 0 | `READER_OK` | 성공 |
| -1001 | `READER_ERR_INVALID_ARGUMENT` | 함수 인자 검증 실패 |
| -1002 | `READER_ERR_MAX_READER_COUNT` | 리더기 슬롯(최대 8개) 모두 사용 중 |
| -1003 | `READER_ERR_INVALID_READER_ID` | 유효하지 않은 `readerId` |
| -1004 | `READER_ERR_BUSY` | 이미 다른 명령이 응답 대기 중 |
| -1005 | `READER_ERR_COMMAND_NOT_ALLOWED` | 초기화 진행 중 추가 명령 거부, 또는 사인패드 `0xA2`/`0xAC`를 `0xA1` 진행 중이 아닐 때 호출(2026-09-08 추가, §8.4 참고) |
| -1100 | `READER_ERR_PORT_NOT_FOUND` | 지정한 COM 포트 장치 없음 |
| -1101 | `READER_ERR_PORT_OPEN_FAIL` | 포트 열기 실패(그 외 사유) |
| -1102 | `READER_ERR_PORT_ALREADY_OPEN` | 동일 포트가 이미 열려 있음 |
| -1103 | `READER_ERR_PORT_NOT_OPEN` | 포트가 열려 있지 않음 |
| -1104 | `READER_ERR_PORT_CONFIG_FAIL` | 통신 파라미터 설정 실패 |
| -1105 | `READER_ERR_PORT_CLOSING` | 송신 시도 시점에 포트가 닫히는 중 |
| -1200 | `READER_ERR_SEND_FAIL` | 실제 송신 실패(즉시 IDLE 복귀) |
| -1300 | `READER_ERR_INVALID_LENGTH` | 프레임 길이 허용 범위 초과 |
| -1301 | `READER_ERR_BUFFER_OVERFLOW` | 프레임이 내부 버퍼 용량 초과 |
| -1400 | `READER_ERR_PINPAD_NOT_SUPPORTED` | 이 포트에 `pinpadCallback`이 등록되지 않음 |
| -1500 | `READER_ERR_SIGNPAD_NOT_SUPPORTED` | 이 포트에 `signpadCallback`이 등록되지 않음(2026-09-08 추가) |
| -1600 | `READER_ERR_READER_NOT_SUPPORTED` | 이 포트에 `readerCallback`이 등록되지 않음(2026-09-16 추가) |
| -1700 | `READER_ERR_FW_MODE_REJECTED` | 펌웨어 업데이트: 리더기가 업데이트 거절(미지원 등, §9) |
| -1701 | `READER_ERR_FW_TRANSFER_FAILED` | 펌웨어 업데이트: 전송 실패 — 연결·파일 확인 후 재시도 |
| -1702 | `READER_ERR_FW_RESULT_UNCONFIRMED` | 펌웨어 업데이트: 데이터는 다 보냈으나 종료 확인 못 함 — `0x61`로 버전 확인 |
| -1703 | `READER_ERR_FW_USER_CANCELLED` | 펌웨어 업데이트: `Reader_FirmwareUpdateCancel`로 취소 |
| -1900 | `READER_ERR_INTERNAL` | 분류 외 내부 오류 |

> 수신 오류/응답 타임아웃/미완성 프레임 정체/LRC 검증 실패는 함수 반환값이 아니라
> 항상 `READER_CALLBACK`의 `eventType`(`READER_EVENT_RECEIVE_ERROR`/`TIMEOUT`/
> `FRAME_STALL`/`LRC_ERROR`, 위 이벤트 종류 표 참고)으로만 통지됩니다.

2026-08-12: `READER_ERR_PINPAD_STEP_FAILED`(-1401)/`READER_ERR_PINPAD_TIMEOUT`(-1402)는 `PINPAD_CALLBACK` 전면 재설계로 `Pinpad_SendCommand`가 실제로 반환하는 경로가 완전히 사라져 제거했습니다(재번호 불필요). 실패 원인은 §7의 `PinpadEventType`로 통지됩니다.

핀패드 오류 코드 전체(결번 처리된 값 포함)와 상세 발생 조건은 §7, `DOC/개발문서/오류코드정의서.md` §3.7을 참고하세요.

---

## 5. 권장 연동 패턴 — 포트 오류 시 자동 재연결

`Reader_SendCommand`를 직접 호출하는 대신, 다음 흐름의 래퍼로 감싸는 것을 권장합니다(샘플 프로젝트의 `SendCommandSafe` 구현 참고).

1. `readerId`가 없으면 `Reader_OpenPort()`로 먼저 확보
2. `Reader_SendCommand()` 시도
3. `READER_ERR_PORT_NOT_OPEN`이면 `Reader_ClosePort()` → `Reader_OpenPort()` → 재시도 1회. 재오픈 성공 시 **새 `readerId`로 상태를 반드시 덮어쓰기**(옛 id 재사용 금지)
4. `READER_ERR_BUSY`는 복구 대상이 아님 — 이미 정상 진행 중인 명령이 있다는 뜻이므로 그대로 반환(여기서 Close하면 그 명령을 강제로 죽임)

포트 상태를 묻는 함수는 없습니다. 연결 상태를 화면에 표시하려면 `Reader_OpenPort` 성공, `RECEIVE_ERROR` 수신, `Reader_ClosePort` 호출을 POS가 직접 기록하세요.

---

## 6. 핀패드 연동 (2차 개발)

핀패드는 리더기와 별도의 Open 함수가 없습니다 — `Reader_OpenPort()` 호출 시 `pinpadCallback`을 등록하면 그 `readerId`로 핀패드 명령도 함께 보낼 수 있습니다.

### 6.1 포트 구성 — 별도 핀패드 vs 멀티패드

이 DLL이 다루는 핀패드는 두 가지 물리 구성으로 연결될 수 있으며, **DLL 사용법은 동일**하지만 동작 특성(특히 §6.4의 크로스 BUSY/응답 유실)이 다릅니다.

| 구성 | 설명 | Baud Rate | 크로스 BUSY 영향 |
|---|---|---|---|
| **별도 핀패드** | 리더기와 핀패드가 서로 다른 COM 포트에 연결된 별개 장치. `Reader_OpenPort()`를 리더기용/핀패드용으로 각각 한 번씩 호출해 서로 다른 `readerId` 2개를 확보합니다(리더기 쪽은 `pinpadCallback = nullptr`, 핀패드 쪽은 `readerCallback = nullptr`로 열면 됩니다). | 별도 57,600 |
| **멀티패드** | 리더기와 핀패드 기능이 **같은 COM 포트**를 공유하는 하나의 물리 장치. `Reader_OpenPort()`를 한 번만 호출해 `readerCallback`/`pinpadCallback`을 **모두** 등록하고, 같은 `readerId`로 `Reader_SendCommand`/`Pinpad_SendCommand`를 둘 다 사용합니다. | 115,200 |

Baud Rate는 장비 SPEC에 따르며 DLL이 강제하지 않습니다(§1.1) — 실제 연결 장비의 매뉴얼을 따르세요. 위 값은 이 DLL 개발 시 검증에 쓰인 장비 기준 참고값입니다.

### 6.2 포트 오픈 시 `pinpadCallback` 등록

```cpp
READER_CALLBACK myReaderCallback = ...;
PINPAD_CALLBACK myPinpadCallback = ...;
int readerId = 0;
int rc = Reader_OpenPort(3, 115200, myReaderCallback, myPinpadCallback, nullptr, &readerId);
```

`readerCallback`/`pinpadCallback` 중 하나만 필요하면 다른 하나에 `nullptr`을 넘기면 됩니다. 둘 다 `nullptr`이면 `READER_ERR_INVALID_ARGUMENT`로 거부됩니다.

### 6.3 명령 5종 사용법

```cpp
int __stdcall Pinpad_SendCommand(int readerId, unsigned char commandCode,
    const unsigned char* data, int dataLength);
```

| `commandCode` | 값 | `dataLength` | `data` 레이아웃 |
|---|---|---:|---|
| `PINPAD_CMD_INIT` | `0xD0` | 0 | 없음 |
| `PINPAD_CMD_PIN_PASSWORD` | `0xD1` | 1 | `MaxPinLength(1)` |
| `PINPAD_CMD_PIN_NUMBER` | `0xD2` | 1 | `MaxPinLength(1)` |
| `PINPAD_CMD_PIN_DES` | `0xD3` | 17 | `MaxPinLength(1) + WorkingKey(8) + ACN(8)` |
| `PINPAD_CMD_PIN_SEED` | `0xD4` | 13 | `MaxPinLength(1, 0~6만 허용) + RNUM(12)` |

`dataLength`는 표의 값과 **정확히 일치**해야 하며(초과/부족 모두 `READER_ERR_INVALID_ARGUMENT`), 화면 표시 문구(Line1/Line2)는 POS가 지정할 수 없습니다 — DLL이 명령별 고정 기본 문구를 항상 사용합니다. `PINPAD_CMD_PIN_DES`의 TMKID도 POS 입력 필드가 아니며 DLL이 내부적으로 `0x00` 고정 전송합니다.

성공 시 `READER_OK`를 반환하지만, 이는 **조합 시퀀스가 시작됐다는 뜻일 뿐** 완료를 의미하지 않습니다 — 실제 완료/실패/타임아웃은 `PINPAD_CALLBACK`(§7)으로 비동기 통지됩니다.

### 6.4 리더기/핀패드 크로스 BUSY

멀티패드(같은 포트 공유) 구성에서는 리더기 명령과 핀패드 명령이 서로를 막습니다 — 한쪽이 진행 중이면 다른 쪽 명령은 `READER_ERR_BUSY`로 거절됩니다.

- **예외**: 두 초기화 명령(리더기 `0x60`, 핀패드 `PINPAD_CMD_INIT`)은 상대방에게 막히지 않고, 상대방의 걸려있는 잔여 상태를 조용히 정리한 뒤 항상 시작됩니다.
- 별도 핀패드 구성(서로 다른 COM 포트)에서는 두 장치가 완전히 독립된 상태를 가지므로 이 크로스 BUSY가 실질적으로 발동하지 않습니다.

### 6.5 핀패드 진행 중 리더기 프레임 유실 — 반드시 숙지할 제약

**멀티패드 구성에서, 핀패드 명령이 진행 중인 동안 도착하는 리더기 프레임은 유실됩니다.** 여기에는 다음이 모두 포함됩니다.

- 리더기가 자발적으로 보내는 비요청 이벤트(카드 감지 등)
- **핀패드 명령을 보내기 직전에 이미 전송해 둔 리더기 명령의 정상 응답** — 이 경우 리더기 쪽은 `READER_EVENT_RESPONSE` 대신 `READER_EVENT_TIMEOUT`을 받게 됩니다.

§6.4의 크로스 BUSY 덕분에 핀패드 진행 중 **새로** 시도하는 리더기 명령은 애초에 거절되어 이 문제의 영향을 받지 않지만, **핀패드 명령을 보내기 직전에 이미 보내둔 리더기 명령**의 응답은 여전히 유실될 수 있습니다.

> **경고**: 이 DLL은 "PIN 입력이 진행되는 동안에는 POS가 리더기 명령을 새로 보내지 않는다"는 운영 방침을 전제로 이 트레이드오프를 감수하도록 설계되었습니다. 이 방침을 지키지 않고 리더기 명령과 핀패드 명령을 실제로 동시에 사용하면, 리더기 명령의 응답을 조용히 잃을 수 있습니다(오류 CALLBACK 없이 단지 타임아웃만 발생). 멀티패드 구성을 사용하는 POS는 **핀패드 명령을 보내기 전에 진행 중인 리더기 명령이 없는지 반드시 확인**하고, 핀패드 시퀀스가 완료(`PINPAD_CALLBACK` 수신)될 때까지 새 리더기 명령을 보내지 마세요.

---

## 7. `PINPAD_CALLBACK`

**2026-08-12 전면 재설계** — 이전 버전(3번째 파라미터 `result`, 실패 원인을 `PINPAD_EVENT_ERROR` 하나로 뭉쳐 3byte `failInfo` payload로 `data`에 싣던 설계)은 완전히 폐기됐습니다. 이 절이 이 문서에서 가장 크게 바뀐 부분이니, 기존에 `failInfo`/`data[2]`를 파싱하던 연동 코드가 있다면 반드시 아래 새 방식으로 갱신하세요.

```cpp
typedef void (__stdcall *PINPAD_CALLBACK)(
    int readerId, int eventType, unsigned char commandCode,
    const unsigned char* data, int dataLength, void* userContext);
```

`READER_CALLBACK`과 별도 타입입니다. 데이터 수명 규칙(§2 "데이터 수명 규칙")은 동일하게 적용됩니다 — `data`는 콜백 실행 중에만 유효하며, 이후 필요하면 콜백 내부에서 즉시 복사하세요.

| 파라미터 | 의미 |
|---|---|
| `readerId` | 이벤트를 유발한 리더기/핀패드 식별자 |
| `eventType` | 아래 이벤트 표 참고 — **POS는 이제 `data`를 파싱할 필요 없이 `eventType`으로 바로 분기하면 됩니다** |
| `commandCode` | POS가 `Pinpad_SendCommand(readerId, commandCode, ...)`에 넘긴 그 `PinpadCommandCode` 값(`0xD0`~`0xD4`) 그대로. 내부적으로 몇 단계(0xF1→0xF3→0xF7 등)를 거치든, 그 시퀀스에서 발생하는 모든 CALLBACK은 항상 이 값이 동일합니다 — POS는 내부 SPEC Fc/subCode를 몰라도 "이 이벤트가 어떤 명령에 관한 것인지" 이 값으로 알 수 있습니다 |
| `data` | `PINPAD_EVENT_RESPONSE`일 때만 실제 완료 데이터(명령별 상이). 그 외 모든 이벤트는 항상 `nullptr` |
| `dataLength` | `data`의 byte 길이. `data == nullptr`이면 `0` |
| `userContext` | `Reader_OpenPort` 호출 시 넘긴 값 그대로 |

### 이벤트 종류 (`eventType`)

과거 `PINPAD_EVENT_ERROR` 하나로 뭉쳐 있던 실패 원인이 리더기 `ReaderEventType`과 동일하게 원인별 최상위 이벤트로 승격됐습니다 — `failInfo`/`PinpadFailReason` 개념은 완전히 제거됐습니다.

| 값 | 이름 | 발생 시점 |
|---:|---|---|
| 0 | `PINPAD_EVENT_RESPONSE` | 조합 명령 정상 완료 (`data`에 완료 데이터) |
| 1 | `PINPAD_EVENT_TIMEOUT` | 응답 대기 시간 초과(ACK 3초 / PIN 입력 200초), 내부 복구 완료 후 |
| 2 | `PINPAD_EVENT_NAK` | NAK 수신(ACK 대기 단계는 1회 재전송 후에도 실패, PIN 입력 단계는 재전송 없이 즉시) |
| 3 | `PINPAD_EVENT_LRC_ERROR` | 수신 전문 LRC 불일치 |
| 4 | `PINPAD_EVENT_TAMPER` | Tamper(물리적 파손) 감지 |
| 5 | `PINPAD_EVENT_SEND_FAIL` | 포트 쓰기(송신) 실패 |
| 6 | `PINPAD_EVENT_RECEIVE_ERROR` | 포트 물리 장애(케이블 분리 등) — 진행 중이던 명령이 있으면 즉시 실패 처리됨 |
| 7 | `PINPAD_EVENT_FRAME_STALL` | 미완성 프레임 정체 — 정체된 프레임이 지금 기다리던 응답임이 확실할 때만 즉시 실패 처리됨 |

2026-08-12: `READER_ERR_PINPAD_STEP_FAILED`(-1401)/`READER_ERR_PINPAD_TIMEOUT`(-1402)은 이 재설계로 `Pinpad_SendCommand`가 실제로 반환하는 경로가 완전히 사라져 `ReaderErrors.h`에서 제거됐습니다(§4 참고) — 더 이상 존재하지 않는 값이니 참조하지 마세요.

---

## 8. 사인패드 연동 (3차 개발)

사인패드는 리더기와 별도의 Open 함수가 없습니다 — `Reader_OpenPort()` 호출 시 `signpadCallback`을 등록하면 그 `readerId`로 사인패드 명령도 함께 보낼 수 있습니다.

**DES 복호화 / MD5 검증 / 압축 해제 / Base64 디코딩은 전부 POS 몫입니다.** DLL은 `0xB2` 응답 Data(치환된 서명 데이터)를 가공 없이 그대로 넘깁니다 — DLL 내부에서 복호화·압축 해제·인코딩 변환을 수행하지 않습니다.

### 8.1 포트 오픈 시 `signpadCallback` 등록

```cpp
READER_CALLBACK myReaderCallback = ...;
SIGNPAD_CALLBACK mySignpadCallback = ...;
int readerId = 0;
int rc = Reader_OpenPort(3, 115200, myReaderCallback, nullptr, mySignpadCallback, nullptr, &readerId);
```

`pinpadCallback`을 함께 쓰지 않으면 `nullptr`을 넘기면 됩니다. 세 CALLBACK이 모두 `nullptr`이면 `READER_ERR_INVALID_ARGUMENT`로 거부됩니다.

### 8.2 명령 5종 사용법

```cpp
int __stdcall Signpad_SendCommand(int readerId, unsigned char commandCode,
    const unsigned char* data, int dataLength);
```

핀패드(`PinpadCommandCode`)와 달리 **DLL 자체 가상 코드를 쓰지 않습니다** — `commandCode`는 SPEC 실제 Command ID(`SignpadCommandCode`)를 그대로 씁니다. 사인패드는 명령 하나가 SPEC 전문 하나에 정확히 대응해 감출 조합 시퀀스가 없기 때문입니다.

| `commandCode` | 값 | Data |
|---|---|---|
| `SIGNPAD_CMD_INIT` | `0xA0` | VAN사 식별코드 2Byte(`"01"`, 이 배포에서 항상 고정) |
| `SIGNPAD_CMD_SIGN_INPUT` | `0xA1` | SPEC §5.2.1 그대로(해쉬코드/치환방식/DES TPK/메시지 4개) |
| `SIGNPAD_CMD_SIGN_SEND` | `0xA2` | 없음(`data = nullptr`, `dataLength = 0`) — `0xA1` 진행 중에만 허용 |
| `SIGNPAD_CMD_SIGN_CANCEL` | `0xAC` | 없음(`data = nullptr`, `dataLength = 0`) — `0xA1` 진행 중에만 허용 |
| `SIGNPAD_CMD_CASH_RANDOM` | `0xA6` | SPEC §6.4 그대로(요청구분/Working_Key/메시지 4개/난수) |

**Data 필드는 리더기(`Reader_SendCommand`)와 동일한 정책입니다** — DLL이 대신 채워 주는 고정 필드는 없고, POS가 SPEC이 정의한 Data를 그대로 채워 넘깁니다(핀패드가 고정폭 필드만 받는 것과 대조적입니다). DLL이 하는 일은 딱 두 가지뿐입니다: (1) 프레임 봉투(STX/Length/Command ID/ETX/LRC) 구성, (2) `0xA1`/`0xA6`의 메시지 필드 구간만 완성형 → 조합형으로 자동 변환. `0xA1`(77byte)/`0xA6`(117byte)은 길이나 FS(0x1C) 위치가 다르면 전송하지 않고 `READER_ERR_INVALID_ARGUMENT`를 반환합니다(2026-11-16부터) — 정확한 레이아웃은 §8.10 샘플 전문을 참고하세요.

### 8.3 자동 체이닝 — `0xA0`을 미리 보낼 필요가 없습니다

`SIGNPAD_CMD_SIGN_INPUT`(`0xA1`) 또는 `SIGNPAD_CMD_CASH_RANDOM`(`0xA6`)을 호출하면, **DLL이 내부적으로 먼저 `0xA0`을 보내 ACK를 받은 뒤에야** 실제 목표 전문을 전송합니다. POS는 이 명령 하나만 호출하면 됩니다 — `0xA0` 선행 처리를 POS가 직접 구현할 필요가 없습니다.

```cpp
// 틀린 예 — 불필요한 절차
Signpad_SendCommand(readerId, SIGNPAD_CMD_INIT, vanCode, 2);
// ... ACK CALLBACK 대기 ...
Signpad_SendCommand(readerId, SIGNPAD_CMD_SIGN_INPUT, signData, signDataLen);

// 맞는 예 — 이 호출 하나면 충분합니다
Signpad_SendCommand(readerId, SIGNPAD_CMD_SIGN_INPUT, signData, signDataLen);
```

내부 `0xA0` 단계는 성공해도 실패해도 별도 CALLBACK을 만들지 않습니다 — POS에게는 하나의 논리적 요청에 하나의 CALLBACK 시퀀스만 보입니다.

| 내부 `0xA0` 결과 | POS에 보이는 동작 |
|---|---|
| ACK | 노출 없음 — 조용히 실제 `0xA1`/`0xA6` 전송 |
| ESC(거부) | POS의 원래 요청이 `SIGNPAD_EVENT_REJECTED`로 즉시 실패 |
| 무응답(재전송 3회 소진) | `SIGNPAD_EVENT_TIMEOUT`으로 원래 요청이 실패 |

`Signpad_SendCommand(readerId, SIGNPAD_CMD_INIT, ...)`를 POS가 직접 호출하는 기존 경로는 이 체이닝과 무관하게 독립적으로 동작합니다.

### 8.4 `0xA2`/`0xAC` — `0xA1` 진행 중에만 유효한 "찌르기" 명령

`SIGNPAD_CMD_SIGN_SEND`(`0xA2`)와 `SIGNPAD_CMD_SIGN_CANCEL`(`0xAC`)은 새 명령 사이클을 열지 않습니다 — 이미 `0xA1`이 진행 중이고 좌표 스트림이 시작된 상태에서만 허용되는 "찌르기"입니다. 이 상태가 아닐 때 호출하면 `READER_ERR_COMMAND_NOT_ALLOWED`(-1005)로 즉시 거부됩니다. **또한 Data를 실으면(즉 `data != nullptr` 또는 `dataLength != 0`) `READER_ERR_INVALID_ARGUMENT`로 거부됩니다** — 이 두 명령은 SPEC상 Data가 없는 명령이며, `Signpad_SendCommand`에는 Data를 전송할 경로 자체가 없습니다.

### 8.5 `SIGNPAD_CALLBACK`

```cpp
typedef void (__stdcall *SIGNPAD_CALLBACK)(
    int readerId, int eventType, unsigned char commandCode,
    const unsigned char* data, int dataLength, void* userContext);
```

데이터 수명 규칙(§2 "데이터 수명 규칙")은 동일하게 적용됩니다.

**`commandCode`의 의미가 핀패드와 다릅니다 — 반드시 숙지하세요.** 세 장비를 함께 쓰는 POS가 가장 헷갈리는 지점입니다.

| 장비 | `commandCode` 규약 | 이유 |
|---|---|---|
| 리더기(`READER_CALLBACK`) | **수신한 실제 응답 코드**(예: `0x70`) | SPEC 실제 코드를 그대로 주고받는다 |
| 핀패드(`PINPAD_CALLBACK`) | **POS가 요청한 가상 코드 고정**(`0xD0`~`0xD4`) | POS는 내부 SPEC Fc/subCode를 모른다 — DLL이 부여한 안정적인 값을 대신 돌려준다 |
| 사인패드(`SIGNPAD_CALLBACK`) | 리더기와 동일하게 **수신한 실제 응답 코드**(`0xA0`/`0xB2`/`0xBC`/`0xB6`) | 사인패드도 SPEC 실제 코드를 그대로 주고받으며, 하나의 요청(`0xA1`)이 `0xB2`/`0xBC` 두 결과로 갈리므로 응답 코드가 실려야 구분 가능하다 |

| 이벤트 | `commandCode` | `data` |
|---|---|---|
| `RESPONSE` (`0xA0` ACK) | `0xA0`(요청 코드 그대로) | `nullptr` |
| `RESPONSE` (`0xA2`/`0xAC` 종결) | `0xB2` / `0xBC` | `0xB2` 응답 Data(서명 데이터 등). `0xBC`는 `nullptr` |
| `RESPONSE` (`0xA6`) | `0xB6` | 응답 Data |
| `REJECTED` (`0xA0` ESC) | `0xA0` | `nullptr` |
| `COORD` / `COORD_CLEAR` | `0xB1`(좌표 전문 코드) | `COORD`만 `{x, y}` `dataLength = 2`, `COORD_CLEAR`는 `nullptr` |
| 그 외 실패 계열 | 기다리고 있던 응답 코드 | `nullptr` |

### 이벤트 종류 (`eventType`)

0~7은 `PinpadEventType`과 동일한 자리를 씁니다(4번만 `REJECTED`로 의미가 갈립니다 — 사인패드는 Tamper 개념이 없고, `0xA0` 요청이 ESC로 거부되는 경우가 그 자리를 대신합니다). 8~9는 사인패드 전용(좌표 스트림, 오류가 아닌 정상 이벤트)입니다.

| 값 | 이름 | 발생 시점 |
|---:|---|---|
| 0 | `SIGNPAD_EVENT_RESPONSE` | 유일한 정상 완료. `commandCode`로 결과 구분 |
| 1 | `SIGNPAD_EVENT_TIMEOUT` | 단계 응답 대기 시간 초과. 종료 후 초기화 전문(`0xA0`) 복구 재전송이 내부적으로 자동 수행됨(POS에 노출 안 됨) |
| 2 | `SIGNPAD_EVENT_NAK` | 서명 데이터 크기 초과 |
| 3 | `SIGNPAD_EVENT_LRC_ERROR` | 수신 전문 LRC 불일치(좌표 프레임 `0xB1`의 LRC 오류는 해당 좌표 1개만 조용히 폐기 — CALLBACK 발생 안 함) |
| 4 | `SIGNPAD_EVENT_REJECTED` | `0xA0` 요청에 ESC 응답 — VAN사 식별코드 불일치 |
| 5 | `SIGNPAD_EVENT_SEND_FAIL` | 포트 쓰기(송신) 실패 |
| 6 | `SIGNPAD_EVENT_RECEIVE_ERROR` | 포트 물리 장애(케이블 분리 등) |
| 7 | `SIGNPAD_EVENT_FRAME_STALL` | 미완성 프레임 정체 |
| 8 | `SIGNPAD_EVENT_COORD` | `0xA1` 진행 중 좌표(`0xB1`) 수신. `data = {x, y}`, `dataLength = 2` |
| 9 | `SIGNPAD_EVENT_COORD_CLEAR` | `0xA1` 진행 중 좌표가 전체 Clear(`0xEE`/`0xEE`)일 때. `data = nullptr` |

### 8.6 좌표 CALLBACK 안에서 무거운 작업 금지 — 권장 렌더링 패턴

좌표 CALLBACK(`SIGNPAD_EVENT_COORD`)은 프레임 1개당 정확히 1회, **리더기 수신 스레드에서 직접** 호출됩니다. 초당 수십~수백 회 발생할 수 있으므로, **CALLBACK 안에서 UI를 직접 갱신하거나 다른 무거운 작업을 하면 안 됩니다** — 수신 스레드가 지연되면 다음 좌표 처리와 다른 이벤트 처리까지 함께 밀립니다.

권장 패턴은 리더기 CALLBACK에 이미 적용된 "잠금(lock) + 버퍼 push, 실제 렌더링은 별도 타이머"입니다.

```cpp
// SIGNPAD_CALLBACK 구현부 — 잠금 하에 좌표만 버퍼에 push하고 즉시 반환
void __stdcall OnSignpadEvent(int readerId, int eventType, unsigned char commandCode,
    const unsigned char* data, int dataLength, void* userContext)
{
    if (eventType == SIGNPAD_EVENT_COORD && dataLength == 2)
    {
        CriticalSectionGuard guard(g_coordLock);   // 짧게만 보유
        g_coordBuffer.push_back({ data[0], data[1] });   // 즉시 복사(수명 규칙 §2)
        return;   // UI를 여기서 직접 그리지 않는다
    }
    if (eventType == SIGNPAD_EVENT_COORD_CLEAR)
    {
        CriticalSectionGuard guard(g_coordLock);
        g_coordBuffer.clear();
        return;
    }
    // ... 그 외 이벤트는 PostMessage로 UI 스레드에 위임(§2와 동일 패턴) ...
}

// 별도 UI 타이머(예: MFC OnTimer, 16~33ms 주기)에서만 실제 렌더링 수행
void CMyDlg::OnRenderTimer()
{
    std::vector<POINT> snapshot;
    {
        CriticalSectionGuard guard(g_coordLock);
        snapshot.swap(g_coordBuffer);   // 잠금은 스냅샷을 뜨는 짧은 순간만
    }
    if (!snapshot.empty())
    {
        DrawStrokes(snapshot);   // 실제 화면 그리기는 잠금 밖에서
    }
}
```

C#/WinForms에서도 동일한 구조를 씁니다 — CALLBACK(수신 스레드)에서는 `lock` 하에 좌표를 큐에 넣기만 하고, `Timer`(UI 스레드) 이벤트에서 큐를 비우며 그립니다. `BeginInvoke`/`PostMessage`로 좌표 하나하나를 즉시 UI 스레드에 넘기는 방식은 초당 수백 건의 메시지 폭주를 유발할 수 있어 권장하지 않습니다 — 반드시 버퍼링 후 타이머로 배치 렌더링하세요.

### 8.7 종결 이벤트 이후 도착하는 `COORD`/`COORD_CLEAR`는 무시하세요

`0xA1` 타임아웃 등으로 종결 CALLBACK(`SIGNPAD_EVENT_TIMEOUT` 등)을 받은 이후에도, 내부 복구 처리(§8.3 유사 메커니즘, 최대 1초) 동안 사인패드 상태가 잠시 `RUNNING`으로 유지되며 그 사이 늦게 도착한 좌표가 `SIGNPAD_EVENT_COORD` CALLBACK으로 전달될 수 있습니다. **POS는 종결 CALLBACK을 받은 이후 도착하는 `COORD`/`COORD_CLEAR`를 무시해야 합니다** — 서명 세션이 이미 논리적으로 끝났다고 간주하고, 화면에 반영하지 마세요. 상태 오염이나 데이터 유실은 없는 정상적인 경계 케이스입니다.

### 8.8 `0xA1` 진행 중 최대 30초간 리더기 프레임이 유실됩니다 (중요)

**멀티패드 구성에서, 사인패드가 서명 대기(`0xA1` 진행 중, 최대 30초) 상태인 동안 도착하는 리더기 프레임은 유실됩니다.** 핀패드에서 이미 승인된 것과 같은 성질의 트레이드오프이나, 구간이 훨씬 깁니다(핀패드는 명령별 최대 200초 SW 타임아웃이지만 실제 응답은 통상 매우 빠르고, 사인패드는 "고객이 서명을 완성할 때까지"라는 성격상 30초 전체가 정상적으로 소요될 수 있습니다).

- 리더기·핀패드·사인패드 사이의 3자 cross-BUSY(§6.4와 동일한 원리가 3자로 확장됨, `DOC/개발문서/API명세서.md` §13 참고) 덕분에, 사인패드 진행 중 **새로** 보내려는 리더기 명령은 일반 명령이든 초기화(`0x60`)든 애초에 `READER_ERR_BUSY`로 거절되어 이 유실의 영향을 받지 않습니다 — 초기화 명령도 예외가 아닙니다(§8.9 참조, 다른 장비가 진행 중이면 초기화도 즉시 거절됩니다).
- 다만 **사인패드 명령을 보내기 직전에 이미 접수돼 물리적으로 전송까지 끝난 리더기 명령의 정상 응답**과 **비요청 카드 감지 이벤트(`0x76`)**는 여전히 유실될 수 있습니다(이 경우 리더기 쪽은 `READER_EVENT_RESPONSE` 대신 `READER_EVENT_TIMEOUT`을 받습니다) — 이건 이미 전송이 끝난 뒤라 cross-BUSY로 막을 수 없는 경우입니다.

> **경고**: §6.5(핀패드)와 동일하게, 이 DLL은 "고객 입력이 진행되는 동안 POS가 리더기 명령을 새로 보내지 않는다"는 운영 방침을 전제로 이 트레이드오프를 감수하도록 설계되었습니다. 사인패드를 사용하는 POS는 서명 시퀀스가 완료(`SIGNPAD_CALLBACK` 종결 이벤트 수신)될 때까지 새 리더기 명령을 보내지 마세요.

### 8.9 초기화 명령 3종은 자기 자신의 잔여 상태만 선점합니다 — 다른 장비가 진행 중이면 초기화도 BUSY로 거절됩니다

멀티패드(같은 포트 공유) 구성에서 리더기 `0x60`, 핀패드 `PINPAD_CMD_INIT`, 사인패드 `SIGNPAD_CMD_INIT` 세 초기화 명령은 **자기 자신과 같은 종류의 장비가 걸려 있을 때만** 그 잔여 상태를 무조건 선점합니다(예: 리더기가 이미 자기 자신의 명령을 처리 중이어도 리더기 초기화 `0x60`은 항상 수락됩니다). **다른 두 장비 중 하나가 진행 중이면, 초기화 명령도 예외 없이 `READER_ERR_BUSY`로 즉시 거절되고 물리적으로 전송조차 되지 않습니다.**

예를 들어 사인패드가 서명 대기(`0xA1` 진행) 중일 때 POS가 리더기 `0x60`을 보내면 `READER_ERR_BUSY`를 즉시 반환합니다 — 사인패드는 전혀 건드려지지 않고 그대로 서명 대기 상태를 유지합니다. 사인패드를 정리하려면 POS가 사인패드 자신의 초기화(`SIGNPAD_CMD_INIT`)를 보내야 하고, 리더기를 초기화하려면 먼저 사인패드 시퀀스가 끝나기를 기다려야 합니다.

> **POS가 "지금 이 포트에 뭐가 걸려 있는지 모를 때"의 복구 지침**: 세 초기화 명령을 순서대로 시도하세요(리더기 `0x60` → 핀패드 `PINPAD_CMD_INIT` → 사인패드 `SIGNPAD_CMD_INIT`). 한 장비가 진행 중이면 그 장비의 초기화는 통과하고 나머지 둘의 초기화는 그동안 BUSY를 반환합니다 — 그 장비가 끝난 뒤 남은 초기화를 재시도하세요. 3자 cross-BUSY(§8.8/§6.4) 때문에 같은 포트에서 동시에 두 개 이상이 진행 중일 수는 없으므로, 이 순서를 반복하면 항상 전체 포트를 알려진 상태로 되돌릴 수 있습니다.
>
> 과거 버전에서는 한 장비의 초기화가 다른 장비의 잔여 상태까지 대신 정리하는 기능이 있었으나, 실장비 검증에서 그 정리 과정이 다른 장비의 정상 응답 프레임을 오염시켜 응답 유실을 일으키는 문제가 발견되어 완전히 제거되었습니다.

### 8.10 샘플 전문 5종 (실장비 실측, `COM62`)

아래는 실제 사인패드 장비에서 캡처한 전문입니다. POS 자체 구현을 바이트 단위로 대조할 때 참고하세요. `STX=0x02`, `ETX=0x03`이며, Length는 2Byte(Command ID부터 ETX까지의 길이)입니다.

**1) 초기화 요청 `0xA0`**

```
요청 : 02 00 04 a0 30 31 03 a6
응답 : 02 00 02 06 03 07
```

**2) 서명 입력 요청 `0xA1`** (요청 79Byte, 이하 조합형 변환 후 실측 바이트)

```
요청(발췌):
02 00 4f a1 30 42 34 56 26 09 07 13 02 00 ac e1
a1 77 b7 69 b7 b3 9d 62 d0 61 ad 41 b6 61 1c 8b
71 b4 82 3a 20 20 20 20 20 20 20 20 20 20 20 1c
20 20 20 20 20 20 20 31 30 30 2c 30 30 30 b6 a5
1c 20 20 20 20 20 20 20 20 20 20 20 20 20 20 20
20 03 24

응답(좌표 스트림, 발췌 — 0xB1 프레임이 연속 도착):
02 b1 31 24 03 a7 02 b1 32 24 03 a4 02 b1 33 24
03 a5 02 b1 34 24 03 a2 02 b1 35 24 03 a3 02 b1
36 24 03 a0 ...

응답(자동 종료, 0xB2):
02 00 55 b2 47 53 50 35 31 33 30 31 30 31 20 20
20 20 20 20 00 20 75 58 64 6e 46 54 7a 68 78 58
78 63 49 63 7a 32 47 59 48 58 62 57 55 52 45 52
45 50 4e 49 41 3d 1c 20 20 20 20 20 20 20 20 20
20 20 20 20 20 20 20 20 20 20 20 20 20 20 20 20
20 20 20 20 20 20 03 90
```

**3) 서명 전송 요청 `0xA2`**

```
요청 : 02 00 02 a2 03 a3
응답 : 02 00 4d b2 47 53 50 35 31 33 30 31 30 31 20 20
       20 20 20 20 00 18 41 4a 63 35 48 43 59 69 4e 45
       53 6d 66 75 75 72 5a 7a 32 68 30 77 3d 3d 1c 20
       20 20 20 20 20 20 20 20 20 20 20 20 20 20 20 20
       20 20 20 20 20 20 20 20 20 20 20 20 20 20 20 03
       f1
```

**4) 서명 취소 요청 `0xAC`**

```
요청 : 02 00 02 ac 03 ad
응답 : 02 00 02 bc 03 bd
```

**5) 현금카드 입력 요청(난수) `0xA6`**

```
요청(발췌):
02 00 77 a6 30 32 36 30 39 30 37 31 33 30 37 32
32 30 30 30 30 20 20 20 20 20 20 20 20 20 20 20
20 20 20 20 20 1c d1 65 8b 71 c4 61 97 61 ac 73
b7 b3 b6 61 a0 77 1c 20 20 20 20 20 20 20 20 20
20 20 20 20 20 20 20 1c 20 20 20 20 20 20 20 20
20 20 20 20 20 20 20 20 1c 42 37 31 33 34 30 38
41 44 36 34 39 37 41 33 32 33 41 41 37 43 32 46
32 36 44 35 39 35 33 37 45 03 22

응답(발췌):
02 00 b9 b6 31 30 30 36 35 32 37 32 38 39 38 33
31 34 30 36 32 31 35 36 33 30 30 30 30 30 30 32
... (중략) ...
32 37 38 46 34 35 30 31 30 31 59 03 2e
```

---

## 9. 리더기 펌웨어 업데이트 (XMODEM, 2026-12-03 추가)

```cpp
typedef void (__stdcall *XMODEM_PROGRESS_CALLBACK)(int readerId, int sentBytes, int totalBytes, void* userContext);

int __stdcall Reader_FirmwareUpdateXmodem(int readerId, const unsigned char* firmware, int firmwareLength,
                                          XMODEM_PROGRESS_CALLBACK progress, void* userContext, int* outDetail);
int __stdcall Reader_FirmwareUpdateCancel(int readerId);
```

이미 연 포트(`readerId`)에서 `XMMOD` 요청부터 XMODEM 전송 끝(EOT)까지 이 함수 하나가 수행하고 반환합니다(블로킹). 포트를 닫았다 다시 열 필요가 없고 `readerId`도 그대로입니다. 업데이트 방식 지원 여부(`CKMOD`)는 필요하면 미리 `Reader_SendCommand(0x0D, "05CKMOD")`로 확인하세요. `XMMOD`를 `Reader_SendCommand`로 직접 보내지 마세요.

- **호출**: UI 스레드가 아닌 작업 스레드에서 호출하세요. CALLBACK 안에서 호출하면 `READER_ERR_COMMAND_NOT_ALLOWED`. 그 포트에 `readerCallback`이 등록돼 있어야 합니다.
- **펌웨어**: 메모리 바이트 배열, 1바이트 ~ 4MiB. 반환할 때까지 버퍼를 유지하세요. DLL은 내용을 로그에 남기지 않습니다.
- **진행률**: `progress`(NULL 가능)는 이 함수를 호출한 스레드에서 불립니다. 첫 통지 0, 마지막 통지 전체 크기, 그 사이는 0.2초 이상 간격입니다. `sentBytes`는 리더기가 ACK한 바이트 수입니다.
- **취소**: 다른 스레드(또는 진행률 CALLBACK 안)에서 `Reader_FirmwareUpdateCancel(readerId)`. 즉시 반환하며, 업데이트 함수가 리더기에 CAN을 보내고 `-1703`으로 반환합니다.
- **진행 중 다른 명령**: 같은 `readerId`의 `Reader_SendCommand`(초기화 포함)·`Pinpad_SendCommand`·`Signpad_SendCommand`는 `READER_ERR_BUSY`. 다른 `readerId`는 영향이 없습니다. 반대로 다른 명령이 진행 중이면 업데이트가 `READER_ERR_BUSY`로 거절됩니다.
- **진행 중 CALLBACK**: 그 포트에서는 `READER_EVENT_RECEIVE_ERROR`(포트 장애)만 나옵니다. 카드 감지 등 다른 이벤트는 나오지 않습니다.
- **반환 후**: 성공·실패와 관계없이 반환 시점에 다음 명령을 바로 보낼 수 있습니다. `READER_OK`여도 리더기는 그 뒤에 새 펌웨어를 적용하며 재기동합니다. 아래 순서로 재기동을 확인하세요.

**업데이트 후 재기동 확인 (앱에서 수행)**

리더기는 재기동 완료를 따로 알리지 않습니다. `0x61`로 확인합니다.

1. 업데이트 전에 `0x61`을 보내 응답의 버전을 저장합니다.
2. `READER_OK` 반환 후 약 3초 간격으로 `0x61`을 반복합니다(이전 `0x61`의 응답 또는 `TIMEOUT`을 받은 뒤 다음 전송).
3. 다음 중 하나면 완료입니다.
   - 응답 버전이 저장한 버전과 다름
   - `TIMEOUT`이 한 번 이상 있었고, 그 뒤 응답이 옴(같은 버전을 다시 쓴 경우)
4. 응답이 오는데 버전이 이전과 같고 `TIMEOUT`이 아직 없었으면 계속 반복합니다. 리더기에 따라 재기동 전 잠시 이전 버전으로 응답합니다.
5. 3분이 지나도 완료되지 않으면 종료하고, 리더기 전원을 다시 켠 뒤 `0x61`로 확인하도록 안내합니다.

| 리더기(실측) | 펌웨어 | 전송 시간 | 재기동 후 응답까지 |
|---|---|---|---|
| SDR-300 | 196KB | 약 23초 | 약 9초 |
| TCP-11 | 502KB | 약 65초 | 약 9초 |
| DP636X | 1.5MB(`.tar`) | 약 3분 37초 | 16~45초(직후 약 2초간 이전 버전으로 응답) |

펌웨어 파일(`.bin`, `.tar` 등)은 내용을 가공하지 말고 파일 그대로 전달하세요.

| 반환값 | `outDetail` |
|---|---|
| `READER_OK` | 0 |
| `-1700` 업데이트 거절 | 리더기 응답코드(예: 9, 22, 23. 숫자가 아니면 -1) |
| 그 외 | 0 |

## 10. 알려진 제약

- 자동 재연결 없음(§1, §5) · 리더기·핀패드·사인패드 슬롯 최대 8개(장비 종류 무관) · x86/x64 제공 — POS와 같은 비트의 DLL 사용(C#은 AnyCPU 불가)
- 기본 로그 정책상 일부 응답 Data가 마스킹되어 기록되지만 완전한 무노출은 보장하지 않습니다 — 로그 파일 접근 권한 관리는 POS/운영 환경 책임입니다
- 핀패드 진행 중 리더기 응답이 유실될 수 있는 제약은 §6.5를 반드시 읽으세요
- **사인패드 서명 데이터는 리더기/핀패드용으로 마련된 기존 로그 마스킹 예외 대상이 아닙니다** — `0xB2` 서명 데이터가 로그에 노출될 수 있으므로, 로그 파일 접근 권한 관리에 더 유의하세요
- 사인패드 `0xA1` 진행 중 리더기 응답이 유실될 수 있는(최대 30초, 핀패드보다 긴 창) 제약은 §8.8을 반드시 읽으세요
