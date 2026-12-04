using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 59 P59-2(docs/operations/development_plan.md, PRD §7.4.2) — 실제 Windows 이벤트 로그 원본.
/// <see cref="EventLogReader"/>로 공급자·ID·시각(<c>TimeCreated[@SystemTime&gt;='…Z']</c>, UTC)을 좁힌 XPath 질의를 로그마다 1회 하고,
/// 결과를 <see cref="EventRecord.ToXml"/> 원문으로 돌려준다(자가검사와 같은 <see cref="WindowsEventEntry"/> 파서를 타게).
///
/// - 최신 것부터 최대 <see cref="MaxEvents"/>건 — 이전 실행이 죽은 시점은 그 실행의 끝이라, 기동 시각부터 오래 떠 있었다면
///   그 사이 다른 프로그램의 1000/1001이 쌓여 있을 수 있다. 최신 쪽에서 세면 "죽은 뒤 ~ 지금 기동" 사이만 지나면 닿는다.
/// - 조회 실패(로그 서비스 꺼짐 등)는 예외로 그대로 던진다 — 판정(<see cref="AbnormalExitJudge"/>)이 잡아 "조회 실패"로 처리한다.
/// - .NET Framework 4.8(System.Core)·Windows 7 지원. 앱은 관리자 권한으로 실행된다(<c>app.manifest</c>).
/// </summary>
internal sealed class WindowsAbnormalExitEventSource : IAbnormalExitEventSource
{
    /// <summary>로그 하나당 결과 상한. 2026-12-04 V1: 50 → 500 — 이 PC는 30일 사이 다른 앱의 WER 1001만 49건이라 50이면 바로 닿는다.
    /// 질의는 비정상 종료가 감지된 기동에서만 백그라운드로 1회라 500건이어도 비용이 작다.</summary>
    public const int MaxEvents = 500;

    private const string ApplicationFilter =
        "Provider[@Name='Application Error' or @Name='.NET Runtime' or @Name='Windows Error Reporting'] and (EventID=1000 or EventID=1026 or EventID=1025 or EventID=1001)";

    private const string SystemFilter =
        "Provider[@Name='Microsoft-Windows-Kernel-Power' or @Name='EventLog'] and (EventID=41 or EventID=6008)";

    public IReadOnlyList<string> QueryApplication(DateTime sinceLocal) => Query("Application", ApplicationFilter, sinceLocal);

    public IReadOnlyList<string> QuerySystem(DateTime sinceLocal) => Query("System", SystemFilter, sinceLocal);

    /// <summary>질의 문자열(로그·시험에서 확인용).</summary>
    internal static string BuildXPath(string filter, DateTime sinceLocal) =>
        $"*[System[{filter} and TimeCreated[@SystemTime>='{ToUtcText(sinceLocal)}']]]";

    /// <summary>로컬 시각 → 이벤트 로그 SystemTime 비교용 UTC 문자열(<c>yyyy-MM-ddTHH:mm:ss.fffZ</c>).</summary>
    internal static string ToUtcText(DateTime sinceLocal)
    {
        DateTime local = sinceLocal.Kind == DateTimeKind.Utc ? sinceLocal.ToLocalTime() : DateTime.SpecifyKind(sinceLocal, DateTimeKind.Local);
        return local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<string> Query(string logName, string filter, DateTime sinceLocal)
    {
        var query = new EventLogQuery(logName, PathType.LogName, BuildXPath(filter, sinceLocal))
        {
            ReverseDirection = true,
        };

        var result = new List<string>();
        using var reader = new EventLogReader(query);
        while (result.Count < MaxEvents)
        {
            using EventRecord? record = reader.ReadEvent();
            if (record is null)
                break;

            result.Add(record.ToXml());
        }

        return result;
    }
}
