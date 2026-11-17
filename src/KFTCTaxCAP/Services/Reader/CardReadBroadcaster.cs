using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Reader;
using KFTCTaxCAP.Services.Diagnostics;

namespace KFTCTaxCAP.Services.Reader
{
    /// <summary>P10-5 이중화 페일오버 결과. Winner가 null이면 참여 리더기가 하나도 없었거나
    /// (즉시 오류, PRD §2.2.3 "양쪽 모두 미사용") 참여한 리더기 전원이 송신 자체에 실패한 것이다
    /// (참조 구현 BroadcastFailover의 "두 리더기 모두 전송에 실패해 이번 라운드는 응답 대기 없이
    /// 종료됩니다"와 동일한 상황).</summary>
    internal sealed class CardReadBroadcastResult
    {
        internal bool HasWinner => Winner != null;
        internal IReaderEndpoint? Winner { get; }
        internal CardReadCommandOutcome? WinnerOutcome { get; }

        private CardReadBroadcastResult(IReaderEndpoint? winner, CardReadCommandOutcome? outcome)
        {
            Winner = winner;
            WinnerOutcome = outcome;
        }

        internal static CardReadBroadcastResult NoParticipants() => new CardReadBroadcastResult(null, null);

        internal static CardReadBroadcastResult Of(IReaderEndpoint winner, CardReadCommandOutcome outcome) =>
            new CardReadBroadcastResult(winner, outcome);
    }

    /// <summary>
    /// PRD §2.2.3/§4.3 리더기 이중화 — "참여 리더기 전체에 동일한 명령을 동시 전송 → 먼저 최종
    /// 응답한 쪽 채택 → 나머지는 0x60으로 무효화". 참조 구현
    /// vendor/ReaderSerial/MfcSample/ReaderSerialTestUIDlg.cpp의 BroadcastFailover()를 그대로
    /// 따른다(development_plan.md P10-5 — 새로 설계하지 않는다).
    ///
    /// 이 클래스는 "리더기가 몇 대인가"를 특별 취급하지 않는다 — participants가 1개면
    /// Task.WhenAny가 그 1개짜리 목록에서 즉시 첫(유일한) 완료를 반환하므로 별도 분기 없이 N=1이
    /// 자연스러운 축약이 된다(P10-4/P10-5 공통 요구사항).
    /// </summary>
    internal static class CardReadBroadcaster
    {
        /// <summary>
        /// participants는 호출자(Phase 15 결제 Flow)가 이미 "포트가 설정되어 있고 참여 가능한"
        /// 리더기만 걸러서 넘긴다고 가정한다("미사용" 리더기를 걸러내는 판단은 이 클래스의 책임이
        /// 아니다 — PRD §2.2.3 "양쪽 모두 미사용" 판정은 리스트를 비워서 넘기는 방식으로 표현한다).
        /// 동일한 request를 참여 리더기 전체에 동시에 보낸다(PRD §4.3 "두 리더기에 동일한 명령·
        /// 동일한 필드").
        /// </summary>
        internal static async Task<CardReadBroadcastResult> SendAsync(
            IReadOnlyList<IReaderEndpoint> participants, TransactionInfoRequest request, TimeSpan timeout, string txId,
            Action<IReaderEndpoint>? onSendFailed = null)
        {
            if (participants.Count == 0)
            {
                FileLogger.Warn(LogCategory.Reader, "[카드 리딩 페일오버 전송] 참여 가능한 리더기가 없어 전송하지 않습니다", code: null, txId);
                return CardReadBroadcastResult.NoParticipants();
            }

            // P22-6(PRD.md §1.5 경계 표 "리더기 DLL" — 명령 송신). 전원에게 동시에
            // SendCardReadCommandAsync를 시작한다 — 각 ReaderService가 자신의 SendCommandSafe(재연결
            // 래퍼)/단일 유효 응답 게이트를 독립적으로 수행하므로, 여기서는 "누가 먼저 끝나는가"만
            // Task.WhenAny로 판정하면 된다.
            // 사소 3(P22 리뷰) — 포트 표시값을 함께 남긴다. 인덱스만으로는 ObservedIdentityStore가 쓰는
            // 포트 키(observed_identity)와 로그 상에서 연결이 안 됐다.
            string participantPorts = string.Join(",", participants.Select(p => p.ComPortDisplay));
            FileLogger.Info(LogCategory.Reader, $"[카드 리딩 페일오버 전송] 참여 {participants.Count}대({participantPorts})에 0x2B 명령 송신", code: null, txId);
            var tasks = participants.Select(p => p.SendCardReadCommandAsync(request, timeout)).ToArray();

            // 2026-11-17 P51-5 전 최종 점검 #1 — 송신 단계 실패(DllCallFailure: 포트 미오픈·케이블 빠짐 등)는
            // 리더기에 명령이 닿지도 않아 응답을 기다리지 않고 곧바로 끝난다. 예전에는 이것이 "먼저 응답한 쪽"으로
            // 채택돼 정상 리더기까지 0x60으로 무효화되고 거래가 R24~R28로 실패했다. 참조 구현 BroadcastFailover는
            // 송신에 성공한 리더기만 참여시키고 PRD §2.2.3은 "가능한 쪽으로 진행"이므로, 송신 실패는 채택 후보에서
            // 빼고 남은 리더기를 계속 기다린다. 전원이 송신 실패면 마지막 실패를 그대로 결과로 쓴다(호출자가
            // DllCallFailure → R2x로 매핑, 무효화 생략 — PaymentOrchestrator 주석 참고). 송신 실패한 리더기에는
            // 대기 중인 명령이 없으므로 아래 무효화(0x60) 대상에서도 뺀다.
            var pending = new List<Task<CardReadCommandOutcome>>(tasks);
            var sendFailed = new HashSet<int>();
            Task<CardReadCommandOutcome> firstDone;
            CardReadCommandOutcome winnerOutcome;
            while (true)
            {
                firstDone = await Task.WhenAny(pending).ConfigureAwait(false);
                winnerOutcome = await firstDone.ConfigureAwait(false);
                pending.Remove(firstDone);
                if (winnerOutcome.Kind != ReaderCommandOutcomeKind.DllCallFailure || pending.Count == 0)
                    break;

                int failedIndex = Array.IndexOf(tasks, firstDone);
                sendFailed.Add(failedIndex);
                // 2026-11-17 독립 재검증 L-1 — 호출자(PaymentOrchestrator)가 취소·타임아웃 정리 0x60 대상에서도 이 리더기를 빼게 바로 알린다
                // (이 메서드가 아직 끝나지 않은 동안 취소가 확정될 수 있어 반환값으로는 늦다).
                onSendFailed?.Invoke(participants[failedIndex]);
                FileLogger.Warn(LogCategory.Reader,
                    $"[카드 리딩 페일오버 전송] 리더기[{failedIndex}]({participants[failedIndex].ComPortDisplay}) 송신 실패({winnerOutcome.DllResultName}) — 채택하지 않고 나머지 리더기 응답을 기다림",
                    code: null, txId);
            }

            int winnerIndex = Array.IndexOf(tasks, firstDone);
            IReaderEndpoint winner = participants[winnerIndex];

            // 응답 수신(같은 경계, 같은 P22-6 근거).
            // 2026-09-15 사용자 요청 — Detail도 함께 남긴다. Kind=Timeout일 때 "DLL이 직접 보고한
            // 타임아웃"인지 "앱이 로컬 타이머로 포기한 타임아웃"인지는 Kind만으로 구분되지 않는다
            // (RawReaderCommandResult.Timeout 주석 참고) — 실제 결제 중 카드리딩 타임아웃 원인 분석에
            // 필요하다.
            // 2026-11-17 2차 재검증 L-2 — 마지막 남은 리더기까지 송신 실패면 "채택"이 아니라 "전원 송신 실패"로 남긴다(로그만 보고 판단하는 운영).
            if (winnerOutcome.Kind == ReaderCommandOutcomeKind.DllCallFailure)
                FileLogger.Warn(LogCategory.Reader, $"[카드 리딩 페일오버 전송] 참여 {participants.Count}대 전원 송신 실패 — 마지막 실패 리더기[{winnerIndex}]({winner.ComPortDisplay}) 결과로 종료, Detail={winnerOutcome.Detail}", code: null, txId);
            else
                FileLogger.Info(LogCategory.Reader, $"[카드 리딩 페일오버 전송] 리더기[{winnerIndex}]({winner.ComPortDisplay}) 채택 (이번 라운드 최초 응답), Kind={winnerOutcome.Kind}, Detail={winnerOutcome.Detail}", code: null, txId);

            for (int i = 0; i < participants.Count; i++)
            {
                if (i == winnerIndex || sendFailed.Contains(i))
                    continue;

                // 아직 응답 대기 중인 나머지 참여 리더기를 초기화(0x60)로 무효화한다(PRD §2.2.3).
                // 결과를 기다리지 않는다(참조 구현과 동일 — Fire-and-forget이지만 로그는 남긴다).
                int invalidateResult = participants[i].SendInvalidationInit();
                FileLogger.Info(LogCategory.Reader, $"[카드 리딩 페일오버 전송] 리더기[{i}]({participants[i].ComPortDisplay}): 다른 리더기 응답 채택으로 초기화 요청(0x60) 전송해 무효화 -> result={invalidateResult}", code: null, txId);

                // Phase 25 P25-6 CP2 Opus 리뷰 개선권장 3(2026-09-03) — 0x60 무효화는 새 명령을
                // 얹을 뿐 진행 중이던 tasks[i](SendCardReadCommandAsync)는 계속 살아 있다가 나중에
                // 자체적으로 완료된다. 그 결과가 응답코드 "00"으로 CardData(19개 char[] 필드)를
                // 담고 있으면, 아무도 참조하지 않아 SecureClear 없이 GC로만 회수됐다(확정 사항 3 —
                // 카드정보는 필드별 판단 없이 전부 대상). 패자 결과가 도착하는 대로 지운다 — 이미
                // 도착한 winner를 기다리게 하지 않도록 fire-and-forget으로 붙인다.
                _ = tasks[i].ContinueWith(
                    loserTask =>
                    {
                        if (loserTask.Status == TaskStatus.RanToCompletion)
                            loserTask.Result.CardData?.Dispose();
                    },
                    TaskScheduler.Default);
            }

            return CardReadBroadcastResult.Of(winner, winnerOutcome);
        }
    }
}
