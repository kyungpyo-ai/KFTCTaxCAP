using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Pos;
using KFTCTaxCAP.Protocol.Pos.Schemas;
using KFTCTaxCAP.Protocol.Reader;
using KFTCTaxCAP.Security;
using KFTCTaxCAP.Services.Diagnostics;
using KFTCTaxCAP.Services.Reader;
using KFTCTaxCAP.Services.Settings;
using KFTCTaxCAP.Services.Storage;
using KFTCTaxCAP.Services.Van;

namespace KFTCTaxCAP.Services.Payment;

/// <summary>
/// Phase 15(docs/payment_relay/development_plan.md P15-6~P15-9)에서 만든 "요청 1건 = 결제 1건" 단일
/// 흐름을, Phase 17(P17-5)에서 **전문 종별 3분기**로 재구성했다 — SPEC 확보 결과 POS가 501008(고지내역
/// 조회, 카드리딩 없음)/800000(카드정보조회)/902614(승인요청) 3종 독립 전문을 보낸다는 것이 확인됐기
/// 때문이다(각 전문은 TCP 연결도 독립이다 — <c>Services/Pos/PosSocketServer</c>가 연결 단위로
/// <see cref="ProcessAsync"/>를 호출한다).
///
/// <code>
/// ProcessAsync(전문)
///  ├ 501008 → [알림창 PROCESSING] → VAN 중계 → 응답
///  ├ 800000 → [알림창 IC] → 무결성 선행 → 카드리딩 라운드 → 마스킹 카드번호 채움 → [PROCESSING] → VAN 중계 → 응답
///  └ 902614 → [알림창 IC] → 무결성 선행 → 카드리딩 라운드 → [알림창 PIN](Phase 18) → 7+1개 필드 채움
///             → [PROCESSING] → VAN 중계 → 응답
/// </code>
///
/// <b>공통 부품은 그대로 재사용한다</b>(재구성 최대 리스크 관리 지점, P17-5) — <see
/// cref="RunCardReadingRoundsAsync"/>는 Phase 15/16이 26개 시나리오로 검증한 FALLBACK/12 재요청/단일
/// 유효 응답 게이트/취소·Timeout 경합 로직을 로직 변경 없이 그대로 담고 있다. 이 재구성에서 그 동작이
/// 하나도 바뀌지 않는 것이 목표다.
///
/// <b>응답은 두 경로(P17-3)</b>: VAN까지 도달하면 VAN이 준 바이트를 그대로 relay하고(<see
/// cref="PosResponseTelegram.Relay"/>), OneCAP이 VAN에 도달하기 전 자체 실패(취소/Timeout/설정화면/
/// 리더기 실패/전문 오류)하면 요청을 clone해 실패 코드만 얹는다(<see
/// cref="PosResponseTelegram.Failure(PosRequestTelegram, string)"/>). 이 클래스는 어느 경로도 직접
/// 판단하지 않는다 — <see cref="PosResultCodeMapper"/>가 열거값/outcome을 SPEC 코드 문자열로 바꾸는
/// 유일한 지점이다(Services/Payment 안에 "E01" 같은 리터럴이 이 클래스에 등장하지 않는다).
///
/// <see cref="TransactionQueue"/>가 이 클래스의 <see cref="ProcessAsync"/>를 처리 위임으로 받는다. 큐가
/// 워커 스레드 하나로 거래를 직렬화하므로, **이 클래스는 거래 사이에 어떤 가변 상태도 인스턴스 필드로
/// 들고 있지 않다**(Phase 16 체크포인트 리뷰 H-1 계승) — 거래 1건 동안만 살아 있어야 하는 것은 전부
/// <see cref="TransactionScope"/>에 담아 클로저로 넘긴다.
///
/// **생성자 인자 중 <see cref="_readerEndpoints"/>는 순서가 의미를 가진다** — 인덱스 0은 리더기1,
/// 인덱스 1은 리더기2에 대응한다. **정적 접근(<c>App.XXX</c>)을 이 클래스 안에서 하지 않는다.**
/// </summary>
internal sealed class PaymentOrchestrator
{
    // PRD §4.9 — 새 사용자 입력 단계가 시작될 때마다 데드라인을 이만큼 연장한다(일반 규칙 — FALLBACK/12
    // 재요청뿐 아니라 Phase 18의 PIN 입력 단계도 같은 상수를 재사용한다).
    private static readonly TimeSpan UserInputStepExtension = TimeSpan.FromSeconds(30);

    // ReaderSetupViewModel의 명령 타임아웃과 동일한 값을 쓴다(같은 0x61/0x62 시퀀스 공유).
    private static readonly TimeSpan IntegrityCommandTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Phase 53(P53-3, PRD.md §19.6) — 999998 상태 확인(0x61)의 명령 타임아웃. 리더기 설정 화면·결제 전 무결성 체크와 같은
    /// 0x61 명령이라 <see cref="IntegrityCommandTimeout"/>을 그대로 쓴다(값이 어긋나지 않게 별도 숫자를 두지 않는다).</summary>
    internal static TimeSpan ReaderStatusCommandTimeout => IntegrityCommandTimeout;

    /// <summary>2026-09-17 사용자 지적으로 신설 — 0x60(초기화) 무효화 전송의 응답 대기 상한.
    /// <see cref="IntegrityCommandTimeout"/>과 같은 값을 쓴다(0x60/0x61/0x62 모두 데이터 없이 짧게
    /// 왕복하는 리더기 명령이라는 점이 같다). <see cref="FireInterruptCleanupAsync"/>와 카드 리딩
    /// 라운드 안의 실제 무효화 지점들이 함께 쓴다.</summary>
    private static readonly TimeSpan InvalidationTimeout = TimeSpan.FromSeconds(5);

    // 07/12 응답이 반복되면 무한 루프가 된다 — 최대 3라운드(최초 1 + 재요청 2)로 제한.
    private const int MaxCardReadRounds = 3;

    /// <summary>
    /// 2026-11-17 P51-5 전 최종 점검 #8 — 카드리딩 거래(800000·902614)의 최악 처리 시간 중 카드 대기 시간(가맹점 설정
    /// <c>TIMEOUT</c>)을 뺀 나머지. 결제창(<c>PosClient.ComputeCardReadResponseTimeout</c>)이 이보다 짧게 기다리면 원캡은 승인을
    /// 받았는데 결제창은 실패로 끝날 수 있다. 이 클래스의 상수에서 바로 계산해 어긋나지 않게 한다:
    /// 데드라인 시작 전 무결성 검사 리더기 2대 × (0x61 + 0x62) + 데드라인 연장 최대 <see cref="MaxCardReadRounds"/>회
    /// (FALLBACK·12 재요청 2회 + PIN 1회) + VAN 호출(FNAISCRDVAN 타임아웃) + 종료 정리 0x60.
    /// </summary>
    internal static TimeSpan WorstCaseOverheadBeyondCardDeadline =>
        TimeSpan.FromTicks(IntegrityCommandTimeout.Ticks * 2 * 2)
        + TimeSpan.FromTicks(UserInputStepExtension.Ticks * MaxCardReadRounds)
        + TimeSpan.FromSeconds(KFTCTaxCAP.Interop.KftcGiroNative.DefaultTimeoutSeconds)
        + InvalidationTimeout;

    private const string AidIndexDefault = "0";
    private const string PinBlockInputRequiredDefault = "0";

    private const string Message1 = "1-----승인------";
    private const string Message2 = "2 카드를        ";
    private const string Message3 = "3    넣어주세요.";
    private const string Message4 = "4  IC  INSERT   ";

    private readonly IReadOnlyList<IReaderEndpoint> _readerEndpoints;
    private readonly Func<ReaderSettings> _loadSettings;
    private readonly IntegrityCheckStore _integrityStore;
    private readonly ObservedIdentityStore _observedIdentityStore;
    private readonly LastTransactionResponseStore _lastTransactionResponseStore;
    private readonly IPaymentNoticePresenter _presenter;
    private readonly ISetupScreenGate _setupScreenGate;
    private readonly IVanRelayService _vanRelay;

    /// <summary>Phase 53(P53-3) — 999998(리더기 상태 확인) 처리. 생성자 안에서 이 클래스가 이미 가진 리더기 목록·설정 읽기·관측값
    /// 저장소로 만든다(외부 배선 최소 — <c>App</c> 생성부 무변경).</summary>
    private readonly ReaderStatusInquiryHandler _readerStatusInquiryHandler;

    /// <summary>Phase 23(docs/operations/development_plan.md P23-6/P23-7) — 카드입력 타임아웃과
    /// 키오스크 고유번호(§2.3.1) 둘 다 이 델리게이트로 매 거래마다 새로 읽는다(캐시 금지, PRD.md
    /// §2.6). 기본값은 <see cref="ShopSettingsService.Load"/>.</summary>
    private readonly Func<ShopSettings> _loadShopSettings;

    /// <summary>Phase 23(docs/operations/development_plan.md P23-6) — 카드입력 데드라인을 거래
    /// 시작 시점마다 새로 읽는다(캐시 금지, PRD.md §2.6). 기본값 120초는
    /// <see cref="ShopSettingsService"/>에만 있다(<c>PaymentOrchestrator</c>에 리터럴을 남기지
    /// 않는다) — <see cref="ShopSettingsService.Load"/>가 레지스트리 값이 없거나 0이면 이미 120으로
    /// 변환해서 돌려준다.
    ///
    /// <b>개선권장 3(CP2 Opus 리뷰) — <see cref="ShopSettings"/>를 인자로 받는다</b>: 902614는
    /// <see cref="HandleCardApprovalAsync"/>가 E06 검사를 위해 이미 <see cref="_loadShopSettings"/>를
    /// 한 번 호출했으므로, 그 결과를 그대로 넘겨받아 재사용하고 레지스트리를 다시 읽지 않는다(800000은
    /// 미리 읽은 설정이 없으므로 <see cref="RunCardTransactionAsync"/>가 그 자리에서 한 번 읽는다 —
    /// 어느 전문이든 거래당 정확히 1회만 읽는다). <c>VanService</c>는 이 변경과 무관하게 매 호출마다
    /// 계속 따로 읽는다(P23-5 설계 그대로 — PRD.md §2.6).</summary>
    private readonly Func<ShopSettings, TimeSpan> _loadInitialCardReadDeadline;

    internal PaymentOrchestrator(
        IReadOnlyList<IReaderEndpoint> readerEndpoints,
        IntegrityCheckStore integrityStore,
        ObservedIdentityStore observedIdentityStore,
        LastTransactionResponseStore lastTransactionResponseStore,
        IPaymentNoticePresenter presenter,
        ISetupScreenGate setupScreenGate,
        IVanRelayService vanRelay,
        Func<ReaderSettings>? loadSettings = null,
        Func<ShopSettings, TimeSpan>? initialCardReadDeadline = null,
        Func<ShopSettings>? loadShopSettings = null)
    {
        _readerEndpoints = readerEndpoints;
        _loadSettings = loadSettings ?? new ReaderSettingsService().Load;
        _integrityStore = integrityStore;
        _observedIdentityStore = observedIdentityStore;
        _lastTransactionResponseStore = lastTransactionResponseStore;
        _presenter = presenter;
        _setupScreenGate = setupScreenGate;
        _vanRelay = vanRelay;
        _loadShopSettings = loadShopSettings ?? new ShopSettingsService().Load;
        _loadInitialCardReadDeadline = initialCardReadDeadline
            ?? (shopSettings => TimeSpan.FromSeconds(shopSettings.CardReadTimeoutSeconds));
        _readerStatusInquiryHandler = new ReaderStatusInquiryHandler(_readerEndpoints, _loadSettings, _observedIdentityStore);
    }

    /// <summary><see cref="TransactionQueue"/>의 워커 스레드에서 호출된다. 전문 종별로 분기한다
    /// (P17-5) — 공통 게이트(설정화면)만 여기서 처리하고, 나머지는 각 Handle*Async가 맡는다.</summary>
    internal async Task<IPosOutboundResponse> ProcessAsync(PosRequestTelegram request)
    {
        string txId = LogTxId(request);

        // ===== 공통 1단계 — 설정 화면 게이트(모든 전문 공통, 2026-08-25 확정 P15-4/2026-08-26 P17-5) =====
        if (_setupScreenGate.IsSetupScreenOpen)
        {
            // 개선권장 A-1(P22 리뷰) — 이 분기는 아래 switch 이전에 return하므로 133행 근처의 중앙화된
            // "거래 확정" 로그를 우회한다. 여기서 구조화 로그로 직접 남긴다(레거시 Warn(string) 호출은
            // 정보 중복이라 이 구조화 버전으로 대체했다).
            string gateRejectCode = PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.SetupScreenInProgress);
            FileLogger.Warn(LogCategory.Payment, "[PaymentOrchestrator] 거래 확정 — 설정 화면 점유로 거부", gateRejectCode, txId);

            // Phase 53(PRD.md §19.5) — 999998은 E03이어도 128바이트(정보부 전부 space)로 응답한다. 그 밖의 전문(999999 포함)은
            // 기존 실패 응답 그대로다(§19.2-10).
            if (request.TransactionTypeCode == ReaderStatusInquirySchema.FixedTransactionType)
                return ReaderStatusInquiryResponseTelegram.BuildFailure(request, gateRejectCode);

            return PosResponseTelegram.Failure(request, gateRejectCode);
        }

        // ===== P26-4(PRD.md §3.4.6/§3.4.7) — 거래 상태 조회는 완전히 독립된 경로 =====
        // 위 설정화면 게이트는 통과하지만(모든 전문 공통), 그 뒤로는 카드 리딩·VAN 호출·알림창·무결성
        // 체크·키오스크 고유번호 검사를 전혀 거치지 않는다 — 아래 3전문 switch/§7 저장소 갱신 코드에도
        // 들어가지 않도록 여기서 별도로 처리하고 곧바로 반환한다("처리 중" 상태를 정의하지 않아도 되는
        // 이유는 같은 단일 Queue를 타기 때문 — 이 메서드 자체가 그 Queue의 처리 위임이므로, 이 분기가
        // 어디에 있든 이미 그 전제를 만족한다).
        if (request.TransactionTypeCode == TransactionStatusInquirySchema.FixedTransactionType)
        {
            return HandleStatusInquiry(request, txId);
        }

        // ===== Phase 53(PRD.md §19.6) — 리더기 상태 확인(999998)도 999999처럼 독립 경로 =====
        // 결제 알림창·무결성 체크·카드리딩·VAN·키오스크 ID 검사를 거치지 않고, 아래 3전문 switch·§7 저장 코드에도 닿지 않는다
        // (§7에 저장하면 바로 뒤의 999999가 직전 결제 대신 이 응답을 돌려준다). 처리 중 예외는 로그 한 줄만 남기고 그대로 던진다 —
        // TransactionQueue 폴백이 999998이면 128바이트 E99로 응답한다(아래 3전문 catch와 같은 방식).
        if (request.TransactionTypeCode == ReaderStatusInquirySchema.FixedTransactionType)
        {
            try
            {
                return await _readerStatusInquiryHandler.HandleAsync(request, txId).ConfigureAwait(false);
            }
            catch (Exception)
            {
                FileLogger.Error(
                    LogCategory.Payment,
                    "[PaymentOrchestrator] 거래 확정 — 내부 오류(InternalError)",
                    PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.InternalError), txId);
                throw;
            }
        }

        try
        {
            PosResponseTelegram response = request.TransactionTypeCode switch
            {
                NoticeInquirySchema.FixedTransactionType => await HandleNoticeInquiryAsync(request, txId).ConfigureAwait(false),
                CardInfoInquirySchema.FixedTransactionType => await HandleCardInfoInquiryAsync(request, txId).ConfigureAwait(false),
                CardApprovalSchema.FixedTransactionType => await HandleCardApprovalAsync(request, txId).ConfigureAwait(false),
                _ => throw new InvalidOperationException(
                    $"txId={txId} PosSchemaRegistry가 인식하는 전문만 여기 도달해야 함(라우팅은 P17-3 PosRequestTelegram.Parse가 이미 끝냄): '{request.TransactionTypeCode}'"),
            };

            // P26-2(PRD.md §3.4.6/§7.1) — "거래 확정" 로그보다 먼저 §7 저장소에 원거래 응답을 기록한다.
            // 전문 종류와 무관하게(501008/800000/902614 모두) 여기 도달한 시점엔 거래가 성립한 것이므로
            // 항상 저장한다. 저장 실패는 거래를 실패시키지 않는다(Save가 이미 예외를 삼키고 bool만
            // 돌려준다 — 반환값은 로그 한 줄로만 남긴다).
            //
            // ToBody()는 이 저장 목적 하나만을 위한 별도 복사본이다(PosSocketServer가 송신/로깅용으로
            // 뜨는 복사본과는 다른 배열) — LastTransactionResponseStore.Save는 자신이 받은 배열을
            // 지우지 않는 계약이므로(호출자가 계속 써야 하는 값일 수 있다는 전제), 여기서는 그 전제가
            // 성립하지 않아(이 복사본은 저장 말고 다른 용도가 없다) 직접 try/finally로 지운다
            // (PosSocketServer.SendResponse의 responseBodyForLog와 동일한 패턴, Phase 25 P25-5).
            string managementNumber = request.Read(TelegramManagementNumberFieldNumber);
            byte[] responseBodyForStorage = response.Telegram.ToSensitiveBody();
            try
            {
                bool saved = _lastTransactionResponseStore.Save(
                    managementNumber, request.TransactionTypeCode, responseBodyForStorage, DateTime.Now);
                if (!saved)
                {
                    FileLogger.Warn(LogCategory.Payment, "[PaymentOrchestrator] 직전 거래 응답 저장 실패(§7 저장소) — 거래 처리는 계속 진행", code: null, txId);
                }
            }
            finally
            {
                SecureClear.Clear(responseBodyForStorage);
            }

            // P22-6(PRD.md §1.5 경계 표 "거래 수명" — 거래 확정). 모든 분기(정상 relay/자체 실패)가
            // PosResponseTelegram 한 개로 수렴하는 이 지점에서 한 번만 남긴다 — 분기마다 흩어 찍지 않는다
            // (§1.5 "분량 감각" 위반 방지). 결과코드는 #7(응답 전문 공통부, 3전문 동일 POSITION)을 그대로
            // 읽는다 — PosResultCodeMapper가 이미 만든 값이라 여기서 새로 매핑하지 않는다.
            // Phase 45(PRD §17.3) — 800000 #7 = M01이면 API 세부 응답코드(#27)를 로그 설명 줄에 싣는다.
            string resultCode = response.Read(ResultCodeFieldNumber);
            string? detailCode = PosResponseCodeCatalog.HasCardInfoDetail(request.TransactionTypeCode, resultCode)
                ? response.Read(PosResponseCodeCatalog.CardInfoDetailFieldNumber)
                : null;
            FileLogger.Info(LogCategory.Payment, "[PaymentOrchestrator] 거래 확정", resultCode, txId, detailCode);
            return response;
        }
        catch (Exception)
        {
            // 개선권장 A-2(P22 리뷰) — 예외 경로는 InternalError로 POS에 응답이 나가지만(TransactionQueue
            // 워커 루프가 처리) 이 지점의 중앙 확정 로그를 우회한다. 응답/워커 루프 동작은 바꾸지 않고
            // 로그 한 줄만 남긴 뒤 그대로 다시 던진다.
            FileLogger.Error(
                LogCategory.Payment,
                "[PaymentOrchestrator] 거래 확정 — 내부 오류(InternalError)",
                PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.InternalError), txId);
            throw;
        }
    }

    /// <summary>
    /// 999999(가칭, 거래 상태 조회) — PRD.md §3.4.4/§3.4.6/§3.4.7. 카드 리딩·VAN 호출·알림창·무결성
    /// 체크·키오스크 고유번호 검사를 전혀 거치지 않는다(<see cref="ProcessAsync"/>가 이 메서드를 3전문
    /// switch/§7 저장소 갱신 이전에 별도로 호출·반환하므로, 이 메서드 자신은 그 코드를 지나칠 방법이
    /// 없다 — "부작용 완전 차단"을 구조로 보장). <see cref="_lastTransactionResponseStore"/>를 갱신하지
    /// 않는다(조회 자신이 직전 거래를 덮어쓰면 원본이 사라진다, §7.1).
    /// </summary>
    private PosInquiryResponseTelegram HandleStatusInquiry(PosRequestTelegram request, string txId)
    {
        PosTelegramSchema fixedSchema = TransactionStatusInquirySchema.ResponseFixedPartSchema;
        string managementNumber = request.Read(TelegramManagementNumberFieldNumber);

        try
        {
            LastTransactionResponseRecord? record = _lastTransactionResponseStore.TryLoad();

            // §3.4.6 — 저장된 직전 거래의 #9와 조회 요청의 #9가 일치할 때만 원거래 응답을 돌려준다.
            if (record == null || !string.Equals(record.ManagementNumber, managementNumber, StringComparison.Ordinal))
            {
                string noMatchCode = PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.InquiryNoMatchingTransaction);
                FileLogger.Warn(LogCategory.Payment, "[PaymentOrchestrator] 거래 상태 조회 — 일치하는 원거래 없음", noMatchCode, txId);
                return PosInquiryResponseTelegram.Build(request, fixedSchema, noMatchCode, originalTransactionTypeCode: null, originalResponseBody: null);
            }

            // 2026-09-15 재확인(PRD §3.4.5 재수정, 사용자 지적) — 봉투(공통부) 자신의 #7은 "이 조회
            // 요청 자체가 성공했는가"(직전 거래를 찾았는가)만 나타낸다. 예전에는 원거래 응답의 #7을
            // 그대로 relay했는데, 그러면 원거래가 거절이었을 때 봉투의 #7에 그 거절 코드가 실려
            // "조회 실패(E07)"와 "원거래 거절"을 #7 값만으로 구분하기 어려웠다 — 실제 승인/거절
            // 판단은 항상 #16(원거래 응답 전문 원문)을 파싱해서 하도록 통일한다. 그래도 저장된
            // 거래구분이 실제로 파싱 가능한 스키마인지는 방어적으로 확인한다(§14에 실어 보낼
            // 값이므로 — 못 찾으면 신뢰할 수 없어 "없음"과 동일하게 처리).
            if (!PosSchemaRegistry.TryResolve(record.TransactionTypeCode, out PosTelegramSchema? originalSchema) || originalSchema is null)
            {
                // 저장 시점에 이미 검증됐어야 하는 방어적 상황(이론상 도달 불가) — 결과를 신뢰할 수
                // 없으므로 "없음"과 동일하게 처리한다.
                string defensiveNoMatchCode = PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.InquiryNoMatchingTransaction);
                FileLogger.Warn(LogCategory.Payment, $"[PaymentOrchestrator] 거래 상태 조회 — 저장된 거래구분 스키마를 인식할 수 없음(방어적 경로): '{record.TransactionTypeCode}'", defensiveNoMatchCode, txId);
                return PosInquiryResponseTelegram.Build(request, fixedSchema, defensiveNoMatchCode, originalTransactionTypeCode: null, originalResponseBody: null);
            }

            FileLogger.Info(LogCategory.Payment, "[PaymentOrchestrator] 거래 상태 조회 — 일치하는 원거래 발견, 원문 relay", InquiryMatchFoundResultCode, txId);
            return PosInquiryResponseTelegram.Build(request, fixedSchema, InquiryMatchFoundResultCode, record.TransactionTypeCode, record.ResponseBody);
        }
        catch (Exception ex)
        {
            // PRD §3.4가 정의하는 결과는 "있음"/"없음(E07)" 2가지뿐이라(§3.4.6), 예기치 못한 예외도
            // 새 오류 코드를 만들지 않고 "없음"으로 수렴시킨다(설계 판단 — 이 조회 전문 자체가 발주처
            // 협의 대기 중인 신규 전문이라 SPEC에 별도 오류 코드가 없다).
            string exceptionFallbackCode = PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.InquiryNoMatchingTransaction);
            FileLogger.Error(LogCategory.Payment, $"[PaymentOrchestrator] 거래 상태 조회 처리 중 예외 — 없음(E07)으로 응답: {ex.GetType().Name} - {ex.Message}", exceptionFallbackCode, txId);
            return PosInquiryResponseTelegram.Build(request, fixedSchema, exceptionFallbackCode, originalTransactionTypeCode: null, originalResponseBody: null);
        }
    }

    /// <summary>SPEC 응답 공통부 <c>#7</c>(처리결과코드) — P22-6 로깅 전용. 필드 위치는 3전문 공통
    /// (<c>PosSocketServer.ResultCodeFieldNumber</c>와 동일한 값).</summary>
    private const int ResultCodeFieldNumber = 7;

    /// <summary>2026-09-15(PRD §3.4.5 재수정) — 거래 상태 조회 응답 봉투의 <c>#7</c>에 실을 "조회
    /// 자체가 성공(직전 거래를 찾음)"을 뜻하는 고정값. 원거래가 승인이었는지 거절이었는지는 이 값과
    /// 무관하며 <c>#16</c>(원거래 응답 전문 원문)을 파싱해서만 판단한다 — 예전처럼 원거래의 <c>#7</c>을
    /// 그대로 relay하면 "조회 실패(<c>E07</c>)"와 "원거래 거절"이 봉투의 <c>#7</c> 값만으로 구분되지
    /// 않았다(<see cref="HandleStatusInquiry"/> 주석 참고).</summary>
    private const string InquiryMatchFoundResultCode = "000";

    /// <summary>SPEC <c>902614</c> 요청 전용 <c>#42</c>(키오스크 고유번호, AN 20) — P23-7. 501008/
    /// 800000에는 이 필드 자체가 없다.</summary>
    private const int KioskIdFieldNumber = 42;

    /// <summary>
    /// 501008 — 카드리딩이 없는 순수 중계(P17-5 확정 사항 4). 무결성 선행 판정도, 카드입력 데드라인도
    /// 없다 — 리더기가 하나도 설정되지 않은 상태에서도 정상 동작해야 한다. 알림창은 곧바로 통신중으로
    /// 띄운다.
    /// </summary>
    private async Task<PosResponseTelegram> HandleNoticeInquiryAsync(PosRequestTelegram request, string txId)
    {
        FileLogger.Info(LogCategory.Payment, "[PaymentOrchestrator] 501008(고지내역조회) — 카드리딩 없이 즉시 중계", code: null, txId);

        _presenter.Show(PaymentNoticeState.VanProcessing);
        try
        {
            // 카드리딩이 없는 전문이라 초기화할 채택 리더기도 없다(H-3의 cardReadWinner=null 경우).
            return await RelayToVanAsync(request, txId, cardReadWinner: null).ConfigureAwait(false);
        }
        finally
        {
            _presenter.Close();
        }
    }

    /// <summary>
    /// 800000 — 카드리딩(카드번호의 구분자 앞 마스킹 카드번호만 사용, SPEC 20260930 #14 AN19) 후 중계. 알림창 IC→(카드리딩 로직은 902614와 완전히 동일,
    /// P17-5 확정 사항 3)→PROCESSING.
    /// </summary>
    private async Task<PosResponseTelegram> HandleCardInfoInquiryAsync(PosRequestTelegram request, string txId)
    {
        FileLogger.Info(LogCategory.Payment, "[PaymentOrchestrator] 800000(카드정보조회) 시작", code: null, txId);

        return await RunCardTransactionAsync(
            request, txId,
            amountFieldNumber: 15, // #15 납부세액
            requiresPin: false, // 800000은 PIN 단계가 없다(Phase 18 확정 사항 1) — #51 필드 자체가 없음
            fillOneCapFields: (winner, cardData, pin) =>
            {
                // #14 마스킹 카드번호(AN19, SPEC 20260930) — 리더기 카드번호의 선두 숫자·'*' 구간만
                // 왼쪽 정렬 + 공백 채움(Phase 36 확정 사항 2, MaskedCardNumberExtractor). 이 델리게이트
                // 안에서 만들고 바로 쓰고 바로 지운다(Phase 25 P25-3/P25-5 — 수명이 이 메서드 안에서
                // 끝나는 임시 버퍼는 즉시 클리어). 방어 실패 경로도 같은 finally를 지난다.
                // B-1(2026-11-19) — 고정해서 만든다(GC 이동 사본 방지, Security/PinnedChars). 묶음이 델리게이트를 나갈 때 한 번 더 지우고 푼다.
                using var pins = new PinnedChars();
                char[] maskedCardNumber = pins.Allocate(MaskedCardNumberExtractor.FieldLength);
                try
                {
                    int extractedLength = MaskedCardNumberExtractor.ExtractInto(cardData.CardNumber, maskedCardNumber);
                    if (extractedLength < MaskedCardNumberExtractor.MinimumLength)
                    {
                        // 2026-09-17 — fillOneCapFields는 동기 델리게이트라 여기서 await할 수 없다.
                        // 이 실패는 극히 드문 방어적 분기(카드 리딩이 이미 성공(00)했는데 카드번호가
                        // 8자리 미만인 비정상 상황)라 기존 fire-and-forget으로 남겨 둔다 — 정상/실기로
                        // 재현된 BUSY 경합(취소·Timeout·업무 실패 경로)과 달리 이 분기는 바로 다음
                        // 라운드나 다음 거래로 이어지는 흔한 경로가 아니다.
                        winner.SendInvalidationInit();
                        FileLogger.Error(LogCategory.Payment, $"[PaymentOrchestrator] 카드번호(구분자 앞 숫자·'*' 부분)가 8자리 미만이라 마스킹 카드번호를 채울 수 없음: 길이={extractedLength}", code: null, txId);
                        return PosResponseTelegram.Failure(request, PosResultCodeMapper.ReaderNoCardDataDefensiveCode);
                    }

                    request.Telegram.Write(14, maskedCardNumber); // #14 마스킹 카드번호
                }
                finally
                {
                    SecureClear.Clear(maskedCardNumber);
                }

                FileLogger.Info(LogCategory.Payment, "[PaymentOrchestrator] 마스킹 카드번호 채움 완료 — VAN 중계로", code: null, txId);
                return null; // null = 실패 아님, VAN 중계로 진행
            }).ConfigureAwait(false);
    }

    /// <summary>
    /// 902614 — 카드리딩(원캡 담당 7필드 채움) → PIN 입력(Phase 18, <c>requiresPin: true</c>) → 중계.
    /// <c>#51</c>(암호화된 비밀번호 정보)은 화면 키패드로 수집된 PIN(P18-4가 만든 통로)을
    /// <see cref="PinFieldEncoder.ToTelegramValue"/>로 변환해 채운다(P18-5) — Phase 44부터 SEED
    /// 암호문(PRD §16).
    /// </summary>
    private async Task<PosResponseTelegram> HandleCardApprovalAsync(PosRequestTelegram request, string txId)
    {
        FileLogger.Info(LogCategory.Payment, "[PaymentOrchestrator] 902614(신용카드 승인요청) 시작", code: null, txId);

        // 개선권장 3(CP2 Opus 리뷰) — 이 거래 안에서 설정 스냅샷을 한 번만 읽어 아래 E06 검사와
        // RunCardTransactionAsync의 데드라인 조회가 모두 이 지역변수를 재사용한다(레지스트리 재접근 없음).
        ShopSettings shopSettings = _loadShopSettings();

        // P23-7(PRD.md §2.3.1/§2.3.2) — 카드 리딩을 시작하기 전, #42(키오스크 고유번호)가 설정값과
        // 일치하는지 검사한다. 501008/800000에는 #42 필드 자체가 없으므로 이 검사는 902614에만 있다.
        //
        // 개선권장 4(CP2 Opus 리뷰) — 2026-09-02 재확정 정책("빈 값이면 무조건 거부")이 문자열 비교
        // 결과에만 맡겨서는 성립하지 않는 경우가 있다: PosField.Trim이 전체가 공백인 필드를 이미 빈
        // 문자열로 정규화하므로, 설정값도 비어 있으면 "빈 문자열끼리 일치"로 판정되어 거부되지 않고
        // 통과해버린다. 그래서 문자열 비교 전에 "둘 중 하나라도 빈 문자열이면 무조건 거부"를 명시적으로
        // 먼저 검사한다 — 값이 같은지 다른지는 그 다음에야 의미가 있다.
        string configuredKioskId = shopSettings.KioskId.TrimEnd();
        string receivedKioskId = request.Read(KioskIdFieldNumber).TrimEnd();
        bool eitherEmpty = configuredKioskId.Length == 0 || receivedKioskId.Length == 0;
        if (eitherEmpty || !string.Equals(configuredKioskId, receivedKioskId, StringComparison.Ordinal))
        {
            string rejectCode = PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.KioskIdMismatch);
            string configuredDisplay = configuredKioskId.Length == 0 ? "(빈 값)" : configuredKioskId;
            string receivedDisplay = receivedKioskId.Length == 0 ? "(빈 값)" : receivedKioskId;
            // development_plan.md P23-7 지시대로 POS 카테고리로 남긴다 — POS가 보낸 요청 필드
            // 자체의 문제(전문 검증)라 결제 Flow 오케스트레이션(Payment)보다 POS 경계에 더 가깝다.
            FileLogger.Warn(
                LogCategory.Pos,
                $"[PaymentOrchestrator] 키오스크 고유번호 불일치 — 카드 리딩 시작 전 거부. 설정값='{configuredDisplay}' 수신값='{receivedDisplay}'",
                rejectCode, txId);
            return PosResponseTelegram.Failure(request, rejectCode);
        }

        return await RunCardTransactionAsync(
            request, txId,
            amountFieldNumber: 29, // #29 총 납부 금액
            requiresPin: true, // 902614만 PIN 단계를 거친다(Phase 18 확정 사항 1)
            fillOneCapFields: (winner, cardData, pin) =>
            {
                if (pin == null)
                {
                    throw new InvalidOperationException(
                        "902614(requiresPin: true) 흐름에서 PIN이 null임 — CollectPinAsync가 성공했을 때만 이 델리게이트에 도달해야 함");
                }

                FillCardApprovalFields(request, cardData, pin);
                FileLogger.Info(LogCategory.Payment, "[PaymentOrchestrator] 승인요청 필드 8종 채움 완료(#43~#46,#48,#50,#51,#53) — VAN 중계로", code: null, txId);
                return null;
            },
            preloadedShopSettings: shopSettings // 개선권장 3 — 위에서 이미 읽은 스냅샷을 재사용한다.
            ).ConfigureAwait(false);
    }

    /// <summary>
    /// #43/#44/#45/#46/#48/#50/#51/#53 8필드를 채운다 — #43~#46/#48/#50/#53 7필드는 카드리딩 응답으로,
    /// #51은 화면 키패드로 수집된 PIN을 <see cref="PinFieldEncoder"/>로 변환해 채운다(Phase 18 P18-5).
    ///
    /// <b>필드 매핑 근거(2026-08-26/27, 두 SPEC 문서 사이에 명시적 대응표가 없어 <c>
    /// reader-pinpad-spec-expert</c> 조사 + 사용자 확정으로 정함)</b>:
    /// <list type="bullet">
    /// <item><c>#44</c> FALLBACK CODE(N2) = <see cref="CardReadData.FallbackCode"/>(X1, '0'~'7') — 명칭·
    ///   값 체계가 리더기 SPEC과 정확히 일치. 좌측 0패딩은 <see cref="PosField.Pad"/>가 자동 처리한다.</item>
    /// <item><c>#45</c> 복호화 정보(AN18) = <see cref="CardReadData.KeyVersion"/>(2) + <see
    /// cref="CardReadData.Tc"/>(6) + <see cref="CardReadData.ModuleId"/>(10) = 18바이트(2026-08-27
    ///   사용자 확정 — 리더기 SPEC의 "리더기 암호화 정보"(X20)는 후보였으나 길이가 20으로 2바이트
    ///   초과해 채택하지 않았다).</item>
    /// <item><c>#46</c> 암호화된 카드정보(AN196) = <b>"0" + 리더기가 준 3자리 길이값(zero-padded) +
    ///   페이로드</b>(<see cref="CardReadData.EncryptedDataLengthText"/> + <see
    ///   cref="CardReadData.EncryptedData"/>). <b>2026-09-01 사용자 확정 — SPEC 문서 근거 아님</b>(SPEC은
    ///   이 필드를 단순히 "암호화된 카드정보"로만 정의하고 내부에 길이 헤더를 요구한다고 명시하지 않는다.
    ///   사용자가 실제 리더기 캡처 데이터로 직접 확인해 정한 구성이다 — 상세 근거는
    ///   <c>docs/payment_relay/PRD.md</c>의 "#46 필드 구성 — 2026-09-01 사용자 확정" 항목 참고). 리더기
    ///   응답(0x3B)의 "암호화데이터 길이" 필드(3자리)+payload 중 <b>마커(ENC/PON)와 WCC는 포함하지
    ///   않는다</b> — 길이필드 앞에 "0"을 붙여 4자리로 맞춘 뒤 payload를 그대로 이어붙인다. 리더기
    ///   SPEC이 정의하는 암호화 데이터 최대 길이(192바이트) 기준으로 4+192=196이 정확히 필드 길이(196)와
    ///   맞아떨어진다 — 페이로드가 이보다 짧으면 <see cref="PosField.Pad"/>가 기존 로직대로(AN, 좌측정렬+
    ///   우측 공백패딩) 나머지를 자동으로 채운다(별도 구현 불필요). 196바이트를 초과하면 <see
    ///   cref="PosField.Pad"/>가 예외를 던진다(조용히 잘리지 않는다).</item>
    /// <item><c>#48</c> 거래 입력 유형(AN1, 2/4/5) = <see cref="CardReadData.Wcc"/> 매핑(2026-08-27
    ///   사용자 확정): <c>I</c>(IC)→"5", <c>;</c>(Swipe)→"2", <c>P</c>(Pay-On)→"4". 그 외 값(RF/QR/
    ///   Key-IN 등, 이 결제 Flow가 다루는 IC/FALLBACK 범위 밖)은 예외.</item>
    /// <item><c>#51</c> 암호화된 비밀번호 정보(ANS100) = 화면 키패드로 수집된 PIN 4자리를
    ///   <see cref="PinFieldEncoder.ToTelegramValue"/>로 변환한 값(Phase 18 P18-5, SPEC SET 장소
    ///   표기 모순은 development_plan.md Phase 18 "착수 전 확인이 필요한 것" #3 참고 — 사용자 확정으로
    ///   원캡 담당). Phase 44부터 SEED 암호문 100자(PRD §16) — 전문 원문 로그에는 그대로 남고(PRD §16.3),
    ///   평문 PIN은 어떤 로그에도 남기지 않는다.</item>
    /// <item><c>#53</c> EMV DATA(ANS604) = <c>"0600"</c>(4자리 고정 길이 서브필드, 항상 이 값) +
    ///   <see cref="CardReadData.EmvEncodedData"/>(가변길이, "EMV 인코딩 데이터") — 나머지는 space로
    ///   채워 총 604바이트를 맞춘다(2026-08-27 사용자 확정). 이 필드 자체가 "4바이트 길이 서브필드 +
    ///   최대 600바이트 가변 데이터" 내부 구조를 가진 것이라, 앞 4바이트는 실제 데이터 길이가 아니라
    ///   이 서브필드의 최대 용량(600)을 고정으로 적는다.</item>
    /// </list>
    /// </summary>
    private static void FillCardApprovalFields(PosRequestTelegram request, CardReadData cardData, char[] pin)
    {
        char[] readerAuthId = cardData.ReaderAuthId;
        if (readerAuthId.Length != 16)
        {
            throw new InvalidOperationException(
                $"#43 조합용 리더기 인증 식별 번호가 16자가 아님(VAN이 조용히 거절하기 전에 여기서 드러나야 함): 길이={readerAuthId.Length}");
        }

        string programId = ProgramIdentifier;
        if (programId.Length != 16)
            throw new InvalidOperationException($"프로그램 식별자 상수가 16자가 아님: '{programId}'(길이={programId.Length})");

        // Phase 25 P25-3 — 아래 4개 필드(#43/#45/#46/#53)는 CardReadData의 char[] 필드 여러 개를
        // 이어붙여야 한다. 예전에는 string + 연산자로 새 string을 만들었지만(지울 수 없음), 이제
        // 조립용 char[] 버퍼를 직접 만들어 쓰고 즉시 지운다(try/finally) — 이 버퍼들은 이 메서드
        // 안에서 만들어져 이 메서드 안에서 소비되고 끝나므로 수명이 명확하다(P25-5 원칙과 동일).
        // 2026-11-19 P51 후속 B-1 — 조립 버퍼도 고정(pinned)해서 만든다. 아래 Telegram.Write 등의 할당이 GC를 부르면
        // 고정되지 않은 버퍼는 옮겨지고 옛 자리에 카드정보 사본이 남는다(Security/PinnedChars 참고). 각 finally의
        // 클리어는 그대로 두고, 메서드를 나갈 때 묶음이 한 번 더 지운 뒤 고정을 푼다.
        using var pins = new PinnedChars();

        char[] authNumber = pins.Allocate(32); // #43 보안단말기 인증번호 = 리더기(16)+프로그램(16)
        try
        {
            Array.Copy(readerAuthId, authNumber, 16);
            programId.CopyTo(0, authNumber, 16, 16);
            request.Telegram.Write(43, authNumber);
        }
        finally
        {
            SecureClear.Clear(authNumber);
        }

        request.Telegram.Write(44, cardData.FallbackCode);

        char[] decryptionInfo = pins.Allocate(18); // #45 복호화 정보 = 키버전(2)+TC(6)+모듈ID(10)
        try
        {
            Array.Copy(cardData.KeyVersion, 0, decryptionInfo, 0, 2);
            Array.Copy(cardData.Tc, 0, decryptionInfo, 2, 6);
            Array.Copy(cardData.ModuleId, 0, decryptionInfo, 8, 10);
            request.Telegram.Write(45, decryptionInfo);
        }
        finally
        {
            SecureClear.Clear(decryptionInfo);
        }

        // #46 암호화된 카드정보 = "0"+3자리 길이값(리더기 원문)+페이로드 = 4자리 길이 헤더+최대192바이트
        // = 196바이트(2026-09-01 사용자 확정, 위 클래스 주석 참고). 마커/WCC는 포함하지 않는다.
        char[] encryptedCardInfo = pins.Allocate(1 + cardData.EncryptedDataLengthText.Length + cardData.EncryptedData.Length);
        try
        {
            encryptedCardInfo[0] = '0';
            Array.Copy(cardData.EncryptedDataLengthText, 0, encryptedCardInfo, 1, cardData.EncryptedDataLengthText.Length);
            Array.Copy(cardData.EncryptedData, 0, encryptedCardInfo, 1 + cardData.EncryptedDataLengthText.Length, cardData.EncryptedData.Length);
            request.Telegram.Write(46, encryptedCardInfo);
        }
        finally
        {
            SecureClear.Clear(encryptedCardInfo);
        }

        request.Telegram.Write(48, MapTransactionInputType(cardData.Wcc));
        request.Telegram.Write(50, "2"); // 신용카드 승인 인증방식 고정값(SPEC p.17)
        // ToTelegramValue는 새 배열(SEED 암호문)을 돌려주므로 입력 pin의 클리어로는 커버되지 않는다 — 직접 지운다.
        char[] pinField = PinFieldEncoder.ToTelegramValue(pin);
        try
        {
            MemoryResidueProbe.Observer?.OnPinField(pinField); // Phase 51 관측(--memscan-test 전용, 운영은 null)
            request.Telegram.Write(51, pinField); // SEED 암호문 — 전문 원문 로그에는 그대로 남는다(PRD §16.3)
        }
        finally
        {
            SecureClear.Clear(pinField);
        }

        // #53 EMV DATA = "0600"(4자리 고정 길이 서브필드) + EMV 인코딩 데이터.
        char[] emvData = pins.Allocate(EmvDataSubfieldLengthPrefix.Length + cardData.EmvEncodedData.Length);
        try
        {
            EmvDataSubfieldLengthPrefix.CopyTo(0, emvData, 0, EmvDataSubfieldLengthPrefix.Length);
            Array.Copy(cardData.EmvEncodedData, 0, emvData, EmvDataSubfieldLengthPrefix.Length, cardData.EmvEncodedData.Length);
            request.Telegram.Write(53, emvData);
        }
        finally
        {
            SecureClear.Clear(emvData);
        }
    }

    /// <summary>#53 EMV DATA 내부의 4바이트 길이 서브필드 — 실제 데이터 길이가 아니라 이 서브필드의
    /// 최대 용량(600)을 항상 고정으로 적는다(2026-08-27 사용자 확정, 클래스 주석 참고).</summary>
    private const string EmvDataSubfieldLengthPrefix = "0600";

    /// <summary>Phase 25 P25-3 — Wcc가 <c>char[]</c>로 바뀌면서 문자열 스위치를 못 쓰므로 길이 1일
    /// 때만 단일 문자로 판정한다. 반환값("5"/"2"/"4")은 SPEC 고정 코드일 뿐 카드정보가 아니라
    /// string으로 둔다.</summary>
    private static string MapTransactionInputType(char[] wcc)
    {
        if (wcc.Length == 1)
        {
            switch (wcc[0])
            {
                case 'I': return "5"; // IC
                case ';': return "2"; // Swipe(MS)
                case 'P': return "4"; // Pay-On
            }
        }

        throw new InvalidOperationException(
            $"거래 입력 유형(#48)을 판단할 수 없는 WCC 값(길이={wcc.Length}) — 이 Flow는 IC/Swipe/Pay-On만 다룬다(RF/QR/Key-IN 등은 범위 밖)");
    }

    /// <summary>
    /// 보안단말기 인증번호(#43)의 프로그램 식별자 절반(16자, 여신협회 등록값). SPEC 확정 전까지
    /// <c>KFTC-IG-ICC0CN01</c>을 쓴다(2026-12-04 변경, 이전 <c>##KFTCTAXCAPZ001</c>(2026-12-03)·<c>##KFTCTAXCAP1001</c>(2026-10-02)·<c>KFTCTAXGIROCAP01</c>(2026-08-26 P17-6)) — 이 상수
    /// 하나만 바꾸면 되도록 이 자리에만 둔다.
    /// </summary>
    internal const string ProgramIdentifier = "KFTC-IG-ICC0CN01";

    /// <summary>
    /// 800000/902614가 공유하는 전체 흐름: 무결성 선행 → 알림창 IC → 카드리딩 라운드 →
    /// (<paramref name="requiresPin"/>이면 PIN 입력, Phase 18 P18-4) → 필드 채움
    /// (<paramref name="fillOneCapFields"/>로 전문별 위임) → **VAN 중계까지**(P17-5 확정 사항 3 — 두
    /// 전문의 카드리딩 로직은 완전히 동일하다).
    ///
    /// <b>VAN 중계가 이 메서드 안에 있는 이유</b>(2026-08-27, Phase 17 최종 검증 H-2 수정): 알림창
    /// 수명(<c>Show</c>~<c>Close</c>)과 결과 확정 게이트 봉인이 <b>VAN 구간까지 포함해</b> 하나의
    /// try/finally로 감싸여야 한다. 처음엔 이 메서드가 카드리딩까지만 하고 호출자가 VAN을 이어받게
    /// 나눴는데, 그러면 <c>finally</c>의 <c>_presenter.Close()</c>가 VAN보다 <b>먼저</b> 실행돼
    /// <see cref="RelayToVanAsync"/>의 <c>ChangeState(VanProcessing)</c>이 이미 닫힌 창에 도착했다 —
    /// 실제 <c>PaymentNoticePresenter</c>는 그 호출을 "무시 + Warn 로그"로 처리하므로 **VAN 통신 중
    /// 화면이 사용자에게 전혀 보이지 않는** 결함이 됐다(PRD §4.10 위반). Phase 15/16이 원래 이 구조를
    /// 하나의 try/finally로 유지하고 있었고, Phase 17 재구성에서 분리하며 생긴 회귀다.
    ///
    /// <b>결과 확정(<c>Gate.TryClaim(FlowResult)</c>) 시점(Phase 18 P18-4 재배치)</b>: PIN 단계가 없으면
    /// (800000) 카드리딩 성공 직후 그대로 확정한다(기존과 동일). PIN 단계가 있으면(902614) <see
    /// cref="CollectPinAsync"/>가 취소/Timeout과 PIN 완료를 경합시킨 뒤 **PIN이 이긴 경우에만** 이
    /// 메서드로 돌아와 확정한다 — 카드리딩이 끝난 순간부터 VAN 진입 직전까지 취소·ESC·Timeout이 계속
    /// 동작해야 하기 때문이다(로드맵 확정 사항, PIN 입력 중에도 취소 가능해야 함).
    /// </summary>
    private async Task<PosResponseTelegram> RunCardTransactionAsync(
        PosRequestTelegram request, string txId, int amountFieldNumber, bool requiresPin,
        Func<IReaderEndpoint, CardReadData, char[]?, PosResponseTelegram?> fillOneCapFields,
        ShopSettings? preloadedShopSettings = null)
    {
        // ===== 참여 후보 결정(§2.2.3) =====
        var settings = _loadSettings();
        string[] configuredPorts = { settings.Port1, settings.Port2 };
        var candidates = new List<IReaderEndpoint>();
        for (int i = 0; i < _readerEndpoints.Count && i < configuredPorts.Length; i++)
        {
            if (ComPortFormat.ToPortNumber(configuredPorts[i]) > 0)
                candidates.Add(_readerEndpoints[i]);
        }

        if (candidates.Count == 0)
        {
            FileLogger.Warn(LogCategory.Payment, "[PaymentOrchestrator] 설정된 리더기가 없음(양쪽 미사용) — 카드 리딩 시도 안 함", code: null, txId);
            return PosResponseTelegram.Failure(request, PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.NoReaderConfigured));
        }

        // ===== 무결성 선행 판정(§4.2) =====
        var participants = new List<IReaderEndpoint>();
        foreach (IReaderEndpoint candidate in candidates)
        {
            string comPortDisplay = candidate.ComPortDisplay;

            if (_integrityStore.HasSuccessToday(comPortDisplay))
            {
                FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] {comPortDisplay} 금일 무결성 성공 이력 있음 — 재검사 생략, 참여", code: null, txId);
                participants.Add(candidate);
                continue;
            }

            IntegrityCheckSequenceOutcome outcome = await candidate
                .RunIntegrityCheckAsync(IntegrityCommandTimeout, IntegrityCommandTimeout)
                .ConfigureAwait(false);

            if (outcome.IsSuccess)
            {
                FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] {comPortDisplay} 무결성 체크 성공 — 참여", code: null, txId);
                participants.Add(candidate);
            }
            else
            {
                // 2026-09-15 사용자 요청 — Detail도 함께 남긴다. Kind=Timeout일 때 이 값이
                // "DLL이 직접 보고한 타임아웃"인지 "앱이 로컬 타이머로 포기한 타임아웃"인지를
                // 구분해준다(RawReaderCommandResult.Timeout 주석 참고) — Kind만으로는 구분 불가.
                FileLogger.Warn(LogCategory.Payment, $"[PaymentOrchestrator] {comPortDisplay} 무결성 체크 실패(Kind={outcome.Kind}, Detail={outcome.Detail}) — 카드 리딩에서 제외", code: null, txId);
            }
        }

        if (participants.Count == 0)
        {
            FileLogger.Warn(LogCategory.Payment, "[PaymentOrchestrator] 참여 가능한 리더기 없음(무결성 전원 실패)", code: null, txId);
            return PosResponseTelegram.Failure(request, PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.IntegrityCheckFailure));
        }

        // ===== 알림창 + 카드 리딩 =====
        // P23-6 — 거래를 시작하는 이 지점에서 매번 새로 읽는다(캐시 금지, PRD.md §2.6). 진행 중인
        // 거래의 데드라인은 이 시점 이후로 다시 조회하지 않는다. 개선권장 3(CP2 Opus 리뷰) — 902614는
        // 호출자(HandleCardApprovalAsync)가 E06 검사용으로 이미 읽은 설정을 그대로 넘겨받아 재사용한다
        // (레지스트리 재접근 없음). 800000은 미리 읽은 설정이 없으므로 여기서 한 번 읽는다.
        ShopSettings shopSettings = preloadedShopSettings ?? _loadShopSettings();
        TimeSpan initialCardReadDeadline = _loadInitialCardReadDeadline(shopSettings);
        var scope = new TransactionScope(txId);
        using var deadline = new PaymentDeadline(initialCardReadDeadline);
        _ = MonitorDeadlineAsync(deadline, scope);

        // P22-6(PRD.md §1.5 경계 표 "거래 수명" — 거래 시작). 501008은 카드입력 데드라인이 없어(클래스
        // 요약 참고) 이 로그가 없다 — 800000/902614만 여기를 지난다.
        FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] 거래 시작 — 카드입력 데드라인 {initialCardReadDeadline.TotalSeconds:F0}초", code: null, txId);

        string transactionDateTime = DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        string amount = request.Read(amountFieldNumber);

        EventHandler onCanceled = (_, _) => OnCanceled(scope);

        // Phase 25 P25-6(PRD.md §4.2 #3~#6) — 거래가 진행되는 동안 계속 필요하므로 try 블록 안에서
        // 선언할 수 없다(조기 클리어 불가능, §4.3.3 하이브리드 원칙). 아래 finally가 접근할 수 있도록
        // try 앞으로 끌어올린다. roundResult가 null이면(카드 리딩 전 조기 실패 등) CardData?.Dispose()가
        // 무해하게 아무 일도 하지 않는다.
        CardReadRoundResult? roundResult = null;
        char[]? pin = null;

        try
        {
            _presenter.Canceled += onCanceled;
            _presenter.Show(PaymentNoticeState.IcCardRequest);

            roundResult = await RunCardReadingRoundsAsync(participants, amount, transactionDateTime, deadline, scope).ConfigureAwait(false);
            if (roundResult.EarlyFailureCode != null)
                return PosResponseTelegram.Failure(request, roundResult.EarlyFailureCode);

            // 902614만 여기서 PIN을 수집한다(Phase 18 P18-4) — 결과 확정은 PIN 대기가 끝난 뒤로
            // 미뤄진다(아래 TryClaim). PIN 대기 중 취소/Timeout이 이기면 CollectPinAsync가 이미
            // InterruptCode로 실패 응답을 만들어 돌려주므로 여기서는 그 값을 그대로 반환한다.
            if (requiresPin)
            {
                PinCollectionResult pinResult = await CollectPinAsync(scope, deadline, txId).ConfigureAwait(false);
                if (pinResult.EarlyFailureCode != null)
                    return PosResponseTelegram.Failure(request, pinResult.EarlyFailureCode);

                pin = pinResult.Pin;
            }

            // VAN 진입 직전에 이 거래를 FlowResult로 확정한다(선착순 규칙이 VAN 경계에서도 지켜지는
            // 지점 — 2025-08-25/2026-08-26 계승). PIN 단계가 있는 902614는 이 확정 시점이 카드리딩
            // 직후가 아니라 **PIN 입력 완료 후**로 옮겨졌다(Phase 18 P18-4) — 그래야 PIN 입력 중에도
            // 취소·ESC·Timeout이 계속 유효하다.
            if (!scope.Gate.TryClaim(TransactionOutcomeReason.FlowResult))
            {
                TransactionOutcomeReason reason = scope.Gate.ClaimedReason!.Value;
                FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] 카드 리딩(및 PIN 입력) 완료했으나 필드 채움 전 이미 확정됨({reason}) — 미진입", code: null, txId);
                // 2026-09-17 — 여기서 직접 무효화하지 않는다. TryClaim이 실패했다는 것은 이미 다른
                // 사유(취소/Timeout)가 scope.PendingParticipants(winner 포함) 전체에 대해
                // FireInterruptCleanupAsync를 예약해 뒀다는 뜻이다(CollectPinAsync의 같은 패턴과
                // 동일한 이유로 여기서 또 부르면 중복). 그 완료는 아래 finally가 기다린다.
                return PosResponseTelegram.Failure(request, InterruptCode(reason));
            }

            // VAN 구간부터는 취소가 결과를 바꾸지 않는다 — 위에서 이미 FlowResult로 확정했으므로
            // onCanceled가 이후에 불려도 TryClaim이 실패해 조용히 무시된다. 여기서는 구독만 끊는다.
            _presenter.Canceled -= onCanceled;

            PosResponseTelegram? fieldFillFailure = fillOneCapFields(roundResult.Winner!, roundResult.CardData!, pin);
            // #51 암호화가 끝났으므로 VAN 통신을 기다리기 전에 평문 PIN을 지운다(finally의 클리어는 취소·예외 경로용).
            SecureClear.Clear(pin);
            if (fieldFillFailure != null)
                return fieldFillFailure;

            // 알림창이 아직 열려 있는 상태에서 VAN으로 넘어간다(H-2 수정 — 클래스 주석 참고).
            // 채택된 리더기를 함께 넘긴다 — VAN 통신 실패 시 초기화 대상이다(PRD §4.10, H-3 수정).
            return await RelayToVanAsync(request, txId, roundResult.Winner).ConfigureAwait(false);
        }
        finally
        {
            _presenter.Canceled -= onCanceled;
            _presenter.Close();

            // Phase 25 P25-6(PRD.md §4.2 #3~#6) — 정상 종료·예외·카드리딩 타임아웃·사용자 취소·PIN
            // 타임아웃·조기 return 어느 경로든 여기로 모인다(try의 모든 return이 finally를 거친다).
            // roundResult.CardData(19개 필드)는 fillOneCapFields가 이미 다 써서(#43~53 조립) 이
            // 시점 이후로는 아무도 참조하지 않는다 — RelayToVanAsync는 roundResult.Winner만 받는다.
            // **request.Telegram(#7 요청 본문)은 여기서 지우지 않는다** — TransactionQueue의 예외
            // catch가 나중에 PosResponseTelegram.Failure(item.Request, ...)로 실패 응답을 합성할 때
            // item.Request.Telegram을 Clone()해야 하므로, 이 메서드의 finally가 먼저 지워버리면
            // 그 Clone이 이미 지워진 본문을 복제하게 된다(#3/#6/#7/#8/#51 외 필드가 전부 깨진 응답으로
            // POS에 나간다 — 구현 중 발견해 계획을 수정한 지점). 요청 본문의 클리어 시점은
            // TransactionQueue.WorkerLoop로 옮겼다(그쪽 finally는 응답 송신까지 끝난 뒤 실행된다).
            roundResult?.CardData?.Dispose();
            SecureClear.Clear(pin);

            if (scope.Gate.TryClaim(TransactionOutcomeReason.FlowResult, () => FireInterruptCleanupAsync(TransactionOutcomeReason.FlowResult, scope)))
            {
                FileLogger.Warn(LogCategory.Payment, "[PaymentOrchestrator] 결과가 확정되지 않은 채 거래가 종료됨(예외 경로로 추정) — 대기 중이던 리더기를 정리한다", code: null, txId);
            }

            // 2026-09-17 사용자 지적 — 취소/Timeout이 예약한 리더기 정리(0x60, FireInterruptCleanupAsync)가
            // 이 시점에 아직 끝나지 않았을 수 있다. TransactionQueue는 이 메서드가 반환하는 Task가
            // 완료돼야(=이 finally가 끝나야) POS 응답을 보내고 다음 거래를 큐에서 꺼낸다 — 여기서
            // 기다리지 않으면 "직전 거래의 0x60 정리"와 "다음 거래의 0x2B 시작"이 리더기 포트에서
            // 겹쳐 READER_ERR_BUSY가 나는 경합이 재현된다(실기 재현 확인됨). 정리가 필요 없던 정상
            // 거래는 PendingCleanupTask가 null이라 지연이 전혀 없다.
            if (scope.Gate.PendingCleanupTask is { } pendingCleanupTask)
            {
                await pendingCleanupTask.ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Phase 18(P18-4) — 902614 카드리딩 성공 후 PIN 4자리를 화면 키패드로 수집한다. <see
    /// cref="RunCardReadingRoundsAsync"/>의 <c>Task.WhenAny(broadcastTask, interruptTask)</c>와 정확히
    /// 같은 대기 패턴을 쓴다 — 새 대기 규약을 만들지 않는다.
    ///
    /// <b>구독 순서가 이 메서드의 핵심이다</b>: <see cref="IPaymentNoticePresenter.PinEntered"/> 구독을
    /// <see cref="IPaymentNoticePresenter.ChangeState"/>(PinEntry) 호출 <b>전에</b> 건다. Phase 15 Opus
    /// 리뷰 H-1이 취소에서 정확히 이 실수를 잡았다(Show 뒤에 구독을 걸어 그 사이의 취소가 유실됨) —
    /// 순서가 반대면 <c>FakePaymentNoticePresenter.FirePinEnteredSynchronouslyOnChangeState</c>처럼
    /// <c>ChangeState</c> 안에서 즉시 발화하는 PIN 완료가 구독자 없이 허공에 사라진다.
    ///
    /// PIN 대기 중 취소/Timeout이 이기면 <see cref="InterruptCode"/>로 실패 코드를 만들어 돌려준다.
    /// **리더기 초기화(0x60)는 여기서 별도로 보내지 않는다** — 취소/Timeout 확정은
    /// <c>gate.TryClaim</c>이 성공하는 순간 <c>OnCanceled</c>/<c>MonitorDeadlineAsync</c>가 이미
    /// <see cref="FireInterruptCleanup"/>으로 <c>scope.PendingParticipants</c>(카드리딩 라운드 참여자,
    /// winner 포함) 전원에게 0x60을 예약해 뒀다(2026-08-27 체크포인트 리뷰 M-1 — 처음엔 여기서도
    /// <c>winner.SendInvalidationInit()</c>을 불렀는데, <see cref="RunCardReadingRoundsAsync"/>의
    /// 인터럽트 대기 경로(<c>firstCompleted == interruptTask</c>)가 의도적으로 이 호출을 하지 않는
    /// 것과 같은 이유로 중복이었다 — 정리 책임은 <see cref="FireInterruptCleanup"/> 한 곳에만 둔다).
    /// 구독 해제는 <c>finally</c>에서 항상 수행한다(<see cref="Canceled"/>와 같은 누수 검증 대상).
    /// </summary>
    private async Task<PinCollectionResult> CollectPinAsync(TransactionScope scope, PaymentDeadline deadline, string txId)
    {
        deadline.Extend(UserInputStepExtension);
        FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] PIN 입력 단계 진입 — 데드라인 {UserInputStepExtension.TotalSeconds:F0}초 연장(남은데드라인={deadline.Remaining.TotalSeconds:F1}s)", code: null, txId);

        var pinTcs = new TaskCompletionSource<char[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<PinEnteredEventArgs> onPinEntered = (_, e) => pinTcs.TrySetResult(e.Pin);

        try
        {
            _presenter.PinEntered += onPinEntered; // ★ ChangeState보다 반드시 먼저(위 클래스 주석 참고)
            _presenter.ChangeState(PaymentNoticeState.PinEntry);

            Task<char[]> pinTask = pinTcs.Task;
            Task interruptTask = scope.Gate.Interrupted;
            Task firstCompleted = await Task.WhenAny(pinTask, interruptTask).ConfigureAwait(false);

            if (firstCompleted == interruptTask)
            {
                TransactionOutcomeReason reason = scope.Gate.ClaimedReason!.Value;
                FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] PIN 입력 대기 중 확정됨({reason}) — 즉시 실패 응답(리더기 초기화는 FireInterruptCleanup이 이미 예약함)", code: null, txId);

                // Phase 25 최종 전체 리뷰(2026-09-03) — 취소/Timeout이 근소한 차이로 이겼지만
                // 사용자가 4자리를 이미 완성한 경우, PaymentNoticeViewModel.CompletePinAsync가 만든
                // 복사본(char[4])이 이 경합에서 져 버려진다. 이 경로는 pin을 반환하지 않으므로
                // RunCardTransactionAsync의 finally에 있는 SecureClear.Clear(pin)이 닿지 못한다 —
                // 패자 CardData를 지우는 CardReadBroadcaster와 같은 방식으로, 결과가 도착하는 대로
                // fire-and-forget 연속 작업에서 지운다(이미 완료돼 있으면 즉시 실행된다).
                _ = pinTask.ContinueWith(
                    t => SecureClear.Clear(t.Result),
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                return PinCollectionResult.Early(InterruptCode(reason));
            }

            char[] pin = await pinTask.ConfigureAwait(false);
            FileLogger.Info(LogCategory.Payment, "[PaymentOrchestrator] PIN 4자리 입력 완료 — 통신중으로 진행(값은 로그에 남기지 않음)", code: null, txId);
            return PinCollectionResult.Success(pin);
        }
        finally
        {
            _presenter.PinEntered -= onPinEntered;
        }
    }

    /// <summary>
    /// PRD §4.3~§4.7 카드 리딩 라운드. Phase 15/16이 검증한 로직은 손대지 않았다 — 시그니처만
    /// <see cref="PosRequestTelegram"/>/<see cref="PosResponseTelegram"/>에 의존하지 않도록 다듬었다
    /// (문자열 코드만 돌려주고 응답 전문 조립은 호출자 몫).
    /// </summary>
    private async Task<CardReadRoundResult> RunCardReadingRoundsAsync(
        IReadOnlyList<IReaderEndpoint> participants, string amount, string transactionDateTime,
        PaymentDeadline deadline, TransactionScope scope)
    {
        string txId = scope.TransactionId;
        TransactionOutcomeGate gate = scope.Gate;
        IReadOnlyList<IReaderEndpoint> roundParticipants = participants;
        string transactionTypeCode = TransactionInfoRequestBuilder.TransactionTypeIc;

        for (int round = 1; round <= MaxCardReadRounds; round++)
        {
            if (gate.ClaimedReason is { } claimedBeforeRound)
            {
                FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] 카드 리딩 라운드 {round} 시작 전 이미 확정됨({claimedBeforeRound}) — 중단", code: null, txId);
                return CardReadRoundResult.Early(InterruptCode(claimedBeforeRound));
            }

            TransactionInfoRequest infoRequest = transactionTypeCode == TransactionInfoRequestBuilder.TransactionTypeIc
                ? TransactionInfoRequestBuilder.CreateIcRequest(transactionDateTime, amount, AidIndexDefault, Message1, Message2, Message3, Message4, PinBlockInputRequiredDefault)
                : TransactionInfoRequestBuilder.CreateFallbackRequest(transactionDateTime, amount, AidIndexDefault, Message1, Message2, Message3, Message4, PinBlockInputRequiredDefault);

            scope.PendingParticipants = roundParticipants;

            // 2026-09-16 사용자 지적 — 이 라운드의 로컬 타임아웃을 deadline.Remaining으로 맞춰봐야
            // "실제로 발동하는 순간은 항상 거래 전체 데드라인도 같이 만료되는 순간"이라 100% 중복이었다
            // (deadline.Extend() 이후에도 다음 라운드는 그 연장된 시점의 남은 시간을 그대로 받으므로
            // 이 관계가 항상 성립한다). 실측(2026-09-16 카드 미태그 테스트)에서 그 중복이 실제로
            // FireInterruptCleanup과 이 라운드의 방어적 0x60가 12ms 차이로 경합해 리더기 DLL에
            // COMMAND_NOT_ALLOWED(-1005)를 유발하는 것까지 확인했다 — 무해하지만 불필요한 트래픽이자
            // 로그 혼선이었다. POS 응답 타이밍을 결정하는 유일한 권한은 항상 PaymentDeadline이었으므로
            // (PaymentDeadline 클래스 요약 참고), 이 라운드 자체는 DLL 콜백 또는 상위
            // Task.WhenAny(broadcastTask, interruptTask)의 interruptTask가 이길 때까지만 살아있으면
            // 충분하다 — Timeout.InfiniteTimeSpan을 넘겨 이 라운드 자신의 로컬 타임아웃 발동을 없앤다.
            TimeSpan roundTimeout = Timeout.InfiniteTimeSpan;
            FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] 카드 리딩 라운드 {round}/{MaxCardReadRounds} 시작 — 참여 {roundParticipants.Count}대, 거래구분={transactionTypeCode}, 남은데드라인={deadline.Remaining.TotalSeconds:F1}s", code: null, txId);

            // 2026-11-17 독립 재검증 L-1 — 송신에 실패한 리더기는 대기 중인 명령이 없으므로 취소·타임아웃 정리 0x60 대상에서 뺀다
            // (보내면 이미 리셋된 readerId 때문에 Reader_OpenPort만 다시 시도한다 — 아래 DllCallFailure 분기 주석과 같은 이유).
            Task<CardReadBroadcastResult> broadcastTask = CardReadBroadcaster.SendAsync(roundParticipants, infoRequest, roundTimeout, txId,
                onSendFailed: scope.RemovePendingParticipant);
            Task interruptTask = gate.Interrupted;
            Task firstCompleted = await Task.WhenAny(broadcastTask, interruptTask).ConfigureAwait(false);

            if (firstCompleted == interruptTask)
            {
                TransactionOutcomeReason reason = gate.ClaimedReason!.Value;
                FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] 카드 리딩 라운드 {round} 대기 중 확정됨({reason}) — 리더기 응답을 기다리지 않고 즉시 처리", code: null, txId);

                // 2026-09-17 사용자 지적(실기 재현) — 위 PIN 취소 경로(788번째 줄 부근)와 대칭.
                // ReaderService.SendAndAwaitAsync가 이제 대체되는 라운드를 즉시 완료시키므로(2026-09-17
                // 수정) broadcastTask가 더 이상 영원히 매달리지는 않지만, 그 완료 결과가 실제 카드
                // 데이터를 담은 성공으로 도착할 가능성(예: 이 방어를 넣기 전 시점의 DLL 응답이 "대체됨"
                // 판정보다 먼저 도착하는 경합, 또는 장래 DLL/펌웨어 동작 변경)까지 방어한다 — 카드정보는
                // 필드별 판단 없이 전부 SecureClear 대상이라는 기존 방침(CardReadBroadcaster.cs 96번째
                // 줄 부근 "확정 사항 3")과 대칭을 맞춘다. 이미 완료돼 있으면 즉시 실행된다.
                _ = broadcastTask.ContinueWith(
                    t =>
                    {
                        if (t.Result.HasWinner)
                        {
                            t.Result.WinnerOutcome!.CardData?.Dispose();
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                return CardReadRoundResult.Early(InterruptCode(reason));
            }

            CardReadBroadcastResult broadcast = await broadcastTask.ConfigureAwait(false);

            if (!broadcast.HasWinner)
            {
                if (!gate.TryClaim(TransactionOutcomeReason.FlowResult))
                {
                    TransactionOutcomeReason reason = gate.ClaimedReason!.Value;
                    FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] 카드 리딩 라운드 {round} 완료 시점에 이미 확정됨({reason}) — 우선 처리", code: null, txId);
                    return CardReadRoundResult.Early(InterruptCode(reason));
                }

                FileLogger.Warn(LogCategory.Payment, $"[PaymentOrchestrator] 카드 리딩 라운드 {round} — 참여 리더기 전원 송신 실패(또는 참여자 없음)", code: null, txId);
                return CardReadRoundResult.Early(PosResultCodeMapper.ReaderBroadcastNoWinnerCode);
            }

            IReaderEndpoint winner = broadcast.Winner!;
            CardReadCommandOutcome outcome = broadcast.WinnerOutcome!;

            switch (outcome.Kind)
            {
                case ReaderCommandOutcomeKind.Success:
                    if (outcome.CardData == null)
                    {
                        if (!gate.TryClaim(TransactionOutcomeReason.FlowResult))
                        {
                            TransactionOutcomeReason reason = gate.ClaimedReason!.Value;
                            // 2026-09-17 — 여기서 직접 무효화하지 않는다(TryClaim 실패 = 이미 다른
                            // 사유가 scope.PendingParticipants 전체에 대해 정리를 예약함, 위 finally
                            // 주석과 동일한 이유).
                            return CardReadRoundResult.Early(InterruptCode(reason));
                        }

                        FileLogger.Error(LogCategory.Payment, "[PaymentOrchestrator] 응답코드 00인데 CardData가 없음 — 방어적으로 실패 처리", code: null, txId);
                        await winner.SendInvalidationInitAsync(InvalidationTimeout).ConfigureAwait(false);
                        return CardReadRoundResult.Early(PosResultCodeMapper.ReaderNoCardDataDefensiveCode);
                    }

                    FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] 카드 리딩 성공(라운드 {round}) — 필드 채움 단계로", code: null, txId);

                    // P22-7(PRD.md §1.6 관측 지점 "카드리딩 응답 — 거래마다, 자동"). 값 자체는 로그에
                    // 남기지 않는다(ObservedIdentityStore 클래스 요약) — DB에만 원문 저장.
                    //
                    // Phase 25 P25-3 예외(PRD.md §4.2 #14 근거) — ReaderAuthId는 CardReadData의 다른
                    // 18개 필드와 동일하게 char[]로 관리되고 거래 종료 시 Dispose 대상이지만, 이
                    // SQLite 저장 호출은 문자열 인자를 요구하는 기존 API(ObservedIdentityStore.Upsert,
                    // Phase 22)라 여기서만 예외적으로 new string(...)을 만든다. 카드소유자 정보가
                    // 아니라 리더기 하드웨어 식별자라 영속화 자체는 Phase 22 결정을 유지한다 — "메모리
                    // 안 char[]는 지우면서 DB엔 남긴다"는 비대칭은 대상이 다르기 때문이다(장비 식별자
                    // vs 카드정보).
                    _observedIdentityStore.Upsert(winner.ComPortDisplay, ObservedIdentityStore.ReaderAuthIdKey, new string(outcome.CardData.ReaderAuthId));

                    return CardReadRoundResult.Success(winner, outcome.CardData);

                case ReaderCommandOutcomeKind.BusinessFailure when outcome.IsFallback:
                    deadline.Extend(UserInputStepExtension);
                    FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] FALLBACK(07) — MS 재요청(채택된 그 리더기에만, 거래구분 F), 데드라인 {UserInputStepExtension.TotalSeconds:F0}초 연장", code: null, txId);
                    _presenter.ChangeState(PaymentNoticeState.FallbackCardRequest);
                    roundParticipants = new[] { winner };
                    transactionTypeCode = TransactionInfoRequestBuilder.TransactionTypeFallback;
                    continue;

                case ReaderCommandOutcomeKind.BusinessFailure when outcome.IsRetryCode12:
                    deadline.Extend(UserInputStepExtension);
                    FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] 응답코드 12(IC 카드를 MS로 긁음 — IC 우선) — IC 재삽입 안내 후 재요청(채택된 그 리더기에만, 거래구분 유지), 데드라인 {UserInputStepExtension.TotalSeconds:F0}초 연장", code: null, txId);
                    // 2026-12-02 보안인증 수정사항 3 — 07이 MS 화면으로 바꾸는 것처럼 12는 IC 재삽입 안내 화면으로 바꾼다(PRD §4.5).
                    _presenter.ChangeState(PaymentNoticeState.IcRetryCardRequest);
                    roundParticipants = new[] { winner };
                    continue;

                case ReaderCommandOutcomeKind.BusinessFailure:
                    if (!gate.TryClaim(TransactionOutcomeReason.FlowResult))
                    {
                        TransactionOutcomeReason reason = gate.ClaimedReason!.Value;
                        return CardReadRoundResult.Early(InterruptCode(reason));
                    }

                    FileLogger.Warn(LogCategory.Payment, $"[PaymentOrchestrator] 카드 리딩 실패 — 응답코드={outcome.ResponseCode}", code: null, txId);
                    await winner.SendInvalidationInitAsync(InvalidationTimeout).ConfigureAwait(false);
                    return CardReadRoundResult.Early(PosResultCodeMapper.ToTelegramCode(outcome));

                case ReaderCommandOutcomeKind.Timeout:
                    // 리더기 로컬 명령 타임아웃 — 거래 전체 Timeout(E02)과 사용자에게 같은 결과여야
                    // 하므로 outcome 기반 매핑(R2x)이 아니라 PosPaymentResultCode.Timeout을 쓴다
                    // (PosResultCodeMapper 클래스 주석, 이 kind로 outcome 오버로드를 호출하면 예외가
                    // 나도록 만들어 뒀다 — 실수로 R코드가 섞여 들어가는 걸 막는 안전장치).
                    if (!gate.TryClaim(TransactionOutcomeReason.FlowResult))
                    {
                        TransactionOutcomeReason reason = gate.ClaimedReason!.Value;
                        return CardReadRoundResult.Early(InterruptCode(reason));
                    }

                    FileLogger.Warn(LogCategory.Payment, $"[PaymentOrchestrator] 리더기 명령 타임아웃(라운드 {round})", code: null, txId);
                    await winner.SendInvalidationInitAsync(InvalidationTimeout).ConfigureAwait(false);
                    return CardReadRoundResult.Early(PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.Timeout));

                // 2026-09-16 사용자 지적(케이블 뽑기 실기 테스트로 발견) — DllCallFailure는
                // SendCommandSafe 자체가 리더기에 명령을 보내지도 못한 경우다(포트 없음 등,
                // ReaderCommandOutcomeKind.DllCallFailure 문서 참고). 무효화(0x60)할 "리더기가 응답
                // 대기 중인 상태" 자체가 애초에 성립하지 않는데도 winner.SendInvalidationInit()을
                // 부르면, 그 호출이 다시 SendCommandSafe를 타면서 이미 -1로 리셋된 readerId 때문에
                // Reader_OpenPort를 한 번 더(불필요하게) 재시도한다 — 실측(포트 없음 케이스)에서
                // Reader_OpenPort가 같은 실패로 2번 찍히는 것으로 확인됨. CommunicationError는
                // 반대로 명령이 실제로 전달된 뒤 CALLBACK에서 통신 오류가 난 경우라(RawReaderCommandResult
                // CommunicationError 생성 위치 참고) 리더기가 여전히 WAITING_RESPONSE일 수 있으므로
                // 무효화가 여전히 유효하다 — 이 둘을 분리한다.
                case ReaderCommandOutcomeKind.DllCallFailure:
                    if (!gate.TryClaim(TransactionOutcomeReason.FlowResult))
                    {
                        return CardReadRoundResult.Early(InterruptCode(gate.ClaimedReason!.Value));
                    }

                    string dllCallFailureCode = PosResultCodeMapper.ToTelegramCode(outcome);
                    FileLogger.Error(LogCategory.Payment, $"[PaymentOrchestrator] 카드 리딩 DLL 연동 실패(Kind={outcome.Kind}): {outcome.Detail}", dllCallFailureCode, txId);
                    return CardReadRoundResult.Early(dllCallFailureCode);

                default: // CommunicationError
                    if (!gate.TryClaim(TransactionOutcomeReason.FlowResult))
                    {
                        TransactionOutcomeReason reason = gate.ClaimedReason!.Value;
                        return CardReadRoundResult.Early(InterruptCode(reason));
                    }

                    string readerDllFailureCode = PosResultCodeMapper.ToTelegramCode(outcome);
                    FileLogger.Error(LogCategory.Payment, $"[PaymentOrchestrator] 카드 리딩 DLL 연동 실패(Kind={outcome.Kind}): {outcome.Detail}", readerDllFailureCode, txId);
                    await winner.SendInvalidationInitAsync(InvalidationTimeout).ConfigureAwait(false);
                    return CardReadRoundResult.Early(readerDllFailureCode);
            }
        }

        if (!gate.TryClaim(TransactionOutcomeReason.FlowResult))
        {
            TransactionOutcomeReason reason = gate.ClaimedReason!.Value;
            return CardReadRoundResult.Early(InterruptCode(reason));
        }

        FileLogger.Warn(LogCategory.Payment, $"[PaymentOrchestrator] 카드 리딩 재요청 상한({MaxCardReadRounds}) 초과", code: null, txId);
        foreach (IReaderEndpoint p in roundParticipants)
            await p.SendInvalidationInitAsync(InvalidationTimeout).ConfigureAwait(false);
        return CardReadRoundResult.Early(PosResultCodeMapper.ReaderRetryLimitExceededCode);
    }

    /// <summary>
    /// VAN 중계(PRD §4.10). 성공하면 VAN 응답 바이트를 그대로 relay하고(P17-3), 통신 실패면 D 코드로
    /// 실패 응답을 합성한다. **VAN 응답 내용(승인/거절)은 해석하지 않는다** — relay 원칙.
    ///
    /// <paramref name="cardReadWinner"/>는 PRD §4.10의 "실패 시 Reader 초기화"를 위해 받는다
    /// (2026-08-27, Phase 17 최종 검증 H-3 수정 — Phase 15의 <c>RunVanApprovalAsync</c>가 VAN 실패
    /// 경로에서 <c>Winner?.SendInvalidationInit()</c>을 호출하고 있었는데 Phase 17 재구성에서 winner
    /// 참조와 함께 통째로 빠졌다). `501008`은 카드리딩이 없어 <c>null</c>이다.
    /// </summary>
    private async Task<PosResponseTelegram> RelayToVanAsync(PosRequestTelegram request, string txId, IReaderEndpoint? cardReadWinner)
    {
        _presenter.ChangeState(PaymentNoticeState.VanProcessing);

        VanRelayOutcome outcome = await _vanRelay.RelayAsync(request).ConfigureAwait(false);

        switch (outcome.Kind)
        {
            case VanRelayOutcomeKind.Success:
                // 승인/거절 어느 쪽이든 리더기를 초기화하지 않는다(2026-08-27 확정).
                // 이유는 relay 원칙(응답코드 미해석) 때문이 아니라 **리더기 상태가 둘이 동일하기
                // 때문**이다 — 리더기는 0x3B로 카드 데이터를 돌려준 시점에 자기 명령을 끝냈고, 그 뒤
                // VAN에서 승인이 났는지 거절됐는지는 알지도 못한다. 따라서 "승인엔 init 안 하고 거절엔
                // 한다"는 구분 자체가 리더기 관점에서 성립하지 않는다(Phase 15의 RunVanApprovalAsync가
                // 거절에만 init하던 비대칭은 근거 없는 코드였다). Phase 16 실장비 검증에서 연속 4건
                // 승인 거래를 중간 초기화 없이 수행해 다음 거래로 상태가 새지 않는 것도 실증됐다.
                FileLogger.Info(LogCategory.Payment, "[PaymentOrchestrator] VAN 응답 수신 — relay", code: null, txId);
                return PosResponseTelegram.Relay(request.Schema, outcome.ResponseBody!);

            default: // CommunicationFailure
                // 이 경로에서만 초기화한다. 근거는 "리더기가 정리를 필요로 해서"가 아니라(위 Success
                // 주석과 같은 이유로 리더기 상태는 여기서도 동일하다) PRD §4.10의 "실패 시 Reader
                // 초기화" 문구를 문자 그대로 지키기 위함이다. 2026-09-17 — 예전엔 "fire-and-forget이라
                // 비용이 없다"는 이유로 결과를 기다리지 않았는데, 그 비용은 이 호출 지점이 아니라
                // 다음 거래(리더기 정리가 덜 끝난 채로 카드 리딩을 시작)가 치른다는 게 실기로
                // 확인돼(READER_ERR_BUSY) 응답까지 기다리는 버전으로 바꿨다.
                string vanFailureCode = PosResultCodeMapper.ToTelegramCode(outcome.FailureKind!.Value);
                FileLogger.Error(LogCategory.Payment, $"[PaymentOrchestrator] VAN DLL 통신 실패: {outcome.Detail}", vanFailureCode, txId);
                if (cardReadWinner != null)
                {
                    await cardReadWinner.SendInvalidationInitAsync(InvalidationTimeout).ConfigureAwait(false);
                }

                return PosResponseTelegram.Failure(request, vanFailureCode);
        }
    }

    /// <summary>취소 알림 — <see cref="IPaymentNoticePresenter.Canceled"/>는 UI 스레드에서 발생한다.
    /// 게이트 확정만 이 자리에서 동기로 하고, 실제 0x60 발사(및 응답 대기)는
    /// <see cref="FireInterruptCleanupAsync"/>가 <c>Task.Run</c>으로 넘긴다 — 이 메서드(UI 스레드)
    /// 자신은 그 완료를 기다리지 않는다. 그 완료를 실제로 기다리는 지점은
    /// <c>TransactionOutcomeGate.PendingCleanupTask</c>를 소비하는 <c>RunCardTransactionAsync</c>의
    /// <c>finally</c>다(2026-09-17 — 리더기 정리가 안 끝난 채로 다음 거래가 큐에서 꺼내지는 경합을
    /// 막기 위해 신설).</summary>
    private void OnCanceled(TransactionScope scope)
    {
        if (scope.Gate.TryClaim(TransactionOutcomeReason.UserCanceled, () => FireInterruptCleanupAsync(TransactionOutcomeReason.UserCanceled, scope)))
        {
            FileLogger.Info(LogCategory.Payment, "[PaymentOrchestrator] 사용자 취소 통지 수신 — 거래 확정(UserCanceled)", code: null, scope.TransactionId);
        }
        else
        {
            FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] 사용자 취소 통지 수신 — 이미 다른 사유({scope.Gate.ClaimedReason})로 확정되어 무시", code: null, scope.TransactionId);
        }
    }

    /// <summary>거래 데드라인(PRD §4.9)을 감시한다. 실제로 만료됐을 때만 게이트를 Timeout으로 확정
    /// 시도한다.</summary>
    private async Task MonitorDeadlineAsync(PaymentDeadline deadline, TransactionScope scope)
    {
        bool actuallyExpired = await deadline.WaitForExpiryAsync().ConfigureAwait(false);
        if (!actuallyExpired)
            return;

        if (scope.Gate.TryClaim(TransactionOutcomeReason.Timeout, () => FireInterruptCleanupAsync(TransactionOutcomeReason.Timeout, scope)))
        {
            FileLogger.Warn(LogCategory.Payment, "[PaymentOrchestrator] 거래 데드라인 만료 — 거래 확정(Timeout)", code: null, scope.TransactionId);
        }
    }

    /// <summary>
    /// 취소/Timeout 정리 경로를 하나로 통일한다 — 대기 중인 참여 리더기 전부에 0x60을 보내고
    /// **실제 0x70 응답(또는 타임아웃)까지** 기다린다(2026-09-17 — 예전엔 <c>SendInvalidationInit()</c>로
    /// 쏘기만 하고 끝냈는데, 그 직후 다음 거래가 큐에서 곧바로 카드 리딩(0x2B)을 시작해 리더기가
    /// 아직 0x60을 처리 중이라 <c>READER_ERR_BUSY</c>가 나는 것이 실기(902614 두 건을 거의 동시에
    /// 보내는 시나리오)로 재현됐다).
    ///
    /// <b>이 메서드 자신은 이 작업의 완료를 기다리지 않는다</b> — <c>Task.Run</c>으로 시작만 하고
    /// 그 <see cref="Task"/> 핸들을 즉시 반환한다(호출자인 <c>TransactionOutcomeGate.TryClaim</c>이
    /// 이 반환값을 <c>PendingCleanupTask</c>에 저장). 실제로 이 완료를 기다리는 지점은
    /// <c>RunCardTransactionAsync</c>의 <c>finally</c> 하나뿐이다 — 그래야 사용자 취소를 알린
    /// UI 스레드나 데드라인 감시 루프 자신은 블로킹되지 않으면서도, 이 거래의 POS 응답이 실제로
    /// 나가는 시점(=다음 거래가 큐에서 꺼내지는 시점)만큼은 이 정리가 끝난 뒤로 미뤄진다.
    /// </summary>
    private static Task FireInterruptCleanupAsync(TransactionOutcomeReason reason, TransactionScope scope)
    {
        IReadOnlyList<IReaderEndpoint> pending = scope.PendingParticipants;
        FileLogger.Info(LogCategory.Payment, $"[PaymentOrchestrator] {reason} 확정 — 대기 중인 참여 리더기 {pending.Count}대에 초기화(0x60) 전송(응답 대기 포함, 백그라운드)", code: null, scope.TransactionId);

        return Task.Run(async () =>
        {
            foreach (IReaderEndpoint endpoint in pending)
            {
                try
                {
                    // 2026-09-17 사용자 지적(실기 재현) — 이전엔 이 결과를 그냥 버렸다. 카드리딩
                    // 응답(0x2B/0x3B)과 이 초기화(0x60)가 리더기 쪽에서 겹치면 0x60 자체가 정상
                    // 응답을 못 받고 타임아웃 나는 경우가 실기로 확인됐는데, 그 사실이 KFTCTaxCAP
                    // 로그에는 전혀 안 남고 리더기 DLL 자체 로그(KFTCReaderLog)를 따로 열어야만
                    // 보였다 — 이번 세션의 "로그만 보고 파악되게 하자" 방향과 맞춰 성공(00)이
                    // 아니면 WARN으로 남긴다(재시도는 하지 않는다 — 다음 거래 시작 시 리더기가
                    // 여전히 준비 안 됐다면 그 시점의 0x2B 자체가 READER_ERR_BUSY 등으로 실패해
                    // 드러난다).
                    InitCommandOutcome outcome = await endpoint.SendInvalidationInitAsync(InvalidationTimeout).ConfigureAwait(false);
                    if (outcome.Kind != ReaderCommandOutcomeKind.Success)
                    {
                        FileLogger.Warn(
                            LogCategory.Reader,
                            $"[PaymentOrchestrator] {reason} 처리 중 리더기 초기화(0x60) 응답 이상(Kind={outcome.Kind}, Detail={outcome.Detail}) — 다음 거래에서 리더기가 아직 준비 안 됐을 수 있음",
                            code: null, scope.TransactionId);
                    }
                }
                catch (Exception ex)
                {
                    FileLogger.Warn(LogCategory.Reader, $"[PaymentOrchestrator] {reason} 처리 중 리더기 초기화 실패(무시하고 계속): {ex.Message}");
                }
            }
        });
    }

    /// <summary>취소/Timeout으로 확정된 거래의 SPEC 코드. <see cref="TransactionOutcomeReason.FlowResult"/>
    /// 는 이 메서드가 다루지 않는다 — 정상 흐름은 이미 자기 자신의 코드를 알고 있다.</summary>
    private static string InterruptCode(TransactionOutcomeReason reason) => reason switch
    {
        TransactionOutcomeReason.UserCanceled => PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.UserCanceled),
        TransactionOutcomeReason.Timeout => PosResultCodeMapper.ToTelegramCode(PosPaymentResultCode.Timeout),
        _ => throw new InvalidOperationException($"FlowResult은 인터럽트 코드를 만들지 않는다: {reason}"),
    };

    /// <summary>
    /// 로그 상관용 식별자. **SPEC `#9`(키오스크/요청기관 전문 관리 번호, AN12)를 쓴다** — SPEC이
    /// "발급기별 전송 일자별 유일한 값"으로 정의한 이 프로젝트의 정식 상관관계 키이고, 3전문 공통부에
    /// 항상 kiosk가 채워 보낸다. 이 값으로 로그를 남겨야 POS·VAN 로그와 같은 거래를 맞대어 추적할 수
    /// 있다(2026-08-27, Phase 17 최종 검증 M-1 수정 — 그전엔 <c>GetHashCode()</c> 기반 값을 써서
    /// 프로세스 밖에서는 아무 의미가 없었다).
    ///
    /// 비어 있으면(POS가 안 채웠거나 공백) 전문 종별 + 객체 해시로 대체한다 — 로그에서 거래를
    /// 구분하는 최소 수단은 남겨야 하기 때문이다.
    /// </summary>
    private static string LogTxId(PosRequestTelegram request)
    {
        string managementNumber = request.Read(TelegramManagementNumberFieldNumber);
        return managementNumber.Length > 0
            ? managementNumber
            : $"{request.TransactionTypeCode}-NOID-{request.GetHashCode():X8}";
    }

    /// <summary>SPEC `#9` — 요청기관(501008)/은행·센터(800000·902614) 전문 관리 번호. 이름 표기는
    /// 전문마다 다르지만 오프셋·길이·용도는 같다(<c>PosCommonHeader</c> 주석 참고).</summary>
    private const int TelegramManagementNumberFieldNumber = 9;

    /// <summary>
    /// 거래 1건 동안만 존재하는 상태 묶음(Phase 16 체크포인트 리뷰 H-1 계승). 결과 확정 게이트와
    /// "취소/Timeout 시 초기화할 리더기 목록"을 함께 들고 다닌다 — 인스턴스 필드에 두면 앞 거래의
    /// 뒤늦은 콜백이 다음 거래의 리더기를 초기화할 위험이 있다(자세한 이유는 Phase 16 문서 참고).
    /// </summary>
    private sealed class TransactionScope
    {
        private volatile IReadOnlyList<IReaderEndpoint> _pendingParticipants = Array.Empty<IReaderEndpoint>();

        internal TransactionScope(string transactionId)
        {
            TransactionId = transactionId;
        }

        internal string TransactionId { get; }

        internal TransactionOutcomeGate Gate { get; } = new();

        internal IReadOnlyList<IReaderEndpoint> PendingParticipants
        {
            get => _pendingParticipants;
            set => _pendingParticipants = value;
        }

        /// <summary>2026-11-17 독립 재검증 L-1 — 송신에 실패한 리더기를 정리 대상에서 뺀다. 브로드캐스터의 이어 실행(스레드풀)에서
        /// 불리고 라운드 시작(워커)과 겹칠 수 있어, 목록을 새로 만들어 비교·교환으로 바꾼다(읽는 쪽은 늘 완성된 목록만 본다).</summary>
        internal void RemovePendingParticipant(IReaderEndpoint endpoint)
        {
            while (true)
            {
                IReadOnlyList<IReaderEndpoint> current = _pendingParticipants;
                if (!System.Linq.Enumerable.Contains(current, endpoint))
                    return;
                IReadOnlyList<IReaderEndpoint> next = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(current, p => !ReferenceEquals(p, endpoint)));
                if (ReferenceEquals(Interlocked.CompareExchange(ref _pendingParticipants, next, current), current))
                    return;
            }
        }
    }

    /// <summary>카드 리딩 라운드의 결과 — <see cref="EarlyFailureCode"/>가 있으면 즉시 실패 응답을
    /// 합성할 SPEC 코드(실패/타임아웃/취소), 없으면 <see cref="Winner"/>/<see cref="CardData"/>로 필드
    /// 채움 단계를 진행한다.</summary>
    private sealed class CardReadRoundResult
    {
        private CardReadRoundResult(string? earlyFailureCode, IReaderEndpoint? winner, CardReadData? cardData)
        {
            EarlyFailureCode = earlyFailureCode;
            Winner = winner;
            CardData = cardData;
        }

        internal string? EarlyFailureCode { get; }

        internal IReaderEndpoint? Winner { get; }

        internal CardReadData? CardData { get; }

        internal static CardReadRoundResult Early(string code) => new(code, null, null);

        internal static CardReadRoundResult Success(IReaderEndpoint winner, CardReadData cardData) => new(null, winner, cardData);
    }

    /// <summary>PIN 수집(<see cref="CollectPinAsync"/>)의 결과 — <see cref="EarlyFailureCode"/>가 있으면
    /// PIN 대기 중 취소/Timeout이 이겼다는 뜻(즉시 실패 응답), 없으면 <see cref="Pin"/>에 입력된 4자리가
    /// 담긴다. <see cref="CardReadRoundResult"/>와 정확히 같은 모양(Phase 18 P18-4).</summary>
    private sealed class PinCollectionResult
    {
        private PinCollectionResult(string? earlyFailureCode, char[]? pin)
        {
            EarlyFailureCode = earlyFailureCode;
            Pin = pin;
        }

        internal string? EarlyFailureCode { get; }

        internal char[]? Pin { get; }

        internal static PinCollectionResult Early(string code) => new(code, null);

        internal static PinCollectionResult Success(char[] pin) => new(null, pin);
    }
}
