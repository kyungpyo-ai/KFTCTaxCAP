# ROADMAP: 리더기 펌웨어 업데이트 (8차 범위)

> `PRD.md`(무엇을)를 기준으로 어떤 순서로, 어디까지 하면 끝인지를 정의한다. Phase 번호는 앞 범위에서 이어진다 — 이 범위는 **54부터**(직전 Phase 53).

## 작업 방식
앞 범위와 동일(순서 진행, 완료 기준 통과 후 다음, `dotnet build` + 실행 검증, PRD와 어긋나면 PRD 먼저 갱신, 미확정은 사용자에게 질문, 구현 위임 Opus, 체크포인트는 `checkpoint-reviewer`).
**DLL 개발은 별도 저장소(`C:\Project\KFTCReaderDLL`)의 DLL 담당 세션이 한다** — 인계 문서 `dll_handoff.md`.

## 진행 상태
| Phase | 내용 | 저장소 | 상태 |
|---|---|---|---|
| 54 | **DLL `Reader_FirmwareUpdateXmodem`** — XMODEM 상태기계, 원시 모드 전환, 취소, 로그, 가짜 포트 테스트, 실리더기 완주 | KFTCReaderDLL | ✅ (2026-12-10 — 원본 커밋 `df3832a`, 3사 실리더기 성공. 이 저장소 `vendor/ReaderSerial/`·`docs/reader_dll/펌웨어업데이트_앱세션전달.md`로 전달됨) |
| 55 | **화면(가짜 서비스)** — 리더기 업데이트 창·진행 카드 창(MVVM), 업데이트 버튼 연결, 갤러리 `--reader-update-gallery [compact]`, 실화면 확정(PRD §5.6) | 이 저장소 | ✅ (2026-12-10 — 실화면 확정 PRD §5.6, 하네스 `--reader-update-ui-test self` 105/105. CP1은 DLL 반영 뒤로 미뤄 Phase 56 CP2에서 함께 통과) |
| 56 | **전문·서비스·서버·DLL 연결(57 합침)** — `0D`/`1D`·`0x61` 빌더·파서, 펌웨어 P/Invoke 2종, `ReaderUpdateService`(DLL 호출 인터페이스 분리), 재부팅 확인 규칙(PRD §4-7), 서버 ①~④ 재사용·`RtmsMock` 리더기 시나리오, 오류 코드·장애 알림 카탈로그, 하네스 `--reader-update-test self|mock`, 화면의 가짜 서비스를 실제 서비스로 교체 | 이 저장소 | ✅ (2026-12-10 — 하네스 `--reader-update-test self`(reader-firmware 129·서비스 101·화면·종료 16)·`mock` 14, CP1·CP2 통과(Phase 55 CP1 포함). 실리더기 전송·실서버는 Phase 58) |
| 57 | (56에 합침 — 2026-12-10 사용자 결정. DLL이 먼저 끝나 나눌 이유가 없어졌다. 번호는 비워 둔다) | — | — |
| 58 | **실기·실서버 검증** — 실리더기 + tbiz E2E, PRD §9 확정 항목 정리, 문서 갱신 | 이 저장소 | ✅ (2026-12-11 — 운영 서버 biz로 SDR-300·DP636X(USB COM) 하향·상향 성공(④ `000`), TCP-11 버전 불일치 판정 확인(서버 등록 오류). 실기 발견 C25~C29 수정. tbiz는 biz로 갈음(사용자 결정), 배포본 실행·Win7 미확인 — PRD §7·§9, 실행계획서 "Phase 58 완료") |

(상태 값: ⬜ 대기 / 🔄 진행중 / ✅ 완료 / ⏸ 보류)

> **번호 주의**: 59·60은 3차 범위(`docs/operations/`)가 이미 썼다. 이 범위가 58을 넘으면 61부터 쓴다.

## Phase별 완료 기준
- **54**: PRD §3.5. DLL 저장소 문서 갱신, 새 `ReaderSerial.dll/.h/.lib` 산출, 변경 요약을 이 저장소 세션에 전달.
- **55**: 갤러리로 업데이트 창 상태 전부(불러오는 중·새 버전 3개·새 버전 5개·최신·XMODEM 미지원·오류)와 진행 카드 4단계(취소 있는 1·2단계, 취소 없는 3·4단계), 결과 알림창 성공·실패를 일반·컴팩트로 띄워 사용자 실화면 확정 → PRD §5.6 기록. 리더기 설정 "업데이트" 버튼이 (가짜 서비스로) 업데이트 창을 연다. 화면은 서비스 인터페이스에만 의존(DLL·서버 직접 참조 없음). 기존 회귀 하네스 통과, `dotnet build` 경고 0/오류 0.
- **56**: 가짜 DLL·가짜 서버로 정상/지원 안 함('X' 없음)/0D 거절(2바이트 응답)/취소(1·2단계)/-1700 거절/-1701 전송 실패/-1702 뒤 재부팅 확인/재부팅 판정(옛 버전 응답 뒤 TIMEOUT·버전 변경·60초 초과 2종)/해시 불일치/버전 없음 경로 하네스 통과, 계층 의존(`Views→ViewModels→Services→Protocol`) 점검. 새 DLL 로드 확인, 실제 서비스로 버튼→창→확인창→진행→결과 실화면 확인(리더기 없이 가능한 범위), 진행 중 창 닫기·결제 차단. Phase 55 CP1을 함께 한다.
- **58**: PRD §7 통합 표 전 항목 실기 통과(못 한 것은 사실대로 기록), 미확정 표 갱신.

## 계층 구조
| 위치 | 내용 |
|---|---|
| `Protocol/Reader/` | `0D`/`1D` 빌더·파서(`CKMOD` 결과 해석 포함) — WPF 의존 없음 |
| `Services/Reader/` | `ReaderUpdateService`, DLL 호출 인터페이스(`IReaderFirmwareEndpoint`), 사전 점검 |
| `Services/Update/` | 서버 ②③④·다운로드 검증 재사용(리더기용 확장 최소화) |
| `ViewModels/` | `ReaderSetupViewModel` 연결 (MVVM) |

## 참고 문서
- `PRD.md` / `dll_handoff.md`
- `docs/reader_dll/spec/암호화리더기설계서_20250122.pdf` 3.36
- `docs/app_update/` — 서버 API·다운로드 검증·가짜 서버
