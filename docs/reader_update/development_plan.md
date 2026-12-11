# 실행계획서: 리더기 펌웨어 업데이트 (8차 범위)

> `PRD.md`(무엇을) → `ROADMAP.md`(순서) → **이 문서(Task 단위 지시·완료 조건)**. 각 Phase의 절은 그 Phase **착수 직전**에 작성한다.
> 현재 작성된 절: **Phase 55(작성 2026-12-09)**, **Phase 56(작성 2026-12-10, 57 합침)**. Phase 54는 DLL 저장소에서 진행했다(`dll_handoff.md`).

## 공통 작업 규칙

7차 범위 `docs/app_update/development_plan.md` "공통 작업 규칙"을 그대로 따른다.
- **모델은 전부 Opus**: 구현은 `csharp-wpf-developer`(`model: "opus"`), 체크포인트는 `checkpoint-reviewer`.
- **검증 구간 V1~V3**과 **세션 초기화 구간 S1·S3·S4**: Task 검증은 diff를 직접 읽고 명령을 다시 돌린다. CP는 새 리뷰어에게 중립 프롬프트로 맡긴다. Phase가 끝나면 사용자에게 보고하고 멈춘다.
- **관리자 권한**: 화면 캡처가 필요할 때만 `app.manifest`를 `asInvoker`로 낮추고, 확인한 즉시 되돌린다.
  - **주의(2026-12-09)**: 작업 트리에 다른 작업의 미커밋 변경(`app.manifest` 포함)이 있다. 착수 전에 그 상태를 확인하고, 이 Phase 커밋에 섞지 않는다.

---

# Phase 55 — 화면 (가짜 서비스)

**이 Phase가 끝나면**: 리더기 설정 화면의 "업데이트" 버튼이 리더기 업데이트 창을 연다. 업데이트 → 확인창 → 진행 카드 → 결과 알림창까지의 흐름이 가짜 서비스로 끝까지 돈다. 모든 상태를 갤러리로 띄워 사용자가 실화면으로 확정한다(PRD §5.6). DLL과 서버를 직접 참조하지 않으며, Phase 57에서 서비스 구현체만 교체한다.

## 착수 전 확정 사항 (사용자 확정 2026-12-09)
| 항목 | 확정 |
|---|---|
| 흐름 | A안 — 업데이트 창 → 확인창 → 진행 카드 → 결과 알림창 (PRD §5.1) |
| 버전 선택 | 앱 업데이트와 동일, 입력칸 + 하향 허용. 검사는 **서버 내역 문자열 일치** (PRD §5.2) |
| 현재 버전 표시 | **리더기 버전 = F/W 버전 4자리**(비교 기준, 사용자 확정 2026-12-09). 프로그램 버전은 표시하지 않음(2026-12-09) (PRD §9 #13) |
| 취소 | 1·2단계(확인·내려받기)만. 3단계(리더기 전송)부터는 취소 버튼 없음 (PRD §5.4) |
| 순서 | DLL(Phase 54)과 병행. 서비스 계약은 화면에 필요한 만큼만 정하고, 실제 구현은 Phase 56 |

## 착수 전 전제 (코드 실측, 2026-12-09)
- 버튼: `ReaderSetupViewModel` 92행·102행 `Reader1/2UpdateButton` → `ShowUpdateNotReadyAsync`(안내 알림창), `showsLoading: false`.
- 리더기 설정 창은 모달이며 `SetupScreenGate`에 등록돼 있다(`ReaderSetupWindow.xaml.cs:86`). 자식 모달이 열린 동안에도 결제는 `E03`으로 거절된다.
- 앱 업데이트 화면: `Views/Update/`(`UpdateWindow` 354줄 XAML, `UpdateProgressWindow` 225줄, `UpdateHistoryWindow`), `ViewModels/Update/`(`UpdateWindowViewModel` 753줄, `UpdateProgressViewModel` 339줄, `UpdateMessages`), 갤러리 `UpdateGallery`(`--update-gallery [compact]`, `App.xaml.cs:340·1054`).
  - 앱 업데이트 ViewModel은 `RtmsVersion`(x.y.z)과 엔진에 묶여 있다. 리더기 버전은 4자리 문자열이고 형식이 미정이다.
- 알림창: 5차 `AlertDialog`(`AlertMessage`/`AlertKind`). ViewModel은 `AlertRequested`로 요청한다.

## 이 Phase에서 정하는 계약 (바꾸려면 이 표를 먼저 고친다)

| # | 계약 | 내용 |
|---|---|---|
| C1 | 서비스 인터페이스 `IReaderFirmwareUpdateService` (`Services/Reader/`) | `Task<ReaderFirmwareInfoResult> CheckReaderAsync(ct)`: `CKMOD` 결과 — **창을 열기 전에 `ReaderSetupViewModel`(업데이트 버튼)이 부르고**, 성공·XMODEM 지원이면 결과 `ReaderFirmwareInfo`를 `ReaderUpdateWindowViewModel` 생성자로 넘긴다. 창 ViewModel은 업데이트 성공 뒤 재조회에서만 다시 부른다(2026-12-09). `Task<ReaderFirmwareVersionsResult> GetVersionsAsync(ct)`: 서버 ①②(창을 열 때·다시 시도). `Task<ReaderFirmwareUpdateResult> UpdateAsync(string targetVersion, IProgress<ReaderFirmwareUpdateProgress> progress, CancellationToken ct)`: 내려받기 → 전송 → 확인. 리더기 1/2는 생성 시 정한다(인스턴스당 리더기 하나) |
| C2 | 모델 (`Services/Reader/` 또는 `Models/`) | `ReaderFirmwareInfo`(모델명, 고유번호, F/W버전, `SupportsXmodem`, `ModelCode` = 고유번호 앞 3자리 — 서버 요청 `model_code`용, 화면 표시 없음). `ReaderFirmwareVersions`(최신 버전 문자열, 내역 목록: 버전·요약·상세, 최신순). 버전은 전부 **string**(F/W 4자리) |
| C3 | 진행 보고 `ReaderFirmwareUpdateProgress` | `Stage`(Checking / Downloading / Transferring / Verifying), `DoneBytes`, `TotalBytes`(모르면 null → 흐르는 막대). **`Stage >= Transferring`이면 화면이 취소 버튼을 감춘다.** 서비스는 Transferring 진입 뒤에는 `ct` 취소를 무시한다(이중 안전) |
| C4 | 결과 종류 `ReaderFirmwareUpdateOutcome` | Success / Cancelled / NotSupported / ReaderNoResponse / ReaderRejected(응답코드) / ServerError(코드·메시지) / DownloadFailed / VerifyMismatch(다운로드 검증) / TransferFailed(상세) / VersionMismatch(전송 뒤 버전 불일치). 문구 매핑은 ViewModel 쪽 메시지 클래스 한 곳 |
| C5 | 가짜 구현 `FakeReaderFirmwareUpdateService` | 시나리오 enum으로 동작을 고른다(정상 / 최신 / 미지원 / 리더기 응답 없음 / 서버 오류 / 전송 실패 / 영원히 불러오는 중 등). 지연 시간을 지정할 수 있다. 진행을 단계별로 보고한다. **운영 경로의 버튼도 Phase 57 전까지 이 가짜(정상 시나리오)로 동작한다.** 단 배포본(`KFTC_DISTRIBUTION`)에서는 기존 "준비 중" 안내를 유지한다 |
| C6 | 화면 위치 | `ViewModels/ReaderUpdate/`(`ReaderUpdateWindowViewModel`, `ReaderUpdateProgressViewModel`, `ReaderUpdateMessages`), `Views/ReaderUpdate/`(`ReaderUpdateWindow`, `ReaderUpdateProgressWindow`, `ReaderUpdateGallery`). 전체 내역 창은 기존 `UpdateHistoryWindow`를 쓸 수 있으면 재사용하고, 버전 타입(`RtmsVersion`) 때문에 어려우면 같은 틀로 새로 만든다(판단 기록) |
| C7 | 재사용 원칙 | 앱 업데이트 화면의 **스타일·리소스는 공유**한다. 필요하면 창 로컬 리소스를 `Themes/`로 끌어올리되, 앱 업데이트 화면의 겉모습은 바뀌지 않아야 한다(바뀌면 실패). ViewModel 로직은 복사·변형한다(버전 타입이 달라 공유 기반 클래스를 만들지 않는다) |
| C8 | 갤러리 `--reader-update-gallery [compact]` | 업데이트 창 5개(불러오는 중·새 버전 3개·새 버전 5개·최신·서버 오류) + 낮은 화면 흉내 1개(창 높이 상한 760, 펼친 줄 자동 스크롤 확인), 전체 내역 창 1개, 진행 카드 4단계(확인 · 내려받기 42% · 리더기 전송 62% · 버전 확인), 알림창 4개(창을 열기 전 리더기 확인의 XMODEM 미지원 Warning·리더기 응답 없음 Error, 결과 성공·실패). XMODEM 미지원·리더기 응답 없음 창은 2026-12-09 흐름 변경으로 뺐다(알림창으로 대체). 컴팩트 리소스 강제 방식은 `--update-gallery compact`와 같다. 배포본에서는 무시한다 |

## 이 Phase에서 손대지 않는 것
리더기 전문(`0D`/`1D`) 코드, DLL P/Invoke, 서버 통신 코드(Phase 56·57). 앱 업데이트 화면의 동작과 겉모습. 리더기 설정 창의 다른 버튼.

## 위험 · 미확정
- 버전은 F/W 4자리(PRD §9 #13 확정). 칩·문구에 "Ver" 접두를 붙일지는 실화면에서 정한다.
- 서비스 계약(C1~C4)은 DLL 결과(Phase 54)에 따라 Phase 56에서 조정될 수 있다. 화면 쪽은 C3·C4만 기대게 해서 영향을 줄인다.
- 진행 카드가 리더기 설정 창(모달) 위에 다시 모달로 뜬다. 소유 창 체인(Owner)과 Topmost가 앱 업데이트 로딩창과 다르니 실화면에서 확인한다.

## 체크포인트
| CP | 위치 | 확인 |
|---|---|---|
| CP1 | P55-3 뒤 | 계약 C1~C8 준수, 의존 방향(화면 → 서비스 인터페이스만), 앱 업데이트 화면 회귀 없음(`--update-gallery` 캡처 비교), 취소 게이팅(C3), 진행 중 창 닫기 차단, 배포본 경로 |

## Task별 담당 · 모델
| Task | 담당 | 넘겨줄 근거 |
|---|---|---|
| P55-1 서비스 계약 + 가짜 구현 | `csharp-wpf-developer`(opus) 에이전트 A | PRD §4·§5, 이 문서 C1~C5 |
| P55-2 업데이트 창 + 진행 카드 + 메시지 | 에이전트 A 이어서 | PRD §5, `docs/app_update/PRD.md` §5.5·§5.6, C6·C7 |
| P55-3 버튼 연결 + 갤러리 | 에이전트 A 이어서 | C5·C8 |
| CP1 | `checkpoint-reviewer`(새로) | 중립 프롬프트 |
| P55-4 실화면 확정 | 메인 + 사용자 | 갤러리 캡처 → 사용자 확인 → 수정 반복 → PRD §5.6 기록 |
| P55-5 마무리(V3) | 메인 | 완료 기준 실행, ROADMAP·CLAUDE.md 갱신, 커밋(사용자 확인 후) |

## P55-1. 서비스 계약 + 가짜 구현
- C1~C5대로 만든다. WPF 참조는 없다. `Services/Reader/`의 기존 명명 관례(`*Outcome`, `*Result`)를 따른다.
- 가짜 구현은 `IProgress` 보고 순서를 실제와 같게 한다(Checking → Downloading(바이트 증가) → Transferring(바이트 증가) → Verifying). Transferring 진입 뒤에는 취소를 무시한다.
- **확인**: 콘솔 하네스나 단위 실행으로 시나리오별 결과·진행 순서를 출력한다. 취소 토큰을 1·2단계에서 당기면 Cancelled, 3단계에서 당기면 무시돼야 한다.

## P55-2. 업데이트 창 + 진행 카드 + 메시지
- PRD §5.2~§5.5의 상태·문구·버튼. 틀·수치는 앱 업데이트 창과 로딩창의 확정값(`docs/app_update/PRD.md` §5.6)을 그대로 쓴다.
- 입력칸 검사: 서버 내역 문자열 일치, 현재 버전과 같으면 비활성 + 안내, 하향이면 주황 안내. "현재 버전"은 **F/W 버전 4자리**다(확정). 비교는 한 곳(메서드 하나)에서 한다.
- 진행 카드: `Stage`별 4단계 표시기, 막대, 취소 버튼 표시(1·2단계만). 창 닫기는 진행 중 차단한다. 종료 결과에 따라 알림창을 띄우고 업데이트 창으로 돌아간다(성공 시 다시 조회).
- 컴팩트 모드(화면 높이 ≤ 800) 수치는 앱 업데이트 창의 컴팩트 값을 따른다.

## P55-3. 버튼 연결 + 갤러리
- `ReaderSetupViewModel`의 업데이트 버튼이 **포트 미사용 검사 → 리더기 확인(`CheckReaderAsync`, 버튼 "확인중..." 로딩) → 실패면 Error 알림창 / 미지원이면 Warning 알림창 / 지원이면 정보를 넘겨 업데이트 창 열기**를 하도록 바꾼다(2026-12-09 흐름 변경, PRD §5.1). 창 열기 요청은 ViewModel 이벤트로 하고, View가 `ShowDialog`(Owner = 리더기 설정 창)를 맡는다. 기존 키다운로드 등의 패턴을 따른다.
- 배포본은 기존 "준비 중" 안내를 유지한다(C5). 테스트용 빌드는 가짜(정상 시나리오)로 연다.
- 갤러리 C8. `App.xaml.cs` 진단 인자 분기는 `--update-gallery` 옆에 둔다.
- **확인**: `dotnet build` 경고 0/오류 0. 갤러리 일반·컴팩트 실행 캡처. 버튼 → 창 → 업데이트 → 진행 → 성공 알림 흐름 1회. 기존 회귀 하네스 전부 통과.

## P55-4. 실화면 확정 (메인 + 사용자)
갤러리 캡처를 사용자에게 보여 주고 수정을 반복한다. 확정한 수치·문구는 PRD §5.6 표에 기록한다(앱 업데이트 §5.6과 같은 형식).

## P55-5. 마무리 (V3)
완료 기준(ROADMAP Phase 55)을 직접 실행한다. `app.manifest` 원복을 확인하고, ROADMAP 상태와 CLAUDE.md(8차 범위 한 단락) 갱신, 검증 기록을 남긴다. 사용자 보고 후 멈춘다.

## 검증 기록
(진행하며 채운다)

## Phase 55 → 56 인계
(Phase 55 끝에 작성)

---

# Phase 56 — 전문·서비스·서버·DLL 연결 (57 합침)

**이 Phase가 끝나면**: 개발용 빌드의 리더기 설정 "업데이트" 버튼이 **실제 서비스**로 돈다. 리더기 확인(`CKMOD`) → 서버 ①② → 내려받기·검증(③) →
업데이트 전 버전 저장(`0x61`) → DLL XMODEM 전송 → 재부팅 확인(`0x61`, PRD §4-7) → 완료 보고(④). 가짜 DLL·가짜 서버 하네스로 모든 경로를 확인한다.
실리더기·실서버 확인은 Phase 58이다. 배포본은 계속 "준비 중"이다(2026-12-01 사용자 결정 — 보안인증 심사).

## 착수 전 확정 사항 (사용자 확정 2026-12-10, PRD §3.6·§4)
| 항목 | 확정 |
|---|---|
| DLL | 커밋 `d118090` 스냅샷. `Reader_FirmwareUpdateXmodem`/`Reader_FirmwareUpdateCancel`, 오류 -1700~-1703. 호출 규칙은 PRD §3.6 |
| 반환값 대응 | PRD §3.6 표 — -1700 `ReaderRejected`(응답코드), -1701 `TransferFailed`, -1702 재부팅 확인으로 진행, -1703 `Cancelled`(방어), 시작 전 거절은 `TransferFailed` + 로그 |
| 취소 | 확인·내려받기 단계만(변경 없음). 전송 중 취소는 쓰지 않는다 — `Reader_FirmwareUpdateCancel`은 선언만 하고 화면에 연결하지 않는다 |
| 재부팅 확인 | `0x61`, 응답·TIMEOUT 뒤 약 3초 간격, 60초. 완료 = 버전이 업데이트 전과 다름 또는 TIMEOUT 뒤 응답. 완료 뒤 목표와 비교. 60초 초과: 마지막에 무응답이면 `RestartNoResponse`, 옛 버전 응답만 있고 TIMEOUT이 없었으면 `VersionMismatch` |
| 전송 안내 | 리더기 전송 단계에 "펌웨어 크기에 따라 약 30초~4분 걸립니다"(경과 시간 없음) |
| 버전 형식 | **리더기 버전 = 숫자 4자리.** 리더기가 첫째 자리를 영문으로 주면 `0`으로 바꾼다(`K212`→`0212`). 서버 요청·비교·재부팅 판정·화면 표시 모두 바꾼 값(로그엔 원래 값도) |
| 장애 알림 | -1701과 재부팅 무응답을 1회 알림으로 `fault_alert_catalog.md`에 넣는다 |
| 서버 요청값 | PRD §4.1 — `model_code` = 고유번호 앞 3자리, `prog_type_code` = `1100`, `prog_ver_code` = F/W 4자리, 나머지 식별값은 앱 업데이트와 같음 |

## 착수 전 전제 (코드 실측, 2026-12-10)
- **RTMS 계층이 앱 전용으로 묶여 있다**: `RtmsConstants.ModelCode = "P92"`(`Protocol/Rtms/RtmsModels.cs:14`)가 ②③④ 쿼리에 박혀 있고,
  버전 코드는 `RtmsVersion.TryParseCode`(숫자 4자리만)로 요청 검사(`RtmsClient.RequireVersionCode`)와 ② 응답 파싱(`RtmsJson` 97·123행 — 숫자가 아니면 응답 전체 거부)을 한다.
  `VersionResponse`/`UpdateEntry`는 `RtmsVersion`(주.부.수정)을 들고 있다. 가짜 서버(`RtmsMock/RtmsHandler.cs:185`)도 숫자 4자리만 받는다.
- 리더기: `ReaderService`에 `0x61`(`SendStatusCommandAsync` → `StatusResponseParser`, `ReaderAuthId` 16자리 — 끝 4자리가 F/W)이 있다. `0x0D`/`0x1D` 상수·빌더·파서는 없다.
  P/Invoke(`Interop/ReaderSerialNative.cs`)는 5종뿐이다.
- 화면: `ReaderSetupViewModel.cs:246`이 `FakeReaderFirmwareUpdateService(Normal)`를 만든다(개발용 빌드). 배포본 분기는 같은 파일 250행 `#if KFTC_DISTRIBUTION`.
  서비스 계약은 Phase 55 C1~C4(`IReaderFirmwareUpdateService`), 재부팅 대기는 `ReaderRestartWait`(지금은 `CKMOD` 2초·첫 성공 응답).
- ④ 재전송: 앱 업데이트는 `UpdateConfirmReporter` + `UpdatePendingStore`(재기동을 넘어 보관)로 한다. 리더기는 앱 재기동이 없다.
- 결과 코드: `R00`~`R33` 사용 중(POS 전문용). 전문이 나가지 않는 내부 사건은 `S` 계열, 다음 번호 `S15`(`fault_alert_catalog.md` §2.2).

## 이 Phase에서 정하는 계약 (바꾸려면 이 표를 먼저 고친다)

| # | 계약 | 내용 |
|---|---|---|
| C9 | RTMS 계층 일반화 (`Protocol/Rtms/`, `Services/Update/`) | **`model_code`만 매개변수로 뺀다.** ②③④ 요청 조립에 프로그램 구분값(예 `RtmsProgram` — `ModelCode`, `ProgTypeCode`)을 넘기고, 앱은 `RtmsProgram.App`(`P92`/`1100`)으로 **지금과 바이트 단위로 같은 요청**을 한다. 리더기는 `RtmsProgram.Reader(modelCode)`(`1100`). 버전 코드는 앱·리더기 모두 숫자 4자리라 요청 검사·② 응답 파싱(`RtmsVersion`)은 그대로 쓴다 — 리더기 쪽은 화면·비교에 4자리 코드 문자열을 쓴다(`RtmsVersion`의 주.부.수정 표시는 쓰지 않음). ① 토큰·다운로드·`DownloadVerifier`·응답 판정은 공유. **앱 업데이트 하네스 회귀가 하나라도 바뀌면 실패** |
| C10 | 리더기 전문 (`Protocol/Reader/`) | `ReaderCommandCodes`에 `0x0D` 설정 요청/`0x1D` 설정 응답. `ReaderSettingRequestBuilder`(`"05CKMOD"` — 길이 2자리 + 설정 데이터). `CkmodResponseParser`: 42바이트 정상(PRD §2 표 오프셋) / 응답코드 2바이트 거절 / 그 밖 길이는 파싱 실패. F/W 버전 추출은 한 곳(`0x1D`·`0x71` 둘 다 인증식별번호 16자리 끝 4자리) — 원래 값과 **바꾼 값(첫째 자리 영문 → `0`, 나머지 숫자가 아니면 파싱 실패)**을 함께 돌려준다. **필드 오프셋은 `reader-pinpad-spec-expert`로 확인 후 코드화** |
| C11 | P/Invoke·리더기 서비스 (`Interop/`, `Services/Reader/ReaderService`) | `XmodemProgressCallback`(StdCall) + `Reader_FirmwareUpdateXmodem`/`Reader_FirmwareUpdateCancel` 선언(`vendor/ReaderSerial/CSharpSample/ReaderSerialNative.cs`와 대조). `ReaderService`에 ① `SendSettingCommandAsync(설정 데이터, timeout)` → `0x1D` 원시 결과, ② `FirmwareUpdateXmodemAsync(byte[] firmware, IProgress<(int sent,int total)>)` → `(int ret, int detail)`. ②는 **전용 작업 스레드**(LongRunning)에서 블로킹 호출, 진행률 델리게이트는 반환까지 **인스턴스 필드**로 유지, 콜백 안에서는 `IProgress.Report`만. 포트를 닫거나 다시 열지 않는다. 진행 중 다른 명령의 `READER_ERR_BUSY`는 기존 통신 오류 경로로 처리 |
| C12 | 리더기 엔드포인트 `IReaderFirmwareEndpoint` (`Services/Reader/`) | 서비스가 DLL을 직접 모르게 하는 경계: `CheckModeAsync`(CKMOD → 정보·지원 여부·거절 코드·무응답), `ReadFirmwareVersionAsync`(`0x61` → 버전 / 응답코드 실패 / TIMEOUT / 통신 오류 구분), `TransferAsync(firmware, progress)` → DLL 반환값·`outDetail`. 실제 구현은 `ReaderService` 위 얇은 어댑터, **가짜 구현은 하네스용**(시나리오: 정상 SDR형 / DP636X형 — 리더기 값 `K211`→`K212`(앱 값 `0211`→`0212`), 직후 옛 버전 2회 응답 → TIMEOUT 3회 → 새 버전 / TCP형 같은 버전 재기록 / -1700(22) / -1701 / -1702 뒤 정상 / 재부팅 무응답 / 재부팅 안 함(옛 버전 계속) / CKMOD 미지원 / CKMOD 2바이트 거절) |
| C13 | 재부팅 확인 `ReaderRestartWait` (다시 씀) | PRD §4-7 규칙의 **순수 판정기 + 반복기**. 0x61 통신 오류는 TIMEOUT과 같게 센다, 반복은 엄격히 순차(CP1). 입력: 업데이트 전 버전, `ReadFirmwareVersionAsync`, 간격 3초(응답·TIMEOUT 뒤), 제한 60초, 시계(테스트용 주입). 결과 3종: 완료(버전) / 무응답(`RestartNoResponse`) / 재부팅 안 함(`VersionMismatch`). 업데이트 창 "다시 시도"(`WaitForReaderAsync`)는 업데이트 전 버전을 모르므로 **첫 정상 응답 = 완료**로 같은 반복기를 쓴다. 값(3초·60초)은 이 타입 한 곳 |
| C14 | 실제 서비스 `ReaderFirmwareUpdateService : IReaderFirmwareUpdateService` | Phase 55 계약 C1~C4를 그대로 구현(화면 수정 최소). `UpdateAsync`: Checking(① 토큰) → Downloading(③, 진행 바이트, `DownloadVerifier`, zip에서 파일 1개를 메모리로 꺼냄 — 디스크에 풀지 않음) → **Transferring 직전 `0x61`로 업데이트 전 버전 저장**(실패면 `ReaderNoResponse`, 전송하지 않음) → Transferring(C12, 진행 바이트, 이후 `ct` 무시) → Verifying(C13) → 목표와 비교 → 일치 시 ④(응답 없으면 업데이트 창이 열려 있는 동안만 백그라운드 재전송 — 창 닫힘을 서비스가 알 수 있게 수명 연결). 펌웨어 바이트는 끝나면 `Array.Clear`하고 로그에 남기지 않는다. 로그: 단계·버전 쌍·크기·소요 시간·DLL 반환값 이름·`outDetail` |
| C15 | 결과·알림 코드 | 반환값 대응은 PRD §3.6 표. 내부 사건 코드 **`S15` 리더기 펌웨어 전송 실패(-1701)**, **`S16` 리더기 펌웨어 업데이트 뒤 재부팅 응답 없음** — 둘 다 알림 `Y`(1회). `InternalFaultCodes`에 추가하고 기존 `ALERT` 줄 방식으로 남긴다. `fault_alert_catalog.md` §2.2 표·다음 번호(`S17`)·이력 갱신. -1700·취소·서버 오류·검증 불일치·버전 불일치는 알림 없음 |
| C16 | 가짜 서버 리더기 시나리오 (`src/KFTCTaxCAP.RtmsMock/`) | `model_code`가 `P92`가 아니면 리더기 펌웨어 목록으로 답한다(예: SDR형 모델 `1006`/`1008`, DP636X형 모델 `0211`/`0212`). `prog_ver_code`는 앱·리더기 모두 숫자 4자리 검사 그대로. ③은 시험용 펌웨어 파일 1개를 담은 zip과 크기·해시(시험용 이상 zip — 파일 0개·2개 — 시나리오도 둔다). ④는 앱과 같은 규칙. **앱 요청에 대한 기존 동작은 바뀌지 않는다** |
| C17 | 배선·화면 | `ReaderSetupViewModel`의 서비스 팩토리를 개발용 빌드에서 실제 서비스로 바꾼다(리더기 번호 → 그 리더기의 `ReaderService`·RTMS 클라이언트·식별값). 배포본 "준비 중" 유지. 진행 카드 리더기 전송 단계에 안내 문구(C18). 가짜 서비스·갤러리는 그대로 남긴다 |
| C18 | 문구 | `ReaderUpdateMessages`에 전송 안내 "펌웨어 크기에 따라 약 30초~4분 걸립니다". 새 오류 문구는 만들지 않는다(PRD §3.6). 줄 폭은 5차 자동 검증 통과 |
| C19 | 하네스 `--reader-update-test self\|mock` | `self` = 가짜 엔드포인트(C12) + 가짜 RTMS(프로세스 안), `mock` = 가짜 엔드포인트 + `RtmsMock` 실행. 경로: 정상 3형(SDR·DP636X·-1702 뒤 정상) / 미지원 / CKMOD 거절(2바이트) / CKMOD 무응답 / 업데이트 전 `0x61` 실패 / -1700 / -1701(+`S15` ALERT 줄) / 재부팅 무응답(+`S16`) / 재부팅 안 함 → `VersionMismatch` / 서버 ① 실패 / ② 리더기 요청값(`model_code`, DP636X형 `prog_ver_code` = `0211`) / ③ 해시 불일치 / zip 안 파일 0개·2개 / 1·2단계 취소 / 3단계 취소 무시 / ④ 실패 처리. 결과는 다른 하네스처럼 로그 파일에 `완료 — 통과 N건, 실패 0건` |
| C20 | 전송 중 종료·포트 닫기 막기 | `ReaderService.IsFirmwareUpdateRunning`이면 ① 트레이 "종료"(앱 종료 요청 경로)가 Warning 알림창 "리더기 펌웨어를 업데이트하는 중입니다\n끝난 뒤 종료해 주세요."(5차 줄 폭 검증)로 막고 종료하지 않는다, ② `ClosePort`·`CloseAll`·`Reopen`은 포트를 닫지 않고 로그를 남긴다(전송이 끝나면 정상 동작). Windows 세션 종료(`SessionEnding`) 중 전송이면 로그 한 줄. 하네스로 ①② 확인 |
| C21 | 고유번호 없음 막기 | `ReaderUpdateWindowViewModel` 업데이트 명령 시작 시 키오스크 고유번호(`UpdateIdentity.ToPosUniqueNo`)가 없으면 Error 알림창(앱 업데이트와 같은 문구, 새 문구 없음)·확인창 안 띄움. 서비스도 시작 전 거절(새 결과 종류면 `ReaderUpdateMessages.ForOutcome`에 같은 문구 매핑). 하네스 경로 추가 |
| C22 | ④ 대기·보관소 | `ReaderFirmwareUpdateService.UpdateAsync`는 ④ 첫 시도 결과(성공·거절·응답 없음/15초)까지 기다린 뒤 돌아온다(진행 카드 4단계 유지, 결과 종류는 그대로 성공). 응답 없음이면 앱 수명 보관소(리더기 번호별 1개, 새 것이 이전 것을 Stop)에 넘겨 재전송 계속, 업데이트 창 Dispose는 보관소를 멈추지 않는다. 앱 종료(`App.OnExit`) 때 보관소 전체 Stop. `WaitForReaderAsync`(다시 시도) 성공 + 목표 버전 일치 → 같은 방식으로 ④ |
| C23 | 버전 판정 기준 통일 | 0x71 규칙 밖 버전 → 판정기 `Pending`(엔드포인트가 CommunicationError로 바꾸지 않음, 원래 값 로그). 전송 직전 0x61은 버전이 읽히면 응답코드와 무관하게 전송 |
| C24 | ③ 원본 파일 그대로 (Phase 56 커밋 뒤 정정) | `ReaderFirmwarePackage`의 zip 해제를 없애고 ③ 바이트를 그대로 펌웨어로 쓴다(크기 1B~4MiB만 검사, 확장자 검사 없음, 파일 이름 로그). 가짜 서버(`RtmsMock`)·`InProcessRtmsServer`는 원본 파일(예 `.bin`)을 내려주고 zip 이상 시나리오(`reader-zip-empty`/`reader-zip-two`)는 지운다(대신 0바이트·4MiB 초과 경로). 하네스 기대값 갱신 |
| C25 | 입력칸 규칙 = 앱 업데이트 (Phase 58 실기 발견, 2026-12-11) | `ReaderUpdateWindowViewModel.Validate`: 빈 값 → 숫자 4자리 아님(`InvalidFormat`, "버전 형식이 올바르지 않습니다. 예) 1008 (숫자 4자리)") → 최신 초과(`AboveLatest`, 앱과 같은 문장) → 현재와 같음 → 하향(경고) → 최신 → 상향. 서버 내역 일치 검사(`NotInList`)는 없앤다 |
| C26 | 완료 알림 정보 줄 (Phase 58 실기 사용자 요청, 2026-12-11) | 공용 알림창(`AlertMessage`·`AlertDialog`·`AlertDialogViewModel`·`Themes/Alert.xaml`)에 선택 인자 정보 줄(이름·값·보조 문구) 추가 — 없으면 기존과 똑같음(알림창 하네스·줄 폭 검증 그대로 통과). 리더기 성공 알림: 제목 "리더기 펌웨어 업데이트 완료", 줄 `모델`/`이전 버전`/`현재 버전`, 하향이면 "(이전 버전으로 되돌림)" 주황. 결과에 업데이트 전 버전·모델명이 필요하면 서비스 결과에 담는다. 갤러리·알림창 갤러리에 상·하향 두 경우 |
| C27 | 내역 상세 원문 그대로 (Phase 58 실기 사용자 결정, 2026-12-11) | 리더기·앱 업데이트 공통: `ReaderUpdateEntryViewModel`·`UpdateEntryViewModel`의 머리표 떼기(`StripBullet` 등)와 줄 앞 공백 제거를 없애고, `Themes/Update.xaml`의 줄머리 점(`UpdateItemBulletSize` Ellipse)을 그리지 않는다. 들여쓰기가 화면에서 유지되게(공백 보존 — 탭은 공백으로). 제어 문자 정리·토큰 모양 가림 등 보안 정리는 그대로. 두 화면 하네스 기대값 갱신 |
| C28 | 전송 중 종료 경고창 정리 (Phase 58 실기 B1, 사용자 결정 2026-12-11) | 진행 카드(`ReaderUpdateProgressWindow`)를 코드로 닫기 직전에 그 카드가 소유한 창(종료 막기 경고창 등)을 먼저 정상 닫기 경로로 닫는다 — 경고창은 전송이 끝나면 저절로 사라지고, 모달 대기가 남아 업데이트 창 `ShowDialog`가 돌아오지 않는 일이 없어야 한다(리더기 설정 창 정상 복귀). 회귀 하네스에 "경고창을 띄운 채 전송 끝 → 업데이트 창 닫힘 → 설정 창 복귀" 항목 추가 |
| C29 | 서버 연결 실패 문구 (Phase 58 실기 F1, 사용자 결정 2026-12-11) | 리더기 업데이트 창의 ①②③④ 연결 실패(타임아웃·연결 불가 = 네트워크 오류)는 앱 업데이트 창과 같은 문구 "서버에 연결하지 못했습니다. 네트워크 상태를 확인한 뒤 다시 시도해 주세요."로 보인다. 서버 거절(`respCode`≠`000`)·형식 오류는 지금처럼(응답 메시지·코드). 줄 폭 자동 검증 대상 |

구현 판단(CP2 후속, 메인 확인): ④ 첫 시도 대기 상한 **40초**(①·④ 각 15초 요청 제한 + 여유 — 닿으면 성공을 돌려주고 시도는 보관소에서 계속). 보관소는 `ReaderFirmwareConfirmHolder.Shared`(App `OnExit`에서 `StopAll`), 하네스는 별도 인스턴스. 60초 초과 시 마지막 관측이 판정 보류(응답코드 실패·규칙 밖 버전)면 리더기가 응답 중이므로 `VersionMismatch`(S16 없음) — PRD §4-7 "마지막에 응답이 없던 경우만 `RestartNoResponse`"와 일치(이전 구현은 응답코드 실패만 계속되면 `RestartNoResponse`였음).

## 착수 전 추가 확정 (사용자 확정 2026-12-10, 계획 검토 중)
| 항목 | 확정 |
|---|---|
| ③ 파일 | ~~서버는 zip(안에 파일 1개)~~ → **정정(사용자 확정 2026-12-10, Phase 56 커밋 뒤): 서버는 펌웨어 원본 파일(`.bin`·`.tar` 등)을 그대로 내려준다.** 압축 해제 없이 받은 바이트를 그대로 DLL에 넘기고(zip이 와도 그대로), 확장자 검사 없음(파일 이름은 로그만). 크기·해시 검증(`DownloadVerifier`)은 그대로, 0바이트·4MiB 초과면 `VerifyMismatch`. 디스크에 쓰지 않음 — C24 |
| ④ 재전송 | **리더기 업데이트 창을 닫을 때까지만** 백그라운드로 다시 보낸다(간격은 앱 업데이트와 같은 즉시·1분·5분·30분·이후 1시간). 창을 닫으면 멈추고 디스크에 남기지 않는다. 깨진 거절 응답이면 멈추는 규칙(앱 업데이트 PRD §3.1.1 2-1)도 같다 |
| 서버 계층 | 공통 코드 일반화(C9) — 앱 업데이트 하네스 4종 결과가 그대로여야 한다 |
| 알림 코드 | `S15` 전송 실패(-1701), `S16` 재부팅 응답 없음(C15) |
| 재부팅 판정의 통신 오류 (CP1 관찰 1) | 0x61이 통신 오류(포트 열림 안 됨·재연결 실패)로 끝나도 **TIMEOUT과 같게 센다**. 반복은 엄격히 순차(대체된 대기를 TIMEOUT으로 세지 않음 — CP1 L-2) |
| 키오스크 고유번호 없음 (P56-4 질의) | **앱 업데이트처럼 업데이트를 막는다.** 업데이트 창 "업데이트" 누른 순간(확인창 전) Error 알림창 — 앱 업데이트 `UpdateMessages.NoKioskIdMessage` 문구 재사용. 서비스 `UpdateAsync`도 같은 조건이면 시작하지 않음(결과 종류 추가 가능) — C17·C21 |
| CP2 L-1 다시 시도 뒤 ④ | "다시 시도"로 확인한 버전이 목표 버전이면 ④를 보낸다 — C22 |
| CP2 L-2 ④ 대기·재전송 범위 | ④ 첫 시도는 진행 카드 4단계에서 응답·15초 타임아웃까지 기다린 뒤 결과. ④ 실패여도 성공 알림. 거절은 로그만, 응답 없음은 **KFTCTaxCAP 종료 전까지** 리더기별 1개 보관소에서 재전송(창 닫아도 계속, 같은 리더기 재업데이트 시 이전 것 멈춤, 디스크 없음) — C22 |
| CP2 L-3 규칙 밖 버전 | 재부팅 판정에서 판정 보류(무응답 아님) — C23 |
| CP2 L-4 전송 전 0x61 응답코드 ≠ 00 | 버전이 읽히면 전송(재부팅 판정과 같은 기준) — C23 |
| 전송 중 앱 종료 (CP1 L-1) | 전송 중 트레이 "종료"는 Warning 알림창으로 막는다. 전송 중에는 `ReaderService.ClosePort`·`ReaderConnectionManager.CloseAll`/`Reopen`이 포트를 닫지 않는다. Windows 종료·로그오프는 막지 못하므로 로그만 — 계약 C20 |
- 남은 외부 확인: DP636X F/W 위치(Phase 58 실기 — PRD §9 #13).

## 이 Phase에서 손대지 않는 것
결제·키다운로드·무결성·초기화·상태체크 동작, 앱 업데이트의 동작과 화면(C9는 내부 구조만), 업데이트 창·진행 카드의 확정 디자인(PRD §5.6 — C18 문구만 추가), DLL 소스.

## 체크포인트
| CP | 위치 | 확인 |
|---|---|---|
| CP1 | P56-3 뒤 | C9 앱 업데이트 회귀 불변(요청 URL·판정 바이트 비교), C10 오프셋이 SPEC과 일치, C11 P/Invoke 시그니처가 헤더와 일치·델리게이트 수명·스레드·콜백 규칙, 가짜 서버가 PRD만 보고 만들어졌는지(S2) |
| CP2 | P56-5 뒤 | **Phase 55 CP1 범위(미뤄 둔 것) + Phase 56 전체** — 계약 C1~C19, 의존 방향(`Views→ViewModels→Services→Protocol`, 화면이 DLL·RTMS를 직접 모름), 재부팅 판정 규칙이 PRD §4-7과 같음, 취소 게이팅, 진행 중 창 닫기·결제 차단, 배포본 경로, 로그에 펌웨어 바이트 없음 |

## Task별 담당 · 모델 (전부 Opus)
| Task | 담당 | 넘겨줄 근거 |
|---|---|---|
| P56-1 RTMS 계층 일반화 | `csharp-wpf-developer` 에이전트 A (S1) | `docs/app_update/PRD.md` §2~§3, 이 문서 C9, PRD §4.1 |
| P56-2 리더기 전문·P/Invoke·엔드포인트 | `reader-dll-integration-developer` 에이전트 B (S1), SPEC 확인은 `reader-pinpad-spec-expert` | PRD §2·§3.6, `docs/reader_dll/펌웨어업데이트_앱세션전달.md`·`API명세서.md` §17, C10~C12 |
| P56-3 가짜 서버 리더기 시나리오 | 새 에이전트 C (**S2 — 앱 통신 코드 열람 금지**) | PRD §4.1, `docs/app_update/PRD.md` §3, C16 |
| CP1 | `checkpoint-reviewer`(새로, S3) | 중립 프롬프트 |
| P56-4 재부팅 판정·실제 서비스·코드 | 에이전트 A 이어서 | PRD §3.6·§4, C13~C15, 앞 Task 공개 API 요약 |
| P56-5 배선·문구·하네스·종료 막기·고유번호 | 에이전트 A 이어서 | C17~C21 |
| CP2 | `checkpoint-reviewer`(새로, S3) | 중립 프롬프트 |
| P56-6 마무리(V3) | 메인 | 완료 기준 실행, 문서 갱신, 커밋(사용자 확인 후) |

## P56-1. RTMS 계층 일반화
- C9. 앱 경로의 요청 문자열·검사·판정·로그가 지금과 같아야 한다.
- **확인**: `--rtms-test self`·`--rtms-test mock`·`--update-test self`·`--update-test mock`·`--update-ui-test self`·`--update-auto-test` 전후 결과 동일. 리더기 프로그램으로 만든 ②③④ 요청 URL을 로그로 확인(`model_code`가 고유번호 앞 3자리, `prog_type_code` `1100`).

## P56-2. 리더기 전문·P/Invoke·엔드포인트
- 착수 전 `reader-pinpad-spec-expert`로 `0x1D`(CKMOD 42바이트·거절 2바이트)와 `0x71`(인증식별번호 위치) 오프셋, 펌웨어 함수 시그니처·반환값을 확인해 결과를 보고에 붙인다.
- C10~C12. 가짜 엔드포인트 시나리오는 C12 목록 전부.
- **확인**: `dotnet build` 경고 0/오류 0. 파서 단위 확인(정상 42바이트·거절 2바이트·짧은 길이·영문 첫 자리 버전 `K212`→`0212`·숫자 아닌 버전 거부). 기존 리더기 회귀(`--payment-flow-test`, `--keydown-test`, `--memscan-test scanner`) 통과.

## P56-3. 가짜 서버 리더기 시나리오
- C16. 프롬프트에 `src/KFTCTaxCAP/Protocol/Rtms/`, `Services/Update/`를 읽지 말라고 적는다.
- **확인**: 스크립트(`scripts/rtms_api_test.ps1`과 같은 방식) 또는 curl로 리더기 ①~④와 앱 ①~④ 응답을 확인. 앱 쪽 `--rtms-test mock`·`--update-test mock` 통과.

## P56-4. 재부팅 판정·실제 서비스·코드
- C13~C15. 재부팅 판정기는 시계를 주입해 60초를 기다리지 않고 시험한다.
- **확인**: 판정기 단위 시나리오(DP636X형·TCP형·무응답·재부팅 안 함·첫 응답 TIMEOUT). 서비스는 가짜 엔드포인트 + 가짜 RTMS로 정상 1회.

## P56-5. 배선·문구·하네스·종료 막기·고유번호
- C17~C21.
- **확인**: `--reader-update-test self`·`mock` 전 경로 통과, `--reader-update-ui-test self` 105/105 유지, 갤러리 일반·컴팩트에서 전송 단계 문구 확인(캡처). 개발용 빌드에서 리더기 없이 버튼 → 리더기 확인 실패 Error 알림창(실제 경로) 1회.

## P56-6. 마무리 (V3)
ROADMAP Phase 56 완료 기준을 직접 실행한다. 회귀 전체(`--payment-flow-test`, `--keydown-test`, `--memory-clear-test`, `--memscan-test scanner`, `--pos-client-resilience-test`, 앱 업데이트 하네스 4종, 리더기 업데이트 하네스 2종)를 돌리고, 의존 방향을 grep으로 확인한다. `app.manifest` 원복 확인, PRD §9·ROADMAP·`fault_alert_catalog.md` 갱신, CLAUDE.md 8차 범위 단락은 Phase 58 완료 때(또는 사용자가 원하면 지금). 검증 기록을 남기고 사용자에게 보고한 뒤 멈춘다.

## Phase 56 검증 기록
| 구간 | 날짜 | 결과 |
|---|---|---|
| P56-1 V1 | 2026-12-10 | diff 확인(기존 함수는 `RtmsProgram.App` 위임 한 줄, 호출부 무변경, 금지 파일 수정 시각 12-07 그대로). 새 가짜 서버로 메인 재실행: `--rtms-test mock` 19/170, `--update-test mock` 20/149, `--update-ui-test mock` 15/75, `--update-auto-test mock` 7/78, `--rtms-test self` 145+69 — 전부 통과. 에이전트 보고: self 3종 전후 동일(118/141/80), 앱 요청 URL 전후 동일 |
| P56-3 V1 | 2026-12-10 | diff 확인(리더기 분기는 기존 토큰·형식 검사 뒤, ③ 응답·320 공통화). 에이전트가 변경 전·후 서버를 나란히 띄워 앱 요청 20건 응답 바이트 동일 확인. 리더기 모델코드 `SDR`/`DP6`은 가상값(`ReaderCatalog` 상수) |
| P56-2 V1 | 2026-12-10 | SPEC 확인(0x1D 42바이트 오프셋 2/18/29/33/37·거절 2바이트, 0x71 기존 파서 위치). `SendCommandSafe` 전송 중 BUSY 분기·델리게이트 필드 유지·전용 스레드 확인. 메인 재실행 `--reader-firmware-test self` 129/0. 에이전트 보고: `--payment-flow-test` 432/0, `--keydown-test` 128/0, `--memscan-test scanner` 통과, `--reader-update-ui-test self` 105/105 |
| CP1 | 2026-12-10 | **통과**(높음·중간 없음). 리뷰어 재실행: 빌드 0/0, reader-firmware 129, rtms self 145/69, rtms mock 170, update mock 149, payment-flow 432, keydown 128, 가짜 서버 curl. 낮음 L-1(전송 중 포트 닫기 미방어 → C20), L-2(대체된 대기가 Timeout으로 분류 → C13 순차 반복). 관찰 1(USB COM 재부팅 시 통신 오류 → 사용자 확정: TIMEOUT과 같게), 관찰 2(고유번호 앞 3자리가 영숫자가 아니면 `RtmsProgram.Reader` 예외 → P56-4가 결과로 변환) |
| P56-4 V1 | 2026-12-10 | 판정기(`ReaderRestartJudge`)가 PRD §4-7과 일치(버전 다름 또는 무응답 뒤 버전 응답 = 완료, 시간 초과 시 마지막 판정이 버전이고 무응답 없었으면 VersionMismatch, 아니면 RestartNoResponse). 앱 업데이트 `UpdateConfirmReporter`·`UpdatePendingStore` 무수정 확인. 카탈로그 S15·S16·다음 S17. 메인 재실행: 빌드 0/0, `--reader-update-ui-test self` 105/105. 에이전트 보고: 서비스 단위 검사 83/0(진입 인자 없음 — P56-5 하네스로 합침), reader-firmware 129, rtms self 145+69, update self 118. 판단 기록: `ResponseCodeFailure`는 버전 있으면 응답·없으면 판정 보류, 전송 직전 0x61은 `Version`만 허용. 고유번호 빈 값은 사용자 확정으로 업데이트 막기(C21) |
| P56-5 V1 | 2026-12-10 | 메인 재실행: 빌드 0/0, `--reader-update-test self` 종합 통과(reader-firmware 129·서비스 86·화면·종료 16), `--reader-update-test mock` 14/0(가짜 서버 18080). app.manifest 무수정(12-07). 에이전트 보고: reader-update-ui 106/106(NoKioskId 결과 종류 추가로 +1), alert-dialog 통과(새 Warning 제목 폭 Malgun 270.8/272 경계), payment-flow 432, keydown 128, 실제 경로 GUI 1회(리더기 없음 → CKMOD 실패 Error 알림창). 미확인: 실제 전송 중 종료 막기 화면(실기 필요) |
| CP2 | 2026-12-10 | 새 checkpoint-reviewer: Phase 55 + 56 전체 **통과**(높음·중간 0, 낮음 6). 직접 재실행 9종 전부 통과. L-1~L-4 사용자 결정 → C22·C23, L-5 주석, L-6 app.manifest 커밋 제외 |
| CP2 후속 V1 | 2026-12-10 | 메인 재실행: 빌드 0/0, `--reader-update-test self` 종합 통과(서비스 101), `mock` 14/0, `--update-test self` 118/118(앱 업데이트 코드 diff 없음). 에이전트 보고: reader-update-ui 106/106, payment-flow 432 |
| P56-6 V3 | 2026-12-10 | 메인 전체 회귀: payment-flow 432/0, keydown 128/0, memory-clear 10/0, memscan scanner 종합 통과, pos-client-resilience 종합 통과, rtms self 145+69·mock 170, update self 118·mock 149, update-ui self 141·mock 75, update-auto mock 78, reader-update self 종합 통과(129·101·16)·mock 14, reader-update-ui self 106/106, reader-firmware self 129, alert-dialog 종합 통과 — **전부 통과**. 의존 방향 grep: `ViewModels/ReaderUpdate`·`Views/ReaderUpdate` → Interop·Protocol·`RtmsClient` 0건, `Services/Reader`·`Protocol/Reader` → WPF 0건. `app.manifest`는 다른 작업의 미커밋 변경(asInvoker)이라 커밋에서 제외. ROADMAP 55·56 ✅, PRD §9 #10 확정, 카탈로그 S16 비대상 보강, 58 인계 작성 |
| C24 V1 | 2026-12-10 | ③ 원본 파일 그대로(커밋 `d1767d2` 뒤 정정). 리더기 경로에 zip·Compression 참조 0건(`System.IO.Compression`은 앱 업데이트용으로 유지). 메인 재실행: 빌드 0/0, `--reader-update-test self` 종합 통과(129·103·16), `mock` 17/0(보낸 바이트 SHA-256 = 가짜 서버 파일, 0바이트·4MiB 초과·zip 바이트 그대로), `--update-test mock` 149·`--rtms-test mock` 170 통과(앱 ③ 응답 무변경). 에이전트 보고: update self 118, reader-update-ui 106. 가짜 서버에 `reader-file-empty/-large/-zip` 시나리오와 제어 주소 `/__mock/reader-file` 추가 |

## Phase 56 → 58 인계
Phase 56은 가짜 엔드포인트(DLL 대신)·가짜 서버(`RtmsMock`, 리더기 모델 `SDR`/`DP6`은 가상값)로만 끝까지 확인했다. Phase 58에서 실기·실서버로 확인할 것:
1. **실리더기 XMODEM 전송 완주**(SDR 계열·DP636X): 전송 30초~4분 안내 문구와 실제 시간, 진행률 콜백 표시.
2. **재부팅 확인**: DP636X 옛 버전 응답 약 2초 → 무응답 → 새 버전, USB 가상 COM이 재부팅 때 사라졌다 돌아오는 경우(통신 오류 = TIMEOUT, 자동 재연결), 60초 안 완료.
3. **전송 중 종료 막기 실화면**: 트레이 "프로그램 종료"·홈 종료·X → Warning 알림창, 홈이 트레이에 숨어 있을 때 알림창 주인 창·앞으로 오기. 포트 콤보 변경이 전송 중 포트를 닫지 않는지.
4. **실서버(tbiz) ②③④**: 리더기 `model_code`(고유번호 앞 3자리)·`prog_type_code` `1100`·`prog_ver_code` 4자리(첫 자리 영문 → `0`)로 서버가 펌웨어를 고르는지, ③ 원본 파일(zip 아님, C24 — 파일 1개) 실제 형식, ④ `000`과 첫 시도 대기 시간(진행 카드 4단계, 상한 40초).
5. **④ 재전송**: 응답 없음 → 창 닫은 뒤에도 앱 수명 동안 재전송, 앱 업데이트 ④와 겹쳐도 무간섭.
6. **화면**: 진행 카드 전송 단계 둘째 줄 안내("펌웨어 크기에 따라 약 30초~4분 걸립니다")·아이콘 정렬 사용자 확인, 맑은 고딕 폴백에서 새 Warning 제목 폭(270.8/272 경계).
7. **배포본 빌드**(`KFTC_DISTRIBUTION`): 업데이트 버튼 "준비 중" 유지 — 코드로만 확인함.
8. CLAUDE.md 8차 범위 단락은 Phase 58 완료 때 추가.

## Phase 58 실기·실서버 기록 (2026-12-11, 실행계획 없이 사용자와 실기 확인 — 완료)
환경: 개발 PC, 리더기 SDR-300(COM3, 고유번호 C1424050825 → `model_code` C14, XMODEM 지원), 운영 서버 biz(가맹점 설정 "운영 서버"로 잠시 바꿈 → 끝난 뒤 OT 원복), 키오스크 고유번호 104814569012(현재 값 그대로, 사용자 결정), 개발용 빌드 `--home`(자동 업데이트 건너뜀).

| 항목 | 결과 |
|---|---|
| 서버 사전 확인(스크립트, ④ 없음) | ① `000` / ② C14 내역 1001·1004·1005·1006·1008, 최신 1008 — **현재 버전보다 높은 것만 내역에 줌** / ③ multipart, `fileAttachment` = 원본 `SDR-300_1008_230925.bin` 200,792바이트(압축 아님 — C24 확인), `fileLength`·`fileProgHash`(SHA-256) 일치 |
| 업데이트 창(실리더기·운영 서버) | CKMOD → SDR-300 / C1424050825 / 1008, ②로 "최신 펌웨어를 사용 중입니다" |
| **발견 1 → C25** | 최신일 때 하향 1006 입력이 "서버에 등록된 버전이 아닙니다"로 막힘(② 내역에 하향 버전이 없음) → 입력 규칙을 앱 업데이트와 같게(사용자 확정) |
| 하향 1008 → 1006 | ③ `SDR-300_1006_230213.bin` 199,520바이트 검증 통과 → 전송 22.5초 `READER_OK` → 재부팅 확인 Timeout(앱 5초)·BUSY(-1004) 뒤 1006 응답, 11.2초 완료 → ④ `000` 첫 시도 → 전체 34.1초, 성공 알림 |
| **발견 2 → C26** | 완료 알림 문구가 나열식 → 공용 알림창 정보 줄(모델/이전 버전/현재 버전, 하향 보조 문구) |
| **발견 3 → C27** | 내역 상세가 `● □ …`로 겹치고 하위 항목 들여쓰기 사라짐 → 앱·리더기 모두 서버 원문 그대로 |
| 상향 1006 → 1008(C25~C27 반영 빌드) | 내역 원문(□·들여쓰기) 표시 → 전송 22.7초 `READER_OK` → 재부팅 확인 DLL Timeout 1회 뒤 1008 응답, 8.2초 완료 → ④ `000` → 전체 31.2초, 정보 줄 완료 알림(모델 SDR-300 / 이전 1006 / 현재 1008) → 창 "최신 펌웨어를 사용 중입니다" |
| 관찰 | 앞 0x61이 앱 5초 타임아웃으로 끝난 직후 다음 0x61이 DLL BUSY(-1004) — 통신 오류 = TIMEOUT 규칙으로 정상 처리. RTMS 공통 로그가 리더기 버전을 앱 형식으로 적음(`최신 10.0.8(1008)`) — 표시만의 문제 |
| 2차 실기(구석구석, 같은 날) — 통과 | 서버 연결 실패(OT → tbiz, ① 15초 Timeout → "버전 정보를 가져오지 못했습니다" + 다시 시도·닫기) / 다시 시도 동작 / 로딩 중 닫기(① 취소, 창 닫힘) / 리더기 없는 포트(COM2 → CKMOD 5초 무응답 → "리더기 정보를 가져오지 못했습니다", 창 안 엶, 취소 시 포트 설정 COM 03 유지) / 입력 규칙 실화면(`12a4`·`100` 형식, `9999` 최신 초과, `1008` 현재, `0900` 하향 경고, 빈칸, `1007` 상향 안내, "최신 버전으로") / 하향 확인창 "아니요" → 업데이트 안 함 / 서버에 없는 버전 0900 → ③ multipart 거절 `320` "프로그램 버전 정보 없음" → "펌웨어를 받지 못했습니다(응답코드 320)", 리더기 손대지 않음(전체 0.1초) / 전송 중 홈 "프로그램 종료"·창 닫기 요청 → "리더기 펌웨어를 업데이트하는 중입니다" 경고로 막고 전송 계속 / 실제 하향 완료 알림 주황 보조 문구 / 하향 뒤 같은 창에서 상향 / 업데이트 뒤 상태체크 정상(`SDR-3001008`) / 하향·상향 2회 더(모두 ④ `000`) |
| **발견 B1(버그) → C28** | 전송 중 종료 요청 경고창을 누르지 않은 채 전송이 끝나면, 경고창은 진행 카드와 함께 사라지지만 그 모달 대기(DispatcherFrame)가 남아 업데이트 창을 닫아도 `ShowDialog`가 돌아오지 않음 → 리더기 설정 창 전체가 꺼진 채 멈춤(종료도 불가, 프로세스 종료로만 복구). 사용자 동작(홈 "프로그램 종료")으로 재현, 디버거 스택으로 확인(`AlertDialog.ShowCore` ← `BlockExitIfFirmwareUpdating` 프레임 잔존). 원인: 경고창 owner = 진행 카드(`FindTopReaderUpdateWindow`), 진행 카드는 `Show()` 창이라 코드로 닫힐 때 소유한 모달 경고창이 정상 닫기 경로를 거치지 않음. 경고창을 바로 누르면 문제없음 |
| 발견 F1(문구) → C29 | 서버 연결 실패(타임아웃·연결 불가)가 리더기 창에서 "서버가 요청을 처리하지 못했습니다."로 나옴 — 앱 업데이트 창은 같은 상황에 "서버에 연결하지 못했습니다. 네트워크 상태를 확인한 뒤…" |
| C28·C29 수정 뒤 실기 재확인(같은 날) | F1: OT(tbiz 연결 불가) → "버전 정보를 가져오지 못했습니다 / 서버에 연결하지 못했습니다. / 네트워크 상태를 확인한 뒤 다시 시도해 주세요." / B1: 하향 전송 중 홈 "프로그램 종료" → 경고창을 누르지 않고 둠 → 전송 끝에 로그 "닫기 전에 소유 창 닫음 — AlertDialog" → 성공 알림 → 업데이트 창 닫으면 "업데이트 창 닫힘", 리더기 설정 창 정상 복귀 / 1008 복구(④ `000`), VAN OT 원복. 하네스: 빌드 0/0, `--alert-dialog-test`·`--reader-update-ui-test`(124)·`--update-ui-test`(141)·`--reader-update-test` 통과. 단 `--reader-update-test`의 [P] "멈춘 뒤 ④ 요청 더 없음"이 오늘 19회 중 1회 간헐 실패(멈춘 순간 이미 나가던 ④ 요청이 가짜 서버에 늦게 집계되는 하네스 타이밍 — 제품 동작 영향 없음) → 하네스 보완: 가짜 서버 집계가 300ms 동안 안 바뀔 때까지 기다린 뒤 기준을 잡고 1초 더 지켜봄(`WaitCountStable`), 보완 뒤 10회 연속 통과 |
| 관찰 | 재부팅 확인 1회차 0x61이 앱 5초 타임아웃으로 끝난 뒤 DLL이 약 10초에 `READER_EVENT_TIMEOUT commandCode=0x70` 콜백을 늦게 보냄 → 그 사이 2회차가 BUSY. 판정에는 영향 없음(3회차에 버전 확인, 8~11초) |
| 미확인(남음) | -1701 등 전송 실패 경로(실기로 일부러 만들면 리더기 위험 — 하네스로 검증), ④ 무응답 재전송(운영 서버로 못 만듦 — 가짜 서버로 검증), 배포본 빌드(관리자 권한 → 자동 조작 불가), 트레이 메뉴 "종료" 자체 클릭(같은 처리 함수 — 홈 버튼·창 닫기로 확인), 앱 업데이트 내역 원문 실데이터(운영 서버 앱 내역 0건) |
| tbiz 확인 안 함(2026-12-11 사용자 결정) | tbiz는 운영(biz)과 같은 서버 구성이라 따로 확인하지 않는다 — 실서버 확인은 biz 실기 E2E(하향·상향 7회, 모두 ④ `000`)로 갈음 |
| DP636X + USB 가상 COM 실기(2026-12-11, 사용자 조작) — 통과 | DUALPAY636XK(D3020120344, 모델코드 D30), FTDI USB 직렬 COM10 115200bps, biz. CKMOD `K212` → `0212`(C23 첫 자리 영문 → `0`) → ② `prog_ver_code=0212` 정상. 하향 0212 → 0209: ③ `DP636X_K209_250219.tar` 1,536,000바이트 검증 통과, 업데이트 전 0x61 정상, 전송 READER_OK 221.6초, 재부팅 확인 8회째 0209(32.4초 — 전송 직후 약 10초는 이전 버전 K212 응답(판정 보류), 이어 재부팅 무응답), ④ 첫 시도 `000`, 전체 254.7초. 상향 0209 → 0212: ③ `DP636X_K212_250804.tar` 1,597,440바이트, 전송 216.7초, 재부팅 확인 9회째 0212(35.5초), ④ `000`, 전체 252.7초. 재부팅 확인 제한 60초 대비 여유 약 25초 — DP636X는 SDR-300(8~11초)보다 재부팅 확인이 3배 넘게 걸림. 재부팅 중 BUSY 1회(늦은 DLL 시간 초과 신호, 결과 영향 없음) |
| TCP-11 + USB 가상 COM 실기(2026-12-11) — 쓰기 전 중단 | TCP-11-K1(C5426110146, 모델코드 C54, F/W 1002), COM10. 초기화 0x60·CKMOD 정상, ② 최신 1003. 그러나 0x61(상태체크·업데이트 전 버전 확인)·0x63(키다운로드)에 SPEC에 없는 프레임 `02 00 03 4E 30 31 03 4F`('N' + "01", 길이·LRC도 SPEC 규칙과 다름)로 응답 → DLL이 버리고 5초 시간 초과 → 업데이트 전 0x61 실패로 중단(리더기 손대지 않음, 설계대로). 열린 질문: ① 제조사 — 'N 01'의 의미·정상 상태 복구 방법, ② 서버팀 — 1003 요청에 `TCP11_1002_0721.bin`(513,762바이트)이 내려옴(1003 자리에 1002 파일 등록 의심) |
| TCP-11 리더기 상태 복구 뒤 재시험(같은 날, 사용자 조작) — 버전 불일치 판정 확인 | 사용자가 리더기를 고친 뒤 상태체크 0x61 성공(00)·키다운로드 0x73 성공(키버전 03) — `N 01`은 리더기 상태 문제였음(앱·DLL 무관). 1003 업데이트: ③ 같은 파일 `TCP11_1002_0721.bin`, 업데이트 전 0x61 정상, 전송 READER_OK 64.7초, 재부팅 확인 1회 무응답 → 2회째 1002(8.1초) → **VersionMismatch**(1002 ≠ 목표 1003), 전체 72.9초, **④ 보내지 않음**(성공 아님 — 설계대로), 문구 "업데이트 뒤 버전이 맞지 않습니다". 리더기는 1002로 정상. **서버 등록 오류 실기로 확인**: 운영(biz)의 C54 1003 자리에 1002 펌웨어 파일이 등록됨 → 서버팀에 정정 요청 필요 |
| SDR-300 다시 시험(같은 날 15:01, 사용자 조작 — 오전 로그 파일은 사용자가 지움) | 하향 1008 → 1004: ③ `SDR-300_1004_211206.bin` 190,636바이트, 재부팅 확인 2회째 1004, 전체 30.1초, ④ `POST …/download/confirm?term_unique_no=10481456902&model_code=C14&prog_type_code=1100&prog_ver_code=1004&reg_no=2208201439&term_no=010000160000GIRO` → `000` 정상 완료. 서버 화면에 오전 SDR-300 보고가 안 보인 원인은 서버팀 확인 — ④에 리더기 고유번호가 없고 `term_unique_no`·`reg_no`·`term_no`가 키오스크 값이라 같은 키오스크의 다른 리더기 보고(14:35 DP636X D30 0212)가 덮어썼을 가능성(PRD §9 #15) |

### Phase 58 완료 (2026-12-11)
- ROADMAP 완료 기준("PRD §7 통합 표 전 항목 실기 통과, 못 한 것은 사실대로 기록, 미확정 표 갱신") 충족으로 닫는다 — 결과 요약은 PRD §7 "Phase 58 실기 결과", 미확정 갱신은 PRD §9.
- 실기 통과: SDR-300(COM3) 하향·상향 8회, DP636X(USB COM10) 하향·상향, 버전 불일치 판정(TCP-11 — 서버 등록 오류), 서버 연결 실패·리더기 없음·서버 거절(320)·전송 중 종료 막기·B1/F1 수정 뒤 재확인. 실기 발견 C25~C29는 수정·하네스·실기 재확인까지 완료.
- tbiz는 확인하지 않았다(사용자 결정 — biz와 같은 구성, biz로 갈음).
- 못 한 것(사실대로): **배포본 빌드 실행**(관리자 권한 설치 — 배포본은 보안인증 심사로 업데이트 버튼 "준비 중" 유지, 2026-12-01 결정 — 코드로만 확인), 전송 중 케이블 분리·-1701(리더기 위험 — 하네스로 검증), ④ 무응답 재전송(운영 서버로 못 만듦 — 가짜 서버로 검증), 맑은 고딕 폴백 Warning 제목 폭(자동 검증 270.8/272만), Win7.
- 외부 확인 대기: 서버팀 — ① TCP-11(C54) 1003 자리에 1002 파일 등록, ② 키오스크당 ④ 한 건만 남는지(리더기별 기록이 필요하면 ④ 요청 필드 추가 — 서버 API 변경). 제조사 — TCP-11 `N 01` 응답 의미(리더기 상태 이상 때, 복구 뒤 정상).
- 지켜볼 점: DP636X 재부팅 확인 32~36초(제한 60초 대비 여유 약 25초).
