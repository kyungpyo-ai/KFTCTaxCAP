# KFTCReaderDLL 배포 산출물 (x86 / x64, Release)

이 폴더는 POS 프로그램(MFC/C/C++/C#) 연동을 위한 `ReaderSerial` DLL 배포 산출물이다.
Release 빌드. 루트의 DLL/lib은 x86(Win32), `x64/` 폴더는 x64용이다. 헤더(`ReaderSerial.h`)는 공용이다. POS와 같은 비트의 DLL을 사용한다(2026-11-16 x64 추가 - 빌드·하드웨어 없는 시험 325건 통과, x64 실장비 시험은 미실시).

**2026-12-03**: 리더기 펌웨어 업데이트(XMODEM) `Reader_FirmwareUpdateXmodem`/`Reader_FirmwareUpdateCancel`과 오류코드 `-1700`~`-1703` 추가(2026-12-09 8종→4종 통합)(기존 함수·CALLBACK 변경 없음). 하드웨어 없는 시험 349건 통과(x86 Debug/Release, x64 Release). 상세는 `docs/API명세서.md` §17, `docs/DLL연동가이드.md` §9. `docs/ReaderSerial_연동SPEC.docx`에는 아직 반영하지 않았다.

**버전: 3차 개발(사인패드 SPEC 연동) 반영판, 2026-09-08.** 2차 개발(핀패드) 산출물 대비 다음이 추가되었다.

- `Reader_OpenPort`가 5-인자에서 6-인자로 변경됨: `Reader_OpenPort(int portNumber, int baudRate, READER_CALLBACK readerCallback, PINPAD_CALLBACK pinpadCallback, SIGNPAD_CALLBACK signpadCallback, void* userContext, int* outReaderId)`. `readerCallback`/`pinpadCallback`/`signpadCallback`은 각각 단독으로 `nullptr`을 넘길 수 있으나(해당 장비 미사용 포트), 셋 다 `nullptr`이면 `READER_ERR_INVALID_ARGUMENT`.
- 공개 함수가 5개에서 6개로 늘어남: 기존 4종 + `Pinpad_SendCommand`에 `Signpad_SendCommand`(사인패드 명령 5종 전송: 초기화/서명 입력/서명 전송/서명 취소/현금카드 입력) 추가.
- `SIGNPAD_CALLBACK` 델리게이트/함수 포인터 타입 신설. 서명 입력 중에는 `SIGNPAD_EVENT_COORD`/`SIGNPAD_EVENT_COORD_CLEAR`로 실시간 좌표를 스트리밍한다(다른 이벤트와 달리 상태를 바꾸지 않는 정상 경로).
- `Signpad_SendCommand(SIGNPAD_CMD_SIGN_INPUT, ...)` 한 번만 호출하면 내부적으로 초기화(`0xA0`)를 자동 선행하는 "자동 체이닝"이 동작한다 — POS가 `0xA0`을 미리 보낼 필요 없음.
- 리더기·핀패드·사인패드 세 장비가 한 포트를 공유할 때 상호 무효화(6방향) 및 명령 진행 중 상대 장비 명령을 `READER_ERR_BUSY`로 거절하는 크로스 BUSY가 적용된다. 사인패드 서명 입력(`0xA1`) 진행 중(최대 30초) 도착하는 리더기 프레임은 유실될 수 있다는 기존 핀패드 트레이드오프와 동일한 제약이 사인패드에도 적용된다.

사인패드를 쓰지 않는 기존 연동은 `signpadCallback`에 `nullptr`을 넘기면 이전과 동일하게 동작한다 — 이 갱신으로 인한 리더기/핀패드 전용 연동 쪽 동작 변경은 없다.

## 구성

- `ReaderSerial.dll` — 배포용 바이너리 (Win32 Release, MSBuild `ReaderSerial.sln` `/p:Configuration=Release /p:Platform=Win32` 산출물)
- `ReaderSerial.lib` — C/C++ 빌드 시 링크하는 임포트 라이브러리(C#은 불필요)
- `x64/ReaderSerial.dll`, `x64/ReaderSerial.lib` — x64 빌드(`/p:Platform=x64`) 산출물
- `ReaderSerial.pdb`, `x64/ReaderSerial.pdb` — 같은 빌드의 디버그 심볼. 장애 분석(덤프·호출 스택)용. 장애 분석은 앱(TaxCAP)에서 하므로 DLL과 함께 앱에 전달한다(POS 매장 설치본에는 넣지 않아도 된다). DLL과 같은 빌드에서 나온 PDB만 맞으므로 DLL을 갱신할 때 항상 함께 갱신한다
- `ReaderSerial.h` — 공개 API 헤더 (7개 함수: `Reader_OpenPort`/`Reader_ClosePort`/`Reader_SendCommand`/`Pinpad_SendCommand`/`Signpad_SendCommand`/`Reader_FirmwareUpdateXmodem`/`Reader_FirmwareUpdateCancel`, `XMODEM_PROGRESS_CALLBACK`, `READER_CALLBACK`/`PINPAD_CALLBACK`/`SIGNPAD_CALLBACK` 시그니처, `ReaderEventType`/`PinpadEventType`/`SignpadEventType`/`PinpadCommandCode`/`SignpadCommandCode` 등)
- `docs/ReaderSerial_연동SPEC.docx` — **외부 업체 전달용 메인 문서.** API 6종/CALLBACK 3종/오류코드/핀패드·사인패드 연동 절차/권장 연동 패턴만 간결하게 정리(샘플 소스와 함께 보는 것을 전제로 상세 근거는 생략)
- `docs/DLL연동가이드.md` — 위 docx의 원본(마크다운)
- `docs/API명세서.md`, `docs/오류코드정의서.md` — 내부 상세 레퍼런스(파일:줄 단위 근거 포함, 필요 시에만 참고 — 외부 배포 시 생략 가능)

## `.def` 파일에 대하여

이 프로젝트는 `ReaderSerial.h`의 `READER_API` 매크로(`__declspec(dllexport)`/`__declspec(dllimport)`)로 7개 공개 함수를 export하므로 `.def` 파일이 없어도 빌드/링크에 아무 문제가 없다(`ReaderSerial.lib`가 정상적으로 생성되어 이 폴더에 포함되어 있음). 별도로 `.def` 파일을 요구하는 특별한 사유(예: 특정 이름으로 ordinal export가 필요한 레거시 연동)가 생기기 전까지는 `.def` 파일을 추가하지 않는다 — CLAUDE.md "필요 이상으로 만들지 않는다" 원칙에 따른 결정이다.

## 연동 예제 소스 위치

이 폴더에는 예제 소스 전체를 복사하지 않았다. 실제 소스는 저장소의 다음 경로에 있다.

- MFC 연동 예제: `src/ReaderSerialTestUI/` (`ReaderSerialTestUI.vcxproj`, Platform Toolset v143) — 리더기/핀패드 패널에 더해 사인패드 패널(명령 5종, 서명 캔버스 실시간 렌더링 포함)을 포함하며, 실장비로 실제 서명/키 입력까지 포함해 검증됨.
- C# P/Invoke 연동 예제: `src/ReaderSerialCSharpSample/` (`ReaderSerialCSharpSample.csproj`, `net48`/`PlatformTarget=x86`) — `SIGNPAD_CALLBACK` P/Invoke 델리게이트와 사인패드 명령 5종 UI(서명 캔버스 포함)가 구현·빌드 검증됨.

두 예제 모두 `DOC/개발문서/실행계획서.md`의 Phase 10(P10-1/P10-1b/P10-2)에서 실장비 대상으로 검증된 최소 시나리오(포트 열기 → 명령 전송 → CALLBACK 수신 → 닫기, 포트 계열 오류 시 자동 재연결 래퍼 `SendCommandSafe` 포함)를 담고 있고, `DOC/개발문서/실행계획서_핀패드.md`의 Phase 17에서 핀패드 명령 5종, `DOC/개발문서/실행계획서_사인패드.md`의 Phase 25에서 사인패드 명령 5종 지원이 추가되었다.

## 참고

이 DLL은 시리얼 통신 제어(포트 열기/닫기, 전문 프레이밍, 명령 상태 관리)만 담당하며 승인/취소 등 업무 로직은 범위 밖이다. 자세한 요구사항은 저장소의 `DOC/개발문서/PRD.md`(1차 개발, 리더기), `DOC/개발문서/PRD_핀패드.md`(2차 개발, 핀패드), `DOC/개발문서/PRD_사인패드.md`(3차 개발, 사인패드)를 참고한다.
