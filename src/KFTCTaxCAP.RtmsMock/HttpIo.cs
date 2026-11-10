using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace KFTCTaxCAP.RtmsMock
{
    /// <summary>받은 HTTP 요청(요청 줄 + 헤더 + 본문 전체).</summary>
    internal sealed class HttpRequestData
    {
        public string Method { get; set; } = "";
        public string Target { get; set; } = "";
        public string Path { get; set; } = "";
        public string Query { get; set; } = "";
        public string Version { get; set; } = "";
        public List<KeyValuePair<string, string>> Headers { get; } = new List<KeyValuePair<string, string>>();
        public byte[] Body { get; set; } = new byte[0];

        public string? Header(string name) =>
            Headers.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).FirstOrDefault();

        /// <summary>쿼리 문자열 → 이름별 값(같은 이름이 여러 번이면 첫 값). <c>+</c>는 공백, %xx는 UTF-8로 해석.</summary>
        public Dictionary<string, string> QueryParams()
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(Query)) return d;
            foreach (string pair in Query.Split('&'))
            {
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                string k = Unescape(eq < 0 ? pair : pair.Substring(0, eq));
                string v = eq < 0 ? "" : Unescape(pair.Substring(eq + 1));
                if (!d.ContainsKey(k)) d[k] = v;
            }
            return d;
        }

        private static string Unescape(string s)
        {
            try { return Uri.UnescapeDataString(s.Replace('+', ' ')); }
            catch (UriFormatException) { return s; }
        }
    }

    /// <summary>
    /// 최소 HTTP/1.1 요청 읽기. 요청 줄·헤더·본문(<c>Content-Length</c> 또는 chunked)을 **끝까지** 읽는다 —
    /// 본문을 남긴 채 소켓을 닫으면 클라이언트가 RST를 받아 응답을 못 읽는다(스크립트 테스트 때 겪은 문제).
    /// <c>Expect: 100-continue</c>면 본문을 읽기 전에 <c>100 Continue</c>를 보낸다(.NET HttpWebRequest/HttpClient는
    /// POST에 기본으로 이 헤더를 붙인다).
    /// </summary>
    internal static class HttpRequestReader
    {
        private const int MaxLine = 16 * 1024;
        private const int MaxHeaders = 200;
        private const int MaxBody = 16 * 1024 * 1024;

        /// <summary>요청 하나를 읽는다. 요청 줄 전에 연결이 닫히면 null.</summary>
        public static HttpRequestData? Read(Stream stream)
        {
            var input = new BufferedInput(stream);
            string? requestLine = input.ReadLine(MaxLine);
            while (requestLine != null && requestLine.Length == 0) requestLine = input.ReadLine(MaxLine); // RFC 7230 3.5
            if (requestLine == null) return null;

            string[] parts = requestLine.Split(' ');
            if (parts.Length != 3) throw new InvalidDataException("요청 줄 형식 오류: " + requestLine);

            var req = new HttpRequestData { Method = parts[0], Target = parts[1], Version = parts[2] };
            int q = req.Target.IndexOf('?');
            req.Path = q < 0 ? req.Target : req.Target.Substring(0, q);
            req.Query = q < 0 ? "" : req.Target.Substring(q + 1);

            for (int i = 0; ; i++)
            {
                if (i > MaxHeaders) throw new InvalidDataException("헤더가 너무 많다");
                string? line = input.ReadLine(MaxLine) ?? throw new EndOfStreamException("헤더 도중 연결 종료");
                if (line.Length == 0) break;
                int colon = line.IndexOf(':');
                if (colon <= 0) throw new InvalidDataException("헤더 형식 오류: " + line);
                req.Headers.Add(new KeyValuePair<string, string>(line.Substring(0, colon), line.Substring(colon + 1).Trim()));
            }

            string? te = req.Header("Transfer-Encoding");
            string? cl = req.Header("Content-Length");
            bool chunked = te != null && te.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0;
            long length = 0;
            if (!chunked && cl != null && !long.TryParse(cl, NumberStyles.None, CultureInfo.InvariantCulture, out length))
                throw new InvalidDataException("Content-Length 형식 오류: " + cl);
            if (length > MaxBody) throw new InvalidDataException("본문이 너무 크다: " + length);

            bool hasBody = chunked || length > 0;
            string? expect = req.Header("Expect");
            if (hasBody && expect != null && expect.Equals("100-continue", StringComparison.OrdinalIgnoreCase) && !input.HasBuffered)
            {
                byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                stream.Write(cont, 0, cont.Length);
                stream.Flush();
            }

            if (chunked) req.Body = ReadChunked(input);
            else if (length > 0) req.Body = input.ReadExact((int)length);
            return req;
        }

        private static byte[] ReadChunked(BufferedInput input)
        {
            using (var ms = new MemoryStream())
            {
                while (true)
                {
                    string sizeLine = input.ReadLine(MaxLine) ?? throw new EndOfStreamException("chunk 크기 도중 연결 종료");
                    int semi = sizeLine.IndexOf(';');
                    if (semi >= 0) sizeLine = sizeLine.Substring(0, semi);
                    int size = int.Parse(sizeLine.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    if (size == 0)
                    {
                        // trailer 줄들 + 빈 줄
                        while (true)
                        {
                            string? t = input.ReadLine(MaxLine);
                            if (t == null || t.Length == 0) break;
                        }
                        break;
                    }
                    if (ms.Length + size > MaxBody) throw new InvalidDataException("본문이 너무 크다");
                    byte[] chunk = input.ReadExact(size);
                    ms.Write(chunk, 0, chunk.Length);
                    input.ReadLine(MaxLine); // chunk 뒤 CRLF
                }
                return ms.ToArray();
            }
        }

        private sealed class BufferedInput
        {
            private readonly Stream _s;
            private readonly byte[] _buf = new byte[8192];
            private int _pos;
            private int _len;

            public BufferedInput(Stream s) { _s = s; }

            public bool HasBuffered => _pos < _len;

            private bool Fill()
            {
                _len = _s.Read(_buf, 0, _buf.Length);
                _pos = 0;
                return _len > 0;
            }

            /// <summary>한 줄(<c>\n</c>까지, 끝의 <c>\r</c> 제거). 아무것도 못 읽고 닫히면 null.</summary>
            public string? ReadLine(int max)
            {
                var bytes = new List<byte>();
                while (true)
                {
                    if (_pos >= _len && !Fill())
                    {
                        if (bytes.Count == 0) return null;
                        throw new EndOfStreamException("줄 도중 연결 종료");
                    }
                    byte b = _buf[_pos++];
                    if (b == (byte)'\n')
                    {
                        if (bytes.Count > 0 && bytes[bytes.Count - 1] == (byte)'\r') bytes.RemoveAt(bytes.Count - 1);
                        return Encoding.UTF8.GetString(bytes.ToArray());
                    }
                    bytes.Add(b);
                    if (bytes.Count > max) throw new InvalidDataException("줄이 너무 길다");
                }
            }

            public byte[] ReadExact(int n)
            {
                var result = new byte[n];
                int got = 0;
                int avail = Math.Min(_len - _pos, n);
                if (avail > 0)
                {
                    Buffer.BlockCopy(_buf, _pos, result, 0, avail);
                    _pos += avail;
                    got = avail;
                }
                while (got < n)
                {
                    int r = _s.Read(result, got, n - got);
                    if (r <= 0) throw new EndOfStreamException("본문 도중 연결 종료 (" + got + "/" + n + "바이트)");
                    got += r;
                }
                return result;
            }
        }
    }

    /// <summary>응답 쓰기. 모든 응답에 <c>Connection: close</c>를 붙이고, 응답 뒤 연결을 닫는다.</summary>
    internal sealed class HttpExchange
    {
        private readonly TcpClient _client;
        private readonly Stream _stream;

        public HttpExchange(TcpClient client, Stream stream, HttpRequestData request, RecordedRequest record)
        {
            _client = client;
            _stream = stream;
            Request = request;
            Record = record;
        }

        public HttpRequestData Request { get; }
        public RecordedRequest Record { get; }

        public static string Reason(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 406: return "Not Acceptable";
                case 500: return "Internal Server Error";
                case 502: return "Bad Gateway";
                default: return "Status";
            }
        }

        public static byte[] BuildHead(int status, string? contentType, long contentLength)
        {
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(Reason(status)).Append("\r\n");
            sb.Append("Date: ").Append(DateTime.UtcNow.ToString("r", CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("Server: KFTCTaxCAP-RtmsMock\r\n");
            if (contentType != null) sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            sb.Append("Content-Length: ").Append(contentLength.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("Connection: close\r\n");
            sb.Append("\r\n");
            return Encoding.ASCII.GetBytes(sb.ToString());
        }

        public void Send(int status, string? contentType, byte[] body)
        {
            byte[] head = BuildHead(status, contentType, body.Length);
            _stream.Write(head, 0, head.Length);
            if (body.Length > 0) _stream.Write(body, 0, body.Length);
            _stream.Flush();
        }

        public void SendText(int status, string contentType, string text) => Send(status, contentType, Encoding.UTF8.GetBytes(text));

        /// <summary>stall-download — 헤더와 본문 앞 절반을 보내고 <paramref name="stallSeconds"/>초 멈춘 뒤 나머지를 보낸다.</summary>
        public void SendStalled(int status, string contentType, byte[] body, int stallSeconds, Action<string> log)
        {
            byte[] head = BuildHead(status, contentType, body.Length);
            int half = body.Length / 2;
            _stream.Write(head, 0, head.Length);
            _stream.Write(body, 0, half);
            _stream.Flush();
            log("stall-download: " + half + "/" + body.Length + "바이트 보낸 뒤 " + stallSeconds + "초 멈춤");
            Thread.Sleep(TimeSpan.FromSeconds(stallSeconds));
            _stream.Write(body, half, body.Length - half);
            _stream.Flush();
        }

        /// <summary>응답 없이 RST로 끊는다(linger 0 + Close).</summary>
        public void Reset()
        {
            try
            {
                _client.Client.LingerState = new LingerOption(true, 0);
                _client.Client.Close();
            }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }
    }
}
