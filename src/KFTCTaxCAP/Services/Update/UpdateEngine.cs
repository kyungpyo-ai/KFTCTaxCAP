using System;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Diagnostics;
using KFTCTaxCAP.Services.Settings;

namespace KFTCTaxCAP.Services.Update;

/// <summary>업데이트 목표 — 최신(①→②→<c>latestProgVerCode</c>) 또는 지정 4자리(① 뒤 ② 건너뜀). 계약 C5.</summary>
internal sealed class UpdateTarget
{
    private UpdateTarget(string? verCode) => VerCode = verCode;

    /// <summary>최신 버전.</summary>
    internal static UpdateTarget Latest { get; } = new(null);

    /// <summary>지정 버전 4자리(숫자 4자리가 아니면 <see cref="ArgumentException"/>).</summary>
    internal static UpdateTarget Specific(string verCode)
    {
        if (!RtmsVersion.TryParseCode(verCode, out _))
            throw new ArgumentException($"버전 코드가 숫자 4자리가 아님: \"{verCode}\"", nameof(verCode));
        return new UpdateTarget(verCode);
    }

    internal bool IsLatest => VerCode is null;

    /// <summary>지정 버전 4자리. 최신이면 null.</summary>
    internal string? VerCode { get; }

    public override string ToString() => IsLatest ? "latest" : VerCode!;
}

/// <summary>엔진 진행 단계(계약 C5 — Phase 49 로딩창이 그대로 쓴다).</summary>
internal enum UpdateStage
{
    /// <summary>키오스크 고유번호 확인 → ① 토큰 → (②) 버전 확인.</summary>
    CheckingVersion,

    /// <summary>③ 다운로드(바이트 진행률 함께).</summary>
    Downloading,

    /// <summary>크기·해시 검증.</summary>
    Verifying,

    /// <summary>압축 해제 + 완료 보고 대기 기록.</summary>
    Preparing,

    /// <summary>로딩창 exe 핸드오프(준비됨 대기).</summary>
    StartingInstall,
}

/// <summary>진행률 한 건.</summary>
internal sealed class UpdateProgress
{
    internal UpdateProgress(UpdateStage stage, string? targetVerCode, long? receivedBytes, long? totalBytes)
    {
        Stage = stage;
        TargetVerCode = targetVerCode;
        ReceivedBytes = receivedBytes;
        TotalBytes = totalBytes;
    }

    internal UpdateStage Stage { get; }

    /// <summary>목표 4자리(최신 모드에서 ② 전이면 null).</summary>
    internal string? TargetVerCode { get; }

    /// <summary><see cref="UpdateStage.Downloading"/>일 때 받은 바이트. 그 밖 null.</summary>
    internal long? ReceivedBytes { get; }

    /// <summary>전체 바이트(서버가 <c>Content-Length</c>를 안 주면 null).</summary>
    internal long? TotalBytes { get; }
}

/// <summary>엔진 결과 종류(계약 C5).</summary>
internal enum UpdateRunResultKind
{
    /// <summary>로딩창 exe가 준비됨을 보냄 — <b>호출자가 UI 스레드에서 앱을 종료해야 한다</b>.</summary>
    HandedOff,

    /// <summary>키오스크 고유번호 빈 값 — 요청 0건(PRD §3.5·§7).</summary>
    NoKioskId,

    /// <summary>지정 목표 = 현재 버전(PRD §9 #10 — 요청 0건).</summary>
    SameVersion,

    /// <summary>최신 모드에서 <c>latestProgVerCode</c> ≤ 현재 버전 — 받을 것 없음(PRD §3.3 "최신 판정").</summary>
    NoNewerVersion,

    /// <summary>①②③ 중 <c>respCode</c> ≠ <c>000</c>(재시도 없음, PRD §3.1.1).</summary>
    Rejected,

    /// <summary>응답 형식 오류.</summary>
    Malformed,

    NetworkError,

    Timeout,

    /// <summary>크기·해시 불일치(PRD §3.4·§7).</summary>
    VerificationFailed,

    /// <summary>압축 해제 실패(계약 C4).</summary>
    ExtractFailed,

    /// <summary>완료 보고 대기(<c>PENDING_VER</c>) 기록 실패 — 핸드오프하지 않음(재기동한 새 앱이 ④를 보낼 근거가 없으므로).</summary>
    PendingWriteFailed,

    /// <summary>로딩창 exe 핸드오프 실패(D5 — 현재 버전 유지, 대기 원복).</summary>
    HandoffFailed,
}

/// <summary>엔진 실행 결과.</summary>
internal sealed class UpdateRunResult
{
    internal UpdateRunResult(
        UpdateRunResultKind kind, string message, string currentVerCode, string? targetVerCode, string? failedApi = null,
        RtmsOutcome? outcome = null, DownloadVerification? verification = null, UpdateExtractResult? extract = null,
        HandoffResult? handoff = null)
    {
        Kind = kind;
        Message = message;
        CurrentVerCode = currentVerCode;
        TargetVerCode = targetVerCode;
        FailedApi = failedApi;
        Outcome = outcome;
        Verification = verification;
        Extract = extract;
        Handoff = handoff;
    }

    internal UpdateRunResultKind Kind { get; }

    /// <summary>호출자가 앱을 종료해야 하는가.</summary>
    internal bool IsHandedOff => Kind == UpdateRunResultKind.HandedOff;

    /// <summary>한 줄 설명(로그·화면 참고용 — 화면 문구는 Phase 48이 정한다).</summary>
    internal string Message { get; }

    internal string CurrentVerCode { get; }

    /// <summary>목표 4자리(최신 모드에서 ② 전 실패면 null).</summary>
    internal string? TargetVerCode { get; }

    /// <summary>실패한 API(<c>①</c>·<c>②</c>·<c>③</c>) — API 결과 실패일 때만.</summary>
    internal string? FailedApi { get; }

    /// <summary>API 실패 결과(<see cref="RtmsOutcome.RespMessage"/> 등 — 화면이 <c>respMessage</c>를 그대로 보일 때 쓴다).</summary>
    internal RtmsOutcome? Outcome { get; }

    internal DownloadVerification? Verification { get; }

    internal UpdateExtractResult? Extract { get; }

    /// <summary>핸드오프 결과(성공이면 인자·사본 경로 — 하네스가 계약 C2를 대조한다).</summary>
    internal HandoffResult? Handoff { get; }

    public override string ToString() =>
        $"{Kind} 현재 {CurrentVerCode} 목표 {TargetVerCode ?? "-"}{(FailedApi is null ? string.Empty : " API " + FailedApi)} — {Message}";
}

/// <summary>
/// 업데이트 적용 엔진(docs/app_update/PRD.md §4.2 1~4단계, development_plan.md 계약 C5·P47-2). WPF를 참조하지 않는다.
///
/// <para>순서(고정): 키오스크 고유번호 확인 → ① 토큰(실행마다 새로) → (최신이면 ②) → ③ 다운로드 → <see cref="DownloadVerifier"/> →
/// 압축 해제(계약 C4) → <c>PENDING_VER</c> 기록(계약 C1) → 로딩창 exe 핸드오프(계약 C2) → 준비됨. 검증·압축 해제가 실패하면 대기를 쓰지 않는다.
/// 핸드오프가 실패하면 대기를 기록 전 상태로 되돌린다(없었으면 삭제). <c>respCode</c> ≠ <c>000</c>이면 그 자리에서 끝(재시도 없음).</para>
/// <para><b>엔진은 앱을 종료하지 않는다</b> — <see cref="UpdateRunResultKind.HandedOff"/>를 받은 호출자가 UI 스레드에서 종료한다. 핸드오프가 성공한
/// 뒤에는 엔진이 다른 일을 하지 않는다(대기 삭제 금지 — 새 앱이 지운다).</para>
/// 호출자 취소는 <see cref="OperationCanceledException"/>(대기를 이미 썼으면 되돌린 뒤).
/// </summary>
internal sealed class UpdateEngine
{
    private readonly Func<ShopSettings> _loadSettings;
    private readonly Func<string?, string> _resolveBaseUrl;
    private readonly Func<string, RtmsClient> _createClient;
    private readonly UpdatePackageExtractor _extractor;
    private readonly UpdatePendingStore _pendingStore;
    private readonly UpdaterHandoff _handoff;
    private readonly Func<DateTime> _clock;
    private int _running;

    /// <summary>
    /// 운영 엔진 — 설정은 <see cref="ShopSettingsService"/>, 주소는 <see cref="RtmsEndpoint.Resolve(string?)"/>, 현재 버전은
    /// <see cref="AppVersionInfo.AppVersion"/>, 압축 해제·대기·핸드오프는 운영 기본값.
    /// </summary>
    internal static UpdateEngine CreateDefault()
    {
        if (!RtmsVersion.TryFromAppVersion(AppVersionInfo.AppVersion, out RtmsVersion current))
            throw new InvalidOperationException($"앱 버전 '{AppVersionInfo.AppVersion}'을 RTMS 4자리로 바꿀 수 없음(PRD §2 제약)");
        return new UpdateEngine(
            () => new ShopSettingsService().Load(), RtmsEndpoint.Resolve, current.ToCode(),
            new UpdatePackageExtractor(), new UpdatePendingStore(), new UpdaterHandoff());
    }

    /// <param name="loadSettings">실행마다 부른다 — <c>KioskId</c>·<c>VanMode</c>(테스트는 값을 주입, 실제 설정을 바꾸지 않음).</param>
    /// <param name="resolveBaseUrl">VAN Mode → 기준 주소(운영 <see cref="RtmsEndpoint.Resolve(string?)"/>).</param>
    /// <param name="currentVerCode">현재(실행 중) 버전 4자리.</param>
    /// <param name="createClient">기준 주소 → 클라이언트. null이면 <c>new RtmsClient(baseUrl)</c>(운영 시간 제한).</param>
    /// <param name="clock">대기 기록 시각(null이면 <see cref="DateTime.Now"/>).</param>
    internal UpdateEngine(
        Func<ShopSettings> loadSettings, Func<string?, string> resolveBaseUrl, string currentVerCode,
        UpdatePackageExtractor extractor, UpdatePendingStore pendingStore, UpdaterHandoff handoff,
        Func<string, RtmsClient>? createClient = null, Func<DateTime>? clock = null)
    {
        if (!RtmsVersion.TryParseCode(currentVerCode, out _))
            throw new ArgumentException($"현재 버전 코드가 숫자 4자리가 아님: \"{currentVerCode}\"", nameof(currentVerCode));
        _loadSettings = loadSettings ?? throw new ArgumentNullException(nameof(loadSettings));
        _resolveBaseUrl = resolveBaseUrl ?? throw new ArgumentNullException(nameof(resolveBaseUrl));
        CurrentVerCode = currentVerCode;
        _extractor = extractor ?? throw new ArgumentNullException(nameof(extractor));
        _pendingStore = pendingStore ?? throw new ArgumentNullException(nameof(pendingStore));
        _handoff = handoff ?? throw new ArgumentNullException(nameof(handoff));
        _createClient = createClient ?? (baseUrl => new RtmsClient(baseUrl));
        _clock = clock ?? (() => DateTime.Now);
    }

    internal string CurrentVerCode { get; }

    /// <summary>
    /// 업데이트 한 번(계약 C5). 같은 엔진에서 동시에 두 번 부르면 <see cref="InvalidOperationException"/>.
    /// </summary>
    /// <param name="relaunchInTray">설치 뒤 새 앱을 트레이로 띄울지(<c>--mode tray</c>) — 지금 앱의 기동 모드를 넘긴다.</param>
    /// <param name="trigger">
    /// 시작 경로(계약 C24) — 대기 기록 때 <c>PENDING_TRIGGER</c>로 함께 남긴다. 업데이트 창은 <see cref="UpdateTrigger.Manual"/>, 기동 자동 확인은
    /// <see cref="UpdateTrigger.Auto"/>. 기본값(<see cref="UpdateTrigger.Unspecified"/>)은 값을 지운다(새 앱은 지금처럼 카드).
    /// </param>
    internal async Task<UpdateRunResult> RunAsync(
        UpdateTarget target, bool relaunchInTray, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken,
        UpdateTrigger trigger = UpdateTrigger.Unspecified)
    {
        if (target is null)
            throw new ArgumentNullException(nameof(target));
        if (Interlocked.Exchange(ref _running, 1) == 1)
            throw new InvalidOperationException("업데이트가 이미 진행 중");

        // CP1 L-2 — 같은 프로세스의 ④ 보고기 정리가 이 실행의 파일을 지우지 않게 실행 표시를 켠다(UpdateCoordination 주석).
        // 실제 핸드오프에 성공하면 표시를 끄지 않는다 — 곧 앱이 끝나고, 설치 파일·로딩창 exe 사본이 쓰이는 중이므로.
        UpdateCoordination.EnterEngine();
        bool keepEngineMark = false;
        try
        {
            UpdateRunResult result = await RunCoreAsync(target, relaunchInTray, trigger, progress, cancellationToken).ConfigureAwait(false);
            keepEngineMark = result.IsHandedOff && result.Handoff is { RecordedOnly: false };
            return result;
        }
        finally
        {
            if (!keepEngineMark)
                UpdateCoordination.ExitEngine();
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task<UpdateRunResult> RunCoreAsync(
        UpdateTarget target, bool relaunchInTray, UpdateTrigger trigger, IProgress<UpdateProgress>? progress, CancellationToken ct)
    {
        string current = CurrentVerCode;
        FileLogger.Info(LogCategory.Update,
            $"[업데이트] 시작 — 목표 {Describe(target.VerCode) ?? "최신"}, 현재 {Describe(current)}, 재실행 {(relaunchInTray ? "tray" : "normal")}" +
            $", 시작 경로 {UpdatePendingStore.ToText(trigger) ?? "-"}");
        progress?.Report(new UpdateProgress(UpdateStage.CheckingVersion, target.VerCode, null, null));

        // 0) 키오스크 고유번호(PRD §3.5 — 비었으면 업데이트 자체를 시작하지 않는다)
        ShopSettings settings = _loadSettings();
        if (UpdateIdentity.ToPosUniqueNo(settings.KioskId) is null)
        {
            return Finish(new UpdateRunResult(UpdateRunResultKind.NoKioskId,
                "키오스크 고유번호가 비어 있어 시작하지 않음(PRD §3.5·§7)", current, target.VerCode));
        }

        // 지정 목표가 현재와 같으면 요청 없이 끝(PRD §9 #10 제안 — 재설치는 수동 설치 파일로)
        if (!target.IsLatest && target.VerCode == current)
        {
            return Finish(new UpdateRunResult(UpdateRunResultKind.SameVersion,
                $"목표 버전 {Describe(current)}이 현재 버전과 같음", current, target.VerCode));
        }

        string baseUrl = _resolveBaseUrl(settings.VanMode);
        RtmsClient client = _createClient(baseUrl);

        // 1) ① 토큰 — 실행마다 새로 발급, 지역 변수로만(PRD §3.2)
        RtmsResult<TokenResponse> token = await client.IssueTokenAsync(ct).ConfigureAwait(false);
        if (token.Value is null)
            return Finish(FromOutcome("①", token.Outcome, current, target.VerCode));

        // 2) ② 버전 확인(최신일 때만)
        string targetCode;
        if (target.IsLatest)
        {
            RtmsResult<VersionResponse> version = await client.GetVersionAsync(token.Value.Token, current, ct).ConfigureAwait(false);
            if (version.Value is null)
                return Finish(FromOutcome("②", version.Outcome, current, null));
            targetCode = version.Value.LatestVerCode;
            if (string.CompareOrdinal(targetCode, current) <= 0)
            {
                return Finish(new UpdateRunResult(UpdateRunResultKind.NoNewerVersion,
                    $"최신 버전 {Describe(targetCode)} — 현재 {Describe(current)}보다 높지 않음", current, targetCode));
            }
            FileLogger.Info(LogCategory.Update, $"[업데이트] 목표 결정 — 최신 {Describe(targetCode)}");
        }
        else
        {
            targetCode = target.VerCode!;
        }

        // 3) ③ 다운로드
        progress?.Report(new UpdateProgress(UpdateStage.Downloading, targetCode, 0, null));
        IProgress<(long received, long? total)>? byteProgress = progress is null
            ? null
            : new InlineProgress<(long received, long? total)>(p => progress.Report(new UpdateProgress(UpdateStage.Downloading, targetCode, p.received, p.total)));
        FileLogger.Info(LogCategory.Update, $"[업데이트] ③ 다운로드 — 목표 {Describe(targetCode)}");
        RtmsResult<DownloadParts> download = await client.DownloadAsync(token.Value.Token, targetCode, byteProgress, ct).ConfigureAwait(false);
        if (download.Value is null)
            return Finish(FromOutcome("③", download.Outcome, current, targetCode));

        // 4) 검증
        progress?.Report(new UpdateProgress(UpdateStage.Verifying, targetCode, null, null));
        DownloadVerification verification = DownloadVerifier.Verify(download.Value);
        if (!verification.IsValid)
        {
            return Finish(new UpdateRunResult(UpdateRunResultKind.VerificationFailed,
                $"내려받은 파일이 올바르지 않음 — {verification.Failure}", current, targetCode, verification: verification));
        }

        ct.ThrowIfCancellationRequested();

        // 5) 압축 해제(검증 통과 뒤에만)
        progress?.Report(new UpdateProgress(UpdateStage.Preparing, targetCode, null, null));
        UpdateExtractResult extract = _extractor.Extract(download.Value.File, targetCode);
        download = null!; // 응답 버퍼를 더 붙잡지 않는다(x86 메모리 — 핸드오프 대기 동안 GC 가능).
        if (!extract.IsSuccess)
        {
            return Finish(new UpdateRunResult(UpdateRunResultKind.ExtractFailed,
                $"압축 해제 실패({extract.Failure}) — {extract.Message}", current, targetCode, verification: verification, extract: extract));
        }

        // CP1 L-5 — 압축 해제 뒤·대기 기록 전 취소면 푼 폴더를 남기지 않는다.
        if (ct.IsCancellationRequested)
        {
            FileLogger.Info(LogCategory.Update, $"[업데이트] 압축 해제 뒤 취소 — {Describe(targetCode)} 폴더 삭제, 대기 기록 안 함");
            _extractor.TryDeleteTarget(targetCode);
            ct.ThrowIfCancellationRequested();
        }

        // 6) 완료 보고 대기 기록 — 반드시 핸드오프 전(재기동한 새 앱이 ④를 보낼 근거). 이전 값은 실패 시 되돌리려고 기억한다.
        //    이전 값 읽기와 쓰기는 보고기의 "비교 후 삭제"와 섞이지 않게 같은 잠금 안에서 한다(CP1 L-2).
        PendingRecord previous;
        bool written;
        string? writeError;
        lock (UpdateCoordination.Sync)
        {
            previous = _pendingStore.ReadPending();
            written = _pendingStore.TryWritePending(targetCode, _clock(), trigger, out writeError);
        }
        if (!written)
        {
            FileLogger.Error(LogCategory.Update, $"[업데이트] 완료 보고 대기 기록 실패 — 핸드오프하지 않음: {writeError}");
            _extractor.TryDeleteTarget(targetCode);
            return Finish(new UpdateRunResult(UpdateRunResultKind.PendingWriteFailed,
                $"완료 보고 대기 기록 실패 — {writeError}", current, targetCode, verification: verification, extract: extract));
        }
        FileLogger.Info(LogCategory.Update,
            $"[업데이트] 완료 보고 대기 기록 — PENDING_VER={targetCode} ({Describe(targetCode)}), PENDING_TRIGGER={UpdatePendingStore.ToText(trigger) ?? "(지움)"}" +
            (previous.Status == PendingStatus.None ? string.Empty : $", 이전 값 {previous}"));

        // 7) 핸드오프
        progress?.Report(new UpdateProgress(UpdateStage.StartingInstall, targetCode, null, null));
        HandoffResult handoff;
        try
        {
            // 현재 버전은 로딩창 exe 부제용(--current, Phase 49 계약 C12).
            handoff = await _handoff.HandOffAsync(new HandoffRequest(extract.SetupPath!, targetCode, relaunchInTray, current), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            RestorePending(previous, targetCode, "취소");
            _extractor.TryDeleteTarget(targetCode);
            throw;
        }

        if (!handoff.IsSuccess)
        {
            RestorePending(previous, targetCode, "핸드오프 실패");
            _extractor.TryDeleteTarget(targetCode);
            return Finish(new UpdateRunResult(UpdateRunResultKind.HandoffFailed,
                $"로딩창 exe를 띄우지 못해 업데이트를 취소함({handoff.Failure}) — {handoff.Message}", current, targetCode,
                verification: verification, extract: extract, handoff: handoff));
        }

        return Finish(new UpdateRunResult(UpdateRunResultKind.HandedOff,
            handoff.RecordedOnly ? "핸드오프 인자 기록(실행 안 함)" : "로딩창 exe 준비됨 — 앱 종료 필요", current, targetCode,
            verification: verification, extract: extract, handoff: handoff));
    }

    /// <summary>
    /// 핸드오프 실패·취소 뒤 대기를 기록 전 값으로 되돌린다(계약 C1). CP1 L-2 — 잠금 안에서 ① 지금 값이 이 실행이 쓴
    /// <paramref name="targetCode"/>가 아니면 손대지 않고(다른 쪽이 바꿈), ② 이전 값을 ④ 보고기가 이미 종료 처리했으면 되살리지 않고 삭제한다.
    /// </summary>
    private void RestorePending(PendingRecord previous, string targetCode, string reason)
    {
        bool ok;
        string? error;
        string action;
        lock (UpdateCoordination.Sync)
        {
            PendingRecord now = _pendingStore.ReadPending();
            if (now.Status != PendingStatus.Valid || now.VerCode != targetCode)
            {
                FileLogger.Error(LogCategory.Update,
                    $"[업데이트] {reason} — 완료 보고 대기가 이미 바뀜({now}) — 원복하지 않음, 현재 버전 유지");
                return;
            }

            if (previous.Status != PendingStatus.None && UpdateCoordination.IsPendingConcluded(_pendingStore.KeyPath, previous.VerCode))
            {
                ok = _pendingStore.TryClearPending(out error);
                action = $"삭제(이전 값 {previous.VerCode}은 완료 보고가 이미 끝나 되살리지 않음)";
            }
            else
            {
                ok = _pendingStore.TryRestorePending(previous, out error);
                action = previous.Status == PendingStatus.None ? "삭제" : $"원복({previous})";
            }
        }

        if (ok)
        {
            FileLogger.Error(LogCategory.Update, $"[업데이트] {reason} — 완료 보고 대기 {targetCode} {action}, 현재 버전 유지");
        }
        else
        {
            FileLogger.Error(LogCategory.Update, $"[업데이트] {reason} — 완료 보고 대기 {targetCode} 정리 실패: {error}");
        }
    }

    private static UpdateRunResult FromOutcome(string api, RtmsOutcome outcome, string current, string? target)
    {
        UpdateRunResultKind kind = outcome.Kind switch
        {
            RtmsOutcomeKind.Rejected => UpdateRunResultKind.Rejected,
            RtmsOutcomeKind.Malformed => UpdateRunResultKind.Malformed,
            RtmsOutcomeKind.Timeout => UpdateRunResultKind.Timeout,
            _ => UpdateRunResultKind.NetworkError,
        };
        string message = outcome.Kind == RtmsOutcomeKind.Rejected
            ? $"{api} 거절 respCode={outcome.RespCode} {outcome.RespMessage}"
            : $"{api} {outcome.Kind} — {outcome.Detail ?? outcome.RespMessage ?? "-"}";
        return new UpdateRunResult(kind, message, current, target, failedApi: api, outcome: outcome);
    }

    private static UpdateRunResult Finish(UpdateRunResult result)
    {
        string line = $"[업데이트] 결과 {result.Kind} — 현재 {Describe(result.CurrentVerCode)}, 목표 {Describe(result.TargetVerCode) ?? "-"}: {result.Message}";
        switch (result.Kind)
        {
            case UpdateRunResultKind.HandedOff:
            case UpdateRunResultKind.NoNewerVersion:
                FileLogger.Info(LogCategory.Update, line);
                break;
            case UpdateRunResultKind.NoKioskId:
            case UpdateRunResultKind.SameVersion:
                FileLogger.Warn(LogCategory.Update, line);
                break;
            default:
                FileLogger.Error(LogCategory.Update, line);
                break;
        }
        return result;
    }

    /// <summary>4자리 + <c>x.y.z</c> 표기(예: <c>0104(1.0.4)</c>). null이면 null.</summary>
    internal static string? Describe(string? verCode) =>
        verCode is null ? null
        : RtmsVersion.TryParseCode(verCode, out RtmsVersion v) ? $"{verCode}({v.ToDisplay()})" : verCode;

    /// <summary>
    /// 동기 보고 <see cref="IProgress{T}"/> — <see cref="Progress{T}"/>는 만든 스레드의 SynchronizationContext로 넘기므로 엔진 안에서는 쓰지 않는다
    /// (호출자가 넘긴 진행률 객체가 스레드 전환을 맡는다).
    /// </summary>
    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _report;
        internal InlineProgress(Action<T> report) => _report = report;
        public void Report(T value) => _report(value);
    }
}
