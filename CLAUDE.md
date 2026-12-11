# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 프로젝트 개요

기존 MFC(Win32)로 개발된 `KFTCOneCAP` 가맹점 결제 단말 관리 프로그램의 **홈 화면**과 **리더기 설정 화면**을 C# WPF로 동일한 UI/UX와 비즈니스 로직으로 재구현하는 프로젝트. 1차 범위는 이 두 화면이며, 나머지 화면(가맹점 설정, 결제, 전표 설정 등)은 범위 밖이다.

**프로그램/프로젝트명은 `KFTCTaxCAP`**(2026-10-02 변경 — 이전 `KFTCOneCAP.Wpf`/저장소 `KFTCTAXGIROCAP`). 네임스페이스·어셈블리·레지스트리(`HKCU\Software\KFTC_VAN\KFTCTaxCAP\`)가 모두 이 이름이다. DB 폴더는 계정과 무관한 고정 경로 `C:\KFTC_PosAgent\KFTCTaxData\`다(2026-11-10 변경 — 이전 `%LOCALAPPDATA%\KFTCTaxCAP\`, 기존 DB는 첫 기동 때 한 번 복사). 문서에 남은 `KFTCOneCAP`은 원본 MFC 앱이나 SPEC 원문 인용, 과거 기록을 가리킨다. 보안인증 식별번호(POS 식별번호 겸 902614 #43 프로그램 식별자)는 `KFTC-IG-ICC0CN01`.

**현재 상태: 1차 범위(홈 화면 + 리더기 설정 화면 UX/UI 재구현, Phase 0~6) 완료.** 1차 범위 문서는 `docs/home_reader_setup/`(PRD_WPF.md, ROADMAP.md, screenshots/)에 모아 관리한다.

**2차 범위(결제 중계 기능, Phase 7~, 준비 단계): `docs/payment_relay/PRD.md`가 요구사항 정본.** 소켓 서버(`localhost:8002`)로 POS 결제 요청을 받아 `ReaderSerial.dll`로 카드를 리딩하고 `KFTC_GIRO.dll`(`FNAISCRDVAN`)로 VAN 서버에 결제를 요청하는 기능을 **같은 `KFTCTaxCAP` 앱에 통합**한다(별도 실행 파일 아님). Phase 진행은 `docs/payment_relay/ROADMAP.md`에 Phase 7부터 이어서 기록한다.

## 빌드 / 실행

- 타겟 프레임워크: **`net48` (.NET Framework 4.8)** — Windows 7(SP1) 지원 요구사항 때문. .NET 6/8 등 최신 .NET(Core 계열)은 Windows 7에서 실행 자체가 불가하므로 사용 금지. 상세: `docs/home_reader_setup/PRD_WPF.md` 1.4장.
- 솔루션: `KFTCTaxCAP.sln` (루트) → 프로젝트: `src/KFTCTaxCAP/KFTCTaxCAP.csproj`
- 빌드: `dotnet build` (루트에서 실행)
- 실행: `dotnet run --project src/KFTCTaxCAP/KFTCTaxCAP.csproj`
- MVVM: `CommunityToolkit.Mvvm` 사용 (소스 제너레이터 기반 `[ObservableProperty]`/`[RelayCommand]`, .NET Framework 4.6.2+ 호환 확인됨). **1차 범위(Phase 0~6)는 패키지만 넣고 실제로는 코드비하인드로 구현됐다** — Phase 7(`docs/payment_relay/ROADMAP.md`)에서 두 화면을 ViewModel 기반으로 전환하며, **그 이후 모든 화면 작업은 MVVM으로 한다**(새 화면을 코드비하인드로 만들지 않는다). 단 트레이 아이콘·DWM 타이틀바처럼 창 핸들/OS에 직접 묶인 코드는 코드비하인드에 남긴다.
- **Windows 10 1809+ 전용 API(DWM 이머시브 타이틀바 등) 사용 시 반드시 OS 버전 체크 후 조건부 적용** — Win7에서 no-op 처리 필요 (원본 MFC 앱도 동일 패턴).

## 반드시 먼저 읽을 문서

- **`docs/home_reader_setup/PRD_WPF.md`** — 요구사항 정의서. 색상/폰트/레이아웃 수치, 화면별 상세 동작(버튼 로직, 토글, AOP 제약, 레지스트리 매핑)의 단일 진실 공급원(source of truth). 구현 중 애매한 부분이 있으면 추측하지 말고 이 문서를 먼저 확인한다.
- **`docs/home_reader_setup/ROADMAP.md`** — 1차 범위 개발 계획(Phase 0~6, 완료). 반드시 순서를 따르고, 각 Phase의 "완료 기준"(빌드+실행+스크린샷 대조)을 통과한 뒤에만 다음 Phase로 넘어간다. PRD와 실제 구현이 어긋나면 코드보다 먼저 PRD를 갱신한다.
- **`docs/home_reader_setup/screenshots/home_screen.png`, `docs/home_reader_setup/screenshots/reader_setup.png`** — 원본 MFC 앱을 실행해 캡처한 실측 화면. 텍스트/색상/레이아웃을 소스 코드 리터럴보다 우선하는 근거로 삼는다(빌드된 실행 파일과 소스가 일부 어긋나는 것이 이미 확인됨 — PRD 6장 미확정 사항 #7 참고).
- **`docs/payment_relay/PRD.md`** — 2차 범위(결제 중계 기능) 요구사항 정본. `KFTC_GIRO.dll`(VAN 연동)은 별도 SPEC 문서가 없어 이 PRD의 §2.3이 유일한 계약 정보다 — 임의로 필드를 추측하지 않는다.

**2차 범위는 `docs/payment_relay/` 한 폴더에 3단 문서 구성(PRD → ROADMAP → 실행계획서)으로 모아 관리한다**: `PRD.md`(무엇을) → `ROADMAP.md`(어떤 순서로 — Phase 7~18 + 계층 구조 설계 원칙) → `development_plan.md`(Task 단위 작업 지시/완료 조건, 각 Phase 착수 직전 작성). 같은 폴더에 `dll/`(KFTC_GIRO.dll)과 `images/`(결제 알림창 자산)도 있다. 코드 작성은 해당 Phase의 실행계획서가 준비된 뒤에 시작한다.

**3차 범위(운영 기능, Phase 22~): `docs/operations/PRD.md`가 요구사항 정본.** 애초 세 기능을 한 문서에 §1~§3으로 묶어 관리했다 — ① 로그 출력(일자별 파일 + 90일 정리 + 장래 장애정보 서버 전송 대비 구조), ② 가맹점 설정 화면(옵션 6개, 홈 화면 "가맹점 설정" 카드에 연결), ③ 리더기 키다운로드(리더기 설정 화면의 기존 버튼에 동작 구현). 이후 §4(카드정보 메모리 클리어, Phase 25)가 추가됐고, **§1.8~§1.12(Phase 27)가 §1의 로그 부분을 정정·확장**했다 — 로그 조각 확보 방식을 메모리 링버퍼에서 파일 슬라이스로 전환하고, 패턴 기반 마스킹을 제거했으며(위치 기반 마스킹 한 계층만 유지), 로그 code 슬롯 체계를 정비하고(`S`계열 신설, `E42`/`E43` 신설) 장애 알림 판정 로직 + `ALERT` 로그 레벨까지 구현했다(서버 전송 자체는 Phase 28). 분량이 크지 않고 공통 전제(레지스트리 루트·계층 규칙·보안 원칙·화면 경합)를 공유해 폴더를 나누지 않았다. 문서 구성은 2차와 같은 3단(`PRD.md` → `ROADMAP.md` → `development_plan.md`)이며, 여기에 **`fault_alert_catalog.md`**(장애 알림 대상 코드와 조건값의 정본)가 더해진다 — Phase 문서가 아니라 **운영하며 계속 갱신되는 대장**이라 따로 뒀다(2026-09-10). 알림 대상을 늘리거나 임계값을 바꿀 때는 그 문서를 먼저 고치고 설정·코드에 반영한다.

**4차 범위(국세 납부확인증 영수증 출력, Phase 33~): `docs/receipt_print/PRD.md`가 요구사항 정본.** 결제창에서
보낸 902614가 승인(`#7=000`)되면 가맹점 설정의 전표 인쇄 사용(`PRINTER_CHECK`)에 따라 Epson 호환 80mm 프린터에
시리얼 COM + ESC/POS로 납부확인증을 출력하고, 직전거래 전표출력 버튼으로 재출력한다. 영수증 값은 결제창 세 탭의
응답값에서 모은다(원캡 중계 경로는 상태를 갖지 않는다). 문서는 같은 3단 구성 + **`escpos_reference.md`**(쓰는
ESC/POS 명령과 실기 확인 기록 — 여기 없는 명령은 코드에 넣지 않는다). 카드번호 줄은 800000 `#14` 마스킹 카드번호(AN19,
20260930 SPEC 개정)에서 온다. 제목은 `종합소득세 납부확인증` 고정(종합소득세 전용). Phase 33~37 전부 완료(2026-10-01) — 4차 범위 종료. 결제창·VAN 스텁은 "테스트" 표시가 붙은 현실적인 값을 쓴다(Phase 37).

**5차 범위(알림창 UI/UX 개선, Phase 38~): `docs/alert_dialog/PRD.md`가 요구사항 정본.** WPF 기본
`MessageBox.Show`를 원본 MFC `CModernMessageBox` 기반의 커스텀 알림창(Info/Warning/Error/Success/Question)으로
바꾸고, 디자인 개선안을 함께 반영한다(원본 기반 + 개선, 2026-10-01 사용자 확정). 결제 알림창(`PaymentNoticeWindow`)과
KioskSim은 범위 밖. 원본 캡처는 `docs/alert_dialog/screenshots/`(캡처가 소스 수치보다 우선). 문서는 같은 3단 구성.
이 범위부터 **구현 위임 모델을 Task 성격으로 고른다**(디자인 판단 Opus / 명세 완결 로직 Sonnet / 기계적 치환 Haiku —
`development_plan.md` Task 표에 근거 기록), 메인 세션은 Opus. Phase 38(알림창 컴포넌트)·39(기존 호출부 교체 — 앱 내
`MessageBox.Show` 0건, 세 ViewModel `AlertRequested(AlertMessage)` 통합, 고정 문구 줄 폭 자동 검증) 완료(2026-10-02) — 5차 범위 종료.

**6차 범위(결제 알림창 UI/UX 개선, Phase 41~): `docs/payment_alert_ui/PRD.md`가 요구사항 정본.** 5차에서 제외한
`PaymentNoticeWindow`(카드 요청 IC/MS · 처리 중 · PIN 입력)의 시각 디자인을 현대화한다 — 흰 카드·테두리·그림자 창
윤곽, 문구 위계(제목/주의 색 글자/영문), 처리 중 "카드 → 은행" 흐름 + 원판 테두리 맥박(1.0초 박자), 연파랑 PIN
키패드, 모든 상태 공통 창 크기(576), "공통 요소 고정 + 나머지 넘기기" 상태 전환. 상태 체계·취소 게이팅·ESC 훅·일러스트
자산은 바꾸지 않는다. 문서는 `PRD.md` → `ROADMAP.md`이고, 실행계획서 없이 사용자와 실화면 확인으로 확정해 그 결과를
**PRD §7 표**에 기록했다(§2 제안·§3 유지 항목보다 우선). Phase 41~43 완료(2026-10-12, 실기 E2E 포함) — 6차 범위 종료. Win7 실기는 미확인.

**7차 범위(프로그램 버전 업데이트, Phase 46~): `docs/app_update/PRD.md`가 요구사항 정본.** 홈 화면 "최신 버전 업데이트"
버튼(수동)과 가맹점 설정 자동 업데이트(`AUTO_UPDATE`, 기동 시 결제 서버 시작 전)로 RTMS 서버 API 4종(토큰 발급 → 펌웨어 버전
확인 → 펌웨어 업데이트(다운로드) → 업데이트 완료)을 써서 앱 자신을 업데이트한다. API 근거는 `docs/app_update/api/`의 `POS 로그 전송 API
설계서_v0.23_수정안.xlsx`(서버팀 원본 v0.22 + 정정, 이력 시트)와 서버팀 응답 샘플 `tms api 통신 샘플 (1).txt`(CP949, 서버 수정 반영본).
화면은 기존 토큰·글꼴·버튼을 쓰되 트렌드에 맞게(PRD §5.5 — 업데이트 창은 가맹점 설정 창과 같은 틀, 로딩창은 5·6차 카드 창).
적용 방식은 **서버 zip 안 Inno Setup 설치 파일 1개 → 무인 설치로 exe·dll 전체 교체 → 자동 재실행 → 새 버전이 완료 보고**, 설치
구간 화면은 별도 로딩창 exe(`KFTCTaxCAP.Updater`). 성공·실패는 본문 `respCode`로만 판정하고 `000`이 아니면 재시도 없이 종료(완료 보고만
응답 없음일 때 백그라운드 재전송). 서버 ②③④가 배포되기 전까지는 **로컬 가짜 서버(`KFTCTaxCAP.RtmsMock`)**로 개발한다. 서버
테스트용 스크립트 `scripts/rtms_api_test.{ps1,bat,sh}`. 문서는 `PRD.md` → `ROADMAP.md` → `development_plan.md`.
이 범위부터 **구현 위임도 전부 Opus**(2026-11-02 사용자 확정 — Sonnet·Haiku 미사용)이고, 독립성은 실행계획서 공통 규칙의 검증 구간(V1~V3)과
세션 초기화 구간(S1~S4 — 가짜 서버는 앱 통신 코드를 못 보는 새 에이전트, Phase 경계에서 메인 세션 초기화)으로 확보한다. Phase 46(통신 계층
`Protocol/Rtms/`·`Services/Update/` + 가짜 서버 `src/KFTCTaxCAP.RtmsMock/` + 하네스 `--rtms-test self|mock`) 완료(2026-11-02).
Phase 47(업데이트 적용 엔진 `Services/Update/UpdateEngine` 등 + 로딩창 exe `src/KFTCTaxCAP.Updater/`(기능용, 외부 dll 없음) + 설치 스크립트 vc_redist
건너뛰기 + `make_installer.ps1 -Dev`·`-UpdatePackage`(→ `installer\dev_out\`) + 개발용 인자 `--update-apply latest|x.y.z [tray]`·하네스 `--update-test self|mock`)
완료(2026-11-03, 이 PC 실제 설치 E2E 포함). 로딩창 exe 로그는 `C:\KFTC_PosAgent\KFTCTaxLog\Updater\KFTCUpdater{yyMMdd}.log`(2026-12-07 하위 폴더로 분리. 앱 로그와 같은 이름 규칙·줄 형식 — 2026-11-11, 이전 `updater_YYYYMMDD.log`. 90일 정리 대상, 설치 실패 시 Inno 설치 로그 포함).
Phase 48(수동 업데이트 — 업데이트 창·앱 로딩창·전체 내역 창) 완료(2026-11-04). Phase 49(자동 업데이트 — 기동 시 결제 서버 전 확인(①② 5초, 1초 넘으면 로딩창),
오른쪽 아래 업데이트 결과 알림, 로딩창 exe를 앱 로딩창과 같은 디자인(Pretendard 내장)으로, 새 앱 준비 신호(환경 변수 `KFTCTAXCAP_APP_READY_EVENT`)로 끊김 없는 전환,
업데이트 뒤 홈 맨 앞) 완료(2026-11-04, 실제 설치 E2E). E2E에서 찾은 **업데이트 뒤 결제 포트 8002 미개방 결함**(핸들 상속)은 로딩창 exe ShellExecute 실행 + 결제 소켓
상속 불가로 고쳤다. **열린 위험: Microsoft Defender가 로딩창 exe를 동작 기반으로 탐지할 수 있음**(PRD §9 #12). 실서버(tbiz) ③④ 요청 방식 차이(PRD §10 S12)는 2026-11-05 앱에 반영했다 — ③④ 쿼리 문자열, ④ `term_unique_no`, `reg_no`·`term_no` 테스트 고정값(서버 10자리 제한), 스크립트 실측 ①~④ `000`(S13). 앱으로 하는 실서버 확인은 Phase 50 — 개발 PC 쪽(가짜 서버 실측 맞춤, 깨진 거절 응답에도 ④ 재전송 멈춤(PRD §3.1.1 2-1), 개발용 빌드 원본 덤프 `UPDATE\RTMS_DUMP`, 통신 PC용 `scripts/tbiz_check/`(준비·수집 bat + 절차서 → 결과 zip 하나)) 완료(2026-11-05). **Phase 50 완료(2026-11-10)** — 통신 PC에서 tbiz로 수동·하향·자동 업데이트 끝까지 성공(④ `000`). 실측 반영: ③만 `Accept: multipart/form-data, application/json`(S11), ④ `reg_no`·`term_no` 실제 값 `2208201439`/`010000160000GIRO`(서버 `term_no` 16자리, S6), ④ 미등록 쌍 `323`(S14). 실기 개선: 아래 버튼 여백 `16,2`, 로딩창 exe 설치 진행률(Inno 로그 실시간 읽기) + 경과 시간, 수동 업데이트 완료는 알림창(`UPDATE\PENDING_TRIGGER`)·자동은 카드. 7차 범위 종료(Win7·운영 서버는 확인 불가로 기록).

**8차 범위(리더기 펌웨어 업데이트, Phase 54~58): `docs/reader_update/PRD.md`가 요구사항 정본.** 리더기 설정 화면의 "업데이트" 버튼(리더기 1/2)으로
리더기 펌웨어를 갱신한다 — 앱 업데이트와 같은 경험(업데이트 창 → 확인창 → 진행 카드, 버전 입력·하향 허용, 취소는 내려받기까지만)이고, 펌웨어는 7차와
**같은 RTMS 서버 API ①~④**로 받는다(`model_code` = 리더기 고유번호 앞 3자리, `prog_type_code` = `1100`, 버전 = `1D` 끝 4자리 숫자 — 첫 자리 영문은 `0`,
DP636X `K212` → `0212`). 서버는 펌웨어 원본 파일(`.bin`·`.tar`)을 그대로 주고 앱은 가공 없이 전송한다. XMODEM 전송은 **DLL이 `0D`부터 종료까지 한 함수로**
처리한다(`Reader_FirmwareUpdateXmodem`, 별도 저장소 `C:\Project\KFTCReaderDLL` Phase 54 — 인계 `docs/reader_update/dll_handoff.md`). 재부팅 확인은 `0x61` 3초 간격·60초,
④ 응답 없음은 앱 수명 동안 재전송. 문서는 `PRD.md` → `ROADMAP.md` → `development_plan.md`(Phase 55·56 계약 C1~C29). Phase 55(화면) → 56(전문·서비스·서버·DLL 연결,
57 합침) → 58(실기) 완료(2026-12-11) — 운영 서버(biz)로 SDR-300·DP636X(USB 가상 COM) 하향·상향 성공(④ `000`), TCP-11은 서버 등록 오류(1003 자리에 1002 파일)를
버전 불일치로 판정. 하네스 `--reader-update-test self|mock`·`--reader-update-ui-test self`, 갤러리 `--reader-update-gallery [compact]`. 배포본은 업데이트 버튼
"준비 중" 유지(보안인증 심사). 열린 질문은 서버팀 2건·제조사 1건(PRD §9 #14~#16). 8차 범위 종료(tbiz는 biz로 갈음, 배포본 실행·Win7 미확인).

**Phase 번호는 여덟 ROADMAP에 걸쳐 이어진다** — 1차 0~6(`docs/home_reader_setup/ROADMAP.md`), 2차 7~21·26·29~30·32·40·44·45·52·53(`docs/payment_relay/ROADMAP.md` — Phase 44는 902614 `#51` 비밀번호 SEED 암호화, 마스터키 `vendor/KftcMasterKey/MASTKEY2.key`. Phase 45는 응답코드 해설 — 결제창 배지·해설띠, 로그 코드 설명 줄, KioskSim 라벨, PRD §17. Phase 52는 20261119판 SPEC 반영 — 분할 납부 금액 규칙(501008 `#45`)·`Q` 코드 해설, PRD §18. Phase 53은 리더기 상태 확인 전문 `999998` — POS가 리더기 상태체크(`0x61`)를 요청, 응답 128바이트·신규 `R33`, PRD §19), 3차 22~25·27~28·31·51·59·60(`docs/operations/ROADMAP.md` — Phase 60은 비정상 종료 시 자동 재시작 — 같은 exe 감시 모드 `--watchdog`(CreateProcess, 핸들 상속 없음), 블랙리스트(종료 코드 0·1·`0xFFFFFFFF`·표시 파일 없음·로그오프만 안 켬) 3초 뒤 `--tray`, 10분 3회 넘으면 `S14`, PRD §8. Phase 59는 비정상 종료 원인 수집 — 설치 프로그램 WER 전체 덤프(`C:\KFTC_PosAgent\KFTCTaxLog\Dump`, 최근 3개) + 다음 기동 판정 줄 `S13` + 버전별 PDB 보관 `delivery\symbols\<버전>\`(git 추적) + 덤프 분석 `scripts\analyze_dump.ps1`, PRD §7. Phase 51은 거래 후 프로세스 메모리 잔존 검사 `--memscan-test`·장시간 실행 `--leak-test`, 그 결과로 앱 글꼴을 내장 리소스 대신 `Assets\Fonts\` 파일로 배포 — dotnet/wpf #7289), 4차 33~37(`docs/receipt_print/ROADMAP.md`), 5차 38~39(`docs/alert_dialog/ROADMAP.md`), 6차 41~43(`docs/payment_alert_ui/ROADMAP.md`), 7차 46~50(`docs/app_update/ROADMAP.md`), 8차 54~58(`docs/reader_update/ROADMAP.md` — 57은 56에 합쳐 비움). 같은 앱을 계속 확장하는 것이므로 번호를 새로 시작하지 않는다. Phase 31(가맹점 설정 화면의 전표 설정 섹션 추가, 홈 화면 카드 4개→3개 축소)은 2026-09-29 완료됐다.

## 원본 MFC 소스 (참고용, 이 저장소 밖)

`C:\Project\MerchantSetup_OnPaintIcons_Clean_CP949\` — 재구현 대상 원본. 화면 동작/레이아웃/문구를 확인할 때 이 소스를 직접 열어 대조할 수 있다.
- 소스 파일은 **CP949 인코딩**이다. 이 저장소(WPF/UTF-8)에는 해당하지 않지만, 원본 소스를 읽거나 실행 중인 원본 앱과 비교할 때는 인코딩 차이를 주의한다.
- 원본은 시스템 트레이에 상주하며 시작 시 자동으로 최소화된다. 화면을 스크린샷으로 확인하려면 트레이 아이콘을 통해 창을 복원해야 한다(자동화된 `SetForegroundWindow` 호출은 Windows 포커스 잠금 정책으로 신뢰성이 낮았음 — 필요하면 사용자에게 직접 창을 띄워달라고 요청하는 편이 안전하고 빠르다).

## 서브에이전트

- `.claude/agents/csharp-wpf-developer.md` — 이 프로젝트의 WPF 개발 전담 에이전트. UX/UI(XAML)와 비즈니스 로직(ViewModel/서비스)을 통합해서 다룬다. `mcp__windows__*` 도구(스크린샷/클릭/스냅샷 등)를 갖추고 있어 빌드 후 실제 화면을 캡처해 원본과 대조하는 검증까지 책임진다 — 코드 작성만 하고 검증을 생략하지 않는다.
- `.claude/agents/checkpoint-reviewer.md` — 각 Phase의 체크포인트(`development_plan.md`에 정의된 CP1/CP2 등)에서 그동안 구현된 코드를 처음 보는 눈으로 종합 검증하는 전담 리뷰어. 코드를 작성하지 않고(Edit/Write 없음) `Read`/`Grep`/`Bash`/`PowerShell`로 diff를 직접 읽고 빌드·회귀 하네스를 직접 재실행해 결함을 찾는다 — 구현자의 자기 보고를 그대로 믿지 않는 것이 존재 이유다. 각 Task의 구현-테스트-검증-수정 사이클 자체(빌드 확인, 단위 검증)에는 쓰지 않는다 — 그건 구현 에이전트(csharp-wpf-developer 등)가 그 자리에서 처리한다.
- `.claude/agents/receipt-printer-developer.md` — 영수증 프린터(시리얼 COM + ESC/POS) 출력 계층 개발 전담(`Protocol/Printer/`, `Services/Printer/`, 프린터 진단 하네스). 근거는 `docs/receipt_print/`(특히 `escpos_reference.md`). 영수증 값 조립·화면 작업은 `csharp-wpf-developer`와 나눠 맡는다.
- `.claude/agents/reader-pinpad-spec-expert.md` — 리더기/핀패드 SPEC 원문 및 `ReaderSerial.dll` API 계약 확인 전담(아래 "리더기 연동 DLL" 절 참고).
- `.claude/agents/reader-dll-integration-developer.md` — `ReaderSerial.dll` P/Invoke 연동 개발 전담(아래 "리더기 연동 DLL" 절 참고).
- `.claude/agents/pos-onecap-spec-expert.md` — POS ↔ KFTCTaxCAP 간 전문(telegram) SPEC 확인 전담. 근거 문서는
  `docs/payment_relay/spec/국세 베리어프리 키오스크용 전산설계서(POS-원캡)_20261203.pdf`(hwp 원본은 DRM
  배포용 문서 래퍼라 열 수 없음, PDF가 유일하게 파싱 가능 — **2026-12-03판이 최신 정본**이다. 이 판은 3전문 필드 표 무변경이고
  리더기 상태 확인 전문 999998(2장 바)·`R33`·R00~R23 상세 표 등재, 902614 `#34` 포인트 할부 +60, `#52` 선불카드/포인트 잔액,
  3장 절 순서 교체(원캡 응답 코드 = 3장 2), 800000 `#27` API 세부코드 = 3장 3)) — PRD §3.3.1-i. 직전 2026-11-20판은 필드 표 무변경이고
  800000 `#15`·902614 `#27` 납부세액 = **항상 501008 `#52`** 잔여 납부할 금액(`#45`와 무관, 비었거나 0이면 빈 칸 — PRD §3.3.1-h,
  Phase 52 후속). 직전 2026-11-19판은 필드 표 무변경이고
  분할 납부 대응으로 800000 `#15`·902614 `#27` 납부세액 = 501008 `#45`에 따라(`'P'` → `#52` 잔여 납부할 금액, `'Y'`/`'N'` →
  `#44`에 따라 `#25`/`#27`), 902614 `#28` ← 800000 `#24` 명문화, 인터넷지로 처리 중 오류 `Q21`~`Q30`·`Q99` 신설 — PRD §3.3.1-g,
  Phase 52(구현은 902614 `#27` ← 800000 요청 `#15`). 직전 2026-10-28판은 길이·POSITION
  무변경이고 501008 `#16` kiosk SET 제외, 902614 `#36` → 수취 세무서 사업자등록번호(`#42` 앞 10자리, 연쇄 아님),
  `#42` = 세무서 사업자번호 10 + 일련번호 2(숫자 12자리 — 가맹점 설정 검증), p.17 902614↔501008 대응표 신설로
  `#27` = 501008 `#44`(`'B'` → `#25` 납기내 / `'A'` → `#27` 납기후)로 바뀌었다 — PRD §3.3.1-f. 직전 2026-10-13판은 필드 표
  무변경이고 응답코드 장을 개편했다 — 인터넷지로 서버 코드 `111`~`191` → `311`~`369`, 800000 `V01`/`V02` →
  `N01`/`N02`, VAN 승인(902614·키다운로드) 거절 코드는 같은 폴더 `(별첨1)응답코드표_20240131.pdf`의 2자리 앞에
  `V`(정상은 `000`), TCP/IP Bitmap 전문 장 삭제, p.19 `#51` 오기 정정 — PRD §3.3.1-e. 직전 2026-10-12판은 필드 표
  무변경이고 902614 `#51` 암호화된 비밀번호 정보의 SEED 구성 설명(p.19 — 절 제목 `(#46)`·"BASE64"는 오기, 실제는
  `#51`·HEX), 키다운로드 TCP/IP Bitmap 전문 장, 800000 `V02`·`#27` API 세부 응답코드를 추가했다 — PRD §3.3.1-d,
  `#51` 암호화 방식 정본은 PRD §16(Phase 44). 직전 2026-09-30판의 변경은 800000 `#14`가 `BIN`(AN8) →
  `마스킹 카드번호`(AN19)로 바뀌어 `#15~#28` POSITION이 +11 밀린 것 등이다. 이전 판(20260930판 포함)은 저장소에 더는 없다.
  개정 내용은 `docs/payment_relay/PRD.md` §3.3.1 참고 — 3전문 필드 구성·POSITION·길이는 불변이고, 902614의
  `#38`(카드소유주 주민/사업자등록번호) SET 장소가 kiosk→인터넷지로로, `#51`(암호화된 비밀번호 정보)이
  표 원문 자체가 원캡으로 바뀌었다(둘 다 2026-09-21 반영). 800000의 `#11`(이용기관 발행기관 분류코드)/
  `#12`(이용기관 지로번호)는 2026-09-22 개정으로 SET 장소 표시가 전부 삭제돼 kiosk가 채우지 않는
  필드로 확정됐다. 그 이전 20260915판에서는 999999 전문 정식 등재 / 원캡 응답코드(E·R·D) 섹션 신설 /
  서버 응답코드 `031` 추가가 있었다.
  **전문 간 필드 연쇄는 필드 출처(어느 응답 필드에서 오는지)는 사용자가 전부 확정했으나 SPEC
  원문 명문 근거는 대부분 없다**(SPEC은 이 저장소 개발팀이 직접 작성·관리하는 문서다 — 외부 발주처
  질의 대장이 아니다, 2026-09-22 정정) — 조사 기록과 확정 상태는
  `docs/payment_relay/spec_open_questions.md`가 정본이며, 연쇄 필드를 코드에 넣기 전에 그 문서를 먼저
  확인한다) — 501008(국고 상세 고지내역 조회), 800000(카드
  정보 조회), 902614(국고 신용카드 승인요청) 3종 전문의 필드/POSITION/길이, kiosk가 채우는 필드와 원캡이
  카드리딩으로 채워야 하는 필드(501008은 0개, 800000은 #14 마스킹 카드번호 1개(20260930 개정 전 BIN), 902614는
  `#43/#44/#45/#46/#48/#50/#51/#53` **8개** — `#51 암호화된 비밀번호 정보`도 원캡 담당)의 구분,
  응답코드를 담당한다. 전문 필드를 코드에 하드코딩하기 전에 반드시 이 에이전트로 확인한다 — SPEC 표를
  눈으로 훑으면 SET 장소 열을 착각하기 쉽다(최초 정리 때 #48을 kiosk로 잘못 읽은 전례, 이후 #51을
  kiosk로 잘못 읽어 902614를 7개로 캐시했던 전례가 있다 — 2026-09-01 재확인으로 8개 확정).

## 리더기 연동 DLL (2차 개발, 준비 단계)

리더기 설정/결제 화면에 실제 하드웨어를 연동할 `ReaderSerial.dll`은 별도 저장소 `C:\Project\KFTCReaderDLL`에서
이미 완성되어 있다(Win32/x86 전용, 공개 API 5종 + CALLBACK 2종). 이 저장소는 그 DLL을 **소비하는** 입장이며,
연동에 필요한 참조 자료를 `docs/reader_dll/`(연동 가이드·API 명세·오류 코드·SPEC PDF)와
`vendor/ReaderSerial/`(DLL/헤더/lib, 검증된 C# P/Invoke 예제)에 스냅샷으로 가져와 뒀다 — 먼저
`docs/reader_dll/00_OVERVIEW.md`를 읽는다. DLL 연동 SPEC 확인은 `reader-pinpad-spec-expert`, 실제 P/Invoke
구현은 `reader-dll-integration-developer` 서브에이전트에 위임한다. 이 DLL 자체의 소스 수정은 이 저장소의
범위 밖이다(원본 저장소에서 진행). 연동 요구사항은 `docs/payment_relay/PRD.md`에 정리돼 있으며, 실제 P/Invoke
연동은 Phase 9부터 시작한다(`docs/payment_relay/ROADMAP.md`).
