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
/// <para><b>검증 범위</b>: 이 하네스는 <see cref="RtmsClient"/> API 하나하나를 부르므로 "클라이언트가 같은 요청을 다시 보내지
/// 않음"(서버 요청 개수)까지만 확인한다. 업무 흐름 수준의 "<c>000</c>이 아니면 다음 단계로 가지 않음"(예: ① 거절 뒤 ②를 부르지
/// 않음)은 흐름 코드가 생기는 Phase 47·48 하네스에서 검증한다.</para>
/// </summary>
internal static class RtmsMockTestScenarios
{
    private const string Prefix = "[rtms-test mock]";

    /// <summary>④ 요청에 쓰는 시험용 키오스크 고유번호 — 실제 레지스트리는 읽지 않는다(12자리 → 앞 11자리 규칙 확인용).</summary>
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

        // 다음 사람이 가짜 서버를 바로 쓸 수 있게 정상 상태로 돌려 둔다.
        TryControl("/__mock/reset");

        Run("#13 토큰 원문 로그", () => Scenario13TokenLog(logStartDate, logStartPath, logStartOffset));

        bool allPassed = _failed == 0;
        FileLogger.Info(
            $"{Prefix} [Phase46 P46-4] 완료 — " +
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
            Expect(n, $"{apiNames[i]} Accept", r.Header("Accept") == "application/json", "application/json", r.Header("Accept") ?? "없음", "§3.1");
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
        Dictionary<string, object>? b3 = TryParseObject(r3.Body);
        Expect(n, "③ 메서드·경로", r3.Method == "POST" && r3.Path == "/tmstransfer/program/download",
            "POST /tmstransfer/program/download", $"{r3.Method} {r3.Path}", "§3.4");
        Expect(n, "③ Content-Type", (r3.Header("Content-Type") ?? "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase),
            "application/json", r3.Header("Content-Type") ?? "없음", "§3.1");
        Expect(n, "③ JSON 필드 이름·값", b3 is not null && SameKeys(b3, "model_code", "prog_type_code", "prog_ver_code")
                && Str(b3, "model_code") == "P92" && Str(b3, "prog_type_code") == "1100" && Str(b3, "prog_ver_code") == "0104",
            "{model_code:P92, prog_type_code:1100, prog_ver_code:0104(받을 버전)}", r3.Body, "§3.4");

        RecordedRequest r4 = requests[3];
        Dictionary<string, object>? b4 = TryParseObject(r4.Body);
        Expect(n, "④ 메서드·경로", r4.Method == "POST" && r4.Path == "/tmstransfer/program/download/confirm",
            "POST /tmstransfer/program/download/confirm", $"{r4.Method} {r4.Path}", "§3.5");
        Expect(n, "④ Content-Type", (r4.Header("Content-Type") ?? "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase),
            "application/json", r4.Header("Content-Type") ?? "없음", "§3.1");
        Expect(n, "④ JSON 필드 이름(pos_uniqure_no 철자 포함)",
            b4 is not null && SameKeys(b4, "pos_uniqure_no", "model_code", "prog_type_code", "prog_ver_code", "reg_no", "term_no"),
            "pos_uniqure_no·model_code·prog_type_code·prog_ver_code·reg_no·term_no 6개", r4.Body, "§3.5");
        if (b4 is not null)
        {
            string? pos = Str(b4, "pos_uniqure_no");
            Expect(n, "④ pos_uniqure_no 앞 11자리", pos == "12345678901" && pos.Length == 11,
                $"12345678901(11자, '{TestKioskId}'의 앞 11자리)", $"{pos ?? "null"}({pos?.Length ?? 0}자)", "§3.5");
            Expect(n, "④ 고정값·버전",
                Str(b4, "model_code") == "P92" && Str(b4, "prog_type_code") == "1100" && Str(b4, "prog_ver_code") == "0104"
                && Str(b4, "reg_no") == "1234567890" && Str(b4, "term_no") == "010000160000GIRO",
                "P92·1100·0104·1234567890·010000160000GIRO", r4.Body, "§3.5");
        }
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
                GetString(d, "body") ?? "", headers));
        }
        return list;
    }

    private sealed class RecordedRequest
    {
        internal RecordedRequest(string method, string path, string query, string body, List<KeyValuePair<string, string>> headers)
        {
            Method = method;
            Path = path;
            Query = query;
            Body = body;
            Headers = headers;
        }

        internal string Method { get; }
        internal string Path { get; }
        internal string Query { get; }
        internal string Body { get; }
        internal List<KeyValuePair<string, string>> Headers { get; }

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
