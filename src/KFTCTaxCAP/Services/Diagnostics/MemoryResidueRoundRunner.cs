using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Pos;
using KFTCTaxCAP.Services.Payment;

namespace KFTCTaxCAP.Services.Diagnostics;

// =====================================================================================================
// Phase 51 P51-3 — 거래 회차 검사 실행기(docs/operations/PRD.md §4.8.4, development_plan.md P51-3).
//
// 관측 장치(MemoryResidueObserver)의 거래 종료 알림을 받아 회차마다 ① 즉시 ② 지정 대기 뒤 ③ 강제 GC 뒤 검사를
// 백그라운드로 돌리고 판정한다. 양성 대조(동기 검사)는 알림창 데코레이터(MemoryResidueNoticePresenterProbe)가
// RunPositiveControl로 부른다. hw(대기 30초)와 self(짧은 대기)가 같은 실행기를 쓴다 — 대기 시간과 로그 태그만 다르다.
//
// <b>검사는 프로세스 전체에서 한 번에 하나만</b> 돈다(ScanGate). 두 검사가 겹치면 한쪽 작업 버퍼(메모리를 복사해 담은
// VirtualAlloc 영역)를 다른 쪽이 읽어 거짓 일치를 낸다 — 검사기는 자기 작업 버퍼만 뺀다.
//
// <b>대기 중 다음 거래</b>: 회차 종료 뒤 알림창 Show(=다음 거래 시작)가 한 번이라도 들어오면 그 회차의 남은 검사(②·③)는
// 하지 않고, 이미 끝났더라도 검사 도중 시작됐다면 그 검사는 무효로 본다. 같은 카드로 다음 거래를 하면 그 거래의 살아 있는
// 카드데이터가 앞 회차 패턴과 똑같이 잡혀 "잔존"과 구분할 수 없기 때문이다. 회차 판정은 "무효(대기 중 다음 거래 시작)".
// 묶음 자체는 관측 장치가 거래 번호로 나누므로 섞이지 않는다 — 판정은 그 회차 번호의 패턴만 센다.
//
// 로그에는 패턴 종류·인코딩·건수·영역 정보·소요 시간만 남긴다(카드데이터 내용 없음).
// =====================================================================================================

/// <summary>회차 판정.</summary>
internal enum ResidueRoundVerdict
{
    /// <summary>양성 대조 성공 + ①② 카드데이터 실패 일치(쓰기 가능 + 이미지 아닌 읽기 전용) 0건.</summary>
    Pass,

    /// <summary>양성 대조 성공 + ① 또는 ②에 카드데이터 실패 일치.</summary>
    Fail,

    /// <summary>양성 대조 실패·미실시, 검사 실패, 대기 중 다음 거래 시작 등으로 판정할 수 없음.</summary>
    Invalid,

    /// <summary>이 회차 묶음에 카드데이터 패턴이 없다(501008·카드리딩 전 종료 등) — 검사 생략.</summary>
    SkippedNoPatterns,
}

/// <summary>POS 응답코드로 가른 경로.</summary>
internal enum ResidueRoundPath
{
    /// <summary>취소(E01)·타임아웃(E02)이 아닌 응답 — VAN 승인·거절, 그 밖의 원캡 코드 포함.</summary>
    Normal,

    /// <summary>사용자 취소(E01).</summary>
    Canceled,

    /// <summary>거래 타임아웃(E02).</summary>
    Timeout,

    /// <summary>응답코드를 얻지 못함(처리 중 예외로 큐가 대체 응답을 만든 경우 등).</summary>
    Unknown,
}

/// <summary>양성 대조 1회 결과(내용 없음).</summary>
internal sealed class PositiveControlOutcome
{
    internal PositiveControlOutcome(int transactionNumber, string trigger)
    {
        TransactionNumber = transactionNumber;
        Trigger = trigger;
    }

    /// <summary>관측 장치의 거래 묶음 번호(0 = 열린 묶음 없음).</summary>
    internal int TransactionNumber { get; }

    /// <summary>검사를 부른 시점 설명(예: "PIN 입력 대기 진입(902614)").</summary>
    internal string Trigger { get; }

    /// <summary>메모리 검사를 실제로 끝까지 했는가.</summary>
    internal bool Ran { get; set; }

    /// <summary>이 묶음의 카드데이터 패턴이 인코딩은 어느 것이든(원문·UTF-16LE·HEX·HEX 공백) 하나 이상 잡혔다(PRD §4.8.4 정정판).</summary>
    internal bool Valid { get; set; }

    internal int CardDataPatternCount { get; set; }
    internal int AsciiHits { get; set; }
    internal int Utf16Hits { get; set; }
    internal int HexHits { get; set; }
    internal TimeSpan Elapsed { get; set; }
    internal long BytesRead { get; set; }

    /// <summary>무효 사유 등(내용 없음). 없으면 null.</summary>
    internal string? Note { get; set; }

    internal string ToSummary()
    {
        if (!Ran)
            return "무효(" + (Note ?? "검사 안 함") + ")";
        string counts = $"원문 {AsciiHits}·UTF-16LE {Utf16Hits}·HEX {HexHits}, {Elapsed.TotalMilliseconds:F0}ms";
        return Valid ? "성공(" + counts + ")" : "무효(카드데이터 미검출 — " + counts + ")";
    }
}

/// <summary>회차 안의 검사 1회(①·②·③) 결과(내용 없음).</summary>
internal sealed class ResidueScanStage
{
    internal ResidueScanStage(string name)
    {
        Name = name;
    }

    /// <summary>"①즉시" / "②30초 뒤" / "③강제 GC 뒤".</summary>
    internal string Name { get; }

    /// <summary>검사를 끝까지 했고 결과를 판정에 쓸 수 있다.</summary>
    internal bool Usable => Ran && Completed && InvalidReason == null;

    /// <summary>메모리 검사를 실행했는가(생략이면 false).</summary>
    internal bool Ran { get; set; }

    /// <summary>검사기가 끝까지 돌았는가(<see cref="MemoryScanResult.Completed"/>).</summary>
    internal bool Completed { get; set; }

    /// <summary>생략·무효 사유(대기 중 다음 거래 시작, 검사 실패 등). 없으면 null.</summary>
    internal string? InvalidReason { get; set; }

    /// <summary>이 회차 묶음의 카드데이터 일치.</summary>
    internal HitCounts CardData { get; set; }

    /// <summary>이 회차 묶음의 정상 보관 값 일치(판정 제외, 참고).</summary>
    internal HitCounts NormallyRetained { get; set; }

    /// <summary>이전 거래 묶음의 카드데이터 일치(판정 제외, 참고 — 거래가 쌓여도 남는지).</summary>
    internal HitCounts PreviousCardData { get; set; }

    internal TimeSpan Elapsed { get; set; }

    /// <summary>강제 GC에 걸린 시간(③만).</summary>
    internal TimeSpan GcElapsed { get; set; }

    internal long BytesRead { get; set; }

    /// <summary>2026-11-17 P51-5 전 최종 점검 — 이 검사에서 읽지 못한 덩어리 수(<see cref="MemoryScanResult.ReadFailures"/>).
    /// 0이 아니면 그 부분은 검사하지 못한 것이라 판정을 "통과"로 내지 않는다(<see cref="MemoryResidueRoundRunner.Judge"/>).</summary>
    internal int ReadFailures { get; set; }

    internal string ToSummary()
    {
        if (!Ran)
            return Name + " 생략(" + (InvalidReason ?? "사유 없음") + ")";
        if (!Completed)
            return Name + " 검사 실패(" + (InvalidReason ?? "사유 없음") + ")";
        string s = $"{Name} 카드데이터 실패 {CardData.Failing} [쓰기가능 {CardData.Writable}/기타읽기전용 {CardData.ReadOnlyOther}/읽기전용이미지 {CardData.ReadOnlyImage}] {Elapsed.TotalMilliseconds:F0}ms";
        if (GcElapsed > TimeSpan.Zero)
            s += $"(GC {GcElapsed.TotalMilliseconds:F0}ms 별도)";
        if (InvalidReason != null)
            s += " 무효(" + InvalidReason + ")";
        return s;
    }
}

/// <summary>회차 1건의 결과(내용 없음).</summary>
internal sealed class ResidueRoundReport
{
    internal ResidueRoundReport(int transactionNumber, string? telegramType, string? responseCode, ResidueRoundPath path, TimeSpan delayedWait)
    {
        TransactionNumber = transactionNumber;
        TelegramType = telegramType;
        ResponseCode = responseCode;
        Path = path;
        Immediate = new ResidueScanStage("①즉시");
        Delayed = new ResidueScanStage("②" + MemoryResidueRoundRunner.FormatWait(delayedWait) + " 뒤");
        AfterGc = new ResidueScanStage("③강제 GC 뒤(기록만)");
    }

    internal int TransactionNumber { get; }
    internal string? TelegramType { get; }

    /// <summary>POS 응답 <c>#7</c>(응답코드). 얻지 못했으면 null.</summary>
    internal string? ResponseCode { get; }

    internal ResidueRoundPath Path { get; }

    internal int CardDataPatternCount { get; set; }
    internal int NormallyRetainedPatternCount { get; set; }
    internal int LayoutBrokenCount { get; set; }

    /// <summary>이 회차의 양성 대조. 실시하지 않았으면 null.</summary>
    internal PositiveControlOutcome? PositiveControl { get; set; }

    internal ResidueScanStage Immediate { get; }
    internal ResidueScanStage Delayed { get; }
    internal ResidueScanStage AfterGc { get; }

    internal ResidueRoundVerdict Verdict { get; set; }
    internal string VerdictReason { get; set; } = string.Empty;

    /// <summary>로그에 남긴 한 줄 요약.</summary>
    internal string SummaryLine { get; set; } = string.Empty;

    internal string PathLabel => MemoryResidueRoundRunner.PathLabel(Path, ResponseCode);

    internal string VerdictLabel => Verdict switch
    {
        ResidueRoundVerdict.Pass => "통과",
        ResidueRoundVerdict.Fail => "실패",
        ResidueRoundVerdict.Invalid => "무효",
        _ => "검사 생략(패턴 없음)",
    };
}

/// <summary>
/// 거래 회차 검사 실행기(P51-3). 사용 순서: 생성 → <see cref="Start"/>(관측 장치 거래 종료 알림 구독) →
/// 알림창을 <see cref="MemoryResidueNoticePresenterProbe"/>로 감싸고, 처리 위임을 <see cref="WrapProcessor"/>로 감싼다.
/// 회차가 끝날 때마다 <see cref="RoundCompleted"/>가 불리고 <see cref="Reports"/>에 쌓인다.
/// </summary>
internal sealed class MemoryResidueRoundRunner : IDisposable
{
    /// <summary>검사 직렬화 — 프로세스 전체 공용(클래스 요약 참고).</summary>
    private static readonly SemaphoreSlim ScanGate = new SemaphoreSlim(1, 1);

    /// <summary>일치 위치 줄 최대 수(검사 1회당).</summary>
    private const int MaxHitLinesPerStage = 40;

    private readonly MemoryResidueObserver _observer;
    private readonly string _tag;
    private readonly TimeSpan _delayedWait;
    private readonly object _lock = new object();
    private readonly Dictionary<int, PositiveControlOutcome> _positiveByTransaction = new Dictionary<int, PositiveControlOutcome>();
    private readonly List<ResidueRoundReport> _reports = new List<ResidueRoundReport>();
    private readonly List<Task> _running = new List<Task>();
    private string? _pendingResponseCode;
    private long _activity;
    private bool _started;

    /// <param name="observer">이미 <see cref="MemoryResidueProbe.Observer"/>로 설정된(또는 설정할) 관측 장치.</param>
    /// <param name="tag">로그 머리말(예: <c>[memscan-hw]</c>).</param>
    /// <param name="delayedWait">② 검사까지 대기(hw 30초, self는 짧게).</param>
    internal MemoryResidueRoundRunner(MemoryResidueObserver observer, string tag, TimeSpan delayedWait)
    {
        _observer = observer ?? throw new ArgumentNullException(nameof(observer));
        _tag = tag;
        _delayedWait = delayedWait;
    }

    /// <summary>회차 결과가 확정될 때마다(백그라운드 스레드). 구독자 예외는 삼킨다.</summary>
    internal event Action<ResidueRoundReport>? RoundCompleted;

    /// <summary>지금까지 끝난 회차(끝난 순서).</summary>
    internal IReadOnlyList<ResidueRoundReport> Reports
    {
        get { lock (_lock) return _reports.ToArray(); }
    }

    internal string Tag => _tag;
    internal TimeSpan DelayedWait => _delayedWait;

    /// <summary>관측 장치의 거래 종료 알림을 구독한다. 두 번 불러도 한 번만 구독한다.</summary>
    internal void Start()
    {
        lock (_lock)
        {
            if (_started)
                return;
            _started = true;
        }

        _observer.TransactionFinished += OnTransactionFinished;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (!_started)
                return;
            _started = false;
        }

        _observer.TransactionFinished -= OnTransactionFinished;
    }

    /// <summary>진행 중인 회차 검사가 모두 끝나면 완료되는 Task(self 하네스가 다음 경로로 넘어가기 전에 기다린다).</summary>
    internal Task WhenIdleAsync()
    {
        lock (_lock)
        {
            _running.RemoveAll(t => t.IsCompleted);
            return Task.WhenAll(_running.ToArray());
        }
    }

    /// <summary>
    /// 거래 시작 신호(알림창 <c>Show</c>) — 데코레이터가 부른다. 회차 종료 뒤 이 신호가 오면 그 회차의 남은 검사를
    /// 무효로 한다(클래스 요약 "대기 중 다음 거래").
    /// </summary>
    internal void NotifyTransactionActivity() => Interlocked.Increment(ref _activity);

    /// <summary>
    /// 이번 거래의 POS 응답코드(<c>#7</c>)를 적어 둔다 — 다음 거래 종료 알림이 가져간다. <see cref="WrapProcessor"/>가 부른다.
    /// null이면 "알 수 없음".
    /// </summary>
    internal void NotePosResponseCode(string? responseCode)
    {
        lock (_lock)
            _pendingResponseCode = responseCode;
    }

    /// <summary>
    /// 처리 위임(<c>PaymentOrchestrator.ProcessAsync</c>)을 감싸 응답코드를 적는다. 예외·결과는 그대로 전달한다.
    /// <c>TransactionQueue</c>가 이 위임의 Task를 끝까지 기다린 뒤 응답 송신 → 요청 본문 클리어 → 거래 종료 알림 순으로 가므로,
    /// 거래 종료 알림 시점에는 이 거래의 응답코드가 적혀 있다.
    /// </summary>
    internal Func<PosRequestTelegram, Task<IPosOutboundResponse>> WrapProcessor(Func<PosRequestTelegram, Task<IPosOutboundResponse>> inner)
    {
        if (inner == null)
            throw new ArgumentNullException(nameof(inner));

        return async request =>
        {
            NotePosResponseCode(null);
            IPosOutboundResponse response = await inner(request).ConfigureAwait(false);
            NotePosResponseCode(TryReadResponseCode(response));
            return response;
        };
    }

    /// <summary>
    /// 양성 대조 — 지금 열려 있는 거래 묶음의 카드데이터 패턴으로 동기 검사한다(호출 스레드를 검사 시간만큼 막는다).
    /// 카드데이터 패턴 일치가 인코딩은 어느 것이든(HEX 포함) 하나도 없으면 무효(PRD §4.8.4 정정판). 결과는 그 묶음 번호로 보관해 회차 판정에 쓴다. 예외를 던지지 않는다.
    /// </summary>
    internal PositiveControlOutcome RunPositiveControl(string trigger)
    {
        int number = 0;
        PositiveControlOutcome outcome;
        try
        {
            number = _observer.CurrentTransactionNumber;
            outcome = new PositiveControlOutcome(number, trigger);
            if (number == 0)
            {
                outcome.Note = "열린 거래 묶음 없음(0x3B 관측 없음)";
                FileLogger.Warn(LogCategory.App, $"{_tag} 양성 대조 — {trigger}: {outcome.Note} → 무효");
                return outcome;
            }

            TransactionPatternGroupInfo? group = _observer.GetTransactionGroup(number);
            outcome.CardDataPatternCount = group?.CardDataPatternCount ?? 0;
            if (outcome.CardDataPatternCount == 0)
            {
                outcome.Note = "카드데이터 패턴 0개(레이아웃 깨짐 " + (group?.LayoutBrokenCount ?? 0).ToString(CultureInfo.InvariantCulture) + "건)";
                FileLogger.Warn(LogCategory.App, $"{_tag} 양성 대조 — 회차 #{number} {trigger}: {outcome.Note} → 무효");
                Store(outcome);
                return outcome;
            }

            MemoryScanResult result;
            ScanGate.Wait();
            try
            {
                result = ScanAll();
            }
            finally
            {
                ScanGate.Release();
            }

            outcome.Elapsed = result.Elapsed;
            outcome.BytesRead = result.BytesRead;
            if (!result.Completed)
            {
                outcome.Note = "검사 실패: " + (result.FailureReason ?? "사유 없음");
            }
            else
            {
                int n = number;
                outcome.Ran = true;
                outcome.AsciiHits = result.CountFor(p => p.TransactionNumber == n && p.Category == ResidueCategory.CardData && p.Encoding == PatternEncodings.Ascii).Total;
                outcome.Utf16Hits = result.CountFor(p => p.TransactionNumber == n && p.Category == ResidueCategory.CardData && p.Encoding == PatternEncodings.Utf16Le).Total;
                outcome.HexHits = result.CountFor(p => p.TransactionNumber == n && p.Category == ResidueCategory.CardData
                                                       && (p.Encoding == PatternEncodings.Hex || p.Encoding == PatternEncodings.HexSpaced)).Total;
                // PRD §4.8.4(2026-11-13 정정) — 카드데이터 패턴을 어느 인코딩으로든 찾으면 유효.
                outcome.Valid = outcome.AsciiHits + outcome.Utf16Hits + outcome.HexHits > 0;
            }

            string line = $"{_tag} 양성 대조 — 회차 #{number} {trigger}: 카드데이터 패턴 {outcome.CardDataPatternCount}개 → {outcome.ToSummary()} · " +
                          $"동기 검사 소요 {result.Elapsed.TotalMilliseconds:F0}ms(이 시간만큼 거래 진행이 멈춤) · 읽음 {result.BytesRead / (1024.0 * 1024.0):F1}MB";
            if (outcome.Valid)
                FileLogger.Info(LogCategory.App, line);
            else
                FileLogger.Warn(LogCategory.App, line + " — 이 회차는 무효(검사 방법 확인 필요)");

            Store(outcome);
            return outcome;
        }
        catch (Exception ex)
        {
            outcome = new PositiveControlOutcome(number, trigger) { Note = "내부 예외: " + ex.GetType().Name };
            FileLogger.Warn(LogCategory.App, $"{_tag} 양성 대조 — {trigger}: {outcome.Note} → 무효");
            if (number != 0)
                Store(outcome);
            return outcome;
        }
    }

    // ------------------------------------------------------------------ 회차 검사

    /// <summary>관측 장치가 부른다(TransactionQueue 워커 스레드) — 무거운 일은 하지 않고 백그라운드로 넘긴다.</summary>
    private void OnTransactionFinished(TransactionPatternGroupInfo group)
    {
        long activityAtFinish = Interlocked.Read(ref _activity);
        PositiveControlOutcome? positive;
        string? responseCode;
        lock (_lock)
        {
            _positiveByTransaction.TryGetValue(group.Number, out positive);
            _positiveByTransaction.Remove(group.Number);
            responseCode = _pendingResponseCode;
            _pendingResponseCode = null;
        }

        Task task = Task.Run(() => RunRoundAsync(group, responseCode, positive, activityAtFinish));
        lock (_lock)
        {
            _running.RemoveAll(t => t.IsCompleted);
            _running.Add(task);
        }
    }

    private async Task RunRoundAsync(TransactionPatternGroupInfo group, string? responseCode, PositiveControlOutcome? positive, long activityAtFinish)
    {
        ResidueRoundReport report = new ResidueRoundReport(group.Number, group.TelegramType, responseCode, ClassifyPath(responseCode), _delayedWait)
        {
            CardDataPatternCount = group.CardDataPatternCount,
            NormallyRetainedPatternCount = group.NormallyRetainedPatternCount,
            LayoutBrokenCount = group.LayoutBrokenCount,
            PositiveControl = positive,
        };
        string head = $"{_tag} 회차 #{group.Number} 전문={group.TelegramType ?? "?"} 경로={report.PathLabel}";

        try
        {
            if (group.CardDataPatternCount == 0)
            {
                report.Verdict = ResidueRoundVerdict.SkippedNoPatterns;
                report.VerdictReason = "카드데이터 패턴 없음";
                report.SummaryLine = $"{head} — 패턴 없음 — 검사 생략(관측 {group.Observations.Count}건, 레이아웃 깨짐 {group.LayoutBrokenCount}건, 정상 보관 패턴 {group.NormallyRetainedPatternCount}개)";
                FileLogger.Info(LogCategory.App, report.SummaryLine);
            }
            else
            {
                FileLogger.Info(LogCategory.App,
                    $"{head} 거래 종료 — 카드데이터 패턴 {group.CardDataPatternCount}개 · 정상 보관 패턴 {group.NormallyRetainedPatternCount}개 · " +
                    $"① 즉시 → ② {FormatWait(_delayedWait)} 뒤 → ③ 강제 GC 뒤 검사. \"검사 완료\" 로그 전에는 다음 거래를 보내지 마세요");

                await RunStageAsync(report.Immediate, group.Number, activityAtFinish, forceGc: false).ConfigureAwait(false);

                if (!ActivitySince(activityAtFinish))
                    await Task.Delay(_delayedWait).ConfigureAwait(false);
                await RunStageAsync(report.Delayed, group.Number, activityAtFinish, forceGc: false).ConfigureAwait(false);
                await RunStageAsync(report.AfterGc, group.Number, activityAtFinish, forceGc: true).ConfigureAwait(false);

                Judge(report);
                report.SummaryLine =
                    $"{head} 요약 | 양성 대조={(positive == null ? "미실시" : positive.ToSummary())} | " +
                    $"{report.Immediate.ToSummary()} | {report.Delayed.ToSummary()} | {report.AfterGc.ToSummary()} | " +
                    $"정상 보관 일치(참고) ①{StageCount(report.Immediate, s => s.NormallyRetained.Total)} ②{StageCount(report.Delayed, s => s.NormallyRetained.Total)} ③{StageCount(report.AfterGc, s => s.NormallyRetained.Total)} | " +
                    $"이전 거래 카드데이터 실패(참고) ①{StageCount(report.Immediate, s => s.PreviousCardData.Failing)} ②{StageCount(report.Delayed, s => s.PreviousCardData.Failing)} ③{StageCount(report.AfterGc, s => s.PreviousCardData.Failing)} | " +
                    $"판정={report.VerdictLabel}" + (report.VerdictReason.Length > 0 ? "(" + report.VerdictReason + ")" : string.Empty);

                if (report.Verdict == ResidueRoundVerdict.Pass)
                    FileLogger.Info(LogCategory.App, report.SummaryLine);
                else
                    FileLogger.Warn(LogCategory.App, report.SummaryLine);
            }
        }
        catch (Exception ex)
        {
            report.Verdict = ResidueRoundVerdict.Invalid;
            report.VerdictReason = "내부 예외: " + ex.GetType().Name;
            report.SummaryLine = $"{head} — 회차 검사 중 {report.VerdictReason} → 무효";
            FileLogger.Warn(LogCategory.App, report.SummaryLine);
        }

        FileLogger.Info(LogCategory.App, $"{_tag} 회차 #{group.Number} 검사 완료 — 다음 거래 가능");

        lock (_lock)
            _reports.Add(report);
        try
        {
            RoundCompleted?.Invoke(report);
        }
        catch
        {
            // 구독자 예외는 삼킨다(하네스 보조 기능).
        }
    }

    private async Task RunStageAsync(ResidueScanStage stage, int number, long activityAtFinish, bool forceGc)
    {
        if (ActivitySince(activityAtFinish))
        {
            stage.InvalidReason = "대기 중 다음 거래 시작";
            return;
        }

        MemoryScanResult result;
        await ScanGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 줄을 기다리는 동안 다음 거래가 시작됐을 수 있다(양성 대조가 줄을 먼저 잡은 경우).
            if (ActivitySince(activityAtFinish))
            {
                stage.InvalidReason = "대기 중 다음 거래 시작";
                return;
            }

            if (forceGc)
            {
                // PRD §4.8.4 — 진단용. 운영 코드에서는 부르지 않는다(§4.1). 결과는 판정에 쓰지 않는다.
                var gcWatch = Stopwatch.StartNew();
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                stage.GcElapsed = gcWatch.Elapsed;
            }

            result = ScanAll();
        }
        finally
        {
            ScanGate.Release();
        }

        stage.Ran = true;
        stage.Completed = result.Completed;
        stage.Elapsed = result.Elapsed;
        stage.BytesRead = result.BytesRead;
        stage.ReadFailures = result.ReadFailures;
        if (!result.Completed)
        {
            stage.InvalidReason = result.FailureReason ?? "검사 실패";
            FileLogger.Warn(LogCategory.App, $"{_tag} 회차 #{number} {stage.Name} 검사 실패 — {stage.InvalidReason}");
            return;
        }

        stage.CardData = result.CountFor(p => p.TransactionNumber == number && p.Category == ResidueCategory.CardData);
        stage.NormallyRetained = result.CountFor(p => p.TransactionNumber == number && p.Category == ResidueCategory.NormallyRetained);
        stage.PreviousCardData = result.CountFor(p => p.TransactionNumber != number && p.Category == ResidueCategory.CardData);
        if (ActivitySince(activityAtFinish))
            stage.InvalidReason = "검사 중 다음 거래 시작";

        // 검사 1회 통계(내용 없음) + 카드데이터 일치 위치. 정상 보관 값 일치 위치는 건수만(요약 줄) — 늘 있는 값이라 줄이 넘친다.
        FileLogger.Info(LogCategory.App,
            $"{_tag} 회차 #{number} {stage.Name} 검사 {result.Elapsed.TotalMilliseconds:F0}ms" +
            (stage.GcElapsed > TimeSpan.Zero ? $"(강제 GC {stage.GcElapsed.TotalMilliseconds:F0}ms 별도)" : string.Empty) +
            $" · 읽음 {result.BytesRead / (1024.0 * 1024.0):F1}MB · 영역 {result.RegionsScanned}개 · 읽기 실패 {result.ReadFailures}건 → " +
            $"이번 거래 카드데이터 [{stage.CardData}] · 정상 보관 [{stage.NormallyRetained}] · 이전 거래 카드데이터 [{stage.PreviousCardData}]");

        int lines = 0;
        int omitted = 0;
        foreach (MemoryScanHit h in result.Hits)
        {
            if (h.Pattern.Category != ResidueCategory.CardData)
                continue;
            if (lines >= MaxHitLinesPerStage)
            {
                omitted++;
                continue;
            }

            lines++;
            string owner = h.Pattern.TransactionNumber == number ? "이번 거래" : "이전 거래";
            FileLogger.Warn(LogCategory.App,
                $"{_tag} 회차 #{number} {stage.Name}   일치({owner}): {h.Pattern.Label} · {MemoryScanResult.RegionClassName(h.RegionClass)} · " +
                $"주소 0x{h.Address:X8} · 영역 0x{h.RegionBase:X8} 크기 0x{h.RegionSize:X} {h.TypeName} {h.ProtectName}");
        }

        // CP2 M-1 — 카드데이터 쪽 생략·한도 초과가 있을 때만 WARN. 정상 보관 값 한도 초과는 늘 있는 값이라 INFO로 구분해 남긴다.
        if (omitted > 0 || result.CardDataHitsNotRecorded > 0)
            FileLogger.Warn(LogCategory.App,
                $"{_tag} 회차 #{number} {stage.Name}   (카드데이터 일치 위치 줄 {omitted}건 생략, 카드데이터 기록 한도 초과 {result.CardDataHitsNotRecorded}건 — 건수는 집계됨)");
        if (result.NormallyRetainedHitsNotRecorded > 0)
            FileLogger.Info(LogCategory.App,
                $"{_tag} 회차 #{number} {stage.Name}   (정상 보관 값 일치 위치 기록 한도 초과 {result.NormallyRetainedHitsNotRecorded}건 — 건수는 집계됨)");
    }

    /// <summary>PRD §4.8.4 판정. ③(강제 GC 뒤)은 쓰지 않는다.
    /// 2026-11-17 P51-5 전 최종 점검 — ①② 중 읽지 못한 덩어리가 있으면 카드데이터 일치가 없어도 "통과"가 아니라 "무효"다
    /// (읽지 못한 부분에 잔존이 있었을 수 있다). 일치가 있으면 읽기 실패와 무관하게 "실패"다.</summary>
    internal static void Judge(ResidueRoundReport report)
    {
        PositiveControlOutcome? pc = report.PositiveControl;
        if (pc == null)
        {
            report.Verdict = ResidueRoundVerdict.Invalid;
            report.VerdictReason = "양성 대조 미실시";
            return;
        }

        if (!pc.Ran || !pc.Valid)
        {
            report.Verdict = ResidueRoundVerdict.Invalid;
            report.VerdictReason = "양성 대조 실패";
            return;
        }

        foreach (ResidueScanStage stage in new[] { report.Immediate, report.Delayed })
        {
            if (!stage.Usable)
            {
                report.Verdict = ResidueRoundVerdict.Invalid;
                report.VerdictReason = stage.Name + " " + (stage.InvalidReason ?? "검사 안 됨");
                return;
            }
        }

        int failing = report.Immediate.CardData.Failing + report.Delayed.CardData.Failing;
        if (failing > 0)
        {
            report.Verdict = ResidueRoundVerdict.Fail;
            report.VerdictReason = "①② 카드데이터 실패 일치 " + failing.ToString(CultureInfo.InvariantCulture) + "건";
            return;
        }

        int readFailures = report.Immediate.ReadFailures + report.Delayed.ReadFailures;
        if (readFailures > 0)
        {
            report.Verdict = ResidueRoundVerdict.Invalid;
            report.VerdictReason = "①② 읽기 실패 " + readFailures.ToString(CultureInfo.InvariantCulture) + "건 — 검사 불완전";
            return;
        }

        report.Verdict = ResidueRoundVerdict.Pass;
        report.VerdictReason = string.Empty;
    }

    // ------------------------------------------------------------------ 보조

    /// <summary>관측 장치의 모든 묶음(이번 + 이전 거래)으로 전체 검사. 펼친 가린 사본은 검사 뒤 지운다. ScanGate 안에서 부른다.</summary>
    private MemoryScanResult ScanAll()
    {
        MaskedPatternSet set = _observer.BuildScanSet();
        try
        {
            return MemoryResidueScanner.Scan(set);
        }
        finally
        {
            set.Clear();
        }
    }

    private void Store(PositiveControlOutcome outcome)
    {
        lock (_lock)
        {
            // 한 거래에 양성 대조는 한 번(데코레이터가 보장). 그래도 겹치면 먼저 것을 유지한다.
            if (!_positiveByTransaction.ContainsKey(outcome.TransactionNumber))
                _positiveByTransaction[outcome.TransactionNumber] = outcome;
        }
    }

    private bool ActivitySince(long activityAtFinish) => Interlocked.Read(ref _activity) != activityAtFinish;

    private static string StageCount(ResidueScanStage stage, Func<ResidueScanStage, int> value) =>
        stage.Ran && stage.Completed ? value(stage).ToString(CultureInfo.InvariantCulture) : "-";

    private static string? TryReadResponseCode(IPosOutboundResponse response)
    {
        try
        {
            return response?.Read(7);
        }
        catch
        {
            return null;
        }
    }

    internal static ResidueRoundPath ClassifyPath(string? responseCode)
    {
        if (responseCode == null)
            return ResidueRoundPath.Unknown;
        if (responseCode == PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.UserCanceled))
            return ResidueRoundPath.Canceled;
        if (responseCode == PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.Timeout))
            return ResidueRoundPath.Timeout;
        return ResidueRoundPath.Normal;
    }

    internal static string PathLabel(ResidueRoundPath path, string? responseCode) => path switch
    {
        ResidueRoundPath.Canceled => $"취소(응답코드 {responseCode})",
        ResidueRoundPath.Timeout => $"타임아웃(응답코드 {responseCode})",
        ResidueRoundPath.Normal => $"정상(응답코드 {responseCode})",
        _ => "알 수 없음(응답코드 없음)",
    };

    internal static string FormatWait(TimeSpan wait) =>
        wait.TotalSeconds >= 1 && wait.TotalSeconds % 1 == 0
            ? wait.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture) + "초"
            : wait.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + "ms";
}
