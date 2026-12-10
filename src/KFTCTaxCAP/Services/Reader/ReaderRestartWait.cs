using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary>
    /// 펌웨어 전송 뒤 리더기 재부팅 확인(docs/reader_update/PRD.md §4-7, development_plan.md 계약 C13 — 2026-12-10 사용자 확정).
    /// <c>0x61</c> 상태체크를 <b>엄격히 순차</b>로 반복한다 — 앞 <c>0x61</c>이 끝난(응답·TIMEOUT·통신 오류) 뒤 <see cref="DefaultInterval"/> 쉬고 다음을 보낸다.
    /// 판정은 순수 판정기 <see cref="ReaderRestartJudge"/>, 반복은 <see cref="WaitAsync"/>. 간격·제한 값은 이 타입 한 곳이다(실기로 바꿀 때 여기만).
    /// 시계·지연은 <see cref="IReaderWaitClock"/>로 주입한다(시험은 60초를 실제로 기다리지 않는다). WPF 타입을 참조하지 않는다.
    /// </summary>
    internal static class ReaderRestartWait
    {
        /// <summary>앞 <c>0x61</c>의 응답 또는 TIMEOUT을 받은 뒤 다음 전송까지 쉬는 시간(PRD §4-7 "약 3초").</summary>
        internal static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(3);

        /// <summary>재부팅 확인 제한(PRD §4-7 — DP636X 재부팅 16~45초에 여유).</summary>
        internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

        /// <summary>
        /// 재부팅 확인 반복기. <paramref name="versionBeforeUpdate"/> = 전송 직전 <c>0x61</c>로 저장한 F/W 버전(앱 값). <b>null이면 "다시 시도" 모드</b> —
        /// 업데이트 전 버전을 모르므로 첫 버전 응답 = 완료(계약 C13).
        /// <para>다음 <c>0x61</c>을 시작할 시각(경과 + 간격)이 <paramref name="timeout"/>을 넘으면 멈추고 판정기의 시간 초과 결과를 돌려준다.
        /// 취소(<paramref name="ct"/>)는 <see cref="ReaderRestartWaitKind.Cancelled"/>. <paramref name="readVersion"/>이 던진 예외(취소 제외)는 통신 오류로 센다.</para>
        /// </summary>
        /// <param name="onRead">한 번 읽을 때마다(시도 번호 1부터, 결과, 경과) — 로그용. 예외는 무시한다.</param>
        internal static async Task<ReaderRestartWaitResult> WaitAsync(
            Func<CancellationToken, Task<ReaderVersionReadResult>> readVersion,
            string? versionBeforeUpdate,
            CancellationToken ct,
            TimeSpan? interval = null,
            TimeSpan? timeout = null,
            IReaderWaitClock? clock = null,
            Action<int, ReaderVersionReadResult, TimeSpan>? onRead = null)
        {
            if (readVersion is null)
                throw new ArgumentNullException(nameof(readVersion));

            TimeSpan gap = interval ?? DefaultInterval;
            TimeSpan limit = timeout ?? DefaultTimeout;
            IReaderWaitClock time = clock ?? SystemReaderWaitClock.Instance;
            var judge = new ReaderRestartJudge(versionBeforeUpdate);
            TimeSpan start = time.Now;

            while (true)
            {
                ReaderVersionReadResult read;
                try
                {
                    read = await readVersion(ct).ConfigureAwait(false)
                           ?? ReaderVersionReadResult.CommunicationError("결과 없음(null)");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return judge.ToResult(ReaderRestartWaitKind.Cancelled, time.Now - start);
                }
                catch (Exception ex)
                {
                    read = ReaderVersionReadResult.CommunicationError($"예외 {ex.GetType().Name}: {ex.Message}");
                }

                bool completed = judge.Observe(read);
                TimeSpan elapsed = time.Now - start;
                try
                {
                    onRead?.Invoke(judge.Attempts, read, elapsed);
                }
                catch
                {
                    // 로그 콜백 실패가 판정에 영향을 주지 않게.
                }

                if (completed)
                    return judge.ToResult(ReaderRestartWaitKind.Completed, elapsed);

                if (elapsed + gap > limit)
                    return judge.ToResult(judge.TimeoutKind, elapsed);

                try
                {
                    await time.Delay(gap, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return judge.ToResult(ReaderRestartWaitKind.Cancelled, time.Now - start);
                }
            }
        }

        /// <summary>
        /// (Phase 55 가짜 서비스용) `CKMOD` 결과를 정상 응답이 올 때까지 반복한다 — <see cref="FakeReaderFirmwareUpdateService"/>와 화면 하네스가 쓴다.
        /// 실제 서비스(<see cref="ReaderFirmwareUpdateService"/>)는 <see cref="WaitAsync"/>(<c>0x61</c> 판정)를 쓴다. 성공(정보 있음)이면 바로 돌려주고,
        /// 실패는 계속 시도하며, 다음 시도가 제한을 넘기면 마지막 실패 결과를 돌려준다. 취소되면 <see cref="ReaderFirmwareUpdateOutcomeKind.Cancelled"/>.
        /// </summary>
        internal static async Task<ReaderFirmwareInfoResult> PollAsync(
            Func<CancellationToken, Task<ReaderFirmwareInfoResult>> check, TimeSpan interval, TimeSpan timeout, CancellationToken ct)
        {
            if (check is null)
                throw new ArgumentNullException(nameof(check));

            Stopwatch sw = Stopwatch.StartNew();
            while (true)
            {
                ReaderFirmwareInfoResult last;
                try
                {
                    last = await check(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return Cancelled();
                }
                catch (Exception ex)
                {
                    last = new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse, ex.GetType().Name), null);
                }

                if (last.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.Cancelled || (last.Outcome.IsSuccess && last.Info is not null))
                    return last;

                if (sw.Elapsed + interval > timeout)
                    return last;

                try
                {
                    await Task.Delay(interval, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return Cancelled();
                }
            }
        }

        private static ReaderFirmwareInfoResult Cancelled() =>
            new(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.Cancelled), null);
    }

    /// <summary>재부팅 확인 결과 종류(계약 C13).</summary>
    internal enum ReaderRestartWaitKind
    {
        /// <summary>재부팅 완료 — <see cref="ReaderRestartWaitResult.FirmwareVersion"/>에 그 응답의 F/W 버전(목표와의 비교는 호출자).</summary>
        Completed,

        /// <summary>제한 안에 완료를 못 봤고 마지막이 무응답(TIMEOUT·통신 오류) 또는 버전 응답이 한 번도 없음.</summary>
        RestartNoResponse,

        /// <summary>제한 안에 완료를 못 봤고 끝까지 옛 버전 응답만 있었다(TIMEOUT·통신 오류 없음) — 재부팅하지 않음.</summary>
        VersionMismatch,

        Cancelled,
    }

    /// <summary>한 번의 <c>0x61</c> 결과를 판정에 쓰는 분류.</summary>
    internal enum ReaderRestartObservation
    {
        /// <summary>F/W 버전이 있는 응답 — <see cref="ReaderVersionReadKind.Version"/>, 또는 버전을 읽을 수 있는 <see cref="ReaderVersionReadKind.ResponseCodeFailure"/>.</summary>
        Version,

        /// <summary>무응답 — <see cref="ReaderVersionReadKind.Timeout"/>과 <see cref="ReaderVersionReadKind.CommunicationError"/>(PRD §4-7 "통신 오류도 TIMEOUT과 같게").</summary>
        NoResponse,

        /// <summary>응답은 왔지만 버전을 읽지 못함(버전 없는 응답코드 실패, 규칙 밖 버전 <see cref="ReaderVersionReadKind.VersionFormatInvalid"/>) — 완료도 무응답도 아님.</summary>
        Undecided,
    }

    /// <summary>
    /// 재부팅 판정기(PRD §4-7, 순수 — 시간·입출력 없음). 결과를 하나씩 <see cref="Observe"/>에 넣는다.
    /// <list type="bullet">
    /// <item><b>완료</b> = 버전 응답의 F/W가 업데이트 전과 다름, 또는 무응답이 한 번 이상 있었고 그 뒤 버전 응답. 업데이트 전 버전이 null("다시 시도")이면 첫 버전 응답.</item>
    /// <item>버전이 같고 무응답이 아직 없으면 계속(DP636X는 직후 약 2초간 옛 버전으로 응답한 뒤 재부팅).</item>
    /// <item>시간 초과(<see cref="TimeoutKind"/>): 판정에 쓴 마지막 관측이 옛 버전 응답이면(= 무응답이 한 번도 없었음) <see cref="ReaderRestartWaitKind.VersionMismatch"/>,
    /// 그 밖(마지막이 무응답, 또는 판정할 관측이 없음)은 <see cref="ReaderRestartWaitKind.RestartNoResponse"/>.</item>
    /// </list>
    /// <para><see cref="ReaderVersionReadKind.ResponseCodeFailure"/>: [71]은 응답코드와 무관하게 인증식별번호가 오므로(<see cref="ReaderVersionReadResult.FirmwareVersion"/>) 버전을 읽을 수 있으면
    /// 리더기가 그 F/W로 살아 응답한 것이라 버전 응답으로 본다. 버전을 못 읽으면 완료로도 무응답으로도 세지 않는다 — 무응답으로 세면 뒤이은 옛 버전 응답이
    /// "무응답 뒤 응답"으로 잘못 완료되고(→ 거짓 버전 불일치), 응답으로 세면 버전 없이 완료할 수 없기 때문이다. 규칙 밖 버전(<see cref="ReaderVersionReadKind.VersionFormatInvalid"/>)도
    /// 같이 판정 보류다(계약 C23). 시간 초과 때 <b>마지막 관측이 판정 보류</b>면 리더기는 응답하고 있으므로 <see cref="ReaderRestartWaitKind.VersionMismatch"/>다(PRD §4-7 "60초 끝까지 그러면 VersionMismatch" — 무응답 S16이 아님).</para>
    /// </summary>
    internal sealed class ReaderRestartJudge
    {
        private readonly string? _versionBefore;
        private ReaderRestartObservation? _lastJudged;
        private ReaderRestartObservation? _lastObservation;

        internal ReaderRestartJudge(string? versionBeforeUpdate)
        {
            _versionBefore = string.IsNullOrEmpty(versionBeforeUpdate) ? null : versionBeforeUpdate;
        }

        /// <summary>업데이트 전 버전(null = 다시 시도 모드).</summary>
        internal string? VersionBeforeUpdate => _versionBefore;

        internal int Attempts { get; private set; }

        internal int NoResponseCount { get; private set; }

        internal int VersionResponseCount { get; private set; }

        internal int UndecidedCount { get; private set; }

        internal bool SawNoResponse => NoResponseCount > 0;

        internal bool IsCompleted { get; private set; }

        /// <summary>완료 판정을 낸 응답의 F/W(앱 값). 완료 전에는 null.</summary>
        internal string? CompletedVersion { get; private set; }

        internal string? CompletedVersionRaw { get; private set; }

        /// <summary>마지막으로 받은 버전 응답의 F/W(앱 값) — 시간 초과 로그용.</summary>
        internal string? LastSeenVersion { get; private set; }

        internal ReaderVersionReadResult? LastRead { get; private set; }

        /// <summary>지금 시간 초과면 어느 결과인가.</summary>
        internal ReaderRestartWaitKind TimeoutKind =>
            _lastObservation == ReaderRestartObservation.Undecided || (_lastJudged == ReaderRestartObservation.Version && !SawNoResponse)
                ? ReaderRestartWaitKind.VersionMismatch
                : ReaderRestartWaitKind.RestartNoResponse;

        internal static ReaderRestartObservation Classify(ReaderVersionReadResult read)
        {
            if (read is null)
                return ReaderRestartObservation.NoResponse;
            return read.Kind switch
            {
                ReaderVersionReadKind.Version => string.IsNullOrEmpty(read.FirmwareVersion) ? ReaderRestartObservation.Undecided : ReaderRestartObservation.Version,
                ReaderVersionReadKind.ResponseCodeFailure => string.IsNullOrEmpty(read.FirmwareVersion) ? ReaderRestartObservation.Undecided : ReaderRestartObservation.Version,
                ReaderVersionReadKind.VersionFormatInvalid => ReaderRestartObservation.Undecided,
                _ => ReaderRestartObservation.NoResponse,
            };
        }

        /// <summary>결과 하나를 넣는다. 완료면 true(이후 호출은 무시하고 true).</summary>
        internal bool Observe(ReaderVersionReadResult read)
        {
            if (IsCompleted)
                return true;

            Attempts++;
            LastRead = read;
            ReaderRestartObservation observation = Classify(read);
            _lastObservation = observation;
            switch (observation)
            {
                case ReaderRestartObservation.NoResponse:
                    NoResponseCount++;
                    _lastJudged = ReaderRestartObservation.NoResponse;
                    return false;

                case ReaderRestartObservation.Undecided:
                    UndecidedCount++;
                    return false;

                default:
                    VersionResponseCount++;
                    string version = read.FirmwareVersion!;
                    LastSeenVersion = version;
                    bool done = _versionBefore is null
                                || !string.Equals(version, _versionBefore, StringComparison.Ordinal)
                                || SawNoResponse;
                    _lastJudged = ReaderRestartObservation.Version;
                    if (done)
                    {
                        IsCompleted = true;
                        CompletedVersion = version;
                        CompletedVersionRaw = read.FirmwareVersionRaw ?? version;
                    }
                    return done;
            }
        }

        internal ReaderRestartWaitResult ToResult(ReaderRestartWaitKind kind, TimeSpan elapsed) =>
            new(kind, kind == ReaderRestartWaitKind.Completed ? CompletedVersion : null, kind == ReaderRestartWaitKind.Completed ? CompletedVersionRaw : null,
                Attempts, NoResponseCount, VersionResponseCount, UndecidedCount, LastSeenVersion, LastRead, elapsed);
    }

    /// <summary>재부팅 확인 결과(계약 C13).</summary>
    internal sealed class ReaderRestartWaitResult
    {
        internal ReaderRestartWaitResult(ReaderRestartWaitKind kind, string? firmwareVersion, string? firmwareVersionRaw, int attempts, int noResponseCount,
            int versionResponseCount, int undecidedCount, string? lastSeenVersion, ReaderVersionReadResult? lastRead, TimeSpan elapsed)
        {
            Kind = kind;
            FirmwareVersion = firmwareVersion;
            FirmwareVersionRaw = firmwareVersionRaw;
            Attempts = attempts;
            NoResponseCount = noResponseCount;
            VersionResponseCount = versionResponseCount;
            UndecidedCount = undecidedCount;
            LastSeenVersion = lastSeenVersion;
            LastRead = lastRead;
            Elapsed = elapsed;
        }

        internal ReaderRestartWaitKind Kind { get; }

        /// <summary><see cref="ReaderRestartWaitKind.Completed"/>일 때 그 응답의 F/W(앱 값).</summary>
        internal string? FirmwareVersion { get; }

        internal string? FirmwareVersionRaw { get; }

        internal int Attempts { get; }

        internal int NoResponseCount { get; }

        internal int VersionResponseCount { get; }

        internal int UndecidedCount { get; }

        /// <summary>마지막으로 본 버전 응답의 F/W(앱 값, 없으면 null).</summary>
        internal string? LastSeenVersion { get; }

        internal ReaderVersionReadResult? LastRead { get; }

        internal TimeSpan Elapsed { get; }

        public override string ToString() =>
            $"{Kind}{(FirmwareVersion is null ? string.Empty : $" fw={FirmwareVersion}(raw {FirmwareVersionRaw})")} — 시도 {Attempts}회(버전 {VersionResponseCount}, 무응답 {NoResponseCount}, 판정 보류 {UndecidedCount}), " +
            $"마지막 버전 {LastSeenVersion ?? "-"}, 마지막 결과 {LastRead?.ToString() ?? "-"}, {Elapsed.TotalSeconds:0.0}초";
    }

    /// <summary>재부팅 확인용 시계·지연(시험에서 주입). <see cref="Now"/>는 단조 증가하는 경과 시간이면 된다.</summary>
    internal interface IReaderWaitClock
    {
        TimeSpan Now { get; }

        Task Delay(TimeSpan delay, CancellationToken ct);
    }

    /// <summary>실제 시계(<see cref="Stopwatch"/>) + <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
    internal sealed class SystemReaderWaitClock : IReaderWaitClock
    {
        internal static readonly SystemReaderWaitClock Instance = new();

        private readonly Stopwatch _sw = Stopwatch.StartNew();

        private SystemReaderWaitClock()
        {
        }

        public TimeSpan Now => _sw.Elapsed;

        public Task Delay(TimeSpan delay, CancellationToken ct) => delay <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(delay, ct);
    }
}
