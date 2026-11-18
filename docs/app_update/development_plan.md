# 실행계획서: 프로그램 버전 업데이트 (7차 범위)

> `PRD.md`(무엇을) → `ROADMAP.md`(순서) → **이 문서(Task 단위 지시·완료 조건)**. 각 Phase의 절은 그 Phase
> **착수 직전**에 작성한다. 현재 작성된 절: **Phase 46(작성·완료 2026-11-02)**, **Phase 47(작성 2026-11-02·완료 2026-11-03)**, **Phase 48(작성 2026-11-03·완료 2026-11-04)**, **Phase 49(작성·완료 2026-11-04)**, **Phase 50(작성 2026-11-05)**.

## 공통 작업 규칙 (모든 Phase)

### 모델 — 전부 Opus (2026-11-02 사용자 확정)

- **메인 세션과 구현 위임 모두 Opus 5.5**를 쓴다. Sonnet·Haiku는 쓰지 않는다. 이 범위의 핵심(multipart 바이너리 파싱, 응답 모양
  판별, 자기 업데이트 순서)은 경계값 하나가 틀려도 "해시 불일치" 같은 엉뚱한 증상으로 드러나 원인을 찾기 어렵다. 그래서 처음부터
  정확하게 구현하는 쪽을 택했다. 가짜 서버도 기준 역할이라 같은 이유로 Opus로 만든다.
- 에이전트 정의의 기본 모델이 Opus가 아니면 Agent 호출에 `model: "opus"`를 명시한다.
- **모델이 하나뿐이므로 독립성은 "맥락 분리"로 확보한다.** 아래 "검증 구간"과 "세션 초기화 구간"이 그 장치다. 같은 맥락에서
  만들고 같은 맥락에서 검사하면 같은 착각을 그대로 통과시키기 때문이다.

| 에이전트 | 이 범위에서 쓰는 곳 |
|---|---|
| (메인 세션, 직접) | 실행계획 작성, Task 검증(diff 직접 읽기 + 명령 재실행), 문서 갱신, 사용자 보고 |
| `csharp-wpf-developer` (`model: "opus"`) | 구현 Task 전부. 도구가 Read/Edit/Write/Bash/PowerShell·`mcp__windows__*`라 콘솔·HTTP 코드와 화면 모두 맡을 수 있다 |
| `checkpoint-reviewer` (Opus) | 체크포인트 독립 검증 |

### 검증 구간 (V1~V3)

| 구간 | 언제 | 누가 | 하는 일 | 통과해야 다음으로 |
|---|---|---|---|---|
| **V1 Task 검증** | 각 Task 구현 보고 직후 | 메인 | 보고를 그대로 믿지 않는다. diff 전체를 직접 읽고 "Opus 확인 포인트"를 대조하며, Task 테스트의 핵심 명령 1개를 직접 다시 실행한다. 결함은 같은 구현 에이전트에 SendMessage로 돌려보내고, 수정분만 다시 확인한다 | 다음 Task |
| **V2 체크포인트** | 이 문서의 CP 지점 | `checkpoint-reviewer`(새 서브에이전트) | 중립 프롬프트(아래)로 diff·문서를 처음 보는 눈으로 검증하고 빌드·하네스를 직접 재실행한다. 지적은 해당 구현 에이전트가 고치고, 메인이 수정분을 재확인한다 | 다음 Task 묶음 |
| **V3 Phase 완료 검증** | Phase 마지막 Task 뒤 | 메인 | 완료 기준 전부를 직접 실행(빌드, 하네스 전체, 의존 방향 grep), 결과를 이 문서 "검증 기록"과 ROADMAP에 기록 → **사용자에게 결과 보고 후 멈춘다**(다음 Phase는 사용자 확인 뒤) | 커밋·다음 Phase |

**`checkpoint-reviewer` 중립 프롬프트**: diff 범위(커밋 범위 + 미커밋), PRD/이 문서의 해당 절 경로, CP 확인 항목만 넣는다. 메인의
결론("여기는 확인했다", "이건 의도다")은 넣지 않는다.

### 세션 초기화 구간 (맥락을 새로 시작하는 지점)

| 지점 | 무엇을 새로 시작하나 | 이유 | 넘겨줄 것(이것만) |
|---|---|---|---|
| **S1 구현 묶음 시작** | 새 구현 에이전트 | 앞 묶음의 구현 판단에 끌려가지 않게 | Task 표의 "넘겨줄 근거" 칸 문서 경로 + 이 문서 해당 Task 절 + 앞 묶음의 **공개 API 요약**(구현 설명 아님) |
| **S2 가짜 서버(대조 기준) 구현** | 새 구현 에이전트, **앱 통신 코드 열람 금지** | 앱과 가짜 서버를 같은 맥락이 만들면 같은 오해(경계 처리, 필드 이름)를 양쪽에 똑같이 넣어 테스트가 거짓 통과한다 — KioskSim "독립 전사" 원칙과 같다 | PRD §3·서버 샘플 txt·이 문서 P46-3 절. `src/KFTCTaxCAP/Protocol/Rtms/`, `Services/Update/`는 읽지 말라고 프롬프트에 명시 |
| **S3 체크포인트** | 새 `checkpoint-reviewer` | 구현·검증 어느 쪽 맥락도 없는 눈 | 위 중립 프롬프트 |
| **S4 Phase 경계** | **메인 세션 초기화**(사용자가 `/clear` 후 새 대화) | Phase 하나를 지나며 쌓인 맥락(실패한 시도, 지나간 결정)이 다음 Phase 설계를 흐리지 않게. 자동 요약(compaction)이 Phase 중간에 일어나 결정이 뭉개지는 것도 막는다 | 이 문서의 "검증 기록"·"다음 Phase 인계" 절, ROADMAP 상태 표, 커밋. 새 세션은 CLAUDE.md → PRD → ROADMAP → 이 문서 순으로 읽고 시작한다 |

- **메인 세션은 Phase 중간에 초기화하지 않는다.** 단, 체크포인트 V2 직후는 예외적으로 초기화해도 되는 지점이다(이 문서의 검증 기록이
  최신이면). 그 밖의 지점에서는 Task 검증 맥락이 끊기므로 하지 않는다.
- 결함 수정은 **같은 구현 에이전트를 SendMessage로 이어서** 쓴다(초기화하지 않음). 왜 그렇게 짰는지 아는 맥락이 수정에 유리하고,
  독립성은 V1·V2가 맡는다.
- Phase가 끝나면 메인은 "다음 Phase 인계" 절(남은 미확정, 다음 Phase가 기대는 공개 API, 알려진 한계)을 이 문서에 남기고 사용자에게
  세션 초기화를 권한다.

### 관리자 권한(`app.manifest`)

앱이 `requireAdministrator`라 GUI 자동화(캡처·클릭)가 UIPI에 막힌다. 화면 검증이 필요할 때만 `asInvoker`로 낮추고 **확인 즉시 되돌린다**.
실행 중인 `KFTCTaxCAP.exe`가 사용자 세션의 것인지 확인하지 않고 종료하지 않는다. (Phase 46은 화면이 없어 해당 없음.)

---

# Phase 46 — 통신 계층 + 가짜 서버

**이 Phase가 끝나면**: 화면 없이 하네스 하나로 앱의 RTMS 통신 코드가 가짜 서버와 ①~④를 주고받고, PRD §3·§7의 모든 응답 모양
(정상·업무 오류·토큰 오류 JSON·text 오류·HTML·끊김·시간 초과·크기/해시 불일치)을 PRD대로 판정하는 것이 자동으로 확인된다.
업데이트 창·설치·자동 업데이트는 아직 없다.

> **실수가 나기 쉬운 곳**: ① multipart 본문을 문자열로 바꿔 자르는 것(zip 바이트가 깨진다 — 끝까지 `byte[]`와 오프셋으로 다룬다),
> ② 파트 본문 끝의 `\r\n`(다음 경계 앞 줄바꿈)을 본문에 포함하거나 하나 더 잘라 크기가 ±2 어긋나는 것, ③ zip 바이트 안에 우연히
> `--`나 `\r\n`이 있어 잘못 자르는 것(경계 문자열 전체 `\r\n--{boundary}`로만 찾는다), ④ 경계 길이가 고정이라고 가정하는 것(샘플에
> 32자·33자가 섞여 있다), ⑤ HTTP 4xx/5xx를 예외로 처리해 본문의 `respCode`를 못 읽는 것(판정은 본문으로만, PRD §3.1),
> ⑥ `ServicePointManager.SecurityProtocol`을 `=`로 덮어써 다른 프로토콜을 꺼 버리는 것(`|=`로 TLS 1.2만 더한다), ⑦ 토큰 원문이
> 로그에 남는 것.

## 착수 전 확정 사항

1. **모델 전부 Opus, 검증·초기화 구간** — 2026-11-02 사용자 확정(위 공통 규칙).
2. **판정 규칙** — `respCode`로만, `000`이 아니면 재시도 없이 종료, 응답 모양별 처리 순서(PRD §3.1·§3.1.1, 2026-11-02 확정).
3. **가짜 서버로 개발, 주소는 레지스트리로 덮어쓰기, 배포본은 무시** — PRD §8, 2026-11-02 확정.
4. **아래 4개 — 2026-11-02 사용자 확정(전부 제안안)**:

| # | 항목 | 확정 | 대안(채택 안 함) |
|---|---|---|---|
| D1 | JSON 처리 | **`JavaScriptSerializer`**(`System.Web.Extensions` — .NET Framework 4.8 기본 포함, 패키지 추가 없음, Win7 동작). 알 수 없는 모양의 오류 JSON도 `Dictionary`로 받아 `respCode`만 찾을 수 있다 | `DataContractJsonSerializer`(모양이 정해진 응답만 편함) / Newtonsoft 패키지 추가(배포 dll 하나 늘어남) |
| D2 | 가짜 서버 형태 | **WinForms 창 + 제어용 주소**(`/__mock/...`) — KioskSim·ErrorInjector와 같은 모양. 사람은 창에서 시나리오를 고르고, 하네스는 제어용 주소로 바꾼다 | 콘솔 프로그램(창 없음) |
| D3 | 가짜 서버 프로토콜 | **`http://127.0.0.1:<포트>` 평문**. TLS 경로(인증서·TLS 1.2·Win7 암호 스위트)는 Phase 50 실서버에서만 확인 | 자체 서명 인증서로 https — 인증서 설치·신뢰 등록이 필요해 개발 PC마다 손이 간다 |
| D4 | 시간 제한 | ①②④: 요청 하나 **전체 15초**(PRD §6.3의 연결 5초 + 응답 10초와 최악 시간이 같다. net48 `HttpClient`는 연결 시간만 따로 제한할 수 없다). ③: 전체 제한 없이 **30초 동안 데이터가 한 바이트도 안 오면** 중단 | 연결·응답을 따로 재려면 `HttpWebRequest`로 직접 구현 |

## 착수 전 전제 (코드 실측, 2026-11-02)

- **HTTP 코드 없음** — 앱에 HTTP 클라이언트·JSON 처리가 없다(PRD §1). 패키지는 `CommunityToolkit.Mvvm`, `Microsoft.Data.Sqlite`뿐
  (`KFTCTaxCAP.csproj`). `System.Net.Http`는 SDK 형식 net48 프로젝트의 암시적 참조에 들어 있는지 빌드로 확인하고, 없으면
  `<Reference Include="System.Net.Http" />`를 넣는다. D1에 따라 `<Reference Include="System.Web.Extensions" />`를 추가한다.
- **프로세스 x86**(`PlatformTarget`) — 큰 `byte[]`를 여러 번 복사하지 않는다(파서는 복사 대신 오프셋·길이를 돌려준다).
- **로그** — `Services/Diagnostics/LogCategory.cs` 9종 + `LogCategoryText.ToText` 매핑, 카테고리 폭 8 고정 패딩(운영 PRD §1.3-b).
  `UPDATE`(6자)를 추가해도 폭은 그대로다. `FileLogger.Info/Warn/Error(LogCategory, message, code, transactionId)`.
- **설정** — `ShopSettings.VanMode`(`R`/`OT`/`IT`, 이상값은 `R`로 폴백), `ShopSettings.KioskId`(AN20). 레지스트리 루트
  `HKCU\Software\KFTC_VAN\KFTCTaxCAP\`, 하위 키 `TCP`·`SERIALPORT`(`ShopSettingsService.cs:51-52`). `UPDATE` 하위 키는 아직 없다.
- **배포본 표시** — `KFTC_DISTRIBUTION` 상수(`make_installer.ps1`이 `-p:KftcDistribution=true`). 켜지면 `App.OnStartup`이 진단 인자를 무시한다.
- **진단 인자 체인** — `App.xaml.cs`의 `else if (args[0] == "--...")`(28개). 자동 판정 하네스는 `Task.Run(XxxTestScenarios.RunAll)` +
  FileLogger 통과/실패 줄(예: `--pos-client-test`, `App.xaml.cs:408-414`).
- **테스트 도구 프로젝트** — `src/KFTCTaxCAP.KioskSim/`, `src/KFTCTaxCAP.ErrorInjector/`(WinForms, net48, 솔루션 등록). 설치 파일은
  `KFTCTaxCAP` 출력(`installer/…iss` `BinDir`)만 담으므로 새 도구 프로젝트는 배포물에 들어가지 않는다.
- **서버 샘플** — `docs/app_update/api/tms api 통신 샘플 (1).txt`(CP949). Swagger 화면을 글자로 복사한 것이라 **zip 바이트는 깨져 있다**
  (바이트 단위 원본이 아님). 쓸 수 있는 것은 구조다: 경계 문자열(영숫자 32·33자), 파트 헤더 순서 `Content-Disposition` →
  `Content-Type` → `Content-Length`, 파트별 `Content-Length` = 바이트 수, 오류 응답은 `respCode`·`respMessage` 두 파트,
  끝 경계 `--{boundary}--`. 응답 HTTP 헤더(`Content-Type: multipart/form-data; boundary=…`)는 샘플에 없다 → 표준 형식으로 가정하고
  Phase 50에서 실측한다.

## 이 Phase에서 손대지 않는 것

- 홈 화면 버튼·업데이트 창·로딩창(Phase 48·49), 다운로드 파일 저장·압축 해제·설치·완료 보고 대기(Phase 47).
- 기존 설정 화면·결제 흐름·로그 형식(카테고리 하나 추가 외).
- 설치 스크립트(`installer/`, `scripts/make_installer.ps1`).

## 위험 · 미확정

| # | 항목 | 대응 |
|---|---|---|
| 1 | 실제 응답 `Content-Type`의 boundary 표기(따옴표 유무, 매개변수 순서) | 파서가 `boundary="…"`/`boundary=…`, 대소문자, 다른 매개변수와 섞인 경우를 모두 받는다. 실측은 Phase 50 |
| 2 | 줄바꿈이 `\r\n`이 아니라 `\n`인 서버 | RFC는 `\r\n`. 파서는 `\r\n`을 기본으로 하되 `\n`만 쓴 본문도 받는다(자체 검사에 포함) |
| 3 | 파트 `Content-Length`와 경계 위치가 어긋나는 응답 | 경계 기준으로 자르고, `Content-Length`가 있는데 다르면 WARN 로그만 남긴다(판정은 `fileLength`·해시가 한다) |
| 4 | Win7 TLS 1.2 | 가짜 서버는 평문(D3)이라 확인 불가 → Phase 50 |
| 5 | ③ 다운로드 크기(설치 파일 + vc_redist 수십 MB)를 x86 메모리에 통째로 받기 | 받는 동안 `MemoryStream` 하나, 파싱은 복사 없이 오프셋. 100MB 넘으면 중단(상한값은 제안) |

## 체크포인트

| 구간 | Task | 성격 |
|---|---|---|
| S1 → V1 | P46-1 → P46-2 | 같은 구현 에이전트 A가 이어서(공개 API가 이어짐). Task마다 V1 |
| **V2 = CP1** | P46-1 ~ P46-2 | 통신 핵심 — 파서·판정·클라이언트. 가짜 서버를 만들기 **전에** 독립 검증(기준을 만들기 전에 대상이 PRD대로인지 먼저 확인) |
| S2 → V1 | P46-3 | 새 에이전트 B, 앱 통신 코드 열람 금지 |
| S1 → V1 | P46-4 | 새 에이전트 C(PRD 기대값 + P46-2 공개 API만 보고 하네스 작성) |
| **V2 = CP2** | P46-3 ~ P46-4 + 전체 | 가짜 서버가 샘플·PRD와 같은지, 하네스 기대값이 PRD에서 왔는지, 전체 시나리오 재실행 |
| V3 | P46-5 | 메인 — 완료 기준 전부 직접 실행, 문서 갱신, 사용자 보고 → **S4(세션 초기화 권고)** |

## Task별 담당 · 모델

| Task | 담당 | 모델 | 맥락 | 넘겨줄 근거 |
|---|---|---|---|---|
| P46-1 프로토콜 계층 | `csharp-wpf-developer` = **에이전트 A** | Opus | S1 새로 | PRD §2·§3·§7, 서버 샘플 txt, 이 문서 공통 규칙 + P46-1 |
| P46-2 통신 서비스 | 에이전트 A (SendMessage로 이어서) | Opus | 이어서 | PRD §3·§6.3·§7·§8, 이 문서 P46-2, 운영 PRD §1.3-b(카테고리) |
| CP1 | `checkpoint-reviewer` | Opus | S3 새로 | 중립 프롬프트: diff 범위, PRD §2·§3·§7·§8, 이 문서 CP1 항목 |
| P46-3 가짜 서버 | `csharp-wpf-developer` = **에이전트 B** | Opus | **S2 새로 · 앱 통신 코드 열람 금지** | PRD §3, 서버 샘플 txt, 이 문서 P46-3, ROADMAP "서버 없이 개발하는 방법" |
| P46-4 하네스 | `csharp-wpf-developer` = **에이전트 C** | Opus | S1 새로 | PRD §3·§7, 이 문서 P46-4, P46-2 **공개 API 요약**(메인이 작성), P46-3 제어 주소 요약 |
| CP2 | `checkpoint-reviewer` | Opus | S3 새로 | 중립 프롬프트: diff 범위, PRD §3·§7·§8, 서버 샘플, 이 문서 CP2 항목 |
| P46-5 마무리 | 메인 직접 | Opus | — | — |

에이전트 A가 P46-1·P46-2를 함께 맡는 이유: P46-2는 P46-1의 타입을 그대로 쓰고, 같은 사람이 만들어야 경계(무엇을 Protocol에, 무엇을
Services에 둘지)가 흔들리지 않는다. 독립 검증은 V1(메인)과 CP1이 맡는다.

---

## P46-1. `Protocol/Rtms/` — 버전 변환 · 응답 모델 · multipart 파서 · 응답 판별 (에이전트 A)

| 파일(제안) | 내용 |
|---|---|
| `Protocol/Rtms/RtmsVersion.cs` | PRD §2. `string ToCode(int major, int minor, int patch)`(범위 밖이면 예외), `bool TryParseCode(string code, out (int,int,int))`(정확히 숫자 4자리만), `bool TryParseDisplay(string text, out …)`(`x.y.z`, 주 0~99·부/수정 0~9, 앞뒤 공백 허용, 그 밖 거부), `string ToDisplay(…)`, 비교. 앱 버전(`AppVersionInfo.AppVersion`)을 코드로 바꾸는 진입점 하나 |
| `Protocol/Rtms/RtmsModels.cs` | 응답 모델: `TokenResponse(Token, ExpireDatetime)`, `VersionResponse(LatestVerCode, ProgTypeName, Updates)` + `UpdateEntry(VerCode, Summary, Detail)`, `DownloadParts(FileName, FileLength, FileHash, File = 원본 버퍼·오프셋·길이)`. 요청 값 상수 `RtmsConstants`(`P92`, `1100`, `User-Agent`·URI 4개) |
| `Protocol/Rtms/RtmsOutcome.cs` | 결과 종류 `enum RtmsOutcomeKind { Success, Rejected, Malformed, NetworkError, Timeout }` + 결과 클래스(종류, `RespCode`, `RespMessage`, 형식 오류 요약, HTTP 상태, Content-Type). 속성 `ServerAnswered` = Success 또는 Rejected(Phase 47 ④ 재전송 판단에 씀 — PRD §4.2 "응답을 받지 못했을 때만") |
| `Protocol/Rtms/MultipartReader.cs` | PRD §3.4. 입력 `(byte[] body, int length, string contentType)` → 파트 목록(이름, 파일명, 파트 Content-Type, 선언된 Content-Length, 본문 오프셋·길이). boundary는 Content-Type에서 읽는다(따옴표·대소문자·매개변수 순서 무관). 경계 검색은 `\r\n--{boundary}` 바이트열 전체로, 첫 경계만 본문 맨 앞의 `--{boundary}`. 끝 경계 `--` 처리. 파트 헤더/본문 구분은 첫 빈 줄. 이름으로 찾기(`Find("respCode")`) — 순서 무관. **본문을 문자열로 바꾸지 않는다**(텍스트 파트만 꺼낼 때 charset, 없으면 UTF-8로 해석) |
| `Protocol/Rtms/RtmsResponseClassifier.cs` | PRD §3.1.1 순서 그대로: `multipart/*` → 파트에서 `respCode`/`respMessage`, `application/json`(또는 `+json`) → JSON에서, 그 밖이거나 못 찾음 → Malformed(본문 앞 200자, 텍스트로 해석 가능한 경우만). 본문 없음/빈 본문 → Malformed. HTTP 상태는 결과에 담기만 한다. `respCode`가 `000`이면 Success, 아니면 Rejected |
| `Protocol/Rtms/RtmsJson.cs` | `JavaScriptSerializer`(D1)로 JSON 읽기(①②④ 응답 → 모델, 아무 JSON에서 `respCode` 찾기), 요청 JSON 쓰기(③④ — 필드 이름은 스네이크, `pos_uniqure_no` 철자 그대로). 숫자 4자리가 아닌 버전 코드가 하나라도 있으면 그 응답 전체를 Malformed(PRD §2) |

**규칙**
- 이 폴더는 `System.Windows`·`System.Net.Http`·`Microsoft.Win32`·`Services.*`를 참조하지 않는다(순수 변환·파싱).
- 응답 모델은 서버 철자를 그대로 따른다: `progDetail`(오타 `progDeatil`은 읽지 않음), `latestProgVerCode`, `updateList`.
- `updateList` 정렬은 서버를 믿지 않는다 — 모델에 "버전 내림차순으로 정렬한 목록"을 주는 메서드를 둔다(화면은 Phase 48).

**완료 조건**
- [x] `dotnet build` 경고 증가 0
- [x] 오프라인 자체 검사 `--rtms-test self`(P46-4에서 하네스로 묶기 전까지는 에이전트가 리플렉션·임시 진입점으로 실행해 보고) 통과 —
      검사 목록:
  - 버전: `1.0.1↔0101`, `1.2.3↔0123`, `12.0.3↔1203`, `0.0.0↔0000`, 거부 `1.10.0`·`1.0`·`a.b.c`·`100.0.0`·`012`·`01234`·`01a4`
  - multipart: 샘플 (1) 구조를 그대로 재현한 본문(경계 32자, 파트 6개, 텍스트 파트 Content-Length = UTF-8 바이트 수, 파일 파트는
    **`\r\n--`·`--{boundary}` 일부·`\r\n\r\n`을 안에 일부러 넣은 임의 바이트**)에서 파일 파트 길이·바이트가 원본과 같고 SHA-256이 같다
  - multipart: 오류 응답(경계 33자, `320` + `프로그램 버전 정보 없음` = 33바이트), boundary 따옴표 표기, `\n` 줄바꿈 본문, 파트 순서 뒤섞음,
    끝 경계 없음(잘린 응답 → Malformed)
  - 판별: 샘플 ② JSON → Success + 목록 3개, 토큰 오류 JSON(가상 코드) → Rejected, `text/plain` "요청하신 작업을…" → Malformed(메시지에 원문 앞부분),
    HTML 500 → Malformed, 빈 본문 404 → Malformed, JSON인데 `respCode` 없음 → Malformed, `latestProgVerCode="1.04"` → Malformed
- [x] `grep -rE "System\.Windows|System\.Net\.Http|Microsoft\.Win32|KFTCTaxCAP\.Services" src/KFTCTaxCAP/Protocol/Rtms` 0건

**검증 기록(2026-11-02, V1)** — 에이전트 A(Opus) 구현: `Protocol/Rtms/` 6개 파일, `RtmsProtocolSelfTest`(103건), `--rtms-test self` 분기,
csproj 참조 `System.Web.Extensions` + `System.Web`(WPF 마크업 컴파일러 MC1000 회피 — 둘 다 프레임워크 기본 포함). 에이전트는 파트 길이를
일부러 +2 틀려 검사가 실패(12건)하는 것까지 확인. 메인이 diff 전체를 직접 읽음(경계 검색 = `\r\n--{boundary}` 전체 비교 + 뒤 글자 확인,
본문 끝 = 구분자 시작 위치, 파일 파트 `ArraySegment` 원본 참조, 판별 순서 §3.1.1, HTTP 상태 미사용) + 스크래치 출력 빌드(오류 0) + 32비트
리플렉션으로 `RunAll` 직접 재실행 14:55:50 **103건 통과** + 금지 참조 grep 0건. 결함 없음.
- 에이전트 판단 사항 확인: `ServerAnswered`에서 Malformed 제외 = PRD §4.2("`respCode`가 없는 응답"은 재전송 대상)와 일치 — 유지.
  `updateList` 없음 → 빈 목록, `expireDatetime` 선택, 숫자 `respCode` → 문자열, `Content-Type` 없음 → Malformed(§3.1.1-3), preamble·가짜
  경계 처리(RFC 2046) — 모두 PRD와 충돌 없음, 유지.
- 남은 것: exe 인자 실행 경로(`--rtms-test self`)는 실행 중인 다른 `KFTCTaxCAP.exe`가 `bin\Debug`를 잡고 있어 컴파일만 확인 → P46-4에서 확인.

### Opus 확인 포인트 (P46-1, V1)
- 파일 파트 길이가 정확한지 — 끝 `\r\n`을 빼는 위치를 코드에서 직접 따라가 본다(±2 오류).
- 경계 검색이 바이트열 전체 비교인지(첫 바이트만 맞춰 보는 단축 없음), 본문 안 가짜 경계 조각에 속지 않는지.
- 파일 파트를 복사하지 않고 오프셋으로 넘기는지(x86 메모리).
- 판별 순서가 PRD §3.1.1 1→2→3→4와 같은지, HTTP 상태를 판정에 쓰지 않는지.

## P46-2. `Services/Update/` — RTMS 클라이언트 · 서버 주소 · 식별값 · 검증 · 로그 (에이전트 A, 이어서)

| 파일(제안) | 내용 |
|---|---|
| `Services/Update/RtmsEndpoint.cs` | 서버 주소 선택: VanMode `R` → `https://biz.kftcvan.or.kr`, `OT`/`IT` → `https://tbiz.kftcvan.or.kr`(PRD §3.1). **개발용 덮어쓰기**: `HKCU\Software\KFTC_VAN\KFTCTaxCAP\UPDATE\RTMS_BASE_URL`에 값이 있으면 그 주소(끝 `/` 정리). `#if KFTC_DISTRIBUTION`이면 레지스트리를 **아예 읽지 않는다**. 덮어쓰기를 쓸 때 기동당 한 번 WARN("개발용 서버 주소 사용 중: …") |
| `Services/Update/UpdateIdentity.cs` | 고정·파생 값: 단말기 제품번호·터미널ID·`term_no` = `010000160000GIRO`, `reg_no` = `1234567890`, `pos_uniqure_no` = `KioskId` 앞뒤 공백 제거 후 앞 11자리(11자 미만은 그대로, 비었으면 `null` → 호출자가 중단). 값의 출처를 주석에 PRD 절로 남긴다 |
| `Services/Update/RtmsClient.cs` | `HttpClient` **정적 1개 재사용**(`Timeout = Infinite`, 시간 제한은 호출마다 `CancellationTokenSource`로 — D4). 생성 시 `ServicePointManager.SecurityProtocol |= Tls12`. 모든 요청에 `Accept: application/json`, `User-Agent: TMSTRANSFER`, ②③④는 `Authorization: Bearer {token}`(토큰은 인자로 받고 저장하지 않음). 메서드: `IssueTokenAsync()`(① GET 쿼리 스네이크), `GetVersionAsync(token, currentCode)`(② GET 쿼리), `DownloadAsync(token, targetCode, IProgress<(long received, long? total)>?)`(③ POST JSON, `ResponseHeadersRead`로 받아 진행률 보고, 무진행 30초 중단, 상한 100MB), `ConfirmAsync(token, ConfirmRequest)`(④ POST JSON). 각 메서드는 예외를 던지지 않고 `RtmsOutcome` + 모델을 돌려준다(네트워크 오류 → NetworkError, 시간 초과 → Timeout). 취소 토큰(외부)도 받는다 |
| `Services/Update/DownloadVerifier.cs` | PRD §3.4 검증: 파일 파트 바이트 수 = `fileLength`(숫자가 아니면 실패), SHA-256(소문자 hex) = `fileProgHash`(대소문자 무시). 실패 시 기대값·실제값을 담은 결과 |
| `Services/Diagnostics/LogCategory.cs` | `Update` 추가, `ToText` → `UPDATE` |

**로그 규칙(PRD §3.1.1·§7)**
- 요청마다 INFO 한 줄: API 번호·메서드·경로(쿼리 포함, 토큰 제외). 응답마다 한 줄: HTTP 상태·Content-Type·결과 종류·`respCode`·`respMessage`.
- Malformed는 ERROR + 본문 앞 200자. multipart는 파트 이름·길이만(바이너리 금지).
- 토큰은 **앞 10자 + `…`** 만. `Authorization` 헤더 원문을 남기지 않는다.
- 이 Phase는 `code` 슬롯을 비운다(장애 알림 연결은 PRD §9 #7 — Phase 28과 함께).

**규칙**
- `Services/Update/`는 `System.Windows`를 참조하지 않는다. `Protocol/Rtms/`만 쓰고, 파싱 로직을 여기 다시 만들지 않는다.
- **재시도 없음**: `respCode` ≠ `000`이면 그 결과를 그대로 돌려준다. 클라이언트 안에서 다시 보내지 않는다(PRD §3.1.1).
- 테스트에서 주소를 바꿀 수 있게 `RtmsClient`는 기준 주소를 생성자로 받는다(운영 코드는 `RtmsEndpoint`가 정한 값을 넘김).

**완료 조건**
- [x] `dotnet build` 경고 증가 0
- [x] `RtmsEndpoint`: `R`/`OT`/`IT`/이상값, 레지스트리 덮어쓰기 있음·없음, 배포 상수에서 레지스트리를 안 읽는 것을 코드로 확인(배포 빌드 한 번 `-p:KftcDistribution=true`로 컴파일 성공)
- [x] `UpdateIdentity`: `"  1234567890ABCDEF  "` → `1234567890A`, `"12345"` → `12345`, `""`/공백/`null` → `null`
- [x] 클라이언트는 P46-4 하네스로 검증 — 이 Task에서는 가짜 서버 없이 **연결 거부 주소**(쓰지 않는 포트)로 NetworkError, 예외 없음을 확인
- [x] `grep -rE "System\.Windows" src/KFTCTaxCAP/Services/Update` 0건

**검증 기록(2026-11-02, V1)** — 에이전트 A(Opus) 이어서 구현: `Services/Update/` 4개 파일(`RtmsEndpoint`·`UpdateIdentity`·`RtmsClient`·
`DownloadVerifier`), `RtmsServiceSelfTest`(52건 — 루프백 원시 TCP 응답기로 연결 거부·HTTP 500 JSON·text·무응답·느린 본문·헤더 후 멈춤·
조금씩 계속 오는 다운로드·중간 끊김·크기 상한·외부 취소), `LogCategory.Update`, csproj `System.Net.Http` 참조(암시적 참조에 없음, CS1069).
메인이 diff 전체를 직접 읽음(`|= Tls12`, 정적 `HttpClient`, `EnsureSuccessStatusCode` 없음, 무진행 타이머를 바이트마다 `CancelAfter`로
다시 걸기, 취소 시 응답 닫기 등록, 외부 취소/시간 초과 구분을 토큰 상태로 판정, `KFTC_DISTRIBUTION`에서 레지스트리 코드 `#if` 제외) +
32비트 리플렉션으로 두 `RunAll` 직접 재실행 15:09 **103 + 52건 통과**(17초) + 오늘 로그에 `Bearer` 0건·토큰 원문(`eyJ…` 12자 이상) 0건.
결함 없음.
- 에이전트 판단 → 메인 확인(유지): 외부 취소 = `OperationCanceledException`(PRD §7에 "스스로 그만둠"은 오류가 아님), 100MB 초과 = Malformed
  (다시 받아도 같으므로 "다시 시도" 대상 아님), Content-Length보다 적게 받고 끊김 = NetworkError(④ 재전송 대상), ①②④ 방어 상한 4MB,
  `Expect: 100-continue` 끔, 요청 로그에 JSON 본문(④ `pos_uniqure_no` 포함 — 카드·비밀 정보 아님, 서버팀 대조용으로 유지).
- 참고: `ShopSettings.IsValidKioskId`는 숫자 12자리 검증(계획서 전제의 AN20은 레지스트리 길이) — "앞 11자리" 규칙 결과는 같다.

### Opus 확인 포인트 (P46-2, V1)
- `SecurityProtocol`을 `|=`로 바꾸는지, `HttpClient`를 요청마다 만들지 않는지.
- HTTP 4xx/5xx에서 `EnsureSuccessStatusCode` 같은 예외로 본문을 버리지 않는지.
- 시간 초과와 외부 취소를 구분하는지(둘 다 `TaskCanceledException`), 무진행 30초가 전체 시간 제한으로 잘못 구현되지 않았는지.
- 로그에 토큰·`Authorization` 원문이 없는지(`grep -n "Bearer"`로 로그 호출 확인).
- `KFTC_DISTRIBUTION`에서 레지스트리 읽기 코드가 컴파일 단계에서 빠지는지.

---

## CP1 확인 항목 (`checkpoint-reviewer`에 그대로 전달)

1. `dotnet build` 성공(일반 + `-p:KftcDistribution=true`), 오프라인 자체 검사 직접 재실행.
2. 계층: `Protocol/Rtms/`가 WPF·HTTP·레지스트리·Services를 참조하지 않음, `Services/Update/`가 WPF를 참조하지 않음.
3. multipart 파서: 바이너리 보존(문자열 변환 없음), 파트 길이 정확, 경계 검색 방식, boundary 표기 변형, 잘린 응답 처리.
4. 응답 판별이 PRD §3.1.1 순서·규칙과 같은지, HTTP 상태를 판정에 쓰지 않는지, 재시도가 없는지.
5. 요청 형식이 PRD §3.2~3.5와 같은지(메서드, 경로, 쿼리 이름 스네이크, JSON 필드 이름·철자, 헤더 3종).
6. ④ `pos_uniqure_no` 11자리 규칙, 고정값 출처.
7. TLS 설정 방식, `HttpClient` 수명, 시간 제한·취소 구분.
8. 로그: 토큰 원문 없음, 형식 오류 본문 200자 제한, 바이너리 미기록.
9. 배포본에서 개발용 주소 덮어쓰기가 빠지는지.

---

## CP1 결과 (2026-11-02, `checkpoint-reviewer` 독립 검증 → 에이전트 A 수정 → 메인 재확인)

판정: **조건부 → 수정 후 통과**. 리뷰어가 일반·배포 빌드, 두 SelfTest(103 + 52), 루프백 탐침(실제 전송 바이트, chunked, 경계값)을 직접 실행했다.
9개 항목 중 8번(토큰 원문 로그 금지)이 실측으로 깨졌다 — 메인 V1은 정상 경로 로그만 봐서 놓쳤다(맥락 분리 검증이 잡은 사례).

| # | 지적 | 조치 |
|---|---|---|
| **M-1** | ① 응답이 형식 오류면 본문 미리보기·JSON 해석 오류 메시지에 토큰 원문이 남음(실측 재현) | `Protocol/Rtms/RtmsLogText`(가리기·정리) 신설, `RtmsOutcome`을 **만드는 시점**에 `RespCode`·`RespMessage`·`Detail`·`BodyPreview`·`ContentType` 정리. JWT 모양(`eyJ…`)과 `…token` 키 값(따옴표·공백·깨진 JSON 변형)을 앞 10자 + `…`. JSON 해석 실패는 직렬화기 메시지를 싣지 않고 예외 형식명만(따옴표 없는 일반 토큰은 키 문맥이 없어 가릴 수 없으므로). `MaskToken`은 `RtmsLogText` 한 곳 |
| L-1 | `|= Tls12` 결과가 "TLS 1.2만"인데 주석은 "다른 프로토콜을 끄지 않는다" | 동작 유지(PRD §3.1), 주석 정정, PRD §8에 "프로세스 전역 · 결과 TLS 1.2만" 기록 |
| L-2 | 서버 문자열이 길이 제한 없이 로그에 들어감 | 서버 유래 문자열 전부 `Sanitize`(제어 문자 → 공백, 200자/상세 400자, `…`) |
| L-3 | 파트 누락 로그에 "(텍스트 아님)"이 찍힘 | `BodyPreviewNote` — "(파트 요약으로 대체 …)" 등 이유 구분 |
| L-4 | "예외는 OperationCanceledException 하나뿐" 주석 | `ArgumentException`(인자 검증) 포함으로 정정 |
| L-5 | 메모리 부족이 Malformed로 가는데 문구가 불분명 | 동작 유지, 상세에 "메모리 부족(OutOfMemoryException)" 명시 |

**메인 재확인(15:26)**: `RtmsLogText`·`RtmsOutcome` diff 읽음, 리뷰어 탐침(`probe.ps1`·`edge.ps1`) 재실행 → 새 로그 줄에 탐침 서명·페이로드 0건, 해당 줄이
`본문앞부분="{"token":"eyJhbGciOi…",…}"`로 가려짐. 두 SelfTest **117 + 53건 통과**, 일반 빌드 경고 0.

**PRD 정리(리뷰어 확인 요청 사항)**: §4.2 재전송 조건을 "`respCode` 없는 응답(본문 없는 5xx 포함)"으로 정리 — HTTP 5xx라도 `respCode`가 있으면
멈춤(§3.1 "`respCode`로만"). §10 S11(③에도 `Accept: application/json` → 406 가능성, 실서버 확인) 추가.

**Phase 47·48 인계(리뷰어·에이전트 지적)**: ① `RtmsClient`는 빈 토큰·형식 오류 버전 코드에 `ArgumentException`을 던진다 — ④ 백그라운드
재전송은 레지스트리에서 읽은 목표 버전을 호출 전에 검증할 것. ② `DownloadParts.FileName`은 서버 값(`fileDisposition` 또는 파트 `filename`) —
저장 시 경로 문자를 거를 것(Zip Slip과 같은 맥락). ③ `RtmsOutcome.RespMessage`는 한 줄·200자로 정리된 값 — 화면에서 서버 메시지를 여러 줄로
보여야 하면 Phase 48에서 규칙을 다시 정할 것.

## P46-3. `src/KFTCTaxCAP.RtmsMock/` — 가짜 서버 (에이전트 B, **앱 통신 코드 열람 금지**)

**만드는 것**: `localhost`에서 RTMS ①~④처럼 응답하는 테스트 도구. 앱과 독립적으로 PRD §3과 서버 샘플만 보고 만든다.

| 항목 | 내용 |
|---|---|
| 프로젝트 | `src/KFTCTaxCAP.RtmsMock/KFTCTaxCAP.RtmsMock.csproj` — net48, WinForms(D2), 솔루션에 등록. 본 앱을 참조하지 않고, 본 앱도 이 프로젝트를 참조하지 않는다 |
| HTTP 서버 | **`TcpListener`(127.0.0.1) 위에 최소 HTTP/1.1 직접 구현** — `HttpListener`는 URL 예약(관리자 권한)이 필요하고, 끊김·지연·잘린 응답 같은 비정상 응답을 바이트 단위로 만들 수 없다. 요청 줄·헤더·`Content-Length` 본문을 끝까지 읽은 뒤 응답한다(읽지 않고 닫으면 클라이언트 쪽 RST — 스크립트 테스트 때 겪음). 응답마다 `Connection: close` |
| 엔드포인트 | `GET /token/tmstransfer`, `GET /tmstransfer/program/version`, `POST /tmstransfer/program/download`, `POST /tmstransfer/program/download/confirm` — 경로·메서드는 `RtmsConstants`가 아니라 **PRD §3에서 직접** 옮긴다 |
| 정상 응답 | ① `{"respCode":"000","respMessage":"정상 완료","token":"<가짜 JWT 모양>","expireDatetime":"<지금+10분 yyyyMMddHHmmss>"}` ② 샘플 (1)과 같은 필드·값(`latestProgVerCode`, `progTypeName`, `updateList` 오름차순, `progDetail` `\r\n` 여러 줄), 단 **요청 `prog_ver_code`보다 높은 버전만** 목록에 ③ 샘플 (1) 구조의 multipart(경계 32자 무작위 영숫자, 파트 6개 순서·헤더 3줄·`Content-Length` 바이트 수, 끝 경계) — 파일은 창에서 고른 zip, `fileLength`·`fileProgHash`는 실제 값으로 계산, `fileDisposition` = `KFTCTaxCAP_Update_<4자리>.zip` ④ `{"respCode":"000","respMessage":"정상 완료"}`. 응답 `Content-Type`: JSON `application/json;charset=UTF-8`, ③ `multipart/form-data; boundary=…` |
| 버전 표 | 창에서 편집: 기본값 0102·0103·0104(샘플 문구). ③은 표에 있는 버전만 파일을 주고, 없으면 오류 multipart `320` `프로그램 버전 정보 없음`(샘플 (1) 오류 구조 그대로, 경계 33자) |
| 토큰 검사 | ②③④는 `Authorization: Bearer <①이 준 토큰>`이어야 정상. 아니면 **토큰 오류 JSON**(`respCode`는 가상값 `"401"` — 실서버 값은 미확인, 코드에 "가상값" 주석). ③도 JSON(PRD §3.1.1) |
| 시나리오 | `normal`, `token-900`(① JSON `900` 우리 원 단말기 아님), `token-text-error`(① HTTP 200 `text/plain;charset=UTF-8` "요청하신 작업을 진행하는 중 내부 오류가 발생했습니다."), `token-invalid`(②③④ 토큰 오류 JSON — 토큰 검사와 같은 응답을 강제), `version-malformed`(② `latestProgVerCode`="1.04"), `download-320`, `size-mismatch`(`fileLength` +1), `hash-mismatch`(해시 한 글자 변경), `html-500`(HTTP 500 `text/html`), `empty-502`(본문 없음), `delay`(응답 전 N초 대기, 기본 20초 — ①②④ 시간 초과용), `stall-download`(③ 본문 절반 보낸 뒤 40초 멈춤 — 무진행 중단용), `reset`(요청을 읽고 응답 없이 연결 끊기), `confirm-fail-then-ok`(④를 처음 N번 `reset`, 그다음 정상 — Phase 47용). 시나리오는 **API별로 적용**(예: `token-900`은 ①에만) |
| 제어 주소 | `GET /__mock/ping` → `ok`, `POST /__mock/scenario?name=…[&n=…&delay=…]` → 현재 시나리오 변경, `GET /__mock/requests` → 받은 요청 목록 JSON(메서드, 경로·쿼리, 헤더, 본문 원문 UTF-8 — 하네스가 요청 형식을 대조), `POST /__mock/reset` → 요청 기록 지우기·시나리오 `normal` |
| 창 | 포트(기본 18080), 시작/정지, 시나리오 선택, 업데이트 파일 선택(경로·크기·SHA-256 표시), 버전 표, 요청 로그(시각·API·결과). 실행 인자 `--port N --file 경로 --start`로 창을 띄우며 바로 시작(하네스·에이전트 자동 실행용) |
| 표시 | 창 제목·로그에 "가짜 서버(테스트 도구)"를 분명히 표시 |

**규칙**
- **`src/KFTCTaxCAP/Protocol/Rtms/`, `src/KFTCTaxCAP/Services/Update/`를 열지 않는다**(S2). 필드 이름·경로·형식은 PRD §3과 샘플에서만 가져온다.
  PRD와 샘플이 다르면 샘플을 따르고 보고에 적는다.
- multipart 텍스트 파트 `Content-Length`는 UTF-8 **바이트 수**(`정상 완료` = 13, `프로그램 버전 정보 없음` = 33).
- 설치 파일·배포물에 넣지 않는다.

**완료 조건**
- [x] `dotnet build`(솔루션 전체) 성공
- [x] `scripts/rtms_api_test.ps1`의 `HOST`를 `http://127.0.0.1:18080`으로 바꿔 실행(사본으로, 원본 스크립트는 고치지 않음) → ①~④ 응답 원문이
      PRD §3·샘플 (1) 구조와 같다. `3_download_body.bin`을 열어 파트 구성·`Content-Length`를 사람이 확인할 수 있게 보고
- [x] 시나리오 전부를 제어 주소로 바꿔 가며 응답을 받아 본 결과 표(시나리오 → HTTP 상태·Content-Type·본문 앞부분)
- [x] ③ 정상 응답에서 파일 파트를 잘라 낸 바이트의 SHA-256 = 선택 파일 SHA-256 = `fileProgHash`(도구 밖 `Get-FileHash`로 대조)

**검증 기록(2026-11-02, V1)** — 에이전트 B(Opus, S2 — 앱 통신 코드 열람 금지) 구현: `src/KFTCTaxCAP.RtmsMock/` 11개 파일(net48 WinForms AnyCPU,
`TcpListener` 원시 HTTP, 연결마다 전용 스레드), 솔루션 등록. 시나리오 14종, 제어 주소 `ping`·`scenario`(`name`·`n`·`delay`·`api`)·`requests`·`reset`·
`info`·`file`·`expire-tokens`. normal에서도 토큰 검사(아니면 HTTP 401 + JSON `respCode` "401" — 가상값)와 필수값 누락 시 text 오류. 기본 zip은 메모리
생성 40,523B, SHA-256 `c3b72ecf…8a91`(고정, 안에 `
--`·샘플 경계 조각을 일부러 넣음).
메인 확인: 프로젝트 참조·앱 네임스페이스·앱 상수 이름 grep 0건(독립성) + 가짜 서버를 직접 띄워 스크립트 사본으로 ①~④ 모두 `000` + ③ 본문을 **메인이 따로
작성한 파이썬으로** 잘라 6파트 선언 길이 = 실제 길이, 파일 SHA-256 = `fileProgHash` = `/__mock/info` 값 + `download-320`(경계 33자, 377B, 샘플 구조)·
잘못된 토큰(401 JSON) 직접 호출 확인. 결함 없음.
- 에이전트가 정한 것(유지): 샘플대로 `filename` = `fileDisposition`, 끝 경계 뒤 `
`, 응답 `Content-Type`의 `; boundary=` 공백, 범위 밖 확장(필수값
  누락 text 오류, ① 단말값 다르면 `900`, 404/405 Spring 모양 JSON, `api=`) — 모두 실서버 실측 전 가정이며 Phase 50에서 대조.

### Opus 확인 포인트 (P46-3, V1)
- 앱 통신 코드를 참조한 흔적이 없는지(프로젝트 참조·링크 컴파일·같은 상수 이름 복사).
- 요청 본문을 끝까지 읽고 응답하는지, `Connection: close`.
- multipart 바이트 구성(파트 사이 `\r\n`, 끝 경계 뒤 처리)을 `3_download_body.bin` 헥스로 직접 확인.
- 시나리오가 API별로 적용되는지(예: `token-900`이 ②에 영향 없음).

## P46-4. 진단 하네스 `--rtms-test` (에이전트 C)

`App.xaml.cs` 진단 인자 체인에 추가(배포본에서는 기존 규칙대로 무시됨):

| 인자 | 동작 |
|---|---|
| `--rtms-test self` | P46-1·P46-2의 오프라인 검사 전부(네트워크 없음). `Check(...)` 방식, FileLogger 통과/실패 + 종합 한 줄 |
| `--rtms-test mock [포트]` | 가짜 서버(기본 `http://127.0.0.1:18080`)를 상대로 아래 시나리오 표를 순서대로 실행. 시작 전 `/__mock/ping`이 안 되면 "가짜 서버를 먼저 실행하세요(실행 방법)" 로그 후 종료. 시나리오마다 `/__mock/scenario`로 바꾸고 `/__mock/reset`으로 요청 기록을 지운 뒤 실행 |

**`mock` 시나리오와 기대 결과**(기대값은 **PRD에서** 가져온다 — 클라이언트 구현을 보고 맞추지 않는다)

| # | 시나리오 | 실행 | 기대 |
|---|---|---|---|
| 1 | normal | ① → ② → ③ → 검증 → ④ | 전부 Success. ② 목록 3개, 내림차순 정렬 결과 0104·0103·0102. ③ 검증 통과, SHA-256 = 가짜 서버 파일 해시. 요청 기록 대조: 헤더 3종, ① 쿼리 이름 스네이크, ③④ JSON 필드 이름·철자(`pos_uniqure_no`, 11자리), ②③④의 Bearer = ① 토큰 |
| 2 | token-900 | ① | Rejected `900`, ② 이후 호출 없음(요청 기록 1건) |
| 3 | token-text-error | ① | Malformed, 메시지에 "요청하신 작업을" 포함 |
| 4 | token-invalid | ① → ② / ① → ③ / ① → ④ | 각각 Rejected(가상 코드), ③도 JSON으로 판정. 재시도 없음(요청 기록 각 2건) |
| 5 | version-malformed | ① → ② | Malformed |
| 6 | download-320 | ① → ③ | Rejected `320`, 메시지 `프로그램 버전 정보 없음` |
| 7 | size-mismatch / hash-mismatch | ① → ③ → 검증 | ③은 Success, 검증 실패(기대값·실제값 기록) |
| 8 | html-500 / empty-502 | ① | Malformed |
| 9 | delay(20초) | ① | Timeout, 15초 근처에서 끝남(경과 시간 기록) |
| 10 | stall-download | ① → ③ | Timeout(무진행 30초), 진행률 보고가 중간까지 있었음 |
| 11 | reset | ① | NetworkError, 예외 전파 없음 |
| 12 | 연결 거부 | 쓰지 않는 포트로 ① | NetworkError |
| 13 | 토큰 원문 로그 | 1~12 실행 뒤 오늘 로그 파일 검색 | 가짜 서버 토큰 원문이 로그에 없음 |

**규칙**
- 하네스는 운영 코드 경로(`RtmsClient` 등)를 그대로 쓴다. 하네스용 가짜 클래스로 바꿔 끼우지 않는다(PRD §8).
- 각 시나리오 결과에 "기대 / 실제 / 근거 PRD 절"을 한 줄씩 남긴다.

**완료 조건**
- [x] `--rtms-test self` 전부 통과
- [x] 가짜 서버 실행(`--port 18080 --file <테스트 zip> --start`) 후 `--rtms-test mock` 13개 전부 통과
- [ ] 인자 오류 → 사용법 로그 후 정상 종료 — 컴파일만 확인(exe 인자 경로는 관리자 권한으로 미실행)

**검증 기록(2026-11-02, V1)** — 에이전트 C(Opus, S1) 구현: `Services/Diagnostics/RtmsMockTestScenarios.cs`(검사 101건), `--rtms-test mock [포트]`.
첫 실행에서 #11 reset이 실패 — 앱은 한 번 보냈는데(앱 로그 요청 1줄) 서버에 GET 2건 도착. 메인이 직접 재현하고 `HttpClient` 기본·`ConnectionClose`·
`HttpWebRequest` `KeepAlive=false`·기본 4가지 모두 2건임을 실험 → .NET Framework의 GET 자동 재전송(응답 없이 끊긴 경우). **사용자 결정: 허용, PRD §3.1.1
예외로 기록**. #11을 ①~④ API별로 확장(GET 1~2건 허용 + 앱 요청 로그 1줄, POST 정확히 1건). 메인이 가짜 서버를 띄워 `mock` 전체 직접 재실행 15:57
**13개 시나리오·101건 통과**(#9 Timeout 15.0초, #10 무진행 Timeout 30.5초).
- Phase 48 인계: 형식 오류(Malformed) 결과에도 `RespCode`가 `000`으로 담길 수 있다(000인데 필드 누락) — 성공 판정은 반드시 `Kind`/`IsSuccess`로.

### Opus 확인 포인트 (P46-4, V1)
- 기대값이 PRD 문구와 맞는지(구현을 보고 "지금 나오는 값"을 기대값으로 적지 않았는지).
- 요청 기록 대조(#1)가 실제로 필드 이름·철자·길이를 비교하는지.
- 하네스를 직접 다시 실행해 로그의 종합 줄과 #13 결과를 본다.

---

## CP2 확인 항목 (`checkpoint-reviewer`에 그대로 전달)

1. 솔루션 빌드 성공. 가짜 서버를 직접 띄우고 `--rtms-test self`·`--rtms-test mock`을 직접 재실행해 전부 통과.
2. 가짜 서버가 앱 통신 코드와 독립인지(참조·링크·복사 없음).
3. 가짜 서버 응답이 PRD §3과 서버 샘플 (1) 구조(경계, 파트 헤더, `Content-Length` 바이트 수, 오류 multipart)와 같은지.
4. 하네스 기대값이 PRD에서 왔는지, 시나리오가 ROADMAP Phase 46 완료 기준 목록을 모두 덮는지.
5. 의존 방향 `Views → ViewModels → Services → Protocol` 위반 없음(이 Phase 추가분).
6. 가짜 서버·하네스가 배포물에 들어가지 않는지(설치 스크립트 `BinDir`, 배포 빌드에서 진단 인자 무시).
7. CP1 지적 사항이 고쳐진 상태로 남아 있는지.

---

## CP2 결과 (2026-11-02, `checkpoint-reviewer` 독립 검증)

판정: **통과**(H·M 0건). 리뷰어가 솔루션·배포 빌드, 가짜 서버 직접 기동 + 세 하네스(117·53·101) 재실행, 가짜 서버 응답을 파이썬으로 따로 바이트 분석,
형식이 틀린 ① 응답 7종 주입으로 CP1 M-1 재검증을 했다. 경미 7건과 조치:

| # | 지적 | 조치 |
|---|---|---|
| L-1 | `KFTCTaxCAP.sln` `NestedProjects`에 RtmsMock 줄 중복 | 메인이 한 줄 삭제 |
| L-2 | `Bearer <JWT 아닌 토큰>`은 가려지지 않음(실측) | 에이전트 A — `RtmsLogText`에 `Bearer` 패턴(JWT → `…token` → `Bearer` 순, 두 번 적용해도 같음) |
| L-3 | Content-Type "원문" 주석 — 실제는 .NET 정규화 값 | 에이전트 A — 주석 정정(net48은 원 문자열을 돌려주는 공개 API 없음, 판정 영향 없음) |
| L-4 | PRD "모든 경우 본문 앞부분" ↔ 구현은 Malformed만 | **사용자 결정: 거절 응답도 남긴다** — 에이전트 A, `Rejected`에도 가린 미리보기(JSON) / 파트 요약 표기(multipart). 성공 JSON(① 토큰 포함)은 남기지 않음 |
| L-5 | 하네스 #2 "② 이후 호출 없음"은 항상 성립 | 에이전트 C — "클라이언트 재시도 없음(서버 요청 1건)"으로 정정, 흐름 수준 검증은 Phase 47·48로 |
| L-6 | 가짜 서버 창 요청 목록이 리셋 후 `Seq` 재사용으로 덮어써짐 | 에이전트 B — 요청 객체 참조로 찾기 |
| L-7 | 정지 직후 시작 시 이전 accept 루프가 잡히지 않은 예외로 종료 가능 | 에이전트 B — 루프가 자기 리스너만 확인 + 예외 처리(정지·시작 약 40회 반복 확인) |

## P46-5. 마무리 (메인 직접, V3)

1. 완료 기준 직접 실행: 일반·배포 빌드, `--rtms-test self`, 가짜 서버 + `--rtms-test mock`, 의존 방향 grep.
2. 문서: PRD §8(JSON 처리 방식 D1, 가짜 서버 형태·평문 D2·D3, 시간 제한 D4 확정 반영), 운영 PRD §1.3-b 카테고리 표에 `UPDATE` 추가,
   ROADMAP Phase 46 체크·상태 ✅, 이 문서 검증 기록, CLAUDE.md 7차 단락(필요 시).
3. "다음 Phase 인계" 절 작성: Phase 47이 쓸 공개 API(`RtmsClient`, `DownloadParts`, `DownloadVerifier`, `RtmsOutcome.ServerAnswered`,
   `UpdateIdentity`, 가짜 서버 `confirm-fail-then-ok`), 남은 미확정, 알려진 한계(TLS 미확인 등).
4. 사용자에게 결과 보고 → 확인 후 커밋 → **S4: 세션 초기화 권고**.

**실행 결과(2026-11-02, V3 — 메인 직접)**
- 배포 빌드(`-p:KftcDistribution=true`, 스크래치 출력) 경고 0·오류 0, exe에 `RTMS_BASE_URL`(UTF-16) 0건 / 일반 빌드(솔루션, `--no-incremental`) 경고 0·오류 0, exe에 2건.
- 의존 방향 grep: `Protocol/Rtms` → WPF·HTTP·레지스트리·Services·ViewModels 0건, `Services/Update` → WPF·ViewModels·Views 0건, 앱 코드의 `RtmsMock` 언급은 주석뿐.
- 32비트 리플렉션 + 가짜 서버(`--port 18080 --start`): `RtmsProtocolSelfTest` **122건**, `RtmsServiceSelfTest` **53건**, `RtmsMockTestScenarios` **13개 시나리오·101건** 전부 통과(16:13~16:14).
- 문서: PRD §3.1.1(프레임워크 GET 재전송 예외), §4.2(재전송 조건 문구), §8(시간 제한·JSON·로그 가리기·가짜 서버 확정), §10 S11 / 운영 PRD §1.3-b `UPDATE` / ROADMAP Phase 46 ✅.
- 미확인: exe 인자 경로(`KFTCTaxCAP.exe --rtms-test self|mock`)와 인자 오류 사용법 로그 — 관리자 권한 매니페스트라 실행하지 않음(리플렉션으로 같은 `RunAll` 실행). TLS·Win7·실서버 응답 모양은 Phase 50.

## Phase 46 → 47 인계

**Phase 47이 쓸 공개 API** (`internal`, 네임스페이스 `KFTCTaxCAP.Services.Update` / `KFTCTaxCAP.Protocol.Rtms`)
- `RtmsEndpoint.Resolve(vanMode)` → 기준 주소(개발 빌드는 `HKCU\Software\KFTC_VAN\KFTCTaxCAP\UPDATE\RTMS_BASE_URL` 덮어쓰기, 배포본은 무시).
- `new RtmsClient(baseUrl)` — `IssueTokenAsync`, `GetVersionAsync(token, currentCode)`, `DownloadAsync(token, targetCode, IProgress<(long, long?)>)`,
  `ConfirmAsync(token, ConfirmRequest)`. 네트워크·시간 초과는 결과로, 호출자 취소는 `OperationCanceledException`, 인자 오류는 `ArgumentException`.
- `RtmsOutcome.Kind`/`IsSuccess`/`ServerAnswered`(Success·Rejected — ④ 재전송은 `!ServerAnswered`일 때만, PRD §4.2), `RtmsResult<T>.Value`.
- `DownloadParts.File`(응답 버퍼 `ArraySegment`, 복사 없음) + `DownloadVerifier.Verify` → `DownloadVerification.IsValid`.
- `UpdateIdentity.CreateConfirmRequest(kioskId, installedCode)`(빈 키오스크 번호면 null), `RtmsVersion.TryFromAppVersion(AppVersionInfo.AppVersion)` → `.ToCode()`.
- 가짜 서버: `src\KFTCTaxCAP.RtmsMock\bin\Debug\net48\KFTCTaxCAP.RtmsMock.exe --port 18080 [--file 업데이트zip] --start`, 시나리오 `confirm-fail-then-ok`(④ 처음 n번 끊김 —
  Phase 46 자동 검사에서는 아직 안 씀), 제어 `/__mock/scenario|requests|reset|info|file|expire-tokens`.

**주의 (CP1·CP2·하네스에서 나온 것)**
1. 성공 판정은 반드시 `Kind`/`IsSuccess`로 — Malformed(000인데 필드 누락)에도 `RespCode`가 `000`으로 담길 수 있다.
2. ④ 백그라운드 재전송은 레지스트리에서 읽은 목표 버전을 호출 전에 검증한다(형식 오류면 `ArgumentException`).
3. `DownloadParts.FileName`은 서버 값 — 저장할 때 경로 문자를 거른다(Zip Slip과 같은 맥락, PRD §8).
4. `RtmsOutcome.RespMessage`는 한 줄·200자로 정리된 값 — 화면에서 여러 줄이 필요하면 Phase 48에서 다시 정한다.
5. "000이 아니면 다음 단계로 가지 않음"(흐름 수준)은 Phase 46에서 검증되지 않았다 — 흐름 코드가 생기는 Phase 47·48 하네스에서 검증한다.
6. 응답 없이 끊기면 .NET이 GET(①②)을 한 번 더 보낸다 — PRD §3.1.1 예외(사용자 확정). POST(③④)는 한 번.
7. 로그의 Content-Type은 .NET이 정규화한 값이다(서버 원문과 공백 차이).


---

# Phase 47 — 업데이트 적용 엔진

**이 Phase가 끝나면**: 화면 없이(개발용 인자·하네스·로그로) **설치된 개발용 이전 버전이 가짜 서버의 새 버전을 받아 스스로 설치하고,
다시 떠서 ④ 완료 보고까지 보내는 전체 흐름**이 동작한다. 업데이트 창(Phase 48)·자동 업데이트 기동 확인과 로딩창 디자인(Phase 49)은 아직 없다.

> **실수가 나기 쉬운 곳**: ① zip 안 경로가 `..\`·절대 경로로 대상 폴더를 벗어나는 것(Zip Slip — 정규화한 전체 경로가 대상 폴더 + `\`로
> 시작하는지로 검사), ② 앱이 로딩창 exe의 "준비됨"을 확인하기 전에 종료해 **아무것도 안 떠 있는 상태**가 되는 것, ③ 완료 보고 대기를
> 기록하기 전에 설치가 시작되는 순서 뒤바뀜(재기동한 새 앱이 ④를 보낼 근거가 없음) — 반대로 핸드오프 실패 때 대기를 지우지 않는 것,
> ④ 로딩창 exe가 `{app}` 폴더에서 바로 실행돼 설치 파일이 자기 exe를 교체하지 못하는 것(반드시 `%TEMP%` 사본으로 실행),
> ⑤ 재실행한 앱의 작업 폴더가 `{app}`이 아니어서 `KFTC_GIRO.dll`이 엉뚱한 곳에 `log\`를 만드는 것(설치 스크립트 주석 참고),
> ⑥ ④ 재전송을 `respCode` ≠ `000`일 때도 계속하는 것(`ServerAnswered`면 멈춤, PRD §4.2), ⑦ 재전송 타이머가 결제 경로·UI 스레드를 막는 것,
> ⑧ 설치 파일 종료 코드를 안 보고 "재실행됐으니 성공"으로 보는 것(판정은 새 앱의 **자기 버전 = 목표 버전**으로만, PRD §4.2 8단계).

## 착수 전 확정 사항 (2026-11-02 사용자 확정)

| # | 항목 | 확정 |
|---|---|---|
| D5 | 로딩창 exe를 띄우지 못할 때(PRD §9 #4) | **업데이트 취소** — 앱은 종료하지 않고 현재 버전 유지, 대기 삭제 + ERROR. 설치 파일 직접 실행 대체 경로 없음 |
| D6 | 설치 스크립트 `AppMutex`(PRD §4.4) | **넣지 않음** — 기존 `PrepareToInstall` `taskkill` 유지(수동 설치 동작 불변) |
| D7 | 로딩창 exe 로그 | **앱 로그 폴더 별도 파일** `C:\KFTC_PosAgent\KFTCTaxLog\updater_YYYYMMDD.log` + 새 앱이 설치 결과를 자기 로그 `UPDATE` 줄로 다시 남김. **2026-11-11 사용자 결정: 파일 이름 `KFTCUpdater{yyMMdd}.log`, 줄 형식은 앱 로그(`LogLineRenderer`)와 똑같이**(이전 이름도 90일 정리 대상) |
| D8 | 화면 없는 E2E 진입점 | **개발용 인자 `--update-apply latest|x.y.z [tray]`** — 정상 기동(단일 인스턴스 포함) 뒤 엔진 실행. 배포본은 무시 |

PRD 제안값을 그대로 쓰는 것(Phase 50·실기에서 바꿀 수 있음): 설치 대기 상한 **5분**(PRD §4.3), vc_redist 이미 설치돼 있으면 건너뛰기(§4.4),
로딩창 exe에는 취소 없음(§9 #6 — 앱 쪽 로딩창 취소 범위는 Phase 49에서 다시 본다).

## 착수 전 전제 (코드 실측, 2026-11-02)

- **앱 종료** — `App.OnExit`이 `PosServer.Stop()` → `PaymentQueue.Stop(5초)` → `ReaderConnections.CloseAll()` → Mutex 해제 순으로 정리한다.
  엔진은 새 종료 절차를 만들지 않고 `Application.Current.Shutdown()`(UI 스레드)으로 이 경로를 탄다.
- **단일 인스턴스** — `Global\KFTCTaxCAP_SingleInstance`(실패 시 `Local\…`) Mutex를 인자 없는 기동에서만 잡는다(`App.xaml.cs` `TryAcquireSingleInstance`).
  진단 인자는 가드를 건너뛰므로 `--update-apply`는 **가드를 직접 거쳐야** 한다(로딩창 exe가 새 앱의 Mutex로 "떴다"를 판단하기 때문).
- **기동 모드** — 정식 기동 인자는 `--tray` 하나(배포본에서도 받음). 그 밖은 진단 인자(배포본 무시).
- **설치 스크립트** — `installer/KFTCTaxCAP_Setup.iss`: `[Files]`가 `installer\build\*`(pdb 제외, 하위 폴더 없음)를 `ignoreversion`으로 복사,
  vc_redist를 매번 `/install /quiet /norestart`로 실행, `PrepareToInstall`에서 `taskkill /f /im KFTCTaxCAP.exe` + 1.5초, `[Run]` "설치 후 실행"은
  `skipifsilent`(무인 설치 땐 실행 안 함 — 재실행은 로딩창 exe가 맡음, PRD §4.2). `make_installer.ps1`은 `KFTCTaxCAP.csproj`만 Release·배포 플래그로
  `installer\build\`에 빌드하고, `-Version`은 csproj 값과 다르면 멈추는 확인용이다.
- **Phase 46 공개 API** — 이 문서 "Phase 46 → 47 인계" 절. `DownloadParts.File`은 응답 버퍼 `ArraySegment`(복사 없음).
- **레지스트리** — `HKCU\Software\KFTC_VAN\KFTCTaxCAP\UPDATE\`는 지금 `RTMS_BASE_URL`(개발용)만 읽는다. 앱·로딩창 exe·설치 파일이 모두 관리자 권한
  (같은 사용자 계정의 승격)이라 HKCU가 같다.
- **net48 zip** — `System.IO.Compression` + `System.IO.Compression.FileSystem` 프레임워크 참조(패키지 아님, 배포 dll 늘지 않음). `ZipArchiveEntry.FullName`은
  `/`·`\` 둘 다 올 수 있다.

## 이 Phase에서 정하는 계약 (구현 묶음끼리 공유 — 바꾸려면 이 표를 먼저 고친다)

**C1. 완료 보고 대기·설치 결과 — 레지스트리 `HKCU\Software\KFTC_VAN\KFTCTaxCAP\UPDATE\`** (모두 `REG_SZ`)

| 값 | 쓰는 쪽 | 내용 | 지우는 쪽 |
|---|---|---|---|
| `PENDING_VER` | 앱(엔진, 핸드오프 직전) | 목표 버전 4자리 | 새 앱(④ 종료 시 — 성공·거절·버전 불일치), 앱(핸드오프 실패·취소 시 — **기록 전 값으로 원복**, 없었으면 삭제. CP1 L-4 반영) |
| `PENDING_AT` | 앱(엔진) | 기록 시각 `yyyyMMddHHmmss` | `PENDING_VER`와 함께 |
| `INSTALL_RESULT` | 로딩창 exe(설치 끝난 뒤, 앱 재실행 **전**) | `<목표 4자리>|<종료 코드 또는 TIMEOUT 또는 START_FAILED>|<yyyyMMddHHmmss>|<설치 로그 전체 경로 — 정하지 못했으면 `-`>` (CP1 L-1). **정확히 4칸만 정상, 5칸 이상은 형식 오류**(사용자 확정 2026-11-03, CP2 L-1) | 새 앱(기동 때 로그로 옮긴 뒤) |

**C2. 로딩창 exe 실행 인자** (값에 공백이 있으면 큰따옴표)

```
KFTCTaxCAP.Updater.exe --setup "<설치 파일 전체 경로>" --app "<{app}\KFTCTaxCAP.exe 전체 경로>" --pid <앱 PID>
                       --mode normal|tray --target <4자리> --ready <이벤트 이름>
```

- 실행 위치: 앱이 `{app}\KFTCTaxCAP.Updater.exe`를 `%TEMP%\KFTCTaxCAP_update\<yyyyMMddHHmmss>\`(매번 새 폴더 — 이전 사본이 잠겨 있어도 충돌 없음)에 복사해 실행.
- 준비됨 신호: 이름 있는 이벤트 `Local\KFTCTaxCAP_UpdaterReady_<앱 PID>`(앱이 만들고 `--ready`로 이름 전달). 로딩창 exe는 **창을 화면에 띄운 뒤** Set.
- 인자가 틀리면 로딩창 exe는 아무것도 설치하지 않고 로그만 남기고 종료(앱은 준비됨을 못 받아 D5대로 취소).

**C3. 로딩창 exe 동작 순서** (PRD §4.2 5·7단계)

1. 인자 검사 → 창 표시(기능용 — 문구 "업데이트를 설치하고 있습니다" + 흐르는 막대, Topmost, 화면 중앙, 닫기·취소 없음. 디자인은 Phase 49) → 준비됨 Set.
2. 앱 PID 종료 대기 **최대 30초**. 넘으면 WARN 후 진행(설치 파일의 `taskkill`이 정리).
3. 설치 파일 실행: `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="%TEMP%\KFTCTaxCAP_update\<폴더>\install_<4자리>.log"`, 종료 대기 **최대 5분**.
   실행 자체 실패 → `START_FAILED`, 5분 초과 → `TIMEOUT`(설치 파일은 죽이지 않음).
4. `INSTALL_RESULT` 기록(C1). **설치 실패(종료 코드 ≠ 0·`TIMEOUT`)면 설치 로그 내용을 `updater_YYYYMMDD.log`에 이어 붙인다**(시작·끝 표시 줄, 파일이 없으면 WARN — 사용자 확정 2026-11-03, CP1 M-1: `%TEMP%`는 정리되므로 원인 자료를 로그 폴더에 90일 남김). 성공이면 붙이지 않는다.
5. **성공·실패와 관계없이** `--app` 경로를 작업 폴더 `{app}`으로 실행 — `--mode tray`면 인자 `--tray`, `normal`이면 인자 없음.
6. 새 앱 Mutex(`Global\KFTCTaxCAP_SingleInstance`, 없으면 `Local\…`)가 생길 때까지 **최대 60초** 확인 → 창 닫고 종료. 넘으면 WARN 후 종료.
- 모든 단계를 `updater_YYYYMMDD.log`(D7)에 남긴다. 줄 형식은 앱 로그와 비슷하게 `yyyy-MM-dd HH:mm:ss.fff [LEVEL] [UPDATER] 메시지`, UTF-8, 추가 쓰기. → **2026-11-11 변경(D7)**: 파일 `KFTCUpdater{yyMMdd}.log`, 줄 `[yyyy-MM-dd HH:mm:ss.fff] [레벨5] [UPDATER ] [-  ] [-           ] 메시지`(앱 로그와 같음).
- 예외가 나도 5단계(앱 재실행)는 반드시 시도한다(`finally`). 단 1단계 인자 검사에서 실패하면 재실행할 앱 경로를 믿을 수 없으므로 아무것도 실행하지 않는다.

**C4. 업데이트 zip 형식**

- 이름 `KFTCTaxCAP_Update_<4자리>.zip`, **루트에 `.exe` 정확히 1개**(`KFTCTaxCAP_Setup_<x.y.z>.exe`). 하위 폴더·다른 파일이 있어도 되지만 루트 `.exe`가 0개·2개 이상이면 오류.
- 앱은 `%LOCALAPPDATA%\KFTCTaxCAP\update\<4자리>\`를 비우고(있으면 삭제) 전부 풀어 루트 `.exe`를 설치 파일로 쓴다.

**C5. 엔진 진입점(Phase 48·49가 부를 곳)** — `Services/Update/UpdateEngine`(WPF 없음)

- `Task<UpdateRunResult> RunAsync(UpdateTarget target, bool relaunchInTray, IProgress<UpdateProgress>? progress, CancellationToken ct)`
  - `UpdateTarget` = 최신(`latest`) 또는 지정 4자리. 최신이면 ① → ② → `latestProgVerCode`, 지정이면 ① 뒤 ②를 건너뛴다.
  - 순서: 키오스크 고유번호 확인 → ① → (②) → ③ → `DownloadVerifier` → 압축 해제(C4) → `PENDING_VER` 기록(C1) → 로딩창 exe 핸드오프(C2) → 준비됨 대기 **최대 10초**.
  - 결과: `HandedOff`(호출자가 앱을 종료해야 함) / 실패 종류(고유번호 없음·Rejected·Malformed·NetworkError·Timeout·검증 실패·압축 해제 실패·핸드오프 실패·같은 버전·최신이 현재보다 높지 않음(`NoNewerVersion`)·대기 기록 실패(`PendingWriteFailed`)) + 메시지(CP1 L-4 반영).
  - **엔진은 앱을 종료하지 않는다** — 호출자가 `HandedOff`를 받으면 UI 스레드에서 `Application.Current.Shutdown()`. 엔진이 WPF를 모르게 하기 위함.
  - 진행률: 단계(버전 확인·다운로드·검증·준비·설치 시작) + 다운로드 바이트(Phase 49 로딩창이 그대로 씀).
  - `respCode` ≠ `000`이면 그 자리에서 종료(재시도 없음, PRD §3.1.1). 토큰은 실행마다 새로 발급(§3.2).
- 현재 버전과 같은 목표는 거부(§9 #10 제안 — Phase 48에서 화면 검증과 함께 확정, 엔진은 같은 버전이면 실패로 돌려줌).

## 이 Phase에서 손대지 않는 것

- 홈 화면 버튼·업데이트 창(Phase 48), 자동 업데이트 기동 확인·앱 로딩창·로딩창 exe 디자인·완료 토스트(Phase 49).
- 결제 흐름, 기존 설정 화면, 설치 스크립트의 `PrepareToInstall`·작업 스케줄러·Defender 줄(D6).

## 위험 · 미확정

| # | 항목 | 대응 |
|---|---|---|
| 1 | 백신이 `%TEMP%` 사본 로딩창 exe를 막음 | D5대로 취소·현재 버전 유지. 개발 PC에서 Defender로 막히는지 E2E 때 관찰해 기록 |
| 2 | 무인 설치 중 vc_redist가 재부팅 필요 상태를 남김 | `/norestart` 유지, 이미 설치돼 있으면 건너뛰기(§4.4). 종료 코드 `3010`(재부팅 필요)이 설치 파일 종료 코드에 영향 없는지 E2E 로그로 확인 |
| 3 | 개발용 설치 파일과 배포본이 같은 AppId라 개발 PC의 설치본을 덮어씀 | 의도한 동작(E2E 목적). E2E 뒤 원래 설치본 복구 방법(배포 설치 파일 재설치)을 V3 보고에 적는다 |
| 4 | 관리자 권한 — 설치·실행 UAC는 사용자만 승인 가능, GUI 자동화는 UIPI로 막힘 | E2E는 사용자가 UAC 승인, 메인은 로그·레지스트리·파일 버전으로 판정. `taskkill`로 사용자 세션 앱을 함부로 끄지 않는다 |
| 5 | 설치 5분 초과 뒤 설치 파일이 계속 도는 중 앱 재실행 | PRD §4.3대로 기다림만 멈춤. `TIMEOUT`이 기록되고 새 앱은 버전 비교로 판정 — E2E에서는 재현하지 않음 |

## 체크포인트

| 구간 | Task | 성격 |
|---|---|---|
| S1 → V1 | P47-1 → P47-2 → P47-3 | **에이전트 D**(앱 쪽 엔진). Task마다 V1 |
| S1 → V1 | P47-4 → P47-5 | **에이전트 E**(새로 — 로딩창 exe·설치 스크립트). 앱 엔진 코드가 아니라 **계약 C1~C4만** 보고 만든다(양쪽이 같은 오해를 하지 않게) |
| **V2 = CP1** | P47-1 ~ P47-5 | 엔진·핸드오프·로딩창 exe·설치 스크립트가 계약 C1~C5·PRD §4와 같은지. E2E 전에 독립 검증 |
| S1 → V1 | P47-6 | **에이전트 F**(새로 — 하네스, PRD 기대값 + 공개 API 요약만) |
| **V2 = CP2** | P47-6 + 전체 | 하네스 기대값 출처, 시나리오가 ROADMAP 완료 기준(E2E 제외)을 덮는지, CP1 지적 반영 |
| V3 | P47-7 | 메인 + 사용자(UAC) — E2E, 문서, 보고 → **S4** |

에이전트 D(앱 엔진)와 에이전트 E(로딩창 exe·설치 스크립트)는 서로 다른 파일만 만지므로 **동시에** 진행한다.

## Task별 담당 · 모델

| Task | 담당 | 모델 | 맥락 | 넘겨줄 근거 |
|---|---|---|---|---|
| P47-1 패키지 저장·압축 해제·대기 기록 | `csharp-wpf-developer` = **에이전트 D** | Opus | S1 새로 | PRD §4·§8, 이 문서 공통 규칙 + Phase 47 계약 C1·C4·C5 + P47-1, "Phase 46 → 47 인계" |
| P47-2 엔진·핸드오프·`--update-apply` | 에이전트 D (이어서) | Opus | 이어서 | PRD §3.2·§4.2·§4.3·§7, 계약 C2·C5, P47-2 |
| P47-3 새 버전 기동 시 ④·재전송·정리 | 에이전트 D (이어서) | Opus | 이어서 | PRD §4.2·§7·§8, 계약 C1, P47-3 |
| P47-4 로딩창 exe | `csharp-wpf-developer` = **에이전트 E** | Opus | S1 새로 · **`Services/Update/` 열람 금지** | PRD §4.2·§4.3, 계약 C1~C3, P47-4 |
| P47-5 설치 스크립트·패키징 | 에이전트 E (이어서) | Opus | 이어서 | PRD §4.1·§4.4, 계약 C4, P47-5, 기존 `installer/`·`scripts/make_installer.ps1` |
| CP1 | `checkpoint-reviewer` | Opus | S3 새로 | 중립 프롬프트: diff 범위, PRD §4·§7·§8, 이 문서 Phase 47 계약·CP1 항목 |
| P47-6 하네스 | `csharp-wpf-developer` = **에이전트 F** | Opus | S1 새로 | PRD §4.2·§7, 이 문서 P47-6, 엔진·대기·재전송 **공개 API 요약**(메인 작성), 가짜 서버 제어 주소 |
| CP2 | `checkpoint-reviewer` | Opus | S3 새로 | 중립 프롬프트: diff 범위, PRD §4·§7, 이 문서 CP2 항목 |
| P47-7 E2E·마무리 | 메인 직접 + 사용자(UAC) | Opus | — | — |

에이전트 E를 따로 두는 이유: 로딩창 exe와 앱 엔진은 **계약 C1~C3 하나로만 이어진다**. 같은 맥락이 양쪽을 만들면 인자 이름·이벤트 이름·레지스트리
형식의 오해가 양쪽에 똑같이 들어가 E2E 전까지 드러나지 않는다(Phase 46 S2와 같은 이유).

---

## P47-1. 패키지 저장 · 압축 해제 · 완료 보고 대기 (에이전트 D)

| 파일(제안) | 내용 |
|---|---|
| `Services/Update/UpdatePackageExtractor.cs` | 계약 C4. 입력 `ArraySegment<byte>`(검증 통과한 파일 파트) + 목표 4자리 → `%LOCALAPPDATA%\KFTCTaxCAP\update\<4자리>\`를 지우고 다시 만든 뒤 `ZipArchive`(`new MemoryStream(buffer, offset, count, writable:false)` — 복사 없음)로 푼다. 항목마다 `Path.GetFullPath(Path.Combine(대상, FullName))`이 `대상 + \`로 시작하는지 검사(Zip Slip) — 하나라도 벗어나면 **전체 실패**(이미 푼 것 삭제). 디렉터리 항목(이름이 `/`로 끝남) 처리. 결과: 설치 파일 경로 또는 실패 사유(zip 손상·Zip Slip·루트 `.exe` 0개/2개 이상·디스크 오류). 기준 폴더는 생성자 인자(테스트용) |
| `Services/Update/UpdatePendingStore.cs` | 계약 C1의 `PENDING_VER`·`PENDING_AT`·`INSTALL_RESULT` 읽기·쓰기·삭제. 키 경로는 생성자 인자(기본 `Software\KFTC_VAN\KFTCTaxCAP\UPDATE`, 테스트는 별도 하위 키). 읽을 때 `PENDING_VER`가 숫자 4자리가 아니면 "형식 오류"로 돌려준다(인계 주의 2 — `RtmsClient`에 넘기기 전 검증). `INSTALL_RESULT`는 `|` 4칸 파싱, 형식이 틀리면 원문 그대로 로그용으로 |
| `KFTCTaxCAP.csproj` | `<Reference Include="System.IO.Compression" />`(필요하면 `System.IO.Compression.FileSystem`) |

**규칙**
- `Services/Update/`는 WPF를 참조하지 않는다. 레지스트리는 `Microsoft.Win32`(Services 계층 허용 — 기존 `ShopSettingsService`와 같음).
- `DownloadParts.FileName`(서버 값)은 경로에 쓰지 않는다 — 폴더 이름은 목표 4자리만(인계 주의 3).
- 로그: 압축 해제 시작·항목 수·설치 파일 이름·실패 사유(`LogCategory.Update`). 파일 내용은 남기지 않는다.

**완료 조건**
- [x] `dotnet build` 경고 증가 0
- [x] 에이전트 자체 검사(리플렉션·임시 진입점, P47-6에서 하네스로 묶음): 정상 zip(루트 exe 1개 + 하위 폴더), `..\evil.txt`·`/abs`·`C:\x` 항목(Zip Slip → 전체 실패, 대상 폴더 밖에 파일 없음), 루트 exe 0개·2개, 손상 zip, 같은 버전 폴더가 이미 있을 때 덮어쓰기. 대기: 쓰기→읽기→삭제, `PENDING_VER`="1.04"/"" → 형식 오류, `INSTALL_RESULT` 정상·깨진 값
- [x] 테스트용 레지스트리 하위 키는 검사 끝에 지운다(실제 `UPDATE\RTMS_BASE_URL`을 건드리지 않음)

### Opus 확인 포인트 (P47-1, V1)
- Zip Slip 검사가 `StartsWith(대상)`이 아니라 `대상 + 구분자`로 하는지(`update\0102evil` 같은 형제 폴더 우회), 대소문자 무시인지.
- 실패 시 반쯤 푼 폴더가 남지 않는지.
- 버퍼를 `ToArray()` 등으로 복사하지 않는지(x86 메모리).

## P47-2. 업데이트 엔진 · 핸드오프 · `--update-apply` (에이전트 D, 이어서)

| 파일(제안) | 내용 |
|---|---|
| `Services/Update/UpdateEngine.cs` | 계약 C5. 의존(기준 주소 = `RtmsEndpoint.Resolve(VanMode)`, 설정 읽기, 추출기, 대기 저장소, 핸드오프)을 생성자로 받아 테스트에서 핸드오프를 "실행하지 않고 인자만 기록"하는 것으로 바꿀 수 있게 한다(통신 코드를 바꿔 끼우는 것은 아님 — PRD §8은 통신 코드에 대한 규칙). 단계마다 INFO 한 줄(목표 버전 4자리 + `x.y.z`) |
| `Services/Update/UpdaterHandoff.cs` | 계약 C2. `{앱 폴더}\KFTCTaxCAP.Updater.exe` 존재 확인 → `%TEMP%\KFTCTaxCAP_update\<시각>\`로 복사 → 이벤트 `Local\KFTCTaxCAP_UpdaterReady_<PID>` 생성 → `Process.Start`(`UseShellExecute=false`, 인자 C2) → 준비됨 최대 10초 대기. 실패(파일 없음·복사 실패·실행 실패·10초 초과·로딩창 exe가 먼저 종료) → `PENDING_VER` 삭제 + ERROR, 실패 결과(D5). 10초 초과 때 이미 뜬 로딩창 exe는 `Kill`(앱이 살아 있는데 설치가 시작되면 안 됨 — 설치는 PID 종료 뒤라 아직 시작 전) |
| `App.xaml.cs` | `--update-apply latest|x.y.z [tray]` 분기(진단 인자 체인, 배포본 무시). **단일 인스턴스 가드를 잡는다** — 이미 실행 중이면 "실행 중인 KFTCTaxCAP을 먼저 종료하세요" 로그 후 종료. 그 밖은 일반 기동과 같게(홈 화면 또는 `tray`면 트레이) 띄운 뒤 백그라운드에서 `UpdateEngine.RunAsync` → `HandedOff`면 UI 스레드에서 `Shutdown()`, 실패면 ERROR 로그만(앱은 계속 동작). `x.y.z`는 `RtmsVersion`으로 4자리 변환, 틀리면 사용법 로그 |

**규칙**
- 순서 고정: 검증 통과 → 압축 해제 → `PENDING_VER` 기록 → 핸드오프 → (준비됨) → 호출자 종료. 검증·압축 해제 실패면 대기를 쓰지 않는다.
- 엔진·핸드오프는 `System.Windows`를 참조하지 않는다.
- 핸드오프 성공 뒤에는 엔진이 다른 일을 하지 않는다(대기 삭제 금지 — 새 앱이 지움).

**완료 조건**
- [x] `dotnet build` 경고 증가 0, `grep -rE "System\.Windows" src/KFTCTaxCAP/Services/Update` 0건
- [x] 가짜 서버 정상 시나리오에서 엔진을 "핸드오프 인자만 기록" 모드로 돌려: ①②③ 성공, 압축 해제, `PENDING_VER` = 목표, 기록된 인자가 C2 형식(에이전트 자체 확인, P47-6에서 하네스로)
- [x] 핸드오프 실패(로딩창 exe 없음) → `PENDING_VER` 삭제 + 실패 결과, 앱 종료 요청 없음

### Opus 확인 포인트 (P47-2, V1)
- 대기 기록이 핸드오프 **전**, 핸드오프 실패 시 삭제되는지(실수 ③).
- 준비됨 대기 시간 초과 때 로딩창 exe를 정리하는지, 앱이 종료되지 않는지(실수 ②).
- `--update-apply`가 단일 인스턴스 가드를 거치는지, 재실행 모드가 `tray` 인자에서 오는지.
- `Shutdown()` 호출이 UI 스레드에서인지.

## P47-3. 새 버전 기동 시 ④ · 백그라운드 재전송 · 정리 (에이전트 D, 이어서)

| 파일(제안) | 내용 |
|---|---|
| `Services/Update/UpdateConfirmReporter.cs` | 기동 때 한 번 `Start()`. ① `INSTALL_RESULT`가 있으면 INFO/ERROR 한 줄로 옮기고 삭제(D7). ② `PENDING_VER` 읽기 — 없으면 끝. 형식 오류면 삭제 + ERROR. ③ **자기 버전 코드 ≠ 목표** → ④ 없이 삭제 + ERROR("설치 실패 또는 롤백 — 실행 버전 x, 목표 y", 설치 결과 함께). ④ 같으면 백그라운드(`Task.Run`, UI·결제 경로 비차단)에서 시도: 매번 `KioskId` 다시 읽기(비었으면 WARN 후 다음 간격) → ① 새 토큰 → ④ `UpdateIdentity.CreateConfirmRequest`. 결과: `IsSuccess` → 삭제 + INFO / `ServerAnswered`(거절) → 삭제 + ERROR / 그 밖 → WARN + 다음 간격. ①이 거절이면 ④와 같은 규칙(서버 응답 받음 → 멈춤). 간격: 즉시 → 1분 → 5분 → 30분 → 이후 1시간마다, 상한 없음(PRD §4.2). 간격 표는 생성자 인자(테스트용) |
| 정리 | ④ 종료(성공·거절·버전 불일치) 뒤 `%LOCALAPPDATA%\KFTCTaxCAP\update\`와 `%TEMP%\KFTCTaxCAP_update\` 하위를 지운다(실패해도 WARN만 — 로딩창 exe 사본이 아직 잠겨 있을 수 있음). PRD §8 |
| `App.xaml.cs` | 인자 없는 기동·`--tray`·`--update-apply`에서만 `Start()`(다른 진단 인자에서는 안 함). 결제 소켓 서버 시작을 기다리게 하지 않는다. 앱 종료 때 재전송 대기를 취소(`OnExit`) |

**규칙**
- **재전송은 `!ServerAnswered`일 때만**(PRD §4.2). `respCode`가 있으면 HTTP 상태와 무관하게 멈춘다.
- 실패한 시도마다 WARN(시도 번호·다음 시도 시각), 멈출 때 INFO/ERROR 한 번.
- 재전송 중 예외는 잡아서 WARN 후 다음 간격(백그라운드 예외로 앱이 죽지 않게).

**완료 조건**
- [x] `dotnet build` 경고 증가 0
- [x] 에이전트 자체 확인(가짜 서버, 짧은 간격 표 예: 0·1·2초): `confirm-fail-then-ok`(n=2) → WARN 2번 후 성공, 대기 삭제 / `token-invalid`(④ 거절) → 한 번에 멈추고 삭제 + ERROR / 버전 불일치 → 요청 0건, 삭제 / `reset` 계속 → 대기 유지
- [x] 앱 종료 시 재전송 대기가 남아 프로세스 종료를 막지 않음

### Opus 확인 포인트 (P47-3, V1)
- 멈춤 판정이 `ServerAnswered`/`IsSuccess`인지(`RespCode == "000"` 문자열 비교 아님 — 인계 주의 1).
- 매 시도마다 토큰을 새로 받는지, 토큰이 필드에 남지 않는지.
- 기동 경로에서 `await` 없이 백그라운드로 도는지(결제 서버 시작 지연 없음).

---

## P47-4. 로딩창 exe `src/KFTCTaxCAP.Updater/` (에이전트 E, **`Services/Update/` 열람 금지**)

| 항목 | 내용 |
|---|---|
| 프로젝트 | `src/KFTCTaxCAP.Updater/KFTCTaxCAP.Updater.csproj` — net48, WPF(`UseWPF`), x86, **PackageReference·ProjectReference 없음**(단일 exe), `app.manifest` `asInvoker`(관리자 권한은 부모에게서 이어받음), 솔루션 등록. 아이콘은 앱 아이콘 파일을 링크로 써도 됨 |
| 동작 | 계약 C1~C3 그대로. 창은 기능용(디자인은 Phase 49) |
| 빌드 출력 | 앱 빌드 출력 폴더에 `KFTCTaxCAP.Updater.exe`가 같이 놓여야 한다(설치 파일·엔진이 `{app}`에서 찾음). 방법은 에이전트가 정하되(예: 앱 csproj의 `ProjectReference` + `ReferenceOutputAssembly=false` + 출력 복사) **Debug·Release·`make_installer.ps1` 빌드 모두**에서 같은 위치에 생기는지 확인 |

**규칙**
- 앱 코드(`src/KFTCTaxCAP/`)를 참조·링크하지 않는다. 이름·형식은 계약 C1~C3에서만 가져온다.
- 로그 줄은 C3 형식, 파일 `C:\KFTC_PosAgent\KFTCTaxLog\updater_YYYYMMDD.log`(폴더 없으면 만든다), 쓰기 실패는 무시(설치 진행을 막지 않음).

**완료 조건**
- [x] `dotnet build`(솔루션) 경고 0
- [x] 출력 폴더에 외부 dll 없음(`KFTCTaxCAP.Updater.exe`, `.exe.config`, `.pdb`만)
- [x] 설치 없이 확인: 가짜 설치 파일(종료 코드 0·1을 돌려주는 작은 exe, 에이전트가 스크래치에 만듦) + 가짜 앱(일정 시간 뒤 끝나는 테스트 exe)으로 C3 순서 실행 → 준비됨 Set, PID 종료 대기, 종료 코드 기록, `INSTALL_RESULT` 형식, 재실행 인자(`--tray` 유무), 60초 Mutex 대기 시간 초과 WARN이 로그대로
- [x] 인자 누락 → 설치·재실행 없이 로그 후 종료

### Opus 확인 포인트 (P47-4, V1)
- 재실행이 `finally`에서 항상 시도되는지, 작업 폴더가 `{app}`인지(실수 ⑤).
- 준비됨 Set이 창 표시 **뒤**인지.
- 설치 파일 인자에 `/LOG=` 경로가 따옴표로 감싸지는지(사용자 폴더에 공백).

## P47-5. 설치 스크립트 · 업데이트 zip · 개발용 설치 파일 (에이전트 E, 이어서)

| 파일 | 변경 |
|---|---|
| `installer/KFTCTaxCAP_Setup.iss` | ① vc_redist `[Run]` 줄에 `Check:` — 32비트 보기 `SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x86`의 `Installed`=1이고 `Major.Minor.Bld`가 번들 버전 이상이면 건너뜀(번들 버전은 ISPP로 vc_redist 파일 버전에서 읽거나 `make_installer.ps1`이 `/D`로 넘김). ② 로딩창 exe는 `{#BinDir}\*` 복사로 포함되는지 확인(필요하면 존재 검사만 추가). ③ `AppMutex` 넣지 않음, `PrepareToInstall`·`[Run]` 나머지 불변(D6) |
| `scripts/make_installer.ps1` | ① 빌드 뒤 `KFTCTaxCAP.Updater.exe` 존재 확인 목록에 추가. ② **`-Dev`**: 배포 플래그(`KftcDistribution`) 없이 빌드, `-Version`으로 csproj와 다른 버전 허용(`-p:Version=`), 출력 `installer\dev_out\KFTCTaxCAP_Setup_<x.y.z>_dev.exe`(delivery를 더럽히지 않음, `.gitignore` 추가). ③ **`-UpdatePackage`**: 만든 설치 파일을 루트에 하나 담은 `KFTCTaxCAP_Update_<4자리>.zip`을 같은 출력 폴더에 만들고 크기·SHA-256(소문자)을 출력. `-Dev`와 함께 쓸 수 있음. 기존 인자 없는 실행 결과는 불변 |

**완료 조건**
- [x] 인자 없는 `make_installer.ps1` → 결과 이름·위치 불변, 설치 파일에 `KFTCTaxCAP.Updater.exe` 포함(ISCC 출력 또는 설치 로그로 확인)
- [x] `-Dev -Version 1.0.2 -UpdatePackage` → `installer\dev_out\`에 설치 파일·zip, zip 루트 exe 1개, 출력한 SHA-256 = `Get-FileHash`
- [x] 배포 빌드에서 진단 인자 무시가 유지되는지(배포 플래그 경로 불변), `-Dev` 빌드는 `RTMS_BASE_URL`을 읽는 빌드인지(exe에 문자열 존재 — Phase 46 V3와 같은 방법)
- [x] vc_redist 건너뛰기 `Check:` 로직을 ISCC 컴파일 성공 + 코드 읽기로 확인(실제 동작은 P47-7 설치 로그)

### Opus 확인 포인트 (P47-5, V1)
- 기존 인자 없는 실행 동작이 바뀌지 않았는지(diff).
- `-Dev` 산출물이 `delivery\`에 섞이지 않는지.
- vc_redist 버전 비교가 문자열 비교가 아닌지.

**V1 검증 기록(2026-11-02)**
- **P47-1~3(에이전트 D)**: 메인이 diff를 직접 읽음.
  - 순서: 검증 → 압축 해제 → 대기 기록(이전 값 기억) → 핸드오프, 실패·취소 때 대기 원복과 버전 폴더 삭제.
  - Zip Slip: `대상 + \` 접두 비교, 대소문자 무시, 모든 항목 검증 뒤 쓰기.
  - 버퍼: `MemoryStream(writable:false)`, 복사 없음.
  - 핸드오프: 준비됨 대기 10초 초과·취소 때 로딩창 exe `Kill`.
  - ④ 멈춤 판정: `IsSuccess`/`ServerAnswered`, 매 시도 새 토큰, `TryClearPendingIf`.
  - `--update-apply`: 가드를 거침, `Shutdown`은 `Dispatcher.BeginInvoke`로.
  - 재실행: 스크래치 재빌드(오류 0) + 가짜 서버(18093) + 32비트 리플렉션으로 **P47-1 47 · P47-2 30 · P47-3 17건 전부 통과**(17:0x).
  - 결함 없음.
  - 에이전트 판단(유지): `NoNewerVersion`·`PendingWriteFailed` 결과 추가, 핸드오프 실패 때 "삭제" 대신 **이전 대기 원복**(재전송 중이던 ④ 보존), 잘못된 대기 값에도 폴더 정리, 인자 오류면 엔진 없이 일반 기동.
  - 임시 진입점 `Services/Diagnostics/UpdateEngineAgentSelfTest.cs`는 P47-6 하네스로 흡수하거나 삭제한다.
- **P47-4~5(에이전트 E)**: 메인이 `UpdaterFlow`·`.iss` diff를 직접 읽음.
  - 재실행 `finally`, 작업 폴더 = 앱 폴더, `/LOG=` 따옴표, vc_redist DWORD 숫자 비교, `AppMutex` 없음.
  - 재실행: 검사 빌드(`UpdaterSelfTest`)로 T1~T6 전부 계약대로 — T1 정상(재실행 인자 없음·Mutex 확인), T2 tray·종료 코드 1, T3 앱 미종료 WARN → `TIMEOUT`, T4 `START_FAILED`, T5 인자 누락(종료 코드 2·설치·재실행 없음), T6 이벤트 없음. 검사 뒤 `UPDATE` 키 없음.
  - `make_installer` 결과(delivery 원본 해시 복원·`-Dev` 산출물·`RTMS_BASE_URL` 문자열 2건)는 에이전트 보고로 받고, 메인은 스크립트 diff만 확인했다.
  - 에이전트 판단(유지): 준비됨 Set 실패면 설치·재실행 없이 종료(종료 코드 3), 검사 전용 빌드 상수 `UpdaterSelfTest`(시간 제한 단축·Mutex 이름 변경 — 일반·배포 빌드엔 없음).
  - **발견 — PRD와 다름**: `LogRetentionCleaner`는 `KFTCTaxCAPyyMMdd` 이름만 지우므로 `updater_*.log`는 90일 정리 대상이 아니다(PRD §4.3 문구와 다름) → **사용자 결정(2026-11-02): 정리기가 updater 로그도 90일 정리** — 에이전트 D가 `LogPaths.TryParseRetentionDate`(정리기 전용)·
    `LogRetentionCleaner.CleanDirectory` 추가, 자체 검사 20/20, `LogFileReaderTestScenarios` 17건 회귀 통과. 메인 diff 확인 — 결함 없음.

**중단 지점(2026-11-02, 사용자 요청 "잠시 멈춤") → 2026-11-03 재개**: CP1부터 다시 시작해 CP1 → P47-6 → CP2 → P47-7까지 완료(아래 기록).

---

## CP1 확인 항목 (`checkpoint-reviewer`에 그대로 전달)

1. 솔루션 빌드 성공(일반 + `-p:KftcDistribution=true`), 로딩창 exe 출력 폴더 외부 dll 없음.
2. 계층: `Services/Update/`가 WPF를 참조하지 않음. 로딩창 exe가 앱 코드를 참조·링크하지 않음.
3. 계약 C1~C5와 구현이 양쪽(앱·로딩창 exe·설치 스크립트)에서 같은지 — 레지스트리 값 이름·형식, 실행 인자, 이벤트 이름, zip 규칙.
4. 순서: 검증 → 압축 해제 → 대기 기록 → 핸드오프 → 준비됨 → 종료. 실패 지점마다 대기·파일이 올바르게 남거나 지워지는지, 앱이 "아무 창도 없이" 끝나는 경로가 없는지.
5. Zip Slip 방지, 서버 파일명 미사용.
6. ④: 버전 일치일 때만, `ServerAnswered` 기준 멈춤, 재전송 간격·상한 없음, 백그라운드·비차단, 매 시도 새 토큰.
7. 로딩창 exe: 재실행 보장(`finally`), 작업 폴더, 기동 모드, 시간 제한(30초·5분·60초), 로그.
8. 설치 스크립트: 기존 동작 불변(D6), vc_redist 건너뛰기, `-Dev`·`-UpdatePackage` 산출물.
9. 로그: 토큰 원문 없음, 오늘 로그에 `UPDATE` 줄로 각 단계 기록.

## CP1 결과 (2026-11-03, `checkpoint-reviewer` 독립 검증)

판정: **조건부 통과**(H 0 · M 1 · L 6). 리뷰어가 일반·배포 빌드, 직접 만든 리플렉션 하네스(압축 해제 18건 — `C:x`·UNC·ADS 포함), **실제 로딩창 exe로 핸드오프**(인자 12개·이벤트 이름 일치, 준비됨 442ms),
④ 6가지 시나리오, ISCC 컴파일, 배포/개발 exe 문자열 검사를 직접 실행했다.

| # | 지적 | 조치 |
|---|---|---|
| **M-1** | 설치 실패 때 원인 자료(Inno 설치 로그)를 새 앱의 `%TEMP%` 정리가 곧바로 지움 | **사용자 결정(2026-11-03): 실패 때 로그 폴더로 보존** — 로딩창 exe가 종료 코드 ≠ 0·`TIMEOUT`이면 설치 로그 내용을 `updater_YYYYMMDD.log`에 이어 붙임(계약 C3 4단계, PRD §4.3). 에이전트 E |
| L-1 | 설치 로그 경로를 못 정하면 `INSTALL_RESULT` 4번째 칸이 비어 앱이 형식 오류로 봄 | 계약 C1에 `-` 규칙 추가 — E(쓰기)·D(읽기) |
| L-2 | 한 프로세스에서 엔진과 ④ 보고기가 겹치면 보고기 정리가 엔진의 새 폴더를 지우거나 원복이 끝난 대기를 되살릴 수 있음 | 상호 배제 — 에이전트 D |
| L-3 | 준비됨 시간 초과·취소 때 로딩창 exe 강제 종료가 실패하는 드문 경우 | 기록만(Phase 49에서 다시 판단) |
| L-4 | 계약 C1(실패 시 "삭제")·C5(결과 종류)가 구현(원복·`NoNewerVersion`·`PendingWriteFailed`)과 다름 | 메인이 계약표 갱신 |
| L-5 | 압축 해제 뒤·대기 기록 전 취소 시 폴더 남음, 지원 안 하는 압축 방식이 `DiskError`로 분류 | 에이전트 D |
| L-6 | 에이전트 E 자체 검사 폴더가 실제 `%TEMP%`에 남음, 임시 진입점 남음 | E가 폴더 삭제, 진입점은 P47-6에서 흡수 |

**메인 재확인(2026-11-03)**
- E: `UpdaterFlow` diff 읽음 — 설치 로그 붙이기는 `INSTALL_RESULT` 뒤, 예외 잡음(재실행 `finally` 불변), 공유 읽기·1MB 꼬리·BOM/UTF-8/CP949 판별, `-` 규칙. 에이전트 검사 T1~T10 통과(T8 CP949, T9 3MB 잘림, T10 파일 없음 WARN).
- D: `UpdateCoordination`(프로세스 전역 잠금 + 엔진 실행 표시 + 종료된 대기 기록) diff 읽음 — 보고기 정리는 엔진 실행 중 건너뜀, 엔진 원복은 잠금 안에서 "현재 값 = 엔진이 쓴 값"이고 이전 값이 아직 종료 처리 전일 때만. 메인이 직접 재빌드·재실행 **P47-1 56 · P47-2 36 · P47-3 19건 전부 통과**, 실제 `UPDATE` 키 비어 있음.
- 메인 판단(유지): 설치 로그 경로를 정하지 못하면(극히 드묾) 설치하지 않고 `START_FAILED` + 이전 버전 재실행 — 지금 동작이 보수적이라 그대로 둔다.

## P47-6. 하네스 `--update-test` (에이전트 F)

| 인자 | 동작 |
|---|---|
| `--update-test self` | 오프라인: 압축 해제(정상·Zip Slip 3종·루트 exe 0/2개·손상), 대기 저장소(테스트 하위 키), `INSTALL_RESULT` 파싱, 재전송 간격 표 계산, 핸드오프 인자 문자열(C2, 공백 경로 따옴표) |
| `--update-test mock [포트]` | 가짜 서버 상대 시나리오(아래). 핸드오프는 "인자만 기록" 모드, 재전송 간격은 짧은 표 |

| # | 시나리오 | 기대(근거) |
|---|---|---|
| 1 | normal, 최신 | ①②③ 성공 → 압축 해제 → 설치 파일 경로 = 루트 exe → `PENDING_VER` = 최신 → 핸드오프 인자 C2 (§4.2 1~4) |
| 2 | normal, 지정 버전(하향 포함) | ② 호출 없음(요청 기록), ③ `prog_ver_code` = 지정값 |
| 3 | hash-mismatch / size-mismatch | 검증 실패, 압축 해제 폴더·`PENDING_VER` 없음, 핸드오프 없음 (§7) |
| 4 | download-320 | Rejected `320`, 이후 단계 없음 (§3.1.1) |
| 5 | token-900 | ① 거절에서 종료, ②③ 요청 0건 (§3.1.1 — Phase 46 인계 주의 5 흐름 수준 검증) |
| 6 | 루트 exe 2개인 zip(가짜 서버 `/__mock/file`) | 압축 해제 실패, `PENDING_VER` 없음 |
| 7 | 핸드오프 실패(로딩창 exe 경로 없음) | `PENDING_VER` 삭제, 실패 결과 (D5) |
| 8 | 같은 버전 목표 | 실패, 다운로드 요청 0건 (C5) |
| 9 | ④ `confirm-fail-then-ok` n=2 | WARN 2번, 3번째 성공, 대기 삭제 (§4.2) |
| 10 | ④ `token-invalid` | 1회 시도 후 멈춤, 대기 삭제 + ERROR (§4.2 멈추는 경우 ②) |
| 11 | ④ 버전 불일치 | 요청 0건, 대기 삭제 + ERROR (§4.2 8단계) |
| 12 | ④ `reset` 계속 | 대기 유지, 시도 간격이 표대로 |
| 13 | 키오스크 고유번호 빈 값 | 엔진: 요청 0건 실패 / ④: WARN, 대기 유지 (§7) |
| 14 | 토큰 원문 로그 | 1~13 뒤 오늘 로그·`updater_*.log`에 가짜 서버 토큰 원문 없음 |

**규칙**: 기대값은 PRD에서 가져온다. 운영 코드 경로(`UpdateEngine`·`UpdateConfirmReporter`·`RtmsClient`)를 그대로 쓰고, 바꿔 끼우는 것은 핸드오프 실행·
간격 표·기준 폴더·레지스트리 하위 키뿐이다. `KioskId`는 실제 설정을 바꾸지 않고 주입한다(엔진·재전송이 설정 읽기를 생성자로 받음).

**완료 조건**
- [x] `self`·`mock` 전부 통과(32비트 리플렉션 또는 exe 인자), 시나리오마다 "기대 / 실제 / PRD 절" 로그
- [x] 실행 뒤 실제 `UPDATE` 키에 테스트 값이 남지 않음

### Opus 확인 포인트 (P47-6, V1)
- 기대값이 PRD 문구에서 왔는지(지금 나오는 값을 적지 않았는지).
- #3·#6·#7에서 "남지 않아야 할 것"(폴더·대기)을 실제로 검사하는지.
- 직접 다시 실행해 종합 줄 확인.

**V1 검증 기록(2026-11-03)** — 에이전트 F(Opus, S1).
- 만든 것: `Services/Diagnostics/UpdateTestScenarios.cs`, `App.xaml.cs` `--update-test self|mock [포트]` 분기.
- 지운 것: 임시 진입점 `UpdateEngineAgentSelfTest.cs`.
- **가짜 서버 변경**: `POST /__mock/file`(본문으로 ③ 파일 교체, 빈 본문·`?default=1`이면 기본 zip). GET 동작은 불변이고, 기본 zip에 루트 exe가 없어 #1·#6에 필요했다. 응답 형식(①~④)은 건드리지 않음 — CP2 확인 대상.
- 메인 확인: #3~#5 코드를 읽어 기대값이 PRD 절(§3.1.1·§3.4·§7·§8)에서 왔고 "남지 않음"을 실제로 검사하는 것을 확인했다. 직접 재빌드한 뒤 가짜 서버(18098)로 재실행해 **self 70건, mock 15개 시나리오·101건 전부 통과**(10:17). 실행 뒤 실제 `UPDATE` 키는 값 0·하위 키 0이다.
- 남은 미정: `INSTALL_RESULT`가 5칸 이상이면 4번째 칸에 나머지가 붙어 정상으로 읽힌다(Windows 경로에는 `|`가 없어 실제로는 생기지 않음, 영향은 로그 표기뿐) — 기록만.

## CP2 확인 항목 (`checkpoint-reviewer`에 그대로 전달)

1. 솔루션 빌드, 가짜 서버 기동 + `--update-test self|mock` + Phase 46 하네스(`--rtms-test self|mock`) 직접 재실행 — 회귀 없음.
2. 하네스 기대값이 PRD에서 왔는지, ROADMAP Phase 47 완료 기준 중 E2E 외 항목을 덮는지.
3. 하네스가 실제 설정·레지스트리를 남기지 않는지.
4. 의존 방향 `Views → ViewModels → Services → Protocol` 위반 없음(이 Phase 추가분), 로딩창 exe 독립.
5. CP1 지적 사항이 고쳐진 상태로 남아 있는지.

## CP2 결과 (2026-11-03, `checkpoint-reviewer` 독립 검증)

판정: **조건부 통과**(H 0, M 1, L 4).
- 리뷰어가 직접 실행한 것: 솔루션·배포 빌드, `--update-test self`(70)·`mock`(101), Phase 46 하네스(122·53·101) 회귀, 실제 로딩창 exe 핸드오프(먼저 종료 경로), 로그 정리, 레지스트리 내보내기 해시 비교(실행 전·후 같음).
- CP1 지적 반영 유지 확인. 가짜 서버 `POST /__mock/file`은 ①~④ 응답 모양을 바꾸지 않았다.

| # | 지적 | 조치 |
|---|---|---|
| **M-1** | 하네스가 원래 ③ 파일을 되돌릴 때, 가짜 서버 본문 상한(16MB)보다 큰 실제 업데이트 zip(22.9MB)이면 실패해 가짜 서버가 394B 가짜 zip을 계속 내줌 — E2E와 같은 포트라 겪기 쉬움 | 에이전트 F — 가짜 서버가 업로드 전 파일을 기억하는 `POST /__mock/file?restore=1`, 하네스가 되돌린 뒤 길이·해시 검사. **P47-7은 하네스와 다른 가짜 서버 인스턴스로 진행** |
| L-1 | `INSTALL_RESULT` 5칸 이상이 정상으로 읽힘(계약 기대 검사를 하네스가 뺐음) | **사용자 결정(2026-11-03): 형식 오류** — 계약 C1 갱신, D 파서 수정, F 검사 복원 |
| L-2 | 실제 `UPDATE` 키가 없던 PC에서 빈 키가 남을 수 있음 | 에이전트 F |
| L-3 | 하네스 빈틈: 압축 해제 뒤 취소·지원 안 하는 압축 방식·`PendingWriteFailed`·실제 로딩창 exe 실행 모드·updater 로그 정리 | 에이전트 F — self에 추가 |
| L-4 | ROADMAP 작업 항목에 `AppMutex`가 남음 | 메인이 문구 정정 |

**메인 재확인(2026-11-03)**
- 솔루션 빌드는 오류 0이다.
- 가짜 서버 두 대로 다시 돌렸다. 18101은 기본 zip, 18102는 22.9MB 실제 업데이트 zip이다.
  - `--update-test self`: **94건 통과**.
  - `mock`: 두 서버 모두 **17개 시나리오·113건 통과**.
    - 추가된 시나리오: #15 압축 해제 뒤 취소, #16 쓰기 거부 ACL로 만든 `PendingWriteFailed`.
    - self에 추가된 것: 지원하지 않는 압축 방식, 실제 로딩창 exe의 먼저 종료·준비됨 시간 초과, updater 로그 90일 정리.
  - 18102는 실행 뒤 원래 22,878,365B로 돌아왔다(`?restore=1`).
  - 실행 뒤 실제 `UPDATE` 키는 값 0·하위 키 0이다.
- D의 파서 수정(정확히 4칸)은 S3 5칸 검사로 확인했다.
- 에이전트 F가 `POST /__mock/file?restore=1`을 추가했다. 처음 바꾸기 직전 파일 하나만 기억한다.

## P47-7. E2E · 마무리 (메인 + 사용자, V3)

**준비(메인)**: `make_installer.ps1 -Dev -Version 1.0.1` → 개발용 1.0.1 설치 파일, `-Dev -Version 1.0.2 -UpdatePackage` → 1.0.2 업데이트 zip.
가짜 서버 `--port 18080 --file <1.0.2 zip> --start`, 버전 표에 0102. 레지스트리 `UPDATE\RTMS_BASE_URL` = `http://127.0.0.1:18080`.
설치 전 레지스트리 설정·DB 파일 해시·로그 파일 목록을 기록.

**E2E 장소·방식(사용자 확정 2026-11-02)**: 이 개발 PC에 실제 설치한다. 업데이트 zip = 설치 파일 1개를 담은 zip(PRD §4.1 방식 유지 재확인).

**진행 순서(E2 기준 — E3~E7은 1.0.1 재설치 후 가짜 서버 시나리오만 바꿔 반복)**
0. 기존 설치본 — 2026-11-02 실측 `KFTCTaxCAP 1.0.1`(exe `1.0.1+306ec15-dirty`, 같은 AppId, 미실행, 작업 스케줄러 등록)이 있고 같은 자리에 덮어쓴다.
   **백업·원상 복구 안 함**(사용자 2026-11-02 — 아직 테스트 단계). E2E 중 재부팅·로그오프 금지(개발용이 자동 실행됨).
1. 메인: 가짜 서버 기동 + 1.0.2 zip 등록, `RTMS_BASE_URL` 기록, 설정·DB 상태 기록.
2. 사용자: `KFTCTaxCAP_Setup_1.0.1_dev.exe` 실행 → UAC → 설치.
3. 사용자: 트레이의 앱 종료 → 메인이 준 명령으로 `KFTCTaxCAP.exe --update-apply latest` 실행 → UAC(업데이트 버튼(Phase 48) 대신).
4. 사용자: 손대지 않고 관찰 — 다운로드·검증 → 로딩창 exe(기능용 임시 창) → 앱 종료 → 무인 설치 → 앱 자동 재실행 → ④.
5. 메인: 파일 버전·가짜 서버 요청 기록·레지스트리·로그·설정/DB 보존 판정.
6. 끝나면 메인이 `RTMS_BASE_URL` 삭제. 설치본은 마지막 테스트 버전으로 둔다(원래 배포본 재설치 안 함).

| # | 흐름 | 사용자 할 일 | 판정(메인) |
|---|---|---|---|
| E1 | 개발용 1.0.1 설치 | 설치 파일 실행·UAC | `{app}` exe 파일 버전 1.0.1 |
| E2 | `KFTCTaxCAP.exe --update-apply latest` (일반) | 실행·UAC | 로딩창 exe 표시 → 앱 종료 → `{app}` exe·dll 버전 1.0.2(파일 수정 시각 전체) → 새 앱 자동 실행(홈 화면) → 가짜 서버 요청 기록에 ④(`progVerCode` 0102) → `PENDING_VER` 없음 → `update\`·`%TEMP%\KFTCTaxCAP_update\` 정리, `updater_*.log`·앱 로그 단계 줄 |
| E3 | 1.0.1 재설치 후 `--update-apply latest tray` | 실행·UAC | E2와 같고 새 앱이 트레이로(인자 `--tray`) |
| E4 | 가짜 서버 `hash-mismatch` | 실행·UAC | 설치 안 함, 앱 계속 실행, 대기 없음 |
| E5 | 설치 실패(종료 코드 ≠ 0을 내는 가짜 설치 파일 zip) | 실행·UAC | 이전 버전 1.0.1로 재실행, `INSTALL_RESULT` 로그 줄, ④ 요청 없음, 대기 삭제 + ERROR |
| E6 | ④ `confirm-fail-then-ok` | 실행·UAC | 재전송 WARN 후 복구, 대기 삭제 |
| E7 | ④ `token-invalid` | 실행·UAC | 즉시 멈춤, 대기 삭제 + ERROR |
| E8 | 업데이트 뒤 보존 | — | 레지스트리 설정·DB 해시·로그 파일이 E1 전과 같음(로그는 추가만) |

**마무리**: ROADMAP Phase 47 체크·상태, 이 문서 검증 기록, PRD 수정분(§4.3·§4.4·§9 #4 — 2026-11-02 반영), "Phase 47 → 48 인계"(엔진 진입점·진행률·실패 종류 →
업데이트 창 문구 매핑, 남은 미확정, 알려진 한계). E2E 뒤 개발 PC 원래 설치본 복구 방법 안내 → 사용자 보고 → 확인 후 커밋 → **S4**.

**실행 결과(2026-11-03, V3 — 메인 직접, 사용자는 화면 관찰·UAC 승인)**

준비:
- `make_installer.ps1 -Dev -Version 1.0.1` → `KFTCTaxCAP_Setup_1.0.1_dev.exe`.
- `-Dev -Version 1.0.2 -UpdatePackage` → `KFTCTaxCAP_Update_0102.zip`(22,894,890B, SHA-256 `134554c7…`).
- 가짜 서버 `--port 18080 --file <zip> --versions 0102 --start`. `--versions`는 메인이 이번에 추가한 시작 인자로, 기본 표에서 지정 버전만 남긴다. 기본 표 그대로면 최신이 0104가 되어 받은 1.0.2와 목표가 어긋나기 때문이다.
- `UPDATE\RTMS_BASE_URL` 기록, 설정 레지스트리 내보내기·DB 해시·로그 목록 기록.
- 설치는 `/SILENT`(진행률 창만, `skipifsilent`라 설치 후 실행 없음)로 했다. 실행은 `Start-Process -Verb RunAs`, 사용자가 UAC를 승인했다.

| # | 결과 | 근거 |
|---|---|---|
| E1 | ✅ | 종료 코드 0. exe 1.0.1(`2d5105e-dirty`), `KFTCTaxCAP.Updater.exe` 설치됨. 설치 로그에 "VC++ 런타임(x86): 설치됨 14.44.35211 >= 번들 — 건너뜁니다" |
| E2 | ✅ 14초 | 엔진: ①②(최신 0102)③ 22.9MB, 검증 통과, 압축 해제(항목 1), `PENDING_VER=0102`, 핸드오프 준비됨 431ms, 앱 종료(2.1초 정리). 로딩창 exe: 앱 종료 확인 2.3초, 무인 설치 종료 코드 0(4.8초), `INSTALL_RESULT`, 인자 없이 `{app}` 작업 폴더로 재실행, Mutex 250ms. 새 앱 1.0.2: 설치 결과 로그, 버전 일치, 새 토큰 ①④, `000`, 대기 삭제, `update\`·`%TEMP%` 정리. ④ 본문 `pos_uniqure_no=10481456901`(11자리), `prog_ver_code=0102`, `term_no`/`reg_no`/`model_code`/`prog_type_code` 고정값. exe·Updater 제품 버전 1.0.2(그 밖 dll은 내용이 같고 Inno가 원본 수정 시각을 유지함) |
| E3 | ✅ 12초 | 1.0.1 재설치(실행 중이던 1.0.2는 설치 파일 `taskkill`이 정리). `--update-apply latest tray` → 로딩창 exe가 `--tray`로 재실행, 새 앱 "자동 실행(--tray) — 트레이로 시작", ④ 성공 |
| E4 | ✅ | `hash-mismatch` → `VerificationFailed`(SHA-256 불일치), 설치 안 함, 1.0.1 계속 실행, 대기·`update` 폴더 없음 |
| E5 | ✅ | 가짜 설치 파일 zip을 `POST /__mock/file`로 올림(메인 작성 `FailSetup.cs` — `/LOG`에 한글 로그를 쓰고 종료 코드 1). 로딩창 exe: 종료 코드 1 ERROR, `INSTALL_RESULT=0102\|1\|…`, **설치 로그 내용이 updater 로그에 시작·끝 표시와 함께 붙음(CP1 M-1)**, 1.0.1 재실행. 새 앱(1.0.1): 설치 실패 ERROR(updater 로그 안내 포함), 버전 불일치 ERROR, ④ 요청 0건, 대기 삭제, 정리 |
| E6 | ✅ 61초 | `confirm-fail-then-ok n=1`. 1번째 ④ 응답 없이 끊김(NetworkError) → WARN, **정확히 1분 뒤** 새 토큰 ①④ → `000`, 대기 삭제. 서버 요청 기록: ①②③ / ①④ / ①④ |
| E7 | ✅ | ③이 도착한 직후 시나리오를 `token-invalid`로 전환(가짜 서버의 `token-invalid`는 `api=`를 무시하고 ②③④ 고정이라서). ④ 401(`respCode` 있음) 1회 → "서버 거절로 멈춤", 대기 삭제, 재전송 없음. 덤: 전환 전 첫 시도에서는 ② 401 → 그 자리에서 종료(③ 요청·설치 없음, 1.0.1 계속) |
| E8 | ✅ | `HKCU\Software\KFTC_VAN\KFTCTaxCAP` 내보내기가 E1 전과 **완전히 같음**. `integrity_check.db` SHA-256 같음. 로그 파일 44개 중 사라지거나 줄어든 것 0(추가만) |

정리와 마지막 확인:
- `RTMS_BASE_URL` 삭제(`UPDATE` 값 0), 가짜 서버 종료.
- 설치본은 마지막 테스트 버전(개발용 1.0.2, 실행 중)으로 둔다(사용자 2026-11-02).
- 솔루션 빌드 경고 0·오류 0, 배포 빌드(Release, `KftcDistribution=true`) 경고 0·오류 0.
- 의존 방향 grep: `Protocol/Rtms` → WPF·HTTP·레지스트리·Services 0건, `Services/Update` → WPF·ViewModels·Views 0건, 로딩창 exe → 앱 네임스페이스 0건.
- 가짜 서버 `--versions` 추가 뒤 하네스 회귀: `--update-test self` 94건, `mock` 17개 시나리오·113건 통과, 실행 뒤 `UPDATE` 값 0·하위 키 0.

미확인:
- 관리자 권한 exe 인자로 `--update-test`·`--rtms-test` 실행(리플렉션으로만 확인).
- 백신이 `%TEMP%` 사본을 막는 경우(이 PC의 Defender는 막지 않음).
- 설치 5분 초과 `TIMEOUT` 실기.
- Win7·실서버·TLS(Phase 50).

## Phase 47 → 48 인계

**Phase 48이 쓸 공개 API** (`internal`, `KFTCTaxCAP.Services.Update`)

엔진:
- `UpdateEngine.CreateDefault()`
- `RunAsync(UpdateTarget.Latest | UpdateTarget.Specific("0102"), relaunchInTray, IProgress<UpdateProgress>?, ct)`
- `HandedOff`를 받으면 **호출자가 UI 스레드에서 `Application.Current.Shutdown()`**한다. 엔진은 앱을 끄지 않는다. 예시는 `App.StartUpdateApply`.
- 진행률 단계: `CheckingVersion`·`Downloading`(받은·전체 바이트)·`Verifying`·`Preparing`·`StartingInstall`.

실패 종류 → 업데이트 창 문구(PRD §7), Phase 48에서 확정:

| `UpdateRunResultKind` | 문구(PRD §7 기준) |
|---|---|
| `NoKioskId` | 오류창 + 중단 |
| `NetworkError`·`Timeout` | 오류 + 다시 시도 |
| `Rejected` | `respMessage` 그대로(`Outcome.RespMessage` — 한 줄·200자로 정리된 값) |
| `Malformed` | "서버 응답을 해석할 수 없습니다" |
| `VerificationFailed` | "내려받은 파일이 올바르지 않습니다" |
| `ExtractFailed`·`PendingWriteFailed`·`HandoffFailed` | PRD §7에 문구 없음 → Phase 48에서 정한다 |
| `SameVersion`·`NoNewerVersion` | 화면 검증 단계에서 막을 상황(§9 #10) |

②만 따로 부르는 화면용 API는 없다. 업데이트 창은 `RtmsClient`로 ①②를 직접 부르고, 업데이트 버튼에서 엔진을 `Specific(입력 버전)`으로 실행한다. 엔진이 ①을 다시 발급하므로 PRD §3.2의 "업데이트 버튼 때 새로"와 맞는다.

그 밖의 API:
- 보고기: `UpdateConfirmReporter`. `App.OnStartup`이 인자 없는 기동·`--tray`·`--update-apply`에서 `Start()`, `OnExit`에서 `Stop()`. 엔진과 같은 프로세스에서 겹쳐도 `UpdateCoordination`이 정리·원복을 막는다.
- 진단 인자: `--update-apply latest|x.y.z [tray]`(E2E 진입점 — 단일 인스턴스 가드를 거침), `--update-test self|mock [포트]`.
- 패키징: `make_installer.ps1 -Dev [-Version x.y.z] [-UpdatePackage]` → `installer\dev_out\`.
- 가짜 서버: `--versions 0102[,…]`, `POST /__mock/file`(업로드·`?default=1`·`?restore=1`).

**주의**
1. 화면에서 서버 메시지를 여러 줄로 보여야 하면 `RespMessage`(정리된 값) 규칙을 다시 정한다(Phase 46 인계 4).
2. 결제 진행 중 차단(PRD §5)은 엔진에 없다. 창을 열 때와 업데이트 버튼을 누를 때 화면 쪽에서 막는다.
3. 수동 업데이트의 재실행 모드: 사용자가 화면을 보고 있으므로 `relaunchInTray=false`를 제안한다. Phase 48에서 확정.
4. 로딩창 exe 창은 기능용 임시 디자인이다(Phase 49 — 앱 로딩창과 같은 디자인, 끊김 없는 전환).
5. CP1 L-3(로딩창 exe 강제 종료 실패라는 드문 경우)은 기록만 해 두었다. Phase 49에서 다시 판단한다.
6. 가짜 서버 `token-invalid`는 `api=`를 무시한다(②③④ 고정). ④만 거절하려면 E7처럼 ③ 뒤에 시나리오를 전환한다.
7. PRD §11 F1(.NET 4.8 자동 설치)은 추후 고려 사항이다.

---

# Phase 48 — 수동 업데이트 (업데이트 창 + 앱 로딩창)

**이 Phase가 끝나면**: 홈 화면 "최신 버전 업데이트" 버튼으로 업데이트 창을 열어 가짜 서버의 최신·지정·하향 버전으로 업데이트가 끝까지 되고,
그동안 앱 로딩창(A안)이 진행을 보여 준다. 자동 업데이트(기동 시 확인)·로딩창 exe 디자인 맞추기·완료 토스트는 Phase 49.

> **실수가 나기 쉬운 곳**: ① 창을 열 때 받은 토큰을 업데이트 버튼에서 다시 쓰는 것(10분 만료 — 버튼은 엔진을 **지정 버전**으로 돌려 엔진이 ①을 새로
> 발급, PRD §3.2 2번), ② 성공 판정을 `RespCode == "000"`으로 하는 것(Malformed에도 `000`이 담길 수 있다 — 반드시 `Kind`/`IsSuccess`, Phase 46 인계),
> ③ 게이트(`SetupScreenGate`) 등록·해제 짝이 어긋나 이후 모든 결제가 `E03`이 되는 것(실패·닫기·예외 경로 전부에서 해제 — `ShopSetupWindow`의
> 이중 해제 방지 패턴 참고), ④ `HandedOff`인데 UI 스레드가 아닌 곳에서 `Shutdown()`하거나, 실패인데 로딩창이 남는 것, ⑤ 서버 문자열(`progSummary`·
> `progDetail`·`respMessage`)의 길이·줄 수 때문에 창이 늘어나는 것(내역 영역만 스크롤, PRD §5.6), ⑥ 입력칸 검증이 화면(XAML)과
> ViewModel 둘로 갈라지는 것(검증은 ViewModel 한 곳 — `RtmsVersion.TryParseDisplay` 재사용).

## 착수 전 확정 사항 (2026-11-03 사용자 확정)

| # | 항목 | 확정 |
|---|---|---|
| D9 | 앱 로딩창 | **Phase 48에서 A안 그대로 완성**(카드 창 + 4단계 표시기 + 1.0초 맥박 + 진행 막대·%·MB / 흐르는 막대). Phase 49는 자동 업데이트 연결·로딩창 exe 맞추기·토스트 |
| D10 | 엔진 준비 실패 3종(`ExtractFailed`·`PendingWriteFailed`·`HandoffFailed`) 문구 | **공통 1개** — "업데이트를 준비하지 못했습니다.\n현재 버전으로 계속 사용할 수 있습니다. 잠시 후 다시 시도해 주세요."(Error), 원인은 로그만 |
| D11 | 수동 업데이트 재실행 모드 | **항상 일반(홈 화면)** — `relaunchInTray=false`. `--tray` 기동 앱이라도(트레이 아이콘으로 홈을 열어야 버튼을 누를 수 있다). 트레이 메뉴에 업데이트 항목 없음 |
| D12 | 업데이트 중 결제 요청 | **창이 열린 동안 거절** — `SetupScreenGate`에 등록, 창 열기 ~ 창 닫기 또는 앱 종료(로딩창 구간 포함). 응답코드 **`E03` 그대로**(새 코드 없음) |
| D13 | 현재와 같은 버전 입력(§9 #10) | **허용 안 함** — 버튼 끔 + 칸 아래 "현재 사용 중인 버전입니다." |
| D14 | 내역 3개 초과(§9 #9) | **"외 N개 버전" 한 줄** |
| D15 | 확인창 | **1개만**(상향·하향 공통, 하향은 첫 줄만 다름) — PRD §5.4-3 문구 |
| D16 | 업데이트 버튼 뒤 실패 | **로딩창 닫고 업데이트 창 복귀(입력값 유지) + Error 알림창**(PRD §7 문구) |
| D17 | 로딩창 취소(§9 #6) | **없음** |

시안(`mockups/update_ui_mockup.html` ①②·A안)은 2026-11-02에 확정 — 새 HTML 시안은 만들지 않고 실화면(`--update-gallery`)으로 수치를 정한다.

## 착수 전 전제 (코드 실측, 2026-11-03)

- **홈 버튼** — `HomeWindow.xaml:121` `UpdateVersionCommand` → `HomeViewModel.UpdateVersion()`이 `UpdateNotReadyMessage` 안내만. 이 상수는
  `AlertFixedPhraseSelfTest.cs:307`에도 등록돼 있다(함께 제거하고 새 고정 문구를 등록).
- **창 열기 패턴** — `HomeViewModel`은 `XxxRequested` 이벤트만 내고 `HomeWindow.xaml.cs`가 `Dispatcher.BeginInvoke(Input, …)` → 진행 중 거래면
  무시 → `ShowSetupDialog(new …Window { Owner = this })`(모달, `_openSetupDialog` 기록 — 트레이 메뉴의 잠금·종료 처리에 쓰임). 업데이트 창은
  **PRD §5.1대로 진행 중 거래면 Warning 안내**("결제 진행 중에는 업데이트할 수 없습니다.") — 설정 창들의 "조용히 무시"와 다르다.
- **게이트** — `App.SetupScreenGate.Register()/Unregister()`(`ShopSetupWindow.xaml.cs:68·77`), 결제 워커가 `IsSetupScreenOpen`이면 `E03`.
- **알림창** — `AlertDialog.Show(owner, text, "KFTCTaxCAP", AlertKind, AlertButtons)` → `AlertResult`. ViewModel은 `AlertRequested(AlertMessage)` 패턴
  (5차). 질문(예/아니오)을 ViewModel에서 묻는 기존 방식은 `ShopSetupViewModel`을 먼저 확인해 따른다.
- **창 틀** — `ShopSetupWindow.xaml`(머리 아이콘 상자 46 + 제목 + 부제 → 구분선 → 섹션 파란 막대 4×14 → 버튼 줄), `Themes/Layout.xaml`
  `Reader*` 키, 컴팩트 모드는 `App`이 화면 높이 ≤ 800이면 `Layout.Compact.xaml`·`Typography.Compact.xaml`로 바꿔 끼운다.
- **엔진** — "Phase 47 → 48 인계" 절. `UpdateEngine.CreateDefault().RunAsync(UpdateTarget.Specific(code), relaunchInTray:false, progress, ct)`.
  ①②는 `RtmsClient`를 직접(`RtmsEndpoint.Resolve(VanMode)` → `IssueTokenAsync` → `GetVersionAsync`). `VersionResponse`에 내림차순 정렬 메서드 있음.
- **가짜 서버** — `--port 18080 [--file zip] [--versions …] --start`, 토큰 만료는 `POST /__mock/expire-tokens`, 시나리오 `/__mock/scenario`.
- **관리자 권한** — 화면 캡처·클릭이 필요할 때만 `app.manifest`를 `asInvoker`로 낮추고 확인 즉시 되돌린다.

## 이 Phase에서 정하는 계약

**C6. 업데이트 창 ViewModel** — `ViewModels/Update/UpdateWindowViewModel`(WPF 타입 없음)

| 항목 | 내용 |
|---|---|
| 상태 | `Loading`(스켈레톤) / `Available`(새 버전 있음) / `UpToDate`(최신 — 하향 입력만 가능, 칸 비어 있음) / `Error`(①② 실패 — 제목 "버전 정보를 가져오지 못했습니다", 서버 응답 요약, "다시 시도") / `Updating`(로딩창 표시 중) |
| 표시 값 | 현재 `Ver x.y.z`, 최신 `Ver x.y.z`, 새 버전 개수, 내역 최근 3개(내림차순 — 버전·요약·상세 줄 목록·최신 배지·선택됨), 숨긴 개수(D14) |
| 입력 검증(한 곳) | 빈 값 / 형식 오류 / 최신 초과 / 현재와 같음 / 하향(경고, 허용) / 최신 / 그 밖 상향. 문구는 시안 스크립트 그대로: "버전 형식이 올바르지 않습니다. 예) 1.0.4 (부·수정 번호는 0~9)", "최신 버전(1.0.4)보다 높은 버전은 입력할 수 없습니다.", "현재 사용 중인 버전입니다.", "현재(1.0.1)보다 이전 버전입니다. 업데이트를 누르면 한 번 더 확인합니다.", "최신 버전(1.0.4)으로 업데이트합니다.", "Ver 1.0.3(으)로 업데이트합니다. 최신 버전은 1.0.4입니다." |
| 명령 | `Retry`, `SelectEntry(버전)`(입력칸 채움), `ResetToLatest`, `Update`, `Close` |
| 업데이트 순서 | 고유번호 빈 값 → Error 알림 + 중단(PRD §5.4-1) → 진행 중 거래 → Warning + 중단 → 확인창(D15) → `Updating` + 로딩창 표시 요청 → 엔진(지정 버전, `relaunchInTray=false`) → `HandedOff`면 앱 종료 요청 / 실패면 로딩창 닫기 요청 + 원래 상태 복귀 + Error 알림(PRD §7·D10) |
| 의존(생성자 주입) | 버전 조회(①②) 함수, 진행 중 거래 판정 `Func<bool>`, 키오스크 고유번호 읽기, 엔진 실행 함수 — 하네스가 가짜 서버로 운영 코드를 그대로 쓰되 앱 종료·로딩창만 바꿔 끼울 수 있게 |
| View에 알리는 것 | `AlertRequested`, 질문(예/아니오), 로딩창 열기/닫기, 앱 종료 요청 — 이벤트. ViewModel은 `Application`·`Window`를 모른다 |

**C7. 로딩창 ViewModel** — `ViewModels/Update/UpdateProgressViewModel`: 엔진 `UpdateStage`를 4단계로 묶는다 — `CheckingVersion` → 1 버전 확인,
`Downloading` → 2 내려받기(% · `x.x / y.y MB`, 전체를 모르면 흐르는 막대), `Verifying`·`Preparing`·`StartingInstall` → 3 설치(흐르는 막대), 4 다시 시작은
로딩창 exe 구간. 제목·부제(`Ver 1.0.1 → Ver 1.0.4 · 잠시 후 자동으로 다시 시작됩니다`)·막대 설명·아래 안내 문구는 시안 그대로. Phase 49가 자동 업데이트·
로딩창 exe에서 그대로 쓴다.

**C8. 오류 문구**(PRD §7) — `UpdateRunResultKind`·①② 결과 → 문구 매핑을 한 곳(`ViewModels/Update/UpdateMessages`)에 두고 `AlertFixedPhraseSelfTest`에 고정 문구로 등록.
`Rejected`는 `Outcome.RespMessage`(한 줄·200자로 정리된 값 — 여러 줄 규칙은 바꾸지 않음), `NetworkError`·`Timeout`은 초안 "서버에 연결하지 못했습니다.\n네트워크 상태를
확인한 뒤 다시 시도해 주세요."(PRD §7에는 "오류 + 다시 시도"만 있음 — P48-4 실화면에서 사용자 확인 후 PRD §7 기록).

## 이 Phase에서 손대지 않는 것

- 엔진·통신 계층(`Services/Update/`, `Protocol/Rtms/`) — 버그가 아니면 바꾸지 않는다. 바꿔야 하면 계약 C5를 먼저 고친다.
- 로딩창 exe(`src/KFTCTaxCAP.Updater/`) 디자인, 자동 업데이트, 완료 토스트(Phase 49). 트레이 메뉴. 결제 흐름(게이트 등록 외).

## 위험 · 미확정

| # | 항목 | 대응 |
|---|---|---|
| 1 | 컴팩트 화면(높이 768)에서 창이 넘침 | 내역 영역만 스크롤, 창 높이 = 작업 영역 안(PRD §5.6). 갤러리에 컴팩트 강제 옵션 |
| 2 | 로딩창 → 앱 종료 사이 깜빡임 | Phase 49에서 로딩창 exe와 맞춘다. 이번에는 "로딩창이 떠 있는 채로 앱 종료"까지 |
| 3 | `NetworkError`·`Timeout` 문구가 PRD에 없음 | C8 초안 → P48-4에서 사용자 확정 |
| 4 | 결제 알림창(Topmost)에 Warning 안내가 가릴 수 있음 | 결제 중에는 홈이 트레이로 내려가 버튼을 누르기 어렵다. PRD 확정대로 안내, E2E에서 관찰만 |

## 체크포인트

| 구간 | Task | 성격 |
|---|---|---|
| S1 → V1 | P48-1 → P48-2 → P48-3 | **에이전트 G**(새로) — ViewModel·View·홈 연결. Task마다 V1 |
| **V2 = CP1** | P48-1 ~ P48-3 | 계약 C6~C8·PRD §5·§7, 게이트 짝, 토큰 시점, 성공 판정 |
| 메인 + 사용자 | P48-4 | `--update-gallery` 실화면 확인(일반·컴팩트) → PRD §5.6 기록. 수정은 에이전트 G(SendMessage) |
| S1 → V1 | P48-5 | **에이전트 H**(새로) — 하네스 `--update-ui-test`, PRD 기대값 + C6 공개 API 요약만 |
| **V2 = CP2** | P48-4 ~ P48-5 + 전체 | 하네스 기대값 출처, CP1 지적 반영, 회귀(`--update-test`·`--rtms-test`) |
| V3 | P48-6 | 메인 + 사용자(UAC) — E2E, 문서, 보고 → **S4** |

## Task별 담당 · 모델

| Task | 담당 | 모델 | 맥락 | 넘겨줄 근거 |
|---|---|---|---|---|
| P48-1 ViewModel·문구 | `csharp-wpf-developer` = **에이전트 G** | Opus | S1 새로 | PRD §3.2·§5·§7, 이 문서 공통 규칙 + Phase 48 확정·계약 C6~C8 + P48-1, "Phase 47 → 48 인계" |
| P48-2 업데이트 창·로딩창 XAML·`--update-gallery` | 에이전트 G (이어서) | Opus | 이어서 | PRD §5.5·§5.6, 시안 html, `ShopSetupWindow.xaml`·`Themes/*`, P48-2 |
| P48-3 홈 연결·게이트·엔진 실행·종료 | 에이전트 G (이어서) | Opus | 이어서 | PRD §5.1·§5.4, P48-3 |
| CP1 | `checkpoint-reviewer` | Opus | S3 새로 | 중립 프롬프트: diff 범위, PRD §3.2·§5·§7, 이 문서 Phase 48 계약·CP1 항목 |
| P48-4 실화면 확정 | 메인 + 사용자, 수정은 에이전트 G | Opus | 이어서 | — |
| P48-5 하네스 | `csharp-wpf-developer` = **에이전트 H** | Opus | S1 새로 | PRD §3.2·§5·§7, P48-5, C6 **공개 API 요약**(메인 작성), 가짜 서버 제어 주소 |
| CP2 | `checkpoint-reviewer` | Opus | S3 새로 | 중립 프롬프트: diff 범위, PRD §5·§7, CP2 항목 |
| P48-6 E2E·마무리 | 메인 + 사용자(UAC) | Opus | — | — |

---

## P48-1. 업데이트 창·로딩창 ViewModel · 오류 문구 (에이전트 G)

| 파일(제안) | 내용 |
|---|---|
| `ViewModels/Update/UpdateWindowViewModel.cs` | 계약 C6. `[ObservableProperty]`/`[RelayCommand]`. 창 열기 = `LoadAsync`(①②, 재진입 막기), 결과 → 상태. 내역 = `VersionResponse` 내림차순 앞 3개, 숨긴 개수 |
| `ViewModels/Update/UpdateEntryViewModel.cs` | 버전·요약·상세 줄(`\r\n`/`\n` 분리, 빈 줄 제거)·최신·선택됨·접힘(더보기 — 기준 줄 수는 P48-2에서) |
| `ViewModels/Update/UpdateProgressViewModel.cs` | 계약 C7. 엔진 보고는 백그라운드 스레드에서 온다 — UI 스레드로 넘겨 갱신 |
| `ViewModels/Update/UpdateMessages.cs` | 계약 C8 + PRD §5.1·§5.4 고정 문구(결제 진행 중, 고유번호 없음, 확인창 상향·하향, 준비 실패 공통) |
| `ViewModels/HomeViewModel.cs` | `UpdateNotReadyMessage` 제거, `UpdateWindowRequested` 이벤트 |
| `Services/Diagnostics/AlertFixedPhraseSelfTest.cs` | 제거한 상수 빼고 새 고정 문구 등록(줄 폭 검증) |

**규칙**: ViewModel은 `System.Windows`를 참조하지 않는다(`ViewModels/Update` grep 0건). 성공 판정은 `Kind`. 토큰을 필드에 저장하지 않는다(①②는 지역 변수).
버전 비교·검증은 `RtmsVersion`만 쓴다.

**완료 조건**
- [ ] `dotnet build` 경고 증가 0
- [ ] 에이전트 자체 검사(임시 진입점·리플렉션, P48-5에서 하네스로 묶음): 입력 검증(빈·`1.0`·`1.10.0`·`1.0.5`(최신 1.0.4 초과)·`1.0.1`(현재)·`1.0.0`(하향)·`1.0.4`·`1.0.3`) 문구·버튼 활성, 내역 5개 → 3개 + 숨김 2, 오름차순 입력도 내림차순, 상세 줄 분리
- [ ] `AlertFixedPhraseSelfTest` 통과(새 문구 줄 폭 포함)

### Opus 확인 포인트 (P48-1, V1)
- 업데이트 순서가 C6 그대로인지(고유번호 → 거래 → 확인 → 엔진), 버튼 때 창 열 때 토큰을 쓰지 않는지.
- 실패 시 상태 복귀·입력값 유지, `Updating` 중 명령 재진입 막기.
- 진행률 보고가 UI 스레드로 넘어오는지.

## P48-2. 업데이트 창·로딩창 XAML · `--update-gallery` (에이전트 G, 이어서)

| 파일(제안) | 내용 |
|---|---|
| `Views/Update/UpdateWindow.xaml(.cs)` | PRD §5.5·§5.6·시안 ①②. `ShopSetupWindow`와 같은 틀(머리 아이콘 46·제목·부제 → 구분선 → 버전 칩 → 섹션 "업데이트 내역"(세로 타임라인, 카드 클릭 = 선택) → "외 N개 버전" → 섹션 "업데이트할 버전"(입력칸 + "최신 버전으로" + 칸 아래 안내 색: 정보 파랑 / 경고 주황 / 오류 빨강) → 버튼 줄 닫기·업데이트). 스켈레톤(은은한 반짝임), 최신·오류 상태. **내역 영역만 스크롤**, 창 높이는 작업 영역 안. 코드비하인드는 DWM·소유자·알림창 띄우기만 |
| `Views/Update/UpdateProgressWindow.xaml(.cs)` | A안: 흰 카드 + 1px 테두리 + 둥근 모서리 + 그림자(5·6차 카드 창 계열), 화면 중앙, Topmost, 작업표시줄 없음, 닫기 없음(Alt+F4 막기). 로고 줄, 제목·부제, 4단계 점·선(지난 단계 체크, 현재 단계 파란 맥박 1.0초), 진행 막대(% 채움 / 흐르는 막대), 막대 설명·`%`·MB, 아래 안내 |
| `Themes/Layout.xaml`·`Layout.Compact.xaml` | 새 수치는 `Update*` 키로(새 색이 필요하면 `Colors.xaml` 토큰 추가 — 임의 색 금지) |
| `App.xaml.cs` | `--update-gallery [compact]` — 업데이트 창 4상태(불러오는 중·새 버전(내역 5개 → 3 + 외 2)·최신·오류) + 로딩창 4단계(버전 확인·내려받기 42%·설치·다시 시작)를 가짜 데이터로 한꺼번에(서버 호출 없음). `compact`면 컴팩트 리소스 강제. 배포본 무시 |

**완료 조건**
- [ ] `dotnet build` 경고 증가 0, `--update-gallery`·`--update-gallery compact`가 뜬다(에이전트가 asInvoker로 낮춰 캡처 → **즉시 되돌림**, 캡처 경로 보고)
- [ ] 시안과 대조 보고(요소 빠짐 없음), 컴팩트에서 창이 화면을 넘지 않음

### Opus 확인 포인트 (P48-2, V1)
- 색·글꼴·버튼이 기존 토큰·스타일인지(XAML에 `#` 색 리터럴 grep), 컴팩트 키가 양쪽 사전에 다 있는지.
- 맥박·흐르는 막대가 창이 닫히면 멈추는지(Storyboard 누수).
- `app.manifest` 원복 확인(`git diff src/KFTCTaxCAP/app.manifest` 0줄).

## P48-3. 홈 연결 · 게이트 · 엔진 실행 · 앱 종료 (에이전트 G, 이어서)

- `HomeWindow.xaml.cs`: `UpdateWindowRequested` → 한 프레임 뒤 → 진행 중 거래면 Warning(PRD §5.1) → `ShowSetupDialog(new UpdateWindow { Owner = this })`(트레이 메뉴 잠금·
  종료 처리와 같은 경로). `ShutdownApp`의 설정창 분기에 업데이트 창 추가 — `Updating` 중이면 종료 확인을 띄우지 않고 무시.
- 게이트(D12): 업데이트 창 `Loaded`에서 `Register`, `Closed`에서 `Unregister`(한 번만). 로딩창 구간에는 업데이트 창이 닫히지 않은 채(숨김 가능) 이어지므로 등록이 유지된다.
  `HandedOff` 뒤 `Application.Current.Shutdown()`은 UI 스레드에서.
- 실패(D16): 로딩창 닫기 → 업데이트 창 다시 보이기 → Error 알림창(owner = 업데이트 창).

**완료 조건**
- [ ] 빌드, `grep -rn "UpdateNotReadyMessage" src` 0건
- [ ] 에이전트가 가짜 서버로 창을 열어(asInvoker 임시) 새 버전·`320`·text 오류·고유번호 빈 값 화면 캡처 보고 → 즉시 원복. 실제 설치(핸드오프)는 하지 않는다(P48-6)
- [ ] 창이 열린 동안 결제 요청(KioskSim 또는 `--pos-client-test`) → `E03`, 창을 닫은 뒤 → 정상 처리(로그로)

### Opus 확인 포인트 (P48-3, V1)
- 게이트 등록·해제 짝: 정상 닫기·실패 후 닫기·예외·앱 종료 모든 경로.
- `ShowSetupDialog` 재사용으로 설정창과 업데이트 창이 겹치지 않는지.

## CP1 확인 항목 (`checkpoint-reviewer`에 그대로 전달)

1. 빌드(일반 + `-p:KftcDistribution=true`), `AlertFixedPhraseSelfTest`·`--update-test self`·`--rtms-test self` 직접 재실행.
2. 계층: `ViewModels/Update` → `System.Windows` 0건, `Services/Update`·`Protocol/Rtms` → ViewModels·Views 0건.
3. PRD §5.3 입력 검증·§5.4 순서·§3.2 토큰 시점(버튼 때 새로 발급)이 코드와 같은지.
4. 성공 판정이 `Kind` 기반인지, 서버 문자열이 화면에 가는 곳.
5. 게이트 등록·해제 짝, 결제 진행 중 안내, `E03` 경로.
6. 실패 종류 → 문구(PRD §7·D10·C8) 빠짐 없음, 실패 뒤 상태 복귀.
7. 로딩창 단계 매핑(C7), 진행률 UI 스레드, 애니메이션 정리.
8. `--update-gallery` 배포본 무시, `app.manifest`가 `requireAdministrator`인지.

## V1 기록 (P48-1 ~ P48-3, 2026-11-03)

- **P48-1**: 에이전트 G(Opus)가 `ViewModels/Update/` 4개 파일을 만들고 자체 검사 73건을 통과했다(조사 수정 뒤 75건). 메인은 diff 전체를 읽고 스크래치 빌드(경고 0) 후 32비트 리플렉션으로 `AlertFixedPhraseSelfTest.RunAll`을 돌려 True를 확인했다. 지적한 것은 상향 확인창 조사(`Ver 1.0.4으로`)로, 끝자리에 따라 조사를 고르는 `EuroParticle`로 고쳤다. 상세 줄의 서버 머리표 `- `는 떼고 글머리 점은 View가 그린다(메인 판단).
- **P48-2**: 업데이트 창·로딩창 XAML, `--update-gallery [compact]`. 메인이 캡처 3장을 시안과 대조했다. `app.manifest` diff 0줄, 새 XAML 색 리터럴 0건, 닫기 막기·애니메이션 정리를 확인했다. 시안과 다른 6가지(흰 카드 틀·폭 640/580, 안내 파랑, 입력칸 44, 자리표시 없음, 오류 테두리 → 바깥 빛, 4단계 막대 설명 새 문구)는 P48-4에서 확정한다. 높이 768 화면 스크롤은 미확인.
- **P48-3**: 홈 연결, 게이트, 로딩창 연결, 종료. 에이전트가 실화면으로 확인한 것: 창이 열린 동안·로딩창 중 999999 → `E03`, 닫은 뒤 `E07`. `Application.Shutdown` 중에는 `Closing` 취소가 무시됐다(순수 WPF 재현). 메인 확인: 루트 빌드 경고 0, `UpdateNotReadyMessage` 0건, manifest 0줄. 메인이 남긴 지적은 아래 CP1 표의 M-2.

## CP1 결과 (2026-11-03, `checkpoint-reviewer` 독립 검증)

판정: **조건부 통과**(H 0 · M 1 · L 4). 리뷰어가 일반·배포 빌드(경고 0), `AlertFixedPhraseSelfTest`, `RtmsProtocolSelfTest` 122, `RtmsServiceSelfTest` 53, `UpdateTestScenarios.RunSelf` 94를 직접 재실행했다. ViewModel 독립 검사(가짜 의존성 주입)도 모두 기대대로였다.

| # | 지적 | 조치 |
|---|---|---|
| M-1 | 업데이트 창이 열려 있으면 트레이 메뉴가 `Idle`이라 결제 화면 등이 잠기지 않음 | **사용자 결정**: 설정 창과 같게 "업데이트 중" 표시와 같은 항목 잠금 → 에이전트 G |
| M-2(메인) | 핸드오프 뒤 `Shutdown`으로 업데이트 창이 닫히며 게이트가 `OnExit`의 `PosServer.Stop`보다 먼저 풀림 | 핸드오프 성공 뒤에는 `Closed`에서 해제하지 않음 → 에이전트 G |
| L-1 | `CreateDefault` 예외(앱 버전을 4자리로 못 바꿈)를 잡지 않아 앱 종료 | 잡아서 ERROR 로그 + D10 문구 |
| L-2 | 응답코드 표시에 `Consolas` 글꼴 리터럴 | P48-4에서 사용자 결정 |
| L-3 | `progSummary`·상세 줄을 정리하지 않음, 주석과 동작 불일치 | 제어 문자 정리·길이 상한, 줄 수는 P48-4 |
| L-4 | 진행률 보고 빈도 제한 없음 | 100ms 또는 % 변화 때만 반영, 마지막 값은 항상 |
| (결정) | 로딩창 용량 표시 | **사용자 결정**: 1MB 미만은 KB |
## P48-4. 실화면 확정 (메인 + 사용자)

메인이 `asInvoker`로 낮춰 `--update-gallery`·`--update-gallery compact`를 띄워 캡처 → 사용자 확인 → 수정(에이전트 G) 반복 → 확정 수치·문구를
**PRD §5.6 표**(일반·컴팩트)와 §7(네트워크 오류 문구)에 기록 → `app.manifest` 원복.

**실행 기록(2026-11-03)**: CP1 수정은 에이전트 G가 했다. 트레이 메뉴 `UpdateOpen`("업데이트 중", 리더기·가맹점·결제 잠금), KB/MB 표시, `CreateDefault` 예외 처리, 서버 문자열 정리, 진행률 빈도 제한(1만 건 보고 → 103건만 반영), 핸드오프 뒤 게이트 유지를 넣었다. 자체 검사 97건이 통과했고, 메인이 diff를 읽어 확인했다.

실화면 1차: 사용자가 일반 갤러리를 보고 첫 화면을 최신 중심으로 줄이자고 했다. 메인이 가맹점 설정 창을 띄워 대조해 보니 섹션 하위 카드와 버튼 줄이 달랐다.
- 시안 `mockups/update_window_first_screen.html`(A/B, 새 버전 5개 예시, 전체 내역 창)으로 다시 정했다. 결과는 **가맹점 설정과 같은 틀 + A안 + 전체 내역 창(카드 선택 → "Ver x 선택")**, 응답코드 글꼴은 기존 글꼴, 요약은 줄바꿈, 오류 문구 2개 확정이다.
- 에이전트 G가 다시 구현했다. `Themes/Update.xaml`, `UpdateHistoryViewModel`·`UpdateHistoryWindow`를 새로 만들었고 자체 검사 108건이 통과했다.

실화면 2차: 일반 모드를 확정했다(시안과 다른 세부 포함). 사용자가 해상도를 **1024×768**(작업 영역 720)로 바꿔 인자 없이 띄웠더니 컴팩트가 자동으로 선택됐다. 모든 창이 작업 영역 안에 들어오고 전체 내역 창은 내역만 스크롤되는 것을 확인해 확정했다. PRD §5.6 표에 기록했다. 실화면용 asInvoker 빌드는 스크래치 폴더에만 했고, `app.manifest` 원복(git diff 0)을 매번 확인했다.
## P48-5. 하네스 `--update-ui-test self|mock [포트]` (에이전트 H)

운영 ViewModel을 그대로 쓰고, 로딩창·앱 종료·알림창 응답(예/아니오)만 바꿔 끼운다. 엔진은 운영 엔진 + **핸드오프 기록만**(`RecordedOnly`, Phase 47 하네스 방식).
기대값은 PRD에서(구현을 보고 맞추지 않음).

| # | 시나리오 | 기대 |
|---|---|---|
| 1 | self — 입력 검증, 내역 정렬·3개·숨김 수, 상세 줄 | PRD §5.2·§5.3·C6 문구 |
| 2 | normal(0102~0104), 창 열기 | `Available`, 최신 1.0.4, 내역 3개 내림차순, 입력 기본값 1.0.4, 요청 ①② |
| 3 | 최신으로 업데이트(확인 예) | 엔진 지정 0104, **①이 새로 발급**(요청 기록 ①② / ①③), `relaunchInTray=false`, 핸드오프 기록, 앱 종료 요청 1회 |
| 4 | 지정 1.0.2 / 하향 1.0.0(서버 표에 0100 추가) | 확인창 문구 상향·하향 구분, ③ `prog_ver_code` 0102·0100 |
| 5 | 확인창 아니오 | 엔진 호출 0, 상태 그대로 |
| 6 | 토큰 만료 — 창 연 뒤 `/__mock/expire-tokens` → 업데이트 | 새 토큰으로 ③ 성공 |
| 7 | `download-320` | 실패, 로딩창 닫기, `Available` 복귀·입력값 유지, Error "프로그램 버전 정보 없음" |
| 8 | ① `token-text-error`(창 열기) | `Error` 상태, "서버 응답을 해석할 수 없습니다" |
| 9 | `hash-mismatch` | "내려받은 파일이 올바르지 않습니다" |
| 10 | 연결 거부 / `delay` | `Error` 상태 → 시나리오 normal로 바꾼 뒤 다시 시도 → `Available` |
| 11 | 고유번호 빈 값(주입) | Error 고유번호 문구, ③ 요청 0건 |
| 12 | 진행 중 거래(주입 true) | Warning, 엔진 호출 0 |
| 13 | 최신 = 현재(`--versions` 현재만) | `UpToDate`, 입력 비어 있음·버튼 꺼짐 |
| 14 | 핸드오프 실패(주입) | 준비 실패 공통 문구(D10) |

**완료 조건**: `self`·`mock` 전부 통과, 실행 뒤 `UPDATE` 레지스트리 값·`update\` 폴더 정리.

## CP2 확인 항목 (`checkpoint-reviewer`에 그대로 전달)

1. 하네스 기대값이 PRD·이 문서 C6·D10~D16에서 왔는지, 운영 코드 경로를 쓰는지.
2. CP1 지적 반영 확인.
3. 회귀: `--update-test self|mock`, `--rtms-test self|mock`, `AlertFixedPhraseSelfTest` 직접 재실행.
4. PRD §5.6 기록이 실화면 결과와 맞는지.

## CP2 결과 (2026-11-03, `checkpoint-reviewer` 독립 검증)

판정: **조건부 통과**(H 0 · M 1 · L 6). 리뷰어가 직접 재실행한 것:
- 빌드: 일반(`--no-incremental`)·배포·RtmsMock 모두 경고 0.
- 하네스·자체 검사: `AlertFixedPhraseSelfTest`, `--rtms-test self` 122/53, `--update-test self` 94, `--update-ui-test self` 102, `--rtms-test mock` 101, `--update-test mock` 113, `--update-ui-test mock` 68 — 모두 통과.

| # | 지적 | 조치 |
|---|---|---|
| M-1 | PRD §5.5·§5.6에 예전 "세로 타임라인·더보기" 행이 남아 A안과 충돌 | 메인이 PRD를 정리했다(대체 표시) |
| L-1 | CP1 수정 3건(문자열 정리·빈도 제한·KB/MB)이 저장된 하네스에 없음 | 에이전트 H — **진행 중 중단** |
| L-2 | 운영 기본 팩토리 경로(`CreateDefault`·`DefaultQueryVersionAsync` 등)는 하네스가 안 탐 | P48-6 E2E M1~M4에서 확인 |
| L-3 | 최신 > 현재인데 `updateList`가 비었거나 최신 항목이 없을 때 화면이 어색함 | **사용자 결정**: 응답 형식 오류(Malformed)로 막고, 수동·자동 모두 적용(PRD §3.3 "내역 일관성"). 판정은 `RtmsClient.GetVersionAsync` 한 곳 → 에이전트 G — **진행 중 중단** |
| L-4 | 1,048,575바이트가 "1024 KB"로 보임 | 반올림 뒤 1024 이상이면 MB → 에이전트 G — **진행 중 중단** |
| L-5 | `NoNewerVersion` 문구가 줄 폭 검사에 없음 | 등록 → 에이전트 G — **진행 중 중단** |
| L-6 | PRD 문구(입력 오류 빨간 테두리), S1 빈 입력 안내 미검사 | PRD는 메인이 정리했다. 하네스는 에이전트 H — **진행 중 중단** |

**중단 지점(2026-11-03, 사용자 요청으로 잠시 멈춤)** — 두 에이전트 모두 작업 도중 멈췄으므로 이어서 할 때 상태부터 확인한다.
- **에이전트 G(L-3·L-4·L-5)**: `RtmsClient.cs`, `RtmsServiceSelfTest.cs`, `UpdateProgressViewModel`, `UpdateMessages`, `AlertFixedPhraseSelfTest` 등을 고친 상태이고, 회귀 실행 직전에 멈췄다. 임시 검사 파일 `src/KFTCTaxCAP/Services/Diagnostics/TempUpdateWindowSelfCheck.cs`가 남아 있다 — **커밋 전에 지운다**.
- **에이전트 H(L-1·L-6·L-3 시나리오)**: `UpdateUiTestScenarios.cs`, `UpdateTestScenarios.cs`(Phase 47 시나리오 추가 중), `RtmsMock`(시나리오 추가) 상태에서 멈췄다.
- 정리 확인: 가짜 서버 프로세스 0, `UPDATE` 키 없음, 테스트 임시 폴더 없음.
- **재개(2026-11-04)**: 두 에이전트가 마무리했다. G는 판정 `RtmsClient.cs:114/135`, `RtmsServiceSelfTest` 59, 임시 파일 삭제. H는 하네스 S11~S13·#15·#17, 가짜 서버 시나리오 `version-list-empty`·`version-list-missing-latest`. 메인 V1: diff를 읽고, 일반(`--no-incremental`)·배포·RtmsMock·루트 빌드 경고 0, 가짜 서버로 `--update-ui-test self|mock`·`--update-test self|mock`·`--rtms-test mock`·SelfTest 3종 직접 재실행 전부 통과.
- ~~재개 순서~~:
  1. 두 에이전트를 SendMessage로 이어서 마무리시킨다(같은 에이전트 — 맥락 유지).
  2. 메인 V1: diff를 읽고, 빌드하고, 하네스 전체를 재실행한다.
  3. P48-6 E2E.
## P48-6. E2E · 마무리 (메인 + 사용자, V3)

**준비**: `make_installer.ps1 -Dev -Version 1.0.2`(새 코드를 넣은 개발용 1.0.2 재설치), `-Dev -Version 1.0.3 -UpdatePackage`,
`-Dev -Version 1.0.1 -UpdatePackage`(하향용). 가짜 서버 버전 표 0101·0103 + 파일(`POST /__mock/file`로 버전마다 교체), `RTMS_BASE_URL` 기록.

| # | 흐름 | 사용자 | 판정 |
|---|---|---|---|
| M1 | 새 코드 1.0.2 설치 → 홈 → 업데이트 창 | UAC·관찰 | 새 버전 상태, 내역, 기본값 최신 |
| M2 | 최신(1.0.3)으로 업데이트 | 예 클릭·관찰 | 로딩창 단계 진행 → 로딩창 exe → 1.0.3 홈 화면, ④ |
| M3 | 1.0.3에서 하향 1.0.1(지정) | 입력·예 | 하향 확인 문구, 1.0.1로 재실행, ④ `0101` |
| M4 | 창 열고 10분 경과(또는 `expire-tokens`) 뒤 업데이트 | 대기·클릭 | 새 토큰으로 진행 |
| M5 | 결제 중 차단 / 창 열린 동안 결제 → `E03` / 고유번호 빈 값 / `320` / text 오류 | 클릭 | PRD §7 문구 그대로 |
| M6 | `--tray` 기동 → 트레이로 홈 열기 → 업데이트 | 조작 | 새 버전이 **홈 화면**으로 뜸(D11) |

**마무리**: ROADMAP Phase 48 체크·상태, 이 문서 검증 기록, PRD §5.6·§7 반영, "Phase 48 → 49 인계"(로딩창 ViewModel·창 공개 API, 갤러리, 남은 미확정) →
사용자 보고 → 확인 후 커밋 → **S4**.

**실행 결과(2026-11-04, V3 — 메인 직접, 사용자는 클릭·UAC·관찰)**

관리자 권한 앱이라 메인의 화면 도구로는 창을 찾거나 클릭할 수 없다(UIPI — 창 목록에도 안 잡힘). 화면 캡처는 된다. 그래서 클릭은 사용자가 했고, 메인은 캡처·앱 로그·가짜 서버 요청 기록·결제 탐침(999999)·설치 버전으로 판정했다.

준비:
- `make_installer.ps1 -Dev -Version 1.0.2`(새 코드), `-Dev -Version 1.0.3 -UpdatePackage`, `-Dev -Version 1.0.1 -UpdatePackage`.
- 가짜 서버 `--file <zip> --start` + `/__mock/versions?set=…`, `RTMS_BASE_URL` 기록.

| # | 결과 | 근거 |
|---|---|---|
| M1 | ✅ | 1.0.2(`cbab00a-dirty`) `/SILENT` 설치 종료 코드 0. 업데이트 창 "Ver 1.0.2 → Ver 1.0.3", 요청 ①②. **창이 열린 동안 999999 → `E03`**(열기 전 `E07`) |
| M5 | ✅ | `download-320` → Error 알림 "프로그램 버전 정보 없음", 창 복귀·입력 1.0.3 유지, 버튼마다 ①③(사용자가 두 번 눌러 알림 두 번). `token-text-error` → 오류 상태 "서버 응답을 해석할 수 없습니다.", normal로 바꾼 뒤 다시 시도 → 새 버전 상태 |
| M4 | ✅ | 창을 연 뒤 `/__mock/expire-tokens`(4개) → 업데이트 → 새 ①로 ③ 성공 |
| M2 | ✅ 약 10초 | 1.0.2 → 1.0.3. 요청 ①③ / (새 앱) ①④ `prog_ver_code=0103`·`pos_uniqure_no` 11자리. 대기 삭제, `update\`·`%TEMP%` 정리, 새 앱 홈 화면 |
| M3 | ✅ | 가짜 서버를 0101 zip으로 다시 띄움(제어 주소 업로드는 가짜 서버 본문 상한 16MB < zip 22.9MB라 끊김 — 테스트 도구 한계). 최신 상태 창 → 1.0.1 입력 → 주황 하향 경고 → 하향 확인창 문구(PRD §5.4-3) → 1.0.1 재실행, ①③(0101)/①④(0101) |
| M6 | ✅(1건 인계) | 1.0.1 `--tray` 기동("트레이로 시작") → 트레이 아이콘으로 홈 → 업데이트 창(이전 버전 한 줄 행 1.0.2 보임). **트레이 메뉴 "● 업데이트 중" + 리더기·가맹점·결제 잠금**(CP1 M-1). 업데이트 → 로딩창 exe `mode=normal`, "앱 재실행 (인자 없음)" → 1.0.3, ④ 성공. **단, 새 홈 창이 VS Code·가짜 서버 창 뒤에 떠서 보이지 않았다**(IsWindowVisible=true, 최소화 아님, 화면 가운데 — 활성화되지 않음). 사용자 결정: Phase 49에서 고친다 |

| M7 전체 내역 창(사용자 요청으로 추가) | ✅ | 설치된 1.0.3, 가짜 서버 버전 표 0104~0108(새 버전 5개). 업데이트 창: 1.0.8 카드 + 이전 1.0.7·1.0.6 한 줄 + "외 2개 버전 · 전체 내역 보기 (총 5개) ›". 전체 내역 창: "Ver 1.0.3 이후 새 버전 5개 · 최신이 위", 카드 5개, 1.0.4 선택 → "Ver 1.0.4 선택" → 입력칸 1.0.4, 안내 "Ver 1.0.4로 업데이트합니다. 최신 버전은 1.0.8입니다."(조사 확인). 다시 열어 1.0.6 선택 후 닫기 → 입력 1.0.4 그대로. 요청은 ①②뿐(③ 없음) |

정리: 가짜 서버 종료, `UPDATE` 키 삭제. 설치본은 개발용 1.0.3(실행 중)으로 둔다. 솔루션 빌드 경고 0, 의존 방향 grep 0건(Protocol/Rtms·Services/Update·ViewModels/Update), `UpdateNotReadyMessage` 0건, manifest diff 0.

미확인:
- 결제 진행 중 Warning을 실제 진행 중 거래로 보지 못했다(하네스·코드로만).
- 고유번호 빈 값은 P48-3 실화면·하네스로 대신했다.
- 핸드오프 뒤 게이트 유지(CP1 M-2)는 코드·로그로만 봤다. `Shutdown` 직전 틈에 결제를 넣어 보는 실측은 하지 않았다.
- Win7·실서버(Phase 50).

## Phase 48 → 49 인계

**Phase 49가 쓸 공개 API** (`KFTCTaxCAP.ViewModels.Update` / `Views.Update`)
- `UpdateProgressViewModel(current, target?, SynchronizationContext?)`: `ProgressSink`(엔진 `IProgress<UpdateProgress>`, 100ms·% 변화 때만 UI 반영), `EnterRestartStage()`, 4단계·막대·KB/MB 표시.
- `UpdateProgressWindow(vm)`(A안, Topmost, 닫기 없음, `CloseFromCode()`) — 자동 업데이트 "버전 확인" 단계에서도 그대로 쓴다. 진입은 `CheckingVersion` 보고로 1단계, 제목은 목표를 모르면 확인 중 문구.
- `--update-gallery [compact]`: 로딩창 4단계 포함.
- ② 내역 일관성 판정은 `RtmsClient.GetVersionAsync`에 있다. 자동 업데이트도 이 판정을 그대로 탄다(Malformed → 건너뛰고 정상 기동).

**Phase 49에 넘기는 일**
1. **업데이트 뒤 새 앱 홈 창이 맨 앞으로 오지 않음**(M6). 로딩창 exe가 닫기 전에 `AllowSetForegroundWindow(새 PID)`를 하거나, 새 앱이 업데이트 직후 기동(`INSTALL_RESULT`가 있을 때)이면 홈 창을 활성화한다. 로딩창 → 로딩창 exe → 새 앱 전환 작업과 함께 본다.
2. 핸드오프 성공 뒤 `Application.Shutdown`이 앱 로딩창을 닫으므로, 로딩창 exe 창이 같은 자리에서 이어받아야 한다(P48-3 관찰 — 로딩창이 프로세스 종료보다 약 90ms 먼저 사라짐).
3. 완료 토스트(수동·자동 공통, 트레이 기동 생략 — PRD §5.6).
4. 가짜 서버 `/__mock/file` 업로드 상한 16MB(실제 zip 22.9MB) — E2E는 `--file`로 다시 띄워야 한다. 필요하면 상한을 올린다(테스트 도구).

**E2E 뒤 수정(2026-11-04)**: 사용자가 이전 버전 줄이 누를 때마다 펼침이 토글돼 어색하다고 지적했다(1.0.7 → 1.0.6 → 1.0.7을 누르면 1.0.7이 접힘). 사용자 결정은 **"선택한 줄만 펼침"**이다. 에이전트 G가 `UpdateEntryViewModel.IsExpanded = IsSelected`로 바꾸고 토글 명령을 없앴다. 선택은 `Validate` 한 곳에서 정한다. 하네스 S4를 6단계 규칙으로 다시 썼고, `--update-ui-test self`·`mock`이 통과했다. 메인은 diff를 읽고 `self`를 재실행해 통과를 확인했다. 사용자가 갤러리(asInvoker 임시 빌드, manifest 원복 확인)에서 직접 눌러 확인했다. PRD §5.6 "업데이트 내역 배치" 행에 기록했다.

---

# Phase 49 — 자동 업데이트 + 로딩창 디자인

**이 Phase가 끝나면**: 가맹점 설정 자동 업데이트가 ON이면 앱이 실행될 때(결제 서버를 열기 전) 새 버전을 확인해 스스로 최신으로 업데이트하고,
그동안 **앱 로딩창 → 로딩창 exe → 새 앱**이 한 창처럼 끊김 없이 이어진다. 새 버전이 처음 뜨면 화면 오른쪽 아래에 업데이트 결과 알림(성공·실패)이
수동·자동 공통으로 뜬다. 홈 화면으로 뜨는 경우 홈 창이 맨 앞에 온다.

> **실수가 나기 쉬운 곳**: ① `OnStartup`은 동기 함수다 — 확인을 기다리는 동안 UI 스레드를 막으면 1초 로딩창이 그려지지 않고, 창이 하나도 없는 채
> 로딩창을 닫으면 `ShutdownMode=OnLastWindowClose`가 앱을 끝낸다(확인 동안은 명시 종료 모드로 두고 2단계에서 되돌린다). ② 결제 소켓 서버·
> ④ 보고기를 **확인이 끝난 뒤에** 시작하는 것(지금은 `OnStartup` 안에서 바로 시작). ③ `INSTALL_RESULT`는 ④ 보고기가 읽고 지운다 — 확인 생략 판정과 결과
> 알림 판정은 **보고기 시작 전에** 읽어 둔 값을 쓴다. ④ 5초 시간 제한이 수동 업데이트 창·③·④로 번지는 것(자동 기동 확인 전용 클라이언트만).
> ⑤ 앱은 **자기 설치 폴더의** 로딩창 exe를 복사해 쓰므로 앱과 로딩창 exe는 늘 같은 버전이다(새 인자는 같은 버전끼리만 오간다). 버전이 갈리는 곳은
> "로딩창 exe → 다시 띄운 앱" 하나다 — 옛 로딩창 exe(Phase 47판)가 띄운 새 앱(환경 변수 없음)도, 새 로딩창 exe가 띄운 옛 앱(하향, 준비 신호 없음)도 동작해야 한다.

## 착수 전 확정 사항 (2026-11-04 사용자 확정, PRD 반영 완료)

| # | 항목 | 확정 |
|---|---|---|
| D18 | 대상 기동(§6.1) | 실행할 때마다 한 번 — **인자 없는 기동·`--tray`만**. 진단 인자 기동 제외(배포본은 인자 무시 → 항상 대상). OFF면 확인 안 함(INFO 한 줄) |
| D19 | 업데이트 직후 재기동(§9 #5) | **생략** — 기동 때 `INSTALL_RESULT`가 있으면 그 기동만 확인 안 함 |
| D20 | ①② 대기(§6.3) | **각 요청 전체 5초**(자동 기동 확인 전용). 수동 창·③·④는 그대로 |
| D21 | 확인 로딩창(§6.4·§9 #8) | **1초**가 넘으면 1단계 "버전 확인"으로 띄움, **트레이 기동도 같음** |
| D22 | 자동 업데이트 재실행 모드 | 원래 모드 — 직접 실행이면 홈 화면, `--tray`면 트레이 |
| D23 | 홈 창 앞으로(Phase 48 M6) | **두 쪽 모두** — 로딩창 exe가 `AllowSetForegroundWindow`, 새 앱이 업데이트 직후 기동이면 홈 창 활성화 |
| D24 | 결과 알림(PRD §5.6) | 홈 화면 토스트 대신 **화면 오른쪽 아래 앱 자체 카드 창**(Topmost, 포커스 안 뺏음), **5초 뒤 사라짐·누르면 닫힘**, 수동·자동·홈·트레이 **모두 같은 알림·같은 문구**. 성공 "업데이트 완료 / Ver x.y.z로 업데이트했습니다"(녹색 체크), **설치 실패(롤백)도 같은 자리**에 "업데이트에 실패했습니다 / Ver x.y.z으로 계속 사용합니다"(빨간 아이콘) |
| D25 | 로딩창 exe 글꼴·컴팩트 | Pretendard 3개(Regular·Bold·Medium) **exe 내부 리소스**, 컴팩트는 맑은 고딕 + 컴팩트 수치, **컴팩트 여부는 앱이 인자로 넘김** |

## 착수 전 전제 (코드 실측, 2026-11-04)

- **기동 순서** — `App.OnStartup`(`App.xaml.cs:110~811`): 단일 인스턴스 가드 → 로그 → 설정 로그(`ShopSettings.AutoUpdate`를 이미 읽음, `:201`) → DLL 스모크·스키마 →
  컴팩트 판정·리소스 병합(`:225~256`) → 리더기 포트 열기 → 결제 조립 → **`PosServer.Start()`(`:292`)** → ④ 보고기 `Start()`(`:297~301`, 인자 없음·`--update-apply`만) →
  창 분기(트레이면 `HomeWindow.StartHiddenInTray()`, 아니면 `StartupUri`).
- **엔진** — `UpdateEngine` 생성자에 클라이언트 팩토리가 있다(`UpdateEngine.cs:200~215`). `RtmsClient(baseUrl, requestTimeout, noProgressTimeout, max)`의
  `requestTimeout`은 ①②④에만 쓰이고 ③은 무진행 시간을 쓴다(`RtmsClient.cs:243`) → **5초 클라이언트로 엔진 `Latest`를 돌리면** ①→②→③이 같은 토큰으로 이어지고 ③은 영향이 없다.
  새 버전 없음은 `NoNewerVersion`, 내역 불일치는 `Malformed`(Phase 48 인계).
- **로딩창** — `UpdateProgressViewModel(current, target?, …)`: 목표가 없으면 확인 중 제목, `CheckingVersion` 뒤 보고에 `TargetVerCode`가 오면 목표를 정한다(`:171`).
  `UpdateProgressWindow`는 `CloseFromCode()`로만 닫힌다.
- **로딩창 exe** — `src/KFTCTaxCAP.Updater/`(외부 참조·리소스 없음, 창은 기능용 440×180 맑은 고딕). 인자는 `UpdaterHandoff.cs:182`가 만든다(계약 C2).
  새 앱 Mutex가 생기면 바로 닫힌다(`UpdaterFlow.cs:368`). Mutex는 새 앱 `OnStartup` 맨 앞에서 생기므로 **홈 창이 뜨기 전에 로딩창 exe가 사라진다**(빈 틈).
- **설치 결과** — `UpdatePendingStore.ReadInstallResult()`. ④ 보고기가 기동 때 로그로 옮기고 지운다(`UpdateConfirmReporter.cs:162~171`).
- **홈 창** — `ShowFromExternalRequest()`(=`RestoreFromTray`), 트레이 기동 `StartHiddenInTray()`. `App`에 `AllowSetForegroundWindow` P/Invoke가 이미 있다(`:106`).

## 이 Phase에서 정하는 계약

**C9. 기동 2단계** — `App.OnStartup`을 둘로 나눈다.
1. 1단계(지금 그대로): 가드 → 로그 → 설정 → 스모크 → 리소스 병합 → 리더기 포트 → 결제 조립까지. **결제 서버·④ 보고기·창 분기는 하지 않는다.**
2. 자동 업데이트 확인(대상 기동일 때만, D18·D19) — UI 스레드를 막지 않고 비동기로. 확인 동안 `ShutdownMode=OnExplicitShutdown`.
   - 확인 시작 1초 뒤에도 끝나지 않았으면 로딩창(1단계 "버전 확인", 목표 없음)을 띄운다(D21).
   - 결과가 `HandedOff` → 앱 종료(UI 스레드, `OnExit` 정리 경로 — 결제 서버는 열리지 않은 상태).
   - 그 밖(`NoNewerVersion`·`NoKioskId`·실패 전부) → 로딩창이 있으면 닫고 **2단계로**. 알림창 없음, 로그만(PRD §6.3·§7: 고유번호 빈 값 WARN, 그 밖 ERROR, 최신 INFO).
3. 2단계: `ShutdownMode` 원래대로 → `PosServer.Start()` → ④ 보고기 → 창 분기 → (D23·D24) 업데이트 직후면 홈 활성화·결과 알림.
- 비대상 기동(진단 인자·OFF·`INSTALL_RESULT` 있음)은 1단계 → 곧바로 2단계(지금과 같은 동작).
- 로그(`LogCategory.Update`): 확인 시작(대상 여부·생략 사유), 결과, 걸린 시간, 로딩창 표시 여부.

**C10. 자동 업데이트 확인 서비스** — `Services/Update/AutoUpdateCheck`(WPF 없음, 이름은 제안)
- 입력: 자동 업데이트 ON 여부, 기동 종류(대상/비대상), `INSTALL_RESULT` 유무, 재실행 모드(`--tray` 여부).
- 실행: `UpdateEngine`을 **요청 전체 5초 클라이언트**(D20)로 만들어 `RunAsync(UpdateTarget.Latest, relaunchInTray: --tray 여부, progress, ct)`.
- 결과: 생략(사유) / 최신(`NoNewerVersion`) / 핸드오프 / 실패(종류·메시지). 하네스가 엔진·시계를 바꿔 끼울 수 있게 생성자로 주입한다.
- 1초 판정은 이 서비스가 한다(결과 대기 + 타이머). 하네스가 "로딩창 표시 요청 여부"를 검사할 수 있게 표시·닫기 요청을 콜백/이벤트로 낸다.

**C11. 업데이트 결과 알림** — 판정 `Services/Update/UpdateResultNotice`(WPF 없음) + `ViewModels/Update/UpdateResultNoticeViewModel` + `Views/Update/UpdateResultNoticeWindow`
- 판정(기동 때, ④ 보고기 시작 **전에** 읽은 값으로): `INSTALL_RESULT`가 있고
  - 종료 코드 `0` **그리고** 실행 버전 = 목표 → **성공**("업데이트 완료" / "Ver {실행 버전}로 업데이트했습니다" — 조사는 `EuroParticle` 규칙)
  - 그 밖(종료 코드 ≠ 0·`TIMEOUT`·`START_FAILED`·버전 불일치) → **실패**("업데이트에 실패했습니다" / "Ver {실행 버전}으로 계속 사용합니다")
  - `INSTALL_RESULT` 없음·형식 오류 → 알림 없음(형식 오류는 보고기가 이미 WARN).
- 창: 작업 영역 **오른쪽 아래 모서리**(여백은 실화면에서 확정), 흰 카드·1px 테두리·그림자(5·6차), 아이콘(성공 `AlertSuccessFg` 체크 / 실패 `AlertErrorFg`), 제목 + 본문 한 줄.
  `Topmost`, `ShowActivated=False`, 작업표시줄 없음, **5초 뒤 페이드로 닫힘, 클릭하면 바로 닫힘**. 홈·트레이 모두 같은 창. 문구는 `UpdateMessages`에 두고 `AlertFixedPhraseSelfTest`에 등록한다.
- 홈 창과 동시에 뜨므로 알림 창이 홈 창의 포커스를 가져가지 않아야 한다.

**C12. 로딩창 exe 실행 인자 추가**(C2 확장 — 전부 **선택**, 없으면 지금 동작)
```
… --current <4자리>        현재(옛) 버전 — 부제 "Ver 1.0.3 → Ver 1.0.4 · …"용. 없으면 부제에서 현재 쪽 생략
  --compact                 앱이 컴팩트 리소스로 떠 있었음(D25). 없으면 일반
```
- ~~`--app-ready <이벤트 이름>`~~ — **두지 않는다**(P49-3 V1, 2026-11-04): 이벤트 이름은 로딩창 exe가 자기 PID로 정한다(`Local\KFTCTaxCAP_AppReady_<로딩창 exe PID>`, C13). 앱은 로딩창 exe를 띄우기 전에 그 PID를 모르므로 이름을 한 곳(로딩창 exe)에서만 정한다.
- `--current` 값이 4자리가 아니면 로딩창 exe는 다른 인자 오류와 같이 아무것도 하지 않고 끝난다(앱은 준비됨을 못 받아 업데이트 취소). 앱은 검증된 코드만 넘기므로 생기지 않는 경우다.
- 앱(`UpdaterHandoff`)이 두 인자(`--current`·`--compact`)를 붙인다. 앱은 자기 설치 폴더의 로딩창 exe를 쓰므로 받는 쪽은 항상 같은 버전이다. 옛 파서(`UpdaterArguments.TryParse`)는 모르는 인자를 오류로 보지만,
  새 인자를 옛 로딩창 exe에 보내는 조합은 생기지 않는다(2026-11-04 메인 확인). 그래도 새 파서는 두 인자가 없어도 동작해야 한다(선택 인자).

**C13. 로딩창 exe ↔ 새 앱 전환**(끊김 없음, D23)
- 로딩창 exe는 3단계 "설치"(흐르는 막대)로 시작한다. 1·2단계는 체크, 제목·부제·막대 설명·아래 안내는 앱 로딩창 3단계와 같은 문구다. 설치가 끝나 앱을 다시 실행할 때 **4단계 "다시 시작"**으로 넘긴다.
- 앱을 실행한 직후 `AllowSetForegroundWindow(새 PID)`(실패하면 `ASFW_ANY`)를 부르고 로그를 남긴다.
- 닫는 시점: 로딩창 exe가 앱을 실행하기 전에 이벤트를 만들고, **새 앱이 그 이벤트를 Set할 때까지**(최대 60초 — 지금 Mutex 대기와 같은 상한) 기다린다.
  Mutex를 확인한 뒤로는 이벤트를 **최대 10초**만 더 기다리고 닫는다(이벤트를 모르는 옛 앱으로 하향했을 때 로딩창이 오래 남지 않게).
- 이벤트 이름 전달: 배포본은 실행 인자를 무시하므로 인자로는 넘길 수 없다 → 로딩창 exe가 새 앱을 실행할 때 **환경 변수 `KFTCTAXCAP_APP_READY_EVENT`**(값 `Local\KFTCTaxCAP_AppReady_<로딩창 exe PID>`)로 넘긴다
  (`UseShellExecute=false` 경로만. ShellExecute 대체 경로에서는 넘기지 못하므로 Mutex 대체 방식으로 닫힌다). 새 앱은 이 값이 정해진 형식(`Local\KFTCTaxCAP_AppReady_<숫자>`)일 때만 열어 Set한다. 진단 인자가 아니므로 배포본도 읽는다.
- 새 앱은 2단계에서 홈 창이 실제로 그려진 뒤(트레이면 트레이 아이콘 준비 뒤) Set한다.
- 새 앱 홈 활성화: 업데이트 직후 기동(`INSTALL_RESULT` 있음)이고 홈 화면으로 뜨면 `Activate()`를 부르고, 필요하면 잠깐 `Topmost`를 켰다 끈다(실화면으로 확인).

**C14. 로딩창 exe 디자인**
- 앱 `UpdateProgressWindow` A안과 **같은 크기·위치·요소·글꼴·색·애니메이션**(맥박 1.0초·흐르는 막대 1.2초). 화면 중앙, Topmost, 작업표시줄 없음, 닫기 없음.
- 외부 참조 금지는 그대로다. 앱 XAML·코드를 **링크 컴파일하지 않고** 로딩창 exe 안에 값을 옮겨 둔다. 그 대신 **일치 검사**를 둔다: 하네스가 앱의 `Colors.xaml`·`Layout(.Compact).xaml`·`Typography(.Compact).xaml`의 로딩창 관련 키 값과
  로딩창 exe 리소스 값을 키별로 비교한다(P49-5). 문구도 같은 방식으로 비교한다.
  - 예외(2026-11-18, 사용자 확정): `Typography.xaml`의 `PretendardFontFamily`·`PretendardMediumFontFamily` 두 키는 글꼴 이름('#' 뒤, 예:
    `Pretendard, Malgun Gothic`)만 비교한다. 앱은 내장 글꼴 누수(dotnet/wpf #7289) 때문에 글꼴을 출력 폴더 `Assets\Fonts\` 파일로 열어
    `x:Static`(`Themes/AppFonts.cs`)으로 정의하고, 로딩창 exe는 `%TEMP%`에서 잠깐 실행돼 내장 글꼴을 그대로 쓰기 때문이다
    (docs/operations/development_plan.md Phase 51 "장시간 실행"·"관리 힙 증가 원인과 수정").
- 글꼴: `src/KFTCTaxCAP/Assets/Fonts/Pretendard-*.ttf`를 로딩창 exe 프로젝트에 **링크된 Resource**로 넣는다(파일 복사본을 두지 않음 — 빌드 결과는 exe 내부 리소스라 단일 exe 유지). `--compact`면 맑은 고딕 + 컴팩트 수치.
- 개발용 표시 인자 `--demo [compact] [3|4]` — 아무것도 설치·실행하지 않고 창만 띄운다(클릭하면 닫힘). 실화면 대조용이며 준비됨 이벤트 없이 뜬다.

## 이 Phase에서 손대지 않는 것

- 통신 계층(`Protocol/Rtms/`)·엔진 내부 순서(C5)·④ 재전송 규칙 — 버그가 아니면 바꾸지 않는다. 업데이트 창·전체 내역 창(Phase 48 확정)도 그대로 둔다.
- 설치 스크립트 동작(로딩창 exe 크기 변화 외). 결제 흐름.

## 위험 · 미확정

| # | 항목 | 대응 |
|---|---|---|
| 1 | ~~옛 로딩창 exe가 모르는 인자(C12)를 오류로 처리~~ | 해당 없음(2026-11-04 메인 확인) — 앱은 같은 버전 로딩창 exe만 쓴다. 버전이 갈리는 "로딩창 exe → 새 앱" 두 조합은 C13 대체 경로로 다루고 E2E A7·(현재 설치본 1.0.3 → 새 코드) 업그레이드로 확인 |
| 2 | 두 카드 창이 겹치는 순간 그림자가 겹쳐 진해지거나 1px 어긋남 | 연속 캡처(100ms 간격)로 확인. 위치가 어긋나면 앱이 창 위치를 인자로 넘기는 방안을 사용자에게 제안 |
| 3 | `AllowSetForegroundWindow`를 써도 활성화가 막힘(포그라운드 잠금) | 새 앱 쪽 활성화(Topmost 잠깐)로 보완. E2E에서 다른 창을 앞에 둔 채 확인 |
| 4 | 기동 2단계로 바꾸며 기존 진단 인자 경로가 깨짐 | 비대상 기동은 "1단계 → 즉시 2단계"로 지금 순서와 같게. 회귀 하네스 전부 재실행 |
| 5 | 로딩창 exe가 약 8MB가 되어 `%TEMP%` 복사 시간이 늘어남 | 핸드오프 로그의 복사 시간 확인(준비됨 대기 10초 안) |
| 6 | 결과 알림이 결제 알림창(Topmost)을 가림 | 5초로 짧고 기동 직후라 거래 전. 관찰만 |

## 체크포인트

| 구간 | Task | 성격 |
|---|---|---|
| S1 → V1 | P49-1 → P49-2 | **에이전트 I**(새로) — 기동 2단계·자동 확인·결과 알림·홈 활성화. Task마다 V1 |
| S1 → V1 (병행) | P49-3 | **에이전트 J**(새로) — 로딩창 exe 디자인·인자·전환. P49-1과 파일이 겹치지 않음(`App.xaml.cs`는 I만, `UpdaterHandoff.cs`·`src/KFTCTaxCAP.Updater/`는 J만) |
| **V2 = CP1** | P49-1 ~ P49-3 | 계약 C9~C14, PRD §4.3·§5.6·§6·§7, 기존 경로 회귀 |
| 메인 + 사용자 | P49-4 | 실화면 확정(갤러리·로딩창 exe `--demo`, 일반·컴팩트) → PRD §5.6 기록 |
| S1 → V1 | P49-5 | **에이전트 K**(새로) — 하네스 `--update-auto-test`, PRD 기대값 + C9~C14 공개 API 요약만 |
| **V2 = CP2** | P49-4 ~ P49-5 + 전체 | 하네스 기대값 출처, CP1 반영, 회귀 |
| V3 | P49-6 | 메인 + 사용자(UAC) — E2E, 연속 캡처, 문서, 보고 → **S4** |

## Task별 담당 · 모델

| Task | 담당 | 모델 | 맥락 | 넘겨줄 근거 |
|---|---|---|---|---|
| P49-1 기동 2단계·자동 확인 | `csharp-wpf-developer` = **에이전트 I** | Opus | S1 새로 | PRD §4.2·§6·§7, 이 문서 공통 규칙 + Phase 49 확정·계약 C9·C10 + P49-1, "Phase 48 → 49 인계" |
| P49-2 결과 알림·홈 활성화·갤러리 | 에이전트 I (이어서) | Opus | 이어서 | PRD §5.5·§5.6, C11·C13(새 앱 쪽), P49-2 |
| P49-3 로딩창 exe | `csharp-wpf-developer` = **에이전트 J** | Opus | S1 새로 | PRD §4.3·§5.5·§5.6, 계약 C2·C3·C12~C14, P49-3, 앱 `UpdateProgressWindow.xaml(.cs)`·`Themes/*` |
| CP1 | `checkpoint-reviewer` | Opus | S3 새로 | 중립 프롬프트: diff 범위, PRD §4.3·§5.6·§6·§7, 이 문서 Phase 49 계약·CP1 항목 |
| P49-4 실화면 확정 | 메인 + 사용자, 수정은 I·J | Opus | 이어서 | — |
| P49-5 하네스 | `csharp-wpf-developer` = **에이전트 K** | Opus | S1 새로 | PRD §6·§7·§5.6, P49-5, C9~C14 **공개 API 요약**(메인 작성), 가짜 서버 제어 주소 |
| CP2 | `checkpoint-reviewer` | Opus | S3 새로 | 중립 프롬프트: diff 범위, PRD §6·§5.6, CP2 항목 |
| P49-6 E2E·마무리 | 메인 + 사용자(UAC) | Opus | — | — |

---

## P49-1. 기동 2단계 · 자동 업데이트 확인 (에이전트 I)

| 파일(제안) | 내용 |
|---|---|
| `App.xaml.cs` | C9. `OnStartup` 1단계 / 확인 / `ContinueStartup()` 2단계. 비대상 기동은 지금 순서 그대로. 확인 중 `ShutdownMode=OnExplicitShutdown`, 2단계에서 복원. `HandedOff` → UI 스레드 `Shutdown()`. 앱이 실제로 고른 컴팩트 여부를 리소스 병합 때 `Services.Update.UpdaterDisplay.IsCompact`에 기록한다(메인이 만든 정적 값 — P49-3의 핸드오프가 읽음) |
| `Services/Update/AutoUpdateCheck.cs` | C10. 5초 클라이언트 엔진, 생략 판정(OFF·`INSTALL_RESULT`), 1초 표시 요청, 결과 로그 |
| `Services/Update/UpdatePendingStore.cs` 등 | 필요하면 `INSTALL_RESULT`를 지우지 않고 읽기만 하는 진입점(보고기 전에 읽어 둠) |

**완료 조건**
- [ ] `dotnet build` 경고 증가 0(일반·`-p:KftcDistribution=true`)
- [ ] 에이전트 자체 확인(가짜 서버, asInvoker 임시 → 즉시 원복): ON + 새 버전 없음 → 결제 서버 열림(999999 탐침), ON + `delay`(2초) → 확인 로딩창 표시 후 닫힘·정상 기동, ON + 연결 거부/`token-text-error` → 알림창 없이 정상 기동, 5초 넘는 지연 → 약 5초에 포기(②까지 합쳐 10초 이내), OFF → 요청 0건, `INSTALL_RESULT`를 넣어 둠 → 요청 0건. 실제 핸드오프는 하지 않는다(`--versions`를 현재 버전만)
- [ ] 회귀: `--update-test self`·`--update-ui-test self`·`--rtms-test self`, `--home` 등 진단 기동이 지금처럼 뜸

### Opus 확인 포인트 (P49-1, V1)
- 결제 서버·④ 보고기가 확인 **뒤에만** 시작하는지(모든 경로), `HandedOff` 때 결제 서버를 열지 않은 채 종료하는지.
- `ShutdownMode` 복원 누락, 확인 중 예외 → 정상 기동으로 이어지는지(`finally`).
- 5초 클라이언트가 자동 확인에만 쓰이는지(`RtmsClient` 생성 위치 grep).

## P49-2. 결과 알림 · 홈 활성화 · 갤러리 (에이전트 I, 이어서)

| 파일(제안) | 내용 |
|---|---|
| `Services/Update/UpdateResultNotice.cs` | C11 판정(WPF 없음) |
| `ViewModels/Update/UpdateResultNoticeViewModel.cs`, `UpdateMessages.cs` | 성공·실패 문구(조사), `AlertFixedPhraseSelfTest` 등록 |
| `Views/Update/UpdateResultNoticeWindow.xaml(.cs)` | C11 창 — 작업 영역 오른쪽 아래, 5초·클릭 닫기, 페이드, `ShowActivated=False` |
| `App.xaml.cs` / `HomeWindow.xaml.cs` | 2단계에서 판정 → 알림 표시, 업데이트 직후 홈 활성화(C13 새 앱 쪽), 화면 준비 뒤 `AppReady` 이벤트 Set(환경 변수 이름 검사) |
| `Views/Update/UpdateGallery.cs` | 결과 알림 성공·실패 추가(일반·컴팩트) |

**완료 조건**
- [ ] 빌드 경고 증가 0, `AlertFixedPhraseSelfTest` 통과
- [ ] `--update-gallery`·`compact`에 알림 2종이 오른쪽 아래에 뜸(캡처 경로 보고, manifest 원복)
- [ ] `INSTALL_RESULT`를 직접 넣고 인자 없이 기동(asInvoker 임시) → 성공·실패 알림, 홈 활성화 로그

### Opus 확인 포인트 (P49-2, V1)
- 판정이 보고기 시작 전 값인지, 형식 오류·없음이면 알림이 없는지.
- 알림이 홈의 포커스를 뺏지 않는지, 5초 타이머·애니메이션이 닫힐 때 정리되는지.
- 환경 변수 이벤트 이름 검사(형식 밖이면 무시), 배포본에서도 동작하는지.

## P49-3. 로딩창 exe 디자인 · 인자 · 전환 (에이전트 J)

| 파일(제안) | 내용 |
|---|---|
| `src/KFTCTaxCAP.Updater/*` | C12~C14. 리소스 사전(값 옮김), 글꼴 링크 Resource, 3·4단계 표시·맥박·흐르는 막대, `--current`·`--compact`(`--app-ready`는 두지 않음 — C12), `--demo`, `AllowSetForegroundWindow`, 닫는 시점(C13), 환경 변수 전달, 로그 |
| `src/KFTCTaxCAP/Services/Update/UpdaterHandoff.cs` | 두 인자(`--current`·`--compact`) 추가(C12). 컴팩트 여부는 `UpdaterDisplay.IsCompact`(P49-1의 `App`이 기록) — 엔진·핸드오프가 WPF를 모르게 |

**완료 조건**
- [ ] 로딩창 exe 빌드 경고 0, 외부 참조 0(`bin`에 dll 없음), exe 크기 보고
- [ ] `--demo 3`·`--demo 4`·`--demo compact 3` 캡처와 앱 `--update-gallery`(로딩창 3·4단계) 캡처를 나란히 보고(같은 크기·요소)
- [ ] 자체 검사 빌드(`-p:UpdaterSelfTest=true`)로 이벤트 대기·대체(Mutex) 경로, 인자 없음·옛 인자 조합 확인

### Opus 확인 포인트 (P49-3, V1)
- 링크 컴파일·참조 없음(csproj), 옮긴 값의 출처 주석, 애니메이션 정리.
- 이벤트 대기 상한(60초 / Mutex 뒤 10초), 예외가 나도 재실행(`finally`)이 그대로인지(C3).

## V1 기록 (P49-1 ~ P49-3, 2026-11-04)

- **준비**: 사용자가 설치본 1.0.3을 종료해 인자 없는 기동을 확인할 수 있게 했다. 컴팩트 전달용 `Services/Update/UpdaterDisplay`는 두 에이전트가 겹치지 않게 메인이 먼저 만들었다.
- **P49-1(에이전트 I)**: 기동 2단계, `AutoUpdateCheck`.
  - 메인 확인: diff를 직접 읽었다. 엔진 생성은 `UpdateEngine.CreateDefault`와 같고 클라이언트만 5초다. 결제 서버 `Start`는 2단계로 옮겨졌고, `ShutdownMode`는 finally에서 복원되며, 핸드오프면 서버를 열지 않고 종료한다. 일반·배포 빌드 경고 0을 재실행으로 확인했다.
  - 에이전트 실측: 새 버전 없음 0.1초 / ① 2초 지연이면 로딩창 표시 후 닫힘 / 연결 거부·text 오류는 정상 기동 / 8초 지연이면 5초에 포기 / OFF·`INSTALL_RESULT`는 요청 0건.
  - 보탠 점: 엔진이 내려받기 단계에 들어서면 1초 전이라도 로딩창을 띄운다(PRD §6.2-3).
  - 미실행: 실제 `HandedOff`, 확인 중 예외.
- **P49-3(에이전트 J)**: 로딩창 exe 디자인·인자·전환.
  - 메인 확인: 앱 갤러리 3단계와 `--demo 3` 캡처를 직접 나란히 보았다. 524×402로 같고, 다른 곳은 흐르는 막대 위치뿐이다. 전환 diff(C13 순서·상한·`finally`)도 읽었다.
  - 결과: exe 8,325,632바이트, dll 0. 자체 검사 T1~T5 통과, `--update-test self` 94건 통과.
  - 계약과 다르게 한 점: `--app-ready` 인자를 두지 않았다 → C12를 고쳤다.
  - 메인 시행착오: "스크래치 출력 빌드"(`BaseIntermediateOutputPath` 변경)는 프로젝트 안 `obj\` 생성 파일이 다시 컴파일돼 CS0111이 난다. 쓰지 않는다.
- **P49-2(에이전트 I)**: `UpdateResultNotice`, `AppReadySignal`(환경 변수는 읽은 즉시 지움 — J 제안), 알림 창, 홈 활성화, 갤러리.
  - 메인 확인: diff를 읽었다. 홈 활성화 → 신호 → 알림 순서이고, 판정은 보고기 전에 읽은 값이다. 갤러리 모서리 캡처도 확인했다.
  - 바뀐 점: 인자 없는 기동은 언제나 홈을 직접 생성한다(`StartupUri` 대신) — `ContentRendered`를 걸기 위함.
  - 조사: 실패 문구도 `EuroParticle`을 쓴다("Ver 1.0.1로 계속 사용합니다").
  - 미실행: `Topmost` 보조 경로(모두 `Activate`로 전경이 됨), 트레이 기동에서 알림이 닫힌 뒤 프로세스가 사는지 → CP1·E2E A2에서 확인.

## CP1 확인 항목 (`checkpoint-reviewer`에 그대로 전달)

1. 빌드(일반 + 배포 + 로딩창 exe), `AlertFixedPhraseSelfTest`·`--update-test self`·`--update-ui-test self`·`--rtms-test self` 직접 재실행.
2. 계층: `Services/Update`·`Protocol/Rtms` → ViewModels·Views 0건, `ViewModels/Update` → `System.Windows` 0건, 로딩창 exe 참조 0.
3. 기동 순서(C9): 결제 서버·④ 보고기가 확인 뒤에만 시작하는지, 비대상 기동은 지금과 같은 순서인지, `ShutdownMode` 복원.
4. D18~D21: 대상·생략 판정, 5초 클라이언트 범위, 1초 표시.
5. 결과 알림 판정(C11)과 `INSTALL_RESULT` 읽는 시점.
6. 옛·새 로딩창 exe ↔ 옛·새 앱 조합(C12·C13)이 모두 동작하는지(코드로).
7. 로딩창 exe 디자인 값이 앱 값과 같은지(C14), `--demo`가 아무것도 설치·실행하지 않는지.

## CP1 결과 (2026-11-04, `checkpoint-reviewer` 독립 검증)

판정: **통과**(H 0 · M 0 · L 4).
- 리뷰어가 직접 재실행한 것: 일반(`--no-incremental`)·배포·로딩창 exe·로딩창 exe 자체 검사 빌드(모두 경고 0), `--alert-dialog-test self`, `--update-test self` 94, `--update-ui-test self` 136, `--rtms-test self`.
- 로딩창 exe `Themes/*.xaml` 95개 키를 앱과 키별로 비교 → 전부 같음. `--demo`는 로그·레지스트리를 건드리지 않음.
- 트레이 기동 + `INSTALL_RESULT` → 알림이 닫힌 뒤(12초)에도 프로세스가 살아 있음을 **실행으로** 확인(숨긴 홈 창이 `Application.Windows`에 남음).

| # | 지적 | 조치 |
|---|---|---|
| L-1 | 결과 알림 문구 폭을 알림창 한도(272/271)로 검사 — 카드 글자 영역은 일반 약 246·컴팩트 약 222 | 에이전트 I — 카드 기준으로 |
| L-2 | P49-3 표에 폐기된 `--app-ready` | 메인이 고침 |
| L-3 | 하향 → 다시 상향 때 옛 앱·옛 로딩창 exe가 환경 변수를 지우지 않아 사라진 이벤트 이름이 새 앱까지 감 — 새 앱은 WARN 한 줄, 동작 정상 | 기록만(옛 판은 고칠 수 없음) |
| L-4 | `AutoUpdateCheck.cs:156` 주석 "①②④ 5초" — ④는 보고기(15초) | 에이전트 I |

실측 미확인(리뷰어 → P49-4·P49-6): 알림 클릭 닫기·포커스, 업데이트 뒤 홈 맨 앞, 실제 핸드오프 전환, 5초 제한 실측.

## P49-4. 실화면 확정 (메인 + 사용자)

메인이 asInvoker 임시 빌드(스크래치 폴더)로 `--update-gallery`·`compact`, 로딩창 exe `--demo`를 띄워 캡처한다 → 사용자 확인 → 수정(I·J) → 확정 수치·문구를
**PRD §5.6**에 기록한다(결과 알림 위치·여백·크기·문구, 로딩창 exe 일치). manifest 원복을 확인한다.

**실행 기록(2026-11-04)**:
- 메인이 asInvoker 사본(스크래치 `p494\`)으로 `--update-gallery`를 띄웠다. 내장 manifest는 저장소 빌드 `requireAdministrator` / 사본 `asInvoker`로 확인했고, 저장소 `app.manifest`의 diff는 0이다.
- 사용자가 일반(1920×1080), 컴팩트 강제, **실제 1024×768**(인자 없이 컴팩트 자동 선택)을 차례로 보고 결과 알림을 **그대로 확정**했다. 수치는 PRD §5.6에 기록했다.
- 로딩창 exe 일치는 V1(메인 캡처 대조)과 CP1(95개 키 비교)로 확정했다.

## P49-5. 하네스 `--update-auto-test self|mock [포트]` (에이전트 K)

운영 서비스(`AutoUpdateCheck`·`UpdateResultNotice`)를 그대로 쓰고 엔진은 핸드오프 기록만 한다(`RecordedOnly`). 기대값은 PRD에서 가져온다.

| # | 시나리오 | 기대 |
|---|---|---|
| 1 | self — 생략 판정 표(OFF / 진단 기동 / `INSTALL_RESULT` 있음 / 대상) | D18·D19 |
| 2 | self — 결과 알림 판정(코드 0+버전 같음 / 코드 1 / `TIMEOUT` / `START_FAILED` / 버전 불일치 / 없음 / 형식 오류) + 문구 조사 | C11 |
| 3 | normal, 현재 = 최신 | 요청 ①②, 결과 최신, 로딩창 표시 요청 없음 |
| 4 | normal, 새 버전 | ①②③ 같은 토큰, 핸드오프 기록 `Latest` 최신 코드, 재실행 모드가 입력(일반/트레이)과 같음 |
| 5 | `delay` 2초(①) | 1초 시점 로딩창 표시 요청 1회, 결과 뒤 닫기 요청 |
| 6 | `delay` 8초 | 약 5초에 `Timeout`, ③ 없음, 정상 진행 |
| 7 | 연결 거부 / `token-text-error` / `version-list-missing-latest` / `token-900` | 실패 종류, 알림창 요청 0, 정상 진행 |
| 8 | 고유번호 빈 값(주입) | 요청 0건, WARN |
| 9 | 로딩창 exe·앱 값 일치(C14) | 키별 비교 전부 같음 |

**완료 조건**: `self`·`mock` 전부 통과, 실행 뒤 `UPDATE` 레지스트리 값·`update\` 폴더 정리.

**V1 기록(2026-11-04)**:
- 에이전트 K(새로)가 `Services/Diagnostics/UpdateAutoTestScenarios.cs`를 만들고 `App.xaml.cs`에 분기를 추가했다. 결과는 `self` 4개 시나리오 62건, `mock` 7개 시나리오 76건 전부 통과다(mock 약 25초).
- 메인 확인: 운영 `AutoUpdateCheck`·`CreateAutoClient`를 그대로 쓰고 핸드오프만 `RecordOnly`인 것을 diff에서 확인했다. `--update-auto-test self`를 직접 재실행해 **62/62 통과**했다.
- 알아 둘 것:
  - Windows에서 닫힌 루프백 포트로의 연결 거부는 약 2초가 걸린다 → 1초 규칙대로 로딩창이 잠깐 뜨는 것이 정상이다(E2E A3에서도 같음).
  - S4(디자인 값 일치)는 저장소 원본 XAML을 읽는다. 실행 폴더 상위에 저장소가 없으면 `KFTCTAXCAP_SRC_ROOT`로 위치를 준다. 원본을 고친 사본으로 돌리면 실패로 잡는 것도 확인했다.

## CP2 확인 항목 (`checkpoint-reviewer`에 그대로 전달)

1. 하네스 기대값이 PRD·이 문서 C9~C14·D18~D25에서 왔는지, 운영 코드 경로를 쓰는지.
2. CP1 지적 반영 확인.
3. 회귀: `--update-test self|mock`, `--update-ui-test self|mock`, `--rtms-test self|mock`, `AlertFixedPhraseSelfTest` 직접 재실행.
4. PRD §5.6 기록이 실화면 결과와 맞는지.

## CP2 결과 (2026-11-04, `checkpoint-reviewer` 독립 검증)

판정: **통과**(H 0 · M 0 · L 4).
- 리뷰어가 직접 재실행한 것(전부 통과): `--update-auto-test self` 62 / `mock` 76, `--update-test` 94 / 123, `--update-ui-test` 136 / 74, `--rtms-test self` / `mock` 101, `--alert-dialog-test self`. 빌드는 일반·배포·로딩창 exe 자체 검사 모두 경고 0이다.
- 갤러리 실측: 알림 창 폭 404 / 374(카드 + 그림자 여백), 작업 영역 오른쪽 아래 모서리, `WS_EX_NOACTIVATE`·`WS_EX_TOOLWINDOW`·Topmost.

| # | 지적 | 조치 |
|---|---|---|
| L-1 | `Layout(.Compact).xaml` 결과 알림 주석이 "P49-4에서 확정"·"폭·글자만" 그대로 | 메인이 고침 |
| L-2 | PRD §5.4-5·§5.6에 "토스트" 표현이 남음 | 메인이 고침 |
| L-3 | C12·P49-3 표에 "세 인자" | 메인이 고침("두 인자") |
| L-4 | 하네스가 닿지 않는 범위 — `CreateDefaultEngine` 자체, `App` 연결(대상 판정·`INSTALL_RESULT` 읽는 시점·`ShutdownMode`·핸드오프 `Shutdown`) | P49-6 E2E A1~A5로 확인 |

## P49-6. E2E · 마무리 (메인 + 사용자, V3)

**준비**: `make_installer.ps1 -Dev -Version 1.0.4`(새 코드 설치본), `-Dev -Version 1.0.5 -UpdatePackage`, 가짜 서버 `--file <1.0.5 zip> --start`, `RTMS_BASE_URL`, 자동 업데이트 ON.
화면 전환은 메인이 100ms 간격 연속 캡처(스크래치 폴더)로 기록한다.

| # | 흐름 | 사용자 | 판정 |
|---|---|---|---|
| A1 | ON, 직접 실행, 가짜 서버 `delay` 2초 + 새 버전 | 실행·관찰 | 확인 로딩창 → 내려받기 → 로딩창 exe(같은 자리) → 새 앱 **홈이 맨 앞**(다른 창을 앞에 둔 채) + 오른쪽 아래 성공 알림, ①②③/①④, 결제 서버는 새 버전에서 열림 |
| A2 | ON, `--tray` 실행(작업 스케줄러와 같은 인자) | 관찰 | 로딩창 표시 → 새 앱 트레이 + 성공 알림 |
| A3 | ON, 서버 오류(연결 거부·text 오류·8초 지연) | 관찰 | 수 초(지연은 약 5~10초) 안에 현재 버전 정상 기동, 알림창 없음, 999999 정상 |
| A4 | OFF | — | 요청 0건, 정상 기동 |
| A5 | ON, 설치 실패(가짜 설치 파일 종료 코드 1, Phase 47 E5 방식) | 관찰 | 이전 버전 재실행 + 실패 알림, 다음 기동 때 다시 확인(`INSTALL_RESULT` 없어짐) |
| A6 | 수동 업데이트(회귀) | 클릭 | 홈 맨 앞 + 성공 알림 |
| A7 | 하향 — 새 앱에서 이전(Phase 48판) 버전으로 수동 하향 | 클릭 | 옛 앱이 정상 기동(새 로딩창 exe의 대체 경로), 옛 앱은 알림 없음(기대) |

**마무리**: ROADMAP Phase 49 체크·상태, 이 문서 검증 기록, PRD §5.6 반영, "Phase 49 → 50 인계" → 사용자 보고 → 확인 후 커밋 → **S4**.

**실행 기록(2026-11-04, V3 — 진행 중)**

| # | 결과 | 근거 |
|---|---|---|
| A0(추가) 옛 1.0.3 → 새 코드 1.0.4 수동 업데이트(옛 로딩창 exe → 새 앱 조합) | ⚠️ 업데이트 성공, **결함 발견** | 요청 ①②/①③(0104)/①④, 옛 로딩창 exe(Phase 47판 기능용 화면 — 업데이트를 시작한 앱 폴더의 exe라 정상)가 Mutex 250ms에 닫힘. 새 앱: 홈 활성화 `Activate=True, 전경=True`, 성공 알림 표시, ④ 성공·정리. **그러나 `8002 포트 리스닝 실패(AddressAlreadyInUse)`** — 8002 소유자가 이미 끝난 옛 앱 PID |

**A0 결함 — 업데이트 뒤 새 앱이 결제 포트를 못 엶(Phase 47부터 있던 결함)**
- 원인: 앱 → 로딩창 exe와 로딩창 exe → 새 앱이 모두 `UseShellExecute=false`(= `CreateProcess` 핸들 상속)였다. .NET Framework 소켓은 상속 가능 핸들이라 옛 앱의 8002 리스닝 소켓이 로딩창 exe를 거쳐 새 앱에 남았다. Phase 47·48 E2E는 업데이트 뒤 8002로 결제를 넣어 보지 않아 드러나지 않았다.
- 사용자 결정(2026-11-04): **두 곳 모두 막는다.**
  - ① 앱 → 로딩창 exe를 ShellExecute로 실행한다(`UpdaterHandoff`). 로딩창 exe → 새 앱은 환경 변수 전달 때문에 그대로 둔다. 로딩창 exe 자신의 핸들은 상속 불가임을 점검했다.
  - ② `PosSocketServer` 리스닝·수락 소켓에 `SetHandleInformation(HANDLE_FLAG_INHERIT, 0)`을 건다.
- 에이전트 J가 수정했다. 빌드 경고 0, `--update-test self` 94, `--update-auto-test self` 62 통과. 메인이 diff를 읽었다.
- 남은 확인: 상속 실측(사용자 실기 테스트가 끝난 뒤), ShellExecute로 띄운 로딩창 exe의 관리자 권한(로딩창 exe 시작 로그 줄로 E2E에서 확인). 패키지를 다시 만들어 A1부터 진행한다.
- 참고: 사용자 실기 테스트 중 에이전트 J의 하네스 사본 두 개가 13:08:56~13:11경 8002를 잠깐 열었다(보류 지시 전달 전). 그 구간에 POS 연결·거래는 없었다.

**A0 결함 수정 뒤 E2E(2026-11-04 오후)** — 패키지 1.0.4~1.0.6을 다시 만들어 새 1.0.4를 설치(`/SILENT`, 종료 코드 0)하고 진행.

| # | 결과 | 근거 |
|---|---|---|
| A1 ON·직접 실행·① 2초 지연 → 1.0.5 | ✅ 약 12초 | ①②③ / ①④(0105). 확인 로딩창 1초 표시 → 내려받기 → 로딩창 exe(**관리자 권한 있음**, 일반 Pretendard, "Ver 1.0.4 → Ver 1.0.5") → 앱 종료 188ms → 설치 5.4초 → 새 앱 `AllowSetForegroundWindow` 성공 → 새 앱 준비 신호 수신(Mutex 뒤 449ms) → 로딩창 exe 닫힘. 새 앱: **8002 리스닝 정상**(A0 결함 수정 확인), 홈 `Activate=True, 전경=True`, 성공 알림, 알림은 약 5.3초 뒤 사라짐. 100ms 연속 캡처(`cap_A1`, 몽타주 `A1_montage.png`): 앱 로딩창 → 로딩창 exe → 4단계 → 홈이 같은 자리에서 끊김 없이 이어짐 |
| A2 ON·`--tray` → 1.0.6 | ✅ | 트레이 기동에서도 확인 로딩창 1초 표시, 새 앱 `--tray` 재실행, "트레이 아이콘 준비 뒤" 신호 Set, 성공 알림 "Ver 1.0.6으로 업데이트했습니다", 새 앱 확인 생략(D19), 8002 정상, 알림이 닫힌 뒤에도 프로세스가 살아 있음 |
| A3 ON·① 8초 지연(서버엔 1.0.7) | ✅ | 1초에 로딩창 → **5073ms에 ① Timeout** → 로딩창 닫힘 → 알림창 없이 정상 기동, 8002 정상 |
| A4 OFF | ✅ | 요청 0건, "확인 안 함 — 자동 업데이트 OFF", 바로 8002 |
| A5 ON·가짜 설치 파일(종료 코드 1, 0107) | ✅ | 로딩창 exe: 종료 코드 1 ERROR, `INSTALL_RESULT=0107\|1\|…`, 1.0.6 재실행·신호 수신. 새 앱: 확인 생략, 8002 정상, 설치 실패 ERROR·④ 없음·대기 삭제, 홈 활성화, **실패 알림 "업데이트에 실패했습니다 / Ver 1.0.6으로 계속 사용합니다"**. 뒤에 `UPDATE` 키에 `INSTALL_RESULT` 없음(다음 기동부터 다시 확인). 참고: 가짜 설치 파일 로그 내용이 updater 로그에 비어 붙음(시험 도구 쪽 — 확인 안 함) |
| A6 수동 하향 1.0.6 → 1.0.5(새 코드끼리) | ✅ | 창 열기 ①② / 버튼 때 새 ①③(0105) / 새 앱 ①④, 로딩창 exe "Ver 1.0.6 → Ver 1.0.5", 신호 수신, 8002 정상, 홈 맨 앞, 성공 알림 |
| A7 수동 하향 1.0.5 → 옛 Phase 48 코드 1.0.3 | ❌ **백신 차단** | ③·검증·압축 해제·대기 기록까지 정상. 앱 → 로딩창 exe ShellExecute에서 `Win32Exception: 파일에 바이러스 또는 기타 사용자 동의 없이 설치된 소프트웨어가 있기 때문에…` → `HandoffFailed` → 대기 원복·현재 버전 유지(D5대로) |

**Defender 탐지(A7 원인 조사)**: `Get-MpThreatDetection` 기준.
- `Behavior:Win32/Execution.A!ml`(심각, 의심스러운 동작)로 `%TEMP%` 사본 `KFTCTaxCAP.Updater.exe`가 3번 탐지됐다: 14:13:23(A1·1.0.4판), 14:16:09(A2·1.0.5판), 14:24:39(A7·1.0.5판 — 실행 차단).
- A5·A6(1.0.6판)과 A0(옛 Phase 47판), 그리고 오늘 오전·지난 Phase 47·48 E2E에서는 탐지가 없었다.
- 해석: 탐지는 확률적이다(새 판 4번 중 2번). 한 번 탐지된 파일(같은 해시)은 다음 실행이 막힌다(A2 → A7). Phase 49 변경 중 무엇이 계기인지 모른다 → 사용자 결정(2026-11-04): **원인을 실험으로 찾는다**(에이전트 J, 관리자 PowerShell 한 번 승인 + 변형별 반복).

**Defender 원인 실험(2026-11-04 15:15~, 에이전트 J 설계 · 사용자가 관리자 PowerShell 한 번 승인)**
- 방법: 가짜 부모 → `%TEMP%` 사본 로딩창 exe → 가짜 설치 파일 → 가짜 새 앱 체인을 관리자 권한으로 돌렸다. 변형 8종(기준 A 지금 코드, 기준 B `cd43fd6`판, A1~A5 Phase 49 변경 ①~⑤를 하나씩 끔, A0 모두 끔) × 6번 = 48번, 실행마다 다른 해시.
- 위험 고지: Microsoft 표본 자동 제출(`SubmitSamplesConsent=1`, MAPS 고급), 보안 관제 경보 가능성. 사용자 승인을 받았다.
- 결과: **48번 모두 탐지 0**, 체인 정상(준비 신호·재실행·환경 변수), 실험 시간대 Defender 이벤트 없음. 결과 파일은 스크래치 `agentJ\defender\results_20261104_151536\`.
- 결론: 실제 탐지는 진짜 체인(실제 앱이 내려받아 압축 해제 → Inno Setup이 `Program Files` 교체·`taskkill` → 재실행)에서만 났다. 흉내 체인으로는 재현되지 않아 Phase 49 변경 중 특정 항목을 원인으로 볼 근거가 없다.
- **사용자 결정: 열린 위험으로 기록하고 마무리**(PRD §9 #12).

**V3 마무리(2026-11-04)**
- 솔루션(`--no-incremental`) 경고 0, 배포 빌드 오류 0, 의존 방향 grep 0건(`Services/Update`·`Protocol/Rtms` → ViewModels·Views·`System.Windows`, `ViewModels/Update` → `System.Windows`), manifest diff 0, 로딩창 exe 출력 dll 0.
- 정리: 가짜 서버 종료, `UPDATE`·자체 검사 레지스트리 키 없음, `AUTO_UPDATE`=1(원래 OFF), `%TEMP%\KFTCTaxCAP_update` 0개. 설치본은 개발용 1.0.5(새 코드, 실행 중).
- **작업 트리 주의**: 15:05~15:14에 Phase 49 밖에서 다음 변경이 생겼다(다른 세션 작업으로 보임). 내용은 ③④ 쿼리 문자열·`pos_unique_no` 반영 — Phase 50 성격이다. Phase 49 E2E 패키지(14:08)와 CP2는 이 변경 전 코드로 했다. 위 V3 빌드는 이 변경을 포함한 트리 기준이다.
  - `RtmsMock/MockConstants.cs`, `RtmsHandler.cs`
  - `Protocol/Rtms/RtmsJson.cs`, `RtmsModels.cs`
  - `Services/Update/RtmsClient.cs`, `UpdateIdentity.cs`
  - `Diagnostics/Rtms*` 3개
  - `scripts/rtms_api_test.*`
  - **정리(2026-11-05)**: 이 변경은 다른 세션이 `9ed0c1e`로 커밋했다. 이때 PRD.md와 `UpdateTestScenarios.cs`의 Phase 49 변경도 그 커밋에 함께 들어갔다. 그래서 `9ed0c1e` 단독은 빌드가 안 되고(`UpdaterDisplay` 없음), Phase 49 커밋 `d544f7a`부터 빌드된다. `d544f7a` 기준 빌드 경고 0, self 하네스 5종 통과.

## Phase 49 → 50 인계

**Phase 50이 알아야 할 것**
1. **실서버 계약 차이**(PRD §10 S12 → S13): ③④ 쿼리 문자열, ④ 필드명 `term_unique_no`, `reg_no`·`term_no` 테스트 고정값(서버 10자리 제한·등록 쌍 검증)은 **앱 반영 완료**(커밋 `9ed0c1e`, 2026-11-05 tbiz ①~④ 전부 `000` — S13). S12의 ④ 응답 JSON 깨짐은 `300` 오류 경로에서만 보였다. 이 반영은 Phase 49 회귀(`--update-test`·`--update-ui-test`·`--update-auto-test`·`--rtms-test` self 전부 통과, 2026-11-05)까지만 거쳤다 — Phase 50에서 검증 구간(V1~V3)으로 다시 본다.
   - 남은 것: ③ `Accept: application/json`(앱 값) 실측(S11 — 실측은 `multipart/form-data`로만 함), 10자리 제한이 풀리면 실제 `reg_no`·`term_no`로 교체(S6), ④ 응답의 `"nonce":null` 용도(서버팀 확인, 앱 영향 없음).
2. **백신 탐지**(PRD §9 #12): 열린 위험. 현장 배포 전에 코드 서명·오탐 신고·현장 정책을 결정해야 한다.
3. **공개 API**(Phase 49)
   - `Services/Update`: `AutoUpdateCheck`(`Evaluate`, `RunAsync`, `CreateAutoClient` 5초, 표시·닫기 이벤트), `UpdateResultNotice.Evaluate`, `AppReadySignal`(환경 변수 `KFTCTAXCAP_APP_READY_EVENT`, 읽고 지움), `UpdaterDisplay.IsCompact`
   - 결과 알림: `ViewModels/Update/UpdateResultNoticeViewModel`, `Views/Update/UpdateResultNoticeWindow`
   - 하네스 `--update-auto-test self|mock [포트]`
   - 로딩창 exe `--demo [compact] [3|4]`
4. **로딩창 exe 계약**: C2 + C12(`--current`·`--compact`). 앱 → 로딩창 exe는 ShellExecute(핸들 상속 없음), 로딩창 exe → 새 앱은 `UseShellExecute=false` + 환경 변수. 결제 소켓은 상속 불가.
5. **가짜 서버 사용 주의**: `--versions`는 기본 표(0102~0104) 중 고르는 인자다. 0105 이상은 `POST /__mock/versions?set=…`로 넣는다. `/__mock/reset`은 시나리오도 normal로 되돌린다.

**알려진 한계**
- A7(새 → 옛 Phase 48판 하향)은 백신 차단으로 미완료. 대체 경로(Mutex 뒤 10초)는 자체 검사 T2로만 확인했다.
- 결제 진행 중 Warning은 실제 진행 중 거래로 확인하지 못했다(Phase 48부터).
- Win7 미확인.

---

# Phase 50 — 실서버 연동 확인

**이 Phase가 끝나면**: 실서버 실측(S13·S12)에 맞춘 가짜 서버로 앱의 ①~④가 다시 검증되고, 깨진 거절 응답에도 ④ 재전송이 멈추며,
통신 PC에서 사용자가 **배치 파일 두 개 + 절차서**로 앱의 tbiz ①~④·수동/자동 업데이트·S11·S14를 확인하고 **zip 하나**를 개발 PC로 가져와
분석할 수 있다. 앱으로 하는 tbiz 확인 자체는 사용자가 통신 PC에서 하므로, 이 Phase의 개발 PC 쪽 완료와 ROADMAP 완료 기준(tbiz에서 끝까지)은 나눠 기록한다.

> **실수가 나기 쉬운 곳**: ① 깨진 JSON 읽기를 넓게 잡아 `000`까지 성공으로 받아들이는 것(거절 코드만 인정 — PRD §3.1.1 2-1),
> ② text/plain 내부 오류 문장까지 거절로 바꾸는 것(본문이 `{`로 시작할 때만), ③ 원본 덤프에 토큰·③ zip 바이트가 남는 것,
> ④ 덤프 쓰기 실패가 통신 결과를 바꾸는 것, ⑤ 배포 빌드가 `RTMS_DUMP`를 읽는 것, ⑥ 가짜 서버가 앱 코드를 보고 맞춰지는 것(S2).

## 착수 전 확정 사항 (2026-11-05 사용자 확정, PRD 반영 완료)

| # | 항목 | 결정 | PRD |
|---|---|---|---|
| D1 | 진행 방식 | 개발 PC는 tbiz 불가. 가짜 서버를 실측에 맞추고 가짜 서버로 테스트. 앱으로 하는 tbiz 확인은 통신 PC에서 사용자 | ROADMAP Phase 50 |
| D2 | ③ Accept — 가짜 서버 | 평소엔 보지 않음 + 엄격 시나리오 `download-accept-strict`(406). 앱 값은 S11 실측 뒤 결정(이 Phase에서 바꾸지 않음) | §10 S11 |
| D3 | ④ `300` 모양 — 가짜 서버 | 기본 정상 JSON(`"nonce":null` 포함), 깨진 모양은 시나리오 `confirm-300-broken` | §10 S14 |
| D4 | 깨진 JSON 거절 응답 — 앱 | 판별기 한 곳에서 `000`이 아닌 `respCode`를 읽으면 거절(①~④ 공통), `000`은 형식 오류 유지. 통신 PC 절차에 S14 확인 | §3.1.1 2-1, §4.2 |
| D5 | 통신 PC 자료 | 개발용 빌드 원본 덤프(`UPDATE\RTMS_DUMP=1`) + `scripts/tbiz_check/1_준비.bat`·`2_수집.bat` → 사용자는 zip 하나만 가져옴(사용자 요구 "어떤 파일을 주면 된다") | §8 |

## 착수 전 전제 (코드 실측, 2026-11-05)

- **판별기** — `RtmsResponseClassifier.ClassifyCore`: multipart → JSON(`IsJson`) → 그 밖 Malformed. 깨진 JSON(`application/json`인데 해석 실패)과
  `Content-Type` 없음은 모두 Malformed. `RtmsOutcome.ServerAnswered` = Success·Rejected.
- **④ 보고기** — `UpdateConfirmReporter.AttemptAsync`: `ServerAnswered`면 거절로 멈춤, 아니면 재전송(1분→5분→30분→1시간). 지금은 S12 모양 `300`을 받으면 **끝없이 재전송**.
- **요청** — `RtmsClient.SendAsync(api, method, pathAndQuery, token, jsonBody, …)`: ③④는 `jsonBody=null`(본문 없음). 요청 로그 한 줄, 응답 판별 뒤 결과 로그.
  덤프를 붙일 곳은 이 메서드와 판별 직후(①~④ 공통).
- **식별값** — `UpdateIdentity.ToPosUniqueNo`(숫자 12자리일 때 앞 10 + 12번째), `RegNo=1048145690`, `TermNo=KO97111399`.
- **개발용 덮어쓰기 패턴** — `RtmsEndpoint`의 `RTMS_BASE_URL`(배포본은 읽지 않음). `RTMS_DUMP`도 같은 패턴.
- **가짜 서버 ④** — 토큰 → 필드 6개 존재만 검사 → `{"respCode":"000","respMessage":"정상 완료"}`(nonce 없음). 등록 쌍·길이 검사 없음.
- **하네스 실행** — 관리자 매니페스트라 32비트 리플렉션(`RunAll`) 또는 스크래치 폴더 asInvoker 사본으로 실행한다. 저장소 `app.manifest`는 고치지 않는다.

## 이 Phase에서 정하는 계약

| # | 계약 | 내용 |
|---|---|---|
| C15 | 가짜 서버 ④ 정상 | `HTTP 200`, `Content-Type: application/json;charset=UTF-8`, 본문 바이트 그대로 `{"respCode":"000","respMessage":"정상 완료","nonce":null}`(S13 순서) |
| C16 | 가짜 서버 ④ 검사 | 토큰 → 필드 누락(text 내부 오류, 기존) → `term_no` 길이 > 10 **또는** (`reg_no`,`term_no`) ≠ 등록 쌍(`1048145690`,`KO97111399`) → `HTTP 200` + `{"respCode":"300","respMessage":"잘못된 요청","nonce":null}`(JSON). 등록 쌍은 가짜 서버 상수. 요청 기록 결과 칸에 이유(길이/미등록) |
| C17 | 시나리오 `confirm-300` / `confirm-300-broken` | 토큰·필드 누락 검사를 통과한 뒤(업무 단계) 값과 상관없이 ④에 `300`(대상 ④ 고정, V1 2026-11-05). `-broken`은 `Content-Type` 헤더 **없이** 본문 `{"respCode": "300,"respMessage": "잘못된 요청","nonce":null}`(S12 모양 — 따옴표 빠짐) |
| C18 | 시나리오 `download-accept-strict` | ③ 요청 `Accept`에 `multipart/form-data`·`multipart/*`·`*/*`(대소문자 무시, 쉼표 구분 미디어 범위, 파라미터 무시) 중 하나가 없으면(헤더 자체가 없으면 RFC 9110대로 `*/*` = 통과, V1 2026-11-05) `HTTP 406` + 기존 Spring 오류 JSON(`"error":"Not Acceptable"`, `respCode` 없음). 있으면 평소대로. 토큰 검사보다 **먼저**(Spring 콘텐츠 협상 단계) |
| C19 | 판별기 2-1 | PRD §3.1.1 2-1 그대로. 대상: multipart가 아님 + (JSON 해석 실패 **또는** `Content-Type`이 JSON 아님/없음) + 본문(BOM·앞 공백 제외)이 `{`로 시작 + 정규식 `"respCode"\s*:\s*"(\d{3})` 일치. 코드 ≠ `000` → `Rejected`(respMessage는 `"respMessage"\s*:\s*"([^"]*)"`로 읽히면, 미리보기 = 가린 본문 앞부분), `000` → 기존 Malformed. 결과 상세 또는 로그에 "깨진 JSON에서 respCode 읽음" |
| C20 | 원본 덤프 | PRD §8 "원본 덤프" 그대로. 개발용 빌드만(배포 빌드는 코드 자체가 없음), 레지스트리 `HKCU\…\KFTCTaxCAP\UPDATE\RTMS_DUMP`="1"일 때(읽는 시점: 클라이언트 생성 시 또는 요청마다 — 구현 선택, 문서화). 요청 한 건 = 파일 한 개(UTF-8), 경로 `C:\KFTC_PosAgent\KFTCTaxLog\rtms_dump\yyyyMMdd\HHmmss_fff_<api 번호>.txt`. 하네스용으로 덤프 폴더·켜짐을 바꿀 수 있는 internal 지점 허용. 덤프 쓰기 예외는 삼키고 WARN 한 번(같은 프로세스에서 반복 WARN 금지) |
| C21 | 통신 PC 스크립트 | `scripts/tbiz_check/1_준비.bat`(+`.ps1`), `2_수집.bat`(+`.ps1`) — PowerShell 5.1 기본 기능만, 관리자 권한 불필요, 출력 한국어. `rtms_api_test.ps1`은 기존 입력 블록을 기본값으로 두고 **선택 인자**(`-AcceptDownload`, `-TermNo`, `-RegNo`, `-TargetVer`, `-Steps`, `-OutDir`)로 덮어쓸 수 있게, `.bat`는 인자를 그대로 넘김 |

## 이 Phase에서 손대지 않는 것

- 앱 ③ `Accept` 값(D2 — S11 실측 뒤), 화면·문구, 업데이트 엔진·로딩창 exe, `reg_no`·`term_no` 값(S6 — 서버 제한 해제 뒤), 설치 스크립트(.iss).

## 위험 · 미확정

- 통신 PC 실측 결과에 따라 앱 ③ `Accept`를 바꿔야 할 수 있다(S11) — 바꾸면 사용자 확인 후 작은 후속 작업.
- 실제 업데이트 zip의 서버 등록은 서버팀 작업이다(절차서에 요청 항목으로 적음).
- Win7 실기는 이 PC에서 확인 불가.

## 체크포인트

| 구간 | Task | 성격 |
|---|---|---|
| V1 (메인) | P50-0 | 선반영 `9ed0c1e` diff 재검토 + 하네스 self 재실행 |
| S2 → V1 (병행) | P50-1 | **에이전트 L**(새로, 앱 코드 열람 금지) — 가짜 서버 C15~C18 |
| S1 → V1 (병행) | P50-2 | **에이전트 M**(새로) — 판별기 C19, 원본 덤프 C20, 프로토콜 자체 검사 |
| S1 → V1 | P50-3 | **에이전트 N**(새로) — 하네스 기대값(L·M의 공개 동작 요약만), 4종 self·mock 전부 통과 |
| **V2 = CP1** | P50-0 ~ P50-3 | `9ed0c1e` + 이번 diff, PRD §3.1.1·§3.5·§4.2·§8·§10, 계약 C15~C20 |
| V1 | P50-4 | 에이전트 N(이어서) — 통신 PC 스크립트·`rtms_api_test` 인자(C21). 메인 — 절차서, 개발용 설치 파일·업데이트 zip |
| V3 | P50-5 | 메인 — 완료 기준(개발 PC 쪽), PRD §10 정리, 문서, 보고 → **멈춤** |

## Task별 담당 · 모델

| Task | 담당 | 모델 | 맥락 | 넘겨줄 근거 |
|---|---|---|---|---|
| P50-0 | 메인 직접 | Opus | — | — |
| P50-1 가짜 서버 | `csharp-wpf-developer` = **에이전트 L** | Opus | S2 새로 | PRD §3·§3.1.1·§3.5·§10 S11~S14, 이 문서 공통 규칙 + Phase 50 확정·C15~C18 + P50-1, `src/KFTCTaxCAP.RtmsMock/`. **`src/KFTCTaxCAP/` 열람 금지** |
| P50-2 판별기·덤프 | `csharp-wpf-developer` = **에이전트 M** | Opus | S1 새로 | PRD §3.1.1·§4.2·§8, Phase 50 확정·C19·C20 + P50-2 |
| P50-3 하네스 | `csharp-wpf-developer` = **에이전트 N** | Opus | S1 새로 | PRD §3.1.1·§3.5·§4.2·§10 S11~S14, C15~C20 **공개 동작 요약**(메인 작성), P50-3, 가짜 서버 제어 주소 |
| CP1 | `checkpoint-reviewer` | Opus | S3 새로 | 중립 프롬프트 |
| P50-4 스크립트 | 에이전트 N(이어서) + 메인 | Opus | 이어서 | PRD §8, C21, P50-4 |
| P50-5 마무리 | 메인 | Opus | — | — |

## P50-0. 선반영 `9ed0c1e` 재검토 (메인, V1)

- [ ] diff 직접 읽기: ③④ 쿼리 생성(순서·이스케이프·검증), `term_unique_no` 변환(12자리 숫자만, 앞 10 + 12번째), 고정값, 본문 없는 POST, 가짜 서버·하네스 동기화
- [ ] 하네스 `self` 재실행(빌드 경고 0) — P50-3에서 4종 self·mock 전부 다시 돌리므로 여기서는 `--rtms-test self`만
- 결과는 아래 "V1 기록"에 적는다. 결함이 있으면 P50-2(M)에 넘긴다.

**V1 기록 (P50-0, 2026-11-05 메인)** — `9ed0c1e` 앱 쪽 diff(`RtmsModels`·`RtmsJson`·`RtmsClient`·`UpdateIdentity`)를 직접 읽었다.
- ③④ 쿼리: `BuildDownloadPathAndQuery`·`BuildConfirmPathAndQuery`가 PRD §3.4·§3.5 표 순서, 값마다 `Uri.EscapeDataString`, 4자리 코드·빈 `term_unique_no`는 `ArgumentException`(호출자 잘못 — 기존 원칙). 결함 없음.
- `term_unique_no`: `ShopSettings.IsValidKioskId`(숫자 12자리)일 때만 `앞 10 + [11]` → 11자리. 엔진(`UpdateEngine:261`)·창(`UpdateWindowViewModel:692`)·보고기(`CreateConfirmRequest`)가 같은 함수를 쓴다. 결함 없음.
- 본문 없는 POST: `jsonBody=null`이면 `Content` 없음. net48 `HttpClientHandler`는 POST에 `Content-Length: 0`을 붙인다고 알려져 있으나 직접 확인하지 않음 → P50-3 하네스에서 가짜 서버 요청 기록(본문 0바이트·헤더)으로 확인.
- 경미(문구, 결함 아님 — 사용자 보고): 키오스크 고유번호가 **비어 있지 않지만 12자리 숫자가 아닐 때**도 "키오스크 고유번호가 설정되지 않아…" 문구·"빈 값" 로그가 나온다. 가맹점 설정이 저장 때 12자리를 강제하므로 현장에서는 드물다.
- 가짜 서버 쪽: `MockConstants`에 ③④ "JSON 본문" 낡은 주석, `RtmsHandler.ParseJsonBody` 미사용 → P50-1(L)에서 정리.

## P50-1. 가짜 서버 실측 맞춤 (에이전트 L, **앱 코드 열람 금지**)

- [ ] C15 ④ 정상 응답에 `"nonce":null`(키 순서 S13)
- [ ] C16 `term_no` 10자리 초과·미등록 쌍 → `300` JSON
- [ ] C17 시나리오 `confirm-300`·`confirm-300-broken`(대상 API 지정 규칙은 기존 시나리오와 같게, 기본 대상 ④)
- [ ] C18 시나리오 `download-accept-strict`
- [ ] 창 시나리오 목록·`/__mock/info`의 `scenarios`·도움말·`MockConstants` 주석(③④ "JSON 본문" 등 낡은 주석 정리)
- [ ] 자체 확인: PowerShell(또는 curl)로 각 경우의 **응답 바이트**(헤더 포함)를 덤프해 계약 표와 대조, 기존 시나리오 회귀(정상 ①~④)

## P50-2. 판별기 2-1 · 원본 덤프 (에이전트 M)

- [ ] C19 — `RtmsResponseClassifier` 한 곳. ①~④ 모두 적용. `ClassifyToken`·`Version`·`Download`는 Rejected면 그대로 돌려준다(기존 흐름)
- [ ] `RtmsProtocolSelfTest`에 경우 추가: S12 모양(`Content-Type` 없음)→Rejected 300 / 같은 본문 + `application/json`→Rejected / 깨진 `000`→Malformed /
      text 내부 오류→Malformed / 숫자 respCode 깨진 본문→Malformed(정규식 불일치) / `{"respCode":"000","respMessage":"정상 완료","nonce":null}`→Success / BOM·앞 공백
- [ ] C20 — `RtmsClient`에 덤프(요청 정보·응답 헤더 전체·본문/③ 파트 요약·판별 결과·시간·예외)
- [ ] 배포 빌드(`-p:KftcDistribution=true`)에서 exe에 `RTMS_DUMP` 문자열 0건 확인
- [ ] 자체 검사: 덤프 켜고 가짜 서버로 ①~④ → 파일 4개, `Bearer`·토큰 원문(`eyJ` 12자 이상) 0건, ③ 파일에 zip 바이트 없음(파트 요약만)

## P50-3. 하네스 기대값 (에이전트 N)

- [ ] `--rtms-test self` — P50-2 경우가 들어갔는지 확인(없으면 추가)
- [ ] `--rtms-test mock` — ④ 정상(nonce 포함)=Success, 미등록 쌍·16자리 `term_no`(하네스가 `ConfirmRequest`를 직접 만들어 보냄)=Rejected 300, `confirm-300`=Rejected, `confirm-300-broken`=Rejected 300(형식 오류 아님), `download-accept-strict`=③ Malformed + HTTP 406, ③④ 요청 기록: 쿼리 순서·값, 본문 0바이트
- [ ] `--update-test mock` — ④ 보고기 + `confirm-300-broken` → `Rejected`로 멈춤·대기 삭제·추가 시도 없음, 기존 `confirm-fail-then-ok` 재전송 회귀
- [ ] 덤프 — 켠 상태로 mock 한 번: 파일 생성·토큰 가림·③ 파트 요약(임시 폴더로 바꿔 실행, 끝나면 원복)
- [ ] `--update-ui-test`·`--update-auto-test` self·mock 실행, 바뀐 서버 동작 때문에 깨지는 기대값만 고침(근거를 로그에)
- [ ] 4종 × self·mock 전부 통과, 시나리오마다 "기대 / 실제 / PRD 절"

## V1 기록 (P50-1 · P50-2, 2026-11-05)

- **P50-1(에이전트 L, 앱 코드 열람 없음)**: `RtmsHandler`·`MockConstants`·`MockState`·`Json`(`JsonObj.Null`)·`HttpIo`(406 사유)·`MainForm`·csproj(`System.Web.Extensions` 제거). 원본 소켓으로 C15(61바이트 일치)·C16(길이/미등록 이유 기록)·C17(`-broken`은 헤더 5개, Content-Type 없음, `: "300,"` 바이트 일치)·C18(406·토큰보다 먼저) 대조.
  - 메인 확인: `RtmsHandler` diff 직접 읽음. 질문 3건 결정 — `confirm-300(-broken)`은 토큰·필드 검사 뒤(업무 단계), 대상 고정, **Accept 헤더 없음은 통과**(RFC 9110 — 처음엔 406이었음 → L 수정, 재확인 200/406). 시나리오 설명 문구는 메인이 한 줄 고침. C17·C18 계약 문구에 반영.
- **P50-2(에이전트 M)**: `RtmsResponseClassifier`(2-1 `TrySalvageRejected`, `BrokenJsonDetailPrefix`, `ECMAScript` 정규식 — ASCII 숫자만, 검색 상한 4MB), `RtmsOutcome.Rejected(detail:)`, 새 `Services/Update/RtmsDump.cs`(`#if !KFTC_DISTRIBUTION`, 요청마다 켜짐 읽음, `EnabledOverride`·`DirectoryOverride`·`LastWrittenPath`, WARN 1회), `RtmsClient` 연결(①~④ 판별 뒤 `FinishDump`), 자체 검사 16건 추가.
  - 계약에 없던 선택(수용): ASCII 숫자 한정, 4MB 검색 상한, Authorization 덤프에 스킴 이름도 생략.
  - 메인 확인: 판별기·클라이언트 diff 직접 읽음 — 대상 조건(JSON 해석 실패 / JSON 아님·없음), `{` 검사, `000` → null → 기존 Malformed, ② 일관성 검사 뒤 덤프. 32비트 리플렉션으로 `RtmsProtocolSelfTest.RunAll` 직접 재실행 **138/138 통과**(13:51). 배포 exe `RTMS_DUMP` 0건은 M 보고(V3에서 재확인).
  - 참고(M 보고): 배포 exe에 `RTMS_BASE_URL` 1건 — 기존 `UpdateUiTestScenarios` 메시지 문자열(Phase 48부터, 동작 영향 없음). V3에서 확인.

- **P50-3(에이전트 N)**: `RtmsMockTestScenarios` #14~#19(④ 정상 원문·16자리/미등록 쌍·`confirm-300`·`confirm-300-broken`·`download-accept-strict`(Accept 7종)·③④ 원본 요청·원본 덤프), `UpdateTestScenarios` #18(보고기 + 깨진 300 → 멈춤, 3.5초 더 기다려도 ①④ 한 번씩, 대기 삭제, ERROR 1·재전송 WARN 0), `UpdateUiTestScenarios` #4 수정(③ `prog_ver_code`를 JSON 본문에서 읽던 기대값 — `9ed0c1e` 이후 깨져 있던 것을 쿼리로).
  - **본문 없는 POST 실측**: ③④ 모두 `Content-Length: 0`, `Transfer-Encoding` 없음, 가짜 서버 기록 0바이트 → P50-0 미확인 항목 해소.
  - 결과: `--rtms-test` self 138+62 / mock 19개 166, `--update-test` 94 / 19개 129, `--update-ui-test` 136 / 15개 74, `--update-auto-test` 62 / 7개 76 — 전부 통과. 운영 코드·가짜 서버 결함 없음.
  - 실행 메모: 리플렉션 실행은 자식 AppDomain(ApplicationBase = bin)으로 해야 `--update-auto-test self` S4가 로딩창 exe를 찾는다. 배포 빌드를 `-o`로만 분리하면 `obj`에 배포 중간 산출물이 남아 다음 증분 빌드가 배포 exe를 bin에 복사할 수 있다 → 배포 빌드는 중간 폴더까지 분리, 그 뒤 일반 빌드는 `--no-incremental`.
  - 메인 확인: 스크래치 `n_runall.ps1 -Only rtms-mock,update-mock`(포트 18190) 직접 재실행 → 둘 다 True.

## CP1 확인 항목 (`checkpoint-reviewer`에 그대로 전달)

1. 커밋 `9ed0c1e`와 미커밋 diff가 PRD §3.4·§3.5(쿼리 문자열·`term_unique_no`·고정값)·§3.1.1 2-1·§4.2·§8(원본 덤프)과 맞는가.
2. 계약 C15~C20을 코드가 지키는가 — 특히 C19의 대상 조건 경계, C20의 토큰·zip 바이트 미기록·배포 빌드 제외·쓰기 실패 무영향.
3. 가짜 서버가 앱 코드에 기대지 않고 계약을 독립적으로 구현했는가(S2).
4. 하네스 기대값의 출처가 PRD·계약인가(구현을 그대로 베낀 기대값이 아닌가).
5. 회귀: 빌드(일반·배포) 경고 0, 하네스 4종 self·mock 직접 재실행, 의존 방향 grep.

## CP1 결과 (2026-11-05, `checkpoint-reviewer` 독립 검증)

판정: **조건부 통과**(H 0 · M 0 · L 3). 리뷰어 직접 재실행: 솔루션 `--no-incremental`·배포(스크래치 출력) 경고 0, 4종 self·mock 전부 통과(rtms 138+62 / 19개 166, update 94 / 129, ui 136 / 74, auto 62 / 76), 덤프 쓰기 실패 주입(폴더 자리에 파일) → ①~④ Success·WARN 1줄, 배포 exe `RTMS_DUMP`·`rtms_dump` 0건, 가짜 서버 앱 참조 0건, 의존 방향 위반 0, `app.manifest` diff 0.
- **L-1** 덤프 폴더가 90일 정리(`LogRetentionCleaner`, 맨 위 `*.log`만)에서 빠짐 — PRD §8과 불일치 → 정리 대상에 `rtms_dump\yyyyMMdd` 추가(PRD대로, 에이전트 M).
- **L-2** 덤프 응답 헤더는 .NET이 다시 쓴 값(`;charset` → `; charset`) → 파일에 그 사실과 원문 Content-Type 한 줄(M).
- **L-3** 하네스 #19가 빈 상위 임시 폴더를 남김 → 비면 삭제(M).
- 참고(결함 아님): C19 정규식은 앞 고정이 없어 `"3001"`도 `300`으로 읽힌다(계약 문자열 그대로). P50-0의 "빈 값 문구" 지적은 `ShopSettingsService.ResolveKioskId`가 형식이 틀린 고유번호를 이미 빈 값으로 만들어 현장에서는 생기지 않는다(리뷰어 확인). `9ed0c1e` 시점 `--update-ui-test mock`은 깨져 있었을 것(P50-3에서 고침).

## P50-4. 통신 PC 자료 (에이전트 N + 메인)

- [ ] (N) C21 `scripts/tbiz_check/1_준비.*` — `RTMS_DUMP=1`, `RTMS_BASE_URL` 지움(있으면 값 표시 후 지움), VAN Mode·키오스크 고유번호(12자리 여부)·자동 업데이트·설치 버전·완료 보고 대기를 표로 보여 줌, 이상하면 빨간 글자로 안내
- [ ] (N) C21 `2_수집.*` — PRD §8 목록 + 실행 시각·PC 이름·tbiz 443 연결 시험 결과 → 바탕화면 zip, 마지막에 "이 파일을 전달하세요: <경로>"
- [ ] (N) C21 `rtms_api_test` 선택 인자
- [ ] (메인) 절차서 `scripts/tbiz_check/절차서.md` — 준비물, 단계(설치 → 준비 → 앱 ①② → 수동 업데이트 → 자동 업데이트 → ④ 확인 → S11 → S14 → 수집), 단계마다 볼 것과 기대 결과, 서버팀 요청 항목(실제 zip 등록·SHA-256)
- [ ] (메인) 개발용 설치 파일 `make_installer.ps1 -Dev`(1.0.2) + 업데이트 zip(`-Dev -Version 1.0.3 -UpdatePackage`, `1.0.4`) → `installer\dev_out\`, SHA-256 기록
- [ ] (메인) 수집 스크립트를 이 PC에서 한 번 돌려 zip 구조 확인(가짜 서버 덤프 포함)

**V1 기록 (P50-4 스크립트, 에이전트 N, 2026-11-05)** — `scripts/tbiz_check/1_준비.*`·`2_수집.*`·`_공통.ps1`(공통 함수 — 폴더째 복사), `rtms_api_test.ps1`·`.bat` 선택 인자(`-HostUrl` 추가 — 가짜 서버로 시험용). 요청에 없던 것(수용): 빌드 종류 판정(exe 문자열 — 덤프 있는 개발용 / 이전 개발용 / 배포본), Win7용 연결 시험(DNS → TCP 5초 → TLS 1.2 핸드셰이크, `Test-NetConnection` 없음), 수집 사본의 JWT 가림(원본 로그 그대로), zip 항목 `/` 구분자. 이 PC 실행: `1_준비`(설치본 배포 빌드·tbiz 불가 → 빨간 줄 2개 정상), `rtms_api_test` 가짜 서버로 `-Steps download -AcceptDownload application/json`(평소 200·strict 406)·`-Steps confirm -TermNo 010000160000GIRO`(300 JSON)·인자 없음(기존 동작), `2_수집` 7초·항목 63개. 레지스트리·임시 결과는 원복. Win7은 WMF 5.1이 필요(PowerShell 2.0이면 안내 후 종료). 메인 확인: 파일 목록·`.bat`·인자 선언 확인.

## P50-5. 마무리 (메인, V3)

- [ ] 빌드(일반·배포·로딩창 exe) 경고 0, 하네스 4종 self·mock 직접 재실행, 의존 방향 grep, 일반 빌드 exe 내장 매니페스트 `requireAdministrator`·`app.manifest` diff 0
- [ ] PRD §10 남은 항목 정리(확정 / "확인 불가 — 사유" / "통신 PC 실측 대기"), ROADMAP 작업 항목·상태, 이 문서 검증 기록·인계
- [ ] 사용자 보고 → **멈춤**(커밋은 사용자 확인 뒤)

## 검증 기록 — V3 (P50-5, 2026-11-05 메인, 개발 PC 쪽)

- 빌드: 솔루션 `--no-incremental` 경고 0·오류 0(프로젝트 5개), 배포(`-p:KftcDistribution=true`, 출력·중간 폴더 스크래치) 경고 0·오류 0.
- 하네스(스크래치 `n_runall.ps1`, 32비트 리플렉션·자식 AppDomain, 가짜 서버 18195) 4종 × self·mock **전부 통과**: `--rtms-test` self 138 + 62 / mock 19개·166, `--update-test` self 104 / mock 19개·129, `--update-ui-test` self 136 / mock 15개·74, `--update-auto-test` self 62 / mock 7개·76.
- 배포 exe `RTMS_DUMP` 0건(대소문자 구분, UTF-16 두 정렬) / 일반 빌드 exe 2건. 배포 exe의 소문자 `rtms_dump`는 정리기의 폴더 이름(L-1, 허용).
- 의존 방향: `Protocol/Rtms`·`Services/Update`에서 `System.Windows`·`ViewModels`·`Views` 참조 0건.
- 일반 빌드 exe 내장 매니페스트 `requireAdministrator`(asInvoker 아님), 저장소 `app.manifest` diff 0. 이번 Phase는 asInvoker 사본·화면 확인을 쓰지 않았다(화면 변경 없음).
- 통신 PC 자료(`installer\dev_out	biz_check_20261105\` 묶음 — 설치 파일·서버 등록 zip 3개·스크립트·`SHA256SUMS.txt`): `KFTCTaxCAP_Setup_1.0.2_dev.exe`(0102 zip과 함께 다시 빌드, SHA-256 `d7cbeee5…a97940`), `KFTCTaxCAP_Update_0102.zip` 25,407,023바이트 `2408d6da…d0571de`(하향 시험용, 사용자 요청), `KFTCTaxCAP_Update_0103.zip` 25,407,646바이트 `72d1735a…32b8f6ba`, `KFTCTaxCAP_Update_0104.zip` 25,407,485바이트 `ce259481…216eda98`(전체 값은 절차서).
- 이 PC에서 하지 못한 것: 앱으로 tbiz ①~④·수동·자동 업데이트, S11, S14, 실제 zip SHA-256(통신 PC 실측 대기 — 절차서), Win7.
- 참고: 작업 중 `docs/app_update/api/POS 로그 전송 API 설계서_v0.23_수정안.xlsx`의 수정 시각이 14:13으로 바뀌었다. 메인·에이전트가 고친 파일이 아니라서 손대지 않았다(사용자 확인 필요).

## Phase 50 → 완료까지 인계 (통신 PC 실측 뒤)

1. 사용자가 통신 PC에서 `scripts/tbiz_check/절차서.md`대로 시험하고 `KFTCTaxCAP_tbiz_<시각>.zip`을 가져온다. 새 세션은 zip의 `요약.txt` → `rtms_dump\`(요청 하나 = 파일 하나, `## 판별 결과`) → `logs\_UPDATE_lines.txt` → `rtms_test\` 순서로 본다.
2. 결과에 따라 결정할 것:
   - **S11** — 2-1이 multipart `000`이면 앱 Accept 유지. 406 등이면 2-2 값으로 바꾸는 작은 후속 작업(사용자 확인 뒤).
   - **S14** — 모양만 기록한다(앱은 어느 쪽이든 멈춤).
   - **S5** — ③ 덤프의 `fileProgHash`와 받은 파일 SHA-256이 같은지 본다.
3. PRD §10 정리 표와 ROADMAP Phase 50 상태를 갱신한다. 수동·자동 업데이트가 tbiz에서 끝까지 되고 ④가 `000`이면 Phase 50 완료.
4. 공개 API(Phase 50): `RtmsResponseClassifier.BrokenJsonDetailPrefix`, `RtmsOutcome.Rejected(..., detail:)`, `Services/Update/RtmsDump`(`IsCompiledIn`, `EnabledOverride`, `DirectoryOverride`, `LastWrittenPath`), `LogPaths.RtmsDumpFolderName`. 가짜 서버 시나리오 `confirm-300`·`confirm-300-broken`·`download-accept-strict`, ④ 등록 쌍 검사.
5. 열린 위험(변함없음): 백신 탐지(PRD §9 #12), Win7, 실제 `reg_no`·`term_no`(S6).

**추가(2026-11-09, 사용자 요청)**: 통신 PC 첫 설치 때 "Visual C++ 런타임 설치 중..."에서 오래 머물러 멈춘 것처럼 보인다는 지적(조용한 설치라 진행 표시가 없음, 처음 한 번만). `installer/KFTCTaxCAP_Setup.iss` [Run] 상태 문구를 "Visual C++ 런타임 설치 중... (처음 한 번, 몇 분 걸릴 수 있습니다)"로 바꿨다(이 Phase의 ".iss 손대지 않음"의 예외 — 문구만). ISCC 컴파일은 스크래치 출력으로 확인했다(종료 코드 0). 이번 tbiz 시험은 기존 묶음(`tbiz_check_20261105`, 바꾸기 전 문구)으로 진행하고, 다음 설치 파일 빌드부터 반영된다.

**수정(2026-11-09, 통신 PC 1단계 결과)**: `1_준비`가 이번 개발용 설치본(`1.0.2+85d7358-dirty`)을 "원본 덤프 없는 이전 빌드"로 잘못 판정했다. 원인: `_공통.ps1` `Get-BuildKind`가 exe를 UTF-16 **짝수 정렬로만** 읽었는데, 개발용 exe의 `RTMS_DUMP`는 홀수 바이트 위치에 있다(이 PC Debug exe 실측: 짝수 -1 / 홀수 701290). 두 정렬을 모두 찾게 고쳤다. 배포본에도 `RTMS_BASE_URL` 문자열 1건(하네스 문구)이 있어 "이전 개발용"과 "배포본"은 문자열로 가를 수 없으므로 `Dump` / `NoDump` 두 가지로 합쳤다. 확인: Debug exe → `Dump`, 이 PC 설치 배포본 → `NoDump`. 묶음 `tbiz_check_20261105\tbiz_check\_공통.ps1`도 교체했다. 앱·설치 파일은 바뀌지 않았다.

## 통신 PC 1차 실측 반영 (2026-11-09, `KFTCTaxCAP_tbiz_20261109_160226.zip`)

**실측 결과**(스크립트 `rtms_test_*` + 앱 원본 덤프):

| 항목 | 결과 |
|---|---|
| S5 ③ 해시 | 0102·0103·0104 모두 `fileAttachment` SHA-256 = 등록 zip = `fileProgHash` — **확인** |
| S11 ③ Accept | `application/json` → **HTTP 200 `text/plain;charset=UTF-8` "요청하신 작업을 진행하는 중 내부 오류가 발생했습니다."**(2-1, 앱 A 2회 동일). `multipart/form-data`(1-2~1-4)·`multipart/form-data, application/json`(2-2) → multipart `000` |
| S14 ④ 거절 | 16자리 `term_no` → `Content-Type: application/json;charset=UTF-8`, `{"respCode":"323","respMessage":"터미널 정보 없음","nonce":null}` — 정상 JSON(S12 깨진 모양 안 나옴), 코드 `300` → `323` |
| ①② 앱 | `000`, 최신 0104, 내역 0103·0104 |

**결정(2026-11-09 사용자 확정)**

| # | 항목 | 결정 |
|---|---|---|
| D6 | 앱 ③ Accept | ③만 `multipart/form-data, application/json`(2-2 실측 값 — ③ 거절이 JSON으로 와도 받을 수 있게). ①②④는 `application/json` 유지 |
| D7 | 가짜 서버 ④ 검사 코드 | C16의 `300 잘못된 요청` → `323 터미널 정보 없음`(정상 JSON). `confirm-300`·`confirm-300-broken` 시나리오는 S12 실측 모양 방어 시험으로 그대로 |

**계약 변경**

| # | 변경 |
|---|---|
| C16' | `term_no` 길이 > 10 또는 미등록 쌍 → `HTTP 200` + `Content-Type: application/json;charset=UTF-8` + `{"respCode":"323","respMessage":"터미널 정보 없음","nonce":null}`. 검사 순서·요청 기록 이유는 C16 그대로 |
| C18' | `download-accept-strict`: 조건(Accept 판정·토큰보다 먼저)은 C18 그대로, 응답만 실측 모양으로 — `HTTP 200` + `Content-Type: text/plain;charset=UTF-8` + 본문 `요청하신 작업을 진행하는 중 내부 오류가 발생했습니다.`(기존 필드 누락 text 내부 오류와 같은 문구). 평소(normal)는 계속 Accept를 보지 않음(D2) |
| C21 | 앱 상수 `RtmsConstants.AcceptDownload = "multipart/form-data, application/json"`, `RtmsClient`는 ③만 이 값 |

**작업**

| Task | 담당 | 내용 |
|---|---|---|
| P50-6 가짜 서버 | 새 에이전트(Opus, **앱 코드 열람 금지**) | C16'·C18' — `src/KFTCTaxCAP.RtmsMock/`만 |
| P50-7 앱·하네스 | 메인 | C21, 자체 시험·mock #1·#14·#17 기대값, `rtms_api_test.ps1` 기본 ③ Accept를 앱 값으로, PRD §3.1·§10(S5·S11·S14) |
| P50-8 재배포 | 메인 | 개발용 설치 파일·0102/0103/0104 zip 다시 만듦(**하향 1.0.3 → 1.0.2는 1.0.3 앱이 ③을 보내므로 서버 zip도 새 코드여야 함**) → 사용자가 서버 등록 교체(해시 바뀜) → 통신 PC 3단계 재시험 |

**P50-6~8 결과 (2026-11-09)**
- P50-6(새 에이전트, 앱 코드 열람 없음): `MockConstants`(`Resp323`·`Msg323`), `RtmsHandler`(`Confirm323Json`, strict 실패 → 기존 `TextError` 재사용), `MockState` 설명. 원본 HTTP로 323 본문·Content-Type 바이트 일치, strict `application/json` → text/plain(필드 누락 응답과 같은 바이트), 잘못된 토큰보다 먼저, `confirm-300` 회귀 없음 확인.
- P50-7(메인): `RtmsConstants.AcceptDownload`, `RtmsClient` ③만 그 값. 하네스 — 자체 시험 상수 검사, mock #1 ③ Accept, #14 `323`, #15 `C17Body`, #17 전면 수정(앱 ③ 통과 + 직접 요청 경계 8가지 + 이 응답의 앱 판별 Malformed). `rtms_api_test.ps1` 기본 ③ Accept = 앱 값. 절차서 2-1·2-3 갱신. PRD §3.1 헤더·§10 S5·S11·S14.
- 검증: 솔루션 빌드 경고 0. rtms self 138+62 / mock 19 시나리오 167건, update self·mock 129건(19 시나리오), ui 136/74, auto 62/76 — 전부 통과.
- P50-8: `make_installer.ps1 -Dev -Version 1.0.2|1.0.3|1.0.4 -UpdatePackage` → `installer\dev_out\tbiz_check_20261109\`. 빌드 exe에 `multipart/form-data, application/json`·`RTMS_DUMP` 있음, 매니페스트 `requireAdministrator`. 저장소 `app.manifest` 변경 없음. 11-05 묶음은 `이전시험_20261105_Accept수정전\`로 옮김.
  - 0102 `ee0097e0…68fa04fa`(25,407,256) · 0103 `7a5714aa…5a48c3e35`(25,407,323) · 0104 `c1e2d8cb…ab83e20f`(25,407,535) — 정본은 `SHA256SUMS.txt`·절차서

**S6 진행 (2026-11-10)**: 서버팀이 DB를 고쳐 `term_no` 16자리를 받을 수 있게 됨(사용자 전달). 순서(사용자 확정): 통신 PC 스크립트 `rtms_api_test.bat -Steps confirm -RegNo 2208201439 -TermNo 010000160000GIRO`로 `000` 확인 → `UpdateIdentity.RegNo`·`TermNo`를 실제 값으로 → 가짜 서버 등록 쌍·하네스 기대값 → 설치 파일·zip 3개 다시 만듦 → 서버 등록 → 앱 시험 A·B·C. `tbiz_check_20261110` 묶음은 서버에 올리지 않고 대기.

**S6 실측 (2026-11-10 13:38, 통신 PC 스크립트)**: 서버팀 DB `term_no` → `VARCHAR2(16)` 뒤 `reg_no=2208201439`·`term_no=010000160000GIRO` → ④ `{"respCode":"000","respMessage":"정상 완료","nonce":null}`(JSON). 13:28 `reg_no` 오타(9자리)는 `323`.

| # | 결정(2026-11-10 사용자 확정) |
|---|---|
| D8 | 앱 ④ `reg_no`·`term_no` = 실제 값 `2208201439`·`010000160000GIRO`(PRD §3.5·§10 S6 "제한이 풀리면 교체") |
| D9 | 가짜 서버 등록 쌍 = 실제 쌍 **하나만**, `term_no` 길이 제한 10 → 16(초과·미등록은 C16' `323` 그대로) |

| Task | 담당 | 내용 |
|---|---|---|
| P50-9 가짜 서버 | 새 에이전트(앱 코드 열람 금지) | D9 |
| P50-10 앱·하네스·문서 | 메인 | `UpdateIdentity` 상수, mock #14 경계(16자리 통과·17자리·옛 테스트 쌍 → 323), PRD §3.5·§10 S6, 스크립트 기본값 |
| P50-11 재배포 | 메인 | 설치 파일·zip 3개 다시 만듦 → 서버 등록 → 앱 시험 A·B·C |
- **P50-9~11 결과 (2026-11-10)**: 가짜 서버(새 에이전트, 앱 코드 열람 없음) — `MockConstants` 등록 쌍 = 실제 쌍, `TermNoMaxLength` 16. 원본 HTTP로 실제 쌍 `000`(61바이트), 옛 테스트 쌍·17자리·엇갈린 쌍 `323` 확인. 앱 — `UpdateIdentity.RegNo`·`TermNo` 실제 값, 자체 시험·mock #1·#14(17자리·옛 테스트 쌍·9자리 오타·16자리 미등록 → 323), 스크립트 기본값, PRD §3.5·§10 S6, 절차서. 하네스 전부 통과(rtms self 138+62 / mock 170, update 104/129, ui 136/74, auto 62/76). 설치 파일·zip 다시 만듦 → `installer\dev_out\tbiz_check_20261110\`(오전 묶음은 `이전시험_20261110_테스트쌍\`). 0102 `b012495f…5040dcf0` · 0103 `4b16193e…a2ef178d` · 0104 `4847e749…08652a74`.

## 통신 PC 실기 개선 (2026-11-10, 수동 업데이트 A 완료 뒤 사용자 요청)

| # | 요청 | 결정(사용자 확정) | PRD |
|---|---|---|---|
| D10 | 업데이트 버튼 글씨가 눌려 보임 | 원인: 일반 화면 `ReaderBottomBtnH` 32 − 여백 `16,8`(위아래 16) − 테두리 2 = 글씨 공간 14px < Pretendard 굵은 14 줄 높이(≈17). **`Layout.xaml` `ReaderBottomBtnPadding` → `16,2`**(컴팩트와 같음) — 이 키를 쓰는 아래 버튼 전부(업데이트 창·전체 내역·가맹점 설정·리더기 설정) | §5.6 표 |
| D11 | 설치 단계 진행률을 알 수 없음 | **실제 진행률 + 경과 시간** — 로딩창 exe가 Inno 설치 로그(`/LOG=`)를 읽어 파일 복사 진행을 막대로. 로그가 설치 중에 써지지 않으면 단계 문구 + 경과 시간(흐르는 막대 유지)로 바꾸고 보고 | §5.6 표 |
| D12 | 수동 업데이트 완료를 놓침 | **수동 업데이트 뒤에는 알림창(확인 버튼)**, 자동은 오른쪽 아래 카드(5초) 그대로 | §5.6 표 |

**계약**

| # | 내용 |
|---|---|
| C22 | `Layout.xaml` `ReaderBottomBtnPadding` = `16,2`. 다른 키·컴팩트 값은 그대로. 실화면(일반 1920×1080)에서 네 창 아래 버튼 글씨가 잘리지 않음을 캡처로 확인 |
| C23 | 로딩창 exe 3단계: 설치 로그를 주기적으로(≤500ms) 읽어 진행률 = 복사한 파일 수 / 예상 파일 수(예상 = 설치 전 앱 폴더 파일 수, 없거나 0이면 진행률 없이 문구만), 99%에서 멈춤(종료 코드 받으면 끝). 막대 아래 설명에 "파일 복사 중 12/21" 같은 현재 단계 + 경과 시간 `m:ss`. 로그를 못 읽으면(없음·잠김·형식 다름) 지금처럼 흐르는 막대 + 경과 시간. 로그 읽기 실패는 설치를 막지 않는다. 앱 로딩창과 같은 디자인 유지(새 요소는 같은 토큰·글꼴) |
| C24 | 수동·자동 구분: 앱이 핸드오프 때 `UPDATE` 키에 기동 경로(수동/자동)를 남기고, 새 앱이 기동 때 `INSTALL_RESULT`와 함께 읽고 지운다. 수동 → `AlertDialog`(Success/Error, 카드와 같은 제목·본문·조사), 홈 창이 뜬 뒤 그 위에. 자동·값 없음 → 지금 카드. 실패(롤백)도 같은 규칙 |

**작업**

| Task | 담당 | 내용 |
|---|---|---|
| P50-12 | 에이전트(Opus) | C22 + C24 — 앱(`src/KFTCTaxCAP/`), 하네스 기대값, 스크래치 asInvoker 사본으로 실화면 캡처(`--update-gallery` 등) |
| P50-13 | 에이전트(Opus) | C23 — 로딩창 exe(`src/KFTCTaxCAP.Updater/`). 먼저 스크래치에서 작은 Inno 시험 설치 파일로 로그가 설치 중에 써지는지·줄 모양 실측 |
| P50-14 | 메인 | 확인·하네스·재빌드(설치 파일·zip 3개) → 서버 등록 → 통신 PC 재시험 |
- **P50-12 결과**: `Layout.xaml` 여백 `16,2`(글씨 공간 26px) — 업데이트 창·오류 상태·전체 내역·가맹점 설정·리더기 설정 일반 화면 캡처 잘림 없음. `UPDATE\PENDING_TRIGGER`(`manual`|`auto`, REG_SZ) — 엔진이 `PENDING_VER`와 같은 잠금 안에서 쓰고, 대기 삭제·원복·④ 보고기(`INSTALL_RESULT`와 함께)에서 지움. 새 앱은 `INSTALL_RESULT` 바로 뒤에 읽고 `manual` + 홈 기동 → `AlertDialog`(홈 창 owner, `ApplicationIdle` 뒤), 그 밖(auto·없음·알 수 없는 값·트레이) → 카드. 갤러리에 수동 성공·실패 알림창 추가. 실제 재기동 경로 화면은 통신 PC에서 확인(이 PC는 사용자 앱 실행 중이라 단일 인스턴스).
- **P50-13 결과**: Inno 6.7.1 시험 설치로 실측 — 설치 로그는 **설치 중 실시간**(시작 1.5~2.2초 뒤 생성, 파일마다 `-- File entry --`·`Dest filename:` 줄), `Installation process succeeded.`가 `[Run]`보다 먼저. 로딩창 exe `InstallProgress.cs` — 250ms마다 새 부분만 읽음(반쪽 줄 보류, 읽기 실패는 기록만), 진행률 = 앱 폴더로 가는 `Dest filename` 수 / 설치 전 앱 폴더 파일 수(하위 폴더·`unins*.dat` 제외, Inno 임시 폴더 파일 제외), 99% 상한, 막대 오른쪽 "굵은 % · 경과 m:ss"(앱 로딩창 2단계 "% · MB" 자리). 문구: 설치를 준비하는 중 / 파일 복사 중 n/N / 설치를 마무리하는 중 / Visual C++ 런타임 설치 중. updater 로그에 기준·요약 줄(실시간 여부·복사 수·첫/마지막 파일 시각·전체 시간). Debug 전용 `--demo [compact] install`.
- **확인(메인)**: 솔루션 빌드 경고 0, 하네스 9종 통과(rtms self 138+62 / mock 170, update 116/135, ui 136/75, auto 80/78). 캡처 직접 확인(업데이트 창 버튼·수동 성공 알림창·설치 16/21 76%·마무리 99%).
- **P50-14 재배포 (2026-11-10)**: 문구 4개 사용자 확정(그대로). `make_installer.ps1 -Dev` 1.0.2/1.0.3/1.0.4 → `installer\dev_out\tbiz_check_20261110_개선\`(B·C 시험 중인 `tbiz_check_20261110\`은 그대로 둠). exe에 ③ Accept·실제 쌍·`PENDING_TRIGGER`·`RTMS_DUMP`, 로딩창 exe에 설치 진행 문구, 매니페스트 `requireAdministrator`. 0102 `e40e9292…1552662e` · 0103 `06b0414f…0818344` · 0104 `8a9c4906…58252f8ec`.
- **D13 (2026-11-10 사용자 확정)**: .NET Framework 4.8은 설치 파일에 넣지 않는다 — 지금처럼 `InitializeSetup`에서 확인만(없으면 안내 후 중단). 업데이트 zip 크기(+약 110MB)를 늘리지 않기 위함. VC++ 런타임만 포함.

## 통신 PC 실측 2차 (2026-11-10 15:17~15:20, `KFTCTaxCAP_tbiz_20261110_152010.zip`, 개선판 묶음)

| 항목 | 결과 |
|---|---|
| A 수동 1.0.2 → 1.0.3 | ③ multipart `000`, 크기·SHA-256 = `fileProgHash`, 설치 종료 코드 0(13.9초), 새 앱 1.0.3, ④ `000`(실제 쌍, `term_unique_no=10481456903`), **알림창(Manual) 표시 → 확인으로 닫힘** |
| B 하향 1.0.3 → 1.0.2 | 같음(14.0초), ④ `000`, 알림창 |
| C 자동 1.0.2 → 1.0.4 | 확인 로딩창 → ③ → 설치(14.0초) → 1.0.4, ④ `000`, **카드(Auto)** |
| 설치 진행률 | 설치 로그 **실시간으로 읽음**(199/199). 준비 7.3초 → 파일 복사 약 2초 → 마무리 약 4.5초. **결함: 복사 수 23(예상 20)** — 바로가기 3개([Icons])도 `Dest filename:` 줄을 남김 → 끝에서 "21/20~23/20"이 잠깐 보였을 것 |
| 아래 버튼 여백 | 사용자 화면 확인(대화) |
| tbiz 443 진단 | 이번엔 성공(TLS 1.2, 70ms) — 앞선 실패는 일시적 |

- **수정**: `InstallLogTracker` — `-- File entry --` 안의 `Dest filename`만 센다(`-- Icon entry --` 등 다른 항목은 제외). 실측 모양 가짜 로그(파일 20 + vc_redist + 바로가기 3 + Run)로 20개 확인. 하네스 9종 통과. 설치 파일·zip 다시 만듦 → `installer\dev_out\tbiz_check_20261110_v2\` — 0102 `5d474563…0a33e18` · 0103 `76fc035e…cdb2b2` · 0104 `3c396ad3…79f5af9`.
- **참고(이번에 고치지 않음)**: ① `%TEMP%\KFTCTaxCAP_update\<시각>\` 정리가 로딩창 exe가 아직 떠 있을 때 돌아 WARN(`UnauthorizedAccessException`) — 그 회차 폴더(로딩창 exe 약 8MB)가 다음 업데이트까지 남음. ② 통신 PC에 `KFTCTaxCAP270912.log`(2027-09-12) — PC 시계가 한때 2027년이었고 그때 90일 정리가 3건 지움(앱 결함 아님).
- **D14 (2026-11-10 사용자 확정)**: 설치 단계 경과 시간 표시 뺌 — %만(파일 복사 중), 준비·마무리는 흐르는 막대 + 문구, 끝나면 100%. 시험 설치 파일(파일 20 + 바로가기 3 + vc_redist + Run) 데모로 "복사 20개(예상 20개)"·화면 확인. 하네스 9종 통과. 묶음 `tbiz_check_20261110_v3` — 0102 `37e0291f…586002b4` · 0103 `35ee7c37…0f873d` · 0104 `0a866c60…08e9966`. 무한 대기 방지(기존): 앱 종료 대기 30초, 설치 5분(TIMEOUT → 앱 재실행·실패 알림), 새 앱 준비 60초(+Mutex 뒤 10초), 진행률 읽기 예외는 진행률 없이 계속.

## 통신 PC 풀테스트 (2026-11-10 16:15~16:30, `KFTCTaxCAP_tbiz_20261110_163035.zip`, v3 묶음)

| 시험 | 결과 |
|---|---|
| 수동 1.0.2 → 1.0.3 | ③ `000`·설치 0(14.2초)·④ `000`·알림창(Manual) 확인 |
| 하향 1.0.3 → 1.0.2 | 같음(13.9초), 알림창 |
| 자동(일반 실행) 1.0.2 → 1.0.4 | 확인 로딩창 → 설치(12.6초) → ④ `000` → 카드(Auto) (16:15에도 한 번 더 같은 결과) |
| 수동 하향 1.0.4 → 1.0.2 | 같음(13.7초), 알림창 |
| **트레이 기동(재부팅) 자동** 1.0.2 → 1.0.4 | 기동 모드 `tray`로 확인 시작 → 설치(34.4초, 부팅 직후라 느림) → 재실행 `--tray`(app_state.txt) → ④ `000` → 카드(Auto) |
| 설치 진행률(v3) | 6회 모두 "실시간으로 읽음, 앱 폴더 파일 복사 **20개(예상 20개)**" — 바로가기 제외 수정 확인 |
| 업데이트 뒤 결제 포트 | `127.0.0.1:8002 LISTENING`(PID = 업데이트된 앱), KioskSim 501008 → VAN `nRet=0` → 키오스크 응답(업무 코드 311) 왕복 정상 |

- 참고: 통신 PC에 `0.0.0.0:8002`를 여는 **다른 프로세스(PID 19100)**가 함께 떠 있음 — 이 앱은 `127.0.0.1:8002`라 둘 다 열리고, 로컬 요청은 이 앱으로 옴(위 501008). 원본 원캡 등 다른 프로그램일 수 있음 — 운영 PC에서는 겹치지 않게 확인 필요.
- 남은 WARN(기존): `%TEMP%\KFTCTaxCAP_update\<시각>\` 정리 실패(로딩창 exe 사용 중) — 회차마다 1개 남고 다음 정리 때 지워짐.
- **D15 (2026-11-10 사용자 확정)**: 로딩창 로고(앱 `UpdateProgressWindow`·로딩창 exe `UpdaterWindow`)를 금융결제원 CI 마크 이미지 그대로로(로딩창 exe는 앱 원본 png를 링크 Resource로 — 복사본 없음, exe +약 120KB). 업데이트 창 아이콘은 그대로. 데모 캡처 확인, 하네스 9종 통과. 묶음 `tbiz_check_20261110_v4` — 0102 `1802393d…6912ded3` · 0103 `9b9ab18f…7bdf3f7a` · 0104 `2a4cf07c…68be3c6`.
