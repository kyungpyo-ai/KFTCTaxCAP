using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KFTCTaxCAP.Protocol.Rtms;

namespace KFTCTaxCAP.Services.Diagnostics;

/// <summary>
/// Phase 46 P46-1 전용 오프라인 셀프테스트(docs/app_update/development_plan.md P46-1 완료 조건, <c>--rtms-test self</c>) —
/// <c>Protocol/Rtms/</c>의 버전 변환·multipart 파서·응답 판별·JSON 읽기/쓰기를 네트워크·창 없이 검증한다. 다른 <c>*SelfTest</c>와
/// 같은 <c>Check(...)</c> + <see cref="FileLogger"/> 통과/실패 로그 방식이며 WPF Application 없이 돈다(리플렉션 실행 가능).
///
/// <para>multipart 본문은 서버 샘플(<c>docs/app_update/api/tms api 통신 샘플 (1).txt</c>)의 <b>구조</b>를 그대로 재현한다 — 경계
/// 32자/33자, 파트 헤더 순서 <c>Content-Disposition</c> → <c>Content-Type</c> → <c>Content-Length</c>, 파트 Content-Length = UTF-8
/// 바이트 수, 끝 경계. 샘플의 zip 바이트는 글자 복사로 깨져 있어 쓰지 않고, 대신 경계 조각을 일부러 넣은 임의 바이트를 쓴다.</para>
/// </summary>
internal static class RtmsProtocolSelfTest
{
    private const string Prefix = "[rtms-test self]";

    /// <summary>샘플 (1) 다운로드 성공 응답의 경계(32자).</summary>
    private const string SuccessBoundary = "mS2YEzc9HvYMFqs7TVeOV2OW0sfklPYK";

    /// <summary>샘플 (1) "파일없을때" 응답의 경계(33자).</summary>
    private const string ErrorBoundary = "pvWV9id0NU2KtEGyjNG8mCtPbJjzDPy3U";

    private const string SampleFileName = "LOG20261021_fad61e34.zip";
    private const int SampleFileLength = 19576;

    /// <summary>샘플 (1) ② 버전 확인 응답 JSON 원문(서버 Swagger 출력 그대로).</summary>
    private const string SampleVersionJson = @"{
  ""respCode"": ""000"",
  ""respMessage"": ""정상 완료"",
  ""latestProgVerCode"": ""0104"",
  ""progTypeName"": ""국세 베리어프리"",
  ""updateList"": [
    {
      ""progVerCode"": ""0102"",
      ""progSummary"": ""KFTCTaxCAP 102 버전 개요 TEST 2"",
      ""progDetail"": ""- KFTCTaxCAP 102 버전 설명 Test1\r\n- KFTCTaxCAP 102 버전 설명 Test2\r\n- KFTCTaxCAP 102 버전 설명 Test3""
    },
    {
      ""progVerCode"": ""0103"",
      ""progSummary"": ""KFTCTaxCAP 103 버전 개요 TEST 3"",
      ""progDetail"": ""- KFTCTaxCAP 103 버전 설명 Test1\r\n- KFTCTaxCAP 103 버전 설명 Test2\r\n- KFTCTaxCAP 103 버전 설명 Test3""
    },
    {
      ""progVerCode"": ""0104"",
      ""progSummary"": ""KFTCTaxCAP 104 버전 개요 TEST 4"",
      ""progDetail"": ""- KFTCTaxCAP 104 버전 설명 Test1\r\n- KFTCTaxCAP 104 버전 설명 Test2\r\n- KFTCTaxCAP 104 버전 설명 Test3\r\n- KFTCTaxCAP 104 버전 설명 Test4""
    }
  ]
}";

    private const string JsonContentType = "application/json;charset=UTF-8";

    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static int _passed;
    private static int _failed;

    internal static bool RunAll()
    {
        _passed = 0;
        _failed = 0;

        int before = _failed;
        RunVersionCases();
        bool versionOk = _failed == before;

        before = _failed;
        RunMultipartCases();
        bool multipartOk = _failed == before;

        before = _failed;
        RunClassifierCases();
        bool classifierOk = _failed == before;

        before = _failed;
        RunRequestCases();
        bool requestOk = _failed == before;

        before = _failed;
        RunSecretAndLengthCases();
        bool secretOk = _failed == before;

        before = _failed;
        RunBrokenJsonCases();
        bool brokenJsonOk = _failed == before;

        bool allPassed = _failed == 0;
        FileLogger.Info(
            $"{Prefix} [Phase46 P46-1 Protocol/Rtms] 완료 — " +
            $"버전={(versionOk ? "통과" : "실패")}, multipart={(multipartOk ? "통과" : "실패")}, 가림·길이={(secretOk ? "통과" : "실패")}, " +
            $"깨진JSON(P50-2)={(brokenJsonOk ? "통과" : "실패")}, " +
            $"판별={(classifierOk ? "통과" : "실패")}, 요청={(requestOk ? "통과" : "실패")}, " +
            $"검사 {_passed + _failed}건(통과 {_passed}, 실패 {_failed}), 종합={(allPassed ? "통과" : "실패")}");
        return allPassed;
    }

    // ------------------------------------------------------------------
    // 버전 변환 — PRD §2
    // ------------------------------------------------------------------

    private static void RunVersionCases()
    {
        foreach (var (display, code, major, minor, patch) in new[]
                 {
                     ("1.0.1", "0101", 1, 0, 1),
                     ("1.2.3", "0123", 1, 2, 3),
                     ("12.0.3", "1203", 12, 0, 3),
                     ("0.0.0", "0000", 0, 0, 0),
                 })
        {
            Check($"버전 ToCode({major},{minor},{patch})", RtmsVersion.ToCode(major, minor, patch) == code, $"기대 {code}");
            bool displayOk = RtmsVersion.TryParseDisplay(display, out RtmsVersion fromDisplay);
            Check($"버전 화면→코드 {display}", displayOk && fromDisplay.ToCode() == code,
                $"기대 {code}, 실제 {(displayOk ? fromDisplay.ToCode() : "(거부)")}");
            bool codeOk = RtmsVersion.TryParseCode(code, out RtmsVersion fromCode);
            Check($"버전 코드→화면 {code}", codeOk && fromCode.ToDisplay() == display,
                $"기대 {display}, 실제 {(codeOk ? fromCode.ToDisplay() : "(거부)")}");
        }

        foreach (string bad in new[] { "1.10.0", "1.0", "a.b.c", "100.0.0", "1. 0.1", "1.0.1.0", "", "１.0.1" })
            Check($"버전 화면 거부 \"{bad}\"", !RtmsVersion.TryParseDisplay(bad, out _), "거부돼야 함");
        Check("버전 화면 앞뒤 공백 허용 \" 1.0.1 \"",
            RtmsVersion.TryParseDisplay(" 1.0.1 ", out RtmsVersion trimmed) && trimmed.ToCode() == "0101", "기대 0101");

        foreach (string bad in new[] { "012", "01234", "01a4", " 0101", "0101 ", "-101", "０１０１" })
            Check($"버전 코드 거부 \"{bad}\"", !RtmsVersion.TryParseCode(bad, out _), "거부돼야 함");
        Check("버전 코드 거부 null", !RtmsVersion.TryParseCode(null, out _), "거부돼야 함");

        Check("버전 ToCode(1,10,0) 범위 밖 예외", Throws(() => RtmsVersion.ToCode(1, 10, 0)), "ArgumentOutOfRangeException");
        Check("버전 ToCode(100,0,0) 범위 밖 예외", Throws(() => RtmsVersion.ToCode(100, 0, 0)), "ArgumentOutOfRangeException");

        Check("버전 앱 버전 진입점 1.0.1 → 0101",
            RtmsVersion.TryFromAppVersion("1.0.1", out RtmsVersion app) && app.ToCode() == "0101", "기대 0101");
        RtmsVersion.TryParseCode("0104", out RtmsVersion v104);
        RtmsVersion.TryParseCode("0101", out RtmsVersion v101);
        RtmsVersion.TryParseCode("1000", out RtmsVersion v1000);
        Check("버전 비교 0104 > 0101 · 1000 > 0104", v104 > v101 && v1000 > v104 && v101 < v104 && v104 == new RtmsVersion(1, 0, 4),
            "비교 연산 불일치");
    }

    // ------------------------------------------------------------------
    // multipart — PRD §3.4, 샘플 (1) 구조
    // ------------------------------------------------------------------

    private static void RunMultipartCases()
    {
        byte[] file = BuildTrickyFile(SuccessBoundary);
        string hash = Sha256Hex(file, 0, file.Length);

        Check("multipart 준비 — '정상 완료' UTF-8 = 13바이트", Utf8.GetByteCount("정상 완료") == 13, "샘플 Content-Length 13");
        Check("multipart 준비 — 오류 메시지 UTF-8 = 33바이트", Utf8.GetByteCount("프로그램 버전 정보 없음") == 33, "샘플 Content-Length 33");
        Check("multipart 준비 — 경계 길이 32/33", SuccessBoundary.Length == 32 && ErrorBoundary.Length == 33, "샘플 경계 길이");

        List<SamplePart> successParts = SuccessParts(file, hash);
        string ct = "multipart/form-data; boundary=" + SuccessBoundary;

        // 1) 샘플 구조 그대로(\r\n, 순서 그대로, 끝 경계 + \r\n).
        byte[] body = BuildMultipart(SuccessBoundary, "\r\n", successParts, closeBoundary: true);
        bool parsed = MultipartReader.TryParse(body, body.Length, ct, out MultipartBody? mp, out string? error);
        Check("multipart 샘플 구조 파싱", parsed && mp!.Parts.Count == 6, $"오류={error}, 파트={mp?.Parts.Count}");
        if (parsed)
        {
            Check("multipart 파트 이름·순서",
                string.Join(",", mp!.Parts.Select(p => p.Name)) == "respCode,respMessage,fileAttachment,fileLength,fileDisposition,fileProgHash",
                mp.Describe());
            Check("multipart 선언 Content-Length = 경계 기준 길이(전 파트)", mp.Parts.All(p => !p.IsLengthMismatch), mp.Describe());
            Check("multipart 텍스트 파트 값",
                mp.GetText("respCode") == "000" && mp.GetText("respMessage") == "정상 완료" && mp.GetText("fileLength") == "19576"
                && mp.GetText("fileDisposition") == SampleFileName && mp.GetText("fileProgHash") == hash,
                $"respCode={mp.GetText("respCode")}, respMessage={mp.GetText("respMessage")}");
            MultipartPart? filePart = mp.Find("fileAttachment");
            Check("multipart 파일 파트 filename·Content-Type",
                filePart?.FileName == SampleFileName && filePart.ContentType == "application/zip",
                $"filename={filePart?.FileName}, ct={filePart?.ContentType}");
        }
        CheckDownloadSuccess("multipart 샘플 구조", body, ct, file, hash);

        // 2) 오류 응답(경계 33자, 320 + 33바이트 메시지, 파트 2개).
        byte[] errorBody = BuildMultipart(ErrorBoundary, "\r\n", new List<SamplePart>
        {
            SamplePart.Text("respCode", "320"),
            SamplePart.Text("respMessage", "프로그램 버전 정보 없음"),
        }, closeBoundary: true);
        string errorCt = "multipart/form-data; boundary=" + ErrorBoundary;
        bool errorParsed = MultipartReader.TryParse(errorBody, errorBody.Length, errorCt, out MultipartBody? errorMp, out error);
        Check("multipart 오류 응답 파싱(경계 33자, 파트 2개)",
            errorParsed && errorMp!.Parts.Count == 2 && errorMp.Find("respMessage")?.Length == 33 && !errorMp.Find("respMessage")!.IsLengthMismatch,
            $"오류={error}, {errorMp?.Describe()}");
        RtmsResult<DownloadParts> errorResult = RtmsResponseClassifier.ClassifyDownload(200, errorCt, errorBody, errorBody.Length);
        Check("multipart 오류 응답 → Rejected 320",
            errorResult.Outcome.Kind == RtmsOutcomeKind.Rejected && errorResult.Outcome.RespCode == "320"
            && errorResult.Outcome.RespMessage == "프로그램 버전 정보 없음" && errorResult.Value is null
            && errorResult.Outcome.ServerAnswered,
            errorResult.Outcome.ToString());

        // 3) boundary 표기 변형 — 따옴표, 매개변수 순서·대소문자.
        CheckDownloadSuccess("multipart boundary 따옴표", body, $"multipart/form-data; boundary=\"{SuccessBoundary}\"", file, hash);
        CheckDownloadSuccess("multipart boundary 순서·대소문자", body, $"Multipart/Form-Data; charset=UTF-8; BOUNDARY={SuccessBoundary}", file, hash);
        CheckDownloadSuccess("multipart boundary 따옴표 + 뒤 매개변수", body, $"multipart/form-data;boundary=\"{SuccessBoundary}\";charset=UTF-8", file, hash);

        // 4) \n 줄바꿈만 쓴 본문.
        byte[] lfBody = BuildMultipart(SuccessBoundary, "\n", successParts, closeBoundary: true);
        CheckDownloadSuccess("multipart \\n 줄바꿈 본문", lfBody, ct, file, hash);

        // 5) 파트 순서 뒤섞음.
        var shuffled = new List<SamplePart> { successParts[5], successParts[2], successParts[3], successParts[0], successParts[4], successParts[1] };
        byte[] shuffledBody = BuildMultipart(SuccessBoundary, "\r\n", shuffled, closeBoundary: true);
        CheckDownloadSuccess("multipart 파트 순서 뒤섞음", shuffledBody, ct, file, hash);

        // 6) 끝 경계 뒤 줄바꿈 없음(정상).
        byte[] noTrailing = BuildMultipart(SuccessBoundary, "\r\n", successParts, closeBoundary: true, trailingNewline: false);
        CheckDownloadSuccess("multipart 끝 경계 뒤 줄바꿈 없음", noTrailing, ct, file, hash);

        // 7) 잘린 응답 → Malformed.
        byte[] cutInFile = Slice(body, body.Length / 2);
        CheckMalformedDownload("multipart 잘림 — 파일 파트 중간", cutInFile, ct);
        byte[] noClose = BuildMultipart(SuccessBoundary, "\r\n", successParts, closeBoundary: false);
        CheckMalformedDownload("multipart 잘림 — 끝 경계 없음", noClose, ct);
        byte[] closeWithoutDashes = Slice(body, body.Length - 4); // "...\r\n--{boundary}" 까지만(끝의 "--\r\n" 없음)
        CheckMalformedDownload("multipart 잘림 — 마지막 경계 뒤 '--' 없음", closeWithoutDashes, ct);
        CheckMalformedDownload("multipart 잘림 — 첫 파트 헤더 중", Slice(body, SuccessBoundary.Length + 20), ct);
        CheckMalformedDownload("multipart Content-Type에 boundary 없음", body, "multipart/form-data");
        CheckMalformedDownload("multipart 경계 불일치", body, "multipart/form-data; boundary=" + ErrorBoundary);

        // 8) respCode 000인데 파일 파트 누락 → Malformed.
        byte[] missingFile = BuildMultipart(SuccessBoundary, "\r\n",
            successParts.Where(p => p.Name != "fileAttachment").ToList(), closeBoundary: true);
        CheckMalformedDownload("multipart 000 + fileAttachment 누락", missingFile, ct);
        RtmsOutcome missingOutcome = RtmsResponseClassifier.ClassifyDownload(200, ct, missingFile, missingFile.Length).Outcome;
        Check("multipart 파트 누락 → 미리보기 대신 '파트 요약으로 대체' 표기(CP1 L-3)",
            missingOutcome.BodyPreview is null && missingOutcome.BodyPreviewNote == RtmsResponseClassifier.PreviewNoteReplacedByParts
            && missingOutcome.Detail!.Contains("받은 파트"),
            $"{missingOutcome} 표기={missingOutcome.BodyPreviewNote}");

        // 9) 선언 Content-Length가 실제와 다름 → 판정은 그대로(경계 기준), 불일치 표시만.
        var lyingParts = new List<SamplePart>(successParts);
        lyingParts[1] = SamplePart.Text("respMessage", "정상 완료", declaredLengthOverride: 99);
        byte[] lyingBody = BuildMultipart(SuccessBoundary, "\r\n", lyingParts, closeBoundary: true);
        RtmsResult<DownloadParts> lying = RtmsResponseClassifier.ClassifyDownload(200, ct, lyingBody, lyingBody.Length);
        Check("multipart 선언 길이 불일치 → Success + 불일치 표시",
            lying.Outcome.IsSuccess && lying.Multipart?.Find("respMessage")?.IsLengthMismatch == true
            && lying.Multipart.Describe().Contains("불일치"),
            $"{lying.Outcome} / {lying.Multipart?.Describe()}");

        // 10) 버퍼 뒤에 남는 바이트(length < body.Length)는 보지 않는다.
        byte[] padded = new byte[body.Length + 64];
        System.Buffer.BlockCopy(body, 0, padded, 0, body.Length);
        CheckDownloadSuccess("multipart length < 버퍼 크기", padded, ct, file, hash, body.Length);
    }

    private static void CheckDownloadSuccess(string name, byte[] body, string contentType, byte[] expectedFile, string expectedHash, int? length = null)
    {
        int len = length ?? body.Length;
        RtmsResult<DownloadParts> result = RtmsResponseClassifier.ClassifyDownload(200, contentType, body, len);
        if (!result.Outcome.IsSuccess || result.Value is null)
        {
            Check(name + " → Success", false, result.Outcome.ToString());
            return;
        }

        ArraySegment<byte> seg = result.Value.File;
        bool sameLength = seg.Count == expectedFile.Length;
        bool sameBytes = sameLength && BytesEqual(seg, expectedFile);
        string actualHash = Sha256Hex(seg.Array!, seg.Offset, seg.Count);
        Check(name + " → Success · 파일 길이·바이트·SHA-256 일치",
            sameLength && sameBytes && actualHash == expectedHash && result.Value.FileHash == expectedHash
            && result.Value.FileLength == SampleFileLength.ToString() && result.Value.FileName == SampleFileName,
            $"길이 기대 {expectedFile.Length} 실제 {seg.Count}, 바이트 {(sameBytes ? "같음" : "다름")}, 해시 {actualHash}, " +
            $"FileLength={result.Value.FileLength}, FileName={result.Value.FileName}");
        Check(name + " · 파일 파트 복사 없음(원본 버퍼 참조)", ReferenceEquals(seg.Array, body), "ArraySegment.Array가 원본이 아님");
    }

    private static void CheckMalformedDownload(string name, byte[] body, string contentType)
    {
        RtmsResult<DownloadParts> result = RtmsResponseClassifier.ClassifyDownload(200, contentType, body, body.Length);
        Check(name + " → Malformed",
            result.Outcome.Kind == RtmsOutcomeKind.Malformed && result.Value is null && !result.Outcome.ServerAnswered
            && !string.IsNullOrEmpty(result.Outcome.Detail),
            result.Outcome.ToString());
    }

    // ------------------------------------------------------------------
    // 응답 판별 — PRD §3.1.1
    // ------------------------------------------------------------------

    private static void RunClassifierCases()
    {
        // ② 샘플 JSON → Success + 목록 3개.
        RtmsResult<VersionResponse> version = ClassifyVersion(200, JsonContentType, SampleVersionJson);
        VersionResponse? v = version.Value;
        Check("판별 샘플 ② JSON → Success + 목록 3개",
            version.Outcome.IsSuccess && v is not null && v.Updates.Count == 3 && v.LatestVerCode == "0104"
            && v.LatestVersion.ToDisplay() == "1.0.4" && v.ProgTypeName == "국세 베리어프리"
            && version.Outcome.RespMessage == "정상 완료",
            $"{version.Outcome}, 목록={v?.Updates.Count}");
        if (v is not null)
        {
            Check("판별 샘플 ② 내림차순 정렬 0104,0103,0102",
                string.Join(",", v.GetUpdatesNewestFirst().Select(e => e.VerCode)) == "0104,0103,0102"
                && string.Join(",", v.Updates.Select(e => e.VerCode)) == "0102,0103,0104",
                string.Join(",", v.GetUpdatesNewestFirst().Select(e => e.VerCode)));
            Check("판별 샘플 ② progDetail 줄 수 3·3·4",
                string.Join(",", v.Updates.Select(e => e.DetailLines.Count)) == "3,3,4"
                && v.Updates[0].Summary == "KFTCTaxCAP 102 버전 개요 TEST 2",
                string.Join(",", v.Updates.Select(e => e.DetailLines.Count)));
        }

        // HTTP 상태는 판정에 쓰지 않는다.
        Check("판별 HTTP 500 + respCode 000 → Success(HTTP 상태 무시)",
            ClassifyVersion(500, JsonContentType, SampleVersionJson).Outcome.IsSuccess, "HTTP 상태로 판정함");
        Check("판별 application/problem+json 인식",
            Classify(200, "application/problem+json", "{\"respCode\":\"000\"}").Kind == RtmsOutcomeKind.Success, "+json 미인식");

        // ① 토큰 성공 · 토큰 누락.
        byte[] tokenBody = Utf8.GetBytes(
            "{\"respCode\":\"000\",\"respMessage\":\"정상 완료\",\"token\":\"eyJhbGciOiJIUzI1NiJ9.test.sig\",\"expireDatetime\":\"20261102121000\"}");
        RtmsResult<TokenResponse> token = RtmsResponseClassifier.ClassifyToken(200, JsonContentType, tokenBody, tokenBody.Length);
        Check("판별 ① 토큰 JSON → Success + token",
            token.Outcome.IsSuccess && token.Value?.Token == "eyJhbGciOiJIUzI1NiJ9.test.sig" && token.Value.ExpireDatetime == "20261102121000",
            token.Outcome.ToString());
        byte[] noToken = Utf8.GetBytes("{\"respCode\":\"000\",\"respMessage\":\"정상 완료\"}");
        RtmsResult<TokenResponse> noTokenResult = RtmsResponseClassifier.ClassifyToken(200, JsonContentType, noToken, noToken.Length);
        Check("판별 ① 000 + token 누락 → Malformed(respCode는 남김)",
            noTokenResult.Outcome.Kind == RtmsOutcomeKind.Malformed && noTokenResult.Value is null && noTokenResult.Outcome.RespCode == "000",
            noTokenResult.Outcome.ToString());
        byte[] notOurs = Utf8.GetBytes("{\"respCode\":\"900\",\"respMessage\":\"우리 원 단말기 아님\"}");
        RtmsResult<TokenResponse> notOursResult = RtmsResponseClassifier.ClassifyToken(200, JsonContentType, notOurs, notOurs.Length);
        Check("판별 ① 900 → Rejected", notOursResult.Outcome.Kind == RtmsOutcomeKind.Rejected && notOursResult.Outcome.RespCode == "900",
            notOursResult.Outcome.ToString());

        // 토큰 오류 JSON(가상 코드) — ③ 다운로드라도 JSON으로 온다.
        byte[] tokenError = Utf8.GetBytes("{\"respCode\":\"901\",\"respMessage\":\"토큰이 만료되었습니다(가상)\"}");
        RtmsResult<DownloadParts> tokenErrorResult = RtmsResponseClassifier.ClassifyDownload(401, JsonContentType, tokenError, tokenError.Length);
        Check("판별 ③ 토큰 오류 JSON(가상 901, HTTP 401) → Rejected",
            tokenErrorResult.Outcome.Kind == RtmsOutcomeKind.Rejected && tokenErrorResult.Outcome.RespCode == "901"
            && tokenErrorResult.Outcome.HttpStatus == 401 && tokenErrorResult.Value is null,
            tokenErrorResult.Outcome.ToString());

        // text/plain 파라미터 오류(실측 문구) → Malformed + 원문 앞부분.
        const string plainText = "요청하신 작업을 진행하는 중 내부 오류가 발생했습니다.";
        RtmsOutcome plain = Classify(200, "text/plain;charset=UTF-8", plainText);
        Check("판별 text/plain \"요청하신 작업을…\" → Malformed + 원문",
            plain.Kind == RtmsOutcomeKind.Malformed && plain.BodyPreview == plainText && plain.RespCode is null,
            $"{plain} 미리보기={plain.BodyPreview}");
        RtmsOutcome plainNoCharset = Classify(200, "text/plain", plainText);
        Check("판별 text/plain(charset 없음) → UTF-8로 미리보기", plainNoCharset.BodyPreview == plainText, plainNoCharset.BodyPreview ?? "(null)");

        // HTML 500.
        const string html = "<!DOCTYPE html><html><head><title>500 Internal Server Error</title></head><body><h1>Whitelabel Error Page</h1></body></html>";
        RtmsOutcome htmlOutcome = Classify(500, "text/html;charset=UTF-8", html);
        Check("판별 HTML 500 → Malformed",
            htmlOutcome.Kind == RtmsOutcomeKind.Malformed && htmlOutcome.HttpStatus == 500 && htmlOutcome.BodyPreview!.StartsWith("<!DOCTYPE html>"),
            htmlOutcome.ToString());

        // 빈 본문 404 (null, 0바이트 두 경우).
        RtmsOutcome empty1 = RtmsResponseClassifier.Classify(404, null, null, 0);
        RtmsOutcome empty2 = RtmsResponseClassifier.Classify(404, JsonContentType, Array.Empty<byte>(), 0);
        Check("판별 빈 본문 404 → Malformed",
            empty1.Kind == RtmsOutcomeKind.Malformed && empty2.Kind == RtmsOutcomeKind.Malformed && empty1.HttpStatus == 404,
            $"{empty1} / {empty2}");

        // JSON인데 respCode 없음(서버 프레임워크 기본 오류 JSON 모양).
        RtmsOutcome noCode = Classify(500, JsonContentType,
            "{\"timestamp\":\"2026-11-02T10:00:00\",\"status\":500,\"error\":\"Internal Server Error\",\"path\":\"/tmstransfer/program/version\"}");
        Check("판별 JSON respCode 없음 → Malformed", noCode.Kind == RtmsOutcomeKind.Malformed && noCode.BodyPreview is not null, noCode.ToString());
        Check("판별 JSON respCode 빈 문자열 → Malformed",
            Classify(200, JsonContentType, "{\"respCode\":\"\",\"respMessage\":\"x\"}").Kind == RtmsOutcomeKind.Malformed, "빈 respCode");
        Check("판별 JSON 깨짐 → Malformed",
            Classify(200, JsonContentType, "{\"respCode\":\"000\",").Kind == RtmsOutcomeKind.Malformed, "깨진 JSON");
        Check("판별 JSON 최상위 배열 → Malformed",
            Classify(200, JsonContentType, "[{\"respCode\":\"000\"}]").Kind == RtmsOutcomeKind.Malformed, "최상위 배열");

        // latestProgVerCode="1.04" → Malformed, updateList 항목 버전 3자리 → Malformed.
        RtmsResult<VersionResponse> badLatest = ClassifyVersion(200, JsonContentType,
            SampleVersionJson.Replace("\"latestProgVerCode\": \"0104\"", "\"latestProgVerCode\": \"1.04\""));
        Check("판별 latestProgVerCode=\"1.04\" → Malformed",
            badLatest.Outcome.Kind == RtmsOutcomeKind.Malformed && badLatest.Value is null && badLatest.Outcome.Detail!.Contains("1.04"),
            badLatest.Outcome.ToString());
        RtmsResult<VersionResponse> badEntry = ClassifyVersion(200, JsonContentType, SampleVersionJson.Replace("\"progVerCode\": \"0103\"", "\"progVerCode\": \"103\""));
        Check("판별 updateList[1].progVerCode=\"103\" → Malformed(응답 전체)",
            badEntry.Outcome.Kind == RtmsOutcomeKind.Malformed && badEntry.Value is null, badEntry.Outcome.ToString());
        RtmsResult<VersionResponse> noList = ClassifyVersion(200, JsonContentType,
            "{\"respCode\":\"000\",\"respMessage\":\"정상 완료\",\"latestProgVerCode\":\"0101\",\"progTypeName\":\"국세 베리어프리\"}");
        Check("판별 updateList 없음 → Success + 빈 목록",
            noList.Outcome.IsSuccess && noList.Value?.Updates.Count == 0, noList.Outcome.ToString());
        RtmsResult<VersionResponse> rejectedVersion = ClassifyVersion(200, JsonContentType,
            "{\"respCode\":\"310\",\"respMessage\":\"가상 업무 오류\",\"latestProgVerCode\":\"x\"}");
        Check("판별 ② respCode≠000 → Rejected(버전 필드 검사 안 함)",
            rejectedVersion.Outcome.Kind == RtmsOutcomeKind.Rejected && rejectedVersion.Outcome.RespMessage == "가상 업무 오류",
            rejectedVersion.Outcome.ToString());

        // ② 성공인데 multipart로 옴 → Malformed. ③ 성공인데 JSON으로 옴 → Malformed.
        byte[] codeOnlyMultipart = BuildMultipart(SuccessBoundary, "\r\n", new List<SamplePart> { SamplePart.Text("respCode", "000") }, true);
        RtmsResult<VersionResponse> versionAsMultipart = RtmsResponseClassifier.ClassifyVersion(200,
            "multipart/form-data; boundary=" + SuccessBoundary, codeOnlyMultipart, codeOnlyMultipart.Length);
        Check("판별 ② 000이 multipart로 옴 → Malformed", versionAsMultipart.Outcome.Kind == RtmsOutcomeKind.Malformed, versionAsMultipart.Outcome.ToString());
        byte[] okJson = Utf8.GetBytes("{\"respCode\":\"000\",\"respMessage\":\"정상 완료\"}");
        RtmsResult<DownloadParts> downloadAsJson = RtmsResponseClassifier.ClassifyDownload(200, JsonContentType, okJson, okJson.Length);
        Check("판별 ③ 000이 JSON으로 옴 → Malformed", downloadAsJson.Outcome.Kind == RtmsOutcomeKind.Malformed, downloadAsJson.Outcome.ToString());

        // multipart인데 respCode 파트 없음 → Malformed.
        byte[] noCodePart = BuildMultipart(SuccessBoundary, "\r\n", new List<SamplePart> { SamplePart.Text("respMessage", "정상 완료") }, true);
        Check("판별 multipart respCode 파트 없음 → Malformed",
            RtmsResponseClassifier.Classify(200, "multipart/form-data; boundary=" + SuccessBoundary, noCodePart, noCodePart.Length).Kind
            == RtmsOutcomeKind.Malformed, "respCode 없음");

        // 미리보기 200자 제한, 바이너리 본문은 미리보기 없음.
        RtmsOutcome longText = Classify(502, "text/plain;charset=UTF-8", new string('가', 500));
        Check("판별 미리보기 200자 제한", longText.BodyPreview?.Length == RtmsOutcome.BodyPreviewMaxChars, $"길이={longText.BodyPreview?.Length}");
        byte[] binary = BuildTrickyFile(SuccessBoundary);
        RtmsOutcome binaryOutcome = RtmsResponseClassifier.Classify(200, "application/octet-stream", binary, binary.Length);
        Check("판별 바이너리 본문 → Malformed + 미리보기 없음",
            binaryOutcome.Kind == RtmsOutcomeKind.Malformed && binaryOutcome.BodyPreview is null, binaryOutcome.ToString());
        RtmsOutcome noCt = Classify(200, null, "{\"respCode\":\"000\"}");
        Check("판별 Content-Type 없음 → Malformed(JSON 모양이어도)", noCt.Kind == RtmsOutcomeKind.Malformed, noCt.ToString());

        // ④ 모델 없는 판별 + ServerAnswered.
        RtmsOutcome confirm = Classify(200, JsonContentType, "{\"respCode\":\"000\",\"respMessage\":\"정상 완료\"}");
        Check("판별 ④ 000 → Success · ServerAnswered", confirm.IsSuccess && confirm.ServerAnswered, confirm.ToString());
        Check("판별 NetworkError/Timeout → ServerAnswered=false",
            !RtmsOutcome.NetworkError("연결 거부").ServerAnswered && !RtmsOutcome.Timeout("15초").ServerAnswered, "ServerAnswered");
    }

    // ------------------------------------------------------------------
    // 요청 형식 — PRD §3.2~3.5
    // ------------------------------------------------------------------

    private static void RunRequestCases()
    {
        string tokenQuery = RtmsConstants.BuildTokenPathAndQuery("010000160000GIRO", "010000160000GIRO");
        Check("요청 ① 경로·쿼리(스네이크)",
            tokenQuery == "/token/tmstransfer?terminal_product_number=010000160000GIRO&terminal_id=010000160000GIRO", tokenQuery);
        string versionQuery = RtmsConstants.BuildVersionPathAndQuery("0101");
        Check("요청 ② 경로·쿼리(스네이크)",
            versionQuery == "/tmstransfer/program/version?model_code=P92&prog_type_code=1100&prog_ver_code=0101", versionQuery);
        string download = RtmsConstants.BuildDownloadPathAndQuery("0104");
        Check("요청 ③ 경로·쿼리(본문 없음)",
            download == "/tmstransfer/program/download?model_code=P92&prog_type_code=1100&prog_ver_code=0104", download);
        string confirm = RtmsConstants.BuildConfirmPathAndQuery(new ConfirmRequest("1234567890A", "0104", "1234567890", "010000160000GIRO"));
        Check("요청 ④ 경로·쿼리(term_unique_no 철자 그대로)",
            confirm == "/tmstransfer/program/download/confirm?term_unique_no=1234567890A&model_code=P92&prog_type_code=1100&prog_ver_code=0104&reg_no=1234567890&term_no=010000160000GIRO",
            confirm);
        Check("요청 ③ 버전 코드 형식 오류 예외", Throws(() => RtmsConstants.BuildDownloadPathAndQuery("1.0.4")), "ArgumentException");
        Check("요청 ④ term_unique_no 빈 값 예외",
            Throws(() => RtmsConstants.BuildConfirmPathAndQuery(new ConfirmRequest("", "0104", "1234567890", "010000160000GIRO"))), "ArgumentException");
        // 프로그램 구분값(docs/reader_update/development_plan.md 계약 C9) — 앱은 기존 오버로드와 같은 문자열, 리더기는 model_code만 다르다.
        var appConfirm = new ConfirmRequest("1234567890A", "0104", "1234567890", "010000160000GIRO");
        Check("요청 C9 앱 구분값 = P92/1100, 기존 오버로드와 같은 ②③④",
            RtmsProgram.App.ModelCode == "P92" && RtmsProgram.App.ProgTypeCode == "1100" && RtmsProgram.App.IsApp
            && RtmsConstants.BuildVersionPathAndQuery(RtmsProgram.App, "0101") == versionQuery
            && RtmsConstants.BuildDownloadPathAndQuery(RtmsProgram.App, "0104") == download
            && ReferenceEquals(appConfirm.Program, RtmsProgram.App)
            && RtmsConstants.BuildConfirmPathAndQuery(new ConfirmRequest(RtmsProgram.App, "1234567890A", "0104", "1234567890", "010000160000GIRO")) == confirm,
            RtmsProgram.App.ToString());
        RtmsProgram reader = RtmsProgram.Reader("SDR");
        string readerVersion = RtmsConstants.BuildVersionPathAndQuery(reader, "1006");
        string readerDownload = RtmsConstants.BuildDownloadPathAndQuery(reader, "1008");
        string readerConfirm = RtmsConstants.BuildConfirmPathAndQuery(new ConfirmRequest(reader, "1234567890A", "1008", "1234567890", "010000160000GIRO"));
        Check("요청 C9 리더기 ② model_code=SDR·1100",
            readerVersion == "/tmstransfer/program/version?model_code=SDR&prog_type_code=1100&prog_ver_code=1006" && !reader.IsApp, readerVersion);
        Check("요청 C9 리더기 ③ model_code=SDR·1100",
            readerDownload == "/tmstransfer/program/download?model_code=SDR&prog_type_code=1100&prog_ver_code=1008", readerDownload);
        Check("요청 C9 리더기 ④ model_code=SDR·1100, 나머지 식별값 그대로",
            readerConfirm == "/tmstransfer/program/download/confirm?term_unique_no=1234567890A&model_code=SDR&prog_type_code=1100&prog_ver_code=1008&reg_no=1234567890&term_no=010000160000GIRO",
            readerConfirm);
        Check("요청 C9 리더기 모델코드 형식 오류 예외(2·4자리·기호·전각·공백·null)",
            Throws(() => RtmsProgram.Reader("SD")) && Throws(() => RtmsProgram.Reader("SDR1")) && Throws(() => RtmsProgram.Reader("S-R"))
            && Throws(() => RtmsProgram.Reader("SDＲ")) && Throws(() => RtmsProgram.Reader(" SD")) && Throws(() => RtmsProgram.Reader(null!))
            && Throws(() => RtmsProgram.Reader("")),
            "ArgumentException");
        Check("요청 C9 리더기 버전 코드 형식은 앱과 같은 검사(숫자 4자리)",
            Throws(() => RtmsConstants.BuildDownloadPathAndQuery(reader, "K212"))
            && Throws(() => RtmsConstants.BuildConfirmPathAndQuery(new ConfirmRequest(reader, "1234567890A", "K212", "1234567890", "010000160000GIRO"))),
            "ArgumentException");
        Check("요청 C9 구분값 같음 판정(R10 = R10, R10 ≠ P92)",
            RtmsProgram.Reader("R10").Equals(RtmsProgram.Reader("R10")) && !RtmsProgram.Reader("R10").Equals(RtmsProgram.App)
            && RtmsProgram.Reader("P92").IsApp,
            "Equals");
        Check("요청 상수 헤더 값",
            RtmsConstants.UserAgent == "TMSTRANSFER" && RtmsConstants.Accept == "application/json"
            && RtmsConstants.AcceptDownload == "multipart/form-data, application/json"
            && RtmsConstants.DownloadPath == "/tmstransfer/program/download" && RtmsConstants.ConfirmPath == "/tmstransfer/program/download/confirm",
            "상수 불일치");
    }

    // ------------------------------------------------------------------
    // 토큰 가림·서버 문자열 정리 — CP1 M-1·L-2
    // ------------------------------------------------------------------

    /// <summary>검사용 JWT 모양 토큰(헤더.페이로드.서명). 페이로드·서명 조각이 결과에 남으면 원문 노출로 본다.</summary>
    internal const string SecretJwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJQNDYtTTEtU0VDUkVUIn0.U0VDUkVUU0lHTkFUVVJFX1A0Ng";
    private const string SecretPlain = "plainSecretValue123456";

    private static bool NoSecret(params string?[] texts) =>
        texts.All(s => s is null
            || (!s.Contains(SecretJwt) && !s.Contains("eyJzdWIiOiJQNDYt") && !s.Contains("U0VDUkVUU0lHTkFUVVJF")
                && !s.Contains(SecretPlain)));

    private static bool OneLine(string? s, int maxChars) =>
        s is null || (s.Length <= maxChars + 1 && !s.Any(char.IsControl));

    private static void RunSecretAndLengthCases()
    {
        // (a) respCode 없는 토큰 JSON → Malformed, 미리보기에 토큰 원문 없음.
        RtmsOutcome noCode = ClassifyTokenText(JsonContentType,
            "{\"respMessage\":\"정상 완료\",\"token\":\"" + SecretJwt + "\",\"expireDatetime\":\"20261102121000\"}");
        Check("가림 respCode 없는 토큰 JSON → Malformed, 원문 없음",
            noCode.Kind == RtmsOutcomeKind.Malformed && noCode.BodyPreview is not null && noCode.BodyPreview.Contains("eyJhbGciOi…")
            && NoSecret(noCode.Detail, noCode.BodyPreview, noCode.RespMessage, noCode.ToString()),
            $"{noCode} 미리보기={noCode.BodyPreview}");

        // (b) 깨진 JSON에 따옴표 없는 토큰 — JavaScriptSerializer 오류 메시지에 원문이 붙는 경로.
        RtmsOutcome brokenJwt = ClassifyTokenText(JsonContentType, "{\"respCode\":\"000\",\"token\":" + SecretJwt + "}");
        Check("가림 깨진 JSON + 따옴표 없는 JWT → Detail·미리보기에 원문 없음",
            brokenJwt.Kind == RtmsOutcomeKind.Malformed && NoSecret(brokenJwt.Detail, brokenJwt.BodyPreview, brokenJwt.ToString()),
            $"상세={brokenJwt.Detail} 미리보기={brokenJwt.BodyPreview}");
        RtmsOutcome brokenPlain = ClassifyTokenText(JsonContentType, "{\"respCode\":\"000\", token : " + SecretPlain);
        Check("가림 깨진 JSON + 따옴표 없는 일반 토큰 값 → 원문 없음",
            brokenPlain.Kind == RtmsOutcomeKind.Malformed && NoSecret(brokenPlain.Detail, brokenPlain.BodyPreview),
            $"상세={brokenPlain.Detail} 미리보기={brokenPlain.BodyPreview}");
        RtmsOutcome spacedPlain = ClassifyTokenText(JsonContentType, "{ \"token\" :  \"" + SecretPlain + "\" }");
        Check("가림 \"token\" : 공백 변형 일반 값 → 원문 없음",
            spacedPlain.Kind == RtmsOutcomeKind.Malformed && NoSecret(spacedPlain.BodyPreview) && spacedPlain.BodyPreview!.Contains("plainSecre…"),
            $"미리보기={spacedPlain.BodyPreview}");

        // (c) text/plain 본문·respMessage에 JWT가 섞인 경우.
        RtmsOutcome plain = ClassifyTokenText("text/plain;charset=UTF-8", "인증 실패: Authorization Bearer " + SecretJwt + "\r\n다시 시도");
        Check("가림 text/plain에 JWT → 미리보기 원문 없음 + 한 줄",
            plain.Kind == RtmsOutcomeKind.Malformed && NoSecret(plain.BodyPreview) && OneLine(plain.BodyPreview, RtmsOutcome.BodyPreviewMaxChars),
            $"미리보기={plain.BodyPreview}");
        RtmsOutcome messageJwt = Classify(200, JsonContentType, "{\"respCode\":\"901\",\"respMessage\":\"만료된 토큰 " + SecretJwt + "\"}");
        Check("가림 respMessage 안의 JWT → 원문 없음", messageJwt.Kind == RtmsOutcomeKind.Rejected && NoSecret(messageJwt.RespMessage),
            messageJwt.RespMessage ?? "(null)");
        string singleQuoted = RtmsLogText.Sanitize("{'token':'" + SecretPlain + "'}")!;
        Check("가림 작은따옴표 'token':'값'", NoSecret(singleQuoted), singleQuoted);
        string once = RtmsLogText.Sanitize("a " + SecretJwt + " \"token\":\"" + SecretPlain + "\" token=abcd")!;
        Check("가림 두 번 적용해도 같음", RtmsLogText.Sanitize(once) == once && NoSecret(once) && !once.Contains("abcd"), once);
        Check("가림 MaskToken 앞 10자 + …",
            RtmsLogText.MaskToken(SecretJwt) == "eyJhbGciOi…" && RtmsLogText.MaskToken("abcd") == "ab…" && RtmsLogText.MaskToken(null) == "(없음)",
            RtmsLogText.MaskToken(SecretJwt));

        // CP2 L-2 — Bearer + JWT가 아닌 불투명 토큰.
        const string opaque = "CP2OPAQUEtokenValue1234567890";
        string bearer = RtmsLogText.Sanitize("Authorization: Bearer " + opaque + "\r\nHost: x")!;
        Check("가림 Bearer 불투명 토큰 → 앞 10자 + …, 두 번 적용해도 같음",
            !bearer.Contains(opaque) && bearer.Contains("Bearer CP2OPAQUEt…") && RtmsLogText.Sanitize(bearer) == bearer, bearer);
        RtmsOutcome htmlBearer = Classify(500, "text/html;charset=UTF-8",
            "<html><body><h1>401</h1><pre>Authorization: bearer " + opaque + "</pre></body></html>");
        Check("가림 HTML 오류 페이지의 Authorization: bearer 값 → 미리보기 원문 없음",
            htmlBearer.Kind == RtmsOutcomeKind.Malformed && htmlBearer.BodyPreview is not null && !htmlBearer.BodyPreview.Contains(opaque),
            htmlBearer.BodyPreview ?? "(null)");

        // CP2 L-4 — 거절 응답도 본문 앞부분을 결과에 담는다(JSON은 가린 미리보기, multipart는 파트 요약 표기). 성공은 담지 않는다.
        RtmsOutcome rejectedJson = Classify(401, JsonContentType,
            "{\"respCode\":\"901\",\"respMessage\":\"토큰 만료(가상)\",\"token\":\"" + SecretJwt + "\",\"detail\":\"Bearer " + opaque + "\"}");
        Check("거절 JSON → 미리보기 있음 + 토큰 가림",
            rejectedJson.Kind == RtmsOutcomeKind.Rejected && rejectedJson.BodyPreview is not null
            && rejectedJson.BodyPreview.Contains("\"respCode\":\"901\"") && rejectedJson.BodyPreview.Contains("eyJhbGciOi…")
            && NoSecret(rejectedJson.BodyPreview) && !rejectedJson.BodyPreview.Contains(opaque) && rejectedJson.BodyPreviewNote is null,
            rejectedJson.BodyPreview ?? "(null)");
        byte[] rejectedMultipart = BuildMultipart(ErrorBoundary, "\r\n",
            new List<SamplePart> { SamplePart.Text("respCode", "320"), SamplePart.Text("respMessage", "프로그램 버전 정보 없음") }, true);
        RtmsOutcome rejectedMp = RtmsResponseClassifier.ClassifyDownload(200, "multipart/form-data; boundary=" + ErrorBoundary,
            rejectedMultipart, rejectedMultipart.Length).Outcome;
        Check("거절 multipart → 미리보기 대신 파트 요약 표기",
            rejectedMp.Kind == RtmsOutcomeKind.Rejected && rejectedMp.BodyPreview is null
            && rejectedMp.BodyPreviewNote == RtmsResponseClassifier.PreviewNoteReplacedByParts,
            $"{rejectedMp} 표기={rejectedMp.BodyPreviewNote}");
        RtmsOutcome successJson = ClassifyTokenText(JsonContentType, "{\"respCode\":\"000\",\"token\":\"" + SecretJwt + "\"}");
        Check("성공 JSON → 미리보기 없음(① 토큰 본문)", successJson.IsSuccess && successJson.BodyPreview is null, successJson.ToString());

        // (d) L-2 — 4MB 길이 latestProgVerCode, 긴·제어 문자 respMessage.
        RtmsResult<VersionResponse> huge = ClassifyVersion(200, JsonContentType,
            "{\"respCode\":\"000\",\"respMessage\":\"정상 완료\",\"latestProgVerCode\":\"" + new string('1', 4_000_000) + "\"}");
        Check("길이 4MB latestProgVerCode → Malformed + Detail·미리보기 상한",
            huge.Outcome.Kind == RtmsOutcomeKind.Malformed && OneLine(huge.Outcome.Detail, RtmsOutcome.DetailMaxChars)
            && OneLine(huge.Outcome.BodyPreview, RtmsOutcome.BodyPreviewMaxChars),
            $"Detail 길이={huge.Outcome.Detail?.Length}, 미리보기 길이={huge.Outcome.BodyPreview?.Length}");
        RtmsOutcome longMessage = Classify(200, JsonContentType,
            "{\"respCode\":\"310\",\"respMessage\":\"" + new string('가', 1000) + "\\r\\n둘째 줄\\t탭\"}");
        Check("길이 respMessage 1000자 + 줄바꿈·탭 → 200자 한 줄",
            longMessage.Kind == RtmsOutcomeKind.Rejected && OneLine(longMessage.RespMessage, RtmsLogText.MaxServerTextChars)
            && longMessage.RespMessage!.EndsWith("…"),
            $"길이={longMessage.RespMessage?.Length}");
        RtmsOutcome shortMessage = Classify(200, JsonContentType, "{\"respCode\":\"310\",\"respMessage\":\"줄1\\r\\n줄2\"}");
        Check("길이 respMessage 줄바꿈 → 공백", shortMessage.RespMessage == "줄1  줄2", shortMessage.RespMessage ?? "(null)");

        // (e) L-2 — 바이너리가 든 fileLength 파트(multipart 경유) → 검증 실패, 결과 문자열은 한 줄·길이 제한.
        byte[] file = BuildTrickyFile(SuccessBoundary);
        List<SamplePart> parts = SuccessParts(file, Sha256Hex(file, 0, file.Length));
        byte[] binaryLength = new byte[600];
        new Random(3).NextBytes(binaryLength);
        for (int i = 0; i < binaryLength.Length; i++)
        {
            if (binaryLength[i] == (byte)'\n' || binaryLength[i] == (byte)'-')
                binaryLength[i] = 0x01; // 경계 구분자 우연 일치를 막는다.
        }
        parts[3] = new SamplePart { Name = "fileLength", ContentType = "text/plain;charset=UTF-8", Content = binaryLength };
        byte[] body = BuildMultipart(SuccessBoundary, "\r\n", parts, closeBoundary: true);
        RtmsResult<DownloadParts> download = RtmsResponseClassifier.ClassifyDownload(200, "multipart/form-data; boundary=" + SuccessBoundary, body, body.Length);
        var verification = download.Value is null ? null : KFTCTaxCAP.Services.Update.DownloadVerifier.Verify(download.Value, log: false);
        Check("길이 바이너리 fileLength 파트 → 검증 실패 + 결과 한 줄·길이 제한",
            verification is not null && !verification.IsValid && OneLine(verification.ExpectedLength, 40)
            && OneLine(verification.ToString(), 600) && OneLine(download.Multipart!.Describe(), 600),
            $"{download.Outcome} / {verification}");
    }

    // ------------------------------------------------------------------
    // 깨진 JSON에서 거절 코드 읽기 — PRD §3.1.1 2-1, Phase 50 계약 C19 (P50-2)
    // ------------------------------------------------------------------

    /// <summary>S12 실측 ④ 거절 본문 — <c>"300</c> 뒤 닫는 따옴표가 빠졌다(PRD §3.1.1 2-1 근거).</summary>
    private const string S12BrokenBody = "{\"respCode\": \"300,\"respMessage\": \"잘못된 요청\",\"nonce\":null}";

    private static bool IsBrokenJsonReject(RtmsOutcome o, string code, string? message) =>
        o.Kind == RtmsOutcomeKind.Rejected && o.RespCode == code && o.RespMessage == message && o.ServerAnswered
        && o.Detail is not null && o.Detail.StartsWith(RtmsResponseClassifier.BrokenJsonDetailPrefix, StringComparison.Ordinal)
        && o.BodyPreview is not null;

    private static void RunBrokenJsonCases()
    {
        // (1) S12 모양 그대로 — Content-Type 헤더 없음 → Rejected 300(형식 오류 아님 → ④ 재전송 멈춤, PRD §4.2).
        RtmsOutcome s12 = Classify(200, null, S12BrokenBody);
        Check("깨진JSON S12 모양(Content-Type 없음) → Rejected 300 + 상세 '깨진 JSON에서 respCode 읽음'",
            IsBrokenJsonReject(s12, "300", "잘못된 요청") && s12.Detail!.Contains("Content-Type 없음")
            && s12.BodyPreview!.StartsWith("{\"respCode\": \"300,", StringComparison.Ordinal),
            $"{s12} 미리보기={s12.BodyPreview}");

        // (2) 같은 본문 + application/json → JSON 해석 실패 → 2-1 → Rejected.
        RtmsOutcome s12Json = Classify(200, JsonContentType, S12BrokenBody);
        Check("깨진JSON 같은 본문 + application/json(해석 실패) → Rejected 300",
            IsBrokenJsonReject(s12Json, "300", "잘못된 요청") && s12Json.Detail!.Contains("JSON 해석 실패"), s12Json.ToString());

        // (3) 같은 본문 + text/plain(본문이 '{'로 시작) → Content-Type이 JSON 아님 → Rejected.
        RtmsOutcome s12Plain = Classify(200, "text/plain;charset=UTF-8", S12BrokenBody);
        Check("깨진JSON 같은 본문 + text/plain → Rejected 300",
            IsBrokenJsonReject(s12Plain, "300", "잘못된 요청") && s12Plain.Detail!.Contains("text/plain"), s12Plain.ToString());

        // (4) ①~④ 공통 — 모델 판별(① 토큰·② 버전·③ 다운로드)도 같은 Rejected를 그대로 돌려준다.
        byte[] s12Bytes = Utf8.GetBytes(S12BrokenBody);
        RtmsOutcome viaToken = RtmsResponseClassifier.ClassifyToken(200, null, s12Bytes, s12Bytes.Length).Outcome;
        RtmsOutcome viaVersion = RtmsResponseClassifier.ClassifyVersion(200, null, s12Bytes, s12Bytes.Length).Outcome;
        RtmsResult<DownloadParts> viaDownload = RtmsResponseClassifier.ClassifyDownload(200, null, s12Bytes, s12Bytes.Length);
        Check("깨진JSON ①②③ 모델 판별도 Rejected 300(값 없음)",
            IsBrokenJsonReject(viaToken, "300", "잘못된 요청") && IsBrokenJsonReject(viaVersion, "300", "잘못된 요청")
            && IsBrokenJsonReject(viaDownload.Outcome, "300", "잘못된 요청") && viaDownload.Value is null,
            $"{viaToken} / {viaVersion} / {viaDownload.Outcome}");

        // (5) 깨진 000 → 성공 처리하지 않음 → Malformed(Content-Type 없음·JSON 두 경우).
        const string broken000 = "{\"respCode\": \"000,\"respMessage\": \"정상 완료\",\"nonce\":null}";
        RtmsOutcome b000NoCt = Classify(200, null, broken000);
        RtmsOutcome b000Json = Classify(200, JsonContentType, broken000);
        RtmsOutcome b000Token = RtmsResponseClassifier.ClassifyToken(200, null, Utf8.GetBytes(broken000), Utf8.GetByteCount(broken000)).Outcome;
        Check("깨진JSON respCode 000 → Malformed(성공 아님, ServerAnswered=false)",
            b000NoCt.Kind == RtmsOutcomeKind.Malformed && b000Json.Kind == RtmsOutcomeKind.Malformed && b000Token.Kind == RtmsOutcomeKind.Malformed
            && !b000NoCt.ServerAnswered && !b000Json.ServerAnswered,
            $"{b000NoCt} / {b000Json} / {b000Token}");

        // (6) text/plain 내부 오류 문장(실측 S9) → '{'로 시작하지 않으므로 계속 Malformed.
        RtmsOutcome internalError = Classify(200, "text/plain;charset=UTF-8", "요청하신 작업을 진행하는 중 내부 오류가 발생했습니다.");
        RtmsOutcome internalErrorNoCt = Classify(200, null, "요청하신 작업을 진행하는 중 내부 오류가 발생했습니다. \"respCode\":\"300\"");
        Check("깨진JSON text 내부 오류 문장 → Malformed('{' 시작 아님, respCode 문자열이 섞여도)",
            internalError.Kind == RtmsOutcomeKind.Malformed && internalErrorNoCt.Kind == RtmsOutcomeKind.Malformed,
            $"{internalError} / {internalErrorNoCt}");

        // (7) 숫자 respCode(따옴표 없음) 깨진 본문 → 정규식 불일치 → Malformed.
        RtmsOutcome numeric = Classify(200, null, "{\"respCode\": 300, \"respMessage\": \"잘못된 요청\"");
        RtmsOutcome numericJson = Classify(200, JsonContentType, "{\"respCode\": 300, \"respMessage\": \"잘못된 요청\"");
        Check("깨진JSON 숫자 respCode(따옴표 없음) → Malformed(정규식 불일치)",
            numeric.Kind == RtmsOutcomeKind.Malformed && numericJson.Kind == RtmsOutcomeKind.Malformed, $"{numeric} / {numericJson}");

        // (8) S13 실측 ④ 정상 응답(nonce:null) → Success. Content-Type 없는 정상 JSON 모양의 000은 2-1 대상이지만 000이라 Malformed(기존과 같음).
        const string s13Ok = "{\"respCode\":\"000\",\"respMessage\":\"정상 완료\",\"nonce\":null}";
        RtmsOutcome s13 = Classify(200, JsonContentType, s13Ok);
        Check("깨진JSON 대조 — S13 ④ 정상 JSON(nonce:null) → Success",
            s13.IsSuccess && s13.RespCode == "000" && s13.RespMessage == "정상 완료" && s13.Detail is null, s13.ToString());
        RtmsOutcome s13NoCt = Classify(200, null, s13Ok);
        Check("깨진JSON 대조 — 정상 JSON 000이라도 Content-Type 없음 → Malformed(2-1은 거절만 인정)",
            s13NoCt.Kind == RtmsOutcomeKind.Malformed, s13NoCt.ToString());

        // (9) 정상 JSON 거절은 기존 경로(2) — 상세 없음(2-1 표시가 붙지 않음).
        RtmsOutcome normalReject = Classify(200, JsonContentType, "{\"respCode\":\"300\",\"respMessage\":\"잘못된 요청\",\"nonce\":null}");
        Check("깨진JSON 대조 — 정상 JSON 300 → Rejected, 2-1 상세 없음",
            normalReject.Kind == RtmsOutcomeKind.Rejected && normalReject.RespCode == "300" && normalReject.Detail is null, normalReject.ToString());

        // (10) BOM·앞 공백 — UTF-8 BOM 바이트 + 공백·줄바꿈 뒤 '{' → Rejected.
        byte[] bomBody = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Utf8.GetBytes(" \r\n\t " + S12BrokenBody)).ToArray();
        RtmsOutcome bomNoCt = RtmsResponseClassifier.Classify(200, null, bomBody, bomBody.Length);
        RtmsOutcome bomJson = RtmsResponseClassifier.Classify(200, JsonContentType, bomBody, bomBody.Length);
        Check("깨진JSON BOM + 앞 공백·줄바꿈 → Rejected 300(Content-Type 없음·JSON 두 경우)",
            IsBrokenJsonReject(bomNoCt, "300", "잘못된 요청") && IsBrokenJsonReject(bomJson, "300", "잘못된 요청"), $"{bomNoCt} / {bomJson}");
        RtmsOutcome leadingText = Classify(200, null, "x " + S12BrokenBody);
        Check("깨진JSON '{' 앞에 다른 글자 → Malformed", leadingText.Kind == RtmsOutcomeKind.Malformed, leadingText.ToString());

        // (11) respMessage가 읽히지 않으면 비운다.
        RtmsOutcome noMessage = Classify(200, null, "{\"respCode\":\"301\",\"respMessage\":잘못");
        Check("깨진JSON respMessage 못 읽음 → Rejected 301 + respMessage 없음",
            IsBrokenJsonReject(noMessage, "301", null), noMessage.ToString());

        // (12) 미리보기는 기존 가리기를 거친다(토큰 원문 없음).
        RtmsOutcome withToken = Classify(401, null, "{\"respCode\": \"901,\"respMessage\": \"토큰 만료\",\"token\":\"" + SecretJwt + "\"}");
        Check("깨진JSON 미리보기 토큰 가림",
            IsBrokenJsonReject(withToken, "901", "토큰 만료") && NoSecret(withToken.BodyPreview, withToken.Detail, withToken.ToString())
            && withToken.BodyPreview!.Contains("eyJhbGciOi…"),
            withToken.BodyPreview ?? "(null)");

        // (13) multipart는 2-1 대상 아님 — respCode 파트 없는 multipart 본문 안에 respCode 문자열이 있어도 Malformed.
        byte[] mpWithJsonText = BuildMultipart(SuccessBoundary, "\r\n",
            new List<SamplePart> { SamplePart.Text("respMessage", "{\"respCode\":\"300\"}") }, true);
        Check("깨진JSON multipart는 대상 아님 → Malformed",
            RtmsResponseClassifier.Classify(200, "multipart/form-data; boundary=" + SuccessBoundary, mpWithJsonText, mpWithJsonText.Length).Kind
            == RtmsOutcomeKind.Malformed, "multipart");

        // (14) 정규식은 ASCII 숫자만(유니코드 숫자 ٣٠٠ 불인정).
        RtmsOutcome arabicDigits = Classify(200, null, "{\"respCode\":\"٣٠٠\",\"respMessage\":\"x\"");
        Check("깨진JSON 유니코드 숫자 respCode → Malformed", arabicDigits.Kind == RtmsOutcomeKind.Malformed, arabicDigits.ToString());
    }

    private static RtmsOutcome ClassifyTokenText(string contentType, string text)
    {
        byte[] body = Utf8.GetBytes(text);
        return RtmsResponseClassifier.ClassifyToken(200, contentType, body, body.Length).Outcome;
    }

    // ------------------------------------------------------------------
    // 본문 만들기
    // ------------------------------------------------------------------

    private sealed class SamplePart
    {
        internal string Name = string.Empty;
        internal string? FileName;
        internal string ContentType = string.Empty;
        internal byte[] Content = Array.Empty<byte>();
        internal int? DeclaredLengthOverride;

        internal static SamplePart Text(string name, string value, int? declaredLengthOverride = null) => new()
        {
            Name = name,
            ContentType = "text/plain;charset=UTF-8",
            Content = Utf8.GetBytes(value),
            DeclaredLengthOverride = declaredLengthOverride,
        };
    }

    private static List<SamplePart> SuccessParts(byte[] file, string hash) => new()
    {
        SamplePart.Text("respCode", "000"),
        SamplePart.Text("respMessage", "정상 완료"),
        new SamplePart { Name = "fileAttachment", FileName = SampleFileName, ContentType = "application/zip", Content = file },
        SamplePart.Text("fileLength", file.Length.ToString()),
        SamplePart.Text("fileDisposition", SampleFileName),
        SamplePart.Text("fileProgHash", hash),
    };

    /// <summary>샘플 (1) 구조: <c>--b</c> NL 헤더 3줄 NL NL 본문 NL ... <c>--b--</c> NL.</summary>
    private static byte[] BuildMultipart(string boundary, string newline, List<SamplePart> parts, bool closeBoundary, bool trailingNewline = true)
    {
        using var stream = new MemoryStream();
        void Ascii(string text)
        {
            byte[] bytes = Utf8.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }

        foreach (SamplePart part in parts)
        {
            Ascii("--" + boundary + newline);
            Ascii($"Content-Disposition: form-data; name=\"{part.Name}\"" + (part.FileName is null ? string.Empty : $"; filename=\"{part.FileName}\"") + newline);
            Ascii("Content-Type: " + part.ContentType + newline);
            Ascii("Content-Length: " + (part.DeclaredLengthOverride ?? part.Content.Length) + newline);
            Ascii(newline);
            stream.Write(part.Content, 0, part.Content.Length);
            Ascii(newline);
        }

        if (closeBoundary)
            Ascii("--" + boundary + "--" + (trailingNewline ? newline : string.Empty));
        return stream.ToArray();
    }

    /// <summary>
    /// 샘플과 같은 19576바이트의 임의 바이트. 파서가 속기 쉬운 조각을 일부러 넣는다 — 맨 앞 <c>\r\n\r\n</c>, <c>\r\n--</c>, 경계 일부,
    /// 경계 한 글자 모자란 구분자, 경계 전체 + 다른 글자(진짜 구분자 아님), <c>\n--{boundary}X</c>, 맨 끝 <c>\r\n</c>(±2 오류 검출).
    /// </summary>
    private static byte[] BuildTrickyFile(string boundary)
    {
        var random = new Random(46);
        var file = new byte[SampleFileLength];
        random.NextBytes(file);

        void Put(int offset, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            System.Buffer.BlockCopy(bytes, 0, file, offset, bytes.Length);
        }

        Put(0, "\r\n\r\n");
        Put(4, "PK\u0003\u0004");
        Put(100, "\r\n--");
        Put(2000, "--" + boundary.Substring(0, 20));
        Put(5000, "\r\n\r\n");
        Put(8000, "\r\n--" + boundary + "X");
        Put(12000, "\r\n--" + boundary.Substring(0, boundary.Length - 1));
        Put(15000, "\n--" + boundary + "Z\r\n");
        Put(18000, "A--" + boundary + "-");
        Put(SampleFileLength - 2, "\r\n");
        return file;
    }

    // ------------------------------------------------------------------
    // 도우미
    // ------------------------------------------------------------------

    private static RtmsOutcome Classify(int? status, string? contentType, string text)
    {
        byte[] body = Utf8.GetBytes(text);
        return RtmsResponseClassifier.Classify(status, contentType, body, body.Length);
    }

    private static RtmsResult<VersionResponse> ClassifyVersion(int? status, string? contentType, string text)
    {
        byte[] body = Utf8.GetBytes(text);
        return RtmsResponseClassifier.ClassifyVersion(status, contentType, body, body.Length);
    }

    private static byte[] Slice(byte[] source, int length)
    {
        var result = new byte[length];
        System.Buffer.BlockCopy(source, 0, result, 0, length);
        return result;
    }

    private static bool BytesEqual(ArraySegment<byte> segment, byte[] expected)
    {
        if (segment.Count != expected.Length)
            return false;
        for (int i = 0; i < expected.Length; i++)
        {
            if (segment.Array![segment.Offset + i] != expected[i])
                return false;
        }
        return true;
    }

    private static string Sha256Hex(byte[] buffer, int offset, int count)
    {
        using SHA256 sha = SHA256.Create();
        byte[] digest = sha.ComputeHash(buffer, offset, count);
        var builder = new StringBuilder(64);
        foreach (byte b in digest)
            builder.Append(b.ToString("x2"));
        return builder.ToString();
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (ArgumentException)
        {
            return true;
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
}
