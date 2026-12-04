using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 59 P59-1 자가검사(<c>--crash-report-test self</c>, docs/operations/development_plan.md) — 리더기·소켓·실제 이벤트 로그 불필요.
///
/// ①~⑦ 판정: <see cref="CrashReportFixtures.All"/>의 시나리오마다 가짜 이벤트 원본·덤프 폴더로 <see cref="AbnormalExitJudge.Judge"/>를 돌려
///    기대 판정(<see cref="CrashReportFixture.ExpectedVerdict"/>)과 세부 포함 값(<see cref="CrashReportFixture.ExpectedDetailContains"/>)을 본다.
///    <b>시험 데이터는 판정 구현을 보지 않은 다른 에이전트가 만든다(S2)</b> — 이 클래스는 데이터를 순회만 한다. 시나리오가 0건이면 실패다
///    (데이터를 아직 채우지 않은 상태가 통과로 보이지 않게).
/// ⑧ 표시 파일: 임시 폴더에서 읽기→쓰기 순서(이전 내용 보존), 쓰기·세션 종료 표시·삭제, 깨진 파일 읽기, 쓰기 실패가 예외 없이 끝나는지.
/// ⑨ .NET 1026·1025 기록자 pid(P59-2 V1 지적, 1025는 P59-3 실측 FailFast): 둘 다 죽어 가는 프로세스가 스스로 기록해 <c>Execution/@ProcessID</c>가 그 pid다 — 다른 pid면 버리고(→ Unknown),
///    같은 pid·pid 없음은 충돌. 시험 데이터 파일(<see cref="CrashReportFixtures"/>)은 고치지 않고 이 안에서 XML을 직접 만든다.
/// ⑪ CP1 보강: (a) 8,192자를 넘는 1026은 앞 8,192자 + 생략 표시로 잘린다 (b) 기동 이후라도 다른 pid 이름의 덤프는 붙지 않는다
///    (c) 이번 실행과 연결되지 않은 1001(앱 이름만 일치, 덤프 없음)은 충돌 근거가 아니다(→ Unknown). 역시 XML을 이 안에서 직접 만든다.
/// ⑩ 실제 이벤트 로그(P59-2): <see cref="WindowsAbnormalExitEventSource"/>가 이 PC에서 예외 없이 돌고, 결과가 파서로 읽히는지(0건이어도 통과). XPath 시각이 UTC <c>Z</c>인지.
///
/// Release 빌드 결과만 완료 조건 증적으로 삼는다.
/// </summary>
internal static class AbnormalExitSelfTest
{
    private const string Tag = "[crash-report-test self]";

    /// <summary>모두 통과하면 <see langword="true"/>. 예외를 던지지 않는다.</summary>
    public static bool RunAll()
    {
        try
        {
            FileLogger.Info(LogCategory.App, $"{Tag} 시작");

            bool judgeOk = RunFixtureScenarios(out int passed, out int total);
            bool markerOk = RunMarkerFile();
            bool dotNetPidOk = RunDotNetLoggerPid();
            bool realSourceOk = RunRealEventSource();
            bool cp1Ok = RunCp1Additions();

            bool all = judgeOk && markerOk && dotNetPidOk && realSourceOk && cp1Ok;
            FileLogger.Info(LogCategory.App,
                $"{Tag} 완료 — ①~⑦판정 시나리오 {passed.ToString(CultureInfo.InvariantCulture)}/{total.ToString(CultureInfo.InvariantCulture)} {Mark(judgeOk)}" +
                (total == 0 ? "(시나리오 0건)" : string.Empty) +
                $", ⑧표시파일={Mark(markerOk)}, ⑨1026·1025pid={Mark(dotNetPidOk)}, ⑩실제이벤트로그={Mark(realSourceOk)}, ⑪보강={Mark(cp1Ok)}, 종합={Mark(all)}");
            return all;
        }
        catch (Exception ex)
        {
            FileLogger.Error(LogCategory.App, $"{Tag} 예외로 중단 — {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private static string Mark(bool ok) => ok ? "통과" : "실패";

    // ================================================================ ①~⑦ 판정

    private static bool RunFixtureScenarios(out int passed, out int total)
    {
        IReadOnlyList<CrashReportFixture> fixtures = CrashReportFixtures.All;
        total = fixtures.Count;
        passed = 0;

        if (total == 0)
        {
            FileLogger.Error(LogCategory.App, $"{Tag} ①~⑦ 실패 — 시험 시나리오 0건(CrashReportFixtures.All이 비어 있음)");
            return false;
        }

        int index = 0;
        foreach (CrashReportFixture f in fixtures)
        {
            index++;
            string label = $"시나리오 {index.ToString(CultureInfo.InvariantCulture)}/{total.ToString(CultureInfo.InvariantCulture)} \"{f.Name}\"";
            try
            {
                AbnormalExitMarker marker = AbnormalExitMarker.Parse(f.PreviousMarker);
                AbnormalExitVerdict verdict = AbnormalExitJudge.Judge(marker, new FixtureEventSource(f), new FixtureDumpFolder(f));

                string actualKind = verdict.Kind.ToString();
                bool kindOk = string.Equals(actualKind, f.ExpectedVerdict, StringComparison.Ordinal);
                List<string> missing = (f.ExpectedDetailContains ?? Array.Empty<string>())
                    .Where(s => verdict.Detail.IndexOf(s, StringComparison.Ordinal) < 0)
                    .ToList();

                if (kindOk && missing.Count == 0)
                {
                    passed++;
                    FileLogger.Info(LogCategory.App, $"{Tag} {label} 통과 — 판정 {actualKind}");
                }
                else
                {
                    FileLogger.Error(LogCategory.App,
                        $"{Tag} {label} 실패 — 기대 판정 {f.ExpectedVerdict}, 실제 {actualKind}" +
                        (missing.Count > 0 ? $", 세부에 없는 값 [{string.Join("] [", missing)}]" : string.Empty) +
                        $", 실제 세부: {Clip(verdict.Detail, 3000)}");
                }
            }
            catch (Exception ex)
            {
                FileLogger.Error(LogCategory.App, $"{Tag} {label} 실패 — 예외 {ex.GetType().Name}: {ex.Message}");
            }
        }

        return passed == total;
    }

    private static string Clip(string s, int max) =>
        s.Length <= max ? s : s.Substring(0, max) + $" …(생략, 전체 {s.Length.ToString(CultureInfo.InvariantCulture)}자)";

    private sealed class FixtureEventSource : IAbnormalExitEventSource
    {
        private readonly CrashReportFixture _f;

        public FixtureEventSource(CrashReportFixture f) => _f = f;

        public IReadOnlyList<string> QueryApplication(DateTime sinceLocal) =>
            _f.EventQueryThrows ? throw new InvalidOperationException("시험용 — 이벤트 로그 서비스 응답 없음") : _f.ApplicationEventXml;

        public IReadOnlyList<string> QuerySystem(DateTime sinceLocal) =>
            _f.EventQueryThrows ? throw new InvalidOperationException("시험용 — 이벤트 로그 서비스 응답 없음") : _f.SystemEventXml;
    }

    private sealed class FixtureDumpFolder : IAbnormalExitDumpFolder
    {
        private readonly CrashReportFixture _f;

        public FixtureDumpFolder(CrashReportFixture f) => _f = f;

        public string FolderPath => DirectoryAbnormalExitDumpFolder.DefaultFolderPath;

        public IReadOnlyList<AbnormalExitDumpFile> ListFiles() =>
            (_f.DumpFiles ?? Array.Empty<CrashReportFixtureDump>())
            .Select(d => new AbnormalExitDumpFile(d.FileName, d.CreatedLocal))
            .ToList();
    }

    // ================================================================ ⑨ .NET 1026·1025 기록자 pid

    private static bool RunDotNetLoggerPid()
    {
        const int previousPid = 4242;
        DateTime start = new(2026, 12, 4, 9, 0, 0, DateTimeKind.Local);
        AbnormalExitMarker marker = AbnormalExitMarker.Parse(
            AbnormalExitMarker.Format(previousPid, start, "1.0.1-test", AbnormalExitMarkerState.Run));
        string eventTimeUtc = start.AddMinutes(5).ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
        string samePid = previousPid.ToString(CultureInfo.InvariantCulture);

        // 1026 = 처리되지 않은 예외, 1025 = Environment.FailFast(P59-3 실측 — 이 PC의 실제 1025와 같은 줄 구성: 앱 / Framework / 설명 / 메시지 / 스택).
        string body1026 =
            "Application: KFTCTaxCAP.exe\nFramework Version: v4.0.30319\n" +
            "Description: The process was terminated due to an unhandled exception.\nException Info: System.InvalidOperationException\n" +
            "   at KFTCTaxCAP.SelfTest.Pid1026Marker()\n";
        string body1025 =
            "Application: KFTCTaxCAP.exe\nFramework Version: v4.0.30319\n" +
            "Description: The application requested process termination through System.Environment.FailFast(string message).\n" +
            "Message: [selftest] FailFast1025Marker\nStack:\n   at System.Environment.FailFast(System.String)\n" +
            "   at KFTCTaxCAP.SelfTest.Pid1025Marker()\n";

        var cases = new (string Name, int EventId, string Body, string? LoggerPid, AbnormalExitVerdictKind Expected, string[] MustContain)[]
        {
            ("다른 pid의 1026 → 무시", 1026, body1026, "31352", AbnormalExitVerdictKind.Unknown, Array.Empty<string>()),
            ("같은 pid의 1026 → 충돌", 1026, body1026, samePid, AbnormalExitVerdictKind.Crash, new[] { "Pid1026Marker", ".NET Runtime 1026" }),
            ("pid 없는 1026 → 앱 이름만으로 충돌", 1026, body1026, null, AbnormalExitVerdictKind.Crash, new[] { "Pid1026Marker" }),
            ("다른 pid의 1025 → 무시", 1025, body1025, "26540", AbnormalExitVerdictKind.Unknown, Array.Empty<string>()),
            ("같은 pid의 1025 → 충돌 + FailFast 메시지", 1025, body1025, samePid, AbnormalExitVerdictKind.Crash,
                new[] { "Message: [selftest] FailFast1025Marker", "Pid1025Marker", ".NET Runtime 1025" }),
        };

        var failures = new List<string>();
        foreach (var c in cases)
        {
            string execution = c.LoggerPid is null ? string.Empty : $"<Execution ProcessID='{c.LoggerPid}' ThreadID='0'/>";
            string xml =
                "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='.NET Runtime'/>" +
                $"<EventID Qualifiers='0'>{c.EventId.ToString(CultureInfo.InvariantCulture)}</EventID><Level>2</Level>" +
                $"<TimeCreated SystemTime='{eventTimeUtc}'/>{execution}<Channel>Application</Channel></System>" +
                $"<EventData><Data>{System.Security.SecurityElement.Escape(c.Body)}</Data></EventData></Event>";

            AbnormalExitVerdict v = AbnormalExitJudge.Judge(marker, new ListEventSource(new[] { xml }), new EmptyDumpFolder());
            bool ok = v.Kind == c.Expected && c.MustContain.All(m => v.Detail.Contains(m));
            if (!ok)
                failures.Add($"{c.Name}(기대 {c.Expected}, 실제 {v.Kind}, 세부 {Clip(v.Detail, 300)})");
        }

        if (failures.Count == 0)
        {
            FileLogger.Info(LogCategory.App, $"{Tag} ⑨ .NET 1026·1025 기록자 pid 통과 — {cases.Length.ToString(CultureInfo.InvariantCulture)}건");
            return true;
        }

        FileLogger.Error(LogCategory.App, $"{Tag} ⑨ .NET 1026·1025 기록자 pid 실패 — {string.Join(" / ", failures)}");
        return false;
    }

    private sealed class ListEventSource : IAbnormalExitEventSource
    {
        private readonly IReadOnlyList<string> _application;

        public ListEventSource(IReadOnlyList<string> application) => _application = application;

        public IReadOnlyList<string> QueryApplication(DateTime sinceLocal) => _application;

        public IReadOnlyList<string> QuerySystem(DateTime sinceLocal) => Array.Empty<string>();
    }

    // ================================================================ ⑪ CP1 보강

    private static bool RunCp1Additions()
    {
        const int previousPid = 5150;
        DateTime start = new(2026, 12, 4, 9, 0, 0, DateTimeKind.Local);
        AbnormalExitMarker marker = AbnormalExitMarker.Parse(
            AbnormalExitMarker.Format(previousPid, start, "1.0.1-test", AbnormalExitMarkerState.Run));
        string eventTimeUtc = start.AddMinutes(5).ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
        string ns = "http://schemas.microsoft.com/win/2004/08/events/event";
        var failures = new List<string>();

        // (a) 1026 8,192자 자르기 — 본문은 "앞 8,192자 + 생략 표시"를 넘지 않는다.
        const string truncMark = "…(이하 생략";
        string head = "Application: KFTCTaxCAP.exe\nFramework Version: v4.0.30319\nException Info: System.StackOverflowException\n";
        var stack = new System.Text.StringBuilder(head);
        int frame = 0;
        while (stack.Length < AbnormalExitJudge.DotNetTextLimit + 4000)
            stack.Append("   at KFTCTaxCAP.SelfTest.DeepFrame").Append((frame++).ToString("D5", CultureInfo.InvariantCulture)).Append("()\n");
        string tailMarker = "TAIL_MARKER_BEYOND_LIMIT";
        stack.Append(tailMarker);
        string longText = stack.ToString();
        string xml1026 =
            $"<Event xmlns='{ns}'><System><Provider Name='.NET Runtime'/><EventID Qualifiers='0'>1026</EventID>" +
            $"<TimeCreated SystemTime='{eventTimeUtc}'/><Execution ProcessID='{previousPid.ToString(CultureInfo.InvariantCulture)}' ThreadID='0'/>" +
            $"<Channel>Application</Channel></System><EventData><Data>{System.Security.SecurityElement.Escape(longText)}</Data></EventData></Event>";
        AbnormalExitVerdict va = AbnormalExitJudge.Judge(marker, new ListEventSource(new[] { xml1026 }), new EmptyDumpFolder());
        const string bodyPrefix = ".NET Runtime 1026 (";
        int bodyStart = va.Detail.IndexOf(bodyPrefix, StringComparison.Ordinal);
        int bodyEnd = bodyStart < 0 ? -1 : va.Detail.IndexOf(" | ", bodyStart, StringComparison.Ordinal);
        string body = bodyStart < 0 ? string.Empty : (bodyEnd < 0 ? va.Detail.Substring(bodyStart) : va.Detail.Substring(bodyStart, bodyEnd - bodyStart));
        int markIdx = body.IndexOf(truncMark, StringComparison.Ordinal);
        // 본문 = "<접두> (시각) " + 원문 앞 8,192자 + " …(이하 생략, 원문 N자)" — 접두·시각 부분과 표시 부분을 뺀 원문 길이가 상한 이하여야 한다.
        int prefixLen = bodyStart < 0 ? 0 : body.IndexOf(") ", StringComparison.Ordinal) + 2;
        int keptLen = markIdx < 0 ? -1 : markIdx - 1 - prefixLen;
        bool aOk = longText.Length > AbnormalExitJudge.DotNetTextLimit
                   && va.Kind == AbnormalExitVerdictKind.Crash
                   && markIdx >= 0
                   && keptLen >= 0 && keptLen <= AbnormalExitJudge.DotNetTextLimit
                   && body.Length <= prefixLen + AbnormalExitJudge.DotNetTextLimit + 64
                   && !va.Detail.Contains(tailMarker)
                   && va.Detail.Contains("DeepFrame00000");
        if (!aOk)
            failures.Add($"(a) 1026 자르기(원문 {longText.Length.ToString(CultureInfo.InvariantCulture)}자, 남은 {keptLen.ToString(CultureInfo.InvariantCulture)}자, 본문 {body.Length.ToString(CultureInfo.InvariantCulture)}자, 판정 {va.Kind})");

        // (b) 기동 이후 다른 pid 덤프만 있음 → 덤프 경로 안 붙음(이름에서 pid를 못 읽는 파일도 버림). 같은 pid는 붙는다(대조군).
        var otherDumps = new ListDumpFolder(new[]
        {
            new AbnormalExitDumpFile("KFTCTaxCAP.exe.7777.dmp", start.AddMinutes(10)),
            new AbnormalExitDumpFile("KFTCTaxCAP.exe.abc.dmp", start.AddMinutes(11)),
            new AbnormalExitDumpFile("KFTCTaxCAP.exe.dmp", start.AddMinutes(12)),
        });
        AbnormalExitVerdict vb = AbnormalExitJudge.Judge(marker, new ListEventSource(Array.Empty<string>()), otherDumps);
        var sameDump = new ListDumpFolder(new[] { new AbnormalExitDumpFile("KFTCTaxCAP.exe.5150.dmp", start.AddMinutes(10)) });
        AbnormalExitVerdict vb2 = AbnormalExitJudge.Judge(marker, new ListEventSource(Array.Empty<string>()), sameDump);
        bool bOk = vb.DumpPath is null && !vb.Detail.Contains(".dmp")
                   && vb2.DumpPath is not null && vb2.Detail.Contains("KFTCTaxCAP.exe.5150.dmp");
        if (!bOk)
            failures.Add($"(b) 다른 pid 덤프(경로 {vb.DumpPath ?? "없음"}, 대조군 {vb2.DumpPath ?? "없음"})");

        // (c) 연결 없는 1001(P1만 일치, 첨부 덤프 없음, 1000 없음) → Unknown. 같은 pid 첨부 덤프가 있으면 충돌(대조군).
        string Make1001(string attached) =>
            $"<Event xmlns='{ns}'><System><Provider Name='Windows Error Reporting'/><EventID>1001</EventID>" +
            $"<TimeCreated SystemTime='{eventTimeUtc}'/><Execution ProcessID='9999' ThreadID='1'/><Channel>Application</Channel></System>" +
            "<EventData><Data Name='Bucket'>1</Data><Data Name='BucketType'>1</Data><Data Name='EventName'>APPCRASH</Data>" +
            "<Data Name='Response'>-</Data><Data Name='CabId'>0</Data><Data Name='P1'>KFTCTaxCAP.exe</Data><Data Name='P2'>1.0.0.0</Data>" +
            "<Data Name='P3'>0</Data><Data Name='P4'>ntdll.dll</Data><Data Name='P5'>10.0</Data><Data Name='P6'>0</Data>" +
            "<Data Name='P7'>c0000005</Data><Data Name='P8'>00001234</Data><Data Name='P9'></Data><Data Name='P10'></Data>" +
            $"<Data Name='AttachedFiles'>{attached}</Data><Data Name='ReportId'>11111111-2222-3333-4444-555555555555</Data></EventData></Event>";
        AbnormalExitVerdict vc = AbnormalExitJudge.Judge(marker,
            new ListEventSource(new[] { Make1001("\n" + @"\\?\C:\ProgramData\Microsoft\Windows\WER\Temp\WER.x.tmp.xml") }), new EmptyDumpFolder());
        AbnormalExitVerdict vc2 = AbnormalExitJudge.Judge(marker,
            new ListEventSource(new[] { Make1001("\n" + @"\\?\C:\KFTC_PosAgent\KFTCTaxLog\Dump\KFTCTaxCAP.exe.5150.dmp") }), new EmptyDumpFolder());
        bool cOk = vc.Kind == AbnormalExitVerdictKind.Unknown && vc2.Kind == AbnormalExitVerdictKind.Crash;
        if (!cOk)
            failures.Add($"(c) 연결 없는 1001(판정 {vc.Kind}, 대조군 {vc2.Kind})");

        if (failures.Count == 0)
        {
            FileLogger.Info(LogCategory.App,
                $"{Tag} ⑪ CP1 보강 통과 — 1026 원문 {longText.Length.ToString(CultureInfo.InvariantCulture)}자 → {keptLen.ToString(CultureInfo.InvariantCulture)}자 + 생략 표시, 다른 pid 덤프 미첨부, 연결 없는 1001 무시");
            return true;
        }

        FileLogger.Error(LogCategory.App, $"{Tag} ⑪ CP1 보강 실패 — {string.Join(" / ", failures)}");
        return false;
    }

    private sealed class ListDumpFolder : IAbnormalExitDumpFolder
    {
        private readonly IReadOnlyList<AbnormalExitDumpFile> _files;

        public ListDumpFolder(IReadOnlyList<AbnormalExitDumpFile> files) => _files = files;

        public string FolderPath => DirectoryAbnormalExitDumpFolder.DefaultFolderPath;

        public IReadOnlyList<AbnormalExitDumpFile> ListFiles() => _files;
    }

    // ================================================================ ⑩ 실제 이벤트 로그

    private static bool RunRealEventSource()
    {
        try
        {
            // XPath 시각 형식 — 로컬 → UTC 'Z'.
            DateTime local = new(2026, 12, 4, 9, 0, 0, DateTimeKind.Local);
            string expectedUtc = local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            string xpath = WindowsAbnormalExitEventSource.BuildXPath("EventID=1000", local);
            if (WindowsAbnormalExitEventSource.ToUtcText(local) != expectedUtc || !xpath.Contains($"@SystemTime>='{expectedUtc}'"))
            {
                FileLogger.Error(LogCategory.App, $"{Tag} ⑩ 실제 이벤트 로그 실패 — XPath 시각 형식: {xpath}");
                return false;
            }

            // 30일 전부터 — 결과 0건이어도 통과(예외 없이 돌고 읽히는지만 본다).
            DateTime since = DateTime.Now.AddDays(-30);
            var source = new WindowsAbnormalExitEventSource();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            IReadOnlyList<string> app = source.QueryApplication(since);
            IReadOnlyList<string> sys = source.QuerySystem(since);
            watch.Stop();

            int unreadable = app.Concat(sys).Count(x => !WindowsEventEntry.TryParse(x, out _));
            string summary = string.Join(", ", app.Concat(sys)
                .Select(x => WindowsEventEntry.TryParse(x, out WindowsEventEntry? e) && e is not null ? $"{e.ProviderName}/{e.EventId.ToString(CultureInfo.InvariantCulture)}" : "?")
                .GroupBy(k => k)
                .Select(g => $"{g.Key}×{g.Count().ToString(CultureInfo.InvariantCulture)}"));

            bool ok = unreadable == 0 && app.Count <= WindowsAbnormalExitEventSource.MaxEvents && sys.Count <= WindowsAbnormalExitEventSource.MaxEvents;
            string line = $"{Tag} ⑩ 실제 이벤트 로그 {Mark(ok)} — 최근 30일 Application {app.Count.ToString(CultureInfo.InvariantCulture)}건, System {sys.Count.ToString(CultureInfo.InvariantCulture)}건" +
                          $"(상한 {WindowsAbnormalExitEventSource.MaxEvents.ToString(CultureInfo.InvariantCulture)}), 읽기 실패 {unreadable.ToString(CultureInfo.InvariantCulture)}건, " +
                          $"{watch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)}ms [{summary}]";
            if (ok)
                FileLogger.Info(LogCategory.App, line);
            else
                FileLogger.Error(LogCategory.App, line);
            return ok;
        }
        catch (Exception ex)
        {
            FileLogger.Error(LogCategory.App, $"{Tag} ⑩ 실제 이벤트 로그 실패 — 예외 {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    // ================================================================ ⑧ 표시 파일

    private static readonly Regex MarkerLine = new(
        @"^pid=\d+;start=\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2};ver=[^;\r\n]*;state=(run|session-ending)$",
        RegexOptions.CultureInvariant);

    private static bool RunMarkerFile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "KFTCTaxCAP_crash_report_test_" + Guid.NewGuid().ToString("N"));
        var failures = new List<string>();
        try
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, AbnormalExitMarkerFile.FileName);
            var file = new AbnormalExitMarkerFile(path);

            // (a) 파일 없음 → null, 삭제도 성공
            Check(failures, "파일 없음 읽기 → null", file.ReadPrevious() is null);
            Check(failures, "파일 없음 삭제 → 성공", file.Clear());

            // (b) 읽기 → 쓰기 순서: 이전 내용이 메모리에 보존되고 파일은 새 내용
            File.WriteAllText(path, "pid=1111;start=2026-12-01T08:30:15;ver=1.0.0;state=run");
            AbnormalExitMarker? previous = file.ReadPrevious();
            DateTime now = new(2026, 12, 4, 10, 20, 30, 999, DateTimeKind.Local);
            bool written = file.WriteCurrent(2222, now, "1.0.1-test");
            string afterWrite = File.ReadAllText(path);
            Check(failures, "이전 표시 파일 읽기", previous is { IsMalformed: false, ProcessId: 1111, Version: "1.0.0", State: AbnormalExitMarkerState.Run }
                                               && previous.StartLocal == new DateTime(2026, 12, 1, 8, 30, 15));
            Check(failures, "새로 쓰기 성공", written);
            Check(failures, "새 내용 형식", MarkerLine.IsMatch(afterWrite));
            Check(failures, "새 내용 값(초 단위 절사)", afterWrite == "pid=2222;start=2026-12-04T10:20:30;ver=1.0.1-test;state=run");
            Check(failures, "쓴 뒤에도 이전 값 보존", previous is { ProcessId: 1111 });
            Check(failures, "임시 파일 남지 않음", !File.Exists(path + ".tmp"));

            AbnormalExitMarker? reread = file.ReadPrevious();
            Check(failures, "새 내용 다시 읽기", reread is { IsMalformed: false, ProcessId: 2222, State: AbnormalExitMarkerState.Run }
                                             && reread.StartLocal == new DateTime(2026, 12, 4, 10, 20, 30));

            // (c) 세션 종료 표시 — 상태만 바뀐다
            bool marked = file.MarkSessionEnding();
            string afterMark = File.ReadAllText(path);
            Check(failures, "세션 종료 표시 성공", marked);
            Check(failures, "세션 종료 표시 내용", afterMark == "pid=2222;start=2026-12-04T10:20:30;ver=1.0.1-test;state=session-ending");
            Check(failures, "세션 종료 상태 읽기", file.ReadPrevious() is { State: AbnormalExitMarkerState.SessionEnding, ProcessId: 2222 });

            // (c') 다른 인스턴스(쓰지 않은 쪽)의 세션 종료 표시 — 파일 내용을 읽어 상태만 바꾼다
            File.WriteAllText(path, "pid=3333;start=2026-12-02T01:02:03;ver=x;state=run");
            Check(failures, "쓰지 않은 인스턴스의 세션 종료 표시", new AbnormalExitMarkerFile(path).MarkSessionEnding()
                                                         && File.ReadAllText(path) == "pid=3333;start=2026-12-02T01:02:03;ver=x;state=session-ending");

            // (d) 삭제
            Check(failures, "삭제 성공", file.Clear());
            Check(failures, "삭제 후 파일 없음", !File.Exists(path));
            Check(failures, "삭제 후 읽기 → null", file.ReadPrevious() is null);
            Check(failures, "두 번 삭제 → 성공", file.Clear());

            // (e) 깨진 파일 — 예외 없이 형식 오류, 판정은 원인 기록 없음
            foreach (string broken in new[] { "", "garbage\0\0\u00ff", "pid=abc;start=2026-12-04T10:20:30", "pid=12;start=어제", "start=2026-12-04T10:20:30;state=run" })
            {
                File.WriteAllText(path, broken);
                AbnormalExitMarker? m = file.ReadPrevious();
                Check(failures, $"깨진 파일 읽기 \"{Printable(broken)}\" → 형식 오류", m is { IsMalformed: true });
                if (m is not null)
                {
                    AbnormalExitVerdict v = AbnormalExitJudge.Judge(m, new EmptyEventSource(), new EmptyDumpFolder());
                    Check(failures, $"깨진 파일 판정 \"{Printable(broken)}\" → Unknown + 형식 오류",
                        v.Kind == AbnormalExitVerdictKind.Unknown && v.Detail.Contains("형식 오류"));
                }
            }

            // (f) 쓰기 실패(디렉터리 자리에 파일이 있음) — 예외 없이 false
            string blocker = Path.Combine(dir, "blocker");
            File.WriteAllText(blocker, "x");
            var unwritable = new AbnormalExitMarkerFile(Path.Combine(blocker, AbnormalExitMarkerFile.FileName));
            Check(failures, "쓰기 실패 → false(예외 없음)", !unwritable.WriteCurrent(1, DateTime.Now, "v"));
            Check(failures, "쓰기 실패 경로 읽기 → null(예외 없음)", unwritable.ReadPrevious() is null);

            // (g) 실제 경로 기본값
            Check(failures, "기본 경로", AbnormalExitMarkerFile.DefaultPath == @"C:\KFTC_PosAgent\KFTCTaxLog\KFTCTaxCAP.running");
        }
        catch (Exception ex)
        {
            failures.Add($"예외 {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch (Exception)
            {
                // 임시 폴더 정리 실패는 결과에 영향 없음
            }
        }

        if (failures.Count == 0)
        {
            FileLogger.Info(LogCategory.App, $"{Tag} ⑧ 표시 파일 통과");
            return true;
        }

        FileLogger.Error(LogCategory.App, $"{Tag} ⑧ 표시 파일 실패 — {string.Join(" / ", failures)}");
        return false;
    }

    private static void Check(List<string> failures, string name, bool ok)
    {
        if (!ok)
            failures.Add(name);
    }

    private static string Printable(string s) =>
        new(s.Select(c => char.IsControl(c) ? '?' : c).ToArray());

    private sealed class EmptyEventSource : IAbnormalExitEventSource
    {
        public IReadOnlyList<string> QueryApplication(DateTime sinceLocal) => Array.Empty<string>();

        public IReadOnlyList<string> QuerySystem(DateTime sinceLocal) => Array.Empty<string>();
    }

    private sealed class EmptyDumpFolder : IAbnormalExitDumpFolder
    {
        public string FolderPath => DirectoryAbnormalExitDumpFolder.DefaultFolderPath;

        public IReadOnlyList<AbnormalExitDumpFile> ListFiles() => Array.Empty<AbnormalExitDumpFile>();
    }
}
