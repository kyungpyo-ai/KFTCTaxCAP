using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Update;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 46 P46-2 전용 오프라인 셀프테스트(docs/app_update/development_plan.md P46-2 완료 조건, <c>--rtms-test self</c>에서
/// <see cref="RtmsProtocolSelfTest"/>와 함께 돈다) — <c>Services/Update/</c>의 서버 주소 선택·식별값·다운로드 검증·클라이언트 오류 처리.
///
/// <para>네트워크는 쓰지 않는다. 클라이언트 검사는 ① 쓰지 않는 포트(연결 거부)와 ② 이 클래스가 루프백에 잠깐 여는 <b>원시 TCP 응답기</b>
/// (HTTP 응답 바이트를 손으로 써서 보냄 — 시간 초과·무진행·끊김·크기 상한·외부 취소처럼 가짜 서버 없이 재현할 수 있는 모양만)로 한다.
/// 정상 ①~④ 흐름은 P46-4 하네스가 가짜 서버(<c>KFTCTaxCAP.RtmsMock</c>)로 검증한다. 레지스트리는 읽지도 쓰지도 않는다 —
/// <see cref="RtmsEndpoint.Resolve(string?, Func{string?})"/>에 값을 주입한다.</para>
/// </summary>
internal static class RtmsServiceSelfTest
{
    private const string Prefix = "[rtms-test self]";

    private static int _passed;
    private static int _failed;

    internal static bool RunAll()
    {
        _passed = 0;
        _failed = 0;

        int before = _failed;
        RunEndpointCases();
        bool endpointOk = _failed == before;

        before = _failed;
        RunIdentityCases();
        bool identityOk = _failed == before;

        before = _failed;
        RunVerifierCases();
        bool verifierOk = _failed == before;

        before = _failed;
        RunClientCases();
        bool clientOk = _failed == before;

        bool allPassed = _failed == 0;
        FileLogger.Info(
            $"{Prefix} [Phase46 P46-2 Services/Update] 완료 — " +
            $"주소={(endpointOk ? "통과" : "실패")}, 식별값={(identityOk ? "통과" : "실패")}, " +
            $"검증={(verifierOk ? "통과" : "실패")}, 클라이언트={(clientOk ? "통과" : "실패")}, " +
            $"검사 {_passed + _failed}건(통과 {_passed}, 실패 {_failed}), 종합={(allPassed ? "통과" : "실패")}");
        return allPassed;
    }

    // ------------------------------------------------------------------
    // RtmsEndpoint — PRD §3.1·§8
    // ------------------------------------------------------------------

    private static void RunEndpointCases()
    {
        const string biz = "https://biz.kftcvan.or.kr";
        const string tbiz = "https://tbiz.kftcvan.or.kr";

        foreach (var (mode, expected) in new (string?, string)[] { ("R", biz), ("OT", tbiz), ("IT", tbiz), ("X", biz), ("", biz), (null, biz), ("ot", biz) })
            Check($"주소 VAN Mode '{mode ?? "null"}'", RtmsEndpoint.GetBaseUrlForVanMode(mode) == expected, $"기대 {expected}");

        Check("주소 덮어쓰기 없음(null) → 기본", RtmsEndpoint.Resolve("OT", () => null) == tbiz, "기대 tbiz");
        Check("주소 덮어쓰기 공백 → 기본", RtmsEndpoint.Resolve("R", () => "   ") == biz, "기대 biz");
        string overridden = RtmsEndpoint.Resolve("R", () => "  http://127.0.0.1:18080/  ");
        Check("주소 덮어쓰기 있음 → 그 주소(끝 / 정리)", overridden == "http://127.0.0.1:18080", overridden);
        Check("주소 덮어쓰기 https 경로 포함",
            RtmsEndpoint.Resolve("IT", () => "https://example.test/rtms//") == "https://example.test/rtms", "끝 / 정리");
        Check("주소 덮어쓰기 형식 오류 → 무시", RtmsEndpoint.Resolve("IT", () => "ftp://127.0.0.1") == tbiz
            && RtmsEndpoint.Resolve("R", () => "127.0.0.1:18080") == biz, "http/https 절대 주소만");
        Check("주소 덮어쓰기 읽기 예외 → 기본",
            RtmsEndpoint.Resolve("R", () => throw new System.Security.SecurityException("가상")) == biz, "예외 삼킴");
    }

    // ------------------------------------------------------------------
    // UpdateIdentity — PRD §3.2·§3.5
    // ------------------------------------------------------------------

    private static void RunIdentityCases()
    {
        foreach (var (input, expected) in new (string?, string?)[]
                 {
                     ("  123456789012  ", "12345678902"),
                     ("123456789012", "12345678902"),
                     ("220820143901", "22082014391"),
                     ("12345678901", null),
                     ("1234567890123", null),
                     ("12345678901A", null),
                     ("12345", null),
                     ("", null),
                     ("   ", null),
                     (null, null),
                 })
        {
            string? actual = UpdateIdentity.ToPosUniqueNo(input);
            Check($"식별값 term_unique_no '{input ?? "null"}'", actual == expected, $"기대 {expected ?? "null"}, 실제 {actual ?? "null"}");
        }

        ConfirmRequest? request = UpdateIdentity.CreateConfirmRequest(" 123456789012 ", "0104");
        Check("식별값 ④ 요청 값",
            request is not null && request.PosUniqueNo == "12345678902" && request.ProgVerCode == "0104"
            && request.RegNo == "2208201439" && request.TermNo == "010000160000GIRO",   // 실제 쌍(§10 S6, 2026-11-10)
            "ConfirmRequest 불일치");
        Check("식별값 ④ 키오스크 번호 빈 값 → null", UpdateIdentity.CreateConfirmRequest("  ", "0104") is null, "null이어야 함");
        Check("식별값 ① 고정값",
            UpdateIdentity.TerminalProductNumber == "010000160000GIRO" && UpdateIdentity.TerminalId == "010000160000GIRO", "고정값");
    }

    // ------------------------------------------------------------------
    // DownloadVerifier — PRD §3.4
    // ------------------------------------------------------------------

    private static void RunVerifierCases()
    {
        byte[] buffer = new byte[300];
        new Random(7).NextBytes(buffer);
        var segment = new ArraySegment<byte>(buffer, 50, 200);
        string hash = DownloadVerifier.ComputeSha256Hex(segment);

        Check("검증 SHA-256 소문자 hex 64자", hash.Length == 64 && hash == hash.ToLowerInvariant(), hash);
        Check("검증 크기·해시 일치 → 통과", DownloadVerifier.Verify(Parts("200", hash, segment), log: false).IsValid, "통과여야 함");
        Check("검증 해시 대문자 → 통과(대소문자 무시)", DownloadVerifier.Verify(Parts("200", hash.ToUpperInvariant(), segment), log: false).IsValid, "통과여야 함");

        DownloadVerification sizeBad = DownloadVerifier.Verify(Parts("201", hash, segment), log: false);
        Check("검증 크기 불일치 → 실패 + 기대·실제",
            !sizeBad.IsValid && sizeBad.ExpectedLength == "201" && sizeBad.ActualLength == 200 && sizeBad.Failure!.Contains("크기"), sizeBad.ToString());
        foreach (string notNumber in new[] { "19,576", "200 ", "-200", "+200", "2e2", "", "２００" })
        {
            Check($"검증 fileLength 숫자 아님 '{notNumber}' → 실패",
                !DownloadVerifier.Verify(Parts(notNumber, hash, segment), log: false).IsValid, "실패여야 함");
        }

        string otherHash = (hash[0] == '0' ? "1" : "0") + hash.Substring(1);
        DownloadVerification hashBad = DownloadVerifier.Verify(Parts("200", otherHash, segment), log: false);
        Check("검증 해시 불일치 → 실패 + 기대·실제",
            !hashBad.IsValid && hashBad.ExpectedHash == otherHash && hashBad.ActualHash == hash && hashBad.Failure!.Contains("SHA-256"), hashBad.ToString());
        DownloadVerification bothBad = DownloadVerifier.Verify(Parts("1", "abc", segment), log: false);
        Check("검증 둘 다 불일치 → 두 사유", !bothBad.IsValid && bothBad.Failure!.Contains("크기") && bothBad.Failure.Contains("SHA-256"), bothBad.ToString());
        // CP1 L-2 — 바이너리가 든 fileLength 파트: 실패하되 결과 문자열에 제어 문자가 없고 길이가 제한된다.
        string binaryLength = "\u0000\u001b[2J1\n\r\t\u007f" + new string('9', 500);
        DownloadVerification binary = DownloadVerifier.Verify(Parts(binaryLength, hash + new string('\u0001', 300), segment), log: false);
        string binaryText = binary.ToString();
        Check("검증 바이너리 fileLength·긴 해시 → 실패 + 한 줄·길이 제한",
            !binary.IsValid && !binaryText.Any(char.IsControl) && binary.ExpectedLength.Length <= 41 && binary.ExpectedHash.Length <= 81
            && binaryText.Length < 600,
            $"길이={binaryText.Length}");
        Check("검증 구간 오프셋 반영(버퍼 전체가 아니라 파트만 해시)",
            hash != DownloadVerifier.ComputeSha256Hex(new ArraySegment<byte>(buffer)), "오프셋 무시");
    }

    private static void RunVersionConsistencyCases()
    {
        const string ok = "{\"respCode\":\"000\",\"respMessage\":\"정상 완료\",\"latestProgVerCode\":\"{0}\",\"progTypeName\":\"국세 베리어프리\"{1}}";
        string Entry(string code) => "{\"progVerCode\":\"" + code + "\",\"progSummary\":\"요약 " + code + "\",\"progDetail\":\"- 설명\"}";
        string Body(string latest, string? list) => ok.Replace("{0}", latest).Replace("{1}", list is null ? "" : ",\"updateList\":[" + list + "]");

        var cases = new (string Name, string Body, bool ExpectSuccess, string DetailMustContain)[]
        {
            ("정상(최신 포함)", Body("0104", Entry("0102") + "," + Entry("0103") + "," + Entry("0104")), true, ""),
            ("내역 빈 배열", Body("0104", ""), false, "내역 0건: 없음"),
            ("updateList 필드 없음", Body("0104", null), false, "내역 0건: 없음"),
            ("최신 항목만 빠짐", Body("0104", Entry("0102") + "," + Entry("0103")), false, "내역 2건: 0102,0103"),
            ("최신 = 현재 + 빈 목록(정상)", Body("0101", ""), true, ""),
            ("최신 < 현재 + 빈 목록(지금 동작 유지 — 정상)", Body("0100", ""), true, ""),
        };
        foreach (var c in cases)
        {
            RunNoThrow($"클라이언트 ② 내역 일관성 — {c.Name}", () =>
            {
                using var stub = RawHttpStub.Start(async st => await st.WriteHttpAsync(200, "application/json;charset=UTF-8", c.Body));
                var r = Client(stub, 3, 3).GetVersionAsync("eyJ.test.token", "0101").GetAwaiter().GetResult();
                bool pass = c.ExpectSuccess
                    ? r.Outcome.Kind == RtmsOutcomeKind.Success && r.Value is not null
                    : r.Outcome.Kind == RtmsOutcomeKind.Malformed && r.Value is null && !r.Outcome.ServerAnswered
                      && r.Outcome.RespCode == "000" && r.Outcome.Detail is string d && d.Contains("최신 0104") && d.Contains(c.DetailMustContain)
                      && r.Outcome.BodyPreview is not null;
                return (pass, r.Outcome.ToString());
            });
        }
    }

    /// <summary>
    /// 계약 C9 — 앱 기존 오버로드와 <see cref="RtmsProgram.App"/> 오버로드가 같은 요청 첫 줄을 보내고, 리더기(<c>SDR</c>)는 <c>model_code</c>만 다른지
    /// 루프백 응답기가 받은 요청 첫 줄로 확인한다. ② 리더기는 응답 판정(성공·버전 4자리 코드)도 앱과 같은지 본다.
    /// </summary>
    private static void RunProgramRequestLineCases()
    {
        const string versionOk = "{\"respCode\":\"000\",\"respMessage\":\"정상\",\"latestProgVerCode\":\"1008\",\"progTypeName\":\"리더기\"," +
                                 "\"updateList\":[{\"progVerCode\":\"1008\",\"progSummary\":\"s\",\"progDetail\":\"d\"}]}";
        const string confirmOk = "{\"respCode\":\"000\",\"respMessage\":\"정상\"}";
        RtmsProgram reader = RtmsProgram.Reader("SDR");
        var cases = new (string Name, string Body, Func<RtmsClient, (bool ok, string detail)> Call, string ExpectedLine)[]
        {
            ("② 앱 기존 오버로드", versionOk, c => Summ(c.GetVersionAsync("eyJ.test.token", "0101").GetAwaiter().GetResult().Outcome),
                "GET /tmstransfer/program/version?model_code=P92&prog_type_code=1100&prog_ver_code=0101 HTTP/1.1"),
            ("② 앱 RtmsProgram.App", versionOk, c => Summ(c.GetVersionAsync(RtmsProgram.App, "eyJ.test.token", "0101").GetAwaiter().GetResult().Outcome),
                "GET /tmstransfer/program/version?model_code=P92&prog_type_code=1100&prog_ver_code=0101 HTTP/1.1"),
            ("② 리더기 SDR(응답 판정·4자리 코드 같음)", versionOk, c =>
                {
                    var r = c.GetVersionAsync(reader, "eyJ.test.token", "1006").GetAwaiter().GetResult();
                    bool ok = r.Outcome.IsSuccess && r.Value is VersionResponse v && v.LatestVerCode == "1008"
                              && v.Updates.Count == 1 && v.Updates[0].VerCode == "1008";
                    return (ok, r.Outcome.ToString());
                },
                "GET /tmstransfer/program/version?model_code=SDR&prog_type_code=1100&prog_ver_code=1006 HTTP/1.1"),
            ("③ 앱 기존 오버로드", confirmOk, c => (true, c.DownloadAsync("eyJ.test.token", "0104", null).GetAwaiter().GetResult().Outcome.ToString()),
                "POST /tmstransfer/program/download?model_code=P92&prog_type_code=1100&prog_ver_code=0104 HTTP/1.1"),
            ("③ 리더기 SDR", confirmOk, c => (true, c.DownloadAsync(reader, "eyJ.test.token", "1008", null).GetAwaiter().GetResult().Outcome.ToString()),
                "POST /tmstransfer/program/download?model_code=SDR&prog_type_code=1100&prog_ver_code=1008 HTTP/1.1"),
            ("④ 앱 기존 생성자", confirmOk, c => Summ(c.ConfirmAsync("eyJ.test.token",
                    new ConfirmRequest("12345678901", "0104", "2208201439", "010000160000GIRO")).GetAwaiter().GetResult()),
                "POST /tmstransfer/program/download/confirm?term_unique_no=12345678901&model_code=P92&prog_type_code=1100&prog_ver_code=0104&reg_no=2208201439&term_no=010000160000GIRO HTTP/1.1"),
            ("④ 리더기 SDR(UpdateIdentity 식별값 그대로)", confirmOk, c => Summ(c.ConfirmAsync("eyJ.test.token",
                    UpdateIdentity.CreateConfirmRequest(reader, "123456789012", "1008")!).GetAwaiter().GetResult()),
                "POST /tmstransfer/program/download/confirm?term_unique_no=12345678902&model_code=SDR&prog_type_code=1100&prog_ver_code=1008&reg_no=2208201439&term_no=010000160000GIRO HTTP/1.1"),
        };
        foreach (var c in cases)
        {
            RunNoThrow($"클라이언트 C9 요청 첫 줄 — {c.Name}", () =>
            {
                using var stub = RawHttpStub.Start(async st => await st.WriteHttpAsync(200, "application/json;charset=UTF-8", c.Body));
                var (ok, detail) = c.Call(Client(stub, 3, 3));
                string? line = stub.RequestLine;
                return (ok && line == c.ExpectedLine, $"{line ?? "(요청 없음)"} | {detail}");
            });
        }

        static (bool ok, string detail) Summ(RtmsOutcome o) => (o.IsSuccess, o.ToString());
    }

    private static DownloadParts Parts(string length, string hash, ArraySegment<byte> file) => new("test.zip", length, hash, file);

    // ------------------------------------------------------------------
    // RtmsClient — 오류 처리(예외 없음), 시간 제한, 외부 취소
    // ------------------------------------------------------------------

    private static void RunClientCases()
    {
        // 1) 연결 거부 — 쓰지 않는 포트. 네 API 모두 NetworkError, 예외 없음.
        int unusedPort = GetUnusedPort();
        var refused = new RtmsClient("http://127.0.0.1:" + unusedPort, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), 1024 * 1024);
        RunNoThrow("클라이언트 연결 거부 ① → NetworkError", () =>
        {
            var r = refused.IssueTokenAsync().GetAwaiter().GetResult();
            return (r.Outcome.Kind == RtmsOutcomeKind.NetworkError && r.Value is null && !r.Outcome.ServerAnswered, r.Outcome.ToString());
        });
        RunNoThrow("클라이언트 연결 거부 ② → NetworkError", () =>
        {
            var r = refused.GetVersionAsync("eyJ.test.token", "0101").GetAwaiter().GetResult();
            return (r.Outcome.Kind == RtmsOutcomeKind.NetworkError, r.Outcome.ToString());
        });
        RunNoThrow("클라이언트 연결 거부 ③ → NetworkError", () =>
        {
            var r = refused.DownloadAsync("eyJ.test.token", "0104", null).GetAwaiter().GetResult();
            return (r.Outcome.Kind == RtmsOutcomeKind.NetworkError, r.Outcome.ToString());
        });
        RunNoThrow("클라이언트 연결 거부 ④ → NetworkError", () =>
        {
            var o = refused.ConfirmAsync("eyJ.test.token", new ConfirmRequest("12345678901", "0104", "1234567890", "010000160000GIRO"))
                .GetAwaiter().GetResult();
            return (o.Kind == RtmsOutcomeKind.NetworkError, o.ToString());
        });

        // 1-b) ② 내역 일관성(PRD §3.3 "내역 일관성", Phase 48 CP2) — 현재 0101로 요청, 루프백 응답기가 ② JSON을 돌려준다.
        RunVersionConsistencyCases();

        // 1-c) 프로그램 구분값(docs/reader_update/development_plan.md 계약 C9) — 실제로 나간 요청 첫 줄을 비교한다.
        RunProgramRequestLineCases();

        // 2) HTTP 500 + JSON respCode — 본문을 버리지 않고 판정(EnsureSuccessStatusCode 없음).
        RunNoThrow("클라이언트 HTTP 500 + JSON respCode 901 → Rejected", () =>
        {
            using var stub = RawHttpStub.Start(async s => await s.WriteHttpAsync(500, "application/json;charset=UTF-8",
                "{\"respCode\":\"901\",\"respMessage\":\"가상 토큰 오류\"}"));
            var r = Client(stub, 3, 3).IssueTokenAsync().GetAwaiter().GetResult();
            return (r.Outcome.Kind == RtmsOutcomeKind.Rejected && r.Outcome.RespCode == "901" && r.Outcome.HttpStatus == 500, r.Outcome.ToString());
        });
        RunNoThrow("클라이언트 HTTP 200 text/plain → Malformed + 원문", () =>
        {
            using var stub = RawHttpStub.Start(async s => await s.WriteHttpAsync(200, "text/plain;charset=UTF-8",
                "요청하신 작업을 진행하는 중 내부 오류가 발생했습니다."));
            var r = Client(stub, 3, 3).IssueTokenAsync().GetAwaiter().GetResult();
            return (r.Outcome.Kind == RtmsOutcomeKind.Malformed && r.Outcome.BodyPreview!.StartsWith("요청하신"), r.Outcome.ToString());
        });

        // 3) ①②④ 전체 시간 제한 — 응답하지 않는 서버.
        RunNoThrow("클라이언트 응답 없음 → Timeout(요청 전체 제한)", () =>
        {
            using var stub = RawHttpStub.Start(async s => await Task.Delay(10000, s.Token));
            var watch = Stopwatch.StartNew();
            var r = Client(stub, 1, 30).IssueTokenAsync().GetAwaiter().GetResult();
            return (r.Outcome.Kind == RtmsOutcomeKind.Timeout && watch.Elapsed < TimeSpan.FromSeconds(5),
                $"{r.Outcome} 경과 {watch.Elapsed.TotalSeconds:0.0}초");
        });
        RunNoThrow("클라이언트 본문이 천천히 와도 ①은 전체 제한으로 Timeout", () =>
        {
            using var stub = RawHttpStub.Start(async s => await s.DribbleAsync(200, "application/json", "{\"respCode\":\"000\",\"token\":\"t\"}", 300));
            var r = Client(stub, 1, 30).IssueTokenAsync().GetAwaiter().GetResult();
            return (r.Outcome.Kind == RtmsOutcomeKind.Timeout, r.Outcome.ToString());
        });

        // 4) ③ 무진행 — 헤더·일부 본문 후 멈춤 → Timeout. 조금씩 계속 오면 전체가 제한보다 길어도 완료.
        RunNoThrow("클라이언트 ③ 헤더 후 멈춤 → Timeout(무진행)", () =>
        {
            using var stub = RawHttpStub.Start(async s =>
            {
                await s.WriteRawAsync("HTTP/1.1 200 OK\r\nContent-Type: multipart/form-data; boundary=abc\r\nContent-Length: 1000\r\n\r\n--abc\r\n");
                await Task.Delay(10000, s.Token);
            });
            // 참고: net48 응답 스트림은 헤더와 같이 온 본문 조각(여기서 7바이트)을 다음 소켓 수신 때까지 넘겨주지 않을 수 있다
            // (실측 — 진행률이 0에 머묾). 멈춤 판정에는 영향이 없다(새 바이트가 안 오는 건 같다).
            var r = Client(stub, 30, 1).DownloadAsync("eyJ.test.token", "0104", null).GetAwaiter().GetResult();
            return (r.Outcome.Kind == RtmsOutcomeKind.Timeout && r.Outcome.HttpStatus == 200, r.Outcome.ToString());
        });
        RunNoThrow("클라이언트 ③ 0.3초마다 조금씩(총 ~2.4초, 무진행 1초) → 시간 초과 아님 + 진행률", () =>
        {
            string multipart = "--abc\r\nContent-Disposition: form-data; name=\"respCode\"\r\n\r\n320\r\n--abc--\r\n";
            using var stub = RawHttpStub.Start(async s => await s.DribbleAsync(200, "multipart/form-data; boundary=abc", multipart, 300, chunkBytes: 8));
            int reports = 0;
            long last = -1;
            var progress = new SyncProgress(p => { reports++; last = p.received; });
            var watch = Stopwatch.StartNew();
            var r = Client(stub, 30, 1).DownloadAsync("eyJ.test.token", "0104", progress).GetAwaiter().GetResult();
            return (r.Outcome.Kind == RtmsOutcomeKind.Rejected && r.Outcome.RespCode == "320" && watch.Elapsed > TimeSpan.FromSeconds(1.5)
                    && reports > 3 && last == Encoding.ASCII.GetByteCount(multipart),
                $"{r.Outcome} 경과 {watch.Elapsed.TotalSeconds:0.0}초 보고 {reports}회 마지막 {last}");
        });

        // 5) 끊김 — Content-Length보다 적게 보내고 닫음 → NetworkError.
        RunNoThrow("클라이언트 Content-Length보다 적게 받고 끊김 → NetworkError", () =>
        {
            using var stub = RawHttpStub.Start(async s =>
                await s.WriteRawAsync("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 100\r\nConnection: close\r\n\r\n{\"respCode\":\"000\""));
            var r = Client(stub, 3, 3).IssueTokenAsync().GetAwaiter().GetResult();
            return (r.Outcome.Kind == RtmsOutcomeKind.NetworkError && !r.Outcome.ServerAnswered, r.Outcome.ToString());
        });

        // 6) 크기 상한 — 선언 크기 초과 / 선언 없이 받다가 초과.
        RunNoThrow("클라이언트 ③ Content-Length > 상한 → Malformed(받지 않음)", () =>
        {
            using var stub = RawHttpStub.Start(async s =>
                await s.WriteRawAsync("HTTP/1.1 200 OK\r\nContent-Type: multipart/form-data; boundary=abc\r\nContent-Length: 5000\r\n\r\n"));
            var r = new RtmsClient(stub.BaseUrl, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3), 1000)
                .DownloadAsync("eyJ.test.token", "0104", null).GetAwaiter().GetResult();
            return (r.Outcome.Kind == RtmsOutcomeKind.Malformed && r.Outcome.Detail!.Contains("상한"), r.Outcome.ToString());
        });
        RunNoThrow("클라이언트 ③ 길이 선언 없이 상한 넘게 받음 → Malformed(중단)", () =>
        {
            using var stub = RawHttpStub.Start(async s =>
            {
                await s.WriteRawAsync("HTTP/1.1 200 OK\r\nContent-Type: multipart/form-data; boundary=abc\r\nConnection: close\r\n\r\n");
                await s.WriteRawAsync(new string('x', 3000));
            });
            var r = new RtmsClient(stub.BaseUrl, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3), 1000)
                .DownloadAsync("eyJ.test.token", "0104", null).GetAwaiter().GetResult();
            return (r.Outcome.Kind == RtmsOutcomeKind.Malformed && r.Outcome.Detail!.Contains("상한"), r.Outcome.ToString());
        });

        // 7) 외부 취소 — Timeout이 아니라 OperationCanceledException.
        bool canceledThrown = false;
        string cancelDetail = "예외 없음";
        try
        {
            using var stub = RawHttpStub.Start(async s => await Task.Delay(10000, s.Token));
            using var external = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            var r = Client(stub, 10, 10).IssueTokenAsync(external.Token).GetAwaiter().GetResult();
            cancelDetail = "결과로 돌아옴: " + r.Outcome;
        }
        catch (OperationCanceledException)
        {
            canceledThrown = true;
        }
        catch (Exception ex)
        {
            cancelDetail = $"{ex.GetType().Name}: {ex.Message}";
        }
        Check("클라이언트 외부 취소 → OperationCanceledException(Timeout 아님)", canceledThrown, cancelDetail);

        // 8) CP1 M-1 — ① 응답이 형식 오류·성공일 때 실제 클라이언트를 돌린 뒤 로그 파일에 토큰 원문이 없는지.
        RunTokenLogLeakCase();
    }

    /// <summary>
    /// 루프백으로 <see cref="RtmsClient.IssueTokenAsync"/>를 네 번(respCode 없는 토큰 JSON / 깨진 JSON에 따옴표 없는 토큰 /
    /// text/plain에 토큰 / 정상 발급) 돌린 뒤, 그동안 로그 파일에 덧붙은 부분에 토큰 원문(이번 실행마다 새로 만든 값)이 없는지 본다.
    /// </summary>
    private static void RunTokenLogLeakCase()
    {
        string unique = Guid.NewGuid().ToString("N");
        string token = "eyJhbGciOiJIUzI1NiJ9.eyJ" + unique + ".c2ln" + unique;
        string logPath = System.IO.Path.Combine(LogPaths.LogDirectory, LogPaths.BuildFileName(DateTime.Now));
        long startLength = System.IO.File.Exists(logPath) ? new System.IO.FileInfo(logPath).Length : 0;

        var bodies = new (string contentType, string body, RtmsOutcomeKind expected)[]
        {
            ("application/json;charset=UTF-8", "{\"respMessage\":\"정상 완료\",\"token\":\"" + token + "\"}", RtmsOutcomeKind.Malformed),
            ("application/json;charset=UTF-8", "{\"respCode\":\"000\",\"token\":" + token + "}", RtmsOutcomeKind.Malformed),
            ("text/plain;charset=UTF-8", "오류 token=" + token, RtmsOutcomeKind.Malformed),
            ("application/json;charset=UTF-8", "{\"respCode\":\"000\",\"respMessage\":\"정상 완료\",\"token\":\"" + token + "\",\"expireDatetime\":\"20261102121000\"}", RtmsOutcomeKind.Success),
            // CP2 L-4 — 거절 응답은 본문 앞부분을 로그에 남긴다(토큰 가림). CP2 L-2 — Bearer 불투명 토큰.
            ("application/json;charset=UTF-8", "{\"respCode\":\"900\",\"respMessage\":\"우리 원 단말기 아님\",\"token\":\"" + token + "\"}", RtmsOutcomeKind.Rejected),
            ("text/html;charset=UTF-8", "<html><pre>Authorization: Bearer OPQ" + unique + "</pre></html>", RtmsOutcomeKind.Malformed),
        };

        bool kindsOk = true;
        string kinds = string.Empty;
        foreach (var (contentType, body, expected) in bodies)
        {
            try
            {
                using var stub = RawHttpStub.Start(async s => await s.WriteHttpAsync(200, contentType, body));
                var r = Client(stub, 3, 3).IssueTokenAsync().GetAwaiter().GetResult();
                kindsOk &= r.Outcome.Kind == expected && (expected != RtmsOutcomeKind.Success || r.Value?.Token == token);
                kinds += r.Outcome.Kind + " ";
            }
            catch (Exception ex)
            {
                kindsOk = false;
                kinds += ex.GetType().Name + " ";
            }
        }

        string appended;
        using (var stream = new System.IO.FileStream(logPath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite))
        {
            stream.Seek(startLength, System.IO.SeekOrigin.Begin);
            using var reader = new System.IO.StreamReader(stream, Encoding.UTF8);
            appended = reader.ReadToEnd();
        }

        bool leaked = appended.Contains(unique);
        bool rejectedLogged = appended.Split('\n').Any(line =>
            line.Contains("결과=Rejected respCode=900") && line.Contains("본문앞부분=\"") && line.Contains("eyJhbGciOi…"));
        Check("클라이언트 ① 형식 오류·거절·성공 후 로그 파일에 토큰 원문 없음 + 거절 본문 앞부분 기록",
            kindsOk && !leaked && appended.Contains("eyJhbGciOi…") && rejectedLogged,
            $"결과={kinds.Trim()}, 원문 노출={(leaked ? "있음" : "없음")}, 거절 본문 기록={(rejectedLogged ? "있음" : "없음")}, 덧붙은 로그 {appended.Length}자");
    }

    private static RtmsClient Client(RawHttpStub stub, double requestSeconds, double noProgressSeconds) =>
        new(stub.BaseUrl, TimeSpan.FromSeconds(requestSeconds), TimeSpan.FromSeconds(noProgressSeconds), RtmsClient.DefaultMaxDownloadBytes);

    private static int GetUnusedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void RunNoThrow(string name, Func<(bool ok, string detail)> body)
    {
        try
        {
            var (ok, detail) = body();
            Check(name, ok, detail);
        }
        catch (Exception ex)
        {
            Check(name, false, $"예외 발생 {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void Check(string name, bool condition, string detail)
    {
        if (condition)
        {
            _passed++;
            FileLogger.Info($"{Prefix} [{name}] 통과");
        }
        else
        {
            _failed++;
            FileLogger.Error(LogCategory.App, $"{Prefix} ★ [{name}] 실패 — {detail}");
        }
    }

    /// <summary>스레드 전환 없이 바로 호출되는 IProgress(Progress&lt;T&gt;는 SynchronizationContext로 넘겨 검사 시점이 어긋난다).</summary>
    private sealed class SyncProgress : IProgress<(long received, long? total)>
    {
        private readonly Action<(long received, long? total)> _handler;
        internal SyncProgress(Action<(long received, long? total)> handler) => _handler = handler;
        public void Report((long received, long? total) value) => _handler(value);
    }

    /// <summary>
    /// 루프백 원시 TCP 응답기 — 연결 하나를 받아 요청 헤더(+Content-Length 본문)를 읽은 뒤 스크립트대로 응답 바이트를 쓴다.
    /// 시간 초과·끊김 같은 비정상 모양을 만들기 위한 검사 전용이며 HTTP 서버가 아니다.
    /// </summary>
    private sealed class RawHttpStub : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private NetworkStream? _stream;
        private volatile string? _requestLine;

        private RawHttpStub(TcpListener listener) => _listener = listener;

        /// <summary>받은 요청의 첫 줄(예: <c>GET /경로?쿼리 HTTP/1.1</c>) — 스크립트가 응답을 쓰기 전에 채워진다. 받기 전이면 null.</summary>
        internal string? RequestLine => _requestLine;

        internal string BaseUrl => "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;

        internal CancellationToken Token => _cts.Token;

        internal static RawHttpStub Start(Func<RawHttpStub, Task> script)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var stub = new RawHttpStub(listener);
            Task.Run(async () =>
            {
                try
                {
                    using TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    stub._stream = client.GetStream();
                    stub._requestLine = await ReadRequestAsync(stub._stream).ConfigureAwait(false);
                    await script(stub).ConfigureAwait(false);
                    await stub._stream.FlushAsync().ConfigureAwait(false);
                    client.Client.Shutdown(SocketShutdown.Send);
                }
                catch
                {
                    // 검사 종료(Dispose)·클라이언트 끊김 — 무시.
                }
            });
            return stub;
        }

        internal Task WriteRawAsync(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            return _stream!.WriteAsync(bytes, 0, bytes.Length, _cts.Token);
        }

        internal Task WriteHttpAsync(int status, string contentType, string body)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            return WriteRawAsync($"HTTP/1.1 {status} X\r\nContent-Type: {contentType}\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n{body}");
        }

        /// <summary>헤더를 보낸 뒤 본문을 <paramref name="chunkBytes"/>씩 <paramref name="delayMs"/>마다 보낸다.</summary>
        internal async Task DribbleAsync(int status, string contentType, string body, int delayMs, int chunkBytes = 4)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            await WriteRawAsync($"HTTP/1.1 {status} X\r\nContent-Type: {contentType}\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
            for (int offset = 0; offset < bodyBytes.Length; offset += chunkBytes)
            {
                await Task.Delay(delayMs, _cts.Token);
                int count = Math.Min(chunkBytes, bodyBytes.Length - offset);
                await _stream!.WriteAsync(bodyBytes, offset, count, _cts.Token);
                await _stream.FlushAsync(_cts.Token);
            }
        }

        /// <summary>요청 헤더(+본문)를 읽고 요청 첫 줄을 돌려준다. 헤더 끝 전에 끊기면 null.</summary>
        private static async Task<string?> ReadRequestAsync(NetworkStream stream)
        {
            var header = new StringBuilder();
            var one = new byte[1];
            while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                if (await stream.ReadAsync(one, 0, 1).ConfigureAwait(false) == 0)
                    return null;
                header.Append((char)one[0]);
            }

            foreach (string line in header.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(line.Substring(15).Trim(), out int length))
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

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }
}
