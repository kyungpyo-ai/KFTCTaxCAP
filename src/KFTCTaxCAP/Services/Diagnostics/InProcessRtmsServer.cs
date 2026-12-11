using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KFTCTaxCAP.Services.Diagnostics
{
    /// <summary>
    /// 하네스용 프로세스 안 가짜 RTMS 서버(리더기 펌웨어 ①~④, docs/reader_update/development_plan.md 계약 C19 <c>self</c>). 루프백 TCP에 HTTP/1.1 응답을
    /// 직접 쓴다(<c>HttpListener</c>의 URL 예약이 필요 없게). 연결마다 요청 하나, <c>Connection: close</c>. 응답 모양은 앱 업데이트 가짜 서버·실서버 실측과 같다
    /// (JSON <c>respCode</c>, ③ multipart 파트 <c>respCode/respMessage/fileAttachment/fileLength/fileDisposition/fileProgHash</c>).
    /// 모델코드별 펌웨어 목록은 <see cref="Catalog"/>(기본 <c>SDR</c> 1006/1008, <c>DP6</c> 0211/0212, <c>TCP</c> 1002). 받은 요청 첫 줄은 <see cref="RequestLines"/>.
    /// 운영 코드가 아니다 — <c>Services/Diagnostics</c>에만 둔다.
    /// </summary>
    internal sealed class InProcessRtmsServer : IDisposable
    {
        /// <summary>① 응답 방식.</summary>
        internal enum TokenMode
        {
            Ok,
            /// <summary><c>respCode=900</c> 거절.</summary>
            Reject,
            /// <summary>응답 없이 연결 끊기(네트워크 오류).</summary>
            Drop,
        }

        /// <summary>③ 응답 방식.</summary>
        internal enum DownloadMode
        {
            Ok,
            /// <summary>해시 파트를 틀리게.</summary>
            HashMismatch,
            /// <summary>0바이트 펌웨어 파일(크기·해시는 그 0바이트와 일치).</summary>
            Empty,
            /// <summary>4MiB + 1바이트 펌웨어 파일(크기·해시 일치).</summary>
            TooLarge,
            /// <summary>zip 바이트를 펌웨어 파일로(계약 C24 — 앱은 풀지 않고 그대로 보내야 한다).</summary>
            ZipBytes,
            /// <summary>JSON <c>respCode=320</c> 거절.</summary>
            Reject320,
            /// <summary>응답 없이 연결 끊기.</summary>
            Drop,
        }

        /// <summary>④ 응답 방식.</summary>
        internal enum ConfirmMode
        {
            Ok,
            /// <summary>JSON <c>respCode=323</c> 거절.</summary>
            Reject323,
            /// <summary>깨진 JSON 안의 <c>323</c>(앱 업데이트 PRD §3.1.1 2-1 — 거절로 읽혀야 함).</summary>
            BrokenReject,
            /// <summary>응답 없이 연결 끊기(재전송 대상).</summary>
            Drop,
        }

        internal const string FakeToken = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJyZWFkZXItZncifQ.ZmFrZQ";

        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly List<string> _requests = new();
        private readonly object _gate = new();

        private InProcessRtmsServer(TcpListener listener) => _listener = listener;

        internal static InProcessRtmsServer Start()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var server = new InProcessRtmsServer(listener);
            Task.Run(server.AcceptLoopAsync);
            return server;
        }

        internal string BaseUrl => "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;

        internal TokenMode Token { get; set; } = TokenMode.Ok;

        internal DownloadMode Download { get; set; } = DownloadMode.Ok;

        internal ConfirmMode Confirm { get; set; } = ConfirmMode.Ok;

        /// <summary>모델코드 → (최신, 내역 최신순). 바꿔 끼울 수 있다.</summary>
        internal Dictionary<string, (string latest, string[] versions)> Catalog { get; } = new(StringComparer.Ordinal)
        {
            ["SDR"] = ("1008", new[] { "1008", "1006" }),
            ["DP6"] = ("0212", new[] { "0212", "0211" }),
            ["TCP"] = ("1002", new[] { "1002" }),
        };

        /// <summary>받은 요청 첫 줄(<c>GET /경로?쿼리 HTTP/1.1</c>) 순서대로.</summary>
        internal IReadOnlyList<string> RequestLines
        {
            get
            {
                lock (_gate)
                    return _requests.ToArray();
            }
        }

        internal int CountRequests(string pathPrefix)
        {
            lock (_gate)
                return _requests.Count(r => r.Split(' ').Length > 1 && r.Split(' ')[1].StartsWith(pathPrefix, StringComparison.Ordinal));
        }

        internal void ClearRequests()
        {
            lock (_gate)
                _requests.Clear();
        }

        /// <summary>마지막 ③ 응답에 담은 파일 바이트(사본) — 엔드포인트가 받은 바이트와 같은지 비교용.</summary>
        internal byte[]? LastServedFile { get; private set; }

        /// <summary>시험용 펌웨어 바이트(모델·버전마다 정해진 값, 4KB + 버전 수).</summary>
        internal static byte[] FirmwareBytes(string modelCode, string version)
        {
            var random = new Random((modelCode + version).GetHashCode() & 0x7fffffff);
            var bytes = new byte[4096 + int.Parse(version, CultureInfo.InvariantCulture) % 97];
            random.NextBytes(bytes);
            return bytes;
        }

        internal static byte[] BuildZip(params (string name, byte[]? content)[] entries)
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach ((string name, byte[]? content) in entries)
                {
                    ZipArchiveEntry e = zip.CreateEntry(name);
                    if (content is null)
                        continue; // 폴더 항목(이름이 '/'로 끝남)
                    using Stream s = e.Open();
                    s.Write(content, 0, content.Length);
                }
            }
            return ms.ToArray();
        }

        public void Dispose()
        {
            _cts.Cancel();
            try
            {
                _listener.Stop();
            }
            catch
            {
            }
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch
                {
                    return;
                }

                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    string? requestLine = await ReadRequestAsync(stream).ConfigureAwait(false);
                    if (requestLine is null)
                        return;
                    lock (_gate)
                        _requests.Add(requestLine);

                    byte[]? response = Route(requestLine);
                    if (response is null)
                        return; // Drop — 응답 없이 끊는다
                    await stream.WriteAsync(response, 0, response.Length).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                    client.Client.Shutdown(SocketShutdown.Send);
                }
                catch
                {
                    // 클라이언트 끊김 — 무시.
                }
            }
        }

        private byte[]? Route(string requestLine)
        {
            string[] parts = requestLine.Split(' ');
            string target = parts.Length > 1 ? parts[1] : string.Empty;
            int q = target.IndexOf('?');
            string path = q < 0 ? target : target.Substring(0, q);
            Dictionary<string, string> query = ParseQuery(q < 0 ? string.Empty : target.Substring(q + 1));

            switch (path)
            {
                case "/token/tmstransfer":
                    return Token switch
                    {
                        TokenMode.Drop => null,
                        TokenMode.Reject => Json("{\"respCode\":\"900\",\"respMessage\":\"인증 실패 테스트\"}"),
                        _ => Json("{\"respCode\":\"000\",\"respMessage\":\"정상 완료\",\"token\":\"" + FakeToken + "\",\"expireDatetime\":\"20991231235959\"}"),
                    };

                case "/tmstransfer/program/version":
                {
                    string model = Get(query, "model_code");
                    if (!Catalog.TryGetValue(model, out var entry))
                        return Json("{\"respCode\":\"320\",\"respMessage\":\"프로그램 버전 정보 없음\"}");
                    string list = string.Join(",", entry.versions.Select(v =>
                        "{\"progVerCode\":\"" + v + "\",\"progSummary\":\"리더기 펌웨어 " + v + " 테스트\",\"progDetail\":\"- 변경 사항 " + v + " 테스트\"}"));
                    return Json("{\"respCode\":\"000\",\"respMessage\":\"정상 완료\",\"latestProgVerCode\":\"" + entry.latest + "\",\"progTypeName\":\"리더기\",\"updateList\":[" + list + "]}");
                }

                case "/tmstransfer/program/download":
                {
                    if (Download == DownloadMode.Drop)
                        return null;
                    if (Download == DownloadMode.Reject320)
                        return Json("{\"respCode\":\"320\",\"respMessage\":\"프로그램 버전 정보 없음\"}");
                    string model = Get(query, "model_code");
                    string version = Get(query, "prog_ver_code");
                    // 계약 C24 — ③ 파일은 펌웨어 원본 그대로(.bin 등). 이상 모드만 다른 바이트.
                    (byte[] file, string fileName) = Download switch
                    {
                        DownloadMode.Empty => (Array.Empty<byte>(), $"{model}_{version}.bin"),
                        DownloadMode.TooLarge => (new byte[4 * 1024 * 1024 + 1], $"{model}_{version}.bin"),
                        DownloadMode.ZipBytes => (BuildZip(($"firmware/{model}_{version}.bin", FirmwareBytes(model, version))), $"{model}_{version}.zip"),
                        _ => (FirmwareBytes(model, version), $"{model}_{version}.bin"),
                    };
                    string hash = Sha256(file);
                    if (Download == DownloadMode.HashMismatch)
                        hash = new string('0', 64);
                    LastServedFile = (byte[])file.Clone();
                    return Multipart(file, fileName, hash);
                }

                case "/tmstransfer/program/download/confirm":
                    return Confirm switch
                    {
                        ConfirmMode.Drop => null,
                        ConfirmMode.Reject323 => Json("{\"respCode\":\"323\",\"respMessage\":\"터미널 정보 없음\",\"nonce\":null}"),
                        ConfirmMode.BrokenReject => Json("{\"respCode\":\"323\",\"respMessage\":\"터미널 정보 없음\",\"nonce\":"),
                        _ => Json("{\"respCode\":\"000\",\"respMessage\":\"정상 완료\"}"),
                    };

                default:
                    return Http(404, "text/plain;charset=UTF-8", Utf8.GetBytes("not found"));
            }
        }

        private static byte[] Json(string json) => Http(200, "application/json;charset=UTF-8", Utf8.GetBytes(json));

        private static byte[] Multipart(byte[] file, string fileName, string hash)
        {
            const string boundary = "ReaderFwBoundary7MA4YWxkTrZu0gW";
            using var body = new MemoryStream();
            void Text(string s)
            {
                byte[] b = Utf8.GetBytes(s);
                body.Write(b, 0, b.Length);
            }

            void Part(string name, string contentType, byte[] content, string? partFileName = null)
            {
                Text("--" + boundary + "\r\n");
                Text($"Content-Disposition: form-data; name=\"{name}\"" + (partFileName is null ? string.Empty : $"; filename=\"{partFileName}\"") + "\r\n");
                Text("Content-Type: " + contentType + "\r\n");
                Text("Content-Length: " + content.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
                body.Write(content, 0, content.Length);
                Text("\r\n");
            }

            Part("respCode", "text/plain;charset=UTF-8", Utf8.GetBytes("000"));
            Part("respMessage", "text/plain;charset=UTF-8", Utf8.GetBytes("정상 완료"));
            Part("fileAttachment", "application/octet-stream", file, fileName);
            Part("fileLength", "text/plain;charset=UTF-8", Utf8.GetBytes(file.Length.ToString(CultureInfo.InvariantCulture)));
            Part("fileDisposition", "text/plain;charset=UTF-8", Utf8.GetBytes(fileName));
            Part("fileProgHash", "text/plain;charset=UTF-8", Utf8.GetBytes(hash));
            Text("--" + boundary + "--\r\n");
            return Http(200, "multipart/form-data; boundary=" + boundary, body.ToArray());
        }

        private static byte[] Http(int status, string contentType, byte[] body)
        {
            byte[] head = Utf8.GetBytes(
                $"HTTP/1.1 {status} X\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            var all = new byte[head.Length + body.Length];
            Buffer.BlockCopy(head, 0, all, 0, head.Length);
            Buffer.BlockCopy(body, 0, all, head.Length, body.Length);
            return all;
        }

        private static string Sha256(byte[] data)
        {
            using SHA256 sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(data).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string pair in query.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                string key = Uri.UnescapeDataString(eq < 0 ? pair : pair.Substring(0, eq));
                string value = eq < 0 ? string.Empty : Uri.UnescapeDataString(pair.Substring(eq + 1));
                result[key] = value;
            }
            return result;
        }

        private static string Get(Dictionary<string, string> query, string key) => query.TryGetValue(key, out string? v) ? v : string.Empty;

        private static async Task<string?> ReadRequestAsync(NetworkStream stream)
        {
            var header = new StringBuilder();
            var one = new byte[1];
            while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                if (await stream.ReadAsync(one, 0, 1).ConfigureAwait(false) == 0)
                    return null;
                header.Append((char)one[0]);
                if (header.Length > 16 * 1024)
                    return null;
            }

            foreach (string line in header.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(line.Substring(15).Trim(), out int length) && length > 0)
                {
                    var body = new byte[length];
                    int read = 0;
                    while (read < length)
                    {
                        int n = await stream.ReadAsync(body, read, length - read).ConfigureAwait(false);
                        if (n == 0)
                            break;
                        read += n;
                    }
                }
            }

            string text = header.ToString();
            int end = text.IndexOf("\r\n", StringComparison.Ordinal);
            return end < 0 ? text : text.Substring(0, end);
        }
    }
}
