using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace KFTCTaxCAP.RtmsMock
{
    /// <summary>버전 표 한 줄(② updateList 항목, ③ 받을 수 있는 버전).</summary>
    internal sealed class VersionEntry
    {
        public VersionEntry(string verCode, string summary, string detail)
        {
            VerCode = verCode;
            Summary = summary;
            Detail = detail;
        }

        public string VerCode { get; }
        public string Summary { get; }
        /// <summary>progDetail — 줄 구분은 <c>\r\n</c>(샘플 (1)).</summary>
        public string Detail { get; }

        public static bool IsValidCode(string? s) => s != null && s.Length == 4 && s.All(c => c >= '0' && c <= '9');
    }

    /// <summary>③에 실어 보낼 파일.</summary>
    internal sealed class UpdateFile
    {
        public UpdateFile(byte[] bytes, string source, bool isDefault)
        {
            Bytes = bytes;
            Source = source;
            IsDefault = isDefault;
            Sha256 = Hash.Sha256Hex(bytes);
        }

        public byte[] Bytes { get; }
        public string Source { get; }
        public bool IsDefault { get; }
        public string Sha256 { get; }
    }

    /// <summary>현재 시나리오. 시나리오마다 적용되는 API가 정해져 있다(<see cref="Scenarios"/>).</summary>
    internal sealed class ScenarioSetting
    {
        public ScenarioSetting(string name, int n, int? delaySeconds, IReadOnlyCollection<string> targets, string? apiParam)
        {
            Name = name;
            N = n;
            DelaySeconds = delaySeconds;
            Targets = targets;
            ApiParam = apiParam;
        }

        public string Name { get; }
        public int N { get; }
        public int? DelaySeconds { get; }
        public IReadOnlyCollection<string> Targets { get; }
        public string? ApiParam { get; }

        public bool Is(string name, string api) => Name == name && Targets.Contains(api);

        public string ToJson() => new JsonObj()
            .S("name", Name)
            .N("n", N)
            .Raw("delay", DelaySeconds.HasValue ? DelaySeconds.Value.ToString(CultureInfo.InvariantCulture) : "null")
            .N("effectiveDelay", Scenarios.EffectiveDelay(this))
            .Raw("targets", Json.Array(Targets.Select(t => Json.Quote(t))))
            .S("description", Scenarios.Describe(Name))
            .ToString();
    }

    /// <summary>시나리오 이름·기본 대상 API·설명(실행계획서 P46-3 표 + Phase 50 C17·C18).</summary>
    internal static class Scenarios
    {
        public static readonly string[] AllApis =
            { MockConstants.ApiToken, MockConstants.ApiVersion, MockConstants.ApiDownload, MockConstants.ApiConfirm };

        private static readonly string[] Token = { MockConstants.ApiToken };
        private static readonly string[] Version = { MockConstants.ApiVersion };
        private static readonly string[] Download = { MockConstants.ApiDownload };
        private static readonly string[] Confirm = { MockConstants.ApiConfirm };
        private static readonly string[] AfterToken = { MockConstants.ApiVersion, MockConstants.ApiDownload, MockConstants.ApiConfirm };

        /// <summary>이름 → (기본 대상 API, api= 로 좁힐 수 있는가, 설명).</summary>
        private static readonly List<Tuple<string, string[], bool, string>> Table = new List<Tuple<string, string[], bool, string>>
        {
            Tuple.Create("normal", AllApis, false, "전부 정상(토큰 검사, ④ term_no 16자리 초과·미등록 쌍 → 323 검사는 함 — 등록 쌍 2208201439 / 010000160000GIRO)"),
            Tuple.Create("token-900", Token, false, "① JSON 900 우리 원 단말기 아님"),
            Tuple.Create("token-text-error", Token, false, "① HTTP 200 text/plain 내부 오류 문장(respCode 없음)"),
            Tuple.Create("token-invalid", AfterToken, false, "②③④ 토큰 오류 JSON(HTTP 401, respCode 가상값 401)"),
            Tuple.Create("version-malformed", Version, false, "② latestProgVerCode = \"1.04\" 모양(점 표기)"),
            Tuple.Create("version-list-empty", Version, false, "② respCode 000 + 최신은 그대로, updateList = [] (PRD §3.3 내역 일관성)"),
            Tuple.Create("version-list-missing-latest", Version, false, "② respCode 000 + updateList에서 최신 버전 항목만 뺌 (PRD §3.3 내역 일관성)"),
            Tuple.Create("download-320", Download, false, "③ multipart 320 프로그램 버전 정보 없음"),
            Tuple.Create("download-accept-strict", Download, false, "③ Accept에 multipart/form-data·multipart/*·*/*가 없으면 HTTP 200 text/plain 내부 오류 문장(파라미터 누락과 같은 응답, respCode 없음, 토큰 검사보다 먼저), 있거나 헤더가 없으면(= */*) 정상 (PRD §10 S11 실측 2026-11-09)"),
            Tuple.Create("size-mismatch", Download, false, "③ fileLength = 실제 크기 + 1"),
            Tuple.Create("hash-mismatch", Download, false, "③ fileProgHash 마지막 글자 변경"),
            Tuple.Create("html-500", AllApis, true, "HTTP 500 text/html (api=로 대상 지정, 기본 전부)"),
            Tuple.Create("empty-502", AllApis, true, "HTTP 502 본문 없음 (api=로 대상 지정, 기본 전부)"),
            Tuple.Create("delay", AllApis, true, "응답 전 delay초(기본 20) 대기 후 정상 응답 (api=로 대상 지정, 기본 전부)"),
            Tuple.Create("stall-download", Download, false, "③ 응답 헤더 + 본문 절반 보낸 뒤 delay초(기본 40) 멈춤, 그다음 나머지 전송"),
            Tuple.Create("reset", AllApis, true, "요청을 끝까지 읽은 뒤 응답 없이 RST로 끊기 (api=로 대상 지정, 기본 전부)"),
            Tuple.Create("confirm-fail-then-ok", Confirm, false, "④ 처음 n번(기본 2) RST, 그다음 정상"),
            Tuple.Create("confirm-300", Confirm, false, "④ 값과 상관없이 HTTP 200 JSON 300 잘못된 요청(\"nonce\":null 포함)"),
            Tuple.Create("confirm-300-broken", Confirm, false, "④ 값과 상관없이 HTTP 200 Content-Type 없음 + 깨진 JSON 300(따옴표 빠짐, PRD §10 S12 모양)"),
            // 8차 Phase 56 C16 — 리더기 요청(model_code ≠ P92)에만 적용. 앱 요청(P92)은 normal과 같다.
            // C24 — ③ 리더기 파일은 펌웨어 원본 그대로. 아래는 이상 파일(크기·해시는 그 파일과 일치).
            Tuple.Create(ReaderCatalog.ScenarioFileEmpty, Download, false, "③ 리더기 요청만: 0바이트 펌웨어 파일. 앱(P92) 요청은 정상"),
            Tuple.Create(ReaderCatalog.ScenarioFileLarge, Download, false, "③ 리더기 요청만: 4MiB + 1바이트 펌웨어 파일(앱 상한 초과). 앱(P92) 요청은 정상"),
            Tuple.Create(ReaderCatalog.ScenarioFileZip, Download, false, "③ 리더기 요청만: 펌웨어 1개를 담은 zip 바이트(앱은 풀지 않고 그대로 보내야 함). 앱(P92) 요청은 정상"),
        };

        public static IEnumerable<string> Names => Table.Select(t => t.Item1);

        public static bool Exists(string name) => Table.Any(t => t.Item1 == name);

        public static string Describe(string name) => Table.FirstOrDefault(t => t.Item1 == name)?.Item4 ?? "";

        public static int DefaultN(string name) => name == "confirm-fail-then-ok" ? 2 : 0;

        public static int EffectiveDelay(ScenarioSetting s)
        {
            if (s.DelaySeconds.HasValue && s.DelaySeconds.Value > 0) return s.DelaySeconds.Value;
            if (s.Name == "delay") return 20;
            if (s.Name == "stall-download") return 40;
            return 0;
        }

        /// <summary>
        /// 시나리오 설정을 만든다. api=는 html-500·empty-502·delay·reset(대상이 정해지지 않은 시나리오)에서만
        /// 대상 API를 좁힌다. 그 밖의 시나리오는 대상이 고정이라 api=를 무시한다.
        /// </summary>
        public static ScenarioSetting Create(string name, int? n, int? delay, string? api, out string? error)
        {
            error = null;
            var row = Table.FirstOrDefault(t => t.Item1 == name);
            if (row == null)
            {
                error = "알 수 없는 시나리오: " + name;
                return Normal;
            }

            IReadOnlyCollection<string> targets = row.Item2;
            string? apiParam = null;
            if (!string.IsNullOrWhiteSpace(api) && row.Item3 && !string.Equals(api, "all", StringComparison.OrdinalIgnoreCase))
            {
                var parts = api!.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Trim().ToLowerInvariant()).Distinct().ToList();
                var bad = parts.Where(p => !AllApis.Contains(p)).ToList();
                if (bad.Count > 0 || parts.Count == 0)
                {
                    error = "알 수 없는 api 값: " + api + " (token, version, download, confirm, all 중 쉼표로 구분)";
                    return Normal;
                }
                targets = AllApis.Where(parts.Contains).ToArray();
                apiParam = api;
            }

            return new ScenarioSetting(name, n ?? DefaultN(name), delay, targets, apiParam);
        }

        public static readonly ScenarioSetting Normal = new ScenarioSetting("normal", 0, null, AllApis, null);
    }

    /// <summary>받은 요청 한 건(제어 주소 /__mock/requests가 그대로 돌려준다).</summary>
    internal sealed class RecordedRequest
    {
        public int Seq { get; set; }
        public DateTimeOffset Time { get; set; }
        public string Remote { get; set; } = "";
        public string Method { get; set; } = "";
        public string Target { get; set; } = "";
        public string Path { get; set; } = "";
        public string Query { get; set; } = "";
        public string HttpVersion { get; set; } = "";
        public List<KeyValuePair<string, string>> Headers { get; set; } = new List<KeyValuePair<string, string>>();
        public byte[] Body { get; set; } = new byte[0];
        public string? Api { get; set; }
        public string Scenario { get; set; } = "";
        public string Outcome { get; set; } = "처리 중";

        public string ToJson() => new JsonObj()
            .N("seq", Seq)
            .S("time", Time.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture))
            .S("remote", Remote)
            .S("method", Method)
            .S("target", Target)
            .S("path", Path)
            .S("query", Query)
            .S("httpVersion", HttpVersion)
            .Raw("headers", Json.Array(Headers.Select(h => new JsonObj().S("name", h.Key).S("value", h.Value).ToString())))
            .N("bodyLength", Body.Length)
            .S("body", Encoding.UTF8.GetString(Body))
            .S("api", Api)
            .S("scenario", Scenario)
            .S("outcome", Outcome)
            .ToString();
    }

    /// <summary>
    /// 가짜 서버 상태. 연결마다 다른 스레드가 읽고 쓰므로 전부 잠금 아래에서 다룬다.
    /// </summary>
    internal sealed class MockState
    {
        private readonly object _lock = new object();
        private readonly List<RecordedRequest> _requests = new List<RecordedRequest>();
        private readonly Dictionary<string, DateTime> _tokens = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private ScenarioSetting _scenario = Scenarios.Normal;
        private List<VersionEntry> _versions = DefaultVersions();
        private UpdateFile _file;
        private int _seq;
        private int _confirmAttempts;

        public MockState()
        {
            _file = new UpdateFile(DefaultTestZip.Create(), DefaultTestZip.FileName, isDefault: true);
        }

        public event Action? ScenarioChanged;
        public event Action<RecordedRequest>? RequestStarted;
        public event Action<RecordedRequest>? RequestCompleted;
        public event Action? RequestsCleared;

        /// <summary>서버 샘플 (1)의 0102·0103·0104 문구 그대로.</summary>
        public static List<VersionEntry> DefaultVersions() => new List<VersionEntry>
        {
            new VersionEntry("0102", "KFTCTaxCAP 102 버전 개요 TEST 2",
                "- KFTCTaxCAP 102 버전 설명 Test1\r\n- KFTCTaxCAP 102 버전 설명 Test2\r\n- KFTCTaxCAP 102 버전 설명 Test3"),
            new VersionEntry("0103", "KFTCTaxCAP 103 버전 개요 TEST 3",
                "- KFTCTaxCAP 103 버전 설명 Test1\r\n- KFTCTaxCAP 103 버전 설명 Test2\r\n- KFTCTaxCAP 103 버전 설명 Test3"),
            new VersionEntry("0104", "KFTCTaxCAP 104 버전 개요 TEST 4",
                "- KFTCTaxCAP 104 버전 설명 Test1\r\n- KFTCTaxCAP 104 버전 설명 Test2\r\n- KFTCTaxCAP 104 버전 설명 Test3\r\n- KFTCTaxCAP 104 버전 설명 Test4"),
        };

        // ---------------- 시나리오 ----------------

        public ScenarioSetting Scenario { get { lock (_lock) return _scenario; } }

        public void SetScenario(ScenarioSetting s)
        {
            lock (_lock)
            {
                _scenario = s;
                _confirmAttempts = 0;
            }
            ScenarioChanged?.Invoke();
        }

        /// <summary>confirm-fail-then-ok용 — 시나리오를 바꾼 뒤 몇 번째 ④ 요청인지(1부터).</summary>
        public int NextConfirmAttempt() { lock (_lock) return ++_confirmAttempts; }

        // ---------------- 버전 표 ----------------

        public List<VersionEntry> Versions { get { lock (_lock) return _versions.ToList(); } }

        public void SetVersions(IEnumerable<VersionEntry> entries)
        {
            var list = entries.Where(e => VersionEntry.IsValidCode(e.VerCode))
                .GroupBy(e => e.VerCode).Select(g => g.First())
                .OrderBy(e => e.VerCode, StringComparer.Ordinal).ToList();
            lock (_lock) _versions = list;
        }

        /// <summary>제어 주소로 버전 표를 처음 바꾸기 직전의 표(<c>?restore=1</c>로 되돌림 — 파일과 같은 방식).</summary>
        private List<VersionEntry>? _beforeControlVersions;

        /// <summary>제어 주소로 버전 표가 바뀜 — 창이 표를 다시 그린다(창에서 편집할 때는 부르지 않는다).</summary>
        public event Action? VersionsChanged;

        /// <summary>
        /// 제어 주소 <c>/__mock/versions?set=0100,0102,…</c>(Phase 48 하네스 <c>--update-ui-test</c> — 하향 0100·"현재만" 표). 기본 표에 있는
        /// 버전은 기본 문구, 없는 버전은 같은 모양의 생성 문구를 쓴다.
        /// </summary>
        public List<VersionEntry> SetVersionsFromControl(IEnumerable<string> codes)
        {
            var defaults = DefaultVersions().ToDictionary(v => v.VerCode, StringComparer.Ordinal);
            var entries = codes.Select(c => defaults.TryGetValue(c, out VersionEntry? d) ? d : Generated(c)).ToList();
            lock (_lock)
            {
                if (_beforeControlVersions == null) _beforeControlVersions = _versions.ToList();
            }
            SetVersions(entries);
            VersionsChanged?.Invoke();
            return Versions;
        }

        /// <summary>기억한 원래 표로 되돌리고 기억을 지운다. 기억한 것이 없으면 그대로(restored = false).</summary>
        public List<VersionEntry> RestoreVersionsBeforeControl(out bool restored)
        {
            lock (_lock)
            {
                restored = _beforeControlVersions != null;
                if (_beforeControlVersions != null) _versions = _beforeControlVersions;
                _beforeControlVersions = null;
            }
            VersionsChanged?.Invoke();
            return Versions;
        }

        private static VersionEntry Generated(string code)
        {
            string n = int.Parse(code, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            return new VersionEntry(code, "KFTCTaxCAP " + n + " 버전 개요 TEST (제어 주소 추가)",
                "- KFTCTaxCAP " + n + " 버전 설명 Test1\r\n- KFTCTaxCAP " + n + " 버전 설명 Test2");
        }

        // ---------------- 파일 ----------------

        public UpdateFile File { get { lock (_lock) return _file; } }

        public UpdateFile LoadFile(string path)
        {
            var f = new UpdateFile(System.IO.File.ReadAllBytes(path), Path.GetFullPath(path), isDefault: false);
            lock (_lock) _file = f;
            return f;
        }

        public UpdateFile UseDefaultFile()
        {
            var f = new UpdateFile(DefaultTestZip.Create(), DefaultTestZip.FileName, isDefault: true);
            lock (_lock) _file = f;
            FileChanged?.Invoke();
            return f;
        }

        /// <summary>제어 주소 <c>POST /__mock/file</c> — 하네스가 보낸 바이트를 그대로 ③ 파일로 쓴다.</summary>
        public UpdateFile LoadBytes(byte[] bytes, string source)
        {
            var f = new UpdateFile(bytes, source, isDefault: false);
            lock (_lock) _file = f;
            FileChanged?.Invoke();
            return f;
        }

        /// <summary>제어 주소로 파일을 처음 바꾸기 직전의 파일 — 업로드가 여러 번이어도 맨 처음 것 하나만 기억한다(<c>?restore=1</c>로 되돌림).
        /// 하네스가 원래 파일을 내려받아 다시 올리지 않게 한다(요청 본문 상한보다 큰 파일도 되돌릴 수 있도록).</summary>
        private UpdateFile? _beforeControlUpload;

        /// <summary>제어 주소로 바꾸기 전에 부른다 — 아직 기억한 것이 없을 때만 지금 파일을 기억.</summary>
        public void RememberBeforeControlUpload()
        {
            lock (_lock)
            {
                if (_beforeControlUpload == null) _beforeControlUpload = _file;
            }
        }

        /// <summary>기억한 원래 파일로 되돌리고 기억을 지운다. 기억한 것이 없으면 지금 파일 그대로(되돌릴 것 없음 = false).</summary>
        public UpdateFile RestoreBeforeControlUpload(out bool restored)
        {
            UpdateFile f;
            lock (_lock)
            {
                restored = _beforeControlUpload != null;
                if (_beforeControlUpload != null) _file = _beforeControlUpload;
                _beforeControlUpload = null;
                f = _file;
            }
            FileChanged?.Invoke();
            return f;
        }

        /// <summary>③ 파일이 바뀜(제어 주소·기본 파일 복귀) — 창이 표시를 갱신한다.</summary>
        public event Action? FileChanged;

        // ---------------- 토큰 ----------------

        /// <summary>JWT 모양의 가짜 토큰(헤더.페이로드.서명 — base64url). 서명은 무작위 바이트일 뿐이다.</summary>
        public string IssueToken(out DateTime expireLocal)
        {
            DateTime now = DateTime.Now;
            expireLocal = now.AddMinutes(MockConstants.TokenLifetimeMinutes);
            long iat = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long exp = iat + MockConstants.TokenLifetimeMinutes * 60;
            string header = B64Url(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
            string payload = B64Url(Encoding.UTF8.GetBytes(
                "{\"sub\":\"" + MockConstants.OurTerminalValue + "\",\"iss\":\"rtms-mock\",\"iat\":" + iat + ",\"exp\":" + exp + "}"));
            var sig = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(sig);
            string token = header + "." + payload + "." + B64Url(sig);
            lock (_lock) _tokens[token] = expireLocal;
            return token;
        }

        public bool IsTokenValid(string? token)
        {
            if (string.IsNullOrEmpty(token)) return false;
            lock (_lock) return _tokens.TryGetValue(token!, out DateTime exp) && DateTime.Now < exp;
        }

        /// <summary>발급한 토큰을 전부 만료시킨다(토큰 만료 재현용 제어 주소).</summary>
        public int ExpireTokens()
        {
            lock (_lock)
            {
                int n = _tokens.Count;
                _tokens.Clear();
                return n;
            }
        }

        private static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        // ---------------- 요청 기록 ----------------

        public RecordedRequest Record(RecordedRequest r)
        {
            lock (_lock)
            {
                r.Seq = ++_seq;
                r.Scenario = _scenario.Name;
                _requests.Add(r);
            }
            RequestStarted?.Invoke(r);
            return r;
        }

        public void Complete(RecordedRequest r, string outcome)
        {
            lock (_lock) r.Outcome = outcome;
            RequestCompleted?.Invoke(r);
        }

        public string RequestsJson()
        {
            lock (_lock) return Json.Array(_requests.Select(r => r.ToJson()));
        }

        public int RequestCount { get { lock (_lock) return _requests.Count; } }

        /// <summary>/__mock/reset — 요청 기록 지우기 + 시나리오 normal.</summary>
        public void Reset()
        {
            lock (_lock)
            {
                _requests.Clear();
                _seq = 0;
                _scenario = Scenarios.Normal;
                _confirmAttempts = 0;
            }
            RequestsCleared?.Invoke();
            ScenarioChanged?.Invoke();
        }
    }
}
