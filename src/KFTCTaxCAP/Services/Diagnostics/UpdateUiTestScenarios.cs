using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Settings;
using KFTCTaxCAP.Services.Update;
using KFTCTaxCAP.ViewModels.Alerts;
using KFTCTaxCAP.ViewModels.Update;
using Microsoft.Win32;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 48 P48-5 진단 하네스 <c>--update-ui-test self|mock [포트]</c>(docs/app_update/development_plan.md P48-5) — 수동 업데이트 창 ViewModel
/// (<see cref="UpdateWindowViewModel"/>·<see cref="UpdateHistoryViewModel"/>·<see cref="UpdateEntryViewModel"/>·<see cref="UpdateProgressViewModel"/>)을
/// 운영 코드 그대로 돌린다.
///
/// <para><b>기대값은 PRD(§3.2·§5.1~§5.6·§7)와 실행계획서(계약 C6~C8, 확정 D10~D17, P48-1 표·V1 기록)에서 가져온다</b> — ViewModel이 지금 내는 값을 보고
/// 맞추지 않는다. 알림 문구는 <see cref="UpdateMessages"/> 상수와 비교하고, 같은 문장을 PRD 원문(줄바꿈·공백을 지워)과도 비교한다(상수에 줄 나눔이 들어가 있다).
/// 검사마다 "기대 / 실제 / 근거"를 한 줄씩 남긴다.</para>
///
/// <para><b>바꿔 끼우는 것</b>(P48-5 규칙): 알림·질문 응답(예/아니오)·로딩창 열기/닫기·앱 종료·창 닫기 이벤트 처리기(기록만), 진행 중 거래 판정, 키오스크 고유번호.
/// self는 ①②·엔진도 가짜 함수(네트워크 없음). mock은 ①②를 <see cref="RtmsClient"/>(가짜 서버 주소)로 운영 <see cref="UpdateWindowViewModel.DefaultQueryVersionAsync"/>와
/// 같은 순서(① → ②)로 부르고, 엔진은 운영 <see cref="UpdateEngine"/>을 실행마다 새로 조립한다 — 가짜 서버 주소, 테스트 압축 해제 폴더
/// (<c>%TEMP%\KFTCTaxCAP update-ui-test\…</c>), 테스트 레지스트리 하위 키(<c>HKCU\…\UPDATE\__update_ui_test</c>), 핸드오프는
/// <see cref="HandoffMode.RecordOnly"/>(#14만 없는 로딩창 exe 폴더로 실제 실행 모드). 실제 <c>UPDATE\RTMS_BASE_URL</c>·가맹점 설정은 읽지도 쓰지도 않는다.</para>
///
/// <para><b>실행 방법</b></para>
/// <list type="number">
/// <item><c>self</c>: <c>KFTCTaxCAP.exe --update-ui-test self</c>.</item>
/// <item><c>mock</c>: 가짜 서버를 먼저 띄운다 — <c>src\KFTCTaxCAP.RtmsMock\bin\Debug\net48\KFTCTaxCAP.RtmsMock.exe --port 18080 --start</c>(버전 표 제어 주소
///   <c>/__mock/versions</c>가 있는 빌드). 그다음 <c>KFTCTaxCAP.exe --update-ui-test mock [포트]</c>. 하네스가 ③ 파일(<c>POST /__mock/file</c>)·버전 표
///   (<c>/__mock/versions?set=</c>)를 바꿔 쓰고 끝에 원래대로 되돌린다.</item>
/// <item>결과는 오늘 로그의 <c>[update-ui-test self]</c>·<c>[update-ui-test mock]</c> 줄과 종합 한 줄. 앱이 관리자 권한이라 인자로 띄우기 어려우면 32비트
///   PowerShell(<c>-STA</c>)에서 리플렉션으로 <see cref="RunSelf"/>·<see cref="RunMock(int)"/>을 부른다(<c>KFTCTaxCAP.Services.Diagnostics.UpdateUiTestScenarios</c>, NonPublic Static).</item>
/// </list>
/// </summary>
internal static class UpdateUiTestScenarios
{
    private const string SelfPrefix = "[update-ui-test self]";
    private const string MockPrefix = "[update-ui-test mock]";

    /// <summary>테스트 전용 레지스트리 하위 키(엔진의 완료 보고 대기 기록 대상) — 실제 <c>UPDATE</c> 값과 섞이지 않는다.</summary>
    private const string TestKeyPath = UpdatePendingStore.DefaultKeyPath + @"\__update_ui_test";

    private const string TestKioskId = "123456789012";

    /// <summary>mock 시나리오의 기준 버전 표(가짜 서버 기본 표 = 서버 샘플 (1)의 0102·0103·0104). 현재 버전은 1.0.1.</summary>
    private const string BaseVersions = "0102,0103,0104";

    private static readonly JavaScriptSerializer Json = new() { MaxJsonLength = 16 * 1024 * 1024 };

    /// <summary>가짜 서버 제어 전용 — <see cref="RtmsClient"/>와 분리.</summary>
    private static readonly HttpClient ControlHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    private static string _prefix = SelfPrefix;
    private static int _passed;
    private static int _failed;
    private static string _baseUrl = string.Empty;
    private static bool _realKeyExistedAtStart = true;

    // ==================================================================
    // PRD 원문(줄바꿈·공백 무시 비교용) — 출처를 주석에 적는다.
    // ==================================================================

    /// <summary>PRD §5.1 결제 진행 중 안내.</summary>
    private const string PrdPaymentInProgress = "결제 진행 중에는 업데이트할 수 없습니다.";

    /// <summary>PRD §5.4-1 키오스크 고유번호 빈 값.</summary>
    private const string PrdNoKioskId = "키오스크 고유번호가 설정되지 않아 업데이트할 수 없습니다. 가맹점 설정에서 키오스크 고유번호를 입력해 주세요.";

    /// <summary>PRD §7 업데이트 준비 실패 공통(D10).</summary>
    private const string PrdPrepareFailed = "업데이트를 준비하지 못했습니다.\n현재 버전으로 계속 사용할 수 있습니다.\n잠시 후 다시 시도해 주세요.";

    /// <summary>PRD §7 응답 형식 오류.</summary>
    private const string PrdMalformed = "서버 응답을 해석할 수 없습니다";

    /// <summary>PRD §7 크기·해시 불일치.</summary>
    private const string PrdVerificationFailed = "내려받은 파일이 올바르지 않습니다";

    /// <summary>PRD §7 네트워크 오류(업데이트 버튼 뒤, 사용자 확정 2026-11-03 — 줄 나눔까지 PRD 원문).</summary>
    private const string PrdNetworkAlert = "서버에 연결하지 못했습니다.\n네트워크 상태를 확인한 뒤\n다시 시도해 주세요.";

    /// <summary>PRD §7 네트워크 오류(창을 열 때 ①② — 업데이트 창 오류 상태 두 줄).</summary>
    private const string PrdNetworkLine1 = "서버에 연결하지 못했습니다.";
    private const string PrdNetworkLine2 = "네트워크 상태를 확인한 뒤 다시 시도해 주세요.";

    /// <summary>PRD §5.4-3 확인창 본문(상향·하향 공통 뒷부분).</summary>
    private const string PrdConfirmBody = "업데이트하는 동안 결제를 받을 수 없으며, 끝나면 프로그램이 다시 시작됩니다.";

    /// <summary>PRD §5.4-3 상향 첫 줄 — 조사 "으로/로"는 끝자리 읽기 받침으로 고른다(실행계획서 V1 기록 P48-1: 0·3·6 → 으로, 그 밖 → 로).</summary>
    private static string PrdConfirmUp(string v) => $"프로그램을 Ver {v}{Euro(v)} 업데이트합니다. " + PrdConfirmBody;

    /// <summary>PRD §5.4-3 하향 첫 줄.</summary>
    private static string PrdConfirmDown(string v) => $"현재보다 이전 버전(Ver {v})으로 되돌립니다. " + PrdConfirmBody;

    private static string Euro(string display)
    {
        char last = display[display.Length - 1];
        return last is '0' or '3' or '6' ? "으로" : "로";
    }

    /// <summary>계약 C6 입력칸 안내 문구(시안 스크립트 그대로).</summary>
    private const string C6InvalidFormat = "버전 형식이 올바르지 않습니다. 예) 1.0.4 (부·수정 번호는 0~9)";
    private static string C6AboveLatest(string latest) => $"최신 버전({latest})보다 높은 버전은 입력할 수 없습니다.";
    private const string C6SameAsCurrent = "현재 사용 중인 버전입니다.";
    private static string C6Downgrade(string current) => $"현재({current})보다 이전 버전입니다. 업데이트를 누르면 한 번 더 확인합니다.";
    private static string C6Latest(string latest) => $"최신 버전({latest})으로 업데이트합니다.";
    private static string C6Upgrade(string v, string latest) => $"Ver {v}{Euro(v)} 업데이트합니다. 최신 버전은 {latest}입니다.";

    // ==================================================================
    // self — 오프라인(①②·엔진 가짜 함수)
    // ==================================================================

    internal static bool RunSelf()
    {
        _prefix = SelfPrefix;
        _passed = 0;
        _failed = 0;
        FileLogger.Info($"{_prefix} 시작 — 네트워크 없음, ①②·엔진은 가짜 함수(운영 ViewModel 그대로)");

        var results = new List<(string name, bool ok)>();
        void Run(string name, Action body)
        {
            int before = _failed;
            try
            {
                body();
            }
            catch (Exception ex)
            {
                Fail(name, "예외 없이 끝남", $"예외 {ex.GetType().Name}: {ex.Message}", "§7");
            }
            bool ok = _failed == before;
            results.Add((name, ok));
            FileLogger.Info($"{_prefix} [{name}] {(ok ? "통과" : "실패")}");
        }

        Run("S1 입력 검증", SelfInputValidation);
        Run("S2 내역 정렬·3개·숨김", SelfHistoryLayout);
        Run("S3 상세 줄", SelfDetailLines);
        Run("S4 내역 선택·최신으로", SelfSelectEntries);
        Run("S5 전체 내역 창", SelfFullHistory);
        Run("S6 창 열기 실패 상태", SelfLoadFailures);
        Run("S7 업데이트 순서", SelfUpdateOrder);
        Run("S8 엔진 결과 → 문구", SelfRunResultMessages);
        Run("S9 확인창 문구", SelfConfirmQuestions);
        Run("S10 재진입·닫힘", SelfReentryAndClosed);
        Run("S11 진행률 빈도 제한", SelfProgressThrottle);
        Run("S12 용량 표시", SelfSizeText);
        Run("S13 서버 문자열 정리", SelfServerTextSanitize);

        bool allPassed = _failed == 0;
        FileLogger.Info(
            $"{_prefix} [Phase48 P48-5] 완료 — " + string.Join(", ", results.Select(r => $"{r.name.Split(' ')[0]}={(r.ok ? "통과" : "실패")}")) +
            $" | 검사 {_passed + _failed}건(통과 {_passed}, 실패 {_failed}), 종합={(allPassed ? "통과" : "실패")}");
        return allPassed;
    }

    /// <summary>S1 — PRD §5.3·D13·계약 C6(P48-1 완료 조건의 입력 8종 + 상향 조사).</summary>
    private static void SelfInputValidation()
    {
        const string n = "S1 입력 검증";
        Probe p = SelfProbe("1.0.1", "0104", "0102", "0103", "0104");
        p.Load();
        Expect(n, "기본값 = 최신", p.Vm.State == UpdateWindowState.Available && p.Vm.InputText == "1.0.4",
            "Available, 입력 1.0.4", $"{p.Vm.State}, 입력 \"{p.Vm.InputText}\"", "§5.3(기본값 = 최신 버전)");

        var cases = new (string input, UpdateInputStatus status, string? message, bool canUpdate, string prd)[]
        {
            ("", UpdateInputStatus.Empty, null, false, "§5.3(형식이 틀리면 버튼 끔)·C6(빈 값)"),
            ("1.0", UpdateInputStatus.InvalidFormat, C6InvalidFormat, false, "§5.3(x.y.z)·C6"),
            ("1.10.0", UpdateInputStatus.InvalidFormat, C6InvalidFormat, false, "§5.3(부·수정 0~9)·C6"),
            ("abc", UpdateInputStatus.InvalidFormat, C6InvalidFormat, false, "§5.3·C6"),
            ("1.0.5", UpdateInputStatus.AboveLatest, C6AboveLatest("1.0.4"), false, "§5.3(최신 버전 이하)·C6"),
            ("1.0.1", UpdateInputStatus.SameAsCurrent, C6SameAsCurrent, false, "§5.3·D13(현재와 같으면 막음)"),
            ("1.0.0", UpdateInputStatus.Downgrade, C6Downgrade("1.0.1"), true, "§5.3(하향 허용)·C6"),
            ("1.0.4", UpdateInputStatus.Latest, C6Latest("1.0.4"), true, "§5.3·C6"),
            ("1.0.3", UpdateInputStatus.Upgrade, C6Upgrade("1.0.3", "1.0.4"), true, "§5.3·C6·V1 기록 P48-1(조사)"),
            ("1.0.2", UpdateInputStatus.Upgrade, C6Upgrade("1.0.2", "1.0.4"), true, "§5.3·C6·V1 기록 P48-1(조사)"),
        };
        foreach ((string input, UpdateInputStatus status, string? message, bool canUpdate, string prd) in cases)
        {
            p.Vm.InputText = input;
            bool msgOk = message is null || p.Vm.InputMessage == message;
            Expect(n, $"\"{input}\"", p.Vm.InputStatus == status && msgOk && p.Vm.CanUpdate == canUpdate && p.Vm.UpdateCommand.CanExecute(null) == canUpdate,
                $"{status}{(message is null ? "" : $" \"{message}\"")}, 버튼 {(canUpdate ? "켜짐" : "꺼짐")}",
                $"{p.Vm.InputStatus} \"{p.Vm.InputMessage}\", CanUpdate={p.Vm.CanUpdate}, 명령={p.Vm.UpdateCommand.CanExecute(null)}", prd);
        }

        // 빈 값 안내(CP2 L-6) — 새 버전 상태: 형식 오류 문구를 빨간색(Error)으로 / 최신 상태: 안내 없음(C6, P48-1 기록 — 최신 상태 칸은 "비워 두면 업데이트하지 않습니다")
        p.Vm.InputText = "";
        Expect(n, "새 버전 상태 빈 값 안내", p.Vm.InputMessage == C6InvalidFormat && p.Vm.InputMessageKind == UpdateInputMessageKind.Error && p.Vm.IsInputError,
            $"Error \"{C6InvalidFormat}\"", $"{p.Vm.InputMessageKind} \"{p.Vm.InputMessage}\"", "C6(입력 검증)·P48-1 기록·§5.6(오류 빨강)");
        Probe up = SelfProbe("1.0.4", "0104");
        up.Load();
        Expect(n, "최신 상태 빈 값 안내 없음", up.Vm.State == UpdateWindowState.UpToDate && up.Vm.InputStatus == UpdateInputStatus.Empty
                                         && up.Vm.InputMessage.Length == 0 && up.Vm.InputMessageKind == UpdateInputMessageKind.None && !up.Vm.CanUpdate,
            "UpToDate, Empty, 안내 없음(None), 버튼 꺼짐", $"{up.Vm.State}, {up.Vm.InputStatus}, {up.Vm.InputMessageKind} \"{up.Vm.InputMessage}\", {up.Vm.CanUpdate}",
            "C6(UpToDate — 칸 비어 있음)·P48-1 기록");
        p.Vm.InputText = "1.0.4";

        // 안내 색 — 정보 / 하향 경고 / 오류(PRD §5.6 "세부 표시")
        p.Vm.InputText = "1.0.0";
        UpdateInputMessageKind down = p.Vm.InputMessageKind;
        p.Vm.InputText = "1.0.9";
        UpdateInputMessageKind bad = p.Vm.InputMessageKind;
        p.Vm.InputText = "1.0.4";
        UpdateInputMessageKind info = p.Vm.InputMessageKind;
        Expect(n, "안내 색", down == UpdateInputMessageKind.Warning && bad == UpdateInputMessageKind.Error && info == UpdateInputMessageKind.Info,
            "하향 Warning / 최신 초과 Error / 최신 Info", $"{down} / {bad} / {info}", "§5.6(정보 파랑 / 하향 경고 주황 / 오류 빨강)");
        Expect(n, "엔진 호출 없음", p.EngineCalls.Count == 0, "0회", p.EngineCalls.Count + "회", "§5.3(입력만으로는 업데이트하지 않음)");
    }

    /// <summary>S2 — PRD §5.2(최근 3개, 내림차순)·§5.6(A안 최신 카드 + 이전 2개, 새 버전 4개 이상이면 "외 N개 버전 · 전체 내역 보기 (총 N개) ›").</summary>
    private static void SelfHistoryLayout()
    {
        const string n = "S2 내역";

        // 새 버전 5개, 서버가 오름차순으로 줌 + 현재 이하(0100·0101)도 섞음 → 현재보다 높은 5개만
        Probe p5 = SelfProbe("1.0.1", "0106", "0100", "0101", "0102", "0103", "0104", "0105", "0106");
        p5.Load();
        UpdateWindowViewModel v = p5.Vm;
        Expect(n, "5개 — 최신 카드", v.LatestEntry?.DisplayVersion == "1.0.6" && v.LatestEntry.IsLatest,
            "1.0.6(최신 배지)", v.LatestEntry is null ? "없음" : $"{v.LatestEntry.DisplayVersion} 최신={v.LatestEntry.IsLatest}", "§5.6(A안 최신 카드)");
        Expect(n, "5개 — 보이는 내역 3개 내림차순", Versions(v.Entries) == "1.0.6,1.0.5,1.0.4", "1.0.6,1.0.5,1.0.4", Versions(v.Entries), "§5.2(최근 3개, 내림차순)");
        Expect(n, "5개 — 이전 행 2개", Versions(v.OlderEntries) == "1.0.5,1.0.4", "1.0.5,1.0.4", Versions(v.OlderEntries), "§5.6(이전 버전 최대 2개)");
        Expect(n, "5개 — 숨김 2", v.HiddenEntryCount == 2 && v.HasHiddenEntries, "2", v.HiddenEntryCount.ToString(CultureInfo.InvariantCulture), "§5.2·D14");
        string link = $"{v.HiddenEntriesText} · {v.FullHistoryLinkText}";
        Expect(n, "5개 — 링크 문구", link == "외 2개 버전 · 전체 내역 보기 (총 5개) ›", "외 2개 버전 · 전체 내역 보기 (총 5개) ›", link, "§5.2·§5.6");
        Expect(n, "5개 — 전체 내역 명령 켜짐", v.OpenFullHistoryCommand.CanExecute(null), "켜짐", v.OpenFullHistoryCommand.CanExecute(null) ? "켜짐" : "꺼짐", "§5.6");
        Expect(n, "5개 — 새 버전 수(현재 이하 제외)", v.NewVersionCount == 5, "5", v.NewVersionCount.ToString(CultureInfo.InvariantCulture), "§5.6(현재보다 높은 버전만)");
        Expect(n, "현재·최신 표시", v.CurrentVersionText == "Ver 1.0.1" && v.LatestVersionText == "Ver 1.0.6",
            "Ver 1.0.1 / Ver 1.0.6", $"{v.CurrentVersionText} / {v.LatestVersionText}", "§5.2");

        // 섞인 순서
        Probe pm = SelfProbe("1.0.1", "0105", "0104", "0102", "0105", "0103");
        pm.Load();
        Expect(n, "섞인 순서도 내림차순", Versions(pm.Vm.Entries) == "1.0.5,1.0.4,1.0.3" && pm.Vm.HiddenEntryCount == 1,
            "1.0.5,1.0.4,1.0.3 + 숨김 1", $"{Versions(pm.Vm.Entries)} + 숨김 {pm.Vm.HiddenEntryCount}", "§3.3(서버 정렬을 믿지 않음)·§5.2");
        Expect(n, "4개 — 링크 문구", $"{pm.Vm.HiddenEntriesText} · {pm.Vm.FullHistoryLinkText}" == "외 1개 버전 · 전체 내역 보기 (총 4개) ›",
            "외 1개 버전 · 전체 내역 보기 (총 4개) ›", $"{pm.Vm.HiddenEntriesText} · {pm.Vm.FullHistoryLinkText}", "§5.6");

        // 3개 → 링크 없음
        Probe p3 = SelfProbe("1.0.1", "0104", "0102", "0103", "0104");
        p3.Load();
        Expect(n, "3개 — 링크 없음", !p3.Vm.HasHiddenEntries && p3.Vm.HiddenEntriesText.Length == 0 && p3.Vm.FullHistoryLinkText.Length == 0
                                    && !p3.Vm.OpenFullHistoryCommand.CanExecute(null),
            "숨김 0, 문구 없음, 명령 꺼짐", $"숨김 {p3.Vm.HiddenEntryCount}, \"{p3.Vm.HiddenEntriesText}\"/\"{p3.Vm.FullHistoryLinkText}\", 명령 {p3.Vm.OpenFullHistoryCommand.CanExecute(null)}",
            "§5.6(숨긴 버전이 있을 때만 — 새 버전 4개 이상)");
        Expect(n, "3개 — 이전 행 2개", Versions(p3.Vm.OlderEntries) == "1.0.3,1.0.2", "1.0.3,1.0.2", Versions(p3.Vm.OlderEntries), "§5.6");

        // 1개
        Probe p1 = SelfProbe("1.0.1", "0102", "0102");
        p1.Load();
        Expect(n, "1개 — 이전 행 없음", p1.Vm.LatestEntry?.DisplayVersion == "1.0.2" && p1.Vm.OlderEntries.Count == 0 && !p1.Vm.HasOlderEntries,
            "최신 1.0.2, 이전 0", $"{p1.Vm.LatestEntry?.DisplayVersion}, 이전 {p1.Vm.OlderEntries.Count}", "§5.6");
    }

    /// <summary>S3 — P48-1 표(상세 줄 <c>\r\n</c>/<c>\n</c> 분리, 빈 줄 제거) + 8차 계약 C27(서버 원문 그대로 — 머리표 "- "·줄 앞 들여쓰기 유지, 줄 끝 공백만 버림, View 글머리 점 없음).</summary>
    private static void SelfDetailLines()
    {
        const string n = "S3 상세 줄";
        var entries = new[]
        {
            new UpdateEntry(V("1.0.2"), "요약 A", "- 첫 줄\r\n\r\n   - 둘째 줄\n   \n셋째 줄  \r\n"),
            new UpdateEntry(V("1.0.3"), "요약 B", ""),
        };
        Probe p = new(V("1.0.1"), _ => Task.FromResult(Ok(new VersionResponse(V("1.0.3"), "KFTCTaxCAP", entries))), FakeEngine(UpdateRunResultKind.HandedOff));
        p.Load();
        UpdateEntryViewModel? a = p.Vm.Entries.FirstOrDefault(e => e.DisplayVersion == "1.0.2");
        UpdateEntryViewModel? b = p.Vm.Entries.FirstOrDefault(e => e.DisplayVersion == "1.0.3");
        string lines = a is null ? "없음" : string.Join("|", a.DetailLines);
        Expect(n, "줄 분리·빈 줄 제거·원문 그대로(머리표·들여쓰기 유지)", lines == "- 첫 줄|   - 둘째 줄|셋째 줄", "- 첫 줄|   - 둘째 줄|셋째 줄", lines, "P48-1 표(UpdateEntryViewModel)·계약 C27");
        Expect(n, "요약·버전 문구", a is not null && a.Summary == "요약 A" && a.VersionText == "Ver 1.0.2", "요약 A / Ver 1.0.2",
            a is null ? "없음" : $"{a.Summary} / {a.VersionText}", "§5.2(버전 · progSummary · progDetail)");
        Expect(n, "상세 없음", b is not null && b.DetailLines.Count == 0 && !b.HasDetail, "0줄", b is null ? "없음" : b.DetailLines.Count + "줄", "P48-1 표");
    }

    /// <summary>
    /// S4 — PRD §5.3(내역 버전을 누르면 입력칸 채움)·§5.6(최신 카드 파란 테두리는 입력이 최신일 때만, "최신 버전으로")·
    /// 2026-11-04 사용자 결정 "선택한 줄만 펼침"(이전 줄 펼침 = 선택됨: 누른 줄만 펼침, 같은 줄 다시 눌러도 그대로, 최신·목록 밖 입력이면 모두 접힘).
    /// </summary>
    private static void SelfSelectEntries()
    {
        const string n = "S4 내역 선택";
        Probe p = SelfProbe("1.0.1", "0106", "0102", "0103", "0104", "0105", "0106");
        p.Load();
        UpdateWindowViewModel v = p.Vm;
        UpdateEntryViewModel latest = v.LatestEntry!;
        UpdateEntryViewModel r105 = v.OlderEntries[0];
        UpdateEntryViewModel r104 = v.OlderEntries[1];
        string State() => $"입력 {v.InputText}, 최신 {latest.IsSelected}, 1.0.5 펼침 {r105.IsExpanded}, 1.0.4 펼침 {r104.IsExpanded}";
        const string rule = "2026-11-04 사용자 결정(선택한 줄만 펼침)";

        Expect(n, "처음 — 최신 카드만 선택, 이전 줄 모두 접힘",
            r105.DisplayVersion == "1.0.5" && r104.DisplayVersion == "1.0.4" && latest.IsSelected && !r105.IsExpanded && !r104.IsExpanded,
            "최신만 선택, 1.0.5·1.0.4 접힘", State(), "§5.6(최신 카드 파란 테두리는 입력값이 최신일 때만)");

        v.SelectEntryCommand.Execute(r105);
        Expect(n, "① 1.0.5 누름 → 1.0.5만 펼침", v.InputText == "1.0.5" && r105.IsSelected && r105.IsExpanded && !r104.IsExpanded && !latest.IsSelected,
            "입력 1.0.5, 1.0.5만 펼침", State(), rule);

        v.SelectEntryCommand.Execute(r104);
        Expect(n, "② 1.0.4 누름 → 1.0.4만 펼침, 1.0.5 접힘", v.InputText == "1.0.4" && r104.IsExpanded && !r105.IsExpanded,
            "입력 1.0.4, 1.0.4만 펼침", State(), rule);

        // ③ 펼침과 선택 분리(2026-12-09 사용자 결정) — 선택된 줄 재클릭 = 상세만 접기/펼치기, 선택·입력칸 그대로. 다른 줄 클릭 = 선택 이동 + 펼침, 이전 줄 접힘.
        const string toggleRule = "2026-12-09 사용자 결정(펼침과 선택 분리)";
        v.SelectEntryCommand.Execute(r104);
        Expect(n, "③-1 선택된 1.0.4 다시 누름 → 상세만 접힘, 선택·입력칸 유지", v.InputText == "1.0.4" && r104.IsSelected && !r104.IsExpanded && !r105.IsExpanded,
            "입력 1.0.4, 1.0.4 선택·접힘", State() + $", 선택 {r104.IsSelected}", toggleRule);
        v.SelectEntryCommand.Execute(r104);
        Expect(n, "③-2 접힌 1.0.4 다시 누름 → 다시 펼침", v.InputText == "1.0.4" && r104.IsSelected && r104.IsExpanded && !r105.IsExpanded,
            "입력 1.0.4, 1.0.4 펼침", State(), toggleRule);
        v.SelectEntryCommand.Execute(r104);
        v.SelectEntryCommand.Execute(r105);
        Expect(n, "③-3 1.0.4 접은 뒤 1.0.5 누름 → 선택 1.0.5로·펼침, 1.0.4 선택 해제·접힘", v.InputText == "1.0.5" && r105.IsSelected && r105.IsExpanded
            && !r104.IsSelected && !r104.IsExpanded, "입력 1.0.5, 1.0.5만 펼침", State(), toggleRule);
        v.SelectEntryCommand.Execute(r104);
        Expect(n, "③-4 펼친 1.0.5에서 1.0.4 누름 → 1.0.4 펼침, 1.0.5 접힘(펼침 최대 한 줄)", v.InputText == "1.0.4" && r104.IsExpanded && !r105.IsExpanded
            && v.Entries.Count(e => e.IsExpanded) == 1, "1.0.4만 펼침", State(), toggleRule);
        v.SelectEntryCommand.Execute(r105);
        v.SelectEntryCommand.Execute(latest);
        v.SelectEntryCommand.Execute(latest);
        Expect(n, "③-5 최신 카드 다시 누름 → 최신 선택 유지(접기 대상 아님)", v.InputText == "1.0.6" && latest.IsSelected && !r105.IsExpanded && !r104.IsExpanded,
            "입력 1.0.6, 최신 선택", State(), toggleRule);
        v.SelectEntryCommand.Execute(r105);

        v.SelectEntryCommand.Execute(latest);
        Expect(n, "④ 최신 카드 누름 → 최신, 이전 줄 모두 접힘", v.InputText == "1.0.6" && latest.IsSelected && !r105.IsExpanded && !r104.IsExpanded,
            "입력 1.0.6, 모두 접힘", State(), "§5.6(최신 카드를 누르면 최신으로)·" + rule);

        v.InputText = "1.0.4";
        Expect(n, "⑤ 입력칸에 1.0.4 → 1.0.4 펼침", r104.IsExpanded && !r105.IsExpanded && !latest.IsSelected, "1.0.4만 펼침", State(), rule);
        v.SelectEntryCommand.Execute(r104);
        v.InputText = "1.0.";
        v.InputText = "1.0.4";
        Expect(n, "⑤-2 1.0.4 접은 뒤 입력칸을 고쳐 다시 1.0.4 → 다시 펼침", r104.IsSelected && r104.IsExpanded && !r105.IsExpanded, "1.0.4 선택·펼침", State(),
            "2026-12-09 사용자 결정(입력칸 일치 = 선택·펼침)");

        v.InputText = "1.0.2";
        Expect(n, "⑥ 입력칸에 1.0.2(목록 밖) → 모두 접힘", !r105.IsExpanded && !r104.IsExpanded && !v.Entries.Any(e => e.IsSelected)
            && v.InputStatus == UpdateInputStatus.Upgrade, "모두 접힘, 선택 없음", State() + $", 상태 {v.InputStatus}", rule);

        v.SelectEntryCommand.Execute(r105);
        v.ResetToLatestCommand.Execute(null);
        Expect(n, "최신 버전으로 → 최신, 이전 줄 모두 접힘", v.InputText == "1.0.6" && v.InputStatus == UpdateInputStatus.Latest && !r105.IsExpanded && !r104.IsExpanded,
            "1.0.6 Latest, 모두 접힘", $"{State()}, {v.InputStatus}", "§5.5·§5.6(\"최신 버전으로\")·" + rule);
        Expect(n, "엔진·질문 없음", p.EngineCalls.Count == 0 && p.Questions.Count == 0, "0/0", $"{p.EngineCalls.Count}/{p.Questions.Count}", "§5.3(채움만)");
    }

    /// <summary>S5 — PRD §5.6 "전체 내역 창": 부제, 새 버전 전부 내림차순, 선택 전 버튼 꺼짐 → 선택 → "Ver x.y.z 선택" → 확정 = 입력칸 채움(업데이트 시작 안 함), 닫기 = 변경 없음.</summary>
    private static void SelfFullHistory()
    {
        const string n = "S5 전체 내역 창";
        Probe p = SelfProbe("1.0.1", "0106", "0102", "0103", "0104", "0105", "0106");
        p.Load();

        // (가) 선택 → 확정
        UpdateHistoryViewModel? seen = null;
        string? beforeText = null, afterSelectText = null;
        bool? confirmBefore = null, confirmAfter = null;
        int closeRequests = 0;
        p.OnHistory = h =>
        {
            seen = h;
            h.CloseRequested += (_, _) => closeRequests++;
            confirmBefore = h.ConfirmCommand.CanExecute(null);
            beforeText = h.ConfirmText;
            UpdateEntryViewModel pick = h.Entries.First(e => e.DisplayVersion == "1.0.3");
            h.SelectCommand.Execute(pick);
            afterSelectText = h.ConfirmText;
            confirmAfter = h.ConfirmCommand.CanExecute(null);
            h.ConfirmCommand.Execute(null);
        };
        p.Vm.OpenFullHistoryCommand.Execute(null);
        Expect(n, "창 열림", seen is not null, "FullHistoryRequested 1회", seen is null ? "없음" : "열림", "§5.6");
        if (seen is null)
            return;
        Expect(n, "부제", seen.Subtitle == "Ver 1.0.1 이후 새 버전 5개 · 최신이 위", "Ver 1.0.1 이후 새 버전 5개 · 최신이 위", seen.Subtitle, "§5.6");
        Expect(n, "새 버전 전부 내림차순", Versions(seen.Entries) == "1.0.6,1.0.5,1.0.4,1.0.3,1.0.2", "1.0.6,1.0.5,1.0.4,1.0.3,1.0.2", Versions(seen.Entries), "§5.6(새 버전 전부)");
        Expect(n, "선택 전 버튼 꺼짐", confirmBefore == false && beforeText == UpdateHistoryViewModel.ConfirmTextNoSelection && beforeText == "이 버전 선택",
            "꺼짐, \"이 버전 선택\"", $"{confirmBefore}, \"{beforeText}\"", "§5.6·P48-5 지시");
        Expect(n, "선택 → 버튼 켜짐·문구", confirmAfter == true && afterSelectText == "Ver 1.0.3 선택", "켜짐, \"Ver 1.0.3 선택\"", $"{confirmAfter}, \"{afterSelectText}\"", "§5.6(\"Ver x.y.z 선택\")");
        Expect(n, "확정 → 창 닫기 요청·입력칸 채움", closeRequests == 1 && p.Vm.InputText == "1.0.3" && seen.ConfirmedDisplayVersion == "1.0.3",
            "닫기 1회, 입력 1.0.3", $"닫기 {closeRequests}회, 입력 {p.Vm.InputText}, 확정 {seen.ConfirmedDisplayVersion}", "§5.6");
        Expect(n, "확정 → 업데이트 시작 안 함", p.EngineCalls.Count == 0 && p.Questions.Count == 0 && p.ProgressOpen == 0,
            "엔진 0, 질문 0, 로딩창 0", $"엔진 {p.EngineCalls.Count}, 질문 {p.Questions.Count}, 로딩창 {p.ProgressOpen}", "§5.6(업데이트는 시작하지 않음)");

        // (나) 선택 후 닫기 → 변경 없음
        p.Vm.InputText = "1.0.5";
        p.OnHistory = h =>
        {
            h.SelectCommand.Execute(h.Entries.First(e => e.DisplayVersion == "1.0.2"));
            h.CloseCommand.Execute(null);
        };
        p.Vm.OpenFullHistoryCommand.Execute(null);
        Expect(n, "닫기 → 입력값 그대로", p.Vm.InputText == "1.0.5" && p.EngineCalls.Count == 0, "1.0.5, 엔진 0", $"{p.Vm.InputText}, 엔진 {p.EngineCalls.Count}", "§5.6(\"닫기\"는 변경 없음)");

        // (다) 전체 내역 창의 선택이 업데이트 창 카드 상태를 바꾸지 않음
        Expect(n, "업데이트 창 카드 선택 표시 독립", p.Vm.Entries.Count(e => e.IsSelected) == 1 && p.Vm.Entries.Single(e => e.IsSelected).DisplayVersion == "1.0.5",
            "1.0.5만 선택", string.Join(",", p.Vm.Entries.Where(e => e.IsSelected).Select(e => e.DisplayVersion)), "§5.6(입력값과 같은 카드만 강조)");
    }

    /// <summary>S6 — 계약 C6 Error 상태, PRD §5.1(실패 → 오류 + 다시 시도)·§7(respMessage 그대로 / 해석 불가 / 네트워크 두 줄).</summary>
    private static void SelfLoadFailures()
    {
        const string n = "S6 창 열기 실패";
        var cases = new (string label, RtmsOutcome outcome, string? code, string line1, string? line2, string prd)[]
        {
            ("거절 320", RtmsOutcome.Rejected("320", "프로그램 버전 정보 없음", 200, "application/json"), "320", "프로그램 버전 정보 없음", null, "§7(respMessage 그대로)"),
            ("형식 오류", RtmsOutcome.Malformed("respCode 없음", "<html>", 500, "text/html"), null, PrdMalformed, null, "§7(서버 응답을 해석할 수 없습니다)"),
            ("네트워크", RtmsOutcome.NetworkError("연결 거부"), null, PrdNetworkLine1, PrdNetworkLine2, "§7(창을 열 때 두 줄)"),
            ("시간 초과", RtmsOutcome.Timeout("15초"), null, PrdNetworkLine1, PrdNetworkLine2, "§7(네트워크 오류 / 시간 초과)"),
        };
        foreach ((string label, RtmsOutcome outcome, string? code, string line1, string? line2, string prd) in cases)
        {
            int calls = 0;
            bool fail = true;
            Probe p = new(V("1.0.1"), _ =>
            {
                calls++;
                return Task.FromResult(fail ? RtmsResult<VersionResponse>.Failed(outcome) : Ok(Response("0104", "0102", "0103", "0104")));
            }, FakeEngine(UpdateRunResultKind.HandedOff));
            p.Load();
            UpdateWindowViewModel v = p.Vm;
            bool msgOk = SameText(v.ErrorMessage, line1) && (line2 is null || SameText(v.ErrorHint, line2));
            Expect(n, $"{label} — Error 상태", v.State == UpdateWindowState.Error && v.ErrorRespCode == code && msgOk && v.ErrorTitle == "버전 정보를 가져오지 못했습니다",
                $"Error, 제목 \"버전 정보를 가져오지 못했습니다\", 코드 {code ?? "없음"}, \"{line1}\"{(line2 is null ? "" : $" + \"{line2}\"")}",
                $"{v.State}, \"{v.ErrorTitle}\", 코드 {v.ErrorRespCode ?? "없음"}, \"{v.ErrorMessage}\" + \"{v.ErrorHint}\"", prd + "·C6(Error)");
            Expect(n, $"{label} — 업데이트 꺼짐·다시 시도 켜짐", !v.CanUpdate && !v.UpdateCommand.CanExecute(null) && v.RetryCommand.CanExecute(null) && v.CloseCommand.CanExecute(null),
                "업데이트 꺼짐, 다시 시도·닫기 켜짐", $"업데이트 {v.UpdateCommand.CanExecute(null)}, 다시 시도 {v.RetryCommand.CanExecute(null)}, 닫기 {v.CloseCommand.CanExecute(null)}", "§5.1(\"다시 시도\" / \"닫기\")");
            fail = false;
            v.RetryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Expect(n, $"{label} — 다시 시도 → Available", v.State == UpdateWindowState.Available && calls == 2 && v.ErrorMessage.Length == 0 && v.InputText == "1.0.4",
                "Available, 조회 2회, 오류 문구 지움, 입력 1.0.4", $"{v.State}, 조회 {calls}회, \"{v.ErrorMessage}\", 입력 {v.InputText}", "§5.1");
        }

        // 조회 함수가 예외를 던져도 앱이 죽지 않고 Error 상태
        Probe px = new(V("1.0.1"), _ => throw new InvalidOperationException("테스트 예외"), FakeEngine(UpdateRunResultKind.HandedOff));
        px.Load();
        Expect(n, "조회 예외 → Error 상태", px.Vm.State == UpdateWindowState.Error && px.Vm.RetryCommand.CanExecute(null), "Error + 다시 시도", px.Vm.State.ToString(), "§5.1(실패하면 오류 상태)");
    }

    /// <summary>S7 — 계약 C6 업데이트 순서(고유번호 → 진행 중 거래 → 확인창 → Updating + 로딩창 → 엔진(지정, relaunchInTray=false) → 종료 요청), PRD §5.4·D11·D15.</summary>
    private static void SelfUpdateOrder()
    {
        const string n = "S7 업데이트 순서";

        // 고유번호 빈 값 3종 — 거래 판정도 묻지 않고 중단
        foreach (string? kiosk in new[] { null, "", "   " })
        {
            Probe p = SelfProbe("1.0.1", "0104", "0102", "0103", "0104");
            p.Kiosk = kiosk;
            p.Payment = true;
            p.Load();
            p.Update();
            AlertMessage? a = p.Alerts.LastOrDefault();
            Expect(n, $"고유번호 {(kiosk is null ? "null" : $"\"{kiosk}\"")} → Error", a is { Kind: AlertKind.Error } && a.Text == UpdateMessages.NoKioskIdMessage && SameText(a.Text, PrdNoKioskId),
                "Error, PRD §5.4-1 문구", a is null ? "알림 없음" : $"{a.Kind} \"{Flat(a.Text)}\"", "§5.4-1");
            Expect(n, $"고유번호 {(kiosk is null ? "null" : $"\"{kiosk}\"")} → 거래·질문·엔진 없음", p.PaymentChecks == 0 && p.Questions.Count == 0 && p.EngineCalls.Count == 0 && p.Vm.State == UpdateWindowState.Available,
                "거래 판정 0, 질문 0, 엔진 0, Available", $"{p.PaymentChecks}, {p.Questions.Count}, {p.EngineCalls.Count}, {p.Vm.State}", "C6(고유번호 → 거래 → 확인 순서)");
        }

        // 진행 중 거래
        Probe pp = SelfProbe("1.0.1", "0104", "0102", "0103", "0104");
        pp.Payment = true;
        pp.Load();
        pp.Update();
        AlertMessage? w = pp.Alerts.LastOrDefault();
        Expect(n, "진행 중 거래 → Warning", w is { Kind: AlertKind.Warning } && w.Text == UpdateMessages.PaymentInProgressMessage && SameText(w.Text, PrdPaymentInProgress),
            "Warning, \"결제 진행 중에는 업데이트할 수 없습니다.\"", w is null ? "알림 없음" : $"{w.Kind} \"{Flat(w.Text)}\"", "§5.1·§5.4-2");
        Expect(n, "진행 중 거래 → 질문·엔진 없음", pp.PaymentChecks == 1 && pp.Questions.Count == 0 && pp.EngineCalls.Count == 0,
            "거래 판정 1, 질문 0, 엔진 0", $"{pp.PaymentChecks}, {pp.Questions.Count}, {pp.EngineCalls.Count}", "§5.4-2·C6");

        // 정상 — 지정 버전 1.0.3, 예
        Probe ok = SelfProbe("1.0.1", "0104", "0102", "0103", "0104");
        ok.Load();
        ok.Vm.InputText = "1.0.3";
        ok.Update();
        Expect(n, "질문 1회 → 엔진 1회", ok.Questions.Count == 1 && ok.EngineCalls.Count == 1, "1/1", $"{ok.Questions.Count}/{ok.EngineCalls.Count}", "D15(확인창 1개)");
        (string? target, bool tray) call = ok.EngineCalls.FirstOrDefault();
        Expect(n, "엔진 인자 = 지정 0103, 일반 모드", call.target == "0103" && !call.tray, "Specific 0103, relaunchInTray=false",
            $"{call.target ?? "latest"}, relaunchInTray={call.tray}", "§3.2 2번(지정 버전 → 엔진이 ① 새로 발급)·§5.4-5·D11");
        Expect(n, "엔진 실행 중 상태", ok.Snap is { State: UpdateWindowState.Updating, CloseAllowed: false, UpdateCan: false, CloseCan: false, SelectCan: false, ProgressSet: true, ProgressOpenBefore: 1 },
            "Updating, 닫기 막힘, 명령 꺼짐, 로딩창 먼저 열림", ok.Snap?.ToString() ?? "엔진 안 불림", "C6(Updating + 로딩창 표시 요청 → 엔진)·§5.4-4·§5.4-7(취소 없음)");
        Expect(n, "로딩창 제목·부제", ok.Snap?.ProgressTitle == "프로그램을 업데이트하고 있습니다" && ok.Snap?.ProgressSubtitle == "Ver 1.0.1 → Ver 1.0.3 · 잠시 후 자동으로 다시 시작됩니다",
            "\"프로그램을 업데이트하고 있습니다\" / \"Ver 1.0.1 → Ver 1.0.3 · 잠시 후 자동으로 다시 시작됩니다\"",
            $"\"{ok.Snap?.ProgressTitle}\" / \"{ok.Snap?.ProgressSubtitle}\"", "§5.5(로딩창)·C7");
        Expect(n, "HandedOff → 앱 종료 요청 1회, 로딩창 닫기 없음", ok.Shutdown == 1 && ok.ProgressClose == 0 && ok.Alerts.Count == 0,
            "종료 1, 로딩창 닫기 0, 알림 0", $"종료 {ok.Shutdown}, 닫기 {ok.ProgressClose}, 알림 {ok.Alerts.Count}", "C6(HandedOff면 앱 종료 요청)");

        // 단계 매핑(C7) — 가짜 엔진이 단계를 차례로 보고
        Expect(n, "로딩창 단계 매핑", ok.Snap?.Steps == "1,2,2,3,3,3", "CheckingVersion 1, Downloading 2(×2), Verifying·Preparing·StartingInstall 3", ok.Snap?.Steps ?? "-", "C7");
        Expect(n, "내려받기 % 표시", ok.Snap?.Percent == "50%,100%", "50%,100%(512KB/1MB → 1MB/1MB)", ok.Snap?.Percent ?? "-", "§5.5(내려받기는 %·용량)·C7");
    }

    /// <summary>S8 — 계약 C8·PRD §7·D10·D16: 엔진 실패 종류 → Error 알림 문구, 로딩창 닫기, 원래 상태·입력값 유지.</summary>
    private static void SelfRunResultMessages()
    {
        const string n = "S8 엔진 결과";
        var cases = new (UpdateRunResultKind kind, RtmsOutcome? outcome, string constant, string prd, string prdRef)[]
        {
            (UpdateRunResultKind.ExtractFailed, null, UpdateMessages.PrepareFailedMessage, PrdPrepareFailed, "§7·D10"),
            (UpdateRunResultKind.PendingWriteFailed, null, UpdateMessages.PrepareFailedMessage, PrdPrepareFailed, "§7·D10"),
            (UpdateRunResultKind.HandoffFailed, null, UpdateMessages.PrepareFailedMessage, PrdPrepareFailed, "§7·D10"),
            (UpdateRunResultKind.VerificationFailed, null, UpdateMessages.VerificationFailedMessage, PrdVerificationFailed, "§7(크기·해시 불일치)"),
            (UpdateRunResultKind.Malformed, RtmsOutcome.Malformed("x", null, 200, "text/plain"), UpdateMessages.MalformedMessage, PrdMalformed, "§7(응답 형식 오류)"),
            (UpdateRunResultKind.NetworkError, RtmsOutcome.NetworkError("x"), UpdateMessages.NetworkErrorMessage, PrdNetworkAlert, "§7(업데이트 버튼 뒤 네트워크)"),
            (UpdateRunResultKind.Timeout, RtmsOutcome.Timeout("x"), UpdateMessages.NetworkErrorMessage, PrdNetworkAlert, "§7(시간 초과)"),
            (UpdateRunResultKind.Rejected, RtmsOutcome.Rejected("320", "프로그램 버전 정보 없음", 200, "multipart/form-data"), "프로그램 버전 정보 없음", "프로그램 버전 정보 없음", "§7(respMessage 그대로)"),
        };
        foreach ((UpdateRunResultKind kind, RtmsOutcome? outcome, string constant, string prd, string prdRef) in cases)
        {
            Probe p = SelfProbeWith(FakeEngine(kind, outcome), "1.0.1", "0104", "0102", "0103", "0104");
            p.Load();
            p.Vm.InputText = "1.0.2";
            p.Update();
            AlertMessage? a = p.Alerts.LastOrDefault();
            Expect(n, $"{kind} 문구", a is { Kind: AlertKind.Error } && a.Text == constant && SameText(a.Text, prd),
                $"Error \"{Flat(prd)}\"", a is null ? "알림 없음" : $"{a.Kind} \"{Flat(a.Text)}\"", prdRef);
            Expect(n, $"{kind} 복귀", p.ProgressOpen == 1 && p.ProgressClose == 1 && p.Shutdown == 0 && p.Vm.State == UpdateWindowState.Available
                                      && p.Vm.InputText == "1.0.2" && p.Vm.Progress is null && p.Vm.CanUpdate,
                "로딩창 열림·닫힘 1/1, 종료 0, Available, 입력 1.0.2 유지, 다시 누를 수 있음",
                $"{p.ProgressOpen}/{p.ProgressClose}, 종료 {p.Shutdown}, {p.Vm.State}, 입력 {p.Vm.InputText}, Progress {(p.Vm.Progress is null ? "null" : "있음")}, CanUpdate {p.Vm.CanUpdate}",
                "§5.4-6·D16");
        }

        // 엔진 예외 → 준비 실패 공통(D10)
        Probe px = SelfProbeWith((_, _, _, _) => throw new IOException("테스트 예외"), "1.0.1", "0104", "0102", "0103", "0104");
        px.Load();
        px.Update();
        AlertMessage? ax = px.Alerts.LastOrDefault();
        Expect(n, "엔진 예외 → 준비 실패 공통", ax is { Kind: AlertKind.Error } && ax.Text == UpdateMessages.PrepareFailedMessage && px.Vm.State == UpdateWindowState.Available && px.ProgressClose == 1,
            "Error 준비 실패 공통, Available, 로딩창 닫힘", ax is null ? "알림 없음" : $"{ax.Kind} \"{Flat(ax.Text)}\", {px.Vm.State}, 닫기 {px.ProgressClose}", "D10·D16");
    }

    /// <summary>S9 — PRD §5.4-3·D15: 확인창 1개, 상향·하향 첫 줄만 다름, 아니요면 엔진 0.</summary>
    private static void SelfConfirmQuestions()
    {
        const string n = "S9 확인창";
        foreach ((string input, bool down) in new[] { ("1.0.4", false), ("1.0.3", false), ("1.0.2", false), ("1.0.0", true) })
        {
            Probe p = SelfProbe("1.0.1", "0104", "0102", "0103", "0104");
            p.Answer = false;
            p.Load();
            p.Vm.InputText = input;
            p.Update();
            string q = p.Questions.FirstOrDefault() ?? "";
            string expected = down ? PrdConfirmDown(input) : PrdConfirmUp(input);
            Expect(n, $"{input} 문구", p.Questions.Count == 1 && SameText(q, expected), Flat(expected), Flat(q), "§5.4-3·D15");
            Expect(n, $"{input} 아니요 → 엔진 0, 상태 그대로", p.EngineCalls.Count == 0 && p.ProgressOpen == 0 && p.Vm.State == UpdateWindowState.Available && p.Vm.InputText == input && p.Alerts.Count == 0,
                "엔진 0, 로딩창 0, Available, 입력 그대로, 알림 0", $"{p.EngineCalls.Count}, {p.ProgressOpen}, {p.Vm.State}, {p.Vm.InputText}, {p.Alerts.Count}", "§5.4-3(예/아니오)");
        }

        // 최신 상태(UpToDate)에서 하향 — 입력 비어 있음·버튼 꺼짐 → 하향 입력은 허용
        Probe u = SelfProbe("1.0.4", "0104");
        u.Load();
        Expect(n, "최신 상태 — 입력 비어 있음·버튼 꺼짐", u.Vm.State == UpdateWindowState.UpToDate && u.Vm.InputText.Length == 0 && !u.Vm.CanUpdate && u.Vm.Entries.Count == 0,
            "UpToDate, 입력 \"\", 버튼 꺼짐, 내역 0", $"{u.Vm.State}, \"{u.Vm.InputText}\", {u.Vm.CanUpdate}, 내역 {u.Vm.Entries.Count}", "C6(UpToDate — 하향 입력만, 칸 비어 있음)");
        u.Vm.InputText = "1.0.2";
        u.Update();
        Expect(n, "최신 상태 — 하향 확인창", u.Vm.InputStatus == UpdateInputStatus.Downgrade && u.Questions.Count == 1 && SameText(u.Questions[0], PrdConfirmDown("1.0.2")),
            Flat(PrdConfirmDown("1.0.2")), $"{u.Vm.InputStatus} \"{Flat(u.Questions.FirstOrDefault() ?? "")}\"", "§5.3·§5.4-3");
    }

    /// <summary>S10 — P48-1 "LoadAsync 재진입 막기"·창이 닫힌 뒤 도착한 결과 무시, 닫기 버튼.</summary>
    private static void SelfReentryAndClosed()
    {
        const string n = "S10 재진입·닫힘";
        var gate = new TaskCompletionSource<RtmsResult<VersionResponse>>();
        int calls = 0;
        Probe p = new(V("1.0.1"), _ => { calls++; return gate.Task; }, FakeEngine(UpdateRunResultKind.HandedOff));
        Task first = p.Vm.LoadAsync();
        Task second = p.Vm.LoadAsync();
        Expect(n, "불러오는 중 재진입", calls == 1 && p.Vm.State == UpdateWindowState.Loading && second.IsCompleted, "조회 1회, Loading", $"{calls}회, {p.Vm.State}", "P48-1(LoadAsync 재진입 막기)·C6(Loading)");
        p.Vm.OnWindowClosed();
        gate.SetResult(Ok(Response("0104", "0102", "0103", "0104")));
        first.GetAwaiter().GetResult();
        Expect(n, "닫힌 뒤 결과 무시", p.Vm.State == UpdateWindowState.Loading, "Loading 그대로", p.Vm.State.ToString(), "P48-1(창이 닫힌 뒤 도착한 결과는 버림)");

        Probe c = SelfProbe("1.0.1", "0104", "0102", "0103", "0104");
        c.Load();
        c.Vm.CloseCommand.Execute(null);
        Expect(n, "닫기 버튼 → 창 닫기 요청", c.CloseReq == 1 && c.EngineCalls.Count == 0, "1회, 엔진 0", $"{c.CloseReq}회, 엔진 {c.EngineCalls.Count}", "§5.2(버튼 \"닫기\")");
    }

    /// <summary>
    /// S11 — CP1 L-4 회귀(development_plan.md "CP1 결과" L-4: 진행률 보고 빈도 제한 — 100ms 또는 % 변화 때만 반영, 마지막 값은 항상).
    /// 운영 받이와 같은 클래스를 시계만 주입해 만든다(<see cref="UpdateProgressViewModel.CreateSinkForTest"/>).
    /// </summary>
    private static void SelfProgressThrottle()
    {
        const string n = "S11 진행률 빈도 제한";
        const int count = 10000;
        const long total = count * 1000L; // 보고 1건 = 1000바이트, 마지막 보고 = 전체

        // (가) 시계가 멈춤 — 반영은 단계 진입 1 + % 변화(1~100%)만. 마지막 100%는 반드시.
        foreach ((string label, long stepTicks, int bound) in new[]
                 {
                     ("시계 멈춤", 0L, 1 + 100 + 1),
                     ("보고마다 1ms", TimeSpan.TicksPerMillisecond, 1 + 100 + count / 100 + 1),
                 })
        {
            var vm = new UpdateProgressViewModel(V("1.0.1"), V("1.0.4"), context: null);
            long now = 1_000_000_000L;
            long step = stepTicks;
            IProgress<UpdateProgress> sink = vm.CreateSinkForTest(() => now);
            sink.Report(new UpdateProgress(UpdateStage.CheckingVersion, "0104", null, null));
            int before = UpdateProgressViewModel.ForwardedCount(sink);
            for (int i = 1; i <= count; i++)
            {
                now += step;
                sink.Report(new UpdateProgress(UpdateStage.Downloading, "0104", i * 1000L, total));
            }
            int forwarded = UpdateProgressViewModel.ForwardedCount(sink) - before;
            Expect(n, $"{label} — 보고 {count}건 → 반영 수", forwarded > 0 && forwarded <= bound,
                $"{bound}건 이하(단계 진입 + % 변화{(stepTicks > 0 ? " + 100ms마다" : "")} + 마지막)", forwarded + "건", "CP1 L-4(100ms 또는 % 변화 때만)");
            Expect(n, $"{label} — 마지막 100% 반영", vm.PercentText == "100%" && vm.Percent == 100 && vm.CurrentStep == 2 && !vm.IsIndeterminate,
                "100%, 2단계, 채움 막대", $"{vm.PercentText}, {vm.CurrentStep}단계, 흐르는 막대={vm.IsIndeterminate}", "CP1 L-4(마지막 값은 항상)");

            // 다음 단계 보고는 항상 반영(단계 전환)
            sink.Report(new UpdateProgress(UpdateStage.Verifying, "0104", null, null));
            Expect(n, $"{label} — 단계 전환 반영", vm.CurrentStep == 3 && vm.PercentText.Length == 0 && vm.IsIndeterminate,
                "3단계 설치, % 없음, 흐르는 막대", $"{vm.CurrentStep}단계, \"{vm.PercentText}\", {vm.IsIndeterminate}", "C7·CP1 L-4(단계가 바뀌는 보고는 항상)");
        }

        // (나) 전체 크기를 모름 + 시계 멈춤 — % 변화가 없으니 단계 진입 1건 뒤로는 반영 안 함(1만 건이 UI로 가지 않음)
        var unknown = new UpdateProgressViewModel(V("1.0.1"), V("1.0.4"), context: null);
        long t0 = 5_000_000_000L;
        IProgress<UpdateProgress> us = unknown.CreateSinkForTest(() => t0);
        for (int i = 1; i <= count; i++)
            us.Report(new UpdateProgress(UpdateStage.Downloading, "0104", i * 1000L, null));
        int uf = UpdateProgressViewModel.ForwardedCount(us);
        Expect(n, "전체 모름·시계 멈춤 — 반영 수", uf >= 1 && uf <= 2, "1~2건(단계 진입)", uf + "건", "CP1 L-4");
        Expect(n, "전체 모름 — 흐르는 막대·% 없음", unknown.IsIndeterminate && unknown.PercentText.Length == 0 && unknown.CurrentStep == 2,
            "흐르는 막대, % 없음, 2단계", $"{unknown.IsIndeterminate}, \"{unknown.PercentText}\", {unknown.CurrentStep}", "§5.5(전체를 모르면 흐르는 막대)·C7");

        // (다) 운영 받이(실제 시계)도 1만 건이 그대로 가지 않고 마지막 100%는 반영
        var real = new UpdateProgressViewModel(V("1.0.1"), V("1.0.4"), context: null);
        IProgress<UpdateProgress> rs = real.ProgressSink;
        for (int i = 1; i <= count; i++)
            rs.Report(new UpdateProgress(UpdateStage.Downloading, "0104", i * 1000L, total));
        int rf = UpdateProgressViewModel.ForwardedCount(rs);
        Expect(n, "운영 받이 — 반영이 크게 줄고 100% 반영", rf > 0 && rf <= count / 10 && real.PercentText == "100%",
            $"{count / 10}건 이하, 마지막 100%", $"{rf}건, {real.PercentText}", "CP1 L-4");
    }

    /// <summary>S12 — PRD §5.6 "로딩창 용량 표시"(전체 1MB 미만은 KB 정수, 그 이상은 MB 소수 1자리). 경계값.</summary>
    private static void SelfSizeText()
    {
        const string n = "S12 용량 표시";
        const long KB = 1024, MB = 1024 * 1024;
        var exact = new (long got, long? total, string expected, string label)[]
        {
            (0, 40 * KB, "0 / 40 KB", "0 / 40KB"),
            (0, null, "0 KB", "0, 전체 모름"),
            (20 * KB, 40 * KB, "20 / 40 KB", "20/40KB"),
            (1023 * KB, 1023 * KB, "1023 / 1023 KB", "1023KB"),
            (MB, MB, "1.0 / 1.0 MB", "1MB"),
            (8493466, 20132659, "8.1 / 19.2 MB", "8.1/19.2MB"),
            (20 * KB, null, "20 KB", "전체 모름 KB"),
            (8493466, null, "8.1 MB", "전체 모름 MB"),
        };
        foreach ((long got, long? total, string expected, string label) in exact)
        {
            string actual = UpdateProgressViewModel.FormatSize(got, total);
            Expect(n, label, actual == expected, expected, actual, "§5.6(로딩창 용량 표시)");
        }

        // 1,048,575바이트(1MB - 1) — KB로 쓰면 반올림해 "1024 KB"가 되어 1MB와 구분이 안 된다. MB로 보인다(CP2 지시: 기대 = MB 표시).
        foreach ((long got, long? total, string label) in new (long, long?, string)[] { (1048575, 1048575, "1,048,575/1,048,575"), (524288, 1048575, "512KB/1,048,575"), (1048575, null, "1,048,575, 전체 모름") })
        {
            string actual = UpdateProgressViewModel.FormatSize(got, total);
            Expect(n, label + " → MB 표시", actual.EndsWith(" MB", StringComparison.Ordinal) && !actual.Contains("1024 KB"),
                "MB 표시(\"1024 KB\" 아님)", actual, "§5.6(로딩창 용량 표시)·CP2 L-1");
        }

        // 로딩창 ViewModel을 거친 표시(내려받기 단계)
        var vm = new UpdateProgressViewModel(V("1.0.1"), V("1.0.4"), context: null);
        vm.Apply(new UpdateProgress(UpdateStage.Downloading, "0104", 8493466, 20132659));
        Expect(n, "로딩창 — % · 용량", vm.PercentText == "42%" && vm.SizeText == "8.1 / 19.2 MB", "42% · 8.1 / 19.2 MB", $"{vm.PercentText} · {vm.SizeText}", "§5.5·§5.6·C7");
    }

    /// <summary>
    /// S13 — CP1 L-3 회귀(서버 문자열 정리: 제어 문자 → 공백, 길이 상한 + …, 토큰 모양 가림)·PRD §5.6 "내역 요약 줄"(서버 값은 200자에서 자름)·§8 로그 가리기.
    /// 상세 줄 분리는 유지되고(P48-1 표), 머리 기호는 원문 그대로 남는다(8차 계약 C27 — 이전 V1 기록 P48-1 "머리표 "- "만 뗌"을 대체). 탭은 공백 4칸.
    /// </summary>
    private static void SelfServerTextSanitize()
    {
        const string n = "S13 서버 문자열 정리";
        const string jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIwMTAwMDAxNjAwMDBHSVJPIn0.c2lnbmF0dXJlLXRlc3Q";

        var ctl = new UpdateEntryViewModel(V("1.0.2"), "요약\t탭\u0007벨\r\n줄", "- 상세\t탭\u0001\r\n- 둘째", false);
        Expect(n, "요약 제어 문자 → 공백", ctl.Summary == "요약 탭 벨  줄" && !ctl.Summary.Any(char.IsControl),
            "\"요약 탭 벨  줄\"(제어 문자 없음)", $"\"{ctl.Summary}\"", "CP1 L-3(제어 문자 정리)·§8");
        Expect(n, "상세 줄 분리 유지 + 탭 → 공백 4칸 + 줄 안 제어 문자 → 공백", string.Join("|", ctl.DetailLines) == "- 상세    탭|- 둘째" && !ctl.DetailLines.Any(l => l.Any(char.IsControl)),
            "- 상세····탭|- 둘째", string.Join("|", ctl.DetailLines).Replace(" ", "·"), "P48-1 표(줄 분리)·CP1 L-3·계약 C27");

        string longText = new string('가', 250);
        var lng = new UpdateEntryViewModel(V("1.0.2"), longText, "- " + new string('나', 250), false);
        Expect(n, "요약 200자 + …", lng.Summary.Length == 201 && lng.Summary.EndsWith("…", StringComparison.Ordinal) && lng.Summary.Substring(0, 200) == longText.Substring(0, 200),
            "201자(200 + …)", $"{lng.Summary.Length}자, 끝 \"{lng.Summary.Substring(Math.Max(0, lng.Summary.Length - 2))}\"", "§5.6(서버 값은 200자에서 자름)·CP1 L-3");
        string d0 = lng.DetailLines.FirstOrDefault() ?? "";
        Expect(n, "상세 한 줄 200자 + …(머리표 포함)", d0.Length == 201 && d0.EndsWith("…", StringComparison.Ordinal) && d0.StartsWith("- 나", StringComparison.Ordinal),
            "201자(200 + …), \"- 나\"로 시작", $"{d0.Length}자", "CP1 L-3(길이 상한)·계약 C27");
        var exact200 = new UpdateEntryViewModel(V("1.0.2"), new string('다', 200), "", false);
        Expect(n, "요약 정확히 200자 → 그대로", exact200.Summary.Length == 200 && !exact200.Summary.EndsWith("…", StringComparison.Ordinal), "200자, … 없음", exact200.Summary.Length + "자", "§5.6");

        var tok = new UpdateEntryViewModel(V("1.0.2"), "요약 " + jwt, "- 상세 token=" + "abcdefghijklmnopqrstuvwxyz0123\r\n- Bearer " + jwt, false);
        bool summaryMasked = !tok.Summary.Contains(jwt) && tok.Summary.Contains(jwt.Substring(0, 10) + "…");
        bool detailMasked = tok.DetailLines.Count == 2 && !tok.DetailLines.Any(l => l.Contains(jwt) || l.Contains("abcdefghijklmnopqrstuvwxyz0123"));
        Expect(n, "토큰 모양 가림(요약)", summaryMasked, $"원문 없음, \"{jwt.Substring(0, 10)}…\"", $"\"{tok.Summary}\"", "CP1 L-3·§8(토큰 앞 10자 + …)");
        Expect(n, "토큰 모양 가림(상세 — token= 값·Bearer 값)", detailMasked, "원문 없음, 2줄 유지", string.Join("|", tok.DetailLines), "CP1 L-3·§8");

        var sym = new UpdateEntryViewModel(V("1.0.2"), "요약", "-5% 할인 적용\r\n- -5% 표기\r\n• 점 머리표\r\n* 별 머리표\r\n-", false);
        Expect(n, "머리 기호 원문 그대로(떼지 않음)", string.Join("|", sym.DetailLines) == "-5% 할인 적용|- -5% 표기|• 점 머리표|* 별 머리표|-",
            "-5% 할인 적용|- -5% 표기|• 점 머리표|* 별 머리표|-", string.Join("|", sym.DetailLines), "계약 C27(서버 원문 그대로 — 이전 V1 기록 P48-1 머리표 떼기 대체)·P48-1 표(빈 줄 제거)");
    }

    // ==================================================================
    // mock — 가짜 서버(운영 RtmsClient·UpdateEngine)
    // ==================================================================

    internal static bool RunMock() => RunMock(18080);

    internal static bool RunMock(int port)
    {
        _prefix = MockPrefix;
        _passed = 0;
        _failed = 0;
        _baseUrl = $"http://127.0.0.1:{port}";

        FileLogger.Info($"{_prefix} 시작 — 가짜 서버 {_baseUrl}");
        if (!Ping())
        {
            FileLogger.Error(LogCategory.App,
                $"{_prefix} ★ 가짜 서버 {_baseUrl}에 연결할 수 없습니다. 가짜 서버를 먼저 실행하세요(" +
                $@"src\KFTCTaxCAP.RtmsMock\bin\Debug\net48\KFTCTaxCAP.RtmsMock.exe --port {port} --start — 그다음 --update-ui-test mock 다시 실행)");
            FileLogger.Info($"{_prefix} [전체] 완료 — 종합=실패(가짜 서버 없음)");
            return false;
        }

        Dictionary<string, object> info = GetInfo();
        long originalLength = ToLong(info, "fileLength");
        string originalSha = (GetString(info, "fileSha256") ?? string.Empty).ToLowerInvariant();
        string originalVersions = string.Join(",", GetList(info, "versions").Select(o => o?.ToString()));
        FileLogger.Info($"{_prefix} 가짜 서버 정보 — 파일 {originalLength}바이트, 버전 표 {originalVersions}");

        string root = NewTestRoot();
        _realKeyExistedAtStart = RealUpdateKeyExists();
        Dictionary<string, string> realBefore = SnapshotRealUpdateKey();
        var ctx = new MockContext(root);
        Directory.CreateDirectory(ctx.AppDir);
        Directory.CreateDirectory(ctx.NoUpdaterDir);
        FileLogger.Info($"{_prefix} 테스트 폴더 {root}, 테스트 레지스트리 HKCU\\{TestKeyPath}, 실제 UPDATE 키 {(_realKeyExistedAtStart ? "있음" : "없음")}");

        var results = new List<(string name, bool ok, long ms)>();
        void Run(string name, Action body)
        {
            int before = _failed;
            UpdateCoordination.ResetForTest();
            var sw = Stopwatch.StartNew();
            try
            {
                body();
            }
            catch (Exception ex)
            {
                Fail(name, "예외 없이 결과 반환", $"예외 {ex.GetType().Name}: {ex.Message}", "§7");
            }
            finally
            {
                ctx.Store.TryClearPending(out _);
                ctx.Store.TryClearInstallResultAndTrigger(out _);
                TryDeleteChildren(ctx.BaseDir);
                TryDeleteChildren(ctx.TempRoot);
                TryControl("/__mock/versions?set=" + BaseVersions); // 다음 시나리오는 기본 표에서
            }
            sw.Stop();
            bool ok = _failed == before;
            results.Add((name, ok, sw.ElapsedMilliseconds));
            FileLogger.Info($"{_prefix} [{name}] 시나리오 {(ok ? "통과" : "실패")} — 경과 {sw.ElapsedMilliseconds}ms");
        }

        try
        {
            DeleteTestKey();
            UploadFile(ctx.GoodZip);
            // 기본 버전 표(0102·0103·0104)에서 시작 — 실행한 가짜 서버가 --versions로 줄여 띄웠어도 같은 기준으로 돌린다(끝에 원래 표로 되돌림).
            SetVersions(BaseVersions);

            Run("#2 normal 창 열기", () => Mock2Open(ctx));
            Run("#3 최신으로 업데이트", () => Mock3UpdateLatest(ctx));
            Run("#4 지정 상향·하향", () => Mock4Specific(ctx));
            Run("#5 확인창 아니오", () => Mock5No(ctx));
            Run("#6 토큰 만료", () => Mock6TokenExpired(ctx));
            Run("#7 download-320", () => Mock7Download320(ctx));
            Run("#8 token-text-error", () => Mock8TokenTextError(ctx));
            Run("#9 hash·size-mismatch", () => Mock9Mismatch(ctx));
            Run("#10 연결 거부·delay → 다시 시도", () => Mock10Retry(ctx));
            Run("#11 고유번호 빈 값", () => Mock11NoKiosk(ctx));
            Run("#12 진행 중 거래", () => Mock12Payment(ctx));
            Run("#13 최신 = 현재", () => Mock13UpToDate(ctx));
            Run("#14 핸드오프 실패", () => Mock14HandoffFailed(ctx));
            Run("#15 ② 내역 불일치", () => Mock15ListInconsistent(ctx));
        }
        finally
        {
            TryControl("/__mock/reset");
            TryControl("/__mock/versions?restore=1");
            try
            {
                RestoreUploadedFile();
            }
            catch (Exception ex)
            {
                FileLogger.Error(LogCategory.App, $"{_prefix} ★ 가짜 서버 파일 되돌리기 실패: {ex.GetType().Name}: {ex.Message}");
            }
            DeleteTestKey();
            UpdateCoordination.ResetForTest();
            DeleteTestRoot(root);
        }

        Run("뒷정리", () =>
        {
            ExpectCleanState("뒷정리", root, realBefore);
            Dictionary<string, object> after = GetInfo();
            long afterLength = ToLong(after, "fileLength");
            string afterSha = (GetString(after, "fileSha256") ?? string.Empty).ToLowerInvariant();
            string afterVersions = string.Join(",", GetList(after, "versions").Select(o => o?.ToString()));
            Expect("뒷정리", "가짜 서버 ③ 파일·버전 표 원래대로", afterLength == originalLength && afterSha == originalSha && afterVersions == originalVersions,
                $"{originalLength}바이트 {originalSha}, 표 {originalVersions}", $"{afterLength}바이트 {afterSha}, 표 {afterVersions}", "P48-5(끝나면 원래대로)");
        });

        bool allPassed = _failed == 0;
        FileLogger.Info(
            $"{_prefix} [Phase48 P48-5] 완료 — " +
            string.Join(", ", results.Select(r => $"{r.name.Split(' ')[0]}={(r.ok ? "통과" : "실패")}({r.ms}ms)")) +
            $" | 시나리오 {results.Count}개(통과 {results.Count(r => r.ok)}, 실패 {results.Count(r => !r.ok)}), " +
            $"검사 {_passed + _failed}건(통과 {_passed}, 실패 {_failed}), 종합={(allPassed ? "통과" : "실패")}");
        return allPassed;
    }

    private sealed class MockContext
    {
        internal MockContext(string root)
        {
            Root = root;
            BaseDir = Path.Combine(root, "update base");
            TempRoot = Path.Combine(root, "temp root");
            AppDir = Path.Combine(root, "app dir");
            AppExe = Path.Combine(AppDir, "KFTCTaxCAP.exe");
            NoUpdaterDir = Path.Combine(root, "no updater");
            Store = new UpdatePendingStore(TestKeyPath);
            Extractor = new UpdatePackageExtractor(BaseDir);
            Pid = Process.GetCurrentProcess().Id;
            GoodZip = MakeZip(("KFTCTaxCAP_Setup_1.0.4.exe", "MZ-update-ui-test 설치 파일(가짜)"), ("docs/readme.txt", "update-ui-test"));
        }

        internal string Root { get; }
        internal string BaseDir { get; }
        internal string TempRoot { get; }
        internal string AppDir { get; }
        internal string AppExe { get; }
        internal string NoUpdaterDir { get; }
        internal UpdatePendingStore Store { get; }
        internal UpdatePackageExtractor Extractor { get; }
        internal int Pid { get; }
        internal byte[] GoodZip { get; }

        /// <summary>다음 엔진 실행에 쓸 핸드오프 — 기본 기록만(<see cref="HandoffMode.RecordOnly"/>), #14만 바꾼다.</summary>
        internal Func<UpdaterHandoff> Handoff { get; set; } = null!;

        internal UpdaterHandoff RecordHandoff() =>
            new(HandoffMode.RecordOnly, AppExe, null, TempRoot, Pid, UpdaterHandoff.DefaultReadyTimeout, null);

        internal UpdaterHandoff FailingHandoff() =>
            new(HandoffMode.Launch, AppExe, NoUpdaterDir, TempRoot, Pid, TimeSpan.FromSeconds(10), null);

        /// <summary>
        /// 운영 엔진 조립(실행마다 새로 — 운영 <see cref="UpdateWindowViewModel.DefaultRunEngineAsync"/>와 같음): 가짜 서버 주소, 테스트 압축 해제 폴더·
        /// 레지스트리 하위 키, 현재 버전 = 창의 현재 버전. 엔진 쪽 설정(고유번호·VAN Mode)은 테스트 값(실제 가맹점 설정을 읽지 않음).
        /// </summary>
        internal Func<UpdateTarget, bool, IProgress<UpdateProgress>, CancellationToken, Task<UpdateRunResult>> Engine(RtmsVersion current) =>
            (target, tray, progress, ct) =>
                new UpdateEngine(() => new ShopSettings { KioskId = TestKioskId, VanMode = "OT" }, _ => _baseUrl, current.ToCode(), Extractor, Store, (Handoff ?? RecordHandoff)())
                    .RunAsync(target, tray, progress, ct, UpdateTrigger.Manual); // 운영과 같이 수동(계약 C24)

        /// <summary>①→② — 운영 <see cref="UpdateWindowViewModel.DefaultQueryVersionAsync"/>와 같은 순서, 주소만 가짜 서버(또는 <paramref name="baseUrl"/>).</summary>
        internal static Func<CancellationToken, Task<RtmsResult<VersionResponse>>> Query(RtmsVersion current, Func<string> baseUrl) =>
            async ct =>
            {
                var client = new RtmsClient(baseUrl());
                RtmsResult<TokenResponse> token = await client.IssueTokenAsync(ct).ConfigureAwait(false);
                if (token.Value is null)
                    return RtmsResult<VersionResponse>.Failed(token.Outcome);
                return await client.GetVersionAsync(token.Value.Token, current.ToCode(), ct).ConfigureAwait(false);
            };

        internal Probe NewProbe(string current, Func<string>? baseUrl = null)
        {
            RtmsVersion cur = V(current);
            Handoff = RecordHandoff;
            return new Probe(cur, Query(cur, baseUrl ?? (() => _baseUrl)), Engine(cur));
        }
    }

    /// <summary>#2 — 창 열기: Available, 최신 1.0.4, 내역 3개 내림차순, 입력 기본값 1.0.4, 요청 ①②(PRD §5.1·§5.2·§5.3·§3.2 1번).</summary>
    private static void Mock2Open(MockContext ctx)
    {
        const string n = "#2 창 열기";
        Prepare("normal");
        Probe p = ctx.NewProbe("1.0.1");
        p.Load();
        UpdateWindowViewModel v = p.Vm;
        Expect(n, "상태", v.State == UpdateWindowState.Available, "Available", v.State.ToString(), "§5.1·C6");
        Expect(n, "현재·최신", v.CurrentVersionText == "Ver 1.0.1" && v.LatestVersionText == "Ver 1.0.4", "Ver 1.0.1 / Ver 1.0.4", $"{v.CurrentVersionText} / {v.LatestVersionText}", "§5.2");
        Expect(n, "내역 3개 내림차순", Versions(v.Entries) == "1.0.4,1.0.3,1.0.2" && v.LatestEntry?.IsLatest == true, "1.0.4(최신),1.0.3,1.0.2", Versions(v.Entries), "§5.2");
        Expect(n, "새 버전 3개 → 링크 없음", v.NewVersionCount == 3 && !v.HasHiddenEntries && v.FullHistoryLinkText.Length == 0 && !v.OpenFullHistoryCommand.CanExecute(null),
            "3개, 숨김 0, 링크 없음", $"{v.NewVersionCount}개, 숨김 {v.HiddenEntryCount}, \"{v.FullHistoryLinkText}\"", "§5.6(새 버전 4개 이상일 때만)");
        string detail = v.LatestEntry is null ? "-" : string.Join("|", v.LatestEntry.DetailLines);
        Expect(n, "최신 카드 상세 4줄", detail == "- KFTCTaxCAP 104 버전 설명 Test1|- KFTCTaxCAP 104 버전 설명 Test2|- KFTCTaxCAP 104 버전 설명 Test3|- KFTCTaxCAP 104 버전 설명 Test4",
            "가짜 서버 0104 progDetail 4줄(원문 그대로 — 머리표 유지)", detail, "§3.3(줄 단위)·§5.6(최신 카드 상세 전부)·계약 C27");
        Expect(n, "입력 기본값", v.InputText == "1.0.4" && v.InputStatus == UpdateInputStatus.Latest && v.InputMessage == C6Latest("1.0.4") && v.CanUpdate,
            "1.0.4, Latest, 업데이트 켜짐", $"{v.InputText}, {v.InputStatus}, \"{v.InputMessage}\", {v.CanUpdate}", "§5.3·C6");
        List<RecordedRequest> reqs = GetRequests();
        RecordedRequest? ver = reqs.FirstOrDefault(r => r.Api == "version");
        Expect(n, "요청 ①②", ApiSeq(reqs) == "token,version" && ver is not null && ver.Query.Contains("prog_ver_code=0101") && IsBearer(ver.Authorization),
            "token,version(② prog_ver_code=0101, Bearer)", $"{ApiSeq(reqs)} {ver?.Query}", "§5.1(창이 열리면 ①→②)·§3.2 1번");
        Expect(n, "엔진 호출 없음", p.EngineCalls.Count == 0, "0", p.EngineCalls.Count.ToString(CultureInfo.InvariantCulture), "§5.1");
    }

    /// <summary>#3 — 최신으로 업데이트(예): 엔진 지정 0104, ① 새로 발급(①② / ①③, 다른 토큰), relaunchInTray=false, 핸드오프 기록, 앱 종료 요청 1회.</summary>
    private static void Mock3UpdateLatest(MockContext ctx)
    {
        const string n = "#3 최신으로 업데이트";
        Prepare("normal");
        Probe p = ctx.NewProbe("1.0.1");
        p.Load();
        p.Update();
        (string? target, bool tray) call = p.EngineCalls.FirstOrDefault();
        Expect(n, "확인창 상향 문구", p.Questions.Count == 1 && SameText(p.Questions[0], PrdConfirmUp("1.0.4")), Flat(PrdConfirmUp("1.0.4")), Flat(p.Questions.FirstOrDefault() ?? ""), "§5.4-3");
        Expect(n, "엔진 지정 0104, 일반 모드", p.EngineCalls.Count == 1 && call.target == "0104" && !call.tray, "1회, Specific 0104, relaunchInTray=false",
            $"{p.EngineCalls.Count}회, {call.target ?? "latest"}, {call.tray}", "§3.2 2번·§5.4-4·§5.4-5·D11");
        UpdateRunResult? res = p.LastResult;
        Expect(n, "핸드오프 기록", res is { IsHandedOff: true } && res.Handoff is { RecordedOnly: true } && (res.Handoff.Arguments ?? "").Contains(" --mode normal --target 0104 "),
            "HandedOff(기록만), --mode normal --target 0104", res is null ? "결과 없음" : $"{res.Kind} {res.Handoff?.Arguments}", "§4.2 4단계·§5.4-5·D11");
        Expect(n, "앱 종료 요청 1회", p.Shutdown == 1 && p.ProgressOpen == 1 && p.ProgressClose == 0 && p.Alerts.Count == 0,
            "종료 1, 로딩창 열기 1·닫기 0, 알림 0", $"{p.Shutdown}, {p.ProgressOpen}/{p.ProgressClose}, {p.Alerts.Count}", "C6(HandedOff면 앱 종료 요청)");
        Expect(n, "로딩창 마지막 단계 = 3 설치", p.Vm.Progress?.CurrentStep == 3, "3", p.Vm.Progress?.CurrentStep.ToString(CultureInfo.InvariantCulture) ?? "Progress 없음", "C7(StartingInstall → 3)");
        Expect(n, "로딩창 단계 순서", p.Snap?.StepsDistinct == "1,2,3", "1,2,3(버전 확인 → 내려받기 → 설치)", p.Snap?.StepsDistinct ?? "-", "C7");
        Expect(n, "PENDING_VER = 0104(테스트 키)", ctx.Store.ReadPending().VerCode == "0104", "0104", ctx.Store.ReadPending().ToString(), "§4.2 3단계");
        UpdateTrigger trigger = ctx.Store.ReadTrigger(out string? triggerRaw);
        Expect(n, "PENDING_TRIGGER = manual(테스트 키)", trigger == UpdateTrigger.Manual && triggerRaw == UpdatePendingStore.TriggerManualText,
            "\"manual\"", $"{trigger} 원문 {triggerRaw ?? "없음"}", "C24(수동 업데이트 → 새 앱은 알림창)");
        ExpectFreshToken(n);
    }

    /// <summary>#4 — 지정 1.0.2 / 하향 1.0.0(버전 표에 0100 추가): 확인창 상향·하향 구분, ③ prog_ver_code 0102·0100.</summary>
    private static void Mock4Specific(MockContext ctx)
    {
        const string n = "#4 지정 상향·하향";
        SetVersions("0100,0102,0103,0104");
        foreach ((string input, bool down, string code) in new[] { ("1.0.2", false, "0102"), ("1.0.0", true, "0100") })
        {
            Prepare("normal");
            ctx.Store.TryClearPending(out _);
            Probe p = ctx.NewProbe("1.0.1");
            p.Load();
            p.Vm.InputText = input;
            Expect(n, $"{input} 입력 상태", p.Vm.InputStatus == (down ? UpdateInputStatus.Downgrade : UpdateInputStatus.Upgrade) && p.Vm.CanUpdate,
                $"{(down ? "Downgrade" : "Upgrade")}, 버튼 켜짐", $"{p.Vm.InputStatus}, {p.Vm.CanUpdate}", "§5.3");
            p.Update();
            string expected = down ? PrdConfirmDown(input) : PrdConfirmUp(input);
            Expect(n, $"{input} 확인창", p.Questions.Count == 1 && SameText(p.Questions[0], expected), Flat(expected), Flat(p.Questions.FirstOrDefault() ?? ""), "§5.3·§5.4-3·D15");
            List<RecordedRequest> reqs = GetRequests();
            RecordedRequest? dl = reqs.FirstOrDefault(r => r.Api == "download");
            // Phase 50 P50-3: ③ 요청 값은 쿼리 문자열(본문 없음 — PRD §3.4, 서버팀 확인 2026-11-04·커밋 9ed0c1e)이라 JSON 본문 대신 쿼리에서 읽는다.
            Expect(n, $"{input} ③ prog_ver_code", dl is not null && QueryField(dl.Query, "prog_ver_code") == code && dl.Body.Length == 0
                                                  && ApiSeq(reqs) == "token,version,token,download",
                $"쿼리 prog_ver_code={code}, 본문 없음, token,version,token,download",
                $"{(dl is null ? "③ 없음" : $"쿼리 prog_ver_code={QueryField(dl.Query, "prog_ver_code") ?? "없음"}, 본문 {dl.Body.Length}자")}, {ApiSeq(reqs)}",
                "§3.4(받을 버전, 쿼리 문자열·본문 없음)·§3.2 2번");
            Expect(n, $"{input} 핸드오프 → 종료 요청", p.LastResult is { IsHandedOff: true } && p.Shutdown == 1, "HandedOff, 종료 1", $"{p.LastResult?.Kind}, {p.Shutdown}", "§5.4");
            TryDeleteChildren(ctx.BaseDir);
            TryDeleteChildren(ctx.TempRoot);
        }
    }

    /// <summary>#5 — 확인창 아니요: 엔진 0, 상태 그대로, ③ 요청 0.</summary>
    private static void Mock5No(MockContext ctx)
    {
        const string n = "#5 아니오";
        Prepare("normal");
        Probe p = ctx.NewProbe("1.0.1");
        p.Answer = false;
        p.Load();
        p.Update();
        Expect(n, "엔진 0, 상태 그대로", p.Questions.Count == 1 && p.EngineCalls.Count == 0 && p.ProgressOpen == 0 && p.Vm.State == UpdateWindowState.Available && p.Vm.InputText == "1.0.4" && p.Vm.CanUpdate,
            "질문 1, 엔진 0, 로딩창 0, Available, 입력 1.0.4, 버튼 켜짐", $"{p.Questions.Count}, {p.EngineCalls.Count}, {p.ProgressOpen}, {p.Vm.State}, {p.Vm.InputText}, {p.Vm.CanUpdate}", "§5.4-3");
        Expect(n, "요청 ①②만", ApiSeq(GetRequests()) == "token,version", "token,version", ApiSeq(GetRequests()), "§5.4-3(아니요면 진행 안 함)");
    }

    /// <summary>#6 — 창을 연 뒤 토큰 만료(<c>/__mock/expire-tokens</c>) → 업데이트: 새 토큰으로 ③ 성공(PRD §3.2 2번 — 버튼에서 ① 새로 발급).</summary>
    private static void Mock6TokenExpired(MockContext ctx)
    {
        const string n = "#6 토큰 만료";
        Prepare("normal");
        Probe p = ctx.NewProbe("1.0.1");
        p.Load();
        GetControl("/__mock/expire-tokens");
        p.Update();
        Expect(n, "③ 성공(핸드오프)", p.LastResult is { IsHandedOff: true } && p.Shutdown == 1 && p.Alerts.Count == 0, "HandedOff, 종료 1, 알림 0",
            $"{p.LastResult?.ToString() ?? "결과 없음"}, 종료 {p.Shutdown}, 알림 {p.Alerts.Count}", "§3.2 2번(창을 열 때 받은 토큰을 다시 쓰지 않음)");
        ExpectFreshToken(n);

        // 창을 열 때 받은 토큰(② Bearer)을 그대로 쓰면 만료로 실패한다 — 버튼에서 새로 받는 이유(PRD §3.2) 확인.
        RecordedRequest? ver = GetRequests().FirstOrDefault(r => r.Api == "version");
        if (ver?.Authorization is string auth && IsBearer(auth))
        {
            RtmsResult<VersionResponse> reuse = new RtmsClient(_baseUrl).GetVersionAsync(auth.Substring(7), "0101", CancellationToken.None).GetAwaiter().GetResult();
            Expect(n, "창 열 때 토큰 재사용 → 실패", !reuse.Outcome.IsSuccess, "실패(만료 토큰)", reuse.Outcome.Kind + " " + reuse.Outcome.RespCode, "§3.2 2번(만료로 실패)");
        }
        else
        {
            Fail(n, "② Bearer 기록 있음", "없음", "§3.2");
        }
    }

    /// <summary>#7 — <c>download-320</c>: 실패, 로딩창 닫기, Available 복귀·입력값 유지, Error "프로그램 버전 정보 없음".</summary>
    private static void Mock7Download320(MockContext ctx)
    {
        const string n = "#7 download-320";
        Prepare("download-320");
        Probe p = ctx.NewProbe("1.0.1");
        p.Load();
        p.Vm.InputText = "1.0.3";
        p.Update();
        AlertMessage? a = p.Alerts.LastOrDefault();
        Expect(n, "Error 문구", a is { Kind: AlertKind.Error } && a.Text == "프로그램 버전 정보 없음", "Error \"프로그램 버전 정보 없음\"", a is null ? "알림 없음" : $"{a.Kind} \"{Flat(a.Text)}\"",
            "§7(respMessage 그대로)·§3.4 오류 응답 예");
        ExpectRestored(n, p, "1.0.3", ctx);
        Expect(n, "요청(재시도 없음)", ApiSeq(GetRequests()) == "token,version,token,download", "token,version,token,download", ApiSeq(GetRequests()), "§3.1.1(재시도하지 않음)");
    }

    /// <summary>#8 — ① <c>token-text-error</c>(창 열기): Error 상태 "서버 응답을 해석할 수 없습니다", ② 요청 없음.</summary>
    private static void Mock8TokenTextError(MockContext ctx)
    {
        const string n = "#8 token-text-error";
        Prepare("token-text-error");
        Probe p = ctx.NewProbe("1.0.1");
        p.Load();
        UpdateWindowViewModel v = p.Vm;
        Expect(n, "Error 상태 문구", v.State == UpdateWindowState.Error && SameText(v.ErrorMessage, PrdMalformed) && v.ErrorMessage == UpdateMessages.MalformedMessage && v.ErrorRespCode is null,
            $"Error \"{PrdMalformed}\", 응답코드 없음", $"{v.State} \"{v.ErrorMessage}\", 코드 {v.ErrorRespCode ?? "없음"}", "§7(응답 형식 오류)·§3.1.1");
        Expect(n, "다시 시도·닫기 켜짐, 업데이트 꺼짐", v.RetryCommand.CanExecute(null) && v.CloseCommand.CanExecute(null) && !v.UpdateCommand.CanExecute(null),
            "켜짐/켜짐/꺼짐", $"{v.RetryCommand.CanExecute(null)}/{v.CloseCommand.CanExecute(null)}/{v.UpdateCommand.CanExecute(null)}", "§5.1");
        Expect(n, "요청 ①만", ApiSeq(GetRequests()) == "token", "token", ApiSeq(GetRequests()), "§3.1.1(① 실패면 ② 없음)");
    }

    /// <summary>#9 — <c>hash-mismatch</c>(·<c>size-mismatch</c>): "내려받은 파일이 올바르지 않습니다", 복귀, 대기·압축 해제 없음.</summary>
    private static void Mock9Mismatch(MockContext ctx)
    {
        const string n = "#9 검증 실패";
        foreach (string scenario in new[] { "hash-mismatch", "size-mismatch" })
        {
            Prepare(scenario);
            Probe p = ctx.NewProbe("1.0.1");
            p.Load();
            p.Update();
            AlertMessage? a = p.Alerts.LastOrDefault();
            Expect(n, $"{scenario} 문구", a is { Kind: AlertKind.Error } && a.Text == UpdateMessages.VerificationFailedMessage && SameText(a.Text, PrdVerificationFailed),
                $"Error \"{PrdVerificationFailed}\"", a is null ? "알림 없음" : $"{a.Kind} \"{Flat(a.Text)}\"", "§7(크기·해시 불일치)");
            ExpectRestored(n + " " + scenario, p, "1.0.4", ctx);
            Expect(n, $"{scenario} 압축 해제 없음", CountEntries(ctx.BaseDir) == 0, "0", CountEntries(ctx.BaseDir).ToString(CultureInfo.InvariantCulture), "§8(검증 통과 전 실행 안 함)");
        }
    }

    /// <summary>#10 — 연결 거부 / <c>delay</c>(①이 15초 제한보다 늦음): Error 상태(네트워크 두 줄) → normal로 바꾼 뒤 다시 시도 → Available.</summary>
    private static void Mock10Retry(MockContext ctx)
    {
        const string n = "#10 다시 시도";

        // (가) 연결 거부 — 비어 있는 포트
        Prepare("normal");
        string url = "http://127.0.0.1:" + FreePort().ToString(CultureInfo.InvariantCulture);
        Probe p = ctx.NewProbe("1.0.1", () => url);
        p.Load();
        Expect(n, "연결 거부 → Error 네트워크", p.Vm.State == UpdateWindowState.Error && SameText(p.Vm.ErrorMessage, PrdNetworkLine1) && SameText(p.Vm.ErrorHint, PrdNetworkLine2),
            $"Error \"{PrdNetworkLine1}\" + \"{PrdNetworkLine2}\"", $"{p.Vm.State} \"{p.Vm.ErrorMessage}\" + \"{p.Vm.ErrorHint}\"", "§7(창을 열 때 네트워크 오류)");
        url = _baseUrl;
        p.Vm.RetryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Expect(n, "연결 거부 → 다시 시도 → Available", p.Vm.State == UpdateWindowState.Available && p.Vm.InputText == "1.0.4" && ApiSeq(GetRequests()) == "token,version",
            "Available, 입력 1.0.4, 요청 token,version", $"{p.Vm.State}, {p.Vm.InputText}, {ApiSeq(GetRequests())}", "§5.1(다시 시도)");

        // (나) delay — ①이 20초 뒤 응답(①② 요청 제한 15초 → 시간 초과)
        Prepare("delay", "&api=token");
        Probe d = ctx.NewProbe("1.0.1");
        var sw = Stopwatch.StartNew();
        d.Load();
        sw.Stop();
        Expect(n, "delay → Error 네트워크(시간 초과)", d.Vm.State == UpdateWindowState.Error && SameText(d.Vm.ErrorMessage, PrdNetworkLine1) && SameText(d.Vm.ErrorHint, PrdNetworkLine2),
            $"Error \"{PrdNetworkLine1}\" + \"{PrdNetworkLine2}\"(약 15초)", $"{d.Vm.State} \"{d.Vm.ErrorMessage}\" + \"{d.Vm.ErrorHint}\"({sw.ElapsedMilliseconds}ms)", "§7(시간 초과)·§8(①②④ 15초)");
        Prepare("normal");
        d.Vm.RetryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Expect(n, "delay → normal → 다시 시도 → Available", d.Vm.State == UpdateWindowState.Available && d.Vm.InputText == "1.0.4",
            "Available, 입력 1.0.4", $"{d.Vm.State}, {d.Vm.InputText}", "§5.1(다시 시도)");
    }

    /// <summary>#11 — 고유번호 빈 값(주입): Error 고유번호 문구, ③ 요청 0건(① 재발급도 없음).</summary>
    private static void Mock11NoKiosk(MockContext ctx)
    {
        const string n = "#11 고유번호 빈 값";
        Prepare("normal");
        Probe p = ctx.NewProbe("1.0.1");
        p.Kiosk = "";
        p.Load();
        p.Update();
        AlertMessage? a = p.Alerts.LastOrDefault();
        Expect(n, "Error 문구", a is { Kind: AlertKind.Error } && a.Text == UpdateMessages.NoKioskIdMessage && SameText(a.Text, PrdNoKioskId),
            "Error, PRD §5.4-1 문구", a is null ? "알림 없음" : $"{a.Kind} \"{Flat(a.Text)}\"", "§5.4-1·§7");
        Expect(n, "③ 0건, 엔진 0", ApiSeq(GetRequests()) == "token,version" && p.EngineCalls.Count == 0 && p.Questions.Count == 0,
            "요청 token,version, 엔진 0, 질문 0", $"{ApiSeq(GetRequests())}, {p.EngineCalls.Count}, {p.Questions.Count}", "§5.4-1(중단)");
    }

    /// <summary>#12 — 진행 중 거래(주입 true): Warning, 엔진 0.</summary>
    private static void Mock12Payment(MockContext ctx)
    {
        const string n = "#12 진행 중 거래";
        Prepare("normal");
        Probe p = ctx.NewProbe("1.0.1");
        p.Payment = true;
        p.Load();
        p.Update();
        AlertMessage? a = p.Alerts.LastOrDefault();
        Expect(n, "Warning 문구", a is { Kind: AlertKind.Warning } && a.Text == UpdateMessages.PaymentInProgressMessage && SameText(a.Text, PrdPaymentInProgress),
            $"Warning \"{PrdPaymentInProgress}\"", a is null ? "알림 없음" : $"{a.Kind} \"{Flat(a.Text)}\"", "§5.1·§5.4-2");
        Expect(n, "엔진 0, ③ 0건", p.EngineCalls.Count == 0 && p.Questions.Count == 0 && ApiSeq(GetRequests()) == "token,version",
            "엔진 0, 질문 0, 요청 token,version", $"{p.EngineCalls.Count}, {p.Questions.Count}, {ApiSeq(GetRequests())}", "§5.4-2");
    }

    /// <summary>#13 — 최신 = 현재(버전 표 0101만, 현재 1.0.1): UpToDate, 입력 비어 있음·버튼 꺼짐.</summary>
    private static void Mock13UpToDate(MockContext ctx)
    {
        const string n = "#13 최신 = 현재";
        SetVersions("0101");
        Prepare("normal");
        Probe p = ctx.NewProbe("1.0.1");
        p.Load();
        UpdateWindowViewModel v = p.Vm;
        Expect(n, "UpToDate", v.State == UpdateWindowState.UpToDate && v.LatestVersionText == "Ver 1.0.1", "UpToDate, 최신 Ver 1.0.1", $"{v.State}, {v.LatestVersionText}", "§5.2(현재와 같으면 \"최신 버전을 사용 중입니다\")·C6");
        Expect(n, "입력 비어 있음·버튼 꺼짐", v.InputText.Length == 0 && !v.CanUpdate && !v.UpdateCommand.CanExecute(null), "\"\", 꺼짐", $"\"{v.InputText}\", {v.CanUpdate}/{v.UpdateCommand.CanExecute(null)}", "C6(UpToDate — 칸 비어 있음)");
        Expect(n, "내역·링크 없음", v.Entries.Count == 0 && v.NewVersionCount == 0 && !v.HasHiddenEntries, "0, 0, 숨김 없음", $"{v.Entries.Count}, {v.NewVersionCount}, {v.HasHiddenEntries}", "§5.6(새 버전만)");
        v.InputText = "1.0.1";
        Expect(n, "현재와 같은 입력 막음", v.InputStatus == UpdateInputStatus.SameAsCurrent && !v.CanUpdate, "SameAsCurrent, 꺼짐", $"{v.InputStatus}, {v.CanUpdate}", "D13");
        Expect(n, "요청 ①②", ApiSeq(GetRequests()) == "token,version" && p.EngineCalls.Count == 0, "token,version, 엔진 0", $"{ApiSeq(GetRequests())}, {p.EngineCalls.Count}", "§5.1");
    }

    /// <summary>#14 — 핸드오프 실패(로딩창 exe 없는 폴더로 실제 실행 모드): 준비 실패 공통 문구(D10), 복귀, 대기 원복.</summary>
    private static void Mock14HandoffFailed(MockContext ctx)
    {
        const string n = "#14 핸드오프 실패";
        Prepare("normal");
        Probe p = ctx.NewProbe("1.0.1");
        ctx.Handoff = ctx.FailingHandoff;
        p.Load();
        p.Update();
        AlertMessage? a = p.Alerts.LastOrDefault();
        Expect(n, "엔진 결과", p.LastResult is { Kind: UpdateRunResultKind.HandoffFailed }, "HandoffFailed", p.LastResult?.ToString() ?? "결과 없음", "§4.3·D5");
        Expect(n, "준비 실패 공통 문구", a is { Kind: AlertKind.Error } && a.Text == UpdateMessages.PrepareFailedMessage && SameText(a.Text, PrdPrepareFailed),
            $"Error \"{Flat(PrdPrepareFailed)}\"", a is null ? "알림 없음" : $"{a.Kind} \"{Flat(a.Text)}\"", "§7·D10");
        ExpectRestored(n, p, "1.0.4", ctx);
    }

    /// <summary>
    /// #15 — PRD §3.3 "내역 일관성"(2026-11-03 사용자 확정, CP2 L-3): 최신(0104) &gt; 현재(0101)인데 <c>updateList</c>가 비었거나 최신 항목이 없으면 ② 전체가
    /// 형식 오류 → 업데이트 창 오류 상태 "서버 응답을 해석할 수 없습니다"(§7) → normal로 바꾼 뒤 다시 시도 → Available.
    /// </summary>
    private static void Mock15ListInconsistent(MockContext ctx)
    {
        const string n = "#15 ② 내역 불일치";
        foreach (string scenario in new[] { "version-list-empty", "version-list-missing-latest" })
        {
            Prepare(scenario);
            Probe p = ctx.NewProbe("1.0.1");
            p.Load();
            UpdateWindowViewModel v = p.Vm;
            Expect(n, $"{scenario} → 오류 상태", v.State == UpdateWindowState.Error && v.ErrorMessage == UpdateMessages.MalformedMessage && SameText(v.ErrorMessage, PrdMalformed)
                                              && v.ErrorRespCode is null && v.RetryCommand.CanExecute(null) && !v.UpdateCommand.CanExecute(null),
                $"Error \"{PrdMalformed}\", 응답코드 없음, 다시 시도 켜짐, 업데이트 꺼짐",
                $"{v.State} \"{v.ErrorMessage}\", 코드 {v.ErrorRespCode ?? "없음"}, 다시 시도 {v.RetryCommand.CanExecute(null)}, 업데이트 {v.UpdateCommand.CanExecute(null)}",
                "§3.3(내역 일관성 → Malformed)·§7(서버 응답을 해석할 수 없습니다)");
            Expect(n, $"{scenario} → 요청 ①②, 엔진 0", ApiSeq(GetRequests()) == "token,version" && p.EngineCalls.Count == 0,
                "token,version, 엔진 0", $"{ApiSeq(GetRequests())}, {p.EngineCalls.Count}", "§3.3(진행하지 않음)");
            Prepare("normal");
            v.RetryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Expect(n, $"{scenario} → normal → 다시 시도 → Available", v.State == UpdateWindowState.Available && v.InputText == "1.0.4" && Versions(v.Entries) == "1.0.4,1.0.3,1.0.2",
                "Available, 입력 1.0.4, 내역 1.0.4,1.0.3,1.0.2", $"{v.State}, {v.InputText}, {Versions(v.Entries)}", "§5.1(다시 시도)");
        }
    }

    // ------------------------------------------------------------------
    // mock 공통 판정
    // ------------------------------------------------------------------

    /// <summary>D16 — 실패 뒤: 로딩창 열기 1·닫기 1, 앱 종료 0, Available, 입력값 유지, 다시 누를 수 있음, 대기(PENDING_VER) 없음.</summary>
    private static void ExpectRestored(string n, Probe p, string input, MockContext ctx)
    {
        Expect(n, "로딩창 닫기·Available 복귀·입력 유지", p.ProgressOpen == 1 && p.ProgressClose == 1 && p.Shutdown == 0 && p.Vm.State == UpdateWindowState.Available
                                                  && p.Vm.InputText == input && p.Vm.Progress is null && p.Vm.CanUpdate,
            $"로딩창 1/1, 종료 0, Available, 입력 {input}, 다시 누를 수 있음",
            $"{p.ProgressOpen}/{p.ProgressClose}, 종료 {p.Shutdown}, {p.Vm.State}, 입력 {p.Vm.InputText}, Progress {(p.Vm.Progress is null ? "null" : "있음")}, {p.Vm.CanUpdate}",
            "§5.4-6·D16");
        Expect(n, "완료 보고 대기 없음", ctx.Store.ReadPending().Status == PendingStatus.None, "없음", ctx.Store.ReadPending().ToString(), "§4.2·§4.3(실패면 대기 없음/원복)");
    }

    /// <summary>
    /// PRD §3.2 2번 — 요청 순서 ①②①③, ② Bearer(창을 열 때 ①) ≠ ③ Bearer(업데이트 때 ①). 시나리오 시작에 발급 토큰을 전부 만료시켜 두므로(<see cref="Prepare"/>)
    /// 가짜 서버가 ③을 받아들인 토큰은 이 시나리오의 ① 둘 중 하나이고, ②의 것과 다르니 두 번째 ①의 토큰이다.
    /// </summary>
    private static void ExpectFreshToken(string n)
    {
        List<RecordedRequest> reqs = GetRequests();
        string? a = reqs.FirstOrDefault(r => r.Api == "version")?.Authorization;
        string? b = reqs.FirstOrDefault(r => r.Api == "download")?.Authorization;
        Expect(n, "요청 순서", ApiSeq(reqs) == "token,version,token,download", "token,version,token,download(창 열기 ①② / 업데이트 ①③)", ApiSeq(reqs), "§3.2(시점 1·2)");
        Expect(n, "③ Bearer = 두 번째 ①의 토큰(② 토큰과 다름)", IsBearer(a) && IsBearer(b) && !string.Equals(a, b, StringComparison.Ordinal),
            "② Bearer ≠ ③ Bearer(둘 다 있음)", $"② {Mask(a)} / ③ {Mask(b)}", "§3.2 2번(버튼을 누를 때 새로 받음)");
    }

    // ==================================================================
    // Probe — 운영 ViewModel + 바꿔 끼운 처리기
    // ==================================================================

    private sealed class EngineSnapshot
    {
        internal UpdateWindowState State;
        internal bool CloseAllowed, UpdateCan, CloseCan, SelectCan, ProgressSet;
        internal int ProgressOpenBefore;
        internal string? ProgressTitle, ProgressSubtitle, Steps, StepsDistinct, Percent;

        public override string ToString() =>
            $"{State}, 닫기 허용 {CloseAllowed}, 업데이트 {UpdateCan}, 닫기 {CloseCan}, 내역 선택 {SelectCan}, Progress {ProgressSet}, 로딩창 열기 {ProgressOpenBefore}";
    }

    private sealed class Probe
    {
        private readonly Func<UpdateTarget, bool, IProgress<UpdateProgress>, CancellationToken, Task<UpdateRunResult>> _engine;

        internal Probe(RtmsVersion current, Func<CancellationToken, Task<RtmsResult<VersionResponse>>> query,
            Func<UpdateTarget, bool, IProgress<UpdateProgress>, CancellationToken, Task<UpdateRunResult>> engine)
        {
            _engine = engine;
            Vm = new UpdateWindowViewModel(current, query,
                () => { PaymentChecks++; return Payment; },
                () => Kiosk,
                RunEngine);
            Vm.AlertRequested += (_, a) => Alerts.Add(a);
            Vm.QuestionRequested += (_, q) => { Questions.Add(q.Text); q.Accepted = Answer; };
            Vm.ProgressWindowRequested += (_, _) => ProgressOpen++;
            Vm.ProgressWindowCloseRequested += (_, _) => ProgressClose++;
            Vm.ShutdownRequested += (_, _) => Shutdown++;
            Vm.CloseRequested += (_, _) => CloseReq++;
            Vm.FullHistoryRequested += (_, h) => OnHistory?.Invoke(h);
        }

        internal UpdateWindowViewModel Vm { get; }
        internal List<AlertMessage> Alerts { get; } = new();
        internal List<string> Questions { get; } = new();
        internal List<(string? target, bool tray)> EngineCalls { get; } = new();
        internal bool Answer { get; set; } = true;
        internal bool Payment { get; set; }
        internal string? Kiosk { get; set; } = TestKioskId;
        internal int PaymentChecks;
        internal int ProgressOpen, ProgressClose, Shutdown, CloseReq;
        internal Action<UpdateHistoryViewModel>? OnHistory { get; set; }
        internal UpdateRunResult? LastResult { get; private set; }
        internal EngineSnapshot? Snap { get; private set; }

        internal void Load() => Vm.LoadAsync().GetAwaiter().GetResult();

        /// <summary>업데이트 버튼(운영 비동기 명령).</summary>
        internal void Update() => Vm.UpdateCommand.ExecuteAsync(null).GetAwaiter().GetResult();

        private async Task<UpdateRunResult> RunEngine(UpdateTarget target, bool tray, IProgress<UpdateProgress> progress, CancellationToken ct)
        {
            EngineCalls.Add((target.VerCode, tray));
            UpdateEntryViewModel? any = Vm.Entries.FirstOrDefault();
            Snap = new EngineSnapshot
            {
                State = Vm.State,
                CloseAllowed = Vm.IsCloseAllowed,
                UpdateCan = Vm.UpdateCommand.CanExecute(null),
                CloseCan = Vm.CloseCommand.CanExecute(null),
                SelectCan = any is not null && Vm.SelectEntryCommand.CanExecute(any),
                ProgressSet = Vm.Progress is not null,
                ProgressOpenBefore = ProgressOpen,
                ProgressTitle = Vm.Progress?.Title,
                ProgressSubtitle = Vm.Progress?.Subtitle,
            };
            var steps = new List<int>();
            var recording = new StepRecorder(progress, Vm.Progress, steps);
            UpdateRunResult result = await _engine(target, tray, recording, ct).ConfigureAwait(false);
            lock (steps)
            {
                Snap.Steps = string.Join(",", steps);
                Snap.StepsDistinct = string.Join(",", steps.Where((s, i) => i == 0 || steps[i - 1] != s));
            }
            Snap.Percent = string.Join(",", recording.Percents);
            LastResult = result;
            return result;
        }
    }

    /// <summary>엔진 보고를 ViewModel 받이로 그대로 넘기고, 보고마다 로딩창 단계 번호를 기록한다.</summary>
    private sealed class StepRecorder : IProgress<UpdateProgress>
    {
        private readonly IProgress<UpdateProgress> _inner;
        private readonly UpdateProgressViewModel? _vm;
        private readonly List<int> _steps;

        internal StepRecorder(IProgress<UpdateProgress> inner, UpdateProgressViewModel? vm, List<int> steps)
        {
            _inner = inner;
            _vm = vm;
            _steps = steps;
        }

        /// <summary>표시된 % 문구(바뀔 때마다, 빈 값 제외).</summary>
        internal List<string> Percents { get; } = new();

        public void Report(UpdateProgress value)
        {
            _inner.Report(value);
            if (_vm is null)
                return;
            lock (_steps)
            {
                _steps.Add(_vm.CurrentStep);
                string pct = _vm.PercentText;
                if (pct.Length > 0 && (Percents.Count == 0 || Percents[Percents.Count - 1] != pct))
                    Percents.Add(pct);
            }
        }
    }

    private static Probe SelfProbe(string current, string latest, params string[] codes) =>
        SelfProbeWith(FakeEngine(UpdateRunResultKind.HandedOff), current, latest, codes);

    private static Probe SelfProbeWith(Func<UpdateTarget, bool, IProgress<UpdateProgress>, CancellationToken, Task<UpdateRunResult>> engine, string current, string latest, params string[] codes) =>
        new(V(current), _ => Task.FromResult(Ok(Response(latest, codes))), engine);

    /// <summary>가짜 엔진 — 단계를 차례로 보고하고(<c>CheckingVersion</c> → <c>Downloading</c> 50%·100% → <c>Verifying</c> → <c>Preparing</c> → <c>StartingInstall</c>) 정한 결과를 돌려준다.</summary>
    private static Func<UpdateTarget, bool, IProgress<UpdateProgress>, CancellationToken, Task<UpdateRunResult>> FakeEngine(UpdateRunResultKind kind, RtmsOutcome? outcome = null) =>
        (target, _, progress, _) =>
        {
            string? code = target.VerCode;
            progress.Report(new UpdateProgress(UpdateStage.CheckingVersion, code, null, null));
            progress.Report(new UpdateProgress(UpdateStage.Downloading, code, 512 * 1024, 1024 * 1024));
            progress.Report(new UpdateProgress(UpdateStage.Downloading, code, 1024 * 1024, 1024 * 1024));
            progress.Report(new UpdateProgress(UpdateStage.Verifying, code, null, null));
            progress.Report(new UpdateProgress(UpdateStage.Preparing, code, null, null));
            progress.Report(new UpdateProgress(UpdateStage.StartingInstall, code, null, null));
            return Task.FromResult(new UpdateRunResult(kind, "update-ui-test 가짜 엔진", "0101", code, kind == UpdateRunResultKind.Rejected ? "③" : null, outcome));
        };

    private static RtmsResult<VersionResponse> Ok(VersionResponse v) =>
        new(RtmsOutcome.Success("000", "정상", 200, "application/json"), v);

    private static VersionResponse Response(string latest, params string[] codes) =>
        new(VCode(latest), "KFTCTaxCAP", codes.Select(c => new UpdateEntry(VCode(c), $"KFTCTaxCAP {int.Parse(c, CultureInfo.InvariantCulture)} 요약",
            $"- {c} 설명 1\r\n- {c} 설명 2")).ToArray());

    private static RtmsVersion V(string display)
    {
        if (!RtmsVersion.TryParseDisplay(display, out RtmsVersion v))
            throw new ArgumentException("버전 표기 오류: " + display);
        return v;
    }

    private static RtmsVersion VCode(string code)
    {
        if (!RtmsVersion.TryParseCode(code, out RtmsVersion v))
            throw new ArgumentException("버전 코드 오류: " + code);
        return v;
    }

    private static string Versions(IEnumerable<UpdateEntryViewModel> entries) => string.Join(",", entries.Select(e => e.DisplayVersion));

    // ==================================================================
    // 판정·문구
    // ==================================================================

    /// <summary>줄바꿈·공백을 지우고, 끝 마침표 유무는 무시하고 비교(알림 상수에 줄 나눔이 들어가 있고 PRD 표 칸은 마침표를 뺀 곳이 있다).</summary>
    private static bool SameText(string? actual, string prd) =>
        actual is not null && Squash(actual).TrimEnd('.') == Squash(prd).TrimEnd('.');

    private static string Squash(string s) => Regex.Replace(s, @"\s+", string.Empty);

    private static string Flat(string s) => s.Replace("\r", string.Empty).Replace("\n", "⏎");

    private static void Expect(string scenario, string item, bool condition, string expected, string actual, string prd)
    {
        string source = prd.StartsWith("§", StringComparison.Ordinal) ? "PRD " + prd : prd;
        if (condition)
        {
            _passed++;
            FileLogger.Info($"{_prefix} [{scenario}] {item} — 기대: {expected} / 실제: {actual} / 근거: {source} → 통과");
        }
        else
        {
            _failed++;
            FileLogger.Error(LogCategory.App, $"{_prefix} ★ [{scenario}] {item} 실패 — 기대: {expected} / 실제: {actual} / 근거: {source}");
        }
    }

    private static void Fail(string scenario, string expected, string actual, string prd) =>
        Expect(scenario, "실행", false, expected, actual, prd);

    private static void ExpectCleanState(string scenario, string root, Dictionary<string, string> realBefore)
    {
        bool keyGone;
        using (RegistryKey? k = Registry.CurrentUser.OpenSubKey(TestKeyPath))
            keyGone = k is null;
        Expect(scenario, "테스트 하위 키 삭제", keyGone, "없음", keyGone ? "없음" : "남음", "P48-5 완료 조건");
        Expect(scenario, "테스트 폴더 삭제", !Directory.Exists(root), "없음", Directory.Exists(root) ? "남음" : "없음", "P48-5 완료 조건(update 폴더 정리)");
        bool existsNow = RealUpdateKeyExists();
        Expect(scenario, "실제 UPDATE 키 존재 여부 불변", existsNow == _realKeyExistedAtStart, _realKeyExistedAtStart ? "있음" : "없음", existsNow ? "있음" : "없음", "P48-5 완료 조건");
        string before = Describe(realBefore), after = Describe(SnapshotRealUpdateKey());
        Expect(scenario, "실제 UPDATE 값 불변(RTMS_BASE_URL 포함)", before == after, before, after, "P48-5 완료 조건(UPDATE 레지스트리 값)");
    }

    // ------------------------------------------------------------------
    // 가짜 서버 제어(RtmsClient를 거치지 않는 별도 HTTP 호출)
    // ------------------------------------------------------------------

    private static bool Ping()
    {
        try
        {
            return GetControl("/__mock/ping").Trim() == "ok";
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>요청 기록 지우기(시나리오 normal) + 발급 토큰 전부 만료(#3·#6 토큰 판정이 앞 시나리오 토큰에 기대지 않게) → 시나리오 걸기.</summary>
    private static void Prepare(string scenario, string extraQuery = "")
    {
        GetControl("/__mock/reset");
        GetControl("/__mock/expire-tokens");
        if (scenario == "normal")
            return;
        string body = GetControl("/__mock/scenario?name=" + Uri.EscapeDataString(scenario) + extraQuery);
        if (Json.DeserializeObject(body) is Dictionary<string, object> d && d.TryGetValue("name", out object? name)
            && !string.Equals(name?.ToString(), scenario, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"가짜 서버 시나리오 변경 실패: 요청 {scenario}, 응답 {body}");
        }
    }

    /// <summary>버전 표 바꾸기(<c>/__mock/versions?set=</c> — 이 하네스용 제어 주소). 바뀐 표가 요청과 같은지 확인.</summary>
    private static void SetVersions(string codes)
    {
        string body = GetControl("/__mock/versions?set=" + Uri.EscapeDataString(codes));
        string now = Json.DeserializeObject(body) is Dictionary<string, object> d ? string.Join(",", GetList(d, "versions").Select(o => o?.ToString())) : "";
        if (now != codes)
            throw new InvalidOperationException($"가짜 서버 버전 표 바꾸기 실패(이 하네스는 /__mock/versions가 있는 가짜 서버가 필요): 요청 {codes}, 응답 {body}");
    }

    private static void TryControl(string pathAndQuery)
    {
        try { GetControl(pathAndQuery); } catch (Exception) { /* 정리용 */ }
    }

    private static string GetControl(string pathAndQuery)
    {
        using HttpResponseMessage response = ControlHttp.GetAsync(_baseUrl + pathAndQuery).GetAwaiter().GetResult();
        string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"가짜 서버 제어 {pathAndQuery} → HTTP {(int)response.StatusCode}: {body}");
        return body;
    }

    private static void UploadFile(byte[] bytes)
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");
        using HttpResponseMessage response = ControlHttp.PostAsync(_baseUrl + "/__mock/file", content).GetAwaiter().GetResult();
        string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode || Json.DeserializeObject(body) is not Dictionary<string, object> d || ToLong(d, "fileLength") != bytes.Length)
            throw new InvalidOperationException($"가짜 서버 파일 바꾸기 실패: HTTP {(int)response.StatusCode} {body}");
    }

    private static void RestoreUploadedFile()
    {
        using var content = new ByteArrayContent(Array.Empty<byte>());
        using HttpResponseMessage response = ControlHttp.PostAsync(_baseUrl + "/__mock/file?restore=1", content).GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"가짜 서버 원래 파일 되돌리기 실패: HTTP {(int)response.StatusCode}");
    }

    private static Dictionary<string, object> GetInfo() =>
        Json.DeserializeObject(GetControl("/__mock/info")) as Dictionary<string, object> ?? new Dictionary<string, object>();

    private sealed class RecordedRequest
    {
        internal RecordedRequest(string api, string query, string body, string? authorization)
        {
            Api = api;
            Query = query;
            Body = body;
            Authorization = authorization;
        }

        internal string Api { get; }
        internal string Query { get; }
        internal string Body { get; }
        internal string? Authorization { get; }
    }

    private static List<RecordedRequest> GetRequests()
    {
        var list = new List<RecordedRequest>();
        if (Json.DeserializeObject(GetControl("/__mock/requests")) is not IEnumerable items)
            return list;
        foreach (object item in items)
        {
            if (item is not Dictionary<string, object> d || GetString(d, "api") is not string api)
                continue;
            string? auth = null;
            foreach (object h in GetList(d, "headers"))
            {
                if (h is Dictionary<string, object> hd && string.Equals(GetString(hd, "name"), "Authorization", StringComparison.OrdinalIgnoreCase))
                    auth = GetString(hd, "value");
            }
            list.Add(new RecordedRequest(api, GetString(d, "query") ?? "", GetString(d, "body") ?? "", auth));
        }
        return list;
    }

    private static string ApiSeq(List<RecordedRequest> reqs) => reqs.Count == 0 ? "(없음)" : string.Join(",", reqs.Select(r => r.Api));

    private static bool IsBearer(string? auth) => auth is not null && auth.StartsWith("Bearer ", StringComparison.Ordinal) && auth.Length > 7 + 10;

    /// <summary>
    /// 로그용 — 토큰 원문을 남기지 않는다(PRD §7, 앞 10자 + …). JWT 머리(앞 10자)는 토큰마다 같으므로, 서로 다른지 로그로 보이도록 원문의
    /// SHA-256 앞 8자리를 덧붙인다(되돌릴 수 없는 값).
    /// </summary>
    private static string Mask(string? auth)
    {
        if (auth is null)
            return "없음";
        if (!IsBearer(auth))
            return "(Bearer 아님)";
        string token = auth.Substring(7);
        using var sha = System.Security.Cryptography.SHA256.Create();
        string digest = string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(token)).Take(4).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        return $"{RtmsLogText.MaskToken(token)}(sha256 {digest})";
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    // ------------------------------------------------------------------
    // 보조 — 레지스트리·폴더·JSON
    // ------------------------------------------------------------------

    private static string NewTestRoot() =>
        Path.Combine(Path.GetTempPath(), "KFTCTaxCAP update-ui-test", DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture));

    /// <summary>테스트 하위 키를 지우고, 시작 때 없던 실제 <c>UPDATE</c> 키가 비어 있으면 그것도 지운다(값·하위 키가 있으면 남김).</summary>
    private static void DeleteTestKey()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(TestKeyPath, throwOnMissingSubKey: false); } catch (Exception) { }
        if (_realKeyExistedAtStart)
            return;
        try
        {
            bool empty;
            using (RegistryKey? k = Registry.CurrentUser.OpenSubKey(UpdatePendingStore.DefaultKeyPath))
                empty = k is not null && k.ValueCount == 0 && k.SubKeyCount == 0;
            if (empty)
                Registry.CurrentUser.DeleteSubKey(UpdatePendingStore.DefaultKeyPath, throwOnMissingSubKey: false);
        }
        catch (Exception)
        {
            // 정리용 — 실패는 뒷정리 검사가 드러낸다.
        }
    }

    private static bool RealUpdateKeyExists()
    {
        using RegistryKey? k = Registry.CurrentUser.OpenSubKey(UpdatePendingStore.DefaultKeyPath);
        return k is not null;
    }

    private static Dictionary<string, string> SnapshotRealUpdateKey()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(UpdatePendingStore.DefaultKeyPath);
        if (key is null)
            return d;
        foreach (string name in key.GetValueNames())
            d[name] = Convert.ToString(key.GetValue(name), CultureInfo.InvariantCulture) ?? string.Empty;
        return d;
    }

    private static string Describe(Dictionary<string, string> values) =>
        values.Count == 0 ? "(값 없음)" : string.Join("; ", values.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => kv.Key + "=" + kv.Value));

    private static byte[] MakeZip(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string content) in entries)
            {
                using Stream s = zip.CreateEntry(name).Open();
                byte[] b = Encoding.UTF8.GetBytes(content);
                s.Write(b, 0, b.Length);
            }
        }
        return ms.ToArray();
    }

    private static int CountEntries(string dir) => Directory.Exists(dir) ? Directory.GetFileSystemEntries(dir).Length : 0;

    private static void TryDeleteChildren(string dir)
    {
        if (!Directory.Exists(dir))
            return;
        foreach (string sub in Directory.GetDirectories(dir))
            TryDeleteDirectory(sub);
        foreach (string file in Directory.GetFiles(dir))
        {
            try { File.Delete(file); } catch (Exception) { }
        }
    }

    private static void DeleteTestRoot(string root)
    {
        TryDeleteDirectory(root);
        string? parent = Path.GetDirectoryName(root);
        try
        {
            if (parent is not null && Directory.Exists(parent) && Directory.GetFileSystemEntries(parent).Length == 0)
                Directory.Delete(parent);
        }
        catch (Exception)
        {
            // 다른 실행이 같은 부모를 쓰는 중이면 남겨 둔다.
        }
    }

    private static void TryDeleteDirectory(string dir)
    {
        for (int i = 0; i < 10; i++)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, true);
                return;
            }
            catch (IOException) { Thread.Sleep(300); }
            catch (UnauthorizedAccessException) { Thread.Sleep(300); }
        }
    }

    /// <summary>쿼리 문자열에서 이름이 정확히 같은 첫 값(퍼센트 디코딩). 없으면 null.</summary>
    private static string? QueryField(string query, string key)
    {
        string q = query.StartsWith("?", StringComparison.Ordinal) ? query.Substring(1) : query;
        foreach (string pair in q.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string name = Uri.UnescapeDataString(eq < 0 ? pair : pair.Substring(0, eq));
            if (string.Equals(name, key, StringComparison.Ordinal))
                return eq < 0 ? string.Empty : Uri.UnescapeDataString(pair.Substring(eq + 1));
        }
        return null;
    }

    private static string? GetString(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) ? v?.ToString() : null;

    private static long ToLong(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) && v is not null ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : -1;

    private static IEnumerable<object> GetList(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) && v is IEnumerable e and not string ? e.Cast<object>() : Enumerable.Empty<object>();
}
