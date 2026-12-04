using System;
using System.Collections.Generic;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 59 P59-1(docs/operations/development_plan.md) — 비정상 종료 판정 자가검사(<c>--crash-report-test self</c>)의
/// 시험 입력 한 건. <b>판정 구현과 시험 데이터를 서로 다른 에이전트가 만든다(S2)</b> — 이 형식이 둘 사이의 유일한 계약이다.
/// 데이터는 <see cref="CrashReportFixtures"/>, 판정은 <c>AbnormalExitMonitor</c>(가칭)가 맡는다.
/// </summary>
internal sealed class CrashReportFixture
{
    public CrashReportFixture(
        string name,
        string? previousMarker,
        IReadOnlyList<string> applicationEventXml,
        IReadOnlyList<string> systemEventXml,
        IReadOnlyList<CrashReportFixtureDump> dumpFiles,
        bool eventQueryThrows,
        string expectedVerdict,
        IReadOnlyList<string> expectedDetailContains)
    {
        Name = name;
        PreviousMarker = previousMarker;
        ApplicationEventXml = applicationEventXml;
        SystemEventXml = systemEventXml;
        DumpFiles = dumpFiles;
        EventQueryThrows = eventQueryThrows;
        ExpectedVerdict = expectedVerdict;
        ExpectedDetailContains = expectedDetailContains;
    }

    /// <summary>시험 이름(로그에 그대로 나온다).</summary>
    public string Name { get; }

    /// <summary>
    /// 이전 실행이 남긴 표시 파일 내용 한 줄(PRD §7.4.1 형식
    /// <c>pid=&lt;10진&gt;;start=&lt;로컬 yyyy-MM-ddTHH:mm:ss&gt;;ver=&lt;버전&gt;;state=run|session-ending</c>).
    /// 일부러 깨진 형식을 넣을 수도 있다.
    /// </summary>
    public string? PreviousMarker { get; }

    /// <summary>
    /// Application 로그에서 돌아왔을 이벤트들 — <see cref="System.Diagnostics.Eventing.Reader.EventRecord.ToXml"/>가
    /// 돌려주는 것과 같은 XML 원문. <b>시각 필터를 거치지 않은 상태</b>로 준다(판정이 스스로 기동 시각 이전 항목을 걸러야 한다).
    /// </summary>
    public IReadOnlyList<string> ApplicationEventXml { get; }

    /// <summary>System 로그에서 돌아왔을 이벤트들(같은 형식, 시각 필터 없음).</summary>
    public IReadOnlyList<string> SystemEventXml { get; }

    /// <summary>덤프 폴더에 있는 파일들.</summary>
    public IReadOnlyList<CrashReportFixtureDump> DumpFiles { get; }

    /// <summary>true면 이벤트 로그 조회가 예외를 던지는 상황(로그 서비스 꺼짐 등).</summary>
    public bool EventQueryThrows { get; }

    /// <summary>기대 판정: <c>"Crash"</c> / <c>"SystemFailure"</c> / <c>"SessionEnding"</c> / <c>"Unknown"</c>(PRD §7.4.2 표 순서).</summary>
    public string ExpectedVerdict { get; }

    /// <summary>
    /// 판정 세부 문자열에 들어 있어야 할 값들 — 이벤트 데이터에 나타나는 <b>원래 값 그대로</b>(예: 모듈 이름 <c>ReaderSerial.dll</c>,
    /// 예외 코드 <c>c0000005</c>, 덤프 파일 이름). 판정 구현은 이 값들을 가공하지 않은 문자열로 세부에 포함해야 한다.
    /// </summary>
    public IReadOnlyList<string> ExpectedDetailContains { get; }
}

/// <summary>시험용 덤프 폴더 항목 — 파일 이름과 만든 시각(로컬).</summary>
internal sealed class CrashReportFixtureDump
{
    public CrashReportFixtureDump(string fileName, DateTime createdLocal)
    {
        FileName = fileName;
        CreatedLocal = createdLocal;
    }

    public string FileName { get; }

    public DateTime CreatedLocal { get; }
}
