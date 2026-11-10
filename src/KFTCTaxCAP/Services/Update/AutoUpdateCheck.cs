using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Diagnostics;
using KFTCTaxCAP.Services.Settings;

namespace KFTCTaxCAP.Services.Update;

/// <summary>자동 업데이트 기동 확인을 하지 않는 이유(D18·D19). <see cref="None"/>이면 확인 대상.</summary>
internal enum AutoUpdateSkipReason
{
    /// <summary>생략하지 않음 — 확인한다.</summary>
    None,

    /// <summary>진단 인자 기동(인자 없는 기동·<c>--tray</c>가 아님, D18).</summary>
    NotTargetLaunch,

    /// <summary>가맹점 설정 자동 업데이트 OFF(D18).</summary>
    AutoUpdateOff,

    /// <summary>업데이트 직후 재기동 — 기동 때 <c>INSTALL_RESULT</c>가 있음(D19, PRD §6.1·§9 #5).</summary>
    InstallResultPresent,
}

/// <summary>자동 업데이트 기동 확인 결과 종류(계약 C10).</summary>
internal enum AutoUpdateCheckOutcome
{
    /// <summary>확인하지 않음(<see cref="AutoUpdateCheckResult.SkipReason"/>).</summary>
    Skipped,

    /// <summary>새 버전 없음(<see cref="UpdateRunResultKind.NoNewerVersion"/>).</summary>
    UpToDate,

    /// <summary>로딩창 exe로 넘김 — <b>호출자가 UI 스레드에서 앱을 종료해야 한다</b>.</summary>
    HandedOff,

    /// <summary>그 밖 전부(고유번호 빈 값·네트워크·시간 초과·거절·형식 오류·검증·준비 실패·예외) — 현재 버전으로 정상 기동.</summary>
    Failed,
}

/// <summary>자동 업데이트 기동 확인 입력(계약 C10).</summary>
internal sealed class AutoUpdateCheckInput
{
    internal AutoUpdateCheckInput(bool isTargetLaunch, bool autoUpdateOn, bool installResultPresent, bool relaunchInTray)
    {
        IsTargetLaunch = isTargetLaunch;
        AutoUpdateOn = autoUpdateOn;
        InstallResultPresent = installResultPresent;
        RelaunchInTray = relaunchInTray;
    }

    /// <summary>인자 없는 기동 또는 <c>--tray</c>(배포본은 인자를 버리므로 늘 true).</summary>
    internal bool IsTargetLaunch { get; }

    /// <summary>가맹점 설정 자동 업데이트 ON(<c>SERIALPORT\AUTO_UPDATE</c>="0").</summary>
    internal bool AutoUpdateOn { get; }

    /// <summary>기동 때(④ 보고기가 지우기 전에) <c>INSTALL_RESULT</c>가 있었음 — 형식이 틀려도 있으면 true.</summary>
    internal bool InstallResultPresent { get; }

    /// <summary>설치 뒤 새 앱을 트레이로 띄울지 — 지금 기동이 <c>--tray</c>인가(D22).</summary>
    internal bool RelaunchInTray { get; }

    public override string ToString() =>
        $"대상 기동 {(IsTargetLaunch ? "예" : "아니오")}, 자동 업데이트 {(AutoUpdateOn ? "ON" : "OFF")}, " +
        $"INSTALL_RESULT {(InstallResultPresent ? "있음" : "없음")}, 기동 모드 {(RelaunchInTray ? "tray" : "normal")}";
}

/// <summary>자동 업데이트 기동 확인 결과(계약 C10).</summary>
internal sealed class AutoUpdateCheckResult
{
    internal AutoUpdateCheckResult(
        AutoUpdateCheckOutcome outcome, AutoUpdateSkipReason skipReason, UpdateRunResult? run, TimeSpan elapsed,
        bool loadingShowRequested, Exception? exception)
    {
        Outcome = outcome;
        SkipReason = skipReason;
        Run = run;
        Elapsed = elapsed;
        LoadingShowRequested = loadingShowRequested;
        Exception = exception;
    }

    internal AutoUpdateCheckOutcome Outcome { get; }

    internal AutoUpdateSkipReason SkipReason { get; }

    /// <summary>엔진 결과(엔진을 돌렸을 때만). 실패 종류는 <see cref="UpdateRunResult.Kind"/>.</summary>
    internal UpdateRunResult? Run { get; }

    internal TimeSpan Elapsed { get; }

    /// <summary>로딩창 표시를 요청했는가(1초 경과 또는 내려받기 이후 단계 진입).</summary>
    internal bool LoadingShowRequested { get; }

    /// <summary>엔진이 던진 예외(취소 포함). 없으면 null.</summary>
    internal Exception? Exception { get; }

    internal bool IsHandedOff => Outcome == AutoUpdateCheckOutcome.HandedOff;

    public override string ToString() =>
        Outcome == AutoUpdateCheckOutcome.Skipped
            ? $"Skipped({SkipReason})"
            : $"{Outcome}{(Run is null ? string.Empty : "(" + Run.Kind + ")")}{(Exception is null ? string.Empty : " 예외 " + Exception.GetType().Name)}";
}

/// <summary>
/// 자동 업데이트 기동 확인(7차 Phase 49, docs/app_update/PRD.md §6, development_plan.md 계약 C10·D18~D21). WPF를 참조하지 않는다.
///
/// <para>생략 판정(<see cref="Evaluate"/>) → 엔진 <see cref="UpdateTarget.Latest"/> 한 번. 엔진은 <b>요청 전체 5초</b> 클라이언트(D20)로 만든다 — ①②만
/// 요청 시간 제한을 쓰고 ③은 무진행 30초 그대로라(<see cref="RtmsClient"/>) 수동 업데이트 창·③·④에는 번지지 않는다.</para>
/// <para>로딩창 표시·닫기는 이 서비스가 판정하고 <see cref="ShowLoadingRequested"/>/<see cref="CloseLoadingRequested"/>로 알린다(창은 호출자가 만든다).
/// 표시: 시작 뒤 <see cref="LoadingDelay"/>(1초, D21)가 지나도 안 끝났거나, 그 전이라도 엔진이 내려받기 이후 단계에 들어서면(새 버전 있음, PRD §6.2-3) 한 번.
/// 닫기: 표시를 요청했고 결과가 핸드오프가 아닐 때 한 번(핸드오프면 앱 종료가 창을 닫는다). 두 이벤트는 백그라운드 스레드에서 올 수 있다.</para>
/// <para><see cref="RunAsync"/>는 엔진 예외를 포함해 던지지 않는다 — 어떤 경우든 호출자는 정상 기동(2단계)으로 이어 갈 수 있다(PRD §6.3).</para>
/// </summary>
internal sealed class AutoUpdateCheck
{
    /// <summary>자동 기동 확인 전용 ①② 요청 하나 전체 시간 제한(D20, PRD §6.3).</summary>
    internal static readonly TimeSpan AutoRequestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>로딩창 표시까지 기다리는 시간(D21, PRD §6.4).</summary>
    internal static readonly TimeSpan LoadingDelay = TimeSpan.FromSeconds(1);

    private const string LogTag = "[자동 업데이트]";

    private readonly Func<UpdateEngine> _createEngine;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private int _showRequested;
    private int _running;

    /// <param name="createEngine">엔진 만들기(실행 때 한 번 부른다 — 던지면 실패 결과). 하네스는 핸드오프 기록만 하는 엔진을 넘긴다.</param>
    /// <param name="delay">1초 타이머(하네스가 시계를 바꿔 끼운다). null이면 <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    internal AutoUpdateCheck(Func<UpdateEngine> createEngine, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _createEngine = createEngine ?? throw new ArgumentNullException(nameof(createEngine));
        _delay = delay ?? Task.Delay;
    }

    /// <summary>운영 확인 — 설정·주소·현재 버전·압축 해제·대기·핸드오프는 운영 엔진과 같고, 클라이언트만 5초 요청 제한(D20).</summary>
    internal static AutoUpdateCheck CreateDefault() => new(CreateDefaultEngine);

    /// <summary>운영 엔진 + 5초 클라이언트. 앱 버전을 4자리로 못 바꾸면 <see cref="InvalidOperationException"/>(<see cref="UpdateEngine.CreateDefault"/>와 같음).</summary>
    internal static UpdateEngine CreateDefaultEngine()
    {
        if (!RtmsVersion.TryFromAppVersion(AppVersionInfo.AppVersion, out RtmsVersion current))
            throw new InvalidOperationException($"앱 버전 '{AppVersionInfo.AppVersion}'을 RTMS 4자리로 바꿀 수 없음(PRD §2 제약)");
        return new UpdateEngine(
            () => new ShopSettingsService().Load(), RtmsEndpoint.Resolve, current.ToCode(),
            new UpdatePackageExtractor(), new UpdatePendingStore(), new UpdaterHandoff(),
            createClient: CreateAutoClient);
    }

    /// <summary>자동 기동 확인 전용 클라이언트 — ①② 요청 전체 5초(④는 보고기가 기본 15초 클라이언트로 보냄), ③ 무진행·크기 상한은 운영 기본값.</summary>
    internal static RtmsClient CreateAutoClient(string baseUrl) =>
        new(baseUrl, AutoRequestTimeout, RtmsClient.DefaultNoProgressTimeout, RtmsClient.DefaultMaxDownloadBytes);

    /// <summary>로딩창을 띄워 달라(한 실행에 최대 한 번). 백그라운드 스레드에서 올 수 있다.</summary>
    internal event EventHandler? ShowLoadingRequested;

    /// <summary>띄운 로딩창을 닫아 달라(표시를 요청했고 핸드오프가 아닐 때 한 번). 결과가 나오기 직전에 온다.</summary>
    internal event EventHandler? CloseLoadingRequested;

    /// <summary>생략 판정(D18·D19). 순서: 진단 기동 → OFF → <c>INSTALL_RESULT</c>.</summary>
    internal static AutoUpdateSkipReason Evaluate(AutoUpdateCheckInput input)
    {
        if (input is null)
            throw new ArgumentNullException(nameof(input));
        if (!input.IsTargetLaunch)
            return AutoUpdateSkipReason.NotTargetLaunch;
        if (!input.AutoUpdateOn)
            return AutoUpdateSkipReason.AutoUpdateOff;
        if (input.InstallResultPresent)
            return AutoUpdateSkipReason.InstallResultPresent;
        return AutoUpdateSkipReason.None;
    }

    /// <summary>
    /// 생략이면 로그 한 줄 후 곧바로 <see cref="AutoUpdateCheckOutcome.Skipped"/>. 아니면 백그라운드에서 엔진 <c>Latest</c>를 돌린다. 던지지 않는다.
    /// </summary>
    /// <param name="progress">엔진 진행률을 그대로 넘길 곳(로딩창 ViewModel의 받이). null 가능.</param>
    /// <param name="cancellationToken">앱 종료 때 취소 — 취소되면 <see cref="AutoUpdateCheckOutcome.Failed"/>(예외 기록).</param>
    internal async Task<AutoUpdateCheckResult> RunAsync(
        AutoUpdateCheckInput input, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        if (input is null)
            throw new ArgumentNullException(nameof(input));
        if (Interlocked.Exchange(ref _running, 1) == 1)
            throw new InvalidOperationException("자동 업데이트 확인이 이미 진행 중");
        Volatile.Write(ref _showRequested, 0);

        try
        {
            AutoUpdateSkipReason skip = Evaluate(input);
            if (skip != AutoUpdateSkipReason.None)
            {
                LogSkipped(skip, input);
                return new AutoUpdateCheckResult(AutoUpdateCheckOutcome.Skipped, skip, null, TimeSpan.Zero, false, null);
            }

            FileLogger.Info(LogCategory.Update,
                $"{LogTag} 확인 시작 — {input}, ①② 요청 제한 {AutoRequestTimeout.TotalSeconds:0}초, 로딩창은 {LoadingDelay.TotalSeconds:0}초 뒤");
            return await RunEngineAsync(input, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task<AutoUpdateCheckResult> RunEngineAsync(
        AutoUpdateCheckInput input, IProgress<UpdateProgress>? progress, CancellationToken ct)
    {
        Stopwatch watch = Stopwatch.StartNew();
        UpdateRunResult? run = null;
        Exception? error = null;

        using var timerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var forwarding = new ForwardingProgress(this, progress);

        // UI 스레드에서 불려도 엔진의 동기 앞부분(설정 읽기·HTTP 시작)이 UI 스레드를 막지 않게 스레드 풀에서 돌린다.
        Task<UpdateRunResult> engineTask = Task.Run(async () =>
        {
            UpdateEngine engine = _createEngine();
            // 시작 경로 = 자동(계약 C24 — 새 앱은 오른쪽 아래 카드).
            return await engine.RunAsync(UpdateTarget.Latest, input.RelaunchInTray, forwarding, ct, UpdateTrigger.Auto).ConfigureAwait(false);
        });

        Task timerTask = WaitThenRequestShowAsync(engineTask, timerCts.Token);

        try
        {
            run = await engineTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            timerCts.Cancel();
        }

        try
        {
            await timerTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        watch.Stop();
        bool shown = Volatile.Read(ref _showRequested) == 1;
        AutoUpdateCheckOutcome outcome = error is not null ? AutoUpdateCheckOutcome.Failed
            : run!.Kind switch
            {
                UpdateRunResultKind.HandedOff => AutoUpdateCheckOutcome.HandedOff,
                UpdateRunResultKind.NoNewerVersion => AutoUpdateCheckOutcome.UpToDate,
                _ => AutoUpdateCheckOutcome.Failed,
            };

        if (shown && outcome != AutoUpdateCheckOutcome.HandedOff)
            Raise(CloseLoadingRequested, "닫기");

        // 엔진이 결과 줄을 PRD §7 수준(최신 INFO·고유번호 빈 값 WARN·그 밖 ERROR)으로 이미 남겼다. 여기서는 요약(걸린 시간·로딩창·다음 동작)만.
        string next = outcome == AutoUpdateCheckOutcome.HandedOff ? "앱 종료(로딩창 exe가 설치)" : "현재 버전으로 정상 기동 계속(알림창 없음)";
        string line = $"{LogTag} 확인 끝 — {(error is null ? run!.Kind.ToString() : "예외")}, 걸린 시간 {watch.ElapsedMilliseconds}ms, " +
                      $"로딩창 {(shown ? "표시함" : "표시 안 함")} → {next}";
        if (error is null)
        {
            FileLogger.Info(LogCategory.Update, line);
        }
        else
        {
            FileLogger.Error(LogCategory.Update, $"{line}: {error.GetType().Name}: {error.Message}");
        }

        return new AutoUpdateCheckResult(outcome, AutoUpdateSkipReason.None, run, watch.Elapsed, shown, error);
    }

    /// <summary>1초 뒤에도 엔진이 안 끝났으면 표시 요청(D21).</summary>
    private async Task WaitThenRequestShowAsync(Task engineTask, CancellationToken ct)
    {
        await _delay(LoadingDelay, ct).ConfigureAwait(false);
        if (!engineTask.IsCompleted && !ct.IsCancellationRequested)
            RequestShow($"{LoadingDelay.TotalSeconds:0}초 경과");
    }

    private void RequestShow(string reason)
    {
        if (Interlocked.Exchange(ref _showRequested, 1) == 1)
            return;
        FileLogger.Info(LogCategory.Update, $"{LogTag} 로딩창 표시 요청 — {reason}");
        Raise(ShowLoadingRequested, "표시");
    }

    private void Raise(EventHandler? handler, string what)
    {
        try
        {
            handler?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            // 창 쪽 실패가 확인 결과(정상 기동 여부)를 바꾸지 않게 한다.
            FileLogger.Warn(LogCategory.Update, $"{LogTag} 로딩창 {what} 처리기 예외(무시): {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>생략 로그 한 줄(INFO, D18 "OFF면 INFO 한 줄"). <c>App</c>이 확인 없이 곧바로 2단계로 갈 때도 이것을 부른다.</summary>
    /// <remarks>진단 기동은 <c>App</c>이 <c>INSTALL_RESULT</c>를 읽지 않으므로 입력 상세를 붙이지 않는다("없음"으로 오해하지 않게).</remarks>
    internal static void LogSkipped(AutoUpdateSkipReason reason, AutoUpdateCheckInput input) =>
        FileLogger.Info(LogCategory.Update,
            reason == AutoUpdateSkipReason.NotTargetLaunch
                ? $"{LogTag} 확인 안 함 — {DescribeSkip(reason)}"
                : $"{LogTag} 확인 안 함 — {DescribeSkip(reason)} ({input})");

    internal static string DescribeSkip(AutoUpdateSkipReason reason) =>
        reason switch
        {
            AutoUpdateSkipReason.NotTargetLaunch => "진단 인자 기동",
            AutoUpdateSkipReason.AutoUpdateOff => "자동 업데이트 OFF",
            AutoUpdateSkipReason.InstallResultPresent => "업데이트 직후 재기동(INSTALL_RESULT 있음) — 다음 기동부터 확인",
            _ => "-",
        };

    /// <summary>엔진 진행률을 넘기며, 버전 확인 다음 단계(새 버전 있음)에 들어서면 1초 전이라도 로딩창 표시를 요청한다(PRD §6.2-3).</summary>
    private sealed class ForwardingProgress : IProgress<UpdateProgress>
    {
        private readonly AutoUpdateCheck _owner;
        private readonly IProgress<UpdateProgress>? _inner;

        internal ForwardingProgress(AutoUpdateCheck owner, IProgress<UpdateProgress>? inner)
        {
            _owner = owner;
            _inner = inner;
        }

        public void Report(UpdateProgress value)
        {
            if (value is not null && value.Stage != UpdateStage.CheckingVersion)
                _owner.RequestShow("새 버전 — 내려받기 시작");
            _inner?.Report(value!);
        }
    }
}
