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
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Xml.Linq;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Settings;
using KFTCTaxCAP.Services.Update;
using KFTCTaxCAP.ViewModels.Alerts;
using KFTCTaxCAP.ViewModels.Update;
using Microsoft.Win32;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 49 P49-5 진단 하네스 <c>--update-auto-test self|mock [포트]</c>(docs/app_update/development_plan.md P49-5) — 자동 업데이트 기동 확인
/// (<see cref="AutoUpdateCheck"/>)·업데이트 결과 알림 판정(<see cref="UpdateResultNotice"/>)·알림 문구(<see cref="UpdateResultNoticeViewModel"/>)·
/// 로딩창 exe 디자인 값 일치(계약 C14)를 운영 코드 그대로 검증한다.
///
/// <para><b>기대값은 PRD(§3.2·§5.6·§6·§7)와 실행계획서(확정 D18~D25, 계약 C1·C9~C14, P49-5 표)에서 가져온다</b> — 구현이 지금 내는 값을 보고
/// 맞추지 않는다. 검사마다 "기대 / 실제 / 근거"를 한 줄씩 남긴다.</para>
///
/// <para><b>바꿔 끼우는 것</b>: mock은 운영 <see cref="AutoUpdateCheck"/>에 엔진 만들기만 넘긴다 — 엔진은 운영 <see cref="UpdateEngine"/>을 운영
/// <see cref="AutoUpdateCheck.CreateDefaultEngine"/>과 같은 5초 클라이언트(<see cref="AutoUpdateCheck.CreateAutoClient"/>)로 조립하되, 설정(키오스크 고유번호·
/// VAN Mode)은 테스트 값, 주소는 가짜 서버, 압축 해제는 테스트 폴더(<c>%TEMP%\KFTCTaxCAP update-auto-test\…</c>), 완료 보고 대기는 테스트 하위 키
/// (<c>HKCU\…\UPDATE\__update_auto_test</c>), 핸드오프는 <see cref="HandoffMode.RecordOnly"/>(설치·로딩창 exe 실행 없음). 1초 타이머는 운영 기본
/// (<see cref="Task.Delay(TimeSpan, CancellationToken)"/>)을 그대로 쓴다. 실제 <c>UPDATE</c> 레지스트리 값·가맹점 설정·<c>update\</c> 폴더는 읽지도 쓰지도 않는다.
/// 로그 수준 판정(PRD §7)을 위해 실행 동안만 로그 싱크에 기록용 싱크를 덧붙이고(파일 기록은 그대로), 끝나면 파일 싱크 하나로 되돌린다.</para>
///
/// <para><b>실행 방법</b></para>
/// <list type="number">
/// <item><c>self</c>: <c>KFTCTaxCAP.exe --update-auto-test self</c>(네트워크 없음). 디자인 일치(S4)는 저장소 원본 XAML을 읽으므로 실행 폴더나 작업 폴더의
///   상위에 저장소(<c>src\KFTCTaxCAP\Themes</c>·<c>src\KFTCTaxCAP.Updater\Themes</c>)가 있어야 한다(없으면 환경 변수 <c>KFTCTAXCAP_SRC_ROOT</c>로 저장소 루트 지정).
///   문구 상수는 실행 폴더의 <c>KFTCTaxCAP.Updater.exe</c>를 읽는다.</item>
/// <item><c>mock</c>: 가짜 서버를 먼저 띄운다 — <c>src\KFTCTaxCAP.RtmsMock\bin\Debug\net48\KFTCTaxCAP.RtmsMock.exe --port 18080 --start</c>. 그다음
///   <c>KFTCTaxCAP.exe --update-auto-test mock [포트]</c>. 하네스가 ③ 파일(<c>POST /__mock/file</c>)·버전 표(<c>/__mock/versions?set=</c>)를 바꿔 쓰고 끝에 되돌린다.
///   지연 시나리오가 있어 약 30초 걸린다.</item>
/// <item>결과는 오늘 로그의 <c>[update-auto-test self]</c>·<c>[update-auto-test mock]</c> 줄과 종합 한 줄.</item>
/// </list>
/// </summary>
internal static class UpdateAutoTestScenarios
{
    private const string SelfPrefix = "[update-auto-test self]";
    private const string MockPrefix = "[update-auto-test mock]";

    /// <summary>테스트 전용 레지스트리 하위 키(엔진의 완료 보고 대기 기록 대상) — 실제 <c>UPDATE</c> 값과 섞이지 않는다.</summary>
    private const string TestKeyPath = UpdatePendingStore.DefaultKeyPath + @"\__update_auto_test";

    private const string TestKioskId = "123456789012";

    /// <summary>mock 기준 버전 표(가짜 서버 기본 표 = 서버 샘플 (1)의 0102·0103·0104). 최신 0104.</summary>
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
    // PRD·실행계획서 원문 기대값 — 출처를 주석에 적는다.
    // ==================================================================

    /// <summary>PRD §5.6 "업데이트 결과 알림"·D24 성공 제목.</summary>
    private const string PrdSuccessTitle = "업데이트 완료";

    /// <summary>PRD §5.6·D24 성공 본문("Ver 1.0.4로 업데이트했습니다") — 조사는 끝자리 읽기 받침(C11 <c>EuroParticle</c> 규칙).</summary>
    private static string PrdSuccessBody(string v) => $"Ver {v}{Euro(v)} 업데이트했습니다";

    /// <summary>PRD §5.6·D24 실패 제목.</summary>
    private const string PrdFailureTitle = "업데이트에 실패했습니다";

    /// <summary>PRD §5.6·D24 실패 본문("Ver 1.0.3으로 계속 사용합니다") — V1 기록 P49-2: 실패 문구도 같은 조사 규칙("Ver 1.0.1로 계속 사용합니다").</summary>
    private static string PrdFailureBody(string v) => $"Ver {v}{Euro(v)} 계속 사용합니다";

    /// <summary>조사 "으로/로" — 끝자리 읽기 받침(실행계획서 V1 기록 P48-1: 0·3·6 → 으로, 그 밖 → 로. 1·7·8은 ㄹ 받침이라 "로").</summary>
    private static string Euro(string display)
    {
        char last = display[display.Length - 1];
        return last is '0' or '3' or '6' ? "으로" : "로";
    }

    // ==================================================================
    // self — 오프라인
    // ==================================================================

    internal static bool RunSelf()
    {
        _prefix = SelfPrefix;
        _passed = 0;
        _failed = 0;
        FileLogger.Info($"{_prefix} 시작 — 네트워크 없음(운영 AutoUpdateCheck·UpdateResultNotice·UpdateResultNoticeViewModel 그대로)");

        var capture = new CaptureSink();
        FileLogger.ConfigureSinks(new FileLogSink(), capture);
        var results = new List<(string name, bool ok)>();
        try
        {
            void Run(string name, Action body)
            {
                int before = _failed;
                try
                {
                    body();
                }
                catch (Exception ex)
                {
                    Fail(name, "예외 없이 끝남", $"예외 {ex.GetType().Name}: {ex.Message}", "P49-5");
                }
                bool ok = _failed == before;
                results.Add((name, ok));
                FileLogger.Info($"{_prefix} [{name}] {(ok ? "통과" : "실패")}");
            }

            Run("S1 생략 판정", () => SelfSkipTable(capture));
            Run("S2 결과 알림 판정", SelfNoticeDecision);
            Run("S3 알림 문구·조사", SelfNoticeTexts);
            Run("S4 로딩창 exe·앱 값 일치", SelfDesignParity);
        }
        finally
        {
            FileLogger.ConfigureSinks(new FileLogSink());
        }

        bool allPassed = _failed == 0;
        FileLogger.Info(
            $"{_prefix} [Phase49 P49-5] 완료 — " + string.Join(", ", results.Select(r => $"{r.name.Split(' ')[0]}={(r.ok ? "통과" : "실패")}")) +
            $" | 검사 {_passed + _failed}건(통과 {_passed}, 실패 {_failed}), 종합={(allPassed ? "통과" : "실패")}");
        return allPassed;
    }

    /// <summary>S1 — 시나리오 1: 생략 판정 표(D18·D19, PRD §6.1) + 생략이면 엔진을 만들지 않음(요청 0건) + OFF는 INFO 한 줄(D18) + 시간 상수(D20·D21).</summary>
    private static void SelfSkipTable(CaptureSink capture)
    {
        const string n = "S1 생략 판정";
        var cases = new (string label, bool target, bool on, bool ir, bool tray, AutoUpdateSkipReason? expected, string prd)[]
        {
            ("대상(인자 없음)·ON·INSTALL_RESULT 없음", true, true, false, false, AutoUpdateSkipReason.None, "D18·§6.1(인자 없는 기동은 대상)"),
            ("대상(--tray)·ON·INSTALL_RESULT 없음", true, true, false, true, AutoUpdateSkipReason.None, "D18·§6.1(--tray도 대상)"),
            ("진단 기동·ON", false, true, false, false, AutoUpdateSkipReason.NotTargetLaunch, "D18·§6.1(진단 인자 기동 제외)"),
            ("대상·OFF", true, false, false, false, AutoUpdateSkipReason.AutoUpdateOff, "D18·§6.1(OFF면 확인 안 함)"),
            ("대상(--tray)·OFF", true, false, false, true, AutoUpdateSkipReason.AutoUpdateOff, "D18·§6.1"),
            ("대상·ON·INSTALL_RESULT 있음", true, true, true, false, AutoUpdateSkipReason.InstallResultPresent, "D19·§6.1(업데이트 직후 재기동 생략)"),
            ("대상(--tray)·ON·INSTALL_RESULT 있음", true, true, true, true, AutoUpdateSkipReason.InstallResultPresent, "D19·§6.1"),
            // 조합 — 문서는 사유 우선순위를 정하지 않으므로 "생략"만 본다.
            ("진단 기동·OFF·INSTALL_RESULT 있음", false, false, true, false, null, "D18·D19(어느 하나라도 해당하면 생략)"),
            ("대상·OFF·INSTALL_RESULT 있음", true, false, true, false, null, "D18·D19"),
        };
        foreach ((string label, bool target, bool on, bool ir, bool tray, AutoUpdateSkipReason? expected, string prd) in cases)
        {
            AutoUpdateSkipReason actual = AutoUpdateCheck.Evaluate(new AutoUpdateCheckInput(target, on, ir, tray));
            bool ok = expected is null ? actual != AutoUpdateSkipReason.None : actual == expected.Value;
            Expect(n, label, ok, expected is null ? "생략(None 아님)" : expected.Value.ToString(), actual.ToString(), prd);
        }

        // 생략이면 RunAsync가 엔진을 만들지 않는다(OFF → 요청 0건 — P49-1 완료 조건·§6.1), 로딩창 요청도 없다.
        foreach ((string label, AutoUpdateCheckInput input, AutoUpdateSkipReason reason, string prd) in new[]
                 {
                     ("진단 기동", new AutoUpdateCheckInput(false, true, false, false), AutoUpdateSkipReason.NotTargetLaunch, "D18"),
                     ("OFF", new AutoUpdateCheckInput(true, false, false, false), AutoUpdateSkipReason.AutoUpdateOff, "D18·§6.1"),
                     ("INSTALL_RESULT 있음", new AutoUpdateCheckInput(true, true, true, true), AutoUpdateSkipReason.InstallResultPresent, "D19·§6.1"),
                 })
        {
            int creates = 0;
            var check = new AutoUpdateCheck(() =>
            {
                Interlocked.Increment(ref creates);
                throw new InvalidOperationException("생략인데 엔진을 만들려 함");
            });
            int shows = 0, closes = 0;
            check.ShowLoadingRequested += (_, _) => Interlocked.Increment(ref shows);
            check.CloseLoadingRequested += (_, _) => Interlocked.Increment(ref closes);
            capture.Clear();
            AutoUpdateCheckResult r = check.RunAsync(input, null, CancellationToken.None).GetAwaiter().GetResult();
            Expect(n, $"RunAsync {label} → 생략·엔진 0·로딩창 0",
                r.Outcome == AutoUpdateCheckOutcome.Skipped && r.SkipReason == reason && creates == 0 && shows == 0 && closes == 0 && !r.LoadingShowRequested && r.Run is null,
                $"Skipped({reason}), 엔진 만들기 0, 표시·닫기 0", $"{r.Outcome}({r.SkipReason}), 엔진 만들기 {creates}, 표시 {shows}·닫기 {closes}, Run {(r.Run is null ? "없음" : r.Run.Kind.ToString())}",
                prd + "·C10(생략 → 확인 안 함)");
            if (reason == AutoUpdateSkipReason.AutoUpdateOff)
            {
                List<LogRecord> logs = capture.UpdateRecords();
                int info = logs.Count(l => l.Level == LogLevel.Info), bad = logs.Count(l => l.Level is LogLevel.Warn or LogLevel.Error);
                Expect(n, "OFF → INFO 한 줄(WARN·ERROR 없음)", info >= 1 && bad == 0, "UPDATE INFO ≥ 1, WARN/ERROR 0",
                    $"INFO {info}, WARN/ERROR {bad}{LogSample(logs)}", "D18(OFF면 확인 안 함 — INFO 한 줄)·§6.1(로그 한 줄)");
            }
        }

        Expect(n, "①② 요청 전체 시간 제한", AutoUpdateCheck.AutoRequestTimeout == TimeSpan.FromSeconds(5), "5초", AutoUpdateCheck.AutoRequestTimeout.TotalSeconds + "초", "D20·§6.3");
        Expect(n, "로딩창 표시까지 대기", AutoUpdateCheck.LoadingDelay == TimeSpan.FromSeconds(1), "1초", AutoUpdateCheck.LoadingDelay.TotalSeconds + "초", "D21·§6.4");
    }

    /// <summary>S2 — 시나리오 2: 결과 알림 판정(계약 C11, C1 <c>INSTALL_RESULT</c> 형식 — 정확히 4칸만 정상).</summary>
    private static void SelfNoticeDecision()
    {
        const string n = "S2 결과 알림 판정";
        const string ts = "20261104120000";
        var cases = new (string label, string? raw, string running, UpdateResultNoticeKind kind, string? runningDisplay, string prd)[]
        {
            ("코드 0 + 실행 = 목표", $"0104|0|{ts}|-", "0104", UpdateResultNoticeKind.Success, "1.0.4", "C11(종료 코드 0 그리고 실행 버전 = 목표 → 성공)"),
            ("코드 0 + 실행 = 목표(로그 경로 있음)", $"0104|0|{ts}|C:\\Temp\\KFTCTaxCAP_update\\x\\install_0104.log", "0104", UpdateResultNoticeKind.Success, "1.0.4", "C11·C1"),
            ("코드 1(롤백 — 실행 = 이전)", $"0104|1|{ts}|C:\\Temp\\install_0104.log", "0103", UpdateResultNoticeKind.Failure, "1.0.3", "C11(종료 코드 ≠ 0 → 실패, Ver {실행 버전})"),
            ("코드 1 + 실행 = 목표", $"0104|1|{ts}|-", "0104", UpdateResultNoticeKind.Failure, "1.0.4", "C11(종료 코드 ≠ 0이면 버전이 같아도 실패)"),
            ("TIMEOUT", $"0104|TIMEOUT|{ts}|-", "0103", UpdateResultNoticeKind.Failure, "1.0.3", "C11·C1(TIMEOUT)"),
            ("START_FAILED", $"0104|START_FAILED|{ts}|-", "0103", UpdateResultNoticeKind.Failure, "1.0.3", "C11·C1(START_FAILED)"),
            ("코드 0 + 버전 불일치", $"0104|0|{ts}|-", "0103", UpdateResultNoticeKind.Failure, "1.0.3", "C11(버전 불일치 → 실패)·§7(설치 실패에 버전 불일치 포함)"),
            ("하향 성공(목표 0101, 실행 0101)", $"0101|0|{ts}|-", "0101", UpdateResultNoticeKind.Success, "1.0.1", "C11"),
            ("없음(null)", null, "0104", UpdateResultNoticeKind.None, null, "C11(INSTALL_RESULT 없음 → 알림 없음)"),
            ("형식 오류 — 3칸", $"0104|0|{ts}", "0104", UpdateResultNoticeKind.None, null, "C11(형식 오류 → 알림 없음)·C1(정확히 4칸)"),
            ("형식 오류 — 5칸", $"0104|0|{ts}|-|x", "0104", UpdateResultNoticeKind.None, null, "C11·C1(5칸 이상은 형식 오류, CP2 L-1)"),
            ("형식 오류 — 구분자 없음", "garbage", "0104", UpdateResultNoticeKind.None, null, "C11·C1"),
        };
        foreach ((string label, string? raw, string running, UpdateResultNoticeKind kind, string? runningDisplay, string prd) in cases)
        {
            InstallResultRecord? rec = InstallResultRecord.Parse(raw);
            UpdateResultNoticeDecision d = UpdateResultNotice.Evaluate(rec, running);
            string actualRunning = d.RunningVersion?.ToDisplay() ?? "-";
            bool ok = d.Kind == kind && (runningDisplay is null || actualRunning == runningDisplay);
            Expect(n, $"{label} [{raw ?? "null"} / 실행 {running}]", ok,
                kind + (runningDisplay is null ? "" : $", 문구 버전 {runningDisplay}"), $"{d.Kind}, 문구 버전 {actualRunning} ({d.Reason})", prd);
        }

        // 계약 C24(2026-11-10) — 결과 알림 모양: 수동 + 홈 창 → 알림창, 자동·값 없음·알 수 없는 값·트레이 → 카드. 성공·실패 같은 규칙.
        var presentations = new (string label, string? raw, bool inTray, UpdateResultNoticePresentation expected)[]
        {
            ("manual + 홈", UpdatePendingStore.TriggerManualText, false, UpdateResultNoticePresentation.Alert),
            ("auto + 홈", UpdatePendingStore.TriggerAutoText, false, UpdateResultNoticePresentation.Card),
            ("값 없음 + 홈", null, false, UpdateResultNoticePresentation.Card),
            ("알 수 없는 값 \"Manual\" + 홈", "Manual", false, UpdateResultNoticePresentation.Card),
            ("알 수 없는 값 \"x\" + 홈", "x", false, UpdateResultNoticePresentation.Card),
            ("manual + 트레이", UpdatePendingStore.TriggerManualText, true, UpdateResultNoticePresentation.Card),
            ("auto + 트레이", UpdatePendingStore.TriggerAutoText, true, UpdateResultNoticePresentation.Card),
        };
        foreach ((string label, string? raw, bool inTray, UpdateResultNoticePresentation expected) in presentations)
        {
            UpdateResultNoticePresentation actual = UpdateResultNotice.ChoosePresentation(UpdatePendingStore.ParseTrigger(raw), inTray);
            Expect(n, $"모양 — {label}", actual == expected, expected.ToString(), actual.ToString(), "C24(수동 → 알림창, 자동·값 없음 → 카드)");
        }

        // 기동 읽기 왕복(테스트 하위 키) — 앱 기동처럼 INSTALL_RESULT와 PENDING_TRIGGER를 함께 읽어 판정 → 보고기처럼 함께 지움.
        _realKeyExistedAtStart = RealUpdateKeyExists();
        string realBefore = string.Join(";", SnapshotRealUpdateKey().OrderBy(kv => kv.Key).Select(kv => kv.Key + "=" + kv.Value));
        var store = new UpdatePendingStore(TestKeyPath);
        foreach ((string label, string install, string running, string? trigger, UpdateResultNoticeKind kind, UpdateResultNoticePresentation shape) in new[]
                 {
                     ("수동 성공", $"0104|0|{ts}|-", "0104", (string?)UpdatePendingStore.TriggerManualText, UpdateResultNoticeKind.Success, UpdateResultNoticePresentation.Alert),
                     ("수동 실패(롤백)", $"0104|1|{ts}|-", "0103", (string?)UpdatePendingStore.TriggerManualText, UpdateResultNoticeKind.Failure, UpdateResultNoticePresentation.Alert),
                     ("자동 성공", $"0104|0|{ts}|-", "0104", (string?)UpdatePendingStore.TriggerAutoText, UpdateResultNoticeKind.Success, UpdateResultNoticePresentation.Card),
                     ("자동 실패", $"0104|1|{ts}|-", "0103", (string?)UpdatePendingStore.TriggerAutoText, UpdateResultNoticeKind.Failure, UpdateResultNoticePresentation.Card),
                     ("값 없음 성공", $"0104|0|{ts}|-", "0104", (string?)null, UpdateResultNoticeKind.Success, UpdateResultNoticePresentation.Card),
                 })
        {
            store.TryWriteInstallResultRaw(install, out _);
            if (trigger is null)
                store.TryClearPending(out _);
            else
                store.TryWriteTriggerRaw(trigger, out _);
            InstallResultRecord? rec = store.ReadInstallResult();
            UpdateTrigger read = store.ReadTrigger(out _);
            UpdateResultNoticeDecision d = UpdateResultNotice.Evaluate(rec, running);
            UpdateResultNoticePresentation actual = UpdateResultNotice.ChoosePresentation(read, inTray: false);
            Expect(n, $"기동 읽기 — {label}", d.Kind == kind && actual == shape, $"{kind} / {shape}", $"{d.Kind} / {actual} (시작 경로 {read})", "C24·C11");
            bool cleared = store.TryClearInstallResultAndTrigger(out _);
            Expect(n, $"기동 읽기 — {label} 뒤 함께 삭제", cleared && store.ReadInstallResult() is null && store.ReadTrigger(out string? left) == UpdateTrigger.Unspecified && left is null,
                "INSTALL_RESULT·PENDING_TRIGGER 없음", $"설치 결과 {(store.ReadInstallResult() is null ? "없음" : "남음")}", "C24(읽고 지움)");
        }
        DeleteTestKey();
        string realAfter = string.Join(";", SnapshotRealUpdateKey().OrderBy(kv => kv.Key).Select(kv => kv.Key + "=" + kv.Value));
        Expect(n, "실제 UPDATE 키 불변(테스트 하위 키만 사용)", RealUpdateKeyExists() == _realKeyExistedAtStart && realBefore == realAfter,
            $"존재 {_realKeyExistedAtStart}, 값 \"{realBefore}\"", $"존재 {RealUpdateKeyExists()}, 값 \"{realAfter}\"", "P47-6 규칙(테스트 하위 키)");
    }

    /// <summary>S3 — 시나리오 2 문구·조사: PRD §5.6·D24 문구, 아이콘 종류(성공 녹색 체크 / 실패 빨강 — C11 <c>AlertSuccessFg</c>/<c>AlertErrorFg</c>), 끝자리 0~9 조사.</summary>
    private static void SelfNoticeTexts()
    {
        const string n = "S3 알림 문구·조사";

        // PRD 예문 그대로(§5.6 "업데이트 결과 알림")
        UpdateResultNoticeViewModel s104 = UpdateResultNoticeViewModel.ForSuccess(V("1.0.4"));
        Expect(n, "PRD 예문 — 성공 1.0.4", s104.Title == PrdSuccessTitle && SameText(s104.Body, "Ver 1.0.4로 업데이트했습니다"),
            $"\"{PrdSuccessTitle}\" / \"Ver 1.0.4로 업데이트했습니다\"", $"\"{s104.Title}\" / \"{s104.Body}\"", "§5.6·D24");
        UpdateResultNoticeViewModel f103 = UpdateResultNoticeViewModel.ForFailure(V("1.0.3"));
        Expect(n, "PRD 예문 — 실패 1.0.3", f103.Title == PrdFailureTitle && SameText(f103.Body, "Ver 1.0.3으로 계속 사용합니다"),
            $"\"{PrdFailureTitle}\" / \"Ver 1.0.3으로 계속 사용합니다\"", $"\"{f103.Title}\" / \"{f103.Body}\"", "§5.6·D24");
        Expect(n, "아이콘 종류", s104.Kind == AlertKind.Success && f103.Kind == AlertKind.Error, "성공 Success(녹색 체크) / 실패 Error(빨강)",
            $"{s104.Kind} / {f103.Kind}", "§5.6·D24·C11(AlertSuccessFg / AlertErrorFg)");
        Expect(n, "자동으로 닫힘 5초", s104.DisplayDuration == TimeSpan.FromSeconds(5) && f103.DisplayDuration == TimeSpan.FromSeconds(5),
            "5초 / 5초", $"{s104.DisplayDuration?.TotalSeconds.ToString(CultureInfo.InvariantCulture) ?? "없음"} / {f103.DisplayDuration?.TotalSeconds.ToString(CultureInfo.InvariantCulture) ?? "없음"}",
            "§5.6·D24(5초 뒤 사라짐)");

        for (int digit = 0; digit <= 9; digit++)
        {
            string v = "1.0." + digit.ToString(CultureInfo.InvariantCulture);
            UpdateResultNoticeViewModel s = UpdateResultNoticeViewModel.ForSuccess(V(v));
            UpdateResultNoticeViewModel f = UpdateResultNoticeViewModel.ForFailure(V(v));
            Expect(n, $"조사 {v}", SameText(s.Body, PrdSuccessBody(v)) && SameText(f.Body, PrdFailureBody(v)) && s.Title == PrdSuccessTitle && f.Title == PrdFailureTitle,
                $"\"{PrdSuccessBody(v)}\" / \"{PrdFailureBody(v)}\"", $"\"{s.Body}\" / \"{f.Body}\"", "C11(조사 EuroParticle)·V1 기록 P48-1·P49-2");
        }
        // 두 자리 주 버전(PRD §2 — 끝자리만 본다)
        UpdateResultNoticeViewModel s1210 = UpdateResultNoticeViewModel.ForSuccess(V("12.1.0"));
        Expect(n, "조사 12.1.0", SameText(s1210.Body, PrdSuccessBody("12.1.0")), $"\"{PrdSuccessBody("12.1.0")}\"", $"\"{s1210.Body}\"", "C11·§2(x.y.z)");
    }

    /// <summary>
    /// Typography.xaml에서 정의 방식 대신 글꼴 이름만 비교하는 키 — 2026-11-18. 값 = 앱 XAML <c>x:Static Member</c>에 있어야 할 문자열과
    /// 그 멤버의 실제 FontFamily(정의처 <see cref="Themes.AppFonts"/>). Member까지 확인해 두 키가 서로 바뀌거나 엉뚱한 멤버를 가리키면 잡는다.
    /// </summary>
    private static readonly Dictionary<string, (string Member, System.Windows.Media.FontFamily Family)> FontFamilyKeys = new(StringComparer.Ordinal)
    {
        ["PretendardFontFamily"] = ("theme:AppFonts.Pretendard", Themes.AppFonts.Pretendard),
        ["PretendardMediumFontFamily"] = ("theme:AppFonts.PretendardMedium", Themes.AppFonts.PretendardMedium),
    };

    /// <summary>FontFamily 원본 문자열에서 '#' 뒤 글꼴 이름 목록(쉼표 뒤 공백 정리). '#'이 없으면 빈 문자열.</summary>
    private static string FamilyNamesAfterHash(string source)
    {
        int i = source.IndexOf('#');
        if (i < 0) return string.Empty;
        return string.Join(", ", source.Substring(i + 1).Split(',').Select(s => s.Trim()));
    }

    /// <summary>
    /// S4 — 시나리오 9(계약 C14): 로딩창 exe <c>Themes/*.xaml</c>의 키 <b>전부</b>가 앱 <c>Themes/</c> 같은 이름 파일의 같은 키와 값이 같은지(XAML 원본을 키별로 비교 —
    /// 요소 종류·속성·글자 값·하위 요소, 색 16진은 대소문자 무시, 공백 정리), 문구 상수(<c>UpdaterTexts</c>)가 앱 상수와 같은지.
    /// 예외(2026-11-18): Typography.xaml의 <c>PretendardFontFamily</c>·<c>PretendardMediumFontFamily</c>는 정의 방식이 다른 것이 정상이라
    /// 앱 정의가 정해진 <c>x:Static</c> 멤버인지와 글꼴 이름('#' 뒤)이 같은지만 비교한다(<see cref="FontFamilyKeys"/>).
    /// </summary>
    private static void SelfDesignParity()
    {
        const string n = "S4 디자인 일치";
        string? root = FindSourceRoot();
        if (root is null)
        {
            Fail(n, "저장소 원본(src\\KFTCTaxCAP\\Themes·src\\KFTCTaxCAP.Updater\\Themes)을 찾음",
                $"못 찾음(실행 폴더 {AppDomain.CurrentDomain.BaseDirectory}, 작업 폴더 {Environment.CurrentDirectory}, KFTCTAXCAP_SRC_ROOT 없음)", "C14");
        }
        else
        {
            string appThemes = Path.Combine(root, "src", "KFTCTaxCAP", "Themes");
            string updThemes = Path.Combine(root, "src", "KFTCTaxCAP.Updater", "Themes");
            string[] files = Directory.GetFiles(updThemes, "*.xaml").Select(Path.GetFileName).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray()!;
            FileLogger.Info($"{_prefix} [{n}] 저장소 {root}, 로딩창 exe Themes 파일 {files.Length}개: {string.Join(", ", files)}");
            int totalKeys = 0, totalMismatch = 0;
            foreach (string file in files)
            {
                string appFile = Path.Combine(appThemes, file);
                if (!File.Exists(appFile))
                {
                    Expect(n, $"{file} — 앱에 같은 이름 파일", false, "있음", "없음", "C14(파일 이름·키 이름이 앱과 같음)");
                    continue;
                }
                Dictionary<string, XElement> upd = KeyedElements(XDocument.Load(Path.Combine(updThemes, file)));
                Dictionary<string, XElement> app = KeyedElements(XDocument.Load(appFile));
                var mismatches = new List<string>();
                foreach (KeyValuePair<string, XElement> kv in upd.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    string u = Canonical(kv.Value);
                    if (!app.TryGetValue(kv.Key, out XElement? a))
                    {
                        mismatches.Add($"{kv.Key}: 앱에 없음(로딩창 exe {u})");
                        continue;
                    }
                    string c = Canonical(a);
                    if (string.Equals(file, "Typography.xaml", StringComparison.OrdinalIgnoreCase) && FontFamilyKeys.TryGetValue(kv.Key, out var expected))
                    {
                        // 2026-11-18 예외(사용자 확정): 앱은 글꼴을 파일(Assets\Fonts\)로 열어 x:Static AppFonts로 정의하고(dotnet/wpf #7289
                        // 내장 글꼴 누수 회피 — Themes/AppFonts.cs), 로딩창 exe는 잠깐 떴다 닫혀 내장 글꼴을 그대로 쓴다 — 정의 방식이 다른 것이
                        // 정상이다. 대신 글꼴 이름 부분('#' 뒤, 예: "Pretendard, Malgun Gothic")이 같은지 비교한다.
                        string updNames = FamilyNamesAfterHash(kv.Value.Value);
                        string appNames = FamilyNamesAfterHash(expected.Family.Source);
                        bool appIsStatic = a.Name.LocalName == "Static" && a.Attribute("Member")?.Value == expected.Member;
                        if (!appIsStatic || updNames.Length == 0 || !string.Equals(updNames, appNames, StringComparison.Ordinal))
                            mismatches.Add($"{kv.Key}: 앱 정의가 x:Static {expected.Member}여야 하고 글꼴 이름이 같아야 함 — 로딩창 exe \"{updNames}\" / 앱 AppFonts \"{appNames}\"(앱 정의 {c})");
                        continue;
                    }
                    if (!string.Equals(u, c, StringComparison.Ordinal))
                        mismatches.Add($"{kv.Key}: 로딩창 exe {u} ≠ 앱 {c}");
                }
                totalKeys += upd.Count;
                totalMismatch += mismatches.Count;
                Expect(n, $"{file} 키 {upd.Count}개", upd.Count > 0 && mismatches.Count == 0, $"키 {upd.Count}개 전부 앱과 같음",
                    mismatches.Count == 0 ? (upd.Count > 0 ? "전부 같음" : "키 0개") : $"{mismatches.Count}개 다름 — " + string.Join(" | ", mismatches), "C14·§5.6(로딩창 exe 디자인 — Themes 값 일치)");
            }
            Expect(n, "필수 파일", new[] { "Colors.xaml", "Layout.xaml", "Layout.Compact.xaml", "Typography.xaml", "Typography.Compact.xaml" }.All(f => files.Contains(f, StringComparer.OrdinalIgnoreCase)),
                "Colors·Layout(.Compact)·Typography(.Compact) 있음", string.Join(", ", files), "C14(Colors·Layout(.Compact)·Typography(.Compact) 비교)");
            FileLogger.Info($"{_prefix} [{n}] Themes 키 합계 {totalKeys}개, 다름 {totalMismatch}개");
        }

        // 문구 상수 — 실행 폴더의 로딩창 exe(앱 빌드가 같이 복사한 것)를 읽는다.
        string updaterExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, UpdaterHandoff.UpdaterExeName);
        if (!File.Exists(updaterExe))
        {
            Fail(n, $"로딩창 exe {updaterExe} 있음", "없음", "C14(문구 비교)");
            return;
        }
        Assembly asm = Assembly.LoadFrom(updaterExe);
        Type? texts = asm.GetType("KFTCTaxCAP.Updater.UpdaterTexts");
        if (texts is null)
        {
            Fail(n, "UpdaterTexts 형식 있음", "없음", "C14");
            return;
        }
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        FieldInfo[] consts = texts.GetFields(all).Where(f => f.IsLiteral && f.FieldType == typeof(string)).ToArray();
        string? appWindowXaml = root is null ? null : Path.Combine(root, "src", "KFTCTaxCAP", "Views", "Update", "UpdateProgressWindow.xaml");
        XDocument? windowDoc = appWindowXaml is not null && File.Exists(appWindowXaml) ? XDocument.Load(appWindowXaml) : null;
        foreach (FieldInfo f in consts)
        {
            string updValue = (string)f.GetRawConstantValue();
            FieldInfo? appField = typeof(UpdateProgressViewModel).GetField(f.Name, all);
            if (appField is not null && appField.IsLiteral)
            {
                string appValue = (string)appField.GetRawConstantValue();
                Expect(n, $"문구 {f.Name}", updValue == appValue, $"\"{appValue}\"(앱 UpdateProgressViewModel.{f.Name})", $"\"{updValue}\"", "C14(문구도 같은 방식으로 비교)");
            }
            else if (f.Name == "WindowTitle")
            {
                string? title = windowDoc?.Root?.Attribute("Title")?.Value;
                Expect(n, "문구 WindowTitle", title is not null && updValue == title, $"\"{title ?? "(앱 XAML 없음)"}\"(앱 UpdateProgressWindow.xaml Title)", $"\"{updValue}\"", "C14");
            }
            else if (f.Name == "LogoText")
            {
                bool found = windowDoc is not null && windowDoc.Descendants().Any(e => e.Name.LocalName == "TextBlock" && e.Attribute("Text")?.Value == updValue);
                Expect(n, "문구 LogoText", found, "앱 UpdateProgressWindow.xaml TextBlock Text와 같음", $"\"{updValue}\" {(found ? "있음" : "없음")}", "C14");
            }
            else
            {
                Expect(n, $"문구 {f.Name}", false, "앱에 같은 이름 상수", "없음", "C14(UpdaterTexts는 앱 UpdateProgressViewModel 상수와 이름이 같음)");
            }
        }

        // 단계 이름 — 앱은 ViewModel 인스턴스의 단계 표시기에서 읽는다.
        string[]? updSteps = texts.GetField("StepLabels", all)?.GetValue(null) as string[];
        var progress = new UpdateProgressViewModel(V("1.0.1"), null);
        string appSteps = string.Join(",", progress.Steps.Select(s => s.Label));
        Expect(n, "단계 이름 4개", updSteps is not null && string.Join(",", updSteps) == appSteps, appSteps, updSteps is null ? "없음" : string.Join(",", updSteps), "C14·C13(1·2단계 체크, 3·4단계 문구가 앱과 같음)");

        // 버전 표기(PRD §2) — 로딩창 exe VersionDisplay = 앱 RtmsVersion.ToDisplay
        MethodInfo? display = texts.GetMethod("VersionDisplay", all);
        foreach (string code in new[] { "0104", "0100", "1203", "9999" })
        {
            string? u = display?.Invoke(null, new object[] { code }) as string;
            string a = VCode(code).ToDisplay();
            Expect(n, $"버전 표기 {code}", u == a, a, u ?? "없음", "§2(버전 표기)·C12(부제 Ver 표기)");
        }
    }

    // ==================================================================
    // mock — 가짜 서버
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
                $@"src\KFTCTaxCAP.RtmsMock\bin\Debug\net48\KFTCTaxCAP.RtmsMock.exe --port {port} --start — 그다음 --update-auto-test mock 다시 실행)");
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
        string realUpdateDir = UpdatePackageExtractor.DefaultBaseDirectory;
        string realUpdateBefore = DescribeDir(realUpdateDir);
        var ctx = new MockContext(root);
        Directory.CreateDirectory(ctx.AppDir);
        var capture = new CaptureSink();
        FileLogger.ConfigureSinks(new FileLogSink(), capture);
        ctx.Capture = capture;
        FileLogger.Info($"{_prefix} 테스트 폴더 {root}, 테스트 레지스트리 HKCU\\{TestKeyPath}, 실제 UPDATE 키 {(_realKeyExistedAtStart ? "있음" : "없음")}, " +
                        $"실제 update 폴더 {realUpdateBefore}, 로딩창 exe 컴팩트(UpdaterDisplay.IsCompact) {UpdaterDisplay.IsCompact}");

        var results = new List<(string name, bool ok, long ms)>();
        void Run(string name, Action body)
        {
            int before = _failed;
            UpdateCoordination.ResetForTest();
            capture.Clear();
            var sw = Stopwatch.StartNew();
            try
            {
                body();
            }
            catch (Exception ex)
            {
                Fail(name, "예외 없이 결과 반환", $"예외 {ex.GetType().Name}: {ex.Message}", "§6.3·C10(RunAsync는 던지지 않음)");
            }
            finally
            {
                ctx.Store.TryClearPending(out _);
                ctx.Store.TryClearInstallResultAndTrigger(out _);
                TryDeleteChildren(ctx.BaseDir);
                TryDeleteChildren(ctx.TempRoot);
                TryControl("/__mock/versions?set=" + BaseVersions);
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
            SetVersions(BaseVersions);

            Run("#3 현재 = 최신", () => Mock3UpToDate(ctx));
            Run("#4 새 버전(일반·트레이)", () => Mock4NewVersion(ctx));
            Run("#5 ① 2초 지연 → 로딩창", () => Mock5Delay2(ctx));
            Run("#6 8초 지연 → 5초 포기", () => Mock6Delay8(ctx));
            Run("#7 실패 4종", () => Mock7Failures(ctx));
            Run("#8 고유번호 빈 값", () => Mock8NoKiosk(ctx));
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
            FileLogger.ConfigureSinks(new FileLogSink());
        }

        Run("뒷정리", () =>
        {
            const string n = "뒷정리";
            bool keyGone;
            using (RegistryKey? k = Registry.CurrentUser.OpenSubKey(TestKeyPath))
                keyGone = k is null;
            Expect(n, "테스트 하위 키 삭제", keyGone, "없음", keyGone ? "없음" : "남음", "P49-5 완료 조건");
            Expect(n, "테스트 폴더 삭제", !Directory.Exists(root), "없음", Directory.Exists(root) ? "남음" : "없음", "P49-5 완료 조건(update 폴더 정리)");
            bool existsNow = RealUpdateKeyExists();
            Expect(n, "실제 UPDATE 키 존재 여부 불변", existsNow == _realKeyExistedAtStart, _realKeyExistedAtStart ? "있음" : "없음", existsNow ? "있음" : "없음", "P49-5 완료 조건");
            string before = Describe(realBefore), after = Describe(SnapshotRealUpdateKey());
            Expect(n, "실제 UPDATE 값 불변", before == after, before, after, "P49-5 완료 조건(UPDATE 레지스트리 값)");
            string realUpdateAfter = DescribeDir(realUpdateDir);
            Expect(n, "실제 update 폴더 불변", realUpdateAfter == realUpdateBefore, realUpdateBefore, realUpdateAfter, "P49-5 완료 조건(update 폴더)");
            Dictionary<string, object> after2 = GetInfo();
            long afterLength = ToLong(after2, "fileLength");
            string afterSha = (GetString(after2, "fileSha256") ?? string.Empty).ToLowerInvariant();
            string afterVersions = string.Join(",", GetList(after2, "versions").Select(o => o?.ToString()));
            Expect(n, "가짜 서버 ③ 파일·버전 표 원래대로", afterLength == originalLength && afterSha == originalSha && afterVersions == originalVersions,
                $"{originalLength}바이트 {originalSha}, 표 {originalVersions}", $"{afterLength}바이트 {afterSha}, 표 {afterVersions}", "P49-5(끝나면 원래대로)");
        });

        bool allPassed = _failed == 0;
        FileLogger.Info(
            $"{_prefix} [Phase49 P49-5] 완료 — " +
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
            Store = new UpdatePendingStore(TestKeyPath);
            Extractor = new UpdatePackageExtractor(BaseDir);
            Pid = Process.GetCurrentProcess().Id;
            GoodZip = MakeZip(("KFTCTaxCAP_Setup_1.0.4.exe", "MZ-update-auto-test 설치 파일(가짜)"), ("docs/readme.txt", "update-auto-test"));
        }

        internal string Root { get; }
        internal string BaseDir { get; }
        internal string TempRoot { get; }
        internal string AppDir { get; }
        internal string AppExe { get; }
        internal UpdatePendingStore Store { get; }
        internal UpdatePackageExtractor Extractor { get; }
        internal int Pid { get; }
        internal byte[] GoodZip { get; }
        internal CaptureSink Capture { get; set; } = null!;

        /// <summary>
        /// 운영 <see cref="AutoUpdateCheck.CreateDefaultEngine"/>과 같은 조립(5초 클라이언트 <see cref="AutoUpdateCheck.CreateAutoClient"/>) — 설정은 테스트 값,
        /// 주소는 가짜 서버(또는 <paramref name="baseUrl"/>), 압축 해제·대기는 테스트 폴더·하위 키, 핸드오프는 기록만.
        /// </summary>
        internal UpdateEngine Engine(string currentCode, string kioskId, Func<string>? baseUrl = null)
        {
            Func<string> url = baseUrl ?? (() => _baseUrl);
            return new UpdateEngine(
                () => new ShopSettings { KioskId = kioskId, VanMode = "OT" }, _ => url(), currentCode,
                Extractor, Store,
                new UpdaterHandoff(HandoffMode.RecordOnly, AppExe, null, TempRoot, Pid, UpdaterHandoff.DefaultReadyTimeout, null),
                createClient: AutoUpdateCheck.CreateAutoClient);
        }
    }

    /// <summary>운영 <see cref="AutoUpdateCheck"/> 한 번 + 표시·닫기 요청 시각 + 엔진 만들기 횟수 + 진행 단계.</summary>
    private sealed class AutoProbe
    {
        private readonly object _gate = new();
        private readonly Stopwatch _sw = new();

        internal AutoProbe(Func<UpdateEngine> createEngine)
        {
            Check = new AutoUpdateCheck(() =>
            {
                Interlocked.Increment(ref EngineCreates);
                return createEngine();
            });
            Check.ShowLoadingRequested += (_, _) => { lock (_gate) ShowAt.Add(_sw.ElapsedMilliseconds); };
            Check.CloseLoadingRequested += (_, _) => { lock (_gate) CloseAt.Add(_sw.ElapsedMilliseconds); };
        }

        internal AutoUpdateCheck Check { get; }
        internal int EngineCreates;
        internal List<long> ShowAt { get; } = new();
        internal List<long> CloseAt { get; } = new();
        internal List<UpdateStage> Stages { get; } = new();
        internal long ElapsedMs { get; private set; }
        internal AutoUpdateCheckResult? Result { get; private set; }

        internal AutoUpdateCheckResult Run(bool tray)
        {
            var input = new AutoUpdateCheckInput(isTargetLaunch: true, autoUpdateOn: true, installResultPresent: false, relaunchInTray: tray);
            var progress = new StageRecorder(Stages);
            _sw.Restart();
            Result = Check.RunAsync(input, progress, CancellationToken.None).GetAwaiter().GetResult();
            ElapsedMs = _sw.ElapsedMilliseconds;
            return Result;
        }

        internal string Describe()
        {
            lock (_gate)
            {
                return $"{Result?.Outcome}/{Result?.Run?.Kind.ToString() ?? "-"}, 표시 {ShowAt.Count}회[{string.Join(",", ShowAt)}ms], 닫기 {CloseAt.Count}회[{string.Join(",", CloseAt)}ms], " +
                       $"LoadingShowRequested={Result?.LoadingShowRequested}, 경과 {ElapsedMs}ms, 엔진 만들기 {EngineCreates}";
            }
        }
    }

    private sealed class StageRecorder : IProgress<UpdateProgress>
    {
        private readonly List<UpdateStage> _stages;

        internal StageRecorder(List<UpdateStage> stages) => _stages = stages;

        public void Report(UpdateProgress value)
        {
            lock (_stages)
            {
                if (_stages.Count == 0 || _stages[_stages.Count - 1] != value.Stage)
                    _stages.Add(value.Stage);
            }
        }
    }

    /// <summary>#3 — 현재 = 최신(현재 0104, 표 최신 0104): 요청 ①②, 결과 최신(<c>NoNewerVersion</c>), 로딩창 표시 요청 없음, 로그 INFO(ERROR·WARN 없음).</summary>
    private static void Mock3UpToDate(MockContext ctx)
    {
        const string n = "#3 현재 = 최신";
        Prepare("normal");
        var p = new AutoProbe(() => ctx.Engine("0104", TestKioskId));
        AutoUpdateCheckResult r = p.Run(tray: false);
        Expect(n, "결과 최신", r.Outcome == AutoUpdateCheckOutcome.UpToDate && r.Run?.Kind == UpdateRunResultKind.NoNewerVersion && r.Exception is null,
            "UpToDate(NoNewerVersion)", p.Describe(), "P49-5 표 #3·C9(NoNewerVersion → 2단계)·§6.2-4");
        List<RecordedRequest> reqs = GetRequests();
        RecordedRequest? ver = reqs.FirstOrDefault(q => q.Api == "version");
        Expect(n, "요청 ①②", ApiSeq(reqs) == "token,version" && ver is not null && ver.Query.Contains("prog_ver_code=0104") && IsBearer(ver.Authorization),
            "token,version(② prog_ver_code=0104, Bearer)", $"{ApiSeq(reqs)} {ver?.Query}", "P49-5 표 #3·§6.2-2(① → ②)·§3.2 1번");
        Expect(n, "로딩창 표시 요청 없음", p.ShowAt.Count == 0 && p.CloseAt.Count == 0 && !r.LoadingShowRequested && p.ElapsedMs < 1000,
            "표시 0·닫기 0(1초 안에 끝남)", p.Describe(), "P49-5 표 #3·D21·§6.4(1초 안에 끝나면 띄우지 않음)");
        ExpectLogLevels(n, ctx, expectInfo: true, expectWarn: false, expectError: false, "C9(최신 INFO)");
        Expect(n, "대기 기록 없음", ctx.Store.ReadPending().Status == PendingStatus.None, "없음", ctx.Store.ReadPending().ToString(), "§4.2(새 버전 없으면 진행 안 함)");
    }

    /// <summary>
    /// #4 — 새 버전(현재 0101, 최신 0104), 일반·트레이: ①②③ 같은 토큰, 핸드오프 기록 최신 코드, 재실행 모드 = 입력, <c>--current</c>(C12),
    /// 로딩창 표시 요청(새 버전 있음, §6.2-3 — 트레이도), 닫기 요청 없음(핸드오프면 앱 종료, C9).
    /// </summary>
    private static void Mock4NewVersion(MockContext ctx)
    {
        const string n = "#4 새 버전";
        foreach (bool tray in new[] { false, true })
        {
            string mode = tray ? "tray" : "normal";
            string m = $"{n} {mode}";
            Prepare("normal");
            var p = new AutoProbe(() => ctx.Engine("0101", TestKioskId));
            AutoUpdateCheckResult r = p.Run(tray);
            UpdateRunResult? run = r.Run;
            Expect(m, "결과 핸드오프", r.Outcome == AutoUpdateCheckOutcome.HandedOff && r.IsHandedOff && run?.Kind == UpdateRunResultKind.HandedOff && run.TargetVerCode == "0104",
                "HandedOff, 목표 0104(최신)", p.Describe() + $", 목표 {run?.TargetVerCode ?? "-"}", "P49-5 표 #4·§6.2-3(최신 버전으로)·C10(Latest)");
            string args = run?.Handoff?.Arguments ?? string.Empty;
            Expect(m, "핸드오프 기록(기록만)", run?.Handoff is { RecordedOnly: true, IsSuccess: true }, "RecordedOnly, 성공", run?.Handoff?.ToString() ?? "없음", "P49-5(핸드오프 기록만)");
            Expect(m, "인자 --mode·--target", args.Contains($" --mode {mode} --target 0104 "),
                $"--mode {mode} --target 0104", args, "D22(원래 모드 — 직접 실행 normal / --tray는 tray)·C2·§6.4");
            Expect(m, "인자 --current(C12)", Regex.IsMatch(args, @" --current 0101(\s|$)"), "--current 0101", args, "C12(현재 버전 — 부제용)");
            bool compactArg = Regex.IsMatch(args, @" --compact(\s|$)");
            Expect(m, "인자 --compact = 앱이 고른 모드", compactArg == UpdaterDisplay.IsCompact, $"--compact {(UpdaterDisplay.IsCompact ? "있음" : "없음")}(UpdaterDisplay.IsCompact={UpdaterDisplay.IsCompact})",
                compactArg ? "있음" : "없음", "C12·D25(컴팩트 여부는 앱이 인자로 넘김)");

            List<RecordedRequest> reqs = GetRequests();
            string? verAuth = reqs.FirstOrDefault(q => q.Api == "version")?.Authorization;
            string? dlAuth = reqs.FirstOrDefault(q => q.Api == "download")?.Authorization;
            Expect(m, "요청 ①②③", ApiSeq(reqs) == "token,version,download", "token,version,download(① 한 번)", ApiSeq(reqs), "P49-5 표 #4·§6.3(같은 토큰으로 ③까지)·§3.2 1번");
            Expect(m, "②③ 같은 토큰", IsBearer(verAuth) && string.Equals(verAuth, dlAuth, StringComparison.Ordinal),
                "② Bearer = ③ Bearer", $"② {Mask(verAuth)} / ③ {Mask(dlAuth)}", "§3.2 1번(자동은 같은 토큰으로 ③까지)·§6.3");
            Expect(m, "로딩창 표시 1회·닫기 0", p.ShowAt.Count == 1 && p.CloseAt.Count == 0 && r.LoadingShowRequested,
                "표시 1(새 버전 있음 — 트레이도), 닫기 0(핸드오프)", p.Describe(), "§6.2-3(새 버전이 있으면 로딩창, 트레이 기동이어도)·C9(HandedOff → 앱 종료)");
            string stages;
            lock (p.Stages)
                stages = string.Join(",", p.Stages);
            Expect(m, "진행 단계 내려받기까지", p.Stages.Contains(UpdateStage.Downloading) && p.Stages.Contains(UpdateStage.StartingInstall),
                "Downloading … StartingInstall 포함", stages, "C10(progress를 로딩창으로)·§6.2-3");
            Expect(m, "PENDING_VER = 0104(테스트 키)", ctx.Store.ReadPending().VerCode == "0104", "0104", ctx.Store.ReadPending().ToString(), "§4.2 3단계·C1");
            UpdateTrigger trigger = ctx.Store.ReadTrigger(out string? triggerRaw);
            Expect(m, "PENDING_TRIGGER = auto(테스트 키)", trigger == UpdateTrigger.Auto && triggerRaw == UpdatePendingStore.TriggerAutoText,
                "\"auto\"", $"{trigger} 원문 {triggerRaw ?? "없음"}", "C24(자동 업데이트 → 새 앱은 카드)");
            ctx.Store.TryClearPending(out _);
            TryDeleteChildren(ctx.BaseDir);
        }
    }

    /// <summary>
    /// #5 — ① 2초 지연, 현재 = 최신(0104): 1초 시점에 로딩창 표시 요청 1회, 결과(최신) 뒤 닫기 요청 1회(C9 — 핸드오프가 아니면 닫고 2단계).
    /// 이어서 같은 지연 + 새 버전: 표시 1회, 닫기 0(핸드오프).
    /// </summary>
    private static void Mock5Delay2(MockContext ctx)
    {
        const string n = "#5 ① 2초 지연";
        Prepare("delay", "&api=token&delay=2");
        var p = new AutoProbe(() => ctx.Engine("0104", TestKioskId));
        AutoUpdateCheckResult r = p.Run(tray: false);
        Expect(n, "결과 최신(시간 초과 아님)", r.Outcome == AutoUpdateCheckOutcome.UpToDate && r.Run?.Kind == UpdateRunResultKind.NoNewerVersion,
            "UpToDate(NoNewerVersion) — 2초 < 5초 제한", p.Describe(), "D20(5초)·§6.2");
        long show = p.ShowAt.FirstOrDefault();
        Expect(n, "1초 시점 표시 요청 1회", p.ShowAt.Count == 1 && show >= 900 && show <= 1600 && r.LoadingShowRequested,
            "1회, 약 1000ms(허용 900~1600ms — 타이머·스레드 지연 여유)", p.Describe(), "P49-5 표 #5·D21·§6.4(1초가 넘으면 버전 확인 단계로 띄움)");
        long close = p.CloseAt.FirstOrDefault();
        Expect(n, "결과 뒤 닫기 요청 1회", p.CloseAt.Count == 1 && close >= show && close >= 1900,
            "1회, 표시 뒤·① 응답(약 2000ms) 뒤", p.Describe(), "P49-5 표 #5·C9(로딩창이 있으면 닫고 2단계)·§6.2-4");
        Expect(n, "요청 ①②", ApiSeq(GetRequests()) == "token,version", "token,version", ApiSeq(GetRequests()), "§6.2-2");

        // 같은 지연 + 새 버전 → 이미 떠 있는 로딩창을 이어서 씀(§6.2-3): 표시 1회(중복 없음), 닫기 0(핸드오프)
        const string n2 = "#5 ① 2초 지연 + 새 버전";
        Prepare("delay", "&api=token&delay=2");
        var q = new AutoProbe(() => ctx.Engine("0101", TestKioskId));
        AutoUpdateCheckResult r2 = q.Run(tray: true);
        Expect(n2, "핸드오프, 표시 1회(중복 없음)·닫기 0", r2.Outcome == AutoUpdateCheckOutcome.HandedOff && q.ShowAt.Count == 1 && q.CloseAt.Count == 0,
            "HandedOff, 표시 1, 닫기 0", q.Describe(), "§6.2-3(이미 떠 있으면 그대로 이어서)·C9·C10(한 실행에 최대 한 번)");
        Expect(n2, "요청 ①②③", ApiSeq(GetRequests()) == "token,version,download", "token,version,download", ApiSeq(GetRequests()), "§6.3");
    }

    /// <summary>
    /// #6 — 8초 지연: ①에 걸면 약 5초에 <c>Timeout</c>, ②에 걸면 ① 뒤 약 5초에 <c>Timeout</c>(합쳐 10초 이내). ③ 없음, 표시 1·닫기 1, 정상 진행(던지지 않음), ERROR.
    /// </summary>
    private static void Mock6Delay8(MockContext ctx)
    {
        foreach (string api in new[] { "token", "version" })
        {
            string n = $"#6 {(api == "token" ? "①" : "②")} 8초 지연";
            Prepare("delay", $"&api={api}&delay=8");
            var p = new AutoProbe(() => ctx.Engine("0101", TestKioskId));
            AutoUpdateCheckResult r = p.Run(tray: false);
            Expect(n, "Timeout, 정상 진행", r.Outcome == AutoUpdateCheckOutcome.Failed && r.Run?.Kind == UpdateRunResultKind.Timeout && r.Exception is null,
                "Failed(Timeout), 예외 없음", p.Describe() + (r.Exception is null ? "" : $", 예외 {r.Exception.GetType().Name}"), "P49-5 표 #6·§6.3(시간 초과 → 현재 버전으로 정상 기동)·§7");
            Expect(n, "약 5초에 포기", p.ElapsedMs >= 4500 && p.ElapsedMs <= 7000,
                "4500~7000ms(요청 전체 5초 + ① 왕복 여유), 10초 이내", p.ElapsedMs + "ms", "D20·§6.3(①② 각 요청 전체 5초, 결제 서버가 약 10초를 넘지 않게)");
            string expectSeq = api == "token" ? "token" : "token,version";
            Expect(n, "③ 없음", ApiSeq(GetRequests()) == expectSeq, expectSeq + "(download 없음)", ApiSeq(GetRequests()), "P49-5 표 #6");
            Expect(n, "로딩창 표시 1·닫기 1", p.ShowAt.Count == 1 && p.CloseAt.Count == 1, "표시 1(1초 넘음), 닫기 1(실패 → 2단계)", p.Describe(), "D21·C9·§6.3(로딩창을 닫고 정상 기동)");
            ExpectLogLevels(n, ctx, expectInfo: null, expectWarn: null, expectError: true, "§7(네트워크 오류 / 시간 초과 — 자동 건너뜀, ERROR)·C9");
            // 늦은 응답(8초)이 다음 시나리오 기록에 섞이지 않게 기다린다.
            Thread.Sleep(Math.Max(0, 8500 - (int)p.ElapsedMs));
        }
    }

    /// <summary>#7 — 연결 거부 / token-text-error / version-list-missing-latest / token-900: 실패 종류, 표시 요청 0, 정상 진행(던지지 않음), ERROR.</summary>
    private static void Mock7Failures(MockContext ctx)
    {
        var cases = new (string label, string scenario, bool refuse, UpdateRunResultKind kind, string seq, string prd)[]
        {
            ("연결 거부", "normal", true, UpdateRunResultKind.NetworkError, "(없음)", "§7(네트워크 오류 — 자동 건너뜀, ERROR)"),
            ("token-text-error", "token-text-error", false, UpdateRunResultKind.Malformed, "token", "§7(응답 형식 오류 — text 응답, ERROR)·§3.1.1"),
            ("version-list-missing-latest", "version-list-missing-latest", false, UpdateRunResultKind.Malformed, "token,version", "§3.3(내역 일관성 → 형식 오류)·§7·Phase 48 인계"),
            ("token-900", "token-900", false, UpdateRunResultKind.Rejected, "token", "§7(respCode ≠ 000 — 자동 건너뜀, ERROR 코드·메시지)·§3.2(900)"),
        };
        foreach ((string label, string scenario, bool refuse, UpdateRunResultKind kind, string seq, string prd) in cases)
        {
            string n = "#7 " + label;
            Prepare(scenario);
            ctx.Capture.Clear();
            string url = refuse ? "http://127.0.0.1:" + FreePort().ToString(CultureInfo.InvariantCulture) : _baseUrl;
            var p = new AutoProbe(() => ctx.Engine("0101", TestKioskId, () => url));
            AutoUpdateCheckResult r = p.Run(tray: false);
            Expect(n, "실패 종류", r.Outcome == AutoUpdateCheckOutcome.Failed && r.Run?.Kind == kind && r.Exception is null,
                $"Failed({kind}), 예외 없음", p.Describe(), "P49-5 표 #7·" + prd);
            ExpectNoAlertChannel(n);
            ExpectLoadingFollowsOneSecondRule(n, p);
            Expect(n, "요청", ApiSeq(GetRequests()) == seq, seq, ApiSeq(GetRequests()), "§3.1.1(재시도 없음)·" + prd);
            ExpectLogLevels(n, ctx, expectInfo: null, expectWarn: null, expectError: true, prd);
            Expect(n, "대기 기록 없음", ctx.Store.ReadPending().Status == PendingStatus.None, "없음", ctx.Store.ReadPending().ToString(), "§6.3");
        }
    }

    /// <summary>#8 — 키오스크 고유번호 빈 값(주입): 요청 0건, <c>NoKioskId</c>, WARN(ERROR 아님), 표시 요청 0.</summary>
    private static void Mock8NoKiosk(MockContext ctx)
    {
        const string n = "#8 고유번호 빈 값";
        Prepare("normal");
        var p = new AutoProbe(() => ctx.Engine("0101", string.Empty));
        AutoUpdateCheckResult r = p.Run(tray: false);
        Expect(n, "NoKioskId, 정상 진행", r.Outcome == AutoUpdateCheckOutcome.Failed && r.Run?.Kind == UpdateRunResultKind.NoKioskId && r.Exception is null,
            "Failed(NoKioskId), 예외 없음", p.Describe(), "P49-5 표 #8·§6.3(고유번호 빈 값 → 정상 기동)·§7");
        Expect(n, "요청 0건", ApiSeq(GetRequests()) == "(없음)", "(없음)", ApiSeq(GetRequests()), "P49-5 표 #8·§7");
        Expect(n, "로딩창 표시 0", p.ShowAt.Count == 0 && p.CloseAt.Count == 0, "표시 0·닫기 0", p.Describe(), "§6.3·D21");
        ExpectNoAlertChannel(n);
        ExpectLogLevels(n, ctx, expectInfo: null, expectWarn: true, expectError: false, "P49-5 표 #8·§7(고유번호 빈 값 — WARN)·C9(고유번호 빈 값 WARN)");
    }

    /// <summary>
    /// "알림창 요청 0"(P49-5 표 #7·PRD §6.3 "사용자 알림창은 띄우지 않고 로그만") — 확인 서비스가 호출자에게 낼 수 있는 요청은 로딩창 표시·닫기 둘뿐이고
    /// 알림(창) 요청 통로가 없음을 형식으로 확인한다(C10: 표시·닫기 요청만 콜백/이벤트로).
    /// </summary>
    private static void ExpectNoAlertChannel(string n)
    {
        string events = string.Join(",", typeof(AutoUpdateCheck).GetEvents(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Select(e => e.Name).OrderBy(x => x, StringComparer.Ordinal));
        Expect(n, "알림창 요청 0(요청 통로는 로딩창 표시·닫기뿐)", events == "CloseLoadingRequested,ShowLoadingRequested",
            "CloseLoadingRequested,ShowLoadingRequested", events, "P49-5 표 #7·§6.3(알림창 없이 로그만)·C10");
    }

    /// <summary>
    /// 로딩창은 1초 규칙대로(D21·§6.4) — 1초 안에 끝나면 표시 0·닫기 0, 1초를 넘기면 표시 1·닫기 1(실패면 닫고 2단계, C9). 경계(0.9~1.1초)는 표시·닫기 횟수가 같기만 보면 된다.
    /// (Windows는 닫힌 루프백 포트로의 연결 거부가 TCP 재시도로 약 2초 걸려 연결 거부에서도 로딩창이 뜬다 — 규칙대로의 동작.)
    /// </summary>
    private static void ExpectLoadingFollowsOneSecondRule(string n, AutoProbe p)
    {
        bool ok = p.ElapsedMs < 900 ? p.ShowAt.Count == 0 && p.CloseAt.Count == 0
            : p.ElapsedMs >= 1100 ? p.ShowAt.Count == 1 && p.CloseAt.Count == 1 && p.ShowAt[0] >= 900 && p.CloseAt[0] >= p.ShowAt[0]
            : p.ShowAt.Count == p.CloseAt.Count && p.ShowAt.Count <= 1;
        Expect(n, "로딩창 1초 규칙", ok, "경과 < 0.9초면 표시 0·닫기 0 / ≥ 1.1초면 1초 시점 표시 1·결과 뒤 닫기 1", p.Describe(), "D21·§6.4(1초 안에 끝나면 띄우지 않음)·C9(실패 → 닫고 2단계)");
    }

    // ------------------------------------------------------------------
    // 로그 수준 판정(PRD §7·C9) — LogCategory.Update 기록만
    // ------------------------------------------------------------------

    private static void ExpectLogLevels(string n, MockContext ctx, bool? expectInfo, bool? expectWarn, bool? expectError, string prd)
    {
        // 백그라운드 결과 로그가 늦게 올 수 있어 잠깐 기다린다.
        Thread.Sleep(150);
        List<LogRecord> logs = ctx.Capture.UpdateRecords();
        int info = logs.Count(l => l.Level == LogLevel.Info), warn = logs.Count(l => l.Level == LogLevel.Warn), error = logs.Count(l => l.Level == LogLevel.Error);
        bool ok = (expectInfo is null || (info > 0) == expectInfo) && (expectWarn is null || (warn > 0) == expectWarn) && (expectError is null || (error > 0) == expectError);
        string Want(string name, bool? v) => v is null ? "" : $"{name} {(v.Value ? "있음" : "없음")} ";
        Expect(n, "로그 수준(UPDATE)", ok, (Want("INFO", expectInfo) + Want("WARN", expectWarn) + Want("ERROR", expectError)).Trim(),
            $"INFO {info}, WARN {warn}, ERROR {error}{LogSample(logs)}", prd);
    }

    private static string LogSample(List<LogRecord> logs) =>
        logs.Count == 0 ? "" : " — " + string.Join(" | ", logs.Where(l => l.Level != LogLevel.Info).Concat(logs.Where(l => l.Level == LogLevel.Info)).Take(3)
            .Select(l => $"[{l.Level}] {Shorten(l.Message, 120)}"));

    private static string Shorten(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + "…";

    /// <summary>실행 동안만 덧붙이는 기록용 싱크(파일 기록은 <see cref="FileLogSink"/>가 그대로 한다).</summary>
    private sealed class CaptureSink : ILogSink
    {
        private readonly List<LogRecord> _records = new();

        public void Write(LogRecord record)
        {
            lock (_records)
                _records.Add(record);
        }

        public void WriteThenBoundary(LogRecord record, string boundaryLabel) => Write(record);

        public void WriteBoundaryThenWrite(LogRecord record, string boundaryLabel) => Write(record);

        public void WriteStartupBanner()
        {
        }

        internal void Clear()
        {
            lock (_records)
                _records.Clear();
        }

        internal List<LogRecord> UpdateRecords()
        {
            lock (_records)
                return _records.Where(r => r.Category == LogCategory.Update).ToList();
        }
    }

    // ------------------------------------------------------------------
    // 디자인 일치(C14) — XAML 원본 키별 비교
    // ------------------------------------------------------------------

    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string? FindSourceRoot()
    {
        var starts = new List<string>();
        string? env = Environment.GetEnvironmentVariable("KFTCTAXCAP_SRC_ROOT");
        if (!string.IsNullOrWhiteSpace(env))
            starts.Add(env!);
        starts.Add(AppDomain.CurrentDomain.BaseDirectory);
        starts.Add(Environment.CurrentDirectory);
        foreach (string start in starts)
        {
            DirectoryInfo? d;
            try { d = new DirectoryInfo(start); } catch (Exception) { continue; }
            while (d is not null)
            {
                if (Directory.Exists(Path.Combine(d.FullName, "src", "KFTCTaxCAP", "Themes")) && Directory.Exists(Path.Combine(d.FullName, "src", "KFTCTaxCAP.Updater", "Themes")))
                    return d.FullName;
                d = d.Parent;
            }
        }
        return null;
    }

    /// <summary><c>x:Key</c>가 있는 요소(처음 나온 것) — 키 → 요소.</summary>
    private static Dictionary<string, XElement> KeyedElements(XDocument doc)
    {
        var d = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (XElement e in doc.Descendants())
        {
            string? key = e.Attribute(XamlNs + "Key")?.Value;
            if (key is not null && !d.ContainsKey(key))
                d[key] = e;
        }
        return d;
    }

    /// <summary>요소 정규형 — 종류(네임스페이스 + 이름) · 속성(<c>x:Key</c>·xmlns 제외, 이름순) · 글자 값 · 하위 요소(차례대로). 주석·공백 차이는 무시, 16진 색은 대문자.</summary>
    private static string Canonical(XElement e)
    {
        var sb = new StringBuilder();
        sb.Append('<').Append(e.Name.NamespaceName).Append(':').Append(e.Name.LocalName);
        foreach (XAttribute a in e.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name != XamlNs + "Key").OrderBy(a => a.Name.ToString(), StringComparer.Ordinal))
            sb.Append(' ').Append(a.Name.ToString()).Append("=\"").Append(NormalizeValue(a.Value)).Append('"');
        sb.Append('>');
        string text = string.Concat(e.Nodes().OfType<XText>().Select(t => t.Value));
        sb.Append(NormalizeValue(text));
        foreach (XElement c in e.Elements())
            sb.Append(Canonical(c));
        sb.Append("</>");
        return sb.ToString();
    }

    private static string NormalizeValue(string s)
    {
        string v = Regex.Replace(s.Trim(), @"\s+", " ");
        v = Regex.Replace(v, @"\s*,\s*", ",");
        return Regex.IsMatch(v, "^#[0-9A-Fa-f]{3,8}$") ? v.ToUpperInvariant() : v;
    }

    // ==================================================================
    // 판정·보조
    // ==================================================================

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

    /// <summary>공백을 지우고 끝 마침표 유무는 무시하고 비교(PRD 표 칸은 마침표를 뺀 문장이다 — Phase 48 하네스와 같은 규칙).</summary>
    private static bool SameText(string? actual, string prd) =>
        actual is not null && Squash(actual).TrimEnd('.') == Squash(prd).TrimEnd('.');

    private static string Squash(string s) => Regex.Replace(s, @"\s+", string.Empty);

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

    /// <summary>요청 기록 지우기(시나리오 normal) + 발급 토큰 전부 만료 → 시나리오 걸기.</summary>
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

    private static void SetVersions(string codes)
    {
        string body = GetControl("/__mock/versions?set=" + Uri.EscapeDataString(codes));
        string now = Json.DeserializeObject(body) is Dictionary<string, object> d ? string.Join(",", GetList(d, "versions").Select(o => o?.ToString())) : "";
        if (now != codes)
            throw new InvalidOperationException($"가짜 서버 버전 표 바꾸기 실패(/__mock/versions가 있는 가짜 서버가 필요): 요청 {codes}, 응답 {body}");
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
        internal RecordedRequest(string api, string query, string? authorization)
        {
            Api = api;
            Query = query;
            Authorization = authorization;
        }

        internal string Api { get; }
        internal string Query { get; }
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
            list.Add(new RecordedRequest(api, GetString(d, "query") ?? "", auth));
        }
        return list;
    }

    private static string ApiSeq(List<RecordedRequest> reqs) => reqs.Count == 0 ? "(없음)" : string.Join(",", reqs.Select(r => r.Api));

    private static bool IsBearer(string? auth) => auth is not null && auth.StartsWith("Bearer ", StringComparison.Ordinal) && auth.Length > 7 + 10;

    /// <summary>로그용 — 토큰 원문을 남기지 않는다(PRD §7, 앞 10자 + …) + 원문 SHA-256 앞 8자리(같은지 보이도록).</summary>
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
        Path.Combine(Path.GetTempPath(), "KFTCTaxCAP update-auto-test", DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture));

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

    /// <summary>폴더 상태 한 줄 — 없음 / 항목 수와 이름.</summary>
    private static string DescribeDir(string dir)
    {
        if (!Directory.Exists(dir))
            return "없음";
        string[] entries = Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray()!;
        return $"있음(항목 {entries.Length}개{(entries.Length == 0 ? "" : ": " + string.Join(",", entries))})";
    }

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

    private static string? GetString(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) ? v?.ToString() : null;

    private static long ToLong(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) && v is not null ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : -1;

    private static IEnumerable<object> GetList(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) && v is IEnumerable e and not string ? e.Cast<object>() : Enumerable.Empty<object>();
}
