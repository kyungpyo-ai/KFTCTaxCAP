using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// 비정상 종료 판정에 쓰는 Windows 이벤트 원본. 결과는 <c>EventRecord.ToXml()</c> 원문 목록이다.
/// 조회에 실패하면 예외를 던진다(판정이 잡아 "조회 실패"로 처리한다). <paramref name="sinceLocal"/>은 원본이 질의를 좁히는 데 써도 되지만,
/// <b>판정은 원본의 시각 필터를 믿지 않고 스스로 다시 거른다</b>.
/// </summary>
internal interface IAbnormalExitEventSource
{
    /// <summary>Application 로그 이벤트들.</summary>
    IReadOnlyList<string> QueryApplication(DateTime sinceLocal);

    /// <summary>System 로그 이벤트들.</summary>
    IReadOnlyList<string> QuerySystem(DateTime sinceLocal);
}

/// <summary>WER 덤프 폴더(PRD §7.3). 목록 조회 실패는 예외로 알린다(판정이 잡는다).</summary>
internal interface IAbnormalExitDumpFolder
{
    /// <summary>폴더 경로(세부의 덤프 경로를 만드는 데 쓴다).</summary>
    string FolderPath { get; }

    /// <summary>폴더 안 파일들 — 이름(경로 제외)과 만든 시각(로컬).</summary>
    IReadOnlyList<AbnormalExitDumpFile> ListFiles();
}

/// <summary>덤프 폴더 파일 한 개.</summary>
internal sealed class AbnormalExitDumpFile
{
    public AbnormalExitDumpFile(string fileName, DateTime createdLocal)
    {
        FileName = fileName;
        CreatedLocal = createdLocal;
    }

    public string FileName { get; }

    public DateTime CreatedLocal { get; }
}

/// <summary>실제 덤프 폴더(<c>C:\KFTC_PosAgent\KFTCTaxLog\Dump</c>). 폴더가 없으면 빈 목록.</summary>
internal sealed class DirectoryAbnormalExitDumpFolder : IAbnormalExitDumpFolder
{
    /// <summary>WER LocalDumps <c>DumpFolder</c>(PRD §7.3.1, 설치 스크립트와 같은 값).</summary>
    public static readonly string DefaultFolderPath = Path.Combine(LogPaths.LogDirectory, "Dump");

    public DirectoryAbnormalExitDumpFolder(string? folderPath = null)
    {
        FolderPath = folderPath ?? DefaultFolderPath;
    }

    public string FolderPath { get; }

    public IReadOnlyList<AbnormalExitDumpFile> ListFiles()
    {
        if (!Directory.Exists(FolderPath))
            return Array.Empty<AbnormalExitDumpFile>();

        return new DirectoryInfo(FolderPath)
            .GetFiles()
            .Select(f => new AbnormalExitDumpFile(f.Name, f.CreationTime))
            .ToList();
    }
}

/// <summary>판정 종류(PRD §7.4.2 표 순서). 이름은 자가검사 계약 <see cref="CrashReportFixture.ExpectedVerdict"/> 값과 같다.</summary>
internal enum AbnormalExitVerdictKind
{
    /// <summary>충돌 — Application 1000/1026/1025/1001 중 이 앱 항목이 있음.</summary>
    Crash,

    /// <summary>시스템 비정상 종료 — System Kernel-Power 41 / EventLog 6008.</summary>
    SystemFailure,

    /// <summary>Windows 종료·로그오프 중 종료 — 표시 파일 상태 <c>session-ending</c>.</summary>
    SessionEnding,

    /// <summary>원인 기록 없음 — 강제 종료·WER 꺼짐 가능성(조회 실패·표시 파일 형식 오류 포함).</summary>
    Unknown,
}

/// <summary>판정 결과 — 종류와 세부(이벤트 원래 값을 가공하지 않고 담은 문자열).</summary>
internal sealed class AbnormalExitVerdict
{
    public AbnormalExitVerdict(AbnormalExitVerdictKind kind, string detail, bool eventQueryFailed, string? dumpPath)
    {
        Kind = kind;
        Detail = detail;
        EventQueryFailed = eventQueryFailed;
        DumpPath = dumpPath;
    }

    public AbnormalExitVerdictKind Kind { get; }

    /// <summary>세부. 죽은 모듈·버전, 예외 코드, 오프셋, .NET 1026·1025 원문(앞 <see cref="AbnormalExitJudge.DotNetTextLimit"/>자), 덤프 경로 등을 원래 값 그대로 담는다.</summary>
    public string Detail { get; }

    /// <summary>Application 또는 System 조회가 예외로 실패했으면 <see langword="true"/>.</summary>
    public bool EventQueryFailed { get; }

    /// <summary>기동 시각 이후 만든 이 앱 덤프 중 가장 최근 것의 전체 경로(없으면 <see langword="null"/>).</summary>
    public string? DumpPath { get; }

    /// <summary>판정 종류의 한국어 이름(PRD §7.4.2 표).</summary>
    public string KindLabel => Kind switch
    {
        AbnormalExitVerdictKind.Crash => "충돌",
        AbnormalExitVerdictKind.SystemFailure => "시스템 비정상 종료",
        AbnormalExitVerdictKind.SessionEnding => "Windows 종료·로그오프 중 종료",
        _ => "원인 기록 없음 — 강제 종료·WER 꺼짐 가능성",
    };

    /// <summary>앱 로그 한 줄용 메시지(P59-2가 <c>S13</c> 코드로 남긴다). 이전 실행 정보 + 판정 + 세부.</summary>
    public string ToLogMessage(AbnormalExitMarker previous) =>
        $"[비정상 종료 감지] 이전 실행 비정상 종료 — 판정: {KindLabel} | {previous} | {Detail}";
}

/// <summary>
/// Phase 59 P59-1(docs/operations/development_plan.md, PRD §7.4.2) — 이전 실행이 남긴 표시 파일 + Windows 이벤트 + 덤프 폴더로
/// 비정상 종료 사유를 판정한다. WPF에 의존하지 않고, <b>어떤 입력에도 예외를 밖으로 던지지 않는다</b>.
///
/// 우선순위: 충돌 &gt; 시스템 비정상 종료 &gt; Windows 종료·로그오프 중 종료 &gt; 원인 기록 없음.
/// - 시각: 이벤트 <c>TimeCreated</c>(UTC)를 로컬로 바꿔 표시 파일 기동 시각(로컬, 초 단위)과 <c>&gt;=</c>로 비교한다(같은 초 포함).
/// - 1000은 <c>AppName</c>이 <c>KFTCTaxCAP.exe</c>(대소문자 무시)이고, <c>ProcessId</c>(16진 <c>0x…</c>)를 읽을 수 있으면 이전 pid와 같아야 한다.
/// - 1001은 <c>P1</c>이 <c>KFTCTaxCAP.exe</c>. 이벤트에 pid가 없어 <c>ReportId</c>로 1000과 짝짓거나 첨부 덤프 이름(<c>KFTCTaxCAP.exe.&lt;pid&gt;.dmp</c>)으로
///   pid를 확인한다. 둘 중 하나로 이번 실행과 연결된 것만 쓴다(연결 없는 1001은 WER의 지난 보고 재기록일 수 있어 버린다 — CP1 L-4). 덤프 폴더도 이름의 pid가 같은 것만.
/// - 1026·1025(FailFast)는 첫 줄의 프로세스 이름 + 기록자 pid(<c>Execution/@ProcessID</c> — 죽어 가는 프로세스 자신)가 있으면 이전 pid와 같아야 한다.
/// - 조회가 실패한 쪽이 있으면, 그보다 높은 우선순위를 배제할 수 없으므로 충돌을 찾은 경우가 아니면 "원인 기록 없음 + 조회 실패"로 한다(PRD §7.4.2).
/// - 표시 파일이 깨졌으면 기동 시각을 몰라 이벤트를 거를 수 없으므로 "원인 기록 없음 + 형식 오류"로 한다.
/// </summary>
internal static class AbnormalExitJudge
{
    /// <summary>판정 대상 실행 파일 이름.</summary>
    public const string ProcessName = "KFTCTaxCAP.exe";

    /// <summary>.NET Runtime 1026·1025 원문을 세부에 담는 최대 길이(문자 수, PRD §7.4.2 "앞 8,192자까지").</summary>
    public const int DotNetTextLimit = 8192;

    private const string QueryFailedText = "조회 실패";

    // Windows 7 형식(데이터 이름 없음)의 순서 — Application Error 1000.
    private const int Idx1000AppName = 0, Idx1000AppVersion = 1, Idx1000ModuleName = 3, Idx1000ModuleVersion = 4,
        Idx1000ExceptionCode = 6, Idx1000FaultingOffset = 7, Idx1000ProcessId = 8, Idx1000ModulePath = 11, Idx1000ReportId = 12;

    // Windows 7 형식의 순서 — Windows Error Reporting 1001.
    private const int Idx1001EventName = 2, Idx1001P1 = 5, Idx1001AttachedFiles = 15, Idx1001ReportId = 19;

    /// <summary>
    /// 판정한다. <paramref name="previous"/>는 <see cref="AbnormalExitMarkerFile.ReadPrevious"/>가 돌려준 값(표시 파일이 남아 있을 때만 판정한다).
    /// </summary>
    public static AbnormalExitVerdict Judge(AbnormalExitMarker previous, IAbnormalExitEventSource events, IAbnormalExitDumpFolder dumps)
    {
        try
        {
            return JudgeCore(previous, events, dumps);
        }
        catch (Exception ex)
        {
            return new AbnormalExitVerdict(AbnormalExitVerdictKind.Unknown, $"판정 중 예외 — {ex.GetType().Name}: {ex.Message}", eventQueryFailed: false, dumpPath: null);
        }
    }

    private static AbnormalExitVerdict JudgeCore(AbnormalExitMarker previous, IAbnormalExitEventSource events, IAbnormalExitDumpFolder dumps)
    {
        if (previous.IsMalformed)
        {
            return new AbnormalExitVerdict(AbnormalExitVerdictKind.Unknown,
                $"표시 파일 형식 오류({previous.MalformedReason}) — 기동 시각을 몰라 이벤트·덤프를 확인하지 않음, 원문=\"{previous.Raw.Trim()}\"",
                eventQueryFailed: false, dumpPath: null);
        }

        DateTime since = previous.StartLocal;
        var notes = new List<string>();

        // 1) Application
        bool appFailed = false;
        List<WindowsEventEntry> appEvents = new();
        try
        {
            appEvents = ParseAll(events.QueryApplication(since), since, notes, "Application");
        }
        catch (Exception ex)
        {
            appFailed = true;
            notes.Add($"Application 로그 {QueryFailedText} — {ex.GetType().Name}: {ex.Message}");
        }

        // 2) System
        bool sysFailed = false;
        List<WindowsEventEntry> sysEvents = new();
        try
        {
            sysEvents = ParseAll(events.QuerySystem(since), since, notes, "System");
        }
        catch (Exception ex)
        {
            sysFailed = true;
            notes.Add($"System 로그 {QueryFailedText} — {ex.GetType().Name}: {ex.Message}");
        }

        // 3) 덤프 폴더
        string? dumpPath = FindDump(dumps, since, previous.ProcessId, notes);

        var crashParts = new List<string>();
        bool crash = FindCrash(appEvents, previous.ProcessId, crashParts);

        var systemParts = new List<string>();
        bool systemFailure = FindSystemFailure(sysEvents, systemParts);

        bool queryFailed = appFailed || sysFailed;
        AbnormalExitVerdictKind kind;
        var detail = new List<string>();

        if (crash)
        {
            kind = AbnormalExitVerdictKind.Crash;
            detail.AddRange(crashParts);
            detail.AddRange(systemParts);
        }
        else if (queryFailed)
        {
            // 조회하지 못한 쪽에 더 높은 우선순위 근거가 있었을 수 있다 — 단정하지 않는다.
            kind = AbnormalExitVerdictKind.Unknown;
            detail.Add($"이벤트 {QueryFailedText} — 사유를 단정할 수 없음");
            detail.AddRange(systemParts);
            if (previous.State == AbnormalExitMarkerState.SessionEnding)
                detail.Add("표시 파일 상태 session-ending");
        }
        else if (systemFailure)
        {
            kind = AbnormalExitVerdictKind.SystemFailure;
            detail.AddRange(systemParts);
        }
        else if (previous.State == AbnormalExitMarkerState.SessionEnding)
        {
            kind = AbnormalExitVerdictKind.SessionEnding;
            detail.Add("표시 파일 상태 session-ending — Windows 종료·로그오프 중 종료");
        }
        else
        {
            kind = AbnormalExitVerdictKind.Unknown;
            detail.Add("기동 시각 이후 충돌·시스템 종료 이벤트 없음 — 강제 종료·WER 꺼짐 가능성");
        }

        if (dumpPath is not null)
            detail.Add($"덤프 파일 {dumpPath}");
        else if (kind == AbnormalExitVerdictKind.Crash)
            detail.Add("덤프 파일 없음");

        detail.AddRange(notes);
        return new AbnormalExitVerdict(kind, string.Join(" | ", detail), queryFailed, dumpPath);
    }

    private static List<WindowsEventEntry> ParseAll(IReadOnlyList<string>? xmls, DateTime since, List<string> notes, string logName)
    {
        var result = new List<WindowsEventEntry>();
        if (xmls is null)
            return result;

        int unreadable = 0;
        foreach (string xml in xmls)
        {
            if (!WindowsEventEntry.TryParse(xml, out WindowsEventEntry? entry) || entry is null)
            {
                unreadable++;
                continue;
            }

            // 원본의 시각 필터를 믿지 않는다 — 시각을 모르는 항목도 기동 이후라고 볼 근거가 없으니 버린다.
            if (entry.TimeCreatedLocal is DateTime t && t >= since)
                result.Add(entry);
        }

        if (unreadable > 0)
            notes.Add($"{logName} 로그 이벤트 {unreadable.ToString(CultureInfo.InvariantCulture)}건 읽기 실패(형식 오류)");

        return result.OrderBy(e => e.TimeCreatedLocal).ToList();
    }

    // ------------------------------------------------------------------ 충돌

    private static bool FindCrash(List<WindowsEventEntry> appEvents, int previousPid, List<string> parts)
    {
        // Application Error 1000
        var candidates1000 = appEvents
            .Where(e => e.EventId == 1000 && IsProvider(e, "Application Error")
                        && IsProcessName(e.GetValue("AppName", Idx1000AppName)))
            .ToList();

        var rejectedReportIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var accepted1000 = new List<WindowsEventEntry>();
        foreach (WindowsEventEntry e in candidates1000)
        {
            int? pid = ParseHexPid(e.GetValue("ProcessId", Idx1000ProcessId));
            string? reportId = ReportIdOf1000(e);
            if (pid is int p && p != previousPid)
            {
                if (!string.IsNullOrWhiteSpace(reportId))
                    rejectedReportIds.Add(reportId!.Trim());
                continue;
            }

            accepted1000.Add(e);
        }

        // pid가 맞는 것을 우선, 같으면 마지막 것.
        WindowsEventEntry? chosen1000 = accepted1000
            .OrderBy(e => ParseHexPid(e.GetValue("ProcessId", Idx1000ProcessId)) == previousPid ? 1 : 0)
            .ThenBy(e => e.TimeCreatedLocal)
            .LastOrDefault();

        // .NET Runtime 1026(처리되지 않은 예외) / 1025(Environment.FailFast — P59-3 실측) — 형식이 같다(이름 없는 Data 1개, 첫 줄 앱 이름).
        WindowsEventEntry? chosen1026 = ChooseDotNetEvent(appEvents, 1026, previousPid);
        WindowsEventEntry? chosen1025 = ChooseDotNetEvent(appEvents, 1025, previousPid);

        // Windows Error Reporting 1001
        string? chosenReportId = chosen1000 is null ? null : ReportIdOf1000(chosen1000)?.Trim();
        var accepted1001 = new List<(WindowsEventEntry Entry, bool PidConfirmed)>();
        foreach (WindowsEventEntry e in appEvents.Where(x => x.EventId == 1001 && IsProvider(x, "Windows Error Reporting")))
        {
            if (!IsProcessName(e.GetValue("P1", Idx1001P1)))
                continue;

            string? reportId = e.GetValue("ReportId", Idx1001ReportId)?.Trim();
            if (!string.IsNullOrEmpty(reportId) && rejectedReportIds.Contains(reportId!))
                continue;

            bool linked = !string.IsNullOrEmpty(reportId) && chosenReportId is not null
                          && string.Equals(reportId, chosenReportId, StringComparison.OrdinalIgnoreCase);

            int? dumpPid = PidFromAttachedDump(e.GetValue("AttachedFiles", Idx1001AttachedFiles));
            if (dumpPid is int dp && dp != previousPid)
                continue;

            // CP1 L-4: WER는 대기 중이던 지난 보고를 나중에 다시 기록할 수 있다 — 이번 실행과 연결(첨부 덤프 pid 일치 또는 선택된 1000과
            // ReportId 일치)이 확인되지 않은 1001은 앱 이름이 같아도 충돌 근거로 쓰지 않는다.
            if (!linked && dumpPid != previousPid)
                continue;

            accepted1001.Add((e, true));
        }

        WindowsEventEntry? chosen1001 = accepted1001
            .OrderBy(x => x.Entry.TimeCreatedLocal)
            .Select(x => x.Entry)
            .LastOrDefault();

        if (chosen1000 is null && chosen1026 is null && chosen1025 is null && chosen1001 is null)
            return false;

        if (chosen1000 is not null)
            parts.Add(Describe1000(chosen1000));
        if (chosen1026 is not null)
            parts.Add(DescribeDotNet(chosen1026));
        if (chosen1025 is not null)
            parts.Add(DescribeDotNet(chosen1025));
        if (chosen1001 is not null)
            parts.Add(Describe1001(chosen1001, includeFaultValues: chosen1000 is null));

        return true;
    }

    private static string? ReportIdOf1000(WindowsEventEntry e) =>
        e.GetValue("IntegratorReportId") ?? e.GetValue("ReportId", Idx1000ReportId);

    private static string Describe1000(WindowsEventEntry e)
    {
        var sb = new StringBuilder();
        sb.Append("Application Error 1000 (").Append(TimeText(e)).Append(')');
        sb.Append(" 프로세스 ID ").Append(e.GetValue("ProcessId", Idx1000ProcessId) ?? "(없음)");
        sb.Append(", 앱 버전 ").Append(e.GetValue("AppVersion", Idx1000AppVersion) ?? "(없음)");
        sb.Append(", 죽은 모듈 ").Append(e.GetValue("ModuleName", Idx1000ModuleName) ?? "(없음)");
        sb.Append(' ').Append(e.GetValue("ModuleVersion", Idx1000ModuleVersion) ?? "(버전 없음)");
        sb.Append(", 예외 코드 ").Append(e.GetValue("ExceptionCode", Idx1000ExceptionCode) ?? "(없음)");
        sb.Append(", 오프셋 ").Append(e.GetValue("FaultingOffset", Idx1000FaultingOffset) ?? "(없음)");
        string? modulePath = e.GetValue("ModulePath", Idx1000ModulePath);
        if (!string.IsNullOrEmpty(modulePath))
            sb.Append(", 모듈 경로 ").Append(modulePath);
        return sb.ToString();
    }

    /// <summary>
    /// .NET Runtime 1025/1026 중 이 앱 것의 마지막 항목. 이 두 이벤트는 죽어 가는 프로세스가 스스로 기록해 <c>Execution/@ProcessID</c>가 그 pid다
    /// (1000·1001은 WerFault pid라 쓰지 않는다) — 값이 있고 다르면 다른 실행의 것이라 버린다. 없으면 앱 이름만으로 본다.
    /// </summary>
    private static WindowsEventEntry? ChooseDotNetEvent(List<WindowsEventEntry> appEvents, int eventId, int previousPid) =>
        appEvents
            .Where(e => e.EventId == eventId && IsProvider(e, ".NET Runtime") && IsDotNetEventForProcess(DotNetText(e))
                        && (e.LoggerProcessId is not int lp || lp == previousPid))
            .LastOrDefault();

    private static string DescribeDotNet(WindowsEventEntry e)
    {
        string text = DotNetText(e);
        string body = text.Length > DotNetTextLimit
            ? text.Substring(0, DotNetTextLimit) + $" …(이하 생략, 원문 {text.Length.ToString(CultureInfo.InvariantCulture)}자)"
            : text;
        return $".NET Runtime {e.EventId.ToString(CultureInfo.InvariantCulture)} ({TimeText(e)}) {body}";
    }

    private static string Describe1001(WindowsEventEntry e, bool includeFaultValues)
    {
        var sb = new StringBuilder();
        sb.Append("Windows Error Reporting 1001 (").Append(TimeText(e)).Append(')');
        sb.Append(" 이벤트 ").Append(e.GetValue("EventName", Idx1001EventName) ?? "(없음)");
        if (includeFaultValues)
        {
            // 1000이 없을 때만 — APPCRASH의 P4 모듈, P5 버전, P7 예외 코드, P8 오프셋(원래 값 그대로).
            sb.Append(", P4 ").Append(e.GetValue("P4", Idx1001P1 + 3) ?? string.Empty);
            sb.Append(", P5 ").Append(e.GetValue("P5", Idx1001P1 + 4) ?? string.Empty);
            sb.Append(", P7 ").Append(e.GetValue("P7", Idx1001P1 + 6) ?? string.Empty);
            sb.Append(", P8 ").Append(e.GetValue("P8", Idx1001P1 + 7) ?? string.Empty);
        }

        List<string> dumpFiles = AttachedDumpPaths(e.GetValue("AttachedFiles", Idx1001AttachedFiles));
        if (dumpFiles.Count > 0)
            sb.Append(", 첨부 덤프 ").Append(string.Join(", ", dumpFiles));
        return sb.ToString();
    }

    private static string DotNetText(WindowsEventEntry e) =>
        string.Join("\n", e.Data.Select(d => d.Value));

    /// <summary>1026·1025 첫 줄 "응용 프로그램: KFTCTaxCAP.exe"(언어마다 앞 말이 다르다)의 <c>:</c> 뒤 값이 이 앱인지.</summary>
    private static bool IsDotNetEventForProcess(string text)
    {
        string firstLine = text.TrimStart('\r', '\n', ' ', '\t');
        int nl = firstLine.IndexOfAny(new[] { '\r', '\n' });
        if (nl >= 0)
            firstLine = firstLine.Substring(0, nl);

        int colon = firstLine.IndexOf(':');
        if (colon >= 0)
            return IsProcessName(firstLine.Substring(colon + 1));

        return firstLine.IndexOf(ProcessName, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool IsProcessName(string? value) =>
        value is not null && string.Equals(value.Trim(), ProcessName, StringComparison.OrdinalIgnoreCase);

    private static bool IsProvider(WindowsEventEntry e, string name) =>
        string.Equals(e.ProviderName, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>1000의 <c>ProcessId</c>(<c>0x12fb8</c> 형식, 접두어 없이 16진만 와도 받는다).</summary>
    private static int? ParseHexPid(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        string s = text!.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            s = s.Substring(2);

        return int.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int pid) ? pid : null;
    }

    private static List<string> AttachedDumpPaths(string? attachedFiles)
    {
        if (string.IsNullOrEmpty(attachedFiles))
            return new List<string>();

        return attachedFiles!
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>첨부 파일 중 WER LocalDumps 이름(<c>KFTCTaxCAP.exe.&lt;10진 pid&gt;.dmp</c>)이 있으면 그 pid.</summary>
    private static int? PidFromAttachedDump(string? attachedFiles)
    {
        foreach (string path in AttachedDumpPaths(attachedFiles))
        {
            if (TryParseDumpPid(Path.GetFileName(path), out int pid))
                return pid;
        }

        return null;
    }

    private static bool TryParseDumpPid(string fileName, out int pid)
    {
        pid = 0;
        string prefix = ProcessName + ".";
        if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !fileName.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string middle = fileName.Substring(prefix.Length, fileName.Length - prefix.Length - ".dmp".Length);
        return int.TryParse(middle, NumberStyles.None, CultureInfo.InvariantCulture, out pid);
    }

    // ------------------------------------------------------------------ 시스템 비정상 종료

    private static bool FindSystemFailure(List<WindowsEventEntry> sysEvents, List<string> parts)
    {
        var hits = sysEvents
            .Where(e => (e.EventId == 41 && e.ProviderName.EndsWith("Kernel-Power", StringComparison.OrdinalIgnoreCase))
                        || (e.EventId == 6008 && IsProvider(e, "EventLog")))
            .ToList();

        foreach (WindowsEventEntry e in hits)
        {
            string data = string.Join(", ", e.Data.Select(d => d.Name is null ? d.Value : $"{d.Name}={d.Value}"));
            parts.Add($"{e.ProviderName} {e.EventId.ToString(CultureInfo.InvariantCulture)} ({TimeText(e)})" + (data.Length > 0 ? " " + data : string.Empty));
        }

        return hits.Count > 0;
    }

    // ------------------------------------------------------------------ 덤프 폴더

    /// <summary>기동 시각 이후 만든 <c>KFTCTaxCAP.exe.&lt;pid&gt;.dmp</c> 중 이름의 pid가 이전 실행 pid와 같은 것의 가장 최근 것(CP1 L-2 —
    /// 이름에서 pid를 못 읽는 파일·다른 pid는 버린다. 같은 시각대에 뜬 다른 실행의 덤프를 붙이지 않게).</summary>
    private static string? FindDump(IAbnormalExitDumpFolder dumps, DateTime since, int previousPid, List<string> notes)
    {
        try
        {
            AbnormalExitDumpFile? latest = (dumps.ListFiles() ?? Array.Empty<AbnormalExitDumpFile>())
                .Where(f => TryParseDumpPid(f.FileName, out int pid) && pid == previousPid
                            && f.CreatedLocal >= since)
                .OrderBy(f => f.CreatedLocal)
                .LastOrDefault();

            return latest is null ? null : Path.Combine(dumps.FolderPath, latest.FileName);
        }
        catch (Exception ex)
        {
            notes.Add($"덤프 폴더 조회 실패 — {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static string TimeText(WindowsEventEntry e) =>
        e.TimeCreatedLocal is DateTime t ? t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "시각 없음";
}

/// <summary>
/// Phase 59 P59-2(PRD §7.4.2) — 판정 결과를 앱 로그에 남긴다. 판정 줄은 네 판정 모두 <c>S13</c>
/// (충돌·원인 기록 없음 <c>ERROR</c>, 시스템 비정상 종료 <c>WARN</c>, 세션 종료 중 <c>INFO</c>)이고,
/// <b>충돌·원인 기록 없음만</b> 이어서 <see cref="FaultAlertJudge.OnCodeObserved"/>로 <c>ALERT</c> 줄을 더한다(fault_alert_catalog.md §2.2 비고).
/// 정전·로그오프까지 장애로 올리지 않기 위해서다. 예외를 던지지 않는다.
/// </summary>
internal static class AbnormalExitReporter
{
    /// <summary>판정 줄(+ 해당 판정이면 <c>ALERT</c> 줄)을 남긴다.</summary>
    public static void Report(AbnormalExitMarker previous, AbnormalExitVerdict verdict)
    {
        try
        {
            string message = verdict.ToLogMessage(previous);
            string code = InternalFaultCodes.AbnormalExit;
            switch (verdict.Kind)
            {
                case AbnormalExitVerdictKind.SystemFailure:
                    FileLogger.Warn(LogCategory.App, message, code, null);
                    break;
                case AbnormalExitVerdictKind.SessionEnding:
                    FileLogger.Info(LogCategory.App, message, code, null);
                    break;
                default: // Crash, Unknown
                    FileLogger.Error(LogCategory.App, message, code, null);
                    break;
            }

            if (verdict.Kind is AbnormalExitVerdictKind.Crash or AbnormalExitVerdictKind.Unknown)
            {
                try
                {
                    FaultAlertJudge.OnCodeObserved(code, LogCategory.App, null);
                }
                catch
                {
                    // 판정기 자체가 던지지 않게 돼 있지만 기존 호출부 관례대로 이중 방어한다.
                }
            }
        }
        catch
        {
            // 로그 실패가 앱 동작에 영향을 주면 안 된다.
        }
    }

    /// <summary>
    /// 이전 표시 파일로 판정해 남긴다(백그라운드에서 부른다 — 이벤트 로그 질의가 있어 기동 경로에서 동기로 돌리지 않는다).
    /// </summary>
    public static void JudgeAndReport(AbnormalExitMarker previous)
    {
        try
        {
            AbnormalExitVerdict verdict = AbnormalExitJudge.Judge(previous, new WindowsAbnormalExitEventSource(), new DirectoryAbnormalExitDumpFolder());
            Report(previous, verdict);
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.App, $"[비정상 종료 감지] 판정 중 예외(무시) — {ex.GetType().Name}: {ex.Message}");
        }
    }
}
