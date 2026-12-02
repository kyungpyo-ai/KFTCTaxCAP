using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using KFTCTaxCAP.Protocol.Pos;
using KFTCTaxCAP.Protocol.Pos.Schemas;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 14(docs/payment_relay/development_plan.md P14-6) 개발/회귀 검증용 테스트 클라이언트.
/// **최종 산출물이 아니다** — <c>App.xaml.cs</c>가 <c>--pos-client-test</c> 인자로 실행될 때만
/// <see cref="RunAll"/>을 백그라운드 스레드에서 호출한다. 앱 자신에게 루프백으로 접속해
/// P14-3(동시 요청 순차 처리)/P14-4(응답 회신 경로)/P14-5(오류 내성)의 시나리오를 재현한다.
/// 결과는 <see cref="FileLogger"/>로 남고, 실제 판정(순서/타이밍 일치 여부)은 그 로그를 사람이
/// 확인한다 — 이 클래스는 시나리오 재현까지만 책임진다.
/// </summary>
internal static class PosClientTestScenarios
{
    private const int Port = 8002;

    internal static void RunAll()
    {
        Thread.Sleep(300); // 소켓 서버가 리스닝을 시작할 시간을 넉넉히 준다.

        try
        {
            FileLogger.Info("[pos-client-test] 시작");
            Scenario1_ConcurrentRequestsOrdering();
            Scenario2_PersistentConnectionMultipleRequests();
            Scenario3_MalformedLengthField();
            Scenario4_AbruptDisconnectThenRecover();
            Scenario5_ProcessorException();
            Scenario6_UnresponsiveClientDoesNotBlockQueue();
            Scenario7_ServerClosesIdleConnectionAfterResponse();
            Scenario8_TooShortFrameReceivesE42();
            Scenario9_PosClientRoundTrip();
            Scenario10_ReaderStatusInquiryRoundTrip();
            FileLogger.Info("[pos-client-test] 전체 완료 — 로그 파일에서 [TransactionQueue] 처리 시작/종료 순서와 각 시나리오 결과를 대조할 것");
        }
        catch (Exception ex)
        {
            FileLogger.Error($"[pos-client-test] 예외로 중단: {ex}");
        }
    }

    /// <summary>P14-3 완료 조건: 3건을 동시에 밀어 넣으면 정확히 순차 1건씩, 순서대로 처리된다.</summary>
    private static void Scenario1_ConcurrentRequestsOrdering()
    {
        FileLogger.Info("[pos-client-test][1] 시작 — 3건 동시 요청, 순차 처리/순서 보존 확인(P14-3)");

        string[] txIds = { "ORDER-A", "ORDER-B", "ORDER-C" };
        var responseOrder = new List<string>();
        var responseOrderLock = new object();
        var threads = new List<Thread>();
        using var startGate = new ManualResetEventSlim(false);

        foreach (string txId in txIds)
        {
            var thread = new Thread(() =>
            {
                using var client = new TcpClient();
                client.Connect(IPAddress.Loopback, Port);
                using var stream = client.GetStream();
                startGate.Wait();
                WriteRequestFrame(stream, txId);
                string? body = ReadResponseFrame(stream, TimeSpan.FromSeconds(10));
                string correlation = body != null ? ReadCorrelationId(body) : "(타임아웃)";
                FileLogger.Info(LogCategory.App, $"[pos-client-test][1] 응답 수신 #9(전문관리번호)={correlation}", code: null, txId);
                if (body != null)
                {
                    if (correlation != txId)
                        FileLogger.Error(LogCategory.App, $"[pos-client-test][1] ★ 상관관계 불일치: 요청 txId인데 응답 #9={correlation}", code: null, txId);

                    lock (responseOrderLock) { responseOrder.Add(txId); }
                }
            })
            { IsBackground = true };
            threads.Add(thread);
            thread.Start();
        }

        Thread.Sleep(200); // 세 스레드 모두 연결하고 대기 상태에 들어갈 시간을 준다.
        startGate.Set();

        foreach (Thread thread in threads)
        {
            thread.Join(TimeSpan.FromSeconds(15));
        }

        FileLogger.Info($"[pos-client-test][1] 완료 — 요청 순서 {string.Join(",", txIds)} / 응답 도착 순서 {string.Join(",", responseOrder)}" +
            " (워커가 하나뿐이므로 [TransactionQueue] 로그의 처리 시작/종료가 겹치지 않고 이 순서와 일치해야 함)");
    }

    /// <summary>P14-2 완료 조건: 한 연결로 연속 요청해도(연결을 끊지 않아도) 각각 정상 처리된다.</summary>
    private static void Scenario2_PersistentConnectionMultipleRequests()
    {
        FileLogger.Info("[pos-client-test][2] 시작 — 한 연결로 연속 3회 요청(연결 유지, P14-2)");

        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, Port);
        using var stream = client.GetStream();

        for (int i = 1; i <= 3; i++)
        {
            string txId = $"PERSIST-{i}";
            WriteRequestFrame(stream, txId);
            string? body = ReadResponseFrame(stream, TimeSpan.FromSeconds(10));
            FileLogger.Info(LogCategory.App, $"[pos-client-test][2] {i}번째 요청 응답 {DescribeBody(body)}", code: null, txId);
        }

        FileLogger.Info("[pos-client-test][2] 완료 — 3건 모두 응답이 왔으면 성공");
    }

    /// <summary>
    /// P14-1/P14-5, P27-8-f(fault_alert_catalog.md §2.3): 길이 필드가 숫자가 아니면 서버가
    /// 재동기화 없이 그 연결만 닫는다. Phase 27부터는 닫기 전에 <c>E43</c> 응답 프레임을 먼저
    /// 회신하므로(예전에는 침묵 후 즉시 종료), 이 시나리오도 "응답을 먼저 읽고 → 그 다음 연결이
    /// 닫히는지" 순서로 확인하도록 갱신했다(2026-09-14). 응답을 읽지 않고 바로
    /// <see cref="WaitForConnectionClose"/>만 부르면 서버가 먼저 써 보낸 E43 프레임 바이트를 "닫히지
    /// 않음"으로 오판하게 된다.
    /// </summary>
    private static void Scenario3_MalformedLengthField()
    {
        FileLogger.Info("[pos-client-test][3] 시작 — 잘못된 길이 필드 전송, 서버가 E43 회신 후 그 연결만 닫는지 확인(P14-1/P14-5, P27-8-f)");

        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, Port);
        using var stream = client.GetStream();

        byte[] garbage = PosMessageEncoding.Value.GetBytes("ABCDgarbage-body");
        stream.Write(garbage, 0, garbage.Length);

        string? body = ReadResponseFrame(stream, TimeSpan.FromSeconds(5));
        string resultCode = body != null ? ReadResultCode(body) : "(응답 없음)";
        FileLogger.Info($"[pos-client-test][3] E43 응답 수신 결과 — #7 응답 코드=\"{resultCode}\"" + (body != null ? $" / 원문 길이={body.Length}" : string.Empty));
        if (resultCode != "E43")
            FileLogger.Error(LogCategory.App, $"[pos-client-test][3] ★ 기대한 E43이 아님: \"{resultCode}\"");

        bool closed = WaitForConnectionClose(stream, TimeSpan.FromSeconds(5));
        FileLogger.Info(closed
            ? "[pos-client-test][3] 완료 — 서버가 응답 회신 후 연결을 닫음(기대한 동작)"
            : "[pos-client-test][3] 완료 — ★ 서버가 시간 내에 연결을 닫지 않음, 확인 필요");
    }

    /// <summary>
    /// P27-8-f(fault_alert_catalog.md §2.3): 본문이 16바이트 미만이라 #4(거래 구분 코드)조차
    /// 읽을 수 없는 프레임을 보내면, 예전에는 침묵(프레임만 폐기)했지만 이제 <c>E42</c> 응답을
    /// 회신하고 연결은 유지한다(프레이밍 자체는 정상이었으므로) — 뒤이어 정상 요청을 보내
    /// 같은 연결이 계속 살아 있는지도 함께 확인한다.
    /// </summary>
    private static void Scenario8_TooShortFrameReceivesE42()
    {
        FileLogger.Info("[pos-client-test][8] 시작 — 16바이트 미만 프레임 전송, E42 회신 및 연결 유지 확인(P27-8-f)");

        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, Port);
        using var stream = client.GetStream();

        // 프레임 자체(길이 4바이트 헤더 + 본문)는 정상이지만, 본문이 10바이트뿐이라 #4(POSITION
        // 10, 길이 6)를 읽을 수 없다 — PosRequestTelegram.MinimumBytesToIdentify(16) 미만.
        byte[] tooShortBody = PosMessageEncoding.Value.GetBytes("0123456789");
        byte[] lengthBytes = PosMessageEncoding.Value.GetBytes(tooShortBody.Length.ToString("D4"));
        byte[] frame = new byte[lengthBytes.Length + tooShortBody.Length];
        Buffer.BlockCopy(lengthBytes, 0, frame, 0, lengthBytes.Length);
        Buffer.BlockCopy(tooShortBody, 0, frame, lengthBytes.Length, tooShortBody.Length);
        stream.Write(frame, 0, frame.Length);

        string? body = ReadResponseFrame(stream, TimeSpan.FromSeconds(5));
        string resultCode = body != null ? ReadResultCode(body) : "(응답 없음)";
        string transactionType = body != null ? ReadTransactionTypeCode(body) : "(응답 없음)";
        FileLogger.Info($"[pos-client-test][8] E42 응답 수신 결과 — #7 응답 코드=\"{resultCode}\" / #4 거래구분=\"{transactionType}\"");
        if (resultCode != "E42")
            FileLogger.Error(LogCategory.App, $"[pos-client-test][8] ★ 기대한 E42가 아님: \"{resultCode}\"");
        if (transactionType != "000000")
            FileLogger.Error(LogCategory.App, $"[pos-client-test][8] ★ 기대한 거래구분 placeholder(000000)가 아님: \"{transactionType}\"");

        // 연결이 살아 있는지 정상 요청으로 확인한다(E42는 "이 프레임만 실패, 연결은 유지"가 원칙).
        WriteRequestFrame(stream, "E42-RECOVER");
        string? recoverBody = ReadResponseFrame(stream, TimeSpan.FromSeconds(10));
        FileLogger.Info(recoverBody != null
            ? "[pos-client-test][8] 완료 — E42 이후에도 같은 연결로 정상 요청 처리됨(연결 유지 확인)"
            : "[pos-client-test][8] 완료 — ★ E42 이후 같은 연결에서 정상 요청 응답을 받지 못함, 확인 필요");
    }

    /// <summary>P14-4/P14-5: 요청 직후 연결을 강제로 끊어도 서버가 살아 있고 다음 요청을 정상 처리한다.</summary>
    private static void Scenario4_AbruptDisconnectThenRecover()
    {
        FileLogger.Info("[pos-client-test][4] 시작 — 요청 직후 강제 연결 종료, 서버 생존/다음 요청 처리 확인(P14-4/P14-5)");

        using (var client = new TcpClient())
        {
            client.Connect(IPAddress.Loopback, Port);
            using (NetworkStream stream = client.GetStream())
            {
                WriteRequestFrame(stream, "ABRUPT-1");
            }

            client.Client.Close(0); // 응답을 기다리지 않고 즉시 닫는다(RST에 가까움).
        }

        FileLogger.Info("[pos-client-test][4] 강제 종료 완료 — 서버 로그에 '응답 폐기'가 남는지 확인할 것");
        Thread.Sleep(2500); // 워커가 위 거래를 마저 처리하고 회신을 시도(실패)할 시간.

        using var recoverClient = new TcpClient();
        recoverClient.Connect(IPAddress.Loopback, Port);
        using var recoverStream = recoverClient.GetStream();
        WriteRequestFrame(recoverStream, "AFTER-ABRUPT");
        string? body = ReadResponseFrame(recoverStream, TimeSpan.FromSeconds(10));
        FileLogger.Info($"[pos-client-test][4] 완료 — 강제 종료 뒤 다음 요청 응답: {(body != null ? DescribeBody(body) : "(타임아웃 — ★ 큐가 막혔을 가능성)")}");
    }

    /// <summary>
    /// P14-3: 워커 예외 후에도 다음 요청을 처리하는지 확인. **Phase 17 범위 조정**: 임시 전문 시절엔
    /// <c>amount="THROW"</c> 같은 인위적 sentinel로 Orchestrator 예외를 직접 유도할 수 있었지만,
    /// SPEC 501008 경로(카드리딩 없음, 순수 relay)에는 그런 sentinel이 없다 — 정상 입력만으로는
    /// Orchestrator가 예외를 던질 지점이 없다(그게 맞는 설계다). 워커의 예외 복원력 자체는
    /// `TransactionQueue` 리플렉션 하네스(P17-4 검증, `InternalError`→E99 폴백 확인)로 이미 별도
    /// 검증됐으므로, 여기서는 **연속 2건이 정상 처리되는지**(워커가 요청 사이에 멈추지 않는지)만
    /// 확인하는 것으로 축소한다.
    /// </summary>
    private static void Scenario5_ProcessorException()
    {
        FileLogger.Info("[pos-client-test][5] 시작 — 연속 2건 정상 처리 확인(워커 생존, P14-3) — " +
            "예외 복원력 자체는 P17-4 TransactionQueue 하네스가 별도로 검증함(위 클래스 주석 참고)");

        using (var client = new TcpClient())
        {
            client.Connect(IPAddress.Loopback, Port);
            using NetworkStream stream = client.GetStream();
            WriteRequestFrame(stream, "SEQ-1");
            string? body = ReadResponseFrame(stream, TimeSpan.FromSeconds(10));
            FileLogger.Info($"[pos-client-test][5] 1번째 요청 응답: {DescribeBody(body)}");
        }

        using var followUpClient = new TcpClient();
        followUpClient.Connect(IPAddress.Loopback, Port);
        using var followUpStream = followUpClient.GetStream();
        WriteRequestFrame(followUpStream, "SEQ-2");
        string? followUpBody = ReadResponseFrame(followUpStream, TimeSpan.FromSeconds(10));
        FileLogger.Info($"[pos-client-test][5] 완료 — 2번째 요청 응답: {(followUpBody != null ? DescribeBody(followUpBody) : "(타임아웃 — ★ 워커가 멈췄을 가능성)")}");
    }

    /// <summary>
    /// H-1 재검증(Opus 검증 리뷰 2026-08-24): 응답을 전혀 읽지 않는 "먹통" 클라이언트가 있어도, 뒤이어
    /// 들어온 다른 클라이언트의 요청이 무한정 막히지 않고 <c>PosSocketServer</c>의
    /// <c>SendTimeoutMilliseconds</c>(5초) 안팎에서 풀려나는지 확인한다.
    ///
    /// **Phase 17 범위 조정**: 임시 전문 시절엔 응답 본문을 9,900바이트까지 인위적으로 부풀릴 수
    /// 있었지만, SPEC 고정길이 전문은 최대(902614)도 1,500바이트뿐이라 그 정도로는 OS 루프백 소켓
    /// 버퍼를 채워 실제 쓰기 블로킹을 강제로 재현하기 어렵다 — 그래도 501008을 써서 구조적으로
    /// 같은 경로(느린 소비자가 있어도 다른 연결이 막히지 않는지)는 그대로 확인한다. 실제 블로킹이
    /// 재현되지 않아도(=응답이 빨리 옴) 실패가 아니다 — 재현 여부와 무관하게 "막히지 않았다"는
    /// 것만 확인하면 되는 시나리오이기 때문이다.
    ///
    /// **Phase 21 정정(2026-08-31, P21-3)**: 원래 이 시나리오는 "3전문 중 가장 큰 응답(1500바이트)"
    /// 이라는 이유로 902614를 썼다. 그런데 이 하네스는 <c>App.Orchestrator</c>(실제 하드웨어에 연결된
    /// 진짜 인스턴스)를 그대로 쓰므로, 리더기가 실제로 연결돼 있으면 902614는 **진짜 카드 리딩
    /// 대기**(최대 120초, 카드가 없으면 리더기 명령 자체가 실패 응답을 주기까지도 수십 초)에
    /// 들어간다 — 이 시나리오가 확인하려는 건 "먹통 클라이언트가 큐를 막는가"이지 카드리딩이 아닌데,
    /// 리더기 타이밍에 우연히 얽혀 15초 타임아웃을 넘겨 거짓 실패가 났다(실제로는 워커도 큐도 멀쩡
    /// 했고, 약 60초 뒤 리더기 응답코드 04로 정상 종료됨 — 실장비로 재현·확인). 카드리딩이 필요 없는
    /// 501008로 바꿔 하드웨어 상태와 무관하게 원래 의도(느린 소비자 내성)만 검증하도록 정정한다.
    /// </summary>
    private static void Scenario6_UnresponsiveClientDoesNotBlockQueue()
    {
        FileLogger.Info("[pos-client-test][6] 시작 — 응답을 안 읽는 클라이언트가 있어도 큐가 막히지 않는지 확인(H-1 재검증)");

        var stuckClient = new TcpClient();
        try
        {
            stuckClient.ReceiveBufferSize = 1; // OS가 거부/클램프해도 시나리오는 계속 진행한다.
        }
        catch
        {
            // 무시 — 아래에서 어차피 결과로 블로킹 재현 여부를 판정한다.
        }

        stuckClient.Connect(IPAddress.Loopback, Port);
        NetworkStream stuckStream = stuckClient.GetStream();
        WriteRequestFrame(stuckStream, "501008", "STUCK-1"); // 카드리딩 없이 즉시 VAN 중계 — 리더기 상태와 무관하게 빠르게 끝남(P21-3 정정)
        FileLogger.Info("[pos-client-test][6] 먹통 클라이언트 요청 전송 완료 — 이후 응답을 절대 읽지 않음");

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        using (var normalClient = new TcpClient())
        {
            normalClient.Connect(IPAddress.Loopback, Port);
            using NetworkStream normalStream = normalClient.GetStream();
            WriteRequestFrame(normalStream, "AFTER-STUCK");
            string? body = ReadResponseFrame(normalStream, TimeSpan.FromSeconds(15));
            stopwatch.Stop();

            if (body == null)
            {
                FileLogger.Error("[pos-client-test][6] 완료 — ★ 실패: 15초 안에 응답을 못 받음(큐가 막혔을 가능성, H-1 재발)");
            }
            else
            {
                FileLogger.Info($"[pos-client-test][6] 완료 — {stopwatch.ElapsedMilliseconds}ms 만에 응답 수신: {DescribeBody(body)} " +
                    "(수 초 이내면 정상. OS 버퍼가 응답을 그냥 흡수했다면 실제 블로킹은 재현되지 않았을 수 있음 — 그래도 정상)");
            }
        }

        try { stuckStream.Dispose(); } catch { /* 정리용 — 결과에 영향 없음 */ }
        try { stuckClient.Dispose(); } catch { /* 정리용 — 결과에 영향 없음 */ }
    }

    /// <summary>
    /// 2026-08-24 사용자 확정: 응답을 받은 뒤 POS가 연결을 안 닫는 개발 실수 대비 — 서버가
    /// <c>PosSocketServer.IdleAfterResponseTimeoutMilliseconds</c>(10초) 안에 다음 요청이 없으면
    /// 먼저 연결을 닫는지 확인한다. 총 12초 이상 걸리는 시나리오(10초 대기 + 여유)다.
    /// </summary>
    private static void Scenario7_ServerClosesIdleConnectionAfterResponse()
    {
        FileLogger.Info("[pos-client-test][7] 시작 — 응답 후 유휴 연결을 서버가 10초 뒤 먼저 닫는지 확인");

        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, Port);
        using var stream = client.GetStream();

        WriteRequestFrame(stream, "IDLE-TEST-1");
        string? body = ReadResponseFrame(stream, TimeSpan.FromSeconds(10));
        FileLogger.Info($"[pos-client-test][7] 첫 응답 수신: {(body != null ? DescribeBody(body) : "(타임아웃 — ★ 확인 필요)")}, 이제 12초간 아무것도 안 보내고 대기");

        Thread.Sleep(12000); // 서버 쪽 유휴 타이머(10초)보다 여유 있게 기다린다.

        bool closed = WaitForConnectionClose(stream, TimeSpan.FromSeconds(3));
        FileLogger.Info(closed
            ? "[pos-client-test][7] 완료 — 서버가 유휴 연결을 먼저 닫음(기대한 동작)"
            : "[pos-client-test][7] 완료 — ★ 실패: 12초가 지나도 서버가 연결을 닫지 않음");
    }

    /// <summary>
    /// Phase 29 P29-5 완료 조건 — 이 파일이 원시 소켓으로 직접 재현해 온 프레이밍을 이제
    /// <see cref="Services.Pos.PosClient"/>(P29-5가 만든 재사용 클라이언트, 이 파일과 같은 패턴을
    /// 클래스로 뽑은 것)로도 그대로 왕복하는지 그 클래스 자체를 실제 서버에 대고 확인한다. 501008은
    /// 카드리딩이 없어 리더기 하드웨어 여부와 무관하게 결정적으로 끝난다.
    /// </summary>
    private static void Scenario9_PosClientRoundTrip()
    {
        FileLogger.Info("[pos-client-test][9] 시작 — Services.Pos.PosClient로 501008 왕복 확인(P29-5)");

        if (!PosSchemaRegistry.TryResolve("501008", out PosTelegramSchema? schema) || schema is null)
        {
            FileLogger.Error("[pos-client-test][9] ★ 501008 스키마를 찾지 못함");
            return;
        }

        var random = new Random();
        PosTelegram telegram = PosRandomValueGenerator.GenerateRandomRequest(schema, random);
        telegram.Write(4, "501008");

        using var client = new KFTCTaxCAP.Services.Pos.PosClient();
        try
        {
            client.ConnectAsync().GetAwaiter().GetResult();
            byte[] responseBody = client.SendAsync(telegram.ToBody(), KFTCTaxCAP.Services.Pos.PosClient.DefaultResponseTimeout)
                .GetAwaiter().GetResult();

            FileLogger.Info($"[pos-client-test][9] 완료 — 응답 수신(길이={responseBody.Length}바이트, " +
                $"기대={schema.TotalLength}바이트){(responseBody.Length == schema.TotalLength ? string.Empty : " — ★ 길이 불일치")}");
        }
        catch (Exception ex)
        {
            FileLogger.Error($"[pos-client-test][9] ★ PosClient 왕복 실패: {ex.Message}");
        }
    }

    /// <summary>
    /// Phase 53 P53-5(PRD.md §19) — 실제 <c>App.Orchestrator</c>에 999998(리더기 상태 확인)을 보내 응답을 받는다. 값은 실제 리더기
    /// 연결 상태에 따라 달라지므로 자동 판정은 <b>길이·형식만</b>(128바이트, <c>#3</c>=<c>0210</c>, <c>#4</c>=999998, 상태 코드
    /// <c>#14</c>/<c>#17</c>이 R+숫자 2자리 또는 space 3자리, <c>#7</c>이 3자리, <c>0x00</c> 없음) 하고, <c>#7</c>·<c>#14</c>·<c>#17</c> 값은 사람이
    /// 로그로 본다(정상 R00 / 카드 꽂힘 R08 / 케이블 빠짐 R33·DLL 코드 / 설정 화면 E03 / 둘 다 미사용 E04). 인증 식별 번호·모듈 ID는
    /// 로그에 남기지 않는다(§19.6 — 관측값 원칙).
    /// </summary>
    private static void Scenario10_ReaderStatusInquiryRoundTrip()
    {
        FileLogger.Info("[pos-client-test][10] 시작 — 999998(리더기 상태 확인) 왕복, 128바이트·형식 자동 판정 + #7·#14·#17 값 기록(P53-5)");

        try
        {
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, Port);
            using var stream = client.GetStream();

            // #9는 채우지 않는다(§19.3) — WriteRequestFrame에 빈 관리번호를 넘긴다.
            WriteRequestFrame(stream, ReaderStatusInquirySchema.FixedTransactionType, string.Empty);

            // 리더기 2대 동시 상태체크는 최악 약 5초 + 진행 중 거래 대기 — 넉넉히 15초.
            byte[]? body = ReadResponseFrameBytes(stream, TimeSpan.FromSeconds(15));
            if (body == null)
            {
                FileLogger.Error(LogCategory.App, "[pos-client-test][10] ★ 실패: 15초 안에 응답을 받지 못함");
                return;
            }

            var problems = new List<string>();
            if (body.Length != ReaderStatusInquirySchema.ResponseSchema.TotalLength)
                problems.Add($"길이 {body.Length}(기대 {ReaderStatusInquirySchema.ResponseSchema.TotalLength})");
            if (Array.IndexOf(body, (byte)0) >= 0)
                problems.Add("0x00 포함");

            string resultCode = "(길이 부족)";
            string reader1Code = "(길이 부족)";
            string reader2Code = "(길이 부족)";
            if (body.Length >= ReaderStatusInquirySchema.ResponseSchema.TotalLength)
            {
                string messageType = SliceField(body, 3);
                string transactionType = SliceField(body, 4);
                resultCode = SliceField(body, 7);
                reader1Code = SliceField(body, ReaderStatusInquirySchema.Reader1StatusCodeFieldNumber);
                reader2Code = SliceField(body, ReaderStatusInquirySchema.Reader2StatusCodeFieldNumber);

                if (messageType != "0210")
                    problems.Add($"#3=\"{messageType}\"(기대 0210)");
                if (transactionType != ReaderStatusInquirySchema.FixedTransactionType)
                    problems.Add($"#4=\"{transactionType}\"");
                if (!System.Text.RegularExpressions.Regex.IsMatch(resultCode, "^[0-9A-Z]{3}$"))
                    problems.Add($"#7=\"{resultCode}\" 형식 아님");
                if (!IsReaderStatusCodeFormat(reader1Code))
                    problems.Add($"#14=\"{reader1Code}\" 형식 아님(R+2자리 또는 space)");
                if (!IsReaderStatusCodeFormat(reader2Code))
                    problems.Add($"#17=\"{reader2Code}\" 형식 아님(R+2자리 또는 space)");
            }

            string values = $"#7=\"{resultCode}\" #14=\"{Display(reader1Code)}\" #17=\"{Display(reader2Code)}\" 길이={body.Length}";
            if (problems.Count == 0)
                FileLogger.Info($"[pos-client-test][10] 완료 — 형식 통과: {values} (값은 실제 리더기 상태와 대조할 것)");
            else
                FileLogger.Error(LogCategory.App, $"[pos-client-test][10] ★ 형식 실패: {string.Join(", ", problems)} / {values}");
        }
        catch (Exception ex)
        {
            FileLogger.Error(LogCategory.App, $"[pos-client-test][10] ★ 999998 왕복 실패: {ex.GetType().Name}: {ex.Message}");
        }

        static string Display(string code) => code.Trim().Length == 0 ? "미사용(space)" : code;
    }

    /// <summary>999998 응답 필드 원문(패딩 포함) — POSITION·길이는 응답 스키마에서 읽는다.</summary>
    private static string SliceField(byte[] body, int fieldNumber)
    {
        PosField field = ReaderStatusInquirySchema.ResponseSchema[fieldNumber];
        return PosMessageEncoding.Value.GetString(body, field.Position, field.Length);
    }

    /// <summary>상태 코드 형식(PRD §19.4) — "R"+숫자 2자리 또는 space 3자리(미사용).</summary>
    private static bool IsReaderStatusCodeFormat(string code) =>
        code == "   " || System.Text.RegularExpressions.Regex.IsMatch(code, "^R[0-9]{2}$");

    /// <summary>P22-8(PRD.md §1.5 금지 항목 — "전문 본문 전체") 대응: 응답 원문을 로그에 그대로
    /// 찍지 않고 길이만 남긴다. 501008은 카드 데이터를 담지 않는 전문이라 보안 위반은 아니었지만,
    /// 이 하네스가 실제 <c>FileLogger</c> 파이프라인(프로덕션 로그 파일)을 그대로 쓰기 때문에
    /// "전문 본문 전체 금지" 규칙은 진단 코드에도 동일하게 적용한다.</summary>
    private static string DescribeBody(string? body) =>
        body != null ? $"수신 완료(길이={body.Length})" : "(타임아웃)";

    // ---- 공용 헬퍼 — Phase 17(P17-7)부터 실제 SPEC 전문(501008)을 보낸다. 501008은 카드리딩이 없어
    // 리더기 하드웨어/설정 여부와 무관하게 결정적으로 동작하므로, 소켓/큐 배관 자체를 검증하는 이
    // 시나리오들(Phase 14)에 가장 적합하다 — 상관관계 추적용 txId는 #9(전문 관리 번호, AN12)에 심고
    // 응답에서 같은 자리를 읽어 대조한다(StubVanRelayService가 clone 기반이라 이 필드가 그대로
    // 왕복한다). ----

    private static void WriteRequestFrame(NetworkStream stream, string transactionId) =>
        WriteRequestFrame(stream, "501008", transactionId);

    private static void WriteRequestFrame(NetworkStream stream, string transactionType, string correlationId)
    {
        if (!PosSchemaRegistry.TryResolve(transactionType, out PosTelegramSchema? schema) || schema is null)
            throw new InvalidOperationException($"알 수 없는 거래구분: {transactionType}");

        var telegram = PosTelegram.CreateEmpty(schema);
        telegram.Write(1, "IGN");
        telegram.Write(2, "095");
        telegram.Write(3, "0200");
        telegram.Write(4, transactionType);
        telegram.Write(6, "G");
        telegram.Write(9, correlationId); // AN12 — 12자 넘으면 PosField.Pad가 예외를 던져 실수를 바로 드러냄

        byte[] bodyBytes = telegram.ToBody();
        byte[] lengthBytes = PosMessageEncoding.Value.GetBytes(bodyBytes.Length.ToString("D4"));
        stream.Write(lengthBytes, 0, lengthBytes.Length);
        stream.Write(bodyBytes, 0, bodyBytes.Length);
    }

    /// <summary>응답 본문에서 #9(전문 관리 번호)를 읽어 상관관계를 대조한다 — relay 응답이든 clone 기반
    /// 실패 응답이든 이 필드는 요청 값을 그대로 보존한다(P17-3 원본 보존 원칙).</summary>
    private static string ReadCorrelationId(string responseBody)
    {
        byte[] bytes = PosMessageEncoding.Value.GetBytes(responseBody);
        // #9는 공통부에서 POSITION 35, 길이 12(공통부 정의는 3전문 동일 — PosCommonHeader 참고).
        string raw = PosMessageEncoding.Value.GetString(bytes, 35, 12);
        return raw.TrimEnd(' ');
    }

    /// <summary>P27-8-f — #7(응답 코드)은 공통부 POSITION 20, 길이 3(3전문 동일, PosCommonHeader 참고).</summary>
    private static string ReadResultCode(string responseBody)
    {
        byte[] bytes = PosMessageEncoding.Value.GetBytes(responseBody);
        return PosMessageEncoding.Value.GetString(bytes, 20, 3).TrimEnd(' ');
    }

    /// <summary>P27-8-f — #4(거래 구분 코드)는 공통부 POSITION 10, 길이 6(3전문 동일).</summary>
    private static string ReadTransactionTypeCode(string responseBody)
    {
        byte[] bytes = PosMessageEncoding.Value.GetBytes(responseBody);
        return PosMessageEncoding.Value.GetString(bytes, 10, 6).TrimEnd(' ');
    }

    private static string? ReadResponseFrame(NetworkStream stream, TimeSpan timeout)
    {
        var framer = new PosMessageFramer();
        var buffer = new byte[4096];
        stream.ReadTimeout = (int)timeout.TotalMilliseconds;

        try
        {
            while (true)
            {
                int read = stream.Read(buffer, 0, buffer.Length);
                if (read == 0)
                    return null; // 연결 종료

                var chunk = new byte[read];
                Buffer.BlockCopy(buffer, 0, chunk, 0, read);
                var frames = framer.Append(chunk);
                if (frames.Count > 0)
                    return PosMessageEncoding.Value.GetString(frames[0]);
            }
        }
        catch (IOException)
        {
            return null; // 타임아웃/연결 단절
        }
    }

    /// <summary><see cref="ReadResponseFrame"/>의 바이트 판(999998 형식 판정에서 0x00 여부를 원문 바이트로 보기 위해).</summary>
    private static byte[]? ReadResponseFrameBytes(NetworkStream stream, TimeSpan timeout)
    {
        var framer = new PosMessageFramer();
        var buffer = new byte[4096];
        stream.ReadTimeout = (int)timeout.TotalMilliseconds;

        try
        {
            while (true)
            {
                int read = stream.Read(buffer, 0, buffer.Length);
                if (read == 0)
                    return null;

                var chunk = new byte[read];
                Buffer.BlockCopy(buffer, 0, chunk, 0, read);
                var frames = framer.Append(chunk);
                if (frames.Count > 0)
                    return frames[0];
            }
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static bool WaitForConnectionClose(NetworkStream stream, TimeSpan timeout)
    {
        stream.ReadTimeout = (int)timeout.TotalMilliseconds;
        try
        {
            var buffer = new byte[64];
            int read = stream.Read(buffer, 0, buffer.Length);
            return read == 0; // 서버가 FIN으로 정상 종료
        }
        catch (IOException ex) when (ex.InnerException is SocketException se && se.SocketErrorCode == SocketError.TimedOut)
        {
            return false; // 시간 안에 닫히지 않음
        }
        catch (IOException)
        {
            return true; // 그 외(RST 등)도 닫힌 것으로 본다
        }
    }
}
