using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Pos;
using KFTCTaxCAP.Services.Diagnostics;
using KFTCTaxCAP.Services.Reader;
using KFTCTaxCAP.Services.Settings;
using KFTCTaxCAP.Services.Storage;

namespace KFTCTaxCAP.Services.Payment;

/// <summary>
/// 999998(리더기 상태 확인) 처리 — PRD.md §19.5/§19.6, Phase 53 P53-3. <see cref="PaymentOrchestrator.ProcessAsync"/>가 설정 화면
/// 게이트(<c>E03</c>)를 지난 뒤, 3전문 <c>switch</c>·§7 직전 거래 저장 코드보다 <b>앞</b>에서 이 클래스로 분기하고 곧바로 반환한다 —
/// 그래서 이 전문은 결제 알림창·무결성 체크·카드리딩·VAN 호출·키오스크 ID 검사를 거치지 않고, §7 저장소에도 기록되지 않는다
/// (바로 뒤에 오는 999999가 직전 결제 대신 이 응답을 돌려주는 일이 없다).
///
/// <see cref="TransactionQueue"/>의 단일 워커 안에서만 호출되므로 결제와 리더기 명령이 겹치지 않는다(§19.6). 인스턴스 필드에 거래 간
/// 가변 상태를 두지 않는다(<see cref="PaymentOrchestrator"/>와 같은 원칙) — 생성자 인자는 오케스트레이터가 이미 가진 것을 그대로 받는다.
///
/// 예외는 잡지 않는다 — <see cref="TransactionQueue"/>의 예외 폴백이 999998이면 128바이트 <c>E99</c>로 응답한다.
/// </summary>
internal sealed class ReaderStatusInquiryHandler
{
    /// <summary><c>#7</c> — 설정된 리더기 중 1대 이상에서 0x71 응답을 받음(업무 실패 응답 포함, §19.5). 999999의 "조회 성공"
    /// (<c>PaymentOrchestrator.InquiryMatchFoundResultCode</c>)과 같은 성격의 고정값이다.</summary>
    private const string ReaderRespondedResultCode = "000";

    /// <summary>응답 정보부가 담는 리더기 수(리더기1·2, §19.2-2).</summary>
    private const int ReaderSlotCount = 2;

    private readonly IReadOnlyList<IReaderEndpoint> _readerEndpoints;
    private readonly Func<ReaderSettings> _loadSettings;
    private readonly ObservedIdentityStore _observedIdentityStore;

    /// <param name="readerEndpoints">인덱스 0 = 리더기1, 1 = 리더기2(<see cref="PaymentOrchestrator"/>와 같은 전제).</param>
    /// <param name="loadSettings">매 요청마다 새로 읽는다(캐시 금지 — 결제 경로의 참여 후보 결정과 같은 규칙).</param>
    /// <param name="observedIdentityStore">정상 응답 리더기의 인증 식별 번호 관측 지점(operations PRD §1.6 — 세 번째 관측 지점).</param>
    internal ReaderStatusInquiryHandler(
        IReadOnlyList<IReaderEndpoint> readerEndpoints,
        Func<ReaderSettings> loadSettings,
        ObservedIdentityStore observedIdentityStore)
    {
        _readerEndpoints = readerEndpoints;
        _loadSettings = loadSettings;
        _observedIdentityStore = observedIdentityStore;
    }

    internal async Task<IPosOutboundResponse> HandleAsync(PosRequestTelegram request, string txId)
    {
        // ===== 1. 대상 리더기 — 포트가 "미사용"이 아닌 리더기만(RunCardTransactionAsync의 참여 후보 결정과 같은 규칙) =====
        ReaderSettings settings = _loadSettings();
        string[] configuredPorts = { settings.Port1, settings.Port2 };
        var targets = new IReaderEndpoint?[ReaderSlotCount];
        for (int i = 0; i < ReaderSlotCount && i < _readerEndpoints.Count; i++)
        {
            if (ComPortFormat.ToPortNumber(configuredPorts[i]) > 0)
                targets[i] = _readerEndpoints[i];
        }

        if (targets.All(t => t is null))
        {
            string noReaderCode = PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.NoReaderConfigured);
            FileLogger.Warn(LogCategory.Payment, "[ReaderStatusInquiry] 거래 확정 — 설정된 리더기 없음(양쪽 미사용), 상태 확인 안 함", noReaderCode, txId);
            return ReaderStatusInquiryResponseTelegram.BuildFailure(request, noReaderCode);
        }

        // ===== 2. 대상 리더기에 0x61을 동시에(§19.6 — 최악 약 5초) =====
        TimeSpan timeout = PaymentOrchestrator.ReaderStatusCommandTimeout;
        var pending = new Task<StatusCommandOutcome>?[ReaderSlotCount];
        for (int i = 0; i < ReaderSlotCount; i++)
        {
            if (targets[i] is not null)
                pending[i] = targets[i]!.SendStatusCommandAsync(timeout);
        }

        await Task.WhenAll(pending.Where(t => t is not null).Select(t => t!)).ConfigureAwait(false);

        // ===== 3. 리더기별 슬롯 =====
        var slots = new ReaderStatusSlot[ReaderSlotCount];
        bool anyResponded = false;
        for (int i = 0; i < ReaderSlotCount; i++)
        {
            if (pending[i] is null)
            {
                slots[i] = ReaderStatusSlot.Unused;
                continue;
            }

            StatusCommandOutcome outcome = pending[i]!.Result; // WhenAll 뒤라 완료돼 있다
            string statusCode = PosResultCodeMapper.ToReaderStatusCode(outcome);

            // 리더기가 0x71을 돌려준 경우(Success = 00/08, BusinessFailure = 그 밖 응답코드)만 원문 두 필드를 싣는다(§19.4) —
            // 코드 문자열의 앞 글자가 아니라 결과 종류로 판정한다.
            bool responded = outcome.Kind is ReaderCommandOutcomeKind.Success or ReaderCommandOutcomeKind.BusinessFailure;
            if (responded)
            {
                anyResponded = true;
                slots[i] = new ReaderStatusSlot(statusCode, outcome.ReaderAuthId, outcome.ModuleId);
            }
            else
            {
                slots[i] = new ReaderStatusSlot(statusCode, string.Empty, string.Empty);
            }

            // 정상 응답 리더기의 인증 식별 번호를 관측값으로 남긴다(§19.6). 값은 로그에 넣지 않는다(ObservedIdentityStore 원칙) —
            // Upsert는 저장 실패를 삼키고 키만 로그에 남긴다.
            if (outcome.Kind == ReaderCommandOutcomeKind.Success)
                _observedIdentityStore.Upsert(targets[i]!.ComPortDisplay, ObservedIdentityStore.ReaderAuthIdKey, outcome.ReaderAuthId);
        }

        // ===== 4. #7 — 1대라도 응답 → 000, 모두 응답 없음 → 리더기1 코드(리더기1이 대상 아님이면 리더기2) =====
        string resultCode = anyResponded
            ? ReaderRespondedResultCode
            : (pending[0] is not null ? slots[0].StatusCode : slots[1].StatusCode);

        // ===== 5. 로그 — 리더기별 상태 코드 + 거래 확정. 인증 식별 번호·모듈 ID는 넣지 않는다(§19.6) =====
        FileLogger.Info(
            LogCategory.Payment,
            $"[ReaderStatusInquiry] 리더기 상태 확인 — 리더기1={DisplayCode(slots[0])} 리더기2={DisplayCode(slots[1])}",
            resultCode, txId);
        if (anyResponded)
            FileLogger.Info(LogCategory.Payment, "[ReaderStatusInquiry] 거래 확정", resultCode, txId);
        else
            FileLogger.Warn(LogCategory.Payment, "[ReaderStatusInquiry] 거래 확정 — 설정된 리더기 모두 응답 없음", resultCode, txId);

        return ReaderStatusInquiryResponseTelegram.Build(request, resultCode, slots[0], slots[1]);
    }

    /// <summary>로그 표시용 — 상태 코드가 비었으면(미사용 리더기) "미사용".</summary>
    private static string DisplayCode(ReaderStatusSlot slot) =>
        slot.StatusCode.Length == 0 ? "미사용" : slot.StatusCode;
}
