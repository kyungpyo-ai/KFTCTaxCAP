using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace KFTCTaxCAP.RtmsMock
{
    /// <summary>
    /// 요청 분기 — RTMS ①~④(PRD §3) + 제어 주소(<c>/__mock/...</c>).
    ///
    /// ①~④ 처리 순서(API 공통):
    ///   1) 대상이 지정 가능한 시나리오(reset·html-500·empty-502·delay) 적용
    ///   1-1) ③ download-accept-strict: Accept 검사 → 맞지 않으면 HTTP 200 + text/plain 내부 오류 문장(토큰 검사보다 먼저 — C18', PRD §10 S11 실측 2026-11-09)
    ///   2) ②③④ 토큰 검사(token-invalid면 강제 실패) → HTTP 401 + JSON(③도 JSON — PRD §3.1.1)
    ///   3) 쿼리 파라미터 검사 → 빠지면 HTTP 200 + text/plain 내부 오류 문장(PRD §3.1 실측 모양)
    ///   4) 업무 응답(시나리오에 따라 900·320·크기/해시 변조, ④ confirm-300(-broken) 300·등록 쌍 검사 323 등)
    ///   4-1) ②③ model_code ≠ P92면 리더기 펌웨어 카탈로그(ReaderCatalog, 8차 C16) — 미등록 모델 320, ③ 펌웨어 원본 파일(zip 아님, C24). ④는 앱과 같은 규칙
    /// 요청 값은 ①~④ 모두 쿼리 문자열이다(본문은 읽어 기록만 하고 해석하지 않는다 — PRD §3.1).
    /// </summary>
    internal sealed class RtmsHandler
    {
        private readonly MockState _state;
        private readonly MockHttpServer _server;
        private readonly Action<string> _log;

        public RtmsHandler(MockState state, MockHttpServer server, Action<string> log)
        {
            _state = state;
            _server = server;
            _log = log;
        }

        public void Handle(TcpClient client, System.IO.Stream stream, HttpRequestData req, string remote)
        {
            if (req.Path.StartsWith("/__mock/", StringComparison.Ordinal))
            {
                // 제어 주소는 요청 기록에 남기지 않는다(하네스가 보는 기록은 ①~④만).
                var ctl = new HttpExchange(client, stream, req, new RecordedRequest());
                HandleControl(ctl);
                return;
            }

            string? api = ApiOf(req.Path);
            var record = _state.Record(new RecordedRequest
            {
                Time = DateTimeOffset.Now,
                Remote = remote,
                Method = req.Method,
                Target = req.Target,
                Path = req.Path,
                Query = req.Query,
                HttpVersion = req.Version,
                Headers = req.Headers.ToList(),
                Body = req.Body,
                Api = api,
            });
            var ex = new HttpExchange(client, stream, req, record);

            try
            {
                string outcome = HandleApi(ex, api);
                _state.Complete(record, outcome);
            }
            catch (Exception e) when (e is System.IO.IOException || e is SocketException || e is ObjectDisposedException)
            {
                _state.Complete(record, "전송 중 연결 끊김: " + e.Message);
                throw;
            }
        }

        private static string? ApiOf(string path)
        {
            switch (path)
            {
                case MockConstants.PathToken: return MockConstants.ApiToken;
                case MockConstants.PathVersion: return MockConstants.ApiVersion;
                case MockConstants.PathDownload: return MockConstants.ApiDownload;
                case MockConstants.PathConfirm: return MockConstants.ApiConfirm;
                default: return null;
            }
        }

        private static string MethodOf(string api) =>
            api == MockConstants.ApiToken || api == MockConstants.ApiVersion ? "GET" : "POST";

        // =====================================================================
        //  ①~④
        // =====================================================================

        /// <summary>
        /// 결과 문구 앞에 리더기 요청 표시를 붙인다(8차 C16 — 요청 기록·로그에서 model_code가 보이게). 앱(P92)·① 요청은 붙이지 않아
        /// 기존 결과 문구가 그대로다.
        /// </summary>
        private string HandleApi(HttpExchange ex, string? api)
        {
            string tag = "";
            if (api != null && api != MockConstants.ApiToken &&
                ex.Request.QueryParams().TryGetValue(MockConstants.FModelCode, out string? mc) && !string.IsNullOrEmpty(mc) &&
                ReaderCatalog.IsReaderRequest(mc))
                tag = "[리더기 model_code=" + mc + "] ";
            return tag + HandleApiCore(ex, api);
        }

        private string HandleApiCore(HttpExchange ex, string? api)
        {
            var req = ex.Request;
            if (api == null)
                return SpringError(ex, 404, "Not Found");
            if (!string.Equals(req.Method, MethodOf(api), StringComparison.Ordinal))
                return SpringError(ex, 405, "Method Not Allowed");

            ScenarioSetting sc = _state.Scenario;
            string prefix = "";

            // 1) 대상 지정형 시나리오
            if (sc.Is("reset", api))
            {
                ex.Reset();
                return "RST(응답 없음)";
            }
            if (sc.Is("confirm-fail-then-ok", api))
            {
                int attempt = _state.NextConfirmAttempt();
                if (attempt <= sc.N)
                {
                    ex.Reset();
                    return "RST(응답 없음) — confirm-fail-then-ok " + attempt + "/" + sc.N + "번째";
                }
                prefix = "confirm-fail-then-ok " + attempt + "번째 → ";
            }
            if (sc.Is("html-500", api))
            {
                ex.SendText(500, "text/html;charset=UTF-8",
                    "<!doctype html><html lang=\"en\"><head><title>HTTP Status 500 – Internal Server Error</title></head>" +
                    "<body><h1>HTTP Status 500 – Internal Server Error</h1><p>RtmsMock html-500 scenario</p></body></html>");
                return "HTTP 500 text/html";
            }
            if (sc.Is("empty-502", api))
            {
                ex.Send(502, null, new byte[0]);
                return "HTTP 502 본문 없음";
            }
            if (sc.Is("delay", api))
            {
                int d = Scenarios.EffectiveDelay(sc);
                _log("delay: " + api + " 응답 전 " + d + "초 대기");
                Thread.Sleep(TimeSpan.FromSeconds(d));
                prefix = d + "초 지연 후 ";
            }

            switch (api)
            {
                case MockConstants.ApiToken: return prefix + HandleToken(ex, sc);
                case MockConstants.ApiVersion: return prefix + HandleVersion(ex, sc);
                case MockConstants.ApiDownload: return prefix + HandleDownload(ex, sc);
                default: return prefix + HandleConfirm(ex, sc);
            }
        }

        /// <summary>① GET /token/tmstransfer?terminal_product_number=&amp;terminal_id=</summary>
        private string HandleToken(HttpExchange ex, ScenarioSetting sc)
        {
            if (sc.Is("token-text-error", MockConstants.ApiToken))
                return TextError(ex, "token-text-error");

            var q = ex.Request.QueryParams();
            if (!Has(q, MockConstants.QTerminalProductNumber) || !Has(q, MockConstants.QTerminalId))
                return TextError(ex, "파라미터 누락(" + MockConstants.QTerminalProductNumber + "/" + MockConstants.QTerminalId + ")");

            if (sc.Is("token-900", MockConstants.ApiToken))
                return SendJson(ex, 200, RespOnly(MockConstants.Resp900, MockConstants.Msg900), "respCode=900 (token-900)");

            if (q[MockConstants.QTerminalProductNumber] != MockConstants.OurTerminalValue || q[MockConstants.QTerminalId] != MockConstants.OurTerminalValue)
                return SendJson(ex, 200, RespOnly(MockConstants.Resp900, MockConstants.Msg900), "respCode=900 (단말 값 불일치)");

            string token = _state.IssueToken(out DateTime expire);
            string json = new JsonObj()
                .S("respCode", MockConstants.RespOk)
                .S("respMessage", MockConstants.MsgOk)
                .S("token", token)
                .S("expireDatetime", expire.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture))
                .ToString();
            return SendJson(ex, 200, json, "respCode=000 토큰 발급");
        }

        /// <summary>② GET /tmstransfer/program/version?model_code=&amp;prog_type_code=&amp;prog_ver_code=</summary>
        private string HandleVersion(HttpExchange ex, ScenarioSetting sc)
        {
            string? tokenFail = CheckToken(ex, sc, MockConstants.ApiVersion);
            if (tokenFail != null) return tokenFail;

            var q = ex.Request.QueryParams();
            if (!Has(q, MockConstants.FModelCode) || !Has(q, MockConstants.FProgTypeCode) || !Has(q, MockConstants.FProgVerCode))
                return TextError(ex, "파라미터 누락(model_code/prog_type_code/prog_ver_code)");
            string current = q[MockConstants.FProgVerCode];
            if (!VersionEntry.IsValidCode(current))
                return TextError(ex, "prog_ver_code 형식 오류(4자리 숫자 아님): " + current);

            // 8차 C16 — model_code ≠ P92면 리더기 펌웨어 카탈로그(토큰·파라미터·버전 형식 검사는 위 앱 규칙 그대로).
            if (ReaderCatalog.IsReaderRequest(q[MockConstants.FModelCode]))
                return HandleReaderVersion(ex, sc, q[MockConstants.FModelCode], q[MockConstants.FProgTypeCode], current);

            return VersionResponse(ex, sc, _state.Versions, current, MockConstants.ProgTypeName);
        }

        /// <summary>② 리더기 — 등록 모델이면 그 모델의 버전 목록으로 앱과 같은 모양, 미등록(또는 prog_type_code ≠ 1100)이면 JSON 320.</summary>
        private string HandleReaderVersion(HttpExchange ex, ScenarioSetting sc, string modelCode, string progTypeCode, string current)
        {
            ReaderModel? model = ReaderCatalog.Find(modelCode, progTypeCode);
            if (model == null)
                return SendJson(ex, 200, RespOnly(MockConstants.Resp320, MockConstants.Msg320),
                    "respCode=320 (미등록 리더기 모델 model_code=" + modelCode + " prog_type_code=" + progTypeCode + ")");
            return VersionResponse(ex, sc, model.Versions.ToList(), current, model.ModelName + " 펌웨어 (테스트)");
        }

        /// <summary>② 정상 응답 조립(앱·리더기 공통). versions는 오름차순.</summary>
        private static string VersionResponse(HttpExchange ex, ScenarioSetting sc, List<VersionEntry> versions, string current, string progTypeName)
        {
            string latest = versions.Count > 0 ? versions[versions.Count - 1].VerCode : current;
            if (sc.Is("version-malformed", MockConstants.ApiVersion))
                latest = DottedVersion(latest);

            // "현재 버전 이후" 업데이트 내역 — 요청 버전보다 높은 것만, 오름차순(샘플 (1): 0101 조회 → 0102·0103·0104).
            // version-list-empty / version-list-missing-latest(Phase 48 CP2 L-3, PRD §3.3 "내역 일관성"): 서버 등록이 덜 끝난 응답 재현 —
            // 최신 코드는 그대로 두고 목록을 비우거나 최신 항목만 뺀다(respCode 000).
            bool listEmpty = sc.Is("version-list-empty", MockConstants.ApiVersion);
            bool missingLatest = sc.Is("version-list-missing-latest", MockConstants.ApiVersion);
            var list = versions.Where(v => string.CompareOrdinal(v.VerCode, current) > 0)
                .Where(v => !listEmpty && !(missingLatest && v.VerCode == latest))
                .Select(v => new JsonObj()
                    .S("progVerCode", v.VerCode)
                    .S("progSummary", v.Summary)
                    .S("progDetail", v.Detail)
                    .ToString())
                .ToList();

            string json = new JsonObj()
                .S("respCode", MockConstants.RespOk)
                .S("respMessage", MockConstants.MsgOk)
                .S("latestProgVerCode", latest)
                .S("progTypeName", progTypeName)
                .Raw("updateList", Json.Array(list))
                .ToString();
            return SendJson(ex, 200, json, "respCode=000 latest=" + latest + " 목록 " + list.Count + "건" +
                (listEmpty ? " (version-list-empty)" : missingLatest ? " (version-list-missing-latest)" : ""));
        }

        /// <summary>③ POST /tmstransfer/program/download — 쿼리 {model_code, prog_type_code, prog_ver_code}</summary>
        private string HandleDownload(HttpExchange ex, ScenarioSetting sc)
        {
            // C18' download-accept-strict — 토큰 검사보다 먼저 본다. 실패 응답은 파라미터 누락과 같은 HTTP 200 text/plain
            // 내부 오류 문장(PRD §10 S11 실측 2026-11-09 — 406 Spring 오류 JSON이 아니었다).
            string acceptNote = "";
            if (sc.Is("download-accept-strict", MockConstants.ApiDownload))
            {
                string? accept = ex.Request.Header("Accept");
                if (!AcceptsMultipart(accept))
                    return TextError(ex, "download-accept-strict, Accept=\"" + accept + "\"");
                acceptNote = "Accept 통과(" + (accept == null ? "헤더 없음 = */*" : "\"" + accept + "\"") + ") → ";
            }

            string? tokenFail = CheckToken(ex, sc, MockConstants.ApiDownload);
            if (tokenFail != null) return acceptNote + tokenFail;
            return acceptNote + HandleDownloadAuthorized(ex, sc);
        }

        /// <summary>
        /// C18' — Accept 헤더에 <c>multipart/form-data</c>·<c>multipart/*</c>·<c>*/*</c> 중 하나가 있는가. 쉼표로 미디어 범위를 나누고,
        /// <c>;</c> 뒤 파라미터(q 등)는 무시, 대소문자 무시. 헤더가 없으면 true — RFC 9110 §12.5.1: Accept가 없으면 클라이언트가
        /// 모든 미디어 타입을 받는다는 뜻(= <c>*/*</c>)이다(조정자 확인 2026-11-05).
        /// </summary>
        private static bool AcceptsMultipart(string? accept)
        {
            if (accept == null) return true;
            foreach (string range in accept.Split(','))
            {
                string media = range;
                int semi = media.IndexOf(';');
                if (semi >= 0) media = media.Substring(0, semi);
                media = media.Trim();
                if (string.Equals(media, "multipart/form-data", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(media, "multipart/*", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(media, "*/*", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private string HandleDownloadAuthorized(HttpExchange ex, ScenarioSetting sc)
        {

            var query = ex.Request.QueryParams();
            if (!Has(query, MockConstants.FModelCode) || !Has(query, MockConstants.FProgTypeCode) || !Has(query, MockConstants.FProgVerCode))
                return TextError(ex, "쿼리 필드 누락(model_code/prog_type_code/prog_ver_code)");

            string ver = query[MockConstants.FProgVerCode];

            // 8차 C16·C24 — model_code ≠ P92면 리더기 펌웨어 원본 파일.
            if (ReaderCatalog.IsReaderRequest(query[MockConstants.FModelCode]))
                return HandleReaderDownload(ex, sc, query[MockConstants.FModelCode], query[MockConstants.FProgTypeCode], ver);

            bool known = _state.Versions.Any(v => v.VerCode == ver);
            if (sc.Is("download-320", MockConstants.ApiDownload) || !known)
                return Download320(ex, known ? "download-320" : "표에 없는 버전 " + ver);

            return SendDownloadFile(ex, sc, _state.File, "KFTCTaxCAP_Update_" + ver + ".zip");
        }

        /// <summary>
        /// ③ 리더기 — 미등록 모델·카탈로그에 없는 버전·download-320은 multipart 320(앱과 같은 모양). 정상은 펌웨어 원본 파일 그대로
        /// (.bin, zip 아님 — 계약 C24). size-mismatch·hash-mismatch·stall-download는 앱과 같이 적용된다.
        /// </summary>
        private string HandleReaderDownload(HttpExchange ex, ScenarioSetting sc, string modelCode, string progTypeCode, string ver)
        {
            ReaderModel? model = ReaderCatalog.Find(modelCode, progTypeCode);
            if (model == null)
                return Download320(ex, "미등록 리더기 모델 model_code=" + modelCode + " prog_type_code=" + progTypeCode);
            bool known = model.Versions.Any(v => v.VerCode == ver);
            if (sc.Is("download-320", MockConstants.ApiDownload) || !known)
                return Download320(ex, known ? "download-320" : model.ModelCode + " 카탈로그에 없는 버전 " + ver);

            ReaderCatalog.FileShape shape = sc.Targets.Contains(MockConstants.ApiDownload) ? ReaderCatalog.ShapeOf(sc.Name) : ReaderCatalog.FileShape.Normal;
            return SendDownloadFile(ex, sc, ReaderCatalog.File(model, ver, shape), ReaderCatalog.FileName(model, ver, shape), MockConstants.ContentTypeOctetStream)
                + " — 리더기 펌웨어 " + (shape == ReaderCatalog.FileShape.Normal ? "원본 파일" : "이상 파일 " + shape + " (" + sc.Name + ")");
        }

        /// <summary>③ 320 — 샘플 (1) "펌웨어 다운로드 파일없을때" 두 파트, 경계 33자.</summary>
        private static string Download320(HttpExchange ex, string why)
        {
            string b = Multipart.NewBoundary(33);
            byte[] mp = Multipart.Build(b, new[]
            {
                MultipartPart.Text("respCode", MockConstants.Resp320),
                MultipartPart.Text("respMessage", MockConstants.Msg320),
            });
            ex.Send(200, Multipart.ContentTypeHeader(b), mp);
            return "multipart respCode=320 (" + why + ") " + mp.Length + "바이트";
        }

        /// <summary>③ 정상 multipart(앱·리더기 공통) — size-mismatch·hash-mismatch·stall-download 적용.</summary>
        private string SendDownloadFile(HttpExchange ex, ScenarioSetting sc, UpdateFile file, string fileName, string contentType = MockConstants.ContentTypeZip)
        {
            long fileLength = file.Bytes.Length;
            string hash = file.Sha256;
            string note = "";
            if (sc.Is("size-mismatch", MockConstants.ApiDownload)) { fileLength += 1; note = " fileLength+1"; }
            if (sc.Is("hash-mismatch", MockConstants.ApiDownload)) { hash = Hash.Corrupt(hash); note = " 해시 변조"; }

            // 샘플 (1) 파트 순서: respCode → respMessage → fileAttachment → fileLength → fileDisposition → fileProgHash.
            // 샘플에서 fileAttachment의 filename 속성과 fileDisposition 값이 같다.
            string boundary = Multipart.NewBoundary(32);
            byte[] multipart = Multipart.Build(boundary, new[]
            {
                MultipartPart.Text("respCode", MockConstants.RespOk),
                MultipartPart.Text("respMessage", MockConstants.MsgOk),
                new MultipartPart("fileAttachment", contentType, file.Bytes, fileName),
                MultipartPart.Text("fileLength", fileLength.ToString(CultureInfo.InvariantCulture)),
                MultipartPart.Text("fileDisposition", fileName),
                MultipartPart.Text("fileProgHash", hash),
            });

            string ct = Multipart.ContentTypeHeader(boundary);
            if (sc.Is("stall-download", MockConstants.ApiDownload))
            {
                int d = Scenarios.EffectiveDelay(sc);
                ex.SendStalled(200, ct, multipart, d, _log);
                return "multipart respCode=000 stall " + d + "초 후 나머지 전송 완료 " + multipart.Length + "바이트";
            }
            ex.Send(200, ct, multipart);
            return "multipart respCode=000 " + fileName + " 파일 " + file.Bytes.Length + "바이트" + note + " (응답 " + multipart.Length + "바이트)";
        }

        /// <summary>④ POST /tmstransfer/program/download/confirm — 쿼리 6필드(PRD §3.5)</summary>
        private string HandleConfirm(HttpExchange ex, ScenarioSetting sc)
        {
            string? tokenFail = CheckToken(ex, sc, MockConstants.ApiConfirm);
            if (tokenFail != null) return tokenFail;

            var query = ex.Request.QueryParams();
            string[] required = { MockConstants.FPosUniqueNo, MockConstants.FModelCode, MockConstants.FProgTypeCode,
                                  MockConstants.FProgVerCode, MockConstants.FRegNo, MockConstants.FTermNo };
            if (required.Any(f => !Has(query, f)))
                return TextError(ex, "쿼리 필드 누락(" + string.Join("/", required.Where(f => !Has(query, f))) + ")");

            // C17 — 값과 상관없이 300. -broken은 S12 실측 모양(Content-Type 헤더 없음 + 따옴표 빠진 본문).
            if (sc.Is("confirm-300-broken", MockConstants.ApiConfirm))
            {
                ex.Send(200, null, Encoding.UTF8.GetBytes(MockConstants.BrokenConfirm300Body));
                return "HTTP 200 Content-Type 없음 깨진 JSON respCode=300 (confirm-300-broken)";
            }
            if (sc.Is("confirm-300", MockConstants.ApiConfirm))
                return SendJson(ex, 200, Confirm300Json(), "respCode=300 (confirm-300)");

            // C16' — 서버 검증(PRD §3.5): term_no 16자리 초과 또는 (reg_no, term_no)가 등록 쌍이 아니면 323 터미널 정보 없음
            // (통신 PC 1차 실측 2026-11-09 — 이전 가정 300 잘못된 요청에서 정정).
            // 2026-11-10(D9): 서버 DB term_no VARCHAR2(16) — 제한 10 → 16, 등록 쌍은 실제 쌍 2208201439 / 010000160000GIRO 하나만.
            string regNo = query[MockConstants.FRegNo];
            string termNo = query[MockConstants.FTermNo];
            if (termNo.Length > MockConstants.TermNoMaxLength)
                return SendJson(ex, 200, Confirm323Json(),
                    "respCode=323 (term_no 길이 " + termNo.Length + " > " + MockConstants.TermNoMaxLength + ")");
            if (regNo != MockConstants.RegisteredRegNo || termNo != MockConstants.RegisteredTermNo)
                return SendJson(ex, 200, Confirm323Json(),
                    "respCode=323 (미등록 쌍 reg_no=" + regNo + " term_no=" + termNo + ")");

            // C15 — S13 실측 정상 응답(키 순서 respCode → respMessage → nonce, nonce는 JSON null).
            string ok = new JsonObj()
                .S("respCode", MockConstants.RespOk)
                .S("respMessage", MockConstants.MsgOk)
                .Null("nonce")
                .ToString();
            return SendJson(ex, 200, ok, "respCode=000 완료 보고 " + query[MockConstants.FProgVerCode]);
        }

        /// <summary>C16' — ④ 323 JSON(키 순서 respCode → respMessage → nonce, 실측 2026-11-09).</summary>
        private static string Confirm323Json() => new JsonObj()
            .S("respCode", MockConstants.Resp323)
            .S("respMessage", MockConstants.Msg323)
            .Null("nonce")
            .ToString();

        /// <summary>C17 — ④ 300 정상 JSON(키 순서는 S13 정상 응답과 같게, confirm-300 시나리오).</summary>
        private static string Confirm300Json() => new JsonObj()
            .S("respCode", MockConstants.Resp300)
            .S("respMessage", MockConstants.Msg300)
            .Null("nonce")
            .ToString();

        // ---------------- 공통 ----------------

        /// <summary>②③④ 토큰 검사. 실패면 응답을 보내고 결과 문구를, 통과면 null.</summary>
        private string? CheckToken(HttpExchange ex, ScenarioSetting sc, string api)
        {
            bool forced = sc.Is("token-invalid", api);
            string? token = BearerToken(ex.Request.Header("Authorization"));
            if (!forced && _state.IsTokenValid(token)) return null;

            string why = forced ? "token-invalid" : token == null ? "Authorization 없음/Bearer 아님" : "모르는/만료 토큰";
            // respCode 401은 가상값 — 실서버 토큰 오류 응답코드는 미확인(PRD §3.1.1).
            return SendJson(ex, 401, RespOnly(MockConstants.RespTokenError, MockConstants.MsgTokenError),
                "respCode=" + MockConstants.RespTokenError + " 토큰 오류 (" + why + ")");
        }

        private static string? BearerToken(string? authorization)
        {
            if (authorization == null) return null;
            const string scheme = "Bearer ";
            if (!authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return null;
            string t = authorization.Substring(scheme.Length).Trim();
            return t.Length == 0 ? null : t;
        }

        private static bool Has(Dictionary<string, string> d, string key) => d.TryGetValue(key, out string? v) && !string.IsNullOrEmpty(v);

        /// <summary>"0104" → "1.04"(version-malformed 시나리오).</summary>
        private static string DottedVersion(string code)
        {
            if (!int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return code + ".0";
            return (n / 100).ToString(CultureInfo.InvariantCulture) + "." + (n % 100).ToString("00", CultureInfo.InvariantCulture);
        }

        private static string RespOnly(string code, string message) =>
            new JsonObj().S("respCode", code).S("respMessage", message).ToString();

        private static string SendJson(HttpExchange ex, int status, string json, string outcome)
        {
            ex.SendText(status, MockConstants.ContentTypeJson, json);
            return "HTTP " + status + " JSON " + outcome;
        }

        private static string TextError(HttpExchange ex, string why)
        {
            ex.SendText(200, MockConstants.ContentTypeText, MockConstants.TextInternalError);
            return "HTTP 200 text/plain 내부 오류 (" + why + ")";
        }

        /// <summary>경로·메서드 오류 — Spring Boot 기본 오류 JSON 모양(respCode 없음 → 클라이언트는 응답 형식 오류로 봐야 한다).</summary>
        private static string SpringError(HttpExchange ex, int status, string error)
        {
            string json = new JsonObj()
                .S("timestamp", DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture))
                .N("status", status)
                .S("error", error)
                .S("path", ex.Request.Path)
                .ToString();
            ex.SendText(status, MockConstants.ContentTypeJson, json);
            return "HTTP " + status + " " + error + " (respCode 없음)";
        }

        // =====================================================================
        //  제어 주소
        // =====================================================================

        private void HandleControl(HttpExchange ex)
        {
            var req = ex.Request;
            switch (req.Path)
            {
                case "/__mock/ping":
                    ex.SendText(200, MockConstants.ContentTypeText, "ok");
                    return;

                case "/__mock/scenario":
                {
                    var q = req.QueryParams();
                    if (q.TryGetValue("name", out string? name) && !string.IsNullOrEmpty(name))
                    {
                        int? n = null, delay = null;
                        if (q.TryGetValue("n", out string? ns) && ns.Length > 0)
                        {
                            if (!int.TryParse(ns, NumberStyles.None, CultureInfo.InvariantCulture, out int nv)) { CtlError(ex, "n 형식 오류: " + ns); return; }
                            n = nv;
                        }
                        if (q.TryGetValue("delay", out string? ds) && ds.Length > 0)
                        {
                            if (!int.TryParse(ds, NumberStyles.None, CultureInfo.InvariantCulture, out int dv)) { CtlError(ex, "delay 형식 오류: " + ds); return; }
                            delay = dv;
                        }
                        q.TryGetValue("api", out string? apiParam);
                        var s = Scenarios.Create(name, n, delay, apiParam, out string? err);
                        if (err != null) { CtlError(ex, err); return; }
                        _state.SetScenario(s);
                        _log("시나리오 변경(제어 주소): " + s.Name + " 대상=" + string.Join(",", s.Targets) +
                             (s.N > 0 ? " n=" + s.N : "") + (Scenarios.EffectiveDelay(s) > 0 ? " delay=" + Scenarios.EffectiveDelay(s) + "초" : ""));
                    }
                    ex.SendText(200, MockConstants.ContentTypeJson, _state.Scenario.ToJson());
                    return;
                }

                case "/__mock/requests":
                    ex.SendText(200, MockConstants.ContentTypeJson, _state.RequestsJson());
                    return;

                case "/__mock/reset":
                    _state.Reset();
                    _log("제어 주소: 요청 기록 지움, 시나리오 normal");
                    ex.SendText(200, MockConstants.ContentTypeJson, new JsonObj().B("ok", true).ToString());
                    return;

                case "/__mock/expire-tokens":
                {
                    int count = _state.ExpireTokens();
                    _log("제어 주소: 발급 토큰 " + count + "개 만료 처리");
                    ex.SendText(200, MockConstants.ContentTypeJson, new JsonObj().B("ok", true).N("expired", count).ToString());
                    return;
                }

                case "/__mock/reader-file":
                {
                    // 하네스용: ?model=SDR&ver=1008[&shape=Normal|Empty|TooLarge|Zip] → ③에 실을 파일의 이름·길이·SHA-256(바이트 비교 근거).
                    var q = req.QueryParams();
                    q.TryGetValue("model", out string? mc);
                    q.TryGetValue("ver", out string? rv);
                    ReaderModel? rm = ReaderCatalog.Find(mc ?? "", ReaderCatalog.ReaderProgTypeCode);
                    if (rm == null || !rm.Versions.Any(v => v.VerCode == rv)) { CtlError(ex, "카탈로그에 없는 model/ver: " + mc + "/" + rv); return; }
                    ReaderCatalog.FileShape shape = ReaderCatalog.FileShape.Normal;
                    if (q.TryGetValue("shape", out string? shs) && shs.Length > 0 && !Enum.TryParse(shs, false, out shape)) { CtlError(ex, "shape 형식 오류: " + shs); return; }
                    UpdateFile f = ReaderCatalog.File(rm, rv!, shape);
                    ex.SendText(200, MockConstants.ContentTypeJson,
                        new JsonObj().S("fileName", ReaderCatalog.FileName(rm, rv!, shape)).N("length", f.Bytes.Length).S("sha256", f.Sha256).ToString());
                    return;
                }

                case "/__mock/info":
                    ex.SendText(200, MockConstants.ContentTypeJson, InfoJson());
                    return;

                case "/__mock/versions":
                {
                    // Phase 48 하네스(--update-ui-test)용: ?set=0100,0102,…(쉼표, 4자리 숫자 — 기본 표에 없는 버전은 생성 문구) /
                    // ?restore=1(제어 주소로 처음 바꾸기 전 표로) / 인자 없음(지금 표). 응답은 지금 표 JSON.
                    var q = req.QueryParams();
                    List<VersionEntry> now;
                    if (q.TryGetValue("restore", out string? rs) && rs == "1")
                    {
                        now = _state.RestoreVersionsBeforeControl(out bool restored);
                        _log("제어 주소: 버전 표 " + (restored ? "원래 표로 되돌림" : "되돌릴 것 없음(그대로)"));
                    }
                    else if (q.TryGetValue("set", out string? set))
                    {
                        var codes = (set ?? "").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
                        string? bad = codes.FirstOrDefault(c => !VersionEntry.IsValidCode(c));
                        if (codes.Count == 0 || bad != null) { CtlError(ex, "set 형식 오류(4자리 숫자, 쉼표 구분): " + set); return; }
                        now = _state.SetVersionsFromControl(codes);
                        _log("제어 주소: 버전 표 " + string.Join(", ", now.Select(v => v.VerCode)));
                    }
                    else
                    {
                        now = _state.Versions;
                    }
                    ex.SendText(200, MockConstants.ContentTypeJson, new JsonObj().B("ok", true)
                        .Raw("versions", Json.Array(now.Select(v => Json.Quote(v.VerCode))))
                        .S("latestProgVerCode", now.Count > 0 ? now[now.Count - 1].VerCode : null).ToString());
                    return;
                }

                case "/__mock/file":
                {
                    // GET: 지금 ③ 파일 바이트. POST: 본문 바이트로 ③ 파일 바꾸기(하네스 --update-test mock), 본문이 비었거나
                    // ?default=1이면 기본 테스트 zip, ?restore=1이면 제어 주소로 처음 바꾸기 전 파일로 되돌림(가짜 서버가 기억 —
                    // 요청 본문 상한(16MB)보다 큰 --file도 되돌릴 수 있게). 응답은 지금 파일 정보 JSON.
                    if (!string.Equals(req.Method, "POST", StringComparison.Ordinal))
                    {
                        ex.Send(200, MockConstants.ContentTypeZip, _state.File.Bytes);
                        return;
                    }
                    var q = req.QueryParams();
                    UpdateFile f;
                    string what;
                    if (q.TryGetValue("restore", out string? rv) && rv == "1")
                    {
                        f = _state.RestoreBeforeControlUpload(out bool restored);
                        what = restored ? "업로드 전 원래 파일로 되돌림" : "되돌릴 것 없음(그대로)";
                    }
                    else
                    {
                        _state.RememberBeforeControlUpload();
                        bool toDefault = req.Body.Length == 0 || (q.TryGetValue("default", out string? dv) && dv == "1");
                        f = toDefault
                            ? _state.UseDefaultFile()
                            : _state.LoadBytes(req.Body, "(제어 주소 업로드 " + req.Body.Length + "바이트)");
                        what = toDefault ? "기본 테스트 zip으로 바꿈" : "업로드로 바꿈";
                    }
                    _log("제어 주소: 업데이트 파일 " + what + " — " + f.Bytes.Length + "바이트, SHA-256 " + f.Sha256);
                    ex.SendText(200, MockConstants.ContentTypeJson, new JsonObj().B("ok", true).B("fileIsDefault", f.IsDefault)
                        .N("fileLength", f.Bytes.Length).S("fileSha256", f.Sha256).ToString());
                    return;
                }

                default:
                    CtlError(ex, "알 수 없는 제어 주소: " + req.Path, 404);
                    return;
            }
        }

        private string InfoJson()
        {
            UpdateFile f = _state.File;
            var versions = _state.Versions;
            return new JsonObj()
                .S("server", "KFTCTaxCAP RTMS 가짜 서버(테스트 도구)")
                .N("port", _server.Port)
                .Raw("scenario", _state.Scenario.ToJson())
                .S("fileSource", f.Source)
                .B("fileIsDefault", f.IsDefault)
                .N("fileLength", f.Bytes.Length)
                .S("fileSha256", f.Sha256)
                .Raw("versions", Json.Array(versions.Select(v => Json.Quote(v.VerCode))))
                .S("latestProgVerCode", versions.Count > 0 ? versions[versions.Count - 1].VerCode : null)
                .S("tokenErrorRespCode", MockConstants.RespTokenError)
                .N("requestCount", _state.RequestCount)
                .Raw("scenarios", Json.Array(Scenarios.Names.Select(Json.Quote)))
                .Raw("readerModels", Json.Array(ReaderCatalog.Models.Select(m => new JsonObj()
                    .S("modelCode", m.ModelCode)
                    .S("modelName", m.ModelName)
                    .Raw("versions", Json.Array(m.Versions.Select(v => Json.Quote(v.VerCode))))
                    .S("latestProgVerCode", m.Latest)
                    .ToString())))
                .ToString();
        }

        private static void CtlError(HttpExchange ex, string message, int status = 400) =>
            ex.SendText(status, MockConstants.ContentTypeJson, new JsonObj().B("ok", false).S("error", message).ToString());
    }
}
