using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace KFTCTaxCAP.RtmsMock
{
    /// <summary>
    /// 127.0.0.1 전용 TCP 수신 + 최소 HTTP/1.1. <c>HttpListener</c>를 쓰지 않는 이유: URL 예약(관리자 권한)이 필요하고,
    /// 끊김·지연·잘린 응답 같은 비정상 응답을 바이트 단위로 만들 수 없다(실행계획서 P46-3).
    /// 연결마다 전용 스레드에서 처리한다 — delay·stall 시나리오가 수십 초 잡고 있어도 제어 주소는 막히지 않는다.
    /// </summary>
    internal sealed class MockHttpServer
    {
        private readonly RtmsHandler _handler;
        private TcpListener? _listener;
        private Thread? _acceptThread;
        private volatile bool _running;

        public MockHttpServer(MockState state)
        {
            State = state;
            _handler = new RtmsHandler(state, this, s => Log?.Invoke(s));
        }

        public MockState State { get; }
        public int Port { get; private set; }
        public bool IsRunning => _running;

        public event Action<string>? Log;
        public event Action? RunningChanged;

        public void Start(int port)
        {
            if (_running) return;
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start(64);
            _listener = listener;
            Port = port;
            _running = true;
            // 루프에 자기 리스너 인스턴스를 넘긴다 — 정지 → 즉시 시작 때 이전 루프가 새 _listener/_running을 보고
            // 멈춘 리스너에서 다시 Accept하지 않게(CP2 L-7).
            _acceptThread = new Thread(() => AcceptLoop(listener)) { IsBackground = true, Name = "RtmsMock-Accept" };
            _acceptThread.Start();
            Log?.Invoke("가짜 서버(테스트 도구) 시작 — http://127.0.0.1:" + port + " (실서버 아님)");
            RunningChanged?.Invoke();
        }

        public void Stop()
        {
            if (!_running) return;
            _running = false;
            try { _listener?.Stop(); } catch (SocketException) { }
            _listener = null;
            Log?.Invoke("가짜 서버(테스트 도구) 정지 — 처리 중인 연결은 끝까지 진행된다");
            RunningChanged?.Invoke();
        }

        /// <summary>현재 리스너가 이 루프의 리스너일 때만 계속 돈다.</summary>
        private bool IsCurrent(TcpListener listener) => _running && ReferenceEquals(_listener, listener);

        private void AcceptLoop(TcpListener listener)
        {
            while (IsCurrent(listener))
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    if (!IsCurrent(listener)) break;
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (InvalidOperationException)
                {
                    // 멈춘 리스너에서 Accept — 정지된 것이므로 조용히 끝낸다.
                    break;
                }
                var t = new Thread(() => HandleConnection(client)) { IsBackground = true, Name = "RtmsMock-Conn" };
                t.Start();
            }
        }

        private void HandleConnection(TcpClient client)
        {
            string remote = "";
            try
            {
                remote = client.Client.RemoteEndPoint?.ToString() ?? "";
                client.NoDelay = true;
                NetworkStream stream = client.GetStream();
                stream.ReadTimeout = 30000;
                stream.WriteTimeout = 120000;

                HttpRequestData? req;
                try
                {
                    req = HttpRequestReader.Read(stream);
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is SocketException || ex is FormatException)
                {
                    Log?.Invoke("요청 읽기 실패(" + remote + "): " + ex.Message);
                    return;
                }
                if (req == null) return;

                _handler.Handle(client, stream, req, remote);
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException)
            {
                Log?.Invoke("연결 오류(" + remote + "): " + ex.Message);
            }
            catch (Exception ex)
            {
                Log?.Invoke("처리 중 예외(" + remote + "): " + ex);
            }
            finally
            {
                try { client.Close(); } catch (Exception) { }
            }
        }
    }
}
