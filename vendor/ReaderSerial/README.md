# ReaderSerial.dll (vendor 스냅샷)

`C:\Project\KFTCReaderDLL`(별도 저장소)의 `package/` 배포 산출물을 그대로 복사한 것이다(Win32/x86 Release,
2026-08-13 기준). 이 저장소가 소스를 소유하지 않는다 — 갱신이 필요하면 원본 저장소에서 새 `package/`를 받아
이 폴더 전체를 덮어쓴다.

- 2026-10-15: `ReaderSerial.dll`만 파일 버전 리소스(1.0.0.0)가 들어간 빌드로 교체했다. 공개 헤더·API는 2026-10-08
  스냅샷과 같다(헤더 바이트 일치 확인). 홈 화면의 "리더기 모듈 Ver"가 이 파일 버전을 읽는다
  (`docs/home_reader_setup/PRD_WPF.md` §3.2).
- 2026-11-13: `ReaderSerial.dll`/`.lib`를 원본 저장소 커밋 `dcfbe4e`("Wipe all serially received data from RAM")의
  `package/` 산출물로 교체했다 — 시리얼로 받은 데이터(리더기·핀패드·사인패드 수신 버퍼, 프레임, 콜백 데이터,
  로그 문자열 버퍼)를 DLL 안에서도 덮어써 지우고 `OutputDebugStringA`를 없앤 빌드다. 공개 헤더·export 6종
  (인자 크기 포함)·x86은 이전과 같아 앱 코드 변경 없음. 파일 버전은 그대로 1.0.0.0이다.
- 2026-11-16: `ReaderSerial.dll`만 원본 저장소 커밋 `b5e184b`("Independent review fixes, ClosePort blocked in any
  callback, --no-hw test mode")의 `package/` 산출물로 교체했다(SHA-256 `411677ac…b932`). `.lib`·`.h`는 바이트가 같아
  그대로 두었다. export 6종(인자 크기 포함)·x86·의존 DLL이 이전과 같아 앱 코드 변경 없음. 교체 후 `--memscan-test
  scanner`(6종 통과)·`self`(60/0)·`--payment-flow-test`(197/0) 회귀 통과.
- 2026-11-16(같은 날, 이어서): `ReaderSerial.dll`/`.h`/`.lib`를 원본 저장소 커밋 `ac962de`("Remove Reader_IsPortOpen
  from the public API")의 `package/` 산출물로 교체했다(DLL SHA-256 `9834ed75…0019`). 공개 함수에서 `Reader_IsPortOpen`이
  빠졌다(export 5종). 이 앱은 그 함수를 호출한 적이 없어 P/Invoke 선언과 쓰지 않던 `ReaderService.IsPortOpen()`만
  지웠다. `docs/reader_dll/`의 API명세서·연동가이드·오류코드정의서·연동SPEC docx도 `package/docs/`로 맞췄다.
  `CSharpSample/`·`MfcSample/`은 예전 스냅샷 그대로다(원본 저장소 최신 샘플은 IsPortOpen 대신 앱이 포트 상태를 기억).
- 2026-11-17: `ReaderSerial.dll`만 원본 저장소 `package/ReaderSerial.dll`(2026-11-16 15:49 빌드, `ac962de` 이후 미커밋
  작업본 — `ReaderApi.cpp`·`FrameDispatcher.cpp`·사인패드 필드 변환 수정 포함, SHA-256 `9a3300e8…0cd2`)로 교체했다.
  `.h`·`.lib`는 package와 바이트가 같아 그대로다. export 5종·x86·의존 DLL 동일, 앱 코드 변경 없음. 교체 후
  `--memscan-test scanner`(6종 통과)·`self`(60/0)·`--payment-flow-test`(197/0) 회귀 통과.
- 2026-12-10: `ReaderSerial.dll`/`.h`/`.lib`와 **짝 PDB `ReaderSerial.pdb`**를 원본 저장소 커밋 `df3832a`("Reader firmware
  update over XMODEM")의 `package/` 산출물로 교체했다(DLL SHA-256 `a3cce04c…eaab`, PDB age 37 — DLL과 짝 확인). 공개 함수가
  7종이 됐다: `Reader_FirmwareUpdateXmodem`/`Reader_FirmwareUpdateCancel`(리더기 펌웨어 XMODEM 업데이트) 추가, 오류코드
  `-1700`~`-1703` 추가. 그 밖에 사인패드 `0xA1`/`0xA6`의 Data 길이·FS 위치가 틀리면 `READER_ERR_INVALID_ARGUMENT`로 거절,
  `READER_EVENT_LRC_ERROR` CALLBACK이 data를 싣지 않음(nullptr/0). x86·기존 5종 시그니처는 그대로다.
  `CSharpSample/`(펌웨어 P/Invoke 포함)·`MfcSample/`도 원본 최신 소스로 갱신했다. 펌웨어 업데이트 구현 절차는
  `docs/reader_dll/펌웨어업데이트_앱세션전달.md`. (원본 저장소에서 복사만 했다 — 이 저장소의 앱 코드·회귀 테스트는 손대지 않음.)
  앱 영향 확인: LRC_ERROR data는 앱이 쓰지 않고(`ReaderService` 통신 오류 분류만), 사인패드 명령은 앱이 호출하지 않는다. 교체 후
  `--memscan-test scanner`(①~⑦ 통과)·`--payment-flow-test`(432/0)·`--keydown-test`(128/0)·`--memory-clear-test`(10/0)·
  `--pos-client-resilience-test`(통과)·`--reader-update-ui-test self`(105/105) 회귀 통과. 실리더기 회귀는 미실시(리더기 미연결).

- `ReaderSerial.dll` / `.lib` / `.h` — 배포 바이너리 및 공개 API 헤더(5개 함수: `Reader_OpenPort`/
  `Reader_ClosePort`/`Reader_SendCommand`/`Pinpad_SendCommand`/`Signpad_SendCommand` — `Reader_IsPortOpen`은 2026-11-16 제거).
- `CSharpSample/` — 원본 저장소의 `src/ReaderSerialCSharpSample/` 예제 소스(참조용, 이 프로젝트 솔루션에
  포함되지 않음). P/Invoke 선언(`ReaderSerialNative.cs`)과 사용 패턴(`MainForm.cs`)의 검증된 참고 구현이다.
  **포트 오류 재시도 래퍼 `SendCommandSafe()`**가 여기 있다(`MainForm.cs`) — 이 프로젝트에서 필수 구현
  대상(`docs/payment_relay/PRD.md` §2.2.4).
- `MfcSample/` — 원본 저장소 `src/ReaderSerialTestUI/`의 다이얼로그 소스 2개(`ReaderSerialTestUIDlg.cpp/.h`).
  **리더기 2대 이중화(페일오버) 참조 구현 `BroadcastFailover()`**가 여기에만 있다 — 양쪽에 동시 전송 →
  먼저 최종 응답한 쪽 채택 → 나머지에 `0x60` 무효화. 원본 프로젝트에서 동일 명령/상이 명령 양쪽 모두
  실장비 검증을 마친 코드이므로, 이 프로젝트의 이중화(`PRD.md` §2.2.3)는 새로 설계하지 말고 이것을 따른다.
  (C# 샘플은 "리더기 1대 연동 수준"으로 만들어져 이중화가 빠져 있다 — 그래서 MFC 쪽을 함께 가져왔다.)

문서는 `docs/reader_dll/`(연동 가이드, API 명세, 오류 코드, SPEC PDF) 참고.

## PDB 짝 규칙 (Phase 59, 2026-12-04~)

이 폴더를 새 DLL로 바꿀 때는 **같은 빌드의 `ReaderSerial.pdb`를 함께 가져온다**(`docs/operations/PRD.md` §7.5.3). 현장 덤프에서 DLL 내부 함수·소스 줄을
보려면 DLL에 박힌 PDB 식별자(GUID+age)와 같은 PDB가 있어야 하고, C++ 빌드는 다시 만들면 age가 바뀌어 나중에 되살릴 수 없다.
`scripts/make_installer.ps1`이 설치 파일을 만들기 전에 짝을 검사한다 — 다르면 실패, 없으면 경고. 짝이 맞으면 `delivery\symbols\<버전>\`에 함께 보관된다.
2026-12-10 스냅샷부터 짝 PDB가 함께 있다(age 37).
