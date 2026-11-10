using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Update;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 46 P46-4 진단 하네스 <c>--rtms-test mock [포트]</c>(docs/app_update/development_plan.md P46-4) — 가짜 서버
/// (<c>KFTCTaxCAP.RtmsMock</c>)를 상대로 운영 통신 코드(<see cref="RtmsClient"/>·<see cref="DownloadVerifier"/>·<see cref="UpdateIdentity"/>)를
/// 그대로 써서 PRD §3·§7의 응답 모양 전부를 시나리오 13개로 확인한다(하네스용 가짜 클래스로 바꿔 끼우지 않는다 — PRD §8).
///
/// <para><b>기대값은 PRD에서 가져온다</b> — 클라이언트 구현이 지금 돌려주는 값을 보고 맞추지 않는다. 시나리오마다
/// "기대 / 실제 / 근거 PRD 절"을 한 줄씩 남긴다. 가짜 서버 제어(시나리오 변경·요청 기록 조회)는 <see cref="RtmsClient"/>를 거치지 않는
/// 별도 HTTP 호출로 한다.</para>
///
/// <para><b>실행 방법</b></para>
/// <list type="number">
/// <item>가짜 서버를 먼저 띄운다:
///   <c>src\KFTCTaxCAP.RtmsMock\bin\Debug\net48\KFTCTaxCAP.RtmsMock.exe --port 18080 --start</c>
///   (<c>--file &lt;zip&gt;</c>을 주지 않으면 고정 기본 zip을 쓴다).</item>
/// <item>앱을 <c>KFTCTaxCAP.exe --rtms-test mock [포트]</c>로 실행한다(포트 생략 시 18080). 결과는 오늘 로그 파일
///   (<c>C:\KFTC_PosAgent\KFTCTaxLog\KFTCTaxCAP&lt;yyMMdd&gt;.log</c>)의 <c>[rtms-test mock]</c> 줄과 종합 한 줄.</item>
/// <item>관리자 권한 없이 확인하려면 32비트 PowerShell에서 리플렉션으로 <see cref="RunAll(int)"/>을 직접 부른다
///   (<c>[Reflection.Assembly]::LoadFrom(...KFTCTaxCAP.exe)</c> → <c>KFTCTaxCAP.Services.Diagnostics.RtmsMockTestScenarios</c>의
///   NonPublic Static <c>RunAll</c>).</item>
/// </list>
/// 시나리오 9(지연 20초 → 15초 시간 초과)·10(③ 멈춤 → 무진행 30초)이 있어 전체는 1분 남짓 걸린다.
///
/// <para><b>Phase 50 P50-3 추가(#14~#19)</b>: 실서버 실측에 맞춘 가짜 서버 계약 C15~C18(④ 정상 <c>nonce</c>·등록 쌍 검사·<c>confirm-300</c>·
/// <c>confirm-300-broken</c>·<c>download-accept-strict</c>), 판별기 2-1(C19), ③④ 본문 없는 POST 요청 원문, 원본 덤프(C20). 응답 원문 대조는
/// RtmsClient를 거치지 않는 직접 요청으로 하고, 기대 문자열은 계약 표에서 그대로 가져온다.</para>
///
/// <para><b>검증 범위</b>: 이 하네스는 <see cref="RtmsClient"/> API 하나하나를 부르므로 "클라이언트가 같은 요청을 다시 보내지
/// 않음"(서버 요청 개수)까지만 확인한다. 업무 흐름 수준의 "<c>000</c>이 아니면 다음 단계로 가지 않음"(예: ① 거절 뒤 ②를 부르지
/// 않음)은 흐름 코드가 생기는 Phase 47·48 하네스에서 검증한다.</para>
/// </summary>
internal static class RtmsMockTestScenarios
{
    private const string Prefix = "[rtms-test mock]";

    /// <summary>④ 요청에 쓰는 시험용 키오스크 고유번호 — 실제 레지스트리는 읽지 않는다(12자리 → 앞 10자리 + 12번째 자리 규칙 확인용).</summary>
    private const string TestKioskId = "123456789012";

    /// <summary>②에 보내는 "현재 버전" — 가짜 서버 기본 버전 표(0102·0103·0104)가 전부 이보다 높다.</summary>
    private const string CurrentVerCode = "0101";

    private const string TextErrorPhrase = "요청하신 작업을";
    private const string Version320Message = "프로그램 버전 정보 없음";

    private static readonly JavaScriptSerializer Json = new() { MaxJsonLength = 16 * 1024 * 1024 };

    /// <summary>가짜 서버 제어 전용 — <see cref="RtmsClient"/>의 정적 HttpClient와 분리한다.</summary>
    private static readonly HttpClient ControlHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    private static int _passed;
    private static int _failed;
    private static string _baseUrl = string.Empty;

    /// <summary>①에서 받은 토큰 원문 전부(시나리오 13 — 로그에 원문이 없는지 검색할 대상). 로그에는 절대 원문으로 쓰지 않는다.</summary>
    private static readonly HashSet<string> IssuedTokens = new(StringComparer.Ordinal);

    internal static bool RunAll() => RunAll(18080);

    internal static bool RunAll(int port)
    {
        _passed = 0;
        _failed = 0;
        IssuedTokens.Clear();
        _baseUrl = $"http://127.0.0.1:{port}";

        // 시나리오 13용: 이번 실행이 시작될 때의 로그 파일 위치(이후 덧붙은 부분만 검색한다).
        DateTime logStartDate = DateTime.Now.Date;
        string logStartPath = Path.Combine(LogPaths.LogDirectory, LogPaths.BuildFileName(logStartDate));
        long logStartOffset = SafeFileLength(logStartPath);

        FileLogger.Info($"{Prefix} 시작 — 가짜 서버 {_baseUrl}");

        if (!Ping())
        {
            FileLogger.Error(LogCategory.App,
                $"{Prefix} ★ 가짜 서버 {_baseUrl}에 연결할 수 없습니다. 가짜 서버를 먼저 실행하세요(실행 방법: " +
                $@"src\KFTCTaxCAP.RtmsMock\bin\Debug\net48\KFTCTaxCAP.RtmsMock.exe --port {port} --start — " +
                "그다음 --rtms-test mock 다시 실행)");
            FileLogger.Info($"{Prefix} [전체] 완료 — 종합=실패(가짜 서버 없음)");
            return false;
        }

        Dictionary<string, object> info = GetInfo();
        long mockFileLength = ToLong(info, "fileLength");
        string mockFileSha256 = (GetString(info, "fileSha256") ?? string.Empty).ToLowerInvariant();
        string tokenErrorCode = GetString(info, "tokenErrorRespCode") ?? string.Empty;
        FileLogger.Info($"{Prefix} 가짜 서버 정보 — 파일 {mockFileLength}바이트, SHA-256 {mockFileSha256}, " +
                        $"버전 표 {string.Join(",", GetList(info, "versions").Select(o => o?.ToString()))}, 토큰 오류 응답코드(가상) {tokenErrorCode}");

        var results = new List<(string name, bool ok, long ms)>();
        void Run(string name, Action body)
        {
            int before = _failed;
            var sw = Stopwatch.StartNew();
            try
            {
                body();
            }
            catch (Exception ex)
            {
                // 클라이언트는 네트워크·시간 초과를 결과로 돌려줘야 한다(PRD §7) — 예외가 여기까지 오면 실패.
                Fail(name, "예외 없이 결과 반환", $"예외 {ex.GetType().Name}: {ex.Message}", "§7");
            }
            sw.Stop();
            bool ok = _failed == before;
            results.Add((name, ok, sw.ElapsedMilliseconds));
            FileLogger.Info($"{Prefix} [{name}] 시나리오 {(ok ? "통과" : "실패")} — 경과 {sw.ElapsedMilliseconds}ms");
        }

        Run("#1 normal", () => Scenario1Normal(mockFileLength, mockFileSha256));
        Run("#2 token-900", Scenario2Token900);
        Run("#3 token-text-error", Scenario3TokenTextError);
        Run("#4 token-invalid", () => Scenario4TokenInvalid(tokenErrorCode));
        Run("#5 version-malformed", Scenario5VersionMalformed);
        Run("#6 download-320", Scenario6Download320);
        Run("#7 size-mismatch / hash-mismatch", () => Scenario7Mismatch(mockFileLength, mockFileSha256));
        Run("#8 html-500 / empty-502", Scenario8HtmlEmpty);
        Run("#9 delay(20초)", Scenario9Delay);
        Run("#10 stall-download", Scenario10StallDownload);
        Run("#11 reset", Scenario11Reset);
        Run("#12 연결 거부", Scenario12Refused);

        // Phase 50 P50-3 — 실서버 실측(S13·S14·S11)에 맞춘 가짜 서버 동작(계약 C15~C18)·판별기 2-1(C19)·원본 덤프(C20).
        Run("#14 ④ 정상·등록 쌍 검사", () => Scenario14ConfirmChecks(tokenErrorCode));
        Run("#15 confirm-300", Scenario15Confirm300);
        Run("#16 confirm-300-broken", () => Scenario16Confirm300Broken(tokenErrorCode));
        Run("#17 download-accept-strict", Scenario17AcceptStrict);
        Run("#18 ③④ 요청 원문", Scenario18BodylessPost);
        Run("#19 원본 덤프", () => Scenario19Dump(mockFileSha256));

        // 다음 사람이 가짜 서버를 바로 쓸 수 있게 정상 상태로 돌려 둔다.
        TryControl("/__mock/reset");

        Run("#13 토큰 원문 로그", () => Scenario13TokenLog(logStartDate, logStartPath, logStartOffset));

        bool allPassed = _failed == 0;
        FileLogger.Info(
            $"{Prefix} [Phase46 P46-4 + Phase50 P50-3] 완료 — " +
            string.Join(", ", results.Select(r => $"{r.name.Split(' ')[0]}={(r.ok ? "통과" : "실패")}({r.ms}ms)")) +
            $" | 시나리오 {results.Count}개(통과 {results.Count(r => r.ok)}, 실패 {results.Count(r => !r.ok)}), " +
            $"검사 {_passed + _failed}건(통과 {_passed}, 실패 {_failed}), 종합={(allPassed ? "통과" : "실패")}");
        return allPassed;
    }

    // ------------------------------------------------------------------
    // 시나리오
    // ------------------------------------------------------------------

    /// <summary>#1 normal — ① → ② → ③ → 검증 → ④ 전부 Success + 요청 형식 대조(PRD §3.1~§3.5).</summary>
    private static void Scenario1Normal(long mockFileLength, string mockFileSha256)
    {
        const string n = "#1 normal";
        Prepare("normal");
        var client = new RtmsClient(_baseUrl);

        RtmsResult<TokenResponse> token = client.IssueTokenAsync().GetAwaiter().GetResult();
        Expect(n, "① 결과", token.Outcome.IsSuccess && token.Value is not null && token.Value.Token.Length > 0,
            "Success + token", Describe(token.Outcome), "§3.2");
        if (token.Value is null)
            return;
        string tk = token.Value.Token;
        IssuedTokens.Add(tk);
        Expect(n, "① expireDatetime 형식", IsDigits(token.Value.ExpireDatetime, 14),
            "yyyyMMddHHmmss 14자리", token.Value.ExpireDatetime ?? "null", "§3.2");

        RtmsResult<VersionResponse> version = client.GetVersionAsync(tk, CurrentVerCode).GetAwaiter().GetResult();
        Expect(n, "② 결과", version.Outcome.IsSuccess && version.Value is not null, "Success", Describe(version.Outcome), "§3.3");
        if (version.Value is VersionResponse v)
        {
            string newest = string.Join(",", v.GetUpdatesNewestFirst().Select(u => u.VerCode));
            Expect(n, "② 목록 개수", v.Updates.Count == 3, "3개", $"{v.Updates.Count}개", "§3.3");
            Expect(n, "② 내림차순 정렬", newest == "0104,0103,0102", "0104,0103,0102", newest, "§3.3(정렬은 앱에서 다시)");
            Expect(n, "② 최신 버전", v.LatestVerCode == "0104" && v.LatestVersion.ToDisplay() == "1.0.4",
                "0104(1.0.4)", $"{v.LatestVerCode}({v.LatestVersion.ToDisplay()})", "§2·§3.3");
            Expect(n, "② progDetail 여러 줄", v.Updates.All(u => u.DetailLines.Count >= 2),
                "항목마다 \\r\\n 구분 2줄 이상", string.Join(",", v.Updates.Select(u => $"{u.VerCode}:{u.DetailLines.Count}줄")), "§3.3");
        }

        var progress = new RecordingProgress();
        RtmsResult<DownloadParts> download = client.DownloadAsync(tk, "0104", progress).GetAwaiter().GetResult();
        Expect(n, "③ 결과", download.Outcome.IsSuccess && download.Value is not null, "Success", Describe(download.Outcome), "§3.4");
        if (download.Value is DownloadParts parts)
        {
            DownloadVerification verify = DownloadVerifier.Verify(parts);
            Expect(n, "③ 검증(크기·해시)", verify.IsValid, "통과", verify.ToString(), "§3.4 검증");
            Expect(n, "③ 크기 = 가짜 서버 파일", parts.File.Count == mockFileLength,
                $"{mockFileLength}바이트", $"{parts.File.Count}바이트", "§3.4");
            Expect(n, "③ SHA-256 = 가짜 서버 파일 해시", string.Equals(verify.ActualHash, mockFileSha256, StringComparison.OrdinalIgnoreCase),
                mockFileSha256, verify.ActualHash, "§3.4(소문자 hex 64자)");
            Expect(n, "③ 파일명", parts.FileName == "KFTCTaxCAP_Update_0104.zip",
                "KFTCTaxCAP_Update_0104.zip(fileDisposition)", parts.FileName ?? "null", "§3.4·§4.1");
            Expect(n, "③ 진행률 보고", progress.Calls > 0 && progress.MaxReceived > 0,
                "1회 이상, 받은 바이트 > 0", $"{progress.Calls}회, 최대 {progress.MaxReceived}/{progress.LastTotal?.ToString() ?? "?"}", "development_plan P46-2(진행률)");
        }

        ConfirmRequest? confirm = UpdateIdentity.CreateConfirmRequest(TestKioskId, "0104");
        Expect(n, "④ 요청 생성", confirm is not null, "ConfirmRequest", confirm is null ? "null" : "생성", "§3.5");
        if (confirm is not null)
        {
            RtmsOutcome confirmOutcome = client.ConfirmAsync(tk, confirm).GetAwaiter().GetResult();
            Expect(n, "④ 결과", confirmOutcome.IsSuccess, "Success(000)", Describe(confirmOutcome), "§3.5");
        }

        // ---- 요청 기록 대조 ----
        List<RecordedRequest> requests = GetRequests();
        Expect(n, "요청 기록 개수", requests.Count == 4, "4건(①②③④, 재시도 없음)", $"{requests.Count}건 {Summarize(requests)}", "§3.1.1");
        if (requests.Count != 4)
            return;

        string bearer = "Bearer " + tk;
        string[] apiNames = { "①", "②", "③", "④" };
        for (int i = 0; i < 4; i++)
        {
            RecordedRequest r = requests[i];
            string wantAccept = i == 2 ? "multipart/form-data, application/json" : "application/json";   // ③만 다름(§10 S11 실측 2026-11-09)
            Expect(n, $"{apiNames[i]} Accept", r.Header("Accept") == wantAccept, wantAccept, r.Header("Accept") ?? "없음", "§3.1·§10 S11");
            Expect(n, $"{apiNames[i]} User-Agent", r.Header("User-Agent") == "TMSTRANSFER", "TMSTRANSFER", r.Header("User-Agent") ?? "없음", "§3.1");
            if (i > 0)
            {
                string? auth = r.Header("Authorization");
                Expect(n, $"{apiNames[i]} Authorization = Bearer ① 토큰", auth == bearer,
                    $"Bearer {RtmsLogText.MaskToken(tk)}", auth is null ? "없음" : MaskAuth(auth), "§3.1");
            }
        }

        RecordedRequest r1 = requests[0];
        Dictionary<string, string> q1 = ParseQuery(r1.Query);
        Expect(n, "① 메서드·경로", r1.Method == "GET" && r1.Path == "/token/tmstransfer", "GET /token/tmstransfer", $"{r1.Method} {r1.Path}", "§3.2");
        Expect(n, "① 쿼리 이름(스네이크)·값", SameKeys(q1, "terminal_product_number", "terminal_id")
                && q1["terminal_product_number"] == "010000160000GIRO" && q1["terminal_id"] == "010000160000GIRO",
            "terminal_product_number=010000160000GIRO&terminal_id=010000160000GIRO", r1.Query, "§3.2");

        RecordedRequest r2 = requests[1];
        Dictionary<string, string> q2 = ParseQuery(r2.Query);
        Expect(n, "② 메서드·경로", r2.Method == "GET" && r2.Path == "/tmstransfer/program/version",
            "GET /tmstransfer/program/version", $"{r2.Method} {r2.Path}", "§3.3");
        Expect(n, "② 쿼리 이름·값", SameKeys(q2, "model_code", "prog_type_code", "prog_ver_code")
                && q2["model_code"] == "P92" && q2["prog_type_code"] == "1100" && q2["prog_ver_code"] == CurrentVerCode,
            $"model_code=P92&prog_type_code=1100&prog_ver_code={CurrentVerCode}", r2.Query, "§3.1·§3.3");

        RecordedRequest r3 = requests[2];
        Dictionary<string, string> q3 = ParseQuery(r3.Query);
        Expect(n, "③ 메서드·경로", r3.Method == "POST" && r3.Path == "/tmstransfer/program/download",
            "POST /tmstransfer/program/download", $"{r3.Method} {r3.Path}", "§3.4");
        Expect(n, "③ 본문 없음(쿼리로 전달)", string.IsNullOrEmpty(r3.Body), "본문 없음", r3.Body.Length + "바이트", "§3.4");
        Expect(n, "③ 쿼리 이름·값", SameKeys(q3, "model_code", "prog_type_code", "prog_ver_code")
                && q3["model_code"] == "P92" && q3["prog_type_code"] == "1100" && q3["prog_ver_code"] == "0104",
            "model_code=P92&prog_type_code=1100&prog_ver_code=0104(받을 버전)", r3.Query, "§3.4");

        RecordedRequest r4 = requests[3];
        Dictionary<string, string> q4 = ParseQuery(r4.Query);
        Expect(n, "④ 메서드·경로", r4.Method == "POST" && r4.Path == "/tmstransfer/program/download/confirm",
            "POST /tmstransfer/program/download/confirm", $"{r4.Method} {r4.Path}", "§3.5");
        Expect(n, "④ 본문 없음(쿼리로 전달)", string.IsNullOrEmpty(r4.Body), "본문 없음", r4.Body.Length + "바이트", "§3.5");
        Expect(n, "④ 쿼리 이름(term_unique_no 철자)",
            SameKeys(q4, "term_unique_no", "model_code", "prog_type_code", "prog_ver_code", "reg_no", "term_no"),
            "term_unique_no·model_code·prog_type_code·prog_ver_code·reg_no·term_no 6개", r4.Query, "§3.5");
        string? pos = q4.TryGetValue("term_unique_no", out string? posValue) ? posValue : null;
        Expect(n, "④ term_unique_no 앞 10자리 + 12번째 자리", pos == "12345678902" && pos.Length == 11,
            $"12345678902(11자, '{TestKioskId}'의 앞 10자리 + 12번째 자리)", $"{pos ?? "null"}({pos?.Length ?? 0}자)", "§3.5");
        Expect(n, "④ 고정값·버전",
            QueryValue(q4, "model_code") == "P92" && QueryValue(q4, "prog_type_code") == "1100" && QueryValue(q4, "prog_ver_code") == "0104"
            && QueryValue(q4, "reg_no") == "2208201439" && QueryValue(q4, "term_no") == "010000160000GIRO",
            "P92·1100·0104·2208201439·010000160000GIRO(실제 쌍 — §10 S6)", r4.Query, "§3.5·§10 S6");
    }

    /// <summary>#2 token-900 — ① Rejected 900 + 클라이언트가 ①을 다시 보내지 않음(서버 요청 1건). PRD §3.2 응답코드, §3.1.1.
    /// 하네스는 ②를 부르지 않으므로 "② 이후로 가지 않음"은 여기서 검증되지 않는다(클래스 주석 참고).</summary>
    private static void Scenario2Token900()
    {
        const string n = "#2 token-900";
        Prepare("token-900");
        RtmsResult<TokenResponse> token = new RtmsClient(_baseUrl).IssueTokenAsync().GetAwaiter().GetResult();
        Expect(n, "① 결과", token.Outcome.Kind == RtmsOutcomeKind.Rejected && token.Outcome.RespCode == "900" && token.Value is null,
            "Rejected 900, 토큰 없음", Describe(token.Outcome), "§3.2·§3.1.1");
        ExpectRequestCount(n, 1, "§3.1.1", expectedText: "클라이언트 재시도 없음(서버 요청 1건)");
    }

    /// <summary>#3 token-text-error — HTTP 200 text/plain → 응답 형식 오류(Malformed), 원문 앞부분 남김. PRD §3.1·§3.1.1-3.</summary>
    private static void Scenario3TokenTextError()
    {
        const string n = "#3 token-text-error";
        Prepare("token-text-error");
        RtmsResult<TokenResponse> token = new RtmsClient(_baseUrl).IssueTokenAsync().GetAwaiter().GetResult();
        RtmsOutcome o = token.Outcome;
        string text = string.Join(" | ", new[] { o.RespMessage, o.Detail, o.BodyPreview }.Where(s => !string.IsNullOrEmpty(s)));
        Expect(n, "① 결과", o.Kind == RtmsOutcomeKind.Malformed, "Malformed", Describe(o), "§3.1.1-3");
        Expect(n, "① 메시지에 원문 앞부분", text.Contains(TextErrorPhrase), $"'{TextErrorPhrase}' 포함", Clip(text) ?? "", "§3.1.1-3");
        ExpectRequestCount(n, 1, "§3.1.1");
    }

    /// <summary>#4 token-invalid — ①은 정상, ②/③/④가 토큰 오류 JSON → Rejected(가상 코드). ③도 JSON으로 판정. PRD §3.1.1 표·2.</summary>
    private static void Scenario4TokenInvalid(string tokenErrorCode)
    {
        const string n = "#4 token-invalid";
        foreach (string api in new[] { "②", "③", "④" })
        {
            Prepare("token-invalid");
            var client = new RtmsClient(_baseUrl);
            RtmsResult<TokenResponse> token = client.IssueTokenAsync().GetAwaiter().GetResult();
            Expect(n, $"{api} 앞 ① 결과", token.Outcome.IsSuccess && token.Value is not null, "Success(① 영향 없음)", Describe(token.Outcome), "§3.2");
            if (token.Value is null)
                continue;
            IssuedTokens.Add(token.Value.Token);

            RtmsOutcome o;
            switch (api)
            {
                case "②":
                    o = client.GetVersionAsync(token.Value.Token, CurrentVerCode).GetAwaiter().GetResult().Outcome;
                    break;
                case "③":
                    o = client.DownloadAsync(token.Value.Token, "0104", null).GetAwaiter().GetResult().Outcome;
                    break;
                default:
                    o = client.ConfirmAsync(token.Value.Token, UpdateIdentity.CreateConfirmRequest(TestKioskId, "0104")!).GetAwaiter().GetResult();
                    break;
            }
            Expect(n, $"{api} 결과", o.Kind == RtmsOutcomeKind.Rejected && o.RespCode == tokenErrorCode,
                $"Rejected {tokenErrorCode}(토큰 오류 JSON의 respCode — 가상값)", Describe(o), "§3.1.1 표(토큰 오류 = JSON)");
            if (api == "③")
                Expect(n, "③ JSON으로 판정", (o.ContentType ?? "").IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Content-Type application/json에서 respCode", o.ContentType ?? "null", "§3.1.1-2(③도 토큰 오류는 JSON)");
            ExpectRequestCount(n, 2, "§3.1.1", api, $"클라이언트 재시도 없음(서버 요청 2건 = ① + {api})");
        }
    }

    /// <summary>#5 version-malformed — ② latestProgVerCode "1.04"(4자리 숫자 아님) → 응답 전체 형식 오류. PRD §2·§7.</summary>
    private static void Scenario5VersionMalformed()
    {
        const string n = "#5 version-malformed";
        Prepare("version-malformed");
        var client = new RtmsClient(_baseUrl);
        string? tk = IssueOrFail(n, client);
        if (tk is null)
            return;
        RtmsResult<VersionResponse> version = client.GetVersionAsync(tk, CurrentVerCode).GetAwaiter().GetResult();
        Expect(n, "② 결과", version.Outcome.Kind == RtmsOutcomeKind.Malformed && version.Value is null,
            "Malformed(버전 코드가 숫자 4자리 아님)", Describe(version.Outcome), "§2·§7");
        ExpectRequestCount(n, 2, "§3.1.1");
    }

    /// <summary>#6 download-320 — ③ 오류 multipart → Rejected 320 "프로그램 버전 정보 없음". PRD §3.4.</summary>
    private static void Scenario6Download320()
    {
        const string n = "#6 download-320";
        Prepare("download-320");
        var client = new RtmsClient(_baseUrl);
        string? tk = IssueOrFail(n, client);
        if (tk is null)
            return;
        RtmsResult<DownloadParts> d = client.DownloadAsync(tk, "0104", null).GetAwaiter().GetResult();
        Expect(n, "③ 결과", d.Outcome.Kind == RtmsOutcomeKind.Rejected && d.Outcome.RespCode == "320"
                && d.Outcome.RespMessage == Version320Message && d.Value is null,
            $"Rejected 320 '{Version320Message}', 파일 없음", Describe(d.Outcome), "§3.4(오류 응답도 multipart)");
        ExpectRequestCount(n, 2, "§3.1.1");
    }

    /// <summary>#7 size-mismatch / hash-mismatch — ③ Success, 검증 실패 + 기대값·실제값. PRD §3.4 검증·§7.</summary>
    private static void Scenario7Mismatch(long mockFileLength, string mockFileSha256)
    {
        const string n = "#7 size/hash-mismatch";
        foreach (string scenario in new[] { "size-mismatch", "hash-mismatch" })
        {
            Prepare(scenario);
            var client = new RtmsClient(_baseUrl);
            string? tk = IssueOrFail(n, client);
            if (tk is null)
                continue;
            RtmsResult<DownloadParts> d = client.DownloadAsync(tk, "0104", null).GetAwaiter().GetResult();
            Expect(n, $"{scenario} ③ 결과", d.Outcome.IsSuccess && d.Value is not null, "Success(respCode 000)", Describe(d.Outcome), "§3.4");
            if (d.Value is null)
                continue;
            DownloadVerification v = DownloadVerifier.Verify(d.Value);
            FileLogger.Info($"{Prefix} [{n}] {scenario} 검증 결과 — {v}");
            if (scenario == "size-mismatch")
            {
                string expectedDeclared = (mockFileLength + 1).ToString(CultureInfo.InvariantCulture);
                Expect(n, "size-mismatch 검증", !v.IsValid && v.ExpectedLength == expectedDeclared && v.ActualLength == mockFileLength,
                    $"실패, 기대 fileLength={expectedDeclared} / 실제 {mockFileLength}바이트",
                    $"{(v.IsValid ? "통과" : "실패")}, 기대 {v.ExpectedLength} / 실제 {v.ActualLength} — {v.Failure}", "§3.4 검증·§7");
            }
            else
            {
                Expect(n, "hash-mismatch 검증",
                    !v.IsValid && string.Equals(v.ActualHash, mockFileSha256, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(v.ExpectedHash, mockFileSha256, StringComparison.OrdinalIgnoreCase),
                    $"실패, 실제 해시 = {mockFileSha256}, 기대(fileProgHash) ≠ 실제",
                    $"{(v.IsValid ? "통과" : "실패")}, 기대 {v.ExpectedHash} / 실제 {v.ActualHash} — {v.Failure}", "§3.4 검증·§7");
            }
        }
    }

    /// <summary>#8 html-500 / empty-502 — ①만, respCode 없음 → Malformed(HTTP 상태는 판정에 안 씀). PRD §3.1·§3.1.1-3·4.</summary>
    private static void Scenario8HtmlEmpty()
    {
        const string n = "#8 html-500/empty-502";
        foreach (var (scenario, status) in new[] { ("html-500", 500), ("empty-502", 502) })
        {
            Prepare(scenario, api: "token");
            RtmsResult<TokenResponse> token = new RtmsClient(_baseUrl).IssueTokenAsync().GetAwaiter().GetResult();
            Expect(n, $"{scenario} ① 결과", token.Outcome.Kind == RtmsOutcomeKind.Malformed && token.Value is null,
                "Malformed", Describe(token.Outcome), "§3.1.1-3·4");
            Expect(n, $"{scenario} HTTP 상태 기록", token.Outcome.HttpStatus == status,
                $"HttpStatus {status}(로그 참고용)", token.Outcome.HttpStatus?.ToString() ?? "null", "§3.1.1(상태는 기록만)");
            ExpectRequestCount(n, 1, "§3.1.1", scenario);
        }
    }

    /// <summary>#9 delay(20초) — ①만, 요청 전체 15초 제한 → Timeout, 15초 근처. development_plan D4·PRD §6.3·§7.</summary>
    private static void Scenario9Delay()
    {
        const string n = "#9 delay";
        Prepare("delay", api: "token", delay: 20);
        var sw = Stopwatch.StartNew();
        RtmsResult<TokenResponse> token = new RtmsClient(_baseUrl).IssueTokenAsync().GetAwaiter().GetResult();
        sw.Stop();
        double sec = sw.Elapsed.TotalSeconds;
        Expect(n, "① 결과", token.Outcome.Kind == RtmsOutcomeKind.Timeout, "Timeout", Describe(token.Outcome), "§7(시간 초과)");
        Expect(n, "① 경과 시간", sec >= 14.0 && sec < 18.0, "15초 근처(14~18초, 20초 응답 전)",
            sec.ToString("0.00", CultureInfo.InvariantCulture) + "초", "development_plan D4(①②④ 전체 15초)·§6.3");
        ExpectRequestCount(n, 1, "§3.1.1(재시도 없음)");
    }

    /// <summary>#10 stall-download — ③ 절반 보낸 뒤 45초 멈춤 → 무진행 30초에서 Timeout, 진행률이 중간까지 보고됨. development_plan D4.</summary>
    private static void Scenario10StallDownload()
    {
        const string n = "#10 stall-download";
        // 멈춤(45초)이 무진행 제한(30초)보다 길어야 "30초에 끊김"과 "멈춤이 풀려 다 받음"이 구분된다.
        Prepare("stall-download", delay: 45);
        var client = new RtmsClient(_baseUrl);
        string? tk = IssueOrFail(n, client);
        if (tk is null)
            return;
        var progress = new RecordingProgress();
        var sw = Stopwatch.StartNew();
        RtmsResult<DownloadParts> d = client.DownloadAsync(tk, "0104", progress).GetAwaiter().GetResult();
        sw.Stop();
        double sec = sw.Elapsed.TotalSeconds;
        double sinceLast = progress.LastAt is DateTime last ? (DateTime.UtcNow - last).TotalSeconds : double.NaN;
        Expect(n, "③ 결과", d.Outcome.Kind == RtmsOutcomeKind.Timeout && d.Value is null, "Timeout(무진행)", Describe(d.Outcome), "§7·D4");
        Expect(n, "③ 경과 시간", sec >= 29.0 && sec < 40.0, "무진행 30초 근처(29~40초, 45초 멈춤이 풀리기 전)",
            sec.ToString("0.00", CultureInfo.InvariantCulture) + $"초(마지막 진행 보고 뒤 {sinceLast.ToString("0.00", CultureInfo.InvariantCulture)}초)",
            "development_plan D4(③ 무진행 30초)");
        bool midway = progress.Calls > 0 && progress.MaxReceived > 0
                      && (progress.LastTotal is null || progress.MaxReceived < progress.LastTotal.Value);
        Expect(n, "③ 진행률 중간까지", midway, "받은 바이트 > 0 이고 전체보다 작음",
            $"{progress.Calls}회, 최대 {progress.MaxReceived}/{progress.LastTotal?.ToString() ?? "?"}", "development_plan P46-2(진행률)");
    }

    /// <summary>
    /// #11 reset — ①②③④ 각각, 요청을 읽고 응답 없이 끊음 → NetworkError, 예외 전파 없음(PRD §7).
    /// <para>재시도: 앱은 한 번만 보낸다(앱 로그의 해당 API "요청" 줄 = 1). 다만 GET(①②)은 .NET Framework <c>HttpWebRequest</c>가
    /// 응답 없이 끊긴 멱등 요청을 새 연결로 한 번 더 보내므로 서버 기록은 1~2건을 허용한다 — PRD §3.1.1 예외(사용자 결정 2026-11-02,
    /// HttpClient 기본·ConnectionClose·KeepAlive=false 모두 2건 실측). POST(③④)는 서버 기록도 정확히 1건.</para>
    /// </summary>
    private static void Scenario11Reset()
    {
        const string n = "#11 reset";
        const string prd = "§3.1.1(앱 재시도 없음, 프레임워크 GET 재전송 예외)";
        foreach (var (api, mockApi, method, path) in new[]
                 {
                     ("①", "token", "GET", "/token/tmstransfer"),
                     ("②", "version", "GET", "/tmstransfer/program/version"),
                     ("③", "download", "POST", "/tmstransfer/program/download"),
                     ("④", "confirm", "POST", "/tmstransfer/program/download/confirm"),
                 })
        {
            Prepare("reset", api: mockApi);
            var client = new RtmsClient(_baseUrl);
            string? tk = null;
            if (api != "①")
            {
                tk = IssueOrFail(n, client);   // 시나리오가 해당 API에만 걸려 있으므로 ①은 정상
                if (tk is null)
                    continue;
            }

            string logPath = Path.Combine(LogPaths.LogDirectory, LogPaths.BuildFileName(DateTime.Now.Date));
            long logOffset = SafeFileLength(logPath);

            RtmsOutcome o = api switch
            {
                "①" => client.IssueTokenAsync().GetAwaiter().GetResult().Outcome,
                "②" => client.GetVersionAsync(tk!, CurrentVerCode).GetAwaiter().GetResult().Outcome,
                "③" => client.DownloadAsync(tk!, "0104", null).GetAwaiter().GetResult().Outcome,
                _ => client.ConfirmAsync(tk!, UpdateIdentity.CreateConfirmRequest(TestKioskId, "0104")!).GetAwaiter().GetResult(),
            };

            Expect(n, $"{api} 결과", o.Kind == RtmsOutcomeKind.NetworkError,
                "NetworkError(예외 없음)", Describe(o), "§7(네트워크 오류)·§4.2(응답 못 받음)");
            Expect(n, $"{api} 서버 응답 없음 표시", !o.ServerAnswered, "ServerAnswered=false", o.ServerAnswered.ToString(), "§4.2");

            // 앱이 보낸 횟수 — 이번 호출 동안 덧붙은 로그에서 이 API의 "요청" 줄을 센다.
            string appended = ReadFrom(logPath, logOffset);
            int appRequestLines = appended.Split('\n').Count(line => line.Contains($"[RTMS {api}] 요청 "));
            Expect(n, $"{api} 앱 요청 로그 줄", appRequestLines == 1, "1줄(앱은 한 번만 보냄)", $"{appRequestLines}줄", prd);

            // 서버가 받은 횟수 — GET은 1~2건(2건 = 프레임워크 재전송), POST는 정확히 1건.
            List<RecordedRequest> hits = GetRequests().Where(r => r.Path == path).ToList();
            bool isGet = method == "GET";
            bool countOk = hits.Count == 1 || (isGet && hits.Count == 2);
            string actual = $"{hits.Count}건 {Summarize(hits)}"
                            + (isGet && hits.Count == 2 ? " — 프레임워크 GET 자동 재전송 — PRD §3.1.1 예외" : "");
            Expect(n, $"{api} 서버 요청 기록 개수({method})", countOk,
                isGet ? "1~2건(2건이면 프레임워크 GET 자동 재전송)" : "정확히 1건", actual, prd);
        }
    }

    /// <summary>#12 연결 거부 — 아무도 듣지 않는 포트로 ① → NetworkError. PRD §7.</summary>
    private static void Scenario12Refused()
    {
        const string n = "#12 연결 거부";
        int port = FindClosedPort();
        RtmsResult<TokenResponse> token = new RtmsClient($"http://127.0.0.1:{port}").IssueTokenAsync().GetAwaiter().GetResult();
        Expect(n, $"① 결과(포트 {port})", token.Outcome.Kind == RtmsOutcomeKind.NetworkError && token.Value is null,
            "NetworkError", Describe(token.Outcome), "§7(네트워크 오류)");
    }

    /// <summary>#13 — 이번 실행 동안 오늘 로그에 덧붙은 부분에 ①이 준 토큰 원문이 0번. PRD §3.1.1·§7("앞 10자 + …만").</summary>
    private static void Scenario13TokenLog(DateTime startDate, string startPath, long startOffset)
    {
        const string n = "#13 토큰 원문 로그";
        var text = new StringBuilder();
        text.Append(ReadFrom(startPath, startOffset));
        DateTime today = DateTime.Now.Date;
        if (today != startDate)
            text.Append(ReadFrom(Path.Combine(LogPaths.LogDirectory, LogPaths.BuildFileName(today)), 0));
        string log = text.ToString();

        Expect(n, "검색 대상", IssuedTokens.Count > 0 && log.Length > 0, "발급 토큰 1개 이상, 이번 실행 로그 있음",
            $"토큰 {IssuedTokens.Count}개, 로그 {log.Length}자", "§7");

        int rawHits = IssuedTokens.Sum(t => CountOccurrences(log, t));
        int bearerHits = IssuedTokens.Sum(t => CountOccurrences(log, "Bearer " + t));
        Expect(n, "토큰 원문", rawHits == 0 && bearerHits == 0, "0번",
            $"원문 {rawHits}번, Bearer 원문 {bearerHits}번", "§3.1.1·§7(앞 10자 + …만)");
    }

    // ------------------------------------------------------------------
    // Phase 50 P50-3 — 계약 C15~C20 (기대값 = PRD §3.1.1 2-1·§3.4·§3.5·§8·§10 S11~S14 + 계약 표의 문자열 그대로)
    // ------------------------------------------------------------------

    private const string ConfirmPath = "/tmstransfer/program/download/confirm";
    private const string DownloadPath = "/tmstransfer/program/download";

    /// <summary>계약 C15 — ④ 정상 응답 본문 바이트 그대로(S13 실측 순서, <c>"nonce":null</c> 포함).</summary>
    private const string C15Body = "{\"respCode\":\"000\",\"respMessage\":\"정상 완료\",\"nonce\":null}";

    /// <summary>계약 C16' — ④ 검사(길이·미등록 쌍) <c>323</c> 정상 JSON(tbiz 실측 2026-11-09).</summary>
    private const string C16Body = "{\"respCode\":\"323\",\"respMessage\":\"터미널 정보 없음\",\"nonce\":null}";

    /// <summary>계약 C17 <c>confirm-300</c> — ④ <c>300</c> 정상 JSON.</summary>
    private const string C17Body = "{\"respCode\":\"300\",\"respMessage\":\"잘못된 요청\",\"nonce\":null}";

    private const string Reject323Message = "터미널 정보 없음";

    /// <summary>계약 C17 <c>confirm-300-broken</c> — S12 실측 모양(<c>"300</c> 뒤 따옴표 빠짐, Content-Type 없음).</summary>
    private const string C17BrokenBody = "{\"respCode\": \"300,\"respMessage\": \"잘못된 요청\",\"nonce\":null}";

    private const string Reject300Message = "잘못된 요청";

    /// <summary>PRD §3.5·§10 S6 — 서버 등록 쌍(실제 값, 2026-11-10 tbiz 000). 예전 테스트 쌍은 이제 미등록(D9).</summary>
    private const string RegisteredRegNo = "2208201439";
    private const string RegisteredTermNo = "010000160000GIRO";
    private const string OldTestRegNo = "1048145690";
    private const string OldTestTermNo = "KO97111399";

    /// <summary>PRD §3.5 — <see cref="TestKioskId"/> "123456789012"의 앞 10자리 + 12번째 자리.</summary>
    private const string ExpectedTermUniqueNo = "12345678902";

    /// <summary>PRD §3.5 표 순서 그대로 만든 ④ 경로(하네스 자체 조립 — 앱의 조립 함수를 쓰지 않는다).</summary>
    private static string ConfirmPathAndQuery(string termUniqueNo, string verCode, string regNo, string termNo) =>
        ConfirmPath + "?term_unique_no=" + Uri.EscapeDataString(termUniqueNo) + "&model_code=P92&prog_type_code=1100&prog_ver_code="
        + Uri.EscapeDataString(verCode) + "&reg_no=" + Uri.EscapeDataString(regNo) + "&term_no=" + Uri.EscapeDataString(termNo);

    /// <summary>
    /// #14 — ④ 정상(C15)과 서버 검증 흉내(C16). 정상은 <see cref="UpdateIdentity.CreateConfirmRequest"/>(운영 값), 17자리 <c>term_no</c>·미등록 쌍(예전 테스트 쌍 포함)은
    /// 하네스가 <see cref="ConfirmRequest"/>를 직접 만들어 운영 <see cref="RtmsClient.ConfirmAsync"/>로 보낸다. 응답 원문은 RtmsClient를 거치지 않는 직접 요청으로 대조.
    /// </summary>
    private static void Scenario14ConfirmChecks(string tokenErrorCode)
    {
        const string n = "#14 ④ 정상·등록 쌍 검사";
        Prepare("normal");
        var client = new RtmsClient(_baseUrl);
        string? tk = IssueOrFail(n, client);
        if (tk is null)
            return;

        RtmsOutcome ok = client.ConfirmAsync(tk, UpdateIdentity.CreateConfirmRequest(TestKioskId, "0104")!).GetAwaiter().GetResult();
        Expect(n, "정상 ④ 결과", ok.IsSuccess && ok.RespCode == "000" && ok.RespMessage == "정상 완료" && ok.Detail is null,
            "Success 000 '정상 완료'(설계서에 없는 \"nonce\":null은 영향 없음)", Describe(ok), "§3.5·§10 S13·C15");
        Expect(n, "정상 ④ Content-Type", IsJsonUtf8(ok.ContentType), "application/json;charset=UTF-8", ok.ContentType ?? "null", "C15");

        RawReply raw = RawPost(ConfirmPathAndQuery(ExpectedTermUniqueNo, "0104", RegisteredRegNo, RegisteredTermNo), tk, "application/json");
        Expect(n, "정상 ④ 응답 원문(직접 요청)", raw.Status == 200 && IsJsonUtf8(raw.ContentType) && raw.Text == C15Body,
            $"HTTP 200, application/json;charset=UTF-8, 본문 {C15Body}", raw.Describe(), "C15(S13 키 순서 그대로)");

        foreach ((string label, ConfirmRequest req, string reason) in new[]
                 {
                     ("17자리 term_no", new ConfirmRequest(ExpectedTermUniqueNo, "0104", RegisteredRegNo, RegisteredTermNo + "1"), "길이"),
                     ("예전 테스트 쌍(1048145690/KO97111399)", new ConfirmRequest(ExpectedTermUniqueNo, "0104", OldTestRegNo, OldTestTermNo), "미등록"),
                     ("미등록 reg_no(9자리 오타 220821439)", new ConfirmRequest(ExpectedTermUniqueNo, "0104", "220821439", RegisteredTermNo), "미등록"),
                     ("미등록 term_no(16자리, 끝자리 다름)", new ConfirmRequest(ExpectedTermUniqueNo, "0104", RegisteredRegNo, "010000160000GIRP"), "미등록"),
                 })
        {
            RtmsOutcome o = client.ConfirmAsync(tk, req).GetAwaiter().GetResult();
            Expect(n, $"{label} 결과", o.Kind == RtmsOutcomeKind.Rejected && o.RespCode == "323" && o.RespMessage == Reject323Message
                                       && o.ServerAnswered && o.Detail is null,
                "Rejected 323 '터미널 정보 없음', ServerAnswered, 상세 없음(정상 JSON — 2-1 경로 아님)", Describe(o), "§3.5 서버 검증·§10 S14·C16'");

            RecordedRequest? rec = GetRequests().LastOrDefault(r => r.Path == ConfirmPath);
            Dictionary<string, string> q = rec is null ? new Dictionary<string, string>() : ParseQuery(rec.Query);
            Expect(n, $"{label} 보낸 reg_no·term_no", QueryValue(q, "reg_no") == req.RegNo && QueryValue(q, "term_no") == req.TermNo,
                $"reg_no={req.RegNo}, term_no={req.TermNo}", rec?.Query ?? "기록 없음", "§3.5(만든 ConfirmRequest 값 그대로 쿼리로)");
            Expect(n, $"{label} 요청 기록 결과 칸의 이유", rec is not null && rec.Outcome.IndexOf(reason, StringComparison.Ordinal) >= 0,
                $"'{reason}' 포함", rec?.Outcome ?? "기록 없음", "C16(요청 기록 결과 칸에 이유 — 길이/미등록)");
        }

        RawReply bad = RawPost(ConfirmPathAndQuery(ExpectedTermUniqueNo, "0104", RegisteredRegNo, RegisteredTermNo + "1"), tk, "application/json");
        Expect(n, "17자리 term_no 응답 원문(직접 요청)", bad.Status == 200 && IsJson(bad.ContentType) && bad.Text == C16Body,
            $"HTTP 200, application/json, 본문 {C16Body}", bad.Describe(), "C16");

        // 검사 순서 — 토큰 검사가 등록 쌍 검사보다 먼저(C16 "토큰 → 필드 누락 → term_no 길이·등록 쌍").
        RawReply badToken = RawPost(ConfirmPathAndQuery(ExpectedTermUniqueNo, "0104", RegisteredRegNo, RegisteredTermNo + "1"), "invalid.test.token", "application/json");
        Expect(n, "토큰 오류 + 17자리 term_no → 토큰 오류가 먼저", JsonRespCode(badToken.Text) == tokenErrorCode,
            $"respCode {tokenErrorCode}(토큰 오류 JSON, 323 아님)", badToken.Describe(), "C16(검사 순서)·§3.1.1 표");
    }

    /// <summary>#15 — 시나리오 <c>confirm-300</c>: 값과 상관없이 ④ 300 정상 JSON → Rejected 300(C17).</summary>
    private static void Scenario15Confirm300()
    {
        const string n = "#15 confirm-300";
        Prepare("confirm-300");
        var client = new RtmsClient(_baseUrl);
        string? tk = IssueOrFail(n, client);   // 대상 ④ 고정 — ①은 정상
        if (tk is null)
            return;
        RtmsOutcome o = client.ConfirmAsync(tk, UpdateIdentity.CreateConfirmRequest(TestKioskId, "0104")!).GetAwaiter().GetResult();
        Expect(n, "④ 결과(등록 쌍인데도)", o.Kind == RtmsOutcomeKind.Rejected && o.RespCode == "300" && o.RespMessage == Reject300Message
                                     && o.ServerAnswered && o.Detail is null && IsJson(o.ContentType),
            "Rejected 300 '잘못된 요청'(정상 JSON, 상세 없음)", Describe(o), "C17·§3.1.1-2");
        ExpectRequestCount(n, 2, "§3.1.1", expectedText: "2건(① + ④, 클라이언트 재시도 없음)");

        RawReply raw = RawPost(ConfirmPathAndQuery(ExpectedTermUniqueNo, "0104", RegisteredRegNo, RegisteredTermNo), tk, "application/json");
        Expect(n, "④ 응답 원문(직접 요청)", raw.Status == 200 && IsJson(raw.ContentType) && raw.Text == C17Body,
            $"HTTP 200, application/json, 본문 {C17Body}", raw.Describe(), "C17(정상 JSON 300)");
    }

    /// <summary>
    /// #16 — 시나리오 <c>confirm-300-broken</c>(S12 실측 모양): 판별기 2-1로 Rejected 300 — 형식 오류(Malformed)가 아니어야 ④ 재전송이 멈춘다
    /// (PRD §3.1.1 2-1·§4.2, C17·C19).
    /// </summary>
    private static void Scenario16Confirm300Broken(string tokenErrorCode)
    {
        const string n = "#16 confirm-300-broken";
        Prepare("confirm-300-broken");
        var client = new RtmsClient(_baseUrl);
        string? tk = IssueOrFail(n, client);   // 대상 ④ 고정 — ①은 정상
        if (tk is null)
            return;
        RtmsOutcome o = client.ConfirmAsync(tk, UpdateIdentity.CreateConfirmRequest(TestKioskId, "0104")!).GetAwaiter().GetResult();
        Expect(n, "④ 결과", o.Kind == RtmsOutcomeKind.Rejected && o.RespCode == "300" && o.ServerAnswered,
            "Rejected 300, ServerAnswered=true(응답 받음 → 재전송 멈춤)", Describe(o), "§3.1.1 2-1·§4.2·C19");
        Expect(n, "형식 오류 아님", o.Kind != RtmsOutcomeKind.Malformed, "Malformed 아님", o.Kind.ToString(), "§3.1.1 2-1(S12 깨진 거절을 '응답 없음'으로 보지 않음)");
        Expect(n, "상세 = 깨진 JSON 표시",
            o.Detail is not null && o.Detail.StartsWith(RtmsResponseClassifier.BrokenJsonDetailPrefix, StringComparison.Ordinal),
            $"'{RtmsResponseClassifier.BrokenJsonDetailPrefix}'로 시작", o.Detail ?? "null", "§3.1.1 2-1(로그에 '깨진 JSON에서 respCode 읽음')·C19");
        Expect(n, "respMessage 읽힘", o.RespMessage == Reject300Message, Reject300Message, o.RespMessage ?? "null",
            "§3.1.1 2-1(respMessage는 같은 방식으로 읽히면 담음)");
        Expect(n, "Content-Type 없음", string.IsNullOrEmpty(o.ContentType), "없음", o.ContentType ?? "없음", "C17·§10 S12");
        Expect(n, "본문 앞부분", o.BodyPreview is not null && o.BodyPreview.StartsWith("{\"respCode\": \"300,", StringComparison.Ordinal),
            "{\"respCode\": \"300, …(가린 본문 앞부분)", o.BodyPreview ?? "null", "§3.1.1 2-1(본문 앞부분을 남김)·C19");
        ExpectRequestCount(n, 2, "§3.1.1", expectedText: "2건(① + ④, 클라이언트 재시도 없음)");

        RawReply raw = RawPost(ConfirmPathAndQuery(ExpectedTermUniqueNo, "0104", RegisteredRegNo, RegisteredTermNo), tk, "application/json");
        Expect(n, "④ 응답 원문(직접 요청)", raw.Status == 200 && raw.ContentType is null && raw.Text == C17BrokenBody,
            $"HTTP 200, Content-Type 헤더 없음, 본문 {C17BrokenBody}", raw.Describe(), "C17");

        // C17 "토큰·필드 누락 검사를 통과한 뒤(업무 단계)" — 토큰 오류·필드 누락은 시나리오보다 먼저.
        RawReply badToken = RawPost(ConfirmPathAndQuery(ExpectedTermUniqueNo, "0104", RegisteredRegNo, RegisteredTermNo), "invalid.test.token", "application/json");
        Expect(n, "토큰 오류가 먼저", JsonRespCode(badToken.Text) == tokenErrorCode && badToken.ContentType is not null,
            $"토큰 오류 JSON respCode {tokenErrorCode}(깨진 300 아님)", badToken.Describe(), "C17(토큰 검사 통과 뒤)");
        RawReply missing = RawPost(ConfirmPath + "?term_unique_no=" + ExpectedTermUniqueNo + "&model_code=P92&prog_type_code=1100&prog_ver_code=0104&reg_no=" + RegisteredRegNo,
            tk, "application/json");
        Expect(n, "필드 누락(term_no 없음)이 먼저", missing.Text.Contains(TextErrorPhrase) && missing.Text.IndexOf("respCode", StringComparison.Ordinal) < 0,
            $"text 내부 오류('{TextErrorPhrase}…', respCode 없음)", missing.Describe(), "C16·C17(필드 누락 검사 통과 뒤)·§3.1.1 표(파라미터 오류)");
    }

    /// <summary>
    /// #17 — 시나리오 <c>download-accept-strict</c>(C18' — tbiz 실측 2026-11-09 모양): Accept에 multipart가 없으면 HTTP 200 <c>text/plain</c> 내부 오류
    /// (respCode 없음). 앱의 ③ <c>Accept: multipart/form-data, application/json</c>(C21)은 통과해 정상 다운로드. 조건 경계는 직접 요청으로 대조.
    /// </summary>
    private static void Scenario17AcceptStrict()
    {
        const string n = "#17 download-accept-strict";
        Prepare("download-accept-strict");
        var client = new RtmsClient(_baseUrl);
        string? tk = IssueOrFail(n, client);   // 대상 ③ 고정 — ①은 정상
        if (tk is null)
            return;
        RtmsResult<DownloadParts> d = client.DownloadAsync(tk, "0104", null).GetAwaiter().GetResult();
        RtmsOutcome o = d.Outcome;
        Expect(n, "③ 결과(앱 Accept 통과)", o.IsSuccess && o.RespCode == "000" && d.Value is not null,
            "Success 000 + 파일", Describe(o), "§3.1·§10 S11·C18'·C21");
        ExpectRequestCount(n, 2, "§3.1.1", expectedText: "2건(① + ③ 1번)");
        RecordedRequest? r3 = GetRequests().FirstOrDefault(r => r.Path == DownloadPath);
        Expect(n, "③ 앱 Accept", r3?.Header("Accept") == "multipart/form-data, application/json", "multipart/form-data, application/json(C21)",
            r3?.Header("Accept") ?? "없음", "§3.1·§10 S11");

        string path = DownloadPath + "?model_code=P92&prog_type_code=1100&prog_ver_code=0104";
        foreach ((string? accept, bool pass) in new (string?, bool)[]
                 {
                     ("application/json", false),
                     ("text/plain", false),
                     ("multipart/form-data", true),
                     ("multipart/form-data, application/json", true),
                     ("MULTIPART/FORM-DATA; charset=UTF-8", true),
                     ("application/json, multipart/*;q=0.8", true),
                     ("*/*", true),
                     (null, true),
                 })
        {
            RawReply raw = RawPost(path, tk, accept);
            string label = accept is null ? "Accept 헤더 없음" : $"Accept '{accept}'";
            if (pass)
            {
                Expect(n, $"{label} → 통과", raw.Status == 200 && (raw.ContentType ?? "").StartsWith("multipart/", StringComparison.OrdinalIgnoreCase),
                    "HTTP 200 multipart(평소대로)", raw.Describe(), accept is null ? "C18(헤더 없음 = */* — RFC 9110)" : "C18(대소문자 무시·쉼표 구분·파라미터 무시)");
            }
            else
            {
                Expect(n, $"{label} → text 내부 오류", IsStrictReject(raw),
                    $"HTTP 200 text/plain + '{TextErrorPhrase}…'(respCode 없음, §10 S11 실측)", raw.Describe(), "C18'");
            }
        }

        RawReply badToken = RawPost(path, "invalid.test.token", "application/json");
        Expect(n, "토큰 오류보다 Accept 검사가 먼저", IsStrictReject(badToken), "text 내부 오류(토큰 오류 JSON 아님)", badToken.Describe(), "C18'");

        // 앱 판별: 이 응답 모양은 형식 오류(Malformed) — "서버 응답을 해석할 수 없습니다"(통신 PC 앱 A단계 실측과 같은 경로).
        byte[] strictBody = Encoding.UTF8.GetBytes("요청하신 작업을 진행하는 중 내부 오류가 발생했습니다.");
        RtmsOutcome strictOutcome = RtmsResponseClassifier.Classify(200, "text/plain;charset=UTF-8", strictBody, strictBody.Length);
        Expect(n, "이 응답의 앱 판별", strictOutcome.Kind == RtmsOutcomeKind.Malformed && !strictOutcome.ServerAnswered,
            "Malformed(respCode 없음)", Describe(strictOutcome), "§3.1.1-3");
    }

    private static bool IsStrictReject(RawReply raw) =>
        raw.Status == 200 && (raw.ContentType ?? "").StartsWith("text/plain", StringComparison.OrdinalIgnoreCase)
        && raw.Text.Contains(TextErrorPhrase) && raw.Text.IndexOf("respCode", StringComparison.Ordinal) < 0;

    /// <summary>#18 — ③④ 요청 원문: 쿼리 이름·순서·값(원문 문자열 그대로), 본문 0바이트, Content-Length(있으면 0) — 본문 없는 POST(PRD §3.4·§3.5).</summary>
    private static void Scenario18BodylessPost()
    {
        const string n = "#18 ③④ 요청 원문";
        Prepare("normal");
        var client = new RtmsClient(_baseUrl);
        string? tk = IssueOrFail(n, client);
        if (tk is null)
            return;
        RtmsResult<DownloadParts> d = client.DownloadAsync(tk, "0104", null).GetAwaiter().GetResult();
        RtmsOutcome c = client.ConfirmAsync(tk, UpdateIdentity.CreateConfirmRequest(TestKioskId, "0104")!).GetAwaiter().GetResult();
        Expect(n, "③④ 결과", d.Outcome.IsSuccess && c.IsSuccess, "둘 다 Success", $"{Describe(d.Outcome)} / {Describe(c)}", "§3.4·§3.5");

        List<RecordedRequest> reqs = GetRequests();
        foreach ((string api, string path, string expectedQuery, string prd) in new[]
                 {
                     ("③", DownloadPath, "model_code=P92&prog_type_code=1100&prog_ver_code=0104", "§3.4(쿼리 문자열, 나열 순서)·§10 S13"),
                     ("④", ConfirmPath, $"term_unique_no={ExpectedTermUniqueNo}&model_code=P92&prog_type_code=1100&prog_ver_code=0104&reg_no={RegisteredRegNo}&term_no={RegisteredTermNo}",
                         "§3.5(표 순서)·§10 S13 실측 요청 모양"),
                 })
        {
            RecordedRequest? r = reqs.FirstOrDefault(x => x.Path == path);
            if (r is null)
            {
                Fail(n, $"{api} 요청 기록", "기록 없음", prd);
                continue;
            }
            string q = r.Query.StartsWith("?", StringComparison.Ordinal) ? r.Query.Substring(1) : r.Query;
            Expect(n, $"{api} 쿼리 원문(순서·값)", q == expectedQuery, expectedQuery, q, prd);
            Expect(n, $"{api} 본문 0바이트", r.BodyLength == 0 && r.Body.Length == 0, "bodyLength=0, body 없음",
                $"bodyLength={r.BodyLength}, body {r.Body.Length}자", "§3.4·§3.5(본문 없음)·§3.1");
            string? cl = r.Header("Content-Length");
            Expect(n, $"{api} Content-Length", cl is null || cl == "0", "헤더 없음 또는 0", cl is null ? "헤더 없음" : $"'{cl}'", "§3.4·§3.5(본문 없는 POST)");
            string? te = r.Header("Transfer-Encoding");
            Expect(n, $"{api} Transfer-Encoding 없음", te is null, "없음(chunked 아님)", te ?? "없음", "§3.4·§3.5(본문 없는 POST)");
            FileLogger.Info($"{Prefix} [{n}] {api} 실제 요청 헤더(기록용) — " +
                            string.Join(", ", r.Headers.Select(h => $"{h.Key}: {(string.Equals(h.Key, "Authorization", StringComparison.OrdinalIgnoreCase) ? MaskAuth(h.Value) : h.Value)}")));
        }
    }

    /// <summary>
    /// #19 — 원본 덤프(PRD §8, C20): 덮어쓰기(<see cref="RtmsDump.EnabledOverride"/>·<see cref="RtmsDump.DirectoryOverride"/>)로 임시 폴더에 켜고 ①~④ 정상 +
    /// ④ 깨진 거절을 보낸 뒤 파일·토큰 가림·③ 파트 요약을 확인한다. 끝나면 덮어쓰기를 null로 되돌리고 임시 폴더를 지운다.
    /// </summary>
    private static void Scenario19Dump(string mockFileSha256)
    {
        const string n = "#19 원본 덤프";
        if (!RtmsDump.IsCompiledIn)
        {
            FileLogger.Info($"{Prefix} [{n}] 배포 빌드 — 덤프 코드가 없어 건너뜀(C20)");
            return;
        }

        string dir = Path.Combine(Path.GetTempPath(), "KFTCTaxCAP rtms-dump-test", DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture));
        try
        {
            RtmsDump.EnabledOverride = true;
            RtmsDump.DirectoryOverride = dir;

            Prepare("normal");
            var client = new RtmsClient(_baseUrl);
            string? tk = IssueOrFail(n, client);
            if (tk is null)
                return;
            RtmsResult<VersionResponse> v = client.GetVersionAsync(tk, CurrentVerCode).GetAwaiter().GetResult();
            RtmsResult<DownloadParts> d = client.DownloadAsync(tk, "0104", null).GetAwaiter().GetResult();
            RtmsOutcome c = client.ConfirmAsync(tk, UpdateIdentity.CreateConfirmRequest(TestKioskId, "0104")!).GetAwaiter().GetResult();
            Expect(n, "①~④ 결과(덤프가 결과를 바꾸지 않음)", v.Outcome.IsSuccess && d.Outcome.IsSuccess && c.IsSuccess,
                "②③④ Success", $"{v.Outcome.Kind}/{d.Outcome.Kind}/{c.Kind}", "§8(덤프 실패는 통신 결과에 영향 없음)");

            string[] files = WaitDumpFiles(dir, 4);
            string today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            string names = string.Join(", ", files.Select(f => Path.GetFileName(Path.GetDirectoryName(f)) + "\\" + Path.GetFileName(f)));
            bool namesOk = files.Length == 4
                           && files.All(f => Path.GetFileName(Path.GetDirectoryName(f)) == today)
                           && files.Select(f => Regex.Match(Path.GetFileName(f), @"^\d{6}_\d{3}_([1-4])\.txt$")).All(m => m.Success)
                           && string.Join(",", files.Select(f => Regex.Match(Path.GetFileName(f), @"_([1-4])\.txt$").Groups[1].Value)) == "1,2,3,4";
            Expect(n, "파일(요청 한 건 = 파일 한 개)", namesOk, $"4개, {today}\\HHmmss_fff_<1~4>.txt(①②③④ 순)", $"{files.Length}개 [{names}]", "§8·C20");
            if (files.Length != 4)
                return;

            string[] texts = files.Select(f => File.ReadAllText(f, Encoding.UTF8)).ToArray();
            string[] markers = { "## 요청", "## 응답", "## 응답 본문", "## 판별 결과", "## 시간", "## 예외" };
            string missing = string.Join(" ", texts.Select((t, i) => $"{i + 1}:" + string.Join("/", markers.Where(m => !t.Contains(m)))).Where(s => !s.EndsWith(":", StringComparison.Ordinal)));
            Expect(n, "구성(요청·응답·본문·판별·시간·예외)", missing.Length == 0, "파일마다 표식 6개", missing.Length == 0 ? "모두 있음" : "빠짐 " + missing, "§8(덤프 내용)·C20");

            string all = string.Join("\n", texts);
            int jwtLike = Regex.Matches(all, @"eyJ[A-Za-z0-9_\-]{12,}").Count;
            Expect(n, "토큰 원문 없음", !all.Contains(tk) && jwtLike == 0, "토큰 원문 0번, eyJ 12자 이상 0번",
                $"원문 {CountOccurrences(all, tk)}번, eyJ 12자 이상 {jwtLike}번", "§8(Authorization 앞 10자 + …, 본문 토큰 가림)·C20");
            string maskedAuth = tk.Substring(0, 10) + "…";
            string tokenLen = $"(토큰 {tk.Length}자)";
            bool authOk = texts.Skip(1).All(t => t.Contains(maskedAuth) && t.Contains(tokenLen) && !t.Contains("Bearer " + tk));
            Expect(n, "②③④ Authorization 가림", authOk, $"'{RtmsLogText.MaskToken(tk)}'·'{tokenLen}' 있음, Bearer 원문 없음",
                authOk ? "맞음" : "다름", "§8·C20");

            string t3 = texts[2];
            bool partsOk = t3.Contains("multipart 파트") && t3.Contains("(바이트 기록 안 함)") && t3.Contains("원문: (파일 파트가 있어 기록 안 함")
                           && t3.IndexOf(mockFileSha256, StringComparison.OrdinalIgnoreCase) >= 0 && !t3.Contains("PK\u0003\u0004");
            Expect(n, "③ 파트 요약만(zip 바이트 없음)", partsOk,
                "파트 요약 + 받은 파일 SHA-256 + '원문: (파일 파트가 있어 기록 안 함', zip 서명 PK\\x03\\x04 없음", partsOk ? "맞음" : Clip(t3.Replace("\r", " ").Replace("\n", " ")) ?? "", "§8(③은 파트 요약)·C20");

            string t4 = texts[3];
            bool confirmOk = t4.Contains(ConfirmPath + "?term_unique_no=" + ExpectedTermUniqueNo)
                             && Regex.IsMatch(t4, @"종류:\s*Success") && Regex.IsMatch(t4, @"respCode:\s*000");
            Expect(n, "④ URL(쿼리)·판별 결과", confirmOk, "URL에 쿼리 포함, 종류: Success, respCode: 000", confirmOk ? "맞음" : "다름", "§8(요청 URL 쿼리 포함·판별 결과)");
            Expect(n, "LastWrittenPath = 마지막 파일", string.Equals(RtmsDump.LastWrittenPath, files[3], StringComparison.OrdinalIgnoreCase),
                files[3], RtmsDump.LastWrittenPath ?? "null", "C20(하네스용 지점)");

            // S14 분석용 — 깨진 거절 응답도 본문 원문과 판별 결과가 남는다.
            Prepare("confirm-300-broken");
            string? tk2 = IssueOrFail(n, client);
            if (tk2 is null)
                return;
            RtmsOutcome broken = client.ConfirmAsync(tk2, UpdateIdentity.CreateConfirmRequest(TestKioskId, "0104")!).GetAwaiter().GetResult();
            string[] files2 = WaitDumpFiles(dir, 6);
            string t6 = files2.Length == 6 ? File.ReadAllText(files2[5], Encoding.UTF8) : string.Empty;
            bool brokenOk = broken.Kind == RtmsOutcomeKind.Rejected && files2.Length == 6 && files2[5].EndsWith("_4.txt", StringComparison.Ordinal)
                            && t6.Contains(C17BrokenBody) && Regex.IsMatch(t6, @"종류:\s*Rejected") && Regex.IsMatch(t6, @"respCode:\s*300")
                            && Regex.IsMatch(t6, @"상세:[^\r\n]*" + Regex.Escape(RtmsResponseClassifier.BrokenJsonDetailPrefix));
            Expect(n, "④ 깨진 거절 덤프", brokenOk, "파일 2개 추가(_1·_4), 본문 원문 그대로 + 종류: Rejected + respCode: 300 + 상세에 깨진 JSON 표시",
                $"{Describe(broken)}, 파일 {files2.Length}개{(t6.Length == 0 ? "" : brokenOk ? ", 내용 맞음" : ", 내용 다름")}", "§8(텍스트 본문 전부)·§10 S14");
        }
        finally
        {
            RtmsDump.EnabledOverride = null;
            RtmsDump.DirectoryOverride = null;
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, true);
                // CP1 L-3 — 상위 임시 폴더(%TEMP%\KFTCTaxCAP rtms-dump-test)도 비어 있으면 지운다(다른 실행이 쓰는 중이면 남김).
                string? parent = Path.GetDirectoryName(dir);
                if (parent is not null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                    Directory.Delete(parent, false);
            }
            catch (Exception ex)
            {
                FileLogger.Warn($"{Prefix} [{n}] 임시 덤프 폴더 삭제 실패(결과에는 영향 없음): {ex.GetType().Name}: {ex.Message}");
            }
        }
        Expect(n, "덮어쓰기 원복", RtmsDump.EnabledOverride is null && RtmsDump.DirectoryOverride is null && !Directory.Exists(dir),
            "EnabledOverride·DirectoryOverride = null, 임시 폴더 삭제", $"{RtmsDump.EnabledOverride?.ToString() ?? "null"}·{RtmsDump.DirectoryOverride ?? "null"}·폴더 {(Directory.Exists(dir) ? "남음" : "없음")}",
            "P50-3(끝나면 원복)");
    }

    private static string[] WaitDumpFiles(string dir, int expected)
    {
        var sw = Stopwatch.StartNew();
        string[] files;
        do
        {
            files = Directory.Exists(dir)
                ? Directory.GetFiles(dir, "*.txt", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).ToArray()
                : Array.Empty<string>();
            if (files.Length >= expected)
                break;
            Thread.Sleep(100);
        } while (sw.ElapsedMilliseconds < 3000);
        return files;
    }

    /// <summary>RtmsClient를 거치지 않는 직접 POST — 가짜 서버 응답 원문(상태·Content-Type 유무·본문 바이트)을 계약 문자열과 대조할 때만 쓴다.</summary>
    private static RawReply RawPost(string pathAndQuery, string? bearerToken, string? accept)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + pathAndQuery);
        if (accept is not null)
            request.Headers.TryAddWithoutValidation("Accept", accept);
        request.Headers.TryAddWithoutValidation("User-Agent", "TMSTRANSFER");
        if (bearerToken is not null)
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearerToken);
        using HttpResponseMessage response = ControlHttp.SendAsync(request).GetAwaiter().GetResult();
        byte[] body = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        IEnumerable<string>? ct = null;
        bool hasCt = response.Content.Headers.TryGetValues("Content-Type", out ct);
        return new RawReply((int)response.StatusCode, hasCt ? string.Join(",", ct!) : null, body);
    }

    private sealed class RawReply
    {
        internal RawReply(int status, string? contentType, byte[] body)
        {
            Status = status;
            ContentType = contentType;
            Body = body;
            Text = new UTF8Encoding(false).GetString(body);
        }

        internal int Status { get; }
        internal string? ContentType { get; }
        internal byte[] Body { get; }
        internal string Text { get; }

        internal string Describe()
        {
            bool binary = ContentType is not null && ContentType.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase);
            return $"HTTP {Status}, Content-Type {(ContentType ?? "없음")}, 본문 {Body.Length}바이트" +
                   (binary ? "" : " " + (RtmsLogText.Sanitize(Text, 160) ?? ""));
        }
    }

    private static bool IsJson(string? contentType) =>
        contentType is not null && contentType.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase);

    private static bool IsJsonUtf8(string? contentType) =>
        IsJson(contentType) && contentType!.Split(';').Skip(1).Any(p => p.Replace(" ", "").Equals("charset=UTF-8", StringComparison.OrdinalIgnoreCase));

    private static string? JsonRespCode(string json) => TryParseObject(json) is Dictionary<string, object> d ? Str(d, "respCode") : null;

    // ------------------------------------------------------------------
    // 판정·로그
    // ------------------------------------------------------------------

    private static void Expect(string scenario, string item, bool condition, string expected, string actual, string prd)
    {
        string line = $"{Prefix} [{scenario}] {item} — 기대: {expected} / 실제: {actual} / 근거: PRD {prd}";
        if (condition)
        {
            _passed++;
            FileLogger.Info(line + " → 통과");
        }
        else
        {
            _failed++;
            FileLogger.Error(LogCategory.App, $"{Prefix} ★ [{scenario}] {item} 실패 — 기대: {expected} / 실제: {actual} / 근거: PRD {prd}");
        }
    }

    private static void Fail(string scenario, string expected, string actual, string prd) =>
        Expect(scenario, "실행", false, expected, actual, prd);

    private static void ExpectRequestCount(string scenario, int expected, string prd, string? label = null, string? expectedText = null)
    {
        List<RecordedRequest> requests = GetRequests();
        Expect(scenario, $"{(label is null ? "" : label + " ")}요청 기록 개수", requests.Count == expected,
            expectedText ?? $"{expected}건", $"{requests.Count}건 {Summarize(requests)}", prd);
    }

    private static string? IssueOrFail(string scenario, RtmsClient client)
    {
        RtmsResult<TokenResponse> token = client.IssueTokenAsync().GetAwaiter().GetResult();
        Expect(scenario, "앞 ① 결과", token.Outcome.IsSuccess && token.Value is not null, "Success", Describe(token.Outcome), "§3.2");
        if (token.Value is null)
            return null;
        IssuedTokens.Add(token.Value.Token);
        return token.Value.Token;
    }

    private static string Describe(RtmsOutcome o) =>
        $"{o.Kind} respCode={o.RespCode ?? "-"} respMessage={Clip(o.RespMessage) ?? "-"} HTTP={o.HttpStatus?.ToString() ?? "-"} " +
        $"CT={o.ContentType ?? "-"}{(o.Detail is null ? "" : " 상세=" + Clip(o.Detail))}";

    private static string Summarize(List<RecordedRequest> requests) =>
        "[" + string.Join(", ", requests.Select(r => $"{r.Method} {r.Path}")) + "]";

    private static string? Clip(string? s) => s is null ? null : s.Length <= 160 ? s : s.Substring(0, 160) + "…";

    private static string MaskAuth(string auth) =>
        auth.StartsWith("Bearer ", StringComparison.Ordinal) ? "Bearer " + RtmsLogText.MaskToken(auth.Substring(7)) : RtmsLogText.MaskToken(auth);

    // ------------------------------------------------------------------
    // 가짜 서버 제어(RtmsClient를 거치지 않는 별도 HTTP 호출)
    // ------------------------------------------------------------------

    private static bool Ping()
    {
        try
        {
            return GetControl("/__mock/ping").Trim() == "ok";
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>요청 기록을 지우고(시나리오도 normal로) 그다음 시나리오를 건다 — reset이 시나리오를 normal로 되돌리므로 순서가 이렇다.</summary>
    private static void Prepare(string scenario, string? api = null, int? delay = null, int? n = null)
    {
        GetControl("/__mock/reset");
        if (scenario == "normal")
            return;
        var query = new StringBuilder("/__mock/scenario?name=").Append(Uri.EscapeDataString(scenario));
        if (api is not null) query.Append("&api=").Append(Uri.EscapeDataString(api));
        if (delay is not null) query.Append("&delay=").Append(delay.Value.ToString(CultureInfo.InvariantCulture));
        if (n is not null) query.Append("&n=").Append(n.Value.ToString(CultureInfo.InvariantCulture));
        string body = GetControl(query.ToString());
        if (Json.DeserializeObject(body) is Dictionary<string, object> d && d.TryGetValue("name", out object? name)
            && !string.Equals(name?.ToString(), scenario, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"가짜 서버 시나리오 변경 실패: 요청 {scenario}, 응답 {body}");
        }
    }

    private static void TryControl(string pathAndQuery)
    {
        try { GetControl(pathAndQuery); } catch (Exception) { /* 정리용 — 실패해도 결과에 영향 없음 */ }
    }

    private static string GetControl(string pathAndQuery)
    {
        using HttpResponseMessage response = ControlHttp.GetAsync(_baseUrl + pathAndQuery).GetAwaiter().GetResult();
        string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"가짜 서버 제어 {pathAndQuery} → HTTP {(int)response.StatusCode}: {body}");
        return body;
    }

    private static Dictionary<string, object> GetInfo() =>
        Json.DeserializeObject(GetControl("/__mock/info")) as Dictionary<string, object> ?? new Dictionary<string, object>();

    private static List<RecordedRequest> GetRequests()
    {
        var list = new List<RecordedRequest>();
        if (Json.DeserializeObject(GetControl("/__mock/requests")) is not IEnumerable items)
            return list;
        foreach (object item in items)
        {
            if (item is not Dictionary<string, object> d)
                continue;
            var headers = new List<KeyValuePair<string, string>>();
            foreach (object h in GetList(d, "headers"))
            {
                if (h is Dictionary<string, object> hd)
                    headers.Add(new KeyValuePair<string, string>(GetString(hd, "name") ?? "", GetString(hd, "value") ?? ""));
            }
            list.Add(new RecordedRequest(
                GetString(d, "method") ?? "", GetString(d, "path") ?? "", GetString(d, "query") ?? "",
                GetString(d, "body") ?? "", headers,
                d.TryGetValue("bodyLength", out object? bl) && bl is not null ? Convert.ToInt64(bl, CultureInfo.InvariantCulture) : -1,
                GetString(d, "outcome") ?? ""));
        }
        return list;
    }

    private sealed class RecordedRequest
    {
        internal RecordedRequest(string method, string path, string query, string body, List<KeyValuePair<string, string>> headers,
            long bodyLength = -1, string outcome = "")
        {
            Method = method;
            Path = path;
            Query = query;
            Body = body;
            Headers = headers;
            BodyLength = bodyLength;
            Outcome = outcome;
        }

        internal string Method { get; }
        internal string Path { get; }
        internal string Query { get; }
        internal string Body { get; }
        internal List<KeyValuePair<string, string>> Headers { get; }

        /// <summary>가짜 서버가 받은 본문 바이트 수(<c>bodyLength</c> 칸). 칸이 없으면 -1.</summary>
        internal long BodyLength { get; }

        /// <summary>가짜 서버가 남긴 처리 결과 설명(<c>outcome</c> 칸 — C16의 "이유(길이/미등록)").</summary>
        internal string Outcome { get; }

        /// <summary>헤더 이름은 대소문자 무시(HTTP 규칙). 같은 이름이 둘 이상이면 쉼표로 합친다(중복 전송을 드러내기 위해).</summary>
        internal string? Header(string name)
        {
            string[] values = Headers.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).ToArray();
            return values.Length == 0 ? null : string.Join(", ", values);
        }
    }

    // ------------------------------------------------------------------
    // 보조
    // ------------------------------------------------------------------

    /// <summary>스레드 전환 없이 바로 기록하는 진행률(Progress&lt;T&gt;는 SynchronizationContext로 넘겨 시점이 어긋난다).</summary>
    private sealed class RecordingProgress : IProgress<(long received, long? total)>
    {
        private readonly object _lock = new();
        internal int Calls;
        internal long MaxReceived;
        internal long? LastTotal;
        internal DateTime? LastAt;

        public void Report((long received, long? total) value)
        {
            lock (_lock)
            {
                Calls++;
                if (value.received > MaxReceived)
                {
                    MaxReceived = value.received;
                    LastAt = DateTime.UtcNow;
                }
                LastTotal = value.total;
            }
        }
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        string q = query.StartsWith("?", StringComparison.Ordinal) ? query.Substring(1) : query;
        foreach (string pair in q.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = Uri.UnescapeDataString((eq < 0 ? pair : pair.Substring(0, eq)).Replace('+', ' '));
            string value = eq < 0 ? string.Empty : Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
            // 같은 이름이 두 번 오면 키 집합 비교가 실패하도록 표시를 남긴다.
            result[result.ContainsKey(key) ? key + "#dup" : key] = value;
        }
        return result;
    }

    private static string? QueryValue(Dictionary<string, string> q, string key) => q.TryGetValue(key, out string? v) ? v : null;

    /// <summary>키 집합이 정확히 같은지(이름 철자·대소문자까지, 빠짐·남음 없음).</summary>
    private static bool SameKeys<T>(Dictionary<string, T> d, params string[] keys) =>
        d.Count == keys.Length && keys.All(k => d.Keys.Contains(k, StringComparer.Ordinal));

    private static Dictionary<string, object>? TryParseObject(string json)
    {
        try
        {
            if (Json.DeserializeObject(json) is Dictionary<string, object> d)
                return new Dictionary<string, object>(d, StringComparer.Ordinal);
        }
        catch (Exception)
        {
            // 형식 오류는 null — 호출자가 실패로 기록한다.
        }
        return null;
    }

    /// <summary>JSON 값이 문자열일 때만 돌려준다(숫자로 보낸 "0104" 같은 형식 차이를 드러내기 위해).</summary>
    private static string? Str(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) ? v as string : null;

    private static string? GetString(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) ? v?.ToString() : null;

    private static long ToLong(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) && v is not null ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : -1;

    private static IEnumerable<object> GetList(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out object? v) && v is IEnumerable e and not string ? e.Cast<object>() : Enumerable.Empty<object>();

    private static bool IsDigits(string? s, int length) => s is not null && s.Length == length && s.All(c => c >= '0' && c <= '9');

    private static int FindClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static long SafeFileLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static string ReadFrom(string path, long offset)
    {
        if (!File.Exists(path))
            return string.Empty;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (offset > stream.Length)
            offset = 0;
        stream.Seek(offset, SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static int CountOccurrences(string text, string value)
    {
        if (string.IsNullOrEmpty(value))
            return 0;
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }
}
