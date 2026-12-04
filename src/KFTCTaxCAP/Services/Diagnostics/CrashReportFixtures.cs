using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 59 P59-1 — 비정상 종료 판정 자가검사의 시험 데이터. <b>판정 구현을 보지 않은 에이전트가 PRD §7.4.2와 이 PC의 실제
/// 이벤트 로그 형식만 보고 채운다(S2).</b> 형식은 <see cref="CrashReportFixture"/>.
/// </summary>
/// <remarks>
/// <para><b>이벤트 XML 형식 출처</b>(2026-12-04, 이 PC — Windows 11 26200, 한국어):</para>
/// <list type="bullet">
/// <item><c>wevtutil qe Application "/q:*[System[(EventID=1000)]]" /c:2 /rd:true /f:xml</c> — <c>Application Error</c> 1000.
///   <c>EventData</c>의 <c>Data</c>에 이름이 붙어 있다: AppName, AppVersion, AppTimeStamp, ModuleName, ModuleVersion, ModuleTimeStamp,
///   ExceptionCode(<c>c0000005</c>처럼 0x 없는 8자리 16진), FaultingOffset, <b>ProcessId(<c>0x12fb8</c>처럼 0x 붙은 16진)</b>,
///   ProcessCreationTime(FILETIME 16진), AppPath, ModulePath, IntegratorReportId, PackageFullName, PackageRelativeAppId.
///   <c>System/Execution/@ProcessID</c>는 죽은 앱이 아니라 기록한 쪽(WerFault)의 pid다.
///   Win7은 같은 순서에 <b>이름 없는</b> <c>Data</c> 13개(… ReportId까지) — Microsoft 문서 지식으로 1건 만든다(Win7 지원 대상).</item>
/// <item><c>wevtutil qe Application "/q:*[System[(EventID=1026)]]" /c:1 /rd:true /f:xml</c> + <c>Get-WinEvent ... .Properties[0]</c> —
///   <c>.NET Runtime</c> 1026. 이름 없는 <c>Data</c> 1개에 한국어 본문 "응용 프로그램: … / Framework 버전: … / 설명: … / 예외 정보:System.… /
///   위치: …"(예외 정보 콜론 뒤 공백 없음). 데이터에 pid는 없고 <c>Execution/@ProcessID</c>가 죽은 프로세스 pid와 같았다(실측: 1000의 0x7a78 = 31352).</item>
/// <item><c>wevtutil qe Application "/q:*[System[(EventID=1001) and Provider[@Name='Windows Error Reporting']]]" /c:3 /rd:true /f:xml</c> —
///   <c>Windows Error Reporting</c> 1001. 이름 붙은 Data: Bucket, BucketType, EventName(APPCRASH/BlueScreen), Response(<c>사용할 수 없음</c>), CabId,
///   P1(앱 이름)~P10, <b>AttachedFiles(줄바꿈으로 시작, 한 줄에 <c>\\?\경로</c> 하나 — 덤프 경로는 여기)</b>, StorePath, AnalysisSymbol, Rechecking,
///   ReportId, ReportStatus, HashedBucket, CabGuid. 이 PC에는 BlueScreen 1001도 Application 로그에 있다(P1 = 버그체크 코드).</item>
/// <item><c>wevtutil qe System "/q:*[System[(EventID=41 or EventID=6008)]]" /c:4 /rd:true /f:xml</c> — 이 PC에 기록 없음.
///   <c>Microsoft-Windows-Kernel-Power</c> 41(이름 붙은 Data: BugcheckCode …), <c>EventLog</c> 6008(이름 없는 Data — 로컬 시각·날짜 문자열 …)은
///   Microsoft 문서 지식으로 같은 구조를 만든다.</item>
/// </list>
/// <para>앱 이름·경로·SID·컴퓨터 이름은 시험 값으로 바꿨다. 시각은 고정 로컬 시각에서 <b>실행 시점의 시간대로</b> UTC를 계산한다(하드코딩 오프셋 없음).</para>
/// <para><b>시나리오 → 시험하는 규칙</b>(PRD §7.4.2 / development_plan P59-1 규칙 1~4, 자가검사 ①~⑧):</para>
/// <list type="number">
/// <item>충돌_1000만_pid일치 — 규칙 1(1000, pid 0x 16진 일치) → Crash, 모듈·예외 코드·오프셋 (①)</item>
/// <item>충돌_1000_Win7_이름없는Data — 규칙 1, Win7 형식(Data 이름 없음) → Crash</item>
/// <item>충돌_1026만_NET예외 — 규칙 1(1026, pid 없음, 앱 이름으로) → Crash, 예외 종류 (①)</item>
/// <item>충돌_1000_1026_1001_덤프 — 규칙 1 + 덤프 폴더(규칙 3) → Crash, 덤프 파일 이름</item>
/// <item>충돌_1001만_덤프경로 — 규칙 1(1001 P1 = KFTCTaxCAP.exe) → Crash, AttachedFiles의 덤프 이름</item>
/// <item>충돌_1026_8KB초과스택 — 규칙 1, 1026 앞 8KB 절단 → Crash, 앞부분 예외 종류는 남음 (⑦)</item>
/// <item>시스템_KernelPower41 — 규칙 2 → SystemFailure (①)</item>
/// <item>시스템_EventLog6008 — 규칙 2 → SystemFailure</item>
/// <item>시스템_41_BlueScreen1001 — 규칙 2, Application의 BlueScreen 1001(P1이 앱 이름 아님)은 충돌 아님 → SystemFailure</item>
/// <item>세션종료_이벤트없음 — 규칙 3 → SessionEnding (①)</item>
/// <item>세션종료_41 — 우선순위 시스템 > 세션 종료 → SystemFailure</item>
/// <item>세션종료_1000충돌 — 우선순위 충돌 > 세션 종료 → Crash (②)</item>
/// <item>시스템41_1000충돌 — 우선순위 충돌 > 시스템 → Crash</item>
/// <item>기록없음_run — 규칙 4 → Unknown (①)</item>
/// <item>기동이전_1000만 — 기동 시각 이전 이벤트 무시 → Unknown (③)</item>
/// <item>기동이전_41만 — 기동 시각 이전 System 이벤트 무시 → Unknown (③)</item>
/// <item>다른pid_1000 — 다른 프로세스 ID의 1000 무시 → Unknown (④)</item>
/// <item>다른앱_1000_notepad — 다른 앱 1000 무시 → Unknown</item>
/// <item>다른앱_1026 — 다른 앱 1026 무시 → Unknown</item>
/// <item>업데이터_1000_다른pid — KFTCTaxCAP.Updater.exe는 대상 프로세스 아님 → Unknown</item>
/// <item>기동이전_덤프만 — 덤프 폴더도 기동 시각 이후만 → Unknown</item>
/// <item>표시파일_깨짐 — 형식 오류 → Unknown (⑤)</item>
/// <item>이벤트조회_예외 — 조회 실패 → Unknown + "조회 실패" (⑥)</item>
/// <item>같은초_1000_밀리초뒤 — 기동 시각 <c>&gt;=</c> 경계(초 절사) → Crash</item>
/// </list>
/// </remarks>
internal static class CrashReportFixtures
{
    // ── 고정 값 ───────────────────────────────────────────────────────────────
    private const int Pid = 5120;            // 0x1400
    private const int OtherPid = 7432;       // 0x1d08
    private const string AppExe = "KFTCTaxCAP.exe";
    private const string AppDir = @"C:\Program Files (x86)\KFTCTaxCAP\";
    private const string DumpDir = @"C:\KFTC_PosAgent\KFTCTaxLog\Dump\";
    private const string Computer = "KIOSK-TEST01";
    private const string UserSid = "S-1-5-21-1000000000-2000000000-3000000000-1001";
    private const string EventNs = "http://schemas.microsoft.com/win/2004/08/events/event";

    /// <summary>표시 파일 기동 시각(로컬, 초 단위) — 2026-12-03 10:00:00.</summary>
    private static readonly DateTime Start = Local(10, 0, 0);

    private static readonly string[] None = new string[0];
    private static readonly CrashReportFixtureDump[] NoDumps = new CrashReportFixtureDump[0];

    /// <summary>EventRecordID 일련번호(<see cref="All"/>보다 먼저 초기화돼야 한다 — 정적 초기화는 선언 순서).</summary>
    private static long _recordId = 61000;

    /// <summary>모든 시험 입력.</summary>
    public static IReadOnlyList<CrashReportFixture> All { get; } = Build();

    private static List<CrashReportFixture> Build()
    {
        var list = new List<CrashReportFixture>();
        string run = Marker(Pid, Start, "run");
        string ending = Marker(Pid, Start, "session-ending");
        string dumpName = AppExe + "." + Pid + ".dmp";

        // 1
        list.Add(new CrashReportFixture(
            "충돌_1000만_pid일치",
            run,
            new[] { AppError1000(Local(10, 42, 17, 512), Pid, "ReaderSerial.dll", "1.0.0.0", "c0000005", "0001a3f4") },
            None, NoDumps, false,
            "Crash", new[] { "ReaderSerial.dll", "c0000005", "0001a3f4" }));

        // 2
        list.Add(new CrashReportFixture(
            "충돌_1000_Win7_이름없는Data",
            run,
            new[] { AppError1000Win7(Local(11, 5, 3, 90), Pid, "KFTC_GIRO.dll", "1.0.0.1", "c0000374", "000c4c2b") },
            None, NoDumps, false,
            "Crash", new[] { "KFTC_GIRO.dll", "c0000374" }));

        // 3
        list.Add(new CrashReportFixture(
            "충돌_1026만_NET예외",
            run,
            new[] { DotNet1026(Local(12, 30, 0, 300), Pid, AppExe, NullRefText()) },
            None, NoDumps, false,
            "Crash", new[] { "System.NullReferenceException" }));

        // 4
        DateTime t4 = Local(13, 15, 40, 100);
        list.Add(new CrashReportFixture(
            "충돌_1000_1026_1001_덤프",
            run,
            new[]
            {
                DotNet1026(t4, Pid, AppExe, AccessViolationText()),
                AppError1000(t4.AddMilliseconds(180), Pid, "ReaderSerial.dll", "1.0.0.0", "c0000005", "00012b80"),
                Wer1001AppCrash(t4.AddSeconds(6), "ReaderSerial.dll", "1.0.0.0", "c0000005", "00012b80", DumpDir + dumpName),
            },
            None,
            new[] { new CrashReportFixtureDump(dumpName, t4.AddSeconds(5)) },
            false,
            "Crash", new[] { "ReaderSerial.dll", "c0000005", dumpName }));

        // 5
        DateTime t5 = Local(14, 2, 11, 0);
        list.Add(new CrashReportFixture(
            "충돌_1001만_덤프경로",
            run,
            new[] { Wer1001AppCrash(t5, "KERNELBASE.dll", "10.0.26100.9974", "e0434352", "0016d444", DumpDir + dumpName) },
            None, NoDumps, false,
            "Crash", new[] { dumpName }));

        // 6
        list.Add(new CrashReportFixture(
            "충돌_1026_8KB초과스택",
            run,
            new[] { DotNet1026(Local(15, 0, 0, 700), Pid, AppExe, LongStackText()) },
            None, NoDumps, false,
            "Crash", new[] { "System.InvalidOperationException" }));

        // 7
        list.Add(new CrashReportFixture(
            "시스템_KernelPower41",
            run,
            None,
            new[] { KernelPower41(Local(16, 20, 5, 400)) },
            NoDumps, false,
            "SystemFailure", None));

        // 8
        list.Add(new CrashReportFixture(
            "시스템_EventLog6008",
            run,
            None,
            new[] { EventLog6008(Local(16, 21, 30, 0), Local(16, 12, 47, 0)) },
            NoDumps, false,
            "SystemFailure", None));

        // 9
        DateTime t9 = Local(17, 3, 0, 0);
        list.Add(new CrashReportFixture(
            "시스템_41_BlueScreen1001",
            run,
            new[] { Wer1001BlueScreen(t9.AddMinutes(1)) },
            new[] { KernelPower41(t9) },
            NoDumps, false,
            "SystemFailure", None));

        // 10
        list.Add(new CrashReportFixture(
            "세션종료_이벤트없음",
            ending,
            None, None, NoDumps, false,
            "SessionEnding", None));

        // 11
        list.Add(new CrashReportFixture(
            "세션종료_41",
            ending,
            None,
            new[] { KernelPower41(Local(18, 0, 9, 0)) },
            NoDumps, false,
            "SystemFailure", None));

        // 12
        list.Add(new CrashReportFixture(
            "세션종료_1000충돌",
            ending,
            new[] { AppError1000(Local(18, 30, 1, 250), Pid, "clr.dll", "4.8.9310.0", "c00000fd", "0005e1a2") },
            None, NoDumps, false,
            "Crash", new[] { "clr.dll", "c00000fd" }));

        // 13
        DateTime t13 = Local(19, 10, 0, 0);
        list.Add(new CrashReportFixture(
            "시스템41_1000충돌",
            run,
            new[] { AppError1000(t13, Pid, "ReaderSerial.dll", "1.0.0.0", "c0000005", "0001a3f4") },
            new[] { KernelPower41(t13.AddMinutes(3)) },
            NoDumps, false,
            "Crash", new[] { "ReaderSerial.dll", "c0000005" }));

        // 14
        list.Add(new CrashReportFixture(
            "기록없음_run",
            run,
            None, None, NoDumps, false,
            "Unknown", None));

        // 15 — 같은 pid라도 기동 이전 것은 이전 실행(pid 재사용)이다.
        list.Add(new CrashReportFixture(
            "기동이전_1000만",
            run,
            new[] { AppError1000(Start.AddMinutes(-10), Pid, "ReaderSerial.dll", "1.0.0.0", "c0000005", "0001a3f4") },
            None, NoDumps, false,
            "Unknown", None));

        // 16
        list.Add(new CrashReportFixture(
            "기동이전_41만",
            run,
            None,
            new[] { KernelPower41(Start.AddMinutes(-2)), EventLog6008(Start.AddMinutes(-2).AddSeconds(5), Start.AddMinutes(-30)) },
            NoDumps, false,
            "Unknown", None));

        // 17
        list.Add(new CrashReportFixture(
            "다른pid_1000",
            run,
            new[] { AppError1000(Local(10, 42, 17, 512), OtherPid, "ReaderSerial.dll", "1.0.0.0", "c0000005", "0001a3f4") },
            None, NoDumps, false,
            "Unknown", None));

        // 18
        list.Add(new CrashReportFixture(
            "다른앱_1000_notepad",
            run,
            new[]
            {
                AppError1000Generic(Local(11, 0, 0, 0), "notepad.exe", "10.0.26100.1", @"C:\WINDOWS\system32\notepad.exe",
                    Pid, "ntdll.dll", "10.0.26100.9974", @"C:\WINDOWS\SYSTEM32\ntdll.dll", "c0000005", "00093199"),
            },
            None, NoDumps, false,
            "Unknown", None));

        // 19
        list.Add(new CrashReportFixture(
            "다른앱_1026",
            run,
            new[] { DotNet1026(Local(11, 30, 0, 0), OtherPid, "girostack.exe", OtherAppText()) },
            None, NoDumps, false,
            "Unknown", None));

        // 20
        list.Add(new CrashReportFixture(
            "업데이터_1000_다른pid",
            run,
            new[]
            {
                AppError1000Generic(Local(12, 0, 0, 0), "KFTCTaxCAP.Updater.exe", "1.0.1.0", AppDir + "KFTCTaxCAP.Updater.exe",
                    OtherPid, "KERNELBASE.dll", "10.0.26100.9974", @"C:\WINDOWS\System32\KERNELBASE.dll", "e0434352", "0016d444"),
            },
            None, NoDumps, false,
            "Unknown", None));

        // 21 — 덤프 이름이 세부에 없어야 하는 것은 계약상 검사하지 않는다.
        list.Add(new CrashReportFixture(
            "기동이전_덤프만",
            run,
            None, None,
            new[] { new CrashReportFixtureDump(AppExe + ".4400.dmp", Start.AddHours(-1)) },
            false,
            "Unknown", None));

        // 22
        list.Add(new CrashReportFixture(
            "표시파일_깨짐",
            "garbage",
            None, None, NoDumps, false,
            "Unknown", None));

        // 23 — PRD §7.4.2 "조회 실패(로그 서비스 꺼짐 등)는 '조회 실패'로 … 판정은 '원인 기록 없음'".
        list.Add(new CrashReportFixture(
            "이벤트조회_예외",
            run,
            None, None, NoDumps, true,
            "Unknown", new[] { "조회 실패" }));

        // 24 — 표시 파일은 초 단위 절사, 이벤트는 같은 초의 250ms 뒤.
        list.Add(new CrashReportFixture(
            "같은초_1000_밀리초뒤",
            run,
            new[] { AppError1000(Start.AddMilliseconds(250), Pid, "ReaderSerial.dll", "1.0.0.0", "c0000005", "00000a10") },
            None, NoDumps, false,
            "Crash", new[] { "ReaderSerial.dll", "c0000005", "00000a10" }));

        return list;
    }

    // ── 시각 도우미 ─────────────────────────────────────────────────────────────

    /// <summary>2026-12-03의 로컬 시각(Kind 미지정 — 실행 PC 시간대 기준으로 해석).</summary>
    private static DateTime Local(int h, int m, int s, int ms = 0)
        => new DateTime(2026, 12, 3, h, m, s, ms, DateTimeKind.Unspecified);

    /// <summary>로컬 시각 → 이벤트 <c>SystemTime</c> 문자열(UTC, 7자리 소수, <c>Z</c>). 실행 시점 시간대로 계산한다.</summary>
    private static string Utc(DateTime local)
    {
        DateTime utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeZoneInfo.Local);
        return utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
    }

    private static string Marker(int pid, DateTime startLocal, string state)
        => "pid=" + pid.ToString(CultureInfo.InvariantCulture)
           + ";start=" + startLocal.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)
           + ";ver=1.0.1;state=" + state;

    /// <summary>1000의 ProcessCreationTime(FILETIME 16진, 0x 접두).</summary>
    private static string FileTimeHex(DateTime local)
    {
        DateTime utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeZoneInfo.Local);
        return "0x" + utc.ToFileTimeUtc().ToString("x", CultureInfo.InvariantCulture);
    }

    private static string Hex(int pid) => "0x" + pid.ToString("x", CultureInfo.InvariantCulture);

    private static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string D(string name, string value) => "<Data Name='" + name + "'>" + Esc(value) + "</Data>";

    private static string D(string value) => "<Data>" + Esc(value) + "</Data>";

    private static string SystemPart(string provider, string eventIdElement, string version, string level, string task,
        string keywords, DateTime local, long recordId, int execPid, int execTid, string channel, string security)
        => "<System>" + provider + eventIdElement + "<Version>" + version + "</Version><Level>" + level + "</Level><Task>" + task
           + "</Task><Opcode>0</Opcode><Keywords>" + keywords + "</Keywords><TimeCreated SystemTime='" + Utc(local)
           + "'/><EventRecordID>" + recordId.ToString(CultureInfo.InvariantCulture) + "</EventRecordID><Correlation/><Execution ProcessID='"
           + execPid.ToString(CultureInfo.InvariantCulture) + "' ThreadID='" + execTid.ToString(CultureInfo.InvariantCulture)
           + "'/><Channel>" + channel + "</Channel><Computer>" + Computer + "</Computer>" + security + "</System>";

    private static string Event(string system, string eventData)
        => "<Event xmlns='" + EventNs + "'>" + system + "<EventData>" + eventData + "</EventData></Event>";

    private static long NextRecord() => ++_recordId;

    // ── Application Error 1000 ─────────────────────────────────────────────────

    private static string AppError1000(DateTime local, int pid, string module, string moduleVersion, string code, string offset)
        => AppError1000Generic(local, AppExe, "1.0.1.0", AppDir + AppExe, pid, module, moduleVersion,
            module.StartsWith("ReaderSerial", StringComparison.Ordinal) || module.StartsWith("KFTC_GIRO", StringComparison.Ordinal)
                ? AppDir + module
                : module == "clr.dll" ? @"C:\Windows\Microsoft.NET\Framework\v4.0.30319\clr.dll" : @"C:\WINDOWS\System32\" + module,
            code, offset);

    private static string AppError1000Generic(DateTime local, string appName, string appVersion, string appPath, int pid,
        string module, string moduleVersion, string modulePath, string code, string offset)
    {
        string system = SystemPart(
            "<Provider Name='Application Error' Guid='{a0e9b465-b939-57d7-b27d-95d8e925ff57}'/>", "<EventID>1000</EventID>",
            "0", "2", "100", "0x8000000000000000", local, NextRecord(), 86672, 31732, "Application", "<Security UserID='" + UserSid + "'/>");
        string data =
            D("AppName", appName) + D("AppVersion", appVersion) + D("AppTimeStamp", "8f3a1c52")
            + D("ModuleName", module) + D("ModuleVersion", moduleVersion) + D("ModuleTimeStamp", "6750b1e4")
            + D("ExceptionCode", code) + D("FaultingOffset", offset) + D("ProcessId", Hex(pid))
            + D("ProcessCreationTime", FileTimeHex(local < Start ? local.AddMinutes(-30) : Start)) + D("AppPath", appPath) + D("ModulePath", modulePath)
            + D("IntegratorReportId", "3f6b2a10-7c1d-4e8a-9b55-0d2e6f4a1c77") + D("PackageFullName", "") + D("PackageRelativeAppId", "");
        return Event(system, data);
    }

    /// <summary>Win7 형식 — Data에 이름이 없고 13개(ReportId까지).</summary>
    private static string AppError1000Win7(DateTime local, int pid, string module, string moduleVersion, string code, string offset)
    {
        string system = SystemPart(
            "<Provider Name='Application Error'/>", "<EventID Qualifiers='0'>1000</EventID>",
            "0", "2", "100", "0x80000000000000", local, NextRecord(), 0, 0, "Application", "<Security/>");
        string data =
            D(AppExe) + D("1.0.1.0") + D("8f3a1c52") + D(module) + D(moduleVersion) + D("5e2f8a11")
            + D(code) + D(offset) + D(Hex(pid)) + D(FileTimeHex(Start))
            + D(AppDir + AppExe) + D(AppDir + module) + D("a1b2c3d4-0e0f-11ef-9a1b-000c29aa0001");
        return Event(system, data);
    }

    // ── .NET Runtime 1026 ──────────────────────────────────────────────────────

    private static string DotNet1026(DateTime local, int execPid, string appName, string body)
    {
        string system = SystemPart(
            "<Provider Name='.NET Runtime'/>", "<EventID Qualifiers='0'>1026</EventID>",
            "0", "2", "0", "0x80000000000000", local, NextRecord(), execPid, 0, "Application", "<Security/>");
        string text = "응용 프로그램: " + appName + "\nFramework 버전: v4.0.30319\n" + body;
        return Event(system, D(text));
    }

    private static string NullRefText()
        => "설명: 처리되지 않은 예외로 인해 프로세스가 종료되었습니다.\n"
           + "예외 정보:System.NullReferenceException\n"
           + "   위치: KFTCTaxCAP.ViewModels.PaymentViewModel.OnCardRead(KFTCTaxCAP.Services.Reader.CardReadResult)\n"
           + "   위치: KFTCTaxCAP.Services.Reader.ReaderService+<>c__DisplayClass12_0.<ReadCardAsync>b__0()\n"
           + "   위치: System.Windows.Threading.ExceptionWrapper.InternalRealCall(System.Delegate, System.Object, Int32)\n"
           + "   위치: System.Windows.Threading.ExceptionWrapper.TryCatchWhen(System.Object, System.Delegate, System.Object, Int32, System.Delegate)\n"
           + "   위치: System.Windows.Threading.DispatcherOperation.InvokeImpl()\n"
           + "   위치: KFTCTaxCAP.App.Main()\n\n";

    private static string AccessViolationText()
        => "설명: 처리되지 않은 예외로 인해 프로세스가 종료되었습니다.\n"
           + "예외 정보:System.AccessViolationException\n"
           + "   위치: KFTCTaxCAP.Interop.ReaderSerialNative.Reader_SendCommand(Byte[], Int32, Byte[], Int32 ByRef, Int32)\n"
           + "   위치: KFTCTaxCAP.Services.Reader.ReaderService.SendCommand(Byte[])\n"
           + "   위치: System.Threading.Tasks.Task.Execute()\n\n";

    private static string OtherAppText()
        => "설명: 처리되지 않은 예외로 인해 프로세스가 종료되었습니다.\n"
           + "예외 정보:System.IO.FileNotFoundException\n"
           + "   위치: System.Reflection.Assembly.LoadFrom(System.String)\n"
           + "   위치: P.Main(System.String[])\n\n";

    /// <summary>8KB(8192자)를 넉넉히 넘는 스택. 예외 종류 이름은 맨 앞쪽에 있다.</summary>
    private static string LongStackText()
    {
        var sb = new StringBuilder();
        sb.Append("설명: 처리되지 않은 예외로 인해 프로세스가 종료되었습니다.\n");
        sb.Append("예외 정보:System.InvalidOperationException\n");
        int i = 0;
        while (sb.Length < 12000)
        {
            sb.Append("   위치: KFTCTaxCAP.Services.Payment.RelayPipeline.Step")
              .Append(i.ToString(CultureInfo.InvariantCulture))
              .Append("(KFTCTaxCAP.Protocol.Pos.PosRequest, System.Threading.CancellationToken)\n");
            i++;
        }
        sb.Append("   위치: KFTCTaxCAP.App.Main()\n\n");
        return sb.ToString();
    }

    // ── Windows Error Reporting 1001 ───────────────────────────────────────────

    private static string Wer1001AppCrash(DateTime local, string module, string moduleVersion, string code, string offset, string dumpPath)
    {
        string system = SystemPart(
            "<Provider Name='Windows Error Reporting' Guid='{0ead09bd-2157-539a-8d6d-c87f95b64d70}'/>", "<EventID>1001</EventID>",
            "0", "4", "0", "0x8000000000000000", local, NextRecord(), 44588, 75464, "Application", "<Security UserID='S-1-5-18'/>");
        string attached = "\n\\\\?\\" + dumpPath
            + "\n\\\\?\\C:\\ProgramData\\Microsoft\\Windows\\WER\\Temp\\WER.2b18f423-f665-4aef-9764-2f61ba375ca6.tmp.WERInternalMetadata.xml"
            + "\n\\\\?\\C:\\ProgramData\\Microsoft\\Windows\\WER\\Temp\\WER.7d4c0a2e-91b3-4f0e-a6c1-55e2b8d3f901.tmp.xml";
        string data =
            D("Bucket", "1851863829033349078") + D("BucketType", "1") + D("EventName", "APPCRASH") + D("Response", "사용할 수 없음")
            + D("CabId", "0") + D("P1", AppExe) + D("P2", "1.0.1.0") + D("P3", "8f3a1c52") + D("P4", module) + D("P5", moduleVersion)
            + D("P6", "6750b1e4") + D("P7", code) + D("P8", offset) + D("P9", "") + D("P10", "")
            + D("AttachedFiles", attached)
            + D("StorePath", "\\\\?\\C:\\ProgramData\\Microsoft\\Windows\\WER\\ReportArchive\\AppCrash_KFTCTaxCAP.exe_46ec77fd31beaf974394bc73cf40971e8a5f269a_cfb8acad_46bf92c1-39cd-4a87-ae0b-f9870d661f15")
            + D("AnalysisSymbol", "") + D("Rechecking", "0") + D("ReportId", "3f6b2a10-7c1d-4e8a-9b55-0d2e6f4a1c77")
            + D("ReportStatus", "268435456") + D("HashedBucket", "4c464b40b849d9fe19b3245745ed6fd6") + D("CabGuid", "0");
        return Event(system, data);
    }

    /// <summary>이 PC에 실제로 있던 형태 — 블루스크린 뒤 Application 로그에 남는 1001(P1 = 버그체크 코드).</summary>
    private static string Wer1001BlueScreen(DateTime local)
    {
        string system = SystemPart(
            "<Provider Name='Windows Error Reporting' Guid='{0ead09bd-2157-539a-8d6d-c87f95b64d70}'/>", "<EventID>1001</EventID>",
            "0", "4", "0", "0x8000000000000000", local, NextRecord(), 58412, 63112, "Application", "<Security UserID='S-1-5-18'/>");
        string attached = "\n\\\\?\\C:\\WINDOWS\\Minidump\\120326-18234-01.dmp"
            + "\n\\\\?\\C:\\WINDOWS\\SystemTemp\\WER-18250-0.sysdata.xml";
        string data =
            D("Bucket", "") + D("BucketType", "0") + D("EventName", "BlueScreen") + D("Response", "사용할 수 없음") + D("CabId", "0")
            + D("P1", "d1") + D("P2", "10") + D("P3", "2") + D("P4", "0") + D("P5", "fffff803900b7bc5") + D("P6", "10_0_26100")
            + D("P7", "0_0") + D("P8", "256_1") + D("P9", "") + D("P10", "")
            + D("AttachedFiles", attached)
            + D("StorePath", "\\\\?\\C:\\ProgramData\\Microsoft\\Windows\\WER\\ReportQueue\\Kernel_d1_4f26adbcca8d5e3d8f2ea3d836ffc56389112fa_00000000_46072146-17da-4f20-af24-4fc3af1c2ee9")
            + D("AnalysisSymbol", "") + D("Rechecking", "0") + D("ReportId", "27c4e300-c945-486e-bf51-93d06f04ecc9")
            + D("ReportStatus", "2051") + D("HashedBucket", "") + D("CabGuid", "0");
        return Event(system, data);
    }

    // ── System: Kernel-Power 41 / EventLog 6008 ────────────────────────────────

    private static string KernelPower41(DateTime local)
    {
        string system = SystemPart(
            "<Provider Name='Microsoft-Windows-Kernel-Power' Guid='{331c3b3a-2005-44c2-ac5e-77220c37d6b4}'/>", "<EventID>41</EventID>",
            "8", "1", "63", "0x8000400000000002", local, NextRecord(), 4, 8, "System", "<Security UserID='S-1-5-18'/>");
        string data =
            D("BugcheckCode", "0") + D("BugcheckParameter1", "0x0") + D("BugcheckParameter2", "0x0") + D("BugcheckParameter3", "0x0")
            + D("BugcheckParameter4", "0x0") + D("SleepInProgress", "0") + D("PowerButtonTimestamp", "0") + D("BootAppStatus", "0")
            + D("Checkpoint", "0") + D("ConnectedStandbyInProgress", "false") + D("SystemSleepTransitionsToOn", "0")
            + D("CsEntryScenarioInstanceId", "0") + D("BugcheckInfoFromEFI", "false") + D("CheckpointStatus", "0")
            + D("CsEntryScenarioInstanceIdV2", "0") + D("LongPowerButtonPressDetected", "false") + D("LidReliability", "false")
            + D("InputSuppressionState", "0") + D("PowerButtonSuppressionState", "0") + D("LidState", "3") + D("WHEABootErrorCount", "0");
        return Event(system, data);
    }

    /// <summary>6008 — 다음 부팅 때 기록된다(이벤트 시각 = 부팅 시각). Data 앞 두 개가 "이전 시스템 종료" 로컬 시각·날짜 문자열.</summary>
    private static string EventLog6008(DateTime loggedLocal, DateTime shutdownLocal)
    {
        string system = SystemPart(
            "<Provider Name='EventLog'/>", "<EventID Qualifiers='32768'>6008</EventID>",
            "0", "2", "0", "0x80000000000000", loggedLocal, NextRecord(), 0, 0, "System", "<Security/>");
        string timeText = "\u200E" + (shutdownLocal.Hour < 12 ? "오전 " : "오후 ")
            + ((shutdownLocal.Hour % 12 == 0) ? 12 : shutdownLocal.Hour % 12).ToString(CultureInfo.InvariantCulture)
            + shutdownLocal.ToString(":mm:ss", CultureInfo.InvariantCulture);
        string dateText = "\u200E" + shutdownLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string data = D(timeText) + D(dateText) + D("") + D("") + D("8848") + D("") + D("")
            + "<Binary>EA070C0003000300100030002F00000000000000EA070C0003000300070030002F0000000000</Binary>";
        return Event(system, data);
    }
}
