using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Diagnostics;
using KFTCTaxCAP.Services.Update;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary>리더기 ④ 완료 보고 최종 결과.</summary>
    internal enum ReaderConfirmOutcome
    {
        /// <summary>④ <c>000</c>.</summary>
        Confirmed,

        /// <summary>①이나 ④가 응답을 줬지만 <c>000</c>이 아님(깨진 JSON에서 읽은 거절 코드 포함 — 앱 업데이트 PRD §3.1.1 2-1) — 재전송 멈춤.</summary>
        Rejected,

        /// <summary>같은 리더기의 새 업데이트로 대체됐거나 앱이 종료돼 멈춤(<see cref="ReaderFirmwareConfirmReporter.Stop"/>) — 디스크에 남기지 않는다(재시작하면 버려짐).</summary>
        Stopped,
    }

    /// <summary>
    /// 리더기 펌웨어 ④ 완료 보고 + 백그라운드 재전송(docs/reader_update/PRD.md §4.1, development_plan.md 추가 확정 "④ 재전송"). 규칙은 앱 업데이트의
    /// <see cref="UpdateConfirmReporter"/>와 같다 — 시도마다 설정(키오스크 고유번호·VAN Mode)을 다시 읽고 ① 새 토큰 → ④, 성공이면 끝, 서버가 응답했는데 <c>000</c>이 아니면
    /// (<see cref="RtmsOutcome.ServerAnswered"/> — 깨진 거절 응답 포함) 멈춤, 응답을 못 받았을 때만 다음 간격(즉시·1분·5분·30분·이후 1시간,
    /// <see cref="UpdateConfirmReporter.DefaultRetryDelays"/>)에 다시 보낸다. 다른 점: <b>대기를 디스크(레지스트리)에 남기지 않고</b>, 앱 수명 보관소
    /// (<see cref="ReaderFirmwareConfirmHolder"/>, 리더기별 1개)가 들고 있다가 같은 리더기의 새 업데이트나 앱 종료 때 <see cref="Stop"/>한다(계약 C22 — 업데이트 창을 닫아도 계속).
    /// 첫 시도 결과는 <see cref="FirstAttempt"/>로 기다릴 수 있다(서비스가 진행 카드 4단계에서 기다림). 앱 업데이트 보고기·대기 저장소(<c>UpdatePendingStore</c>)는 쓰지 않는다.
    /// </summary>
    internal sealed class ReaderFirmwareConfirmReporter
    {
        private readonly RtmsProgram _program;
        private readonly string _targetVerCode;
        private readonly Func<string?> _loadKioskId;
        private readonly Func<RtmsClient> _createClient;
        private readonly IReadOnlyList<TimeSpan> _retryDelays;
        private readonly string _tag;
        private readonly CancellationTokenSource _cts = new();
        private readonly TaskCompletionSource<ReaderConfirmOutcome?> _firstAttempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task<ReaderConfirmOutcome>? _completion;
        private string _stopReason = "멈춤 요청";

        internal ReaderFirmwareConfirmReporter(RtmsProgram program, string targetVerCode, Func<string?> loadKioskId, Func<RtmsClient> createClient,
            IReadOnlyList<TimeSpan> retryDelays, string tag)
        {
            _program = program ?? throw new ArgumentNullException(nameof(program));
            _targetVerCode = targetVerCode ?? throw new ArgumentNullException(nameof(targetVerCode));
            _loadKioskId = loadKioskId ?? throw new ArgumentNullException(nameof(loadKioskId));
            _createClient = createClient ?? throw new ArgumentNullException(nameof(createClient));
            if (retryDelays is null || retryDelays.Count == 0 || retryDelays.Any(d => d < TimeSpan.Zero))
                throw new ArgumentException("재전송 간격 표가 비었거나 음수가 있음", nameof(retryDelays));
            _retryDelays = retryDelays.ToArray();
            _tag = tag ?? string.Empty;
        }

        internal string TargetVerCode => _targetVerCode;

        /// <summary>백그라운드 작업(<see cref="Start"/> 전에는 null).</summary>
        internal Task<ReaderConfirmOutcome>? Completion => _completion;

        /// <summary>
        /// 첫 시도 결과 — <see cref="ReaderConfirmOutcome.Confirmed"/>·<see cref="ReaderConfirmOutcome.Rejected"/>, 응답을 못 받았으면(다음 시도로 넘어감) null.
        /// 첫 시도 전에 멈추면 <see cref="ReaderConfirmOutcome.Stopped"/>.
        /// </summary>
        internal Task<ReaderConfirmOutcome?> FirstAttempt => _firstAttempt.Task;

        /// <summary>지금까지 시도한 횟수.</summary>
        internal int Attempts => Volatile.Read(ref _attempts);

        private int _attempts;

        /// <summary>바로 돌아온다(첫 시도는 백그라운드에서 즉시). 두 번째 호출은 무시.</summary>
        internal void Start()
        {
            if (_completion is not null)
                return;
            CancellationToken token = _cts.Token;
            _completion = Task.Run(() => RunAsync(token));
        }

        /// <summary>재전송을 멈춘다(같은 리더기의 새 업데이트·앱 종료 — 보관소가 부른다). 기다리지 않는다. 대기는 어디에도 남기지 않는다.</summary>
        /// <param name="reason">멈춤 로그에 남길 이유.</param>
        internal void Stop(string? reason = null)
        {
            if (!string.IsNullOrEmpty(reason))
                Volatile.Write(ref _stopReason, reason!);
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private async Task<ReaderConfirmOutcome> RunAsync(CancellationToken ct)
        {
            try
            {
                for (int attempt = 1; ; attempt++)
                {
                    TimeSpan delay = UpdateConfirmReporter.GetDelayBeforeAttempt(_retryDelays, attempt);
                    if (delay > TimeSpan.Zero)
                        await Task.Delay(delay, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    Interlocked.Increment(ref _attempts);

                    (ReaderConfirmOutcome? done, string detail) result;
                    try
                    {
                        result = await AttemptAsync(attempt, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        result = (null, $"예외 {ex.GetType().Name}: {ex.Message}");
                    }

                    if (attempt == 1)
                        _firstAttempt.TrySetResult(result.done);

                    if (result.done == ReaderConfirmOutcome.Confirmed)
                    {
                        FileLogger.Info(LogCategory.Reader, $"{_tag} ④ 완료 보고 성공({attempt}번째 시도) — {_program} 버전 {_targetVerCode}");
                        return ReaderConfirmOutcome.Confirmed;
                    }

                    if (result.done == ReaderConfirmOutcome.Rejected)
                    {
                        FileLogger.Error(LogCategory.Reader, $"{_tag} ④ 완료 보고 서버 거절로 멈춤({attempt}번째 시도) — {result.detail} / 재전송 안 함");
                        return ReaderConfirmOutcome.Rejected;
                    }

                    TimeSpan next = UpdateConfirmReporter.GetDelayBeforeAttempt(_retryDelays, attempt + 1);
                    FileLogger.Warn(LogCategory.Reader,
                        $"{_tag} ④ 완료 보고 {attempt}번째 시도 실패 — {result.detail} / 다음 시도 {FormatDelay(next)} 뒤(KFTCTaxCAP이 종료되기 전까지 — 디스크에 남기지 않아 재시작하면 버려짐)");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _firstAttempt.TrySetResult(ReaderConfirmOutcome.Stopped);
                FileLogger.Warn(LogCategory.Reader,
                    $"{_tag} ④ 완료 보고 멈춤 — {Volatile.Read(ref _stopReason)}. {_program} 버전 {_targetVerCode} 보고 안 됨(디스크에 남기지 않음 — 이 ④는 버려짐)");
                return ReaderConfirmOutcome.Stopped;
            }
            catch (Exception ex)
            {
                _firstAttempt.TrySetResult(null);
                FileLogger.Error(LogCategory.Reader, $"{_tag} ④ 완료 보고 예외로 멈춤: {ex.GetType().Name}: {ex.Message} — 버전 {_targetVerCode} 보고 안 됨(이 ④는 버려짐)");
                return ReaderConfirmOutcome.Stopped;
            }
        }

        private async Task<(ReaderConfirmOutcome? done, string detail)> AttemptAsync(int attempt, CancellationToken ct)
        {
            ConfirmRequest? request = UpdateIdentity.CreateConfirmRequest(_program, _loadKioskId(), _targetVerCode);
            if (request is null)
                return (null, "키오스크 고유번호가 비어 있음(설정 후 다음 시도에서 보냄)");

            RtmsClient client = _createClient();
            RtmsResult<TokenResponse> token = await client.IssueTokenAsync(ct).ConfigureAwait(false);
            if (token.Value is null)
            {
                return token.Outcome.ServerAnswered
                    ? (ReaderConfirmOutcome.Rejected, $"① 거절 respCode={token.Outcome.RespCode} {token.Outcome.RespMessage}")
                    : (null, $"① {token.Outcome.Kind} — {token.Outcome.Detail ?? "-"}");
            }

            FileLogger.Info(LogCategory.Reader, $"{_tag} ④ 완료 보고 {attempt}번째 시도 — {_program} 버전 {_targetVerCode}");
            RtmsOutcome outcome = await client.ConfirmAsync(token.Value.Token, request, ct).ConfigureAwait(false);
            if (outcome.IsSuccess)
                return (ReaderConfirmOutcome.Confirmed, "000");
            if (outcome.ServerAnswered)
                return (ReaderConfirmOutcome.Rejected, $"④ 거절 respCode={outcome.RespCode} {outcome.RespMessage}");
            return (null, $"④ {outcome.Kind} — {outcome.Detail ?? "-"}");
        }

        private static string FormatDelay(TimeSpan delay) =>
            delay.TotalHours >= 1 ? $"{delay.TotalHours:0.#}시간"
            : delay.TotalMinutes >= 1 ? $"{delay.TotalMinutes:0.#}분"
            : $"{delay.TotalSeconds:0.#}초";
    }
}
