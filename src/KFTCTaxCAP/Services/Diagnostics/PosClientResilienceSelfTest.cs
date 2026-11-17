using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using KFTCTaxCAP.Services.Pos;
using KFTCTaxCAP.Services.Settings;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 29 P29-5 완료 조건 전용 셀프테스트 — <see cref="PosClient"/>가 진짜 원캡 서버 없이도 확인할 수
/// 있는 두 가지 내성을 다룬다. 501008 실왕복 확인은 <see cref="PosClientTestScenarios"/>
/// (<c>--pos-client-test</c>)가 실제 서버를 대상으로 이미 한다 — 여기서는 그 하네스로는 재현하기 어려운
/// (실제 서버는 이제 응답 없이 침묵하지 않는다, Phase 27 P27-8-f) 두 가지만 다룬다.
///
/// <c>App.xaml.cs</c>가 <c>--pos-client-resilience-test</c> 인자로 실행될 때만 <see cref="RunAll"/>을
/// 호출한다.
/// </summary>
internal static class PosClientResilienceSelfTest
{
    public static void RunAll()
    {
        try
        {
            FileLogger.Info("[pos-client-resilience-test] 시작");

            bool timeoutMarginOk = RunCardApprovalTimeoutMarginCase();
            bool silentCloseOk = RunServerClosesWithoutRespondingCase();
            bool firstRequestTimeoutOk = RunFirstRequestTimeoutCase(sendPartialFrame: false)
                                         & RunFirstRequestTimeoutCase(sendPartialFrame: true);

            bool allPassed = timeoutMarginOk && silentCloseOk && firstRequestTimeoutOk;
            FileLogger.Info(
                $"[pos-client-resilience-test] 완료 — 902614 타임아웃 여유={(timeoutMarginOk ? "통과" : "실패")}, " +
                $"무응답 종료 내성={(silentCloseOk ? "통과" : "실패")}, 첫 요청 제한={(firstRequestTimeoutOk ? "통과" : "실패")}, 종합={(allPassed ? "통과" : "실패")}");
        }
        catch (Exception ex)
        {
            FileLogger.Error($"[pos-client-resilience-test] 예외로 중단: {ex}");
        }
    }

    /// <summary>원캡 최악 처리 시간 중 카드 대기 시간을 뺀 나머지 — 무결성 20 + 연장 3회 90 + VAN 60 + 정리 5초
    /// (<see cref="RunCardApprovalTimeoutMarginCase"/> 본문 주석 참고).</summary>
    private const int IndependentServerWorstOverheadSeconds = 175;

    /// <summary>
    /// "902614 전송 시 카드리딩·PIN을 기다리는 동안 클라이언트가 타임아웃으로 먼저 끊지 않는다"(완료
    /// 조건)를 실제로 120초+ 기다려 재현하는 대신, <b>구조적으로</b> 확인한다 —
    /// <see cref="PosClient.ComputeCardReadResponseTimeout"/>이 항상
    /// <see cref="ShopSettings.CardReadTimeoutSeconds"/> + 원캡 최악 나머지(<see cref="IndependentServerWorstOverheadSeconds"/>)보다 크다는 것을 여러 설정값으로 확인하면,
    /// 클라이언트가 서버(리더기 데드라인)보다 먼저 포기할 수 없다는 것이 그 자체로 증명된다.
    /// </summary>
    private static bool RunCardApprovalTimeoutMarginCase()
    {
        int[] candidateTimeouts = { 30, 60, 120, 300 };
        bool allOk = true;

        foreach (int seconds in candidateTimeouts)
        {
            var settings = new ShopSettings { CardReadTimeoutSeconds = seconds };
            TimeSpan computed = PosClient.ComputeCardReadResponseTimeout(settings);

            // 2026-11-17 P51-5 전 최종 점검 #8(사용자 확정: 대기 시간 늘림) — 카드 대기 시간만 넘는 것으로는 부족하다.
            // 원캡 최악 처리 시간 = 카드 대기 T + 무결성 2대×(0x61 5초 + 0x62 5초) 20초 + 데드라인 연장 3회(FALLBACK·12 재요청
            // 2회 + PIN 1회)×30초 90초 + VAN(FNAISCRDVAN 타임아웃) 60초 + 정리(0x60) 5초 = T + 175초. 이 하네스는 그 값을
            // PaymentOrchestrator 상수와 따로 적어 두고 대조한다(상수가 바뀌면 여기서 드러나게).
            double serverWorstSeconds = seconds + IndependentServerWorstOverheadSeconds;
            if (computed.TotalSeconds <= serverWorstSeconds)
            {
                FileLogger.Error(LogCategory.App,
                    $"[pos-client-resilience-test] ★ CardReadTimeoutSeconds={seconds}인데 클라이언트 타임아웃 {computed.TotalSeconds:0}초가 " +
                    $"원캡 최악 처리 시간 {serverWorstSeconds:0}초보다 짧거나 같음 — 승인됐는데 결제창은 실패로 볼 수 있음");
                allOk = false;
            }
        }

        // 501008 — 원캡은 VAN만 부른다(최악 = FNAISCRDVAN 타임아웃 60초).
        double noticeWorstSeconds = KFTCTaxCAP.Interop.KftcGiroNative.DefaultTimeoutSeconds;
        if (PosClient.DefaultResponseTimeout.TotalSeconds <= noticeWorstSeconds)
        {
            FileLogger.Error(LogCategory.App,
                $"[pos-client-resilience-test] ★ 501008 클라이언트 타임아웃 {PosClient.DefaultResponseTimeout.TotalSeconds:0}초가 VAN 타임아웃 {noticeWorstSeconds:0}초보다 짧거나 같음");
            allOk = false;
        }

        if (allOk)
        {
            FileLogger.Info($"[pos-client-resilience-test] 결제창 대기 시간이 원캡 최악 처리 시간보다 김 확인 — 800000·902614: T+{IndependentServerWorstOverheadSeconds}초 초과, 501008: {noticeWorstSeconds:0}초 초과");
        }

        return allOk;
    }

    /// <summary>
    /// 2026-11-17 P51-5 전 최종 점검 #7 — 접속만 하고 전문을 보내지 않거나(<paramref name="sendPartialFrame"/>=false) 일부만
    /// 보내고 멈춘(true) 연결을 서버(<see cref="PosSocketServer"/>)가 약 10초 뒤 먼저 닫는지. 예전에는 첫 요청을 기다리는 Read에
    /// 제한이 없어 그런 연결이 영원히 남았고, 16개가 쌓이면 이후 접속이 전부 거부됐다. 처리 함수는 불리면 안 된다(전문 미완성).
    /// </summary>
    private static bool RunFirstRequestTimeoutCase(bool sendPartialFrame)
    {
        string label = sendPartialFrame ? "일부만 보내고 멈춤" : "접속만 함";
        bool processorCalled = false;
        var queue = new KFTCTaxCAP.Services.Payment.TransactionQueue(_ =>
        {
            processorCalled = true;
            throw new InvalidOperationException("첫 요청 제한 시험 — 처리 함수가 불리면 안 됨");
        });
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var server = new PosSocketServer(queue, port);
        try
        {
            server.Start();
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, port);
            NetworkStream stream = client.GetStream();
            if (sendPartialFrame)
            {
                byte[] partial = System.Text.Encoding.ASCII.GetBytes("0706IGN095");
                stream.Write(partial, 0, partial.Length);
            }

            stream.ReadTimeout = 20000;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            bool closedByServer;
            try
            {
                closedByServer = stream.Read(new byte[16], 0, 16) == 0;
            }
            catch (System.IO.IOException ex)
            {
                // 클라이언트 쪽 20초 제한이면 서버가 닫지 않은 것이다. 그 밖의 IOException(연결 재설정)은 서버가 닫은 것.
                closedByServer = !(ex.InnerException is SocketException se && se.SocketErrorCode == SocketError.TimedOut);
            }

            stopwatch.Stop();
            double seconds = stopwatch.Elapsed.TotalSeconds;
            bool ok = closedByServer && seconds >= 8 && seconds <= 14 && !processorCalled;
            string line = $"[pos-client-resilience-test] 첫 요청 제한({label}) — 서버가 닫음={closedByServer}, 경과 {seconds:F1}초(기대 약 10초), 처리 함수 호출={processorCalled}";
            if (ok)
                FileLogger.Info(line + " → 통과");
            else
                FileLogger.Error(LogCategory.App, "★ " + line + " → 실패");
            return ok;
        }
        finally
        {
            server.Stop();
            queue.Stop(TimeSpan.FromSeconds(1));
        }
    }

    /// <summary>
    /// "서버가 응답 없이 연결을 닫는 경우에도 클라이언트가 예외로 죽지 않고 오류를 돌려준다"(완료 조건).
    /// 가짜 리스너를 즉석에서 띄워 연결을 받자마자 응답 없이 닫고, <see cref="PosClient.SendAsync"/>가
    /// 처리되지 않은 예외로 프로세스를 죽이지 않고 <b>catch 가능한 예외</b>를 던지는지 확인한다.
    /// </summary>
    private static bool RunServerClosesWithoutRespondingCase()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task acceptTask = Task.Run(() =>
        {
            using TcpClient accepted = listener.AcceptTcpClient();
            // 아무 것도 쓰지 않고 그대로 닫는다 — "응답 없이 연결을 닫는" 상황 재현.
        });

        try
        {
            using var client = new PosClient(port);
            client.ConnectAsync().GetAwaiter().GetResult();

            byte[] dummyBody = new byte[10];
            for (int i = 0; i < dummyBody.Length; i++)
                dummyBody[i] = (byte)'0';

            try
            {
                client.SendAsync(dummyBody, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                FileLogger.Error(LogCategory.App,
                    "[pos-client-resilience-test] ★ 서버가 응답 없이 닫았는데 SendAsync가 예외 없이 끝남(예상과 다름)");
                return false;
            }
            catch (Exception ex) when (ex is System.IO.IOException or TimeoutException)
            {
                // 기대한 경로 — catch 가능한 예외로 실패가 드러났다(프로세스는 죽지 않았다).
                FileLogger.Info($"[pos-client-resilience-test] 서버 무응답 종료 시 예상대로 catch 가능한 예외 발생: {ex.GetType().Name}");
                return true;
            }
        }
        finally
        {
            listener.Stop();
            try { acceptTask.Wait(TimeSpan.FromSeconds(2)); } catch { /* 정리용 — 결과에 영향 없음 */ }
        }
    }
}
