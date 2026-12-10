# DLL 개발 세션 인계 (Phase 54) — 리더기 XMODEM 펌웨어 업데이트

> **이 문서는 자기완결형이다.** DLL 세션(`C:\Project\KFTCReaderDLL`)이 앱 저장소를 못 읽어도 되도록 필요한 SPEC 사실·요구·기본값을
> 전부 안에 담았다. 앱 쪽 정본은 `C:\Project\KFTCTaxCAP\docs\reader_update\PRD.md`(읽을 수 있으면 참고).
> 아래 "붙여 넣을 프롬프트" 블록을 DLL 세션에 그대로 전달한다.

## 붙여 넣을 프롬프트

````
[요청] 리더기 펌웨어 업데이트(XMODEM 'X' 방식만) 지원을 DLL에 추가해 줘.

## 배경
KFTCTaxCAP 앱(이 DLL의 소비자, 같은 팀 소유)이 리더기 설정 화면에서 리더기 펌웨어를 업데이트하려 한다.
펌웨어 파일은 앱이 서버에서 내려받아 메모리에 올려 둔다. 리더기에는 XMODEM으로 전송한다.
그런데 현재 DLL로는 불가능하다: 수신 스레드(SerialWorker_ReceiveThreadProc)가 읽은 모든 바이트를
STX/ETX/LRC 프레임 파서에 넣기 때문에, XMODEM의 'C'(0x43)·ACK(0x06)·NAK(0x15) 단일 바이트가
LRC 오류/FRAME_STALL 이벤트가 되고, Reader_SendCommand는 항상 STX+Len+Cmd+Data+ETX+LRC로 감싸서 원시 바이트를 못 보낸다.

앱이 포트를 닫고 직접 COM을 여는 안(A안)은 검토 후 버렸다. 이유: ① 0D 응답 직후 리더기가 'C'를 보내는데 포트를 닫고
다시 여는 사이에 놓칠 수 있고(SPEC에 'C' 재송신 규칙 없음) ② DCB·타임아웃·흐름제어를 앱이 다시 맞춰야 하며
③ 앱의 상시 열림·재연결 관리와 경합하고 readerId가 바뀐다. 그래서 **DLL이 같은 포트 핸들에서 0D 송신부터
XMODEM 종료까지 한 함수로 처리하는 안(B안)**으로 정했다. 구현은 이 DLL 저장소에서 네가 한다.

## 먼저 읽을 것 (이 저장소 안)
- CLAUDE.md, DOC/개발문서/PRD.md · 실행계획서.md(방식 참고), API명세서.md · 오류코드정의서.md · DLL연동가이드.md(갱신 대상)
- src/ReaderSerial/: SerialWorker.cpp(수신 스레드·SendFrame), FrameDispatcher.cpp, CommandStateManager.cpp,
  CommandCodes.h(0x0D/0x1D 이미 상수만 있음, 117행 부근), TimeoutPolicy.h, ReaderApi.cpp, ReaderSerial.h
- SPEC: DOC/암호화리더기설계서_20250122.pdf — **3.36 리더기 설정 요청/응답(문서 p.79~81, PDF 뷰어 84~86)**, 2.2 응답코드(p.10).
  (reader-spec-expert 서브에이전트를 써도 된다. 앱 쪽에서 읽은 범위는 p.1~15, p.75~89뿐이다.
  **PDF 16~79쪽과 95쪽 이후에 업데이트 관련 전문이 더 있는지(특히 XMODEM 상세, 파일 규격, 'C' 재송신, 타임아웃)를 확인해서 알려줘.**)

## SPEC에서 앱 쪽이 확인한 사실
**0D 요청**: STX, Data길이, 전문구분 0x0D, 설정데이터길이 9(2)('0' 왼쪽 패딩), 설정데이터 V(99), ETX, LRC.
 설정데이터: `CKMOD`=리더기 고유번호 및 업데이트 방식 확인, `XMMOD`=XMODEM Mode 설정(업데이트 모드, 길이필드 "05"),
 `RE`=재부팅, `ET`/`EF`=감지이벤트, `SM###`/`CB`=블루투스(이번 범위 밖). XMMOD 뒤 `*`는 p.81 "* XMODEM Mode 관련 프로세스" 도식을 가리킨다. `NMMOD`는 응답코드 09 설명에만 나오고 요청 표에는 없다.
**1D 응답 Data(정상일 때 42B, 전문구분 뒤)**: 응답코드(2) / 리더기인증식별번호(16, H/W모델명12+F/W버전4) / 리더기고유번호(11) /
 프로그램종류(4) / 프로그램버전(4) / 설정결과(5). 설정결과(CKMOD 응답): 공백5=업데이트 불가, "X    "=XMODEM만, "D    "=듀얼아이만, "XD   "/"DX   "=둘 다.
**XMODEM 흐름(p.81 도식)**: ① POS 0D "XMMOD" → ② 리더기 1D "00" → ③ 리더기가 'C'(0x43, 준비완료) 송신 →
 ④ POS가 프로그램 Packet 송부, 리더기 ACK(정상)/NAK(비정상) 반복 → ⑤ POS EOT(완료) 또는 CAN(취소).
 리더기는 CAN 수신 또는 Timeout 시 초기화면 복귀 + 일반모드로 변경.
**패킷 구조(SPEC 기술)**: STX(0x02) 1B + Packet No 1B + ~(Packet No) 1B(255−No) + DATA 1KB + CRC 2B.
**거절 응답 길이(p.10 공통사항 2)**: 응답 코드가 00이 아니면 응답데이터에 응답 코드(2B)만 온다 → XMMOD 거절 시 1D Data는 2바이트.
**응답코드**: 09 상황에 맞지 않는 명령(현재 NMMOD 모드에서 다시 NMMOD 요청 등), 22 지원 안 되는 전문, 23 필드값 오류.
**SPEC에 없음**: CRC 다항식·초기값·바이트순서, 마지막 패킷 패딩, 패킷번호 시작·wrap, 128B(SOH)/체크섬 방식, 패킷 타임아웃·재시도,
 EOT에 대한 ACK 여부, 완료 후 재부팅·재연결·버전 확인 절차, 펌웨어 파일 형식·크기, 전송 중단 시 리더기 복구 보장.

## 앱이 필요로 하는 동작 (필수 — 바꿔야 하면 이유를 돌려줘)
- D1 블로킹 함수 하나로 `0D "XMMOD"` 송신 → `1D` 응답코드 확인 → 'C' 대기 → XMODEM 전송 → EOT까지 수행. 앱이 중간에 끼어들 필요 없음.
- D2 전송 중 진행률(보낸 바이트/전체 바이트)을 콜백으로 앱에 통지(UI용, 초당 수 회면 충분). 호출 스레드와 다른 스레드에서 와도 된다.
- D3 취소 지원. 취소 시 CAN을 보내 리더기를 일반모드로 복귀시키고 함수가 즉시 반환.
- D4 전송 중 같은 readerId에 다른 Reader_SendCommand가 오면 READER_ERR_BUSY. 다른 readerId(리더기 2대 운용)는 영향 없음.
- D5 XMODEM 구간 동안 수신 스레드의 프레임 파서를 우회(단일 바이트가 LRC 오류·FRAME_STALL·이벤트가 되면 안 됨).
 구간이 끝나면 성공·실패·취소·예외 어느 경로든 **반드시 정상 모드로 복귀**하고 recvState·operationState를 깨끗이 되돌린다.
- D6 실패 종류를 구분해 반환: 0D 거절(응답코드 포함) / 'C' 미수신 시간초과 / 패킷 재시도 초과 / 리더기 CAN 수신 / 사용자 취소 / 포트 오류 / 인자 오류.
- D7 **펌웨어 바이트를 로그에 남기지 않는다**(LogHex 금지). 로그는 시작·종료·패킷 수·재시도 횟수·실패 사유·소요 시간만.
- D8 SPEC에 없는 값은 상수 한 곳에 분리(실리더기 측정으로 확정 예정).
- D9 입력은 메모리 바이트 배열(파일 경로 아님). 크기 상한 초과·0바이트는 INVALID_ARGUMENT.
- D10 Win32(x86), __stdcall, ReaderSerial.h 갱신, 새 오류코드는 기존 값 뒤에 추가(기존 값 불변), API명세서·오류코드정의서·DLL연동가이드 반영.
 `ReaderEventType`/기존 콜백 시그니처는 건드리지 않는다.

## 내 제안 (참고 — 네가 DLL을 더 잘 아니 더 나은 설계가 있으면 그걸로)
```c
typedef void (__stdcall *XMODEM_PROGRESS_CALLBACK)(int readerId, int sentBytes, int totalBytes, void* userContext);
READER_API int __stdcall Reader_FirmwareUpdateXmodem(int readerId, const unsigned char* firmware, int firmwareLength,
                                                     XMODEM_PROGRESS_CALLBACK progress, void* userContext, int* outDetail);
READER_API int __stdcall Reader_FirmwareUpdateCancel(int readerId);
```
- 내부: `XmodemSender`(순수 상태기계 — 패킷 조립·CRC·ACK/NAK/타임아웃, I/O 추상화로 가짜 포트 단위 테스트)와
 SerialWorker의 원시 모드 전환으로 분리 권장. 상태기계/오류코드/BUSY 처리/CommandStateManager와의 관계는 네 판단.
- CKMOD(지원 확인)와 일반 0D는 앱이 기존 Reader_SendCommand(0x0D)로 보낸다 — 이 함수는 XMMOD만 책임진다. (이 분리가 불편하면 알려줘.)
- 기본값(SPEC에 없어서 임시, 상수 분리): CRC-16/XMODEM(다항식 0x1021, 초기값 0x0000, 상위 바이트 먼저), STX(1KB) 고정, 마지막 패킷 패딩 0x1A,
 패킷번호 1부터 255 다음 0 wrap, 'C' 대기 10초, 패킷 ACK 대기 3초·재시도 10회, EOT는 ACK 대기 후 완료(없으면 재전송).
 **리더기 제조사 규격과 다를 수 있으니 실기 측정으로 확정하자.**

## 지켜 줄 것
- 사용자 확정 없이 공개 API 정책을 바꾸지 말고(질문), 하드웨어 검증 원칙(§0.7)과 기존 로깅 마스킹 원칙을 따른다.
- 기존 테스트 회귀 없음. 새 로직은 가짜 포트 단위 테스트(정상 / NAK 반복 / ACK 지연 / 'C' 미수신 / 중간 CAN / 사용자 취소 / 마지막 패킷 패딩 / 0D 거절).
- 실리더기에서 확인할 때는 **전송이 중간에 끊기면 리더기가 복구되지 않을 위험**이 있으니 테스트용 리더기 1대로, 사용자에게 먼저 알리고 진행한다.

## 산출물
1. 구현 + 단위 테스트 + 실리더기 1대 완주 확인(XMODEM 구간 뒤 `0x61` 상태체크 정상 복귀 포함).
2. 문서 갱신(API명세서·오류코드정의서·DLL연동가이드, 샘플 필요 시 C# 샘플).
3. 새 ReaderSerial.dll/.lib/.h (package/ 갱신).
4. **앱 세션에 전달할 변경 요약**: 최종 시그니처, 오류코드 표, 확정한 상수값(CRC·패딩·타임아웃·재시도), 실기 측정 결과,
 바뀐 필수 항목과 사유, SPEC 16~79쪽/95쪽 이후 확인 결과, 앱이 알아야 할 제약(스레딩·콜백 시점·BUSY 규칙).
````

## 앱 세션이 DLL 완료 후 받을 것
위 산출물 4번 요약 + 새 DLL 파일 → `vendor/ReaderSerial/` 스냅샷, PRD §3.3·§3.4·§9 갱신 후 Phase 57 착수.
