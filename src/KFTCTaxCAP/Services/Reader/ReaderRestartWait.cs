using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary>
    /// 펌웨어 전송 뒤 리더기 재부팅 대기(docs/reader_update/PRD.md §5.6, 2026-12-10 사용자 확정) — `CKMOD`를 정상 응답이 올 때까지
    /// <see cref="DefaultInterval"/> 간격으로 반복하고, <see cref="DefaultTimeout"/>이 지나면 마지막 실패 결과를 돌려준다. 실제 재부팅 시간은
    /// Phase 58 실기에서 재서 조정한다(값은 여기 한 곳). 서비스 구현체(가짜·실제)가 같이 쓴다. WPF 타입을 참조하지 않는다.
    /// </summary>
    internal static class ReaderRestartWait
    {
        internal static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(2);
        internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

        /// <summary>
        /// 반복 조회. 성공(정보 있음 — XMODEM 미지원도 성공)이면 바로 돌려준다. 실패(응답 없음·거절)는 계속 시도한다 — 재부팅 중의 거절도 일시적일 수 있다.
        /// 다음 시도가 제한 시간을 넘기면 멈춘다. 취소되면 <see cref="ReaderFirmwareUpdateOutcomeKind.Cancelled"/>.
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
}
