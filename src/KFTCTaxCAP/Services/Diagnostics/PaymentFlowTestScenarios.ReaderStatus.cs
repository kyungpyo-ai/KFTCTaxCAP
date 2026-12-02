using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using KFTCTaxCAP.Protocol.Pos;
using KFTCTaxCAP.Protocol.Pos.Schemas;
using KFTCTaxCAP.Services.Payment;
using KFTCTaxCAP.Services.Reader;
using KFTCTaxCAP.Services.Storage;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 53 P53-5(docs/payment_relay/development_plan.md) — 리더기 상태 확인 전문 <c>999998</c>(PRD.md §19) 시나리오.
/// <see cref="FakeReaderEndpoint"/>의 <c>StatusOutcome</c>/<c>StatusDelay</c>/<c>StatusException</c>로 리더기 결과를 지정하고,
/// 실제 <see cref="PaymentOrchestrator"/>(→ <see cref="ReaderStatusInquiryHandler"/>)를 통과시킨다. <b>모든 시나리오에서 응답이
/// 128바이트인지</b>, 공통부 echo·<c>#3</c>=<c>0210</c>·<c>0x00</c> 없음·프레임 머리 <c>0128</c>을 함께 확인한다(<see cref="CheckStatusShape"/>).
///
/// 전문 계층 자가진단(스키마 POSITION·<c>Build</c>/<c>BuildFailure</c> 바이트, P53-1)과 리터럴 위치 검사(P53-2)도 이 하네스에서 돈다
/// (<see cref="ReaderStatusInquirySelfTest"/>). 매퍼 단위 확인(P53-2)은 응답 코드 표와 함께 <c>--response-code-test</c>에 남는다.
/// </summary>
internal static partial class PaymentFlowTestScenarios
{
    private const string StatusTag = "P53-5";

    /// <summary>0x71 원문 길이 그대로(인증 식별 번호 16, 모듈 ID 10) — 999998 응답 필드 길이와 같다.</summary>
    private const string AuthId1 = "READERAUTH-00001";
    private const string AuthId2 = "READERAUTH-00002";
    private const string ModuleId1 = "MDA1Y6####";
    private const string ModuleId2 = "MDB1Y6####";

    private static async Task RunReaderStatusInquiryScenarios()
    {
        // P53-1·P53-2 자가진단 편입(전문 계층·리터럴 위치) — 판정 델리게이트만 넘긴다.
        ReaderStatusInquirySelfTest.RunTelegramChecks(CheckWithDetail);
        ReaderStatusInquirySelfTest.RunLiteralLocationChecks(CheckWithDetail);

        await StatusScenario1_BothReadersNormal().ConfigureAwait(false);
        await StatusScenario2_CardInsertedIsResponded().ConfigureAwait(false);
        await StatusScenario3_Reader2Unused().ConfigureAwait(false);
        await StatusScenario4_BothUnusedYieldsE04().ConfigureAwait(false);
        await StatusScenario5_SetupScreenOpenYieldsE03().ConfigureAwait(false);
        await StatusScenario6_Reader1TimeoutReader2Normal().ConfigureAwait(false);
        await StatusScenario7_BusinessFailureOnlyIsResponded().ConfigureAwait(false);
        await StatusScenario8_BothNoResponse().ConfigureAwait(false);
        await StatusScenario9_Reader1TimeoutReader2PortOpenFail().ConfigureAwait(false);
        await StatusScenario10_Reader1UnusedReader2CommunicationError().ConfigureAwait(false);
        StatusScenario11_HandlerExceptionFallsBackToE99ThroughQueue();
        await StatusScenario12_StatusInquiryDoesNotOverwriteLastTransaction().ConfigureAwait(false);
        await StatusScenario13_ReadersAreQueriedConcurrently().ConfigureAwait(false);
    }

    /// <summary><see cref="SelfCheck"/> 모양의 판정(실패 시 상세를 이름 뒤에 붙인다).</summary>
    private static void CheckWithDetail(string name, bool ok, string? detail = null) =>
        Check(ok || detail is null ? name : $"{name} — {detail}", ok);

    // ===================================================================== 시나리오

    /// <summary>1. 두 대 정상(00/00) → <c>#7=000</c>, R00/R00, 인증 식별 번호·모듈 ID 원문, observed_identity upsert 2건.
    /// 독립 경로라 무결성 체크·카드리딩·VAN·알림창·§7 저장이 없다.</summary>
    private static async Task StatusScenario1_BothReadersNormal()
    {
        const string L = "999998(1 두 대 정상)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out var presenter, out var gate, out var vanRelay, out var store, out string dbPath,
            port1: "COM 05", port2: "COM 03");
        r1.StatusOutcome = StatusCommandOutcome.Success("00", AuthId1, ModuleId1);
        r2.StatusOutcome = StatusCommandOutcome.Success("00", AuthId2, ModuleId2);

        byte[] body = await ProcessStatusAsync(L, orchestrator, CreateStatusRequest()).ConfigureAwait(false);

        CheckField(L, body, 7, "000");
        CheckField(L, body, 14, "R00");
        CheckField(L, body, 15, AuthId1);
        CheckField(L, body, 16, ModuleId1);
        CheckField(L, body, 17, "R00");
        CheckField(L, body, 18, AuthId2);
        CheckField(L, body, 19, ModuleId2);
        Check($"{StatusTag} {L}: 리더기별 0x61 1회씩(실제 {r1.StatusCallCount}/{r2.StatusCallCount})", r1.StatusCallCount == 1 && r2.StatusCallCount == 1);
        Check($"{StatusTag} {L}: 명령 타임아웃 5초 전달(실제 {r1.LastStatusTimeout.TotalSeconds}/{r2.LastStatusTimeout.TotalSeconds}초)",
            r1.LastStatusTimeout == TimeSpan.FromSeconds(5) && r2.LastStatusTimeout == TimeSpan.FromSeconds(5)
            && PaymentOrchestrator.ReaderStatusCommandTimeout == TimeSpan.FromSeconds(5));

        Dictionary<string, string> observed = ReadObservedReaderAuthIds(dbPath);
        Check($"{StatusTag} {L}: observed_identity upsert 2건(COM 05·COM 03, 값 일치 — 실제 {observed.Count}건)",
            observed.Count == 2
            && observed.TryGetValue("COM 05", out string? v1) && v1 == AuthId1
            && observed.TryGetValue("COM 03", out string? v2) && v2 == AuthId2);

        Check($"{StatusTag} {L}: 무결성 체크·카드리딩·0x60 0회", r1.IntegrityCheckCallCount + r2.IntegrityCheckCallCount + r1.CardReadCallCount
            + r2.CardReadCallCount + r1.InvalidationCount + r2.InvalidationCount == 0);
        Check($"{StatusTag} {L}: VAN 호출 0회·알림창 이력 없음", vanRelay.CallCount == 0 && presenter.History.Count == 0);
        Check($"{StatusTag} {L}: §7 직전 거래 저장소에 기록 안 됨", store.TryLoad() == null);
        TryDeleteFile(dbPath);
    }

    /// <summary>2. 카드 꽂힘(08, 리더기1만 사용) → <c>000</c>, R08 — 상태체크 성공(§6.2)이라 upsert 대상.</summary>
    private static async Task StatusScenario2_CardInsertedIsResponded()
    {
        const string L = "999998(2 카드 꽂힘 08)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out _, out _, out _, out _, out string dbPath,
            port1: "COM 05", port2: "미사용");
        r1.StatusOutcome = StatusCommandOutcome.Success("08", AuthId1, ModuleId1);

        byte[] body = await ProcessStatusAsync(L, orchestrator, CreateStatusRequest()).ConfigureAwait(false);

        CheckField(L, body, 7, "000");
        CheckField(L, body, 14, "R08");
        CheckField(L, body, 15, AuthId1);
        CheckField(L, body, 16, ModuleId1);
        CheckSpaces(L, body, 17, 19);
        Check($"{StatusTag} {L}: observed_identity upsert 1건(COM 05)", ReadObservedReaderAuthIds(dbPath).Count == 1);
        TryDeleteFile(dbPath);
    }

    /// <summary>3. 리더기2 미사용 → <c>000</c>, <c>#17</c>~<c>#19</c> space, 리더기2 호출 0회.</summary>
    private static async Task StatusScenario3_Reader2Unused()
    {
        const string L = "999998(3 리더기2 미사용)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out _, out _, out _, out _, out string dbPath,
            port1: "COM 05", port2: "미사용");
        r1.StatusOutcome = StatusCommandOutcome.Success("00", AuthId1, ModuleId1);

        byte[] body = await ProcessStatusAsync(L, orchestrator, CreateStatusRequest()).ConfigureAwait(false);

        CheckField(L, body, 7, "000");
        CheckField(L, body, 14, "R00");
        CheckSpaces(L, body, 17, 19);
        Check($"{StatusTag} {L}: 리더기1 1회·리더기2 0회(실제 {r1.StatusCallCount}/{r2.StatusCallCount})", r1.StatusCallCount == 1 && r2.StatusCallCount == 0);
        TryDeleteFile(dbPath);
    }

    /// <summary>4. 둘 다 미사용 → <c>E04</c>, 정보부 전부 space, 호출 0회.</summary>
    private static async Task StatusScenario4_BothUnusedYieldsE04()
    {
        const string L = "999998(4 둘 다 미사용)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out _, out _, out _, out var store, out string dbPath,
            port1: "미사용", port2: "미사용");

        byte[] body = await ProcessStatusAsync(L, orchestrator, CreateStatusRequest()).ConfigureAwait(false);

        CheckField(L, body, 7, "E04");
        CheckSpaces(L, body, 14, 19);
        Check($"{StatusTag} {L}: 리더기 호출 0회(실제 {r1.StatusCallCount}/{r2.StatusCallCount})", r1.StatusCallCount == 0 && r2.StatusCallCount == 0);
        Check($"{StatusTag} {L}: §7 직전 거래 저장소에 기록 안 됨", store.TryLoad() == null);
        TryDeleteFile(dbPath);
    }

    /// <summary>5. 설정 화면 열림 → <c>E03</c> 128바이트(999999의 70바이트와 다름, §19.2-10), 리더기 호출 0회.</summary>
    private static async Task StatusScenario5_SetupScreenOpenYieldsE03()
    {
        const string L = "999998(5 설정 화면 열림)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out _, out var gate, out _, out var store, out string dbPath,
            port1: "COM 05", port2: "COM 03");
        gate.IsOpen = true;

        byte[] body = await ProcessStatusAsync(L, orchestrator, CreateStatusRequest()).ConfigureAwait(false);

        CheckField(L, body, 7, "E03");
        CheckSpaces(L, body, 14, 19);
        Check($"{StatusTag} {L}: 리더기 호출 0회(실제 {r1.StatusCallCount}/{r2.StatusCallCount})", r1.StatusCallCount == 0 && r2.StatusCallCount == 0);
        Check($"{StatusTag} {L}: §7 직전 거래 저장소에 기록 안 됨", store.TryLoad() == null);
        TryDeleteFile(dbPath);
    }

    /// <summary>6. 리더기1 응답 없음(Timeout)·리더기2 정상 → <c>000</c>, R33/R00. 무응답 리더기의 원문 필드는 space.</summary>
    private static async Task StatusScenario6_Reader1TimeoutReader2Normal()
    {
        const string L = "999998(6 리더기1 Timeout·리더기2 정상)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out _, out _, out _, out _, out string dbPath,
            port1: "COM 05", port2: "COM 03");
        r1.StatusOutcome = StatusCommandOutcome.Timeout("하네스: 응답 없음");
        r2.StatusOutcome = StatusCommandOutcome.Success("00", AuthId2, ModuleId2);

        byte[] body = await ProcessStatusAsync(L, orchestrator, CreateStatusRequest()).ConfigureAwait(false);

        CheckField(L, body, 7, "000");
        CheckField(L, body, 14, "R33");
        CheckSpaces(L, body, 15, 16);
        CheckField(L, body, 17, "R00");
        CheckField(L, body, 18, AuthId2);
        CheckField(L, body, 19, ModuleId2);
        Check($"{StatusTag} {L}: observed_identity upsert 1건(정상 리더기 COM 03만)",
            ReadObservedReaderAuthIds(dbPath) is var o && o.Count == 1 && o.ContainsKey("COM 03"));
        TryDeleteFile(dbPath);
    }

    /// <summary>7. 업무 실패만(13 키 다운로드 요망, 리더기2 미사용) → <c>#7=000</c>(응답은 받음, §19.5), R13, 인증 식별 번호·모듈 ID 채워짐.
    /// 업무 실패는 "정상 응답"이 아니라 observed_identity에 남기지 않는다(§19.6, 실행계획 P53-3 5번 — Success만).</summary>
    private static async Task StatusScenario7_BusinessFailureOnlyIsResponded()
    {
        const string L = "999998(7 업무 실패 13만)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out _, out _, out _, out _, out string dbPath,
            port1: "COM 05", port2: "미사용");
        r1.StatusOutcome = StatusCommandOutcome.BusinessFailure("13", AuthId1, ModuleId1);

        byte[] body = await ProcessStatusAsync(L, orchestrator, CreateStatusRequest()).ConfigureAwait(false);

        CheckField(L, body, 7, "000");
        CheckField(L, body, 14, "R13");
        CheckField(L, body, 15, AuthId1);
        CheckField(L, body, 16, ModuleId1);
        CheckSpaces(L, body, 17, 19);
        Check($"{StatusTag} {L}: observed_identity upsert 0건(업무 실패는 관측값 아님)", ReadObservedReaderAuthIds(dbPath).Count == 0);
        TryDeleteFile(dbPath);
    }

    /// <summary>8. 두 대 무응답 → <c>#7=R33</c>, R33/R33, 원문 필드 전부 space.</summary>
    private static async Task StatusScenario8_BothNoResponse()
    {
        const string L = "999998(8 두 대 무응답)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out _, out _, out _, out var store, out string dbPath,
            port1: "COM 05", port2: "COM 03");
        r1.StatusOutcome = StatusCommandOutcome.Timeout("하네스: 응답 없음");
        r2.StatusOutcome = StatusCommandOutcome.Timeout("하네스: 응답 없음");

        byte[] body = await ProcessStatusAsync(L, orchestrator, CreateStatusRequest()).ConfigureAwait(false);

        CheckField(L, body, 7, "R33");
        CheckField(L, body, 14, "R33");
        CheckSpaces(L, body, 15, 16);
        CheckField(L, body, 17, "R33");
        CheckSpaces(L, body, 18, 19);
        Check($"{StatusTag} {L}: observed_identity upsert 0건", ReadObservedReaderAuthIds(dbPath).Count == 0);
        Check($"{StatusTag} {L}: §7 직전 거래 저장소에 기록 안 됨", store.TryLoad() == null);
        TryDeleteFile(dbPath);
    }

    /// <summary>9. 리더기1 Timeout·리더기2 DLL <c>PORT_OPEN_FAIL</c> → <c>#7=R33</c>(리더기1 코드), R33/R28.</summary>
    private static async Task StatusScenario9_Reader1TimeoutReader2PortOpenFail()
    {
        const string L = "999998(9 리더기1 Timeout·리더기2 포트 오픈 실패)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out _, out _, out _, out _, out string dbPath,
            port1: "COM 05", port2: "COM 03");
        r1.StatusOutcome = StatusCommandOutcome.Timeout("하네스: 응답 없음");
        r2.StatusOutcome = StatusCommandOutcome.DllCallFailure(-5, "READER_ERR_PORT_OPEN_FAIL", "하네스: 포트 오픈 실패");

        byte[] body = await ProcessStatusAsync(L, orchestrator, CreateStatusRequest()).ConfigureAwait(false);

        CheckField(L, body, 7, "R33");
        CheckField(L, body, 14, "R33");
        CheckField(L, body, 17, "R28");
        CheckSpaces(L, body, 15, 16);
        CheckSpaces(L, body, 18, 19);
        TryDeleteFile(dbPath);
    }

    /// <summary>10. 리더기1 미사용·리더기2 통신 오류 → <c>#7=R30</c>(리더기1이 대상 아님 → 리더기2 코드), <c>#14</c>~<c>#16</c> space.</summary>
    private static async Task StatusScenario10_Reader1UnusedReader2CommunicationError()
    {
        const string L = "999998(10 리더기1 미사용·리더기2 통신 오류)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out _, out _, out _, out _, out string dbPath,
            port1: "미사용", port2: "COM 03");
        r2.StatusOutcome = StatusCommandOutcome.CommunicationError("하네스: 수신 오류");

        byte[] body = await ProcessStatusAsync(L, orchestrator, CreateStatusRequest()).ConfigureAwait(false);

        CheckField(L, body, 7, "R30");
        CheckSpaces(L, body, 14, 16);
        CheckField(L, body, 17, "R30");
        CheckSpaces(L, body, 18, 19);
        Check($"{StatusTag} {L}: 리더기1 0회·리더기2 1회(실제 {r1.StatusCallCount}/{r2.StatusCallCount})", r1.StatusCallCount == 0 && r2.StatusCallCount == 1);
        TryDeleteFile(dbPath);
    }

    /// <summary>11. 처리 중 예외(가짜 리더기가 throw) → 실제 <see cref="TransactionQueue"/> 폴백이 128바이트 <c>E99</c>(정보부 전부 space)로 응답.
    /// 이어서 같은 큐에 정상 999998을 넣어 워커가 살아 있는지도 본다.</summary>
    private static void StatusScenario11_HandlerExceptionFallsBackToE99ThroughQueue()
    {
        const string L = "999998(11 처리 예외 → 큐 E99)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out _, out _, out _, out var store, out string dbPath,
            port1: "COM 05", port2: "COM 03");
        r1.StatusException = new InvalidOperationException("하네스: 의도된 상태체크 예외");

        var queue = new TransactionQueue(orchestrator.ProcessAsync);
        try
        {
            PosRequestTelegram request = CreateStatusRequest();
            byte[] requestBody = request.Telegram.ToBody(); // 큐가 처리 뒤 요청 본문을 지우므로 먼저 복사
            (IPosOutboundResponse? response, byte[]? body, byte[]? frame) = EnqueueAndWait(queue, request);

            Check($"{StatusTag} {L}: 10초 안에 큐 응답", body != null);
            if (body != null && response != null && frame != null)
            {
                CheckStatusShape(L, response, body, frame, requestBody);
                CheckField(L, body, 7, "E99");
                CheckSpaces(L, body, 14, 19);
            }

            Check($"{StatusTag} {L}: §7 직전 거래 저장소에 기록 안 됨", store.TryLoad() == null);

            // 워커 생존 — 예외 뒤 다음 999998이 정상 처리되는지.
            r1.StatusException = null;
            PosRequestTelegram next = CreateStatusRequest();
            byte[] nextRequestBody = next.Telegram.ToBody();
            (IPosOutboundResponse? nextResponse, byte[]? nextBody, byte[]? nextFrame) = EnqueueAndWait(queue, next);
            Check($"{StatusTag} {L}: 예외 뒤 같은 큐의 다음 999998 응답 수신(워커 생존)", nextBody != null);
            if (nextBody != null && nextResponse != null && nextFrame != null)
            {
                CheckStatusShape(L + " 후속", nextResponse, nextBody, nextFrame, nextRequestBody);
                CheckField(L + " 후속", nextBody, 7, "000");
            }
        }
        finally
        {
            queue.Stop(TimeSpan.FromSeconds(2));
            TryDeleteFile(dbPath);
        }
    }

    /// <summary>12. 902614(가짜 승인) → 999998 → 999999(902614의 <c>#9</c>) → 999999가 902614 응답을 그대로 돌려준다(999998은 §7에 기록되지 않음).</summary>
    private static async Task StatusScenario12_StatusInquiryDoesNotOverwriteLastTransaction()
    {
        const string L = "999998(12 902614 → 999998 → 999999)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out var presenter, out _, out var vanRelay, out var store, out string dbPath,
            port1: "COM 05", port2: "미사용");
        r1.EnqueueCardReadOutcome(SuccessOutcome(wcc: "I"));
        presenter.FirePinEnteredSynchronouslyOnChangeState = true;
        presenter.PinToFireSynchronously = "2468".ToCharArray();

        var approvalRequest = BuildRequest("902614", new Dictionary<int, string> { [29] = "1000" });
        var approvalResponse = (PosResponseTelegram)await orchestrator.ProcessAsync(approvalRequest).ConfigureAwait(false);
        Check($"{StatusTag} {L}: 사전 902614 승인 성공(전제조건)", approvalResponse.Telegram.Read(7) == "000");
        string approvalManagementNumber = approvalRequest.Read(9);
        byte[] approvalBody = approvalResponse.Telegram.ToBody();
        int cardReadsBefore = r1.CardReadCallCount;
        int vanCallsBefore = vanRelay.CallCount;

        byte[] statusBody = await ProcessStatusAsync(L, orchestrator, CreateStatusRequest()).ConfigureAwait(false);
        CheckField(L, statusBody, 7, "000");
        CheckField(L, statusBody, 14, "R00");

        LastTransactionResponseRecord? record = store.TryLoad();
        Check($"{StatusTag} {L}: 999998 뒤에도 §7 저장소 = 902614 원거래(#9·거래구분·원문 그대로)",
            record != null && record.TransactionTypeCode == "902614" && record.ManagementNumber == approvalManagementNumber
            && record.ResponseBody.SequenceEqual(approvalBody));
        Check($"{StatusTag} {L}: 999998 처리 중 카드리딩·VAN 호출 증가 없음",
            r1.CardReadCallCount == cardReadsBefore && vanRelay.CallCount == vanCallsBefore);

        var inquiry = (PosInquiryResponseTelegram)await orchestrator.ProcessAsync(BuildInquiryRequest(approvalManagementNumber)).ConfigureAwait(false);
        Check($"{StatusTag} {L}: 999999 #7 = 원거래 000", inquiry.Read(7) == "000");
        Check($"{StatusTag} {L}: 999999 #14 원거래구분 = 902614", inquiry.Read(14) == "902614");
        Check($"{StatusTag} {L}: 999999 꼬리 = 902614 응답 원문과 바이트 단위 동일",
            inquiry.Tail != null && inquiry.Tail.SequenceEqual(approvalBody));
        TryDeleteFile(dbPath);
    }

    /// <summary>13. 두 리더기 명령이 동시에 나가는지 — 가짜 지연 각 3초 → 전체 5초 미만(차례로면 6초 이상).</summary>
    private static async Task StatusScenario13_ReadersAreQueriedConcurrently()
    {
        const string L = "999998(13 동시 송신)";
        var orchestrator = BuildOrchestrator(out var r1, out var r2, out _, out _, out _, out _, out string dbPath,
            port1: "COM 05", port2: "COM 03");
        r1.StatusDelay = TimeSpan.FromSeconds(3);
        r2.StatusDelay = TimeSpan.FromSeconds(3);

        var stopwatch = Stopwatch.StartNew();
        byte[] body = await ProcessStatusAsync(L, orchestrator, CreateStatusRequest()).ConfigureAwait(false);
        stopwatch.Stop();
        double seconds = stopwatch.Elapsed.TotalSeconds;

        CheckField(L, body, 7, "000");
        CheckField(L, body, 14, "R00");
        CheckField(L, body, 17, "R00");
        Check($"{StatusTag} {L}: 지연 3초×2대 → 전체 {seconds:F3}초(기대 3초 이상 5초 미만)", seconds >= 2.9 && seconds < 5.0);
        TryDeleteFile(dbPath);
    }

    // ===================================================================== 도우미

    /// <summary>999998 요청 — <c>#9</c>는 채우지 않는다(§19.3, POS가 보내는 모양).</summary>
    private static PosRequestTelegram CreateStatusRequest() =>
        ReaderStatusInquirySelfTest.CreateRequest(managementNumber: string.Empty);

    /// <summary>오케스트레이터를 직접 불러 응답을 받고, 공통 형태(128바이트 등)를 확인한 뒤 본문 바이트를 돌려준다.</summary>
    private static async Task<byte[]> ProcessStatusAsync(string label, PaymentOrchestrator orchestrator, PosRequestTelegram request)
    {
        byte[] requestBody = request.Telegram.ToBody();
        IPosOutboundResponse response = await orchestrator.ProcessAsync(request).ConfigureAwait(false);
        byte[] body = response.BodyForLog();
        byte[] frame = response.ToFrame();
        CheckStatusShape(label, response, body, frame, requestBody);
        return body;
    }

    /// <summary>모든 999998 응답에 공통인 형태(PRD §19.4) — 128바이트, 프레임 머리 0128, 공통부 echo(<c>#3</c>·<c>#7</c> 제외),
    /// <c>#3</c>=<c>0210</c>, <c>#4</c>=999998, <c>0x00</c> 없음.</summary>
    private static void CheckStatusShape(string label, IPosOutboundResponse response, byte[] body, byte[] frame, byte[] requestBody)
    {
        Check($"{StatusTag} {label}: 응답 형식 ReaderStatusInquiryResponseTelegram(실제 {response.GetType().Name})",
            response is ReaderStatusInquiryResponseTelegram);
        Check($"{StatusTag} {label}: 응답 길이 128(실제 {body.Length})", body.Length == 128);
        Check($"{StatusTag} {label}: 프레임 = \"0128\" + 본문(132바이트)",
            frame.Length == 132 && Ascii(frame, 0, 4) == "0128" && frame.Skip(4).SequenceEqual(body));
        if (body.Length != 128)
            return;

        bool echo = true;
        for (int i = 0; i < ReaderStatusInquirySchema.RequestTotalLength; i++)
        {
            bool field3 = i >= 6 && i < 10;
            bool field7 = i >= 20 && i < 23;
            if (!field3 && !field7 && requestBody[i] != body[i])
                echo = false;
        }

        Check($"{StatusTag} {label}: 공통부 echo(#3·#7 제외)", echo);
        Check($"{StatusTag} {label}: #3 = 0210", Ascii(body, 6, 4) == "0210");
        Check($"{StatusTag} {label}: #4 = 999998", Ascii(body, 10, 6) == ReaderStatusInquirySchema.FixedTransactionType);
        Check($"{StatusTag} {label}: 0x00 없음", Array.IndexOf(body, (byte)0) < 0);
    }

    /// <summary>필드 값 비교 — POSITION·길이는 응답 스키마에서 읽는다(빈 칸 space 패딩까지 포함한 원문 비교).</summary>
    private static void CheckField(string label, byte[] body, int fieldNumber, string expected)
    {
        PosField field = ReaderStatusInquirySchema.ResponseSchema[fieldNumber];
        string actual = Ascii(body, field.Position, field.Length);
        string padded = expected.PadRight(field.Length, ' ');
        Check($"{StatusTag} {label}: #{fieldNumber} = \"{expected}\"(실제 \"{actual.TrimEnd(' ')}\")", actual == padded);
    }

    /// <summary>필드 <paramref name="fromField"/>~<paramref name="toField"/>가 전부 space인지(미사용·무응답·E 코드 빈 칸 규칙).</summary>
    private static void CheckSpaces(string label, byte[] body, int fromField, int toField)
    {
        PosTelegramSchema schema = ReaderStatusInquirySchema.ResponseSchema;
        int start = schema[fromField].Position;
        int end = schema[toField].EndPosition;
        bool allSpaces = true;
        for (int i = start; i < end; i++)
        {
            if (body[i] != (byte)' ')
                allSpaces = false;
        }

        Check($"{StatusTag} {label}: #{fromField}~#{toField} 전부 space(POSITION {start}~{end})", allSpaces);
    }

    private static string Ascii(byte[] bytes, int offset, int length) => PosMessageEncoding.Value.GetString(bytes, offset, length);

    /// <summary>큐에 넣고 완료 콜백에서 응답 본문·프레임을 복사한다(콜백 뒤 큐가 요청 본문을 지우므로 콜백 안에서 복사).</summary>
    private static (IPosOutboundResponse? Response, byte[]? Body, byte[]? Frame) EnqueueAndWait(TransactionQueue queue, PosRequestTelegram request)
    {
        IPosOutboundResponse? captured = null;
        byte[]? body = null;
        byte[]? frame = null;
        using var done = new ManualResetEventSlim(false);
        queue.Enqueue(request, response =>
        {
            captured = response;
            body = response.BodyForLog();
            frame = response.ToFrame();
            done.Set();
        });

        return done.Wait(TimeSpan.FromSeconds(10)) ? (captured, body, frame) : (null, null, null);
    }

    /// <summary>observed_identity의 리더기 인증 식별 번호 행(scope → value). 테이블이 아직 없으면(upsert 0회) 빈 사전.</summary>
    private static Dictionary<string, string> ReadObservedReaderAuthIds(string databasePath)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(databasePath))
            return result;

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString());
        connection.Open();
        using (var exists = connection.CreateCommand())
        {
            exists.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'observed_identity';";
            if (Convert.ToInt32(exists.ExecuteScalar()) == 0)
                return result;
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT scope, value FROM observed_identity WHERE key = $key;";
        command.Parameters.AddWithValue("$key", ObservedIdentityStore.ReaderAuthIdKey);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
            result[reader.GetString(0)] = reader.GetString(1);

        return result;
    }
}
