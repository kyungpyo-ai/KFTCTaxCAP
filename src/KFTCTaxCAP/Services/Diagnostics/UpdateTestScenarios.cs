using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using KFTCTaxCAP.Services.Settings;
using KFTCTaxCAP.Services.Update;
using Microsoft.Win32;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 47 P47-6 진단 하네스 <c>--update-test self|mock [포트]</c>(docs/app_update/development_plan.md P47-6) — 업데이트 적용 엔진
/// (<see cref="UpdateEngine"/>)·압축 해제(<see cref="UpdatePackageExtractor"/>)·완료 보고 대기(<see cref="UpdatePendingStore"/>)·
/// 핸드오프(<see cref="UpdaterHandoff"/>)·④ 재전송(<see cref="UpdateConfirmReporter"/>)을 운영 코드 그대로 검증한다.
///
/// <para><b>기대값은 PRD(§3.1.1·§4.2·§4.3·§7)와 실행계획서 계약 C1~C5에서 가져온다</b> — 구현이 지금 돌려주는 값을 보고 맞추지 않는다.
/// 검사마다 "기대 / 실제 / 근거"를 한 줄씩 남긴다.</para>
///
/// <para><b>바꿔 끼우는 것</b>(계획서 P47-6 규칙): 핸드오프 실행(인자만 기록 — #7만 실행 모드 + 없는 로딩창 exe 폴더), 재전송 간격 표(짧은 표),
/// 압축 해제·임시 기준 폴더(<c>%TEMP%\KFTCTaxCAP update-test\…</c> — 실제 <c>%LOCALAPPDATA%\KFTCTaxCAP\update</c>·<c>%TEMP%\KFTCTaxCAP_update</c>가
/// 아님), 레지스트리 하위 키(<c>HKCU\…\UPDATE\__update_test</c> — 실제 <c>UPDATE</c> 값은 건드리지 않음), 설정(키오스크 고유번호·VAN Mode를
/// 테스트 객체로 주입 — 실제 가맹점 설정을 바꾸지 않음), 기준 주소(가짜 서버). 끝나면 테스트 하위 키·폴더를 지운다.</para>
///
/// <para><b>실행 방법</b></para>
/// <list type="number">
/// <item><c>self</c>: 네트워크 없이 <c>KFTCTaxCAP.exe --update-test self</c>.</item>
/// <item><c>mock</c>: 가짜 서버를 먼저 띄운다 — <c>src\KFTCTaxCAP.RtmsMock\bin\Debug\net48\KFTCTaxCAP.RtmsMock.exe --port 18080 --start</c>.
///   그다음 <c>KFTCTaxCAP.exe --update-test mock [포트]</c>(포트 생략 시 18080). 하네스가 ③ 파일을 제어 주소(<c>POST /__mock/file</c>)로 바꿔
///   쓰고 끝에 원래 파일로 되돌린다.</item>
/// <item>결과는 오늘 로그(<c>C:\KFTC_PosAgent\KFTCTaxLog\KFTCTaxCAP&lt;yyMMdd&gt;.log</c>)의 <c>[update-test self]</c>·<c>[update-test mock]</c>
///   줄과 종합 한 줄. 앱이 관리자 권한(requireAdministrator)이라 인자로 띄우기 어려우면 32비트 PowerShell에서 리플렉션으로
///   <see cref="RunSelf"/>·<see cref="RunMock(int)"/>을 직접 부른다(<c>KFTCTaxCAP.Services.Diagnostics.UpdateTestScenarios</c>의 NonPublic Static).</item>
/// </list>
/// </summary>
internal static class UpdateTestScenarios
{
    private const string SelfPrefix = "[update-test self]";
    private const string MockPrefix = "[update-test mock]";

    /// <summary>테스트 전용 레지스트리 하위 키 — 실제 <c>UPDATE</c> 값(<c>PENDING_VER</c> 등)과 섞이지 않는다.</summary>
    private const string TestKeyPath = UpdatePendingStore.DefaultKeyPath + @"\__update_test";

    /// <summary>테스트용 키오스크 고유번호(12자리 → ④ <c>term_unique_no</c>는 앞 10자리 + 12번째 자리, PRD §3.5).</summary>
    private const string TestKioskId = "123456789012";

    /// <summary>엔진의 "현재 버전" — 가짜 서버 기본 버전 표(0102·0103·0104)가 전부 이보다 높다.</summary>
    private const string CurrentVerCode = "0101";

    /// <summary>④ 재전송 짧은 간격 표(운영 표의 모양 — 즉시 → 늘어남 → 마지막 값 반복).</summary>
    private static readonly TimeSpan[] ShortRetryDelays = { TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) };

    private static readonly Regex DigitsOnly14 = new("^[0-9]{14}$");

    private static readonly JavaScriptSerializer Json = new() { MaxJsonLength = 16 * 1024 * 1024 };

    /// <summary>가짜 서버 제어 전용 — <see cref="RtmsClient"/>와 분리.</summary>
    private static readonly HttpClient ControlHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    private static string _prefix = SelfPrefix;
    private static int _passed;
    private static int _failed;
    private static string _baseUrl = string.Empty;

    /// <summary>가짜 서버 요청 기록의 <c>Authorization: Bearer</c>에서 모은 토큰 원문(#14 검색 대상 — 로그에 원문으로 쓰지 않는다).</summary>
    private static readonly HashSet<string> SeenTokens = new(StringComparer.Ordinal);

    // ==================================================================
    // self — 오프라인
    // ==================================================================

    internal static bool RunSelf()
    {
        _prefix = SelfPrefix;
        _passed = 0;
        _failed = 0;
        string root = NewTestRoot();
        _realKeyExistedAtStart = RealUpdateKeyExists();
        Dictionary<string, string> realBefore = SnapshotRealUpdateKey();
        FileLogger.Info($"{_prefix} 시작 — 테스트 폴더 {root}, 테스트 레지스트리 HKCU\\{TestKeyPath}, 실제 UPDATE 키 {(_realKeyExistedAtStart ? "있음" : "없음")}");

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

        try
        {
            DeleteTestKey();
            Run("S1 압축 해제", () => SelfExtract(Path.Combine(root, "update base")));
            Run("S2 대기 저장소", SelfPendingStore);
            Run("S3 INSTALL_RESULT", SelfInstallResult);
            Run("S4 재전송 간격 표", SelfRetryDelays);
            Run("S5 핸드오프 인자(C2)", () => SelfHandoffArguments(root));
            Run("S6 로딩창 exe 실행 실패", () => SelfHandoffLaunchFailures(root));
            Run("S7 updater 로그 90일 정리", () => SelfLogRetention(Path.Combine(root, "log retention")));
        }
        finally
        {
            DeleteTestKey();
            DeleteTestRoot(root);
        }

        Run("S8 뒷정리", () => ExpectCleanState("S8 뒷정리", root, realBefore));

        bool allPassed = _failed == 0;
        FileLogger.Info(
            $"{_prefix} [Phase47 P47-6] 완료 — " + string.Join(", ", results.Select(r => $"{r.name.Split(' ')[0]}={(r.ok ? "통과" : "실패")}")) +
            $" | 검사 {_passed + _failed}건(통과 {_passed}, 실패 {_failed}), 종합={(allPassed ? "통과" : "실패")}");
        return allPassed;
    }

    /// <summary>S1 — 계약 C4 + PRD §8(Zip Slip). 정상·같은 버전 덮어쓰기·Zip Slip 5종·루트 exe 0/2개·손상 2종.</summary>
    private static void SelfExtract(string baseDir)
    {
        const string n = "S1 압축 해제";
        Directory.CreateDirectory(baseDir);
        var extractor = new UpdatePackageExtractor(baseDir);
        string target = Path.Combine(baseDir, "0104");

        // 정상 — 루트 exe 1개 + 하위 폴더(디렉터리 항목 포함, 백슬래시 이름) + 하위 폴더의 exe(루트가 아니므로 개수에 안 듦)
        byte[] okZip = MakeZip(("KFTCTaxCAP_Setup_1.0.4.exe", "MZ-테스트"), ("docs/", null), ("docs/readme.txt", "hello"), ("sub\\deep\\a.exe", "MZ"));
        UpdateExtractResult r = extractor.Extract(new ArraySegment<byte>(okZip), "0104");
        string expectedSetup = Path.Combine(target, "KFTCTaxCAP_Setup_1.0.4.exe");
        Expect(n, "정상 zip", r.IsSuccess, "성공", r.ToString(), "계약 C4");
        Expect(n, "설치 파일 = 루트 exe", PathEquals(r.SetupPath, expectedSetup) && File.Exists(expectedSetup),
            expectedSetup, r.SetupPath ?? "null", "계약 C4(루트 .exe 정확히 1개)");
        Expect(n, "대상 폴더 = update\\<4자리>", PathEquals(r.TargetDirectory, target), target, r.TargetDirectory, "계약 C4·PRD §4.2 2단계");
        Expect(n, "하위 폴더도 전부 풂", File.Exists(Path.Combine(target, "docs", "readme.txt")) && File.Exists(Path.Combine(target, "sub", "deep", "a.exe")),
            "docs\\readme.txt, sub\\deep\\a.exe 존재", ListFiles(target), "계약 C4(하위 폴더·다른 파일 있어도 됨)");

        // 같은 버전 폴더가 이미 있으면 비우고 다시
        File.WriteAllText(Path.Combine(target, "stale.txt"), "old");
        r = extractor.Extract(new ArraySegment<byte>(okZip), "0104");
        Expect(n, "같은 버전 폴더 덮어쓰기", r.IsSuccess && !File.Exists(Path.Combine(target, "stale.txt")),
            "성공 + 이전 파일 없음", $"{r.Failure}, stale.txt {(File.Exists(Path.Combine(target, "stale.txt")) ? "남음" : "없음")}", "계약 C4(비우고 전부 풂)");

        // Zip Slip — 하나라도 벗어나면 전체 실패, 대상 폴더 밖·안 모두 남지 않음
        string marker = "updtest_slip_" + Guid.NewGuid().ToString("N").Substring(0, 8);
        string drive = Path.GetPathRoot(baseDir)!;
        var slips = new (string entry, string outside)[]
        {
            ("..\\" + marker + "_a.txt", Path.Combine(baseDir, marker + "_a.txt")),
            ("../" + marker + "_b.txt", Path.Combine(baseDir, marker + "_b.txt")),
            ("a/../../" + marker + "_c.txt", Path.Combine(baseDir, marker + "_c.txt")),
            ("/" + marker + "_d.txt", Path.Combine(drive, marker + "_d.txt")),
            (drive + marker + "_e.txt", Path.Combine(drive, marker + "_e.txt")),
            ("../0105evil/" + marker + "_f.txt", Path.Combine(baseDir, "0105evil", marker + "_f.txt")),
        };
        foreach ((string entry, string outside) in slips)
        {
            // 위험 항목을 정상 항목 뒤에 둬 "검사 전에 쓰기 시작"하면 드러나게 한다.
            byte[] z = MakeZip(("KFTCTaxCAP_Setup_1.0.5.exe", "MZ"), ("ok.txt", "x"), (entry, "evil"));
            UpdateExtractResult s = extractor.Extract(new ArraySegment<byte>(z), "0105");
            bool leftOutside = File.Exists(outside);
            bool leftTarget = Directory.Exists(Path.Combine(baseDir, "0105"));
            Expect(n, $"Zip Slip '{entry}'", s.Failure == UpdateExtractFailure.ZipSlip && !leftOutside && !leftTarget,
                "ZipSlip 전체 실패, 밖 파일·update\\0105 폴더 없음",
                $"{s.Failure}, 밖 파일 {(leftOutside ? "있음" : "없음")}, 대상 폴더 {(leftTarget ? "있음" : "없음")}", "§8(Zip Slip)·P47-1");
            TryDeleteFile(outside);
        }
        Expect(n, "형제 폴더 우회(update\\0105evil) 생기지 않음", !Directory.Exists(Path.Combine(baseDir, "0105evil")),
            "없음", Directory.Exists(Path.Combine(baseDir, "0105evil")) ? "있음" : "없음", "P47-1 확인 포인트(대상 + 구분자)");

        // 루트 exe 0개 / 2개
        r = extractor.Extract(new ArraySegment<byte>(MakeZip(("sub/setup.exe", "MZ"), ("readme.txt", "x"))), "0106");
        Expect(n, "루트 exe 0개", r.Failure == UpdateExtractFailure.NoRootExe && !Directory.Exists(Path.Combine(baseDir, "0106")),
            "NoRootExe, 폴더 없음", $"{r.Failure}, 폴더 {(Directory.Exists(Path.Combine(baseDir, "0106")) ? "있음" : "없음")}", "계약 C4(0개 = 오류)");
        r = extractor.Extract(new ArraySegment<byte>(MakeZip(("KFTCTaxCAP_Setup_1.0.6.exe", "MZ"), ("other.EXE", "MZ"))), "0106");
        Expect(n, "루트 exe 2개(대소문자 섞임)", r.Failure == UpdateExtractFailure.MultipleRootExe && !Directory.Exists(Path.Combine(baseDir, "0106")),
            "MultipleRootExe, 폴더 없음", $"{r.Failure}, 폴더 {(Directory.Exists(Path.Combine(baseDir, "0106")) ? "있음" : "없음")}", "계약 C4(2개 이상 = 오류)");

        // 손상
        r = extractor.Extract(new ArraySegment<byte>(Encoding.ASCII.GetBytes("this is not a zip file at all")), "0107");
        Expect(n, "손상 zip(무작위 바이트)", r.Failure == UpdateExtractFailure.ZipCorrupt && !Directory.Exists(Path.Combine(baseDir, "0107")),
            "ZipCorrupt, 폴더 없음", r.ToString(), "P47-1(zip 손상)");
        r = extractor.Extract(new ArraySegment<byte>(okZip, 0, okZip.Length / 2), "0107");
        Expect(n, "손상 zip(잘림)", r.Failure == UpdateExtractFailure.ZipCorrupt && !Directory.Exists(Path.Combine(baseDir, "0107")),
            "ZipCorrupt, 폴더 없음", r.ToString(), "P47-1(zip 손상)");

        // 지원하지 않는 압축 방식(방식 번호 99) — 디스크 오류가 아니라 zip 손상으로 분류(CP1 L-5), 폴더 없음
        byte[] methodZip = MakeZip(("KFTCTaxCAP_Setup_1.0.7.exe", "MZ-" + new string('x', 200)), ("z.txt", "zz"));
        PatchCompressionMethod(methodZip, 99);
        r = extractor.Extract(new ArraySegment<byte>(methodZip), "0107");
        Expect(n, "지원하지 않는 압축 방식", r.Failure == UpdateExtractFailure.ZipCorrupt && !Directory.Exists(Path.Combine(baseDir, "0107")),
            "ZipCorrupt, 폴더 없음", r.ToString(), "P47-1(zip 손상)·CP1 L-5(지원하지 않는 압축 방식 분류)");

        Expect(n, "정리(TryCleanAll)", extractor.TryCleanAll(out IReadOnlyList<string> errors) && Directory.GetFileSystemEntries(baseDir).Length == 0,
            "기준 폴더 하위 없음", $"남은 항목 {Directory.GetFileSystemEntries(baseDir).Length}, 오류 {string.Join(";", errors)}", "§8(남은 업데이트 파일 정리)");
    }

    /// <summary>S2 — 계약 C1 <c>PENDING_VER</c>·<c>PENDING_AT</c>. 테스트 하위 키에서만.</summary>
    private static void SelfPendingStore()
    {
        const string n = "S2 대기 저장소";
        var store = new UpdatePendingStore(TestKeyPath);
        Expect(n, "키 경로", store.KeyPath == TestKeyPath, TestKeyPath, store.KeyPath, "P47-6 규칙(테스트 하위 키)");
        Expect(n, "값 없음", store.ReadPending().Status == PendingStatus.None, "None", store.ReadPending().ToString(), "계약 C1");

        bool wrote = store.TryWritePending("0104", new DateTime(2026, 11, 3, 13, 4, 5), out string? writeError);
        PendingRecord p = store.ReadPending();
        Expect(n, "쓰기 → 읽기", wrote && p.Status == PendingStatus.Valid && p.VerCode == "0104" && p.RawAt == "20261103130405",
            "Valid 0104, PENDING_AT=20261103130405(yyyyMMddHHmmss)", $"{p} {writeError}", "계약 C1");
        Expect(n, "REG_SZ 형식", ValueKind(UpdatePendingStore.PendingVerValueName) == RegistryValueKind.String
                && ValueKind(UpdatePendingStore.PendingAtValueName) == RegistryValueKind.String,
            "PENDING_VER·PENDING_AT 모두 REG_SZ", $"{ValueKind(UpdatePendingStore.PendingVerValueName)}/{ValueKind(UpdatePendingStore.PendingAtValueName)}", "계약 C1(모두 REG_SZ)");

        bool cleared = store.TryClearPending(out _);
        Expect(n, "삭제", cleared && store.ReadPending().Status == PendingStatus.None && ValueKind(UpdatePendingStore.PendingAtValueName) is null,
            "PENDING_VER·PENDING_AT 함께 없음", store.ReadPending().ToString(), "계약 C1(PENDING_AT은 PENDING_VER와 함께)");

        foreach (string bad in new[] { "1.04", "", "104", "01045", "abcd" })
        {
            SetTestValue(UpdatePendingStore.PendingVerValueName, bad);
            PendingRecord b = store.ReadPending();
            Expect(n, $"PENDING_VER=\"{bad}\"", b.Status == PendingStatus.Invalid, "형식 오류(Invalid)", b.ToString(), "계약 C1(목표 버전 4자리)·P47-1");
        }
        store.TryClearPending(out _);

        // 계약 C24 — PENDING_TRIGGER(manual|auto). 대기와 함께 쓰고, 경로 없음이면 지우고, 대기 삭제·원복·INSTALL_RESULT 삭제 때 함께 지운다.
        Expect(n, "시작 경로 값 없음 → Unspecified", store.ReadTrigger(out string? noneRaw) == UpdateTrigger.Unspecified && noneRaw is null,
            "Unspecified, 원문 없음", $"{store.ReadTrigger(out _)}, 원문 {noneRaw ?? "없음"}", "계약 C24(값 없음 → 카드)");
        foreach ((UpdateTrigger trigger, string text) in new[] { (UpdateTrigger.Manual, "manual"), (UpdateTrigger.Auto, "auto") })
        {
            bool tw = store.TryWritePending("0104", new DateTime(2026, 11, 10, 9, 0, 0), trigger, out string? tErr);
            UpdateTrigger tr = store.ReadTrigger(out string? tRaw);
            Expect(n, $"대기 + 시작 경로 {text} 쓰기 → 읽기", tw && tr == trigger && tRaw == text && store.ReadPending().VerCode == "0104"
                    && ValueKind(UpdatePendingStore.PendingTriggerValueName) == RegistryValueKind.String,
                $"PENDING_TRIGGER=\"{text}\"(REG_SZ) → {trigger}, PENDING_VER 0104", $"{tr} 원문 {tRaw ?? "없음"} {ValueKind(UpdatePendingStore.PendingTriggerValueName)} {store.ReadPending()} {tErr}", "계약 C24");
        }
        store.TryWritePending("0104", new DateTime(2026, 11, 10, 9, 0, 0), out _);
        Expect(n, "경로 없이 다시 쓰기 → 지난 값 지움", ValueKind(UpdatePendingStore.PendingTriggerValueName) is null && store.ReadTrigger(out _) == UpdateTrigger.Unspecified,
            "PENDING_TRIGGER 없음", $"{ValueKind(UpdatePendingStore.PendingTriggerValueName)?.ToString() ?? "없음"}", "계약 C24(지난 실행 값이 남지 않게)");
        foreach (string unknown in new[] { "MANUAL", "", "tray", " manual" })
        {
            store.TryWriteTriggerRaw(unknown, out _);
            Expect(n, $"알 수 없는 값 \"{unknown}\" → Unspecified", store.ReadTrigger(out _) == UpdateTrigger.Unspecified,
                "Unspecified(카드)", store.ReadTrigger(out _).ToString(), "계약 C24(알 수 없는 값 → 카드)");
        }
        SetTestValue(UpdatePendingStore.PendingTriggerValueName, 1);
        Expect(n, "문자열이 아닌 형식 → Unspecified", store.ReadTrigger(out _) == UpdateTrigger.Unspecified, "Unspecified", store.ReadTrigger(out _).ToString(), "계약 C24");

        store.TryWritePending("0104", new DateTime(2026, 11, 10, 9, 0, 0), UpdateTrigger.Manual, out _);
        store.TryClearPending(out _);
        Expect(n, "대기 삭제 → 시작 경로도 삭제", ValueKind(UpdatePendingStore.PendingTriggerValueName) is null, "PENDING_TRIGGER 없음",
            ValueKind(UpdatePendingStore.PendingTriggerValueName)?.ToString() ?? "없음", "계약 C24");

        store.TryWritePending("0104", new DateTime(2026, 11, 10, 9, 0, 0), UpdateTrigger.Manual, out _);
        store.TryRestorePending(new PendingRecord(PendingStatus.Valid, "0103", "0103", "20261101090000"), out _);
        Expect(n, "대기 원복 → 시작 경로 삭제", ValueKind(UpdatePendingStore.PendingTriggerValueName) is null && store.ReadPending().VerCode == "0103",
            "PENDING_VER 0103, PENDING_TRIGGER 없음", $"{store.ReadPending()} 시작 경로 {ValueKind(UpdatePendingStore.PendingTriggerValueName)?.ToString() ?? "없음"}", "계약 C24·C1");
        store.TryClearPending(out _);

        store.TryWriteTriggerRaw("manual", out _);
        store.TryWriteInstallResultRaw("0104|0|20261110090000|-", out _);
        bool both = store.TryClearInstallResultAndTrigger(out _);
        Expect(n, "INSTALL_RESULT와 함께 삭제", both && store.ReadInstallResult() is null && ValueKind(UpdatePendingStore.PendingTriggerValueName) is null,
            "INSTALL_RESULT·PENDING_TRIGGER 없음", $"설치 결과 {(store.ReadInstallResult() is null ? "없음" : "남음")}, 시작 경로 {ValueKind(UpdatePendingStore.PendingTriggerValueName)?.ToString() ?? "없음"}",
            "계약 C24(새 앱이 INSTALL_RESULT와 함께 읽고 지움)");
    }

    /// <summary>S3 — 계약 C1 <c>INSTALL_RESULT</c> 4칸 + <c>-</c> 규칙(CP1 L-1) + 설치 실패 때 updater 로그 안내(PRD §4.3, CP1 M-1).</summary>
    private static void SelfInstallResult()
    {
        const string n = "S3 INSTALL_RESULT";
        string spacedLog = @"C:\Users\kftc user\AppData\Local\Temp\KFTCTaxCAP_update\20261103115959\install_0104.log";
        var wellFormed = new (string raw, string code, string? log)[]
        {
            ($"0104|0|20261103120000|{spacedLog}", "0", spacedLog),
            (@"0104|1|20261103120000|C:\x\install_0104.log", "1", @"C:\x\install_0104.log"),
            (@"0104|-1|20261103120000|C:\x\install_0104.log", "-1", @"C:\x\install_0104.log"),
            (@"0104|TIMEOUT|20261103120000|C:\x\install_0104.log", "TIMEOUT", @"C:\x\install_0104.log"),
            ("0104|START_FAILED|20261103120000|-", "START_FAILED", null),
            ("0104|1|20261103120000|-", "1", null),
        };
        foreach ((string raw, string code, string? log) in wellFormed)
        {
            InstallResultRecord? rec = InstallResultRecord.Parse(raw);
            Expect(n, $"정상 \"{raw}\"",
                rec is not null && rec.IsWellFormed && rec.TargetVerCode == "0104" && rec.ResultCode == code && rec.Timestamp == "20261103120000" && rec.LogPath == log,
                $"형식 정상, 목표 0104, 결과 {code}, 시각 20261103120000, 로그 {(log ?? "없음(-)")}", rec?.ToString() ?? "null",
                log is null ? "계약 C1(`-` = 설치 로그 경로 없음, CP1 L-1)" : "계약 C1(경로 공백 보존)");
            Expect(n, $"종료 코드 0 판정 \"{code}\"", rec is not null && rec.IsExitCodeZero == (code == "0"),
                code == "0" ? "성공" : "실패", rec?.IsExitCodeZero.ToString() ?? "null", "§4.3·§7");
        }

        foreach (string bad in new[] { "abc", "0104|0|20261103120000", "1.04|0|20261103120000|C:\\x.log", "0104|0|2026-11-03|C:\\x.log",
                     "0104|1|20261103120000|", "0104|0|20261103120000|C:\\x.log|extra" })
        {
            InstallResultRecord? rec = InstallResultRecord.Parse(bad);
            Expect(n, $"형식 오류 \"{bad}\"", rec is not null && !rec.IsWellFormed && rec.Raw == bad,
                "형식 오류 + 원문 그대로(로그용)", rec?.ToString() ?? "null",
                bad.Count(ch => ch == '|') > 3
                    ? "계약 C1(정확히 4칸 — 5칸 이상은 형식 오류, 2026-11-03 사용자 결정 CP2 L-1)"
                    : "P47-1(형식이 틀리면 원문 그대로)·계약 C1(빈 칸은 `-`로)");
        }

        // 설치 실패(종료 코드 ≠ 0·TIMEOUT)면 KFTCUpdater{yyMMdd}.log에 설치 로그가 붙어 있다(PRD §4.3) — 새 앱의 ERROR 줄이 그 파일을 가리켜야 찾을 수 있다.
        string updaterLog = Path.Combine(LogPaths.LogDirectory, "Updater", "KFTCUpdater261103.log");
        foreach ((string code, bool appended) in new[] { ("1", true), ("-1", true), ("TIMEOUT", true), ("0", false), ("START_FAILED", false) })
        {
            InstallResultRecord rec = InstallResultRecord.Parse($"0104|{code}|20261103120000|C:\\x.log")!;
            bool mentions = rec.UpdaterLogHint.IndexOf(updaterLog, StringComparison.OrdinalIgnoreCase) >= 0;
            Expect(n, $"updater 로그 안내 — 결과 {code}", mentions == appended,
                appended ? $"{updaterLog} 안내" : "안내 없음(설치 로그를 붙이지 않는 경우)", rec.UpdaterLogHint.Length == 0 ? "(없음)" : rec.UpdaterLogHint,
                "§4.3(설치 실패면 KFTCUpdater{yyMMdd}.log에 이어 붙임)·계약 C3 4단계");
        }

        // 저장소 왕복(테스트 하위 키)
        var store = new UpdatePendingStore(TestKeyPath);
        string raw0 = wellFormed[0].raw;
        bool w = store.TryWriteInstallResultRaw(raw0, out _);
        InstallResultRecord? read = store.ReadInstallResult();
        Expect(n, "저장소 쓰기 → 읽기", w && read is not null && read.Raw == raw0 && read.IsWellFormed, raw0, read?.ToString() ?? "null", "계약 C1");
        bool c = store.TryClearInstallResult(out _);
        Expect(n, "저장소 삭제", c && store.ReadInstallResult() is null, "없음", store.ReadInstallResult()?.ToString() ?? "없음", "계약 C1(새 앱이 로그로 옮긴 뒤 삭제)");
    }

    /// <summary>S4 — PRD §4.2 재전송 간격: 즉시 → 1분 → 5분 → 30분 → 이후 1시간마다, 상한 없음.</summary>
    private static void SelfRetryDelays()
    {
        const string n = "S4 재전송 간격 표";
        IReadOnlyList<TimeSpan> table = UpdateConfirmReporter.DefaultRetryDelays;
        var expected = new (int attempt, TimeSpan delay)[]
        {
            (1, TimeSpan.Zero), (2, TimeSpan.FromMinutes(1)), (3, TimeSpan.FromMinutes(5)), (4, TimeSpan.FromMinutes(30)),
            (5, TimeSpan.FromHours(1)), (6, TimeSpan.FromHours(1)), (100, TimeSpan.FromHours(1)), (100000, TimeSpan.FromHours(1)),
        };
        foreach ((int attempt, TimeSpan delay) in expected)
        {
            TimeSpan actual = UpdateConfirmReporter.GetDelayBeforeAttempt(table, attempt);
            Expect(n, $"{attempt}번째 시도 전", actual == delay, delay.ToString(), actual.ToString(),
                attempt == 1 ? "§4.2(기동 직후)" : attempt <= 5 ? "§4.2(1분 → 5분 → 30분 → 이후 1시간)" : "§4.2(상한 없음 — 1시간 반복)");
        }
    }

    /// <summary>S5 — 계약 C2 인자 문자열(값에 공백이 있으면 큰따옴표) + 인자만 기록 모드.</summary>
    private static void SelfHandoffArguments(string root)
    {
        const string n = "S5 핸드오프 인자(C2)";
        const string setup = @"C:\Users\kftc user\AppData\Local\KFTCTaxCAP\update\0104\KFTCTaxCAP_Setup_1.0.4.exe";
        const string app = @"C:\Program Files (x86)\KFTC\KFTCTaxCAP\KFTCTaxCAP.exe";
        string ready = UpdaterHandoff.ReadyEventPrefix + "4242";
        Expect(n, "준비됨 이벤트 이름", ready == @"Local\KFTCTaxCAP_UpdaterReady_4242",
            @"Local\KFTCTaxCAP_UpdaterReady_<앱 PID>", ready, "계약 C2(준비됨 신호)");

        string normal = UpdaterHandoff.BuildArguments(setup, app, 4242, false, "0104", ready);
        string expectedNormal = $"--setup \"{setup}\" --app \"{app}\" --pid 4242 --mode normal --target 0104 --ready {ready}";
        Expect(n, "normal(공백 경로)", normal == expectedNormal, expectedNormal, normal, "계약 C2");

        string tray = UpdaterHandoff.BuildArguments(@"C:\a\s.exe", @"C:\b\KFTCTaxCAP.exe", 7, true, "0102", UpdaterHandoff.ReadyEventPrefix + "7");
        string expectedTray = "--setup \"C:\\a\\s.exe\" --app \"C:\\b\\KFTCTaxCAP.exe\" --pid 7 --mode tray --target 0102 --ready Local\\KFTCTaxCAP_UpdaterReady_7";
        Expect(n, "tray(공백 없는 경로도 따옴표)", tray == expectedTray, expectedTray, tray, "계약 C2");

        Expect(n, "로딩창 exe 이름", UpdaterHandoff.UpdaterExeName == "KFTCTaxCAP.Updater.exe", "KFTCTaxCAP.Updater.exe", UpdaterHandoff.UpdaterExeName, "계약 C2·PRD §4.3");

        // 인자만 기록 모드 — 실행·복사 없이 C2 인자와 사본 경로(<tempRoot>\yyyyMMddHHmmss\KFTCTaxCAP.Updater.exe)만 돌려준다.
        string tempRoot = Path.Combine(root, "temp root");
        string appExe = Path.Combine(root, "app dir", "KFTCTaxCAP.exe");
        var fixedTime = new DateTime(2026, 11, 3, 9, 8, 7);
        var handoff = new UpdaterHandoff(HandoffMode.RecordOnly, appExe, null, tempRoot, 4242, UpdaterHandoff.DefaultReadyTimeout, () => fixedTime);
        HandoffResult h = handoff.HandOffAsync(new HandoffRequest(setup, "0104", true)).GetAwaiter().GetResult();
        string expectedArgs = $"--setup \"{setup}\" --app \"{appExe}\" --pid 4242 --mode tray --target 0104 --ready {ready}";
        string expectedCopy = Path.Combine(tempRoot, "20261103090807", "KFTCTaxCAP.Updater.exe");
        Expect(n, "기록 모드 결과", h.IsSuccess && h.RecordedOnly && h.Arguments == expectedArgs, $"성공(기록만), 인자 {expectedArgs}", h.ToString(), "계약 C2");
        Expect(n, "기록 모드 사본 경로", PathEquals(h.UpdaterPath, expectedCopy), expectedCopy, h.UpdaterPath ?? "null", "계약 C2(실행 위치 %TEMP%\\KFTCTaxCAP_update\\<yyyyMMddHHmmss>\\)");
        Expect(n, "기록 모드는 아무것도 만들지 않음", !Directory.Exists(tempRoot), "임시 폴더 없음", Directory.Exists(tempRoot) ? "있음" : "없음", "P47-2(인자만 기록)");
    }

    // ==================================================================
    // mock — 가짜 서버 상대 시나리오 #1~#16
    // ==================================================================

    internal static bool RunMock() => RunMock(18080);

    internal static bool RunMock(int port)
    {
        _prefix = MockPrefix;
        _passed = 0;
        _failed = 0;
        SeenTokens.Clear();
        _baseUrl = $"http://127.0.0.1:{port}";

        // #14용: 이번 실행 시작 시점의 오늘 로그 위치(이후 덧붙은 부분만 검색).
        LogMark runStart = MarkLog();
        string updaterLogPath = Path.Combine(LogPaths.UpdaterLogDirectory, LogPaths.BuildUpdaterFileName(DateTime.Now));
        long updaterLogStart = SafeFileLength(updaterLogPath);

        FileLogger.Info($"{_prefix} 시작 — 가짜 서버 {_baseUrl}");
        if (!Ping())
        {
            FileLogger.Error(LogCategory.App,
                $"{_prefix} ★ 가짜 서버 {_baseUrl}에 연결할 수 없습니다. 가짜 서버를 먼저 실행하세요(" +
                $@"src\KFTCTaxCAP.RtmsMock\bin\Debug\net48\KFTCTaxCAP.RtmsMock.exe --port {port} --start — 그다음 --update-test mock 다시 실행)");
            FileLogger.Info($"{_prefix} [전체] 완료 — 종합=실패(가짜 서버 없음)");
            return false;
        }

        // 원래 ③ 파일 — 내려받아 두지 않는다. 가짜 서버가 업로드 전 파일을 기억하고 ?restore=1로 되돌린다(CP2 M-1: 요청 본문 상한보다
        // 큰 실제 업데이트 zip도 되돌리기 위해). 여기서는 길이·해시만 기억해 끝에 같아졌는지 확인한다.
        Dictionary<string, object> info = GetInfo();
        bool originalIsDefault = info.TryGetValue("fileIsDefault", out object? d0) && d0 is bool b0 && b0;
        long originalLength = ToLong(info, "fileLength");
        string originalSha = (GetString(info, "fileSha256") ?? string.Empty).ToLowerInvariant();
        string latest = GetString(info, "latestProgVerCode") ?? string.Empty;
        FileLogger.Info($"{_prefix} 가짜 서버 정보 — 원래 파일 {(originalIsDefault ? "기본 테스트 zip" : GetString(info, "fileSource"))}({originalLength}바이트, SHA-256 {originalSha}), 버전 표 " +
                        $"{string.Join(",", GetList(info, "versions").Select(o => o?.ToString()))}, 최신 {latest}");

        string root = NewTestRoot();
        _realKeyExistedAtStart = RealUpdateKeyExists();
        Dictionary<string, string> realBefore = SnapshotRealUpdateKey();
        var ctx = new MockContext(root, latest);
        Directory.CreateDirectory(ctx.AppDir);
        Directory.CreateDirectory(ctx.NoUpdaterDir);
        FileLogger.Info($"{_prefix} 테스트 폴더 {root}, 테스트 레지스트리 HKCU\\{TestKeyPath}, 현재 버전 {CurrentVerCode}");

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
                CollectTokens();
                ctx.Store.TryClearPending(out _);
                ctx.Store.TryClearInstallResultAndTrigger(out _);
                TryDeleteChildren(ctx.BaseDir);
                TryDeleteChildren(ctx.TempRoot);
            }
            sw.Stop();
            bool ok = _failed == before;
            results.Add((name, ok, sw.ElapsedMilliseconds));
            FileLogger.Info($"{_prefix} [{name}] 시나리오 {(ok ? "통과" : "실패")} — 경과 {sw.ElapsedMilliseconds}ms");
        }

        try
        {
            DeleteTestKey();
            if (Latest(ctx) != "0104")
                FileLogger.Warn($"{_prefix} 가짜 서버 최신 버전이 {latest} — 기본 버전 표(0102·0103·0104)가 아니어도 진행한다");
            UploadFile(ctx.GoodZip);

            Run("#1 normal 최신", () => Mock1Latest(ctx));
            Run("#2 지정 버전(상향·하향)", () => Mock2Specific(ctx));
            Run("#3 hash-mismatch / size-mismatch", () => Mock3Mismatch(ctx));
            Run("#4 download-320", () => Mock4Download320(ctx));
            Run("#5 token-900", () => Mock5Token900(ctx));
            Run("#6 루트 exe 2개 zip", () => Mock6TwoRootExe(ctx));
            Run("#7 핸드오프 실패", () => Mock7HandoffFailed(ctx));
            Run("#8 같은 버전", () => Mock8SameVersion(ctx));
            Run("#9 ④ confirm-fail-then-ok", () => Mock9ConfirmFailThenOk(ctx));
            Run("#10 ④ token-invalid", () => Mock10TokenInvalid(ctx));
            Run("#11 ④ 버전 불일치", () => Mock11VersionMismatch(ctx));
            Run("#12 ④ reset 계속", () => Mock12Reset(ctx));
            Run("#13 키오스크 고유번호 빈 값", () => Mock13NoKiosk(ctx));
            Run("#15 압축 해제 뒤 취소", () => Mock15CancelAfterExtract(ctx));
            Run("#16 대기 기록 실패", () => Mock16PendingWriteFailed(ctx));
            Run("#17 ② 내역 불일치", () => Mock17ListInconsistent(ctx));
            Run("#18 ④ confirm-300-broken", () => Mock18ConfirmBroken(ctx));
            Run("#19 정리 — 로딩창 exe 끝난 뒤", () => Mock19CleanupAfterUpdaterExit(ctx));
        }
        finally
        {
            // 가짜 서버를 원래 상태로(파일·시나리오), 테스트 하위 키·폴더 삭제
            TryControl("/__mock/reset");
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

        Run("#14 토큰 원문 로그", () => Mock14TokenLog(runStart, updaterLogPath, updaterLogStart));
        Run("뒷정리", () =>
        {
            ExpectCleanState("뒷정리", root, realBefore);
            Dictionary<string, object> after = GetInfo();
            long afterLength = ToLong(after, "fileLength");
            string afterSha = (GetString(after, "fileSha256") ?? string.Empty).ToLowerInvariant();
            bool afterDefault = after.TryGetValue("fileIsDefault", out object? d1) && d1 is bool b1 && b1;
            Expect("뒷정리", "가짜 서버 ③ 파일 원래대로", afterLength == originalLength && afterSha == originalSha && afterDefault == originalIsDefault,
                $"{originalLength}바이트, SHA-256 {originalSha}, 기본={originalIsDefault}", $"{afterLength}바이트, SHA-256 {afterSha}, 기본={afterDefault}",
                "P47-6(끝나면 원래 파일로)·CP2 M-1");
        });

        bool allPassed = _failed == 0;
        FileLogger.Info(
            $"{_prefix} [Phase47 P47-6] 완료 — " +
            string.Join(", ", results.Select(r => $"{r.name.Split(' ')[0]}={(r.ok ? "통과" : "실패")}({r.ms}ms)")) +
            $" | 시나리오 {results.Count}개(통과 {results.Count(r => r.ok)}, 실패 {results.Count(r => !r.ok)}), " +
            $"검사 {_passed + _failed}건(통과 {_passed}, 실패 {_failed}), 종합={(allPassed ? "통과" : "실패")}");
        return allPassed;
    }

    /// <summary>시나리오가 공유하는 테스트 폴더·저장소·엔진 생성.</summary>
    private sealed class MockContext
    {
        internal MockContext(string root, string latest)
        {
            Root = root;
            LatestVerCode = latest;
            BaseDir = Path.Combine(root, "update base");
            TempRoot = Path.Combine(root, "temp root");
            AppDir = Path.Combine(root, "app dir");
            AppExe = Path.Combine(AppDir, "KFTCTaxCAP.exe");
            NoUpdaterDir = Path.Combine(root, "no updater");
            CleanupA = Path.Combine(root, "cleanup update");
            CleanupB = Path.Combine(root, "cleanup temp");
            Store = new UpdatePendingStore(TestKeyPath);
            Extractor = new UpdatePackageExtractor(BaseDir);
            Pid = Process.GetCurrentProcess().Id;
            GoodZip = MakeZip(("KFTCTaxCAP_Setup_1.0.4.exe", "MZ-update-test 설치 파일(가짜)"), ("docs/", null), ("docs/readme.txt", "update-test"));
            TwoExeZip = MakeZip(("KFTCTaxCAP_Setup_1.0.4.exe", "MZ-a"), ("KFTCTaxCAP_Setup_1.0.5.exe", "MZ-b"), ("readme.txt", "x"));
        }

        internal string Root { get; }
        internal string LatestVerCode { get; }
        internal string BaseDir { get; }
        internal string TempRoot { get; }
        internal string AppDir { get; }
        internal string AppExe { get; }
        internal string NoUpdaterDir { get; }
        internal string CleanupA { get; }
        internal string CleanupB { get; }
        internal UpdatePendingStore Store { get; }
        internal UpdatePackageExtractor Extractor { get; }
        internal int Pid { get; }
        internal byte[] GoodZip { get; }
        internal byte[] TwoExeZip { get; }
        internal string Kiosk { get; set; } = TestKioskId;

        internal string ReadyEvent => @"Local\KFTCTaxCAP_UpdaterReady_" + Pid.ToString(CultureInfo.InvariantCulture);

        internal UpdaterHandoff RecordHandoff() =>
            new(HandoffMode.RecordOnly, AppExe, null, TempRoot, Pid, UpdaterHandoff.DefaultReadyTimeout, null);

        internal UpdateEngine Engine(UpdaterHandoff handoff, string current = CurrentVerCode) =>
            new(() => new ShopSettings { KioskId = Kiosk, VanMode = "OT" }, _ => _baseUrl, current, Extractor, Store, handoff);

        internal UpdateConfirmReporter Reporter(string current) =>
            new(() => new ShopSettings { KioskId = Kiosk, VanMode = "OT" }, _ => _baseUrl, current, Store, ShortRetryDelays, new[] { CleanupA, CleanupB });

        /// <summary>정리 대상 폴더에 "남은 업데이트 파일"을 심는다(§8 정리 확인용).</summary>
        internal void SeedCleanup()
        {
            Directory.CreateDirectory(Path.Combine(CleanupA, "0104"));
            File.WriteAllText(Path.Combine(CleanupA, "0104", "KFTCTaxCAP_Setup_1.0.4.exe"), "x");
            Directory.CreateDirectory(Path.Combine(CleanupB, "20261103120000"));
        }

        internal bool CleanupEmpty() =>
            (!Directory.Exists(CleanupA) || Directory.GetFileSystemEntries(CleanupA).Length == 0)
            && (!Directory.Exists(CleanupB) || Directory.GetFileSystemEntries(CleanupB).Length == 0);

        internal bool CleanupSeeded() =>
            File.Exists(Path.Combine(CleanupA, "0104", "KFTCTaxCAP_Setup_1.0.4.exe")) && Directory.Exists(Path.Combine(CleanupB, "20261103120000"));
    }

    private static string Latest(MockContext ctx) => ctx.LatestVerCode;

    /// <summary>#1 — PRD §4.2 1~4단계: ①②③ → 검증 → 압축 해제 → PENDING_VER = 최신 → 핸드오프 인자 C2.</summary>
    private static void Mock1Latest(MockContext ctx)
    {
        const string n = "#1 normal 최신";
        Prepare("normal");
        var progress = new RecordingProgress();
        UpdateRunResult res = ctx.Engine(ctx.RecordHandoff()).RunAsync(UpdateTarget.Latest, false, progress, CancellationToken.None).GetAwaiter().GetResult();
        string latest = ctx.LatestVerCode;

        Expect(n, "결과", res.IsHandedOff && res.Handoff is { RecordedOnly: true }, "HandedOff(인자만 기록)", res.ToString(), "§4.2 1~4");
        List<RecordedRequest> reqs = GetRequests();
        Expect(n, "요청 순서", ApiSeq(reqs) == "token,version,download", "token,version,download(①②③, ④ 없음)", ApiSeq(reqs), "§4.2 1·2단계");
        Expect(n, "목표 = latestProgVerCode", res.TargetVerCode == latest, latest, res.TargetVerCode ?? "null", "§3.3(최신 판정)·C5");
        RecordedRequest? dl = reqs.FirstOrDefault(r => r.Api == "download");
        Expect(n, "③ prog_ver_code = 목표", dl is not null && QueryField(dl.Query, "prog_ver_code") == latest,
            latest, dl is null ? "③ 없음" : QueryField(dl.Query, "prog_ver_code") ?? "null", "§3.4(받을 버전)");
        Expect(n, "② prog_ver_code = 현재", reqs.FirstOrDefault(r => r.Api == "version") is RecordedRequest vr && vr.Query.Contains("prog_ver_code=" + CurrentVerCode),
            CurrentVerCode, reqs.FirstOrDefault(r => r.Api == "version")?.Query ?? "② 없음", "§3.3");

        string expectedSetup = Path.Combine(ctx.BaseDir, latest, "KFTCTaxCAP_Setup_1.0.4.exe");
        Expect(n, "압축 해제 — 설치 파일 = 루트 exe", PathEquals(res.Extract?.SetupPath, expectedSetup) && File.Exists(expectedSetup)
                && File.Exists(Path.Combine(ctx.BaseDir, latest, "docs", "readme.txt")),
            expectedSetup + " (+ docs\\readme.txt)", res.Extract?.ToString() ?? "null", "§4.2 2단계·계약 C4");

        PendingRecord p = ctx.Store.ReadPending();
        Expect(n, "PENDING_VER = 목표, PENDING_AT 14자리", p.Status == PendingStatus.Valid && p.VerCode == latest && p.RawAt is not null && DigitsOnly14.IsMatch(p.RawAt),
            $"Valid {latest}, yyyyMMddHHmmss", p.ToString(), "§4.2 3단계·계약 C1");
        UpdateTrigger noTrigger = ctx.Store.ReadTrigger(out string? noTriggerRaw);
        Expect(n, "시작 경로 지정 안 함 → PENDING_TRIGGER 없음", noTrigger == UpdateTrigger.Unspecified && noTriggerRaw is null,
            "없음(Unspecified — 새 앱은 카드)", $"{noTrigger} 원문 {noTriggerRaw ?? "없음"}", "계약 C24(--update-apply 등 경로 모름)");

        // Phase 49 계약 C12 — 엔진은 현재 버전을 --current로, 앱이 컴팩트로 떠 있으면 --compact를 C2 인자 뒤에 붙인다.
        string expectedArgs = $"--setup \"{expectedSetup}\" --app \"{ctx.AppExe}\" --pid {ctx.Pid} --mode normal --target {latest} --ready {ctx.ReadyEvent}"
                              + $" --current {CurrentVerCode}" + (UpdaterDisplay.IsCompact ? " --compact" : string.Empty);
        Expect(n, "핸드오프 인자", res.Handoff?.Arguments == expectedArgs, expectedArgs, res.Handoff?.Arguments ?? "null", "§4.2 4단계·계약 C2·C12");
        string copyPattern = "^" + Regex.Escape(ctx.TempRoot + "\\") + "[0-9]{14}\\\\KFTCTaxCAP\\.Updater\\.exe$";
        Expect(n, "로딩창 exe 사본 위치", Regex.IsMatch(res.Handoff?.UpdaterPath ?? "", copyPattern, RegexOptions.IgnoreCase),
            ctx.TempRoot + "\\<yyyyMMddHHmmss>\\KFTCTaxCAP.Updater.exe", res.Handoff?.UpdaterPath ?? "null", "§4.3·계약 C2(실행 위치)");

        string stages = string.Join(",", progress.Stages);
        Expect(n, "진행률 단계", stages == "CheckingVersion,Downloading,Verifying,Preparing,StartingInstall",
            "버전 확인 → 다운로드 → 검증 → 준비 → 설치 시작", stages, "계약 C5(진행률)");
        Expect(n, "다운로드 바이트 진행률", progress.MaxReceived >= ctx.GoodZip.Length, $"{ctx.GoodZip.Length}바이트 이상까지", $"{progress.MaxReceived}바이트", "계약 C5(다운로드 바이트)");
    }

    /// <summary>#2 — 지정 버전: ② 없이 ③ <c>prog_ver_code</c> = 지정값(C5), 하향 포함(§5.3), 기동 모드 tray(C2).</summary>
    private static void Mock2Specific(MockContext ctx)
    {
        const string n = "#2 지정 버전";
        // 계약 C24 — 시작 경로를 함께 넘겨 PENDING_TRIGGER(manual/auto)가 대기와 같이 남는지도 본다.
        foreach ((string current, string target, bool tray, string label, UpdateTrigger trigger, string triggerText) in new[]
                 {
                     ("0101", "0103", false, "상향 0101→0103(수동)", UpdateTrigger.Manual, "manual"),
                     ("0103", "0102", true, "하향 0103→0102(tray·자동)", UpdateTrigger.Auto, "auto"),
                 })
        {
            Prepare("normal");
            ctx.Store.TryClearPending(out _);
            UpdateRunResult res = ctx.Engine(ctx.RecordHandoff(), current).RunAsync(UpdateTarget.Specific(target), tray, null, CancellationToken.None, trigger).GetAwaiter().GetResult();
            UpdateTrigger written = ctx.Store.ReadTrigger(out string? writtenRaw);
            Expect(n, $"{label} PENDING_TRIGGER", written == trigger && writtenRaw == triggerText, $"\"{triggerText}\"",
                $"{written} 원문 {writtenRaw ?? "없음"}", "계약 C24(핸드오프 때 시작 경로 기록)");
            List<RecordedRequest> reqs = GetRequests();
            Expect(n, $"{label} 결과", res.IsHandedOff, "HandedOff", res.ToString(), "§4.2·C5");
            Expect(n, $"{label} ② 호출 없음", ApiSeq(reqs) == "token,download", "token,download", ApiSeq(reqs), "C5(지정이면 ① 뒤 ②를 건너뜀)");
            RecordedRequest? dl = reqs.FirstOrDefault(r => r.Api == "download");
            Expect(n, $"{label} ③ prog_ver_code", dl is not null && QueryField(dl.Query, "prog_ver_code") == target, target,
                dl is null ? "③ 없음" : QueryField(dl.Query, "prog_ver_code") ?? "null", "§3.4(받을 버전)");
            Expect(n, $"{label} PENDING_VER", ctx.Store.ReadPending().VerCode == target, target, ctx.Store.ReadPending().ToString(), "§4.2 3단계");
            string args = res.Handoff?.Arguments ?? "";
            Expect(n, $"{label} --mode/--target", args.Contains($" --mode {(tray ? "tray" : "normal")} --target {target} "),
                $"--mode {(tray ? "tray" : "normal")} --target {target}", args, "계약 C2");
            TryDeleteChildren(ctx.BaseDir);
        }
    }

    /// <summary>#3 — 크기·해시 불일치 → 설치하지 않고 중단: 압축 해제 폴더·대기·핸드오프 없음(§3.4 검증·§7).</summary>
    private static void Mock3Mismatch(MockContext ctx)
    {
        const string n = "#3 검증 실패";
        foreach (string scenario in new[] { "hash-mismatch", "size-mismatch" })
        {
            Prepare(scenario);
            TryDeleteChildren(ctx.BaseDir);
            UpdateRunResult res = ctx.Engine(ctx.RecordHandoff()).RunAsync(UpdateTarget.Latest, false, null, CancellationToken.None).GetAwaiter().GetResult();
            Expect(n, $"{scenario} 결과", res.Kind == UpdateRunResultKind.VerificationFailed && res.Verification is { IsValid: false },
                "VerificationFailed(크기·해시 불일치)", res.ToString(), "§3.4 검증·§7");
            ExpectNothingLeft(n, scenario, ctx, res, "§3.4(하나라도 다르면 설치하지 않고 중단)·§8(검증 통과 전 실행 안 함)");
        }
    }

    /// <summary>#4 — ③ 거절 <c>320</c> → 그 자리에서 종료(재시도 없음).</summary>
    private static void Mock4Download320(MockContext ctx)
    {
        const string n = "#4 download-320";
        Prepare("download-320");
        UpdateRunResult res = ctx.Engine(ctx.RecordHandoff()).RunAsync(UpdateTarget.Latest, false, null, CancellationToken.None).GetAwaiter().GetResult();
        Expect(n, "결과", res.Kind == UpdateRunResultKind.Rejected && res.FailedApi == "③" && res.Outcome?.RespCode == "320",
            "Rejected ③ 320", res.ToString(), "§3.1.1(000이 아니면 종료)·§3.4");
        Expect(n, "respMessage 전달", res.Outcome?.RespMessage == "프로그램 버전 정보 없음", "프로그램 버전 정보 없음",
            res.Outcome?.RespMessage ?? "null", "§7(respMessage를 그대로 보여 줌)·§3.4 오류 응답 예");
        List<RecordedRequest> reqs = GetRequests();
        Expect(n, "요청(재시도 없음)", ApiSeq(reqs) == "token,version,download", "token,version,download(③ 1번)", ApiSeq(reqs), "§3.1.1(재시도하지 않음)");
        ExpectNothingLeft(n, "320", ctx, res, "§3.1.1(이후 단계 없음)");
    }

    /// <summary>#5 — ① 거절 <c>900</c> → ②③ 요청 0건(흐름 수준 — Phase 46 인계 주의 5).</summary>
    private static void Mock5Token900(MockContext ctx)
    {
        const string n = "#5 token-900";
        Prepare("token-900");
        UpdateRunResult res = ctx.Engine(ctx.RecordHandoff()).RunAsync(UpdateTarget.Latest, false, null, CancellationToken.None).GetAwaiter().GetResult();
        Expect(n, "결과", res.Kind == UpdateRunResultKind.Rejected && res.FailedApi == "①" && res.Outcome?.RespCode == "900",
            "Rejected ① 900", res.ToString(), "§3.2(900 우리 원 단말기 아님)·§3.1.1");
        List<RecordedRequest> reqs = GetRequests();
        Expect(n, "②③ 요청 없음", ApiSeq(reqs) == "token", "token 1건(②③ 0건)", ApiSeq(reqs), "§3.1.1(그 자리에서 종료)");
        ExpectNothingLeft(n, "900", ctx, res, "§3.1.1");
    }

    /// <summary>#6 — 루트 exe 2개 zip → 압축 해제 실패, 대기·폴더·핸드오프 없음(계약 C4).</summary>
    private static void Mock6TwoRootExe(MockContext ctx)
    {
        const string n = "#6 루트 exe 2개";
        UploadFile(ctx.TwoExeZip);
        try
        {
            Prepare("normal");
            UpdateRunResult res = ctx.Engine(ctx.RecordHandoff()).RunAsync(UpdateTarget.Latest, false, null, CancellationToken.None).GetAwaiter().GetResult();
            Expect(n, "결과", res.Kind == UpdateRunResultKind.ExtractFailed && res.Extract?.Failure == UpdateExtractFailure.MultipleRootExe,
                "ExtractFailed / MultipleRootExe", $"{res} / {res.Extract}", "계약 C4(루트 .exe 2개 이상 = 오류)");
            Expect(n, "검증은 통과(파일 자체는 서버 해시와 같음)", res.Verification is { IsValid: true }, "검증 통과 후 압축 해제 단계에서 실패",
                res.Verification?.ToString() ?? "null", "§4.2 2단계 순서");
            ExpectNothingLeft(n, "루트 exe 2개", ctx, res, "P47-2 규칙(검증·압축 해제 실패면 대기를 쓰지 않음)");
        }
        finally
        {
            UploadFile(ctx.GoodZip);
        }
    }

    /// <summary>#7 — 로딩창 exe 없음 → 업데이트 취소: 대기 삭제(이전 대기가 있었으면 원복), 앱 종료 요청 없음(D5·계약 C1 L-4).</summary>
    private static void Mock7HandoffFailed(MockContext ctx)
    {
        const string n = "#7 핸드오프 실패";
        var launch = new UpdaterHandoff(HandoffMode.Launch, ctx.AppExe, ctx.NoUpdaterDir, ctx.TempRoot, ctx.Pid, TimeSpan.FromSeconds(10), null);

        // (가) 이전 대기 없음 → 삭제
        Prepare("normal");
        ctx.Store.TryClearPending(out _);
        UpdateRunResult res = ctx.Engine(launch).RunAsync(UpdateTarget.Latest, false, null, CancellationToken.None, UpdateTrigger.Manual).GetAwaiter().GetResult();
        Expect(n, "PENDING_TRIGGER 삭제(수동 실행 실패)", ctx.Store.ReadTrigger(out string? failRaw) == UpdateTrigger.Unspecified && failRaw is null,
            "없음", failRaw ?? "없음", "계약 C24(핸드오프 실패 — 다음 기동에 남기지 않음)");
        Expect(n, "결과", res.Kind == UpdateRunResultKind.HandoffFailed && res.Handoff?.Failure == HandoffFailure.UpdaterMissing && !res.IsHandedOff,
            "HandoffFailed / UpdaterMissing, 앱 종료 요청 없음(IsHandedOff=false)", $"{res} / {res.Handoff}", "§4.3·D5");
        Expect(n, "PENDING_VER 삭제", ctx.Store.ReadPending().Status == PendingStatus.None, "없음", ctx.Store.ReadPending().ToString(), "§4.3(완료 보고 대기 삭제)·D5");
        string target = Path.Combine(ctx.BaseDir, res.TargetVerCode ?? ctx.LatestVerCode);
        Expect(n, "압축 해제 폴더 남지 않음", !Directory.Exists(target), "없음", Directory.Exists(target) ? "있음 " + ListFiles(target) : "없음",
            "development_plan V1 기록(실패·취소 때 버전 폴더 삭제)·CP1 L-5");
        Expect(n, "로딩창 사본 없음", CountEntries(ctx.TempRoot) == 0, "임시 폴더 하위 0개", $"{CountEntries(ctx.TempRoot)}개", "§4.3(원본 없음 → 복사 안 함)");

        // (나) 이전 대기(0102 — 재전송 중이던 ④)가 있었으면 기록 전 값으로 원복
        Prepare("normal");
        ctx.Store.TryWritePending("0102", new DateTime(2026, 10, 1, 9, 0, 0), out _);
        UpdateCoordination.ResetForTest();
        res = ctx.Engine(launch).RunAsync(UpdateTarget.Latest, false, null, CancellationToken.None, UpdateTrigger.Manual).GetAwaiter().GetResult();
        PendingRecord p = ctx.Store.ReadPending();
        Expect(n, "이전 대기 원복 — PENDING_TRIGGER 없음", ctx.Store.ReadTrigger(out string? restoreRaw) == UpdateTrigger.Unspecified && restoreRaw is null,
            "없음", restoreRaw ?? "없음", "계약 C24(원복 때 이번 실행 경로는 지움)");
        Expect(n, "이전 대기 원복", res.Kind == UpdateRunResultKind.HandoffFailed && p.VerCode == "0102" && p.RawAt == "20261001090000",
            "PENDING_VER=0102, PENDING_AT=20261001090000(기록 전 값)", p.ToString(), "계약 C1(CP1 L-4 — 기록 전 값으로 원복)");
    }

    /// <summary>
    /// #17 — PRD §3.3 "내역 일관성"(2026-11-03 사용자 확정, Phase 48 CP2 L-3): 최신 &gt; 현재인데 <c>updateList</c>가 비었거나 최신 항목이 없으면 ② 전체가
    /// 형식 오류 → 엔진 최신 모드는 ②에서 Malformed로 끝나고 ③ 요청 0건, 남는 것 없음.
    /// </summary>
    private static void Mock17ListInconsistent(MockContext ctx)
    {
        const string n = "#17 ② 내역 불일치";
        foreach (string scenario in new[] { "version-list-empty", "version-list-missing-latest" })
        {
            Prepare(scenario);
            UpdateRunResult res = ctx.Engine(ctx.RecordHandoff()).RunAsync(UpdateTarget.Latest, false, null, CancellationToken.None).GetAwaiter().GetResult();
            Expect(n, $"{scenario} 결과", res.Kind == UpdateRunResultKind.Malformed && res.FailedApi == "②" && res.Outcome is { IsSuccess: false },
                "Malformed ②", res.ToString(), "§3.3(내역 일관성 → 응답 형식 오류)·§3.1.1");
            List<RecordedRequest> reqs = GetRequests();
            Expect(n, $"{scenario} ③ 요청 0건", ApiSeq(reqs) == "token,version", "token,version(③ 없음)", ApiSeq(reqs), "§3.3(진행하지 않음)");
            ExpectNothingLeft(n, scenario, ctx, res, "§3.3(진행하지 않음)");
        }
    }

    /// <summary>#8 — 같은 버전 목표 → 실패, 다운로드 요청 0건(C5). 최신 = 현재면 NoNewerVersion(§3.3 최신 판정).</summary>
    private static void Mock8SameVersion(MockContext ctx)
    {
        const string n = "#8 같은 버전";
        Prepare("normal");
        UpdateRunResult res = ctx.Engine(ctx.RecordHandoff(), "0104").RunAsync(UpdateTarget.Specific("0104"), false, null, CancellationToken.None).GetAwaiter().GetResult();
        List<RecordedRequest> reqs = GetRequests();
        Expect(n, "지정 = 현재 결과", res.Kind == UpdateRunResultKind.SameVersion, "SameVersion(실패)", res.ToString(), "계약 C5(현재 버전과 같은 목표는 거부)");
        Expect(n, "지정 = 현재 요청", reqs.Count == 0, "0건", ApiSeq(reqs), "계약 C5");
        ExpectNothingLeft(n, "지정 = 현재", ctx, res, "계약 C5");

        Prepare("normal");
        string latest = ctx.LatestVerCode;
        res = ctx.Engine(ctx.RecordHandoff(), latest).RunAsync(UpdateTarget.Latest, false, null, CancellationToken.None).GetAwaiter().GetResult();
        reqs = GetRequests();
        Expect(n, "최신 = 현재 결과", res.Kind == UpdateRunResultKind.NoNewerVersion, "NoNewerVersion", res.ToString(), "§3.3(latestProgVerCode > 현재일 때만 새 버전)");
        Expect(n, "최신 = 현재 ③ 없음", reqs.All(r => r.Api != "download"), "③ 0건", ApiSeq(reqs), "§3.3");
        ExpectNothingLeft(n, "최신 = 현재", ctx, res, "§3.3");
    }

    /// <summary>#9 — ④ 응답 없음 2번 → WARN 2번, 3번째 성공, 대기 삭제 + 정리(§4.2 재전송·§8).</summary>
    private static void Mock9ConfirmFailThenOk(MockContext ctx)
    {
        const string n = "#9 confirm-fail-then-ok";
        Prepare("confirm-fail-then-ok", n: 2);
        ctx.SeedCleanup();
        ctx.Store.TryWritePending("0104", DateTime.Now, out _);
        ctx.Store.TryWriteInstallResultRaw(@"0104|0|20261103120000|C:\Users\kftc user\install_0104.log", out _);
        ctx.Store.TryWriteTriggerRaw(UpdatePendingStore.TriggerManualText, out _); // 계약 C24 — 수동 업데이트 뒤 기동
        LogMark mark = MarkLog();
        var sw = Stopwatch.StartNew();
        UpdateConfirmReporter rep = ctx.Reporter("0104");
        rep.Start();
        ConfirmReportOutcome o = Wait(rep, 30);
        sw.Stop();
        List<LogLine> lines = UpdateLines(mark);
        List<RecordedRequest> reqs = GetRequests();

        Expect(n, "결과", o == ConfirmReportOutcome.Confirmed, "Confirmed(3번째 성공)", o.ToString(), "§4.2(멈추는 경우 ① 000)");
        Expect(n, "요청(매 시도 새 토큰)", ApiSeq(reqs) == "token,confirm,token,confirm,token,confirm", "①④ × 3", ApiSeq(reqs), "§4.2(매 시도마다 토큰 새로)·§3.2");
        int warns = lines.Count(l => l.Level == "WARN");
        Expect(n, "WARN 줄", warns == 2, "2줄(실패한 시도마다)", $"{warns}줄", "§4.2(실패한 시도마다 WARN)·§7");
        Expect(n, "간격(0+1+2초)", sw.ElapsedMilliseconds >= 2900 && sw.ElapsedMilliseconds < 15000, "약 3초 이상", $"{sw.ElapsedMilliseconds}ms", "§4.2 간격(짧은 표 0·1·2초)");
        RecordedRequest? last = reqs.LastOrDefault(r => r.Api == "confirm");
        Expect(n, "④ 쿼리", last is not null && QueryField(last.Query, "prog_ver_code") == "0104" && QueryField(last.Query, "term_unique_no") == "12345678902",
            "prog_ver_code=0104, term_unique_no=12345678902(앞 10자리 + 12번째 자리)", last?.Query ?? "④ 없음", "§3.5");
        Expect(n, "대기 삭제", ctx.Store.ReadPending().Status == PendingStatus.None, "없음", ctx.Store.ReadPending().ToString(), "§4.2(000 → 대기 삭제)");
        Expect(n, "INSTALL_RESULT 옮기고 삭제", ctx.Store.ReadInstallResult() is null && lines.Any(l => l.Message.Contains("install_0104.log")),
            "레지스트리에서 없음 + 앱 로그에 설치 결과 줄", $"레지스트리 {(ctx.Store.ReadInstallResult() is null ? "없음" : "남음")}", "§4.3·D7");
        Expect(n, "PENDING_TRIGGER 함께 삭제", ctx.Store.ReadTrigger(out string? trRaw) == UpdateTrigger.Unspecified && trRaw is null, "없음", trRaw ?? "없음",
            "계약 C24(기동 때 INSTALL_RESULT와 함께 읽고 지움)");
        Expect(n, "남은 업데이트 파일 정리", ctx.CleanupEmpty(), "정리 폴더 하위 없음", ctx.CleanupEmpty() ? "없음" : "남음", "§8(완료 보고 뒤 정리)");
    }

    /// <summary>
    /// #19 — ④ 직후 정리 때 로딩창 exe 사본이 아직 실행 중(파일 잠김)이면 WARN 없이 INFO만 남기고, 잠김이 풀린 뒤 다시 정리한다
    /// (2026-11-11 사용자 결정 — 로딩창 exe가 끝난 뒤 정리). (가) 창 안에 풀림 → 다시 정리 완료, WARN 0. (나) 창이 끝나도 잠김 → WARN 1(다음 업데이트 때 정리).
    /// </summary>
    private static void Mock19CleanupAfterUpdaterExit(MockContext ctx)
    {
        const string n = "#19 정리 — 로딩창 exe 끝난 뒤";
        TimeSpan savedInterval = UpdateConfirmReporter.CleanupRetryInterval, savedWindow = UpdateConfirmReporter.CleanupRetryWindow;
        try
        {
            foreach (bool releaseInWindow in new[] { true, false })
            {
                string c = releaseInWindow ? "(가)" : "(나)";
                UpdateConfirmReporter.CleanupRetryInterval = TimeSpan.FromMilliseconds(200);
                UpdateConfirmReporter.CleanupRetryWindow = TimeSpan.FromSeconds(releaseInWindow ? 5 : 1);
                Prepare("normal");
                ctx.SeedCleanup();
                string lockedPath = Path.Combine(ctx.CleanupB, "20261103120000", "KFTCTaxCAP.Updater.exe");
                var locked = new FileStream(lockedPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
                try
                {
                    ctx.Store.TryWritePending("0104", DateTime.Now, out _);
                    LogMark mark = MarkLog();
                    UpdateConfirmReporter rep = ctx.Reporter("0104");
                    rep.Start();
                    ConfirmReportOutcome o = Wait(rep, 30);
                    List<LogLine> first = UpdateLines(mark);

                    Expect(n, $"{c} 결과", o == ConfirmReportOutcome.Confirmed, "Confirmed", o.ToString(), "§4.2");
                    Expect(n, $"{c} ④ 직후 WARN 없음", first.All(l => l.Level != "WARN"), "WARN 0줄", $"{first.Count(l => l.Level == "WARN")}줄", "2026-11-11 결정(잠김은 정상 — INFO)");
                    int notice = first.Count(l => l.Level == "INFO" && l.Message.Contains("끝난 뒤 다시 정리"));
                    Expect(n, $"{c} 다시 정리 예고 INFO", notice == 1, "INFO 1줄", $"{notice}줄", "2026-11-11 결정");
                    Expect(n, $"{c} 잠기지 않은 폴더는 바로 정리", !Directory.Exists(Path.Combine(ctx.CleanupA, "0104")), "CleanupA 하위 없음",
                        Directory.Exists(Path.Combine(ctx.CleanupA, "0104")) ? "남음" : "없음", "§8");
                    Expect(n, $"{c} ④ 결과는 다시 정리를 기다리지 않음", rep.CleanupRetryTask is { IsCompleted: false }, "다시 정리 진행 중",
                        rep.CleanupRetryTask is null ? "작업 없음" : rep.CleanupRetryTask.Status.ToString(), "Completion = ④ 결과");

                    if (releaseInWindow)
                    {
                        Thread.Sleep(500);
                        locked.Dispose();
                    }
                    bool done = rep.CleanupRetryTask?.Wait(TimeSpan.FromSeconds(10)) ?? false;
                    List<LogLine> all = UpdateLines(mark);
                    int warns = all.Count(l => l.Level == "WARN");
                    if (releaseInWindow)
                    {
                        Expect(n, $"{c} 풀린 뒤 다시 정리", done && ctx.CleanupEmpty(), "정리 폴더 하위 없음", ctx.CleanupEmpty() ? "없음" : "남음", "2026-11-11 결정");
                        Expect(n, $"{c} 완료 INFO · WARN 0", all.Any(l => l.Message.Contains("다시 정리 완료")) && warns == 0, "INFO 완료 1줄, WARN 0줄",
                            $"WARN {warns}줄", "2026-11-11 결정");
                    }
                    else
                    {
                        Expect(n, $"{c} 창이 끝나도 잠김 → WARN 1", done && warns == 1 && all.Any(l => l.Level == "WARN" && l.Message.Contains("다음 업데이트 때 정리")),
                            "WARN 1줄(다음 업데이트 때 정리)", $"WARN {warns}줄", "2026-11-11 결정");
                        Expect(n, $"{c} 잠긴 파일만 남음", File.Exists(lockedPath), "남음", File.Exists(lockedPath) ? "남음" : "없음", "§8");
                    }
                }
                finally
                {
                    locked.Dispose();
                    UpdatePackageExtractor.TryDeleteChildren(ctx.CleanupA, out _);
                    UpdatePackageExtractor.TryDeleteChildren(ctx.CleanupB, out _);
                }
            }
        }
        finally
        {
            UpdateConfirmReporter.CleanupRetryInterval = savedInterval;
            UpdateConfirmReporter.CleanupRetryWindow = savedWindow;
        }
    }

    /// <summary>#10 — ④ 토큰 오류 JSON(respCode 있음) → 1회 시도 후 멈춤, 대기 삭제 + ERROR(§4.2 멈추는 경우 ②).</summary>
    private static void Mock10TokenInvalid(MockContext ctx)
    {
        const string n = "#10 token-invalid";
        Prepare("token-invalid");
        ctx.Store.TryWritePending("0104", DateTime.Now, out _);
        LogMark mark = MarkLog();
        UpdateConfirmReporter rep = ctx.Reporter("0104");
        rep.Start();
        ConfirmReportOutcome o = Wait(rep, 15);
        Thread.Sleep(2500); // 멈춘 뒤 다음 간격(1초·2초)이 지나도 더 보내지 않는지
        List<RecordedRequest> reqs = GetRequests();
        List<LogLine> lines = UpdateLines(mark);

        Expect(n, "결과", o == ConfirmReportOutcome.Rejected, "Rejected(서버 거절 → 멈춤)", o.ToString(), "§4.2 멈추는 경우 ②");
        Expect(n, "④ 1회", reqs.Count(r => r.Api == "confirm") == 1 && reqs.Count(r => r.Api == "token") == 1, "①④ 각 1건", ApiSeq(reqs), "§4.2(재전송은 응답 못 받았을 때만)");
        Expect(n, "대기 삭제", ctx.Store.ReadPending().Status == PendingStatus.None, "없음", ctx.Store.ReadPending().ToString(), "§4.2 멈추는 경우 ②");
        int errors = lines.Count(l => l.Level == "ERROR" && !IsRtmsRequestLine(l));
        int warns = lines.Count(l => l.Level == "WARN");
        Expect(n, "ERROR(멈춤)·WARN 없음", errors >= 1 && warns == 0, "멈춤 ERROR 1줄 이상, 재전송 WARN 0줄", $"ERROR {errors}줄, WARN {warns}줄", "§4.2·§7(거절 ERROR)");
    }

    /// <summary>
    /// #18 — Phase 50 P50-3: ④ 깨진 거절 응답(시나리오 <c>confirm-300-broken</c> — S12 실측 모양, Content-Type 없음)도 "서버 응답 받음(거절)"이라
    /// 1회 시도 후 멈춤, 대기 삭제 + ERROR, 추가 시도 없음(PRD §3.1.1 2-1·§4.2 멈추는 경우 ②, 계약 C17·C19). 이전에는 형식 오류 → 끝없는 재전송이었다(§10 S12).
    /// </summary>
    private static void Mock18ConfirmBroken(MockContext ctx)
    {
        const string n = "#18 confirm-300-broken";
        Prepare("confirm-300-broken");
        ctx.SeedCleanup();
        ctx.Store.TryWritePending("0104", DateTime.Now, out _);
        LogMark mark = MarkLog();
        UpdateConfirmReporter rep = ctx.Reporter("0104");
        rep.Start();
        ConfirmReportOutcome o = Wait(rep, 15);
        Thread.Sleep(3500); // 멈춘 뒤 짧은 간격 표(0·1·2초)가 다 지나도 더 보내지 않는지
        List<RecordedRequest> reqs = GetRequests();
        List<LogLine> lines = UpdateLines(mark);

        Expect(n, "결과", o == ConfirmReportOutcome.Rejected, "Rejected(깨진 JSON에서 300 읽음 → 서버 거절 → 멈춤)", o.ToString(),
            "§3.1.1 2-1·§4.2 멈추는 경우 ②");
        Expect(n, "추가 시도 없음(가짜 서버 기록)", reqs.Count(r => r.Api == "confirm") == 1 && reqs.Count(r => r.Api == "token") == 1,
            "①④ 각 1건(3.5초 더 기다려도)", ApiSeq(reqs), "§4.2(재전송은 응답 못 받았을 때만 — 깨진 거절은 응답 받음)·§10 S12");
        Expect(n, "대기 삭제", ctx.Store.ReadPending().Status == PendingStatus.None, "없음", ctx.Store.ReadPending().ToString(), "§4.2 멈추는 경우 ②");
        int errors = lines.Count(l => l.Level == "ERROR" && !IsRtmsRequestLine(l));
        int warns = lines.Count(l => l.Level == "WARN");
        Expect(n, "ERROR(멈춤)·WARN 없음", errors >= 1 && warns == 0, "멈춤 ERROR 1줄 이상, 재전송 WARN 0줄", $"ERROR {errors}줄, WARN {warns}줄", "§4.2(멈출 때 ERROR, 실패한 시도마다 WARN)·§7");
        bool brokenLogged = lines.Any(l => IsRtmsRequestLine(l) && l.Message.Contains(RtmsResponseClassifierPrefix));
        Expect(n, "앱 로그에 깨진 JSON 표시", brokenLogged, $"[RTMS ④] 결과 줄에 '{RtmsResponseClassifierPrefix}'", brokenLogged ? "있음" : "없음",
            "§3.1.1 2-1(로그에 '깨진 JSON에서 respCode 읽음'과 본문 앞부분)");
        Expect(n, "남은 업데이트 파일 정리", ctx.CleanupEmpty(), "정리 폴더 하위 없음(④ 종료 = 거절도 정리)", ctx.CleanupEmpty() ? "없음" : "남음",
            "§8·development_plan P47-3(④ 종료(성공·거절·버전 불일치) 뒤 정리)");
    }

    private const string RtmsResponseClassifierPrefix = KFTCTaxCAP.Protocol.Rtms.RtmsResponseClassifier.BrokenJsonDetailPrefix;

    /// <summary>#11 — 실행 버전 ≠ 목표 → ④ 없이 대기 삭제 + ERROR(§4.2 8단계).</summary>
    private static void Mock11VersionMismatch(MockContext ctx)
    {
        const string n = "#11 버전 불일치";
        Prepare("normal");
        ctx.SeedCleanup();
        ctx.Store.TryWritePending("0104", DateTime.Now, out _);
        ctx.Store.TryWriteInstallResultRaw(@"0104|1|20261103120000|C:\x\install_0104.log", out _);
        LogMark mark = MarkLog();
        UpdateConfirmReporter rep = ctx.Reporter("0103");
        rep.Start();
        ConfirmReportOutcome o = Wait(rep, 10);
        List<RecordedRequest> reqs = GetRequests();
        List<LogLine> lines = UpdateLines(mark);

        Expect(n, "결과", o == ConfirmReportOutcome.VersionMismatch, "VersionMismatch", o.ToString(), "§4.2 8단계");
        Expect(n, "요청 0건", reqs.Count == 0, "0건(④ 보내지 않음)", ApiSeq(reqs), "§4.2(④는 새 버전이 실제로 떴을 때만)");
        Expect(n, "대기 삭제", ctx.Store.ReadPending().Status == PendingStatus.None, "없음", ctx.Store.ReadPending().ToString(), "§4.2 8단계");
        int errors = lines.Count(l => l.Level == "ERROR");
        Expect(n, "ERROR", errors >= 1, "1줄 이상", $"{errors}줄", "§4.2 8단계·§7(설치 실패 ERROR)");
        Expect(n, "남은 업데이트 파일 정리", ctx.CleanupEmpty(), "정리 폴더 하위 없음", ctx.CleanupEmpty() ? "없음" : "남음", "§8");
    }

    /// <summary>#12 — 응답 없음(reset) 계속 → 대기 유지, 시도 간격이 표대로(0 → 1 → 2 → 2초…).</summary>
    private static void Mock12Reset(MockContext ctx)
    {
        const string n = "#12 reset 계속";
        Prepare("reset");
        ctx.SeedCleanup();
        ctx.Store.TryWritePending("0104", DateTime.Now, out _);
        LogMark mark = MarkLog();
        UpdateConfirmReporter rep = ctx.Reporter("0104");
        rep.Start();
        Thread.Sleep(6500); // 시도 시각 0·1·3·5초 → 4번
        bool running = rep.Completion is { IsCompleted: false };
        var sw = Stopwatch.StartNew();
        rep.Stop();
        ConfirmReportOutcome o = Wait(rep, 5);
        sw.Stop();
        List<LogLine> warns = UpdateLines(mark).Where(l => l.Level == "WARN").ToList();

        Expect(n, "멈추지 않고 계속", running, "6.5초 뒤에도 실행 중", running ? "실행 중" : "끝남", "§4.2(상한 없음)");
        Expect(n, "시도 횟수(WARN)", warns.Count == 4, "4번(0·1·3·5초)", $"{warns.Count}번", "§4.2 간격·실패한 시도마다 WARN");
        var gaps = new List<double>();
        for (int i = 1; i < warns.Count; i++)
            gaps.Add((warns[i].Time - warns[i - 1].Time).TotalSeconds);
        double[] expectedGaps = { 1, 2, 2 };
        bool gapsOk = gaps.Count >= 3 && gaps.Take(3).Select((g, i) => g >= expectedGaps[i] - 0.15 && g <= expectedGaps[i] + 1.5).All(x => x);
        Expect(n, "시도 간격", gapsOk, "1초 → 2초 → 2초(표 마지막 값 반복)", string.Join(" → ", gaps.Select(g => g.ToString("0.00", CultureInfo.InvariantCulture) + "초")),
            "§4.2(간격 표, 마지막 값 반복)");
        Expect(n, "대기 유지", ctx.Store.ReadPending().VerCode == "0104", "0104 유지", ctx.Store.ReadPending().ToString(), "§4.2(성공할 때까지 지우지 않음)");
        Expect(n, "정리하지 않음", ctx.CleanupSeeded(), "업데이트 파일 남음", ctx.CleanupSeeded() ? "남음" : "지워짐", "§8(완료 보고 뒤에만 정리)");
        Expect(n, "Stop → 바로 멈춤", o == ConfirmReportOutcome.Stopped && sw.ElapsedMilliseconds < 2000, "Stopped, 2초 안", $"{o}, {sw.ElapsedMilliseconds}ms",
            "P47-3(앱 종료를 막지 않음)");
        Expect(n, "Stop 뒤 대기 유지", ctx.Store.ReadPending().VerCode == "0104", "0104 유지(다음 기동 때 이어서)", ctx.Store.ReadPending().ToString(), "§4.2(재기동해도 이어서)");
    }

    /// <summary>#13 — 키오스크 고유번호 빈 값: 엔진은 요청 0건 실패 + WARN, ④는 WARN 후 대기 유지(§3.5·§7).</summary>
    private static void Mock13NoKiosk(MockContext ctx)
    {
        const string n = "#13 고유번호 빈 값";
        ctx.Kiosk = "   ";
        try
        {
            Prepare("normal");
            LogMark mark = MarkLog();
            UpdateRunResult res = ctx.Engine(ctx.RecordHandoff()).RunAsync(UpdateTarget.Latest, false, null, CancellationToken.None).GetAwaiter().GetResult();
            List<RecordedRequest> reqs = GetRequests();
            List<LogLine> lines = UpdateLines(mark);
            Expect(n, "엔진 결과", res.Kind == UpdateRunResultKind.NoKioskId, "NoKioskId(시작하지 않음)", res.ToString(), "§3.5(빈 값이면 업데이트 자체를 시작하지 않음)");
            Expect(n, "엔진 요청 0건", reqs.Count == 0, "0건", ApiSeq(reqs), "§3.5");
            Expect(n, "엔진 WARN", lines.Any(l => l.Level == "WARN"), "WARN 1줄 이상", string.Join(",", lines.Select(l => l.Level).Distinct()), "§7(키오스크 고유번호 빈 값 — WARN)");
            ExpectNothingLeft(n, "엔진", ctx, res, "§3.5");

            ctx.Kiosk = string.Empty;
            Prepare("normal");
            ctx.Store.TryWritePending("0104", DateTime.Now, out _);
            mark = MarkLog();
            UpdateConfirmReporter rep = ctx.Reporter("0104");
            rep.Start();
            Thread.Sleep(2500); // 0·1초 두 번 시도
            bool running = rep.Completion is { IsCompleted: false };
            rep.Stop();
            ConfirmReportOutcome o = Wait(rep, 5);
            reqs = GetRequests();
            int warns = UpdateLines(mark).Count(l => l.Level == "WARN");
            Expect(n, "④ 요청 0건", reqs.Count == 0, "0건", ApiSeq(reqs), "§3.5");
            Expect(n, "④ WARN 후 계속", running && warns >= 1, "WARN 1줄 이상 + 다음 간격으로 계속", $"WARN {warns}줄, {(running ? "실행 중" : "끝남")}", "§7(WARN)·P47-3");
            Expect(n, "④ 대기 유지", ctx.Store.ReadPending().VerCode == "0104", "0104 유지", ctx.Store.ReadPending().ToString(), "§4.2(성공할 때까지 지우지 않음)");
            Expect(n, "④ Stop", o == ConfirmReportOutcome.Stopped, "Stopped", o.ToString(), "P47-3");
        }
        finally
        {
            ctx.Kiosk = TestKioskId;
        }
    }

    /// <summary>#14 — #1~#13 동안 오늘 앱 로그·updater 로그에 가짜 서버 토큰 원문 0번(§7 "앞 10자 + …만").</summary>
    private static void Mock14TokenLog(LogMark start, string updaterLogPath, long updaterLogStart)
    {
        const string n = "#14 토큰 원문 로그";
        var text = new StringBuilder(ReadFrom(start.Path, start.Offset));
        string todayPath = Path.Combine(LogPaths.LogDirectory, LogPaths.BuildFileName(DateTime.Now.Date));
        if (!string.Equals(todayPath, start.Path, StringComparison.OrdinalIgnoreCase))
            text.Append(ReadFrom(todayPath, 0));
        string appLog = text.ToString();
        string updaterLog = ReadFrom(updaterLogPath, updaterLogStart);

        Expect(n, "검색 대상", SeenTokens.Count > 0 && appLog.Length > 0, "토큰 1개 이상, 이번 실행 로그 있음",
            $"토큰 {SeenTokens.Count}개(가짜 서버 요청 기록의 Bearer 값), 앱 로그 {appLog.Length}자, updater 로그 {updaterLog.Length}자", "§7");
        int appHits = SeenTokens.Sum(t => CountOccurrences(appLog, t));
        int updaterHits = SeenTokens.Sum(t => CountOccurrences(updaterLog, t));
        Expect(n, "토큰 원문", appHits == 0 && updaterHits == 0, "0번", $"앱 로그 {appHits}번, updater 로그 {updaterHits}번", "§7(토큰 원문은 남기지 않음 — 앞 10자 + …)");
    }

    // ------------------------------------------------------------------
    // self 추가(CP2 L-3) — 로딩창 exe 실제 실행 실패 · updater 로그 90일 정리
    // ------------------------------------------------------------------

    /// <summary>
    /// S6 — 실행 모드 핸드오프가 실패하는 두 경우(설치가 절대 일어나지 않는 경우만):
    /// (가) 실제 로딩창 exe에 존재하지 않는 <c>--app</c>을 넘김 → 인자 검사에서 아무것도 설치·재실행하지 않고 종료(계약 C2 "인자가 틀리면") →
    /// 앱은 준비됨을 못 받고 "먼저 종료"로 취소(D5), 사본 폴더 정리.
    /// (나) 준비됨을 Set하지 않는 가짜 exe + 짧은 준비됨 상한 → 시간 초과, 띄운 로딩창 exe 강제 종료(P47-2), 사본 폴더 정리.
    /// </summary>
    private static void SelfHandoffLaunchFailures(string root)
    {
        const string n = "S6 로딩창 exe 실행 실패";
        int pid = Process.GetCurrentProcess().Id;
        string setup = Path.Combine(root, "no setup", "KFTCTaxCAP_Setup_9.9.9.exe");   // 없는 설치 파일 — 설치는 일어날 수 없다

        // (가) 실제 로딩창 exe(이 어셈블리와 같은 폴더 — 빌드 출력에 같이 놓임, P47-4)
        string realDir = Path.GetDirectoryName(typeof(UpdateTestScenarios).Assembly.Location) ?? ".";
        string realExe = Path.Combine(realDir, UpdaterHandoff.UpdaterExeName);
        Expect(n, "실제 로딩창 exe 있음", File.Exists(realExe), realExe, File.Exists(realExe) ? "있음" : "없음", "P47-4(앱 빌드 출력 폴더에 같이 놓임)");
        if (File.Exists(realExe))
        {
            string tempA = Path.Combine(root, "launch temp a");
            string missingApp = Path.Combine(root, "no app", "KFTCTaxCAP.exe");          // 없는 앱 경로 → 로딩창 exe 인자 검사 실패
            var handoff = new UpdaterHandoff(HandoffMode.Launch, missingApp, realDir, tempA, pid, TimeSpan.FromSeconds(10), null);
            var sw = Stopwatch.StartNew();
            HandoffResult h = handoff.HandOffAsync(new HandoffRequest(setup, "0104", false)).GetAwaiter().GetResult();
            sw.Stop();
            Expect(n, "(가) 잘못된 인자 → 먼저 종료", h.Failure == HandoffFailure.UpdaterExitedEarly && !h.IsSuccess,
                "UpdaterExitedEarly(준비됨 없이 종료 — 업데이트 취소)", $"{h} / {sw.ElapsedMilliseconds}ms", "계약 C2(인자가 틀리면 아무것도 설치하지 않고 종료)·§4.3·D5");
            bool exited = h.UpdaterPid is null || WaitExited(h.UpdaterPid.Value, 5);
            Expect(n, "(가) 로딩창 exe 프로세스 끝남", exited, "끝남", exited ? "끝남" : $"PID {h.UpdaterPid} 실행 중", "계약 C3(인자 검사 실패 → 종료)");
            Expect(n, "(가) 사본 폴더 정리", CountEntries(tempA) == 0, "임시 폴더 하위 0개", $"{CountEntries(tempA)}개", "CP2 L-3(실패 때 사본 정리)");
            Expect(n, "(가) 설치 흔적 없음", !File.Exists(setup) && !Directory.Exists(Path.GetDirectoryName(missingApp)!),
                "설치 파일·앱 폴더 없음(아무것도 실행되지 않음)", "확인", "계약 C3(1단계 실패면 아무것도 실행하지 않음)");
        }

        // (나) 준비됨을 Set하지 않는 가짜 로딩창 exe — 이 자리에서 컴파일(60초 대기만 함)
        string fakeDir = Path.Combine(root, "fake updater");
        string? compileError = CompileSleepingExe(Path.Combine(fakeDir, UpdaterHandoff.UpdaterExeName));
        Expect(n, "(나) 가짜 로딩창 exe 준비", compileError is null, "컴파일 성공", compileError ?? "성공", "CP2 L-3(Set하지 않는 가짜 exe)");
        if (compileError is null)
        {
            string tempB = Path.Combine(root, "launch temp b");
            var handoff = new UpdaterHandoff(HandoffMode.Launch, Path.Combine(root, "app dir", "KFTCTaxCAP.exe"), fakeDir, tempB, pid, TimeSpan.FromSeconds(2), null);
            var sw = Stopwatch.StartNew();
            HandoffResult h = handoff.HandOffAsync(new HandoffRequest(setup, "0104", false)).GetAwaiter().GetResult();
            sw.Stop();
            Expect(n, "(나) 준비됨 시간 초과", h.Failure == HandoffFailure.ReadyTimeout && sw.ElapsedMilliseconds >= 1900 && sw.ElapsedMilliseconds < 10000,
                "ReadyTimeout(상한 2초 뒤)", $"{h} / {sw.ElapsedMilliseconds}ms", "계약 C5(준비됨 대기 상한)·P47-2");
            bool killed = h.UpdaterPid is int upid && WaitExited(upid, 5);
            Expect(n, "(나) 띄운 로딩창 exe 강제 종료", killed, "종료됨(앱이 살아 있는데 설치가 시작되면 안 됨)",
                h.UpdaterPid is null ? "PID 없음" : killed ? "종료됨" : $"PID {h.UpdaterPid} 실행 중", "P47-2(10초 초과 때 이미 뜬 로딩창 exe는 Kill)");
            if (h.UpdaterPid is int left && !killed)
                TryKill(left);
            WaitDeletable(tempB);
            Expect(n, "(나) 사본 폴더 정리", CountEntries(tempB) == 0, "임시 폴더 하위 0개", $"{CountEntries(tempB)}개", "CP2 L-3(실패 때 사본 정리)");
        }
    }

    /// <summary>S7 — updater 로그(하위 <c>Updater\</c> 폴더, 2026-12-07)도 90일 정리 대상(PRD §4.3, 2026-11-02 사용자 결정). 임시 폴더에서 정리기를 직접 부른다.</summary>
    private static void SelfLogRetention(string dir)
    {
        const string n = "S7 updater 로그 90일 정리";
        Directory.CreateDirectory(dir);
        string upd = Path.Combine(dir, LogPaths.UpdaterLogFolderName);
        Directory.CreateDirectory(upd);
        var today = new DateTime(2026, 11, 2);
        DateTime old = today.AddDays(-91), recent = today.AddDays(-89), edge = today.AddDays(-90);
        string D(DateTime d) => d.ToString("yyMMdd", CultureInfo.InvariantCulture);
        // (폴더, 이름) — 앱 로그는 루트, 로딩창 exe 로그는 Updater\ 에서 정리한다. 예전 빌드가 루트에 남긴 로딩창 exe 로그
        // (KFTCUpdater{yyMMdd}.log·updater_yyyyMMdd.log)도 루트에서 계속 정리한다(2026-12-11 사용자 결정).
        var expectDeleted = new[]
        {
            (dir, "KFTCTaxCAP" + D(old) + ".log"),
            (upd, "KFTCUpdater" + D(old) + ".log"),
            (dir, "KFTCUpdater" + D(old) + ".log"),                                                  // 예전 위치(루트)
            (dir, "updater_" + old.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log"),     // 예전 이름(루트)
        };
        var expectKept = new[]
        {
            (dir, "KFTCTaxCAP" + D(recent) + ".log"),
            (dir, "KFTCTaxCAP" + D(edge) + ".log"),
            (upd, "KFTCUpdater" + D(recent) + ".log"),
            (upd, "KFTCUpdater" + D(edge) + ".log"),                                                 // 정확히 90일 — 앱 로그 기존 규칙과 같게 남김
            (upd, "KFTCUpdaterabc.log"),
            (upd, "KFTCUpdater260231.log"),                                                          // 없는 날짜
            (upd, "KFTCUpdater" + old.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log"),  // 자릿수 다름(8자리)
            (upd, "KFTCUpdater" + D(old) + ".txt"),
            (upd, "KFTCTaxCAP" + D(old) + ".log"),                                                   // Updater\ 안의 앱 로그 이름 — 대상 아님
            (dir, "KFTCUpdater" + D(recent) + ".log"),                                               // 예전 위치(루트) — 90일 안이면 남김
            (dir, "updater_" + recent.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log"),  // 예전 이름(루트) — 90일 안이면 남김
            (upd, "updater_" + old.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log"),     // 예전 이름은 Updater\ 안에서는 대상 아님(새 폴더엔 생길 수 없음)
            (dir, "notes.log"),
        };
        foreach ((string d, string name) in expectDeleted.Concat(expectKept))
            File.WriteAllText(Path.Combine(d, name), "x");

        (int deleted, int failed) = LogRetentionCleaner.CleanDirectory(dir, today);
        Expect(n, "정리 건수", deleted == 4 && failed == 0, "삭제 4, 실패 0", $"삭제 {deleted}, 실패 {failed}", "§4.3(updater 로그도 90일 정리)·§1.2(운영 PRD 90일 보관)");
        foreach ((string d, string name) in expectDeleted)
            Expect(n, $"삭제: {Path.GetFileName(d)}\\{name}", !File.Exists(Path.Combine(d, name)), "삭제됨", File.Exists(Path.Combine(d, name)) ? "남음" : "삭제됨", "§4.3");
        foreach ((string d, string name) in expectKept)
            Expect(n, $"남음: {Path.GetFileName(d)}\\{name}", File.Exists(Path.Combine(d, name)), "남음", File.Exists(Path.Combine(d, name)) ? "남음" : "삭제됨",
                "§4.3(앱 로그는 루트, KFTCUpdater{yyMMdd}.log는 Updater\\ 하위 폴더 + 예전 위치 루트)");

        // Phase 50 CP1 L-1 — RTMS 원본 덤프 rtms_dump\yyyyMMdd 날짜 폴더도 같은 90일 규칙으로 폴더째 삭제(PRD §8 "로그 폴더라 90일 정리 대상").
        string dumpRoot = Path.Combine(dir, LogPaths.RtmsDumpFolderName);
        string dumpOld = old.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var dumpKept = new[]
        {
            recent.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            edge.ToString("yyyyMMdd", CultureInfo.InvariantCulture),   // 정확히 90일 — 로그 파일과 같게 남김
            "20260231",                                                  // 없는 날짜
            "2026080",                                                   // 7자리
            "202608011",                                                 // 9자리
            "x" + dumpOld.Substring(1),                                  // 숫자 아님
            dumpOld + "_bak",
        };
        foreach (string name in new[] { dumpOld }.Concat(dumpKept))
        {
            Directory.CreateDirectory(Path.Combine(dumpRoot, name));
            File.WriteAllText(Path.Combine(dumpRoot, name, "120000_000_1.txt"), "x");
        }
        File.WriteAllText(Path.Combine(dumpRoot, dumpOld + ".txt"), "x");   // 날짜 이름의 파일 — 폴더가 아니므로 대상 아님

        (int dumpDeleted, int dumpFailed) = LogRetentionCleaner.CleanDirectory(dir, today);
        Expect(n, "덤프 폴더 정리 건수", dumpDeleted == 1 && dumpFailed == 0, "삭제 1, 실패 0", $"삭제 {dumpDeleted}, 실패 {dumpFailed}", "§8(덤프 90일 정리)");
        Expect(n, $"덤프 삭제: {dumpOld}(91일)", !Directory.Exists(Path.Combine(dumpRoot, dumpOld)), "폴더째 삭제됨",
            Directory.Exists(Path.Combine(dumpRoot, dumpOld)) ? "남음" : "삭제됨", "§8");
        foreach (string name in dumpKept)
            Expect(n, $"덤프 남음: {name}", Directory.Exists(Path.Combine(dumpRoot, name)), "남음",
                Directory.Exists(Path.Combine(dumpRoot, name)) ? "남음" : "삭제됨", "§8(90일 이내 · 정확히 8자리 날짜 이름만 대상)");
        Expect(n, "덤프 남음: 날짜 이름의 파일", File.Exists(Path.Combine(dumpRoot, dumpOld + ".txt")), "남음",
            File.Exists(Path.Combine(dumpRoot, dumpOld + ".txt")) ? "남음" : "삭제됨", "§8(날짜 폴더만 대상)");
        TryDeleteDirectory(dir);
    }

    // ------------------------------------------------------------------
    // mock 추가(CP2 L-3) — 압축 해제 뒤 취소 · 대기 기록 실패
    // ------------------------------------------------------------------

    /// <summary>#15 — 압축 해제 뒤·대기 기록 전 취소(진행률 Preparing 시점) → 취소 예외, 버전 폴더·대기·핸드오프 없음(계약 C5·CP1 L-5).</summary>
    private static void Mock15CancelAfterExtract(MockContext ctx)
    {
        const string n = "#15 압축 해제 뒤 취소";
        Prepare("normal");
        using var cts = new CancellationTokenSource();
        var progress = new CallbackProgress(p => { if (p.Stage == UpdateStage.Preparing) cts.Cancel(); });
        string outcome;
        UpdateRunResult? res = null;
        try
        {
            res = ctx.Engine(ctx.RecordHandoff()).RunAsync(UpdateTarget.Latest, false, progress, cts.Token).GetAwaiter().GetResult();
            outcome = "결과 " + res;
        }
        catch (OperationCanceledException)
        {
            outcome = "OperationCanceledException";
        }
        Expect(n, "결과", outcome == "OperationCanceledException", "OperationCanceledException(취소는 오류 결과가 아님)", outcome, "계약 C5·§8(취소는 OperationCanceledException)");
        int extracted = CountEntries(ctx.BaseDir);
        Expect(n, "버전 폴더 없음", extracted == 0, "update 기준 폴더 하위 0개", $"{extracted}개 {ListFiles(ctx.BaseDir)}", "CP1 L-5(압축 해제 뒤·대기 기록 전 취소 시 폴더 남음 → 수정)");
        Expect(n, "PENDING_VER 없음", ctx.Store.ReadPending().Status == PendingStatus.None, "없음", ctx.Store.ReadPending().ToString(), "계약 C1·C5");
        Expect(n, "핸드오프 없음", CountEntries(ctx.TempRoot) == 0 && res is null, "핸드오프 결과·사본 없음", $"임시 폴더 하위 {CountEntries(ctx.TempRoot)}개", "계약 C5");
        Expect(n, "엔진 실행 표시 꺼짐", !UpdateCoordination.IsEngineActive, "꺼짐", UpdateCoordination.IsEngineActive ? "켜짐" : "꺼짐", "CP1 L-2(엔진·보고기 상호 배제 표시)");
    }

    /// <summary>#16 — 완료 보고 대기 기록 실패(테스트 키에 쓰기 거부 ACL) → 핸드오프하지 않음, 버전 폴더 정리(계약 C5 PendingWriteFailed).</summary>
    private static void Mock16PendingWriteFailed(MockContext ctx)
    {
        const string n = "#16 대기 기록 실패";
        Prepare("normal");
        ctx.Store.TryClearPending(out _);
        string? denyError = DenyTestKeyWrite();
        Expect(n, "쓰기 거부 준비", denyError is null, "테스트 하위 키에 SetValue·CreateSubKey 거부 ACL", denyError ?? "적용", "CP2 L-3(대기 기록 실패 재현)");
        if (denyError is not null)
            return;
        try
        {
            UpdateRunResult res = ctx.Engine(ctx.RecordHandoff()).RunAsync(UpdateTarget.Latest, false, null, CancellationToken.None).GetAwaiter().GetResult();
            Expect(n, "결과", res.Kind == UpdateRunResultKind.PendingWriteFailed && !res.IsHandedOff,
                "PendingWriteFailed, 앱 종료 요청 없음", res.ToString(), "계약 C5(대기 기록 실패 — 재기동한 새 앱이 ④를 보낼 근거가 없으므로 핸드오프 안 함)·실수 ③");
            Expect(n, "핸드오프 없음", res.Handoff is null && CountEntries(ctx.TempRoot) == 0, "핸드오프 결과·사본 없음",
                $"{res.Handoff?.ToString() ?? "없음"}, 임시 폴더 하위 {CountEntries(ctx.TempRoot)}개", "계약 C5·P47-2 규칙(대기 기록 → 핸드오프 순서)");
            int extracted = CountEntries(ctx.BaseDir);
            Expect(n, "버전 폴더 정리", extracted == 0, "update 기준 폴더 하위 0개", $"{extracted}개 {ListFiles(ctx.BaseDir)}", "development_plan V1 기록(실패·취소 때 버전 폴더 삭제)");
        }
        finally
        {
            string? restoreError = RestoreTestKeyAcl();
            Expect(n, "쓰기 거부 해제", restoreError is null, "ACL 원복", restoreError ?? "원복", "P47-6(테스트 하위 키는 끝에 지움)");
        }
        PendingRecord p = ctx.Store.ReadPending();
        Expect(n, "PENDING_VER 없음", p.Status == PendingStatus.None, "없음", p.ToString(), "계약 C1");
    }

    private static readonly System.Security.AccessControl.RegistryRights DeniedRights =
        System.Security.AccessControl.RegistryRights.SetValue | System.Security.AccessControl.RegistryRights.CreateSubKey;

    /// <summary>테스트 하위 키에 현재 사용자의 쓰기(SetValue·CreateSubKey)를 거부하는 규칙을 단다. 실패 사유 또는 null.</summary>
    private static string? DenyTestKeyWrite()
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(TestKeyPath)!;
            System.Security.AccessControl.RegistrySecurity sec = key.GetAccessControl();
            sec.AddAccessRule(new System.Security.AccessControl.RegistryAccessRule(
                System.Security.Principal.WindowsIdentity.GetCurrent().User!, DeniedRights,
                System.Security.AccessControl.InheritanceFlags.None, System.Security.AccessControl.PropagationFlags.None,
                System.Security.AccessControl.AccessControlType.Deny));
            key.SetAccessControl(sec);
            return null;
        }
        catch (Exception ex)
        {
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>거부 규칙을 뗀다(키 소유자는 쓰기가 거부돼도 권한을 바꿀 수 있다).</summary>
    private static string? RestoreTestKeyAcl()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(TestKeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree,
                System.Security.AccessControl.RegistryRights.ChangePermissions | System.Security.AccessControl.RegistryRights.ReadPermissions);
            if (key is null)
                return null;
            System.Security.AccessControl.RegistrySecurity sec = key.GetAccessControl();
            sec.RemoveAccessRule(new System.Security.AccessControl.RegistryAccessRule(
                System.Security.Principal.WindowsIdentity.GetCurrent().User!, DeniedRights,
                System.Security.AccessControl.InheritanceFlags.None, System.Security.AccessControl.PropagationFlags.None,
                System.Security.AccessControl.AccessControlType.Deny));
            key.SetAccessControl(sec);
            return null;
        }
        catch (Exception ex)
        {
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>준비됨을 Set하지 않고 60초 기다리기만 하는 창 없는 exe를 컴파일한다(.NET Framework 기본 C# 컴파일러). 실패 사유 또는 null.</summary>
    private static string? CompileSleepingExe(string outputPath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            using var provider = new Microsoft.CSharp.CSharpCodeProvider();
            var parameters = new System.CodeDom.Compiler.CompilerParameters
            {
                GenerateExecutable = true,
                OutputAssembly = outputPath,
                CompilerOptions = "/target:winexe /platform:x86",
            };
            parameters.ReferencedAssemblies.Add("System.dll");
            System.CodeDom.Compiler.CompilerResults results = provider.CompileAssemblyFromSource(parameters,
                "static class P { static void Main() { System.Threading.Thread.Sleep(60000); } }");
            if (results.Errors.HasErrors)
                return string.Join(" / ", results.Errors.Cast<System.CodeDom.Compiler.CompilerError>().Select(e => e.ErrorText));
            return File.Exists(outputPath) ? null : "출력 파일 없음";
        }
        catch (Exception ex)
        {
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    private static bool WaitExited(int pid, int seconds)
    {
        DateTime until = DateTime.Now.AddSeconds(seconds);
        while (DateTime.Now < until)
        {
            try
            {
                using Process p = Process.GetProcessById(pid);
                if (p.HasExited)
                    return true;
            }
            catch (ArgumentException)
            {
                return true;
            }
            Thread.Sleep(100);
        }
        return false;
    }

    private static void TryKill(int pid)
    {
        try { using Process p = Process.GetProcessById(pid); p.Kill(); } catch (Exception) { }
    }

    /// <summary>강제 종료 직후 사본 exe 잠금이 풀릴 때까지 잠깐 기다린다(정리 확인이 타이밍에 흔들리지 않게 — 최대 3초).</summary>
    private static void WaitDeletable(string dir)
    {
        DateTime until = DateTime.Now.AddSeconds(3);
        while (CountEntries(dir) > 0 && DateTime.Now < until)
            Thread.Sleep(100);
    }

    /// <summary>zip의 로컬 헤더·중앙 디렉터리 항목 압축 방식 번호를 모두 바꾼다(지원하지 않는 방식 재현).</summary>
    private static void PatchCompressionMethod(byte[] zip, ushort method)
    {
        for (int i = 0; i + 12 < zip.Length; i++)
        {
            if (zip[i] == 0x50 && zip[i + 1] == 0x4B && zip[i + 2] == 0x03 && zip[i + 3] == 0x04)
            {
                zip[i + 8] = (byte)method;
                zip[i + 9] = (byte)(method >> 8);
            }
            else if (zip[i] == 0x50 && zip[i + 1] == 0x4B && zip[i + 2] == 0x01 && zip[i + 3] == 0x02)
            {
                zip[i + 10] = (byte)method;
                zip[i + 11] = (byte)(method >> 8);
            }
        }
    }

    /// <summary>스레드 전환 없이 바로 부르는 진행률(취소 시점을 정확히 잡기 위해).</summary>
    private sealed class CallbackProgress : IProgress<UpdateProgress>
    {
        private readonly Action<UpdateProgress> _callback;

        internal CallbackProgress(Action<UpdateProgress> callback) => _callback = callback;

        public void Report(UpdateProgress value) => _callback(value);
    }

    /// <summary>실패 경로에서 남지 않아야 할 것 — 압축 해제 폴더·<c>PENDING_VER</c>·핸드오프·로딩창 사본.</summary>
    private static void ExpectNothingLeft(string scenario, string label, MockContext ctx, UpdateRunResult res, string prd)
    {
        int extracted = CountEntries(ctx.BaseDir);
        Expect(scenario, $"{label} 압축 해제 폴더 없음", extracted == 0, "update 기준 폴더 하위 0개", $"{extracted}개 {ListFiles(ctx.BaseDir)}", prd);
        PendingRecord p = ctx.Store.ReadPending();
        Expect(scenario, $"{label} PENDING_VER 없음", p.Status == PendingStatus.None, "없음", p.ToString(), prd + "·계약 C1");
        Expect(scenario, $"{label} 핸드오프 없음", res.Handoff is null && !res.IsHandedOff && CountEntries(ctx.TempRoot) == 0,
            "핸드오프 결과 없음, 앱 종료 요청 없음, 로딩창 사본 없음", $"{res.Handoff?.ToString() ?? "없음"}, 임시 폴더 하위 {CountEntries(ctx.TempRoot)}개", prd);
    }

    // ==================================================================
    // 판정·로그
    // ==================================================================

    private static void Expect(string scenario, string item, bool condition, string expected, string actual, string prd)
    {
        // 근거가 PRD 절(§…)이면 "PRD §…", 실행계획서 계약·Task(C1·P47-1 등)면 그대로.
        string source = prd.StartsWith("§", StringComparison.Ordinal) ? "PRD " + prd : prd;
        string line = $"{_prefix} [{scenario}] {item} — 기대: {expected} / 실제: {actual} / 근거: {source}";
        if (condition)
        {
            _passed++;
            FileLogger.Info(line + " → 통과");
        }
        else
        {
            _failed++;
            FileLogger.Error(LogCategory.App, $"{_prefix} ★ [{scenario}] {item} 실패 — 기대: {expected} / 실제: {actual} / 근거: {source}");
        }
    }

    private static void Fail(string scenario, string expected, string actual, string prd) =>
        Expect(scenario, "실행", false, expected, actual, prd);

    /// <summary>뒷정리 확인 — 테스트 하위 키·폴더 없음, 실제 <c>UPDATE</c> 키 값이 시작 때와 같음(테스트 값이 남지 않음).</summary>
    private static void ExpectCleanState(string scenario, string root, Dictionary<string, string> realBefore)
    {
        bool keyGone;
        using (RegistryKey? k = Registry.CurrentUser.OpenSubKey(TestKeyPath))
            keyGone = k is null;
        Expect(scenario, "테스트 하위 키 삭제", keyGone, "없음", keyGone ? "없음" : "남음", "P47-6(끝나면 테스트 하위 키 삭제)");
        Expect(scenario, "테스트 폴더 삭제", !Directory.Exists(root), "없음", Directory.Exists(root) ? "남음" : "없음", "P47-6");
        bool existsNow = RealUpdateKeyExists();
        Expect(scenario, "실제 UPDATE 키 존재 여부 불변", existsNow == _realKeyExistedAtStart, _realKeyExistedAtStart ? "있음(시작 때 있었음)" : "없음(시작 때 없었음)",
            existsNow ? "있음" : "없음", "P47-6 완료 조건·CP2 L-2");
        Dictionary<string, string> realAfter = SnapshotRealUpdateKey();
        string before = Describe(realBefore), after = Describe(realAfter);
        Expect(scenario, "실제 UPDATE 키 불변", before == after, before, after, "P47-6 완료 조건(실제 UPDATE 키에 테스트 값이 남지 않음)");
        bool noPending = !realAfter.ContainsKey(UpdatePendingStore.PendingVerValueName) && !realAfter.ContainsKey(UpdatePendingStore.PendingAtValueName)
                         && !realAfter.ContainsKey(UpdatePendingStore.InstallResultValueName)
                         && !realAfter.ContainsKey(UpdatePendingStore.PendingTriggerValueName);
        Expect(scenario, "실제 UPDATE 키에 대기·설치 결과 값 없음", noPending || before == after,
            "PENDING_VER·PENDING_AT·INSTALL_RESULT·PENDING_TRIGGER 없음(시작 때부터 있었으면 그대로)", after, "P47-6 완료 조건·계약 C24");
    }

    // ------------------------------------------------------------------
    // 로그 읽기 — 이번 시나리오 동안 덧붙은 UPDATE 분류 줄
    // ------------------------------------------------------------------

    private readonly struct LogMark
    {
        internal LogMark(string path, long offset)
        {
            Path = path;
            Offset = offset;
        }

        internal string Path { get; }
        internal long Offset { get; }
    }

    private sealed class LogLine
    {
        internal LogLine(DateTime time, string level, string category, string message)
        {
            Time = time;
            Level = level;
            Category = category;
            Message = message;
        }

        internal DateTime Time { get; }
        internal string Level { get; }
        internal string Category { get; }
        internal string Message { get; }
    }

    private static LogMark MarkLog()
    {
        string path = Path.Combine(LogPaths.LogDirectory, LogPaths.BuildFileName(DateTime.Now.Date));
        return new LogMark(path, SafeFileLength(path));
    }

    /// <summary>표시 이후 덧붙은 줄 중 분류가 <c>UPDATE</c>인 줄(레벨·시각 파싱 — 로그 줄 형식 <see cref="LogLineRenderer.LineFormat"/>).</summary>
    private static List<LogLine> UpdateLines(LogMark mark)
    {
        string text = ReadFrom(mark.Path, mark.Offset);
        var list = new List<LogLine>();
        foreach (string raw in text.Split('\n'))
        {
            Match m = LogLineRenderer.LineFormat.Match(raw.TrimEnd('\r'));
            if (!m.Success || m.Groups[3].Value.Trim() != "UPDATE")
                continue;
            DateTime.TryParseExact(m.Groups[1].Value.Trim(), "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime t);
            list.Add(new LogLine(t, m.Groups[2].Value.Trim(), "UPDATE", m.Groups[6].Value));
        }
        return list;
    }

    /// <summary>RTMS 클라이언트의 요청·응답 줄(<c>[RTMS ①]</c> 등 — Phase 46). 서버 응답 하나하나를 남기는 줄이라 "멈춤 ERROR"와 구분한다.</summary>
    private static bool IsRtmsRequestLine(LogLine l) => l.Message.StartsWith("[RTMS ", StringComparison.Ordinal);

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

    /// <summary>요청 기록을 지우고(시나리오도 normal로) 그다음 시나리오를 건다.</summary>
    private static void Prepare(string scenario, int? n = null)
    {
        CollectTokens();
        GetControl("/__mock/reset");
        if (scenario == "normal")
            return;
        string query = "/__mock/scenario?name=" + Uri.EscapeDataString(scenario) + (n is null ? "" : "&n=" + n.Value.ToString(CultureInfo.InvariantCulture));
        string body = GetControl(query);
        if (Json.DeserializeObject(body) is Dictionary<string, object> d && d.TryGetValue("name", out object? name)
            && !string.Equals(name?.ToString(), scenario, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"가짜 서버 시나리오 변경 실패: 요청 {scenario}, 응답 {body}");
        }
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

    /// <summary>③ 파일 바꾸기(<c>POST /__mock/file</c>) — 바뀐 크기가 보낸 크기와 같은지 확인.</summary>
    private static void UploadFile(byte[] bytes)
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");
        using HttpResponseMessage response = ControlHttp.PostAsync(_baseUrl + "/__mock/file", content).GetAwaiter().GetResult();
        string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode || Json.DeserializeObject(body) is not Dictionary<string, object> d || ToLong(d, "fileLength") != bytes.Length)
            throw new InvalidOperationException($"가짜 서버 파일 바꾸기 실패(이 하네스는 POST /__mock/file이 있는 가짜 서버가 필요): HTTP {(int)response.StatusCode} {body}");
    }

    /// <summary>가짜 서버가 기억한 "업로드 전 원래 파일"로 되돌린다(<c>POST /__mock/file?restore=1</c>, CP2 M-1).</summary>
    private static void RestoreUploadedFile()
    {
        using var content = new ByteArrayContent(Array.Empty<byte>());
        using HttpResponseMessage response = ControlHttp.PostAsync(_baseUrl + "/__mock/file?restore=1", content).GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"가짜 서버 원래 파일 되돌리기 실패: HTTP {(int)response.StatusCode}");
    }

    private static Dictionary<string, object> GetInfo() =>
        Json.DeserializeObject(GetControl("/__mock/info")) as Dictionary<string, object> ?? new Dictionary<string, object>();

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

    /// <summary>지금까지 가짜 서버가 받은 요청의 Bearer 토큰을 모은다(#14 — 리셋 전에 부른다).</summary>
    private static void CollectTokens()
    {
        try
        {
            foreach (RecordedRequest r in GetRequests())
            {
                if (r.Authorization is string a && a.StartsWith("Bearer ", StringComparison.Ordinal) && a.Length > 7 + 10)
                    SeenTokens.Add(a.Substring(7));
            }
        }
        catch (Exception)
        {
            // 가짜 서버가 없으면(self·정리 단계) 건너뜀.
        }
    }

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

    private static string ApiSeq(List<RecordedRequest> reqs) => reqs.Count == 0 ? "(없음)" : string.Join(",", reqs.Select(r => r.Api));

    // ------------------------------------------------------------------
    // 보조
    // ------------------------------------------------------------------

    /// <summary>스레드 전환 없이 바로 기록하는 진행률.</summary>
    private sealed class RecordingProgress : IProgress<UpdateProgress>
    {
        private readonly object _lock = new();
        internal readonly List<UpdateStage> Stages = new();
        internal long MaxReceived;

        public void Report(UpdateProgress value)
        {
            lock (_lock)
            {
                if (Stages.Count == 0 || Stages[Stages.Count - 1] != value.Stage)
                    Stages.Add(value.Stage);
                if (value.ReceivedBytes is long r && r > MaxReceived)
                    MaxReceived = r;
            }
        }
    }

    private static ConfirmReportOutcome Wait(UpdateConfirmReporter rep, int seconds)
    {
        Task<ConfirmReportOutcome> completion = rep.Completion!;
        if (!completion.Wait(TimeSpan.FromSeconds(seconds)))
        {
            rep.Stop();
            completion.Wait(TimeSpan.FromSeconds(5));
        }
        return completion.Result;
    }

    private static string NewTestRoot() =>
        Path.Combine(Path.GetTempPath(), "KFTCTaxCAP update-test", DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture));

    /// <summary>시작 때 실제 <c>UPDATE</c> 키가 있었는지(CP2 L-2 — 없었으면 테스트 하위 키 때문에 생긴 빈 키를 끝에 지운다).</summary>
    private static bool _realKeyExistedAtStart = true;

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

    private static void SetTestValue(string name, string value)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(TestKeyPath)!;
        key.SetValue(name, value, RegistryValueKind.String);
    }

    /// <summary>REG_DWORD 값(문자열이 아닌 형식 처리 확인용, 계약 C24).</summary>
    private static void SetTestValue(string name, int value)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(TestKeyPath)!;
        key.SetValue(name, value, RegistryValueKind.DWord);
    }

    private static RegistryValueKind? ValueKind(string name)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(TestKeyPath);
        if (key is null || key.GetValue(name) is null)
            return null;
        return key.GetValueKind(name);
    }

    /// <summary>실제 <c>HKCU\…\UPDATE</c> 키의 값 목록(이름 → 값). 하위 키(테스트 키)는 보지 않는다.</summary>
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

    private static byte[] MakeZip(params (string Name, string? Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string? content) in entries)
            {
                ZipArchiveEntry e = zip.CreateEntry(name);
                if (content is not null)
                {
                    using Stream s = e.Open();
                    byte[] b = Encoding.UTF8.GetBytes(content);
                    s.Write(b, 0, b.Length);
                }
            }
        }
        return ms.ToArray();
    }

    private static bool PathEquals(string? a, string? b) =>
        a is not null && b is not null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static int CountEntries(string dir) => Directory.Exists(dir) ? Directory.GetFileSystemEntries(dir).Length : 0;

    private static string ListFiles(string dir)
    {
        if (!Directory.Exists(dir))
            return "(폴더 없음)";
        string[] files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => f.Substring(dir.Length).TrimStart('\\')).ToArray();
        return files.Length == 0 ? "(파일 없음)" : "[" + string.Join(", ", files) + "]";
    }

    private static void TryDeleteChildren(string dir)
    {
        if (!Directory.Exists(dir))
            return;
        foreach (string sub in Directory.GetDirectories(dir))
            TryDeleteDirectory(sub);
        foreach (string file in Directory.GetFiles(dir))
            TryDeleteFile(file);
    }

    /// <summary>테스트 폴더와, 비었으면 그 부모(<c>%TEMP%\KFTCTaxCAP update-test</c>)까지 지운다.</summary>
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

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
    }

    private static string? QueryField(string query, string key)
    {
        foreach (string pair in query.Split('&'))
        {
            int eq = pair.IndexOf('=');
            if (eq > 0 && pair.Substring(0, eq) == key)
                return Uri.UnescapeDataString(pair.Substring(eq + 1));
        }
        return null;
    }

    private static string? JsonField(string json, string key)
    {
        try
        {
            return Json.DeserializeObject(json) is Dictionary<string, object> d && d.TryGetValue(key, out object? v) ? v as string : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? GetString(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) ? v?.ToString() : null;

    private static long ToLong(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) && v is not null ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : -1;

    private static IEnumerable<object> GetList(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) && v is IEnumerable e and not string ? e.Cast<object>() : Enumerable.Empty<object>();

    private static long SafeFileLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static string ReadFrom(string path, long offset)
    {
        if (!File.Exists(path))
            return string.Empty;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (offset > stream.Length)
            offset = 0;
        stream.Seek(offset, SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static int CountOccurrences(string text, string value)
    {
        if (string.IsNullOrEmpty(value))
            return 0;
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }
}
