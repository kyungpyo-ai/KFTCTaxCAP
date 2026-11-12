using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Diagnostics;
using KFTCTaxCAP.Services.Settings;

namespace KFTCTaxCAP.Services.Update;

/// <summary>④ 완료 보고기 최종 결과(하네스·자체 검사가 <see cref="UpdateConfirmReporter.Completion"/>으로 받는다).</summary>
internal enum ConfirmReportOutcome
{
    /// <summary>완료 보고 대기 없음 — 할 일 없음.</summary>
    NothingPending,

    /// <summary><c>PENDING_VER</c> 형식 오류 → 삭제 + ERROR(④ 없음).</summary>
    InvalidPending,

    /// <summary>실행 버전 ≠ 목표(설치 실패·롤백) → 삭제 + ERROR(④ 없음, PRD §4.2 8단계).</summary>
    VersionMismatch,

    /// <summary>④ <c>000</c> → 삭제 + INFO.</summary>
    Confirmed,

    /// <summary>①이나 ④가 <c>respCode</c> ≠ <c>000</c>(서버가 명확히 거절) → 삭제 + ERROR, 재전송 멈춤.</summary>
    Rejected,

    /// <summary>앱 종료 등으로 재전송 도중 멈춤 — 대기는 남는다(다음 기동 때 이어서).</summary>
    Stopped,
}

/// <summary>
/// 새 버전 기동 시 ④ 완료 보고 + 백그라운드 재전송 + 정리(docs/app_update/PRD.md §4.2 8단계·④ 재전송·§7·§8, development_plan.md 계약 C1·P47-3).
///
/// <para><see cref="Start"/>는 바로 돌아오고 모든 일(레지스트리 읽기 포함)은 백그라운드(<c>Task.Run</c>)에서 한다 — 결제 소켓 서버 시작·UI를
/// 기다리게 하지 않는다. 순서:
/// <list type="number">
/// <item><c>INSTALL_RESULT</c>가 있으면 INFO(종료 코드 0)/ERROR 한 줄로 옮기고 삭제(D7).</item>
/// <item><c>PENDING_VER</c> 없음 → 끝. 형식 오류 → 삭제 + ERROR.</item>
/// <item>자기 버전 ≠ 목표 → ④ 없이 삭제 + ERROR("설치 실패 또는 롤백").</item>
/// <item>같으면 재전송 루프: 매 시도마다 설정을 다시 읽고(키오스크 고유번호 빈 값 → WARN 후 다음 간격) ① 새 토큰 → ④. <see cref="RtmsOutcome.IsSuccess"/> → 삭제 + INFO,
/// <see cref="RtmsOutcome.ServerAnswered"/>(거절, ①·④ 모두) → 삭제 + ERROR, 그 밖(응답 없음) → WARN + 다음 간격. <b>재전송은 서버 응답을 못 받았을 때만</b>.</item>
/// <item>멈춘 뒤(성공·거절·버전 불일치·형식 오류) 업데이트 파일 폴더 하위를 정리(실패는 WARN만).</item>
/// </list>
/// 간격: 즉시 → 1분 → 5분 → 30분 → 이후 1시간마다, 상한 없음(PRD §4.2). 간격 표는 생성자 인자(마지막 값을 계속 반복).</para>
/// 토큰은 시도마다 지역 변수로만 쓴다(필드에 남기지 않음). 재전송 중 예외는 잡아서 WARN 후 다음 간격.
/// </summary>
internal sealed class UpdateConfirmReporter : IDisposable
{
    /// <summary>PRD §4.2 재전송 간격 — 첫 시도는 즉시, 마지막 값(1시간)을 계속 반복.</summary>
    internal static readonly IReadOnlyList<TimeSpan> DefaultRetryDelays = new[]
    {
        TimeSpan.Zero, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(1),
    };

    private readonly Func<ShopSettings> _loadSettings;
    private readonly Func<string?, string> _resolveBaseUrl;
    private readonly Func<string, RtmsClient> _createClient;
    private readonly UpdatePendingStore _store;
    private readonly IReadOnlyList<TimeSpan> _retryDelays;
    private readonly IReadOnlyList<string> _cleanupDirectories;
    private readonly CancellationTokenSource _cts = new();
    private Task<ConfirmReportOutcome>? _completion;

    /// <summary>운영 보고기 — 설정 <see cref="ShopSettingsService"/>, 주소 <see cref="RtmsEndpoint.Resolve(string?)"/>, 현재 버전 <see cref="AppVersionInfo.AppVersion"/>,
    /// 정리 폴더 <c>%LOCALAPPDATA%\KFTCTaxCAP\update</c>·<c>%TEMP%\KFTCTaxCAP_update</c>.</summary>
    internal static UpdateConfirmReporter CreateDefault()
    {
        string current = RtmsVersion.TryFromAppVersion(AppVersionInfo.AppVersion, out RtmsVersion v) ? v.ToCode() : string.Empty;
        return new UpdateConfirmReporter(
            () => new ShopSettingsService().Load(), RtmsEndpoint.Resolve, current, new UpdatePendingStore(), DefaultRetryDelays,
            new[] { UpdatePackageExtractor.DefaultBaseDirectory, UpdaterHandoff.DefaultTempRoot });
    }

    /// <param name="loadSettings">시도마다 부른다(키오스크 고유번호·VAN Mode). 테스트는 값을 주입.</param>
    /// <param name="resolveBaseUrl">VAN Mode → 기준 주소.</param>
    /// <param name="currentVerCode">자기(실행 중) 버전 4자리. 빈 값·형식 오류면 대기가 있을 때 버전 불일치로 처리.</param>
    /// <param name="store">대기 저장소(테스트는 별도 하위 키).</param>
    /// <param name="retryDelays">시도 전 대기 간격 표(첫 값 = 첫 시도 전). 비면 안 됨. 마지막 값을 계속 반복.</param>
    /// <param name="cleanupDirectories">멈춘 뒤 하위를 지울 폴더들(폴더 자체는 남김).</param>
    /// <param name="createClient">기준 주소 → 클라이언트(null이면 <c>new RtmsClient(baseUrl)</c>).</param>
    internal UpdateConfirmReporter(
        Func<ShopSettings> loadSettings, Func<string?, string> resolveBaseUrl, string currentVerCode, UpdatePendingStore store,
        IReadOnlyList<TimeSpan> retryDelays, IReadOnlyList<string> cleanupDirectories, Func<string, RtmsClient>? createClient = null)
    {
        _loadSettings = loadSettings ?? throw new ArgumentNullException(nameof(loadSettings));
        _resolveBaseUrl = resolveBaseUrl ?? throw new ArgumentNullException(nameof(resolveBaseUrl));
        CurrentVerCode = currentVerCode ?? string.Empty;
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (retryDelays is null || retryDelays.Count == 0 || retryDelays.Any(d => d < TimeSpan.Zero))
            throw new ArgumentException("재전송 간격 표가 비었거나 음수가 있음", nameof(retryDelays));
        _retryDelays = retryDelays.ToArray();
        _cleanupDirectories = (cleanupDirectories ?? Array.Empty<string>()).ToArray();
        _createClient = createClient ?? (baseUrl => new RtmsClient(baseUrl));
    }

    internal string CurrentVerCode { get; }

    /// <summary>백그라운드 작업. <see cref="Start"/> 전에는 null.</summary>
    internal Task<ConfirmReportOutcome>? Completion => _completion;

    /// <summary>시도 번호(1부터) → 그 시도 전 대기 간격. 표의 마지막 값을 계속 반복한다.</summary>
    internal static TimeSpan GetDelayBeforeAttempt(IReadOnlyList<TimeSpan> retryDelays, int attempt)
    {
        if (attempt < 1)
            throw new ArgumentOutOfRangeException(nameof(attempt));
        return retryDelays[Math.Min(attempt - 1, retryDelays.Count - 1)];
    }

    /// <summary>
    /// 기동 때 한 번. 바로 돌아온다(백그라운드). 두 번째 호출은 무시.
    /// </summary>
    internal void Start()
    {
        if (_completion is not null)
            return;
        CancellationToken token = _cts.Token;
        _completion = Task.Run(() => RunAsync(token));
    }

    /// <summary>재전송 대기를 멈춘다(앱 종료 — <c>App.OnExit</c>). 대기 값은 남겨 다음 기동 때 이어서 보낸다. 기다리지 않는다.</summary>
    internal void Stop()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        Stop();
    }

    private async Task<ConfirmReportOutcome> RunAsync(CancellationToken ct)
    {
        try
        {
            return await RunCoreAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            FileLogger.Info(LogCategory.Update, "[완료 보고] 앱 종료로 멈춤 — 대기는 남김(다음 기동 때 이어서)");
            return ConfirmReportOutcome.Stopped;
        }
        catch (Exception ex)
        {
            // 백그라운드 예외로 앱이 죽지 않게(첫 단계 레지스트리 처리 등 루프 밖 예외).
            FileLogger.Error(LogCategory.Update, $"[완료 보고] 예외로 멈춤 — 대기는 남김: {ex.GetType().Name}: {ex.Message}");
            return ConfirmReportOutcome.Stopped;
        }
    }

    private async Task<ConfirmReportOutcome> RunCoreAsync(CancellationToken ct)
    {
        // 1) 로딩창 exe가 남긴 설치 결과를 앱 로그로 옮긴다(D7).
        InstallResultRecord? install = _store.ReadInstallResult();
        if (install is not null)
        {
            if (!install.IsWellFormed)
                FileLogger.Error(LogCategory.Update, $"[설치 결과] 로딩창 exe 기록 형식 오류 — {install}");
            else if (install.IsExitCodeZero)
                FileLogger.Info(LogCategory.Update, $"[설치 결과] 로딩창 exe 기록 — {install}");
            else
                FileLogger.Error(LogCategory.Update, $"[설치 결과] 설치 파일 실패 — {install}{install.UpdaterLogHint}");
            // 시작 경로(PENDING_TRIGGER, 계약 C24)도 함께 — 앱이 이 보고기 시작 전에 INSTALL_RESULT와 같이 읽어 뒀다.
            if (!_store.TryClearInstallResultAndTrigger(out string? clearError))
                FileLogger.Warn(LogCategory.Update, $"[설치 결과] 기록 삭제 실패: {clearError}");
        }

        // 2) 완료 보고 대기
        PendingRecord pending = _store.ReadPending();
        if (pending.Status == PendingStatus.None)
            return ConfirmReportOutcome.NothingPending;

        if (pending.Status == PendingStatus.Invalid)
        {
            FileLogger.Error(LogCategory.Update, $"[완료 보고] 대기 값 형식 오류 — 삭제, ④ 보내지 않음: {pending}");
            ClearPending(null);
            Cleanup();
            return ConfirmReportOutcome.InvalidPending;
        }

        string target = pending.VerCode!;

        // 3) 자기 버전 = 목표일 때만 ④(PRD §4.2 8단계 — 설치 실패·롤백을 완료로 보고하지 않는다)
        if (!string.Equals(CurrentVerCode, target, StringComparison.Ordinal))
        {
            FileLogger.Error(LogCategory.Update,
                $"[완료 보고] 설치 실패 또는 롤백 — 실행 버전 {UpdateEngine.Describe(CurrentVerCode) ?? "-"}, 목표 {UpdateEngine.Describe(target)}. " +
                $"④ 보내지 않고 대기 삭제. 설치 결과: {(install is null ? "기록 없음" : install.ToString() + install.UpdaterLogHint)}");
            ClearPending(target);
            Cleanup();
            return ConfirmReportOutcome.VersionMismatch;
        }

        FileLogger.Info(LogCategory.Update,
            $"[완료 보고] 새 버전 {UpdateEngine.Describe(target)} 기동 확인 — ④ 보고 시작(대기 기록 {pending.RawAt ?? "-"})");

        // 4) 재전송 루프(상한 없음)
        for (int attempt = 1; ; attempt++)
        {
            TimeSpan delay = GetDelayBeforeAttempt(_retryDelays, attempt);
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            AttemptResult result;
            try
            {
                result = await AttemptAsync(target, attempt, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = AttemptResult.Retry($"예외 {ex.GetType().Name}: {ex.Message}");
            }

            switch (result.Kind)
            {
                case AttemptKind.Confirmed:
                    FileLogger.Info(LogCategory.Update, $"[완료 보고] ④ 성공({attempt}번째 시도) — 목표 {UpdateEngine.Describe(target)}, 대기 삭제");
                    ClearPending(target);
                    Cleanup();
                    return ConfirmReportOutcome.Confirmed;

                case AttemptKind.Rejected:
                    FileLogger.Error(LogCategory.Update,
                        $"[완료 보고] 서버 거절로 멈춤({attempt}번째 시도) — {result.Detail} / 대기 삭제(재전송 안 함, PRD §4.2)");
                    ClearPending(target);
                    Cleanup();
                    return ConfirmReportOutcome.Rejected;

                default:
                    TimeSpan next = GetDelayBeforeAttempt(_retryDelays, attempt + 1);
                    FileLogger.Warn(LogCategory.Update,
                        $"[완료 보고] {attempt}번째 시도 실패 — {result.Detail} / 다음 시도 {DateTime.Now.Add(next):yyyy-MM-dd HH:mm:ss}({FormatDelay(next)} 뒤)");
                    break;
            }
        }
    }

    private async Task<AttemptResult> AttemptAsync(string target, int attempt, CancellationToken ct)
    {
        ShopSettings settings = _loadSettings();
        ConfirmRequest? request = UpdateIdentity.CreateConfirmRequest(settings.KioskId, target);
        if (request is null)
            return AttemptResult.Retry("키오스크 고유번호가 비어 있음(설정 후 다음 시도에서 보냄)");

        RtmsClient client = _createClient(_resolveBaseUrl(settings.VanMode));

        // ① 새 토큰 — 지역 변수로만(PRD §3.2 "완료 보고 직전")
        RtmsResult<TokenResponse> token = await client.IssueTokenAsync(ct).ConfigureAwait(false);
        if (token.Value is null)
        {
            return token.Outcome.ServerAnswered
                ? AttemptResult.Rejected($"① 거절 respCode={token.Outcome.RespCode} {token.Outcome.RespMessage}")
                : AttemptResult.Retry($"① {token.Outcome.Kind} — {token.Outcome.Detail ?? "-"}");
        }

        FileLogger.Info(LogCategory.Update, $"[완료 보고] {attempt}번째 시도 — ④ 전송, 목표 {UpdateEngine.Describe(target)}");
        RtmsOutcome outcome = await client.ConfirmAsync(token.Value.Token, request, ct).ConfigureAwait(false);
        if (outcome.IsSuccess)
            return AttemptResult.Confirmed();
        if (outcome.ServerAnswered)
            return AttemptResult.Rejected($"④ 거절 respCode={outcome.RespCode} {outcome.RespMessage}");
        return AttemptResult.Retry($"④ {outcome.Kind} — {outcome.Detail ?? "-"}");
    }

    /// <summary>
    /// 대기 종료 처리. CP1 L-2 — 엔진의 "이전 값 읽기 + 쓰기"·"원복"과 같은 잠금 안에서: 지금 값이 <paramref name="expectedVerCode"/>일 때만
    /// 지우고(형식 오류 대기는 지금도 형식 오류일 때만), 종료한 버전을 <see cref="UpdateCoordination.MarkPendingConcluded"/>로 남겨 엔진 원복이
    /// 되살리지 않게 한다(엔진이 그사이 새 목표를 써서 지우지 않은 경우에도 남긴다).
    /// </summary>
    private void ClearPending(string? expectedVerCode)
    {
        bool ok;
        string? error;
        lock (UpdateCoordination.Sync)
        {
            if (expectedVerCode is null)
            {
                PendingRecord now = _store.ReadPending();
                if (now.Status == PendingStatus.Invalid)
                {
                    ok = _store.TryClearPending(out error);
                }
                else
                {
                    ok = now.Status == PendingStatus.None;
                    error = ok ? null : $"대기 값이 바뀜({now}) — 지우지 않음";
                }
            }
            else
            {
                ok = _store.TryClearPendingIf(expectedVerCode, out error);
                UpdateCoordination.MarkPendingConcluded(_store.KeyPath, expectedVerCode);
            }
        }
        if (!ok)
            FileLogger.Warn(LogCategory.Update, $"[완료 보고] 대기 삭제 안 함/실패: {error}");
    }

    /// <summary>다시 정리 간격(2026-11-11 사용자 결정 — 로딩창 exe가 끝난 뒤 정리).</summary>
    internal static TimeSpan CleanupRetryInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>다시 정리를 시도하는 최대 시간 — 로딩창 exe의 새 앱 준비 대기(60초 + 뮤텍스 뒤 10초)보다 길게.</summary>
    internal static TimeSpan CleanupRetryWindow { get; set; } = TimeSpan.FromSeconds(90);

    /// <summary>하네스용 — 마지막 다시 정리 작업(없으면 null).</summary>
    internal Task? CleanupRetryTask { get; private set; }

    /// <summary>
    /// 업데이트 파일 정리(PRD §8). CP1 L-2 — 같은 프로세스에서 엔진이 실행 중(또는 핸드오프 뒤 종료 대기)이면 그 엔진의 파일이 섞여 있으므로
    /// 건너뛴다(다음 ④ 종료 때 정리). 정리하는 동안은 잠금을 쥐어 엔진이 시작하지 못하게 한다.
    /// <para>2026-11-11 사용자 결정: 로딩창 exe 사본(<c>%TEMP%\KFTCTaxCAP_update\…\KFTCTaxCAP.Updater.exe</c>)은 새 앱이 화면 준비 신호를 보낼 때까지
    /// 실행 중이라 ④ 직후 첫 정리에서 지워지지 않는 것이 정상이다. 그래서 첫 정리에서 못 지운 폴더는 INFO만 남기고, 백그라운드에서
    /// <see cref="CleanupRetryInterval"/>마다 <see cref="CleanupRetryWindow"/> 동안 다시 지운다(로딩창 exe가 끝난 뒤 정리). 그래도 남으면 그때 WARN
    /// (다음 업데이트의 정리가 지운다). ④ 결과(<see cref="Completion"/>)는 다시 정리를 기다리지 않는다.</para>
    /// </summary>
    private void Cleanup()
    {
        List<string> failed = CleanupOnce(_cleanupDirectories, out IReadOnlyList<string> errors, out bool skipped);
        if (skipped || failed.Count == 0)
            return;

        FileLogger.Info(LogCategory.Update,
            $"[완료 보고] 업데이트 파일 정리 — 아직 사용 중인 파일이 있어(로딩창 exe 실행 중일 수 있음) 끝난 뒤 다시 정리, 최대 {FormatDelay(CleanupRetryWindow)}: {string.Join(" / ", errors)}");
        CleanupRetryTask = Task.Run(() => RetryCleanupAsync(failed, _cts.Token));
    }

    private async Task RetryCleanupAsync(List<string> directories, CancellationToken ct)
    {
        try
        {
            DateTime deadline = DateTime.UtcNow + CleanupRetryWindow;
            IReadOnlyList<string> lastErrors = Array.Empty<string>();
            for (int attempt = 2; ; attempt++)
            {
                await Task.Delay(CleanupRetryInterval, ct).ConfigureAwait(false);
                directories = CleanupOnce(directories, out lastErrors, out bool skipped);
                if (skipped)
                    return;
                if (directories.Count == 0)
                {
                    FileLogger.Info(LogCategory.Update, $"[완료 보고] 업데이트 파일 다시 정리 완료({attempt}번째 시도)");
                    return;
                }
                if (DateTime.UtcNow >= deadline)
                    break;
            }
            FileLogger.Warn(LogCategory.Update,
                $"[완료 보고] 업데이트 파일 정리 일부 실패(무시 — 다음 업데이트 때 정리): {string.Join(" / ", lastErrors)}");
        }
        catch (OperationCanceledException)
        {
            FileLogger.Info(LogCategory.Update, "[완료 보고] 앱 종료로 업데이트 파일 다시 정리 멈춤 — 다음 업데이트 때 정리");
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.Update, $"[완료 보고] 업데이트 파일 다시 정리 중 예외(무시): {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>폴더들의 하위를 한 번 지운다. 못 지운 폴더 목록을 돌려준다. 엔진 실행 중이면 아무것도 하지 않고 <paramref name="skipped"/>=true.</summary>
    private static List<string> CleanupOnce(IReadOnlyList<string> directories, out IReadOnlyList<string> errors, out bool skipped)
    {
        var failed = new List<string>();
        var allErrors = new List<string>();
        errors = allErrors;
        lock (UpdateCoordination.Sync)
        {
            if (UpdateCoordination.IsEngineActive)
            {
                FileLogger.Info(LogCategory.Update, "[완료 보고] 업데이트 엔진 실행 중 — 업데이트 파일 정리 건너뜀");
                skipped = true;
                return failed;
            }

            skipped = false;
            foreach (string directory in directories)
            {
                if (UpdatePackageExtractor.TryDeleteChildren(directory, out IReadOnlyList<string> dirErrors))
                {
                    FileLogger.Info(LogCategory.Update, $"[완료 보고] 업데이트 파일 정리 — {directory}");
                }
                else
                {
                    failed.Add(directory);
                    allErrors.AddRange(dirErrors);
                }
            }
        }
        return failed;
    }

    private static string FormatDelay(TimeSpan delay) =>
        delay.TotalHours >= 1 ? $"{delay.TotalHours:0.#}시간"
        : delay.TotalMinutes >= 1 ? $"{delay.TotalMinutes:0.#}분"
        : $"{delay.TotalSeconds:0.#}초";

    private enum AttemptKind
    {
        Confirmed,
        Rejected,
        Retry,
    }

    private readonly struct AttemptResult
    {
        private AttemptResult(AttemptKind kind, string detail)
        {
            Kind = kind;
            Detail = detail;
        }

        internal AttemptKind Kind { get; }
        internal string Detail { get; }

        internal static AttemptResult Confirmed() => new(AttemptKind.Confirmed, "000");
        internal static AttemptResult Rejected(string detail) => new(AttemptKind.Rejected, detail);
        internal static AttemptResult Retry(string detail) => new(AttemptKind.Retry, detail);
    }
}
