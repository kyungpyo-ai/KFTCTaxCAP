# 실행계획서: 프로그램 버전 업데이트 (7차 범위)

> `PRD.md`(무엇을) → `ROADMAP.md`(순서) → **이 문서(Task 단위 지시·완료 조건)**. 각 Phase의 절은 그 Phase
> **착수 직전**에 작성한다. 현재 작성된 절: **Phase 46(작성·완료 2026-11-02)**.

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

