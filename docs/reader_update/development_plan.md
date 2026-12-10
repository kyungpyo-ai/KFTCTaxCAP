# 실행계획서: 리더기 펌웨어 업데이트 (8차 범위)

> `PRD.md`(무엇을) → `ROADMAP.md`(순서) → **이 문서(Task 단위 지시·완료 조건)**. 각 Phase의 절은 그 Phase **착수 직전**에 작성한다.
> 현재 작성된 절: **Phase 55(작성 2026-12-09)**. Phase 54는 DLL 저장소에서 진행한다(`dll_handoff.md`).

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
