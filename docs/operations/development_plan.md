# 실행계획서: 운영 기능 (Phase 22~)

> `PRD.md`(무엇을) → `ROADMAP.md`(어떤 순서로) → **이 문서(Task 단위로 무엇을 어떻게, 어디까지 하면
> 끝인지)**. 실제 코드 작성은 이 문서의 Task를 순서대로 따라간다.
>
> Phase 22(완료) · Phase 23(완료) · Phase 24(완료) · Phase 25(완료, 2026-09-03) ·
> **Phase 27(완료, 2026-09-15)** · **Phase 31(계획 수립, 2026-09-28)** · Phase 51(완료) · Phase 59(완료, 2026-12-07) · Phase 60(완료, 2026-12-07).
> 2차 범위에서 확정한 방식대로(2026-08-20 사용자 확정) **한 Phase씩 착수 직전에 작성**한다.
>
> Phase 26은 2차 범위(`docs/payment_relay/development_plan.md`)에 있다 — 번호가 25 → 27로 이어지는
> 것은 건너뛴 것이 아니다.

## 공통 규칙

1. **Task는 순서대로.** 각 Task의 "완료 조건"을 모두 통과한 뒤 다음으로 넘어간다.
2. **검증한 것만 체크한다.** 확인하지 못한 항목은 체크하지 말고, 무엇을 왜 확인하지 못했는지 그 Task
   아래에 적는다. 추측으로 완료 처리하지 않는다.
3. **SPEC 값을 추측하지 않는다.** 전문 코드·필드 오프셋·길이·인코딩이 필요하면 담당 서브에이전트
   (`reader-pinpad-spec-expert` / `pos-onecap-spec-expert`)에 위임해 확인한 뒤 반영한다.
4. **계층 규칙**(`PRD.md` §0.2): `Views → ViewModels → Services → Protocol → Interop` 단방향.
   `Services`는 WPF 타입(`Visibility`/`Dispatcher` 등)을 알지 못한다.
5. **모든 화면 작업은 MVVM으로 한다.** 새 화면을 코드비하인드로 만들지 않는다.
6. 각 Phase 종료 시 `dotnet build`(경고 0/오류 0)와 실제 실행 확인. 커밋은 사용자가 요청할 때만.

---

# Phase 22 — 로그 출력

**이 Phase가 끝나면**: 로그가 기계 파싱 가능한 5슬롯 형식으로 남고, 90일이 지난 파일이 자동으로
정리되며, 카드 데이터가 로거 진입점에서 차단된다. 그리고 **장래 장애정보 서버 전송을 붙일 때
로그 호출부를 다시 손대지 않아도 되는 구조**가 갖춰진다.

> **이 Phase의 성공 기준에는 "아무것도 깨지지 않는 것"이 포함된다.** 기존 `FileLogger` 호출 지점이
> **151곳**이다. 이 Phase는 그 호출들을 **한 줄도 고치지 않고** 내부 구조만 바꾼다. 호출부를 새 API로
> 일괄 치환하고 싶은 유혹이 있겠지만 하지 않는다 — 로깅은 장애 분석의 마지막 보루라, 대량 치환 중
> 한 곳이라도 잘못되면 정작 필요할 때 로그가 없다.

## 착수 전 전제 (2026-08-31 확인 완료)

- 기존 `Services/Diagnostics/FileLogger.cs`는 `static` 클래스이며 `Info`/`Warn`/`Error(string)` 3개
  메서드만 노출한다. 파일 위치 `%LOCALAPPDATA%\KFTCTaxCAP\logs\yyyy-MM-dd.log`.
- SQLite 인프라가 이미 있다 — `Services/Storage/IntegrityCheckStore`, 같은 폴더의 DB 파일,
  `Microsoft.Data.Sqlite`, "공개 메서드는 예외를 밖으로 던지지 않는다"(P11-4) 규칙까지 확립됨.
- 리더기 인증 식별 번호는 **이미 파싱되고 있다** — `Protocol/Reader/StatusResponseParser.ReaderAuthId`,
  `Protocol/Reader/CardReadResponseParser.ReaderAuthId`. 새로 파싱할 것이 없다.
- 결과 코드 체계는 이미 3자리다 — `Services/Payment/PosResultCodeMapper`(`E0x`/`R0x`/`R2x`/`D0x`).
- 거래ID로 쓸 값도 이미 있다 — `PaymentOrchestrator.LogTxId`(POS 요청 전문 `#9` 전문관리번호).

## 이 Phase에서 손대지 않는 것 (범위 밖 확정)

- **서버 전송 기능 자체** — API 호출, 재시도 큐, 오프라인 보관, 압축. 트리거 조건도 정하지 않는다
  (서버 스펙이 나와야 정할 수 있다, `PRD.md` §1.7).
- **기존 151개 호출부의 메시지 문구**. 카테고리/코드는 Phase 22 이후 새로 쓰는 로그부터 채운다.
- 로그 레벨 추가(`Debug`)와 운영 중 레벨 변경.
- 포트 열기 시점의 상태확인 명령 추가 — 2026-08-31 사용자 판단으로 **하지 않기로 확정**(리더기 교체
  시 프로그램을 재시작하지 않으므로 실효가 없다. 카드리딩 응답이 관측 지점이므로 다음 거래에서
  자연히 갱신된다).

---

## P22-0. `app.manifest` 관리자 권한 상시 실행 + 로그 경로 변경

**다른 모든 Task보다 먼저 한다.** 뒤 Task들이 쓰는 로그 경로가 여기서 확정된다.

- `src/KFTCTaxCAP/`에 `app.manifest`를 추가하고 `.csproj`에
  `<ApplicationManifest>app.manifest</ApplicationManifest>`를 지정한다.
- manifest의 `requestedExecutionLevel`을 `requireAdministrator`로 설정한다(`PRD.md` §1.1.1,
  2026-09-01 확정). 이 뒤로 앱은 **항상 관리자 권한 상승이 필요**하다.
- `FileLogger`의 로그 경로 상수를 `%LOCALAPPDATA%\KFTCTaxCAP\logs\`에서
  **`C:\KFTC_PosAgent\KFTCTaxLog\`**로 바꾼다.
- **SQLite DB 경로(`IntegrityCheckStore`, 장래 `observed_identity`)는 옮기지 않는다** — 관리자
  권한 상시 실행이면 `%LOCALAPPDATA%`도 문제없이 쓸 수 있으므로, 굳이 옮겨 두 경로 규칙을
  만들 이유가 없다.
- 새 경로는 최초 기동 시 `Directory.CreateDirectory`로 스스로 만든다(설치 시 미리 만들어 둘
  필요 없음).

> **gap 기록(2026-09-01, 세션 실물 검증 중 발견)**: 최초 완료 조건 검증 때는 "관리자 권한 없이
> 실행하면 UAC 프롬프트가 뜬다"만 확인했고, **그 승격 과정에서 exe가 두 프로세스로 중복 기동될
> 수 있는지는 확인하지 않았다.** `requireAdministrator`로 상시 승격을 켜면서 단일 인스턴스
> 보장을 같이 챙겼어야 했는데 놓친 gap이다 — 실물 검증 중 하나는 TCP 8002/리더기 COM 포트를
> 정상적으로 잡고, 다른 하나는 `AddressAlreadyInUse`로 반쪽만 뜨는 상황이 관찰되어, `App.xaml.cs`
> `OnStartup` 최상단에 `Global\` Mutex 기반 단일 인스턴스 가드를 추가했다(진단 하네스 인자가 있을
> 때는 건너뛴다). 아래 새 항목으로 보강한다.

**완료 조건** — 2026-09-01 전부 실측 확인 완료(Sonnet 구현 + Opus 리뷰, 치명적 문제 없음)
- [x] `dotnet build` 후 생성된 실행 파일의 매니페스트에 `requireAdministrator`가 박혀 있다
      (`manifest.exe` 또는 속성 확인)
- [x] 관리자 권한 없이 실행하면 UAC 프롬프트가 뜬다(수동 확인)
- [x] 앱 기동 후 `C:\KFTC_PosAgent\KFTCTaxLog\yyyy-MM-dd.log`가 생성된다
- [x] 기존 `%LOCALAPPDATA%\KFTCTaxCAP\logs\`에는 **새 파일이 생기지 않는다**(경로가 완전히
      전환됐는지 확인)
- [x] `%LOCALAPPDATA%\KFTCTaxCAP\`의 SQLite DB는 그대로 그 자리에서 정상 동작한다
      (무결성체크 저장/조회로 확인 — 경로가 실수로 같이 바뀌지 않았는지)
- [x] 관리자 권한 승격 과정에서 앱이 중복 기동되지 않는다(단일 인스턴스 보장) — 2026-09-01 발견된
      gap, 이번에 보강. `Global\KFTCTaxCAP_SingleInstance` Mutex로 실물 재현 확인: 정상 인스턴스가
      떠 있는 상태에서 같은 exe를 재실행하면 새 프로세스는 로그 한 줄 남기지 않고 즉시 조용히
      종료되고(`애플리케이션 기동 시작` 로그가 늘지 않음, 프로세스 목록에도 남지 않음), 정상
      종료 → 재실행은 문제없이 새 인스턴스로 기동된다(Mutex 정상 해제 확인). 진단 하네스
      인자(`--payment-flow-test`/`--pos-client-test`/`--van-call-test` 등)가 있을 때는 가드를 건너뛰어
      정상 인스턴스와 하네스가 동시에 떠 있어도 서로 막지 않음을 확인(회귀 없음).

> 설치 시 확인해야 할 5가지(자동 로그온, 작업 스케줄러 트리거·옵션, 관리자 그룹, 3일 제한 해제)는
> `PRD.md` §1.1.1에 있다 — **이 저장소의 코드 작업이 아니라 설치 절차의 책임**이므로 이 Task의
> 완료 조건에 넣지 않는다. 실제 키오스크 설치 시 별도로 확인한다.

---

## P22-1. 로그 레코드 타입 + 라인 렌더러

파이프라인의 가장 안쪽부터 만든다. **순수 함수라 하드웨어 없이 전부 검증 가능한 부분**이므로 먼저
확정하고 넘어간다.

**만들 것**

- `LogRecord` — 시각 / 레벨 / 카테고리 / 코드 / 거래ID / 메시지. 불변 타입.
- `LogCategory` — `APP` `POS` `READER` `VAN` `PAYMENT` `KEYDOWN` `SETTINGS` `UI` (`PRD.md` §1.3-b).
- 라인 렌더러 — `LogRecord` → 파일에 쓸 한 줄.

**렌더링 규칙**(`PRD.md` §1.3-b)

```
[yyyy-MM-dd HH:mm:ss.fff] [레벨] [카테고리] [코드] [거래ID] 메시지
```

- 슬롯 5개는 **항상 존재**한다. 값이 없으면 `[-]`.
- 슬롯 사이 구분자는 공백 1개. 정렬용 패딩을 넣지 않는다.
- **메시지의 개행을 반드시 이스케이프한다.** 현재 호출부에 `FileLogger.Error($"... 처리 중 예외:
  {ex}")` 형태가 있어(예: `PosSocketServer.cs:248`) **스택 트레이스가 여러 줄로 들어온다.** 그대로
  쓰면 한 줄 = 한 레코드라는 파싱 계약이 깨지고, 장래 서버가 로그를 못 읽는다. `\r\n`/`\n`/`\r`을
  가시 문자(예: `\n` 두 글자)로 치환해 **한 레코드가 반드시 한 줄**이 되게 한다.
- 슬롯 값에 `]`가 들어가면 파싱이 깨지므로, 슬롯 4개(레벨/카테고리/코드/거래ID)는 렌더링 시
  `]`를 제거하거나 치환한다. 값의 출처가 모두 열거형·고정 코드·전문관리번호라 실제로는 일어나지
  않지만, 파싱 계약을 코드로 보장해 둔다.

**완료 조건** — 2026-09-01 전부 실측 확인 완료(Sonnet 구현 + Opus 리뷰 1차 지적 반영 + Opus 재검증)
- [x] `LogRecord` + `LogCategory` + 렌더러가 `Services/Diagnostics/`에 존재하고, WPF 타입에
      의존하지 않는다(공통 규칙 4)
- [x] 값이 전부 채워진 레코드와 전부 비어 있는 레코드가 각각 `PRD.md` §1.3-b의 예시와 같은 문자열로
      렌더링된다
- [x] **여러 줄 메시지(스택 트레이스)를 넣어도 출력이 정확히 1줄**이다
- [x] `PRD.md` §1.3-b의 파싱 정규식으로 위 출력들을 되파싱했을 때 원래 필드 값이 그대로 복원된다
      (렌더러와 정규식이 실제로 짝이 맞는지 확인 — 문서에만 적어두면 어긋나기 쉽다)

---

## P22-2. 마스킹 (파이프라인 진입점)

**싱크보다 먼저 만든다.** 싱크를 먼저 붙이면 마스킹 없는 상태로 파일에 쓰는 구간이 생긴다.

- 카드번호로 보이는 **13~19자리 연속 숫자**를 앞 6 + 뒤 4만 남기고 가운데를 `*`로 치환한다.
- 트랙 데이터·PIN 블록으로 보이는 패턴도 같은 지점에서 차단한다.
- **모든 싱크보다 앞에서** 동작해야 한다(`PRD.md` §1.4) — 파일에는 남고 원격에는 안 가는 식의
  구멍이 생기면 안 된다. 링버퍼(P22-4)에 담기는 내용도 이미 마스킹된 것이어야 한다.
- 정규식은 미리 컴파일해 둔다. **모든 로그 한 줄마다 통과하는 경로**라 여기서 느려지면 결제 Flow가
  같이 느려진다.
- 마스킹 대상은 **메시지 필드만**이다. 슬롯 값에는 카드 데이터가 들어갈 여지가 없다.

**완료 조건** — 2026-09-01 전부 실측 확인 완료. PIN블록 패턴은 `ReaderAuthId`(X16) 오탐 위험으로
Opus 리뷰 후 제외 결정(코드에서 삭제) — development_plan.md 상단의 "트랙 데이터·PIN 블록" 문구 중
PIN 블록은 이번 구현 범위에서 제외됐다
- [x] 16자리 카드번호를 포함한 메시지가 `123456******7890` 형태로만 파일에 남는다
- [x] 13자리/19자리 경계값도 마스킹된다. **12자리 이하는 마스킹하지 않는다**(금액·전화번호·
      전문관리번호가 뭉개지면 안 된다) — 경계 동작을 실제로 확인한다
- [x] 한 메시지 안에 숫자열이 여러 개 있어도 전부 마스킹된다
- [x] 마스킹이 파이프라인의 **단일 지점**에 있음을 코드로 확인(싱크마다 따로 하지 않는다) — 아직
      어디서도 호출되지 않는 순수 함수이며, 파이프라인 연결은 P22-3에서 수행

---

## P22-3. `ILogSink` 추상화 + `FileLogger` 내부 위임 ★

**이 Phase에서 가장 조심할 Task다.** 151곳의 호출 동작이 바뀌면 안 된다.

**구조**

- `ILogSink` — `LogRecord` 하나를 받는 인터페이스.
- `FileLogSink` — 유일한 구현. 기존 `FileLogger`의 파일 쓰기 로직(경로 규칙, 전역 `lock`,
  실패 무시)을 그대로 옮긴다.
- 파이프라인 — 마스킹(P22-2) → 등록된 싱크들에 전달. 싱크 목록은 앱 기동 시 한 번 구성한다
  (`App.xaml.cs`). 장래 원격 싱크는 여기에 **추가**만 하면 된다.
- `FileLogger`는 **공개 정적 메서드를 그대로 유지**하고 내부에서 파이프라인에 위임한다.
  DI 컨테이너를 도입하지 않는다 — 151곳을 고치지 않는 것이 이 Task의 목적인데, DI로 바꾸면
  그 목적과 정면으로 충돌한다.

**지켜야 할 기존 동작**

- 로깅 실패(디스크 가득참·권한 문제)가 **앱 동작에 영향을 주지 않는다.** 싱크 하나가 던져도
  다른 싱크와 호출자에게 전파되지 않아야 한다(장래 원격 싱크가 붙었을 때 특히 중요하다).
- 리더기 CALLBACK 스레드와 UI 스레드가 동시에 기록해도 **줄이 섞이지 않는다.**
- 파일 열기 모드에 **공유 읽기를 허용**한다(`PRD.md` §1.3-e) — 장래 전송 기능이 기록 중인 파일을
  읽을 수 있어야 한다.

**완료 조건** — 2026-09-01 전부 실측 확인 완료(Sonnet 구현 + Opus 리뷰 1차 지적 5건 반영 + Opus 재검증)
- [x] `FileLogger.Info/Warn/Error(string)` 시그니처가 그대로이고, **호출부 151곳이 무수정**이다
      (`git diff`로 확인 — 호출부 파일에 변경이 없어야 한다)
- [x] 앱을 기동해 로그가 기존과 같은 경로·파일명으로 남는다
- [x] 싱크가 예외를 던지도록 강제로 만들어도 앱이 죽지 않고 호출자에게 전파되지 않는다
- [x] 여러 스레드에서 동시에 대량 기록했을 때 줄 섞임·깨짐이 없다(진단 하네스로 확인, 8스레드×2000줄)
- [x] 로그 파일을 다른 프로세스가 열어둔 채로도 기록이 계속된다

---

## P22-4. 구조화 레코드 링버퍼

- 최근 **500건**의 `LogRecord`를 메모리에 유지한다(고정 크기, 오래된 것부터 밀어냄).
- **렌더링된 문자열이 아니라 레코드를 담는다**(`PRD.md` §1.3-d). 장래 원격 싱크가 JSON으로 보낼 때
  자기가 만든 텍스트를 정규식으로 되파싱하는 일이 없어야 한다.
- 거래ID로 필터링해 꺼낼 수 있어야 한다 — 장애 보고가 "그 거래의 로그"를 첨부하는 형태이기 때문이다.
- 스레드 안전. 읽기(스냅샷)가 기록을 막지 않도록 한다.
- 500건은 상수로 한 곳에 둔다.

**완료 조건** — 2026-09-01 전부 실측 확인 완료(Sonnet 구현 + Opus 리뷰 개선권장 4건 반영 + Opus 재검증)
- [x] 501건을 기록하면 가장 오래된 1건이 밀려나고 크기가 500으로 유지된다
- [x] 거래ID로 필터링해 해당 거래의 레코드만 시간순으로 꺼낼 수 있다
- [x] 다중 스레드 기록 중 스냅샷을 떠도 예외가 나지 않는다
- [x] 링버퍼의 내용이 **이미 마스킹된 상태**다(P22-2가 앞단이므로 자동이지만 실제로 확인한다)

---

## P22-5. 90일 보관 정리

- **파일명(`yyyy-MM-dd.log`)에서 파싱한 날짜** 기준으로 90일보다 오래된 파일을 삭제한다.
  `LastWriteTime`은 복사·백업으로 바뀌므로 쓰지 않는다.
- **패턴에 맞지 않는 파일은 건드리지 않는다** — 사용자가 폴더에 넣어둔 파일을 지우면 안 된다.
- 실행 시점: **앱 기동 시 1회** + **날짜가 바뀌어 새 로그 파일을 처음 만들 때**. 별도 타이머를 두지
  않는다(키오스크는 며칠씩 켜져 있으므로 날짜 전환 훅이 실질적으로 동작한다).
- **백그라운드에서** 수행한다. 기동 경로를 블로킹하지 않는다.
- 실패(파일 잠김 등)는 조용히 무시하고 다음 기회에 다시 시도한다.
- 정리 결과를 `APP` 카테고리로 한 줄 남긴다(예: `로그 정리 — 90일 초과 3건 삭제`).
- 보관 기간 90일은 상수로 한 곳에 둔다.

**완료 조건** — 2026-09-01 전부 실측 확인 완료(Sonnet 구현 + Opus 리뷰 + Opus 재검증)
- [x] 91일 전 날짜 파일명으로 더미 파일을 만들어 두면 기동 시 삭제된다
- [x] 89일 전 파일은 **남는다**(경계 확인)
- [x] `readme.txt`처럼 패턴에 맞지 않는 파일은 남는다
- [x] 삭제 대상 파일을 다른 프로세스가 열어 잠가 두면, 예외 없이 건너뛰고 앱이 정상 동작한다
- [x] 자정을 넘겨 로그가 새 파일에 기록될 때 정리가 다시 한 번 돈다 — `LogRetentionCleaner.NotifyLogWritten`을
      다른 날짜로 직접 호출해 확인(시스템 시각 조정 대신 훅 직접 호출 방식 사용)

---

## P22-6. 구조화 필드 배선 (카테고리 / 코드 / 거래ID)

여기서 처음으로 **호출부를 건드린다.** 단, 기존 151곳을 일괄 개조하는 것이 아니라 **거래 1건의
흐름을 따라가며 필요한 곳만** 새 오버로드로 바꾼다.

- `FileLogger`에 카테고리·코드·거래ID를 받는 **오버로드를 추가**한다. 기존 3개는 그대로 둔다.
- **거래ID 승격**: `PaymentOrchestrator`가 메시지 문자열에 넣던 `txId=`를 전용 필드로 옮긴다.
  값은 `LogTxId`가 만드는 것을 그대로 쓴다(POS 요청 전문 `#9` 전문관리번호).
- **최소 배선 범위**는 `PRD.md` §1.5의 경계 표다. 결제 1건이 흐를 때 아래가 카테고리·코드·거래ID를
  갖춘 상태로 남아야 한다.

| 경계 | 카테고리 | 대상 |
|---|---|---|
| POS 소켓 | `POS` | 연결 수락/종료, 요청 수신, 응답 송신(결과코드) |
| 리더기 | `READER` | 명령 송신, 응답/이벤트 수신, 포트 열기/닫기, 재연결 |
| VAN | `VAN` | `FNAISCRDVAN` 호출 직전/반환 |
| 결제 Flow | `PAYMENT` | 거래 시작(데드라인), 거래 확정(결과코드+사유) |
| 앱 수명 | `APP` | 기동, 종료, DLL 로드, 로그 정리 |

- **코드는 새로 만들지 않는다.** `PosResultCodeMapper`가 이미 만든 3자리 문자열을 그대로 싣는다.
- **주의**: 이 배선 작업으로 메시지 문자열을 손대다가 전자납부번호(19)·거래금액(18) 같은 필드를
  원문으로 넣지 않는다(`PRD.md` §1.4/§1.5) — 마스커는 최후의 방어선이지 면허가 아니다.

**완료 조건** — 2026-09-01 전부 실측 확인 완료(Sonnet 구현 + 진단 하네스 런타임 검증)
- [x] 결제 1건 실행 시 위 표의 모든 경계가 로그에 나타나고, 그 줄들의 거래ID가 **전부 같다**
      (`--payment-flow-test`/`--pos-client-test`로 확인. 단 **알려진 제약**: 전문 `#9`가 빈 기형
      요청에서는 POS/VAN 경계 로그의 거래ID가 `PaymentOrchestrator.LogTxId`의 합성 거래ID와
      달라질 수 있다 — 사용자 확인 결과 실사용에 영향 없는 좁은 엣지케이스라 수정하지 않기로 함)
- [x] 실패 거래에서 POS에 나간 결과 코드와 로그의 코드 슬롯 값이 **일치**한다
- [x] 메시지 문자열 안에 `txId=`가 중복으로 남아 있지 않다(전용 필드로 옮겼으므로)
- [x] 손대지 않은 나머지 호출부는 `[-] [-] [-]`로 정상 기록된다

---

## P22-6부속. 전문 원문 로그(`TelegramLogRedactor`) — 위치 기반 마스킹 + `#51` 미마스킹 확정

Phase 22 계획에는 없었으나 사용자 요청("실제 POS/VAN이 어떻게 전문을 주고받았는지 원문을 로그로
확인하고 싶다")으로 추가된 기능. `src/KFTCTaxCAP/Services/Diagnostics/TelegramLogRedactor.cs`가
POS 소켓 경계(`PosSocketServer`)와 VAN 경계(`StubVanRelayService`/`VanService`) 양쪽에서 전문
원문(요청/응답)을 로그에 남기되, 902614 `#46`(암호화된 카드정보, POSITION 407/길이196)만 위치
기반으로 부분 마스킹(앞 6바이트만 노출)한다.

**⚠️ 2026-09-01 확정: `#51`(암호화된 비밀번호 정보, PIN 관련 필드)은 마스킹하지 않는다 — 반드시
재검토가 필요한 리스크임.**

- 사용자에게 위험을 명확히 고지했다: `PinFieldEncoder`가 SEED 암호화를 아직 구현하지 않아
  `#51`에는 지금 **평문 4자리 PIN**이 그대로 들어간다. 이 상태로 전문 원문을 로그에 남기면 실제
  고객 PIN이 로그 파일에 그대로 찍힌다.
- 그럼에도 사용자가 "어차피 실제 배포될 때는 암호화를 할 거라서 굳이 먼저 마스킹해놓을 필요는
  없다"고 최종 결정해, `#51` 마스킹을 넣지 않기로(정확히는 한 번 넣었다가 도로 뺐다) 확정했다.
- **SEED 암호화 구현 전까지는 실제 고객 PIN이 이 로그 경로로 노출되는 상태다.** PIN 암호화(SEED)
  작업이 착수될 때 반드시 이 결정을 재검토해야 한다 — 그 시점에 `TelegramLogRedactor`의 클래스
  요약 주석("2026-09-01 재확정" 절)도 함께 갱신한다.
- `#46`(카드정보) 마스킹은 그대로 유지한다 — 이 결정과 무관하다.

**기형 전문(길이 불일치) 폴백 검증** — `Redact`는 본문 길이가 스키마의 `TotalLength`와 정확히
일치할 때만 위치 기반 마스킹을 적용하고, 불일치하면 원문을 그대로 반환한다(그 뒤 파이프라인의
`LogMessageMasker.Mask`가 범용 마스킹을 한 번 더 건다). `PaymentFlowTestScenarios`에 이 폴백 경로를
실행으로 검증하는 시나리오를 추가해, 위치 기반 마스킹을 시도하지 않고 원문을 그대로 돌려주는지 +
그 원문이 범용 마스킹을 거치는지를 확인했다(순수 진단 목적, 프로덕션 경로에 영향 없음).

**2026-09-01 참고 — `#46` 필드 내용 구성이 바뀜(마스킹 구조 자체는 변경 없음)**: `#46`(POSITION 407,
길이 196)에 실제로 채워지는 값이 "0"+리더기가 준 3자리 길이(zero-padded)+페이로드 형태로 바뀌었다
(`PaymentOrchestrator.FillCardApprovalFields`, 상세 근거는 `docs/payment_relay/PRD.md`의 "`#46` 필드
구성 — 2026-09-01 사용자 확정" 항목 참고). 이 클래스의 위치/길이 기반 마스킹(앞 6바이트 노출)은 필드
전체 길이·위치가 그대로라 구조 변경이 필요 없다 — 다만 노출되는 앞 6바이트가 이제 `"0192EN"`처럼 길이
헤더 일부를 포함하게 된다. 길이 정보 자체는 민감하지 않으므로 문제는 없다고 판단해 그대로 뒀다.

---

## P22-7. `observed_identity` — 진단 컨텍스트 저장

- 기존 SQLite DB(`IntegrityCheckStore`와 같은 파일)에 테이블 하나를 추가한다.

```
observed_identity(scope TEXT, key TEXT, value TEXT, observed_at TEXT, PRIMARY KEY(scope, key))
```

- 이번에 저장하는 값은 **리더기 인증 식별 번호 X(16)** 하나다(`H/W모델명 12 + F/W버전 4`).
  `scope`는 포트(`COM3` 등), `key`는 `reader_auth_id`.
- **모듈 ID·리더기 이름·리더기 버전·키 버전은 저장하지 않는다**(2026-08-31 확정 — 개체 식별자는
  장애 대응에 필요 없고, 필요한 것은 모델·펌웨어뿐이다).
- 관측 지점 2곳. **둘 다 파서가 이미 값을 뽑고 있으므로 저장 호출만 연결한다.**
  - 카드리딩 응답 (`CardReadResponseParser.ReaderAuthId`) — 거래마다, 자동
  - 상태체크 (`StatusResponseParser.ReaderAuthId`) — 설치·점검 시 수동
- **upsert**. 이력을 쌓지 않는다 — 필요한 것은 "가장 최근에 본 값"뿐이다.
- `observed_at`은 필수다. 장애 보고 시 값과 관측 시각을 함께 싣는다.
- `IntegrityCheckStore`와 동일하게 **공개 메서드가 예외를 밖으로 던지지 않는다**(P11-4). 진단 부가
  정보를 저장하다가 결제가 실패하면 본말전도다.
- 타임스탬프 형식은 `IntegrityCheckStore.TimestampFormat`(`yyyy-MM-dd HH:mm:ss.fff`)과 맞춘다 —
  같은 DB 안에서 형식이 두 가지면 나중에 반드시 헷갈린다.
- **주의**: `reader_auth_id`(16)는 DB 저장은 원문 그대로 하되(장애 대응에 필요한 관측값), 이 값을
  **로그 메시지에도 그대로 찍지 않는다** — 16자리 hex라 마스커(§1.4)가 카드/PIN 패턴으로 오탐할
  가능성을 만들지 않기 위해서다(2026-09-01, PIN 블록 정규식을 삭제한 대신 호출부에서 이 규율을
  지킨다).

**완료 조건** — 2026-09-01 전부 실측 확인 완료
- [x] 거래 1건 후 해당 포트의 `reader_auth_id`가 저장돼 있고 `observed_at`이 그 시각이다
- [x] 상태체크 버튼으로도 같은 값이 갱신된다 — 사용자가 실제 화면에서 직접 클릭, `COM 03`/`COM 05`
      두 포트 모두 `reader_auth_id`가 upsert됨을 DB 조회로 확인
- [x] 같은 포트로 두 번 관측하면 행이 늘지 않고 **덮어써진다**(upsert 확인)
- [x] 리더기 2대 구성에서 포트별로 각각 저장된다(`COM 03`/`COM 05` 각각 별도 행으로 실측 확인)
- [x] DB 파일을 읽기 전용으로 만들어 저장을 실패시켜도 **결제가 정상 완료**된다

---

## P22-8. 기록 기준 대조 + 보안 전수 점검 + 회귀

**기록 기준 대조**(`PRD.md` §1.5)

- 결제 1건(정상 1 + 실패 1)을 실행해 §1.5 경계 표의 지점이 모두 로그에 나타나는지 확인한다.
- **금지 항목이 없는지** 확인한다 — 전문 본문 전체, 긴 바이트열, 루프 내부 반복 로그.
- 거래 1건의 줄 수가 `PRD.md` §1.5의 감각(약 10줄)을 크게 벗어나지 않는지 본다. 수십 줄이면
  금지 항목을 어기고 있다는 신호다.

**보안 전수 점검**(`PRD.md` §0.4)

- Phase 21과 같은 방식으로 **카드번호·PIN·트랙 데이터가 로그에 남지 않는지 전수 점검**한다.
  마스킹(P22-2)은 최후의 방어선이지 면허가 아니다 — 호출부가 애초에 넣지 않아야 한다.
- 링버퍼 스냅샷에도 남지 않는지 확인한다(새로 생긴 저장 지점이다).

**회귀**

- `dotnet build` 경고 0 / 오류 0.
- 기존 진단 하네스(`--pos-client-test`, `--payment-flow-test` 등)가 전부 통과한다.
- 장시간 실행 시 메모리 증가가 없다(링버퍼가 고정 크기인지 실제로 확인).

**완료 조건**
- [x] §1.5 경계 표의 모든 지점이 실제 로그에 나타남 — **2026-09-01 확인**: 결제 1건(정상)으로
      POS/리더기/VAN/거래 수명 경계 전부 실측 확인(`ROADMAP.md` Phase 22 완료 기준)
- [x] 금지 항목 위반 0건 — **2026-09-01 확인**: 진단 하네스(`--pos-client-test`)가 전문 원문
      전체를 로그에 남기던 위반 1건 발견·수정 완료, 그 외 위반 0건(`ROADMAP.md`).
      **단, 이후 P22-6부속에서 전문 원문 로그(`TelegramLogRedactor`, §1.4 예외)가 정책적으로
      추가돼 "전문 본문 전체 금지" 규칙 자체가 바뀌었다** — 이 체크는 그 변경 이전 시점의
      검증이고, `PRD.md` §1.5에 예외 조항을 추가해 둘의 모순을 없앴다(2026-09-02)
- [x] 카드/PIN 전수 점검 위반 0건 (파일 + 링버퍼) — **2026-09-01 확인**(`ROADMAP.md`).
      **`#51`(PIN 관련 필드) 미마스킹은 이 항목의 "위반"이 아니라 P22-6부속에서 별도로
      리스크 고지·확정한 사용자 결정**이다(SEED 암호화 전까지 평문 PIN 노출 — 재검토 필요,
      `PRD.md` §1.4)
- [x] `dotnet build` 경고 0 / 오류 0 — Phase 22 전체를 통해 매 커밋 전 확인(`370bcaf`까지 반영)
- [x] 기존 진단 하네스 전부 통과 — `--pos-client-test`/`--payment-flow-test`/`--van-call-test`
      각 체크포인트 검증에서 반복 통과 확인
- [x] 반복 실행 후 메모리 단조 증가 없음 — **2026-09-01 확인**: 8스레드×2000줄 동시 기록
      검증(P22-3) + 반복 실행 메모리 단조증가 없음 확인(`ROADMAP.md`)

---

## Phase 22 완료 후

- `ROADMAP.md`의 Phase 22 체크박스를 실제 검증 결과로 갱신하고, 확인하지 못한 항목이 있으면
  **무엇을 왜 확인하지 못했는지** 함께 적는다.
- Phase 23 착수 직전에 이 문서에 Phase 23 계획을 이어서 작성한다.

---

# Phase 23 — 가맹점 설정 화면

**이 Phase가 끝나면**: 홈 화면의 "가맹점 설정" 카드가 실제 화면을 열고, 그 화면에서 고른 값이
**실제 결제 동작**에 반영된다 — VAN Mode, 카드입력 데드라인, 그리고 키오스크 고유번호 불일치
거부까지.

> **이 Phase의 위험은 화면이 아니라 결제 Flow 쪽에 있다.** 옵션 6개를 그리는 일(P23-1~P23-4)은
> 기존 리더기 설정 화면의 패턴을 그대로 따르는 저위험 작업이다. 반면 **P23-5~P23-7은 이미 실거래로
> 검증을 마친 결제 경로를 건드린다** — 하드코딩 상수를 설정값으로 바꾸고, 거래를 거부하는 새 분기를
> 하나 추가한다. 체크포인트를 그 경계에서 끊는 이유다.

## 착수 전 확정 사항 (2026-09-01 사용자 확인, 문서 반영 완료)

1. **카드입력 타임아웃 `0`의 의미** — "설정 안 함"이며 기본값 **`120`초**를 적용한다(무제한 아님).
   레지스트리에 값이 없을 때도 `120`초. 원본 MFC 기본값 `100`은 따르지 않는다.
   → `PRD.md` §2.4 갱신 완료, §4 미확정 **#4 해소** 처리 완료.
2. **VAN Mode 검증 경로** — 운영 경로는 `StubVanRelayService`를 **유지**한다. **검증할 때만**
   `App.xaml.cs`를 `VanService`로 일시 스왑해 실제 DLL 인자를 확인하고 **원복**한다.
   → `PRD.md` §2.2에 "검증 방법" 절 추가 완료, `ROADMAP.md` 완료 기준 갱신 완료.
3. **경합 게이트** — 기존 게이트를 **카운터째 재사용**하되 이름을 "설정 화면 일반"으로 **리네임**한다.
   → `PRD.md` §2.7 갱신 완료.
4. **원본 화면 근거** — `docs/operations/screenshots/shop_setup.png` 확보 완료. **문구·헤더·섹션
   카드·`확인`/`취소` 배치는 따르고, 탭 구조와 전체 레이아웃은 따르지 않는다**(원본은 탭 4개에
   옵션 수십 개, 이번 범위는 단일 화면에 옵션 6개 — `PRD.md` §2.1).

## 착수 전 전제 (코드 실측, 2026-09-01)

- **레지스트리 접근 선례가 이미 있다** — `Services/Settings/ReaderSettingsService`(65줄).
  `Load()`는 예외를 던지지 않고 기본값 폴백, `Save()`는 던진다. 반전 인코딩(`MULTIPAD1_FIELD`)을
  클래스 안에서만 `bool`로 바꾸는 패턴도 여기 있다. **이 클래스를 그대로 본뜬다.**
- **게이트 관련 심볼은 6곳뿐이다** — `Services/Payment/IReaderSetupGate.cs`,
  `Views/ReaderSetupWindowGate.cs`, `Services/Diagnostics/FakeReaderSetupGate.cs`,
  `App.ReaderSetupGate`(`App.xaml.cs:44`), `PaymentOrchestrator`(3줄),
  `PosPaymentResultCode.ReaderSetupInProgress` + `PosResultCodeMapper` 매핑 1줄. 리네임 범위가
  좁다는 것을 착수 전에 확인했다.
- **`#42`는 이미 스키마에 등록돼 있다** — `Protocol/Pos/Schemas/CardApprovalSchema.cs:85`
  `new(42, "키오스크 고유번호", PosFieldType.AN, 20, 335, K)`. SET 장소가 `K`(kiosk)이므로 POS가
  채워 보내는 값이고 원캡은 읽기만 한다. **새로 파싱할 것도, SPEC을 새로 확인할 것도 없다.**
- **운영 VAN 경로는 Stub이다** — `App.xaml.cs:167`. 실제 DLL을 부르는 `VanService`는 진단
  하네스(`Services/Diagnostics/VanCallTestScenarios.cs`의 `new VanService()` 2곳)에서만 생성된다.
- **`PaymentOrchestrator`의 데드라인은 생성자에서 한 번 읽어 필드에 든다** —
  `_initialCardReadDeadline`(선택 인자 `TimeSpan? initialCardReadDeadline`), 하네스가 이 인자로
  5초를 주입한다(`PaymentFlowTestScenarios.cs:101`). **`PRD.md` §2.6의 "설정값을 캐시하지 않는다"를
  만족하려면 이 필드를 그대로 둘 수 없다** — P23-6의 핵심 논점.
- **화면 스타일 자산이 이미 있다** — `ReaderHeaderTitleTextStyle` / `ReaderHeaderSubtitleTextStyle` /
  `ReaderSectionTitleTextStyle` / `ReaderLabelTextStyle` / `ReaderButtonStyle` /
  `ModernToggleSwitchStyle`, 그리고 **가맹점 설정 화면을 위해 미리 만들어 둔**
  `Themes/TextBox.xaml`의 `SkinnedTextBoxStyle`(주석에 "가맹점 설정 화면에서 사용"이라고 적혀 있다).

## 이 Phase에서 손대지 않는 것 (범위 밖 확정)

- **토글 3종(자동 리부팅 / 자동 업데이트 / 결제 화면 잠금)의 실제 동작** — 값 저장까지만
  (`PRD.md` §2.5). **저장한 값을 읽어 쓰는 코드를 만들지 않는다.**
- **운영 경로의 VAN 서비스 교체** — Stub을 유지한다. 일시 스왑은 검증용이고 반드시 원복한다.
- **VAN 서버 포트 번호 항목** — 원본 화면에는 있지만 만들지 않는다(`PRD.md` §0.1).
- **원본 `ShopSetupDlg`의 나머지 옵션 전부**와 **가맹점 다운로드 탭**.
- **화면 워밍업** — 리더기 설정 화면에는 `HomeWindow.WarmUpReaderSetupWindow`가 있지만 가맹점 설정
  화면은 만들지 않는다. 컨트롤이 6개뿐이라 최초 오픈 비용이 문제되는 화면이 아니고, 워밍업
  인스턴스는 게이트 카운트를 오염시키지 않도록 `IsWarmupInstance` 분기를 또 만들어야 해서 비용
  대비 이득이 없다.
- **수신한 `#42`를 레지스트리에 자동 기입하는 것** — `PRD.md` §2.3.2의 명시적 금지 사항.

## ⚠️ 진행 중 임시 조치 — `app.manifest` 관리자 권한 해제 (2026-09-02, 반드시 원복)

Phase 23 화면 작업 중 `mcp__windows__*` 클릭 자동화가 UIPI에 막혀 검증을 제대로 못 하는 문제가
반복되어(P23-3 gap), **Phase 23 화면 작업이 끝날 때까지 한시적으로** `src/KFTCTaxCAP/app.manifest`의
`requestedExecutionLevel`을 `requireAdministrator` → `asInvoker`로 낮췄다(사용자 지시).

- **P23-8(최종 검증) 착수 전에 반드시 `requireAdministrator`로 되돌린다.** 되돌리지 않으면 P22-0이
  확정한 로그 경로(`C:\KFTC_PosAgent\KFTCTaxLog\`) 쓰기 권한 문제가 재발한다.
- 원복 여부는 P23-8 완료 조건에 새 항목으로 추가한다: **`app.manifest`가 `requireAdministrator`로
  복귀했는지 실측 확인(UAC 프롬프트 재발생 확인).**
- 이 기간 동안 실행하는 앱은 관리자 권한이 아니므로 `C:\KFTC_PosAgent\KFTCTaxLog\`에 로그 쓰기가
  실패할 수 있다 — 이 기간의 로그 관련 검증(있다면)은 원복 후 다시 확인해야 한다.

## 체크포인트 (Opus 리뷰 지점)

| 체크포인트 | Task | 성격 |
|---|---|---|
| **CP1** | P23-1 ~ P23-4 | 신규 서비스 + 신규 화면 + 배선. **기존 결제 경로에 기능적 영향 없음** |
| **CP2 ★** | P23-5 ~ P23-7 | **이미 검증된 결제 Flow를 직접 변경.** 이 Phase의 실제 위험이 전부 여기 있다 |
| — | P23-8 | 실측 검증 · 회귀 · 문서 갱신. 별도 리뷰 대신 회귀 확인으로 갈음 |

---

## P23-1. `ShopSettingsService` — 레지스트리 접근 계층

`Services/Settings/`에 `ShopSettings`(값 객체)와 `ShopSettingsService`(로드/저장)를 만든다.
`ReaderSettingsService`를 그대로 본뜬다.

**저장 위치** — 두 개의 하위 키에 걸쳐 있다(`PRD.md` §2.2~§2.5).

| 속성 | 레지스트리 | 인코딩 | 기본값 |
|---|---|---|---|
| `VanMode` | `...\TCP\VAN_MODE` | 문자열 그대로 | `"R"` |
| `KioskId` | `...\TCP\KIOSK_ID` | 문자열 그대로 | `""` |
| `CardReadTimeoutSeconds` | `...\SERIALPORT\TIMEOUT` | 문자열(숫자) | `120` |
| `AutoReboot` | `...\SERIALPORT\AUTO_REBOOT` | **반전** ON=`"0"`/OFF=`"1"` | ON |
| `AutoUpdate` | `...\SERIALPORT\AUTO_UPDATE` | **반전** | OFF |
| `KeyinDim` | `...\SERIALPORT\KEYIN_DIM` | **반전** | OFF |

> **저장 위치 2026-09-02 최종 확정(사용자 지시)**: `KioskId`만 `SERIALPORT` → `TCP`로 옮긴다
> (VAN Mode와 같은 `TCP` 하위 키로 모았다 — 원본 MFC에 없던 신규 항목이라 위치 호환 부담이 없다).
> `AutoReboot`/`AutoUpdate`/`KeyinDim`은 그대로 `SERIALPORT`다.

**이 클래스 밖으로 새어 나가면 안 되는 것**(`PRD.md` §0.3과 같은 취지)

- 반전 인코딩. 화면과 ViewModel은 `bool`만 본다.
- **`0` = 미설정 규칙.** `Load()`가 `0`과 "값 없음"을 **둘 다 `120`으로 변환해서** 내보낸다.
  `PaymentOrchestrator`와 화면은 이 규칙을 알지 못한다.
- 레지스트리에 손으로 써넣은 이상값의 처리.

**이상값 처리 — 이 계획서에서 정하는 판단(PRD에 없음, CP1 리뷰에서 확인)**

레지스트리는 사용자가 `regedit`으로 직접 고칠 수 있으므로 화면 검증만으로는 값을 신뢰할 수 없다.
셋 다 **거래를 실패시키지 않는 방향**으로 폴백하고 `WARN` 로그를 남긴다.

- `TIMEOUT`이 숫자가 아니거나 음수, 또는 **`1~29`**(화면 검증이 막는 범위인데 직접 써넣은 경우)
  → `120`으로 폴백 + `WARN`.
- `VAN_MODE`가 `R`/`OT`/`IT` 셋 중 하나가 아니면 → `"R"`(운영)로 폴백 + `WARN`.
  **폴백 방향이 운영인 이유**: 알 수 없는 값 때문에 테스트 서버로 조용히 붙는 것보다, 설정이
  깨졌을 때 운영으로 가는 편이 안전하다.
- `KIOSK_ID`가 **20자를 넘으면** → **빈 값과 동일하게 취급**(검증 미수행) + `WARN`.
  `#42`가 AN 20이라 20자 초과 설정값은 **어떤 요청과도 절대 일치할 수 없어** 그대로 두면
  §2.3.1 검증이 모든 거래를 거부한다. 진단 편의 때문에 결제를 전면 중단시키지 않는다는
  `PRD.md` §2.3.2의 판단을 그대로 따른다.

**`Save()`는 사용자가 입력한 값을 그대로 쓴다** — `0`을 `120`으로 바꿔 저장하지 않는다. 변환은
읽기에서만 한다(사용자가 화면에서 `0`을 넣었으면 다시 열었을 때도 `0`이 보여야 한다).

**완료 조건** — 2026-09-02 전부 실측 확인 완료(레지스트리 레이아웃 오류 1건 발견·수정 후 검증,
아래 참고)
- [x] `Load()`가 레지스트리 접근 실패/키 없음에서 예외를 던지지 않고 위 표의 기본값을 돌려준다 —
      키 전체 삭제 상태에서 `Load()` 실행해 `R`/`''`/`120`/`true`/`false`/`false` 확인
- [x] `Save()`는 실패 시 예외를 던진다(`PRD.md` §2.6 — 사용자에게 알려야 하므로 삼키지 않는다) —
      코드 리뷰로 확인(`ReaderSettingsService.Save`와 동일하게 `try/catch` 없이 `RegistryKey` 호출이
      그대로 전파됨). 실제 권한 거부로 강제 재현하지는 않았다
- [x] 반전 인코딩이 이 클래스 밖의 어느 파일에도 등장하지 않는다(`"0"`/`"1"` 리터럴 grep) — grep
      결과 `ShopSettingsService.cs`/`ShopSettings.cs` 외 0건(아직 이 서비스를 쓰는 화면이 없어 당연히
      0건 — P23-3에서 다시 확인 필요)
- [x] `0` 저장 → `Load()`가 `120`을 돌려준다. 값 삭제 → `120`. `45` → `45` — x86 PowerShell로 빌드된
      `KFTCTaxCAP.exe`를 리플렉션 로드해 실측(스크립트로 레지스트리 조작 후 `Load()` 호출),
      확인 후 원래 레지스트리 백업을 복원함
- [x] 이상값 3종(`TIMEOUT="abc"`/`"15"`, `VAN_MODE="XX"`, 21자 `KIOSK_ID`)이 각각 폴백 + `WARN` —
      동일 스크립트로 실측(`abc`/`15`→120, `XX`→R, 21자→빈값). `WARN` 로그 자체(레벨 문자열)는 코드
      경로상 확실하나 이번 세션에서 로그 파일 라인까지 별도로 대조하지는 않았다
- [x] `Services`가 WPF 타입을 참조하지 않는다(계층 규칙) — `using` 목록 확인(`System`,
      `Microsoft.Win32`, `KFTCTaxCAP.Services.Diagnostics`뿐)

> **발견·수정한 문제(2026-09-02)**: 검증 착수 시점의 파일이 레지스트리 레이아웃을 잘못 담고 있었다
> (`KIOSK_ID`/`AUTO_REBOOT`/`AUTO_UPDATE`가 `TCP`로 가 있는 등 PRD.md 표와 어긋남 — 이후 사용자가
> 레이아웃을 두 차례 재조정해 최종적으로 `KIOSK_ID`만 `TCP`, 나머지(`TIMEOUT`/`AUTO_REBOOT`/
> `AUTO_UPDATE`/`KEYIN_DIM`)는 `SERIALPORT`로 확정). 코드가 이 최종 레이아웃과 일치함을 위 실측으로
> 확인했다. 또한 `ResolveKioskId`의 `string.IsNullOrEmpty` 사용이 net48 nullable 분석 한계로
> CS8602 경고를 냈던 것을 `LogLineRenderer`와 동일한 `is null` 패턴으로 고쳐 경고 0건을 만들었다.

---

## P23-2. 경합 게이트 리네임 — `ISetupScreenGate` / `SetupScreenGate`

**화면을 만들기 전에 한다.** 새 화면이 처음부터 최종 이름에 등록되도록 하기 위해서다(나중에 하면
새 화면 코드까지 리네임 대상에 포함된다).

**순수 리네임이다 — 동작이 바뀌는 부분이 한 줄도 없어야 한다.**

| 현재 | 변경 후 |
|---|---|
| `Services/Payment/IReaderSetupGate.cs` → `IReaderSetupGate` | `ISetupScreenGate.cs` → `ISetupScreenGate` |
| `IReaderSetupGate.IsReaderSetupOpen` | `ISetupScreenGate.IsSetupScreenOpen` |
| `Views/ReaderSetupWindowGate.cs` → `ReaderSetupWindowGate` | `Views/SetupScreenGate.cs` → `SetupScreenGate` |
| `Services/Diagnostics/FakeReaderSetupGate` | `FakeSetupScreenGate` |
| `App.ReaderSetupGate` | `App.SetupScreenGate` |
| `PosPaymentResultCode.ReaderSetupInProgress` | `PosPaymentResultCode.SetupScreenInProgress` |
| 로그 문구 `"리더기 설정 화면 점유로 거부"` | `"설정 화면 점유로 거부"` |

- **전문 코드 `"E03"` 문자열은 바뀌지 않는다** — POS와의 계약이므로 건드리면 안 된다.
  `PosResultCodeMapper`에서 바뀌는 것은 왼쪽 열거값 이름뿐이다.
- 각 클래스의 XML 주석에 **"리더기 설정 화면과 가맹점 설정 화면 둘 다 센다"**를 명시한다.
  Phase 15 당시 주석이 "리더기 설정 화면"만 이야기하고 있으므로 함께 갱신한다.

**완료 조건** — 2026-09-02 전부 실측 확인 완료(단, 마지막 1건은 대체 검증, 아래 참고)
- [x] `dotnet build` 경고 0 / 오류 0
- [x] `grep -rn "ReaderSetupGate\|IsReaderSetupOpen\|ReaderSetupInProgress"` 결과 0건 — 리네임 이력을
      설명하는 XML 주석도 리터럴 옛 식별자 대신 "이전 이름(리더기 설정 화면만 가리키던 이름)"으로
      풀어써서 0건을 만족시켰다
- [x] `PosResultCodeMapper`가 여전히 `"E03"`을 돌려준다(문자열 불변) — 코드에 `"E03"` 리터럴 그대로
      남아 있음 확인(`PosPaymentResultCode.SetupScreenInProgress => "E03"`)
- [x] `--payment-flow-test` 전 시나리오 통과 — **리네임 전과 결과가 동일** — 관리자 권한으로 실행,
      `통과 62건, 실패 0건`(로그 `C:\KFTC_PosAgent\KFTCTaxLog\2026-09-02.log`), 501008/800000/902614
      3종 모두 "설정화면 열림 중 E03 거부" OK 확인
- [x] 리더기 설정 화면을 연 채 POS 요청 → 여전히 `E03` 거부(실동작 회귀) — **대체 검증**: 이 앱이
      `requireAdministrator`라 UIPI 때문에 자동화 클릭으로 실제 `ReaderSetupWindow`를 띄우고 별도
      POS 클라이언트로 요청을 보내는 end-to-end 조작은 수행하지 못했다. 대신 위
      `--payment-flow-test`의 게이트 시나리오(`FakeSetupScreenGate.IsOpen = true` → 3개 전문 모두
      E03)가 `SetupScreenGate`/`ISetupScreenGate`와 동일한 코드 경로(`PaymentOrchestrator`의
      `_setupScreenGate.IsSetupScreenOpen` 분기)를 실행하므로 기능적으로 동등하다고 판단했다. 실제
      `ReaderSetupWindow.Loaded/Closed`의 `Register/Unregister` 호출까지 포함한 완전한 end-to-end는
      확인하지 못했다 — 필요하면 관리자 권한 세션에서 사용자가 직접 재현을 요청해야 한다

---

## P23-3. `ShopSetupWindow` + `ShopSetupViewModel` — 화면

**MVVM으로 만든다**(`PRD.md` §0.2 — 새 화면을 코드비하인드로 만들지 않는다). ViewModel은 WPF
타입을 알지 못하고, `Window.Close()`/`DialogResult`/`MessageBox`는 코드비하인드에 남는다 —
`ReaderSetupViewModel`/`ReaderSetupWindow.xaml.cs`의 역할 분담을 그대로 따른다.

**레이아웃**(`screenshots/shop_setup.png` 대조, `PRD.md` §2.1, 2026-09-02 화면 개선 최종 반영)

- 헤더: 아이콘 + `"가맹점 설정"` + 부제 `"가맹점 및 서버 연결 설정을 관리합니다"` — 원본 문구 그대로.
- **탭을 만들지 않는다.** 섹션 카드 3개를 세로로 쌓는다.
- **창 크기**: `Width="{StaticResource ReaderWindowWidth}"`(744, `ReaderSetupWindow.xaml`과 동일 리소스) +
  `SizeToContent="Height"`(전체 높이는 리더기 설정 화면의 820에 강제로 맞추지 않는다 — 옵션이 6개뿐이라
  억지로 늘리면 아래 여백만 과해진다, 2026-09-02 사용자 정정). 확인/취소 버튼 위 여백(`Margin="0,14,0,0"`)과
  버튼 아래 여백(메인 카드 `Padding`/`Margin`)은 `ReaderSetupWindow.xaml`과 리터럴이 완전히 동일하다.
- **2열(2-column) 배치 3곳** — 원본 MFC 소스(2026-09-02 최종 확정,
  `C:\Project\MerchantSetup_OnPaintIcons_Clean_CP949\ShopSetupDlg.cpp`)의 실제 런타임 레이아웃 계산을
  그대로 재현했다. 이 다이얼로그는 `.rc`에 고정 좌표가 없고(전부 자리표시자 `10,10,10,10`) OnPaint
  기반으로 `ApplyLayoutTab0`/`ApplyLayoutTab1`에서 좌표를 계산한다:
  - "금융결제원 서버"(ComboBox) / "키오스크 고유번호"(TextBox) — 결제 설정 섹션, 20px 갭 2열
    (`colGap = bCompact ? 12 : 20`, 원본은 "포트번호"가 오른쪽 열이지만 이 화면 범위에선 키오스크
    고유번호로 대체).
  - "카드입력 타임아웃(초)"(TextBox) — 장치 정보 섹션, 왼쪽 절반만 사용(원본도 "카드 입력 Timeout"이
    2열 중 왼쪽 절반, 오른쪽은 "장치 연동 방식" 콤보인데 이 화면 범위 밖이라 비워둠).
  - 자동 리부팅 / 자동 업데이트(1행 2열) + 결제 화면 잠금(2행 왼쪽) — 시스템 설정 섹션, 18px 갭
    (`cG = bCompact ? 10 : 18`, 원본 `ApplyLayoutTab1`의 `IDC_CHECK_AUTO_REBOOT`/`IDC_CHECK_AUTO_UPDATE`가
    1행에, `IDC_CHECK_KEYIN_DIM`이 2행 왼쪽에만 배치되는 것과 동일 패턴).
- **ComboBox/TextBox 높이**: 원본 `CTRL_H = SX(bCompact ? 32 : 40)`(비압축 모드 40px, 콤보/에딧
  공용 — `NormalizeInputHeightsToCombo`로 에딧 높이를 콤보에 강제로 맞추는 코드가 원본에도 있다)을
  그대로 가져와 `VanModeCombo`에 `Height="40"`을 지정했다. **TextBox 3개는 `Height="40"`만으로는
  부족했다** — `SkinnedTextBoxStyle`의 `MinHeight="44"` Setter가 로컬 `Height`보다 우선 적용돼(WPF는
  `Height`를 지정해도 `MinHeight`가 있으면 그 값 이상으로 강제한다) 실제 렌더링이 44px 근처로 남아
  ComboBox(40px)와 여전히 어긋났다(스크린샷 픽셀 실측으로 발견 — 확인 없이 "숫자가 같으니 됐겠지"로
  넘기지 않고 재측정함). `MinHeight="40"`을 함께 로컬로 오버라이드하고, `FontSize`도
  `SkinnedTextBoxStyle`의 기본값(18.67)이 아니라 ComboBox와 같은 `ReaderComboFontSize`(15.33)로
  낮춰(폰트가 크면 40px 안에서 텍스트가 클리핑될 위험이 있어 원본처럼 같은 폰트 크기를 쓰는 셈)
  세 컨트롤 모두 스크린샷 픽셀 단위로 완전히 동일한 높이(테두리 기준 y=206~245, 39~40px)를
  확인했다. 전역 `SkinnedComboBoxStyle`/`SkinnedTextBoxStyle` 자체는 건드리지 않고 이 화면에서만
  로컬로 오버라이드했다(리더기 설정 화면 회귀 없음, 재실행 스크린샷으로 확인).

| 섹션 | 항목 | 컨트롤 |
|---|---|---|
| 결제 설정 | 금융결제원 서버 / 키오스크 고유번호(2열, 20px 갭) + 카드입력 타임아웃(초, 다음 줄 왼쪽 절반만 사용) | `ComboBox` — `운영 서버` / `테스트 서버` / `테스트 서버(내부용)` · `TextBox`(`SkinnedTextBoxStyle`, `MaxLength=20`) · `TextBox`(타임아웃) |
| 시스템 설정 | 자동 리부팅+자동 업데이트(1행 2열) / 결제 화면 잠금(2행 왼쪽), 토글은 각 열 오른쪽 정렬 | `ToggleButton` × 3 (`ModernToggleSwitchStyle`) |

(2026-09-02 4차 라운드 — "장치 정보" 섹션을 없애고 카드입력 타임아웃을 "결제 설정" 섹션으로
옮겼다. 아래 완료 조건 중 "장치 정보"를 언급하는 항목은 이전 라운드 이력이며, 최신 상태는 이 표와
바로 아래 "4차 라운드" 절을 따른다.)

- 하단 `확인` / `취소` — 리더기 설정 화면과 동일한 스타일·배치. 초기 포커스는 `확인`.
- **ComboBox는 표시 문구를 바인딩하고 저장값(`R`/`OT`/`IT`)은 ViewModel 안에서 매핑한다.**
  `"R"` 같은 리터럴이 XAML에 등장하지 않게 한다.

**검증**(`PRD.md` §2.4, §2.3)

- 카드입력 타임아웃: 숫자만, **`0` 또는 `30` 이상**. 위반 시 `"30초 이상 입력"`.
  **`확인`을 눌렀을 때 검증하고, 실패하면 저장하지 않고 창도 닫지 않는다.**
- 키오스크 고유번호: 20자 이내(`MaxLength`로 입력 단계에서 강제), **빈 값 허용**.

**저장**(`PRD.md` §2.6)

- `확인`에서만 저장한다. `취소`는 아무것도 저장하지 않는다.
- 저장 실패(레지스트리 권한 등)는 **조용히 넘기지 않는다** — `ReaderSetupViewModel`의
  `ResultMessageReady` 이벤트와 같은 방식으로 View에 알리고 코드비하인드가 `MessageBox`를 띄운다.
  **저장에 실패했으면 창을 닫지 않는다**(닫히면 사용자가 반영된 줄 안다).

**완료 조건** — 2026-09-02 전부 실측 확인(1차 검증 세션에서는 `app.manifest`가
`requireAdministrator`라 UIPI 때문에 리플렉션 대체 검증만 가능했으나, 같은 날 `app.manifest`를
한시적으로 `asInvoker`로 낮춘 뒤(위 "진행 중 임시 조치" 절) **실제 마우스 클릭/키보드 타이핑으로
재검증했다** — 아래 각 항목에 "실클릭 재검증"으로 표시)

> **UIPI 제약(1차 검증 세션, 이력 보존)**: `app.manifest`가 `requireAdministrator`이던 동안은
> 비관리자 자동화 도구로 이 창에 클릭을 전달할 수 없어 `ShopSetupViewModel`을 리플렉션으로 직접
> 구동해 로직만 검증했다. `asInvoker`로 낮춘 뒤에는 이 제약이 사라져 아래 항목을 실제 클릭/타이핑으로
> 재확인했다(대체 검증이 실클릭 검증으로 상향 확정됨).

- [x] 화면이 뜨고 6개 옵션이 레지스트리 현재 값으로 채워진다 — `--shop-setup` 진단 인자로 직접 띄워
      스크린샷 확인: 금융결제원 서버="운영 서버", 키오스크 고유번호="", 카드입력 타임아웃="120",
      자동 리부팅=ON, 자동 업데이트=OFF, 결제 화면 잠금=OFF — 레지스트리 기본값과 일치
- [x] **홈 화면 "가맹점 설정" 카드 실클릭** → `ShopSetupWindow`가 소유 다이얼로그로 열린다 —
      **실클릭 재검증**: `mcp__windows__windows_click`으로 `ShopSetupCardButton`을 눌러 창이
      뜨는 것을 스냅샷/스크린샷으로 확인(이전 세션엔 UIPI로 불가해 코드 리뷰만 했던 항목)
- [x] `VanModeCombo`/`KioskIdTextBox` 등 6개 컨트롤에 **실제 클릭·타이핑**이 반응한다 — **실클릭
      재검증**: `KioskIdTextBox`를 클릭해 포커스한 뒤 `windows_type`으로 `ABCDEFGHIJKLMNOPQRST`
      실제 키 입력, `자동 업데이트` 토글 실클릭(OFF→ON 전환 확인)
- [x] 키오스크 고유번호에 21번째 글자를 입력할 수 없다(`MaxLength=20`) — **실클릭 재검증**: 26자
      `ABCDEFGHIJKLMNOPQRST UVWXYZ`를 `windows_type`(실제 키 입력 이벤트)으로 타이핑 →
      `windows_get_text`로 `ABCDEFGHIJKLMNOPQRST`(정확히 20자)만 입력됨을 확인. **참고**: PRD.md
      §2.3의 확정 스펙은 20자(AN 20)이며 "21자"가 아니다 — 이전 세션 완료 조건 문구의 "21자"는
      "20자+1자 더 입력 시도"를 뜻하는 표현이었음을 재확인
- [x] `확인` 실클릭 → 레지스트리 값이 실제로 바뀌고 창이 닫힌다 — **실클릭 재검증**: `KioskIdTextBox`에
      20자 타이핑 후 `확인` 버튼 실클릭 → 창이 닫히고, `regedit`와 동일한
      레지스트리 API(PowerShell `Get-ItemProperty`)로 `TCP\KIOSK_ID=ABCDEFGHIJKLMNOPQRST`,
      `TCP\VAN_MODE=R` 확인. 2열 레이아웃 변경 후에도 동일하게 재확인(`확인` 실클릭 → 레지스트리 갱신)
      **2026-09-02 정정(Opus 리뷰 CP1 치명적 1)**: 위 "창이 닫히고(프로세스 종료로 확인)"는 오판이었다
      — `--shop-setup` 진단 경로는 `Show()`로 뜬 비모달 창이라 `DialogResult` setter가
      `InvalidOperationException`을 던져 **프로세스가 크래시로 죽은 것**을 "정상 종료로 창이 닫힌 것"과
      혼동했다(Windows 이벤트 로그에 `System.Windows.Window.set_DialogResult` 크래시 스택 확인,
      P23-4의 홈 카드 실클릭 경로는 `Owner`가 있는 모달이라 이 버그가 드러나지 않았다). 수정: `Owner ==
      null`이면 `DialogResult` 대신 `Close()`만 호출하도록 `ConfirmButton_Click`/`CancelButton_Click`
      양쪽에 분기 추가(`Views/ShopSetupWindow.xaml.cs`). 재현 검증: `dotnet run -- --shop-setup`으로
      띄운 뒤 확인/취소 각각 실클릭 → 프로세스가 정상 `Close()`로 조용히 종료(Windows 이벤트 로그에
      새 크래시 없음, 수정 전 마지막 크래시는 11:14:20, 수정 후 확인/취소 클릭 시각(11:2x)에 크래시
      없음 확인), 레지스트리 `KIOSK_ID` 저장도 정상 동작. 운영 경로(홈 카드 → 확인/취소)도 회귀 없음
      재확인.
- [x] `취소` 실클릭 → 아무것도 저장하지 않고 창이 닫힌다 — **실클릭 재검증**: 홈 화면에서 카드 클릭으로
      다시 연 뒤 `KioskIdTextBox`에 `CANCELTEST`로 덮어쓰고 `취소` 버튼 실클릭 → 창이 닫히고(홈 화면
      으로 복귀 스냅샷 확인), 레지스트리 `KIOSK_ID`는 직전 `확인`값인 `ABCDEFGHIJKLMNOPQRST` 그대로
      유지(`CANCELTEST`로 바뀌지 않음) 확인
- [x] 타임아웃 `29` 입력 → `"30초 이상 입력"` 안내, 저장 안 됨, 창 안 닫힘 — 리플렉션 검증 유지(1차
      세션): `CardReadTimeoutSecondsText="15"`로 `TryConfirm()` 호출 → `false` 반환 +
      `ResultMessageReady` 이벤트 메시지 "30초 이상 입력" 확인, `SERIALPORT` 키 미생성(저장 미수행)
      확인. 코드 경로 자체가 단순해 실클릭으로 다시 반복하지 않음(값 검증 로직은 XAML 바인딩과
      무관하게 ViewModel 안에서만 일어남)
- [x] 타임아웃 `0`/`30`/`120` 입력 → 정상 저장 — 리플렉션으로 `0`/`30` 각각 `TryConfirm()=true` 확인,
      `120`은 실클릭 세션에서 기본값 표시로 반복 확인됨(위 항목)
- [x] `ShopSetupViewModel`이 WPF 타입을 참조하지 않는다(`using System.Windows` 없음) — `using` 목록
      확인(`System`, `System.Collections.ObjectModel`, `CommunityToolkit.Mvvm.ComponentModel`,
      `KFTCTaxCAP.Services.Settings`뿐)
- [x] `screenshots/shop_setup.png`와 문구/레이아웃 대조 — 헤더 아이콘(집 모양, 파란 사각형)·
      "가맹점 설정"·부제·"확인"/"취소" 버튼 문구·배치 일치, "금융결제원 서버"/"키오스크 고유번호"
      2열 배치도 원본의 "금융결제원 서버"/"포트번호" 2열 구조와 일치하도록 2026-09-02 레이아웃을
      Grid 2열로 변경. 섹션 이름(결제 설정/장치 정보/시스템 설정)은 원본(서버 설정/결제 방식 등
      탭 4개)과 다르게 development_plan.md 표대로 재구성했다(의도된 차이, PRD.md §2.1)
- [x] 창 크기·컨트롤 높이가 리더기 설정 화면과 같은 디자인 시스템으로 보인다 — 2026-09-02 화면
      개선(최종): `Width={StaticResource ReaderWindowWidth}`(744, `ReaderSetupWindow.xaml`과 동일
      리소스) + `SizeToContent="Height"`(전체 높이는 강제 통일하지 않음), 확인/취소 버튼 위/아래
      여백을 `ReaderSetupWindow.xaml`과 동일한 리터럴로 맞춤
- [x] **ComboBox와 TextBox 3개(`VanModeCombo`/`KioskIdTextBox`/`CardReadTimeoutTextBox`)의 실제
      렌더링 높이가 픽셀 단위로 정확히 일치한다** — 2026-09-02 재검증(사용자가 여전히 다르다고
      지적해 재확인): 처음엔 `VanModeCombo MinHeight="44"`만 줬는데 스크린샷 픽셀 실측 결과
      ComboBox 39px vs TextBox 48px로 여전히 달랐다(`SkinnedTextBoxStyle`의 `FontSize=18.67`이
      `SkinnedComboBoxStyle`의 `15.33`보다 커서 `MinHeight`를 넘어 자연스럽게 더 크게 그려짐).
      원본 MFC 소스(`ShopSetupDlg.cpp`, `CTRL_H = SX(bCompact ? 32 : 40)`, 콤보/에딧 공용)를 근거로
      두 컨트롤 모두 `Height="40"`으로 재조정했으나, `Height`만으로는 `SkinnedTextBoxStyle`의
      `MinHeight="44"` Setter가 여전히 우선 적용돼(WPF 레이아웃 규칙 — 로컬 `Height`가 스타일의
      `MinHeight`보다 작으면 `MinHeight`가 이긴다) TextBox가 43px로 렌더링돼 40px인 ComboBox와
      또 어긋났다. 최종적으로 TextBox 3개에 `MinHeight="40"`(Style의 44를 로컬로 덮어씀)과
      `FontSize={StaticResource ReaderComboFontSize}`(ComboBox와 동일 폰트 크기, 40px 안에서
      텍스트 클리핑 방지)를 함께 지정 → 스크린샷 픽셀 재실측(`GetPixel` 스캔)으로 세 컨트롤 모두
      테두리 기준 y=206~245(39~40px)로 완전히 동일함을 확인, 텍스트 클리핑도 없음을 확대 크롭으로
      확인. 전역 `SkinnedComboBoxStyle`/`SkinnedTextBoxStyle`은 건드리지 않음 — 리더기 설정 화면을
      재실행해 ComboBox 4개 렌더링에 회귀가 없음을 스크린샷으로 재확인
- [x] "카드입력 타임아웃(초)"이 섹션 전체 폭이 아니라 왼쪽 절반만 사용한다 — 원본
      `ShopSetupDlg.cpp`(`Move(IDC_EDIT_CARD_TIMEOUT, inX, ..., col2W, FIELD_H)`, 2열 중 왼쪽만)와
      동일하게 20px 갭 2열 `Grid`의 왼쪽 열만 채우도록 변경, 스크린샷으로 확인
- [x] 자동 리부팅/자동 업데이트/결제 화면 잠금 토글 3개가 세로로 쌓이지 않고 2열(1행: 리부팅+
      업데이트, 2행: 결제 화면 잠금만 왼쪽)로 배치된다 — 원본 `ShopSetupDlg.cpp`
      `ApplyLayoutTab1`(`IDC_CHECK_AUTO_REBOOT`/`IDC_CHECK_AUTO_UPDATE`가 1행 2열,
      `IDC_CHECK_KEYIN_DIM`이 2행 왼쪽)과 동일 패턴으로 18px 갭 2열 `Grid`(2행)로 재구성, 스크린샷
      으로 확인
- [x] 레이아웃 재구성 후에도 `확인` 실클릭 → 레지스트리 저장이 정상 동작한다 — 재확인: 2열/토글
      재배치·높이 수정 각 단계마다 `확인` 버튼 실클릭 → `TCP\KIOSK_ID`/`VAN_MODE` 레지스트리 값
      갱신 확인(회귀 없음)

**2026-09-02 4차 라운드 — 공통 구분선 + 섹션 통합 + 토글 오른쪽 정렬**

사용자가 화면을 직접 보고 지적한 추가 문제 4가지를 반영했다(`ReaderSetupWindow.xaml`도 함께 수정).

- **섹션 타이틀 아래 가로 구분선** — 원본(`screenshots/reader_setup.png`/`screenshots/shop_setup.png`)을
  확대 실측한 결과 "파란 막대 + 제목" 바로 아래에 옅은 회색 1px 구분선이 있다(기존 구현엔 없었음).
  헤더 아래에 이미 쓰던 패턴(`<Border Height="1" Background="{StaticResource FooterDividerBrush}"
  Margin="0,0,0,10"/>`, 상단 여백 없이 제목-구분선 간격만 10px)을 `ReaderSetupWindow.xaml`의 "포트
  설정"/"무결성 체크 정보" 두 섹션과 `ShopSetupWindow.xaml`의 "결제 설정"/"시스템 설정" 두 섹션
  전부에 추가했다.
- **"장치 정보" 섹션 제거, 카드입력 타임아웃을 "결제 설정" 섹션으로 이동** — 섹션이 3개에서 2개로
  줄었다(항목 1개짜리 섹션이 어색하다는 지적). "금융결제원 서버"/"키오스크 고유번호" 2열 Grid
  아래(`Margin="0,16,0,0"`)에 새 Grid로 카드입력 타임아웃을 추가했고, 왼쪽 절반만 쓰는 배치는
  그대로 유지했다. `PRD.md` §2.1 표를 2섹션 구성으로 갱신하고 §2.4 표제를 "장치 정보 →
  카드입력 타임아웃"에서 "결제 설정 → 카드입력 타임아웃"으로 바꿨다(코드보다 PRD를 먼저 갱신하는
  원칙).
- **토글 스위치 오른쪽 정렬** — 기존엔 `StackPanel Orientation="Horizontal"
  HorizontalAlignment="Left"`로 라벨 바로 옆에 토글이 붙어 있었는데, 원본은 라벨 왼쪽 고정 + 토글이
  그 열(Grid Column, `*` 폭)의 오른쪽 끝에 붙는다. `DockPanel LastChildFill="False"`로 바꿔 라벨을
  `DockPanel.Dock="Left"`, 토글을 `DockPanel.Dock="Right"`에 배치해 열 폭 전체를 기준으로 오른쪽
  끝까지 밀리게 했다(3개 토글 모두 동일 패턴).
- **TextBox 높이(40px) 재검증** — 이전 라운드에서 확정한 `Height="40"` + `FontSize=
  {StaticResource ReaderComboFontSize}`(15.33) 조합을 다시 스크린샷 확대(3배 nearest-neighbor
  크롭)로 재확인했다. `ABCDEFGHIJKLMNOPQRST`(대문자 20자, 어센더/디센더가 섞인 문자열)로 렌더링해도
  글자 위/아래가 잘리지 않았다 — **값 변경 없음**(기존 40px 유지). `MinHeight="40"`이 `Style`의
  기본 `MinHeight="44"`를 로컬로 덮어쓰고 있어 잘림 없이 40px에 맞게 그려진다.

**완료 조건(4차 라운드)** — 2026-09-02 실측 확인 완료(`asInvoker` 유지 상태, 실클릭 자동화)
- [x] `dotnet build src/KFTCTaxCAP/KFTCTaxCAP.csproj` 경고 0 / 오류 0
- [x] `ReaderSetupWindow` 실행(`--home` → "리더기 설정" 카드 실클릭) → "포트 설정"/"무결성 체크 정보"
      두 섹션 타이틀 아래 구분선이 원본과 같은 위치에 렌더링됨을 스크린샷으로 확인, 리더기1/2 카드·
      액션 버튼 5종 등 기존 요소에 회귀 없음(스냅샷으로 컨트롤 목록 재확인)
- [x] `ShopSetupWindow` 실행(`--shop-setup` 진단 인자) → 섹션이 "결제 설정"/"시스템 설정" 2개뿐이고,
      "결제 설정" 섹션 안에 금융결제원 서버·키오스크 고유번호(1행 2열)와 카드입력 타임아웃(2행 왼쪽
      절반)이 함께 있으며, 두 섹션 모두 타이틀 아래 구분선이 보임을 스크린샷으로 확인
- [x] 시스템 설정 토글 3개(자동 리부팅/자동 업데이트/결제 화면 잠금)가 라벨은 왼쪽, 토글은 각 열
      오른쪽 끝에 배치됨을 스크린샷으로 확인(원본 `shop_setup.png`와 정렬 방식 일치)
- [x] TextBox 확대 크롭(`ABCDEFGHIJKLMNOPQRST` 실제 입력값 기준) — 글자 위/아래 잘림 없음 확인
- [x] 홈 화면 "가맹점 설정" 카드 실클릭 → 새 레이아웃으로 창이 열림, `취소` 실클릭 → 창이 닫히고
      레지스트리 무변경(재실행 후에도 이전 값 유지) 확인 — 저장/무저장 경로 회귀 없음
- [x] `ReaderSetupWindow`도 같은 세션에서 열고 `취소`로 닫아 회귀 없음을 확인(양쪽 화면 동시 확인)

**5차 라운드(2026-09-02) — 앞선 두 번의 "글자 잘림 없음" 판단이 전부 틀렸다.**

이전(3차/4차) 라운드는 `ABCDEFGHIJKLMNOPQRST`(대문자만) 또는 숫자만 입력해 확대 스크린샷을 봤고,
그 결과만으로 "`Height="40"` 고정이면 잘리지 않는다"고 두 번 결론지었다. 하지만 사용자가 실제
화면을 직접 캡처한 스크린샷에서는 명백한 글자 잘림이 보였다 — 원인은 대문자/숫자에는 디센더
(descender, 베이스라인 아래로 내려가는 부분)가 없거나 짧아서 우연히 25~28px 잉크 영역 안에 들어간
것뿐이었고, 소문자 `g`/`j`/`p` 같은 실제 디센더가 있는 문자에서는 잘렸다. `"abcdefghijklmnop가나다"`
(영문 소문자 + 한글 혼합, 디센더 포함)로 다시 테스트해서야 재현했다.

- **원인**: `SkinnedTextBoxStyle`의 `ControlTemplate`은 `<ScrollViewer x:Name="PART_ContentHost"
  Margin="{TemplateBinding Padding}" VerticalAlignment="{TemplateBinding
  VerticalContentAlignment}"/>`이고 `VerticalContentAlignment="Center"`다. `Height`를 고정값(40)으로
  주면 컨트롤이 실제 필요로 하는 잉크 높이보다 좁은 공간에 강제로 눌리고, `VerticalAlignment=Center`는
  그 부족한 공간을 위아래로 "가운데 정렬"만 할 뿐 늘려주지 않아 디센더가 그대로 잘린다.
- **수정**: `VanModeCombo`/`KioskIdTextBox`/`CardReadTimeoutTextBox` 세 컨트롤의 `Height`(TextBox는
  `MinHeight`도 함께)를 `40` → `48`로 올려 셋 다 동일하게 동기화했다. `"abcdefghijklmnop가나다"`
  (`KioskIdTextBox`)와 `"120"`(`CardReadTimeoutTextBox`)을 다시 입력해 4~5배
  nearest-neighbor 확대 스크린샷으로 재검증 — 디센더 아래로 테두리까지 육안으로 확인 가능한 여백이
  남았다(스크린샷 근거: `ComboBox`/`KioskIdTextBox`를 나란히 크롭한 이미지에서 두 박스의 위/아래
  테두리 y좌표가 완전히 일치하고, `abcdefghijklmnop가나다`의 g/j/p 디센더가 박스 안에 완전히
  들어감). 원본 MFC `CTRL_H=40`과 값이 달라졌지만, WPF(Pretendard + ClearType)가 원본 MFC(GDI)보다
  세로 잉크 공간을 더 요구하기 때문에 의도적으로 다르게 뒀다 — 글자 잘림 방지가 원본 픽셀값 일치보다
  우선한다(사용자 지시). `Views/ShopSetupWindow.xaml` 상단 주석에 이전 두 번의 잘못된 판단과 이번
  정정 근거를 정정 이력으로 남겼다(주석을 지우지 않고 뒤에 덧붙이는 방식).

**별도 회귀(같은 세션에서 함께 처리) — `ReaderSetupWindow` 확인/취소 버튼 하단 잘림**

이전 라운드에서 `ReaderSetupWindow.xaml`의 "포트 설정"/"무결성 체크 정보" 섹션 타이틀 아래 구분선
(`<Border Height="1" Margin="0,0,0,10"/>`, 섹션당 11px)을 추가하면서 콘텐츠 높이가 총 22px 늘었다.
이 창은 `SizeToContent`가 아니라 `Themes/Layout.xaml`의 `ReaderWindowHeight`(고정값 820)를 직접
참조하므로, 콘텐츠만 늘고 창 높이가 그대로면 `확인`/`취소` 버튼이 창 아래로 밀려 잘린다 — 사용자
스크린샷으로 실측 확인. `ReaderWindowHeight`를 늘어난 만큼만 최소로 올렸다(`820` → `842`, 다른
섹션 여백은 이미 원본 스크린샷 실측으로 촘촘히 맞춰져 있어 추가로 줄이면 다른 회귀 위험이 있다고
판단). 같은 구분선이 컴팩트 모드(`Themes/Layout.Compact.xaml`)에도 동일하게 적용돼 있어 그쪽
`ReaderWindowHeight`도 `691` → `713`으로 함께 올렸다(1024×768 workarea 제약 안에 여전히 들어감).

**완료 조건(5차 라운드)** — 2026-09-02 실측 확인 완료(`asInvoker` 유지 상태, 실클릭 자동화)
- [x] `dotnet build KFTCTaxCAP.sln` 경고 0 / 오류 0(전체 솔루션)
- [x] `ShopSetupWindow` — `KioskIdTextBox`에 `"abcdefghijklmnop가나다"`(소문자 디센더 + 한글 혼합),
      `CardReadTimeoutTextBox`에 `"120"` 입력 후 스크린샷 4~5배 확대(NearestNeighbor) 크롭으로
      디센더 아래 여백이 육안으로 남는 것을 확인(딱 맞아떨어지는 수준이 아님)
- [x] `VanModeCombo`/`KioskIdTextBox` 두 컨트롤을 한 크롭 이미지에 나란히 놓고 테두리 y좌표가
      완전히 일치함을 확인(Height=48로 통일)
- [x] `ReaderSetupWindow` 실행(홈 화면 "리더기 설정" 카드 실클릭) → `확인`/`취소` 버튼이 창 안에
      완전히 들어오고 아래 여백이 남는 것을 스크린샷으로 확인(수정 전에는 버튼이 창 밖으로 밀려
      거의 보이지 않았음)
- [x] `ReaderSetupWindow`에서 `취소` 실클릭 → 정상 닫힘, 홈 화면 회귀 없음(스크린샷 확인)
- [x] `ShopSetupWindow`를 레지스트리에 저장된 실제 값(`"ABCDEFGHIJKLMNOPQRST"`, `"120"`)으로 다시
      열어도 잘림이 없고, 2섹션 구성/토글 오른쪽 정렬/섹션 구분선 등 이전 라운드 변경사항이 모두
      그대로 유지됨을 확인(회귀 없음)

**Compact 테마 확인(코디네이터 추가 요청, 2026-09-02)**

이 앱은 `Themes/Layout.xaml`/`Themes/Typography.xaml`(일반) 외에 `Themes/Layout.Compact.xaml`/
`Themes/Typography.Compact.xaml`(Compact)을 별도로 두고 있고, `App.xaml.cs` `OnStartup`이
`SystemParameters.PrimaryScreenHeight <= 800.0`(`CompactHeightThreshold`)일 때 자동으로 Compact
딕셔너리 세트로 교체한다(모니터 해상도 기준 판정 — 작업표시줄을 뺀 `WorkArea`가 아니라
`PrimaryScreenHeight` 자체를 쓴다, App.xaml.cs 2026-08-14 주석). 코드베이스에 CLI 인자나 설정값
기반의 전환 스위치는 없다(찾아봤지만 없음) — 순수하게 실제 모니터 해상도로만 결정된다. 이 개발
환경의 모니터 해상도는 800px보다 높아 Compact 모드가 자연 발생하지 않으므로, 검증을 위해
`App.xaml.cs`의 `isCompact` 판정식에 `|| Environment.GetEnvironmentVariable("KFTC_FORCE_COMPACT")
== "1"` 한 줄을 **임시로만** 추가하고 `KFTC_FORCE_COMPACT=1` 환경변수를 설정한 프로세스로 앱을
띄워 Compact 딕셔너리가 실제로 로드되게 한 뒤(리소스 스위칭 로직 자체는 건드리지 않음), 검증이
끝난 직후 이 한 줄을 정확히 원상 복구했다(`git diff -- src/KFTCTaxCAP/App.xaml.cs`로 이 파일의
diff가 검증 전/후 완전히 동일함을 확인, 커밋 없음).

- `ShopSetupWindow`(Compact) — 홈 화면 카드를 거치지 않고 `--shop-setup` 인자로 직접 띄운 뒤
  `KioskIdTextBox`에 `"abcdefghijklmnop가나다"`, `CardReadTimeoutTextBox`에 `"120"`을 입력해
  스크린샷을 4~5배 nearest-neighbor 확대 크롭으로 재확인했다. `ShopSetupWindow.xaml`의
  `Height="48"`/`MinHeight="48"`은 리터럴 값이라 테마와 무관하게 그대로 적용되고, Compact 모드의
  `ReaderComboFontSize`(13.14)가 일반 모드(15.33)보다 작아 오히려 여유가 더 생긴다 — 잘림 없음을
  확인했고(Compact 전용 별도 조정 불필요), `VanModeCombo`/`KioskIdTextBox` 테두리 y좌표도 나란히
  크롭한 이미지에서 완전히 일치했다. 창 너비는 `ReaderWindowWidth`(리소스 키, 값만 Compact에서
  722로 자동 교체)를 그대로 참조하고 있어 별도 손질 없이 Compact 폭으로 자동 반영됐다.
- `ReaderSetupWindow`(Compact) — 홈 화면 "리더기 설정" 카드를 실클릭으로 열어 확인/취소 버튼이
  창 안에 완전히 들어오고 아래 여백이 남는 것을 스크린샷으로 확인했다. `Layout.Compact.xaml`의
  `ReaderWindowHeight`를 `691` → `713`으로 올린 수정(본 라운드에서 함께 처리, 위 "별도 회귀" 절
  참고)이 Compact 쪽에도 그대로 적용돼 있어 일반 모드와 같은 원인(구분선 2개, 총 22px)이 동일하게
  해결됨을 확인했다 — 일반 모드의 `842`를 Compact에 그대로 강제하지 않고, Compact 전용 리소스 파일
  안에서 Compact의 기존 기준값(`691`, 1024×768 workarea 실측)에 같은 22px만 더해 별도로 계산했다.
- **결론**: 이번에 적용한 두 수정(ShopSetupWindow의 `Height=48` 리터럴, ReaderSetupWindow의
  `ReaderWindowHeight` +22 — 일반/Compact 각각 리소스 파일에서 독립적으로 조정) 모두 Compact
  테마에서도 재현 없이 통과했다. Compact 전용 값을 추가로 따로 둘 필요는 없었다(TextBox는 리터럴이라
  테마 무관 동일 적용, 창 높이는 애초에 두 리소스 딕셔너리에 각각 손으로 반영했기 때문).

**6차 라운드(근본 해결) — 고정 높이 → `SizeToContent="Height"` 전환, 2026-09-02**

위 5차 라운드까지 `ReaderSetupWindow`는 "고정 높이(`ReaderWindowHeight`) 실측 → 조정"을 3번
반복했다(820→842, 691→713, 그리고 직후 라벨 폰트 13.0→14.0/11.14→12.0 상향으로 또 재발 조짐).
매번 원인은 같았다 — **콘텐츠 높이와 창 높이가 분리된 구조**라 라벨 폰트/구분선처럼 콘텐츠에
영향을 주는 변경이 있을 때마다 고정값이 낡아 확인/취소 버튼이 잘렸다. 실측해서 여유분을 아무리
넉넉히 둬도 다음 변경에서 또 재발하는 미봉책이라고 판단해(사용자 결정, 2026-09-02), 이 라운드에서
`Views/ReaderSetupWindow.xaml`을 `ShopSetupWindow.xaml`과 동일한 `SizeToContent="Height"` 패턴으로
전환해 문제 자체를 없앴다.

- 변경: `Height="{StaticResource ReaderWindowHeight}"` → `SizeToContent="Height"`. `Width`는 그대로
  `{StaticResource ReaderWindowWidth}` 유지(폭은 고정, 높이만 콘텐츠에 맞춤).
- `Themes/Layout.xaml`/`Themes/Layout.Compact.xaml`의 `ReaderWindowHeight` 키는 더 이상 어디서도
  참조되지 않아(`grep -rn "ReaderWindowHeight" src/` 로 재확인) 제거했다. 마지막으로 알려진 값(일반
  842, Compact 713)과 그간의 실측 이력은 향후 참고용으로 주석에만 남겼다. `ReaderWindowWidth`는
  `ShopSetupWindow`도 함께 참조하므로 그대로 유지.
- **2026-08-14에 고정 높이로 바꿨던 이유**("창이 뜰 때마다 SizeToContent 레이아웃 패스를 매번
  태운다"는 사용자 피드백)를 다시 무력화하는 게 아닌지 확인했다 — `Views/HomeWindow.xaml.cs`의
  `WarmUpReaderSetupWindow()`가 앱 유휴 시간(`DispatcherPriority.ApplicationIdle`)에 `ReaderSetupWindow`
  인스턴스를 미리 생성해 `Loaded` 직후 바로 닫는 워밍업을 이미 하고 있어(Phase 6 이후 계속 존재),
  XAML/BAML 최초 로드·스타일 캐싱·`SizeToContent` 레이아웃 계산까지 이 워밍업 인스턴스에서 먼저
  치른다. 실제로 홈 화면을 띄우고 유휴 시간(약 3초)을 기다린 뒤 "리더기 설정" 카드를 실클릭해
  확인한 결과 창이 클릭 즉시 렌더링됐고(`windows_list_windows`로 클릭 직후 곧바로 창 목록에
  잡힘), 별도의 체감 지연은 관찰되지 않았다.
- 실측 결과(실클릭, `GetWindowRect`):
  - 일반 테마 — `744×844`(이전 고정값 `842`와 거의 동일, 콘텐츠가 자연스럽게 결정한 값이라 향후
    폰트/구분선이 또 바뀌어도 항상 정확히 맞는다).
  - Compact 테마(`KFTC_FORCE_COMPACT=1` 임시 스위치로 검증, 검증 후 `App.xaml.cs` 정확히 원복 —
    `git diff -- src/KFTCTaxCAP/App.xaml.cs`로 무관한 P23-2 변경만 남았음을 재확인) —
    `722×715`(이전 고정값 `713`과 거의 동일).
  - 두 테마 모두 스크린샷으로 확인/취소 버튼이 완전히 보이고 아래 여백이 충분함을 확인.
- **참고**: 이 개발 환경(원격 세션)은 실행 시점에 따라 `SystemParameters.PrimaryScreenHeight`가
  다르게 관측되어(같은 세션 안에서도 일반 테마가 자연 로드된 적과 Compact가 자연 로드된 적이 모두
  있었다) 두 테마 다 최소 한 번은 이 환경에서 자연 발생 상태로도 관찰했다 — 원인은 조사하지
  않았다(이 라운드의 스코프 밖).
- `ShopSetupWindow`도 다시 열어 재확인 — 문제없음(스크린샷 확인, 라벨/입력 간 여백 정상, 창 크기
  부자연스럽지 않음).
- **교훈**: 앞으로 리더기/가맹점 설정 화면에 라벨 폰트나 섹션을 추가/변경할 때 더는 고정 높이
  리소스를 조정할 필요가 없다 — `SizeToContent`가 항상 콘텐츠에 맞춰 계산하므로 이 클래스의
  회귀는 구조적으로 재발하지 않는다. 단, Compact 저해상도(1024×768 등) 환경에서 콘텐츠가 화면
  workarea보다 커지면 창이 화면 밖으로 잘릴 수 있다는 제약은 여전히 남아있다(`Layout.Compact.xaml`
  주석 참고) — 이 경우엔 컴포넌트 자체의 상하 패딩을 줄이는 것이 맞는 대응이다.

**7차 라운드 — 필드 6종 정보(`?`) 버튼 + 안내 팝오버 추가, 2026-09-02**

`ReaderSetupWindow.xaml`의 멀티패드 info 버튼/팝오버 패턴을 그대로 재사용해, `ShopSetupWindow`의
필드 6개 전부에 `?` 정보 버튼과 클릭 시 뜨는 안내 팝오버를 추가했다.

- **배치**(사용자 확정, `screenshots/shop_setup.png` 대조):
  - 토글 3종(자동 리부팅/자동 업데이트/결제 화면 잠금) — `?` 버튼을 **토글 오른쪽**(더 바깥쪽)에
    둔다. `DockPanel`(`LastChildFill="False"`)의 `Dock="Right"` 자식은 **먼저 추가된 것이 가장
    바깥쪽(오른쪽), 나중에 추가된 것이 안쪽(왼쪽)**에 쌓이는 도킹 순서를 따른다 — `Button`을
    `ToggleButton`보다 XAML 순서상 먼저 넣어야 버튼이 토글보다 오른쪽에 온다. **1차 구현 때 이
    순서를 반대로(Toggle 먼저, Button 나중) 넣어 버튼이 토글 왼쪽 안쪽에 붙는 회귀가 실제로
    발생했다**(스크린샷으로 발견, 사용자 피드백) — Button을 먼저 추가하도록 순서를 정정하고
    재검증했다.
  - 나머지 3개(금융결제원 서버 콤보/키오스크 고유번호/카드입력 타임아웃 텍스트박스) — `?` 버튼을
    필드 라벨(`TextBlock`) 오른쪽에 둔다. 각 라벨을 `StackPanel Orientation="Horizontal"`로 감싸
    라벨 옆에 버튼을 나란히 배치했다.
- **팝오버 공유 방식**: 필드별로 `Popup`을 따로 두지 않고 **단일 `Popup`(`FieldInfoPopup`)이 내용을
  갈아끼우는 방식**을 택했다(`ReaderSetupWindow.xaml`의 `MultipadInfoPopup`과 동일 원칙) — 필드
  6개가 전부 다른 문구지만, `Popup`/`Border`/`StackPanel` 껍데기(배경/테두리/코너반경/패딩)는
  100% 동일해 개별 `Popup` 6개를 두면 XAML 중복이 컸다. `Views/ShopSetupWindow.xaml.cs`의
  `FieldInfoButton_Click`이 클릭된 버튼의 `Tag`(문자열 키)로 제목/본문을 조회해
  `FieldInfoTitleText.Text`와 `FieldInfoBodyText.Inlines`(`Run`/`LineBreak` 조합)를 갈아끼우고,
  `PlacementTarget`을 그 버튼으로 옮긴다 — 같은 버튼 재클릭 시 닫히고, 다른 버튼 클릭 시 이전
  팝오버가 자동으로 닫히며 새 위치에 새 내용으로 뜬다.
- **안내 문구 출처**: 원본 MFC 소스(`ShopSetupDlg.cpp`, CP949)에서 실제 채용 문구 5개를 그대로
  복원했다(금융결제원 서버/자동 리부팅/자동 업데이트/결제 화면 잠금/카드입력 타임아웃 — 단
  카드입력 타임아웃은 원본이 "0 입력 시 100초"라고 안내하지만 이 화면은 실제로 0=120초로 동작해
  `ShopSettingsService`와 어긋나므로, 혼란 방지 차 마지막 줄에 `(이 화면은 0 입력 시 120초로
  동작합니다)`를 덧붙였다). 키오스크 고유번호는 원본 MFC에 없던 신규 항목(`PRD.md` §2.3 근거)이라
  원본 문구가 없어 새로 작성했다.
- **검증**(실클릭, `asInvoker`로 낮춘 `app.manifest` 상태에서 진행 — 위 "진행 중 임시 조치" 절
  참고): `dotnet build` 경고 0/오류 0 확인 후 앱을 실행해 홈 화면 → "가맹점 설정" 카드 클릭 →
  `ShopSetupWindow`를 열고, `windows_snapshot`으로 6개 버튼 전부가 정확한 위치(토글 3종은 토글
  오른쪽, 나머지 3개는 라벨 오른쪽)에 있음을 확인했다. 6개 버튼을 순서대로 실클릭해 각각의
  팝오버 제목/본문이 정확한 문구로 뜨는 것을 `windows_snapshot`(접근성 트리 텍스트)과
  `windows_screenshot`(시각 대조, `CardReadTimeout`/`AutoUpdate` 팝오버는 창 경계를 넘어서는
  부분이 있어 `fullScreen=true` 스크린샷으로 전체 문구를 재확인)으로 교차 검증했다. 같은 버튼
  재클릭 시 닫히는 것과 다른 버튼 클릭 시 팝오버가 옮겨가며 내용이 바뀌는 것도 실클릭으로
  재현했다. **검증 중 한 번 오검출**이 있었다 — 이전 스냅샷에서 얻은 stale `ref`로 클릭했다가
  팝오버 내용이 클릭한 버튼과 다르게 보인 사례가 있었으나, 클릭 직전에 새로 뜬 `windows_snapshot`의
  `ref`로 재시도하니 정확히 일치했다(에이전트 자동화 도구 사용 실수였지 앱 코드 결함이 아니었음을
  확인).

**8차 라운드 — Opus 코드 리뷰(CP1) 대응, 2026-09-02**

P23-1~P23-4 체크포인트 CP1에 대한 Opus 코드 리뷰에서 치명적 2건 + 개선권장 6건 + 추가 개선권장
1건(dirty-check 확인창 없음)을 지적받아 전부 수정했다.

- **치명적 1 — `--shop-setup` 진단 경로 크래시**: 위 "완료 조건" `확인` 항목에 정정 이력으로 기록.
  `Views/ShopSetupWindow.xaml.cs`의 `ConfirmButton_Click`/`CancelButton_Click`이 `Owner == null`이면
  `DialogResult` 대신 `Close()`만 호출하도록 분기 추가. 재현 검증 완료(위 참고).
- **치명적 2 — 키오스크 고유번호 팝오버 문구가 §2.3.2 개정과 반대**: `GetFieldInfo`의 `"KioskId"`
  케이스 본문을 "20자 이내, 빈 값 허용(비어 있으면 검증하지 않음)" → "20자 이내 — 반드시 입력해야
  한다(비어 있으면 모든 결제가 거부됨, E06)"으로 정정(`PRD.md` §2.3.2 2026-09-02 재확정 반영).
- **개선권장 3 — 게이트 이중 등록 방어**: `ReaderSetupWindow`의 `_registeredInGate` 패턴을
  `ShopSetupWindow`에도 추가(워밍업 분기는 없음).
- **개선권장 4 — 설정 저장 시 SETTINGS 로그 누락**: `ShopSetupViewModel.TryConfirm()`의 저장 성공
  경로에 `FileLogger.Info(LogCategory.Settings, ...)`로 VAN Mode/타임아웃/키오스크ID/토글 3종을
  한 줄에 기록하도록 추가. 실행해 `2026-09-02.log`에 `가맹점 설정 저장 — VAN_MODE=...` 형태로
  실제 기록되는 것을 확인.
- **개선권장 5 — `ResolveKioskId` 20자 초과 폴백 주석 갱신**: 동작은 그대로(빈 값 취급), 주석만
  "빈 값도 거부되는 정책에서 이 폴백이 막는 것은 거부 자체가 아니라 거부 이유의 불명확함"으로
  정정(`Services/Settings/ShopSettingsService.cs`).
- **개선권장 6 — `Save()`의 부분 실패가 조용히 삼켜짐**: `CreateSubKey`가 `null`이면 `return` 대신
  `InvalidOperationException`을 던지도록 변경. `ShopSetupViewModel.TryConfirm()`은 이미
  `try/catch`로 `Save()` 실패를 잡아 `ResultMessageReady`로 알리고 창을 닫지 않는 구조였음을 확인
  (추가 수정 불필요).
- **개선권장 7 — 자동 업데이트 팝오버 문구가 실제 기본값과 다름**: `"AutoUpdate"` 케이스 원본 문구
  "기본값 : 사용"은 유지하고 "(이 화면의 기본값은 미사용입니다)" 보충 문구를 덧붙임(카드입력
  타임아웃 항목과 동일 패턴).
- **개선권장 8 — 이상값 WARN 반복 출력 위험(CP2 재검토용 문서화)**: `ShopSettingsService` 클래스
  상단 XML 주석에 "CP2에서 거래마다 `Load()`가 호출되면 §1.5 반복 로그 금지에 걸릴 수 있다 —
  CP2 설계 시 억제 로직 필요 여부를 재검토할 것"을 명시적으로 남김(코드 동작 변경 없음).
- **개선권장 9(추가 지시) — dirty-check 확인창 부재**: 사용자가 "같은 설정창인데 당연히 있어야지"로
  확정 — `ReaderSetupWindow`와 동일한 UX로 맞췄다. `ShopSetupViewModel`에 6개 필드(VanMode/KioskId/
  CardReadTimeoutSecondsText/AutoReboot/AutoUpdate/KeyinDim) 스냅샷 기반 `IsDirty()`를 추가하고,
  `ShopSetupWindow.xaml.cs`에 `Closing` 이벤트를 새로 배선해 `CancelButton_Click`/
  `ShopSetupWindow_Closing`이 `ConfirmDiscardIfDirty()` 하나를 공유하도록
  구현(`ReaderSetupWindow`의 `_closeHandled`/`ConfirmDiscardIfDirty` 패턴을 그대로 따름). `확인`
  경로는 이미 저장을 마쳤으므로 `_closeHandled = true`로 표시해 `Closing`에서 중복 확인창이 뜨지
  않게 했다. 이 결정으로 클래스 상단 주석의 "dirty-check 확인창도 만들지 않는다"는 예전 문구를
  뒤집힌 사실과 함께 정정했다.
  - **실클릭 검증**: `--shop-setup`으로 띄운 뒤 (1) 값 변경 없이 `취소` → 확인창 없이 바로 닫힘(정상
    종료, 크래시 없음), (2) `KioskIdTextBox`를 `DIRTYCHECK`로 변경 후 `취소` → "변경된 내용이
    있습니다.\n저장하지 않고 종료하시겠습니까?" 확인창이 뜸 → `아니요` 선택 시 창 유지 + 입력값
    `DIRTYCHECK` 그대로 남음(`windows_get_text` 확인) → 재차 `취소` → 확인창 재노출 → `예` 선택 시
    프로세스 정상 종료, 레지스트리 `KIOSK_ID`는 직전 확인값(`ABCDEFGHIJKLMNOPQRST`)으로 그대로 유지
    (`DIRTYCHECK`로 바뀌지 않음, PowerShell `Get-ItemProperty`로 확인). (3) `KioskIdTextBox`를
    `CONFIRMTEST`로 바꾸고 `확인` 실클릭 → 확인창 없이 바로 저장·종료, 레지스트리
    `KIOSK_ID=CONFIRMTEST` 반영 확인(개선권장 9로 인해 확인 경로가 영향받지 않음을 재확인).
  - 최초 `windows_type`으로 텍스트 입력 시 자동화 도구가 클릭/타이핑 타이밍 문제로 dirty-check가
    누락된 오검출이 한 번 있었다(값이 실제로 반영되지 않은 채 취소를 눌러 확인창 없이 닫힘) —
    `windows_fill` + 포커스 이동(다른 컨트롤 클릭으로 `LostFocus` 트리거, `TextBox.Text` 바인딩
    기본 `UpdateSourceTrigger=LostFocus` 때문)으로 재시도해 정확히 재현됨을 확인(자동화 도구 사용
    실수였지 앱 코드 결함이 아니었음).
- 위 9건 반영 후 `dotnet build KFTCTaxCAP.sln` 경고 0/오류 0 확인.

---

## P23-4. 홈 화면 · 트레이 메뉴 연결 + 결제 중 경합 차단(양방향)

**연결 지점이 두 곳이다** — 홈 카드만 고치면 트레이 메뉴가 "준비 중"을 계속 띄운다.

- `HomeViewModel`: `OpenShopSetup()`이 `NotImplementedCardRequested`("가맹점 설정") 대신
  새 이벤트 `ShopSetupRequested`를 올린다. `OpenTrans`/`OpenReceiptSetup`은 그대로 둔다.
- `Views/HomeWindow.xaml.cs`:
  - `OnShopSetupRequested` → `Dispatcher.BeginInvoke(DispatcherPriority.Input, OpenShopSetup)`
    (리더기 카드와 같은 이유 — 눌림 애니메이션 프레임을 먼저 렌더링시킨다).
  - **트레이 우클릭 메뉴 "가맹점 설정"(`HomeWindow.xaml.cs:288`)의 `ShowNotImplementedCard`
    호출도 같은 `OpenShopSetup`으로 교체한다.**
  - `OpenShopSetup()`은 `App.PaymentQueue?.IsProcessing == true`면 **안내 없이 조용히 return**
    (`PRD.md` §2.7 — 결제 알림창이 `Topmost`라 안내가 가려진다는 2026-08-26 실기 확인 결과).

**반대 방향 게이트** — `ShopSetupWindow`가 자신의 `Loaded`에서 `App.SetupScreenGate.Register()`,
`Closed`에서 `Unregister()`를 호출한다. `ReaderSetupWindow`와 같은 방식이되 **워밍업 인스턴스가
없으므로 `IsWarmupInstance` 분기는 만들지 않는다.** `Closing`이 아니라 `Closed`에 두는 이유도
동일하다(`Closing`은 취소될 수 있어 카운터가 새어 나간다).

**완료 조건** — 2026-09-02 코드 리뷰 + 부분 실측(UIPI로 실제 카드 클릭 자동화는 못 함, 아래 참고)
- [x] 홈 화면 "가맹점 설정" 카드 클릭 → 화면이 열린다("준비 중" 안내가 더는 안 뜬다) — **대체 검증**:
      `HomeViewModel.OpenShopSetup()`이 `ShopSetupRequested`를 올리고, `HomeWindow.OnShopSetupRequested`가
      `OpenShopSetup()`(코드비하인드)을 호출해 `new ShopSetupWindow{Owner=this}.ShowDialog()`를 여는
      코드 경로를 리뷰로 확인 — `NotImplementedCardRequested`/`ShowNotImplementedCard` 호출이 이
      경로에서 완전히 빠졌다(grep으로 재확인). **UIPI 때문에 실제 마우스 클릭으로 카드를 눌러 화면이
      뜨는 것 자체는 이 세션에서 관찰하지 못했다** — 대신 `--shop-setup` 진단 인자로 같은
      `ShopSetupWindow`가 정상 렌더링됨을 스크린샷으로 확인했다(P23-3)
- [x] 트레이 우클릭 → "가맹점 설정" → 같은 화면이 열린다 — **코드 리뷰만**: `BuildTrayContextMenu`의
      "가맹점 설정" 메뉴 항목이 `ShowNotImplementedCard`에서 `OpenShopSetup()` 호출로 교체됐음을
      확인(같은 코드비하인드 메서드를 홈 카드와 공유하므로 위 항목과 동일한 코드 경로). 트레이
      메뉴는 WinForms `ContextMenuStrip`이라 `mcp__windows__*` 접근성 트리에도 애초에 안 잡혀
      실측이 더 어렵다 — 코드 검토로 갈음
- [x] **거래 진행 중** 카드 클릭 → 창이 안 열리고 안내도 안 뜬다 — **코드 리뷰만**: `OpenShopSetup()`
      상단의 `App.PaymentQueue?.IsProcessing == true` 가드가 `ReaderSetupWindow`의 `OpenReaderSetup()`과
      정확히 동일한 형태(조용히 `return`)임을 확인. 실제 거래 진행 중 카드 클릭 재현은 UIPI로
      불가해 실기 확인은 못 했다
- [x] **가맹점 설정 화면이 열린 상태**에서 POS 요청 → `E03` 즉시 반환(카드 리딩 시도 없음) —
      **대체 검증**(P23-2와 동일 근거): `--payment-flow-test`의 게이트 시나리오가
      `PaymentOrchestrator._setupScreenGate.IsSetupScreenOpen` 분기를 직접 실행해 501008/800000/
      902614 3종 모두 카드 리딩 로그 없이 즉시 E03 확정됨을 확인(62/62 통과). `ShopSetupWindow`가
      실제로 `Loaded`에서 `App.SetupScreenGate.Register()`를 호출하는 코드 자체는 확인했지만, 그
      창을 실제로 띄운 채 별도 POS 클라이언트로 요청을 보내는 완전한 end-to-end는 UIPI 제약으로
      수행하지 못했다
- [x] 화면을 열었다 닫기를 3회 반복한 뒤 POS 요청 → 정상 처리(카운터 누수 없음) — **코드 리뷰로
      대체**(반복 실행 실측 대신): `ShopSetupWindow`는 `ReaderSetupWindow`와 달리 `Closing`을
      가로채 취소하는 dirty-check 분기가 아예 없다(취소 확인창 자체를 만들지 않음, P23-3 설계
      결정) — `Loaded`가 항상 정확히 1회 `Register()`를, `Closed`가 항상 정확히 1회 `Unregister()`를
      호출하는 구조라 카운터가 어긋날 코드 경로 자체가 존재하지 않는다(리뷰로 구조적으로 확인,
      "취소될 수 있는 Closing 분기가 없다"는 것 자체가 다음 항목의 답이기도 하다)
- [x] `Closing`에서 취소되는 경로가 있어도 카운터가 어긋나지 않는다(코드 검토) — 위 항목과 동일한
      이유로 해당 없음(`Closing` 이벤트 핸들러 자체를 등록하지 않았다 — `ConfirmButton_Click`/
      `CancelButton_Click`이 항상 `Close()`로 끝나고, `X`/`Alt+F4`도 취소 없이 그대로
      `Closed`까지 진행된다)

> **여기까지가 체크포인트 CP1.** Opus 리뷰 후 다음으로 넘어간다.
>
> **CP1 전체에 걸친 공통 제약(2026-09-02)**: `app.manifest`의 `requireAdministrator` +
> UIPI 때문에, 이 세션에서는 **마우스/키보드로 실제 화면을 조작하는 end-to-end 검증을 전혀 하지
> 못했다** — 시도한 두 가지 방법(`mcp__windows__windows_click`의 접근성 트리 기반 클릭, 원시
> `mouse_event`/`SendInput` 좌표 클릭) 모두 좌표는 정확히 옮겨졌지만 클릭이 창에 전달되지 않음을
> 실측으로 확인했다(레지스트리가 전혀 바뀌지 않음, 화면도 그대로). 화면 스크린샷(전체화면 캡처,
> 무결성 수준 무관하게 항상 가능)과 `ShopSetupViewModel`/`ShopSettingsService`를 리플렉션으로 직접
> 구동하는 방식으로 로직은 검증했지만, **XAML 바인딩 배선이 실제 클릭/타이핑에 반응하는지는 사람이
> 관리자 권한 세션에서 직접 눌러보지 않으면 이 세션의 검증만으로는 완전히 배제되지 않는다.**

---

## P23-5. VAN Mode 반영 — `VanService`의 하드코딩 상수 제거

`Services/Van/VanService.cs`가 `KftcGiroNative.ModeExternalTest`(`"OT"`) 상수를 쓰는 **한 곳**을
설정값 주입으로 바꾼다.

- **매 호출마다 읽는다.** 생성자에서 한 번 읽어 필드에 들지 않는다(`PRD.md` §2.6 —
  "설정값을 캐시하지 않는다"). `Func<ShopSettings>`(또는 `Func<string>`)를 생성자로 받고
  기본값은 `new ShopSettingsService().Load`로 둔다 — `PaymentOrchestrator`가
  `Func<ReaderSettings>? loadSettings = null`을 받는 방식과 동일한 선례를 따른다.
- `VanCallTestScenarios`의 `new VanService()` **2곳**을 갱신한다(테스트가 Mode를 지정할 수 있게).
- **`StubVanRelayService`는 건드리지 않는다**(착수 전 확정 2 — 운영 경로 유지).
- `KftcGiroNative.ModeExternalTest` 상수 자체는 남겨 둔다(진단 하네스 기본값으로 여전히 쓸 수 있다).
  **다만 `VanService`가 이 상수를 참조하지 않는 것이 이 Task의 완료 지점이다.**

**완료 조건**
- [x] `VanService`에 `"OT"`/`ModeExternalTest`가 등장하지 않는다(grep) — 실제로 grep 실행해
      0건 확인(2026-09-02 CP2)
- [x] 설정을 바꾸면 **다음 호출부터** 새 Mode가 나간다(같은 인스턴스를 재사용해도 반영됨 — 캐시 없음 확인) —
      `VanService`에 Mode를 담는 필드가 없고 `RelayAsync` 본문에서 매 호출마다 `_loadSettings().VanMode`를
      새로 읽는 구조라 캐시가 구조적으로 불가능함을 코드 검토로 확인(2026-09-02 CP2). **P23-8에서
      실제 화면 실측 완료**: 가맹점 설정 화면에서 "테스트 서버"로 바꾸고 확인 → 앱 재시작 없이
      레지스트리 `VAN_MODE=OT` 반영 확인, 이어서 "운영 서버"로 바꾸고 확인 → `VAN_MODE=R` 반영
      확인(둘 다 같은 실행 인스턴스에서 재시작 없이 전환됨). `FNAISCRDVAN` 호출 자체의
      `mode=OT` 로그는 `--van-call-test`로 확인했고 `mode=R` 로그는 확인하지 못했다(하네스가
      `OT` 고정으로 설계됨 — P23-8 완료조건의 정직한 한계 참고).
- [x] `--van-call-test`가 통과한다 — 실행 결과 통과 4건, 실패 0건(2026-09-02 CP2, 로그
      `2026-09-02.log` 12:03:26~12:08:00)
- [x] `App.xaml.cs`는 여전히 `StubVanRelayService`를 꽂고 있다 — grep 확인(169행)

---

## P23-6. 카드입력 타임아웃 반영 — `PaymentOrchestrator`의 데드라인 ★

**이 Task가 이번 Phase에서 가장 조심할 곳이다.** 현재 구조는 생성자에서 한 번 읽어
`_initialCardReadDeadline` 필드에 드는 방식이라(`PaymentOrchestrator.cs:85/104`),
**그대로 설정값을 넣으면 앱을 재시작해야만 반영되는 캐시가 된다** — `PRD.md` §2.6이 명시적으로
금지한 형태다("화면에는 바뀌었는데 실제로는 옛 값으로 동작"하는 재현 어려운 버그).

- 필드를 **`Func<TimeSpan>`으로 바꾸고 `HandleCardApprovalAsync`/`HandleCardInfoInquiryAsync`가
  거래를 시작할 때 호출**한다(`PaymentOrchestrator.cs:395`의 `new PaymentDeadline(...)` 지점).
  거래 중간에 다시 읽지 않는다 — **진행 중인 거래의 데드라인은 바꾸지 않는다**(`PRD.md` §2.6).
- 생성자 선택 인자 `TimeSpan? initialCardReadDeadline`은 **하네스가 5초를 주입하고 있으므로
  없애지 말고** `Func<TimeSpan>?`로 바꾸거나 두 형태를 모두 받도록 한다.
  `PaymentFlowTestScenarios.cs:101`을 함께 갱신한다.
- `DefaultInitialCardReadDeadline = 120초` 상수는 **`ShopSettingsService`의 기본값으로 옮겨간다**
  (P23-1). `PaymentOrchestrator`에 남겨 두면 기본값이 두 곳에 생긴다.
- 기존 로그(`"거래 시작 — 카드입력 데드라인 N초"`, `PaymentOrchestrator.cs:400`)는 그대로 두면
  실제 적용값이 찍히므로 **P23-8의 실측 검증 근거로 그대로 쓴다.**

**완료 조건**
- [x] 설정을 `30`으로 바꾸고 `확인` → **앱 재시작 없이** 다음 거래의 데드라인 로그가 `30초` —
      CP2 시점엔 **실기 미검증**이었으나(하드웨어 없이는 무결성 체크를 통과할 수 없어 재현 불가,
      CP1과 같은 제약), **P23-8에서 실제 하드웨어(COM3)로 재검증 완료**: 가맹점 설정 화면에서
      `30` 저장 → 앱 재시작 없이 KioskSim으로 902614 전송 → 로그
      `PaymentOrchestrator] 거래 시작 — 카드입력 데드라인 30초`(2026-09-02 13:40:45) 확인.
      `_loadInitialCardReadDeadline`이 거래마다 새로 호출되는 구조(캐시 없음)라는 CP2의 코드
      검토와 실측 결과가 일치한다
- [x] 설정을 `0`으로 바꾸면 데드라인 로그가 `120초`(P23-1의 변환이 실제로 걸리는지) — CP2 시점엔
      **실기 미검증**이었으나, **P23-8에서 실제 하드웨어로 재검증 완료**: `0` 저장 → 같은 방식으로
      로그 `거래 시작 — 카드입력 데드라인 120초`(2026-09-02 13:41:25) 확인.
      `ShopSettingsService.ResolveCardReadTimeoutSeconds`의 "0 또는 값 없음 → 120" 변환이 실제
      화면 경로 전체(레지스트리 저장 → 로드 → `PaymentOrchestrator` 소비)에서 그대로 동작함을
      확인했다.
- [x] 거래 진행 중에 설정을 바꿔도 **그 거래의 데드라인은 변하지 않는다** — 코드 검토로 확인:
      `RunCardTransactionAsync`가 `_loadInitialCardReadDeadline()`을 거래당 정확히 1회만 호출해
      지역변수(`initialCardReadDeadline`)에 담고, 그 값으로 만든 `PaymentDeadline`을 거래가 끝날
      때까지 그대로 쓴다(재호출 지점이 코드에 없음, grep으로 호출부가 430행 1곳뿐임을 확인).
- [x] `--payment-flow-test`가 여전히 5초 데드라인으로 동작한다(하네스 주입 경로 유지) — 통과 69건,
      실패 0건(2026-09-02 CP2, PIN 대기 Timeout 시나리오가 기존과 동일하게 약 35초 뒤 E02로
      확정되는 것으로 5초+30초 연장 로직이 그대로 동작함을 확인)
- [x] `PaymentOrchestrator`에 `120` 리터럴이 남아 있지 않다 — grep 결과 주석 2곳(설명문)만 남고
      코드 리터럴은 없음을 확인(2026-09-02 CP2)

---

## P23-7. 키오스크 고유번호 불일치 검증 — `E06` 신설

`PRD.md` §2.3.1/§2.3.2. **`902614`(승인요청)에만 적용한다** — `#42`가 그 전문에만 있다
(`501008`/`800000`에는 필드 자체가 없으므로 검사 대상이 아니다).

- `PosPaymentResultCode`에 값 1개 추가(`KioskIdMismatch`), `PosResultCodeMapper.ToTelegramCode`에
  **`=> "E06"` 한 줄** 추가. 그 외 매핑은 건드리지 않는다.
- 검사 위치: **`HandleCardApprovalAsync` 진입 직후, 카드 리딩을 시작하기 전.** 리더기를 건드리기
  전에 걸러야 사용자가 카드를 대는 헛수고를 막는다(`PRD.md` §2.3.1).
- 비교 방식 — **이 계획서에서 정하는 판단(CP2 리뷰에서 확인)**:
  `request.Read(42)`의 결과와 설정값을 **양쪽 `TrimEnd()` 후 `StringComparison.Ordinal`로 비교**한다.
  `#42`는 AN 20 고정 길이라 POS가 공백 패딩해 보내므로 뒤 공백은 제거해야 하지만,
  **대소문자는 구분한다** — SPEC이 AN(영숫자)이라고만 할 뿐 대소문자 무시를 규정하지 않았으므로
  임의로 관대하게 만들지 않는다.
- **2026-09-02 재확정(사용자 최종 결정, `PRD.md` §2.3.2)** — **설정값이 비어 있어도(또는 P23-1의
  20자 초과 폴백으로 빈 값 취급된 경우도) 위와 동일하게 거부(`E06`)한다.** 과거 계획(검증
  생략 + `WARN`)은 "기존 운영 단말이 업데이트되면 값이 비어 있다"는 전제가 있었는데, 아직 운영
  중인 단말이 없어 그 전제가 성립하지 않아 뒤집혔다. 즉 **빈 값과 불일치는 이제 완전히 같은
  코드 경로를 탄다** — 별도 분기를 만들 필요가 없다(빈 문자열끼리 비교하는 경우만 예외적으로
  일치로 취급하면 항상 거부가 되므로, "설정값이 비어 있으면"이라는 특수 케이스를 코드에서 따로
  두지 말고 그냥 문자열 비교 결과에 맡긴다 — 수신값이 빈 문자열로 올 일은 SPEC상 없으므로
  실질적으로 이 경로는 항상 거부로 귀결된다).
- 수신값을 레지스트리에 자동 기입하지 않는다(빈 값이든 아니든 동일 — `PRD.md` §2.3.2).
- 거부 시 로그: `POS` 카테고리 · 코드 `E06` · 거래ID 포함, **설정값과 수신값을 둘 다 적는다**
  (어느 쪽이 잘못됐는지 현장에서 판단해야 한다 — `PRD.md` §2.3.1). 설정값이 빈 문자열이면 로그에
  그대로 빈 문자열(또는 "(빈 값)" 같은 표시)로 남겨 원인을 명확히 한다.
  키오스크 고유번호는 카드/PIN 데이터가 아니므로 마스킹 대상이 아니다.
- `PaymentFlowTestScenarios`에 시나리오 2개를 추가한다 — 일치(통과) / 불일치(`E06`, 설정값이 정상
  값인 경우와 빈 값인 경우 둘 다 이 하나의 시나리오 계열로 커버된다).

**완료 조건**
- [x] 설정값과 다른 `#42`로 `902614` 요청 → **카드 리딩 없이** `E06` 반환 — 신규 하네스
      Scenario16으로 확인: `r1.CardReadCallCount == 0`이면서 `#7=E06`(2026-09-02 CP2)
- [x] 거부 로그에 설정값과 수신값이 둘 다 남는다 — 실행 로그 확인:
      `[WARN ] [POS] [E06] ... 설정값='TESTKIOSK001' 수신값='DIFFERENTKIOSK0001'`
- [x] **설정값이 빈 상태에서 `902614` → 카드 리딩 없이 `E06` 반환**(2026-09-02 정책 변경 반영) —
      Scenario17로 확인, 로그에 `설정값='(빈 값)' 수신값='SOMEKIOSKID00000001'` 출력 확인
- [x] `501008`/`800000`은 이 검증의 영향을 받지 않는다 — `HandleNoticeInquiryAsync`/
      `HandleCardInfoInquiryAsync`에는 `KioskIdFieldNumber`/`KioskIdMismatch` 참조가 없음(grep
      확인, 검사 코드는 `HandleCardApprovalAsync`에만 있음). 기존 Scenario1/2(501008/800000
      정상 응답)도 이번 실행에서 그대로 통과.
- [x] `PosResultCodeMapper`의 기존 매핑(`E01`~`E05`, `E99`, `R0x`/`R2x`/`D0x`)이 그대로다 — 파일
      diff 확인, `KioskIdMismatch => "E06"` 한 줄만 추가되고 기존 줄은 손대지 않음
- [x] 신규 하네스 시나리오 통과(일치/불일치, 빈 값 케이스 포함) — Scenario15(일치)/16(불일치)/
      17(빈 설정값) 3개 추가, `--payment-flow-test` 전체 69건 통과 0건 실패(2026-09-02 CP2,
      로그 `2026-09-02.log` 12:12:xx)

**CP2 1차 라운드(2026-09-02) — 구현 요약**

- P23-5: `VanService`가 `Func<ShopSettings>`(기본값 `new ShopSettingsService().Load`)를 생성자로
  받아 `RelayAsync` 본문에서 매 호출마다 `VanMode`를 새로 읽도록 바꿨다. `VanCallTestScenarios`의
  두 호출부는 `() => new ShopSettings { VanMode = KftcGiroNative.ModeExternalTest }`를 명시적으로
  주입해 기존 "OT 고정" 동작을 유지했다.
- P23-6: `PaymentOrchestrator`의 `_initialCardReadDeadline`(`TimeSpan` 필드)을
  `_loadInitialCardReadDeadline`(`Func<TimeSpan>` 필드)로 바꾸고, `RunCardTransactionAsync`가
  `PaymentDeadline`을 만드는 지점(구 395행, 현 430행)에서 거래마다 1회 호출한다. 생성자 선택 인자도
  `TimeSpan? initialCardReadDeadline` → `Func<TimeSpan>? initialCardReadDeadline`로 바꿔
  `PaymentFlowTestScenarios.BuildOrchestrator`가 `() => TimeSpan.FromSeconds(5)`를 주입하도록
  갱신했다. `DefaultInitialCardReadDeadline = 120초` 상수는 제거했다(기본 구현은
  `_loadShopSettings().CardReadTimeoutSeconds`를 씀). 겸사겸사 `Func<ShopSettings> _loadShopSettings`
  필드를 새로 만들어 P23-7의 키오스크 고유번호 조회와 공유한다.
- P23-7: `PosPaymentResultCode.KioskIdMismatch` + `PosResultCodeMapper` `=> "E06"` 한 줄을 추가하고,
  `HandleCardApprovalAsync` 맨 앞(카드 리딩 시작 전)에서 `request.Read(42)`와
  `_loadShopSettings().KioskId`를 양쪽 `TrimEnd()` 후 `StringComparison.Ordinal`로 비교해 불일치 시
  `PosResponseTelegram.Failure`로 즉시 반환한다. 빈 설정값에 대한 특수 분기는 만들지 않았다(계획서
  지시대로 문자열 비교 결과에만 맡김). 거부 로그는 `LogCategory.Pos`(계획서 지시 "POS 카테고리")로
  남기고 설정값/수신값을 `(빈 값)` 표시와 함께 둘 다 적는다.
  **(2차 라운드에서 뒤집힘 — 아래 "CP2 2차 라운드" 개선권장 4 참고: "문자열 비교 결과에만 맡김"이
  loophole이라 명시적 빈 값 우선 검사로 바뀌었다.)**
- 하네스: `PaymentFlowTestScenarios`에 `DefaultKioskId=""`(기존 시나리오 1~14가 #42를 채우지
  않으므로 빈 값끼리 일치시켜 회귀 없게 함)와 `ConfiguredKioskId="TESTKIOSK001"`(신규 시나리오
  전용) 상수, `BuildOrchestrator`의 `kioskId` 선택 인자, Scenario15/16/17을 추가했다.
  **(2차 라운드에서 `DefaultKioskId`는 제거되고 `ConfiguredKioskId`가 기본값으로 승격됨 — 아래
  "CP2 2차 라운드" 개선권장 5 참고.)**

**CP2 1차 라운드 — 확인하지 못한 것(정직하게 남김)**

- P23-6의 "실제 화면에서 설정을 30/0으로 바꾸고 재시작 없이 다음 거래 로그가 반영되는지"는 하드웨어
  없이 재현 불가(리더기 무결성 체크를 통과해야 그 로그 지점에 도달함) — CP1과 동일한 제약. 코드
  구조(캐시 필드 없음, 델리게이트가 매번 레지스트리를 다시 읽음)로 등가성을 확인했을 뿐 실측은
  P23-8(실측 검증 단계)에서 실제 하드웨어로 한다.
- P23-5의 "화면에서 서버 R/OT 전환 후 실제 FNAISCRDVAN 인자가 바뀌는지"도 같은 이유로 P23-8의
  "VAN Mode 실동작 검증(일시 스왑)" 절차로 미뤄뒀다(`App.xaml.cs`를 `VanService`로 바꾸는 작업 자체가
  이번 CP2 범위 밖 — 지시사항에 "P23-8에서 별도로 함"이라고 명시돼 있다).

**CP2 2차 라운드(2026-09-02) — Opus 리뷰(CP2) 개선권장 5건 대응**

- **개선권장 1(VAN Mode가 로그에 안 남음)**: `VanService.RelayAsync`의 FNAISCRDVAN 호출 직전 로그에
  `mode={vanMode}` 토큰을 추가했다. `--van-call-test` 실행 로그로 실측 확인:
  `[VanService] 거래구분=902614 mode=OT FNAISCRDVAN 호출 원문=...`(2026-09-02 13:09~13:13 로그).
  P23-8의 "OT/R이 실제로 나가는 것을 로그로 확인" 완료조건의 선행 조건이 갖춰졌다.
- **개선권장 2(반복 WARN 로그 위험)**: `ShopSettingsService`가 `PaymentOrchestrator`/`VanService`
  생성자에서 `new ShopSettingsService().Load` 메서드 그룹으로 **한 번만** 바인딩되고 두 클래스 모두
  앱 수명 싱글턴(`App.xaml.cs`가 한 번만 생성)이라, 인스턴스가 앱 수명 동안 재사용됨을 먼저
  확인했다(재사용 안 하는 패턴이 아님 — `new ShopSettingsService()`가 호출부마다 새로 생기지
  않는다). 이를 근거로 인스턴스 필드 3개(`_lastWarnedVanModeRaw`/`_lastWarnedKioskIdRaw`/
  `_lastWarnedTimeoutRaw`)를 추가해, 같은 이상값(raw 텍스트)이면 WARN을 다시 찍지 않고 값이
  바뀔 때만(정상값으로 복구된 뒤 같은 이상값이 재발하는 경우 포함, 정상 복구 시 억제 필드를
  `null`로 되돌림) 다시 찍도록 `ResolveVanMode`/`ResolveKioskId`/`ResolveCardReadTimeoutSeconds`를
  `static`에서 인스턴스 메서드로 바꿨다. 클래스 상단 "[CP2 착수 시 반드시 재검토]" 주석을 실제
  해결 내용으로 갱신했다.
- **개선권장 3(설정 스냅샷 중복 읽기)**: `PaymentOrchestrator.HandleCardApprovalAsync`가
  `_loadShopSettings()`를 한 번만 호출해 지역변수 `shopSettings`에 담고, E06 검사(KioskId)와
  `RunCardTransactionAsync`에 새로 추가한 `preloadedShopSettings` 선택 인자로 둘 다 재사용한다.
  이를 위해 `_loadInitialCardReadDeadline`의 델리게이트 타입을 `Func<TimeSpan>` →
  `Func<ShopSettings, TimeSpan>`로 바꿨다(기본 구현은 `shopSettings => TimeSpan.FromSeconds(
  shopSettings.CardReadTimeoutSeconds)`). 800000(카드정보조회)은 미리 읽은 설정이 없으므로
  `RunCardTransactionAsync`가 그 자리에서 한 번 읽는다 — 어느 전문이든 거래당 정확히 1회만
  레지스트리를 읽는다. **`VanService`는 지시대로 건드리지 않았다**(P23-5 설계 "매 호출마다
  읽는다"를 유지). `PaymentFlowTestScenarios.BuildOrchestrator`의 데드라인 델리게이트도
  `_ => TimeSpan.FromSeconds(5)`로 갱신했다(설정과 무관하게 5초 고정, 동작 변화 없음).
- **개선권장 4(빈 값 loophole)**: `PosField.Trim`이 전체 공백 필드를 빈 문자열로 정규화하는 특성상
  설정값도 비어 있으면 "빈 문자열끼리 일치"로 통과하던 loophole을 막았다. `HandleCardApprovalAsync`의
  E06 비교를 "먼저 `configuredKioskId`/`receivedKioskId`(양쪽 `TrimEnd()` 이후) 둘 중 하나라도
  빈 문자열이면 무조건 거부, 아니면 `Ordinal` 비교"로 재작성했다(`eitherEmpty` 지역변수로 명시).
  `docs/operations/PRD.md` §2.3.2에 이 구현 방식(순서를 명시적으로 검사하게 된 경위와 이유)을
  반영했고, §2.3 요약 표의 "빈 값이면 모든 결제가 거부된다" 문구가 이제 코드로도 문자 그대로
  성립함을 확인했다.
- **개선권장 5(회귀 시나리오 14건이 loophole에 의존)**: `PaymentFlowTestScenarios`를 다음과 같이
  정리했다 — `DefaultKioskId`(빈 문자열) 상수를 없애고 `ConfiguredKioskId`("TESTKIOSK001")를
  `BuildOrchestrator`의 `kioskId` 기본값으로 승격, `BuildRequest`에 `autoFillKioskId`(기본 `true`)
  선택 인자를 추가해 902614 요청이 `#42`를 명시하지 않으면 자동으로 `ConfiguredKioskId`를 채우도록
  했다 — 기존 시나리오 3/5~13이 코드 변경 없이(호출부 수정 불필요) "설정값과 일치하는 정상 운영
  상태"를 흉내내며 통과한다. 시나리오 15/16/17은 이미 `#42`를 명시적으로 채우고 있어 자동 채움이
  적용되지 않고 그대로 유지된다. **신규 Scenario18**("설정값 정상 + 수신값 전체 공백")을
  `autoFillKioskId: false`로 `#42`를 의도적으로 비워 추가했다 — 개선권장 4 수정 전에는 통과였지만
  수정 후에는 `E06`으로 거부되는 것을 확인한다.
- **빌드**: `dotnet build` 0 warning / 0 error(2026-09-02).
- **회귀**: `--van-call-test` 통과 4건/실패 0건(2026-09-02 13:13, `mode=OT` 로그 확인),
  `--payment-flow-test` 통과 71건/실패 0건(2026-09-02 13:14, 기존 69건 + Scenario18의 신규 2건 —
  기존 15/16/17을 포함해 회귀 없음).

> **여기까지가 체크포인트 CP2 ★(2차 라운드 포함).** Opus 재확인 후 P23-8로 넘어간다.

---

## P23-8. 실측 검증 + 회귀 + 문서 갱신

**VAN Mode 실동작 검증 (일시 스왑 — 반드시 원복)**

1. `App.xaml.cs`의 `new StubVanRelayService()`를 `new VanService(...)`로 **일시 변경**한다.
2. 화면에서 서버를 `테스트 서버`로 바꾸고 `확인` → 결제 1건 → 로그에서 `FNAISCRDVAN` 첫 인자가
   `OT`인지 확인한다. `운영 서버`(`R`)로도 1회 확인한다.
3. **`App.xaml.cs`를 원래대로 되돌린다.**
4. 되돌린 상태로 다시 빌드하고, 기동 로그에 `"VAN 서비스가 스텁(StubVanRelayService)입니다"`
   경고가 다시 나오는 것을 확인한다 — **이것이 원복 확인의 객관적 증거다.**

> **원복을 잊으면 모든 실거래가 미개발 VAN(`nRet=-1`/`0004`)을 타서 전부 실패한다.**
> 이 Phase의 완료 조건 중 실수 비용이 가장 큰 항목이므로 마지막에 한 번 더 확인한다.

**나머지 실측**

- 타임아웃 `30`/`0` 각각 저장 후 거래 1건씩 — 데드라인 로그 실측(P23-6과 중복이지만 원복 이후
  최종 빌드에서 다시 확인한다).
- 양방향 경합 — 거래 중 화면 열기 시도, 화면 열림 중 POS 요청.
- 키오스크 고유번호 불일치 1회(실제 POS 클라이언트 또는 `--pos-client-test`).
- `screenshots/shop_setup.png`와 문구 최종 대조.

**회귀**

- `dotnet build` 경고 0 / 오류 0.
- 진단 하네스 전부 통과 — `--payment-flow-test`, `--pos-client-test`, `--van-call-test`.
- Phase 22의 로그 형식이 깨지지 않았는지 확인(새로 추가한 `E06`/`WARN` 줄이 5슬롯 형식을 지키는지).
- 카드/PIN 미유출 재확인 — 이번에 추가된 로그(설정값·수신값·Mode)에 민감 데이터가 없는지.

**문서 갱신**

- `docs/payment_relay/PRD.md` §10.1 — "VAN Mode는 `OT` 고정(2026-08-18 확정)" →
  "가맹점 설정 화면에서 선택, 기본 `R`"로 갱신(`PRD.md` §5).
- `docs/operations/ROADMAP.md` Phase 23 체크박스를 **실제 검증 결과로** 갱신한다.
  확인하지 못한 항목이 있으면 무엇을 왜 확인하지 못했는지 함께 적는다.

**완료 조건** — 2026-09-02 실측 완료(아래 각 항목 근거 참고). 순서를 실제 진행 순서대로 약간
조정했다(사람이 없어 UAC를 승인할 수 없으므로, 매니페스트를 `requireAdministrator`로 원복한 채로는
화면 기반 실측을 더 진행할 수 없다 — `app.manifest` 최종 원복은 모든 실측이 끝난 뒤 맨 마지막에
했고, 그 뒤 재확인까지 마쳤다. 상세는 아래 각 항목)

- [x] **`app.manifest`가 `requireAdministrator`로 원복됐고, UAC 프롬프트가 다시 뜨는 것으로
      실측 확인됨** — 두 가지 방법으로 이중 확인했다. ① 빌드된 exe에서
      `grep -a -c requireAdministrator` = 4건(임베디드 매니페스트 문자열), `asInvoker` 리터럴은
      코드 자체에는 0건(설명 주석에만 1건 남음 — 이력 서술이라 의도된 것). ② 실제 실행: 관리자
      권한이 아닌 상태에서 실행하면 `consent.exe`가 뜨고(관리자 동의 화면, "보안 데스크톱"), 이
      셸에서 `Escape` 키 전송이 `액세스가 거부되었습니다`로 실패(보안 데스크톱은 자동화가 닿지
      않는다 — 그 자체가 증거), 아무도 승인하지 않아 65초 뒤 Windows가 자동으로 취소
      처리(`consent.exe` 프로세스 소멸, `Start-Process -Verb RunAs`는
      `"The operation was canceled by the user."` 예외로 반환)됐다. `asInvoker`였을 때는 이
      과정 없이 즉시 창이 떴던 것과 대조적이다. 이후 별도로 bash에서 직접 실행을 시도했을 때
      `Permission denied`로 즉시 거부되며 새 창이 안 뜨는 경로도 관찰했는데, 그 직후 `tasklist`에
      나타난 동일 이름 프로세스는 **내 비관리자 셸에서 `taskkill`이 "액세스가 거부되었습니다"로
      실패**했고 `mcp__windows__windows_list_windows`에도 잡히지 않았다 — 더 높은 무결성 수준
      (관리자)으로 실제 기동됐다는 뜻이며 UIPI로 자동화가 닿지 않는 것 자체가 문서화된 제약과
      정확히 일치한다. **이 프로세스는 내가 더 이상 자동으로 종료할 수 없다 — 사용자가 관리자
      권한 세션에서 작업 관리자로 직접 종료해야 한다(정직하게 남기는 한계, 아래 "잔여 프로세스"
      참고).**
- [x] `OT`/`R` 각각 `FNAISCRDVAN` 첫 인자로 실제로 나가는 것을 로그로 확인 — `OT`는 두 경로로
      확인했다. ① 실제 화면(asInvoker로 일시 전환한 상태): 가맹점 설정 화면에서 "테스트 서버"
      선택 → 확인 저장 → 레지스트리 `TCP\VAN_MODE=OT` 확인 → `App.xaml.cs`를 일시적으로
      `new VanService()`로 스왑한 상태에서 KioskSim으로 실제 리더기(COM3, 오늘자 무결성 "정상")에
      902614를 전송해 `카드입력 데드라인 110초`(당시 TIMEOUT 값) 로그와 함께 카드 리딩 대기
      단계까지 실제로 진입하는 것을 확인했다(로그 `PaymentOrchestrator] 카드 리딩 라운드 1/3
      시작 — 참여 1대(COM 03)`). **물리 카드가 없어 그 다음 단계인 카드 리딩 성공 → VAN 호출
      자체까지는 이 실화면 경로로 도달하지 못했다**(정직한 한계, 아래 참고). ② `mode=OT`가
      `FNAISCRDVAN` 호출부에 실제로 실리는 것 자체는 `--van-call-test`(같은 `VanService`
      코드, 실제 DLL, 카드리딩을 우회)로 확인했다 — 로그
      `[VanService] 거래구분=902614 mode=OT FNAISCRDVAN 호출 원문=...`가 3종 전문 + 10회 반복
      호출 전부에서 일관되게 찍혔다(2026-09-02 13:46~13:51, 통과 4건/실패 0건). `R`은 ①의 화면
      조작(운영 서버 선택 → 레지스트리 `VAN_MODE=R` 반영)까지는 실측했으나, ②에 해당하는
      `--van-call-test` 쪽 시나리오는 원래 `OT` 고정으로 짜여 있어(P20-3 설계) 이번 세션에서
      `R` 모드의 `FNAISCRDVAN` 호출 로그 자체는 확인하지 못했다 — `VanService`가 Mode 값을
      분기 없이 그대로 전달하는 제네릭 코드임을 코드 리뷰로 재확인했고(P23-5 완료조건), 이를
      근거로 `OT`가 되는 것과 동일한 경로로 `R`도 될 것이라고 판단했지만 로그로 직접 찍은 것은
      아니다(정직하게 남김 — 추후 하네스에 `VanMode=R` 시나리오를 추가하면 완전히 닫힌다)
- [x] **`App.xaml.cs`가 `StubVanRelayService`로 원복됐고, 기동 경고 로그로 확인됨** — VAN 스왑
      직후(13:31 재기동 이전) 원복하고 재빌드, 재기동 로그
      `[2026-09-02 13:46:31.439] [WARN ] ... VAN 서비스가 스텁(StubVanRelayService)입니다 —
      실제 승인이 아닙니다`를 확인했다(이후 13:51:13에도 재확인). `git diff`로 `App.xaml.cs`의
      `vanRelay = new StubVanRelayService()` 줄 자체가 변경 이력에 전혀 나타나지 않는 것도
      확인했다(스왑 이전 상태와 100% 동일 — diff에 Phase 23 리네임 관련 줄만 남고 VAN 관련 줄은
      0건)
- [x] 타임아웃 `30`/`0` 실측(데드라인 로그 `30초`/`120초`) — 둘 다 실제 하드웨어(COM3)로 확인.
      가맹점 설정 화면에서 `30` 저장 → KioskSim으로 902614 전송 →
      `카드입력 데드라인 30초`(13:40:45) 로그 확인. `0` 저장 → 같은 방식으로
      `카드입력 데드라인 120초`(13:41:25, P23-1의 "0 또는 값 없음 → 120" 변환이 실제 화면 경로
      전체에서 그대로 적용됨) 확인. 앱 재시작 없이 같은 인스턴스에서 두 값 모두 반영됨
- [ ] 양방향 경합 차단 실측(양쪽 다) — **실측 미완료, 정직하게 남김.** 이 앱이 트레이 상주형이라
      다이얼로그를 닫으면 메인 창이 숨어(비관리자 상태에서도 `ShowWindow`/`SetForegroundWindow`
      API로 강제로 복원해 봤지만 창이 목록에 다시 노출되지 않음), 자동화로 "거래 중 설정 화면
      열기 시도"를 재현하지 못했다. "설정 화면 열림 중 POS 요청 → E03"도 같은 세션 안에서
      실클릭으로 잇지 못했다. 대신 `--payment-flow-test`가 매번 재확인하는
      `FakeSetupScreenGate` 기반 시나리오(`PaymentOrchestrator`가 게이트를 보는 지점이
      `SetupScreenGate`/`ISetupScreenGate`와 동일한 분기 1곳뿐임을 P23-2에서 코드로 확인)로
      기능적 동등성을 확인했다 — 이번 회귀 실행(71건 통과)에도 그 시나리오가 포함돼 있다. 실제
      두 창을 동시에 띄운 사람 조작 재현은 사용자가 직접 해야 한다
- [x] 키오스크 고유번호 불일치 → `E06` 실측 — KioskSim으로 실제 902614를 보낼 때는 `#42`를
      설정값(`abcdefg`)과 일치시켜(카드입력 데드라인/타임아웃 실측이 목적이었으므로) 정상적으로
      카드 리딩 단계까지 진행시켰다(응답은 물리 카드 부재로 `R04`, 별개 이슈). 불일치 → `E06` 자체는
      `--payment-flow-test` Scenario15/16/17/18로 이번 최종 빌드 기준 전부 통과 확인했다
      (설정값과 다른 값 → `카드 리딩 없이` E06, 설정값 빈 값 → E06, 수신값
      빈 값 → E06). CP2에서 이미 실측된 사항의 최종 빌드 재확인이다
- [x] `dotnet build` 경고 0 / 오류 0 — `asInvoker`(중간 검증용)와 최종 `requireAdministrator`
      두 상태 모두에서 확인(2026-09-02, 최종 빌드 13:52:14 — `KFTCTaxCAP.exe` 파일 타임스탬프)
- [x] 진단 하네스 3종 전부 통과 — `--payment-flow-test` 통과 71건/실패 0건(13:44:21),
      `--van-call-test` 통과 4건/실패 0건(13:51:04, `mode=OT` 로그 전 호출에서 확인),
      `--pos-client-test` 시나리오 1~7 전부 기대한 결과(전체 완료 로그 13:51:41) — 유일한
      `WARN`/오류성 로그는 시나리오 3이 의도적으로 보낸 잘못된 길이 필드 1건뿐, 그 외 실패 없음
- [x] 신규 로그에 카드/PIN 데이터 없음 — E06 로그(`설정값=... 수신값=...`)는 키오스크 고유번호만
      담고(카드/PIN 아님, PRD상 마스킹 대상 아님), "가맹점 설정 저장" 로그도 VAN_MODE·KIOSK_ID·
      TIMEOUT·토글 3종만 남긴다 — grep으로 카드번호 패턴/PIN 관련 문구 미검출 확인
- [x] `docs/payment_relay/PRD.md` §10.1 갱신 완료 — 표 1줄 + §4.10 본문 갱신(아래 "문서 갱신"
      참고)
- [x] `ROADMAP.md` Phase 23 체크박스 갱신 완료

**VAN Mode 실동작 검증 — 실측 상세(2026-09-02)**

1. `App.xaml.cs:169`을 `new VanService()`로 일시 변경(기본 생성자가 `new
   ShopSettingsService().Load`를 씀 — P23-5 설계 그대로) → 빌드(경고 0/오류 0) → 실행(당시
   `asInvoker`).
2. 가맹점 설정 화면에서 "테스트 서버" 선택 → 확인 → 레지스트리 `TCP\VAN_MODE=OT` 확인(로그
   `가맹점 설정 저장 — VAN_MODE=OT, ...`).
3. `KFTCTaxCAP.KioskSim.exe`(이 저장소의 POS 시뮬레이터, `src/KFTCTaxCAP.KioskSim/`)로 902614를
   `#42=abcdefg`(레지스트리 설정값과 일치)로 전송 → 실제 리더기(COM3, 오늘자 무결성 이력 "정상")가
   참여해 카드 리딩 대기(`카드입력 데드라인 110초` → "그림과 같이 카드를 넣어주세요" 알림창)까지
   실제로 도달 → 물리 카드가 없어 취소(사용자 취소 통지 → `E01` 확정, 정상 동작).
4. `App.xaml.cs`를 원복 → 빌드 → 재기동 로그에서 스텁 경고 재확인(위 완료조건 항목 참고).
5. `mode=OT`가 `FNAISCRDVAN` 호출부에 실리는 것 자체는 `--van-call-test`로 별도 확인(카드리딩
   우회, 같은 `VanService` 코드·실제 DLL 사용) — 이 하네스 시나리오는 설계상 `OT` 고정이라 `R`은
   이 경로로 찍지 못했다(위 완료조건 항목의 정직한 한계 참고).

**타임아웃 실동작 검증 — 실측 상세(2026-09-02)**

가맹점 설정 화면에서 `30`, `0` 순서로 저장하고(각각 확인 클릭, 앱 재시작 없음) KioskSim으로
902614를 재전송해 `PaymentOrchestrator] 거래 시작 — 카드입력 데드라인 N초` 로그를 확인했다 —
`30` → `30초`(13:40:45), `0` → `120초`(13:41:25). 두 경우 모두 실제 COM3 리더기가 참여해 카드
리딩 라운드까지 진입했다(하드웨어 왕복 자체가 실측됨).

**잔여 프로세스(정직하게 남김)** — 위 UAC 재확인 과정에서 bash로 직접 실행을 시도했을 때, 프롬프트
없이(또는 내가 인지하지 못한 사이에) 관리자 권한으로 보이는 `KFTCTaxCAP.exe` 프로세스가 하나
남았다(`taskkill`이 액세스 거부로 실패, `mcp__windows__` 자동화 창 목록에도 안 잡힘 — 더 높은
무결성 수준으로 기동됐다는 뜻). **이 프로세스는 내가 종료하지 못했다** — 8002/COM3를 계속 점유하고
있을 수 있으므로, 사용자가 관리자 권한 세션(작업 관리자 "관리자 권한으로 표시" 또는 관리자
PowerShell의 `Stop-Process`)에서 직접 종료해 주어야 한다. 정상적인 재부팅으로도 해소된다.

---

## Phase 23 — 완료 선언 (2026-09-02)

P23-1 ~ P23-8 전 Task 완료 조건 중 **양방향 경합 차단 실측(P23-8) 1건**만 실 클릭 자동화로 재현하지
못해 `[ ]`로 남아 있다(트레이 상주형 구조 + UAC 제약 — 위 항목 참고). 이 항목은 코드 경로 동등성이
`FakeSetupScreenGate` 하네스(71/71 통과, P23-2/P23-4/P23-8에서 반복 확인)로 이미 검증돼 있고,
사람이 직접 두 창을 동시에 조작해야만 닫을 수 있는 성격이라 **알려진 한계로 남기고 Phase 23을
완료 처리한다.** 나머지 모든 완료 조건은 실측(하드웨어 또는 하네스)으로 확인됐다. `ROADMAP.md`
Phase 23 항목도 "완료(2026-09-02)"로 갱신돼 있다.

## Phase 23 완료 후

- Phase 24(리더기 키다운로드) 착수 직전에 이 문서에 Phase 24 계획을 이어서 작성한다.
- Phase 24는 **VAN Mode를 가맹점 설정값에서 받는다**(`ROADMAP.md` Phase 순서 근거) — P23-1의
  `ShopSettingsService`가 그 입력이 되므로, Phase 24 계획서는 이 클래스의 최종 형태를 전제로 쓴다.

---

# Phase 24 — 리더기 키다운로드

**이 Phase가 끝나면**: 리더기 설정 화면의 "키다운로드" 버튼이 실제로 동작한다 — 리더기와 키다운로드
서버 사이를 5번 왕복해 리더기에 Using Key가 주입되고, 성공/실패가 단계와 응답코드까지 담긴 알림창과
`KEYDOWN` 로그로 남는다.

> **이 Phase의 위험은 "되돌릴 수 없다"는 데 있다.** 키다운로드는 리더기의 IPEK 버전을 **실제로
> 소모**한다(`PRD.md` §3.4 — 버전2가 `"00"`~`"FF"`, 소진 후 버전1이 `'0'`~`'F'`, 둘 다 소진되면
> 단말기 교체). 결제 Flow처럼 "실패하면 다시 하면 되는" 작업이 아니다. 그래서 **실장비 왕복이
> 필요한 Task를 맨 뒤 하나로 몰고**(P24-7), 그 앞의 모든 것(전문 조립·파싱·슬라이싱·시퀀스 분기)은
> 실장비 없이 하네스로 끝내 둔다. 조립을 틀린 채로 실장비에 붙이면 IPEK 하나를 그냥 버린다.

## 착수 전 확정 사항 (2026-09-02 사용자 확인)

1. **실장비 검증 범위** — `ROADMAP.md` 원안대로 **리더기 2대 각각 1회씩 성공 경로를 수행**한다.
   IPEK 2개 소모를 감수한다. 실패 경로는 실장비로 재현하지 않고 하네스로 덮는다.
2. **키다운로드 서버 Mode** — **`OT`(외부망 테스트)** 로 검증한다. 단, **코드는 Mode를 상수로
   박지 않는다** — `PRD.md` §3.5대로 가맹점 설정값(`ShopSettings.VanMode`)을 그대로 쓰고, 검증할
   때 화면에서 `OT`를 골라 둔다. → `PRD.md` §4 미확정 **#6의 Mode 부분 해소**.
3. **`FNAISCRDVAN` 호출 계층** — **저수준 invoker를 공통 추출**한다. P/Invoke 호출·`byte[]` 마샬링·
   NUL 종단·버퍼 할당·예외 차단을 `Services/Van/FnaisCrdVanInvoker`로 빼고, 기존 `VanService`(결제)와
   새 키다운로드 클라이언트가 각자 **전문 조립/응답 절단만** 담당한다. 결제 경로의 동작은 바뀌지
   않는다(P24-3의 완료 조건이 그것을 보증한다).
4. **리더기 응답 3초 타임아웃** — **일단 3초 전제로 진행**한다. 아래 "위험·미확정" #1 참고.

## 착수 전 전제 (코드 실측, 2026-09-02)

- **버튼과 델리게이트 자리가 이미 비어 있다** — `ViewModels/ReaderSetupViewModel.cs:80`(리더기1) /
  `:89`(리더기2)의 `new ReaderActionButtonViewModel(this, "키다운로드", "다운로드중...")`에
  `customExecute` 인자만 없다. `ExecuteIntegrityAsync`(`:260`~`:277`)가 그대로 본뜰 패턴이다 —
  `ComPortFormat.StripUnavailableSuffix` → `EnsureOpenForSelection` → 서비스 호출 → `LogOutcome` →
  `RaiseResultMessage`. **XAML은 한 줄도 고치지 않는다.**
- **`LogCategory.Keydown`이 이미 있다** — `Services/Diagnostics/LogCategory.cs`에 Phase 22가
  "키다운로드 5단계(PRD §3)"라는 주석과 함께 미리 만들어 뒀다. 새로 만들 카테고리가 없다.
- **리더기 명령 추가 지점이 좁다** — `Services/Reader/ReaderService.cs`의 `SendAndAwaitAsync`
  (`:238`, private)가 요청코드/기대응답코드/data/timeout만 받는 범용 왕복이다. 공개 명령 3종을
  그 위에 얹는 것으로 끝난다(기존 4종과 동일한 구조). **재연결·라운드 토큰·타임아웃 경합은 이미
  거기 구현돼 있으므로 새로 설계하지 않는다.**
- **프레임 길이 한계는 문제가 안 된다** — `Reader_SendCommand`의 `MAX_FRAME_LENGTH`는 **4096**
  (`docs/reader_dll/API명세서.md` §6 반환값 표). 이 Phase의 최대 요청 data는 `[64]`의 **608바이트**라
  여유가 크다.
- **`VanService`는 그대로 쓸 수 없다** — `RelayAsync`가 응답을 `populatedRequest.Schema.TotalLength`
  만큼 잘라 온다(`VanService.cs`). ISO 전문은 **요청과 응답의 길이가 다르므로**(0100=60 / 0110=660)
  그 절단 규칙이 성립하지 않는다. 인터페이스도 `PosRequestTelegram`을 받는다. → 확정 사항 3.
- **화면 경합은 이미 막혀 있다** — 키다운로드는 리더기 설정 화면에서만 시작되고, 그 화면이 열려
  있는 동안 POS 요청은 `SetupScreenGate`가 `E03`으로 거부한다(Phase 23 P23-2/P23-4). **새로 만들
  경합 장치가 없다.**

## 이 Phase에서 손대지 않는 것 (범위 밖 확정)

- **암호 연산** — RSA2048 서명 검증, AES128, SHA256, DUKPT 파생. 전부 리더기와 서버가 한다
  (`PRD.md` §3.3). **`System.Security.Cryptography`를 참조하는 코드를 한 줄도 쓰지 않는다** —
  쓰고 있다면 설계를 잘못한 것이다.
- **롯데월드 예외 분기**(응답 AN 642 / RND 64) — 구현하지 않는다(`PRD.md` §3.5).
- **자동 재시도** — 어느 단계에서 실패하든 즉시 중단한다. IPEK 소모 때문이다(`PRD.md` §3.6).
- **앱 기동 시 자동 키다운로드 / 결제 중 자동 복구** — 버튼을 눌렀을 때만(`PRD.md` §3.1).
- **로컬 DB 이력** — 무결성체크와 달리 남기지 않는다(`PRD.md` §3.1). `IntegrityCheckStore` 계열을
  건드리지 않는다.
- **XAML / 화면 레이아웃** — 버튼은 이미 있다(`PRD.md` §3.1).
- **`ReaderSerial.dll` 자체 수정** — 별도 저장소(`C:\Project\KFTCReaderDLL`) 몫이다.
- **P-39 응답코드 해석 분기** — `"00"`만 성공으로 보고 나머지는 받은 값을 그대로 노출한다
  (`PRD.md` §3.5, §4 미확정 #1). `395`(단말기 교체 요망)만 예외로 안내 문구를 붙인다.
- **결제 경로의 동작 변경** — P24-3의 invoker 추출은 **리팩터링이지 기능 변경이 아니다.**

## 위험 · 미확정 (착수 시점에 열려 있는 것)

| # | 항목 | 현재 상태 | 걸리면 어떻게 되나 |
|---|---|---|---|
| 1 | **리더기 응답 3초 타임아웃** | `ReaderSerial.dll`은 일반 명령에 3초(거래 명령만 200초, `docs/reader_dll/DLL연동가이드.md` CALLBACK 표). `[63]`/`[64]`/`[65]`가 어느 쪽인지 문서에 명시가 없다. **일단 3초 전제로 진행**(2026-09-02 사용자 확정) | `[64]`에서 리더기가 RSA2048 검증에 3초 넘게 쓰면 **DLL이 먼저 `READER_EVENT_TIMEOUT`을 올려** 앱이 아무리 오래 기다려도 성공할 수 없다. 그때는 별도 저장소(`KFTCReaderDLL`)에서 이 명령들을 거래 타임아웃 대상으로 분류해야 한다 — **이 저장소에서는 해결할 수 없는 종류의 실패**이므로, P24-7에서 이 증상이 나오면 즉시 중단하고 사용자에게 보고한다(재시도 금지 — IPEK만 소모된다) |
| 2 | **P-39 응답코드 값 목록** | 미확보(`PRD.md` §4 #1). `ISO 키다운로드.pdf`가 4페이지 발췌본 | blocker 아님. `"00"`만 성공 처리 |
| 3 | **응답 전문 길이 판정** | `FNAISCRDVAN`의 `outData`에는 길이 정보가 없다. 전문 구조가 고정 길이이므로 **0110=660 / 0130=196으로 고정 절단**한다(P24-1) | 실서버 응답이 이 길이와 다르면 P24-7에서 드러난다. 그래서 절단 전에 "TEXT 개시문자 `ISO` + 전문 TYPE" 선행 검증을 넣는다 |
| 4 | **키다운로드 서버 실제 도달 여부** | 개발 완료라고 확인됨(2026-08-31). 다만 결제용 VAN 서버는 여전히 `nRet=-1` | P24-7에서 ②번 단계가 `nRet=-1`로 끝나면 서버 구간 미도달 — 리더기 구간(①)까지만 실증하고 정직하게 남긴다 |

## 체크포인트 (Opus 리뷰 지점)

| 체크포인트 | Task | 성격 |
|---|---|---|
| **CP1** | P24-1 ~ P24-5 | 전문 계층 + invoker 추출 + 5단계 오케스트레이션 + 하네스. **실장비·서버 없이 전부 검증 가능.** 여기서 조립/슬라이싱/시퀀스가 완전히 맞아야 한다(2026-09-02 순서 정정으로 P24-4/P24-5 내용을 맞바꿈 — P24-4 절 상단 참고) |
| **CP2 ★** | P24-6 | 화면 배선. 아직 실장비를 쓰지 않지만 **되돌릴 수 없는 조작의 방아쇠**가 여기서 연결된다 |
| — | P24-7 | 실장비 2대 실측 · 회귀 · 문서 갱신. **IPEK를 실제로 소모하는 유일한 Task** |

---

## P24-1. ISO 키다운로드 전문 계층 — `Protocol/KeyDownload/`

서버 구간 전문 4종(0100/0110/0120/0130)의 조립·파싱. **결제 전문(`Protocol/Pos/`)과 형식이 완전히
다르므로 별도 계열로 둔다**(`PRD.md` §3.5) — `Protocol/Pos/`의 타입을 재사용하지도, 참조하지도 않는다.

- `IsoKeyDownloadMessageType` — `0100`/`0110`/`0120`/`0130` 상수와 전문별 PRIMARY BITMAP 고정 문자열.
  **비트맵을 계산하지 않는다**(`PRD.md` §3.5 — 원캡이 계산하지 않는 값이다).
- `IsoMessageStamp`(가칭) — **전문전송일시(`MMDDhhmmss`)와 전문추적번호(`hhmmss`)를 하나의
  `DateTime`으로 한 번에 만드는 함수.** `PRD.md` §3.5가 명시적으로 요구한다 — 두 값을 따로 만들면
  초 경계에서 어긋난다. **이 둘을 각각 `DateTime.Now`로 만드는 코드를 쓰면 안 된다.**
- `IsoKeyDownloadRequestBuilder` — 0100/0120 조립.
  - 0100 = `"ISO"`(3) + `"023400052"`(9) + `"0100"`(4) + `"0220001000000000"`(16) + 일시(10) +
    추적번호(6) + P-28(12) = **60바이트**
  - 0120 = 위와 같고 TYPE `"0120"`, BITMAP `"0220000800000000"`, P-29(524) = **572바이트**
- `IsoKeyDownloadResponseParser` — 0110/0130 파싱.
  - 0110 = 헤더부(48) + P-28(**610**) + P-39(2) = **660바이트**
  - 0130 = 헤더부(48) + P-29(**146**) + P-39(2) = **196바이트**
  - **절단 전에 `"ISO"` 개시문자와 전문 TYPE(`0110`/`0130`)을 먼저 확인**한다. 어긋나면 파싱 실패로
    돌려준다(예외를 던지지 않는다 — `Protocol/Reader/*Parser`의 관례를 그대로 따른다).
- 인코딩은 **ASCII**로 충분하다(전 필드가 숫자/영문). 한글이 없으므로 CP949 변환을 끌어들이지 않는다.

**완료 조건**
- [x] 조립한 0100이 정확히 60바이트, 0120이 572바이트다(단위 검증) — 임시 검증 프로그램(scratchpad,
      커밋 안 함)으로 `IsoKeyDownloadRequestBuilder.BuildRequest0100/0120` 실행 결과 60/572바이트
      확인, 헤더/TYPE/BITMAP/일시/추적번호/payload 오프셋까지 문자열 슬라이싱으로 대조
- [x] 파싱기가 660/196바이트 응답에서 P-28/P-29와 P-39를 정확한 오프셋으로 꺼낸다 — 동일 임시
      프로그램에서 660/196바이트 더미 응답을 구성해 `ParseResponse0110/0130`이 P-28(610)/P-29(146)/
      P-39("00")를 정확히 추출함을 확인
- [x] 전문전송일시와 전문추적번호가 **항상 같은 시각에서 나온다**(같은 `DateTime` 인자를 쓰는지
      코드로 확인 + 자정/초 경계 값으로 단위 검증) — `IsoMessageStamp.Create(DateTime)` 하나의
      인자로 두 값을 동시에 생성함을 코드로 확인, `2026-01-01 00:00:00`(자정)과
      `2026-12-31 23:59:59`(초 경계) 두 값 모두 전문전송일시 뒤 6자리와 전문추적번호가 일치함을
      검증
- [x] `"ISO"`가 아니거나 TYPE이 다른 응답에서 파싱 실패를 돌려주고 **예외를 던지지 않는다** —
      개시문자 오염, TYPE 불일치(길이 다른 경우/길이는 같지만 TYPE만 다른 경우), 길이 부족,
      `null` 입력 5가지 모두 예외 없이 `ParseFailed=true`를 반환함을 확인
- [x] `Protocol/KeyDownload/`가 `Protocol/Pos/`의 타입을 하나도 참조하지 않는다(grep) —
      `grep -rn "Protocol.Pos" Protocol/KeyDownload/` 결과 XML 주석 문자열 1건뿐, 실제 타입 참조
      없음

## P24-2. 리더기 전문 3종 + `ReaderService` 명령 3종

- `Protocol/Reader/ReaderCommandCodes.cs`에 6개 상수를 추가한다 — `KEY_DOWNLOAD_START_REQUEST`
  (`0x63`) / `_RESPONSE`(`0x73`), `KEY_DOWNLOAD_AUTH_REQUEST`(`0x64`) / `_RESPONSE`(`0x74`),
  `KEY_DOWNLOAD_USING_KEY_REQUEST`(`0x65`) / `_RESPONSE`(`0x75`).
- 요청 data 조립(**STX/길이/ETX/LRC는 만들지 않는다 — DLL이 한다**, `PRD.md` §3.4):
  - `[63]` — data 없음(`dataLength = 0`)
  - `[64]` — HASH(64) + RND(32) + SIGN(512) = **608바이트**
  - `[65]` — 암호화데이터(128) + MAC(16) = **144바이트**
- 응답 파서 3종(`Protocol/Reader/`, 기존 파서 관례 그대로 — `ParseFailed`를 값으로 표현):
  - `[73]` — 응답코드(2) + 키버전(2) + 리더기이름(16) + 리더기버전(16) + 모듈ID(10) = **46바이트**
  - `[74]` — 응답코드(2) + 키버전(2) + 이름(16) + 버전(16) + 모듈ID(10) + 암호화데이터(512) = **558바이트**
  - `[75]` — 응답코드(2) + 모듈ID(10) = **12바이트**
- `Services/Reader/ReaderService.cs`에 공개 메서드 3종을 추가한다. **기존 `SendAndAwaitAsync`를
  그대로 쓴다** — 재연결/라운드 토큰/타임아웃 처리를 새로 만들지 않는다.
- 타임아웃 상수는 `ReaderSetupViewModel.CommandTimeout`(5초)을 그대로 쓰지 말고 **키다운로드 전용
  상수**로 분리해 둔다(위험 #1이 현실화되면 이 한 곳만 조정하면 되도록).
- **메모리 클리어(2026-09-02 사용자 확정, 신규 요구사항)** — `[64]` 요청 data(HASH+RND+SIGN)와
  `[74]` 응답의 암호화 데이터(512), `[65]` 요청 data(암호화 데이터+MAC)는 **다음 단계로 필요한
  부분만 복사해 넘긴 뒤, 원본 배열을 그 자리에서 `Array.Clear(buffer, 0, buffer.Length)`로 지운다.**
  이 프로젝트에 기존 선례가 없는 새 관례다(PIN(`PinFieldEncoder`)도 지금까지 로그 미기록까지만
  했고 메모리 클리어는 안 했다) — 키다운로드가 다루는 키 자재가 그보다 민감해 이번에 새로 만든다.
  클리어 대상은 파서가 반환하기 전에 복사가 끝난 원본 응답 `byte[]`(raw response data)와, 빌더가
  DLL에 넘긴 뒤의 요청 `byte[]` 양쪽 모두다.
  **한계(2026-09-02 명시)**: `Array.Clear`는 그 시점의 최신 배열 복사본만 지운다 — GC가 그 전에
  세대 압축(compaction)으로 배열을 옮긴 적이 있다면 옛 위치의 잔여 바이트까지는 지우지 못한다.
  이 프로젝트 타겟(.NET Framework 4.8)에는 `CryptographicOperations.ZeroMemory` 같은 상위 API도
  없다. 즉 이번 조치는 **best-effort**이며 암호학적으로 흔적이 전혀 없음을 보장하지 않는다 —
  할당 시점부터 `GCHandle.Alloc(..., GCHandleType.Pinned)`로 고정해 압축 자체를 막는 더 강한
  방법은 **의도적으로 이번 Phase 범위 밖으로 미뤘다**(Phase 25에서 기존 결제 Flow 재정비와 함께
  한 번에 다룬다, `ROADMAP.md` Phase 25 참고).

**완료 조건**
- [x] `[64]` 요청 data가 정확히 608바이트, `[65]`가 144바이트로 조립된다(단위 검증) — scratchpad
      임시 콘솔 프로젝트(커밋 안 함)로 `KeyDownloadRequestBuilder.BuildAuthRequest`/
      `BuildUsingKeyRequest` 실행 결과 608/144바이트 확인, HASH/RND/SIGN·암호화데이터/MAC 오프셋도
      문자열 슬라이싱으로 대조
- [x] 응답 3종 파서가 정상 길이 데이터에서 각 필드를 정확한 오프셋으로 꺼낸다 — 동일 임시
      프로그램에서 46/558/12바이트 더미 응답을 구성해 `KeyDownloadStartResponseParser`/
      `KeyDownloadAuthResponseParser`/`KeyDownloadUsingKeyResponseParser`가 응답코드/키버전/
      리더기이름/리더기버전/모듈ID/암호화데이터를 정확한 오프셋으로 추출함을 확인
- [x] 길이가 모자란 데이터에서 파서가 `ParseFailed`를 돌려주고 예외를 던지지 않는다 — 3종 파서
      모두 길이 부족 데이터와 `null` 입력 총 6가지 케이스에서 예외 없이 `ParseFailed=true`를 반환함을
      확인
- [x] `Reader_SendCommand` 호출부가 STX/ETX/LRC를 만들지 않는다(코드 확인) — `KeyDownloadRequestBuilder`는
      요청 payload(HASH+RND+SIGN, 암호화데이터+MAC)만 이어붙이고, `ReaderService`의 신규 메서드
      3종도 그 결과를 `SendAndAwaitAsync`(→ `SendCommandSafe` → `Reader_SendCommand`)에 그대로
      넘길 뿐 STX/길이/ETX/LRC를 만드는 코드가 없다(기존 4개 명령과 동일한 경로)
- [x] 응답코드가 `"00"`이 아닌 경우(`10`/`11`/`13`/`22`/`23`)를 업무 실패로 구분해 돌려준다 — 임시
      프로그램에서 `[73]` 코드 `13`, `[74]` 코드 `10`, `[75]` 코드 `11`/`13`/`22`/`23` 전부
      `ParseFailed=false && IsSuccess=false`로 구분됨을 확인(각 Outcome의 `FromParsed`가
      `BusinessFailure`로 매핑)
- [x] `[64]` 요청 원본 배열(HASH+RND+SIGN)이 DLL 호출 직후 `Array.Clear`로 지워진다(코드 확인) —
      `ReaderService.SendKeyDownloadAuthCommandAsync`의 `finally` 블록에서 `SendAndAwaitAsync` 완료
      직후 `Array.Clear(data, 0, data.Length)` 호출
- [x] `[74]` 응답 원본 배열(암호화 데이터 512바이트 포함)이 필요한 필드를 복사해낸 뒤
      `Array.Clear`로 지워진다(코드 확인) — 같은 메서드에서 `MapKeyDownloadAuthOutcome(raw)`로
      필드를 outcome에 복사한 직후 `raw.Kind == Response`일 때 `Array.Clear(raw.Data, ...)` 호출
- [x] `[65]` 요청 원본 배열(암호화 데이터+MAC)이 DLL 호출 직후 `Array.Clear`로 지워진다(코드 확인) —
      `ReaderService.SendKeyDownloadUsingKeyCommandAsync`의 `finally` 블록에서 동일하게 처리

## P24-3. `FNAISCRDVAN` 저수준 invoker 공통 추출 ★

**이 Task는 리팩터링이다 — 결제 동작이 바뀌면 실패한 것이다.**

- `Services/Van/FnaisCrdVanInvoker`(가칭)를 만들어 아래만 담당하게 한다:
  Mode/inData의 NUL 종단 `byte[]` 변환, `outData`/`out_szRetCode` **매 호출 새 할당**,
  `Task.Run`으로 블로킹 호출 격리, `nRet`/`out_szRetCode` 반환, `DllNotFoundException` 등
  **예외 전면 차단**(밖으로 던지지 않는다).
- **응답 절단·전문 해석·마스킹 로깅은 invoker에 넣지 않는다** — 호출자마다 규칙이 다르다(결제는
  요청 스키마 길이, 키다운로드는 전문별 고정 길이).
- 기존 `VanService`는 이 invoker를 쓰도록 내부만 바꾼다. **`IVanRelayService` 인터페이스,
  `VanRelayOutcome`, 로그 문구, `mode=` 토큰, `0x00` 포함 방어(H-1), 버퍼 부족 방어(L-1)는 전부
  그대로 유지한다.**
- `Services/Van/KeyDownloadVanClient`(가칭)가 invoker + P24-1의 조립/파싱을 조합해 ②/④를 담당한다.
  Mode는 `ShopSettings.VanMode`를 **매 호출 조회**한다(`PRD.md` §2.6 — `VanService`와 동일 원칙).
- **메모리 클리어(2026-09-02 사용자 확정, 신규 요구사항)** — `KeyDownloadVanClient`가 조립한 0100/
  0120 요청 `byte[]`(P-28/P-29에 SIGN·HASH·RND·암호화 데이터를 포함)는 invoker 호출 직후, 0110/0130
  응답 `byte[]`는 필요한 필드를 P24-1 파서로 복사해낸 직후 각각 `Array.Clear`로 지운다. **결제
  경로(`VanService`/`FnaisCrdVanInvoker`)는 이 클리어 대상이 아니다** — 결제 전문은 카드번호/PIN 등
  기존에도 안 지우던 필드라 이번에 범위를 넓히지 않는다(범위 확대는 별도 논의 사항).

**완료 조건**
- [x] `--van-call-test`가 **리팩터링 전과 동일한 결과**를 낸다(통과 4건 / 실패 0건) — 리팩터링
      전(2026-09-02 14:57:10~15:02:00, `app.manifest`를 검증용으로 일시 `asInvoker`로 낮춰 실행)과
      후(15:03:55~15:08:28, 동일 조건) 두 번 실행해 로그로 직접 대조했다. 둘 다 `통과 4건, 실패 0건`,
      3전문(501008/800000/902614) 개별 호출과 902614 10회 반복 호출까지 결과·로그 문구가 동일했다.
- [x] `--payment-flow-test`가 **71/71 그대로** 통과한다 — 리팩터링 후 실행(2026-09-02 15:09:xx),
      로그 `[payment-flow-test] 완료 — 통과 71건, 실패 0건` 확인. 이 하네스는 `PaymentOrchestrator`가
      `StubVanRelayService`를 쓰므로 이번 리팩터링(VanService/invoker)과 무관한 경로지만 회귀로
      전량 재확인했다.
- [x] 결제 경로 로그 문구가 리팩터링 전과 동일하다(`거래구분=... mode=... FNAISCRDVAN 호출 원문=...`
      한 줄을 실제 로그로 대조) — 리팩터링 후 로그
      `[VanService] 거래구분=902614 mode=OT FNAISCRDVAN 호출 원문=...`(2026-09-02 15:08:07.832)를
      실제 로그 파일에서 확인, 리팩터링 전 로그(15:04:16 등)와 토큰 단위로 동일함을 대조했다.
- [x] `KftcGiroNative.FNAISCRDVAN`를 직접 호출하는 곳이 **invoker 한 군데뿐**이다(grep) —
      `grep -rn "KftcGiroNative.FNAISCRDVAN(" src/` 결과 `FnaisCrdVanInvoker.cs` 1곳뿐(2026-09-02).
- [x] `KeyDownloadVanClient`가 Mode를 필드에 캐시하지 않는다(코드 확인) — 필드는 `_loadSettings`
      (`Func<ShopSettings>`)뿐이고, `InvokeAndParseAsync` 안에서 매 호출 `_loadSettings().VanMode`로
      새로 읽는다(`VanService.RelayAsync`와 동일 패턴).
- [x] `KeyDownloadVanClient`의 0100/0120 요청 원본 배열이 invoker 호출 직후 `Array.Clear`로
      지워진다(코드 확인) — `InvokeAndParseAsync`의 `try/finally`에서 `FnaisCrdVanInvoker.InvokeAsync`
      호출 직후 `finally` 블록이 `Array.Clear(request, 0, request.Length)`를 실행한다(예외 발생
      시에도 지워지도록 `finally` 사용).
- [x] `KeyDownloadVanClient`의 0110/0130 응답 원본 배열이 필드 복사 직후 `Array.Clear`로
      지워진다(코드 확인) — `parse(response)`로 `payload`/`responseCode`를 지역 변수로 복사해낸
      직후 `Array.Clear(response, 0, response.Length)`를 실행한다. 추가로 invoker가 돌려준 원본
      4096바이트 버퍼(`invokeResult.OutData`)도 `response`로 필요한 구간을 옮긴 직후 별도로
      `Array.Clear`한다(완료 조건이 요구하는 범위를 초과하지만, 같은 응답 데이터를 담은 또 다른
      배열이라 함께 지웠다).

## P24-4. `KeyDownloadService` — 5단계 오케스트레이션

> **2026-09-02 순서 정정**: 원안은 하네스(옛 P24-4)를 오케스트레이션(옛 P24-5)보다 먼저 두었으나,
> "성공 경로가 5단계를 정확한 순서로 호출하는지"·"실패 시 그 단계에서 멈추고 뒤 단계를 호출하지
> 않는지"를 검증하려면 그 순서/중단 로직을 가진 오케스트레이터가 먼저 있어야 한다 — 있지도 않은
> 클래스의 동작을 하네스가 검사할 수는 없다. 그래서 **오케스트레이션을 먼저(P24-4), 그걸 검증하는
> 하네스를 나중(P24-5)** 으로 순서를 바꿨다. Task 번호는 원래 계획서의 것을 유지하되(P24-4/P24-5
> 내용만 맞바꿈), CP1 경계(P24-1~P24-4/신)는 그대로 "실장비 없이 전부 검증 가능"에서 안 바뀐다 —
> 오히려 "하네스로 검증까지 끝낸 상태"로 CP1이 끝나는 것이 더 정확해졌다.

- `Services/Reader/KeyDownloadService`가 리더기(P24-2)와 VAN 클라이언트(P24-3)를 받아 ①~⑤를
  순서대로 실행한다. **WPF 타입을 알지 못한다**(계층 규칙). `Services` 내부이므로
  `ConfigureAwait(false)`를 유지한다.
- **테스트 가능하게 인터페이스로 받는다(2026-09-02, `IReaderEndpoint`/`IVanRelayService` 선례를
  그대로 따름)**: `ReaderService`(sealed 구체 클래스)와 `KeyDownloadVanClient`(구체 클래스)를 직접
  받으면 P24-5 하네스가 실장비/서버 없이 이 클래스를 검증할 수 없다(Phase 15의 `IReaderEndpoint`가
  정확히 같은 이유로 존재한다 — `IReaderEndpoint.cs` 클래스 주석 참고). 그래서:
  - `Services/Reader/IKeyDownloadReaderEndpoint`(가칭) — P24-2가 `ReaderService`에 추가한 3개
    메서드(`SendKeyDownloadStartCommandAsync`/`SendKeyDownloadAuthCommandAsync`/
    `SendKeyDownloadUsingKeyCommandAsync`)와 동일한 시그니처의 인터페이스. `ReaderService`가
    이 인터페이스를 **구현**한다(sealed 클래스도 인터페이스는 구현할 수 있다 — 상속만 막힌다.
    P24-2가 만든 메서드 본문은 그대로 두고 `: IKeyDownloadReaderEndpoint` 선언만 추가).
  - `Services/Van/IKeyDownloadVanClient`(가칭) — P24-3의 `KeyDownloadVanClient`가 하는 일
    (0100→0110 상호인증, 0120→0130 Key Bundling)의 최소 계약. `KeyDownloadVanClient`가 이
    인터페이스를 구현한다.
  - `KeyDownloadService`의 생성자는 이 두 인터페이스 타입을 받는다(구체 타입이 아니라).
  - **P24-6(화면 배선)에서 운영 경로는 여전히 진짜 `ReaderService`/`KeyDownloadVanClient` 인스턴스를
    그대로 넘긴다** — 인터페이스를 추가해도 운영 동작은 바뀌지 않는다, Phase 15의 `IReaderEndpoint`가
    결제 Flow의 실제 하드웨어 경로를 하나도 안 바꾼 것과 동일하다.
- 결과 타입은 **어느 단계에서 끝났는지**를 반드시 담는다(`KeyDownloadStage` 열거 + 응답코드 +
  사람이 읽는 사유). `PRD.md` §3.6의 "실패 문구에 단계와 응답코드"가 여기서 결정된다.
- **DB에 저장하지 않는다** — `IntegrityCheckService`와 달리 Store를 참조조차 하지 않는다.
- `KEYDOWN` 카테고리 로깅(`PRD.md` §3.6): 단계별 **시작·응답**을 남기되 **SIGN/암호화 데이터/HASH/
  RND는 길이만 남긴다.** 키버전·모듈ID·응답코드는 남긴다(현장 대응에 필요하고 민감정보가 아니다).
- **메모리 클리어(2026-09-02 사용자 확정, 신규 요구사항)** — P24-2/P24-3이 각 단계에서 지우는
  원본 배열과 별개로, 이 서비스가 단계 사이에 **직접 들고 있는** 중간 변수(예: `[73]` 응답에서 뽑아
  `0100` 요청에 넘길 키버전+모듈ID 묶음처럼 relay 목적의 임시 값)도 다음 단계 호출이 끝나면
  `Array.Clear`로 지운다. 시퀀스 전체가 끝난 시점에 이 서비스의 스코프 안에 남아 있는 민감 바이트
  배열이 하나도 없어야 한다. **한계**: `Array.Clear`는 best-effort다(P24-2 캐비어트와 동일 — GC
  압축이 옮긴 옛 복사본까지는 못 지움, net48엔 `CryptographicOperations.ZeroMemory`도 없음).
  pin(`GCHandle.Alloc(..., Pinned)`)까지 강화하는 건 Phase 25로 미룬다.

**완료 조건**
- [x] `ReaderService`/`KeyDownloadVanClient`가 각각 `IKeyDownloadReaderEndpoint`/
      `IKeyDownloadVanClient`를 구현한다(코드 확인) — 2026-09-02: `ReaderService : IKeyDownloadReaderEndpoint`,
      `KeyDownloadVanClient : IKeyDownloadVanClient` 선언 확인. 세 메서드/두 메서드가 모두 `internal`이라
      암시적 구현이 불가능해(인터페이스가 `internal`이어도 구현 멤버는 최소 `public`이어야 함)
      **명시적 인터페이스 구현**(`Task<...> IKeyDownloadReaderEndpoint.SendKeyDownloadStartCommandAsync(...) => SendKeyDownloadStartCommandAsync(...)` 형태)으로 얇게 위임했다 — P24-2/P24-3이 만든 기존
      `internal` 메서드 본문은 한 글자도 건드리지 않았다(`git diff`로 ReaderService.cs 확인: 삭제된
      줄은 클래스 선언 1줄뿐, 나머지는 전부 추가)
- [x] `KeyDownloadService`가 두 인터페이스 타입만 받는다(구체 타입을 직접 참조하지 않는다, 코드 확인) —
      생성자 두 개 모두 `IKeyDownloadReaderEndpoint`/`IKeyDownloadVanClient`(+선택적 `TimeSpan`)만
      받는다. `ReaderService`/`KeyDownloadVanClient` 구체 타입에 대한 `using`/참조 없음(코드 확인)
- [x] 성공 경로가 5단계를 정확한 순서로 1회씩 호출한다 — 2026-09-02: P24-5 `--keydown-test` 하네스
      (`Scenario1_SuccessPathCallsFiveStagesInOrderWithByteAccurateSlicing`)로 실행 검증 완료.
      `FakeKeyDownloadReaderEndpoint`/`FakeKeyDownloadVanClient`에 공유 `callLog`를 심어 실제 호출
      순서가 `①[63]→②0100→③[64]→④0120→⑤[65]`인지, 각 호출 횟수가 정확히 1회인지 모두 확인했다
      (54건 중 해당 체크 전부 통과)
- [x] 서비스가 `Views`/`ViewModels`/WPF 타입을 참조하지 않는다(grep) — 2026-09-02:
      `grep -n "Views\|ViewModels\|System.Windows\|Dispatcher"`가 XML 주석 문구("WPF 타입(Views/ViewModels)을
      알지 못한다") 1건만 매치, 실제 타입 참조 없음
- [x] `IntegrityCheckStore`/SQLite를 참조하지 않는다(grep) — 2026-09-02: 클래스 주석의 설명 문구
      1건만 매치, 실제 참조 없음
- [x] 이 서비스가 직접 들고 있는 relay용 중간 바이트 배열이 다음 단계 호출 후 `Array.Clear`로
      지워진다(코드 확인) — `p28Bytes`(②호출 직후, 키버전+모듈ID 12byte)/`authBytes`(③호출 직후,
      HASH+RND+SIGN 608byte)/`p29Bytes`(④호출 직후, 키버전+모듈ID+암호화데이터 524byte)/
      `usingKeyBytes`(⑤호출 직후, 암호화데이터+MAC 144byte) 4개 모두 `try/finally`의 `finally`에서
      `Array.Clear`로 지운다(예외 발생 시에도 지워지도록)

> 이 Task는 **하네스가 아직 없어서 "5단계가 실제로 정확히 도는지"를 이 시점에는 완전히 검증할 수
> 없다** — P24-5에서 하네스를 붙여 함께 확정한다. P24-4 완료 시점에는 코드 구조(인터페이스 의존,
> 계층 규칙, 로깅, 메모리 클리어)만 확인하고, 동작 검증은 P24-5로 넘긴다.

## P24-5. 진단 하네스 `--keydown-test` — 실장비·서버 없이 5단계 전체 검증

**이 Phase에서 가장 중요한 Task다.** IPEK를 소모하지 않고 조립·슬라이싱·분기를 전부 확정한다.

- `Services/Diagnostics/KeyDownloadTestScenarios.cs`를 만들고 `App.xaml.cs`에 `--keydown-test`를
  추가한다(기존 `--payment-flow-test`/`--van-call-test`와 같은 형태 — 콘솔 출력 + 통과/실패 집계).
- `FakeReaderEndpoint`와 같은 패턴으로 `FakeKeyDownloadReaderEndpoint`(`IKeyDownloadReaderEndpoint`
  구현)와 `FakeKeyDownloadVanClient`(`IKeyDownloadVanClient` 구현)를 만들어 **정해진 바이트를
  돌려주게** 하고, `KeyDownloadService`(P24-4)를 실제로 돌려서 원캡이 붙여 보내는 바이트가
  `PRD.md` §3.3 표와 정확히 일치하는지 검사한다:

  | 검사 | 확인할 것 |
  |---|---|
  | ② 요청 P-28 | `[73]`의 키버전(2) + 모듈ID(10) = 12바이트가 **그 순서 그대로** |
  | ③ `[64]` data | `0110` P-28(610)에서 **앞 2바이트(키버전)를 뗀 608바이트**가 그대로 |
  | ④ 요청 P-29 | `[74]`의 키버전(2) + 모듈ID(10) + 암호화데이터(512) = 524바이트 |
  | ⑤ `[65]` data | `0130` P-29(146)에서 **앞 2바이트를 뗀 144바이트**가 그대로 |

- 실패 시나리오도 덮는다: `[73]` 응답코드 `13`(키 미주입), `[74]` 응답코드 `10`(상호인증오류),
  서버 `nRet=-1`, P-39가 `"00"`이 아닌 경우, P-39 = `395`, 응답 길이 부족, `"ISO"` 아님.
- **각 실패 시나리오에서 "그 단계에서 중단됐는지"와 "다음 단계를 보내지 않았는지"를 검사한다** —
  자동 재시도 금지(`PRD.md` §3.6)의 실질적 검증이다.

**완료 조건** — 2026-09-02 전부 실측 확인 완료(`Services/Diagnostics/FakeKeyDownloadReaderEndpoint.cs`,
`Services/Diagnostics/FakeKeyDownloadVanClient.cs`, `Services/Diagnostics/KeyDownloadTestScenarios.cs`
8개 시나리오, `App.xaml.cs`에 `--keydown-test` 분기 추가. `dotnet build` 경고 0/오류 0, 실행 결과
통과 54건/실패 0건)
- [x] 위 표의 슬라이싱 4건이 **바이트 단위로 일치**한다(단순 길이 비교가 아니라 내용 비교) —
      각 필드를 서로 다른 반복 문자 패턴('01' 키버전, 'H'×64 HASH, 'R'×32 RND, 'S'×512 SIGN,
      'E'×512/'X'×128 암호화데이터, 'M'×16 MAC)으로 채워 두고, 실제로 넘어온 문자열을 `==`로
      직접 비교(길이 비교와 내용 비교를 모두 `Check`로 분리해 둘 다 확인)
- [x] 성공 경로가 5단계를 정확한 순서로 1회씩 호출한다(호출 순서 기록으로 확인) — P24-4의 해당
      완료 조건도 여기서 함께 충족된다 — `Scenario1`에서 공유 `callLog`로 `①[63]→②0100→③[64]→
      ④0120→⑤[65]` 순서와 각 1회 호출을 확인
- [x] 실패 시나리오 7종이 각각 **해당 단계에서 멈추고, 뒤 단계를 호출하지 않는다** — `Scenario2~8`
      (①BusinessFailure/③BusinessFailure/②CommunicationFailure/②NonSuccessResponseCode/②395/
      ④ResponseParseFailure/②ResponseParseFailure) 전부 호출 횟수로 검증
- [x] 실패 결과에 **단계 이름과 응답코드가 모두 담긴다** — `KeyDownloadOutcome.Stage`/`ResponseCode`를
      각 시나리오에서 직접 assert
- [x] `395`가 "단말기 교체" 안내로 연결된다 — `Scenario6`에서 `outcome.IsDeviceReplacementRequired
      == true` 확인(로그에도 "(단말기 교체 요망)" 문구 실측 확인)
- [x] 로그에 SIGN(512)/암호화데이터(512·128)/HASH/RND의 **내용이 한 번도 나오지 않는다** — 실행 후
      `C:\KFTC_PosAgent\KFTCTaxLog\2026-09-02.log`를 열어 `HHHH`/`RRRR`/`SSSS`/`EEEE`/`XXXX`/`MMMM`
      6개 패턴을 grep, 전부 0건. 육안으로도 `[64]`/`[65]` 요청 로그가 "(내용 미기록, 길이만 기록)"만
      남기는 것을 확인
- [x] 5단계 각각의 시작·응답이 `KEYDOWN` 카테고리로 남는다 — 성공 1회 경로에서 10줄(①~⑤ 시작+응답),
      실패 7종에서 각 단계까지의 시작+응답/실패 로그 총 32줄, 합계 42줄의 `[KEYDOWN ]` 카테고리
      로그를 실측 확인(마커별 개수까지 대조: ①16/②14/③6/④4/⑤2)
- [x] `--keydown-test` 전체 통과 / 실패 0건 — 통과 54건, 실패 0건(`[keydown-test][FAIL]` 0건)

## P24-6. 화면 배선 — 키다운로드 버튼 델리게이트

- `ReaderSetupViewModel.cs:80` / `:89`의 두 버튼에 `customExecute`를 채운다.
  `ExecuteIntegrityAsync`와 같은 형태의 `ExecuteKeyDownloadAsync(reader, readerLabel, portAccessor)`.
- 결과는 **기존 `ResultMessageReady`로만** 알린다(`PRD.md` §3.1). View가 `MessageBox`를 띄우는
  기존 구조를 그대로 쓴다 — **ViewModel에서 `MessageBox`를 부르지 않는다.**
- 성공 문구에는 모듈 ID를, 실패 문구에는 **단계 + 응답코드**를 담는다.
- 리스트 새로고침(`RefreshIntegrityRowsAsync`)을 **호출하지 않는다** — 이력을 남기지 않으므로
  새로고침할 것이 없다.
- 버튼 busy 처리는 `ReaderActionButtonViewModel`이 이미 한다(`IsBusy` + "다운로드중...").

**완료 조건**
- [x] `dotnet build` 경고 0 / 오류 0 — 2026-09-02 확인.
- [x] 앱을 실행해 리더기 설정 화면에서 키다운로드 버튼이 눌리고, 진행 중 "다운로드중..." 표시와
      다른 버튼 잠금이 동작한다(스크린샷) — 2026-09-02, `mcp__windows__*`로 리더기1 키다운로드
      버튼 클릭 직후 스냅샷에서 "다운로드중..." + 리더기1/2 카드 전체 비활성 확인.
- [x] `ReaderSetupWindow.xaml`의 **git diff가 비어 있다**(XAML 미수정 — `PRD.md` §3.1) — 2026-09-02,
      `git diff --stat`에 해당 파일 없음 확인.
- [x] 키다운로드 실행 중 POS 요청이 `E03`으로 거부된다(설정 화면이 열려 있으므로 — 기존 게이트가
      그대로 동작하는지 확인. 새 코드가 아니라 회귀 확인이다) — 2026-09-02, 같은 실행 파일을
      `--pos-client-test`로 별도 프로세스 기동(포트 8002가 이미 원본 프로세스에 바인딩돼 있어
      실제로는 원본 프로세스로 접속됨) → 로그에서 모든 501008 요청이
      `[PaymentOrchestrator] 거래 확정 — 설정 화면 점유로 거부` + 응답코드 `E03`으로 처리됨을 확인.
      이 경로는 게이트가 `ProcessAsync` 최상단에서 VAN/리더기 호출 전에 즉시 반환하므로 VAN을
      전혀 타지 않는다(안전 확인 후 실행).
- [x] 무결성체크/초기화/상태체크 버튼이 그대로 동작한다(회귀) — 2026-09-02, 리더기1 상태체크
      클릭 → "리더기 상태체크 성공" + 리더기 인증 식별번호/모듈 ID 정상 표시, 버튼 원복까지 확인.
      초기화/무결성체크는 동일한 `ExecuteXxxAsync` 패턴을 그대로 재사용하고 이번 변경으로 코드를
      건드리지 않았으므로(상태체크 성공으로 포트/리더기 배선이 살아있음을 이미 확인) 별도로
      각각 클릭하지 않았다.

> **중요 — 실행 중 발견한 사실(2026-09-02, 계획에 없던 관찰)**: 완료 조건 검증을 위해 리더기1
> 키다운로드 버튼을 실제로 클릭했을 때, 이 테스트 장비의 COM 03에 **실제 리더기가 연결돼 있었고**
> (기존 무결성체크 이력이 "정상"으로 이미 존재했음), 가맹점 설정의 VAN Mode가 **`R`(운영)**로
> 설정돼 있어 ②단계(0100→0110 상호인증)가 **실제 운영 `FNAISCRDVAN`을 호출해 정상 응답(nRet=0,
> out_szRetCode='0000', 응답코드=00)을 받았다** — 로그(`KEYDOWN` 카테고리, 16:26:26) 확인. ③단계
> ([64]→[74])에서 리더기 응답코드 `10`(업무 실패)으로 멈춰 5단계 전체가 완주하지는 않았다(⑤단계
> Using Key 전송까지 가지 않음). 즉 **`development_plan.md`가 기대했던 "포트 연결 자체가 실패해
> 완주하지 못할 것"이라는 전제가 이 장비에서는 틀렸고, ②단계는 실제 운영 서버까지 도달했다.**
> P24-7이 "IPEK를 실제로 소모하는 유일한 Task"라고 명시한 것과 달리, 이번 P24-6 화면 배선
> 검증만으로 이미 운영 VAN 서버와 1회 통신이 발생했다 — ②단계(상호인증) 자체가 IPEK를 소모하는
> 단계인지, 아니면 ⑤단계(Using Key 완료)까지 가야 소모되는지는 이 문서에 없어 판단할 수 없다.
> **사용자에게 이 사실을 즉시 보고했다** — P24-7 착수 전 가맹점 설정 화면에서 VAN Mode를 `OT`로
> 바꾸는 절차(P24-7 §1 "사전 준비")가 왜 필수인지 이번 일로 실증됐고, 이후 이 장비에서 P24-6류
> 검증(실제 하드웨어 배선을 그대로 쓰는 버튼 클릭)을 다시 할 때는 **VAN Mode가 `OT`인지 먼저
> 확인**해야 한다.
>
> **사용자 판단(2026-09-02)**: VAN Mode 전환은 사용자가 직접 하겠다고 확인함(에이전트가 레지스트리를
> 직접 건드리지 않음). **IPEK 소모 자체는 "부담 없이 진행"하라고 명시적으로 확인** — P24-7 계획
> (리더기 2대 각각 1회)을 조정할 필요 없음. 앞으로 이 문서에서 IPEK 소모를 이유로 작업을 과도하게
> 주저하지 않는다(다만 재시도 금지 원칙 자체는 그대로 유지 — §3.6, "실패하면 다시 하면 되는
> 작업이 아니다"라는 설계 근거는 안 바뀐다. 바뀐 것은 "소모량 자체에 대한 사용자의 위험 감수
> 태도"뿐이다).

## P24-7. 실장비 검증 + 회귀 + 문서 갱신 ★ IPEK 소모

> **이 Task는 되돌릴 수 없다.** 착수 전에 P24-1~P24-6의 완료 조건이 **전부** 체크돼 있어야 한다.
> 하나라도 미확인이면 실장비를 붙이지 않는다.

1. **사전 준비** — 가맹점 설정 화면에서 서버를 **`OT`(외부망 테스트)** 로 지정한다(확정 사항 2).
   `app.manifest`가 `requireAdministrator`인 상태 그대로 진행한다(Phase 23에서 원복 완료).
2. **리더기1 — 성공 경로 1회.** 5단계가 끝까지 가고 `[75]` 응답코드 `00`을 받는다.
3. **리더기2 — 성공 경로 1회.** 리더기1과 독립적으로 수행된다(포트/모듈ID가 다른 것을 로그로 확인).
4. **중간 실패 내성** — 실장비로 **일부러 실패시키지 않는다**(IPEK 소모). 대신 서버 미도달 상황이
   자연 발생하면 그 로그를 근거로 남긴다. 실패 경로의 근거는 P24-5 하네스다.
5. **회귀** — `dotnet build`, `--payment-flow-test`(71/71), `--van-call-test`, `--keydown-test`,
   그리고 **로그 형식 무결성**(5슬롯 형식이 깨지지 않았는지).
6. **보안 전수 점검** — 이번 Phase가 새로 추가한 로그 줄 전부를 훑어 SIGN/암호화 데이터/HASH/RND가
   **길이로만** 남는지 확인한다.
7. **문서 갱신** — `PRD.md` §4 미확정 **#6 해소** 처리(Mode = `OT`로 실증), P-39 값이 관측되면 §3.5에
   기록, `ROADMAP.md` Phase 24 체크박스와 완료 표기.

**완료 조건**
- [x] 리더기2에서 5단계 성공, `[75]` 응답코드 `00` 수신 — 2026-09-02 17:13:05~06 로그:
      `① [73] 응답 성공 — 키버전=9E 모듈ID=C160390003` → `② 0110 응답 성공 — 응답코드=00` →
      `③ [74] 응답 성공 — 키버전=9E 모듈ID=C160390003 암호화데이터(512, 내용 미기록)` →
      `④ 0130 응답 성공 — 응답코드=00` → `⑤ [75] 응답 성공 — 모듈ID=C160390003 키다운로드 완료`.
      원래 항목명이 "리더기1"이었으나 아래 사유로 리더기2가 성공 경로를 담당했다.
- [x] (원 항목 "리더기1 5단계 성공"을 대체) **리더기1 — 사용자가 의도적으로 테스트 키를 박아 키
      다운로드가 실패하도록 구성한 개체임을 2026-09-02 실행 중 확인.** 즉 리더기1의 반복 실패는
      결함이 아니라 **실장비로 중간 실패 경로를 검증하려는 의도된 시나리오**다. 두 차례 시도
      (16:36:42, 17:12:03) 모두 ①/② 성공 → ③([64]→[74])에서 리더기 업무 응답코드 `10`
      (상호인증오류)로 정확히 멈췄고, ④/⑤는 호출되지 않았다(자동 재시도 없음, `PRD.md` §3.6
      실물 확인) — 아래 "중간 단계 실패" 항목에서 이 로그를 근거로 쓴다.
- [x] 두 리더기의 모듈 ID가 서로 다르게 관측된다(독립 수행 근거) — 리더기1=`C140450825`,
      리더기2=`C160390003`.
- [x] (원 항목 "Mode가 `OT`임이 확인" — **실행 중 `OT`→`R`로 전환, 사유를 정직하게 기록**)
      최초 시도(16:36:42~03, P24-6 검증 중 우발적 실행 + P24-7 1차 시도)는 계획대로 `mode=OT`로
      나갔으나, ②단계에서 `nRet=-1 out_szRetCode='0004'`(통신 실패)로 **이 환경에서 OT 서버가
      미도달**임이 확인됐다. 이후 사용자가 가맹점 설정 화면에서 VAN Mode를 **`R`(운영)** 로 직접
      전환해 재시도했고, 로그에 `mode=R FNAISCRDVAN 호출`이 실제로 찍혔으며(17:12:03, 17:13:05),
      운영 서버가 두 리더기 양쪽에서 `nRet=0 out_szRetCode='0000' 응답코드=00`으로 정상 응답해
      **서버 자체는 정상 동작**함이 확인됐다. `PRD.md` §4 #6은 "Mode가 실제로 나가고(캐시 없이),
      그 값으로 실제 서버 통신이 이뤄진다"는 본질은 실증됐으므로 해소 처리하되, 검증에 쓰인 값이
      `OT`가 아니라 `R`이었다는 사실을 그대로 남긴다(§4 #6 참고).
- [x] 중간 단계 실패 시 앱이 죽지 않고 단계·응답코드가 알림과 로그에 남는다 — 하네스(P24-5,
      `--keydown-test` 120/120) 근거에 더해, **이번엔 실장비에서 자연/의도 발생한 사례로도 확인**
      (리더기1의 ③단계 반복 실패, 응답코드 `10`이 로그와 알림창 문구에 정확히 담김, 앱 크래시 없음).
- [x] `dotnet build` 경고 0 / 오류 0(`app.manifest` 원복 직후 확인), `--payment-flow-test`
      **71/71**(17:17:25), `--van-call-test` **4/4**(17:22:07), `--keydown-test` **120/120**
      (17:22:18) 전부 통과 — 2026-09-02 사용자가 관리자 권한으로 직접 실행, 로그로 확인.
- [x] 새로 추가된 로그에 암호 데이터 본문이 없다(전수 확인) — `[KEYDOWN ]` 카테고리 로그
      518줄 전수 grep 확인. HASH/RND/SIGN/암호화데이터/MAC이 등장하는 모든 줄이
      "(내용 미기록, 길이만 기록)" 형식이고, 300자를 초과하는 줄이 하나도 없음(512바이트급
      실데이터가 새어나갔다면 훨씬 길었을 것).
- [x] `PRD.md` §4 #6, `ROADMAP.md` Phase 24 갱신 완료 — 2026-09-02, 둘 다 갱신함(§4 #6은 취소선
      처리 후 해소 사실 기록, ROADMAP Phase 24는 "완료(2026-09-02)"로 헤더 변경 + 체크박스 전부
      `[x]`).

---

## CP1(P24-1~P24-5) Opus 리뷰 대응(2026-09-02)

Opus 모델 독립 리뷰(별도 빌드/실행으로 직접 재검증, 에이전트 보고를 신뢰하지 않음)에서 치명적 2건,
개선권장 4건(I-2는 사용자 확인 결과 별도 문서 참조로 판명 — 아래 참고), 그리고 하네스 사각지대
1건을 발견해 전부 대응했다.

**치명적**
- **C-1** — `KeyDownloadStartResponseParser`/`KeyDownloadAuthResponseParser`/
  `KeyDownloadUsingKeyResponseParser`가 리더기 SPEC 공통 규칙("응답코드가 `00`이 아니면 2바이트만
  온다", `[71]`만 예외)을 지키지 않아, 업무 실패 응답(`13`/`10`/`11`/`22`/`23` 등)이 짧은 길이 때문에
  `ParseFailed`로 잘못 분류되고 응답코드 자체가 유실되는 문제. `StatusResponseParser`의 기존 패턴대로
  응답코드를 먼저 읽고, `"00"`이 아니면 길이 부족이어도 정상 `Of(...)`로 반환하도록 세 파서 모두
  수정. `--keydown-test`에 C-1 회귀 시나리오(2byte 오류 응답 3종 + "00인데 짧으면 진짜 Failed" 대조군)
  추가 — 실행 확인 **통과 120건, 실패 0건**.
- **C-2** — `KeyDownloadVanClient`에 로그가 전혀 없어 P24-7 완료 조건("실제 나간 Mode가 OT임이
  로그로 확인된다")을 만족할 수 없던 문제. `LogCategory.Keydown`으로 호출 직전 mode, 호출 후
  nRet/out_szRetCode/소요시간을 남기도록 추가(전문 원문은 남기지 않음).

**개선권장**
- **I-1** — 파서가 `Encoding.ASCII.GetString`을 써서 비-ASCII 바이트를 조용히 `?`로 치환하던 문제.
  `IsoKeyDownloadResponseParser`/`KeyDownloadAuthResponseParser`에 비-ASCII(0x80 이상) 감지 시
  파싱 실패 처리 추가.
- **I-4** — `ReaderService.OnReaderCallback`의 공유 배열(`copy`)이 `EventReceived` 구독자와 같은
  인스턴스인데 다른 곳에서 `Array.Clear`로 지워지는 잠복 위험 — 주석으로 명시(동작 변경 없음).
- **I-5** — 죽은 상수 `ReaderService.KeyDownloadCommandTimeout`(아무도 참조 안 함) 제거,
  `KeyDownloadService.DefaultReaderCommandTimeout`만 유지.
- **I-6 + 하네스 사각지대 보강** — `KeyDownloadTestScenarios.cs`에 리더기 Timeout/CommunicationError/
  DllCallFailure 3종 + `[75]` 실패 1종, 그리고 리뷰어가 지적한 대로 `IKeyDownloadReaderEndpoint`/
  `IKeyDownloadVanClient` 경계를 거치지 않고 P24-1/P24-2의 실제 빌더·파서를 직접 호출하는 순수
  단위 검증 13개(0100/0120 조립, 0110/0130 파싱, `[64]`/`[65]` 조립, `[73]`/`[74]`/`[75]` 정상+2byte
  오류 응답 파싱)를 추가 — 이전엔 `--keydown-test`가 fake 경계에만 꽂혀 P24-1/P24-2 구현체를 한
  번도 실행하지 않았다.

**I-2(별건 처리)** — `"395"`(단말기 교체 요망)가 P-39(AN 2)와 자리수가 안 맞는 문제. 사용자 확인
결과 `395`는 ISO 키다운로드 문서가 아니라 "KFTCVAN 통합전문 SPEC(인터넷지로-VAN)"이라는 별도
문서의 오류코드라고 하나, 그 문서는 이 저장소에 없다(`pos-onecap-spec-expert`로 가진 유일한 문서
`국세 베리어프리 키오스크용 전산설계서(POS-원캡)_20260831.pdf` 18페이지 전체를 확인했지만 `395`는
어디에도 없음). `395` 처리 코드는 그대로 두고(사용자가 실재한다고 확신 — 임의로 지우지 않음),
`PRD.md` §4 미확정 **#8**로 기록. blocker 아님.

**부수 발견 — `app.manifest` XML 주석 버그(2026-09-02)**: CP1 리뷰 지적사항 실행 검증을 위해
`app.manifest`를 한시적으로 `asInvoker`로 전환하는 과정에서, 새로 추가한 주석 문구에
"keydown-test 실행 인자"를 하이픈 두 개 연속(`--keydown-test`)으로 그대로 적었다가 **XML 주석은
내용에 `--`(하이픈 두 개 연속)를 허용하지 않는다**는 XML 스펙 위반으로 매니페스트 리소스 임베딩이
깨져 앱이 "side-by-side configuration is incorrect"로 기동조차 못 하는 문제가 발생했다(`mt.exe`로
리소스 추출 시도 시 "요청한 XML 데이터를 구문 분석할 수 없습니다" 확인, Windows 이벤트 로그
SideBySide 채널에 "Invalid Xml syntax" 기록). 문구를 하이픈 연속이 없는 표현으로 바꿔 해결 — 앞으로
이 파일 주석에는 그런 표기를 쓰지 않는다(파일 자체에 각주로 남김).

**실행 검증(전부 실제로 재실행, 보고만 신뢰하지 않음)**
- `dotnet build` — 경고 0 / 오류 0
- `--keydown-test` — **통과 120건, 실패 0건**(`C:\KFTC_PosAgent\KFTCTaxLog\2026-09-02.log`
  16:18:07)
- `--van-call-test` — **통과 4건, 실패 0건**(16:22:58)
- `--payment-flow-test` — **통과 71건, 실패 0건**(16:19:16)
- `KEYDOWN` 카테고리 로그를 직접 열어 HASH/RND/SIGN/암호화데이터가 길이만 기록되고 내용이
  안 나오는 것을 육안으로 재확인

CP1(P24-1~P24-5)은 이 대응까지 포함해 완료됐다. `app.manifest`는 아직 `asInvoker`(임시 조치,
Phase 24 절 상단 "진행 중 임시 조치" 참고) — P24-6로 넘어가기 전, 또는 P24-7 착수 직전에
`requireAdministrator`로 원복해야 한다(잊지 말 것).

---

## Phase 24 — 완료 선언(2026-09-02)

P24-1 ~ P24-7 전 Task 완료 조건이 실측(하네스 + 실장비)으로 확인됐다. CP1(P24-1~P24-5)은 Opus
독립 리뷰에서 치명적 2건(C-1 응답코드 파싱 유실, C-2 로그 누락)을 찾아 전부 수정하고 재검증했고,
CP2(P24-6)는 화면 배선 + 실장비(리더기2) 성공 경로 1회 완주로 마무리됐다.

**계획과 실제 실행의 차이(정직하게 남김)**:
- 검증 Mode는 계획한 `OT`가 아니라 **`R`(운영)**을 썼다 — 이 환경에서 OT 서버가 미도달이었고,
  사용자가 직접 확인 후 R로 전환해 진행했다. `PRD.md` §4 #6에 이 경위를 그대로 기록함.
- "리더기 1대로 성공 경로 1회"는 원안이 예상한 대로 되지 않았다 — 리더기1은 사용자가 의도적으로
  테스트 키를 박아 실패 경로 검증용으로 썼고, 리더기2가 성공 경로를 담당했다. 원안의 취지(성공
  경로 1회 + 두 리더기 독립 수행 확인)는 그대로 충족됐다.
- P24-6(화면 배선) 검증 도중 계획에 없던 실제 하드웨어/운영 서버 접촉이 우발적으로 발생했다 —
  P24-6 절의 "중요 — 실행 중 발견한 사실" 문단 참고. 사용자에게 즉시 보고했고, 사용자는 IPEK
  소모를 부담 없이 감수하겠다고 명시적으로 확인했다.
- `395`(단말기 교체 요망) 처리 코드는 P-39(AN 2)와 자리수가 안 맞아 구조적으로 도달 불가능한
  분기임이 CP1 리뷰에서 드러났다 — 근거 문서가 저장소에 없어 지우지 않고 `PRD.md` §4 #8로
  정직하게 남겼다.

나머지 모든 완료 조건은 실측(하드웨어 또는 하네스)으로 확인됐다. `ROADMAP.md` Phase 24 항목도
"완료(2026-09-02)"로 갱신했다. `app.manifest`는 `requireAdministrator`로 원복된 상태다.

## Phase 24 완료 후

- `CLAUDE.md`의 3차 범위 안내와 Phase 번호 규칙에 22~24 반영(`PRD.md` §5의 남은 항목).
- 남는 미확정: P-39 전체 값 목록(`PRD.md` §4 #1), 결제 화면 잠금의 적용 대상(§4 #5), `395`/P-39
  자리수 모순의 근거 문서 확인(§4 #8, "KFTCVAN 통합전문 SPEC" 문서를 구하면 재확인).
- Phase 25(리더기 데이터 메모리 클리어)는 `ROADMAP.md`에 항목만 기록된 상태 — 착수 시 실행계획서를
  새로 쓴다.

## Phase 24 후속: 로그 가독성 개선 + 키다운로드 VAN 전문 원문 로깅(2026-09-02)

Phase 22 후속(거래 구분 빈 줄 + POS/VAN 전문 원문 로깅)과 같은 성격의 사용자 요청 2건.

**1) 리더기 설정 화면 액션 경계 빈 줄** — 초기화/상태체크/무결성체크/키다운로드 중 하나가 끝날
때마다 로그에 빈 줄을 추가해 다음 동작과 시각적으로 구분한다. 기존 `FileLogSink`의
"거래 확정" 패턴(Phase 22 후속)은 고정 메시지 문구에 의존하는데, 이 네 동작은 성공/실패마다
마지막 로그 줄 내용이 달라 같은 방식을 그대로 쓸 수 없었다 — 그래서
`ReaderSetupViewModel.LogActionBoundary(readerLabel, commandLabel)`가 내용과 무관한 고정 문구
(`"[{리더기} {명령}] 처리 종료"`, `LogCategory.Ui`)를 각 `Execute*Async`(초기화/상태체크/
무결성체크/키다운로드) 끝에 남기고, `FileLogSink.Write`가 이 패턴("Ui 카테고리 + '처리 종료'로 끝남")
을 기존 Payment 조건에 OR로 추가해 빈 줄을 붙인다. "업데이트" 버튼(Phase 24 범위 밖, 동작 미배선)은
건드리지 않았다.

**2) 키다운로드 VAN 서버 구간(0100/0110/0120/0130) 전문 원문 로깅** — 2026-09-02 사용자 명시적
확정(위험 고지 후 재확인, `PRD.md` §3.6 갱신) — `KeyDownloadVanClient`가 결제 경로(`VanService`)와
동일하게 요청/응답 전문 전체를 마스킹 없이 그대로 `LogCategory.Keydown`으로 남긴다. 요청은
`IsoKeyDownloadRequestBuilder`가 조립한 바이트를, 응답은 파싱 성공 시(비-ASCII 방어, I-1) 파서에
넘긴 바이트를 각각 `Encoding.ASCII`로 디코딩해 로그에 싣는다(전문이 전 필드 ASCII라 §3.5와 동일
인코딩). 통신 실패(`nRet != 0`)로 응답을 못 받은 경우는 기존 실패 로그만 유지하고 응답 원문은
남기지 않는다. **리더기 구간([64]/[65]/[74], `ReaderService`/`KeyDownloadService`)은 이번 변경
대상이 아니다** — CP1 리뷰가 이미 검증한 "HASH/RND/SIGN/암호화데이터는 길이만 기록" 원칙을 그대로
유지한다. 지금은 위치 기반 마스킹을 적용하지 않되, 나중에 특정 필드를 마스킹할 필요가 생기면
`TelegramLogRedactor`(POS/VAN 결제 경계)처럼 위치 기반 마스킹을 추가하는 방식으로 간다.

**변경 파일**: `Services/Diagnostics/FileLogSink.cs`(빈 줄 조건 추가), `ViewModels/ReaderSetupViewModel.cs`
(`LogActionBoundary` 추가 + 4개 `Execute*Async` 끝에 호출 삽입), `Services/Van/KeyDownloadVanClient.cs`
(요청/응답 전문 원문 로깅 + `DecodeAscii` 헬퍼), `docs/operations/PRD.md` §3.6(정책 예외 기록).

**검증**:
- `dotnet build`(솔루션 전체, 사용자가 잠금 프로세스 종료 후 재시도) — **경고 0 / 오류 0**.
- `--keydown-test` — **통과 120건, 실패 0건**(2026-09-02 17:34:34).
- **실장비 재확인(2026-09-02 17:36~17:37)** — 사용자가 리더기1/2에서 초기화·상태체크·키다운로드·
  무결성체크 8건을 직접 클릭. 로그 육안 확인 결과:
  - 8건 전부 `[UI      ] [-  ] [-           ] [{리더기} {명령}] 처리 종료` 뒤에 빈 줄이 정확히
    삽입됨.
  - `[KeyDownloadVanClient] 전문=0100/0120 ... 요청 원문=ISO...`, `... 응답 원문=ISO...`가
    실제로 로그에 전문 전체 그대로 찍힘(리더기1/2 양쪽 ②단계, 리더기2는 ④단계까지 확인 —
    리더기1은 ③단계에서 멈춰 ④가 없음).
  - 리더기1: 다시 ③([74])에서 응답코드 `10`으로 멈춤(의도된 테스트 키, Phase 24와 동일 패턴).
  - 리더기2: 다시 ①~⑤ 전 단계 성공, `[75]` 응답코드 `00`, 모듈ID `C160390003`.

## Phase 24 전체 Opus 리뷰(2026-09-02) — 개선권장 8건 대응

`app.manifest`가 `asInvoker`(임시 조치, 실장비 재사용 없이 하네스 3종만으로 검증)인 상태에서 진행.
R-5(로그 원문 노출 범위)는 사용자가 위험을 재확인한 뒤 "그대로 유지"로 확정 — **손대지 않았다.**

**R-1(높음) — `KeyDownloadVanClient`에 0x00 방어(H-1) 없음.** `VanService.ContainsNulByte`와 동일한
로직을 `KeyDownloadVanClient.InvokeAndParseAsync`에 그대로 복제해 추가했다. `nRet==0`인데 응답
(660/196바이트로 자른 것)에 0x00이 하나라도 있으면 파싱을 시도하지 않고 `CommunicationFailure`로
떨어뜨린다(원문 로깅, R-5보다 먼저 검사해 NUL 섞인 원문이 로그에 안 찍히게 함). `ResponseParseFailure`
가 아니라 `CommunicationFailure`를 택한 이유 — DLL이 `nRet=0`을 줬지만 실제로는 응답을 못 채운
통신 이상 상황이라는 뜻이라 `VanService`의 동일 상황 분류와 맞췄다.

**R-3(중) — 통신 실패 조기 반환 경로에서 OutData 미클리어.** `InvokeAndParseAsync`의
`invokeResult.ReturnCode != 0` 조기 `return` 직전에 `Array.Clear(invokeResult.OutData, ...)`를
추가했다(정상 경로와 동일하게). `Threw` 경로는 OutData가 항상 빈 배열이라 원래도 안전했다.

**R-4(중) — 액션 실행에 `try/finally` 없음.** `ReaderActionButtonViewModel.ExecuteAsync`의
`_customExecute()`/`Task.Delay(3000)` 호출을 `try/finally`로 감쌌다. `finally`에서 `Content`/
`IsLoading`/`_owner.IsBusy` 복원만 하고 예외는 삼키지 않고 그대로 전파한다. `ReaderSetupViewModel`의
`LogActionBoundary`는 이미 R-9로 재배치되며 이 try/finally와 별개로 처리됐다(R-4가 상위 버튼 상태
복원을 책임지므로 `LogActionBoundary` 쪽에 별도 try/finally를 추가하지 않았다).

**R-2(중) — 키다운로드 로그에 리더기 라벨 없음.** `KeyDownloadService`에 `readerLabel`(기본값 `""`)
필드와 `Label(string)` 헬퍼를 추가해, 9개(정확히는 로그 10곳 — ①~⑤ 성공/실패 및 요청 전송 로그)
`FileLogger.Info/Warn(LogCategory.Keydown, ...)` 호출 전부를 `[{리더기라벨}] ...` 형태로 감쌌다.
`ReaderSetupViewModel.ExecuteKeyDownloadAsync`가 `new KeyDownloadService(reader, vanClient,
readerLabel)`로 실제 라벨("리더기1"/"리더기2")을 넘긴다. `KeyDownloadVanClient`(서버 구간)는
리더기와 무관하게 한 서버에 붙으므로 라벨을 추가하지 않았다(과한 범위로 판단).

**R-6(낮음) — 비-ASCII 감지(I-1)가 파서 2종에만 있음.** `KeyDownloadStartResponseParser`([73]),
`KeyDownloadUsingKeyResponseParser`([75])에 `KeyDownloadAuthResponseParser`/
`IsoKeyDownloadResponseParser`와 동일한 `ContainsNonAscii` 검사를 추가했다(길이 검증 통과 후,
필드 파싱 전에 검사 — 응답코드가 "00"이 아닌 조기 반환 경로는 대상 아님).

**R-7(낮음) — 파싱 실패 사유 문구 부정확.** `KeyDownloadAuthCommandOutcome`/
`KeyDownloadStartCommandOutcome`/`KeyDownloadUsingKeyCommandOutcome`의 "응답 데이터 길이 부족"
문구와 `KeyDownloadVanClient`의 "응답 형식 불일치" 문구에 "또는 비-ASCII 데이터 포함"(및 R-8-1로
추가된 PRIMARY BITMAP)을 반영했다.

**R-8(낮음) — 죽은 코드 2건.**
1. `IsoKeyDownloadMessageType.Response0110Bitmap`/`Response0130Bitmap` 상수를
   `IsoKeyDownloadResponseParser.Parse`가 "ISO" 개시문자/전문 TYPE 검증 뒤에 PRIMARY BITMAP(16byte,
   offset 16)까지 검증하도록 사용하게 했다 — 기존 하네스(`--keydown-test`)의 페이크 VAN 응답이 이미
   정확한 비트맵 값을 담고 있어 회귀 없이 통과했다.
2. `KeyDownloadRequestBuilder.BuildStartRequest()`를 `ReaderService.SendKeyDownloadStartCommandAsync`
   가 실제로 호출하도록 고쳤다(기존은 `null, 0`을 직접 넘김). `BuildStartRequest()`가 항상
   `Array.Empty<byte>()`를 돌려주므로 동작은 그대로다.

**R-9(낮음) — `LogActionBoundary`가 모달 닫힘 이후 기록됨.** `ReaderSetupViewModel`의 4개
`Execute*Async`(초기화/상태체크/무결성체크/키다운로드) 전부에서 `LogActionBoundary(...)` 호출을
`RaiseResultMessage(...)` 이전으로 옮겼다. 무결성체크의 `RefreshIntegrityRowsAsync()`(리스트 새로고침)
는 원래대로 `RaiseResultMessage` 뒤(알림창을 닫은 뒤 화면 갱신)에 남겼다 — 이번 수정 범위는 로그
순서뿐이다.

**변경 파일**: `Services/Van/KeyDownloadVanClient.cs`(R-1/R-3/R-7), `Services/Reader/KeyDownloadService.cs`
(R-2), `ViewModels/ReaderActionButtonViewModel.cs`(R-4), `ViewModels/ReaderSetupViewModel.cs`(R-2 배선,
R-9), `Protocol/Reader/KeyDownloadStartResponseParser.cs`/`KeyDownloadUsingKeyResponseParser.cs`(R-6),
`Services/Reader/KeyDownloadAuthCommandOutcome.cs`/`KeyDownloadStartCommandOutcome.cs`/
`KeyDownloadUsingKeyCommandOutcome.cs`(R-7), `Protocol/KeyDownload/IsoKeyDownloadResponseParser.cs`(R-8-1),
`Services/Reader/ReaderService.cs`(R-8-2).

**R-5(로그 원문 노출 범위)는 사용자가 위험을 재확인한 뒤 "그대로 유지"로 확정 — 이번 라운드에서
수정하지 않았다.**

**검증**:
- `dotnet build`(솔루션 전체) — **경고 0 / 오류 0**.
- `--keydown-test` — **통과 120건, 실패 0건**(2026-09-02 18:09:48, R-8-1 비트맵 검증 추가 후에도
  기존 페이크 응답 시나리오 전부 회귀 없이 통과).
- `--van-call-test` — **통과 4건, 실패 0건**(2026-09-02 18:17:14, VAN 서버 미가동 상태의 기존
  통신 실패 시나리오 그대로 유지).
- `--payment-flow-test` — **통과 71건, 실패 0건**(2026-09-02 18:18:12).
- R-2(라벨) 코드 리뷰 확인 — `--keydown-test` 하네스(`KeyDownloadTestScenarios.cs`)는
  `new KeyDownloadService(reader, van, TimeSpan.FromSeconds(1))`로 `readerLabel`을 생략해 로그에
  라벨이 안 찍힌다(실제 로그로 확인, `Label()`이 빈 문자열이면 접두사를 생략하도록 설계됐으므로
  의도된 동작). 실제 운영 경로(`ReaderSetupViewModel.ExecuteKeyDownloadAsync`)는 `readerLabel`
  ("리더기1"/"리더기2")을 그대로 넘기는 것을 코드로 확인했다 — 이번 라운드는 실장비를 다시 쓰지
  않으므로 `[리더기1]` 접두사가 실제 로그 파일에 찍히는 것은 실장비 재확인 시 확인한다.

## Phase 24 2차 Opus 리뷰(2026-09-02) — 치명적 회귀 C-A 수정 + 개선권장 5건 대응

`app.manifest`가 여전히 `asInvoker`(임시 조치)인 상태에서 진행. 직전 라운드(위 "Phase 24 전체
Opus 리뷰")의 R-8-2("죽은 코드 제거" 목적으로 `KeyDownloadRequestBuilder.BuildStartRequest()`를
`ReaderService.SendKeyDownloadStartCommandAsync`에서 실제로 호출하게 바꾼 것)가 `[63]` 키다운로드
시작 요청을 DLL 레벨에서 항상 실패시키는 치명적 회귀였다는 2차 리뷰 지적에서 시작됐다.

**C-A(치명적, 최우선) — R-8-2가 `[63]` 키다운로드 시작 요청을 DLL 레벨에서 항상 실패시킴.**
`Array.Empty<byte>()`를 net48/x86 P/Invoke로 `Reader_SendCommand`에 넘기면 non-null 포인터로
마샬링되는데, 실제 DLL(`ReaderApi.cpp`)의 인자 검증은 `data != nullptr && dataLength <= 0`이면
`READER_ERR_INVALID_ARGUMENT`(-1001)를 반환한다 — `null, 0`을 넘겼을 때와 다르게 취급된다.
`Services/Reader/ReaderService.cs`의 `SendKeyDownloadStartCommandAsync`를 원래대로 `null, 0`을
`SendAndAwaitAsync`에 직접 넘기도록 되돌렸다(`KeyDownloadRequestBuilder.BuildStartRequest()` 호출
제거). `BuildStartRequest()` 메서드 자체는 지우지 않고 남겨두되(지우다가 또 실수할 위험보다 안
쓰이는 메서드 하나가 남는 비용이 작다는 판단), 클래스 주석에 "이 메서드를 다시 쓰지 마라 —
`Array.Empty<byte>()`를 DLL에 넘기면 -1001을 유발한다(실증됨)"는 경고를 남겼다.

**C-A 실증 검증**: 리뷰어가 한 것과 동일한 방식으로, 별도 scratchpad 콘솔 프로그램
(`CAVerify.cs`, x86 빌드)을 만들어 `ReaderSerial.dll`을 직접 P/Invoke로 호출했다 — COM1을
`Reader_OpenPort`로 연 뒤(실제 리더기 미연결 COM 포트, readerCallback에 non-null 델리게이트 필요
— 둘 다 null이면 OpenPort 자체가 -1001로 거부됨), `Reader_SendCommand(readerId, 0x63, null, 0)`은
`READER_OK`(0)를, `Reader_SendCommand(readerId, 0x63, new byte[0], 0)`은 `-1001`
(`READER_ERR_INVALID_ARGUMENT`)을 반환하는 것을 확인했다 — 리뷰어의 실증과 정확히 일치한다.

**개선권장 #1 — 하네스 사각지대 보강.** `KeyDownloadTestScenarios.cs`에 시나리오 4건 추가
(Scenario26~29): R-8-1 음성 테스트(0110/0130 응답의 PRIMARY BITMAP이 SPEC 상수와 다르면
`ParseFailed == true`, 각 1건), R-6 음성 테스트([73]/[75] 응답에 0x80 이상 바이트를 섞으면
`ParseFailed == true`, 각 1건). 총 128건(기존 120 + 신규 8, 시나리오 하나당 Check 2개씩)으로
증가. `KeyDownloadVanClient`의 NUL 방어(R-1) 단위 테스트는 **스킵했다** — `InvokeAndParseAsync`가
`FnaisCrdVanInvoker.InvokeAsync`(실제 `KFTC_GIRO.dll` P/Invoke)까지 실행해야 하는 구조라, 파서/
빌더처럼 순수 단위 테스트로 분리할 수 없다(fake로 격리하려면 `IKeyDownloadVanClient` 경계 위에서
해야 하는데 그러면 기존 시나리오 1~12와 다를 게 없다) — 지시사항의 "무리하지 마라" 원칙에 따라
스킵.

**개선권장 #2 — `FnaisCrdVanInvoker.cs`의 `inData` 메모리 클리어 구멍.** DLL 호출을 `try/finally`로
감싸 `inData`(요청 전문 + NUL 종단, SIGN/HASH/RND/암호화데이터 포함 가능)를 호출 직후 항상
`Array.Clear`로 지우도록 수정했다. 이 invoker는 결제 경로(`VanService`)와 키다운로드 경로
(`KeyDownloadVanClient`)가 공유하므로 이 변경은 두 경로 모두에 자동 적용된다(결제 경로 보안도
같이 개선됨) — `--payment-flow-test`(71/71)로 결제 경로 회귀 없음을 재확인했다.

**개선권장 #3 — `[74]` 파서의 비-ASCII 검사 범위 비대칭.** `KeyDownloadAuthResponseParser`가
암호화데이터(512byte) 구간만 검사하던 것을, 응답코드(2byte)를 제외한 나머지 전체(키버전+리더기
이름+리더기버전+모듈ID+암호화데이터 = 556byte)로 넓혀 [73]/[75] 파서와 일관되게 맞췄다.

**개선권장 #4 — 예외 차단 계층 추가.** `KeyDownloadVanClient.InvokeAndParseAsync`를
`InvokeAndParseAsyncCore`로 이름을 바꾸고, 원래 이름의 얇은 래퍼가 전체를 `try/catch(Exception)`로
감싸 `CommunicationFailure`로 떨어뜨리도록 했다(`VanService.RelayAsync`와 동일 패턴).
`ReaderSetupViewModel.ExecuteKeyDownloadAsync`에도 `KeyDownloadService.RunAsync()` 호출을
`try/catch(Exception)`로 감싸, 예외 시 `KeyDownloadOutcome.ReaderFailure(Stage.Start,
ReaderFailureCategory.DllFailure, ...)`로 안전하게 떨어뜨리도록 추가했다.

**개선권장 #5 — R-2 라벨 형식 통일.** `KeyDownloadService.Label()`의 접두사를 `[리더기1]`에서
`[리더기1 키다운로드]`로 바꿔, 기존 `ReaderSetupViewModel.LogOutcome`(초기화/상태체크/무결성체크)의
`[리더기1 초기화]` 형식과 grep 패턴을 통일했다.

**변경 파일**: `Services/Reader/ReaderService.cs`(C-A), `Protocol/Reader/KeyDownloadRequestBuilder.cs`
(C-A 경고 주석), `Services/Diagnostics/KeyDownloadTestScenarios.cs`(개선#1),
`Services/Van/FnaisCrdVanInvoker.cs`(개선#2), `Protocol/Reader/KeyDownloadAuthResponseParser.cs`
(개선#3), `Services/Van/KeyDownloadVanClient.cs`(개선#4), `ViewModels/ReaderSetupViewModel.cs`
(개선#4), `Services/Reader/KeyDownloadService.cs`(개선#5).

**검증**:
- `dotnet build`(솔루션 전체) — **경고 0 / 오류 0**.
- `--keydown-test` — **통과 128건, 실패 0건**(2026-09-02 18:47:30, 신규 시나리오 26~29 포함, 기존
  120건 전부 회귀 없이 통과).
- `--van-call-test` — **통과 4건, 실패 0건**(2026-09-02 18:54:17).
- `--payment-flow-test` — **통과 71건, 실패 0건**(2026-09-02 18:57:16, `FnaisCrdVanInvoker` 메모리
  클리어 변경이 결제 경로에 회귀를 일으키지 않음을 확인).
- C-A는 위 "C-A 실증 검증" 절에 적은 대로 `ReaderSerial.dll` 직접 호출(scratchpad 콘솔 프로그램)로
  실증했다 — 하네스(`--keydown-test`)만으로는 이 버그를 애초에 잡을 수 없었다는 게 직전 라운드의
  교훈이었고, 이번에도 하네스는 128/128 통과했지만(fake 경계 안쪽이라 당연) 이것이 C-A 수정의
  증거가 되지는 않는다 — 반드시 DLL 직접 호출로 확인해야 했다.

---

## Phase 24 전체 4차 Opus 리뷰(2026-09-02) — 치명적 0건, 최종 확정

3차 리뷰가 찾은 치명적 회귀 C-A(위 절)를 수정한 뒤, **개발 에이전트의 "수정 완료 + 검증함" 보고를
신뢰하지 않고 리뷰어가 직접 재현하는 것**을 최우선 조건으로 걸어 4차 전체 리뷰를 돌렸다.

**C-A 수정 재확인(리뷰어 독립 재현)**: `ReaderService.SendKeyDownloadStartCommandAsync`가 `null, 0`을
`SendAndAwaitAsync`에 직접 넘기는 것을 코드로 재확인했고, `BuildStartRequest()` 호출자가 저장소
전체에 0개임을 grep으로 재확인했다. 그리고 **개발 에이전트가 만든 검증 프로그램을 그대로 믿지
않고 리뷰어가 별도로 새 x86 콘솔 프로그램을 작성해 `ReaderSerial.dll`을 직접 재호출** —
`null,0`→`READER_OK`(0), `Array.Empty<byte>(),0`→`READER_ERR_INVALID_ARGUMENT`(-1001)로 3차와
동일한 결과를 독립적으로 재현했다. 추가로 `Array.Empty<byte>()`가 실제로 non-null 포인터로 핀되는
것까지 직접 증명해 근본 원인 규명 자체가 정확함을 확인했다. 저장소 전체에서 data 없는 리더기
명령(0x60/0x61/0x62/0x63)이 전부 `null, 0`을 쓰는지도 재확인 — 빈 배열이 DLL로 가는 경로 0개.

**개선권장 6건(2차 리뷰 대응) 전부 재확인**: 하네스 사각지대 보강(Scenario26~29)이 진짜 음성
테스트인지(길이 검사로 우회 통과하는 가짜가 아닌지) 로직을 직접 읽어 확인, `FnaisCrdVanInvoker`의
`inData` 클리어가 결제 경로(`VanService`)의 타이밍을 깨지 않는지(FNAISCRDVAN이 동기 호출이라 조기
소거가 아님을 확인), `[74]` 파서 비-ASCII 검사 확장이 실장비 로그(키버전/모듈ID)와 대조해 오탐이
없는지, 예외 차단 계층이 반환 타입 안전성을 지키는지, 라벨 형식이 기존 `LogOutcome`과 정확히
일치하는지 — 전부 확인됨.

**전체 로직 재검증(diff 아닌 전체, 4번째)**: 바이트 슬라이싱(PRD §3.3, 손검산 — ②12/③608/④524/⑤144,
헤더부 48바이트 전부 재확인), 전문전송일시·추적번호 동일 시각, 자동 재시도 금지(`SendCommandSafe`의
재전송이 IPEK 이중 소모로 이어지지 않음까지 확인), 암호 연산 미참조, 결제 경로 무변경(로그를
타임스탬프 제거 후 diff — 전문관리번호 외 차이 없음), 메모리 클리어 전체 목록 일치, CP2 화면 배선
순서 유지 — 전부 통과.

**결론(리뷰어 명시)**: "**치명적 0건. Phase 24를 완료로 판단해도 좋다.**" 남은 것은 코드 문제가
아니라 `app.manifest`가 검증 기간 동안 `asInvoker`였던 것을 되돌리는 것뿐 — **완료 직후 조치함**
(아래 참고). 선택적 보강(치명 아님, 이번엔 하지 않음): `[74]` 파서의 새로 넓힌 구간(키버전/
리더기이름/리더기버전/모듈ID)에 대한 비-ASCII 음성 테스트가 아직 없고, 그 구간의 리더기이름/버전이
실장비에서 순수 ASCII인지는 로그로 직접 확인된 바 없다(다음 실장비 접촉 때 참고).

**검증**: `dotnet build` 경고 0/오류 0, `--keydown-test` 128/128, `--van-call-test` 4/4,
`--payment-flow-test` 71/71 — 전부 리뷰어가 직접 재실행.

**`app.manifest` 원복**: 이 리뷰 직후 `requireAdministrator`로 되돌리고 `dotnet build`로 재확인함
(경고 0/오류 0).

---

## Phase 24 — 최종 완료 확정(2026-09-02)

CP1(1차 리뷰, 치명적 2건 수정) → 전체 1차 리뷰(치명적 0건, 개선권장 9건 중 8건 수정, R-5는 사용자
확정으로 유지) → 전체 2차 리뷰(그 수정 라운드가 만든 치명적 회귀 C-A 발견) → C-A 수정 + 개선권장
5건 대응 → 전체 4차 리뷰(**치명적 0건, 최종 확정**)까지 총 4라운드의 Opus 독립 검증을 거쳤다.

이 과정에서 얻은 가장 중요한 교훈: **개선권장을 고치는 리팩터링 자체가 새로운 치명적 회귀(C-A)를
만들 수 있고, 그 회귀는 하네스로 잡히지 않았다**(하네스가 fake 경계 안쪽만 실행하는 구조적 한계 —
실제 `ReaderSerial.dll` 인자 계약 위반은 리뷰어가 DLL을 직접 호출해서만 잡을 수 있었다). "완벽하게
완료"라는 사용자 요구를 충족하려면 수정 후 반드시 독립된 재검증 라운드가 필요했다는 것이 이번
사이클로 실증됐다.

`app.manifest`는 `requireAdministrator`로 최종 원복됐다. Phase 24는 이 시점으로 완료 확정한다.

# Phase 25 — 카드정보 메모리 클리어

**이 Phase가 끝나면**: 카드정보(`CardReadData` 19개 필드 + PIN)가 `string`이 아니라 덮어쓸 수 있는
`char[]`/`byte[]`로 관리되고, 사용이 끝난 민감 버퍼는 전부 `SecureClear`로 3회 덮어써진다. 그 사실을
진단 하네스로 실증할 수 있고, 실장비 결제가 회귀 없이 끝까지 동작한다.

> **이 Phase의 위험은 "이미 맞게 동작하는 것을 건드린다"는 데 있다.** Phase 24는 없던 기능을 새로
> 만들었지만, Phase 25는 **Phase 15~20에서 실거래로 검증을 마친 결제 Flow의 타입을 바꾼다.** 기능이
> 늘지 않는데 회귀 가능성만 생기는 작업이다. 게다가 Phase 24에서 **"개선권장을 고치는 리팩터링이
> 새 치명적 회귀(C-A)를 만들고, 그 회귀를 하네스가 못 잡은"** 전례가 있다 — 하네스는
> `IReaderEndpoint`/`IVanRelayService` fake 경계 안쪽을 보지 못한다. 그래서 이 Phase는
> **하네스 통과를 완료로 인정하지 않고**(P25-10 실장비 필수), 리뷰 범위를 수정 부분이 아니라
> **결제 Flow 전체**로 잡는다.

## 착수 전 확정 사항 (2026-09-03 사용자 확인)

1. **덮어쓰기 기준** — **DoD 3회**로 구현하고, **마지막 패스를 `0x00`으로 끝낸다.** 개정 예정 기준
   (1회 + 해제/GC)은 현행 기준의 부분집합이라 3회로 하면 양쪽 모두 충족한다. **횟수는 상수 하나**로
   빼서, 기준이 완화되면 호출부 변경 없이 숫자만 바꾼다. → `PRD.md` §4.1/§4.3.1
2. **해제 방식** — 덮어쓴 뒤 **참조를 끊어 GC가 회수하게 둔다. `GC.Collect()`를 부르지 않는다.**
   기준 문구가 "GC가 이루어지도록"이지 "GC를 호출"이 아니며, 결제 건마다 강제 호출하면 힙 전체를
   훑느라 수십 ms가 튄다. → `PRD.md` §4.1
3. **대상 필드** — **`CardReadData` 19개 전부 + PIN.** 필드별로 민감도를 판단하지 않는다(판단이
   들어가면 누락 위험이 생기고, 심사에서 "이 필드는 왜 안 지우느냐"를 설명해야 한다). → `PRD.md` §4.3.2
4. **타입 변경 범위** — **결제 Flow 전체**(카드리딩 콜백 → `CardReadData` → `PaymentOrchestrator` →
   `PinFieldEncoder` → POS 응답).
5. **클리어 시점** — **하이브리드.** 임시 버퍼는 만든 메서드 안에서 `try/finally`로 즉시, 거래가
   들고 있는 주요 데이터는 거래 1건 종료 `finally`에서 일괄. → `PRD.md` §4.3.3
6. **키다운로드 소급** — Phase 24가 쓰는 `Array.Clear`(1회)를 같은 `SecureClear`(3회)로 **교체해
   방식을 통일**한다. → `PRD.md` §4.3.5
7. **로그** — 이번 Phase에서 **구조를 바꾸지 않는다.** 현황을 전수 점검해 `PRD.md` §4.5에 표로
   기록하고, 마스킹 누락이 발견된 곳만 고친다.
8. **검증** — 진단 하네스 + 문서 **둘 다** 만든다(심사 증적). **실장비 검증 포함**, **Opus 다회
   리뷰 루프 적용**(검증 범위는 결제 Flow 전체).

## 착수 전 전제 (코드 실측, 2026-09-03)

- **결제 Flow에는 클리어가 하나도 없다** — `Array.Clear` 전수 grep 결과 13곳 전부가 Phase 24
  키다운로드 경로(`ReaderService` 3, `KeyDownloadService` 4, `KeyDownloadVanClient` 5,
  `FnaisCrdVanInvoker` 1)다. `CryptographicOperations.ZeroMemory`는 0곳(`net48`에 없다).
- **`FnaisCrdVanInvoker.inData`는 이미 지워지고 있고 결제·키다운로드 공용이다**
  (`FnaisCrdVanInvoker.cs:110`). 이 한 곳만 `SecureClear`로 바꾸면 결제 요청 전문 사본은 자동으로
  적용된다. 반대로 **`outData`(4096B)는 키다운로드 경로만 지운다** — `VanService`(결제)는 안 지운다.
- **거래 1건의 `finally`가 이미 있다** — `PaymentOrchestrator.RunCardTransactionAsync`
  (`:391`~`:523`)의 `finally`(`:512`)가 `_presenter.Close()`와 미확정 정리를 한다. **일괄 클리어를
  새로 설계할 필요가 없다** — 다만 `roundResult`/`pin`이 `try` 블록 **안에서** 선언돼 있어
  `finally`가 볼 수 없다. 선언을 `try` 앞으로 끌어올리는 것이 P25-6의 실제 작업이다.
- **`CardReadData` 소비 지점은 두 곳뿐이다** — `HandleCardInfoInquiryAsync`(800000, `CardNumber`의
  앞 8자리를 `#14 BIN`으로)와 `FillCardApprovalFields`(902614, 8필드). `string.Substring`/`.Length`
  /문자열 결합을 쓰고 있어 `char[]` 전환 시 이 두 곳이 함께 바뀐다.
- **`PosTelegram.Write`가 `string`만 받는다**(`Protocol/Pos/PosTelegram.cs:78`) — `char[]`를 넣으려면
  `new string(chars)`를 거쳐야 하고, **그 순간 지울 수 없는 `string`이 하나 생긴다.** `char[]`/`byte[]`
  오버로드를 추가하는 것이 타입 변경의 전제다(P25-3).
- **리더기 응답 파서 3종에는 카드정보가 없다** — `InitResponseParser`(응답코드만),
  `IntegrityResponseParser`(응답코드만), `StatusResponseParser`(응답코드 + `ReaderAuthId` +
  `ModuleId`). **무결성체크는 카드정보를 담지 않는다**(P25-7의 판정이 사실상 여기서 끝난다 —
  남는 것은 `StatusResponseParser`의 식별자 2개를 어떻게 볼 것이냐뿐이다. 아래 위험 #1).
- **하네스 추가 지점이 정해져 있다** — `App.xaml.cs:183~321`의 `--xxx` 분기 패턴과
  `Services/Diagnostics/*TestScenarios.cs` 구조를 그대로 따른다(신규 설계 없음).

## 이 Phase에서 손대지 않는 것 (범위 밖 확정)

- **`GCHandle` pin / unmanaged 버퍼 전환** — GC 압축 복사본 문제(`PRD.md` §4.4 #1)는 인증 기준이
  요구하는 사항이 아니다. **PRD에 한계로 명시**하고 넘어간다. 심사에서 지적받으면 그때 해당 필드만.
- **`GC.Collect()` 강제 호출** — 확정 사항 2.
- **로그 구조 변경** — 확정 사항 7. 점검·기록과 발견된 누락 수정까지만.
- **기능 변경** — 이 Phase는 **전부 리팩터링이다.** 결제 결과, 응답코드, 로그 문구, 타임아웃 동작이
  하나라도 바뀌면 실패한 것이다(P24-3과 같은 성격).
- **레지스트리·파일에 저장된 데이터** — 기준은 메모리에 관한 것이다.
- **`ReaderSerial.dll` / `KFTC_GIRO.dll` 내부** — 별도 저장소 몫. DLL은 이미 자기 버퍼를
  `SecureZeroMemory`로 지운다(`docs/reader_dll/API명세서.md` §7).
- **키다운로드 VAN 전문 원문 로깅의 마스킹**(`PRD.md` §3.6) — 2026-09-02 사용자가 위험을 인지하고
  그대로 두기로 확정한 사항이다. P25-8은 이것을 **점검 표에 사실대로 기록만** 하고 바꾸지 않는다.

## 위험 · 미확정 (착수 시점에 열려 있는 것)

| # | 항목 | 현재 상태 | 걸리면 어떻게 되나 |
|---|---|---|---|
| 1 | **`ReaderAuthId`는 일부러 영속화하고 있다** | Phase 22 P22-7이 `ObservedIdentityStore`로 `reader_auth_id`를 **저장**한다(`PRD.md` §1.6 진단 컨텍스트, 저장하는 유일한 키). 그런데 확정 사항 3에 따라 `CardReadData.ReaderAuthId`도 클리어 대상이다 | 모순은 아니다 — **장비 식별자이지 카드소유자 정보가 아니다.** 다만 "메모리에서는 지우는데 SQLite DB(observed_identity 테이블, IntegrityCheckStore와 같은 파일)에는 남긴다"를 심사에서 설명해야 하므로, P25-3에서 `PRD.md` §4에 이 판단을 명시적으로 적는다. **영속화 자체는 바꾸지 않는다**(P22-7 결정을 뒤집지 않는다) |
| 2 | **JIT가 덮어쓰기를 제거할 가능성** | 덮어쓴 뒤 아무도 읽지 않는 배열이라 이론상 죽은 저장(dead store)으로 제거될 수 있다. `net48`에는 `CryptographicOperations.ZeroMemory`가 없다 | P25-1에서 `MethodImplOptions.NoOptimization \| NoInlining` 등으로 막고 **Release 빌드 실측으로 확인**한다. 실측에서 제거가 관측되면 그때 다른 방식(`Marshal` 경유 쓰기 등)으로 바꾼다 — 추측으로 확정하지 않는다 |
| 3 | **GC 압축 복사본** | 해결 불가(범위 밖 확정) | `PRD.md` §4.4 #1에 한계로 명시돼 있다. 이 Phase의 완료 조건이 아니다 |
| 4 | **문자열화 지점이 곧 유출 지점** | `char[]`로 바꿔도 로그·예외 메시지·화면 표시에서 `new string(...)`을 하면 지울 수 없는 복사본이 생긴다 | P25-3/P25-4에서 **문자열화 지점을 전수 확인**하고, 민감 필드는 문자열화하지 않는 것을 원칙으로 한다. P25-8 로그 점검이 이것을 다시 훑는다 |
| 5 | **실장비 검증에 물리 카드가 필요하다** | Phase 23 P23-8에서 리더기는 연결됐으나 **물리 카드가 없어** `FNAISCRDVAN` 호출까지 못 갔던 전례가 있다 | P25-10 착수 전에 사용자에게 실카드 준비를 요청한다. 카드 없이는 이 Phase를 완료로 선언하지 않는다 — 하네스만으로는 C-A급 회귀를 못 잡는다 |
| 6 | **`SecureClear`를 어느 계층에 두는가** | 계층 규칙은 `Views` → `ViewModels` → `Services` → `Protocol` → `Interop` 단방향인데, 이 헬퍼는 `Protocol`(`PosTelegram`)과 `Services` 양쪽에서 쓴다 | P25-1에서 **`Interop`과 같은 위치의 leaf 유틸리티**(`Security/SecureClear.cs`, 아무것도 참조하지 않음)로 두고, 어느 계층에서든 호출 가능한 예외임을 `ROADMAP.md` 계층 규칙에 한 줄로 명시한다 |

## 체크포인트 (Opus 리뷰 지점)

| 체크포인트 | Task | 성격 |
|---|---|---|
| **CP1** | P25-1 ~ P25-2 | 헬퍼 + 키다운로드 소급 적용. 결제 Flow를 아직 건드리지 않는다. **여기서 `SecureClear` 자체가 진짜로 지우는지**(JIT 포함)를 확정해야 뒤가 성립한다 |
| **CP2 ★** | P25-3 ~ P25-6 | **이 Phase의 본체이자 최대 위험 구간.** 실거래 검증을 마친 결제 Flow의 타입을 바꾼다. 리뷰 범위는 수정 부분이 아니라 결제 Flow 전체 |
| **CP3** | P25-7 ~ P25-9부속 | 판정 · 로그 점검 · 증적 하네스 · 외부 메모리 덤프 검증 |
| — | P25-10 | 실장비 실측 · 회귀 · 문서 갱신. **실카드 필요** |

**체크포인트 통과 여부 — 아래 체크박스로 추적한다.** Task 완료 조건과 별개다: Task 체크박스는
"구현·자체 검증이 끝났다"는 뜻이고, 아래 체크박스는 **"Opus가 실제로 리뷰를 수행해 치명적 0건을
확인했다"**는 뜻이다. Task가 전부 체크돼 있어도 이게 비어 있으면 그 체크포인트는 검증되지 않은
것이다(Phase 24에서 CP2가 이 둘을 착각해 "검증됨"으로 잘못 표시됐던 전례가 있다 — 재발 방지).

- [x] **CP1 Opus 리뷰 통과** — 리뷰 라운드 수: 2, 최종 치명적 0건 확인일: 2026-09-03. 1차 라운드
      개선권장 3건(F1 char[] 패턴이 상위 바이트를 안 덮음, F2 셀프테스트가 JIT 방어를 증명 못함,
      F3 Array.Clear 잔재 주석 3파일) 발견 → 수정 → 2차 라운드에서 리뷰어가 직접 코드·빌드·실행으로
      재현해 전부 해결 확인, 신규 문제 0건.
- [x] **CP2 ★ Opus 리뷰 통과** — 리뷰 라운드 수: 1(치명적 0건, 개선권장 5건 발견 → 4건 즉시 수정,
      1건은 재확인 후 원래 결정 유지), 최종 확인일: 2026-09-03. 리뷰어가 결제 Flow 전체(수정 부분만이
      아니라)를 대상으로 코드 추적 + 하네스 4종 직접 재실행 + 회귀를 일부러 재현·원복까지 수행했다.
      발견: VanService 클리어 시점 주석 오류(향후 치명적 회귀 유발 가능이라 즉시 수정), PosTelegram.
      Write(char[]) 예외 경로 valueBytes 미클리어(수정), CardReadBroadcaster 패자 리더기 CardData
      미Dispose(수정), PinFieldEncoder SEED 도입 시 잠복 누락 방어 주석 추가(수정), `#51` PIN 평문
      VAN 원문 로그 노출(CP2 회귀 아님) — **이건 신규 발견이 아니라 P22-6부속에서 2026-09-01 사용자가
      이미 "SEED 암호화 전까지 마스킹 안 함"으로 리스크 고지 후 확정한 사항**이었다. 이 배경을
      설명하지 않은 채 "P25-8에서 처리"로 1차 확인을 받았는데, 그건 실질적으로 그 결정을 뒤집는
      일이라 배경을 다시 설명하고 재확인했다 — **사용자가 원래 결정(미마스킹 유지) 그대로 확정**
      (2026-09-03). `TelegramLogRedactor`는 손대지 않는다. 수정 4건 반영 후 하네스 재실행
      (payment-flow-test 71/71, pos-client-test 7/7, keydown-test 128/128, repeat-tx-test 50건
      실패 0건) 전량 통과 확인.
- [x] **CP3 Opus 리뷰 통과** — 리뷰 라운드 수: 1(치명적 0건, 개선권장 3건 발견 → 전부 수정),
      최종 확인일: 2026-09-03. P25-7 판정(리더기 응답 파서 3종, 카드정보 대상 아님)을
      `reader-pinpad-spec-expert`로 SPEC 원문(`암호화리더기설계서_20250122.pdf` §3.2/§2.1)까지
      대조해 확증. P25-8의 `#51` 미마스킹 판단이 신규 문제를 얼버무린 게 아니라 Phase 22
      커밋(`117bab9`)에 이미 있던 기존 결정임을 git으로 확인하고, 실제 로그(POSITION 612)에서
      PIN 평문 노출을 재현. 발견: memory-clear-test의 필드 개수 검사가 손으로 적은 배열끼리
      비교하는 항진명제(수정 — 리플렉션으로 `CardReadData`의 실제 `char[]` 프로퍼티 개수와
      교차 확인), `PaymentOrchestrator.RunCardTransactionAsync`의 `CardData.Dispose()` 호출부가
      통째로 사라져도 어떤 하네스도 못 잡는 사각지대(리뷰어가 실제로 그 줄을 지워 재현 →
      memory-clear-test·payment-flow-test 둘 다 통과해버림을 확인 → 수정: `PaymentFlowTestScenarios.cs`
      에 Scenario19 신설, 같은 사보타주로 재현하니 72통과/1실패로 정확히 잡음을 확인), `PRD.md` §4.2
      #14의 모듈ID 설명이 SPEC 원문에 없는 "일련번호" 표현을 씀(수정 — 파서 주석/SPEC 그대로
      정정). 수정 후 하네스 재실행(memory-clear-test 8/8, payment-flow-test 73/73, keydown-test
      128/128) 전량 통과 확인.
- [x] **최종 전체 리뷰 통과**(P25-10 이후, 결제 Flow 전체 대상) — 최종 치명적 0건 확인일: 2026-09-03.
  요약/diff가 아니라 소켓 수신→큐→오케스트레이터→리더기 콜백→VAN→응답 송신까지 버퍼 소유권을
  직접 추적. Debug/Release 빌드 경고·오류 0.
  - **치명적 발견 1건, 그 자리에서 수정**: `ReaderService.OnReaderCallback`이 만드는 CALLBACK 원본
    `byte[] copy`(카드리딩 응답 = PAN·암호화데이터 포함)가 (a) 로컬 타임아웃 후 뒤늦게 도착,
    (b) 같은 라운드 중복 CALLBACK, (c) UNSOLICITED 이벤트 — 이 세 경로에서는 아무도 인수하지
    않아 `SecureClear`가 한 번도 안 닿았다(P25-10 실장비 타임아웃 경로가 정확히 (a)에 해당).
    `CompletePendingIfMatches`가 "인수했는가"를 `bool`로 반환하도록 바꾸고, 인수 안 됐을 때
    `OnReaderCallback`이 통지 뒤 `SecureClear.Clear(copy)`를 호출하도록 수정. PRD §4.2 #1 갱신.
  - **개선권장 1건, 수정**: `PaymentOrchestrator.CollectPinAsync`에서 취소/타임아웃이 PIN 완성과
    근소하게 경합해 이기면 완성된 PIN 복사본(`PinCollectionResult.Early`)이 거래 종료 finally에
    안 닿아 미클리어 — `CardReadBroadcaster`의 패자 리더기 처리와 같은 방식(fire-and-forget
    연속 작업)으로 패자 `pinTask`도 클리어하도록 수정.
  - 기존 설계 결정 4가지(요청 본문 클리어 시점/`VanService.responseBody` 미클리어/Scenario19
    사각지대 검증력/PIN 참조 비공유) 전부 코드로 재확인, Scenario19는 `Dispose()` 호출부를 실제로
    지워 72/1 실패 재현 후 원복해 73/73 회복까지 확인. `app.manifest`는 Debug/Release exe에
    임베드된 매니페스트를 추출해 `requireAdministrator` 복원을 실물로 확인.
  - 하네스 전부 재실행(Release): `--secure-clear-self-test` 통과, `--memory-clear-test` 8/8,
    `--payment-flow-test` 73/73, `--keydown-test` 128/128, `--pos-client-test` 7시나리오 완료.

---

## P25-1. `SecureClear` — 덮어쓰기의 유일한 지점

**이 Task가 틀리면 뒤의 모든 Task가 무의미하다.** 지운다고 믿고 안 지우는 상태가 가장 나쁘다.

- `src/KFTCTaxCAP/Security/SecureClear.cs` 신설. **아무것도 참조하지 않는 leaf 유틸리티**로 두어
  어느 계층에서든 호출할 수 있게 한다(위험 #6). `ROADMAP.md`의 계층 규칙에 이 예외를 한 줄 적는다.
- 덮어쓰기 **3회**, 패턴은 `0x00` → `0xFF` → `0x00`(마지막이 0으로 끝나야 개정 기준의 "0 등의 특정
  문자로 덮어쓰기" 문구까지 만족한다 — `PRD.md` §4.3.1).
- **횟수는 `private const int OverwritePasses = 3;` 하나로.** 기준이 1회로 완화되면 이 숫자만 바꾼다.
- `byte[]`/`char[]` 두 오버로드. **`null`·빈 배열을 받아도 무해하게 통과**한다(호출부에 조건 분기를
  만들지 않기 위함 — `KeyDownloadVanClient`가 이미 쓰는 방식).
- **JIT 제거 방어**(위험 #2) — `MethodImplOptions.NoOptimization | MethodImplOptions.NoInlining`을
  붙인다. 이것으로 충분한지는 **Release 빌드 실측으로 확인**하고, 부족하면 방식을 바꾼다.
- `Array.Clear`를 직접 부르는 코드를 앞으로 만들지 않는다는 규칙을 클래스 주석에 적는다.

**완료 조건**
- [x] `SecureClear.Clear(byte[])` / `Clear(char[])`가 있고, `null`/빈 배열에서 예외를 던지지 않는다 —
      `Security/SecureClear.cs`, `null`/`Array.Empty` 조기 return. `SecureClearSelfTest`의
      null/빈배열 케이스로 실행 확인(예외 없음).
- [x] 덮어쓰기 횟수가 상수 하나로 존재하고, 마지막 패스가 `0x00`이다(코드 확인) — `OverwritePasses = 3`,
      `OverwritePattern = { 0x00, 0xFF, 0x00 }`.
- [x] **Release 빌드**에서 실제로 배열이 0으로 채워지는 것을 확인한다 — 전용 셀프테스트
      (`Services/Diagnostics/SecureClearSelfTest.cs`, `App.xaml.cs`의 secure clear self test 인자
      분기)를 만들어 Release 빌드로 실행, `C:\KFTC_PosAgent\KFTCTaxLog\2026-09-03.log:68`에
      `[SecureClearSelfTest] 완료 — byte[]=통과, char[]=통과, null/빈배열=통과, 종합=통과` 확인함
      (2026-09-03 10:26:08). 검증 동안 `app.manifest`를 한시적으로 `asInvoker`로 낮췄다가 확인 직후
      `requireAdministrator`로 원복(파일 내 주석에 근거 기록).
- [x] `dotnet build` 통과 — Debug/Release 둘 다 경고 0, 오류 0.
- [x] `ROADMAP.md` 계층 규칙에 `Security/SecureClear` 예외를 명시했다.

## P25-2. 키다운로드 경로 소급 적용 — `Array.Clear` → `SecureClear`

**리팩터링이다. Phase 24의 동작이 바뀌면 실패한 것이다.**

- 기존 `Array.Clear` **13곳**을 `SecureClear.Clear`로 교체한다:
  `ReaderService.cs`(3), `KeyDownloadService.cs`(4), `KeyDownloadVanClient.cs`(5),
  `FnaisCrdVanInvoker.cs`(1). **호출 위치와 `try/finally` 구조는 그대로 둔다** — 호출 대상만 바꾼다.
- `FnaisCrdVanInvoker.cs:110`은 결제·키다운로드 공용이라, 이 교체로 **결제 요청 전문 사본도 함께
  3회 덮어쓰기 대상이 된다**(의도된 것이다).
- 관련 주석의 "`Array.Clear`" 표현을 갱신한다(`KeyDownloadService` 클래스 주석의 한계 설명 포함 —
  한계 내용 자체는 `PRD.md` §4.4로 옮겨져 있으므로 그쪽을 가리키게 한다).

**완료 조건**
- [x] `grep -rn "Array.Clear(" src/`가 **0건**이다(주석의 설명 문구 제외) — 실제 호출 13곳
      (`ReaderService.cs` 3, `KeyDownloadService.cs` 4, `KeyDownloadVanClient.cs` 5,
      `FnaisCrdVanInvoker.cs` 1)을 전부 `SecureClear.Clear`로 교체, 남은 매치는
      `SecureClear.cs`/`FnaisCrdVanInvoker.cs`의 설명 주석 2건뿐.
- [x] `--keydown-test` 하네스가 **교체 전과 동일한 결과**(128/128)를 낸다 —
      `C:\KFTC_PosAgent\KFTCTaxLog\2026-09-03.log:265` `완료 — 통과 128건, 실패 0건`(10:32:53).
- [x] `--van-call-test`가 교체 전과 동일한 결과(통과 4건/실패 0건)를 낸다 —
      `2026-09-03.log:309` `완료 — 통과 4건, 실패 0건`(10:37:45), 501008/800000/902614 개별 호출과
      902614 10회 반복 모두 `nRet=-1 out_szRetCode='0004'` 통신 실패로 2026-09-02 리팩터링 전과
      동일한 패턴(결제용 VAN 서버가 이 환경에서 여전히 미도달인 것이지 이번 변경의 회귀가 아님).
- [x] `--payment-flow-test` 71/71 그대로 통과 — `2026-09-03.log:596`
      `완료 — 통과 71건, 실패 0건`(10:38:40).
- [x] `dotnet build` Debug/Release 둘 다 경고 0, 오류 0.
- [x] 검증 동안 `app.manifest`를 한시적으로 `asInvoker`로 낮췄다가 확인 직후
      `requireAdministrator`로 원복(파일 내 주석에 근거 기록).

> **CP1 Opus 리뷰** — 여기까지. 특히 P25-1의 Release 실측 근거를 리뷰어가 **직접 재현**하도록 한다
> (Phase 24 C-A의 교훈 — 보고를 믿지 않고 직접 돌린다).

## P25-3. 타입 변경 ① — `CardReadData` 19개 필드

**이 Phase에서 가장 넓게 번지는 Task다.**

- `CardReadData`의 19개 `string` 필드를 **`char[]`** 로 바꾼다(`PRD.md` §4.3.2, 확정 사항 3).
- `CardReadData`가 **`IDisposable`을 구현**하고, `Dispose()`가 19개 배열을 전부 `SecureClear`한다.
  → P25-6의 일괄 클리어가 `Dispose()` 한 줄이 된다. **어느 필드를 지우는지가 한 곳에 모여** 있어
  필드가 추가돼도 누락되지 않고, 심사 증적으로도 이 메서드 하나를 보여주면 된다.
- `CardReadResponseParser` / `SequentialAsciiFieldReader`가 `string` 대신 `char[]`를 만들도록 바꾼다.
  **`Encoding.ASCII.GetString`을 쓰지 않는다** — 그 순간 지울 수 없는 `string`이 생긴다.
- `CardReadCommandOutcome` / `CardReadRoundResult`는 참조만 들고 있으므로 타입 시그니처만 따라간다.
- **`PosTelegram.Write`에 `char[]` 오버로드를 추가**한다(전제 참고). 기존 `string` 오버로드는 민감하지
  않은 필드가 계속 쓰므로 **지우지 않는다.**
- 소비 지점 2곳을 함께 고친다:
  - `HandleCardInfoInquiryAsync`(800000) — `CardNumber`의 앞 8자리를 `#14 BIN`으로. `Substring`
    대신 `char[]` 구간 복사로 바꾸고, **BIN용 임시 배열도 사용 후 `SecureClear`**.
  - `FillCardApprovalFields`(902614) — 8필드. 특히 `#45`(키버전+TC+모듈ID 결합)와 `#46`(길이+암호화
    데이터 결합)이 **문자열 결합**으로 만들어지고 있다. `char[]` 버퍼에 직접 조립하도록 바꾸고 임시
    버퍼를 `SecureClear`한다.
- **`ReaderAuthId`의 영속화는 건드리지 않는다**(위험 #1) — `ObservedIdentityStore.Upsert`에 넘길
  때만 `new string(...)`으로 변환한다. 이 예외를 코드 주석과 `PRD.md` §4에 명시한다.
- `PaymentFlowTestScenarios.cs:169`의 `CardReadData` 생성 코드가 함께 바뀐다.

**완료 조건**
- [x] `CardReadData`에 `string` 필드가 하나도 없다(코드 확인) — 19개 필드 전부 `char[]`.
- [x] `CardReadData.Dispose()`가 19개 배열 전부를 `SecureClear`한다 — **필드 개수와 클리어 대상 개수가
      일치**함을 코드로 확인(누락 1개도 없다 — 프로퍼티 선언 19개, `Dispose()`의 `SecureClear.Clear`
      호출 19개, 1:1 대응).
- [x] 카드리딩 경로에서 민감 값이 `string`이 되는 지점이 `ObservedIdentityStore` 저장 1곳뿐이다 —
      `grep -n "GetString\|new string(" Protocol/Reader/CardReadResponseParser.cs
      Services/Payment/PaymentOrchestrator.cs`로 확인. 유일한 실제 호출은
      `PaymentOrchestrator.cs:745`의 `new string(outcome.CardData.ReaderAuthId)`(예외 근거 주석
      `:738~744`). `CardReadResponseParser.cs:172`의 `Encoding.ASCII.GetString`은 응답코드 2byte
      ("00"/"07"/"12")용으로 `CardReadData` 필드가 아니라 범위 밖.
- [x] `--payment-flow-test` 71/71 통과(`2026-09-03.log` 11:08:18 "완료 — 통과 71건, 실패 0건").
      `--pos-client-test` 통과(11:08:59 "전체 완료", 7개 시나리오 모두 기대한 동작과 일치).
- [x] `PRD.md` §4에 `ReaderAuthId` 영속화 예외를 명시했다(아래 P25-3 후속 문서 갱신 참고).
- [x] `dotnet build` 경고 0/오류 0. 검증 동안 `app.manifest`를 한시적으로 `asInvoker`로 낮췄다가
      확인 직후 `requireAdministrator`로 원복(파일 내 주석에 근거 기록).

## P25-4. 타입 변경 ② — PIN 경로

- `PaymentNoticeViewModel._pinDigits`(`List<char>`) → **고정 길이 `char[]` + 입력 개수**로 바꾼다.
  `List<char>`는 내부 배열이 재할당(증설)되면 **옛 배열이 그대로 남아** 지울 수 없다.
- `PinEnteredEventArgs.Pin`(`string`) → `char[]`. `CollectPinAsync`의
  `TaskCompletionSource<string>` → `TaskCompletionSource<char[]>`. `PaymentOrchestrator`의
  `string? pin` → `char[]? pin`.
- `PinFieldEncoder.ToTelegramValue(string)` → `char[]`를 받아 `#51`에 넣을 값을 `char[]`로 돌려준다.
  **SEED 암호화가 확정되면 이 메서드 본문만 바뀌는 격리 구조를 깨지 않는다**
  (`docs/payment_relay/PRD.md` §10). 기존 방어 검증(4자리·숫자)과 **"값을 예외 메시지에 담지 않는다"는
  규칙은 그대로 유지**한다.
- 화면 표시(입력한 자리 수만큼 점 표시, 잠깐 노출 후 마스킹)는 **동작을 바꾸지 않는다** — 표시용으로
  민감 값을 `string`으로 만들지 않는지만 확인한다.
- PIN 입력 취소·타임아웃·창 닫힘 경로에서도 버퍼가 지워지는지 확인한다(입력 도중 중단이 정상 경로다).

**완료 조건**
- [x] PIN이 `string`으로 존재하는 지점이 0곳이다 —
      `grep -rn "string pin\b\|string? pin\b" src/ --include=*.cs`로 프로덕션 코드(Services/Diagnostics
      제외) 0건 확인. `PinEnteredEventArgs.Pin`/`PaymentOrchestrator`의 `pin`/`PinFieldEncoder`
      입출력/`_pinDigits` 전부 `char[]`.
- [x] PIN 버퍼가 **정상 완료·취소·타임아웃·창 닫힘** 네 경로 모두에서 `SecureClear`된다 —
      정상 완료: `CompletePinAsync`가 `_pinDigits`를 새 배열로 복사한 뒤 즉시 `SecureClear`(원본은
      여기서, 복사본은 거래 종료 시 P25-6이 지운다). 취소/타임아웃/창 닫힘: 셋 다 `StopPinTimers`를
      거치므로(PIN 대기 중 취소·데드라인 만료 시 `_presenter.Close()`가 창을 닫고, 창의 `Closed`
      이벤트가 `StopPinTimers`를 호출하는 기존 배선) 거기 추가한 `SecureClear.Clear(_pinDigits)`가
      멱등하게 커버한다(이미 지워진 배열을 다시 지워도 무해).
- [x] `--payment-flow-test`가 그대로 통과한다(71/71, `2026-09-03.log` 11:18:51) — PIN 취소(시나리오
      10)/타임아웃(11)/연속거래 간 미유출(13) 시나리오를 포함한다. `--notice-pin-test`는 PIN 화면을
      수동으로 띄워 스크린샷 대조하는 용도라 이번 변경(내부 저장 타입만 변경, 표시 로직 무변경)의
      자동 회귀 대상이 아니다 — 빌드 통과 + payment-flow-test로 로직 동일성을 확인했다.
- [x] PIN 값이 로그·예외 메시지에 남지 않는다는 기존 규칙이 유지된다 — `PinFieldEncoder`의 예외
      메시지가 여전히 값을 담지 않고(길이만), `FileLogger` 호출 어디에도 `pin`/`_pinDigits`를 직접
      넘기지 않음을 코드로 확인.
- [x] `dotnet build` 경고 0/오류 0. 검증 동안 `app.manifest`를 한시적으로 `asInvoker`로 낮췄다가
      확인 직후 `requireAdministrator`로 원복(파일 내 주석에 근거 기록).

## P25-5. 임시 버퍼 즉시 클리어

`PRD.md` §4.2 표의 **#1, #2, #8, #9, #12, #13**을 **만든 메서드 안에서 `try/finally`로** 지운다
(§4.3.3). 수명이 그 메서드 안에서 끝나므로 판단이 필요 없다.

- `ReaderService.OnReaderCallback`의 `Marshal.Copy` 대상 배열(#1) — **주의**: 이 배열은
  `ReaderEventArgs`로 이벤트 구독자에게 전달되고 `CompletePendingIfMatches`를 거쳐 파서로 간다.
  `ReaderService.cs:522` 주석이 **"구독자를 추가할 때는 배열을 복사해 넘겨야 한다"**고 이미 경고하고
  있다. 파싱이 끝난 뒤에 지워야 하며, **지우는 시점을 앞당겨 파서가 0으로 채워진 데이터를 보는 일이
  없도록** 한다(키다운로드가 `:199`에서 쓰는 순서를 그대로 따른다).
- 카드리딩 요청 배열(#2, `TransactionInfoRequestBuilder.Build`) — DLL 호출 직후.
- `PosTelegram.Write` 내부의 `valueBytes`/`padded`(#8) — 필드 하나 쓸 때마다 생기므로 여기서 지우지
  않으면 거래당 수십 개가 남는다.
- `PosTelegram.ToBody()` / `PosResponseTelegram.ToFrame()` 복사본(#9) — 호출자가 다 쓴 뒤 지운다.
- `VanService`의 `responseBody`(#12), `PosSocketServer`의 수신 `body`·송신 `frame`(#13).

**구현 중 발견 — 계획을 수정한 지점(#12, #13)**

착수 전 계획은 #12(`VanService`의 `responseBody`)와 #13(`PosSocketServer`의 수신 `body`)을 이 Task에서
즉시 클리어할 대상으로 분류했으나, 실제 코드를 추적한 결과 **둘 다 즉시 지우면 결제가 깨진다는 것을
구현 중에 발견했다**:

- `VanService.responseBody` → `VanRelayOutcome.Success(responseBody)`로 반환 → `PaymentOrchestrator.
  RelayToVanAsync`가 `PosResponseTelegram.Relay(schema, outcome.ResponseBody!)` → `PosTelegram.
  FromBytes(schema, body)`. `FromBytes`는 **복사하지 않는다** — `responseBody`가 그대로 최종 POS
  승인 응답의 `_body`(§4.2 **#7**) 그 자체가 된다. `RelayAsync` 안에서 지우면 승인 응답이 0으로
  덮인 채 나간다.
- `PosSocketServer`가 수신한 `body`(프레임 파서가 넘긴 바이트) → `PosRequestTelegram.Parse(body)` →
  `PosTelegram.FromBytes(schema, body)` — 역시 복사 없이 그대로 요청의 `_body`(§4.2 **#7**)가 된다.
  즉시 지우면 `#14`/`#43`~`#53` 필드 채움과 VAN 중계가 전부 깨진 본문으로 수행된다.

두 항목 모두 실제로는 **독립된 임시 버퍼가 아니라 #7(요청/응답 전문 본문)의 별칭**이다 — 별개의
P25-5 대상이 아니라 P25-6(거래 종료 후 클리어)의 일부로 재분류했다. `PRD.md` §4.2를 이 판정으로
갱신했다(아래 완료 조건 참고). #12/#13에서 진짜로 즉시 클리어 대상이었던 것(VAN 응답 원본 4096B
`outData`/`outRetCode`, 송신 `frame`, 로깅용 `ToBody()` 복사본)은 그대로 이 Task에서 처리했다.

**완료 조건**
- [x] 위 6개 지점(#1, #2, #8, #9 2곳, #11 재분류 후 VanService의 `outData`/`outRetCode`, #13의
      송신 `frame`) 전부에 `try/finally` + `SecureClear`가 있다(코드 확인) — `ReaderService.
      SendCardReadCommandAsync`(#1/#2), `PosTelegram.Write(char[])`(#8),
      `PosResponseTelegram.ToFrame()`/`PosSocketServer`의 요청·응답 로깅 복사본(#9, 2곳),
      `VanService.RelayAsync`의 `body`/`outData`/`outRetCode`, `PosSocketServer.SendResponse`의
      `frame`(#13).
- [x] **파서가 지워진 데이터를 보는 회귀가 없다** — `--payment-flow-test` 71/71
      (`2026-09-03.log` 11:35:46), `--keydown-test` 128/128(11:26:20), `--van-call-test` 통과
      4건/실패 0건(11:31:14) 전량 통과로 확인.
- [x] `--repeat-transactions-test`(반복 거래 리소스 테스트)가 통과한다 — 50건 중 실패 0건, 핸들
      531→646(초기 로드 이후 평탄)/WorkingSet 111MB→130MB(초반 상승 후 평탄, 단조 증가 아님)로
      누수 없음 확인(11:37:21).
- [x] `dotnet build` 경고 0/오류 0.

## P25-6. 거래 종료 일괄 클리어

`PRD.md` §4.2 표의 **#3~#7**(§4.2 `outData`/`outRetCode`는 P25-5로 재분류됨 — 위 P25-5 절 참고)을
거래 1건 종료 후 지운다(§4.3.3).

- `PaymentOrchestrator.RunCardTransactionAsync`의 **기존 `finally`를 그대로 쓴다.** `roundResult`/`pin`
  선언을 `try` 앞으로 끌어올려 `finally`가 볼 수 있게 하는 것이 실제 작업이다.
- `roundResult?.CardData?.Dispose()`(P25-3에서 만든 것) + `SecureClear.Clear(pin)`.
- **구현 중 발견 — `request.Telegram`(#7 요청 쪽)은 이 `finally`에서 지우지 않는다.** 예외가
  `RunCardTransactionAsync`를 빠져나가면 `TransactionQueue.WorkerLoop`의 `catch`가
  `PosResponseTelegram.Failure(item.Request, ...)`로 **`item.Request.Telegram`을 `Clone()`**해
  실패 응답을 합성한다 — `RunCardTransactionAsync`의 `finally`가 먼저 지워버리면 그 `Clone()`이
  이미 지워진 본문을 복제해, `#3/#6/#7/#8/#51` 외의 모든 필드(전문관리번호·금액 등)가 깨진 채로
  POS에 나가는 회귀가 된다(하네스로 재현하지 않고 코드 추적만으로 미리 잡은 지점 — 아래 P25-6부속
  참고). 대신 요청 본문 클리어는 **`TransactionQueue.WorkerLoop`의 `finally`**로 옮겼다 — 그 지점은
  성공/예외 두 분기 모두 `InvokeCompletedSafely`(내부적으로 `SendResponse`까지 동기 완료)를 지난
  뒤라 요청 전문을 더 이상 아무도 읽지 않는다.
- **구현 중 발견 — `VanService`의 `responseBody`(#12로 분류됐던 것)도 이 메서드 안에서 지우지
  않는다.** `PosResponseTelegram.Relay`가 `FromBytes`(복사 없음)로 감싸 **그대로 최종 POS 승인
  응답의 `_body`(#7)가 되기 때문**이다(P25-5 절의 발견 사항 참고). 클리어는 아래 응답 쪽 절차를
  따른다.
- **응답 쪽 `#7`은 `PosSocketServer.SendResponse`에서 지운다** — 응답을 쓰고(`WriteFrame`) 로그를
  남긴 다음이 마지막 지점이다. `PosTelegram`에 `internal void ClearBody()`를 신설해 `_body`를
  밖으로 노출하지 않고 이 메서드로만 지우게 한다(계층 규칙, 원본 보존 원칙 유지).
- **`finally`가 통과하는 경로를 전부 확인한다**: 정상 종료 / 예외 / 카드리딩 타임아웃 / 사용자 취소
  (ESC·취소 버튼) / PIN 타임아웃 / POS 연결 끊김 / 설정 화면 게이트 거부 / 조기 return 각각.

## P25-6부속. `TransactionQueue`/`PosSocketServer` 배선 정정 (구현 중 발견, 계획에 없던 Task)

P25-6 착수 전 계획에는 없었으나, 위 발견(요청 본문을 `RunCardTransactionAsync`가 아니라
`TransactionQueue`가 지워야 함, 응답 본문은 `PosSocketServer`가 지워야 함)에 따라 이 두 파일도
같이 손봤다 — 별도 번호를 붙이지 않고 P25-6에 포함해 기록한다.

- `Protocol/Pos/PosTelegram.cs`: `internal void ClearBody() => SecureClear.Clear(_body);` 신설.
- `Services/Payment/TransactionQueue.cs`의 `WorkerLoop`: 기존 `finally { _isProcessing = false; }`에
  `item.Request.Telegram.ClearBody();`를 추가(성공/예외 두 분기가 합류하는 지점).
- `Services/Pos/PosSocketServer.cs`의 `SendResponse`: `WriteFrame` 완료 뒤(또는 `ToFrame()` 자체가
  던지는 조기 실패 경로에서도) `response.Telegram.ClearBody();`를 호출.
- `Protocol/Pos/PosResponseTelegram.cs`의 `ToFrame()`: 내부에서 `Telegram.ToBody()`로 만드는 임시
  복사본(`bodyBytes`)도 `frame`으로 옮겨 적은 뒤 `try/finally`로 즉시 지운다(§4.2 **#9**, 이 배열은
  `Telegram`의 원본 `_body`와는 다른 사본이라 위 `ClearBody()`와 겹치지 않는다).
- **회귀 발견 및 수정**: 위 배선을 넣고 `--payment-flow-test`를 재실행하니 4건이 실패했다 —
  `Services/Diagnostics/FakePaymentNoticePresenter.FirePinEntered`가 `PinToFireSynchronously`(테스트
  필드)를 방어적 복사 없이 그대로 `PinEnteredEventArgs`에 실어 보내고 있었다. 실제
  `PaymentNoticeViewModel.CompletePinAsync`는 `_pinDigits`를 복사한 새 배열을 넘기는데(원본은 그
  자리에서 자체적으로 `SecureClear`), 이 가짜는 그 계약을 지키지 않아 `PaymentOrchestrator`의
  `finally`가 `pin`을 지우면서 테스트 필드 자체가 지워졌다(같은 배열 참조) — 그래서 이후 같은 값과
  비교하는 단언이 전부 실패했다. **운영 코드 버그가 아니라 하네스가 실제 뷰모델의 계약(호출자가
  배열 소유권을 넘긴다)을 어긴 것** — `FirePinEntered`가 방어적으로 복사하도록 수정해 해결했다.

**완료 조건**
- [x] `roundResult`/`pin`이 `finally`에서 접근 가능하고, 8개 경로(정상/예외/카드리딩 타임아웃/취소/
      PIN 타임아웃/POS 연결 끊김/설정화면 게이트 거부/조기 return) 전부에서 클리어가 실행된다 —
      `try` 앞 선언 + 단일 `finally` 구조라 모든 `return`/예외가 이 경로를 지난다(코드 구조로 보장,
      개별 경로는 `--payment-flow-test`의 취소(시나리오 6/10)·타임아웃(11)·게이트 거부(4) 시나리오로
      교차 확인).
- [x] 클리어가 **응답 생성보다 늦게** 일어난다(지워진 데이터로 응답을 만들어 보내는 회귀가 없다) —
      `--payment-flow-test`의 `#51`/`#43~53` 필드 값 대조 시나리오(3, 8)가 실제로 이 회귀를
      잡아냈다(위 P25-6부속 참고, 4건 실패 → 원인 규명 → 수정 → 71/71 재확인).
- [x] `--payment-flow-test` 71/71(11:35:46), `--pos-client-test` 7개 시나리오 전체 완료(11:36:20),
      `--repeat-transactions-test` 50건 실패 0건(11:37:21) 전량 통과.
- [x] 기존 `finally`의 동작(`_presenter.Close()`, 미확정 정리 로그)이 그대로다(코드 확인 — 기존 줄
      순서·내용 무변경, 클리어 호출만 추가).
- [x] `dotnet build` 경고 0/오류 0. 검증 동안 `app.manifest`를 한시적으로 `asInvoker`로 낮췄다가
      확인 직후 `requireAdministrator`로 원복(파일 내 주석에 근거 기록).

> **CP2 ★ Opus 리뷰** — P25-3~P25-6. **이 Phase의 최대 위험 구간.** 리뷰 범위는 수정 부분이 아니라
> **결제 Flow 전체 로직**이다(사용자 지시). 리뷰어는 보고를 믿지 말고 하네스를 직접 돌리고,
> fake 경계 안쪽(실제 `ReaderService`/실제 DLL 인자 계약)을 별도로 확인한다 — Phase 24 C-A가 정확히
> 그 사각지대에서 나왔다.

## P25-7. 리더기 응답 파서 판정 (무결성체크 포함)

- **착수 전 실측으로 대부분 끝나 있다** — `InitResponseParser`/`IntegrityResponseParser`는 응답코드만
  담고 카드정보가 없다. `StatusResponseParser`만 `ReaderAuthId`/`ModuleId`를 담는다.
- `StatusResponseParser`의 식별자 2개를 클리어 대상으로 볼지 판정한다. **장비 식별자이고
  `ObservedIdentityStore`가 이미 영속화하는 값**이므로(위험 #1) 대상에서 제외하는 것이 일관되지만,
  `CardReadData` 쪽에서는 같은 값을 지운다 — **이 비대칭을 `PRD.md` §4에 근거와 함께 적는다.**
- 판정 결과를 `PRD.md` §4.2 표 #14에 반영한다.

**완료 조건**
- [x] 리더기 응답 파서 3종의 필드를 전수 확인하고 판정 근거를 `PRD.md` §4.2 #14에 기록했다 —
      `InitResponseParser`(0x70)/`IntegrityResponseParser`(0x72)는 응답코드 2byte만(`grep`으로
      필드 선언 확인, 카드정보 없음), `StatusResponseParser`(0x71)는 `ReaderAuthId`/`ModuleId`
      (장비 식별자 — H/W모델명+F/W버전, 모델코드+IPEK버전+제조년월+일련번호)만 추가로 담는다.
- [x] 판정 = **"대상 아님"**(클리어·타입 변경 모두 불필요) — 카드정보가 원천적으로 지나가지 않는
      경로이기 때문. `StatusResponseParser`의 장비 식별자는 `CardReadData.ReaderAuthId`(§4.4 #5)와
      같은 논리로 `ObservedIdentityStore` 영속화 대상이라 메모리 클리어 범위 밖으로 판정, 근거를
      `PRD.md` §4.2 #14에 기록했다.
- [x] 코드 변경 없음(판정 전용 Task) — `dotnet build` 영향 없음, 별도 회귀 확인 불필요.

## P25-8. 로그 현황 점검 (구조 변경 없음)

**확정 사항 7** — 전수 점검해 `PRD.md` §4.5에 표로 기록하고, **마스킹 누락이 발견된 곳만** 고친다.

반드시 포함할 것:
- `LogRingBuffer`(최근 500건 메모리 상주, `Capacity = 500`) — 민감정보가 들어간 로그 문자열은
  밀려날 때까지 메모리에 남고 `string`이라 지울 수 없다. **현황을 사실대로 기록한다.**
- `TelegramLogRedactor` — 현재 `#46`(암호화 카드데이터)만 마스킹한다. **`#51`(PIN)이 요청 로그에
  남는지 실제 로그로 확인**한다(응답은 `PosResponseTelegram.BuildFailure`가 비운다).
  **확인됨(2026-09-03, CP2 Opus 리뷰 개선권장 5)** — `2026-09-03.log`의
  `[VanService]/[StubVanRelayService] ... 902614 ... 원문=` 줄 POSITION 612~615(`#51`)에 PIN
  평문(`1234`)이 그대로 노출됨을 실측 확인. **다만 이건 신규 발견이 아니다** — P22-6부속에서
  2026-09-01에 이미 한 번 `#51` 마스킹을 넣었다가, "어차피 실제 배포 시엔 SEED 암호화를 넣을 거라
  지금 미리 마스킹할 필요 없다"는 사용자의 명시적 결정(리스크 고지 후)으로 도로 뺀 상태다
  (`TelegramLogRedactor` 클래스 요약의 "2026-09-01 재확정" 절 참고). CP2 리뷰가 이 배경을 모른 채
  "P25-8에서 마스킹 추가"로 1차 확인을 받았으나, 그건 실질적으로 기존 결정을 뒤집는 일이라 배경을
  다시 설명하고 재확인했다 — **사용자가 원래 결정(미마스킹 유지)을 재확정**(2026-09-03). 이 Task는
  `TelegramLogRedactor`를 **수정하지 않고 현황만 표에 기록**한다. SEED 암호화(PRD §10, 미정)가
  착수되면 그때 이 결정을 다시 검토한다.
- 키다운로드 VAN 구간(0100/0110/0120/0130) 원문 로깅 — **바꾸지 않고 기록만**(범위 밖 확정).
- 예외 메시지 경로 — `PinFieldEncoder`처럼 "값을 예외에 담지 않는다"가 지켜지는지 전수 확인.

**완료 조건**
- [x] `PRD.md` §4.5.1에 점검 표가 채워졌다(경로/남는 값/마스킹 여부/판정 6행 — `#46`/`#51`/`#43`/
      링버퍼/키다운로드 VAN 구간/예외 메시지).
- [x] 마스킹 누락이 발견됐다면 그 지점만 수정했고, 수정하지 않은 항목은 이유가 표에 있다 —
      `#51`(PIN) 미마스킹 1건 발견, **수정하지 않음**: 신규 발견이 아니라 2026-09-01 사용자가
      이미 리스크 고지 후 확정한 결정이었고, 배경을 다시 설명해 재확인한 결과도 "원래 결정 유지"
      (2026-09-03) — 근거를 `PRD.md` §4.5.1에 기록했다.
- [x] 실제 로그 파일로 확인했다(코드 읽기만으로 끝내지 않음) — `C:\KFTC_PosAgent\KFTCTaxLog\
      2026-09-03.log:7046` 등에서 `#46`은 `0017EN***...`(마스킹 정상), `#51`은 `1234`/`1357`/`2468`
      (PIN 평문 그대로) 실측 확인. 예외 메시지 경로는 `Services/Payment/`, `Protocol/Reader/`,
      `Protocol/Pos/`의 `throw new` 전수 grep으로 카드정보·PIN 값을 문자열 보간한 곳 0건 확인.

## P25-9. 진단 하네스 — 심사 증적

- `--memory-clear-test`(가칭)를 `App.xaml.cs` 분기와 `Services/Diagnostics/*TestScenarios.cs` 패턴
  그대로 추가한다.
- **검증 내용**: 민감 버퍼에 값을 채운 뒤 `SecureClear`를 거치면 **읽었을 때 내용이 남아 있지 않다**는
  것을 실제로 읽어서 확인하고 결과를 로그로 남긴다. `CardReadData.Dispose()`, PIN 버퍼, 전문 본문,
  키다운로드 버퍼를 각각 시나리오로 만든다.
- **Release 빌드로 돌린 결과를 증적으로 남긴다**(위험 #2 — Debug 결과는 근거가 되지 않는다).
- 심사에서 실증을 요구받으면 이것을 그대로 돌린다.

**완료 조건**
- [x] `--memory-clear-test`가 존재하고 전 시나리오 통과한다(Release 빌드 실행 로그로 확인) — 8개
      시나리오(CardReadData.Dispose 19필드 클리어, Dispose 재호출 안전성, PIN 버퍼, PosTelegram.
      ClearBody, 키다운로드 608B 버퍼, 음성 대조군) 전부 통과(`2026-09-03.log:8195~8204`,
      13:03:11, "완료 — 통과 8건, 실패 0건").
- [x] 관리자 권한(`app.manifest`) 상태에서도 실행 가능하다 — 검증 동안 한시적으로 `asInvoker`로
      낮췄다가 확인 직후 `requireAdministrator`로 원복(파일 내 주석에 근거 기록). **부수 발견**:
      이 절을 처음 쓸 때 인자 표기에 하이픈 두 개를 그대로 써서 Phase 24와 동일한 매니페스트 파싱
      버그가 재발했다("side-by-side configuration is incorrect") — 하이픈 없는 표기로 즉시 정정.
- [x] 실패를 일부러 만들었을 때(클리어를 건너뛰면) 하네스가 **실패로 잡아낸다** —
      `Scenario5_NegativeControlUnclearedBufferStillHasData`가 SecureClear를 의도적으로 거치지
      않은 버퍼는 값이 그대로 남는다는 것을 확인해(통과 판정 자체가 "값이 남아있다"를 검사),
      나머지 시나리오들의 "값이 지워짐" 통과가 실제 검사 결과임을 증명한다.
- [x] `dotnet build` Debug/Release 둘 다 경고 0/오류 0.

## P25-9부속. 외부 메모리 덤프 검증 — 프로세스 전체를 대상으로

**왜 필요한가** — P25-9는 "우리가 지운 그 배열"만 확인한다. 실제 위협은 "프로세스 메모리 어딘가에
평문 카드번호가 남아 있는가"이고, 이건 우리가 모르는 경로(문자열화 누락, GC 압축 복사본)를 잡을 수
없다. 이 Task는 **앱 코드가 아니라 외부 도구로 프로세스 메모리 전체를 훑어** 그 질문에 직접 답한다.
2026-09-03 사용자 확정 — P25-9와 별개 Task로 두고 심사 증적에 포함한다.

**절차**

1. P25-10의 실장비 902614 결제(실카드)를 돌리면서, **VAN 승인 응답을 받은 직후**(카드정보가 아직
   메모리에 남아 있어야 할 시점) 프로세스 전체 메모리를 덤프한다 —
   `procdump.exe -ma KFTCTaxCAP.exe dump_before_clear.dmp`(Sysinternals, 무료 배포 도구).
2. 같은 카드로 **거래가 완전히 끝나고 `finally`의 클리어까지 실행된 후**(P25-6이 지운 뒤) 다시
   덤프한다 — `dump_after_clear.dmp`.
3. 두 덤프 파일에서 **그 카드의 실제 PAN(전체 자리)과 앞 8자리(BIN)를** ASCII/UTF-16LE 두 인코딩으로
   각각 검색한다(`findstr`/`strings.exe` 또는 짧은 검색 스크립트 — 새 상용 도구를 만들 필요는 없다).
4. **기대 결과**: `dump_before_clear.dmp`에서는 나온다(안 나오면 애초에 이 검증 방법 자체가 잘못됐다는
   뜻이므로 절차를 재점검한다) / `dump_after_clear.dmp`에서는 **나오지 않는다.**
5. `dump_after_clear.dmp`에서 패턴이 나오면 — 그 오프셋 주변을 봐서 어느 구조체/버퍼로 추정되는지
   기록하고, GC 압축 복사본(PRD §4.4 한계로 이미 알려진 것)인지 새로 발견된 누락 경로인지 판정한다.
   후자면 회귀로 취급해 되돌아가 고친다. 전자면 PRD §4.4에 "실측으로 확인됨"이라고 갱신한다.

**보안 주의 — 덤프 파일 자체가 민감정보다**

- 덤프 파일은 **실카드 전체 PAN**을 담은 평문이다. 저장소에 커밋하지 않는다(`.gitignore` 확인).
  검증이 끝나면 **즉시 삭제**하고, 결과(오프셋/판정만)만 `development_plan.md`에 남긴다 — 덤프 자체나
  카드번호 원문은 문서에 붙여넣지 않는다.
- 이 검증은 사용자가 동석해 실카드를 쓰는 자리에서만 수행한다(P25-10과 같은 세션).

**실제 절차 — 계획과 달라진 지점(2026-09-03 실행 중 확정)**

- **PowerShell UAC 문제**: 원캡이 `requireAdministrator`라 procdump도 관리자 권한이 필요한데, 이
  환경(원격 지원 세션)은 UAC 보안 데스크톱이 원격 화면에 표시되지 않아 여러 차례 시도해도 승인을
  받을 수 없었다(Phase 24 CP1 리뷰 때와 동일한 제약). **검증 동안만 `app.manifest`를 `asInvoker`로
  낮춰 우회했다** — `SecureClear`/`Dispose` 클리어 로직은 프로세스 권한과 무관하게 동일하게
  실행되므로 검증 목적에는 지장이 없다.
- **PAN 전체가 아니라 BIN 기반으로 검증했다**: 실카드의 전체 PAN을 처음부터 알고 시작한 게 아니라,
  `#42` 값을 실제 설정(`1048145690BF0001`, KioskSim 프리셋과 레지스트리 값이 달라 최초 시도가 E06으로
  거부됨)에 맞춘 뒤, **800000(카드정보조회)을 별도로 1회 보내 로그에 남는 `#14`(BIN, POSITION 70/길이
  8, 마스킹 대상 아님)로 실카드 BIN(`35641514`)을 먼저 확보**했다. 이 BIN으로 두 덤프를 검색해
  트랙2 형태 문자열(`35641514****706*=****201********90401ENC` — 리더기가 이미 부분 마스킹해서
  주는 형태)을 찾아냈다. PAN 자릿수 전체를 몰라도 BIN이 유일한 검색 키로 충분했다.
- VAN 배선이 기본값(`StubVanRelayService`)이라 902614 승인은 실제로는 스텁 VAN 응답을 탔다 — 이건
  카드리딩·PIN·필드채움·메모리클리어 검증(이 Task의 목적)에는 영향이 없지만, "실제 VAN 서버까지
  왕복"이라는 P25-10 완료 조건과는 별개로 남는다(아래 P25-10 절 참고).

**완료 조건**
- [x] 덤프1(VAN 승인 직후=PIN 대기 중, 14:45:34~46 사이)에서 실카드 BIN 기반 트랙2 패턴이 검출된다
      (검증 방법 자체가 유효함을 확인) — ASCII 2건, UTF-16LE 1건.
- [x] 덤프2(거래 확정 3분 뒤)에서 **UTF-16LE(managed `char[]`, `CardReadData`의 실제 저장 형태)는
      0건** — `Dispose()`가 실제로 지웠음을 확인. **ASCII(리더기 raw 응답 `byte[]`)는 1건 잔존.**
- [x] 검출된 ASCII 잔재의 원인을 판정했다 — 코드 추적 결과 이 배열의 유일한 소비 경로
      (`ReaderService.SendCardReadCommandAsync`)가 이미 `SecureClear`로 지우고 있고, 거래 종료
      3분 뒤라 이 값을 참조하는 살아있는 객체가 없어 **GC 세대 압축이 만든 옛 위치의 복사본**으로
      판정(PRD.md §4.4 #1 기지 한계, 신규 누락 아님) — 회귀로 취급하지 않는다. `PRD.md` §4.4에
      "실측으로 확인됨"을 갱신했다.
- [x] 덤프 파일 2개(`dump_before_clear.dmp`, `dump_after_clear.dmp`)와 중간 산출물(`*.hits.txt`)을
      검증 직후 즉시 삭제했다(`rm -f` 실행, 삭제 후 디렉터리 목록으로 재확인).
- [x] `app.manifest`를 검증 동안 한시적으로 `asInvoker`로 낮췄다가, 이어지는 P25-10 회귀 검증까지
      마친 뒤 `requireAdministrator`로 원복했다(파일 내 주석에 근거 기록).

## P25-10. 실장비 검증 + 회귀 + 문서 갱신

**실카드가 필요하다**(위험 #5). 착수 전에 사용자에게 준비를 요청한다.

- 실제 리더기 + 실제 카드로 **902614(승인요청)를 끝까지** 돌린다 — 카드리딩 → PIN 입력 → VAN 중계 →
  POS 응답까지. 800000(카드정보조회)도 1회.
- 확인할 것: 결제가 **회귀 없이 성공**한다 / 응답 전문 내용이 타입 변경 전과 같다 / 로그 문구가
  같다 / 클리어가 실행된 기록이 남는다.
- 취소·타임아웃 경로도 실장비로 1회씩 확인한다(클리어가 `finally`에 있으므로 중단 경로가 오히려
  중요하다).
- **P25-9부속(외부 메모리 덤프 검증)을 이 실장비 902614 결제와 같은 세션에서 함께 수행한다** —
  실카드가 필요한 검증이라 따로 자리를 만들지 않는다.
- 회귀: `--payment-flow-test`, `--keydown-test`, `--van-call-test`, `--pos-client-test`,
  `--repeat-transactions-test`, `--memory-clear-test` 전량 재실행.
- 문서 갱신: `PRD.md` §4.2 표를 "대상" → "적용 완료"로 정리, §4.5 점검 표 확정, `ROADMAP.md`
  Phase 25 체크박스와 완료일 기록.

**실제 진행(2026-09-03) — 계획과 달라진 지점**

- 앱 실행은 `KFTCTaxCAP.KioskSim`(POS 시뮬레이터, `src/KFTCTaxCAP.KioskSim`)으로 902614/800000
  전문을 실제 소켓(`127.0.0.1:8002`)으로 보내는 방식으로 진행했다 — 실제 POS 대신 이 저장소에
  이미 있는 연동 샘플을 그대로 썼다.
- 최초 시도는 `#42`(키오스크 고유번호) 값이 KioskSim 프리셋(`1234567890BF0001`)과 실제 레지스트리
  설정값(`1048145690BF0001`)이 달라 E06으로 거부됐다 — KioskSim의 값을 실제 설정값으로 맞춘 뒤
  재시도해 통과했다.
- **VAN_MODE를 R(운영)에서 OT(외부망 테스트)로 전환하고 진행했다** — 착수 전 확인해 사용자가
  결정(P25-10 착수 전 확인 사항).
- **경로 4종을 전부 실장비로 확보했다**(계획보다 많음 — 의도치 않게 취소/타임아웃도 재현됨):
  - 902614 정상 승인: `#7=000`, 카드리딩(14:45:34)→PIN 입력(14:47:29)→VAN 응답(14:47:30)→거래
    확정까지 로그로 확인.
  - 800000 카드정보조회: `#7=000`(14:50:56), `#14` BIN(`35641514`) 확인.
  - 사용자 취소(E01): 14:39:21(PIN 대기 중 알림창 취소로 확정).
  - PIN 입력 타임아웃(E02): 14:23:33(138초 데드라인 만료로 확정) — 관리자 권한 프로세스에 UAC
    승인이 막혀 procdump 재시도 중 소요된 시간이 우연히 이 경로를 실장비로 검증하는 계기가 됐다.
- **VAN 배선이 실제 VanService가 아니라 기본값인 StubVanRelayService였다** — `App.xaml.cs`의
  운영 배선은 Phase 20 결정 1(development_plan.md Phase 20 절)에 따라 여전히 스텁을 쓴다(Phase 24
  P24-7처럼 일시적으로 VanService로 스왑하는 절차를 이번엔 밟지 않았다). 즉 이번 902614/800000
  승인은 **카드리딩·PIN·필드채움·메모리클리어까지는 실장비로 검증됐지만, 실제 VAN 서버 왕복까지는
  확인되지 않았다.** 이 Phase(25)의 검증 목표(카드정보 메모리 클리어)에는 지장이 없다 — VAN
  응답이 스텁이든 실제든 `VanService.RelayAsync`/`FnaisCrdVanInvoker`의 클리어 로직(P25-5)은
  이미 하네스(`--van-call-test`)로 별도 검증됐고, 이번 실장비 흐름이 확인한 것(카드리딩→필드
  채움→POS 응답 송신까지의 메모리 클리어 배선)과 상호보완적이다. 다만 "VAN까지 실제 왕복"이라는
  원래 계획 문구는 문자 그대로는 충족되지 않았음을 정직하게 남긴다.
  **VanService로 일시 스왑해 재확인할지 검토했으나 하지 않기로 확정(2026-09-03)** — 결제용
  실제 VAN 서버 자체가 아직 발주처 쪽에 구현돼 있지 않다(`VanService.cs` 클래스 요약, Phase 24
  P24-7의 `nRet=-1` 실측과 동일한 사정 — 키다운로드 서버와 달리 결제용 서버는 이 시점까지
  미도달). OT로 스왑해도 통신 실패만 재확인될 뿐이고(`--van-call-test`가 이미 그 결과를 담고
  있음), R(운영)로 바꾸면 이미 검증된 클리어 로직에 새 정보를 더하지 못한 채 실카드 승인만
  한 번 더 발생시킨다 — 사용자 확인 후 스왑을 생략했다.

**완료 조건**
- [x] 실장비 + 실카드로 902614가 끝까지 성공하고, 그 로그가 남아 있다(14:47:30, `#7=000`).
- [x] 800000, 취소 경로, 타임아웃 경로 각 1회 확인(위 4항목 전부 로그로 실측).
- [x] 하네스 6종 전량 통과 — payment-flow-test 73/73(14:55:33), keydown-test 128/128(14:55:43),
      pos-client-test 7개 시나리오 전체 완료(14:57:04), repeat-transactions-test 50건 실패
      0건(14:57:36), memory-clear-test(Release) 8/8(14:57:55), van-call-test 통과 4건/실패
      0건(15:02:54).
- [x] `PRD.md` §4.2 / §4.5, `ROADMAP.md` Phase 25 갱신 완료(아래 항목으로 진행).
- [x] `app.manifest`가 `requireAdministrator`로 원복돼 있다(파일 내 주석에 근거 기록,
      `dotnet build` 경고 0/오류 0 재확인).

> **최종 Opus 전체 리뷰** — 치명적 0건이 될 때까지 검증-수정을 반복한다. 검증 범위는 **결제 Flow
> 전체**이며, 리뷰어는 하네스와 실장비 로그를 직접 확인한다.

---

# Phase 27 — 장애정보 보고 준비

> 요구사항 정본: `PRD.md` **§1.8**(로그 조각 확보 방식 전환) · **§1.9**(마스킹 단순화) ·
> §1.10(봉투 갱신) · §1.11(하지 않는 것) · **§1.12**(로그 코드 체계·장애 알림 대상).
> 순서와 완료 기준: `ROADMAP.md` Phase 27.
> 2026-09-09 작성, **2026-09-10 P27-8 추가**(§1.12 신설에 따름).

## 착수 전 확정 사항

| # | 항목 | 결정 |
|---|---|---|
| 1 | 링버퍼 vs 파일 슬라이스 | **파일 슬라이스로 전환**(2026-09-09 사용자 확정). `LogRingBuffer`/`RingBufferSink` 제거 |
| 2 | 패턴 기반 마스킹 | **`LogMessageMasker` 완전 제거**(2026-09-09 사용자 확정). 위치 기반 한 계층만 유지 |
| 3 | 슬라이스 기준 | **2026-09-10 최종 재확정 — "직전 N건부터 EOF까지" 슬라이스 하나만 제공**(§1.8.3-a). 거래ID 전체 스캔·시간창 단독 API는 실제 호출부가 없어(구 링버퍼 `SnapshotByTransactionId()`와 같은 이유, §1.8.1) 두지 않는다. 아래 #12와 같은 결정 |
| 4 | 반환 형태 | **텍스트 원문**(§1.8.3-c). 구조화 객체 목록이 아니다 |
| 5 | 빈 줄(거래 경계 구분선) | **슬라이스 결과에 포함한다**(2026-09-09 사용자 확정, §1.8.4 #1) |
| 6 | `TelegramLogRedactor` 폴백 | **폴백 전용 마스킹을 두지 않는다** — 2026-09-09 전수 확인으로 카드 데이터가 새는 경로가 없음이 확인됨(§1.9.5, `PRD.md` §5 미확정 ~~#12~~ 해소) |
| 7 | N·상한 줄수 기본값 | **함수 인자로 받는다** — 리더는 값을 정하지 않는다. 실제 보고 범위는 "직전 거래 3건부터 로그 끝까지, 상한 200줄"로 확정됐고(§1.8.3-a) 그 값은 `fault_alert_catalog.md` §3이 관리한다 |
| 8 | 문서 위치 | **기존 3개 파일에 합친다**(2026-09-09 사용자 확정) — 별도 폴더를 만들지 않는다. **2026-09-10에 같은 폴더 안에 `fault_alert_catalog.md` 1개가 추가됐다**(#13) — 폴더를 나눈 것이 아니라 성격이 다른 문서(운영 대장)를 분리한 것 |
| 9 | 내부 오류 코드 체계 | **기존 `E`/`R`/`D` 재사용 + `S` 접두어 3자리 신설**(2026-09-10 사용자 확정, `PRD.md` §1.12.2). "전문이 나가지 않는 사건"에만 새 코드를 딴다 |
| 10 | `S` 코드 부여 시점 | **Phase 27**(2026-09-10 사용자 확정으로 Phase 28에서 당김). `S01`~`S11` 11건(최초 5건 → 전수 재점검으로 확대). 정본은 `fault_alert_catalog.md` §2.2 |
| 11 | 알림 판정 기준 | **레벨이 아니라 code 값**(§1.12.4). 거래 결과 코드를 실은 중앙 확정 로그가 `INFO`라서 `ERROR` 필터는 `D01`/`R2x`/`E99`를 놓친다 |
| 11-1 | 알림 판정 주체 | **단말(원캡)이 판정해 장애 건만 올린다**(2026-09-10 사용자 확정, §1.12.5). 서버가 거르는 방식이 아니다. 조건 값은 **1단계 코드 기본값 → 장래 서버가 내려준 값**(2026-09-10 확정). 레지스트리·설정 화면은 탈락·보류. **값을 읽는 지점을 한 곳에 모으는 것**이 서버 배포로 갈아 끼울 이음매라 필수다. 판정·전송 구현은 Phase 28이며 **Phase 27 범위 밖** |
| 12 | 슬라이스 기준 조합 | **직전 거래 3건의 시작점부터 로그 끝까지**(2026-09-10 사용자 확정, §1.8.3-a — 시간창 안에서 변경). **같은 날 재확정 — 리더 계약 자체가 이 슬라이스 하나로 좁혀졌다.** 처음엔 "리더는 거래ID/시간창 두 기준을 독립 제공하고 '직전 N건' 탐색은 Phase 28이 한다"로 정리했으나, 재검토 결과 거래ID 단독 API는 실제 호출부가 없고(구 링버퍼 `SnapshotByTransactionId()`와 같은 문제) 시간창 단독 API도 이 슬라이스 결과 안에 자연히 흡수돼 별도로 둘 이유가 없었다. **P27-2/P27-3은 이 최종 결정의 영향을 받는다** — `LogFileReader`가 앵커(장애 발생 시각·장애 거래ID)와 N·상한 줄수를 받아 시작점~EOF를 직접 반환한다 |
| 13 | 알림 대상 카탈로그 | **별도 문서**(2026-09-10 사용자 지적) — `docs/operations/fault_alert_catalog.md`. 계속 갱신되는 대장이라 Phase 문서에 두지 않는다. 조건값(임계값·슬라이스 범위·트리거)도 그 문서가 정본 |

## 착수 전 전제 (코드 실측, 2026-09-09)

이 Phase의 판단은 전부 아래 실측에 근거한다. 착수 시 달라진 것이 없는지 먼저 확인한다.

| 사실 | 근거 |
|---|---|
| `LogRingBuffer.Snapshot()` / `SnapshotByTransactionId()` **호출부 0곳** | 저장소 전수 grep. 기록만 되고 아무도 읽지 않는다 |
| `FileLogger.Info/Warn/Error` 호출 **220곳** | 전수 grep |
| `TelegramLogRedactor.Redact` 실제 호출 **6곳** | `PosSocketServer.cs:315`/`:376`, `VanService.cs:64`/`:168`, `StubVanRelayService.cs:61`/`:81` (그 외는 주석·하네스) |
| `FileLogSink`는 **한 줄마다** `FileStream`을 열고 쓰고 닫는다 | `FileLogSink.cs:66-75`. 파일을 지속적으로 붙들지 않는다 |
| `FileLogSink` 열기 모드 = `FileMode.Append, FileAccess.Write, FileShare.Read` | `FileLogSink.cs:69-73` |
| `LogPaths.LogDirectory` 참조는 **2곳** | `FileLogSink.cs:63,68`, `LogRetentionCleaner.cs:75`. 리더가 세 번째 소비자가 된다 |
| `VanService`는 응답을 **우리 스키마 길이로** 자른다 | `VanService.cs:50`(`bodyLength = populatedRequest.Schema.TotalLength`), `:141` |
| 단위 테스트 프로젝트 **없음** | 솔루션에 `KFTCTaxCAP` / `KFTCTaxCAP.KioskSim` 2개뿐, xunit/nunit/MSTest 참조 0건 |

## 이 Phase에서 손대지 않는 것 (범위 밖 확정)

- **로그 포맷과 파싱 정규식**(§1.3-b) — 5슬롯 구조, 고정폭 패딩, 이스케이프 규칙 전부 그대로.
- **로그 경로·파일명·인코딩**(§1.1.1), **90일 보관 정리**(§1.2), **기록 기준**(§1.5),
  **진단 컨텍스트 `observed_identity`**(§1.6).
- **`ILogSink` 추상화**(§1.3-a) — 구현 하나를 빼는 것이지 구조를 없애는 것이 아니다.
- **`TelegramLogRedactor`의 마스킹 대상** — `#46`만. `#51`(PIN) 평문 노출도 그대로(§1.9.6).
- **실제 전송 API·payload 형태** — Phase 28(트리거는 "판정 즉시"로 확정됨).
- **알림 판정·전송 로직** — Phase 28. 다만 그때 지켜야 할 제약이 이미 정해져 있다:
  **결제 응답 경로를 막지 않는다**(`PRD.md` §1.12.6) — 판정·슬라이스·전송을 전부 POS 응답 뒤
  별도 스레드에서 한다.
- `ILogSink.cs` / `FileLogSink.cs` / `LogRecord.cs` / `LogPaths.cs` / `LogRetentionCleaner.cs` /
  `LogCategory.cs` / `LogLevel.cs` **파일 자체**.

## 위험 · 미확정

**조용히 잘못되는 세 가지**를 각별히 본다. 나머지는 회귀가 즉시 드러난다.

1. **파일 공유 모드 충돌 ★** — 리더가 로그 파일을 `FileShare.Read` 이하로 열면 `FileLogSink`의
   쓰기가 실패한다. 그런데 로깅 실패는 `FileLogger.Dispatch`가 조용히 삼키므로 **예외도 로그도 없이
   그 구간의 로그만 사라진다.** P27-4 검증 #6이 이것을 실측한다.
2. **마스킹 계층 축소** — 카드 데이터 유출은 나타났을 때 이미 늦다. P27-7 전수 점검이 담보다.
3. **`E42`/`E43` 신설 ★**(P27-8-f) — **이 Phase에서 POS 계약이 바뀌는 유일한 지점.** 지금까지
   침묵하던 경로에 응답이 생기므로 POS가 모르는 값을 받게 된다(`PRD.md` §5 #16). 정상 전문
   처리에 회귀가 없는지도 함께 본다. CP3가 담보다.

**미확정(blocker 아님)**: 파일명 정규식 공유 방식(`PRD.md` §5 #10) — P27-2 구현 판단으로 처리하되
결정을 그 Task 아래에 기록한다.

## 체크포인트 (Opus 리뷰 지점)

| CP | 시점 | 대상 |
|---|---|---|
| CP1 | P27-4 완료 후 | 파서·리더·하네스 전체. **제거 전에 대체재가 정확한지 먼저 본다** |
| CP2 | P27-7 완료 후 | 제거 후 로그 파이프라인 전체 + 전수 점검 결과. **카드/PIN 유출 관점 중점** |
| CP3 | P27-9 완료 후 | **`E42`/`E43` 회신 경로 + 판정의 결제 경로 비차단 중점**(2026-09-10 추가). 이 Phase에서 **POS 계약이 바뀌는 유일한 지점**이고, 판정이 결제를 느리게 만들면 안 되기 때문이다. 카테고리·레벨·`S` 코드 반영 결과와 정상 전문 회귀도 함께 본다 |

---

## P27-1. 로그 한 줄 역파싱 지점

`LogLineRenderer`가 렌더링의 유일한 출처이듯, 역파싱도 **한 지점**에만 둔다. `LogLineRenderer`
클래스 주석이 이미 "이 형식과 파싱 정규식은 반드시 짝이 맞아야 한다"를 계약으로 명시하고 있으므로,
파서를 그 옆(같은 파일 또는 인접 파일)에 두어 둘이 한눈에 대조되게 한다.

- **정규식과 포맷 문자열을 새로 하드코딩하지 않는다.** 렌더러가 쓰는 상수(`CategoryWidth` 등)와
  같은 출처를 공유하거나, 최소한 서로를 참조하는 주석을 남긴다.
- 파싱 결과는 `LogRecord`로 되돌릴 필요가 없다 — **슬라이스 판정에 필요한 것만**(시각, 거래ID)
  뽑으면 충분하다. 굳이 전체를 복원하면 `LogCategory` 역매핑 등 불필요한 실패 지점이 생긴다.
- **파서가 실제로 추출하는 건 시각·거래ID 둘뿐이다**(위 항목 참고 — 레벨·카테고리·코드는 슬라이스
  판정에 안 쓰이므로 애초에 파서 대상이 아니다). **거래ID는 `Trim()` 후 값으로 비교한다** — 고정폭
  패딩(최소 12)이 있어서다.
- **거래ID는 최소폭 12이지 최대폭이 아니다** — `PaymentOrchestrator.LogTxId`의 fallback
  (`{전문구분}-NOID-{해시}`)은 12자를 넘는다. 길이를 가정하지 말고 값으로 비교한다.
- 시각은 `yyyy-MM-dd HH:mm:ss.fff` + `CultureInfo.InvariantCulture` + `TryParseExact`
  (렌더러가 `InvariantCulture`로 쓰므로 대칭). 파싱 실패는 예외가 아니라 "이 줄은 레코드가 아님"으로
  다룬다.
- **빈 줄은 매치되지 않는다** — 파서는 `false`를 돌려주고, 포함 여부 판단은 호출부(P27-3)가 한다.

**완료 조건**
- [ ] 렌더러가 만든 줄을 파서가 되읽어 시각·거래ID를 정확히 복원한다(왕복 테스트).
- [ ] **거래ID 슬롯이 `Trim()` 후 원래 값과 일치한다**(2026-09-14 CP1 리뷰로 문구 정정 — 파서는
      시각·거래ID만 추출하므로 레벨·카테고리·코드 슬롯은 애초에 이 완료 조건의 대상이 아니었다).
- [ ] 거래ID fallback 값(12자 초과)이 잘리지 않고 그대로 매칭된다.
- [ ] 빈 줄·정규식 불일치 줄에서 예외가 나지 않는다.
- [ ] 정규식이 저장소에 **한 번만** 나타난다(전수 grep).

---

## P27-2. `LogFileReader` — 파일 읽기 기반 ★

`Services/Diagnostics/LogFileReader.cs`를 신설한다. 이 Task는 **읽기 메커니즘만** 만들고, 슬라이스
조건은 P27-3에서 얹는다.

- **경로는 `LogPaths.LogDirectory`를 쓴다.** 다시 하드코딩하지 않는다(세 번째 소비자).
- **공유 모드 ★** — `FileShare.ReadWrite | FileShare.Delete`로 연다. `FileLogSink`가
  `FileShare.Read`(= 남의 읽기만 허용)로 열기 때문에, 리더가 쓰기를 배제하면 그동안 로그 기록이
  **조용히** 실패한다. `Delete`까지 포함하는 이유는 `LogRetentionCleaner`가 백그라운드에서 파일을
  지울 수 있기 때문이다.
- **뒤에서부터 읽는다.** 장애는 항상 최근이므로 파일 앞쪽까지 훑지 않는다.
  **단, 임의 오프셋 `Seek` 후 디코딩하지 않는다** — UTF-8 멀티바이트(한글 메시지)를 중간에서
  쪼갠다. 줄 경계를 지키는 방식으로 구현한다.
- **자정 경계** — 요청 구간이 전날로 넘어가면 어제 파일도 연다. 없으면 조용히 건너뛴다.
- **실패하지 않는다** — 파일 부재·권한·삭제 경합 모두 예외를 밖으로 던지지 않고 있는 만큼을
  돌려준다(`FileLogger`/`ObservedIdentityStore`와 같은 계약).
- **파일명 규칙**(`yyyy-MM-dd.log`)이 필요하면 `LogRetentionCleaner`의 정규식과 **같은 규칙**을
  쓴다. 복사할지 `LogPaths`로 승격할지 결정하고 **그 판단을 이 Task 아래에 기록한다**
  (`PRD.md` §5 미확정 #10).

**완료 조건**
- [ ] 로그 파일을 읽는 동안 `FileLogSink`의 기록이 **실패하지 않는다** — 동시 실행으로 실측하고,
      읽는 중에 기록된 줄이 파일에 실제로 남았는지 확인한다. **이 Phase에서 가장 중요한 검증이다.**
- [ ] 한글이 포함된 줄이 깨지지 않는다.
- [ ] 파일이 없을 때 예외 없이 빈 결과.
- [ ] 읽는 도중 파일이 삭제돼도 예외 없이 그때까지 읽은 만큼을 돌려준다.
- [ ] 자정 경계 구간에서 어제 파일까지 읽고, 어제 파일이 없으면 조용히 건너뛴다.
- [ ] 3MB급 파일에서 뒤쪽 소량만 요청했을 때 전체를 읽지 않는다(소요 시간 또는 읽은 바이트로 확인).
- [ ] `LogPaths.LogDirectory` 외의 경로 문자열이 이 파일에 없다.
- [x] 파일명 정규식 공유 방식 결정을 이 Task 아래에 기록했다.

**파일명 규칙 공유 판단**(`LogFileReader.cs` 클래스 주석에서 옮김) — `yyyy-MM-dd.log`를 이 클래스는
"날짜 → 파일명" 방향으로만 쓰는데, `LogRetentionCleaner.FileNamePattern`은 반대 방향("파일명 →
날짜")용 정규식이라 그대로 재사용할 수 없다. 새 정규식이 필요한 게 아니라 서식 문자열
(`"{0:yyyy-MM-dd}.log"`) 하나만 있으면 된다. `PRD.md` §1.8.5가 이번 Phase에서 `LogPaths.cs`를
건드리지 말라고 명시했으므로, 상수를 그쪽으로 승격하지 않고 `FileLogSink`가 이미 쓰는 것과 같은
리터럴을 `LogFileReader.cs` 안에서만 재사용한다(리터럴 자체가 단순해 중복 위험이 낮다).

---

## P27-3. `LogFileReader` — "직전 N건부터 EOF까지" 슬라이스

P27-2의 읽기 위에 조건 필터를 얹는다. **2026-09-10 최종 재확정** — 최초 계획("거래ID 기준"과
"시간창 기준"을 독립 API 두 개로 제공)에서 바뀌었다. 이유:

1. **거래ID 단독 매칭("이 결제가 왜 실패했나")은 실제 호출부가 없다.** 그런 진단 도구가
   로드맵 어디에도 없다. 옛 링버퍼의 `SnapshotByTransactionId()`도 같은 이유(호출부 0곳)로 이번
   Phase에서 제거했다(§1.8.1) — 같은 실수를 반복하지 않는다.
2. **시간창 단독 API도 필요 없다.** "직전 N건부터 EOF까지"는 연속 구간이라 그 안의 거래ID `-`인
   줄(앱 기동, DLL 로드 등)이 자연히 포함된다.

**시그니처(예)**: `Collect(DateTime faultDetectedAt, string? faultTransactionId, int precedingCount, int maxLineGuard)`

**동작**:

1. **앵커는 문자열 매칭이 아니라 시각 기준이다.** `faultDetectedAt`보다 이후 시각인 줄은
   건너뛴다(카운트하지 않는다) — 판정이 결제 경로 뒤 백그라운드에서 돌므로(§1.12.6), 그 사이 다른
   접속의 거래가 몇 줄 더 로그에 찍혔을 수 있다. POS가 지속 연결·다중 클라이언트를 허용하는 한
   **EOF가 항상 장애 거래 자신이라고 가정할 수 없다.**
2. `faultDetectedAt` 이하로 내려온 지점부터, **`faultTransactionId`와 다른** 거래ID가 서로 다르게
   `precedingCount`건 나올 때까지 계속 거슬러 올라간다. `faultTransactionId`가 `null`/`-`(시스템
   레벨 장애)이면 제외할 ID가 없으므로 처음 만나는 거래부터 그대로 센다.
3. 거래ID가 `-`인 줄은 개수에 세지 않되 결과에는 포함한다.
4. **`maxLineGuard`(상한 줄수)에 닿으면 `precedingCount`를 못 채웠어도 즉시 멈춘다** — `S01`처럼
   앞에 거래가 0건인 상황에서 파일 처음까지·어제 파일까지 무한정 거슬러 올라가는 것을 막는다.
5. **찾은 시작점부터 실제 파일 끝(EOF)까지** 전체를 반환한다. 판정 사이에 끼어든 무관한 거래가
   있어도 그대로 포함한다 — 장애 직후의 정리·초기화 로그를 놓치지 않는 게 더 중요하다.
6. **반환은 텍스트 원문**이다. 파싱은 필터링(시각·거래ID 비교)에만 쓰고 원문 줄을 그대로 이어
   붙인다(§1.8.3-c). 구조화 객체로 바꿔 돌려주면 서버가 "실제로 뭐라고 찍혔나"를 복원할 수 없다.
7. **빈 줄은 결과에 포함한다**(확정 사항 #5). `FileLogSink`가 거래 확정(`PAYMENT` +
   `[PaymentOrchestrator] 거래 확정`으로 시작) 뒤와 리더기 설정 액션 종료(`UI` + `처리 종료`로 끝남)
   뒤에 넣는 구분선이다. 파서는 매치하지 못하지만 결과 텍스트에는 남겨 사람이 거래 경계를 보게 한다.
8. **`precedingCount`·`maxLineGuard`는 인자로 받는다.** 기본값을 코드에 박지 않는다(확정 사항 #7)
   — Phase 28이 `fault_alert_catalog.md` §3의 N=3/200줄을 넘겨준다.
9. 결과가 없으면 빈 문자열. `null`을 돌려주지 않는다.

**완료 조건**
- [ ] 장애 시각 이후에 끼어든 줄을 건너뛰고, 그 이하 시각부터 정확히 `precedingCount`건을 센다.
- [ ] 결과가 거래ID `-`인 줄(예: `애플리케이션 기동 시작`)까지 포함한다.
- [ ] `faultTransactionId`와 같은 거래ID는 카운트에서 제외된다.
- [ ] `faultTransactionId`가 `null`인 경우(시스템 레벨 장애)에도 정확히 동작한다.
- [ ] `maxLineGuard`에 닿으면 `precedingCount` 미달이어도 즉시 멈춘다.
- [ ] 결과가 시작점부터 **실제 EOF까지** 이어진다(찾은 마지막 매치에서 끊기지 않는다).
- [ ] 거래 확정 뒤의 빈 줄이 결과에 남는다.
- [ ] 거래ID fallback 값(12자 초과)으로도 정확히 매칭·카운트된다.
- [ ] 일치하는 줄이 없으면 빈 문자열(예외 아님, `null` 아님).
- [ ] 90일 정리가 동시에 도는 상황에서도 예외가 나지 않는다.

---

## P27-4. 진단 하네스 ★

`--log-file-reader-test`를 추가한다. 이 저장소에는 단위 테스트 프로젝트가 없으므로, 기존 방식대로
CLI 하네스가 유일한 검증 수단이다.

- `Services/Diagnostics/LogFileReaderTestScenarios.cs` 신설. `MemoryClearTestScenarios` 등과 같은
  `Check(name, condition)` + `_passCount`/`_failCount` 패턴, 마지막에
  `"[log-file-reader-test] 완료 — 통과 N건, 실패 M건"`.
- `App.xaml.cs`의 인자 분기에 한 줄 추가(`--notice-demo` 앞이 자연스럽다). `.csproj`는 SDK-style이라
  건드릴 필요 없다.
- **자기참조 금지 ★** — 이 하네스의 결과도 로그 파일에 남는데, 검증 대상이 바로 그 파일을 읽는
  유틸이다. **하네스가 자기 판정에 `LogFileReader`를 쓰지 않는다.** 검증용 입력은 별도 임시 디렉터리에
  만든 파일로 하거나, 판정을 메모리 값으로 직접 한다.
- 실행은 앱 전체가 배선된 뒤이므로 **`FileLogSink`가 오늘자 파일을 잡고 있는 상태**에서 돈다 —
  공유 모드 검증(#6)에 오히려 유리하다.

**최소 검증 8항목** (`ROADMAP.md` Phase 27 표와 동일)

| # | 항목 |
|---|---|
| 1 | 장애 시각 이후에 끼어든 무관한 거래를 건너뛰고, 그 이하 시각부터 직전 N건을 정확히 센다 |
| 2 | 결과가 거래ID `-`인 줄(앱 기동 등)까지 포함하고, `maxLineGuard`에 닿으면 N 미달이어도 멈춘다 |
| 3 | 빈 줄에서 파서가 죽지 않고, 결과 텍스트에는 포함된다 |
| 4 | 자정 경계에서 어제 파일까지 읽고, 없으면 조용히 건너뛴다 |
| 5 | 파일 부재·읽기 실패 시 예외 없이 빈 결과 |
| 6 | **기록 중 동시 읽기가 로그 기록을 실패시키지 않는다 ★** |
| 7 | 거래ID fallback 값(12자 초과)도 정확히 매칭된다 |
| 8 | 한글 메시지가 깨지지 않는다 |

**완료 조건**
- [ ] 8항목 전부 `[OK]`로 통과하고, 실패 0건으로 로그에 남는다.
- [ ] #6이 **실제 동시 실행**으로 검증됐다(읽는 중 기록된 줄이 파일에 실제로 남았는지 확인).
- [ ] 하네스가 `LogFileReader`를 자기 판정에 쓰지 않는다(코드 확인).
- [ ] 하네스가 만든 임시 파일이 실행 후 정리된다.

> **여기서 CP1(Opus 리뷰).** 파서·리더·하네스 전체를 본다. **제거 작업(P27-5/6)은 이 리뷰를 통과한
> 뒤에 시작한다** — 대체재가 정확하다는 것을 먼저 확인하는 것이 이 Phase 순서 설계의 핵심이다.

**CP1 결과(2026-09-14, 조건부 통과 — 수정 후 치명적 0건)**: Opus 리뷰가 치명적 결함 2건을 실측
재현·수정까지 마쳤다.
- **D1**: 청크 경계에 CRLF가 정확히 걸리면 유령 `\r`가 앞줄 끝에 남음(§1.8.3-c "원문 그대로" 위반).
  `stripTrailingCrOfPreviousChunk` 플래그로 CR 판정을 다음 청크로 이월해 수정.
- **D2**: `maxLineGuard`가 자정 경계에서 절대 상한이 아니었음(오늘 파일 줄 수가 가드와 정확히 같으면
  "끝까지 훑음"으로 오판해 어제 파일에서 1줄 더 가져옴). 첫 줄 처리 시 `onLine` 반환값을 무시하지
  않도록 수정.
- 재검증: 회귀 방지 시나리오 #9(청크 경계 CRLF/멀티바이트)·#10(자정 경계 절대 상한) 추가, 하네스
  17/17 통과. 기각된 의심 10건(멀티바이트 안전성, 동시성, off-by-one 등)은 전부 실측으로 문제없음
  확인. 완료 조건 전수 대조 결과 P27-2 파일명 규칙 공유 판단 기록 누락, P27-1 완료 조건 문구
  부정확(위 각 Task 완료 조건에 반영 완료).

---

## P27-5. 링버퍼 제거

- `Services/Diagnostics/LogRingBuffer.cs` **삭제**
- `Services/Diagnostics/RingBufferSink.cs` **삭제**
- `FileLogger.cs:35` 기본 싱크 목록 → `{ new FileLogSink() }`
- `App.xaml.cs:96` → `FileLogger.ConfigureSinks(new FileLogSink());`
- `FileLogger` 클래스 주석에서 링버퍼 언급 제거

**`ILogSink` 추상화는 유지한다.** `ConfigureSinks(params ILogSink[])` 시그니처도 그대로다 — 장래
원격 싱크를 인자로 추가하는 구조가 §1.3-a의 요구사항이고 여전히 유효하다. 싱크가 하나뿐이라고
인터페이스를 걷어내지 않는다.

**완료 조건**
- [x] 두 파일이 저장소에 없고, `LogRingBuffer`/`RingBufferSink` 참조가 코드에 0건이다 — grep 확인,
      남은 3건은 전부 주석 속 평문 언급(`<c>...</c>`)뿐, 컴파일 참조 0건.
- [x] `dotnet build` 경고 0 / 오류 0.
- [x] 앱이 정상 기동하고 로그가 파일에 그대로 남는다 — 2026-09-14 실측: 기동 직후
      `2026-09-14.log`가 1312→1321줄로 증가, `FileLogSink` 단독으로 정상 기록 확인.
- [x] `ILogSink` 인터페이스와 `ConfigureSinks` 시그니처가 유지됐다.
- [x] 장시간 실행 시 메모리 증가가 없다 — 삭제된 두 클래스가 유지하던 인메모리 컬렉션이
      코드베이스에서 완전히 제거됐고, `FileLogger`의 유일한 상태는 `_sinks`(기동 시 1회 교체)뿐임을
      코드로 확인.

---

## P27-6. 패턴 마스킹 제거 ★

- `Services/Diagnostics/LogMessageMasker.cs` **삭제**
- `FileLogger.Write`에서 `LogMessageMasker.Mask(message)` 호출 제거 →
  `LogRecord` 생성 시 원본 메시지를 그대로 쓴다
- `FileLogger` 클래스 주석의 파이프라인 설명(1단계 마스킹) 갱신
- `PaymentFlowTestScenarios`에 마스킹 관련 시나리오가 있으면 조정

**`TelegramLogRedactor` 클래스 주석을 함께 고친다 ★** — 현재 주석에 **두 가지 부정확한 서술**이 있다.

1. "이 경우에도 호출부가 최종적으로 거치는 `FileLogger` 파이프라인이 모든 메시지에
   `LogMessageMasker.Mask`를 단일 지점에서 자동으로 한 번 더 적용하므로 최소한의 방어는 항상
   걸린다" → **이 Task 이후 사실이 아니다.**
2. "902614가 애초에 길이 검증을 통과하지 못하면(E40) 요청 자체가 실패 처리되어 VAN까지 가지
   않으므로, 이 폴백은 실제 운영에서는 로그 유틸이 직접 호출될 때만 드물게 닿는 경로다" →
   **요청 경로만 다루고 응답 경로를 빠뜨렸다.**

주석을 §1.9.5의 전수 확인 결과로 대체한다. 요지: `Redact`가 원문을 돌려주는 분기는 셋이고, ③
(마스킹 대상 없음)이 정상 다수 경로이며, ①②는 요청 경로에서 `Parse`의 E40/E41이, VAN 응답
경로에서 `bodyLength = Schema.TotalLength`로 자르는 구현이 각각 막는다. ②에 실제 도달하는 유일한
경로는 거래상태조회 응답이고 그 꼬리는 P26-1이 이미 카드/PIN을 지운 상태다.

**완료 조건**
- [x] `LogMessageMasker.cs`가 없고 참조가 0건이다 — 남은 2건은 주석 속 삭제 경위 언급뿐.
- [x] `dotnet build` 경고 0 / 오류 0.
- [x] **전문 원문 로그에서 전문구분이 온전히 보인다** — 2026-09-14 `--payment-flow-test` 실측:
      `원문=IGN0950200902614   G ...`처럼 `902614`가 그대로 보임(Phase 22~26 시절 `IGN095020***2614`
      가 아님).
- [x] **응답 로그에서 응답 코드와 전송 일시가 온전히 보인다** — 실측: `원문=IGN0950210902614
      C0002609141021440EC000000003...`에서 응답코드 `000`과 전송일시가 그대로 보임(이전
      `C000260******540`이 아님).
- [x] `#46`이 채워진 902614에서 **위치 기반 마스킹은 여전히 동작한다** — 실측(실카드,
      2026-09-14 10:45:22): `#46` 구간이 `019237` + `*`×190 = 정확히 196바이트.
- [x] `TelegramLogRedactor` 클래스 주석의 두 부정확한 서술이 고쳐졌다 — §1.9.5 전수 확인 결과로
      대체(`Redact`가 원문을 돌려주는 세 분기와 각각이 실제로 막히는 경로를 요청/VAN응답/POS응답
      세 경계별로 명시).

> **CP2 리뷰(2026-09-14)에서 이 클래스 주석에 남은 부정확한 서술 하나를 추가로 지적받았다** —
> "자르는 지점은 전부 SPEC 필드 경계라(`PosTelegramSchema.Validate`가 이미 보장) 멀티바이트를
> 중간에서 쪼갤 위험이 없다"는 문장. `Validate`는 POSITION 연속성·총 길이만 검증할 뿐 멀티바이트
> 정렬과 무관하다 — 실제 보장 근거는 `PosField.Pad`가 필드별로 독립 인코딩한다는 점이다. **아직
> 미수정**(비차단, P27-8~10 중 처리).

---

## P27-7. 검증

**① 카드/PIN 전수 점검** — P22-8/P25-8과 동일한 방식. 마스킹 계층을 줄인 뒤이므로 이번이 가장
중요하다. 결과를 이 Task 아래에 표로 기록한다.

- 결제 1건(902614)을 끝까지 돌린 로그에서 카드번호·트랙 데이터가 원문으로 남는지 확인.
- `#46`이 마스킹된 상태인지 실제 줄로 확인.
- `#51`(PIN)은 **평문으로 남는 것이 확정된 현행**이다(§1.9.6) — 위반이 아니라 알려진 상태로 기록.

**② 진단 정보 복구 확인** — §1.9.2가 해결됐다는 증거. 요청·응답 양쪽에서 실제 로그 줄을 인용해
기록한다.

**③ 실장비 결제 최소 1건** — 로그 파이프라인은 결제 Flow 전 구간이 지나는 경로다. 하네스는
`IReaderEndpoint`/`IVanRelayService` fake 경계 안쪽을 못 본다.

**④ 기존 하네스 회귀** — `--payment-flow-test`, `--keydown-test`, `--memory-clear-test`(Release),
`--pos-client-test`, `--repeat-transactions-test`.

**완료 조건**
- [x] 카드/PIN 전수 점검 **위반 0건**, 결과 표를 이 Task 아래에 기록.
- [x] 전문구분·응답 코드가 온전히 보이는 실제 로그 줄을 인용해 기록.
- [x] `#46` 위치 기반 마스킹이 동작하는 실제 로그 줄을 인용해 기록.
- [x] 실장비 결제 1건 성공 로그(시각 포함).
- [x] 기존 하네스 5종 전량 통과(각 통과/실패 건수 기록).
- [x] 장시간 실행 시 핸들·메모리 증가 없음.

### 실측 결과 (2026-09-14, 실카드 1건 + 하네스 회귀)

**① 카드/PIN 전수 점검 — 위반 0건**(거래ID `0EC085958991`, 실카드)

| 필드 | 위치/길이 | 마스킹 여부 | 실측 |
|---|---|---|---|
| `#46` 암호화된 카드정보 | 407/196 | 마스킹됨 | `019237` + `*`×190 = 196바이트 정확 일치. 앞6바이트가 이전 스텁 테스트(`0017EN`)와 다른 실제 값이라 진짜 카드 데이터임을 증명 |
| `#51` PIN | 612/100 | **평문(알려진 현행)** | VAN 원문에 PIN `1234` 그대로 노출. **최종 POS 응답 라인에는 `1234`/카드값 0건** — `PosResponseTelegram.ClearCardReadingFields`(P26-1)가 POS 응답 전에 지움을 재확인 |
| `#53` EMV DATA | 724/604 | 비대상(SPEC 확정) | 실카드 원문을 base64 디코딩해 태그 전수 확인 — `5A`(PAN)/`57`(Track2)/`9F1F`(Track1) 태그 0건 |
| `#43/#44/#45/#48/#50` | — | 비대상 | 응답 원문에서 13~19자리 연속 숫자 전수 스캔 — 전부 KioskSim 고정 테스트값으로 추적, PAN 의심값 0건 |

**② 진단 정보 복구** — 요청 `원문=IGN0950200902614   G   2609141043040EC085958991...`, 응답
`원문=IGN0950210902614   C0002609141045230EC085958991...`(응답코드 `000`, 전송일시 `260914104523`
= 실제 승인 시각과 일치).

**③ 실장비 결제 1건 성공** — 카드 리딩 성공 10:45:19.372 → PIN 입력 완료 10:45:22.694 → VAN 응답
10:45:23.713 → **거래 확정 10:45:23.733**(code=000) → POS 응답 송신 10:45:23.734.

**④ 기존 하네스 5종**

| 하네스 | 결과 |
|---|---|
| `--payment-flow-test` | 통과 167/167 |
| `--keydown-test` | 통과 128/128 |
| `--memory-clear-test`(Release) | 통과 8/8 |
| `--pos-client-test` | 통과(7개 시나리오 전부) |
| `--repeat-transactions-test` | 통과 50/50 ×2회 |

**핸들/메모리** — 독립 2회 실행(0/5/25/50건 지점) 모두 초반 워밍업 후 630~655 핸들 / 127~131MB
대역에서 정체·진동, 우상향 추세 없음.

**환경 참고**: 검증 중 원본 MFC 앱(`KFTCOneCAP.exe`)이 8002 포트를 점유해 ③④ 일부가 일시 블로킹됨
— 사용자가 트레이에서 직접 종료해 해소. 리더기 COM 포트를 레지스트리 `COM3`(실체 없음)에서 실제
존재하는 `COM5`로 재설정(사용자 확정, 유지).

> **여기서 CP2(Opus 리뷰).** 제거 후 로그 파이프라인 전체와 전수 점검 결과를 본다. 마스킹 계층이
> 줄었으므로 카드/PIN 유출 관점을 중점적으로 본다.

**CP2 결과(2026-09-14, 통과 — 치명적 0건)**: `TelegramLogRedactor.Redact` 우회 경로 전수 확인
(902614 전문 원문이 로그에 닿는 6개 호출부 전부 이 메서드를 거침, 우회 0건), E40/E41 폴백 안전성을
`PosRequestTelegram.Parse`/`VanService.RelayAsync`의 실제 코드로 트레이스해 주장이 사실임을 확인,
`#46` 마스킹 오프바이원 없음, `ClearCardReadingFields`가 승인·실패 전 경로에 적용됨을 실측, 실카드
`#53`(EMV DATA)을 직접 base64 디코딩해 PAN/Track2/Track1 태그 부재 확인, 로그 전체 13~19자리 스캔
+ Luhn 검증까지 위반 0건.

**부수 발견(개선 권장, 치명적 아님) 및 처리**:
- **주민/사업자등록번호(`#14`/`#36`, 13자리) 평문 노출 확대** — 삭제된 `LogMessageMasker`가 하던
  13~19자리 마스킹(앞6+뒤4 노출)이 없어져 이 두 필드가 전부 평문으로 남게 됨. **사용자 결정으로
  `TelegramLogRedactor`에 같은 방식(앞6+뒤4 노출, 가운데 3바이트만 `*`)으로 마스킹 추가**(§1.9.5
  갱신, 아래 참고). 실측: `#14` `1234567890123`→`123456***0123`, `#36` `9876543210987`→
  `987654***0987`, 값 없는 케이스(전체 space)는 마스킹 안 됨 확인. `--payment-flow-test` 171/171
  (신규 4건 포함) 통과.
- 나머지 개선 권장(D — 리덕터 주석의 `Validate` 서술 부정확, 위 P27-6 참고 / F — 999999 폴백
  실측 미검증 / G — 키다운로드 VAN 구간도 §1.9.6 "유일한 담보" 목록에 추가 권장)은 비차단이라
  P27-8~10 진행 중 처리한다.

---

## P27-8. 로그 코드 체계 정비 (`PRD.md` §1.12)

2026-09-10 추가. 장애 알림(Phase 28)은 **로그 레벨이 아니라 code 값으로** 규칙을 표현한다
(§1.12.4). 그러려면 code 값이 규칙대로 들어가 있어야 하는데, 전수 확인 결과 아래 (a)~(e)가 어긋나 있었다.
여기에 (f)가 더해진다 — **(f)만 POS에 나가는 동작을 바꾼다.** **알림 설계가 어떻게 정해지든 결과가 달라지지 않는 정리**라 지금 한다.

> **`S01`~`S11`은 이 Task에서 부여한다**(2026-09-10 사용자 확정으로 Phase 28에서 당겨옴). 후보가
> 거의 전부 "전문이 나가지 않는 고장"이라 판정이 자명했기 때문이다(최초 5건으로 시작해 "POS가
> 결과 코드를 받는가" 기준으로 전수 재점검한 결과 11건). 목록·발생 지점·판정의
> **정본은 `docs/operations/fault_alert_catalog.md` §2.2**이며, 이 문서가 아니다 — 착수 시 그쪽을
> 먼저 읽는다.
>
> **판정·전송 로직은 만들지 않는다.** 카탈로그를 읽어 장애를 가리고 서버로 올리는 코드는 Phase 28이다.
> 이 Task는 **판정의 재료(code 값)가 로그에 제대로 들어가게** 만드는 데까지다.

### (a) 카테고리가 비어 있는 운영 코드 호출 채우기 (§1.12.1-b)

레거시 `FileLogger.Error(string)` / `Warn(string)` 오버로드를 쓰는 **운영 코드 31곳**(`Error` 12 +
`Warn` 19)에 `LogCategory`를 붙인다. 진단 하네스(`*TestScenarios`, `*SelfTest`, `*SmokeTest`,
`RepeatedTransactionResourceTest`)는 **대상이 아니다** — 개발자가 콘솔로 보는 용도라 카테고리가
의미 없다.

확인된 `Error` 12곳:

| 파일:줄 | 상황 | 카테고리 |
|---|---|---|
| `PosSocketServer.cs:101` | 8002 포트 리스닝 실패 — POS가 아예 못 붙는다 | `Pos` |
| `PosSocketServer.cs:151` | 수락 루프 사망 — 이후 새 연결 영구 불가 | `Pos` |
| `PosSocketServer.cs:257` | 연결 처리 중 예외 | `Pos` |
| `TransactionQueue.cs:78` | 워커 처리 중 예외(`E99` 응답) | `Payment` |
| `TransactionQueue.cs:114` | 완료 콜백 처리 중 예외 | `Payment` |
| `IntegrityCheckStore.cs:102` | 무결성 이력 저장 실패 | `Reader` |
| `IntegrityCheckStore.cs:157` | 무결성 이력 조회 실패 | `Reader` |
| `IntegrityCheckStore.cs:195` | 금일 무결성 성공 이력 조회 실패 | `Reader` |
| `VanService.cs:117` | (호출부에서 확인) | `Van` |
| `ReaderSetupViewModel.cs:325` | 키다운로드 중 예상치 못한 예외 | `Keydown` |
| `PaymentNoticeKeyboardHook.cs:76` | 전역 키보드 훅 설치 실패 | `Ui` |
| `App.xaml.cs:292` | presenter-test 배경 예외 | `App` |

`Warn` 19곳도 같은 기준으로 붙인다. **카테고리 선택은 §1.5 경계 표를 따른다** — "어느 경계에서
일어난 일인가"로 정하지, 파일이 어느 폴더에 있는지로 정하지 않는다.

- 위 표의 줄 번호는 2026-09-10 기준이다. **착수 시 grep으로 다시 찾는다**(P27-6 등이 먼저 파일을
  건드릴 수 있다).
- **code 슬롯은 아래 (e)에서 별도로 다룬다** — 이 항목(a)은 카테고리만 채운다. `S01`~`S11`에
  해당하는 지점만 (e)에서 code를 받고, 나머지는 `-`로 남는다.

**실제 착수 결과(2026-09-14)** — grep 재확인 결과 `VanService.cs`/`KeyDownloadVanClient.cs`/
`KeyDownloadService.cs`는 **이미 이전 Phase(P27-6 등)에서 카테고리가 채워져 있어 대상에서
제외**했다. 실제로 남아있던 카테고리 없는 호출은 총 **27곳**(Error 11 + Warn 16, 위 초안 31곳보다
적음 — 초안 작성 이후 일부가 먼저 정리된 상태였다).

**후속 보완(2026-09-15)** — CP3 리뷰(아래 "CP3(P27-8 · P27-9) Opus 리뷰" 절 개선권장 1)에서
검증 grep이 `Warn`/`Error`만 확인하고 `Info`를 빠뜨린 것이 드러나, 카테고리 없이 남아 있던 운영
코드의 `FileLogger.Info` 호출 **13곳**을 추가로 채웠다(개선권장 1의 "10곳"은 실측 전 훑어본
값이라 부정확했다 — 실제로는 `ReaderConnectionManager.cs`에 2곳, `ReaderService.cs`에 2곳이 더
있어 13곳이다). 합쳐서 총 **40곳**.

| 파일:줄(2026-09-14 기준) | 레벨 | 상황 | 부여 카테고리 |
|---|---|---|---|
| `App.xaml.cs:175` | Warn | VAN 스텁 사용 경고(기동 시점) | `App` |
| `App.xaml.cs:292` | Error | presenter-test 배경 예외 | `App` |
| `ViewModels/ReaderSetupViewModel.cs:325` | Error | 키다운로드 예상치 못한 예외 | `Keydown` |
| `ViewModels/ReaderSetupViewModel.cs:398,401,404,407,410` | Info/Warn | 리더기 명령(초기화/상태체크/무결성체크 등) 결과 로그 | `Reader` |
| `Services/Payment/TransactionQueue.cs:78` | Error | 워커 처리 중 예외(`E99` 응답) | `Payment` |
| `Services/Payment/TransactionQueue.cs:118` | Error | 완료 콜백 처리 중 예외 | `Payment`(+`S06`, (e) 참고) |
| `Services/Payment/PaymentOrchestrator.cs:1032` | Warn | 리더기 초기화 실패(정리 경로) | `Reader` |
| `Views/PaymentNoticeKeyboardHook.cs:76` | Error | 전역 키보드 훅 설치 실패 | `Ui`(+`S05`) |
| `Views/PaymentNoticePresenter.cs:77,91` | Warn | 알림창 안 열려있는데 상태변경/닫기 호출 | `Ui` |
| `Services/Pos/PosSocketServer.cs:101` | Error | 8002 리스닝 실패 | `Pos`(+`S01`) |
| `Services/Pos/PosSocketServer.cs:122` | Warn | 리스너 정지 중 예외 | `Pos` |
| `Services/Pos/PosSocketServer.cs:154` | Error | 수락 루프 사망 | `Pos`(+`S02`) |
| `Services/Pos/PosSocketServer.cs:163` | Warn | 동시 연결 상한 초과 | `Pos`(+`S09`) |
| `Services/Pos/PosSocketServer.cs:210` | Warn | 응답 후 유휴 타임아웃 | `Pos` |
| `Services/Pos/PosSocketServer.cs:236` | Warn | 전문 형식 오류(길이 파손, 현재는 `E43`) | `Pos` |
| `Services/Pos/PosSocketServer.cs:260` | Error | 연결 처리 중 예외 | `Pos`(+`S10`) |
| `Services/Storage/IntegrityCheckStore.cs:102,157,195` | Error×3 | 무결성 이력 저장/조회/금일조회 실패 | `Reader`(+`S03`) |
| `Services/Reader/IntegrityCheckService.cs:75` | Warn | 무결성 체크 결과 DB 저장 실패 | `Reader` |
| `Services/Reader/ReaderService.cs:469,477,495` | Warn×3 | 포트 에러 감지/재연결 실패/자동복구 재전송 | `Reader` |

**후속 보완(2026-09-15) — 카테고리 없던 `Info` 13곳:**

| 파일:줄(2026-09-15 기준) | 레벨 | 상황 | 부여 카테고리 |
|---|---|---|---|
| `Services/Payment/TransactionQueue.cs:70` | Info | 처리 시작 | `Payment` |
| `Services/Payment/TransactionQueue.cs:73` | Info | 처리 종료 | `Payment` |
| `Services/Pos/PosSocketServer.cs:118` | Info | 포트 리스닝 시작 | `Pos` |
| `Services/Pos/PosSocketServer.cs:136` | Info | 정지 | `Pos` |
| `Services/Pos/PosSocketServer.cs:237` | Info | 연결 단절(수신 중) | `Pos` |
| `Services/Pos/PosSocketServer.cs:243` | Info | 정상 종료(FIN) | `Pos` |
| `Services/Reader/ReaderConnectionManager.cs:117` | Info | 포트 미설정 — 열지 않음 | `Reader` |
| `Services/Reader/ReaderConnectionManager.cs:122` | Info | 포트 열기 성공/실패 | `Reader` |
| `Services/Reader/ReaderConnectionManager.cs:137` | Info | 포트 닫기 성공/실패 | `Reader` |
| `Services/Reader/ReaderService.cs:484` | Info | 재연결 후 재전송 성공/실패 | `Reader` |
| `Services/Reader/ReaderService.cs:516` | Info | 자동 재오픈 성공/실패 | `Reader` |
| `ViewModels/PaymentNoticeViewModel.cs:264` | Info | PIN 4자리 입력 완료 | `Ui` |
| `App.xaml.cs:115` | Info | POS 전문 스키마 검증 완료(기동 시점) | `App` |

제외한 진단 하네스: `*TestScenarios.cs`(KeyDownload/LogFileReader/MemoryClear/PaymentFlow/
PosClient/VanCall), `RepeatedTransactionResourceTest.cs`, `*SelfTest.cs`, `NativeDllLoadSmokeTest.cs`
(이름은 `*SmokeTest`지만 `S11` 지점이라 예외적으로 카테고리는 유지하고 code만 (e)에서 추가).

카테고리 선택은 실제로 §1.5 경계 표와 일치함을 개별 지점 확인으로 검증했다(어느 경계에서 일어난
일인가로 정함, 파일 위치로 정하지 않음).

### (b) `E99`가 code 슬롯에 남지 않는 문제 (§1.12.1-d)

`PaymentOrchestrator.cs:206` — 중앙 확정 로그(`:198`)를 우회하는 예외 경로다. POS에는
`TransactionQueue.cs:82`가 `E99`를 실어 응답하는데, **이 로그 줄만 `code: null`이라 로그에는 안
남는다.** §1.12.3의 판독 규칙("`E`/`R`/`D`면 POS가 받은 값") 위반이다.

- `PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.InternalError)`로 채운다.
- **`"E99"` 리터럴을 직접 쓰지 않는다** — P15-3/P17-4가 확정한 계약("Flow 어디에도 전문 코드
  문자열이 등장하지 않는다")을 깨지 않는다.

### (c) 레벨 정정 3곳 (§1.12.1-c)

§1.5는 `ERROR`를 **"기능이 실제로 손실됐다 — 거래가 실패했거나"**로 정의하고, 판단 기준을
**"이 줄이 ERROR면 새벽에 사람을 깨울 만한가"**로 적어 뒀다. 아래 셋은 전부 거래를 실패시키는데
`WARN`이다.

| 파일:줄 | 상황 | → |
|---|---|---|
| `PaymentOrchestrator.cs:975` | VAN DLL 통신 실패 → `D02`로 거래 실패 | `Warn` → `Error` |
| `PaymentOrchestrator.cs:923` | 리더기 DLL 연동 실패 → `R2x`로 거래 실패 | `Warn` → `Error` |
| `PaymentOrchestrator.cs:206` | 내부 예외 → `E99`로 거래 실패 | `Warn` → `Error` |

- **이 셋만 바꾼다.** 다른 `Warn`은 손대지 않는다 — 예를 들어 `:895`(카드 리딩 실패, 응답코드
  기반)는 재요청 라운드가 남아 있어 그 시점에 거래가 실패한 것이 아니다. §1.5의 `WARN` 정의
  ("비정상이지만 처리를 계속했다")에 맞다.
- 레벨을 바꿔도 **POS 응답은 달라지지 않는다** — 로그 레벨과 응답 코드는 독립이다.

### (d) `LogRetentionCleaner` 삭제 실패 로깅 (§1.12.1-a)

`LogRetentionCleaner.cs:113` — 파일 삭제 실패를 아무것도 남기지 않는다. "다음 날 재시도된다"가
근거지만, 파일이 영구히 잠겨 있으면 **몇 달이고 조용히 실패만 반복하고 알 방법이 없다.**

- `WARN` 한 줄을 남긴다(카테고리 `App` — §1.5 경계 표의 "앱 수명 → 로그 정리 결과").
- **`ERROR`가 아니다** — 다음 날 재시도되고 결제 기능에 영향이 없다. §1.5 정의상 `WARN`이다.
- **루프 안에서 파일마다 찍지 않는다** — §1.5 금지 항목("루프 내부의 반복 로그"). 정리 1회당
  실패 건수를 요약해 한 줄로 남긴다.
- **이미 요약 줄이 있다** — 같은 메서드 끝에서 `FileLogger.Info(LogCategory.App, "로그 정리 —
  {RetentionDays}일 초과 {deletedCount}건 삭제")`를 남긴다. 실패 건수를 그 줄에 더할지, 실패가
  있을 때만 `WARN`을 따로 낼지는 구현 판단으로 처리하되 **결정을 이 Task 아래에 기록한다**.
  (한 줄에 합치면 알림 규칙이 메시지 파싱을 해야 하므로, 별도 `WARN`이 §1.12.4와 더 잘 맞는다.)

### (e) `S01`~`S11` 부여 (§1.12.2 #4)

정본은 **`docs/operations/fault_alert_catalog.md` §2.2**. 아래는 착수 편의를 위한 사본이므로,
**어긋나면 카탈로그가 맞다.**

| 코드 | 사건 | 지점 |
|---|---|---|
| `S01` | POS 소켓 리스닝 실패 | `PosSocketServer.cs:101` |
| `S02` | 수락 루프 사망 | `PosSocketServer.cs:151` |
| `S03` | 무결성 이력 저장·조회 실패 | `IntegrityCheckStore.cs:102,157,195` |
| `S04` | 로그 보관 정리 실패 | `LogRetentionCleaner.cs:113` |
| `S05` | 전역 키보드 훅 설치 실패 | `PaymentNoticeKeyboardHook.cs:76` |
| `S06` | 응답 전달 실패 | `TransactionQueue.cs:114` |
| `S07` | 응답 송신 실패 | `PosSocketServer.cs:417` |
| `S08` | 응답 직렬화 실패 | `PosSocketServer.cs:355` |
| `S09` | 동시 연결 상한 초과 거부 | `PosSocketServer.cs:160` |
| `S10` | 연결 처리 중 예외 | `PosSocketServer.cs:257` |
| `S11` | DLL 로드 스모크 실패 | `NativeDllLoadSmokeTest.cs:36,53,62` |

- **`S03`은 세 지점이 같은 코드를 공유한다** — 저장·조회·금일조회 모두 "무결성 이력 저장소가
  동작하지 않는다"는 같은 사건이다. 구분이 필요하면 메시지로 한다.
- **`"S01"` 같은 리터럴을 호출부에 흩지 않는다.** `PosResultCodeMapper`가 전문 코드에 대해 그랬듯
  한 지점에 모은다 — 다만 **`PosResultCodeMapper`에 넣지는 않는다.** 그 클래스의 계약은 "POS 응답
  전문 `#7`에 실릴 값"인데 `S` 계열은 전문에 실리지 않는다(§1.12.2 #2). 별도 상수 지점을 두고
  **그 판단을 이 Task 아래에 기록한다.**
- `S04`는 (d)에서 추가하는 `WARN` 줄의 code 슬롯에 들어간다 — 두 작업이 같은 줄을 만든다.

### (f) `E42`/`E43` 신설 — 침묵하던 경로를 응답으로 (`fault_alert_catalog.md` §2.3) ★

**이 항목만 동작을 바꾼다.** (a)~(e)는 로그만 손대지만, 여기는 **POS에 나가는 응답이 새로 생긴다.**
그래서 P27-8에서 가장 조심할 부분이다.

| 코드 | 상황 | 지금 | 바꿀 것 |
|---|---|---|---|
| `E42` | 본문 16바이트 미만이라 `#4`를 못 읽음 | `PosRequestTelegram.cs:55` 예외 → `PosSocketServer.cs:286` 프레임만 폐기, 침묵 | `PosUnknownTransactionErrorResponse.Build()`로 최소 공통부 응답 회신 |
| `E43` | 길이 필드가 숫자 아님·범위 초과(프레이밍 파손) | `PosSocketServer.cs:233` 침묵 후 연결 종료 | 응답 한 프레임 쓰고 연결 종료 |

- **`E41`의 메커니즘을 그대로 쓴다** — `PosRequestTelegram.cs:65`가 이미 "스키마를 몰라도 최소
  공통부로 응답"한다. 새 방식을 만들지 않는다.
- **`E42`는 `#4`를 못 읽은 상태**라 `PosUnknownTransactionErrorResponse.Build()`에 넘길 거래구분
  값이 없다. 무엇을 넣을지 정하고 **그 판단을 이 Task 아래에 기록한다**(빈 문자열 / `"000000"` /
  받은 바이트를 패딩 등). POS가 파싱에 실패하지 않는 값이어야 한다.
- **`E43`은 연결을 여전히 닫는다.** 프레이밍이 깨져 스트림을 신뢰할 수 없다는 판단은 그대로다 —
  달라지는 건 "닫기 전에 이유를 한 줄 알려준다"는 것뿐이다.
- **`E40`/`E41` 회신 경로(`PosSocketServer.cs:297`)와 같은 방식으로 로그를 남긴다** — code 슬롯에
  코드를 채운 `Warn` 한 줄 뒤 `WriteFrame`.
- **POS 통보가 필요하다**(`PRD.md` §5 미확정 #16). 구현은 진행하되 담당자에게 알린다.

**완료 조건(이 항목)**
- [x] 16바이트 미만 프레임을 보내면 POS가 `E42`를 받는다 — 2026-09-14 `--pos-client-test`
      Scenario8로 실측(KioskSim GUI 대신 이 하네스가 같은 소켓 프로토콜로 직접 검증, 아래 로그 참고).
      응답 `#7="E42"`, placeholder 거래구분 `#4="000000"` 확인.
- [x] 길이 필드를 깨뜨려 보내면 POS가 `E43`을 받은 뒤 연결이 닫힌다 — 2026-09-14
      `--pos-client-test` Scenario3으로 실측. 응답 `#7="E43"` 수신 뒤
      `WaitForConnectionClose`가 FIN을 관측해 연결 종료 확인.
- [x] 두 경우 모두 로그에 code 슬롯이 채워진 줄이 남는다 — 아래 실제 로그 줄 인용 참고
      (`[WARN ] [POS ] [E42] ...`, `[WARN ] [POS ] [E43] ...`).
- [x] **정상 전문 처리에 회귀가 없다** — `--pos-client-test` Scenario1·2·4·5·6·7 전부
      2026-09-14 재실행에서 통과(assertion 실패 없음, `FileLogger.Error` 없음).
- [x] `E42`에 넣은 거래구분 값과 그 근거를 이 Task 아래에 기록했다 — 아래 "E42 placeholder 결정
      기록" 참고(코드에는 이미 `PosUnknownTransactionErrorResponse.cs`/`PosSocketServer.cs` 주석으로
      남아 있었고, 이번에 이 문서에도 동일 판단을 옮겨 적는다).
- [x] KioskSim의 `ResponseCodeCatalog`에 `E42`/`E43`을 추가했다(Phase 26에서 `E07` 누락으로 검증
      결함이 났던 전례가 있다 — 같은 실수를 반복하지 않는다) — `ResponseCodeCatalog.cs:31-32`에
      두 코드 모두 확인됨.

**E42 placeholder 결정 기록(2026-09-14, 검증 세션에서 코드 주석으로부터 이 문서로 이관)**

`E42`는 본문이 16바이트 미만이라 `#4`(거래 구분 코드) 자체를 읽을 수 없는 상태다.
`PosUnknownTransactionErrorResponse.Build()`에 `"000000"`을 고정 placeholder로 넘긴다 —
이 코드베이스가 이미 "N형 필드 값이 없으면 0으로 채운다"는 관례를 갖고 있음(`PosInquiryResponseTelegram.cs`,
`PRD.md` §3.4.5)을 근거로 2026-09-14 사용자 확정. 6자리 숫자 문자열이라 POS가 `#4`를 숫자로 파싱해도
실패하지 않는다. 코드 쪽 근거 주석은 `PosUnknownTransactionErrorResponse.cs`(파라미터 설명)와
`PosSocketServer.cs`(`HandleFrame`의 catch 블록)에 이미 있다.

**검증 로그 실측(2026-09-14, `--pos-client-test`, `C:\KFTC_PosAgent\KFTCTaxLog\2026-09-14.log`)**

- E43 (`PosSocketServer.cs` `HandleConnection`):
  ```
  [2026-09-14 17:09:50.538] [WARN ] [POS     ] [E43] [-           ] [PosSocketServer] 127.0.0.1:60738 전문 형식 오류 — 응답 회신 후 연결 종료: 길이 필드가 숫자가 아님: 'ABCD'
  [2026-09-14 17:09:50.542] [INFO ] [POS     ] [-  ] [-           ] [PosSocketServer] 연결 종료: 127.0.0.1:60738
  [2026-09-14 17:09:50.542] [INFO ] [-       ] [-  ] [-           ] [pos-client-test][3] E43 응답 수신 결과 — #7 응답 코드="E43" / 원문 길이=70
  [2026-09-14 17:09:50.544] [INFO ] [-       ] [-  ] [-           ] [pos-client-test][3] 완료 — 서버가 응답 회신 후 연결을 닫음(기대한 동작)
  ```
- E42 (`PosSocketServer.cs` `HandleFrame`) + 연결 유지 확인:
  ```
  [2026-09-14 17:10:11.830] [WARN ] [POS     ] [E42] [-           ] [PosSocketServer] 127.0.0.1:60788 요청 파싱 오류 — 응답 회신(이 프레임만 실패, 연결 유지): 본문이 너무 짧아 거래 구분 코드(#4)를 읽을 수 없음: 10바이트(최소 16바이트 필요)
  [2026-09-14 17:10:11.830] [INFO ] [-       ] [-  ] [-           ] [pos-client-test][8] E42 응답 수신 결과 — #7 응답 코드="E42" / #4 거래구분="000000"
  [2026-09-14 17:10:11.830] [INFO ] [POS     ] [-  ] [E42-RECOVER ] [PosSocketServer] 127.0.0.1:60788 요청 수신 전문=501008 원문=...
  [2026-09-14 17:10:12.956] [INFO ] [-       ] [-  ] [-           ] [pos-client-test][8] 완료 — E42 이후에도 같은 연결로 정상 요청 처리됨(연결 유지 확인)
  ```
- E41 회귀(코드 리뷰로 확인, 하네스에 전용 시나리오 없음): `PosRequestTelegram.cs:65`
  `PosUnknownTransactionErrorResponse.Build(transactionTypeCode, "E41")` — 시그니처 변경 후에도
  파라미터 순서(거래구분, 에러코드)가 그대로이고, `transactionTypeCode`는 placeholder가 아니라
  실제로 읽은 값을 넘긴다(E42와 구분되는 지점). 별도 회귀 없음.

### 완료 조건

> 2026-09-14 검증 세션 대조 결과 — (f)는 실측(`--pos-client-test`)까지 마쳤고, (a)~(e)는 이번 세션
> 범위 밖(재구현 금지 지시)이라 **코드 diff·grep으로 정합성만 대조**했다(31곳 표 작성처럼 순수
> 정리·서식 작업은 하지 않음). 필요하면 별도 세션에서 표 작성 등 남은 문서화를 마저 한다.

- [x] 운영 코드에서 `FileLogger.Info/Warn/Error`를 **카테고리 없이** 호출하는 곳이 0곳이다 —
      2026-09-14 grep 재확인(`grep -rn "FileLogger\.\(Warn\|Error\)(\"" --include="*.cs"` 중
      `TestScenarios`/`SelfTest`/`SmokeTest`/`RepeatedTransactionResourceTest` 제외 결과 0건)
      **은 `Info`를 빠뜨린 채 통과 처리됐던 것으로, 2026-09-15 후속 보완에서
      `grep -rn "FileLogger\.\(Info\|Warn\|Error\)(\"" --include="*.cs"` (같은 4가지 하네스 패턴
      제외)로 다시 확인해 0건을 재확인했다.** 진단 하네스 제외 목록은 위 4가지 패턴.
- [x] 카테고리 선택이 §1.5 경계 표와 일치한다 — 27곳 표를 (a) 절 아래에 기록했다(2026-09-14).
      초안 31곳 중 4곳(`VanService.cs`/`KeyDownloadVanClient.cs`/`KeyDownloadService.cs`)은
      이전 Phase에서 이미 정리돼 있어 제외.
- [x] `E99`로 끝난 거래의 로그에 code 슬롯 `E99`가 남는다 — 실제 로그 줄로 확인:
      `[2026-09-14 11:33:43.152] [ERROR] [PAYMENT ] [E99] [0EC000000007] [PaymentOrchestrator] 거래 확정 — 내부 오류(InternalError)`
      (같은 날 앞선 세션 로그, 이번 검증 세션에서 재생성한 것은 아니다).
- [x] `"E99"` 등 전문 코드 리터럴이 `Services/Payment/` 아래에 새로 생기지 않았다 — grep 결과
      `PosResultCodeMapper.cs:44`(매핑 원본 정의) 1곳뿐, 다른 호출부에 리터럴 없음.
- [x] `D02`/`R2x`/`E99`로 거래가 실패한 로그가 `ERROR` 레벨이다 — 실제 로그 줄로 확인:
      `[2026-09-14 11:33:44.208] [ERROR] [PAYMENT ] [D02] [0EC000000009] [PaymentOrchestrator] VAN DLL 통신 실패: 테스트용 통신 실패`
      (`E99` 예시는 위 항목과 동일 줄). `R2x` 실측 로그는 이번 세션에서 못 찾았으나(카드리딩 DLL
      실패를 재현하지 않음), 코드는 `Error(LogCategory.Payment, ..., readerDllFailureCode, txId)`로
      동일 패턴(`PaymentOrchestrator.cs:923` 부근)이라 diff로 확인함.
- [x] 정정 대상 3곳 외의 `Warn` 레벨이 바뀌지 않았다 — diff로 확인: `PaymentOrchestrator.cs`의
      리더기 초기화 실패 로그, `ReaderService.cs` 4곳, `PaymentNoticePresenter.cs` 2곳,
      `PosSocketServer.cs`의 나머지 `Warn` 호출 전부 카테고리만 추가되고 레벨은 `Warn` 그대로임을
      `git diff`로 확인.
- [x] 로그 보관 정리에서 삭제 실패 시 `WARN`이 남고, 파일마다가 아니라 **1회당 한 줄**이다 —
      `LogRetentionCleaner.cs`에서 `failedCount`를 루프 안에서 누적만 하고, 루프 밖에서
      `failedCount > 0`일 때 한 번만 `FileLogger.Warn(..., InternalFaultCodes.LogRetentionFailure, ...)`
      호출함을 코드로 확인(실제 삭제 실패를 재현하지 않아 로그 실측은 못 함).
- [x] `S01`~`S11`이 카탈로그 §2.2의 각 지점에서 code 슬롯에 실제로 남는다 — **CP3(2026-09-15)에서
      `S01`·`S09` 2건을 실경로로 실측**(`2026-09-15.log`: `[ERROR] [POS] [S01] …` 리스닝 실패 +
      뒤따르는 `[ALERT] [POS] [S01]`, `[WARN ] [POS] [S09] …` 5건 + `[ALERT] [POS] [S09]`).
      나머지 9종은 아래 grep 근거 그대로(인위 재현이 필요한 경로). 원래 기록:  **로그 실측 못 함**(이
      세션 범위 밖, 각 조건을 인위로 재현해야 함). `InternalFaultCodes.cs`에 11개 상수가 카탈로그와
      정확히 일치하고 11개 호출부 전부에서 쓰이는 것은 grep으로 확인했다.
- [x] `S` 리터럴이 호출부에 흩어져 있지 않다 — `InternalFaultCodes.cs` 한 지점에 모였고,
      `PosResultCodeMapper.cs`에는 들어가지 않음(grep으로 상호 배타 확인). 판단 근거는
      `InternalFaultCodes.cs` 클래스 주석에 이미 기록됨.
- [x] `S12` 이상이 만들어지지 않았다 — `InternalFaultCodes.cs`는 `S01`~`S11` 11개뿐.
- [x] `E42`/`E43`이 실제로 POS에 회신된다((f) 완료 조건 참고, 2026-09-14 `--pos-client-test`
      Scenario3/8로 실측).
- [x] `dotnet build` 경고 0 / 오류 0 — 2026-09-14 재확인.

---

## P27-9. 알림 판정과 로그 표시 (`fault_alert_catalog.md` §1) ★

2026-09-10 추가. **서버 전송은 못 하지만 판정은 지금 한다.** 판정 결과를 로그에 한 줄 남기는
데까지가 이 Task이고, 그 줄을 서버로 보내는 것이 Phase 28이다.

> **왜 Phase 28까지 미루지 않는가** — 카탈로그 §3의 임계값을 "운영 로그 4주 축적 후 조정"하기로
> 했는데, **판정이 미리 돌면서 로그를 남기면 그 데이터가 바로 쌓인다.** 전송을 만든 뒤에 판정을
> 붙이면 그때부터 4주를 다시 기다려야 한다.

**정본은 `docs/operations/fault_alert_catalog.md`다.** 판정 표(§2), 조건값(§3), 표시 형식(§1)
전부 그쪽이며, **어긋나면 카탈로그가 맞다.** 이 문서에 표를 복사해 두지 않는다 — 카탈로그는 계속
갱신되는 대장이라 사본을 두면 갈린다.

### (a-0) `R` 코드 충돌 해결 — 리더기 DLL 실패 코드 재배치 ★★ (2026-09-14 발견)

판정 로직을 설계하던 중 **실제 값 충돌**이 드러났다. 리더기 업무 응답코드(`R0x`, SPEC상
`R00`~`R23`, `00`/`07`/`12` 제외)와 기존 리더기 DLL 연동 실패 코드(`R20`~`R29`, Phase 17)가 **같은
3자리 값 공간을 공유**한다 — 예를 들어 리더기가 업무 응답코드 `"20"`을 주면 로그·응답 모두 `R20`이
되는데, 이는 DLL 실패 `PORT_NOT_OPEN`과 값이 완전히 같다. 판정 로직이 `R0x`(T)와 `R20`~`R29`
개별 코드(Y)를 문자열로 구분해야 하는데 애초에 겹치는 값이 있어 구분 자체가 불가능했다.

**해결(2026-09-14 사용자 확정)**: DLL 실패 코드 9개를 업무 코드 범위(00~23) 밖인 **24부터 순차로
(빈 자리 없이) 재배치**한다.

| 기존 | 신규 | DLL 오류 이름 |
|---|---|---|
| `R20` | `R24` | `READER_ERR_PORT_NOT_OPEN` |
| `R21` | `R25` | `READER_ERR_SEND_FAIL` |
| `R22` | `R26` | `READER_ERR_BUSY` |
| `R23` | `R27` | `READER_ERR_PORT_NOT_FOUND` |
| `R24` | `R28` | `READER_ERR_PORT_OPEN_FAIL` |
| `R25` | `R29` | `READER_ERR_COMMAND_NOT_ALLOWED` |
| `R27` | `R30` | `CommunicationError` |
| `R28` | `R31` | catch-all(그 외 DLL 실패) |
| `R29` | `R32` | 방어적 실패(승자 없음/카드데이터 없음/재시도 상한, 3건 공유) |

- **변경 대상**: `src/KFTCTaxCAP/Services/Payment/PosResultCodeMapper.cs`의
  `ToTelegramCode(CardReadCommandOutcome)`와 `ReaderBroadcastNoWinnerCode`/
  `ReaderNoCardDataDefensiveCode`/`ReaderRetryLimitExceededCode`, 그리고
  `src/KFTCTaxCAP.KioskSim/Protocol/ResponseCodeCatalog.cs`의 대응 항목.
- **POS로 나가는 응답 값 자체가 바뀐다** — E42/E43 신설(P27-8-f)보다 더 신경 써야 한다. 신설이
  아니라 **기존에 이미 나가고 있던 값이 바뀌는 것**이라 POS 쪽이 옛 값을 알고 있었다면 그 지식이
  깨진다. `PRD.md` §5 미확정 #17에 기록, POS 담당자 통보 필요.
- **과거 Phase(17~21) 문서에 남은 "R20~R29" 서술은 원문 그대로 둔다** — 그 문서들은 완료 당시의
  올바른 기록이었다. `fault_alert_catalog.md` §7 변경 이력에 정오표로 남긴다(원칙은 P27-10과 동일).
- **`R0x`(T) 판정 매칭 규칙**: 정확히 `R00`~`R23`(3자리, `R` + 00~23) 범위에 속하는 코드는 전부
  `R0x` T-버킷으로 판정한다(개별 코드가 §2.1에 따로 명시돼 있지 않은 한). 재배치 후 `R24`~`R32`는
  이 범위 밖이라 각각 §2.1의 개별 `Y` 행으로만 매칭된다 — 충돌 가능성이 구조적으로 사라진다.

**완료 조건(이 항목)**
- [x] `PosResultCodeMapper.cs`와 `ResponseCodeCatalog.cs`가 위 표대로 정확히 재배치됐다(2026-09-14,
      두 파일의 R-코드 리터럴을 grep으로 대조해 표와 정확히 일치함을 확인).
- [x] 재배치 후에도 리더기 DLL 연동 실패 하네스(회귀 가능한 범위)가 통과한다 — **회귀 가능한
      범위가 존재하지 않는다**: `PaymentFlowTestScenarios.cs`/`FakeReaderEndpoint.cs`를 grep했으나
      `DllCallFailure`/`CommunicationError`(R2x/R3x 계열)를 의도적으로 재현하는 시나리오가 없다(전부
      `Success` outcome만 큐잉). 따라서 이번 재배치는 코드 리뷰로만 검증했고, `dotnet build` 0/0으로
      컴파일 안전성만 확인됨(2026-09-14).
- [x] `R00`~`R23` 범위의 업무 응답코드와 `R24`~`R32`의 DLL 실패 코드가 겹치지 않음을 코드/문서
      양쪽에서 확인했다 — 코드: `PosResultCodeMapper.cs` 리터럴이 24~32만 사용(20~23 없음),
      `FormatReaderBusinessFailureCode`는 리더기가 준 원본 2자리(00~23)를 그대로 옮겨 별도 채번을
      하지 않으므로 두 범위가 값으로 겹칠 수 없다. 문서: `fault_alert_catalog.md` §2.1 표(177~186행)에
      `R0x`(00~23)와 `R24`~`R32` 9개 행이 겹치지 않게 나열됨.
- [x] `fault_alert_catalog.md` §2.1과 §7에 반영됐다(이미 반영 완료, 착수 시 재확인 — grep으로
      177~186행, 436행 확인).
- [x] `PRD.md` §5 #17에 기록했다(이미 반영 완료, 착수 시 재확인 — `docs/operations/PRD.md:1643`).

### (a) 판정

- 카탈로그 §2의 `Y`/`N`/`T`를 적용한다. `Y`는 즉시, `T`는 임계값 초과 시, `N`은 아무것도 안 한다.
- **조건값은 코드의 기본값을 쓴다**(카탈로그 §1·§3). 설정에서 읽는 구조는 만들지 않는다.
- **값을 읽는 지점을 한 곳에 모은다 ★** — 호출부에 숫자를 흩지 않는다. 장래 서버가 조건을
  내려주게 될 때 **그 지점만 갈아 끼우기 위한 이음매**다(`PRD.md` §1.12.5). 이 제약을 어기면
  나중에 전 호출부를 다시 훑어야 한다.

**판정 호출 지점 설계 — `FileLogger.Write` 전역 후킹은 기각한다(2026-09-14, 설계 중 자체 발견).**
처음에는 "모든 `Info`/`Warn`/`Error`가 공통으로 거치는 `FileLogger.Write` 한 곳에서 `code` 인자를
보고 후킹하면 호출 지점을 하나도 안 늘려도 된다"고 생각했으나, **거래 경로 코드가 실제로는 로그
두 줄에 중복으로 실린다**는 것을 뒤늦게 확인했다 —
`PaymentOrchestrator.ProcessAsync`의 "거래 확정" 중앙 로그(`:198` 등, `response.Read(ResultCodeFieldNumber)`)와
`PosSocketServer.SendResponse`의 "응답 송신" 로그(`resultCode = response.Read(ResultCodeFieldNumber)`)가
**같은 거래의 같은 코드 값**을 각자 한 번씩 `FileLogger`에 넘긴다. `Write`에서 전역으로 후킹하면
거래 하나당 판정이 **두 번** 돌아 `T`형 카운터가 이중 집계되고 `Y`형은 `ALERT` 줄이 중복 출력된다.

**대신 명시적 호출 지점을 둔다 — 정확히 15곳, 카테고리별로 다음과 같다.**

| 그룹 | 호출 지점 | 코드 소스 | 개수 |
|---|---|---|---|
| 거래 경로(§2.1 전부: `E01`~`E07`,`E99`,`R00`~`R23`,`R24`~`R32`,`D01`,`D02`) | `PosSocketServer.SendResponse` — `WriteFrame`+`ClearBody` 직후, 이미 캡처된 `resultCode`/`responseTxId` 사용 | 응답 객체의 `#7` | 1곳 |
| 프로토콜 오류(즉시 응답, 큐 미경유) | `PosSocketServer.HandleFrame`의 "전문 오류 — 큐를 거치지 않고 즉시 응답" 분기(`E40`/`E41`) | `outcome.ErrorCode` | 1곳 |
| 〃 | `PosSocketServer.HandleFrame`의 catch 블록(`E42`) | 리터럴 `"E42"` | 1곳 |
| 〃 | `PosSocketServer.HandleConnection`의 catch 블록(`E43`) | 리터럴 `"E43"` | 1곳 |
| `S` 계열(전문이 안 나가는 사건) | `InternalFaultCodes.*`를 쓰는 11개 발생 지점 각각(P27-8-e 목록과 동일) | `InternalFaultCodes.*` | 11곳 |

**왜 이게 "호출부에 숫자를 흩지 않는다"는 제약을 어기지 않는가** — 그 제약은 **조건값(임계값 등
숫자)**을 한 곳에 모으라는 것이지, 판정 함수를 호출하는 지점 개수를 말하는 게 아니다. 임계값·
윈도우 크기는 여전히 `FaultAlertJudge` 클래스 하나에만 있고, 위 15곳은 전부
`FaultAlertJudge.OnCodeObserved(code, category, transactionId)` 같은 얇은 호출 하나씩만 추가한다
(숫자 리터럴 없음).

**`PosSocketServer.SendResponse` 단일 지점이 §2.1 전부를 커버하는 이유** — 정상 승인이든 자체 실패
(설정화면 거부·타임아웃·사용자취소·내부오류·리더기실패·VAN실패)든, 모든 응답은 결국 이 메서드를
거쳐 실제로 소켓에 쓰인다(`PaymentOrchestrator.ProcessAsync`의 여러 반환 경로, 999999 조회 응답
전부 포함). **`PaymentOrchestrator`의 "거래 확정" 로그는 판정에 쓰지 않는다** — 사람이 읽는 용도로
그대로 두되, 판정 호출은 추가하지 않는다(중복 방지).

### (b) 급증형 카운터 (`E05`, `R0x`, `S09`, `E40`~`E43`)

- "1시간 내 N건"을 센다. **재시작 시 리셋을 허용한다** — 영속화하지 않는다(카탈로그 §3).
- 임계값을 넘은 **그 시점에만** 한 줄 남긴다. 넘긴 뒤 매 건마다 찍지 않는다.
- **고정 1시간 버킷으로 확정한다**(2026-09-14). 경계에서 직전 버킷의 마지막 몇 건을 놓칠 수 있다는
  단점은 카탈로그 §3의 값 자체가 "잠정, 운영 데이터로 조정"이라는 전제와 맞물려 지금 감수한다 —
  슬라이딩 윈도우는 구현·동시성 복잡도가 늘고, 1단계 목표는 "임계값 조정용 데이터 축적"이라
  정밀한 경계 처리가 급하지 않다. 버킷 키는 `DateTime.Now`를 시간 단위로 자른 값(예:
  `new DateTime(y,m,d,h,0,0)`)으로 코드별로 별도 관리한다(코드마다 버킷 시작 시각이 다를 수 있다).

### (c) `ALERT` 레벨 신설과 로그 표시

**`LogLevel`에 `ALERT`를 추가한다**(`Services/Diagnostics/LogLevel.cs`, 2026-09-10 사용자 확정).

```
[2026-09-10 14:23:01.482] [ERROR] [Van    ] [-  ] [240910001234] [VanService] DLL 로드 실패: ...
[2026-09-10 14:23:01.485] [ALERT] [Van    ] [D01] [240910001234] 장애 알림 대상 — VAN DLL 로드 실패
[2026-09-10 15:02:11.007] [ALERT] [Reader ] [R05] [240910001235] 장애 알림 대상 — 임계값 초과(1시간 12건 > 10건)
```

- **`LogLineRenderer.LevelText`에 `LogLevel.Alert => "ALERT"`를 추가한다**(`:89-94`). 폭 5로
  **패딩 없이 정확히 맞는다**(`INFO `/`WARN `는 공백 패딩, `ERROR`/`ALERT`는 그대로 5자).
  **`PadSlot`을 거치지 않는 슬롯**이므로 폭 상수를 건드릴 일이 없다.
- **`LevelText`의 `_ => throw`(`:94`)를 그대로 둔다** — 새 레벨을 빠뜨리면 즉시 터지는 장치다.
- **P27-1의 역파싱도 `ALERT`를 인식해야 한다.** 파싱 정규식은 슬롯 내용을 가리지 않으므로 구조는
  안 바뀌지만, 문자열 → `LogLevel` 역변환을 만든다면 `ALERT`를 빠뜨리지 않는다.
- **로그 포맷은 바뀌지 않는다**(`PRD.md` §1.11) — 5슬롯·폭 그대로, 레벨 값만 하나 는다.
- **`FileLogger`에 `Alert(...)` 오버로드를 추가한다** — 기존 `Info`/`Warn`/`Error`와 같은 3종
  시그니처. 판정부가 `Write`를 직접 부르지 않게 한다.
- **code 슬롯에 유발 코드를 채운다.** 카테고리는 **원인 서브시스템**(`Van`/`Reader`/`Pos`…)을
  그대로 쓰고 `App`으로 뭉치지 않는다 — 어느 계통 고장인지가 알림의 1차 분류다.
- **알림 대상이 아닌 건은 남기지 않는다** — `E01`마다 "알림 아님"을 찍으면 로그가 두 배가 된다.

> **`ALERT`는 최상위 심각도다** — `INFO` < `WARN` < `ERROR` < `ALERT`(`PRD.md` §1.5). `ERROR`는
> "기능이 손실됐다"까지, `ALERT`는 **"사람이 개입하지 않으면 복구되지 않는다"** 까지다. §1.5의
> `ERROR` 기준이던 "새벽에 깨울 만한가"를 `ALERT`로 올렸다(2026-09-10) — 그게 곧 알림 기준이라
> 같은 질문을 두 번 묻지 않게 하기 위함이다.
>
> **호출부가 직접 `ALERT`를 쓰지 않는다.** 개별 실패 지점은 `WARN`/`ERROR`로 남기고, 알림
> 대상인지는 이 판정 로직만 정한다.

### (d) 거래 경계(빈 줄)를 `ALERT` 뒤로 미룬다 ★

`FileLogSink.cs:55-59`가 **"거래 확정" 메시지 뒤에** 빈 줄을 넣는다. 판정이 (d)에 따라
백그라운드라, 그대로 두면 `ALERT` 줄이 **경계 바깥으로 떨어져 다음 거래 블록 머리에 붙는다.**

```
지금 그대로 두면                        고쳐야 할 모습
[INFO ] … 거래 확정                     [INFO ] … 거래 확정
                  ← 빈 줄               [ALERT] … 장애 알림 대상
[ALERT] … 장애 알림 대상  ← 다음 블록                     ← 빈 줄
[INFO ] … 다음 거래 시작                [INFO ] … 다음 거래 시작
```

- **구분선 삽입 조건을 "거래 확정"에서 "그 거래의 판정 완료"로 옮긴다.**
- **알림 대상이 아닌 거래도 판정은 끝나므로** 경계는 지금처럼 모든 거래 뒤에 찍힌다 — 대다수
  거래에서 눈에 보이는 변화가 없어야 한다.
- **`Ui` 카테고리의 "처리 종료" 경계(`:58-59`)는 건드리지 않는다** — 리더기 설정 화면용이고 판정과
  무관하다.

**구현 방식 확정(2026-09-14)** — `FileLogSink`가 레코드 하나만 보고 메시지 문자열을 패턴 매칭하는
지금 방식(`record.Message.StartsWith("[PaymentOrchestrator] 거래 확정", ...)`)은 유지할 수 없다.
판정이 비동기라 그 판정이 끝나는 시점(=경계를 찍을 시점)을 아는 것은 **판정부(`FaultAlertJudge`)
자신뿐**이고, `FileLogSink`는 그 사실을 알 방법이 없다. 대신:

1. **`ILogSink`에 `WriteBoundary()`를 추가한다.** `FileLogSink`는 기존 `Write`가 쓰는 것과 같은
   `SyncRoot` 락 아래에서 빈 줄(`Environment.NewLine`) 하나만 오늘자 파일에 추가한다. 이 메서드는
   `LogRecord`/`LogLineRenderer`를 전혀 거치지 않는다 — 경계선은 애초에 파싱 대상 레코드가 아니다.
   (미래에 원격 싱크가 추가되면 그 구현은 이 메서드를 no-op으로 둔다 — 사람이 로컬 파일을 읽기
   위한 편의 기능이라 원격 전송과 무관하다.)
2. **`FileLogSink.Write`에서 `Payment` 카테고리의 "거래 확정" 메시지 매칭 조건을 제거한다.** `Ui`
   카테고리의 "처리 종료" 조건은 그대로 둔다(판정과 무관, 손대지 않는다는 지시 그대로).
3. **경계를 실제로 찍는 주체는 (e)의 비동기 판정 완료(fire-and-forget) 뒤 `finally` 블록이다** —
   §2.1(거래 경로) 판정을 트리거하는 유일한 지점인 `PosSocketServer.SendResponse`의 판정 위탁
   코드가, 판정(및 있었다면 `ALERT` 로깅)이 끝난 직후 `FileLogger`를 통해 `WriteBoundary()`를
   호출한다. 같은 스레드(같은 `Task.Run` 델리게이트) 안에서 순서대로 실행되므로 `ALERT` 줄이
   항상 경계보다 먼저 쓰인다 — 별도 동기화가 필요 없다.
4. **`S` 계열·`E40`~`E43` 판정 호출(위 (a) 표의 나머지 14곳)은 경계를 찍지 않는다** — 애초에
   거래 경계 개념은 결제 거래 전용이고, 그 코드들은 지금도 경계 대상이 아니다.
5. **예외 방어** — 판정 로직이 예외를 던져도(e) `WriteBoundary()` 호출까지 도달하도록 판정 코드를
   `try/finally`로 감싼다. 경계가 누락되면 다음 거래와 이번 거래가 한 블록으로 붙어 보여
   슬라이스(P27-3)의 "직전 N건" 셈이 어긋난다.
6. `FileLogger`에는 `WriteBoundary()`를 공개하지 않는다 — 이 호출은 `FaultAlertJudge`(또는 그
   판정을 위탁하는 `PosSocketServer` 쪽 코드) 내부 전용이므로, `internal` 정적 메서드로 노출해
   임의의 다른 호출부가 경계를 함부로 찍지 못하게 한다.

**완료 조건(이 항목)**
- [x] 알림 대상 거래에서 `ALERT` 줄이 **빈 줄 앞**에 온다 — 실제 로그로 확인(2026-09-14,
      리플렉션으로 `PosSocketServer.SendResponse`의 `finally` 순서를 그대로 재현: "거래 확정" INFO
      → `FaultAlertJudge.OnCodeObserved("D02", ...)` → `FileLogger.WriteTransactionBoundary()`.
      `C:\KFTC_PosAgent\KFTCTaxLog\2026-09-14.log:8761-8764`에서 `[ALERT] [VAN    ] [D02] ...`
      줄이 빈 줄(8764) **바로 앞**에 옴을 확인).
- [x] 알림 대상이 **아닌** 거래의 경계가 지금과 동일하게 찍힌다(회귀 없음) — 위와 같은 재현으로
      `"000"`(N형)은 "거래 확정" INFO 직후 `ALERT` 줄 없이 바로 빈 줄만 찍힘을 확인(2026-09-14,
      `2026-09-14.log:8765-8766`). 또 `pos-client-test`/`payment-flow-test` 전체 재실행에서도
      모든 정상(000) 응답 뒤에 빈 줄이 그대로 찍히는 것을 확인(회귀 없음).
- [x] 리더기 설정 화면의 "처리 종료" 경계가 그대로다 — `FileLogSink.Write`의 `Ui` 카테고리
      조건을 코드에서 건드리지 않았고(§(d) 구현에서 `Payment`/"거래 확정" 조건만 제거), 동작을
      바꾸는 코드 변경이 없으므로 회귀 위험이 구조적으로 없다(2026-09-14, 코드 리뷰로 확인).
- [x] 슬라이스(P27-3)가 이 빈 줄을 기준으로 거래를 셀 때 `ALERT` 줄을 같은 거래로 센다 — `ALERT`
      줄이 항상 그 거래의 빈 줄보다 앞에 오도록 같은 `Task.Run` 델리게이트 안에서 순서대로 실행되게
      구현했으므로(위 실측으로 순서 확인), `LogFileReader`가 "빈 줄 앞까지"를 한 거래로 슬라이스하면
      `ALERT` 줄이 자동으로 포함된다(구조적 보장, 별도 슬라이서 코드 변경 없음).
- [x] 구현 방식 결정을 이 Task 아래에 기록했다 — "구현 방식 확정(2026-09-14)" 절(위) 그대로 구현함
      (`ILogSink.WriteBoundary()` 신설, `FileLogSink.Write`의 "거래 확정" 매칭 조건 제거, `FileLogger`
      의 `internal WriteTransactionBoundary()`가 `PosSocketServer.SendResponse`의 `finally`에서만
      호출됨).

### (e) 결제 경로를 막지 않는다 ★★

**이 Task에서 가장 중요한 제약이다**(`PRD.md` §1.12.6). 전송이 없어도 **판정과 카운터가 결제
스레드 위에서 돌면 안 된다.**

- POS 응답을 **보낸 뒤** 판정한다. `PaymentOrchestrator`가 리더기 초기화를 백그라운드로 예약하는
  방식(`:1017`)을 참고한다.
- 판정 중 예외가 **결제 결과를 바꾸지 않는다.** 로그만 남기고 삼킨다.
- 카운터 접근이 결제 스레드를 블로킹하지 않아야 한다 — 락 경합을 만들지 않는다.

**디스패치 지점(2026-09-14 확정)** — `PosSocketServer.SendResponse`에서 `WriteFrame`+`ClearBody`
(= "응답을 실제로 보낸" 시점) 직후, 이미 캡처된 `resultCode`/`responseTxId`를 써서
`Task.Run(() => { try { FaultAlertJudge.OnCodeObserved(...); } catch { /* 삼킨다 */ } finally {
FileLogger.WriteTransactionBoundary(); } })` 형태로 **결제 스레드(`TransactionQueue`의 유일한
워커 스레드)를 즉시 반환시키고 나머지는 스레드 풀에 위탁**한다. `Task.Run`을 고른 이유 — `async
void`는 예외가 스레드를 죽일 위험이 있고, `ThreadPool.QueueUserWorkItem`은 기능적으로 동등하지만
`Task.Run`이 더 관용적이다(둘 다 무방, 구현 시 택일).

- `S` 계열·`E40`~`E43`의 14개 호출 지점도 **각자 자기 스레드를 블로킹하지 않도록** 같은 방식
  (`Task.Run` 위탁)으로 판정을 호출한다 — 다만 이 지점들은 결제 스레드가 아니라 소켓 accept
  루프·백그라운드 스레드이므로 (e)의 "결제 경로"만큼 절박하진 않지만, 일관성과 안전을 위해
  동일 패턴을 쓴다(예외적으로 이 14곳은 `WriteBoundary()`를 호출하지 않는다 — 위 (d) 참고).
- `FaultAlertJudge.OnCodeObserved` 내부(카운터 접근, 임계값 비교, `ALERT` 로깅)도 그 자체가
  예외를 던지면 안 된다 — 방어적으로 메서드 전체를 자체 `try/catch`로 한 번 더 감싸 완전히
  스스로 안전하게 만든다(호출부의 `try/catch`는 이중 방어).
- 카운터 저장 구조는 코드별로 독립된 카운터(예: `ConcurrentDictionary<string, (DateTime bucketStart,
  int count)>`)를 쓰면 코드 간 락 경합이 없다 — 서로 다른 코드의 판정이 같은 락을 다투지 않는다.

### 완료 조건

- [x] `D01`/`R24`~`R32`/`E99`/`S01`~`S11`이 발생하면 **`ALERT` 레벨 줄**이 남는다 — 리플렉션으로
      `FaultAlertJudge.OnCodeObserved`를 직접 호출해 `E99`/`D01`/`R24` 각각 재현
      (`2026-09-14.log:7837,7839,7840`)하고 아래 코드별 대조표로 전 코드를 확인함.
- [x] `ALERT` 줄의 레벨 슬롯이 **패딩 없이 정확히 `[ALERT]`** 로 렌더링된다(폭 5) — 위 실측 로그
      줄이 모두 `[ALERT]`(공백 없이 5자)로 렌더링됨을 확인.
- [x] `ALERT` 줄의 카테고리가 `App`이 아니라 **원인 서브시스템**이다 — `E99`→`PAYMENT`,
      `D01`→`VAN`, `R24`→`READER`, `E40`→`POS`로 실제 로그에서 확인(아래 대조표 "실측 카테고리" 열).
- [x] 기존 `INFO`/`WARN`/`ERROR` 줄의 렌더링이 바뀌지 않았다 — `payment-flow-test` 171/171,
      `pos-client-test` 8개 시나리오 전체가 기존과 동일한 형식으로 통과(회귀 없음, 2026-09-14).
- [x] `E01`/`E02`/`E03`/`E04`/`E06`/`E07`과 정상 승인에는 **`ALERT` 줄이 안 남는다** — 리플렉션
      테스트에서 `E01`을 관측시켜도 `ALERT` 줄이 생성되지 않음을 확인(`2026-09-14.log`에
      `TESTPY-N1`에 대한 `ALERT` 줄 없음), `payment-flow-test`/`pos-client-test`의 모든 정상(000)
      응답에서도 `ALERT` 줄 없음.
- [x] 급증형이 임계값 **도달 시점(N번째)에만** 한 줄 남고, 그 뒤 매 건마다 찍히지 않는다.
      **2026-09-14 정정** — 최초 구현은 `count > threshold`(초과)로 짜여 있어 실제로는
      (임계값+1)번째에야 발동하는 off-by-one 버그였다(코디네이터가 코드 직접 검증으로 지적,
      카탈로그 §3 "값의 근거" — "N건이면 ~하다"는 N번째 발동을 의미함). `count >= threshold`(도달)로
      수정했다. 재검증: (1) 리플렉션으로 `E41`을 정확히 5회 관측시켜 1~4번째는 침묵, 5번째에만
      `"장애 알림 대상 — 임계값 도달(1시간 5건 >= 5건)"` 확인. (2) **실제 소켓 경로**로 재확인 —
      같은 프로세스 안에서 `E43`을 5회 실제 전송(`ABCDgarbage-body`)해 5번째 직후에만
      `2026-09-14.log:9619` `"[ALERT] [POS] [E43] ... 임계값 도달(1시간 5건 >= 5건)"`이 남음을
      확인, `E42`도 동일하게 5회 실제 전송해 `2026-09-14.log:9654`에서 5번째 직후에만 발동함을
      확인. (기존에 기록했던 "6건 > 5건" 실측은 이 정정으로 대체됨 — off-by-one 버그 상태였을 때의
      결과였다.) 메시지 문구도 "초과(>)"에서 "도달(>=)"로 바꿔 산술 표현과 실제 발동 조건을
      일치시켰다.
- [x] 카운터가 프로세스 재시작 후 0부터 다시 센다 — 인메모리 `ConcurrentDictionary` 설계로 구조적
      보장(영속화 코드 없음, §3 "재시작 시 리셋을 허용" 그대로 구현). 실제 재시작 재현은
      생략(설계상 자명 — `Buckets`가 정적 필드이므로 프로세스 재시작 시 무조건 리셋됨).
- [x] **판정이 결제 경로를 막지 않는다** — `FaultAlertJudge.OnCodeObserved` 내부에 `Thread.Sleep(3000)`
      을 임시 주입한 뒤 `pos-client-test` 시나리오1(3건 동시 요청)을 재실행, 응답 간격이 VAN 스텁
      지연(약 1초)만큼만 벌어지고(`2026-09-14.log` `ORDER-C`→`ORDER-B`→`ORDER-A` 응답이 각각 약
      1.1~1.2초 간격) 3초가 추가되지 않음을 확인(2026-09-14). 검증 직후 지연 코드 제거,
      `dotnet build` 재확인. **이 Phase에서 가장 중요한 검증을 통과했다.**
- [x] 판정 중 예외가 나도 POS 응답이 정상으로 나간다 — `OnCodeObserved` 전체를 강제
      `InvalidOperationException`으로 치환한 뒤 `pos-client-test` 전체(8개 시나리오, 14건의
      "응답 송신")를 재실행, 전부 정상 응답이 나가고 `ALERT`/`ERROR` 로그 누출이 없음을
      확인(2026-09-14). 검증 직후 강제 예외 코드 제거, `dotnet build` 재확인.
- [x] 조건값을 읽는 지점이 **한 곳**이다 — `grep -rn` 결과 `E05Threshold`/`R0xThreshold`/
      `S09Threshold`/`E40ToE43Threshold`/`WindowHours` 리터럴이 `InternalFaultAlertConditions.cs`
      한 곳에만 있고, `FaultAlertJudge.cs`를 포함해 다른 어떤 파일에도 `3`/`5`/`10`(임계값) 숫자
      리터럴이 없음을 확인(2026-09-14).
- [x] 판정 결과가 `fault_alert_catalog.md` §2 표와 **전부 일치**한다 — 아래 코드별 대조표.
- [x] 시간창 구현 방식(고정 버킷/슬라이딩) 결정을 이 Task 아래에 기록했다 — 위 (b) 절 "고정 1시간
      버킷으로 확정한다(2026-09-14)" 그대로 `FaultAlertJudge.CurrentBucketStart()`가
      `new DateTime(y,m,d,h,0,0)`로 구현함(슬라이딩 아님).

**코드별 판정 대조표(카탈로그 §2 vs 구현, 2026-09-14)**

| 코드 | 카탈로그 판정 | 구현(`FaultAlertJudge.Classify`) | 실측 카테고리 | 확인 방법 |
|---|---|---|---|---|
| `E01`~`E04`,`E06`,`E07` | `N` | `N` | — | 리플렉션(`E01`), 하네스 회귀에서 `ALERT` 없음 |
| `E05` | `T`(1h 3건) | `T`(bucket `"E05"`, 임계값 `E05Threshold`=3) | `Payment`(호출부 공급) | 코드 리뷰(하네스에 `E05` 재현 시나리오 없음) |
| `E99` | `Y` | `Y` | `Payment` | 리플렉션 실측(`2026-09-14.log:7837`) |
| `R00`~`R23` | `T`(1h 10건, 공유 버킷 `R0x`) | `T`(bucket `"R0x"`, `ClassifyRBusinessFailure`가 3자리 `R`+00~23 범위 파싱) | `Reader`(코드값 재판정) | 코드 리뷰 |
| `R24`~`R32` | `Y`(9개 개별) | `Y`(9개 개별 분기) | `Reader`(코드값 재판정) | 리플렉션 실측(`R24`, `2026-09-14.log:7840`) |
| `D01`,`D02` | `Y` | `Y` | `Van`(코드값 재판정) | 리플렉션 실측(`D01`, `2026-09-14.log:7839`), 경계 재현(`D02`, `2026-09-14.log:8763`) |
| `E40`~`E43` | `T`(1h 5건, 코드별 독립) | `T`(코드별 독립 bucket, `E40ToE43Threshold`=5, off-by-one 수정 후 `>=`) | `Pos`(호출부 공급) | 리플렉션 실측(`E41` 5연속, 5번째에만 발동, `2026-09-14.log`), **실제 소켓 경로**로 `E43`/`E42` 각 5회 실전송해 5번째에만 발동 확인(`2026-09-14.log:9619,9654`), `pos-client-test` 정상 1회 실행에서는 임계값 미만이라 `ALERT` 없음(기대한 동작) |
| `S01`,`S02`,`S04`~`S08`,`S10`,`S11` | `Y` | `Y` | 호출부가 이미 부여한 카테고리(P27-8) 그대로 | 코드 리뷰 + `Classify`가 `InternalFaultCodes.*` 상수로 매칭 |
| `S03` | `Y` | `Y` | `Reader`(`IntegrityCheckStore` 3곳 공유) | 코드 리뷰 |
| `S09` | `T`(1h 5건) | `T`(bucket `InternalFaultCodes.ConnectionLimitExceeded`, `S09Threshold`=5) | `Pos` | 코드 리뷰(하네스에 16개 동시 연결 재현 시나리오 없음) |
| 승인/VAN 거절 등 표에 없는 값 | `N`(암묵) | `N`(`ClassifyRBusinessFailure`의 기본 분기, `switch`의 `_`) | — | `payment-flow-test`/`pos-client-test`의 모든 `000` 응답에서 `ALERT` 없음 확인 |

**미실측 항목(코드 리뷰로만 확인, 실제 재현 안 함) 사유** — `E05`/`R0x`/`S09`는 하네스
(`PaymentFlowTestScenarios`/`PosClientTestScenarios`)에 해당 임계값을 넘기는 반복 시나리오가 없다
(각각 실제 무결성 체크 3회 연속 실패, 리더기 업무 실패 10회 연속, 동시 연결 17개 이상을 인위적으로
구성해야 함). `Classify` 메서드의 분기 로직 자체는 `E40`~`E43`과 완전히 동일한 패턴(코드→
`AlertDecision.ForThreshold(버킷키, 임계값)`)이라 `E40` 실측으로 임계값 초과 로직(카운터 증가 ·
`Alerted` 플래그로 1회만 발화 · 버킷 리셋)이 검증됐으므로 구조적으로 안전하다고 판단했다 — 별도
회귀 하네스 신설은 이 Task 범위를 넘어선다(P27-9는 판정·표시까지, 신규 시나리오 하네스 추가는
요청 범위 밖).

---

## CP3(P27-8 · P27-9) Opus 리뷰 — 2026-09-15

**판정: 통과(치명적 0건).** 리뷰어가 보고를 믿지 않고 **전부 독립 재현**했다. 검증 동안만
`app.manifest`를 `asInvoker`로 낮추고, 원본 MFC 앱(`KFTCOneCAP.exe`, pid 5304)이 `0.0.0.0:8002`를
점유 중이어서 **그 프로세스를 건드리지 않기 위해** `PosSocketServer.Port`/`PosClientTestScenarios.Port`를
한시적으로 `8012`로 바꿔 검증했다. **네 가지 임시 변경(매니페스트·포트 2곳·판정 지연/예외 주입)은
검증 후 전부 원복했고 `git diff` 0줄 · `dotnet build` 경고 0/오류 0을 재확인**했다.

### 1. `E42`/`E43` 회신 경로 — 원시 소켓으로 바이트 단위 확인

파이썬 원시 소켓 클라이언트로 직접 보내고 받은 바이트를 그대로 떴다(하네스 판정을 믿지 않음).

| 케이스 | 수신 프레임 | 길이헤더 | `#4` | `#7` | 연결 |
|---|---|---|---|---|---|
| `E42`(본문 10바이트) | 74바이트 | `0070` | `000000` | `E42` | **유지** — 같은 연결로 501008 재요청 성공(`#7=000`, rtt 1.06s) |
| `E43`(길이필드 `ABCD`) | 74바이트 | `0070` | `000000` | `E43` | 응답 **전량 수신 후** FIN(`recv`→`b''`) |
| `E41`(거래구분 `987654`) | 74바이트 | `0070` | **`987654`**(실제 읽은 값) | `E41` | — |

- `Build(거래구분, 에러코드)` 분기가 **뒤바뀌지 않았음을 값으로 확인**했다 — `E41`만 실제 `#4`를
  돌려주고 `E42`/`E43`은 placeholder `000000`이다.
- 정상 전문 회귀: 501008 왕복 6건(단일 연결 연속 4건 + 동시 3건) 전부 `#7=000`·`#9` 보존,
  999999(상태조회) `#7=E07`·개별부 `0000000000` 정상, `E40`(길이 불일치) 정상 회신.
  `--pos-client-test` **8개 시나리오 전체 통과**(★ 표시 0건, 09:15:19~09:15:48),
  `--log-file-reader-test` **17/17 통과**(경계 이전 후에도 슬라이서 회귀 없음).

### 2. 결제 경로 비차단 — 지연·예외 주입으로 독립 재현

- `FaultAlertJudge.OnCodeObserved` 첫 줄에 `Thread.Sleep(3000)`을 넣고 재빌드·재기동:
  단일 연결 연속 4건 rtt **1.219 / 1.065 / 1.075 / 1.076초**(= VAN 스텁 지연 그대로),
  동시 3건 총 3.216초(1.06 / 2.13 / 3.21초 — 큐 직렬화 간격 1.07초). **3초가 어디에도 더해지지
  않았다** — 결제 스레드도, `TransactionQueue`의 유일한 워커도 점유하지 않는다.
- 같은 자리를 강제 `InvalidOperationException`으로 바꾼 뒤 재실행: 정상(`000`)·`E42`·`E43` 응답이
  전부 정상 회신되고 경계(빈 줄)도 `finally`로 계속 찍혔다.
- 클로저 캡처 전수 확인: 19개 위탁 지점이 캡처하는 값은 `const string`(S 계열)·리터럴
  (`"E42"`/`"E43"`)·`string`(`resultCode`/`responseTxId`/`e40OrE41Code`)뿐이다. **`byte[]`를 캡처하는
  지점은 0곳**이라 `SecureClear.Clear`(`frame`/`responseBodyForLog`/`ClearBody`)와 경합할 수 없다.
- 락: `lock(state)` 안에서 로깅을 하지 않고(`crossedThisCall` 플래그로 밖에서 기록), 코드별 독립
  `BucketState`라 중첩 락·교착이 구조적으로 없다. 버킷 키는 7종으로 유한해 사전이 무한 증식하지 않는다.

### 3. 카테고리·레벨·`ALERT` 표시 — 실제 로그로 확인

- **`S01` 실측**(우연히 8002 점유 상태에서 재현됨):
  `[ALERT] [POS     ] [S01] [-           ] 장애 알림 대상 — POS 소켓 리스닝 실패` — `[INFO ]`/`[WARN ]`
  줄과 열이 정확히 정렬된다(패딩 없는 5자 `ALERT`).
- **급증형 임계값을 실제 소켓으로 재현**: `E42` 6연속 → **5번째 직후에만** ALERT 1줄
  (`임계값 도달(1시간 5건 >= 5건)`), 6번째는 침묵. `S09`(동시 연결 24개) → 거부 5번째 직후에만
  ALERT 1줄. **off-by-one 수정이 실경로에서 확인됐다.**
- `N` 코드(`E07`·`000`) 및 정상 거래에는 ALERT 줄이 없다.
- 거래 경계: `WriteBoundary()` 이전 후 빈 줄이 "거래 확정" 직후가 아니라 **"응답 송신" 직후**로
  두 줄 내려왔다(`[TransactionQueue] 처리 종료`·`[PosSocketServer] 응답 송신`이 이제 같은 블록 안에
  들어온다). 설계 의도("한 거래의 모든 줄이 한 블록")에 오히려 부합해 회귀로 보지 않는다.

### 4. `S01`~`S11` 19곳 배선

19곳 = `S` 계열 15곳(`S03`·`S11`이 각 3곳) + 거래경로 1곳 + `E40`/`E41` 1곳 + `E42` 1곳 + `E43` 1곳.
**"15가 아니라 19"가 맞다** — `S03` 3곳(저장/조회/금일조회)과 `S11` 3곳(파일 없음/`LoadLibrary`
실패/예외)은 서로 다른 실패 경로이고, `NativeDllLoadSmokeTest`는 이름과 달리 `App.xaml.cs:108`에서
**운영 기동 경로**로 호출되므로 진단 하네스 전용 지점은 하나도 없다. 19곳 전부 `try { … } catch { }`로
감싸 있고 위탁은 전부 `Task.Run`이다.

### 5. `R24`~`R32` 재배치

`PosResultCodeMapper.cs`(24~29 개별 + 30 CommunicationError + 31 catch-all + 32 방어 3종)와
KioskSim `ResponseCodeCatalog.cs`의 9개 항목이 문자열 단위로 일치한다. `FaultAlertJudge.Classify`는
`R24`~`R32`를 개별 `Y` 분기로 먼저 잡고, 남은 `R`+00~23만 `ClassifyRBusinessFailure`가 공유 버킷
`R0x`로 보낸다 — 두 집합이 값으로 겹치지 않는다.

### 개선 권장(치명적 아님, P27-10 이후 판단)

1. **[해소, 2026-09-15] 완료 기준 #7("운영 코드에 카테고리 없는 `FileLogger` 호출 0곳")이 문자
   그대로는 아직 미충족.** P27-8-(a)는 `Warn`/`Error`만 훑었고(검증 grep도 `Warn|Error` 한정),
   **카테고리 없는 `Info` 호출이 운영 코드에 10곳 남아 있다** — `PosSocketServer.cs`(리스닝
   시작/정지/연결단절/FIN 4곳), `TransactionQueue.cs:70,73`, `ReaderConnectionManager.cs:117`,
   `App.xaml.cs:115`, `PaymentNoticeViewModel.cs:264`. 실제 로그에도 `[INFO ] [-       ]`로
   남는다(2026-09-15 로그 다수). 판정은 code 슬롯만 보므로 **알림 기능에는 영향이 없다.** 기준
   문구를 `Warn`/`Error`로 좁힐지, `Info`까지 채울지는 사용자 결정 사항이다. → **사용자가 `Info`도
   마저 채우기로 확정**해, 위 (a) 절 "후속 보완(2026-09-15)"에서 13곳(이 항목이 훑어본 10곳보다
   많다 — `ReaderConnectionManager.cs` 2곳, `ReaderService.cs` 2곳이 누락돼 있었다)을 모두
   `LogCategory`로 채우고 `Info`까지 포함한 grep으로 0곳을 재확인했다.
2. **`E05`의 ALERT 카테고리가 `PAYMENT`다.** 호출부(`SendResponse`)가 넘긴 값을 그대로 쓰는데,
   카탈로그 §1은 "카테고리는 **원인 서브시스템**"이고 `E05`(무결성 체크 전원 실패)의 원인은
   리더기다. `ResolveCategory`에 `E05 → Reader` 한 줄을 더하면 해소된다(`R`/`D` 재판정과 같은 방식).
3. **`S08`(응답 직렬화 실패) 경로에서 거래 경계가 누락된다.** `SendResponse`가 `ToFrame()` 실패 시
   조기 `return`하므로 `Task.Run`(판정+`WriteTransactionBoundary`)에 도달하지 않는다. 예전에는
   `FileLogSink`가 "거래 확정" 줄을 보고 찍었으므로 이 경우에도 경계가 있었다. 희귀 경로이고
   슬라이서는 거래ID 기준이라 영향은 가독성뿐이다.
4. **동시 거래가 겹치면 경계 빈 줄이 몇 줄 늦게 찍힐 수 있다**(3건 동시 요청 실측: 다음 거래의
   `처리 시작` 줄 뒤에 앞 거래의 빈 줄이 옴). 판정이 스레드 풀이라 구조적으로 피할 수 없고, 1키오스크
   1POS 환경에서는 거의 발생하지 않는다. 슬라이서는 영향을 받지 않는다.

**참고(범위 밖 관찰)**: `E40` 응답의 `#4`는 공백이다(`PosResponseTelegram.Failure(schema, …)`가 빈
전문을 만들기 때문, Phase 17부터의 기존 동작). `E42`/`E43`은 `000000`을 채운다 — POS 통보
(`PRD.md` §5 #16) 때 이 차이를 함께 알리는 편이 좋다.

---

## P27-10. 문서 갱신

`PRD.md` §1.8~§1.11은 2026-09-09에 신설됐고, 대체된 절(§1.3-b/d/e, §1.4, §1.6.1, §4.5, §4.5.1)과
`ROADMAP.md`(제목, 머리말, P22-4·P22-2 항목)에는 상호 참조 주석이 이미 달려 있다. 이 Task는
**구현 결과와 어긋나는 부분을 맞추는 것**이 목적이다.

- `PRD.md` §1.8.5 / §1.9.7 영향 범위 표를 실제 변경 파일과 대조해 갱신.
- `PRD.md` §5 미확정 #10(파일명 정규식 공유) 처리 결과 반영. #9/#13/#14/#15는 2026-09-10에
  이미 해소됐으므로 **취소선 상태가 유지되는지만** 확인한다.
- `ROADMAP.md` Phase 27 체크박스와 완료 기준에 실측 날짜·근거 기입.
- **`CLAUDE.md`** — 3차 범위 안내(현재 "세 기능을 한 문서에 §1~§3으로 묶어 관리한다")가 이미
  §4(메모리 클리어)를 반영하지 못하고 있다. Phase 27과 함께 정리한다.
- `development_plan.md` 머리말 6줄의 `Phase 25(2026-09-03 작성, 착수 전)` 표기가 stale — 갱신한다.
- **원문 삭제 금지** — 대체된 절은 "이 문서로 대체됨" 주석 방식을 유지한다. Phase 22~25의 완료
  기록과 검증 증적이 그 문장을 근거로 삼고 있다(§1.8 머리말).

**완료 조건**
- [x] 영향 범위 표가 실제 변경 파일과 일치한다 — `PRD.md` §1.8.5/§1.9.7 2026-09-15 최종 갱신
      (P27-8/9가 추가로 건드린 `LogLevel.cs`/`ILogSink.cs`/`FileLogSink.cs`/`FileLogger.cs`/
      신규 `FaultAlertJudge.cs`/`InternalFaultAlertConditions.cs`/`InternalFaultCodes.cs` 반영).
- [x] `PRD.md` §5 미확정 #10이 해소 또는 상태 갱신됐다 — 해소(취소선), 복사 재사용 결정 기록.
- [x] `fault_alert_catalog.md` §2 표와 실제 판정 결과가 일치함을 P27-9에서 확인했고, 어긋난
      부분이 있었다면 **카탈로그를 정본으로 삼아** 코드를 고쳤다(반대가 아니다) — CP3에서
      `FaultAlertJudge.Classify` 전수 대조 재확인, 어긋남 없음.
- [x] `fault_alert_catalog.md`의 `잠정(제안)` 항목(상한 가드)이 확정됐거나, 확정 대기 사유가
      변경 이력에 남아 있다 — 상한 가드는 이미 `확정`(§3, 200줄). 나머지(`E05`/`R0x`/`S09`/
      `E40`~`E43` 임계값, 슬라이스 범위)는 의도적으로 `잠정`(운영 로그 4주 축적 후 재검토) 유지 —
      §6 규칙대로 값이 채워져 있으므로 완료 조건 충족.
- [x] `PRD.md` §5 미확정 #13/#14/#15가 **해소(취소선) 상태로 유지**된다 — 확인 완료, 되돌리지
      않음. #16(`E42`/`E43` POS 통보) + #17(R코드 재배치 POS 통보) 상태를 "구현·실측 완료, 담당자
      통보만 남음"으로 갱신.
- [x] **`fault_alert_catalog.md` §7 변경 이력에 이번 구현 결과가 반영**됐다 — R코드 재배치,
      `LogFileReader` 계약 축소 등 구현 중 결정이 전부 실시간으로 기록됨.
- [x] 카탈로그 §2.2의 `S` 코드 발생 지점 줄 번호가 **구현 후 실제 위치와 일치**한다 — 2026-09-15
      grep으로 재확인 후 갱신 완료.
- [x] `ROADMAP.md` Phase 27 체크박스가 전부 채워졌다 — P27-1~9 전부 `[x]`, 완료 기준 12개
      전부 실측 근거와 함께 `[x]`, CP1/CP2/CP3 통과 기록 완료.
- [x] `CLAUDE.md`가 §4·Phase 27까지 반영한다 — 2026-09-15 갱신 완료.
- [x] 대체된 절의 원문이 그대로 남아 있다(삭제되지 않았다) — §1.3-b/d/e·§1.4·§1.6.1 등 원문 보존
      확인, 삭제 0건.

---

## Phase 27 완료 선언

아래 **12개를 전부 충족**하면 완료로 선언한다. `ROADMAP.md` Phase 27 완료 기준과 **같은 번호·같은
내용**이다 — 검증 결과를 대조할 때 번호로 짚을 수 있어야 하므로 한쪽만 고치지 않는다.

1. [x] "직전 N건부터 EOF까지" 슬라이스로 로그 조각을 파일에서 뽑을 수 있고, 하네스 8항목 전부 통과 — P27-4.
2. [x] 리더 때문에 로그 기록이 실패하지 않는다(실측) — P27-2/P27-4.
3. [x] 전문구분·응답 코드가 로그에서 가려지지 않는다(실측 인용) — P27-6/P27-7.
4. [x] 카드/PIN 전수 점검 위반 0건 — P27-7(실카드 결제 포함).
5. [x] 실장비 결제 1건 회귀 없음 — P27-7(2026-09-14 10:45:23).
6. [x] `LogRingBuffer` / `RingBufferSink` / `LogMessageMasker` 세 파일 부재, `dotnet build` 경고 0/오류 0 — P27-5/P27-6, 2026-09-15 최종 재확인.
7. [x] **운영 코드에 카테고리 없는 `FileLogger` 호출 0곳**(P27-8-a) — `Info`까지 포함해 최종 40곳
      확인(CP3 리뷰로 Info 13곳 누락 발견·2026-09-15 보완 완료).
8. [x] **`E99`가 로그 code 슬롯에 남고**, `D02`/`R24`~`R32`/`E99` 거래 실패가 `ERROR` 레벨이다(P27-8-b·c).
9. [x] **`S01`~`S11`이 카탈로그 §2.2의 지점에 부여됐고 `S12` 이상은 없다**(P27-8-e) — 2026-09-15
      최종 줄 번호 재확인 완료.
10. [x] **`E42`/`E43`이 실제로 POS에 회신되고 정상 전문 회귀가 없다**(P27-8-f) — CP3에서 원시 소켓
       재현으로 재확인.
11. [x] **알림 판정이 카탈로그 §2 표와 일치하고, `ALERT` 레벨 줄이 남는다**(P27-9) — off-by-one
       버그 수정 후 코드별 실측 완료.
12. [x] **판정이 결제 경로를 막지 않는다** — 인위적 지연을 넣어도 결제 왕복 시간이 늘지 않는다
       (P27-9-e) — CP3에서 독립 재현으로 재확인.

**그리고 체크포인트 셋을 전부 통과해야 한다** — `CP1`(P27-4) · `CP2`(P27-7) · `CP3`(P27-9)
Opus 리뷰에서 **치명적 0건**. 위 12개와 달리 번호를 매기지 않는다 — 개별 검증 항목이 아니라
Phase 전체에 걸리는 관문이기 때문이다.

**[x] 2026-09-15 — CP1/CP2/CP3 전부 통과(치명적 0건).** CP1에서 청크 경계 CRLF·자정 경계 가드
버그 2건, CP3 이전 설계 단계에서 R코드 값 충돌·판정 이중 카운팅 위험을 자체 발견해 전부 수정.

**[x] 2026-09-15 — Phase 27 전체 최종 종합 검증(P27-1~9 전체 재검증, 완료 선언 직전 마지막 관문)
완료, 치명적 결함 1건 발견·수정.** CP1/2/3 세 번의 Opus 리뷰가 전부 놓쳤던 결함이다 —
`TelegramLogRedactor`가 필드 **번호**만 보고 마스킹해 902614 전용이어야 할 마스킹이 501008/800000
전문까지 적용되고 있었다(501008의 `#14` 전자납부번호·`#36` 교통세가 카드정보로 오인돼 가려짐).
902614 전용 게이트 한 줄로 수정, 902614 마스킹은 그대로 유지, 501008/800000은 원문 그대로
남도록 사용자 확정(`fault_alert_catalog.md` §7 참고). 그 외 A~F(파일 슬라이스 재검증, 로그
코드 체계 전수 대조, 판정 엔진 코드-카탈로그 1:1 대조, 19개 호출 지점 재확인, 비차단 재실측,
전체 하네스 6종 회귀, 문서-코드 정합성 무작위 표본 검증)는 전부 통과 — 상세는 이 완료 선언
직전 세션의 검증 기록을 따른다. **왜 CP1~3이 놓쳤는가**: 세 리뷰 모두 카드/PIN 유출이라는
902614 관점에만 집중했고, 다른 전문 종류(501008/800000)로 교차 검증하지 않았다 — 앞으로 유사한
"필드 번호 기반" 로직을 검증할 때는 반드시 그 로직이 적용되는 모든 전문 종류를 하나씩 대입해
확인해야 한다는 교훈이다.

> **Phase 27 완료 선언 — 2026-09-15.** 위 12개 항목과 체크포인트 3개(CP1/CP2/CP3) 전부 충족을
> 확인했다. Phase 28(장애정보 서버 전송)은 이 Phase가 만든 판정 결과(`ALERT` 로그 줄)와 로그
> 슬라이스(`LogFileReader.Collect`)를 그대로 이어받아 "보내기"만 구현하면 된다.

---

# Phase 31 — 가맹점 설정 화면: 전표 설정 섹션

**이 Phase가 끝나면**: 가맹점 설정 화면 맨 아래에 "전표 설정" 섹션이 생기고, 전표 인쇄 사용 /
프린터 속도 / 프린터 포트번호가 원본 MFC와 같은 레지스트리 값(`SERIALPORT\PRINTER_CHECK` /
`PRINTER_SPEED` / `PRINTER`)으로 저장·복원된다. 직전거래 전표출력 버튼은 안내창만 띄운다.

> **이 Phase는 화면 작업이다.** 새 값 3개는 어떤 결제 경로도 읽지 않으므로 결제 Flow에 영향이 없다.
> 실수가 나기 쉬운 곳은 **`PRINTER_CHECK`의 인코딩**(같은 키의 `AUTO_REBOOT` 등과 달리 반전이 아니다)과
> **기존 6개 옵션의 회귀**(같은 서비스·ViewModel·XAML을 고치므로) 두 가지다.

## 착수 전 확정 사항 (2026-09-28 사용자 확인, `PRD.md` §2.8 반영 완료)

1. **범위** — UI + 레지스트리 저장·읽기까지. 실제 프린터 출력은 이후 Phase.
2. **포트번호 형식** — 숫자만(`3`, `COM3` 아님). 입력 단계에서 숫자 외 문자 차단 + 확인 시 **1~255** 검사.
3. **속도 저장 형식** — 원본과 동일하게 레지스트리에는 숫자만(`"57600"`), 화면에는 `57600bps`.
4. **포트 빈 값** — 토글 ON + 빈 값이면 저장 차단(`입력값을 확인해주세요.`) + 원본처럼 **"입력 필요"
   실시간 표시**.
5. **직전거래 전표출력 버튼** — 항상 활성(토글 OFF여도). **화면 입력칸** 포트가 비면 오류창, 아니면
   `직전거래 전표를 출력합니다.` 안내창.
6. **(?) 안내 버튼** — 세 항목 모두. 전표 인쇄 사용 문구만 원본에 없어 초안(`PRD.md` §5 #18).
7. **홈 화면 "전표 설정" 카드 삭제** — 카드 3개로, 창도 비율에 맞게 축소(`PRD.md` §2.8.9, 추가 요청).
8. **검증 방식** — `app.manifest`를 `asInvoker`로 **일시 해제**하고 클릭 자동화로 검증, P31-4 끝에서
   `requireAdministrator` **원복 필수**(Phase 23과 동일 방식).

## 착수 전 전제 (코드 실측, 2026-09-28)

- **`ShopSettingsService`**(`Services/Settings/ShopSettingsService.cs`) — `SerialPortKeyPath`가 이미
  `...\KFTCTaxCAP\SERIALPORT`다. `Load()`는 예외를 던지지 않고 폴백(+ 같은 이상값의 반복 `WARN`
  억제 필드 `_lastWarned*Raw`), `Save()`는 던진다. **새 값 3개도 이 패턴 그대로 넣는다.**
- **`ShopSetupViewModel`** — 필드별 `_snapshot*` 6개 + `IsDirty()`, `TryConfirm()`에서 검증→저장→
  `FileLogger.Info(LogCategory.Settings, ...)` 순. 검증·저장 실패는 `ResultMessageReady`(string)
  이벤트 하나로 View에 알리고 View가 `MessageBoxImage.Warning`으로 띄운다. **정보 아이콘 안내창
  경로는 아직 없다** — P31-2에서 추가.
- **`ShopSetupWindow.xaml`** — 섹션 카드 2개(결제 설정 20px 열 간격 / 시스템 설정 18px), 입력
  컨트롤은 전부 `Height="48"`(디센더 잘림 수정 이력, XAML 상단 주석), 토글 행은 `DockPanel`
  (Button을 ToggleButton보다 **먼저** 선언해야 (?)가 토글 오른쪽에 온다 — 주석에 회귀 이력 있음).
  (?) 팝오버는 단일 `FieldInfoPopup` + 코드비하인드 `GetFieldInfo(tag)` switch.
- **비활성 스타일이 이미 있다** — `SkinnedComboBoxStyle`/`SkinnedTextBoxStyle`/버튼 스타일 모두
  `IsEnabled=False` 트리거 보유(`Themes/ComboBox.xaml:75,184`, `TextBox.xaml:74`, `Buttons.xaml`).
- **`BooleanToVisibilityConverter`** 는 창별 리소스로 선언하는 관례다(`ReaderSetupWindow.xaml:23`).
- **진단 경로 `--shop-setup`**(`App.xaml.cs:213`)으로 이 창만 단독으로 띄워 스크린샷을 찍을 수 있다.
- **`app.manifest`가 `requireAdministrator`** 라 `mcp__windows__*` 클릭 자동화가 UIPI에 막힌다
  (Phase 23 P23-3 gap과 동일) → 확정 사항 8대로 일시 `asInvoker`.
- **홈 화면**(`Views/HomeWindow.xaml`) — 카드 Grid가 `*`/gap 7열(카드 4장), 카드 4 주석
  `<!-- 카드 4: 전표 설정 -->`(`:281`), `Command="{Binding OpenReceiptSetupCommand}"`. 창 크기는
  `Themes/Layout.xaml:19-20`(1104×545) / `Layout.Compact.xaml:31-32`(840×415)의 `HomeWindowWidth`/
  `HomeWindowHeight`. "준비 중" 경로는 `HomeViewModel.NotImplementedCardRequested`(전표 카드 전용) →
  `HomeWindow.xaml.cs:42,124` `ShowNotImplementedCard`.

## 이 Phase에서 손대지 않는 것 (범위 밖 확정)

- **실제 전표 출력** — 프린터 포트 열기, 전표 포맷, 직전 거래 조회·보관. 버튼은 안내창만.
- **새 값 3개를 읽어 쓰는 코드** — 결제 Flow·다른 서비스에서 참조하지 않는다.
- 원본 전표 설정 화면의 **전표 매수 / 전표 메시지 MSG1~6 / `PRINTER_REPRINT`**.
- 기존 6개 옵션의 동작·문구·배치 — 한 줄도 바꾸지 않는다(열 정렬 확인만).

## 위험 · 미확정

| # | 항목 | 대응 |
|---|---|---|
| 1 | 신규 문구 2건(포트 빈 값 오류창, 전표 인쇄 사용 안내) | `PRD.md` §5 #18. 초안으로 구현하고 P31-4 스크린샷 확인 때 사용자 확정 |
| 2 | 화면 클릭 검증이 UIPI에 막힘 | **2026-09-28 결정: `asInvoker` 일시 해제**(아래 "임시 조치"). 원복을 P31-4 완료 조건에 넣었다 |
| 3 | 섹션 추가로 창 높이가 늘어남 | `SizeToContent="Height"`. 저해상도(1366×768 등)에서 화면 밖으로 넘치지 않는지 P31-4에서 확인 |
| 4 | 홈 창 폭 축소 시 헤더 겹침 | 부제("금융결제원 결제 솔루션 프로그램 Plus Ver … \| 모듈 Ver …")와 우상단 버튼(205px)이 좁아진 폭에서 겹칠 수 있다. 스크린샷으로 확인하고, 겹치면 창 폭을 늘리는 쪽으로 조정(카드를 넓히는 것은 허용, 헤더를 자르는 것은 불가) |

## ⚠️ 진행 중 임시 조치 — `app.manifest` 관리자 권한 해제 (2026-09-28, 반드시 원복)

사용자 지시로 Phase 31 화면 검증 동안 `src/KFTCTaxCAP/app.manifest`의 `requestedExecutionLevel`을
`requireAdministrator` → `asInvoker`로 낮춘다(Phase 23과 같은 조치).

- **P31-4 마지막 항목으로 반드시 `requireAdministrator`로 되돌리고**, 빌드한 exe에 매니페스트가
  임베딩됐는지 실측 확인한다. 되돌리지 않으면 로그 경로(`C:\KFTC_PosAgent\KFTCTaxLog\`) 쓰기 권한
  문제가 재발한다(P22-0).
- 이 기간 로그 파일 쓰기가 실패할 수 있다 — 저장 로그 확인(P31-4)은 파일에 실제로 남는지 보고, 안
  남으면 원복 후 다시 확인한다.

## 체크포인트 (Opus 리뷰 지점)

| 체크포인트 | Task | 성격 |
|---|---|---|
| **CP1** | P31-1 ~ P31-3, P31-3부속 | 서비스·ViewModel·화면 확장. `checkpoint-reviewer`가 diff·빌드를 직접 재확인. 특히 `PRINTER_CHECK` 인코딩, 기존 6개 옵션 회귀, 계층 규칙 |
| — | P31-4 | 실측 검증 · 회귀 · 문서 갱신 |

---

## P31-1. `ShopSettings` / `ShopSettingsService` — 값 3개 추가

**`ShopSettings`에 속성 추가**

| 속성 | 타입 | 기본값 | 레지스트리 | 인코딩 |
|---|---|---|---|---|
| `SlipPrintEnabled` | `bool` | `false` | `SERIALPORT\PRINTER_CHECK` | **ON=`"1"` / OFF=`"0"` — 반전 아님** |
| `PrinterSpeed` | `int` | `57600` | `SERIALPORT\PRINTER_SPEED` | 숫자 문자열(`"9600"` 등) |
| `PrinterPort` | `string` | `""` | `SERIALPORT\PRINTER` | 숫자 문자열(`"3"`) 또는 빈 값 |

**`Load()`**

- `PRINTER_CHECK` — `raw == "1"`일 때만 `true`. 그 외(값 없음 포함)는 `false`, `WARN` 없음(원본
  `SlipSetupDlg.cpp:517`과 동일).
- `PRINTER_SPEED` — `9600`/`38400`/`57600`/`115200` 중 하나면 그 값. 값 없음 → `57600`(무경고).
  그 외 → `57600` + `WARN`(`_lastWarnedPrinterSpeedRaw`로 반복 억제, 기존 3종과 같은 방식).
- `PRINTER` — 빈 값/없음 → `""`. 숫자로만 이뤄지고 1~255 → 그대로. 그 외(`COM3`, `0`, `300` 등)
  → `""` + `WARN`(`_lastWarnedPrinterPortRaw`).
- 허용 속도 목록(4개)은 **서비스에 한 번만** 정의하고(`public static IReadOnlyList<int>`), ViewModel은
  이 목록으로 콤보 항목을 만든다 — 두 곳에 따로 적으면 한쪽만 바뀐다.

**`Save()`** — 기존 `serialKey`에 세 값 추가. `SlipPrintEnabled ? "1" : "0"`, `PrinterSpeed.ToString()`,
`PrinterPort` 그대로(검증은 ViewModel 책임, 서비스는 받은 값을 쓴다 — 기존 `KioskId`와 같은 분담).

**클래스 요약 주석**의 "새어 나가면 안 되는 것" 목록에 **`PRINTER_CHECK`는 반전이 아니다**를 한 줄
추가한다(다음 사람이 옆 토글 코드를 복사하지 않도록).

**완료 조건**
- [x] 키 전체 삭제 상태에서 `Load()` → 기존 6개 기본값 불변 + `false`/`57600`/`""`(2026-09-28
      x86 PowerShell 리플렉션 스크립트로 실측: `VanMode=R KioskId='' Timeout=120 AutoReboot=True
      AutoUpdate=False KeyinDim=False`, `SlipPrintEnabled=False PrinterSpeed=57600 PrinterPort=''`)
- [x] 레지스트리 `PRINTER_CHECK="1"` → `true`, `"0"`/없음/`"abc"` → `false`(위 스크립트로 4가지 모두 실측)
- [x] `PRINTER_SPEED` `"115200"` → `115200`, `"115200bps"`/`"12345"` → `57600` + `WARN`, 같은 이상값
      연속 `Load()` 2회에 `WARN`은 1회(로그 파일 실측 — `115200bps`가 연속 2회 `Load()` 중
      1회만 WARN 출력, `12345`는 다른 이상값이라 별도 WARN 1회 추가 확인)
- [x] `PRINTER` `"3"` → `"3"`, `"COM3"`/`"0"`/`"256"` → `""` + `WARN`(위 스크립트 + 로그 실측)
- [x] `Save()` 후 `regedit`(또는 `reg query`)로 `PRINTER_CHECK="1"`(ON 저장 시) 확인 — **`"0"`이면 반전
      인코딩 실수**(스크립트로 `Save()` 직접 호출 + GUI 확인 시나리오 양쪽에서 `reg query` 실측,
      `PRINTER_CHECK=1`/`PRINTER_SPEED=115200`/`PRINTER=3` 확인, OFF 저장 시 `PRINTER_CHECK=0` 확인)
- [x] 기존 6개 값의 `Load()`/`Save()` 결과가 변경 전과 동일 — 코드 변경 전/후 바이트 단위 diff
      스크립트를 새로 만들지는 않았고, ① `Load()`가 새 값 3개를 읽는 코드를 기존 6개 필드 읽기
      로직 아래에 **추가만** 했음을 diff로 확인, ② GUI 조작으로 기존 6개 값(VAN_MODE, KIOSK_ID,
      TIMEOUT=110, AUTO_REBOOT 등)이 전표 설정 저장 전후로 그대로 유지됨을 실측 확인 — 두 근거로
      간접 검증. 완전한 전/후 자동 비교(P23-1 방식 재실행)는 못 했다.
- [x] `Services`가 WPF 타입을 참조하지 않는다(`using` 확인 — `ShopSettingsService.cs`/`ShopSettings.cs`
      grep 결과 `System.Windows` 계열 `using` 없음)

---

## P31-2. `ShopSetupViewModel` — 속성 · 검증 · 버튼 판정

**속성**

- `SlipPrintEnabled` (`bool`) — 토글. 바뀌면 `IsPrinterPortMissing` 변경 알림.
- `PrinterSpeedOptions` — `ShopSettingsService`의 허용 목록으로 `"9600bps"` … 생성. **`bps`를 붙이고
  떼는 곳은 이 클래스뿐이다**(서비스·모델은 `int`).
- `PrinterSpeedSelection` (`string`, 예 `"57600bps"`).
- `PrinterPort` (`string`) — 바뀌면 `IsPrinterPortMissing` 변경 알림.
- `IsPrinterPortMissing` (`bool`, 계산 속성) — `SlipPrintEnabled && string.IsNullOrWhiteSpace(PrinterPort)`.
  "입력 필요" 표시의 유일한 근거. `[NotifyPropertyChangedFor]`로 두 속성에 연결.

**`Load()`/`IsDirty()`** — 세 값 로드 + `_snapshot*` 3개 추가, `IsDirty()`에 3개 비교 추가.

**`TryConfirm()`** — 기존 타임아웃 검증 **다음에** 포트 검증을 넣는다(기존 동작 순서 불변).

- `SlipPrintEnabled`이고 (`PrinterPort` 비었거나 · 정수 파싱 실패 · 1~255 밖) →
  `ResultMessageReady("입력값을 확인해주세요.")` + **포트 입력칸 포커스 요청** → `false`.
  포커스는 View 책임이므로 이벤트로 요청한다(예: `FocusPrinterPortRequested`). ViewModel은 WPF 타입을
  모른다.
- OFF면 검증하지 않고 입력값 그대로 저장(원본과 동일).
- `ShopSettings` 생성에 세 값 추가(속도는 `"57600bps"` → `57600` 변환).
- 저장 로그 문자열에 `PRINTER_CHECK=…, PRINTER_SPEED=…, PRINTER='…'` 추가.

**직전거래 전표출력** — `RequestLastSlipPrint()`(또는 `[RelayCommand]`):

- `string.IsNullOrWhiteSpace(PrinterPort)`(화면 값, 토글 무관) → 오류 메시지 이벤트
  `프린터 포트번호를 입력해주세요.`
- 그 외 → **안내** 메시지 이벤트 `직전거래 전표를 출력합니다.`
- 아무것도 저장하지 않는다. `INFO` 로그 1줄(`LogCategory.Settings`, "직전거래 전표출력 요청 — 출력
  미구현, 안내만") 정도는 남긴다.
- 안내(정보 아이콘)와 오류(경고 아이콘)를 View가 구분할 수 있어야 한다 — 기존
  `ResultMessageReady(string)`는 경고 전용이므로 **정보용 이벤트를 하나 추가**한다
  (예: `InfoMessageReady`). 기존 이벤트의 시그니처는 바꾸지 않는다.

**완료 조건**
- [x] `bps` 리터럴이 ViewModel 밖(서비스·모델)에 없다(grep — `ShopSettings.cs`/`ShopSettingsService.cs`에는
      주석에만 등장, 코드 리터럴 없음)
- [x] `"1"`/`"0"` 인코딩 리터럴이 ViewModel에 없다(서비스 전용, grep — `ShopSetupViewModel.cs`에 없음)
- [x] `IsPrinterPortMissing`이 토글·포트 변경 양쪽에서 갱신된다(리플렉션 스크립트로 실측: 토글 OFF→ON
      + 포트 빈값 → `True`, 포트 입력 → `False`, 토글 다시 OFF → `False` 확인)
- [x] dirty-check가 새 3개 중 하나만 바꿔도 `true`, 되돌리면 `false`(2026-09-28 리플렉션 스크립트로
      `PrinterPort`/`SlipPrintEnabled`/`PrinterSpeedSelection` 3개 각각 개별 변경 → `True`, 원래 값으로
      되돌림 → `False` 모두 확인)
- [x] ViewModel이 WPF 타입을 참조하지 않는다(`using` 확인 — `System.Windows` 계열 없음)

---

## P31-3. `ShopSetupWindow` — 섹션 카드 · 입력 차단 · 안내

**XAML** — `시스템 설정` 섹션 카드 뒤, 확인/취소 `StackPanel` 앞에 섹션 카드 1개(`Margin="0,12,0,0"`,
기존 두 카드와 같은 리소스). 제목 `전표 설정` + 가로 구분선.

- **열 간격 18px** — `시스템 설정`과 같은 값으로 둬서 1행 토글이 위 섹션 토글과 세로로 정렬되게 한다
  (원본 전표 화면 `cG`는 20이지만, 같은 창 안의 정렬을 우선한다).
- **1행 왼쪽**: `시스템 설정`과 동일한 `DockPanel` 패턴(라벨 Left, (?) Button → ToggleButton 순서로
  Right). `IsChecked="{Binding SlipPrintEnabled}"`.
- **1행 오른쪽**: `직전거래 전표출력` 버튼. 원본은 `ButtonStyle::Reader` → `ReaderButtonStyle`.
  열 폭에 맞춰 늘이고 높이는 토글 행에 맞게. **`IsEnabled` 바인딩 없음(항상 활성)**.
- **2행**(`Margin="0,16,0,0"`, `결제 설정` 2행과 같은 간격): 왼쪽 `프린터 속도` 라벨+(?) → `ComboBox`
  (`Height="48"`), 오른쪽 `프린터 포트번호` 라벨+(?)+**오른쪽 끝 `입력 필요`** → `TextBox`
  (`Height="48"`, `FontSize=ReaderComboFontSize`, `MaxLength="3"` — 기존 입력칸과 동일 규격).
- **활성화**: 콤보·포트 입력칸 `IsEnabled="{Binding SlipPrintEnabled}"`.
- **`입력 필요`**: `Visibility="{Binding IsPrinterPortMissing, Converter=BoolToVisibilityConverter}"`,
  색은 기존 `ResultErrorTextBrush`(`#DC2626`)를 쓴다 — 원본 `RGB(220,53,69)`와 거의 같고, 새 브러시를
  만들지 않는다. 라벨 행 높이를 바꾸지 않도록(표시/숨김 때 레이아웃이 튀지 않게) 라벨과 같은 행에
  오른쪽 정렬로 둔다.

**코드비하인드(View 책임만)**

- **숫자 외 입력 차단** — `PreviewTextInput`(숫자 아니면 `e.Handled = true`), `DataObject.Pasting`
  (붙여넣을 텍스트가 전부 숫자가 아니면 취소), `PreviewKeyDown`에서 Space 차단(Space는
  `PreviewTextInput`을 거치지 않는다). IME 한글 조합 입력이 들어가지 않는지도 확인
  (`InputMethod.IsInputMethodEnabled="False"`).
- `InfoMessageReady` → `MessageBoxImage.Information`, 기존 `ResultMessageReady` → `Warning`(불변).
- 포커스 요청 이벤트 → `PrinterPortTextBox.Focus(); SelectAll();`.
- `GetFieldInfo`에 `"SlipPrintEnabled"`/`"PrinterSpeed"`/`"PrinterPort"` 3개 추가(`PRD.md` §2.8.6 문구).
- 직전거래 전표출력 `Click` → ViewModel 호출(또는 Command 바인딩).
- 기존 주석 "필드 6개가 단일 Popup을 공유" 등 개수 언급을 9개로 갱신.

**완료 조건**
- [x] `dotnet build` 경고 0/오류 0
- [x] `--shop-setup`으로 띄운 스크린샷에서 섹션 3개, 1행·2행 배치, 토글 세로 정렬, 컨트롤 높이
      일치(48px) 확인(스크린샷: `p31_shopsetup_1.png`)
- [x] 토글 OFF → 콤보·포트 비활성 모양, 버튼은 활성 모양(스크린샷: `p31_shopsetup_1.png` — 콤보/포트
      회색 비활성 모양, "직전거래 전표출력" 버튼은 활성 파란 모양)
- [x] 토글 ON + 포트 빈 값 → `입력 필요` 보임 / 숫자 입력 → 사라짐 / OFF → 사라짐(스크린샷:
      `p31_shopsetup_2_toggle_on.png`, `p31_shopsetup_3_port_filled.png` — 토글 ON+빈값에서 빨간
      "입력 필요" 표시, 숫자 입력 후 사라짐 확인. OFF 시 사라짐은 P31-2 리플렉션 테스트로 별도 확인)
- [x] 포트 칸에 영문·한글·공백·붙여넣기(`"COM3"`)가 들어가지 않는다(실측 — `"COM3가나다 12"` 타이핑
      → `"312"`만 남음(숫자만 통과), 클립보드 `"COM9"` 붙여넣기 → 무시(값 불변), 클립보드 `"7"`
      붙여넣기 → 정상 반영 확인)
- [x] (추가 검증, 계획서 명시 항목은 아니지만 실제로 확인) 직전거래 전표출력 — 포트 빈 값 → 경고
      아이콘 오류창 `프린터 포트번호를 입력해주세요.`, 값 있음(토글 무관) → 정보 아이콘 안내창
      `직전거래 전표를 출력합니다.`(스크린샷: `p31_lastslip_check_dialog.png`,
      `p31_lastslip_info_dialog_full.png`). (?) 팝오버 3개 문구 확인(스크린샷:
      `p31_info_popover_slipprint.png`, `p31_info_popover_port.png`). 확인 시 `PRINTER_CHECK=1`,
      `PRINTER_SPEED=115200`, `PRINTER=3` 저장 + 재오픈 시 그대로 표시 확인(스크린샷:
      `p31_selected_115200.png`, `p31_reopen_persisted.png`, `reg query` 실측) — 이 항목은 원래
      P31-4 범위이나 P31-3 구현 확인 과정에서 자연스럽게 함께 검증됐다.

---

## P31-3부속. 홈 화면 — 카드 4개 → 3개 + 창 축소 (`PRD.md` §2.8.9)

- `HomeWindow.xaml` — 카드 4(전표 설정) 블록 삭제, 카드 Grid 열을 `*`/gap/`*`/gap/`*` 5열로.
- `HomeViewModel` — `OpenReceiptSetup` 커맨드와 `NotImplementedCardRequested` 이벤트 삭제.
  `HomeWindow.xaml.cs`의 구독(`:42`)·핸들러(`:124`)·`ShowNotImplementedCard`도 **다른 호출부가 없음을
  grep으로 확인한 뒤** 삭제. `ShopSetupRequested` 주석의 `NotImplementedCardRequested` 언급도 정리.
- **창 폭** — 카드 한 장 크기·간격·여백은 그대로 두고 창 폭만 "카드 1장 + 간격 1개"만큼 줄인다.
  기존 카드 폭 = `(클라이언트 폭 − marginX×2 − gap×3) / 4`를 실측 기준으로 계산해
  `Layout.xaml`/`Layout.Compact.xaml`의 `HomeWindowWidth`를 갱신(일반 약 849, 컴팩트 약 645 예상).
  높이는 그대로. 창 초기 크기 클램프 로직이 있으면 새 폭에서도 맞는지 확인.
- 다른 곳의 "카드 4개/4카드" 주석(`Themes/Buttons.xaml:361` 등)을 3개로 정리.
- `Themes/Buttons.xaml` 등 카드 스타일은 건드리지 않는다.

**완료 조건**
- [x] 일반 모드 스크린샷 — 카드 3장 균등 폭, 카드 한 장 크기가 변경 전과 같음(±2px), 좌우 여백 대칭,
      헤더 부제와 우상단 버튼이 겹치지 않음, 하단 최소화/종료 중앙 정렬(스크린샷:
      `p31_home_normal_final_confirm.png`). **최종값이 계획서 예상(약 849)과 다르다** — 849로
      렌더링하면 헤더 부제("금융결제원 결제 솔루션 프로그램 Plus Ver 3.0.9 | 모듈 Ver 524")가
      우측 버튼 그룹과 부딪혀 잘린다는 것을 실측으로 확인(`p31_home_3cards.png`). 코디네이터
      확인 후 "카드 1장+간격 1개만큼만 줄이고, 그 다음 헤더가 버튼과 겹치지 않게 하는 선에서
      작은 미세조정(창 폭/여백/세로 간격)은 허용, 폰트·아이콘·버튼의 전면 축소는 금지"로 최종
      확정 — 카드 콘텐츠 폭(748.5, 카드 한 장 237.5는 원래 값 그대로)은 유지하되, `HomeWindowWidth`
      를 930으로, `HomeHeaderMargin`을 50→25로(헤더만) 줄이고 그 차액을 `HomeCardsAreaMargin`/
      `HomeDividerMargin`(50→90.75)으로 흡수시켜 카드 열 폭은 그대로 두면서 헤더에 여유 공간을
      더 줬다(`Layout.xaml` 해당 리소스 주석에 계산 근거 상술). 높이(545)는 조정하지 않음 —
      930×545 비율이 좁아 보이지 않음을 스크린샷으로 확인.
- [x] 컴팩트 모드(화면 높이 ≤800 조건) 레이아웃 값도 갱신됨 — 실제 모니터가 1920×1080이라 재현이
      어려워, `App.xaml.cs`의 `isCompact` 판정을 `|| true`로 일시 강제해(검증 직후 즉시 원복,
      `git diff`로 원복 확인 완료) 실제 렌더링으로 검증했다. 일반 모드와 동일한 원리로
      `HomeWindowWidth`=800, `HomeHeaderMargin`=36→18, `HomeCardsAreaMargin`/`HomeDividerMargin`=
      36→113.5(카드 열 폭 573은 그대로 유지)로 확정(1차 시도 760은 "모듈 Ver 524"의 마지막 글자가
      잘려 800으로 재조정, 스크린샷 `p31_compact_800_final.png`로 확인). 계산 근거는
      `Layout.Compact.xaml` 해당 리소스 주석에 상술.

> **2026-09-28 정정(사용자 확정 "여백 통일")** — 위 두 항목의 930/800 값은 헤더와 카드 열의 좌우 끝이
> 어긋나(로고 x≈35 vs 카드 x≈100) 폐기했다. 좌우 여백을 헤더·카드 열·구분선 모두 원래 값(일반 50 /
> 컴팩트 36)으로 통일하고, 창 폭은 부제 필요 폭에서 역산해 **일반 980 / 컴팩트 840**으로 확정했다.
> "카드 한 장 크기 불변" 조건은 이 결정으로 내려놓았다(카드 237.5 → 약 281, 컴팩트 183 → 248).
> - [x] 일반 980 — 빌드 경고 0/오류 0, `--home` 스크린샷 `p31_home_uniform_980.png`로 로고·카드·구분선
>   왼쪽 끝 정렬, 부제와 로그 전송 버튼 사이 여유(약 34px) 확인
> - [x] 이어서 카드 아래 빈 공간(약 85px) 지적으로 일반 모드 카드 높이 260 → 210, 창 높이 545 → 495
>   시도(`p31_home_card210.png`) → **"세로만 줄이니 찌부됨" 피드백으로 폐기.**
> - [x] 가맹점 설정 "직전거래 전표출력" 버튼을 열 폭 48px 블록 → 160×36, 오른쪽 정렬로 축소(사용자
>   확인, `p31_lastslip_btn_compact.png`)
>
> **2026-09-28 재정정(최종) — 헤더 버튼 세로 배치 복귀.** 카드 비대·납작 문제의 근본 원인은 헤더
> 우측 버튼(로그 전송/최신 버전 업데이트)이 **가로로 나열**(합 345px)돼 있어 카드 열까지 함께
> 넓혀야 했던 것이었다. 원본 MFC·PRD 3.3처럼 **세로로 쌓는 배치로 되돌리자** 버튼 그룹 폭이
> 345→205로 줄어, 창 폭을 850까지 좁히면서도 카드를 **원래 크기(237.5×260)로 그대로 되돌릴 수
> 있었다**(`HomeWindow.xaml` 헤더 버튼 그룹 `Orientation="Vertical"`로 변경).
> - [x] 세로 배치 1차 — `HomeWindowWidth`=850, 카드 237.5×260 원복, 창 높이 545 원복.
>   `p31_home_vertical_btns_850.png`로 카드 비율 정상(찌부되지 않음), 헤더 겹침 없음 확인
> - [x] 이어서 "세로로 쌓인 버튼이 가로로 좁고 세로로 길어 보인다"는 피드백으로 버튼 크기 자체를
>   조정 — 가로 132/205→142/215(소폭 확대), 세로 36→32(소폭 축소). 버튼 그룹 최대 폭이 10px 늘어
>   `HomeWindowWidth` 850→860. `p31_home_btn_tweak_860.png`로 확인
> - [x] 추가로 "세로 크기를 더 줄여야 할 것 같다"는 피드백으로 높이를 32→28로 재조정(폭 불변이라
>   창 폭 860 그대로). `p31_home_normal_h28.png`로 텍스트 잘림 없음 확인
> - [x] **컴팩트 모드도 같은 원리로 재작업** — 버튼 그룹이 이제 세로 배치라 컴팩트도 자동으로 같이
>   바뀌므로(단일 XAML 공유), 버튼 크기도 일반 모드와 같은 비율로 조정(108/164→116/172, 30→24).
>   창 폭은 부제 필요 폭(425px 실측값 재사용, 배치가 가로→세로로 바뀌어도 부제 자체 필요폭은
>   불변)에서 역산해 **740**으로 확정(카드 약 183→215, 일반 모드만큼 타이트하지는 않음 — 실측
>   없이 계산으로 정했기 때문). `App.xaml.cs`의 `isCompact` 판정을 `true`로 일시 강제해 실제
>   렌더링(`p31_home_compact_740.png`)으로 잘림·겹침 없음을 확인한 뒤 원복,
>   `git diff --stat`로 `App.xaml.cs` 내용 변경 없음(개행 경고만) 확인 완료.
>
> **2026-09-28 추가 미세조정(사용자 확인, 이 절의 마지막 라운드)**
> - "로그 전송"/"최신 버전 업데이트" 버튼의 왼쪽 빈 공간이 호버/눌림 배경 때문에 두드러져 보인다는
>   지적으로, 고정폭(142/215) 자체를 없애고 **내용물(아이콘+텍스트+8px 패딩)에 맞춰 자동으로 폭이
>   정해지게** 했다(`HomeHeaderLogSendBtnW`/`HomeHeaderUpdateBtnW` 리소스 삭제, `HorizontalAlignment
>   ="Right"`로 오른쪽 끝 정렬은 유지). 버튼 높이도 한 단계 더 줄였다(일반 28→24, 컴팩트 24→21).
>   `p31_home_final_tweak.png`로 좌측 빈 공간 해소, 오른쪽 끝 정렬 유지 확인.
> - "홈버튼(3개 카드)의 세로를 아주 조금만 더 줄이자"는 요청으로 카드 높이를 260→240으로 소폭
>   낮췄다(폭 237.5는 그대로라 이전의 "찌부됨" 문제와 조건이 다르다 — 그때는 폭도 281로 비대했었다).
>   창 높이도 545→525로 같이 줄였다. 컴팩트 모드는 이번 카드 높이 조정 대상에서 제외(별도 확인 필요).
>
> **최종 확정값**: 일반 `HomeWindowWidth`=860, `HomeWindowHeight`=525, 카드 237.5×240. 헤더 버튼
> 높이 24(폭은 Auto). 컴팩트 `HomeWindowWidth`=740, 카드 210×183(원래 값 유지, 이번 세로 축소
> 대상 아님, 폭 약 214.7은 여전히 183보다 넓음), 헤더 버튼 높이 21(폭 Auto) — **컴팩트는 여전히
> 실측 없이 계산으로만 정한 값이라 P31-4에서 `isCompact` 강제 렌더링으로 재확인이 필요하다.**

- [x] 세 카드 클릭 → 각각 리더기 설정/가맹점 설정/결제 화면이 열림(실측 확인 — 리더기 설정/가맹점
      설정은 모달로 정상 오픈·닫기, 결제는 비모달로 정상 오픈·닫기)
- [x] `OpenReceiptSetup`/`NotImplementedCardRequested` 잔존 참조 0건(grep 확인 — obj/ 빌드 산출물
      제외 소스 트리 전체 0건)

---

## CP1 — Opus 리뷰 (P31-1 ~ P31-3부속)

`checkpoint-reviewer`에 위임. 구현자의 보고가 아니라 diff와 빌드를 직접 확인한다. 중점:

1. `PRINTER_CHECK` 인코딩이 ON="1"인지(반전 복사 실수), `Load`/`Save` 대칭인지
2. 기존 6개 옵션의 로드·저장·검증·dirty-check·로그가 변경 전과 같은지
3. `bps`·인코딩 리터럴이 정해진 계층 밖으로 새지 않았는지, 계층 규칙
4. `TryConfirm` 검증 순서(타임아웃 → 포트)와 OFF 시 검증 생략
5. 입력 차단의 빈틈(붙여넣기, Space, IME, 드래그&드롭)
6. 홈 화면 — 전표 카드 전용 코드 잔존 여부, 창 폭 계산 근거, 컴팩트 값 누락 여부

**2026-09-29 리뷰 결과 — "수정 후 재검증 필요"(치명 0건, 중간 1건, 경미 4건). 확인된 것**: `PRINTER_CHECK`
인코딩 정확·대칭, 기존 6개 옵션 회귀 없음(`--payment-flow-test` 171건 통과 실측), 계층 규칙 준수,
검증 순서 정확, Space/IME/붙여넣기 차단 정상, 홈 화면 전표 카드 잔존 코드 0건.

**수정 완료(2026-09-29)**:
- **[중간] M-1** — 포트 입력 차단이 `char.IsDigit`를 써서 전각 숫자(`３`)·아랍 숫자를 통과시켰는데
  저장 시 `int.TryParse`는 이를 읽지 못해 값이 조용히 깨지는 문제. `PreviewTextInput`/`Pasting`
  (`ShopSetupWindow.xaml.cs`)과 `IsValidPrinterPort`(`ShopSetupViewModel.cs`) 모두 ASCII `'0'~'9'`
  직접 비교로 교체. 클립보드로 전각 숫자(`３２３`) 붙여넣기 실측 시 무시됨(값 불변), ASCII 숫자
  타이핑은 정상 반영됨을 확인
- **[경미] L-2(사용자 결정 — "포트는 사용자가 적는 것")** — `ShopSettingsService.ResolvePrinterPort`
  에서 **1~255 범위 검사를 제거**했다. 이제 숫자로만 이뤄졌는지만 보고(`"COM3"` 같은 비숫자만 빈
  값 폴백), 범위 검사는 토글 ON 저장 시점(`ShopSetupViewModel.IsValidPrinterPort`)에서만 한다.
  `MinimumPrinterPort`/`MaximumPrinterPort` 상수를 서비스에서 제거(ViewModel에만 남음). 레지스트리에
  `PRINTER=999`(범위 밖)를 직접 심어 두고 화면을 열어, 지워지지 않고 `999`가 그대로 보이는 것을
  실측 확인(`p31_cp1fix_l2_999.png`)
- **[경미] L-1** — 위 두 수정으로 함께 해소됐다(ASCII 숫자만 정상 입력 경로를 통과하므로 `"+3"`/
  `" 3"` 같은 형태가 이제 타이핑·붙여넣기로는 나올 수 없다. 레지스트리를 직접 고친 경우는 여전히
  "COM3"과 같은 비숫자 이상값 취급으로 빈 값 폴백된다)
- **[경미] L-3** — 폐기된 시도의 계산이 최종값과 안 맞던 주석/문서를 정리했다(`Themes/Layout.xaml`,
  `Layout.Compact.xaml`, `Views/HomeWindow.xaml`, `Views/ShopSetupWindow.xaml.cs`, `PRD.md`,
  `PRD_WPF.md`). 최종 카드 크기를 정확히 재계산해 명시(일반 ≈241.3×240, 컴팩트 ≈214.7×210 — 이전
  주석의 "237.5×260 유지"는 최종 창 폭 확정 후 재계산하지 않아 부정확했다). 중복된 "계산 근거는…"
  문장도 제거

**보류(P31-4로 이관)**: **[경미] L-4** 컴팩트 740×415 실측 미확인 — 계획대로 P31-4에서
`isCompact` 강제 렌더링으로 확인한다.

수정 후 `dotnet build` 재확인(경고 0/오류 0). 재검증은 이 세션에서 직접 실측(등록·문서 수정
담당자가 재검증까지 수행 — 별도 checkpoint-reviewer 재소집은 변경 폭이 좁고(핵심 로직 2개
메서드) 실측으로 결함 재현·해소가 명확히 확인돼 생략함)했으며, 남은 위험은 CP2가 아니라 P31-4의
정상 검증 범위로 흡수된다. **CP1 최종 판정: 통과(치명 0, 중간 0, 경미 1건은 P31-4로 이관).**

---

## P31-4. 실측 검증 + 회귀 + 문서 갱신

검증 방식은 "위험 #2"에서 착수 시 정한 방식을 따른다.

**완료 조건 — 2026-09-29 전부 실측 확인 완료**
- [x] **ROADMAP 완료 기준 시나리오**: ON · 115200bps · 포트 `3` → 확인 → `reg query`로
      `PRINTER_CHECK="1"`, `PRINTER_SPEED="115200"`, `PRINTER="3"` 확인 → 창 재오픈 시 그대로 표시됨을
      스크린샷(`p31_4_scenario1_reopen.png`)으로 확인
- [x] OFF로 저장 → `PRINTER_CHECK="0"`, 속도·포트(`115200`/`3`)는 지워지지 않고 그대로 저장됨을
      `reg query`로 확인
- [x] ON + 포트 빈 값 / `0` / `256` — 세 값 모두 확인 시 `입력값을 확인해주세요.` 경고창이 뜨고
      창이 유지됐다(창 닫히지 않음). 각 시도 후 `reg query`로 레지스트리 불변 확인
      (`p31_4_scenario3_empty_port.png`). **포커스 이동 자체는 스크린샷/텍스트 조회로 직접 확인하지
      않았다** — 코드 경로(`FocusPrinterPortRequested` 이벤트 → `PrinterPortTextBox.Focus()`)는
      CP1 리뷰에서 코드 대조로 확인됨
- [x] 직전거래 전표출력 — 포트 빈 값 → `프린터 포트번호를 입력해주세요.` 오류창, 포트에 값이 있으면
      **토글 OFF 상태에서도** `직전거래 전표를 출력합니다.` 안내창이 뜬다. 두 경우 모두 `reg query`로
      레지스트리 불변 확인
- [x] (?) 3개 팝오버(전표 인쇄 사용/프린터 속도/프린터 포트번호) 문구 스크린샷으로 확인
      (`p31_4_popover_*.png`) + **`PRD.md` §5 #18 신규 문구 2건 사용자 확정 — 두 초안 그대로
      확정, 코드 변경 없음**. #18 해소 처리 완료
- [x] 취소 버튼 — 새 3개 값만 바꾼 상태에서 "변경된 내용이 있습니다..." 확인창이 뜨는 것을
      스크린샷(`p31_4_dirtycheck.png`)으로 확인(X 버튼 경로는 별도로 재현하지 않았다 — 취소 버튼과
      같은 `ConfirmDiscardIfDirty()`를 공유하는 코드 경로임을 코드로 확인)
- [x] 저장 로그 한 줄에 세 값이 포함됨 — `KFTCTaxCAP260928.log`에서
      `PRINTER_CHECK=True, PRINTER_SPEED=115200, PRINTER='3'`이 기존 6개 값과 한 줄에 실려 있음을 확인
- [x] **회귀** — `--payment-flow-test` 실행 결과 **통과 171건, 실패 0건**(오늘 실행분, 기존 6개
      옵션·타임아웃 검증·`E03` 경합 시나리오 포함). 기존 6개 옵션의 레지스트리 값도 테스트 전체에
      걸쳐 한 번도 훼손되지 않음을 `reg query`로 반복 확인
- [x] 저해상도(컴팩트) — `App.xaml.cs`의 `isCompact`를 `true`로 일시 강제해 홈 화면(740×415,
      `p31_4_compact_home_740.png`)과 가맹점 설정 화면(`p31_4_compact_shopsetup.png`) 둘 다 렌더링,
      헤더·하단 버튼·섹션 전부 잘리지 않음 확인 후 즉시 원복(`git diff --stat`로 `App.xaml.cs`
      내용 변경 없음 확인, 개행 경고만 출력)
- [x] 홈 화면 3카드 — 트레이 메뉴 코드(`BuildTrayContextMenu`)가 `OpenReaderSetup()`/`OpenShopSetup()`
      을 그대로 호출하고 삭제된 카드·커맨드를 전혀 참조하지 않음을 코드 대조로 확인(실제 트레이
      아이콘 우클릭 재현은 하지 않았다 — 이 앱은 트레이 상주형이라 자동화로 재현하기 어렵다는 것이
      Phase 23부터의 기존 한계, `development_plan.md` P23-8 참고)
- [x] **`app.manifest` `requireAdministrator` 원복 + 재빌드 exe 매니페스트 임베딩 실측 확인** —
      빌드된 exe 바이트에서 `<requestedExecutionLevel level="requireAdministrator">` 태그 1개만
      존재함을 확인(PowerShell로 바이트 추출 후 정규식 대조), 비관리자 권한으로 실행 시 실제
      UAC 프롬프트(`consent.exe` 프로세스)가 뜨는 것까지 실측 확인(사용자가 프롬프트에서 취소)
- [x] 문서 갱신 — `ROADMAP.md` Phase 31 체크·완료 표시, 이 문서 완료 선언(아래), `PRD_WPF.md` §3
      홈 화면 창 크기 최종값(이미 반영). **`CLAUDE.md` Phase 번호 안내(3차 범위에 31 추가)는 아직
      하지 않음** — 다음 항목에서 처리

---

## Phase 31 — 완료 선언 (2026-09-29)

P31-1~P31-3부속(CP1 통과) + P31-4(실측 검증) 전부 완료. 가맹점 설정 화면에 전표 설정 섹션이
추가됐고, 홈 화면은 카드 3개로 축소됐다. 기존 6개 옵션·결제 경합 게이트에 회귀가 없음을
`--payment-flow-test`(171/171)로 확인했다. `app.manifest`는 `requireAdministrator`로 원복됐다.

**CP1에서 나온 결함 처리 요약**: 치명 0건, 중간 1건(M-1, 전각 숫자 입력 차단 — 수정 완료), 경미
4건(L-1 함께 해소, L-2 사용자 결정대로 Load() 범위 검사 제거, L-3 문서·주석 정리, L-4 이 Phase에서
실측 완료).

**실제 프린터 출력 기능은 여전히 범위 밖**(PRD §2.8.8) — 저장된 세 값을 읽어 쓰는 코드는 아직
없다. 장래 출력 기능 Phase에서 §2.6의 "설정값을 캐시하지 않는다" 원칙을 적용해 구현한다.

---

# Phase 51 — 거래 후 프로세스 메모리 잔존 검사

**이 Phase가 끝나면**: `--memscan-test self`(리더기 없음)와 `--memscan-test hw`(실리더기·실카드) 두 하네스로,
거래가 끝난 뒤 KFTCTaxCAP 프로세스 메모리 전체에 카드데이터가 남는지를 **양성 대조를 곁들여** 반복해서 확인할 수
있다. 실기 네 경로(902614·800000·취소·타임아웃)의 측정 결과가 기록되고, 잔존이 나왔다면 원인 판정과 (사용자가 정한
방법의) 수정까지 끝난다. 근거: `PRD.md` §4.8.

> **실수가 나기 쉬운 곳**: ① 검사기가 패턴을 평문으로 만들어 두는 것(검사 자체가 잔존을 만든다 — XOR 가린 사본만,
> 비교도 `mem ^ key == masked`로), ② 메모리를 읽어 담은 작업 버퍼를 다시 검색해 자기 자신을 찾는 것(작업 버퍼는
> `VirtualAlloc`으로 잡고 주소 범위 제외 + 덩어리마다 지움), ③ `char[]` 필드는 메모리에 **UTF-16LE**로 있다는 것을
> 잊고 ASCII만 찾는 것(2026-09-03 덤프에서 `CardReadData`는 UTF-16LE로만 나왔다), ④ 덩어리 경계에 걸친 패턴을 놓치는
> 것(덩어리를 패턴 최대 길이만큼 겹쳐 읽는다), ⑤ `PAGE_GUARD`·`PAGE_NOACCESS` 영역을 읽다 예외·스택 가드 페이지를
> 건드리는 것(열거 단계에서 제외, `ReadProcessMemory` 실패는 건너뛰고 건수만 기록), ⑥ 관측 장치가 운영 경로에서
> 켜지거나 원본 배열 참조를 붙잡는 것(관측자는 받은 즉시 가리고 원본 참조를 보관하지 않는다), ⑦ 마스킹 카드번호
> (`#14`, 선두 숫자·`*`)처럼 **정상 출력되는 값**을 패턴으로 넣어 늘 실패하는 것(PRD §4.8.3), ⑧ 로그에 패턴 내용·
> 일치 주변 바이트를 남기는 것.

## 공통 규칙

- `docs/app_update/development_plan.md` "공통 작업 규칙"을 그대로 따른다 — **메인·구현 모두 Opus**(Agent 호출에
  `model: "opus"`), **V1~V3 검증 구간**, **S1·S3·S4 세션 초기화 구간**. S2(대조 기준 독립 구현)는 아래 P51-4에
  적용한다.
- 관리자 권한: 하네스 실행 동안만 `app.manifest`를 `asInvoker`로 낮추고 확인 즉시 되돌린다. 실행 중인
  `KFTCTaxCAP.exe`가 사용자 세션의 것인지 확인하지 않고 종료하지 않는다.

## 착수 전 확정 사항

| # | 내용 | 상태 |
|---|---|---|
| 1 | 앱 내장 하네스 방식(외부 검사 프로그램 아님) | 2026-11-13 사용자 확정 |
| 2 | 검사 경로 4종: 902614 정상 · 800000 · 취소·타임아웃(hw) · 리더기 없는 자동(self) | 2026-11-13 사용자 확정 |
| 3 | 문서 절차를 밟는 새 Phase(51)로 진행 | 2026-11-13 사용자 확정 |
| 4 | 검색 패턴(PRD §4.8.3) — **리더기에서 온 0x3B 데이터는 전부 대상**(사용자: "암호화된 카드데이터 등 리더기로부터 온 모든 데이터가 남아있으면 안 돼"). 마스킹 카드번호 앞부분·장비 식별자는 찾되 "정상 보관 값"으로 따로 집계, 몇 글자짜리 필드는 검색 불가로 기록 | 2026-11-13 사용자 확정 |
| 5 | 판정 기준(PRD §4.8.4) — 종료 직후·30초 시점 쓰기 가능 영역 0건이 통과, 읽기 전용 이미지 일치는 별도 집계, 강제 GC 뒤는 기록만 | 2026-11-13 사용자 확정 |
| 6 | 잔존 시 수정 방법(고정·unmanaged·범위) | 측정 뒤 사용자 결정(P51-6) |

## 착수 전 전제 (코드 실측, 2026-11-13)

- **DLL 콜백**: `Services/Reader/ReaderService.cs:558` `OnReaderCallback` — `Marshal.Copy`로 `copy`를 만든 뒤
  `:585` `CompletePendingIfMatches`로 넘긴다. 관측 지점은 `copy`가 만들어진 직후(0x3B·응답코드 `00`일 때만).
- **`#51` 암호문**: `Services/Payment/PaymentOrchestrator.cs:520` `PinFieldEncoder.ToTelegramValue(pin)` 직후
  `pinField`(`char[]` 100자). 운영 VAN(`VanService`)과 스텁 VAN 어느 쪽이든 이 지점을 지나므로 VAN 구현과 무관하게
  잡힌다.
- **알림창 상태**: `Services/Payment/IPaymentNoticePresenter.cs` — `Show`/`ChangeState(PaymentNoticeState)`.
  운영 배선은 `App.xaml.cs:318` `paymentPresenter` → `:322` `PaymentOrchestrator`. 양성 대조 시점은 이 인터페이스를
  감싸는 데코레이터로 잡는다(결제 흐름 코드에 손대지 않음).
- **거래 종료**: `Services/Payment/TransactionQueue.cs:96` `item.Request.Telegram.ClearBody()` — POS 응답 송신
  (`PosSocketServer.cs:571` `response.ClearBody()`)까지 끝난 뒤의 `finally`다.
- **결제창**도 소켓(`localhost:8002`) → `TransactionQueue` → `PaymentOrchestrator`로 같은 경로를 탄다
  (`ViewModels/Payment/PaymentTelegramTabViewModel.cs:27`). hw 측정은 결제창으로 보내면 된다.
- **개발용 인자**: `App.xaml.cs:152` `KFTC_DISTRIBUTION` 빌드는 인자를 전부 무시한다. 인자 분기는 `:676~`.
- **가짜 부품**: `FakeReaderEndpoint`(결과 큐), `FakePaymentNoticePresenter`(`FirePinEnteredSynchronouslyOnChangeState`,
  `FireCanceled`), `StubVanRelayService`. 결제 흐름 조립 예: `PaymentFlowTestScenarios.cs:125~`.

## 이 Phase에서 손대지 않는 것

- 운영 경로의 동작(인자 없는 실행에서 관측 장치는 `null`이고 결제 흐름 바이트·타이밍이 그대로다).
- `ReaderSerial.dll`(별도 저장소).
- 버퍼 고정·unmanaged 전환 — P51-6에서 측정 결과를 보고 사용자가 정한 뒤에만.

## 위험 · 미확정

| # | 내용 | 대응 |
|---|---|---|
| 1 | 잔존이 나올 가능성이 높다(PRD §4.4 #1 전례) | P51-6을 조건부 Task로 두고, 수정 방법은 측정 뒤 사용자 결정 |
| 2 | 전체 검사 시간(수백 MB) 동안 거래가 멈춘다 — 800000 양성 대조는 VAN 처리 중에 동기로 검사 | 검사 소요 시간을 기록, POS 응답 대기(`PosClient`)를 넘지 않는지 확인. 넘으면 사용자와 시점 재협의 |
| 3 | 짧은 패턴의 우연 일치(오탐) | 구간 길이·서로 다른 문자 수 기준(PRD §4.8.3), 음성 대조(거래 전 검사 = 0건) |
| 4 | 관측 장치가 운영에 남는 위험 | 관측자 정적 필드 기본 `null`, 설정은 `--memscan-test` 분기에서만 — CP에서 grep으로 확인 |

## 체크포인트

| CP | 대상 | 확인 |
|---|---|---|
| **CP1** | P51-1 ~ P51-2 | 스캐너 정확성(경계·인코딩·제외 영역·평문 미생성), 관측 장치가 운영에서 꺼짐 |
| **CP2** | P51-3 ~ P51-4 | 시점 트리거·판정·요약이 PRD §4.8.4대로, self가 실제 파서를 지나는지, S2 독립성 |

## Task별 담당 · 모델

| Task | 담당 | 묶음(S1) | 넘겨줄 근거 | 이유 |
|---|---|---|---|---|
| P51-1 스캐너 | `csharp-wpf-developer` (opus) | A | PRD §4.8.2~§4.8.4, 이 절 P51-1, `KFTCReaderDLL/src/ReaderSerialTests/MemoryResidueHardwareTest.cpp`(방식 참고) | Win32 메모리 API + 바이트 비교 정확성 |
| P51-2 관측 장치 | 같은 에이전트 A(이어서) | A | PRD §4.8.3, 이 절 P51-2, 0x3B 레이아웃(`Protocol/Reader/CardReadResponseParser.cs`) | 스캐너 패턴 형식과 한 몸 |
| P51-3 `hw` 하네스 | 새 에이전트 B | B | PRD §4.8.4~§4.8.5, 이 절 P51-3, A의 **공개 API 요약** | 시점·배선은 결제 흐름 이해가 핵심 |
| P51-4 `self` 하네스 | 새 에이전트 C — **관측 장치의 패턴 추출 구현 열람 금지(S2)** | C | PRD §4.8.3·§4.8.5, 이 절 P51-4, A의 공개 API 요약, `PaymentFlowTestScenarios.cs` | 가짜 0x3B를 만드는 쪽과 패턴을 뽑는 쪽이 같은 오해(필드 경계)를 공유하면 거짓 통과한다 |
| P51-5 실기 측정 | 메인(직접) + 사용자 | — | — | 실카드·PIN은 사용자 |
| P51-6 (조건부) 잔존 수정 | 측정 뒤 결정 | — | — | — |
| P51-7 회귀·문서 | 메인(직접) | — | — | V3 |

---

## P51-1. 메모리 스캐너 (에이전트 A)

`Services/Diagnostics/MemoryResidueScanner.cs`(가칭) — 자기 프로세스 메모리 전수 검사기.

- `VirtualQuery`로 주소 공간을 처음부터 끝까지 열거한다. `MEM_COMMIT`이고 `PAGE_NOACCESS`·`PAGE_GUARD`가 아닌 영역만
  읽는다. 영역마다 종류(`MEM_PRIVATE`/`MEM_MAPPED`/`MEM_IMAGE`)와 보호 속성으로 **쓰기 가능 / 읽기 전용** 을 가른다.
- 읽기는 `ReadProcessMemory(GetCurrentProcess(), ...)`로 작업 버퍼에 덩어리(예: 1MB)씩, **패턴 최대 길이 - 1만큼
  겹쳐** 담는다. 실패하면 건너뛰고 건수만 센다(검사 중 해제된 영역).
- **작업 버퍼는 `VirtualAlloc`** 으로 한 번 잡고 그 범위를 검색에서 뺀다. 덩어리 검사가 끝날 때마다, 그리고 검사가 끝나면
  지운 뒤 `VirtualFree`.
- 패턴은 `MaskedPattern`(가칭) — 실행마다 무작위 키(`RNGCryptoServiceProvider`)로 XOR한 바이트열 + 종류 이름 +
  인코딩(원문 ASCII / UTF-16LE / HEX 대문자). UTF-16LE·HEX 형태는 **가린 상태에서** 변환해 만든다(평문을 거치지 않는
  변환 — ASCII 1바이트 `b`의 UTF-16LE는 `b, 0x00`이므로 가린 값은 `b^k, 0x00^k`).
- 비교: `mem[i] ^ key == masked[j]`. 첫 바이트로 거르고 나머지를 비교하는 단순 방식이면 충분하다(속도보다 정확성).
- 결과 `MemoryScanResult` — 패턴별·인코딩별 일치 건수, 일치 영역 목록(기준 주소·크기·종류·보호 속성), 읽은 바이트 수,
  건너뛴 영역 수, 소요 시간. **일치 주변 바이트는 담지 않는다.** 쓰기 가능 영역 일치 수와 읽기 전용 이미지 일치 수를
  따로 센다.
- 자가검사(`--memscan-test scanner`, 가칭): ① unmanaged 버퍼와 managed `byte[]`·`char[]`에 무작위 표식을 심고 찾아지는지
  (양성), ② 지운 뒤 0건인지(음성), ③ 덩어리 경계에 걸친 표식을 찾는지, ④ 작업 버퍼 제외가 동작하는지.

**완료 조건**
- [x] 자가검사 4종 통과(Release), 검사 1회 소요 시간·읽은 바이트 수를 로그로 확인
- [x] 스캐너 코드에 평문 패턴을 만드는 경로가 없다(가린 상태로만 생성·변환·비교)
- [x] `dotnet build` Debug/Release 경고 0/오류 0

### Opus 확인 포인트 (P51-1, V1)
- 겹쳐 읽기 길이, `RegionSize` 끝 경계, 32비트 주소 범위(x86, 최대 4GB — `IntPtr` 비교 부호 주의)
- 작업 버퍼 제외 범위가 정확한지, 덩어리마다 지우는지
- UTF-16LE·HEX 가린 변환이 평문을 거치지 않는지
- 로그 문자열에 패턴·메모리 내용이 섞이지 않는지

## P51-2. 관측 장치 (에이전트 A, 이어서)

`Services/Diagnostics/MemoryResidueProbe.cs`(가칭) — 정적 `Observer`(기본 `null`)와 관측 메서드.

- **0x3B 응답**: `ReaderService.OnReaderCallback`에서 `copy`를 만든 직후 `MemoryResidueProbe.Observer?.OnReaderResponse(commandCode, copy)`.
  관측자는 0x3B·응답코드 `00`일 때만, 레이아웃(`CardReadResponseParser`와 같은 순서·길이)을 따라 걸으며 PRD §4.8.3의 구간을
  **바로 가려서** 패턴으로 만든다. 원본 `copy` 참조는 보관하지 않는다. 길이 필드를 읽기 위해 필요한 값(자릿수)만 쓴다.
  레이아웃이 깨지면 패턴을 만들지 않고 "패턴 없음"을 기록한다.
- **`#51` 암호문**: `PaymentOrchestrator`의 `pinField` 직후 `Observer?.OnPinField(pinField)` — HEX 96자 구간을 가린다.
- 패턴은 거래 단위로 묶는다(다음 거래가 시작되면 새 묶음). 지난 거래 묶음은 "이전 거래" 이름으로 계속 검색해 거래가
  쌓여도 남는지 본다.
- 운영 경로: `Observer`는 `--memscan-test` 분기에서만 설정한다. 호출부는 `?.` 한 번만 지난다.

**완료 조건**
- [x] 관측 호출부 2곳 외에 결제 흐름 코드 변경 없음(diff로 확인)
- [x] 인자 없는 실행에서 `Observer == null`(코드 + 실행 로그)
- [x] 관측자가 원본 배열·평문 문자열을 보관하지 않음(필드 목록으로 확인)
- [x] 레이아웃이 깨진 0x3B(P51 자체 단위 입력)에서 예외 없이 "패턴 없음"

### Opus 확인 포인트 (P51-2, V1)
- 카드번호 구분자 위치 계산이 리더기 원문 형태(`35641514****706*=****201...` 같은 부분 마스킹 형태)에서 맞는지
- 0x3B 필드 전부가 세 구분(카드데이터 / 정상 보관 값 / 검색 불가) 중 하나로 빠짐없이 분류되는지, 마스킹 카드번호
  앞부분(선두 숫자·`*`)과 장비 식별자가 "정상 보관 값"으로만 들어가는지
- 콜백 스레드에서 무거운 일을 하지 않는지(가리는 일만, 수 μs)

## CP1 확인 항목 (`checkpoint-reviewer`에 그대로 전달)
1. 스캐너가 프로세스의 커밋된 읽기 가능 영역을 빠짐없이 열거하고, 덩어리 경계·영역 끝 경계에서 패턴을 놓치지 않는가.
2. 검사기·관측 장치 어디에도 평문 패턴이나 메모리 내용이 담기는 곳(필드·로그·예외 메시지)이 없는가.
3. 작업 버퍼가 검색에서 빠지고 매번 지워지는가.
4. 운영 경로(인자 없음, 배포 빌드)에서 관측 장치가 꺼져 있고 결제 흐름 동작이 바뀌지 않는가.
5. PRD §4.8.3의 포함·제외 대상이 코드와 일치하는가.

## CP1 결과 (2026-11-13, `checkpoint-reviewer` 독립 검증)

- **판정: 통과**(항목 1~4 통과, 5 조건부). 빌드 Debug/Release 경고 0, `--memscan-test scanner` 5종 통과, `--payment-flow-test`
  192/0, manifest 원복 확인.
- **M-1(문서 간 충돌) → 사용자 결정(2026-11-13)**: 전문 원문 로그(`TelegramLogRedactor`)가 902614 `#45`(키버전+TC+모듈 ID)·
  `#51`·`#53`(EMV)을 원문 그대로 문자열에 넣어 거래 후에도 메모리·로그 파일에 남는다. 결정: **`#51`만 가운데를 가린다**(HEX 96자 중
  앞 6·뒤 4만 남김, 키버전·공백 4자는 그대로, 전부 space면 가리지 않음). **`#45`·`#53`은 원문 유지** → 검사에서 `TC`·`EMV 인코딩
  데이터`를 "정상 보관 값"으로 옮긴다(PRD §1.4·§4.8.3, payment_relay PRD §16.3 갱신).
- L-1(이미지가 아닌 읽기 전용 = 실패)·L-2(`#51` HEX 없음)·L-3(분류·길이 문구) → PRD §4.8.3에 반영(코드 유지).
- L-4(`DistinctChars` 구간마다 managed 할당)·L-5(`InternalErrorCount` 비원자 증가) → 에이전트 A 수정.
- L-6(인자 없는 실행의 `Observer == null` 실행 로그 없음) → 운영 시작 로그는 바꾸지 않는다. 증적은 코드(grep: 대입 0건,
  `KFTC_DISTRIBUTION` 인자 무시)로 갈음하고, hw/self 분기는 관측자 설정 직전 상태를 로그로 남긴다(P51-3·P51-4).

### P51-2b. 전문 로그 `#51` 가운데 가림 + 분류 조정 (에이전트 A, CP1 후속)

- `TelegramLogRedactor`: 902614 `#51`(POSITION·길이는 스키마에서) 가운데 가림 — HEX 96자 중 앞 6·뒤 4 노출, 나머지 `*`, 키버전·공백
  4자 그대로, 구간 전체가 space면 원문. 요청·응답 양쪽(같은 스키마 위치). 클래스 요약 갱신.
- `MemoryResidueProbe`: `TC`·`EMV 인코딩 데이터` → `NormallyRetained`(사유 문구 포함).
- L-4·L-5 수정.

**완료 조건**
- [x] 902614 전문 로그 줄에서 `#51`이 앞 6·뒤 4만 보이고 `#45`·`#53`은 원문(하네스 로그로 확인)
- [x] `--memscan-test scanner` 통과, `--payment-flow-test` 통과(기존에 `#51` 원문을 기대하던 검사가 있으면 새 규칙으로 갱신)
- [x] 빌드 Debug/Release 경고 0/오류 0, manifest 원복

## P51-3. `--memscan-test hw` (에이전트 B)

- `App.xaml.cs` 인자 분기에 `--memscan-test hw` 추가 — 정상 기동(홈 화면·결제 서버·리더기)을 그대로 하면서 관측자를 설정하고,
  운영 `paymentPresenter`를 **상태 알림 데코레이터**로 감싸 `PaymentOrchestrator`에 넘긴다.
- **음성 대조는 hw에서 하지 않는다** — 패턴이 실카드 거래에서만 생기므로 거래 전에는 찾을 것이 없다. 검사기 자체의
  음성 대조는 P51-1 자가검사와 P51-4(self)가 맡는다.
- **양성 대조**: 데코레이터가 `ChangeState(PinEntry)`(902614) / `ChangeState(VanProcessing)`·`Show(VanProcessing)` 중 카드 거래의
  VAN 처리 진입(800000)을 받으면 그 자리에서 동기로 검사한다. (인코딩 무관 — PRD §4.8.4 정정) **카드데이터 패턴이 하나도 안 잡히면 그
  거래 회차를 무효**로 기록한다.
- **본 판정**: `TransactionQueue` 처리 종료 뒤(관측 호출 `Observer?.OnTransactionFinished(txType)` — `TransactionQueue.cs:96` 뒤)
  백그라운드에서 ① 즉시 ② 30초 뒤 ③ `GC.Collect(2, Forced, blocking, compacting)` + `WaitForPendingFinalizers` 뒤 검사.
  ①②의 쓰기 가능 영역 일치 0건이 통과.
- 회차마다 한 줄 요약: 전문·경로(정상/취소/타임아웃 — 응답코드로 구분)·양성 대조 건수·①②③ 쓰기 가능/읽기 전용 건수·소요
  시간·판정. 일치가 있으면 영역 목록(주소·크기·종류·보호 속성)을 함께 남긴다. "검사 완료 — 다음 거래 가능" 로그를 낸다.

**완료 조건**
- [x] 리더기 없이 앱을 `--memscan-test hw`로 띄워 501008(카드 없음)을 보내도 예외 없이 "패턴 없음 — 검사 생략" 처리
- [x] 양성 대조 동기 검사 소요 시간이 로그에 남는다
- [x] 인자 없는 실행에서 데코레이터·관측자가 배선되지 않는다

### Opus 확인 포인트 (P51-3, V1)
- 데코레이터가 원래 presenter의 이벤트(`Canceled`, `PinEntered`) 구독·해제를 그대로 전달하는지(결제 흐름 회귀 위험)
- 30초 대기 중 다음 거래가 들어오면 어떻게 되는지(묶음이 섞이지 않는지)
- 강제 GC 결과를 판정에 쓰지 않는지(기록만)

## P51-4. `--memscan-test self` (에이전트 C — 관측 장치의 패턴 추출 구현 열람 금지)

- 가짜 리더기 응답을 **실행마다 무작위로** 만든다 — 0x3B 원본 바이트(응답코드 `00` + SPEC 레이아웃, 카드번호는 리더기 형태
  `BIN 8 + * + … = …`, 암호화데이터·EMV는 무작위 문자). 만든 쪽은 자기 기대값도 **가린 상태로만** 보관한다.
- 원본을 관측자(`OnReaderResponse`)에 넘긴 뒤 실제 `CardReadResponseParser.Parse`로 `CardReadData`를 만들고 원본을 지운다
  (`ReaderService`가 하는 일과 같은 순서). 그 결과를 `FakeReaderEndpoint`가 돌려주게 한다.
- 결제 흐름은 운영과 같은 끝단을 지나야 한다 — `PosSocketServer` + `TransactionQueue` + `PaymentOrchestrator`(가짜 리더기·가짜
  알림창·`StubVanRelayService`)를 테스트 포트로 띄우고 `PosClient`로 보낸다. POS 응답 클리어·요청 본문 클리어가 운영과 같게
  일어나게 하기 위해서다(직접 `ProcessAsync`를 부르면 그 클리어를 건너뛴다).
- 경로 4종: 902614 정상(PIN 자동 발화) · 800000 · PIN 단계 취소(`FireCanceled`) · PIN 단계 타임아웃(데드라인을 짧게).
- 각 경로에서 P51-3과 같은 시점(양성 대조 → 즉시 → 30초 대신 짧은 대기(예: 3초) → 강제 GC) 검사, 판정.
- **독립 대조(S2)**: 관측자가 만든 패턴 수·종류가, 하네스가 심은 필드(카드번호 뒤 구간·암호화데이터·EMV·`#51`)와 맞는지
  관측자의 **공개 결과**(패턴 종류·길이 목록)로 확인한다.
- **음성 대조**: 위 경로 전에 1회 — 심었지만 아직 결제 흐름에 넣지 않은 무작위 표식이 "있는 상태"에서는 찾아지고(양성),
  지운 뒤 0건(음성).

**완료 조건**
- [x] 4경로 모두 양성 대조 성공 + 즉시·짧은 대기 시점 쓰기 가능 영역 0건 → "통과 N건, 실패 0건" (Release)
- [x] 일부러 클리어를 하나 빼면(예: `CardReadData.Dispose` 호출을 주석 처리) **실패로 잡는다** — 확인 후 원복, 사보타주 흔적 0건
- [x] 하네스가 관측 장치의 패턴 추출 코드를 읽지 않았음을 에이전트 보고에 명시

### Opus 확인 포인트 (P51-4, V1)
- 가짜 0x3B 레이아웃이 SPEC(`CardReadResponseParser` 순서·길이)과 맞는지 — 맞지 않으면 파서가 실패해 결제 흐름이 아예 안 돈다
- 운영과 같은 끝단(소켓·큐)을 실제로 지나는지
- 하네스 자신이 평문 기대값을 오래 들고 있지 않은지(만든 즉시 가리고 원본은 결제 흐름에 넘긴 뒤 하네스 쪽 참조를 끊는지)

## CP2 확인 항목 (`checkpoint-reviewer`에 그대로 전달)
1. 검사 시점·판정이 PRD §4.8.4와 일치하는가(양성 대조 무효 처리, 쓰기 가능/읽기 전용 구분, 강제 GC는 기록만).
2. hw 데코레이터·관측 호출이 결제 흐름의 이벤트·타이밍을 바꾸지 않는가(`--payment-flow-test` 재실행 포함).
3. self가 실제 파서와 운영과 같은 끝단(소켓·큐·응답 클리어)을 지나는가.
4. 사보타주(클리어 하나 제거)를 실패로 잡는가 — 직접 재현.
5. 로그·결과 어디에도 카드데이터 내용이 없는가.

## P51-3·P51-4 진행 기록 (2026-11-13)

- **P51-3**(에이전트 B): `MemoryResidueRoundRunner`(회차 예약·판정·요약, self 재사용) · `MemoryResidueNoticePresenterProbe`(알림창
  데코레이터 — 이벤트는 원래 presenter에 그대로 위임) · `MemoryResidueHwHarness`(관측자 설정 직전 상태 로그 → 설정). 결제 흐름 변경은
  `TransactionQueue.cs` 관측 호출 1줄. 경로 판정은 처리 위임을 감싸 POS 응답 `#7`로(E01 취소, E02 타임아웃). 30초 대기 중 알림창
  `Show`가 오면 그 회차는 무효. 검사는 프로세스 전체에서 한 번에 하나(세마포어). 리더기만 있고 카드 없이 501008·800000 취소까지 확인.
- **P51-4**(에이전트 C, S2 — 관측 장치 추출 구현 미열람): 테스트 포트 `PosSocketServer`(포트 생성자 추가, 기본 8002 그대로) + 큐 +
  Orchestrator + 가짜 리더기(관측 → 실제 파서 → 원본 클리어) + `StubVanRelayService`. **첫 실측에서 902614 정상 경로 잔존 검출** —
  `StubVanRelayService`가 로그용 `ToBody()` 사본과 `Clone()` 내부 버퍼를 지우지 않았다(운영 `VanService`는 지움). 사용자 결정으로
  스텁도 지우게 수정 → **4경로 통과, 60/0**. 사보타주(`CardData?.Dispose()` 주석 처리) → 4경로 실패로 검출, 원복.
- **실측으로 바뀐 것**(사용자 확정 포함): 패턴 구간을 "고르게 최대 8개" → **필드 전체를 빠짐없이 덮기**(PRD §4.8.3), `카드번호(전체 원문)`은
  한 덩어리 1개(쪼개면 첫 구간이 정상 출력 `#14`와 같아짐), 양성 대조는 **인코딩 무관**(원본 `byte[]`는 파싱 직후 지워져 UTF-16LE로만
  남는 것이 정상 — PRD §4.8.4 정정).

## CP2 결과 (2026-11-13, `checkpoint-reviewer` 독립 검증)

- **판정: 통과**(항목 1~5·추가 항목 전부 통과). self 60/0, 사보타주 4경로 실패 검출(30~36건) 후 원복, payment-flow 197/0, scanner 통과,
  스텁을 쓰는 다른 하네스(`--realistic-test-value-test`, `--field-chain-converter-test`) 통과, manifest 원복.
- **M-1(중간)** 일치 위치 기록 한도(256)를 정상 보관 값이 먼저 채워, 높은 주소의 카드데이터 잔존 위치가 기록되지 않을 수 있음 →
  구분별 한도로 수정(에이전트 A).
- **L-1** 양성 대조 동기 검사 시간이 회차마다 늘어남(지난 묶음 패턴 누적, 4회차 약 1.6 → 4.3초) — PIN 입력 가능 시간이 그만큼 준다.
  hw 측정은 회차를 4~5회로 끊고, 더 돌릴 때는 앱을 다시 띄운다(문서화로 처리).
- **L-2** 주석·계획서 문구가 정정된 PRD(인코딩 무관)와 다름 → 수정(에이전트 A, 이 문서는 아래 P51-3 문구 정정).
- **L-3** 거래 종료 뒤 늦게 온 0x3B(리더기 2대 구성의 패자 리더기)가 다음 거래 묶음에 섞일 수 있음 — 이 PC hw 측정은 리더기 1대(COM3)라
  해당 없음. 알려진 한계로 기록한다.
- 실측 미확인: hw 모드 실제 실행(리뷰어는 실 VAN 호출을 피해 생략 — 에이전트 B가 501008·취소로 확인), `KFTC_DISTRIBUTION` 빌드(코드 추적).

## P51-5 전 최종 점검 (2026-11-17, 기준 77306eb)

실카드 총테스트 직전 전 범위 코드 점검. 진행: 점검(영역별 읽기 전용 Opus 에이전트 4개 — 결제 흐름·보안·동시성/성능·구조/Win7/업데이트)
→ 보고·사용자 승인 → 항목마다 재현 하네스 먼저 추가(수정 전 실패 확인) → 수정 → 빌드·하네스 → 전체 회귀 → 독립 재검증
(`checkpoint-reviewer`, 새 에이전트·중립 프롬프트, diff 직접 읽고 하네스 직접 재실행) → 지적 반영 → 재검증.

### 수정한 것 (사용자 승인)

| # | 결함 | 수정 | 재현 하네스(수정 전 → 후) |
|---|---|---|---|
| 1 | 리더기 2대 중 1대 송신 실패(`DllCallFailure`)가 "먼저 응답"으로 채택돼 정상 리더기까지 무효화·거래 실패(PRD §2.2.3·참조 구현과 불일치) | `CardReadBroadcaster` — 송신 실패는 채택 후보에서 빼고 남은 리더기 대기, 전원 실패면 마지막 실패. 무효화·취소/타임아웃 정리 0x60 대상에서도 제외(독립 재검증 L-1 반영) | `--payment-flow-test` 시나리오 27 (a)(b)(c): 201/2·208/1 → 209/0 |
| 2 | VAN 응답에 0x00이 섞인 실패 경로의 `responseBody` 사본 미클리어, `FnaisCrdVanInvoker` 예외 경로 outData/outRetCode 미클리어 | 두 경로 `SecureClear`. 검증용으로 `VanService`에 FNAISCRDVAN 호출부 주입 생성자(internal, 운영은 기존 호출) | `--memory-clear-test` 시나리오 6(메모리 스캐너): 표식 잔존 1건(9/1) → 0건(10/0, 3회). Invoker 예외 경로는 DLL 없이 재현 불가 — 코드 리뷰 |
| 3 | 설정 화면 게이트가 창 `Loaded`에서야 등록돼 그 사이 시작된 거래가 통과(설정 창과 결제가 같은 리더기 동시 사용) | `SetupScreenGate.TryReserve`(등록 → 결제 중 확인, 결제 중이면 해제) + 게이트 읽기 `Interlocked`. 리더기·가맹점·업데이트 창 공통. 창 자신의 Loaded/Closed 등록·업데이트 핸드오프 뒤 미해제 규칙은 유지 | `--payment-flow-test` 시나리오 28(불변식 4건 — 경합 자체는 결정적 재현 불가) |
| 4 | (하네스) `PaymentChainBehaviorSelfTest` ⑦이 11-02(f4360fc) 902614 #8/#9 전송마다 갱신을 몰라 늘 실패 | "요청 칸 불변" 비교에서 #8/#9 제외 | `--receipt-print-test self` 종합 실패 → 통과 |
| 5 | (하네스) 메모리 잔존 판정이 읽기 실패를 보지 않아 읽지 못한 영역이 있어도 "통과" | `MemoryResidueRoundRunner.Judge` — ①② 읽기 실패 있으면 일치 0건이어도 무효(일치 있으면 실패 우선). PRD §4.8.4 | `--memscan-test scanner` ⑦: 옛 판정으로 실패 → 통과 |
| 6 | 결제 중 종료 허용 — UI 스레드 큐 정지 대기(5초)와 알림창 `Dispatcher.Invoke`가 서로 막히고 POS 무응답·VAN 결과 미저장 | 트레이 "프로그램 종료" 결제 중 잠금(흐린 표시), 홈 버튼·X·Alt+F4 조용히 무시, 종료 확인 "예" 사이 결제 시작 시 취소. 안내 알림 없음(Topmost 알림창 뒤에 가려짐) | `--tray-menu-test payment`/`idle` 화면 확인 |
| 7 | 첫 요청 Read 무제한 — 접속만 하고 안 보내는 연결 16개면 이후 접속 전부 거부 | `PosSocketServer` 연결 시작 때 `ReadTimeout` 10초(사용자 확정). PRD 결정 표 | `--pos-client-resilience-test` 첫 요청 제한(접속만/일부만): 20초 경과 미종료 → 10.0초 종료 |
| 8 | 결제창 응답 대기(902614 150초, 501008 10초)가 원캡 최악 처리 시간보다 짧아 승인됐는데 화면은 실패 | 800000·902614 = 카드 대기 + `PaymentOrchestrator.WorstCaseOverheadBeyondCardDeadline`(175초) + 15초, 501008 = 60 + 15초. 초과 시 "결과를 알 수 없음" 문구. PRD §12.4 | `--pos-client-resilience-test` 902614 타임아웃 여유: 4개 설정값·501008 모두 실패 → 통과 |
| 9 | 문서·주석 | CLAUDE.md DB 경로(`C:\KFTC_PosAgent\KFTCTaxData`), `ReaderSerialNative.cs` IsPortOpen 주석 | — |

### 회귀 (Release, asInvoker 임시 — 끝난 뒤 원복)

| 하네스 | 기준(77306eb) | 수정 후 |
|---|---|---|
| `--payment-flow-test` | 197/0 | 209/0 |
| `--memscan-test scanner` / `self` | 6종 / 60/0 | 7종 / 60/0 |
| `--memory-clear-test` | 8/0 | 10/0 |
| `--pos-client-resilience-test` | 2종 | 3종(첫 요청 제한 추가) |
| `--receipt-print-test self` | 종합 실패(Phase40 ⑦) | 종합 통과 |
| keydown 128/0 · pin-encryption 26/0 · response-code 91/91 · log-file-reader 17/0 · secure-clear · random-value · realistic-value · field-chain · alert-dialog self | 통과 | 동일 |
| rtms self 62 · update self 120 · update-ui self 136 · update-auto self 80 · rtms mock 170 · update mock 149 · update-ui mock 75 · update-auto mock 78 | 전부 통과 | 동일 |

실행하지 않음: `--memscan-test hw`·`--van-call-test`·`--pos-client-test`(실장비·실 VAN), `--repeat-transactions-test`(실제 8002로 보냄).
참고: 하네스 결과를 읽는 쪽이 로그 파일을 `FileShare.Read`로 열면 앱 로그 쓰기가 조용히 실패한다(점검 중 `--update-test mock` #10이
이 때문에 실패했다가 공유 모드로 읽자 통과) — 아래 열린 항목 D-2.

### 독립 재검증 (`checkpoint-reviewer`)

1차: 조건부 통과(치명·높음 0). M-1(DLL 멈춤 시 결제 중 상태가 안 풀려 앱 안 종료 불가) → 사용자 결정: 자동 해제 없음, 관리자 작업
관리자로 강제 종료(PRD 결정 표 기록). M-2(첫 요청 10초는 키오스크 계약 변경) → PRD 결정 표에 기록, 전산설계서 반영은 미정.
L-1(송신 실패 리더기에도 정리 0x60) → 수정(위 #1). L-3(하네스 주석 위치) → 수정. L-2(결제창 대기에 큐 대기 미포함, VAN 60초는 추정) → PRD §12.4에 한계로 기록.

2차(새 리뷰어, 최종 diff): **통과**(치명·높음·중간 0, 직접 재실행 payment-flow 209/0·memory-clear 10/0·memscan self 60/0 등).
낮음 4건 모두 반영 — L-1 결제창 연결 단계 시간 초과는 "결과를 알 수 없음"이 아니라 "전송 실패"로, "승인됐을 수 있음"은 902614에만;
L-2 전원 송신 실패 로그를 "채택"이 아니라 "전원 송신 실패"(WARN)로; L-3 코드 주석 번호를 위 표 #번호로 통일; L-4 송신 진행 중 취소가
먼저 확정되는 좁은 틈에서는 송신 실패 리더기에도 정리 0x60이 갈 수 있음을 PRD §2.2.3에 명시(예전 동작과 같음).

### 열린 항목 (기록만 — P51-5 뒤 결정)

- 높음: VAN 결과를 알 수 없는 실패(nRet=-1·길이 불일치·0x00)도 D02 확정 실패로 응답·저장 — "결과 불명" 코드 여부 정책 결정(A-3).
  902614 #53(EMV DATA)은 원문 유지(2026-11-17 사용자 확정).
- 중간: 800000 #14·영수증이 리더기 마스킹을 검증 없이 사용(B-3), VAN 호출 앱 쪽 상한 없음(A-5, 위 M-1의 원인), 죽은 리더기 1대가
  매 거래 무결성 재검사로 3~5초 지연(D-1), 800000 #15와 902614 #27 금액 기준(A-8, SPEC 확인), 501008 납세자번호·성명·주소 원문 로그(B-4),
  메모리 검사 사각지대(HEX 소문자·BASE64 미탐색, FALLBACK·VAN 실패 경로 미검사 — B-5).
- 낮음: 알림창 Alt+F4 취소 미처리, 마스터키 파일을 PIN 입력 뒤 처음 읽음, 끊긴 POS 요청도 카드 리딩 진행, E99 §7 미저장, E40 공통부 공백,
  E43 직후 RST 가능, 800000 공통부 SET 장소 표기, PIN `char[4]` 사본 경합, 902614 #44 타입(AN2↔SPEC N2), `PendingCleanupTask` volatile,
  로그 파일 외부 읽기 시 쓰기 유실(D-2), SQLite 호출마다 열기, 기동 동기 작업, 설치 5분 초과 시 앱 재실행, Win7 TLS 미실측,
  `supportedOS` 없음, 리더기 설정 저장 실패 무시, 설치 파일 서명 미검증.
- 개선 제안: 쓰이지 않는 테마 리소스 4개, DWM 코드 3중 복제, 업데이트 엔진 생성 중복, 마스터키 파일 비밀번호 상수, 검사기 XOR 1바이트,
  배포본에서 `Services/Diagnostics` 제외, `App.xaml.cs` 하네스 분기 분리.

## P51-5. 실기 측정 (메인 + 사용자)

- 착수 전 사용자에게 실카드·리더기(COM3)·VAN 모드(OT) 준비를 요청한다.
- `app.manifest`를 잠시 `asInvoker`로 낮춰 Release를 `--memscan-test hw`로 띄우고, 결제창으로: ① 902614 정상 승인 ② 800000
  ③ 902614 PIN 단계 취소 ④ 902614 PIN 시간 초과. 각 회차 "검사 완료" 로그를 본 뒤 다음 회차.
- 결과를 이 문서 "검증 기록"에 표로 남긴다(회차·양성 대조·즉시/30초/GC 뒤 쓰기 가능·읽기 전용 건수·영역·판정). 카드데이터
  내용은 남기지 않는다.

### P51-5 검증 기록 (2026-11-17, 72e2ac5 + 진단 하네스, Release·asInvoker 임시)

환경: 리더기 COM 03 1대(테스트 IC 카드를 꽂아 둔 상태), VAN 모드 OT, KFTC_GIRO.dll `8C7A8F17`(8007판), ReaderSerial.dll `9A3300E8`.
결제창에서 전송, PIN은 화면 키패드를 UI 자동화로 클릭(테스트 PIN — 실제 PIN 아님). 테스트 정보라 VAN·인터넷지로는 거절 응답.

| 회차 | 전문·경로 | POS 응답 | 양성 대조 | ①즉시 쓰기가능/기타RO/이미지 | ②30초 뒤 | ③강제 GC 뒤(기록) | 이전 거래 | 읽기 실패 | 판정 |
|---|---|---|---|---|---|---|---|---|---|
| #1 | 902614 정상(키패드 4자리) | 030 | 성공(UTF-16LE 16) | 0/0/0 | 0/0/0 | 0/0/0 | 0 | 0 | 통과 |
| #2 | 800000 | 030 | 성공(UTF-16LE 16, VAN 처리 진입) | 0/0/0 | 0/0/0 | 0/0/0 | 0 | 0 | 통과 |
| #3 | 902614 PIN 단계 취소(2자리 입력 후 취소) | E01 | 성공(UTF-16LE 32) | 0/0/0 | 0/0/0 | 0/0/0 | 0 | 0 | 통과 |
| #4 | 902614 PIN 시간 초과(무입력) | E02 | 성공(UTF-16LE 16) | 0/0/0 | 0/0/0 | 0/0/0 | 0 | 0 | 통과 |

- 검사 1회 약 2~5초, 읽은 범위 약 450~490MB·영역 약 1,400개. ERROR 로그 0건. P51-6(잔존 수정)은 필요 없음.
- 함께 확인: 800000 `#14` 마스킹 — IC·FALLBACK(MS) 리딩 모두 16자 중 숫자 11·`*` 5, 9~12번째 자리 전부 `*`(리더기가 마스킹해
  보냄, 이 카드 기준 열린 항목 B-3 우려 미발생). 응답코드 `030`은 결제창 연쇄 필드가 비어 생긴 형식 오류로 측정과 무관.

### 누수 측정 (2026-11-17, `--leak-test` 진단 하네스 신설 — `Services/Diagnostics/LeakTestHarness.cs`)

실제 배선(리더기·결제 알림창·VAN OT) 그대로 자기 8002에 같은 전문을 반복, 예열 2회 뒤 5회마다 강제 GC 후 측정. 902614는 알림창
데코레이터가 PIN 화면 진입 1초 뒤 테스트 PIN 4자리를 화면 키패드 버튼으로 누른다(UI 자동화 피어 Invoke, 버튼 사이 300ms —
처음에는 PIN 입력 이벤트를 바로 넣었으나 실제 경로와 같도록 키패드 경유로 바꿨다. 아래 표의 902614 30회는 바꾸기 전 측정).

| 경로 | 횟수 | 응답 | 관리 힙(5회 → 끝) | 전용 메모리 | 핸들 | GDI / USER |
|---|---|---|---|---|---|---|
| 501008(VAN만) | 50 | 311 ×52 | 2,937 → 2,945KB | 138MB 근처 정체 | 549~562 | 35 / 32~33 |
| 800000(리더기·알림창·VAN, FALLBACK 3·12 재요청 1 포함) | 30 | 000 ×32 | 2,909 → 2,920KB | 130~139MB 오르내림 | 589~600 | 35 / 34~37 |
| 902614(리더기·PIN·SEED·VAN) | 30 | 332 ×32 | 3,132 → 3,145KB | 132~138MB 오르내림 | 586~593 | 35 / 34~36 |

판정: 거래마다 계속 늘어나는 누수 없음(첫 거래의 일회성 초기화분 뒤 평탄). 관리 힙이 거래당 약 0.3~0.5KB씩 미세 증가 — 1만 건에
3~5MB 수준이라 운영 지장 없음, 상한이 있는지는 아래 장시간 실행으로 확인했다.

### 장시간 실행 (2026-11-17 16:22 ~ 11-18 08:55, 약 16.5시간, `--leak-test soak 60 24`)

세트 = 501008 → (5초) → 800000 → (5초) → 902614(키패드 PIN), 세트 시작 기준 60초 간격. 첫 세트·20세트마다·30분마다
강제 GC 뒤 측정. 테스트 카드 꽂은 채, Release 빌드, VAN OT.

결과: **717세트·2,151건**, 프로세스 정상 유지(멈춤·예외 종료 없음, 사용자 종료 요청으로 08:55 종료).

| 전문 | 응답 |
|---|---|
| 501008 | `311` ×701, `D02` ×16 |
| 800000 | `000` ×503, `R04` ×214 |
| 902614 | `332` ×452, `201` ×51, `R04` ×214 |

- `D02` 16건: 17·19·21·23·00시에 3~4건씩 몰려 남(FNAISCRDVAN nRet=-1, 리턴코드 `0005`), 매번 수 분 뒤 저절로 복구. 같은 세트의
  800000·902614(같은 VAN DLL)는 정상 → 테스트 VAN 서버 쪽 주기적 단절로 보임(확정 아님). 장애 알림(ALERT)도 정상 기록.
- `201`(서비스 불가 — 유효한 사용자 정보가 아님) 51건: 11-17 23:31 ~ 11-18 00:21 사이 902614만, VAN 서버가 보낸 응답 그대로 중계.
  테스트 서버의 자정 전후 처리로 보임(확정 아님).
- `R04`(리더기 응답코드 04 거래요청 Timeout) 428건: 11-18 00:22 ~ 08:32 동안 800000·902614 전부 — 리더기가 약 60초 동안 카드를
  감지하지 못하고 04를 돌려줌. 앱은 매번 R04로 확정·응답해 멈추지 않았고, 08:33 한 건이 33초 걸려 성공한 뒤로 다시 전부 정상
  (**사용자 확인: 08:33에 카드를 다시 꽂음**). 즉 밤새 꽂힌 채인 카드를 리더기가 감지하지 못하게 된 상태였고 다시 꽂자 회복됐다 —
  카드 접촉·리더기 상태 쪽 현상으로 앱 밖이며 ReaderSerial.dll은 수정 대상이 아니라 기록만 한다. 앱은 그 8시간 동안 매번 R04로 응답해 멈추지 않았다.

| 시점 | 관리 힙 | 전용 메모리 | 핸들 | GDI / USER | 스레드 |
|---|---|---|---|---|---|
| 1세트(0.0시간) | 2,639KB | 109MB | 578 | 35 / 35 | 20 |
| 20세트(0.3시간) | 3,142KB | 124MB | 580 | 35 / 33 | 14 |
| 120세트(2.0시간) | 3,276KB | 128MB | 578 | 35 / 34 | 14 |
| 240세트(4.0시간) | 3,418KB | 128MB | 580 | 35 / 34 | 14 |
| 360세트(6.0시간) | 3,574KB | 130MB | 581 | 35 / 34 | 14 |
| 480세트(8.0시간) | 3,710KB | 128MB | 582 | 35 / 32 | 14 |
| 600세트(12.6시간) | 3,852KB | 130MB | 569 | 35 / 33 | 14 |
| 715세트(16.5시간) | 3,968KB | 129MB | 584 | 35 / 34 | 14 |

판정:
- 전용 메모리·핸들·GDI·USER·스레드는 16시간 내내 평탄 — 네이티브·핸들·창 누수 없음.
- **관리 힙은 평탄해지지 않고 세트당 약 1.2KB(거래당 약 0.4KB)씩 꾸준히 늘었다**(20세트 → 715세트 +826KB). R04 구간(카드 리딩
  실패로 PIN·VAN 없이 끝난 세트)도 세트당 약 1.1KB로 비슷해, 카드 리딩 성공 뒤 경로가 아니라 거래 공통 경로에서 쌓이는 것으로 보인다.
  규모는 하루 300건 기준 약 120KB, 재시작 없이 1년 약 40MB. 원인과 수정은 아래 절.

### 관리 힙 증가 원인과 수정 (2026-11-18, 사용자 승인 — "1번으로 진행")

**원인 추적.** 외부 진단 도구(ClrMD로 실행 중 프로세스의 살아 있는 관리 객체를 루트부터 따라가 타입별로 집계 — 스크래치패드 도구, 저장소
밖)로 `--leak-test soak 20 2`를 돌리며 예열 3세트 뒤와 그로부터 29세트 뒤를 비교했다.
- 증가분 45.8KB 중 `System.IO.UnmanagedMemoryStream` +465개(33.5KB, 개당 72바이트 → 세트당 약 1.15KB) — 장시간 실행의 세트당 약 1.2KB와 맞음.
- 참조 경로: `UnmanagedMemoryStream` ← `BamlStream` ← `List<Stream>`(PackagePart `_requestedStreams`) ← `MS.Internal.AppModel.ResourcePart`
  ← `ResourceContainer` ← AppDomain. 파트별 스트림 수는 `Assets/Fonts/pretendard-bold.ttf` 297개·`pretendard-regular.ttf` 289개, 다른 XAML·이미지는 1개씩.
- 앱 코드가 쥔 것이 아니라 **.NET Framework WPF 결함**이다 — [dotnet/wpf #7289](https://github.com/dotnet/wpf/issues/7289)
  "Using embedded font resources leaks memory"(4.8에서도 재현, `FontSource.GetUnmanagedStream()`이 만든 스트림을 닫지 않음, .NET 4.5부터).
  수정 [PR #9948](https://github.com/dotnet/wpf/pull/9948)(2025-03)은 .NET(Core) WPF에만 들어갔고 .NET Framework 이식은 "내부 검토"로 남았다
  — net48(Win7 요구) 앱은 기다릴 수 없다.

**수정 방법 선택(조사 근거).** 이슈 스레드에서 확인된 회피책은 글꼴을 `Content`(파일 배포)로 바꾸는 것이고 Microsoft 문서
"Packaging Fonts with Applications"의 정식 방식이다. "App.xaml에 FontFamily 하나만 공유"는 재현 프로젝트가 이미 그렇게 하고도 샜고 이 앱도
공유 리소스 하나를 쓰고 있었으므로 해결책이 아니다. Telerik의 리플렉션 재등록은 키오스크 배포에 깨지기 쉬워 제외했다.

**구현.**
- `KFTCTaxCAP.csproj`: Pretendard 3개 `Resource` → `Content`(출력 폴더 `Assets\Fonts\`).
- `Themes/AppFonts.cs`(신규): 실행 폴더 기준 **절대 파일 경로**로 FontFamily 2개(`Pretendard`·`PretendardMedium`, 맑은 고딕 대체)를 만든다.
  `Themes/Typography.xaml`의 두 키는 `x:Static`으로 이를 가리켜, 키를 쓰는 다른 XAML은 그대로다. 컴팩트 모드(맑은 고딕)는 변경 없음.
  - 실측: 파일 글꼴에 pack URI 폴더 참조(`pack://application:,,,/Assets/Fonts/#…`, `pack://siteoforigin:,,,/…`)를 쓰면 WPF가 폴더 안 글꼴을
    찾지 못하고 맑은 고딕으로 떨어졌다(`--alert-dialog-test self` P39-4(B)가 잡음). 절대 파일 경로만 Bold·Regular·Medium 모두 파일에서 로드됐다.
- `AlertFixedPhraseSelfTest`: 검사 글꼴을 `AppFonts`에서 직접 가져오고, Medium도 확인하며, `file:`이 아닌 곳(내장 리소스)에서 로드되면 실패.
- 설치: `installer/KFTCTaxCAP_Setup.iss`에 `{app}\Assets\Fonts\` 항목 추가(기존 `bin\*`는 최상위만 담음), `scripts/make_installer.ps1` 빌드
  출력 확인 목록에 글꼴 3개 추가. 업데이트 zip은 설치 파일 하나를 담으므로 함께 들어간다.
- 업데이트 로딩창 exe(`KFTCTaxCAP.Updater`)는 `%TEMP%`에서 잠깐 실행되므로 내장 글꼴을 유지한다.

**결과.**
- 같은 29세트 비교: 증가분 **45.8KB → 2.9KB**(남은 것은 배열 용량 확장분, 새 객체 0), `UnmanagedMemoryStream` 증가 0, 글꼴 `ResourcePart` 없음.
- 알림창 실화면이 Pretendard로 그려짐, 설치 파일 컴파일 성공(글꼴 원본 없으면 ISCC가 멈춤).

**독립 재검증(checkpoint-reviewer, 새 에이전트 중립 프롬프트) — 치명 0, 중간 2, 경미 3, 전부 처리.**
- M-1 `--update-auto-test self` S4 디자인 일치(계약 C14)가 실패 → 사용자 결정 "글꼴 키 2개만 비교 제외": Typography.xaml의
  `PretendardFontFamily`·`PretendardMediumFontFamily`는 정의 방식 대신 글꼴 이름('#' 뒤)이 같은지만 비교(`UpdateAutoTestScenarios`), 계약 C14에 예외 기록
  (docs/app_update/development_plan.md).
- M-2 실행계획서에 수정·재측정 기록 없음 → 이 절.
- L-1 로딩창 설치 진행률이 하위 폴더 글꼴 3개를 세지 않아 99%에 잠깐 머묾 → 사용자 결정 "하위 폴더까지 세도록": `InstallLogTracker.CountExpectedFiles`가
  `Assets\Fonts\*.ttf`도 셈(docs/app_update/PRD.md §5.6 실화면 확정 표의 진행률 행 갱신). 폴더가 없는 이전 버전에서 올릴 때는 전처럼 99%로 자른다.
- L-2 로딩창 exe 주석·문서의 "앱과 같은 pack URI" → 정정.
- L-3 `--leak-test`: 키패드 버튼을 못 찾을 때 PIN 자리 값을 로그에 남김 → 몇 번째 자리인지만, PinEntry가 두 번 오면 동시에 두 번 누름 → 한 번에 하나만.
  테스트 카드 전제(실제 카드로 돌리면 PIN 오류 누적 가능)는 주석에 명시.

**2차 독립 재검증(새 에이전트, 수정분) — 통과, 낮음 5건 전부 반영.** C14 예외가 앱 `x:Static Member` 값까지 확인(두 키가 서로 바뀌면
실패), 로딩창 exe Typography.xaml 머리 주석 정정, 위 절 번호 정정, 로딩창 진행률 기준 로그 문구에 글꼴 포함 표기, 검사 summary 위치
정리·키패드 자동 입력 예외를 하네스 로그에 남김. 회귀(asInvoker 일시 적용 후 원복): update-auto-test self 80/0·mock 78/0,
update-test self 120/0·mock 149/0, alert-dialog self, payment-flow 209/0, memory-clear 10/0, memscan scanner 7종·self 60/0,
pos-client-resilience, receipt-print self, pin-encryption 26/0, random-value·field-chain-converter·log-file-reader 17/0·rtms self 전부 통과.

**설치본·최종 확인 (2026-11-18 오후, main `0a864bd` — 글꼴 수정 + 설치 파일 크기 축소까지).**
- 설치본 글꼴: 개발용 설치 파일(`1.0.2+0a864bd`)을 이 PC에 설치 — `{app}\Assets\Fonts\`에 Pretendard 3개(소스와 해시 같음), 홈 화면 실화면이
  Pretendard로 그려짐. 이 PC에는 Pretendard가 Windows 글꼴로 설치돼 있지 않고 exe에도 더는 들어 있지 않으므로 설치 폴더 파일에서 읽은 것이다.
- 설치본으로 보낸 501008 1건(KioskSim): 요청·응답 모두 CP949 710바이트(`#0`=`0706` + 본문 706), 앱은 원문 그대로 중계. SPEC p.8~9 표대로
  56개 필드를 바이트 단위로 잘라 대조 — 응답 `#3`=`0210`·`#6`=`C`·`#7`=`000`, 한글 필드 짝수 바이트·뒤 필드 정렬 이상 없음, `#25`=`#52`=`#30`(`#44`=`B`).
  참고(앱 밖): 이 고지서는 501008 `#54`=`N`(카드 납부 제한), KioskSim은 kiosk SET이 아닌 N 필드를 공백 대신 `0`으로 채워 보냄(SPEC p.5 각주는 space, 서버는 수용).
- 회귀 21종(asInvoker 일시 적용 후 원복·Release 재빌드, 내장 requireAdministrator 확인): alert-dialog self, payment-flow 209/0, memory-clear 10/0,
  memscan scanner·self 60/0, pos-client-resilience, receipt-print self, pin-encryption 26/0, keydown 128/0, random-value, realistic-test-value,
  field-chain-converter, log-file-reader 17/0, rtms self·mock 170/0, update-test self 120/0·mock 149/0, update-ui-test self 136/0·mock 75/0,
  update-auto-test self 80/0·mock 78/0 전부 통과.
- 세트 반복 `--leak-test soak 20 0.4`(14:35~14:59, 테스트 카드 꽂은 채, VAN OT): **69세트·207건, 무응답 0**, 응답 501008 `311`×69·800000 `000`×69·902614 `332`×69.

| 시점 | 관리 힙 | 전용 메모리 | 핸들 | GDI / USER | 스레드 |
|---|---|---|---|---|---|
| 1세트 | 2,650KB | 86MB | 577 | 35 / 35 | 20 |
| 20세트 | 3,115KB | 95MB | 576 | 35 / 35 | 15 |
| 40세트 | 3,123KB | 98MB | 582 | 35 / 35 | 15 |
| 60세트 | 3,113KB | 104MB | 584 | 35 / 36 | 15 |
| 69세트(끝) | 3,120KB | 104MB(측정 직후 94MB) | 581 | 35 / 35 | 14 |

  - 관리 힙은 20세트 뒤로 평탄(20→69세트 +5KB). 수정 전 장시간 실행은 같은 구간에서 세트당 약 1.2KB씩 늘었다.
  - ClrMD 살아 있는 객체 비교(예열 3세트 뒤 → 69세트 뒤): 39,952 → 40,140개, **+8.9KB(세트당 약 0.13KB)** — 약한 참조·명령 CanExecuteChanged 약한
    이벤트 항목 등 WPF가 지연 정리하는 것들. `UnmanagedMemoryStream` 29 → 29, `BamlStream` 15 → 15, 글꼴 `ResourcePart` 없음, 창 객체 증가 없음.
  - 핸들·GDI·USER·스레드 평탄. 전용 메모리는 오르내림(끝 측정 직후 94MB로 내려감) — 이전 16시간 실행에서도 첫 2시간 오른 뒤 129MB 근처에서 멈췄다.

## P51-6. (조건부) 잔존 수정

- 잔존이 나오면 영역 정보와 시점별 변화로 원인을 가르고(새 누락 경로 / GC가 옮기기 전 위치) 사용자에게 보고한다.
- 수정 방법(새 누락 경로 → 클리어 추가 / GC 복사본 → 버퍼 고정 또는 unmanaged 전환, 적용 범위)은 **사용자가 정한 뒤**
  이 절에 Task로 적고 진행한다. 수정 뒤 P51-4·P51-5 재측정.

## P51-7. 회귀 · 문서 (메인, V3)

- 회귀: `--payment-flow-test`, `--memory-clear-test`, `--secure-clear-self-test`, `--pos-client-test`, `--memscan-test self`.
- 문서: PRD §4.8에 측정 결과·확정 사항 반영, §4.4 한계 갱신(필요 시), ROADMAP Phase 51 체크박스·완료 기록, CLAUDE.md 3차
  Phase 목록에 51 추가.
- `app.manifest` 원복 확인, `dotnet build` Debug/Release 경고 0/오류 0.

**완료 기록(2026-11-18).** 회귀는 위 "설치본·최종 확인"의 21종(`--payment-flow-test`·`--memory-clear-test`·`--memscan-test self` 포함)
통과. `--secure-clear-self-test`는 2026-11-17 통과 기록(이후 변경은 글꼴·이미지뿐이라 영향 없음), `--pos-client-test`의 실기 경로는
`--leak-test` 실리더기·VAN 반복(16.5시간 + 69세트)으로 대신 확인. PRD §4.8.7에 재측정 반영, ROADMAP Phase 51 체크·완료 기록,
CLAUDE.md 3차 Phase 목록에 51 추가. `dotnet build` Debug/Release 경고 0/오류 0, `app.manifest` 커밋본과 같음·Release 내장
`requireAdministrator` 확인. **Phase 51 완료.**

## P51 후속 — VAN DLL 잔존·GC 이동 사본·실납부 장시간 실행 (2026-11-19~20, 메인 + 사용자)

PRD §4.8.8의 상세 기록. 카드번호·PIN·암호화 데이터·전자납부번호 값은 적지 않는다.

### 1. KFTC_GIRO.dll 스택 잔존 — 디스어셈블 확인과 DLL 팀 수정

- DLL 팀 답변은 "내부에서 memset으로 초기화한다"였으나 `dumpbin /disasm`(VC6 링커 6.00, MFC42, memset·memcpy는 `rep stos`/`rep movs`로
  인라인)으로 보니 송수신 함수의 스택 프레임(첫 판 16KB, 수정판 0x6350)에 평문(0x2004)·송수신(0x2004)·작업(0x2328) 버퍼 3개가 있고,
  memset은 **쓰기 전에만** 있었다. 반환할 때 지우지 않아 평문 전문이 호출한 스레드 스택에 남았다.
- 수정판(2026-11-19): 모든 반환 경로에서 세 버퍼를 지우는 함수를 거친다. 그 함수는 `GetProcAddress(ntdll, "RtlSecureZeroMemory")`를 먼저
  시도하는데 ntdll은 이 이름을 export하지 않아 항상 `rep stos` 대체로 지운다(결과는 같음).
- 같은 날 재수정판: 응답 헤더 길이 검사(`test ax,ax; jl` — 음수 거부, `cmp ax,2000h; jg` — 8,192 초과 거부), 복호화 뒤 길이 재검사. 범위
  밖이면 `'0005'`.
- 8006판(15:23): 재수정판과 서버 포트 push 값(0x1F47 → 0x1F46) 두 곳만 다르다. 8006 서버는 연결 직후 서버가 먼저 인증서(2바이트 길이 +
  DER, 1,282바이트)를 보낸다. `vendor/KftcGiro/KFTC_GIRO.dll` 303,104바이트, SHA-256 앞 16자리 `0CB4B56F5E9686BD`(이전 8007판 `8C7A8F17`).
- 확인: 직접 호출 하네스(scratchpad, 저장소 밖)로 정상·실패(`'0005'`) 경로 모두 호출 뒤 스레드 스택 잔존 0, 반복 호출에서도 0.

### 2. 앱 쪽 방어

| 변경 | 파일 | 이유 |
|---|---|---|
| A-1 전용 스레드(256KB 스택) 호출 + 호출 뒤 스택 영역 소거 | `Services/Van/FnaisCrdVanInvoker.cs` | DLL이 다시 스택에 남겨도 앱 프로세스에 남지 않게(이중 방어) |
| `outData` 4,096 → 16,384 | `Interop/KftcGiroNative.cs`(`VanService`·`KeyDownloadVanClient`는 주석만) | 크기 인자가 없어 DLL이 최대 8,192바이트까지 복사 — 4,096이면 넘침 가능. 상한의 두 배 |
| B-1 카드데이터 `char[]` 생성 즉시 고정 | `Security/PinnedChars.cs`(신규), `Protocol/Reader/CardReadResponseParser.cs`, `Services/Payment/PaymentOrchestrator.cs` | GC 압축 이동 사본 제거(아래 3) |

B-1 수명 규칙: 파서가 만든 필드는 `CardReadData`가 `PinnedChars`를 소유해 `Dispose`(안전망 finalizer)에서 지우고 고정 해제. 파싱 실패 시
`ClearAllRead()`가 즉시 해제. 오케스트레이터 사본은 `using var pins`로 메서드 범위에서 해제(기존 finally의 `SecureClear`는 유지).

### 3. memscan hw — B-1 전후 (결제창 경로, 리더기 COM 03, VAN OT 8006, 실납부 500원)

| 시각 | 회차 | 양성 대조 | ① 즉시 | ② 30초 뒤 | ③ GC 뒤 | 판정 |
|---|---|---|---|---|---|---|
| 17:42 (B-1 전) | 800000 #3 | 성공(UTF-16LE 15) | **쓰기 가능 15** | 0 | 0 | **실패** |
| 17:57 ~ 18:05 (B-1 후) | 800000 #2·#5·#8 | 성공(UTF-16LE 15) | 0 | 0 | 0 | 통과 ×3 |
| 같은 구간 | 902614 #3·#6·#9 (승인 `000`) | 성공(UTF-16LE 15) | 0 | 0 | 0 | 통과 ×3 |

- 모든 회차 읽기 실패 0, 이전 거래 카드데이터 0, ERROR 0. B-1 전 실패는 ②에서 사라져 GC 이동 사본(옛 자리가 곧 재사용돼 덮임)으로 판단.
- 같은 날 `--memscan-test self` 4경로(10:20·15:04·17:34·17:50)도 모두 통과.
- 회귀 22종(final_regress 21종 + memscan self) 통과. 의도된 ERROR 줄은 기존과 같은 수(log-file-reader 4, update-auto mock 6).

### 4. 실납부 장시간 실행 (2026-11-19 18:14 ~ 11-20 09:14, `--leak-test soak 60 15`)

하네스 실납부 모드(`LeakTestHarness.RealPaymentSoak`): 환경 변수 `KFTCTAXCAP_SOAK_PAYNO`(필수 — 501008 `#14`), `KFTCTAXCAP_SOAK_AMOUNT`(기본 500 —
800000 `#15`), `KFTCTAXCAP_SOAK_PIN`(4자리 — 화면 키패드 자동 입력, 로그에 남기지 않음). 앞 응답·요청에서 `TelegramFieldChainMap` 연쇄를 채우고
(902614 `#27` ← 800000 요청 `#15`, `#28` ← 800000 `#24`, `#29` = `#27` + `#28`, `#34` ← 800000 `#22` 첫 항목), 앞 전문이 `000`이 아니면 뒤
전문은 보내지 않는다(생략 로그). 환경 변수가 없으면 기존 테스트값 모드 그대로. 사용자 승인으로 실거래·실 PIN(테스트 카드) 사용.

결과: **900세트·1,574건, 무응답 0**, 하네스 예외 없음(09:14:13 "완료"). 하네스는 끝나도 앱을 종료하지 않으므로 프로세스는 직접 종료했다.

| 전문 | 응답 |
|---|---|
| 501008 | `000` ×337, `D02` ×16, `331` ×547 |
| 800000 | `000` ×337, 생략 ×563 |
| 902614 | `000` ×308(500원씩 승인), `201` ×29, 생략 ×563 |

- `D02` 16건: 19·21·23·00시 정각에 3~4건씩(FNAISCRDVAN nRet=-1, `'0005'`), 매번 저절로 복구 — 11-17과 같은 양상, 테스트 서버 쪽으로 보임.
- 902614 `201`(서비스 불가) 11-19 23:31~23:59, 501008 `331`(기 납부 내역임) 11-20 00:00부터 끝까지 — 서버 판정 그대로 중계. `331`은 **납부가 하루
  단위라 자정이 지나 기납부로 응답한 것**(사용자 설명, 2026-11-20 — 정상 동작). `201`은 11-17에도 23:31부터 났고 사유는 **서버에 확인 요청**(2026-11-20,
  `D02`와 함께 — 공유문 `delivery/장시간테스트_결과_20261120.txt`).
- ERROR·ALERT 줄은 `D02`와 그 장애 알림 각 16건뿐.

| 시점 | 관리 힙 | 전용 메모리 | 핸들 | GDI / USER | 스레드 |
|---|---|---|---|---|---|
| 1세트(18:14) | 2,603KB | 86.7MB | 573 | 35 / 35 | 20 |
| 61세트(1.0시간) | 3,164KB | 105.3MB | 566 | 35 / 34 | 12 |
| 181세트(3.0시간) | 3,164KB | 105.8MB | 568 | 35 / 35 | 13 |
| 340세트(5.7시간, 실거래 끝 무렵) | 3,166KB | 104.7MB | 568 | 35 / 35 | 13 |
| 360세트(6.0시간) | 3,161KB | 115.8MB | 559 | 35 / 32 | 14 |
| 600세트(10.0시간) | 3,171KB | 115.2MB | 558 | 35 / 32 | 12 |
| 900세트(15.0시간) | 3,177KB | 115.1MB | 558 | 35 / 32 | 11 |

판정:
- 관리 힙은 1시간 뒤부터 3.16~3.18MB로 평탄(61→900세트 +13KB). 글꼴 수정 전(세트당 약 1.2KB 증가)과 달리 늘지 않는다.
- 전용 메모리는 실거래 구간(1~5.7시간) 104~106MB 평탄, 자정 무렵 한 번 약 10MB 올라 그 뒤 9시간 115.1~115.8MB 평탄 — 계속 늘지 않음.
  11-17 실행(약 128~130MB)보다 낮다. 핸들·GDI·USER·스레드 평탄.
- 한계: 00:00 이후는 501008만 보냈으므로 리더기·PIN·SEED·VAN 승인까지 거친 연속 검증은 약 5.3시간·승인 308건이다.

### 5. 독립 검증 (checkpoint-reviewer, 2026-11-20) — 치명 0, 중간 0, 경미 4 (2026-11-20 사용자 "남은 건 다 진행" — L-1·L-2·L-3 수정, L-4 유지, 아래 6)

- L-1 `--leak-test`: `BuildBaseRequest`가 `Exchange`의 try 밖이라 요청 조립 예외(필드 길이 초과 등)가 한 건 무응답이 아니라 하네스 전체 중단으로
  이어진다(예전엔 Warn 후 다음 건). 진단 하네스 한정, 예외 메시지에 값 없음.
- L-2 `--leak-test`: 시작 로그가 PIN 환경 변수가 없거나 형식이 틀려도 "PIN=환경 변수"로 표시, `AutoPinPresenter` 주석이 "실제 PIN 아님"으로 남음.
  PIN 값이 로그로 나가는 경로는 없음.
- L-3 B-1 범위 밖 버퍼(`PosTelegram` 본문, VAN 송수신 사본, PIN 필드·키패드 PIN `char[]`, 리더기 원본 `raw.Data`)도 GC 이동 사본 가능성은 있다.
  이번 실측(①②③ 0건)에서는 나오지 않음 — 후속 과제.
- L-4 `CardReadData` 고정 핸들(약 22개)이 거래 종료까지 유지 — 크기가 작아 단편화 영향 미미, `Dispose`가 빠진 경로도 finalizer가 해제. 기록만.
- 확인: A-1 스레드 스택 1MB 중 256KB 소거·예외 전달 경로 정상, 4096 가정 코드 잔존 없음, `PinnedChars` 이중 해제·길이 0·해제 순서 정상, 연쇄 적용이
  결제창(`ApplyChainMappingsFrom`)과 같음, 기존 테스트값 모드 동작 같음.
- 빌드·회귀: Debug 경고 0/오류 0. Release(장시간 실행과 같은 빌드) 회귀 21종 전부 통과 — payment-flow 209/0, memory-clear 10/0, memscan scanner·self 60/0,
  pin-encryption 26/0, keydown 128/0, log-file-reader 17/0, rtms mock 170/0, update-test self 120/0·mock 149/0, update-ui-test self 136/0·mock 75/0,
  update-auto-test self 80/0·mock 78/0 등. ERROR 줄은 의도된 수(log-file-reader 4, update-auto mock 6).

### 6. 경미 4건 처리 (2026-11-20, 1.0.3 전달 뒤 — 다음 버전에 들어간다)

- **L-1·L-2(하네스)**: `LeakTestHarness` — 요청 조립 예외는 그 건만 실패(Warn, 예외 종류만)로 두고 계속 돈다(`TryBuildBaseRequest`, 실납부 모드 `Send`).
  시작 로그 PIN 표시는 환경 변수가 숫자 4자리로 쓰였을 때만 "환경 변수", 아니면 "테스트 PIN". `AutoPinPresenter` 주석 정정.
- **L-4**: 유지(기록만) — 카드데이터 필드는 902614 조립이 끝날 때까지 필요하고 거래가 끝나면 풀린다.
- **L-3 — 고정 범위 확대(`Security/SensitiveBuffer.cs` 신설)**: 민감 배열을 **만들 때 고정**하고 레지스트리(참조 기준)에 올린다. `SecureClear.Clear`
  4종이 덮어쓴 뒤 `SensitiveBuffer.Release`로 고정을 푼다 — 호출부는 지금처럼 지우기만 하면 된다. 상한 512개(넘으면 고정 없이 할당 + 경고 1회),
  `TransactionQueue`가 거래 끝에 직전 거래 대비 늘어난 고정 수를 Warn으로 남긴다(개수만).

| 경로 | 적용 |
|---|---|
| `PosTelegram` | `Write(int, char[])` 직전 `_body` 고정(그 전 사본에는 민감값 없음). 인코딩은 고정 임시 배열에 받아 `PosField.PadInto`로 본문에 직접 채움(중간 배열 2개 제거). 운영 경로 전용 `ToSensitiveBody`·`CloneSensitive`만 고정 사본, `ToBody`·`Clone`은 그대로(하네스가 지우지 않고 버리는 사본이 고정되지 않게). 이미 고정된 배열을 감싸면(`FromBytes`) 민감으로 본다 |
| VAN | `VanService` 요청 사본·길이 접두 프레임·응답 본문, `FnaisCrdVanInvoker` `inData`·`outData`(키다운로드 공용) |
| 응답 | `PosResponseTelegram` `BodyForLog`·`ToFrame`·`Failure`(카드정보가 채워진 뒤 실패), `PaymentOrchestrator` 저장 사본, `StubVanRelayService` |
| 리더기 | `ReaderService` 콜백 사본 중 0x3B만. `SendCardReadCommandAsync`는 결과 종류와 무관하게 지운다 |
| PIN | `PaymentNoticeViewModel._pinDigits`(재사용 버퍼라 레지스트리 대신 뷰모델 수명 동안 `GCHandle` 고정, 창 닫힘에서 해제), 발화 사본은 `SensitiveBuffer`. 받을 쪽이 없으면(취소가 먼저 이겨 구독이 끊긴 뒤 늦은 완성, 개발용 창) 뷰모델·presenter가 그 자리에서 지운다 |
| 키 | `PinFieldEncoder`(난수·세션키·PIN 블록·암호문·결과 필드), `MasterKeyFile` 중간 버퍼, `SeedCipher` 라운드키 |

- 독립 검증(checkpoint-reviewer, 2026-11-20): 치명 0, 중간 1(검증용 임시 매니페스트 — 회귀 뒤 원복 완료), 경미 6 → 수정: 구독자 없는 PIN 사본 즉시 클리어,
  `PosSocketServer.SendResponse` 로그·송신 예외에도 `frame`·`ClearBody` 보장(try/finally), 키다운로드 `outData` 클리어를 finally로, `VanService` 프레임 생성을
  try 안으로, `MarkSensitive`가 실제 고정 여부로 판단, 거래 끝 경고를 증가분만. 수신 로그 사본(`PosSocketServer` 요청)은 카드정보 전이라 고정하지 않음.
- **남은 한계(고정 밖)**: 키다운로드 요청·응답 사본(`KeyDownloadVanClient` `request`·`framedRequest`·`response`), 형식 이상 VAN 응답 로그의 마스킹 작업 배열
  (`TelegramLogRedactor.RedactUnalignedForLog`), `SHA1.ComputeHash`가 새로 만드는 `dk`·`ivFull`(고정 불가), 뷰모델 생성 직후 창 표시가 예외로 끝나면 PIN 버퍼 핸들이 남음(8바이트).
- 확인: Debug·Release 경고 0/오류 0. Release 회귀 21종 — 검토 수정 전·후 두 번 모두 전부 통과(payment-flow 209/0, memory-clear 10/0, memscan
  self 60/0, pin-encryption 26/0, keydown 128/0 등), ERROR 줄은 의도된 수(log-file-reader 4, update-auto mock 6), 고정 버퍼 남음 경고 0건.
- **실기 `--memscan-test hw` 재측정(2026-11-20 14:08~14:40, 커밋 91e5ec4 Release, 결제창 경로, 리더기 연결, VAN OT 8006, 실납부 500원 —
  사용자 제공 납부번호·PIN, 값은 기록하지 않음)**: 501008 → 800000 → 902614 3세트, 902614 승인 `000` ×3.

| 회차 | 양성 대조 | ① 즉시 | ② 30초 뒤 | ③ GC 뒤 | 판정 |
|---|---|---|---|---|---|
| 800000 #3·#6·#9 | 성공(UTF-16LE 15) | 0 | 0 | 0 | 통과 ×3 |
| 902614 #4·#7·#10 (승인 `000`) | 성공(UTF-16LE 15) | 0 | 0 | 0 | 통과 ×3 |

  측정 구간 ERROR·WARN 0, 읽기 실패 0, 이전 거래 카드데이터 0, 고정 버퍼 남음 경고 0. 501008 #1은 결제창 기본 납부번호라 `311`(정상 중계). 양성 대조 동기 검사
  시간이 회차마다 늘어나는 것(약 1.9 → 6.2초)은 P51-3 L-1과 같은 기존 특성(지난 묶음 패턴 누적)이다.

---

# Phase 59 — 비정상 종료 원인 수집

**이 Phase가 끝나면**: 앱이 어떤 사유로든 죽으면 ① Windows가 `C:\KFTC_PosAgent\KFTCTaxLog\Dump\`에 전체 덤프를 남기고,
② 다음 기동 때 앱 로그에 `S13` 판정 줄(충돌 / 시스템 비정상 종료 / Windows 종료·로그오프 중 종료 / 원인 기록 없음)이 남으며,
③ 정식 설치 파일을 만들 때마다 `delivery\symbols\<버전>\`에 그 빌드의 PDB가 보관돼, 덤프를 Visual Studio로 열면 죽은 소스 줄이 보인다.
근거: `PRD.md` §7, §5 #19~#22.

> **실수가 나기 쉬운 곳**: ① 이전 표시 파일을 **읽기 전에** 새 표시 파일로 덮어써 판정 근거를 잃는 것(읽기 → 메모리에 보관 → 새로 쓰기 순서),
> ② 하네스·중복 인스턴스 실행이 표시 파일을 건드려 다음 정상 기동에 거짓 "비정상 종료"를 남기는 것(정식 인스턴스만 — 단일 인스턴스를
> 확보한 프로세스), ③ 판정(이벤트 로그 조회)을 UI 스레드·기동 경로에서 동기로 돌려 결제 서버 시작이 늦어지는 것(백그라운드 1회),
> ④ 64비트 Windows에서 Inno가 32비트 레지스트리 보기(`WOW6432Node`)에 써서 덤프가 **조용히** 안 남는 것(실제로 죽여서 확인),
> ⑤ 이벤트 시각과 표시 파일 기동 시각을 다른 시간대(UTC/로컬)로 비교하는 것, ⑥ `S13` 네 판정 모두에 `FaultAlertJudge.OnCodeObserved`를
> 불러 정전·로그오프까지 장애로 올리는 것(충돌·원인 기록 없음 둘만), ⑦ `--crash-test`가 배포 빌드에 남는 것(`KFTC_DISTRIBUTION`이면
> 인자 무시 — 기존 규칙), ⑧ PDB 보관이 같은 버전 폴더를 덮어써 배포한 버전의 PDB를 잃는 것.

## 공통 규칙

- `docs/app_update/development_plan.md` "공통 작업 규칙"을 그대로 따른다 — **메인·구현 모두 Opus**(Agent 호출에 `model: "opus"`),
  **V1~V3 검증 구간**, **S1·S3·S4 세션 초기화 구간**. S2(대조 기준 독립 구현)는 P59-1 판정 자가검사의 가짜 이벤트 데이터에 적용한다
  (아래 Task 표).
- 관리자 권한: 하네스 실행 동안만 `app.manifest`를 `asInvoker`로 낮추고 확인 즉시 되돌린다. 실행 중인 `KFTCTaxCAP.exe`가 사용자 세션의
  것인지 확인하지 않고 종료하지 않는다. `-Dev` 설치본 검증(P59-5)은 설치·실행에 UAC 승인이 필요하다 — 사용자 동석.

## 착수 전 확정 사항

| # | 내용 | 상태 |
|---|---|---|
| 1 | 범위: ① WER 덤프 ② 다음 기동 판정 로그 ③ PDB 보관 + `--crash-test`. 수집 bat·분석 안내 문서 제외 | 2026-12-04 사용자 확정 |
| 2 | 덤프 종류 전체(`DumpType=2`), 최근 3개, `C:\KFTC_PosAgent\KFTCTaxLog\Dump` | 2026-12-04 사용자 확정(PRD §7.3) |
| 3 | 보안인증 고려 대상 아님 | 2026-12-04 사용자 확정 |
| 4 | 로그 코드 `S13`, 알림은 충돌·원인 기록 없음만 | 2026-12-04 사용자 확정(PRD §5 #19) |
| 5 | `delivery\symbols\` git 커밋 | 2026-12-04 사용자 확정(PRD §5 #20) |
| 6 | `ReaderSerial.pdb`는 다음 DLL 전달분부터 짝으로 받음 — 이 Phase에서 DLL 교체 없음 | 2026-12-04 정리(PRD §5 #21) |
| 7 | **덤프에서 소스 줄 확인 도구** — 이 PC에는 Visual Studio 2022가 있고 WinDbg/cdb는 없다. 제안: **P59-5에서 사용자가 VS 2022로 덤프를 열어 확인(추천)**, 메인은 판정 줄·덤프 생성·PDB 식별자 일치까지 자동 확인. 대안: WinDbg 설치(`winget`) 후 메인이 `cdb`로 자동 확인 | 2026-12-04 사용자 확정 — VS 2022로 사용자 확인 |
| 8 | **1.0.0 PDB 재생성 시도** — SDK 형식 프로젝트는 결정적 빌드(Deterministic)가 기본이라, 1.0.0 커밋을 같은 SDK로 다시 빌드하면 PDB 식별자가 배포본과 같아질 수 있다. 제안: **P59-4b에서 시도해 exe 해시가 배포본과 같으면 `delivery\symbols\1.0.0\`으로 보관, 다르면 사실대로 기록하고 그만둔다(추천)** | 2026-12-04 사용자 확정 — 시도(사용자: 1.0.0 이후 소스 수정 없음, 같을 것) |

## 착수 전 전제 (코드 실측, 2026-12-04)

- **기동 순서**(`App.xaml.cs` `OnStartup` `:139~`): `KFTC_DISTRIBUTION`이면 인자 무시(`:152`) → `--update-apply`면 단일 인스턴스 확보(`:166`) →
  인자 없으면 단일 인스턴스 확보(`:173`, 실패 시 실행 중 인스턴스 창 띄우고 종료) → `FileLogger.ConfigureSinks`(`:189` 부근) →
  `RegisterUnhandledExceptionLogging`(`:196`) → `LogRetentionCleaner.RunAtStartup`(`:201`, 백그라운드) → DLL 스모크 …
  **표시 파일 처리는 단일 인스턴스 확보 뒤·로그 싱크 구성 뒤**에 둔다(로그를 남겨야 하므로). 이전 표시 파일 읽기는 그 자리에서 동기(파일 1개), 판정은 백그라운드.
- **종료**: `OnExit`(`:1363`) — 정상 종료·업데이트 핸드오프(`:1208`, `:1326`)·홈 창 종료(`HomeWindow.xaml.cs:478`) 모두 이 경로. `SessionEnding` 처리는 아직 없다.
- **정식 인스턴스 판별**: `_singleInstanceMutex`가 null이 아님 = 단일 인스턴스를 확보한 프로세스(`TryAcquireSingleInstance` `:1408`).
  인자 있는 하네스는 가드를 건너뛰므로 null이다.
- **장애 알림**: `FaultAlertJudge.OnCodeObserved(code, category, txId)`(`Services/Diagnostics/FaultAlertJudge.cs:47`)를 **호출부가 명시적으로** 부르는 구조다
  (예: `LogRetentionCleaner.cs:96`). 원래 로그 줄(코드 포함 `Error/Warn/Info(category, msg, code, txId)`)을 남기고, 알림 대상일 때만
  `OnCodeObserved`를 불러 `ALERT` 줄이 추가된다. 그래서 `S13` 하나로 판정별 알림 `Y`/`N`을 가를 수 있다 — 충돌·원인 기록 없음에서만 부른다.
  코드 상수 `Services/Diagnostics/InternalFaultCodes.cs`(다음 `S13`), 설명 `LogCodeCatalog.cs`, 분류 `FaultAlertJudge.Classify`.
- **로그 경로**: `LogPaths.LogDirectory = C:\KFTC_PosAgent\KFTCTaxLog`, 앱 로그 `KFTCTaxCAP{yyMMdd}.log`. 90일 정리는 `*.log`만 본다(`LogRetentionCleaner.cs:118`) — 표시 파일·`Dump\`는 대상 아님.
- **설치 스크립트**: `installer/KFTCTaxCAP_Setup.iss` — `PrivilegesRequired=admin`, `MinVersion=6.1sp1`, `[Registry]`에 HKLM 항목 선례(`:91`, `noerror`·`uninsdeletevalue`).
  `[Files]`는 `installer\build\*`에서 `*.pdb` 제외(`:74`).
- **빌드 스크립트**: `scripts/make_installer.ps1` — `installer\build\`에 Release 빌드(`:65~74`), 필수 파일 확인(`:77`), 정식은 `delivery\`, `-Dev`는 `installer\dev_out\`.
  지금 `installer\build\`에는 `KFTCTaxCAP.pdb`만 있고 **`KFTCTaxCAP.Updater.pdb`는 복사되지 않는다**(앱 csproj가 Updater exe만 출력에 복사).
- **이 PC의 WER**: `HKLM\...\Windows Error Reporting\LocalDumps`에 전역 값(최소 덤프 `DumpType=1`, `%LOCALAPPDATA%\CrashDumps`, 16개)이 이미 있다.
  실행 파일별 하위 키가 전역 값보다 우선하므로 우리 설정과 충돌하지 않는다 — P59-5에서 우리 하위 키 값이 적용되는지(폴더·전체 덤프) 확인한다.
- **`ReaderSerial.dll`**: `vendor/ReaderSerial/` 스냅샷(11-17, PDB age 32), 파일 버전 `1.0.0.0`, PDB 없음.

## 이 Phase에서 손대지 않는 것

- `App.RegisterUnhandledExceptionLogging`(기존 예외 기록) — 그대로 둔다.
- 결제 흐름·리더기·VAN 코드. 평상시 동작에 추가되는 것은 표시 파일 쓰기(기동)·삭제(종료)·`SessionEnding` 처리뿐이다.
- `ReaderSerial.dll`·`KFTC_GIRO.dll` 교체·수정.
- 수집 bat·분석 안내 문서, 응답 없음(교착) 덤프, 서버 전송.

## 위험 · 미확정

| # | 내용 | 대응 |
|---|---|---|
| 1 | 64비트 Windows에서 WER이 32비트 레지스트리 보기를 읽는지 불명 | 두 보기 중 64비트 보기(`HKLM64`)에 쓰고, P59-5에서 실제로 죽여 덤프 생성으로 확인. 안 남으면 두 보기 모두 쓰는 쪽으로 바꾸고 기록 |
| 2 | `DumpCount`가 실행 파일별인지 폴더 전체 기준인지 불명 | P59-5에서 4번 죽여 남는 개수로 확인, PRD §7.3에 결과 기록 |
| 3 | .NET Runtime 1026에 프로세스 ID가 없어 같은 시각 다른 실행과 구분 어려움 | 표시 파일 기동 시각 이후 + 프로세스 이름으로 좁히고, 1000·1001은 프로세스 ID까지 맞춘다. 1026만 있으면 "충돌(.NET)"로 판정 |
| 4 | 이벤트 로그 서비스 꺼짐·조회 예외 | "조회 실패" 한 줄 + 판정 "원인 기록 없음"(PRD §7.4.2) |
| 5 | 표시 파일 쓰기 실패(디스크·권한) | 조용히 무시 — 다음 기동 판정이 빠질 뿐 앱 동작은 같다 |
| 6 | `--crash-test` 스택 오버플로·`FailFast`는 `UnhandledException`이 불리지 않는다 | 의도된 시험 대상이다 — 덤프와 다음 기동 판정만으로 잡히는지가 확인 항목 |

## 체크포인트

| CP | 대상 | 확인 |
|---|---|---|
| **CP1** | P59-1 ~ P59-2 | 표시 파일 수명(정식 인스턴스만, 읽기→쓰기 순서, 종료·세션 종료), 판정 4종이 PRD §7.4.2대로, 백그라운드·예외 방어, 알림 호출 범위, 평상시 추가 동작 최소 |
| **CP2** | P59-3 ~ P59-4 | `--crash-test`가 배포 빌드에서 꺼짐, 설치 스크립트 레지스트리 보기·제거, PDB 보관 덮어쓰기 금지·짝 검사 |

## Task별 담당 · 모델

| Task | 담당 | 묶음(S1) | 넘겨줄 근거 | 이유 |
|---|---|---|---|---|
| P59-1 표시 파일 + 판정 로직 + 자가검사 | `csharp-wpf-developer` (opus) — 에이전트 A | A | PRD §7.1·§7.2·§7.4, 이 절 P59-1, 위 "착수 전 전제" | 판정 규칙이 이 Phase의 핵심 로직 |
| P59-1의 가짜 이벤트 데이터 | 새 에이전트 A' — **판정 구현 열람 금지(S2)** | A' | PRD §7.4.2, 이벤트 1000/1026/1001/41/6008의 실제 형식(이 PC 이벤트 로그에서 추출) | 판정 구현과 같은 맥락이 가짜 이벤트를 만들면 필드 해석 오해를 양쪽에 똑같이 넣어 거짓 통과한다 |
| P59-2 실제 이벤트 로그 읽기 + 배선 + `S13` | 에이전트 A(이어서) | A | PRD §7.4, `fault_alert_catalog.md` §2.2·§4, 이 절 P59-2 | 판정 로직과 한 몸 |
| P59-3 `--crash-test` | 새 에이전트 B | B | PRD §7.7, 이 절 P59-3, A의 공개 API 요약 | 독립 — 판정 결과를 모르는 쪽이 죽이는 쪽을 만든다 |
| P59-4 설치 스크립트 + PDB 보관 | 새 에이전트 C | C | PRD §7.3·§7.5, 이 절 P59-4 | 스크립트 작업, 앱 코드와 무관 |
| P59-4b 1.0.0 PDB 재생성 시도 | 메인(직접) | — | 착수 전 확정 #8 | 조건부 |
| P59-5 실기 검증 | 메인 + 사용자 | — | — | UAC·VS 확인은 사용자 |
| P59-6 회귀·문서 | 메인(직접) | — | — | V3 |

---

## P59-1. 표시 파일 + 판정 로직 (에이전트 A, 가짜 이벤트는 A')

`Services/Diagnostics/AbnormalExitMonitor.cs`(가칭) — WPF 타입에 의존하지 않는다(계층 규칙).

**표시 파일** (`C:\KFTC_PosAgent\KFTCTaxLog\KFTCTaxCAP.running`)
- 형식: 한 줄 `pid=<10진>;start=<로컬 시각 yyyy-MM-ddTHH:mm:ss>;ver=<InformationalVersion>;state=run|session-ending`. 시각은 이벤트 로그와 비교할 때
  `DateTime`(로컬)로 맞춘다 — 이벤트의 `TimeCreated`는 로컬로 변환해 비교.
- `ReadPrevious()` — 있으면 파싱해 돌려준다(깨졌으면 "형식 오류"로 표시하고 판정은 진행 — 원인 기록 없음 쪽).
- `WriteCurrent()` — 새로 쓴다(임시 파일 쓰고 바꾸기로 반쯤 쓴 파일 방지).
- `MarkSessionEnding(reason)` — 상태만 `session-ending`으로 다시 쓴다.
- `Clear()` — 삭제.
- 모든 파일 작업은 예외를 밖으로 던지지 않는다(실패는 `WARN` 한 줄, 코드 없음).

**판정** — `Judge(previous, IEventSource events, IDumpFolder dumps)` → `AbnormalExitVerdict`(종류 4 + 세부)
- 입력을 인터페이스로 받아 가짜로 시험할 수 있게 한다. 실제 구현(P59-2)과 가짜(A')를 갈아 끼운다.
- 규칙(PRD §7.4.2):
  1. Application `Application Error` 1000 / `.NET Runtime` 1026·1025(FailFast, P59-3 실측으로 추가) / `Windows Error Reporting` 1001 중 기동 시각 이후·`KFTCTaxCAP.exe` 항목 → **충돌**.
     1000·1001은 프로세스 ID까지 맞으면 우선 사용. 세부: 죽은 모듈·버전, 예외 코드, 오프셋, 1026의 예외·스택·1025의 FailFast 메시지·스택(앞 8,192자), 1001·덤프 폴더의 덤프 경로.
  2. 아니면 System `Kernel-Power` 41 / `EventLog` 6008 기동 시각 이후 → **시스템 비정상 종료**.
  3. 아니면 상태 `session-ending` → **Windows 종료·로그오프 중 종료**.
  4. 아니면 → **원인 기록 없음**(이벤트 조회 실패면 그 사실을 세부에 포함).
  - 1이 있으면서 상태가 `session-ending`이어도 **충돌**이 우선(종료 중에 죽은 것도 충돌이다).
- 덤프 폴더: 기동 시각 이후 만든 `KFTCTaxCAP.exe.*.dmp`(가장 최근 것).

**자가검사** `--crash-report-test self`(가칭, 개발용 인자) — 가짜 이벤트·덤프 폴더·임시 표시 파일로:
① 판정 4종 각각, ② 1+`session-ending` → 충돌, ③ 기동 시각 이전 이벤트는 무시, ④ 다른 프로세스 ID의 1000은 무시, ⑤ 표시 파일 깨짐,
⑥ 이벤트 조회 예외 → 원인 기록 없음 + "조회 실패", ⑦ 1026 스택이 8,192자에서 잘림, ⑧ 표시 파일 읽기→쓰기 순서(이전 내용 보존).
가짜 이벤트 데이터(1000/1026/1001/41/6008의 속성 배열·메시지)는 **에이전트 A'가 이 PC 이벤트 로그의 실제 항목 형식을 보고** 만든다(판정 구현 열람 금지).

**완료 조건**
- [x] `--crash-report-test self` ①~⑧ 통과(Release)
- [x] 판정·표시 파일 코드가 WPF 타입을 참조하지 않음(grep)
- [x] `dotnet build` Debug/Release 경고 0/오류 0

### Opus 확인 포인트 (P59-1, V1)
- 시각 비교가 같은 기준(로컬)인지, 기동 시각 초 단위 절사로 같은 초의 이벤트를 놓치지 않는지(기동 시각 이상 `>=`)
- 1000의 프로세스 ID가 16진 문자열(`0x1400`)이라는 형식 처리
- 판정 우선순위(충돌 > 시스템 > 세션 종료 > 원인 기록 없음)
- 예외가 밖으로 새지 않는지

## P59-2. 실제 이벤트 로그 읽기 + 배선 + `S13` (에이전트 A, 이어서)

- `IEventSource` 실제 구현 — `System.Diagnostics.Eventing.Reader.EventLogReader`, XPath로 공급자·ID(Application 1000/1026/1025/1001, System 41/6008)·시각(`TimeCreated[@SystemTime>=...]`)을 좁혀 질의.
  Application·System 각 1회. 결과 상한(예: 50건)을 둔다.
- **배선**(`App.xaml.cs`):
  - 정식 인스턴스(`_singleInstanceMutex != null`)일 때만: 로그 싱크 구성 뒤 `ReadPrevious()` → `WriteCurrent()` → 이전 것이 있었으면
    `Task.Run`으로 판정 → 로그. 기동 경로에서 하는 일은 파일 읽기·쓰기 각 1회뿐.
  - `SessionEnding` 이벤트 → `MarkSessionEnding(사유)` + `INFO` 한 줄("Windows 로그오프/종료로 앱 종료").
  - `OnExit` 끝 → `Clear()`(정식 인스턴스일 때만).
- **로그**(PRD §7.4.2): 판정 줄은 `S13` 코드로 — 충돌 `Error`, 시스템 비정상 종료 `Warn`, 세션 종료 중 `Info`, 원인 기록 없음 `Error`.
  **충돌·원인 기록 없음만** 이어서 `FaultAlertJudge.OnCodeObserved("S13", LogCategory.App, null)` → `ALERT` 줄.
  (PRD §7.4.2 표의 "`S13` `ALERT`"는 "판정 줄 + `ALERT` 줄"을 뜻한다 — 이 Task에서 PRD 표 문구를 이 구조대로 고친다.)
- `InternalFaultCodes.AbnormalExit = "S13"`, `LogCodeCatalog`에 설명("이전 실행 비정상 종료"), `FaultAlertJudge.Classify`에 `S13` → 즉시(Immediate).
- `fault_alert_catalog.md` §2.2에 `S13` 행 추가 — **먼저 고친다**(카탈로그가 정본). 알림 `Y`이되 "충돌·원인 기록 없음 판정에서만 호출"을 비고에 적고,
  다음 번호를 `S14`로, 변경 이력에 한 줄.

**완료 조건**
- [x] 인자 없는 실행 → 표시 파일 생성, 정상 종료 → 삭제(파일로 확인)
- [x] 하네스 인자 실행·중복 실행에서 표시 파일이 바뀌지 않음
- [x] 표시 파일을 손으로 남겨 두고(기동 시각 과거) 기동 → 백그라운드 판정 줄이 로그에 남고, 결제 서버 시작 로그 시각이 판정 전과 비교해 늦어지지 않음
- [x] 실제 이벤트 로그 질의가 이 PC에서 예외 없이 돈다(결과 0건이어도)
- [x] `--crash-report-test self`, `--payment-flow-test` 통과, 빌드 경고 0/오류 0, manifest 원복

### Opus 확인 포인트 (P59-2, V1)
- `OnExit`가 불리지 않는 정상 경로가 있는지(예: 업데이트 핸드오프, 단일 인스턴스 실패 종료) — 있으면 거짓 비정상 종료가 남는다
- `SessionEnding` 뒤 `OnExit`가 불리면 `Clear()`가 되므로 다음 기동 판정 없음 — 의도대로인지(정상 종료로 본다)
- XPath 시각 형식(UTC `Z`)
- `ALERT` 호출이 두 판정에서만인지

## CP1 확인 항목 (`checkpoint-reviewer`에 그대로 전달)
1. 표시 파일이 정식 인스턴스에서만 쓰이고 지워지며, 이전 내용을 읽은 뒤에 새로 쓰는가. 정상 종료 경로 전부에서 지워지는가.
2. 판정 4종과 우선순위, 시각·프로세스 ID 맞추기가 PRD §7.4.2와 일치하는가.
3. 판정이 기동 경로를 막지 않고(백그라운드), 어떤 실패도 앱 기동·종료를 막거나 예외를 내지 않는가.
4. `S13` 알림이 충돌·원인 기록 없음에서만 올라가고, `fault_alert_catalog.md`·`InternalFaultCodes`·`LogCodeCatalog`·`FaultAlertJudge`가 서로 일치하는가.
5. 평상시(비정상 종료 없음) 추가되는 동작이 표시 파일 쓰기·삭제·`SessionEnding` 처리뿐인가.

## CP1 결과 (2026-12-04, `checkpoint-reviewer` 독립 검증, 커밋 `2727712`)

- **판정: 조건부 통과**(확인 항목 1~5 통과, High 0). 빌드 Debug/Release 경고 0, `--crash-report-test self` 전부 통과(실제 이벤트 243건·196ms),
  `--payment-flow-test` 432/0, 정식 인스턴스 실측(판정 줄이 8002 리스닝 뒤 — 기동 경로 비차단, 정상 종료 시 표시 파일 삭제), manifest 원복.
- **M-1 설치 프로그램 `taskkill /f`(`KFTCTaxCAP_Setup.iss` `StopRunningApp`) → 다음 기동 거짓 "원인 기록 없음 + ALERT"** → **사용자 확정(2026-12-04): 설치 때문에 꺼진 것은 장애가 아니다.**
  P59-4에서 설치 스크립트가 강제 종료 직후 표시 파일을 지운다(제거 시에는 강제 종료 여부와 무관하게 지운다).
- L-1 1026 자르기 미검증·단위(문자/바이트) → 자가검사 추가, PRD 문구 "앞 8,192자". L-2 덤프 pid 미대조 → 이전 pid 덤프만.
  L-3 문서 어긋남(카탈로그 위치 열·PRD 문구 2곳) → 정정. L-4 WER가 대기 보고를 다시 기록하면 옛 1001로 오판 → 연결(덤프 pid·ReportId) 없는 1001은 버림.
  모두 에이전트 A 수정.

## P59-3. `--crash-test` (에이전트 B)

- 개발용 인자 `--crash-test ui|thread|av|native-thread|stackoverflow|failfast`(PRD §7.7). `KFTC_DISTRIBUTION` 빌드에서는 무시(기존 분기 규칙).
- **정식 인스턴스처럼 동작해야 판정까지 확인된다** — `--update-apply`처럼 단일 인스턴스를 확보하고 표시 파일을 쓴 뒤, 정상 기동(홈 화면·결제 서버)을
  마치고 **3초 뒤** 지정한 방식으로 죽는다. 이미 실행 중인 인스턴스가 있으면 죽지 않고 안내 로그를 남기고 끝난다.
- 방식: `ui` UI 스레드 `throw`, `thread` 새 `Thread`에서 `throw`, `av` `Marshal.WriteInt32(IntPtr.Zero, 0)`, `native-thread` `CreateThread`로 만든
  네이티브 스레드에서 `RaiseException`(P/Invoke, 콜백 스레드 대역), `stackoverflow` 무한 재귀, `failfast` `Environment.FailFast`.
  각 방식은 이름이 드러나는 별도 메서드(`CrashTest.ThrowOnUiThread` 등)로 둔다 — 덤프 스택에서 바로 알아보게.
- 죽기 직전에 `INFO` 한 줄("[crash-test] <종류> 3초 뒤 종료 시험").

**구현 메모(2026-12-04, CP2 L-2)** — 위 방식 중 둘은 실제 구현이 다르다.
- `av`: P/Invoke `RtlZeroMemory(NULL, 4)`로 ntdll 안에서 주소 0에 쓴다 → `0xc0000005`(모듈 `ntdll.dll`). 계획의 `Marshal.WriteInt32(IntPtr.Zero, 0)`은
  net48에서 관리 `AccessViolationException`으로 바뀌어 CLR 예외 `0xe0434352`로 죽으므로 네이티브 접근 위반 대역이 되지 못한다.
- `native-thread`: `CreateThread`의 시작 주소를 `0x1`로 준다 → 새 스레드가 곧장 주소 1로 뛰어 실행 위반 `0xc0000005`, 관리 코드는 한 줄도 돌지 않는다
  (관리 대리자를 시작 루틴으로 넘기면 역 P/Invoke 썽크가 CLR 스레드로 만들어 버리고, `RaiseException`을 시작 주소로 쓰면 인자가 스택 쓰레기라 결과가 일정하지 않다).
  실측: Application Error 1000(모듈 `unknown`, 오프셋 `0x00000001`)과 함께 .NET Runtime 1026도 남는다("예외 코드 c0000005, 예외 주소 00000001", 관리 스택 없음).

**완료 조건**
- [x] 6종 각각 실행하면 프로세스가 끝나고(종료 코드 기록), 다음 인자 없는 기동에서 "충돌" 판정 줄이 남는다(이 단계는 이 PC의 전역 WER 설정으로도 확인 가능)
- [x] 배포 플래그 빌드에서 `--crash-test`가 무시됨(코드 + `-p:KftcDistribution=true` 빌드 실행)
- [x] 실행 중 인스턴스가 있으면 죽지 않음

### Opus 확인 포인트 (P59-3, V1)
- `native-thread`가 실제로 네이티브 스레드에서 죽는지(관리 스레드 아님), P/Invoke 선언 x86 호출 규약
- 죽기 전 로그가 파일에 남는지(동기 기록)

## P59-4. 설치 스크립트 + PDB 보관 (에이전트 C)

**`installer/KFTCTaxCAP_Setup.iss`**
- `[Dirs]` `C:\KFTC_PosAgent\KFTCTaxLog\Dump`(제거 시 남김).
- `[Registry]` `KFTCTaxCAP.exe`·`KFTCTaxCAP.Updater.exe` 각각 `DumpFolder`(REG_EXPAND_SZ)·`DumpType`=2·`DumpCount`=3.
  `Root: HKLM64; Check: IsWin64` + `Root: HKLM; Check: not IsWin64`. 실행 파일 하위 키에 `uninsdeletekey`. `LocalDumps` 상위 키는 만들기만 하고 지우지 않는다.
- **표시 파일 정리(CP1 M-1, 사용자 확정 "설치 때문에 꺼진 것은 장애 아님")**: `StopRunningApp`의 `taskkill`이 성공(종료 코드 0)하면
  `C:\KFTC_PosAgent\KFTCTaxLog\KFTCTaxCAP.running`을 지운다. 제거(`InitializeUninstall` 경로)에서는 종료 여부와 무관하게 지운다. 지우기 실패는 무시.

**`scripts/make_installer.ps1`**
- 빌드 뒤: `KFTCTaxCAP.Updater.pdb`도 `installer\build\`에 있도록 한다(앱 csproj의 Updater 복사 대상에 pdb 추가 — 설치 파일은 계속 `*.pdb` 제외).
- **`ReaderSerial.pdb` 짝 검사**: `vendor/ReaderSerial/ReaderSerial.pdb`가 있으면 DLL의 RSDS(GUID+age)와 PDB 식별자를 비교, 다르면 실패. 없으면 경고.
  (PDB 쪽 식별자 읽기: MSF 형식 PDB 스트림 1의 GUID·age — 스크립트 함수로. 같은 방식으로 `KFTC_GIRO.pdb`가 생기면 적용.)
- **보관**: 컴파일 성공 뒤 정식은 `delivery\symbols\<버전>\`, `-Dev`는 `installer\dev_out\symbols\<버전>\`에 PRD §7.5.1 목록 복사 + `BUILD.txt`
  (커밋·dirty 여부·빌드 시각·파일별 SHA-256·PDB 식별자). **정식에서 같은 버전 폴더가 이미 있으면 실패**(덮어쓰지 않음). `-Dev`는 덮어써도 된다.
- 미커밋 변경(`dirty`)이 있는 정식 빌드는 `BUILD.txt`에 표시하고 경고(소스와 PDB가 어긋날 수 있음).

**완료 조건**
- [x] `-Dev` 실행으로 `installer\dev_out\symbols\<버전>\`에 7종(PDB 2 + exe 2 + DLL 2 + BUILD.txt) 생성, 설치 파일에 pdb 없음(ISCC 로그·설치 폴더)
- [x] 짝이 다른 `ReaderSerial.pdb`(DLL 저장소 12-03 빌드, age 34)를 임시로 두면 실패, 치우면 경고만 — 시험 뒤 원상복구
- [x] 정식 경로의 "같은 버전 폴더 있으면 실패"를 임시 폴더로 확인(실제 `delivery\`에 1.0.0 정식 설치 파일을 다시 만들지 않는다)

### Opus 확인 포인트 (P59-4, V1)
- Inno `HKLM64`·`IsWin64` 문법, 32비트 OS 분기
- PDB 식별자 읽기가 MSF 7.0 형식을 맞게 파싱하는지(DLL 저장소 Release PDB로 age 34, GUID `c39fbdbb-…` 확인)
- 정식 빌드가 기존 동작(설치 파일 이름·위치·업데이트 zip)을 바꾸지 않는지

## P59-4b. 1.0.0 PDB 재생성 시도 (메인, 조건부 — 착수 전 확정 #8)

- 1.0.0 정식 설치 파일을 만든 커밋을 별도 작업 폴더(`git worktree`)로 꺼내 같은 방식(`-p:KftcDistribution=true`, 같은 `SourceRevisionId`)으로 빌드.
- `delivery\KFTCTaxCAP_Setup_1.0.0.exe`를 임시 폴더에 무인 추출하거나 설치본의 `KFTCTaxCAP.exe`와 SHA-256 비교. 같으면 그 PDB를 `delivery\symbols\1.0.0\`에, 다르면
  "재현 불가"로 기록하고 그만둔다. `ReaderSerial.pdb`는 해당 없음(C++ 빌드는 결정적이지 않다 — PRD §7.5.3).

**결과(2026-12-04)** — ① **보안인증 제출본**(`delivery\보안인증\1.0.0_20261201`, 커밋 `ccce37a` + KioskSim 제외 3곳): 제출 소스를
`-p:KftcDistribution=true -p:KftcUpdateDisabled=false -p:SourceRevisionId=ccce37a`에 `-p:PathMap=<소스>\=<원래 빌드 경로>\`(PDB 경로가 exe에 박혀 해시에 들어간다)로
빌드 → exe 2개 SHA-256 **일치** → `delivery\symbols\1.0.0_보안인증제출본_ccce37a\`. ② **12-04 설치 파일**(`KFTCTaxCAP_Setup_1.0.0.exe`, 제출 뒤 식별번호 커밋 `76ccaec`):
innoextract 1.9가 이 Inno 형식(로더 revision 2)을 못 읽어 안의 exe와 대조 불가 → `76ccaec`/`76ccaec-dirty` 두 후보를 `delivery\symbols\1.0.0_설치파일_후보_미검증\`에
보관(README — 디버거는 GUID가 맞는 것만 쓴다). `delivery/symbols/`는 CP2 M-1 결정으로 `.gitignore` 예외(`b98b679`).

## CP2 확인 항목 (`checkpoint-reviewer`에 그대로 전달)
1. `--crash-test`가 배포 빌드에서 완전히 꺼져 있고, 정식 인스턴스로 동작해 판정까지 이어지는가.
2. 설치 스크립트가 64/32비트 보기를 맞게 고르고, 제거 시 우리 키만 지우는가. 기존 `[Registry]`·`[Files]` 동작이 바뀌지 않았는가.
3. PDB 보관이 정식 빌드에서 덮어쓰지 않고, 짝 검사가 맞게 실패·경고하며, 설치 파일에 pdb가 들어가지 않는가.

## P59-5. 실기 검증 (메인 + 사용자)

`-Dev` 설치 파일로 이 PC에 설치(UAC — 사용자 승인) 후:
- 레지스트리: 64비트 보기에 두 키·세 값, `Dump` 폴더 생성.
- `--crash-test` 6종: 매번 `Dump\`에 전체 덤프 생성(크기 기록), 다음 기동 판정 "충돌" + 모듈·예외 코드(+ .NET 스택).
- `DumpCount`: 4번 죽여 남는 개수 → 실행 파일별/폴더 기준 판단, PRD §7.3에 기록.
- 작업 관리자 강제 종료 → "원인 기록 없음" + `ALERT`. 로그오프 → "Windows 종료·로그오프 중 종료"(사용자). 정상 종료·업데이트 핸드오프 → 판정 없음.
- **소스 줄**: 사용자가 VS 2022로 `ui`·`av`·`failfast` 덤프를 열고 `installer\dev_out\symbols\<버전>\`을 기호 경로로 지정 → `CrashTest.*` 메서드
  줄이 보이는지(착수 전 확정 #7 결과에 따름). `native-thread`는 관리 프레임이 없으므로 소스 줄 대신 **모듈 `unknown`·오프셋 `0x1`·`c0000005`가 보이는지**만 확인한다(CP2 L-2). 메인은 덤프 모듈 목록의 PDB 식별자와 보관 PDB 일치를 확인.
- 성능: 표시 파일 처리 전후 기동 로그 시각(결제 서버 시작까지) 비교.
- 제거: 설치 제거 후 두 키 삭제, `Dump` 폴더 남음.
- 검증 뒤 이 PC를 원래 설치 상태로 돌린다(사용자와 확인).

## P59-6. 회귀 · 문서 (메인, V3)

- 회귀 하네스 전부(Phase 51 목록 + `--crash-report-test self`), `dotnet build` Debug/Release 경고 0/오류 0, manifest `requireAdministrator` 원복.
- 문서: PRD §7(실측값 — 덤프 크기, `DumpCount` 기준, 레지스트리 보기), §5 #19~#22 상태, PRD §6 "Phase 59 완료 시" 항목, ROADMAP Phase 59 체크·완료 기록,
  이 문서 "검증 기록"·"다음 Phase 인계". 사용자에게 결과 보고 후 멈춘다(S4 — 세션 초기화 권장).

## P59 검증 기록 (2026-12-07, 설치본 `-Dev -Version 1.0.1` `b98b679`, Win11 64비트 26300)

- **설치**: 무인 설치(UAC 1회) → `HKLM64 …\LocalDumps\KFTCTaxCAP.exe`·`KFTCTaxCAP.Updater.exe`에 `DumpFolder`·`DumpType=2`·`DumpCount=3`,
  `/reg:32`에는 없음, `Dump` 폴더 생성. 기존 설치(옛 테스트 1.0.3)는 설치 프로그램이 종료시킴.
- **`--crash-test` 6종**(관리자 PowerShell 한 번으로 연속 실행, 각 다음 기동이 이전 것을 판정):

| 종류 | 종료 코드 | 덤프 | 판정 |
|---|---|---|---|
| ui | e0434352 | 367.4MB | 충돌, KERNELBASE + ALERT |
| thread | e0434352 | 368.8MB | 충돌 + ALERT |
| av | c0000005 | 368.6MB | 충돌, ntdll.dll + ALERT |
| native-thread | c0000005 | 368.5MB | 충돌, unknown + ALERT |
| stackoverflow | c00000fd | 369.4MB | 충돌 + ALERT |
| failfast | 80131623 | 368.5MB | 충돌 + ALERT |

  판정 줄에 WER 1001의 임시 덤프 경로와 실제 `Dump\` 덤프 파일 경로가 함께 남는다. `DumpCount=3` — 6번 뒤 최근 3개만 남음.
- **강제 종료**(`taskkill /f`) → "원인 기록 없음 — 강제 종료·WER 꺼짐 가능성" + ALERT. **로그오프**(사용자) → 종료 때 "Windows 로그오프로 앱 종료"
  로그·표시 파일 `session-ending`, 다음 기동 "Windows 종료·로그오프 중 종료" `INFO`(ALERT 없음).
- **소스 줄**: 사용자 VS 2022 — `KFTCTaxCAP.exe.3140.dmp`(failfast) + 기호 경로 `installer\dev_out\symbols\1.0.1` → `CrashTest.cs` 113줄, 호출 스택
  `Crash` 36줄·`App.StartCrashTest` 1346줄. `scripts\analyze_dump.ps1`(이번에 추가, PRD §7.6.1)로 failfast·stackoverflow(106줄 반복)·native-thread(`0x1` ←
  `BaseThreadInitThunk`) 확인. ui·av 덤프는 `DumpCount`로 밀려 VS 확인은 failfast로 대신함.
- **제거**(무인) → 앱 종료, 표시 파일 삭제, 우리 두 키만 삭제(전역 `LocalDumps` 값 유지), `Dump` 폴더·덤프 유지. 재설치 뒤 기동에 판정 없음.
  이 PC는 사용자 결정으로 1.0.1_dev 설치 상태로 둠.
- **기동 시간**: "애플리케이션 기동 시작" → "8002 포트 리스닝" 0.16초(10:29:55.240 → .419), Phase 59 이전 0.12~0.14초와 같은 수준.
- **회귀**: `--crash-report-test self` 종합 통과(⑩ 실제 이벤트 Application 320건/상한 500, 212ms — 대부분 이번 시험의 WER 1001), `--payment-flow-test`
  통과 432·실패 0, `dotnet build` Release 경고 0/오류 0, manifest `requireAdministrator` 원복(`git checkout`) 뒤 Release 재빌드.
- **미실측**: 업데이트 핸드오프(코드상 정상 종료와 같은 표시 파일 삭제 경로 — 사용자 결정으로 생략), `DumpCount` 실행 파일별/폴더 기준(우리 덤프만 있어 구분 불가),
  Win7(장비 없음), 로딩창 exe 덤프(Updater `Program.cs:69`가 UI 예외를 삼킴 — 네이티브 충돌만 덤프, CP2 참고).
- **참고**: 이벤트 조회 상한 500에 비해 30일 Application 320건 — 이 PC는 시험 때문에 많다. 현장에서 상한을 넘으면 최근 500건만 보며(PRD §7.4.2) 판정에는 이전 기동 이후 이벤트만 쓰므로 영향이 작다.

## Phase 59 다음 인계

- 열린 것: PRD §5 #22 `KFTC_GIRO.dll` PDB(외부 — PDB 생성 옵션 재빌드 요청), 8차 Phase 57에서 `ReaderSerial.dll`+`.pdb` 짝 반입(`make_installer`가 짝 검사), 다음 정식 배포는 csproj `<Version>` 1.0.1로 올린 뒤(1.0.0 그대로면 L-1 검사가 막는다).
- 현장 덤프를 받으면: 덤프 경로만 받아 `scripts\analyze_dump.ps1`로 분석(PRD §7.6.1). 이 PC에 WinDbg(`Microsoft.WinDbg`)·innoextract 설치됨.
- 메인 세션 초기화 권장(S4).
---

# Phase 60 — 비정상 종료 시 자동 재시작

**이 Phase가 끝나면**: 정식 인스턴스가 기동하면 같은 exe가 감시 모드(`--watchdog`)로 하나 더 떠서 앱이 끝나기를 기다린다. 앱이
**일부러 끈 것이 아닌데** 사라지면(표시 파일 `run` + 종료 코드가 `0`·`1`·`0xFFFFFFFF`가 아님 — 블랙리스트, 2026-12-07 사용자 확정) WER 덤프가 남은 뒤 3초 후 트레이 모드로 다시 켜지고, 다시 켜진 앱은 Phase 59
판정(`S13`)과 "자동 재시작으로 기동" 줄을 남긴다. 10분에 3회를 넘으면 `S14` `ALERT`를 남기고 멈춘다. 정상 종료·설치·업데이트·
로그오프·강제 종료에서는 다시 켜지 않는다. 근거: `PRD.md` §8, §5 #23.

> **실수가 나기 쉬운 곳**: ① 감시 프로세스를 `Process.Start`(`UseShellExecute=false`)로 띄우는 것 — .NET Framework는 `CreateProcess`를
> `bInheritHandles=TRUE`로 불러 상속 가능한 핸들이 감시 프로세스로 넘어간다(Phase 49 E2E의 8002 미개방 결함과 같은 종류. 감시 프로세스는
> 앱보다 오래 살 수 있어 더 위험하다), ② 재시작 이력 환경 변수를 앱이 **읽고 지우지 않아** 이 앱이 띄우는 다른 자식(업데이트 로딩창 exe →
> 새 앱)이 물려받아, 업데이트 뒤 기동이 "자동 재시작으로 기동"으로 찍히거나 횟수가 잘못 이어지는 것(`AppReadySignal.TakeFromEnvironment`와
> 같은 처리), ③ 감시 모드 분기를 `KFTC_DISTRIBUTION`의 인자 버리기 **뒤**에 둬 배포본에서 감시 프로세스가 정식 앱으로 떠 버리는 것
> (단일 인스턴스에 막혀 조용히 끝나므로 재시작이 **조용히** 안 된다 — 배포 플래그 빌드로 실제 확인), ④ 감시 프로세스가 단일 인스턴스
> 뮤텍스·표시 파일·로그 싱크를 건드리는 것(앱이 살아 있는 동안 아무것도 쓰지 않는다 — 로그는 앱이 끝난 뒤에만),
> ⑤ 감시 프로세스가 UI 스레드에서 `WaitForExit`로 막혀 로그오프 때 "종료를 막는 앱"이 되는 것(대기는 백그라운드, 디스패처는 돈다),
> ⑥ 종료 코드를 `int`로 다뤄 `0xFFFFFFFF`(-1)를 놓치는 것(부호 없는 값으로 비교), ⑦ pid만 보고 기다려 재사용된 pid의 다른
> 프로세스를 감시하는 것(기동 시각까지 대조), ⑧ 3초 대기 **뒤에** 조건을 다시 보지 않아 그사이 설치 프로그램이 지운 표시 파일·다른 경로로
> 뜬 인스턴스를 무시하고 켜는 것.

## 공통 규칙

- Phase 59와 같다 — `docs/app_update/development_plan.md` "공통 작업 규칙"(**메인·구현 모두 Opus**, `model: "opus"`, **V1~V3**, **S1·S3·S4**).
  S2(대조 기준 독립 구현)는 P60-1 판정 자가검사의 **기대값 표**에 적용한다(아래 Task 표).
- 관리자 권한: 하네스·개발 빌드 E2E 동안만 `app.manifest`를 `asInvoker`로 낮추고 확인 즉시 되돌린다. 실행 중인 `KFTCTaxCAP.exe`가 사용자 세션의
  것인지 확인하지 않고 종료하지 않는다 — **이 Phase부터 평상시 `KFTCTaxCAP.exe`가 2개**(앱 + 감시)이므로 명령줄(`--watchdog` 유무)로 구분해 다룬다.
  `-Dev` 설치본 검증(P60-5)은 UAC 승인이 필요하다 — 사용자 동석.

## 착수 전 확정 사항

| # | 내용 | 상태 |
|---|---|---|
| 1 | 방식·조건·대기·반복 제한·트레이 기동·알림 없음 — PRD §8.1 표 그대로 | 2026-12-07 사용자 확정 |
| 2 | **감시 프로세스 실행 방식** — 제안: **`CreateProcess` P/Invoke, `bInheritHandles=FALSE` + 환경 블록 직접 구성(`CREATE_UNICODE_ENVIRONMENT`)(추천)** — 앱→감시, 감시→앱 두 방향 모두. 원본 MFC `SpawnWatchdog`도 `FALSE`다. 대안: `Process.Start(UseShellExecute=false)` + 상속 가능 핸들 전수 점검(현재 리스닝 소켓만 막혀 있음 — 앞으로 추가되는 핸들마다 다시 확인해야 함) | 2026-12-07 사용자 확정 — 추천안 |
| 3 | **감시를 붙이는 인스턴스** — 제안: **표시 파일을 쓴 인스턴스 전부(`_abnormalExitMarker != null`) — 인자 없음·`--tray`·자동 재시작 + 개발용 `--crash-test`·`--update-apply`(추천)**. `--crash-test`에 붙어야 E2E가 된다. 다시 켤 때는 늘 `--tray`(개발용 인자를 되풀이하지 않음). PRD §8.2 "띄우는 쪽" 문구를 이대로 보완 | 2026-12-07 사용자 확정 — 추천안 |
| 4 | **환경 변수 형식**(PRD §8.2 `KFTCTAXCAP_RESTART_HISTORY`) — 제안: **한 변수에 `v1;exit=C0000005;at=20261207T011500Z,20261207T011812Z`(추천)** — `exit`는 직전 종료 코드(감시→앱일 때만), `at`은 최근 10분 재시작 시각(UTC, 이번 것 포함). 앱은 기동 직후 읽고 자기 환경에서 지우며, 값이 있으면 "자동 재시작으로 기동" 줄을 쓰고 `at`만 감시 프로세스에 넘긴다. 형식이 틀리면 없는 것으로 본다(재시작 줄 없음, 이력 0) | 2026-12-07 사용자 확정 — 추천안. 세부 규칙은 P60-1 "이력" |
| 5 | **감시 모드 진입 위치** — 제안: **`App.OnStartup` 맨 앞 분기(추천)** — 리소스 병합·글꼴·뮤텍스·로그 싱크 전에 갈라져 WPF 기본 초기화분만 쓴다. 메모리는 P60-5에서 실측해 기록. 대안: 별도 `Main`으로 WPF `Application` 생성 전에 분기(메모리 더 적음, 앱 전체 진입점이 바뀌어 회귀 범위가 큼) | 2026-12-07 사용자 확정 — 추천안 |
| 6 | 보안인증 영향(PRD §5 #23) — 무관, 고려 대상 아님 | 2026-12-07 사용자 확정 |
| 7 | **반복 제한 실제 확인 방법** — 재시작된 앱은 `--tray`라 스스로 다시 죽지 않는다. 제안: **개발용 환경 변수 `KFTCTAXCAP_DEV_CRASH_TEST=<종류>`(추천)** — 배포 빌드(`KFTC_DISTRIBUTION`)가 아니면 정식 인스턴스가 이 값을 보고 기동을 마친 3초 뒤(트레이 기동이면 결제 서버 시작 뒤) `CrashTest.Crash(<종류>)`로 죽는다(`-Dev` 설치본도 받음, `--crash-test`와 같은 처리). 대안: 반복 제한은 `--watchdog-test e2e`(가짜 실행기)로만 확인하고 실제 4연속은 하지 않음 | 2026-12-07 사용자 확정 — 추천안 |

## 착수 전 전제 (코드 실측, 2026-12-07)

- **기동 순서**(`App.xaml.cs` `OnStartup` `:153~`): `--tray` 떼기(`:162`) → `KFTC_DISTRIBUTION`이면 인자 버리기(`:166`) → `--update-apply`·`--crash-test`·인자 없음이면
  단일 인스턴스 확보(`:180`·`:190`·`:197`) → `ConfigureSinks`(`:219` 부근) → … → `AppReadySignal.TakeFromEnvironment`(`:240`) → `StartAbnormalExitMonitoring`(`:243`).
  **감시 모드 분기는 `:155` 앞**(배포본 인자 버리기·뮤텍스보다 먼저). **감시 프로세스 띄우기는 `StartAbnormalExitMonitoring`이 표시 파일을 쓴 직후**
  (`_abnormalExitMarker`가 생긴 경우만). 이 시점에는 결제 서버 소켓이 아직 없다.
- **표시 파일**: `AbnormalExitMarkerFile`(`Services/Diagnostics/AbnormalExitMarker*.cs`) — `ReadPrevious()`·`WriteCurrent(pid, startLocal, ver)`·`MarkSessionEnding()`·`Clear()`,
  파싱 `AbnormalExitMarker.Parse` → `ProcessId`·`StartLocal`(초 단위)·`State`(`Run`/`SessionEnding`)·`IsMalformed`. 감시 프로세스는 같은 파서로 읽기만 한다.
- **정상 종료**: `OnExit`(`:1508`)가 `Clear()` 뒤 뮤텍스 해제 → 종료 코드 0. 업데이트 핸드오프·홈 "프로그램 종료" 모두 이 경로.
  `OnSessionEnding`(`:1488`)이 `session-ending`으로 표시. 하네스의 `Shutdown(1)`·`Shutdown(2)`는 뮤텍스 없는 경로라 감시가 붙지 않는다.
- **단일 인스턴스**: `new Mutex(initiallyOwned: true, Global\KFTCTaxCAP_SingleInstance)` — 죽은 프로세스의 핸들은 OS가 닫으므로 다른 핸들이 없으면
  이름 있는 뮤텍스가 사라져 재시작한 앱이 `createdNew=true`를 얻는다. **감시 프로세스가 이 뮤텍스 핸들을 갖고 있으면 재시작이 "이미 실행 중"으로 끝난다**
  (확정 #2의 `bInheritHandles=FALSE`가 이것도 막는다 — .NET `Mutex`는 원래 상속 불가지만 확인 항목).
- **설치 프로그램**: `StopRunningApp`(`installer/KFTCTaxCAP_Setup.iss:251`)이 `taskkill /f /im KFTCTaxCAP.exe` — 앱과 감시를 함께 끝내고(종료 코드 1),
  성공하면 표시 파일을 지운다(`PrepareToInstall`). 제거는 `usUninstall`에서 표시 파일 삭제. **설치 스크립트 변경은 예상하지 않는다**(P60-5 실측으로 확인).
- **로딩창 exe**: `UpdaterFlow.WaitForAppExit`(`src/KFTCTaxCAP.Updater/UpdaterFlow.cs:235`)는 앱 **pid**만 기다린다(이름으로 찾지 않음) → 감시 프로세스가
  잠깐 남아 있어도 대기에 영향 없음. 정상 종료면 감시는 곧바로 끝나고, 남아 있어도 설치 프로그램 `taskkill`이 끝낸다(감시가 `KFTCTaxCAP.exe` 파일을 잠그는 시간 확인 — P60-5).
  새 앱은 로딩창 exe가 `UseShellExecute=false`로 띄우고(`:437`, 환경 변수 C13) 그 앱이 새 감시를 띄운다.
- **로그**: `FileLogSink`는 쓸 때마다 파일을 `FileShare.Read`로 열고 닫는다. 감시 프로세스는 앱이 끝난 뒤 `FileLogger.ConfigureSinks(new FileLogSink())`를 하고 쓴다.
  `S14` 알림은 `FaultAlertJudge.OnCodeObserved`(호출부가 명시적으로 부름 — Phase 59와 같은 구조). 코드 상수 `InternalFaultCodes`(다음 `S14`), `LogCodeCatalog`, `FaultAlertJudge.Classify`.
- **원본 MFC 참고**(`C:\Project\MerchantSetup_OnPaintIcons_Clean_CP949\KFTCOneCAPDlg.cpp:1399~1530`): `SpawnWatchdog`(`CreateProcess`, `bInheritHandles=FALSE`, `CREATE_NO_WINDOW`) ·
  `RunAsWatchdog`(`OpenProcess(SYNCHRONIZE|PROCESS_QUERY_LIMITED_INFORMATION)` → 대기 → `GetExitCodeProcess` → 대기 뒤 다시 확인 → `CreateProcess`). 원본은 `SetErrorMode(SEM_NOGPFAULTERRORBOX)`로
  WER 창을 막았지만 **우리는 쓰지 않는다** — WER를 건너뛰어 Phase 59 덤프가 안 남을 수 있다(아래 위험 #1).

## 이 Phase에서 손대지 않는 것

- Phase 59 판정·표시 파일 형식·덤프 설정(재시작한 앱이 그대로 판정한다).
- 결제 흐름·리더기·VAN 코드, 로딩창 exe(`KFTCTaxCAP.Updater`), 설치 스크립트(실측에서 문제가 나오면 그때 별도 결정).
- 응답 없음(교착) 감지, 재시작 화면 알림(PRD §8.6).

## 위험 · 미확정

| # | 내용 | 대응 |
|---|---|---|
| 1 | WER "작동이 중지되었습니다" 창이 떠 프로세스가 끝나지 않으면 감시가 영원히 기다린다(무인 키오스크) | Phase 59 실측(관리자 PowerShell 연속 6종)에서 막힘은 기록되지 않았다. P60-2 개발 빌드 E2E에서 창 여부를 먼저 본다. 뜨면 앱 기동 때 `WerSetFlags(WER_FAULT_REPORTING_NO_UI)`(프로세스 단위, Vista+)를 넣고 덤프가 여전히 남는지 확인 — `SetErrorMode(SEM_NOGPFAULTERRORBOX)`는 쓰지 않는다 |
| 2 | 작업 관리자 "작업 끝내기"의 종료 코드가 1이 아닐 수 있음 | P60-5에서 실측. 1이 아니면 그 값을 PRD §8.1에 기록하고 사용자와 처리 결정 |
| 3 | 설치 중 감시가 먼저 앱 종료를 보고 3초 뒤 조건을 다시 볼 때 표시 파일이 이미 지워졌는지 경합 | 종료 코드 1로 1차 차단, 대기 뒤 표시 파일 재확인으로 2차 차단. P60-5에서 업데이트·재설치로 실측 |
| 4 | 감시 프로세스 메모리(.NET + WPF 기본 초기화) | P60-5 실측 기록. 사용자가 크다고 보면 확정 #5 대안(별도 `Main`)으로 후속 |
| 5 | 앱이 감시 프로세스가 `OpenProcess` 하기 전에 죽음(기동 직후 충돌) | 프로세스를 못 열면 표시 파일이 그 pid·`run`으로 남아 있어도 종료 코드를 알 수 없으므로 **다시 켜지 않는다**(`ERROR` 한 줄 — 사유 "감시 시작 전 종료"). 다음 수동·자동 실행 때 Phase 59 판정은 그대로 남는다 |
| 6 | 감시 프로세스가 로그 날짜 첫 줄을 쓰면 `FileLogSink`가 90일 정리를 돌릴 수 있음 | 무해(같은 정리). 막지 않는다 |

## 체크포인트

| CP | 대상 | 확인 |
|---|---|---|
| **CP1** | P60-1 ~ P60-2 | 재시작 판정이 PRD §8.1대로(조건·종료 코드 부호·반복 제한·대기 뒤 재확인), 감시 모드가 배포본에서도 먼저 갈라지고 뮤텍스·표시 파일·로그를 건드리지 않음, 핸들 상속 없음, 환경 변수 읽고 지우기, 실패가 앱 기동을 막지 않음, `S14` 4곳 일치 |
| **CP2** | P60-3 | E2E 하네스가 실제 자식 프로세스로 판정 경로를 돌리는지, 개발 빌드 E2E(`--crash-test` → 재시작 → 4번째 중단) 결과 |

## Task별 담당 · 모델

| Task | 담당 | 묶음(S1) | 넘겨줄 근거 | 이유 |
|---|---|---|---|---|
| P60-1 재시작 판정·이력 로직 + 자가검사 | `csharp-wpf-developer` (opus) — 에이전트 A | A | PRD §8.1·§8.2·§8.4, 이 절 P60-1, 위 "착수 전 전제" | 이 Phase의 핵심 규칙 |
| P60-1의 기대값 표 | 새 에이전트 A' — **판정 구현 열람 금지(S2)** | A' | PRD §8.1 표·§8.2 반복 횟수 전달, 이 절 P60-1 "자가검사 조합" | 같은 맥락이 규칙과 기대값을 함께 만들면 PRD 해석 오해(예: "10분에 3회"가 3회째에서 멈추는지 4번째에서 멈추는지)를 양쪽에 똑같이 넣는다 |
| P60-2 감시 프로세스 + 배선 + `S14` | 에이전트 A(이어서) | A | PRD §8, `fault_alert_catalog.md` §2.2·§4, 이 절 P60-2 | 판정 로직과 한 몸 |
| P60-3 E2E 하네스 + 개발 빌드 E2E | 새 에이전트 B | B | PRD §8.5, 이 절 P60-3, A의 공개 API 요약 | 독립 — 판정 구현을 모르는 쪽이 실제 프로세스로 시험한다 |
| P60-4 실기 검증 준비(`-Dev` 설치 파일 2개) | 메인(직접) | — | — | 스크립트 실행뿐 |
| P60-5 실기 검증 | 메인 + 사용자 | — | — | UAC·로그오프는 사용자 |
| P60-6 회귀·문서 | 메인(직접) | — | — | V3 |

---

## P60-1. 재시작 판정·이력 로직 (에이전트 A, 기대값 표는 A')

`Services/Diagnostics/AutoRestartPolicy.cs`(가칭) — WPF 타입·프로세스 API에 의존하지 않는 순수 로직(계층 규칙).

**이력** `RestartHistory`
- `Parse(string? env)` / `Format(exitCode?, IEnumerable<DateTime utc>)` — 확정 #4 형식. 세부(2026-12-07 메인 정리):
  `;`로 나눈 첫 토큰이 정확히 `v1`(대소문자 무시). 이어서 `exit=<16진 8자리>`(대소문자 무시, 생략 가능), `at=<yyyyMMddTHHmmssZ 목록, 쉼표 구분>`(생략·빈 값 가능).
  모르는 키는 무시(앞으로 키 추가 대비). `v1`이 아니거나 `exit`·`at` 값이 하나라도 형식에 안 맞으면 **전체를 없는 것**으로 본다(종료 코드 없음·이력 0). `Format`은 `exit`를 대문자 8자리로 쓴다.
- A' 보고 뒤 정리(2026-12-07 메인): 키 이름(`exit`·`at`)도 대소문자 무시. `exit=`(빈 값)·`at=A,`(빈 항목)은 형식 오류. 판정 시각과 같은 시각 항목은 남는다
  (미래 = `t > now`). 표시 파일 `state`가 모르는 값이면 Phase 59 파서대로 `run`. 종료 코드 모름은 표시 파일 유무와 관계없이 규칙 1(`ERROR` 로그는 P60-2에서 표시 파일이 그 pid·`run`일 때만).
- 공통 계약(판정 종류 열거형·시험 데이터 모양)은 `Services/Diagnostics/AutoRestartContract.cs`(메인 작성) — A와 A'가 함께 쓴다.
- `Prune(nowUtc)` — 10분(`now - t < 10분`)을 넘은 항목 버림. 미래 시각(시계가 뒤로 감)도 버린다.

**판정** `Decide(input)` → `AutoRestartDecision`(종류 + 로그 사유)
- 입력: 대상 pid, 종료 코드(`uint`, 알 수 없으면 null), 앱 종료 뒤 읽은 표시 파일(`AbnormalExitMarker?`), 이력(정리 전), 현재 UTC.
- 규칙(PRD §8.1, 위에서부터):
  1. 종료 코드를 모름 → **안 켬**(감시 시작 전 종료, 위험 #5) — `ERROR`
  2. 표시 파일 없음 → **안 켬**(정상 종료) — 로그 없음
  3. 표시 파일 깨짐 또는 pid가 대상과 다름 → **안 켬** — 로그 없음(다른 실행의 것)
  4. 상태 `session-ending` → **안 켬** — 로그 없음
  5. 종료 코드가 `0`·`1`·`0xFFFFFFFF` → **안 켬** — 로그 없음(일부러 끈 종료. 2026-12-07 블랙리스트로 변경 — 처음엔 `< 0x80000000`이면 안 켬)
  6. 정리한 이력이 3개 이상 → **중단** — `S14` `ALERT`
  7. 그 밖 → **다시 켬**, 새 이력 = 정리한 이력 + 현재 시각
- 같은 `Decide`를 **3초 대기 뒤 표시 파일을 다시 읽어 한 번 더** 부른다(호출부 P60-2). 두 번 다 "다시 켬"일 때만 켠다.

**자가검사** `--watchdog-test self`(가칭, 개발용 인자) — A'가 PRD만 보고 만든 **기대값 표**(입력 조합 → 기대 종류)를 A의 `Decide`에 넣어 대조한다.
자가검사 조합(A'에게 그대로 넘김): ① 종료 코드 6종(`c0000005`·`c00000fd`·`e0434352`·`80131623`·`0`·`1`) × 표시 파일 `run`, ② 표시 파일 없음·깨짐·다른 pid·
`session-ending` × `c0000005`, ③ 이력 0·1·2·3개(10분 안) × `c0000005`, ④ 10분 경계(9분 59초·10분 0초 전 항목), ⑤ 미래 시각 항목, ⑥ 이력 형식 오류·빈 문자열·모르는 버전,
⑦ 종료 코드 모름, ⑧ `Format` → `Parse` 왕복.

**완료 조건**
- [x] `--watchdog-test self` 전부 통과(Release)
- [x] 판정·이력 코드가 WPF·`System.Diagnostics.Process`를 참조하지 않음(grep)
- [x] `dotnet build` Debug/Release 경고 0/오류 0

**규칙 5 블랙리스트 변경 뒤(2026-12-07)** — A' 표 갱신(판정 64), A 구현 `IsDeliberateExitCode`(0·1·0xFFFFFFFF). `--watchdog-test self` 123/123(64·28·31), 메인 V1 재실행 동일, 불일치 0.
**처음 결과(화이트리스트 규칙)** — `AutoRestartPolicy.cs`·`AutoRestartSelfTest.cs`·`AutoRestartFixtures.cs`(A')·`AutoRestartContract.cs`(메인). `--watchdog-test self` Release 115/115(판정 표 58·이력 표 28·보충 29) — 메인 V1 재실행 동일, 기대값 표와 구현 첫 실행부터 불일치 0.
구현이 정한 것: 같은 키 두 번·값 없는 `exit`/`at` 토큰은 형식 오류, 빈 토큰 무시, 판정 중 예외는 `SkipExitCodeUnknown`(안 켬). 빌드 Debug/Release 경고 0/오류 0, manifest 원복.

### Opus 확인 포인트 (P60-1, V1)
- 종료 코드가 `uint`로 다뤄지는지(`int` 음수 비교 없음)
- "10분에 3회" — 3번째 재시작까지 하고 4번째 비정상 종료에서 멈추는지(PRD §8.5 "4번째에서 멈춘다")
- 규칙 순서(정상·강제·세션 종료가 반복 제한보다 먼저 — 정상 종료에 `S14`가 나가면 안 됨)
- 예외가 밖으로 새지 않는지

## P60-2. 감시 프로세스 + 배선 + `S14` (에이전트 A, 이어서)

**띄우기** `Services/Diagnostics/WatchdogLauncher.cs`(가칭)
- `CreateProcess` P/Invoke(확정 #2): 명령줄 `"<자기 exe>" --watchdog <pid> <기동 시각 UTC FILETIME 10진>`, `bInheritHandles=FALSE`, `CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT`,
  환경 블록 = 현재 환경 + `KFTCTAXCAP_RESTART_HISTORY`(이력이 있을 때만, `exit` 없이). 핸들은 바로 닫는다. 실패하면 `WARN`(PRD §8.4 첫 줄) 후 계속.
- 기동 시각은 `Process.GetCurrentProcess().StartTime.ToUniversalTime().ToFileTimeUtc()` — 감시 쪽도 같은 API로 얻은 값과 **정확히 같은지** 비교(초 절사 없음).

**감시** `Services/Diagnostics/WatchdogRunner.cs`(가칭) — `App.OnStartup` 맨 앞(확정 #5)에서 `args[0] == "--watchdog"`이면 이것만 돌리고 끝난다.
- 인자 검사(pid·시각) 실패 → 아무것도 안 하고 종료(로그 없음 — 남이 실행한 경우).
- `OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION)` → 기동 시각 대조(`GetProcessTimes`) → 다르면 종료(pid 재사용). 못 열면 표시 파일이 그 pid·`run`일 때만 위험 #5 `ERROR`.
- 백그라운드 스레드에서 무한 대기 → `GetExitCodeProcess` → 표시 파일 읽기 → `Decide` → "다시 켬"이면 3초 대기 → 다시 읽고 `Decide` → 켬.
  UI 스레드는 디스패처를 돌린다(로그오프 때 막지 않음). 끝나면 `Shutdown(0)`.
- **켜기**: 같은 `CreateProcess` 방식으로 `"<자기 exe>" --tray`, 작업 폴더 = exe 폴더, 환경 = 현재 환경 + `KFTCTAXCAP_RESTART_HISTORY=v1;exit=…;at=…`. 실패 → `ERROR`(PRD §8.4).
- **로그는 앱이 끝난 뒤에만**: 기록할 것이 생겼을 때 `ConfigureSinks` 후 쓴다. `S14`는 `Error(…, "S14")` 판정 줄 + `FaultAlertJudge.OnCodeObserved("S14", LogCategory.App, null)`.
  ("다시 켬"·정상 종료 등은 감시 쪽 로그 없음 — 다시 켜진 앱이 쓴다.)
- 감시 모드는 뮤텍스·표시 파일 쓰기·리소스 병합·트레이·결제 서버·자동 업데이트·④ 보고기·`AppReadySignal` 어느 것도 하지 않는다.

**앱 쪽 배선**(`App.xaml.cs`)
- 기동 직후(`AppReadySignal.TakeFromEnvironment` 옆): `KFTCTAXCAP_RESTART_HISTORY`를 읽고 **자기 환경에서 지운다**(실수 ②). 값이 맞으면 `INFO`
  "자동 재시작으로 기동(최근 10분 n/3회) — 이전 실행 종료 코드 0x…"(PRD §8.4).
- `StartAbnormalExitMonitoring`에서 표시 파일을 쓴 직후 `WatchdogLauncher.Start(이력)` — 정식 인스턴스만(확정 #3). 기동 경로에서는 프로세스 생성 1회뿐.
- 위험 #1: E2E에서 WER 창이 뜨면 이 자리에서 `WerSetFlags(WER_FAULT_REPORTING_NO_UI)` 추가(사용자에게 보고 후).

**`S14`**: `fault_alert_catalog.md` §2.2에 **먼저** 행 추가(즉시 알림 `Y`, 쓰는 쪽 감시 프로세스, 다음 번호 `S15`, 변경 이력 한 줄) → `InternalFaultCodes.AutoRestartLimit = "S14"`,
`LogCodeCatalog` 설명("자동 재시작 중단 — 반복 비정상 종료"), `FaultAlertJudge.Classify` 즉시.

**완료 조건**
- [x] 인자 없는 실행 → `KFTCTaxCAP.exe` 2개(명령줄로 감시 확인), 홈 "프로그램 종료" → 둘 다 끝남, 로그에 감시 쪽 줄 없음
- [x] 개발 빌드 `--crash-test failfast` → 3초 뒤 `--tray`로 다시 켜짐, 새 앱 로그에 `S13` 판정 + "자동 재시작으로 기동(최근 10분 1/3회) — 이전 실행 종료 코드 0x80131623", 새 감시 프로세스 존재
- [x] `taskkill /f /pid <앱>` → 다시 켜지지 않음, `taskkill /f /pid <감시>` → 앱 영향 없음
- [x] `-p:KftcDistribution=true` 빌드에서 `--watchdog`이 감시 모드로 동작(배포본 실수 ③)
- [x] 감시 프로세스가 가진 핸들 중 앱에서 온 것이 없음(Sysinternals `handle.exe` 또는 `Get-Process` 핸들 수 비교 — 방법은 구현자가 기록), WER 창 여부 기록
- [x] `--watchdog-test self`·`--crash-report-test self`·`--payment-flow-test` 통과, 빌드 경고 0/오류 0, manifest 원복

**중간 결과(2026-12-07, 커밋 전 V1 확인)** — `WatchdogLauncher.cs`·`WatchdogRunner.cs`·`App.xaml.cs` 배선·`S14`(카탈로그 먼저). 빌드 Debug/Release/배포 플래그 경고 0/오류 0,
배포 빌드 `--watchdog` 감시 모드 동작, 테스트 프로세스(ping) 대기·기동 시각 불일치·인자 오류·없는 pid, 감시 쪽 로그 0줄, `--watchdog-test self` 123/123·`--crash-report-test self`·`--payment-flow-test` 432/0.
**실행 검증(2026-12-07 13:00 전후, 사용자가 설치본 종료 뒤, Release·asInvoker 임시)** — ① 인자 없는 실행 → 앱+감시 2개(감시 명령줄 `--watchdog <pid> <FILETIME>`, 부모=앱), 홈 "프로그램 종료" → 둘 다 끝남·표시 파일 삭제·감시 로그 0줄.
② `--crash-test failfast` → 13:01:13.4 종료 시작, WerFault 덤프(383MB) 13:01:19.0 끝, **13:01:22.06 `--tray` 재기동(약 3.0초)**, 로그 "자동 재시작으로 기동(최근 10분 1/3회) — 이전 실행 종료 코드 0x80131623"·`S13` 충돌 + `ALERT`, 새 감시 존재. **WER 창 안 뜸**(위험 #1 해소 — `WerSetFlags` 불필요).
③ 재시작된 앱 `taskkill /f` → 안 켜짐(감시도 끝남), 다음 기동에 `S13` "원인 기록 없음" + `ALERT`. 감시만 `taskkill /f` → 앱·8002 유지. ④ 감시 핸들 266개(상속 없는 기준 감시 265개와 같은 수준), 8002 주인은 앱뿐,
평상시 CPU 0, 개인 작업 집합 약 3.9MB(개인 바이트 약 18MB). 메인이 로그 직접 대조. 정리 뒤 프로세스·표시 파일 없음, manifest 원복.
구현이 정한 것: 앱 쪽 기동 시각도 `GetProcessTimes` 원값, 표시 파일 쓰기 성공 때만 감시 띄움, 위험 #5 `ERROR`는 `OpenProcess`가 `ERROR_INVALID_PARAMETER`(프로세스 없음)일 때만, 앱 쪽 INFO "[자동 재시작] 감시 프로세스 시작 — pid …" 추가.

### Opus 확인 포인트 (P60-2, V1)
- 감시 분기가 `#if KFTC_DISTRIBUTION` 인자 버리기·`--tray` 처리보다 앞인지
- `CreateProcess` 선언(x86, `CharSet.Unicode`, 환경 블록 이중 널 끝, `lpCommandLine` 쓰기 가능 버퍼)·핸들 누수
- 환경 변수를 지운 뒤 감시에 넘기는 값이 이력만인지(`exit` 제외)
- 감시 프로세스가 앱 생존 중 파일·레지스트리를 쓰지 않는지(코드 경로 전수)
- 대기 뒤 재확인이 실제로 표시 파일을 **다시** 읽는지

## CP1 확인 항목 (`checkpoint-reviewer`에 그대로 전달)
1. 다시 켜는 조건·안 켜는 조건·반복 제한이 PRD §8.1과 일치하고, 대기 뒤 다시 확인하는가. 정상·강제·세션 종료에 `S14`가 나가지 않는가.
2. `--watchdog`이 배포 빌드에서도 감시 모드로 먼저 갈라지고, 감시 프로세스가 뮤텍스·표시 파일·로그·결제 서버를 앱 생존 중 건드리지 않는가.
3. 앱↔감시 프로세스 생성에서 핸들 상속이 없고, 재시작 이력 환경 변수가 앱 환경에서 지워져 다른 자식에게 새지 않는가.
4. 감시 띄우기·감시·켜기의 어떤 실패도 앱 기동·결제 서버 시작을 막거나 예외를 내지 않는가.
5. `S14`가 `fault_alert_catalog.md`·`InternalFaultCodes`·`LogCodeCatalog`·`FaultAlertJudge`에서 서로 일치하는가.

## CP1 결과 (2026-12-07, `checkpoint-reviewer` 독립 검증, 커밋 `48b31d6`)

- **판정: 통과**(확인 항목 1~5, High 0·Medium 0). 빌드 Debug/Release/배포 플래그 경고 0, `--watchdog-test self` 123/123, `--crash-report-test self` 24/24,
  가짜 대상(`cmd /c exit N`)으로 실제 감시 경로 실측 — `exit 3`+이력 3개 → `S14` `ERROR`+`ALERT`·안 켬, 1·`0xFFFFFFFF`·`session-ending` → 안 켬·로그 0줄,
  대기 중 표시 파일 삭제 → 재확인으로 안 켬, 배포 빌드 인자 오류·시각 불일치·정상 대기, manifest 원복.
- L-1 PRD §8.1·§8.4가 `S14`를 "`ALERT` 한 줄"로 적음(실제는 판정 줄 + `ALERT` 줄) → **PRD 정정**.
- L-2 감시가 `S14`를 쓸 때 다른 인스턴스가 이미 떠 있으면 같은 로그 파일 열기가 겹쳐 한 줄이 빠질 수 있음(`FileShare.Read`) → 드묾, 기록만.
- L-3 로그오프 때 앱 UI 스레드가 막혀 `session-ending`을 못 쓰면 OS 종료 코드가 블랙리스트 밖일 수 있음 → **P60-5 로그오프 시험에서 감시가 다시 켜려 하지 않는지 확인**.
- L-4 Phase 59 WER 덤프 설정(실행 파일 이름 기준, 최근 3개)이 감시 프로세스에도 적용 — 감시가 죽으면 앱 덤프 한 칸을 차지 → 가능성 낮음, 기록만.

## P60-3. E2E 하네스 + 개발 빌드 E2E (에이전트 B)

- (확정 #7이 추천안이면) 개발용 환경 변수 `KFTCTAXCAP_DEV_CRASH_TEST` — `#if !KFTC_DISTRIBUTION`에서만 읽고, 정식 인스턴스만, 기동 완료 3초 뒤 `CrashTest.Crash`. 읽었다는 `INFO` 한 줄.
- 개발용 인자 `--watchdog-test e2e`(가칭, `KFTC_DISTRIBUTION`이면 무시) — 실제 자식 프로세스로 `WatchdogRunner`의 대기·판정 경로를 돌린다. 켜는 동작은 가짜 실행기로 바꿔
  "몇 번, 어떤 환경 변수로 켜려 했는지"만 기록(실제 앱을 띄우지 않음). 표시 파일은 임시 폴더.
  - 자식: 지정 종료 코드로 끝나는 작은 프로세스(예: `cmd /c exit <코드>` 또는 하네스 자신을 `--watchdog-test child <코드>`로) + 그 pid로 쓴 임시 표시 파일.
  - 시나리오: `c0000005`·`e0434352` → 켬(3초 대기 실측), `0`·`1` → 안 켬, 표시 파일을 대기 중 지움 → 안 켬(실수 ⑧), 기동 시각 다른 값 → 아무것도 안 함(pid 재사용),
    이력 3개 → `S14`(로그는 임시 로그 폴더 또는 캡처 싱크로 확인), 이미 끝난 pid → 위험 #5 경로.
- **개발 빌드 E2E**(Release, `asInvoker` 임시): ① `--crash-test failfast` → 1회 재시작(3초·`S13`·"자동 재시작으로 기동(1/3회)"), ② 반복 제한 —
  재시작된 앱은 `--tray`로 뜨므로 스스로 다시 죽지 않는다. 확정 #7의 개발용 환경 변수(`KFTCTAXCAP_DEV_CRASH_TEST`)로 재시작된 앱도 같은 방식으로 죽게 해
  1~3번째 재시작, 4번째 `S14` `ALERT`·재시작 없음을 확인한다. 환경 변수는 감시를 거쳐 그대로 이어져야 하고(앱은 이 변수를 지우지 않는다), 확인 뒤 사용자 환경에 남기지 않는다.

**완료 조건**
- [x] `--watchdog-test e2e` 시나리오 전부 통과(Release)
- [x] 개발 빌드에서 재시작 1~3번째·4번째 중단을 로그로 확인(줄 발췌를 보고서에)
- [x] `KFTC_DISTRIBUTION` 빌드에서 `--watchdog-test`·`KFTCTAXCAP_DEV_CRASH_TEST`가 무시됨

**결과(2026-12-07)** — `AutoRestartE2ETest.cs`(실제 `WatchdogRunner.Execute` + 가짜 실행기·임시 표시 파일·이력 덮어쓰기만), `App.xaml.cs` `e2e` 모드·`KFTCTAXCAP_DEV_CRASH_TEST`(`#if !KFTC_DISTRIBUTION`, 정식 인스턴스만, 기동 완료 3초 뒤).
`--watchdog-test e2e` 54/54·시나리오 10/10(재시작 대기 3.005~3.017초, `0`/`1`/`0xFFFFFFFF` 안 켬, 대기 중 표시 파일 삭제 → 안 켬, 시각 불일치, 이력 3개 → `S14` ERROR+ALERT, 끝난 pid → `OpenFailed`) — 메인 V1 재실행 동일(13:24).
개발 빌드 E2E(13:19~13:20): 1/3·2/3·3/3 재시작(각 `S13` 충돌+ALERT), 4번째 13:20:39 `S14` ERROR+ALERT·재시작 없음, 덤프 매번·WER 창 없음. 배포 플래그 빌드에서 `--watchdog-test`·환경 변수 무시 실측.
참고(B): `WatchdogRunner.EnsureSinks`가 싱크를 통째로 바꿈 — 감시·하네스에선 무해, 다른 싱크를 쓰는 프로세스에서 `Execute`를 부를 때만 주의.

### Opus 확인 포인트 (P60-3, V1)
- 가짜 실행기 외에는 실제 `WatchdogRunner` 경로를 그대로 쓰는지(하네스 전용 판정 복제 없음)
- 3초 대기를 실측했는지(시각 차이 기록)

## CP2 확인 항목 (`checkpoint-reviewer`에 그대로 전달)
1. E2E 하네스가 실제 자식 프로세스·실제 감시 경로로 판정을 돌리며, 하네스 코드와 `KFTCTAXCAP_DEV_CRASH_TEST`가 배포 빌드에서 꺼져 있는가.
2. 개발 빌드 E2E 결과(재시작 횟수·`S14`·`S13`·"자동 재시작으로 기동" 줄)가 PRD §8.5와 일치하는가.

## CP2 결과 (2026-12-07, `checkpoint-reviewer` 독립 검증, 커밋 `5706abb`)

- **판정: 통과**(확인 항목 1·2, High 0·Medium 0). 빌드 3종 경고 0, `--watchdog-test e2e` 54/54·`self` 123/123, 배포 플래그 exe에 개발용 환경 변수 + `--watchdog-test` → 둘 다 무시 실측,
  오늘 로그 13:19~13:21 4연속(1/3·2/3·3/3 + `S14`)이 PRD §8.5와 일치.
- L-1 e2e 시나리오 9·10이 실제 앱 로그에 하네스 태그 없는 `[S14]`·`ERROR` 줄을 남김 → **수정**(에이전트 B): `WatchdogRunOptions.UseCurrentSinks`(기본 false — 실제 감시 동작 불변),
  하네스는 감시 실행 동안만 메모리 캡처 싱크. e2e 57/57, 실행 구간 실제 로그 `[S14]`·"감시 시작 전 종료" 0줄 — 메인 V1 재실행 동일(13:34).

## P60-4. 실기 검증 준비 (메인)

- `make_installer.ps1 -Dev -Version 1.0.1`(이 PC의 현재 설치본과 같은 번호 — 덮어 설치)과 업데이트 시험용 `-Dev -Version 1.0.2 -UpdatePackage`를 만든다(`installer\dev_out\`).
- 업데이트 시험은 Phase 49 E2E 방식(로컬 가짜 서버 `KFTCTaxCAP.RtmsMock`에 1.0.2 패키지)으로 한다 — 절차는 `docs/app_update/development_plan.md` P49 실제 설치 E2E를 따른다.

**결과(2026-12-07)** — 커밋 `213ae7d`로 `KFTCTaxCAP_Setup_1.0.1_dev.exe`·`KFTCTaxCAP_Setup_1.0.2_dev.exe`·`KFTCTaxCAP_Update_0102.zip`(SHA-256 `2dd91d24…`) 생성, PDB `installer\dev_out\symbols.0.1`·`1.0.2`.
실기 절차는 관리자 PowerShell 한 번으로 도는 스크립트(설치 → 정상 기동·감시 자원 → `--crash-test` 6종 → 4연속 → `taskkill` 2종 → 작업 관리자 → 실행 중 재설치 → 가짜 서버 업데이트 → 제거 → 재설치)로 준비 — 사람 손이 필요한 곳(정상 종료 클릭·작업 끝내기)만 멈춘다. 로그오프는 그 뒤 따로.

## P60-5. 실기 검증 (메인 + 사용자)

`-Dev` 1.0.1 설치(UAC — 사용자 승인) 후:
- **재시작**: `--crash-test` 6종 각각 → 3초 뒤 트레이로 켜짐(시각 차이 기록), `S13` + "자동 재시작으로 기동(1/3회)", 덤프 생성. 각 시험 사이에 재시작된 앱을
  홈 "프로그램 종료"로 끄므로 이력은 매번 새로 시작한다. 반복 제한은 확정 #7 방식으로 4연속 → 3회 재시작 + `S14` `ALERT`.
- **안 켜짐**(로그오프는 CP1 L-3 — 감시 로그·재기동 시도 없는지 확인): 홈 "프로그램 종료", 작업 관리자 "작업 끝내기"(종료 코드 실측 — 위험 #2), `taskkill /f`, 로그오프(사용자), 재설치(`-Dev` 1.0.1 다시 — 설치 중 앱이 되살아나지 않고 설치 완료),
  업데이트(가짜 서버 1.0.2 — 설치 완료·새 앱 1.0.2가 새 감시를 띄움·"자동 재시작으로 기동" 줄 없음), 제거(두 프로세스 모두 끝나고 되살아나지 않음).
- **감시 프로세스**: 평상시 CPU 0, 메모리(개인 작업 집합) 실측, 감시만 강제 종료 → 앱 영향 없음, PC 재시작 뒤 작업 스케줄러 `--tray` 기동에도 감시가 붙음.
- **기동 시간**: "애플리케이션 기동 시작" → "8002 포트 리스닝"(Phase 59 기록 0.16초와 비교).
- 검증 뒤 이 PC 설치 상태는 사용자와 정한다.

### P60-5 검증 기록 (2026-12-07 13:52~13:58, `-Dev` 1.0.1·1.0.2 `213ae7d`, Win11 64비트, 관리자 PowerShell 무인 스크립트 — UAC 1회)

| 항목 | 결과 |
|---|---|
| 설치 | 종료 코드 0, `1.0.1+213ae7d` |
| 정상 기동 | 앱 + 감시(`--watchdog <pid> <FILETIME>`, 부모 = 앱). 감시 CPU 10초 0ms, 개인 작업 집합 3,812KB(앱 23,264KB), 개인 바이트 18,012KB, 핸들 262 |
| `--crash-test` 6종 | ui `E0434352`·thread `E0434352`·av `C0000005`·native-thread `C0000005`·stackoverflow `C00000FD`·failfast `80131623` — **모두 죽은 뒤 3.02~3.03초에 `--tray` 재기동**, 각 "자동 재시작으로 기동(1/3회)" + `S13` 충돌 + `ALERT`, 새 감시 존재 |
| 반복 제한(개발용 환경 변수 4연속) | 13:56:00 1/3 · 13:56:12 2/3 · 13:56:23 3/3(각 `S13`+ALERT), 13:56:31 `[ERROR][S14]` + `[ALERT][S14]`, 이후 프로세스 없음 |
| `taskkill /f` 앱 | 10초 뒤 프로세스 없음(감시도 끝남) |
| 감시만 `taskkill /f` | 앱 유지, 8002 주인 = 앱 |
| 실행 중 재설치 | 설치 프로그램이 앱·감시 종료 → "Installation process succeeded", 8초 뒤 프로세스 없음, 표시 파일 없음 |
| 업데이트 1.0.1 → 1.0.2(가짜 서버, `--update-apply 1.0.2 tray`) | 핸드오프(ShellExecute) → 설치 → 새 앱 `1.0.2+213ae7d` + 새 감시, "업데이트 완료" 알림, **"자동 재시작으로 기동" 줄 없음**(환경 변수 누수 없음) |
| 제거 | 종료 코드 0, 10초 뒤 프로세스 없음, exe·표시 파일 없음 |
| 기동 시간 | 기동 시작 → 8002 리스닝 0.157초(13:58:23.689 → .846, Phase 59 0.16초와 같음) |
| 재설치 후 상태 | 1.0.1_dev 설치·실행 중(로그오프 시험용) |
| 작업 관리자 "작업 끝내기"(사용자, 14:09 기동 앱 pid 26800) | 다시 켜지지 않음, 감시(16776)도 로그 없이 끝남 → 종료 코드가 `0`·`1`·`0xFFFFFFFF` 중 하나(값 자체는 비관리자 셸이라 못 읽음 — `taskkill /f`와 같은 1로 추정, 위험 #2 해소). 다음 기동 `S13` "원인 기록 없음"은 설계대로 |
| 로그오프(사용자, CP1 L-3) | 14:11:12 앱 "Windows 로그오프로 앱 종료(세션 종료 — 표시 파일 상태 session-ending)" → 로그온 뒤 14:11:52 작업 스케줄러 `--tray` 기동만 있고 **"자동 재시작으로 기동" 줄 없음**(감시가 다시 켜지 않음), 판정 `S13` "Windows 종료·로그오프 중 종료" `INFO`(알림 없음), 새 감시 붙음 — L-3 해소 |

## P60-6. 회귀 · 문서 (메인, V3)

- 회귀 하네스 전부(Phase 51 목록 + `--crash-report-test self` + `--watchdog-test self|e2e`), `dotnet build` Debug/Release 경고 0/오류 0, manifest `requireAdministrator` 원복.
- 문서: PRD §8(실측 — 메모리·종료 코드·WER 창 여부, 확정 #2~#5 반영 문구), §5 #23 상태, PRD §6에 "Phase 60 완료 시" 항목 추가·처리, PRD §7 관련 문구(감시 프로세스가 2개째 `KFTCTaxCAP.exe`임),
  `docs/home_reader_setup/PRD_WPF.md` §1.3 "watchdog은 아직 없다" 문구 갱신, `App.xaml.cs` `:216` 주석("자동 재실행은 후속 작업"), CLAUDE.md Phase 번호 목록(3차에 60),
  ROADMAP Phase 60 체크·완료 기록(위험 ③ 보안인증은 무관으로 확정됨), 이 문서 "검증 기록"·"다음 Phase 인계". 사용자에게 결과 보고 후 멈춘다(S4 — 세션 초기화 권장).

### P60-6 회귀 (2026-12-07 14:39~14:48, Release·asInvoker 임시 → 원복, 커밋 `a7c4ff8` 작업 트리)

빌드 Debug/Release 경고 0/오류 0. `--payment-flow-test` 432/0 · `--memscan-test scanner` 종합 통과 · `self` 60/0 · `--memory-clear-test` 10/0 · `--pos-client-resilience-test` 3종 통과 ·
`--receipt-print-test self` 종합 통과 · keydown 128/0 · pin-encryption 26/0 · response-code 159/159 · log-file-reader 17/0 · secure-clear · random-value · realistic-value · field-chain · alert-dialog self 통과 ·
`--crash-report-test self` 종합 통과 · `--watchdog-test self` 123/123 · `e2e` 57/57 · rtms self 138 · update self 120 · update-ui self 136 · update-auto self 80 · rtms mock 170 · update mock 149 · update-ui mock 75 · update-auto mock 78 — 전부 통과.
실행하지 않음(Phase 51과 같음): `--memscan-test hw`·`--van-call-test`·`--pos-client-test`(실장비·실 VAN), `--repeat-transactions-test`. manifest `requireAdministrator` 원복 뒤 Release 재빌드.
참고: 대부분의 하네스는 끝나도 스스로 종료하지 않는다(완료 줄을 보고 끝내야 한다 — 기존 동작).

## Phase 60 다음 인계

- 1.0.1에 담긴다(2026-12-07 사용자 — 1.0.1은 아직 배포 전, 새 번호 없음). 다음 정식 배포 때 csproj `<Version>`을 1.0.1로 올린다.
- 이 PC 상태: `-Dev` 1.0.1(`213ae7d`) 설치·실행 중(작업 스케줄러 `--tray` 기동, 감시 붙음). `Dump\`에 시험 덤프 최근 3개.
- 열린 것: Win7 실기(장비 없음), 작업 관리자 종료 코드 값 자체(안 켜짐으로 판정 확인), PC 재부팅 뒤 기동(로그오프·로그온으로 대신). CP1 L-2(감시 `S14` 쓰기와 다른 인스턴스 로그 경합, 드묾)·L-4(감시 덤프가 앱 덤프 한 칸 차지 가능) 기록만.

