using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Diagnostics;

namespace KFTCTaxCAP.Services.Update;

/// <summary>
/// RTMS 서버 API ①~④ 클라이언트(docs/app_update/PRD.md §3, development_plan.md P46-2·착수 전 확정 D4).
///
/// <para>원칙:
/// <list type="bullet">
/// <item><see cref="HttpClient"/>는 <b>정적 1개를 재사용</b>한다(<c>Timeout = Infinite</c>). 시간 제한은 호출마다
/// <see cref="CancellationTokenSource"/>로 건다 — ①②④는 요청 하나 <b>전체 15초</b>, ③은 전체 제한 없이 <b>마지막으로 바이트를 받은 뒤
/// 30초</b> 동안 아무것도 안 오면 중단(무진행 타이머는 바이트를 받을 때마다 다시 건다).</item>
/// <item>TLS 1.2는 <c>ServicePointManager.SecurityProtocol |= Tls12</c>로 켠다(PRD §3.1 "TLS 1.2 명시"). <b>프로세스 전역 설정</b>이다 —
/// 이미 명시된 값이 있으면 거기에 1.2를 더하고, 기본값 <c>SystemDefault</c>(0)이면 결과가 "TLS 1.2만"이 된다(Win7은 SystemDefault로는
/// 1.2가 켜지지 않으므로 의도한 동작).</item>
/// <item>응답 본문은 HTTP 상태와 관계없이 끝까지 읽어 <see cref="RtmsResponseClassifier"/>에 넘긴다 — 판정은 본문 <c>respCode</c>로만
/// (PRD §3.1, <c>EnsureSuccessStatusCode</c>를 쓰지 않는다).</item>
/// <item><b>재시도 없음</b> — <c>respCode</c> ≠ <c>000</c>이면 그대로 돌려준다(PRD §3.1.1). ④ 재전송은 Phase 47이 <see cref="RtmsOutcome.ServerAnswered"/>로 판단.</item>
/// <item>네트워크 오류·시간 초과는 예외 대신 결과(<see cref="RtmsOutcomeKind.NetworkError"/>/<see cref="RtmsOutcomeKind.Timeout"/>)로
/// 돌려준다. 던지는 예외는 두 가지뿐이다: ① 호출자가 넘긴 취소 토큰으로 취소했을 때의 <see cref="OperationCanceledException"/> —
/// 사용자·앱이 스스로 그만둔 것은 PRD §7의 어느 오류(네트워크 오류·시간 초과 → "다시 시도" 안내 + ERROR 로그)에도 해당하지 않으므로 오류
/// 결과로 만들지 않는다. ② 호출 전 인자 검증의 <see cref="ArgumentException"/>(빈 기준 주소·빈 토큰·4자리가 아닌 버전 코드·빈
/// <c>term_unique_no</c>) — 호출자 코드의 잘못이라 결과로 감추지 않는다.</item>
/// <item>토큰은 인자로만 받고 저장하지 않는다. 로그에는 앞 10자 + <c>…</c>만, <c>Authorization</c> 헤더 원문은 남기지 않는다(PRD §7).
/// 서버가 준 문자열은 <see cref="RtmsLogText.Sanitize"/>를 거쳐 남긴다(토큰 가림·한 줄·길이 상한, CP1 M-1·L-2).</item>
/// <item>이 Phase는 로그 <c>code</c> 슬롯을 비운다(장애 알림 연결은 PRD §9 #7).</item>
/// </list></para>
/// </summary>
internal sealed class RtmsClient
{
    /// <summary>①②④ 요청 하나 전체 시간 제한(D4 — PRD §6.3 연결 5초 + 응답 10초와 최악 시간이 같다).</summary>
    internal static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(15);

    /// <summary>③ 무진행 시간 제한 — 마지막으로 바이트를 받은 뒤(또는 요청을 보낸 뒤) 이만큼 아무것도 안 오면 중단(D4).</summary>
    internal static readonly TimeSpan DefaultNoProgressTimeout = TimeSpan.FromSeconds(30);

    /// <summary>③ 응답 크기 상한 100MB(development_plan.md 위험 #5, 제안값). 넘으면 받기를 멈추고 형식 오류로 돌려준다.</summary>
    internal const long DefaultMaxDownloadBytes = 100L * 1024 * 1024;

    /// <summary>①②④ 응답 크기 상한(방어용 — JSON 몇 KB가 정상).</summary>
    private const long MaxSmallResponseBytes = 4L * 1024 * 1024;

    private const int ReadChunkBytes = 81920;

    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly HttpClient Http = CreateHttpClient();

    private readonly string _baseUrl;
    private readonly TimeSpan _requestTimeout;
    private readonly TimeSpan _noProgressTimeout;
    private readonly long _maxDownloadBytes;

    /// <summary>운영 생성자 — 기준 주소는 <see cref="RtmsEndpoint.Resolve(string?)"/>가 정한 값을 넘긴다.</summary>
    internal RtmsClient(string baseUrl)
        : this(baseUrl, DefaultRequestTimeout, DefaultNoProgressTimeout, DefaultMaxDownloadBytes)
    {
    }

    /// <summary>하네스용 — 시간 제한·크기 상한을 바꿀 수 있다(운영 코드는 위 생성자를 쓴다).</summary>
    internal RtmsClient(string baseUrl, TimeSpan requestTimeout, TimeSpan noProgressTimeout, long maxDownloadBytes)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new ArgumentException("기준 주소가 비어 있음", nameof(baseUrl));
        _baseUrl = baseUrl.Trim().TrimEnd('/');
        _requestTimeout = requestTimeout;
        _noProgressTimeout = noProgressTimeout;
        _maxDownloadBytes = maxDownloadBytes;
    }

    internal string BaseUrl => _baseUrl;

    /// <summary>① POS 토큰 발급 — <c>GET /token/tmstransfer?terminal_product_number=…&amp;terminal_id=…</c>(PRD §3.2).</summary>
    internal async Task<RtmsResult<TokenResponse>> IssueTokenAsync(CancellationToken cancellationToken = default)
    {
        const string api = "①";
        string path = RtmsConstants.BuildTokenPathAndQuery(UpdateIdentity.TerminalProductNumber, UpdateIdentity.TerminalId);
        RawResponse raw = await SendAsync(api, HttpMethod.Get, path, null, null, false, null, cancellationToken).ConfigureAwait(false);
        if (raw.Failure is not null)
        {
            FinishDump(raw, raw.Failure);
            return RtmsResult<TokenResponse>.Failed(raw.Failure);
        }

        RtmsResult<TokenResponse> result = RtmsResponseClassifier.ClassifyToken(raw.Status, raw.ContentType, raw.Body, raw.Length);
        LogOutcome(api, result.Outcome, result.Multipart, raw.Length);
        FinishDump(raw, result.Outcome);
        if (result.Value is not null)
            FileLogger.Info(LogCategory.Update,
                $"[RTMS {api}] 토큰 발급 {RtmsLogText.MaskToken(result.Value.Token)} 만료 {RtmsLogText.Sanitize(result.Value.ExpireDatetime, 20) ?? "-"}");
        return result;
    }

    /// <summary>② 펌웨어 버전 확인 — 앱(<see cref="RtmsProgram.App"/>, <c>model_code=P92&amp;prog_type_code=1100</c>).</summary>
    internal Task<RtmsResult<VersionResponse>> GetVersionAsync(string token, string currentProgVerCode, CancellationToken cancellationToken = default) =>
        GetVersionAsync(RtmsProgram.App, token, currentProgVerCode, cancellationToken);

    /// <summary>
    /// ② 펌웨어 버전 확인 — <c>GET /tmstransfer/program/version?model_code=…&amp;prog_type_code=…&amp;prog_ver_code=…</c>(PRD §3.3).
    /// <c>model_code</c>·<c>prog_type_code</c>는 <paramref name="program"/>에서(계약 C9). 판정·내역 일관성 검사·로그는 프로그램과 무관하게 같다.
    /// </summary>
    internal async Task<RtmsResult<VersionResponse>> GetVersionAsync(
        RtmsProgram program, string token, string currentProgVerCode, CancellationToken cancellationToken = default)
    {
        const string api = "②";
        RequireProgram(program);
        RequireToken(token);
        RequireVersionCode(currentProgVerCode, nameof(currentProgVerCode));
        string path = RtmsConstants.BuildVersionPathAndQuery(program, currentProgVerCode);
        RawResponse raw = await SendAsync(api, HttpMethod.Get, path, token, null, false, null, cancellationToken).ConfigureAwait(false);
        if (raw.Failure is not null)
        {
            FinishDump(raw, raw.Failure);
            return RtmsResult<VersionResponse>.Failed(raw.Failure);
        }

        RtmsResult<VersionResponse> result = RtmsResponseClassifier.ClassifyVersion(raw.Status, raw.ContentType, raw.Body, raw.Length);
        result = CheckVersionConsistency(result, currentProgVerCode,
            () => RtmsResponseClassifier.Preview(raw.Body, raw.Length, raw.ContentType));
        LogOutcome(api, result.Outcome, result.Multipart, raw.Length);
        FinishDump(raw, result.Outcome);
        if (result.Value is VersionResponse version)
        {
            FileLogger.Info(LogCategory.Update,
                $"[RTMS {api}] 최신 {version.LatestVersion.ToDisplay()}({version.LatestVerCode}), 현재 {currentProgVerCode}, " +
                $"유형 '{RtmsLogText.Sanitize(version.ProgTypeName)}', 내역 {version.Updates.Count}건({string.Join(",", version.Updates.Select(u => u.VerCode))})");
        }
        return result;
    }

    /// <summary>
    /// ② 내역 일관성(PRD §3.3 "내역 일관성", 2026-11-03 사용자 확정, Phase 48 CP2) — 최신(<c>latestProgVerCode</c>)이 요청한 현재 버전보다 높은데
    /// <c>updateList</c>가 비었거나(필드 없음 포함 — 파서가 빈 목록으로 만든다) 최신 버전 항목이 없으면 응답 전체를 형식 오류(Malformed)로 바꾼다.
    /// 서버 등록이 덜 끝났을 가능성이 높아 진행하지 않는다. 최신 ≤ 현재이면 손대지 않는다(최신 = 현재 + 빈 목록은 정상).
    /// 판정은 이 한 곳 — 업데이트 창·엔진 최신 모드·자동 업데이트가 모두 ②를 이 메서드로 받는다. 파서(<c>RtmsJson</c>)는 현재 버전을 모르므로 여기 둔다.
    /// 상세에는 최신 코드·현재 코드·내역 버전 목록을 남기고(정리는 <see cref="RtmsOutcome"/> 생성자가 <see cref="RtmsLogText.Sanitize"/>로),
    /// <c>respCode</c>·<c>respMessage</c>는 로그용으로 그대로 담는다. Malformed라 <see cref="RtmsOutcome.ServerAnswered"/>는 false다.
    /// </summary>
    /// <param name="bodyPreview">형식 오류일 때만 부르는 본문 앞부분(가림·자르기는 결과 객체가 한다).</param>
    internal static RtmsResult<VersionResponse> CheckVersionConsistency(
        RtmsResult<VersionResponse> result, string currentProgVerCode, Func<string?> bodyPreview)
    {
        if (result.Value is not VersionResponse version || !result.Outcome.IsSuccess)
            return result;
        if (!RtmsVersion.TryParseCode(currentProgVerCode, out RtmsVersion current) || version.LatestVersion <= current)
            return result;
        if (version.Updates.Any(u => u.Version == version.LatestVersion))
            return result;

        string listed = version.Updates.Count == 0 ? "없음" : string.Join(",", version.Updates.Select(u => u.VerCode));
        string detail = $"② 내역 불일치 — 최신 {version.LatestVerCode}이 현재 {currentProgVerCode}보다 높은데 updateList에 최신 항목이 없음" +
                        $"(내역 {version.Updates.Count}건: {listed}) — 서버 등록 미완료로 보고 진행하지 않음(PRD §3.3)";
        RtmsOutcome outcome = RtmsOutcome.Malformed(detail, bodyPreview(), result.Outcome.HttpStatus, result.Outcome.ContentType,
            result.Outcome.RespCode, result.Outcome.RespMessage);
        return new RtmsResult<VersionResponse>(outcome, null, result.Multipart);
    }

    /// <summary>
    /// ③ 펌웨어 업데이트(다운로드) — <c>POST /tmstransfer/program/download?…</c> 쿼리 문자열(PRD §3.4). 헤더만 먼저 받고(<c>ResponseHeadersRead</c>)
    /// 본문을 조각으로 읽으며 <paramref name="progress"/>에 (받은 바이트, 전체 바이트 — 서버가 안 알려 주면 null)를 보고한다.
    /// 크기·해시 검증은 하지 않는다 — 호출자가 <see cref="DownloadVerifier.Verify"/>로 한다.
    /// </summary>
    internal Task<RtmsResult<DownloadParts>> DownloadAsync(
        string token, string targetProgVerCode, IProgress<(long received, long? total)>? progress,
        CancellationToken cancellationToken = default) =>
        DownloadAsync(RtmsProgram.App, token, targetProgVerCode, progress, cancellationToken);

    /// <summary>③ — <c>model_code</c>·<c>prog_type_code</c>는 <paramref name="program"/>에서(계약 C9). 그 밖은 위 오버로드(앱)와 같다.</summary>
    internal async Task<RtmsResult<DownloadParts>> DownloadAsync(
        RtmsProgram program, string token, string targetProgVerCode, IProgress<(long received, long? total)>? progress,
        CancellationToken cancellationToken = default)
    {
        const string api = "③";
        RequireProgram(program);
        RequireToken(token);
        RequireVersionCode(targetProgVerCode, nameof(targetProgVerCode));
        string path = RtmsConstants.BuildDownloadPathAndQuery(program, targetProgVerCode);
        RawResponse raw = await SendAsync(api, HttpMethod.Post, path, token, null, true, progress, cancellationToken)
            .ConfigureAwait(false);
        if (raw.Failure is not null)
        {
            FinishDump(raw, raw.Failure);
            return RtmsResult<DownloadParts>.Failed(raw.Failure);
        }

        RtmsResult<DownloadParts> result = RtmsResponseClassifier.ClassifyDownload(raw.Status, raw.ContentType, raw.Body, raw.Length);
        LogOutcome(api, result.Outcome, result.Multipart, raw.Length);
        FinishDump(raw, result.Outcome);
        if (result.Value is DownloadParts parts)
        {
            FileLogger.Info(LogCategory.Update,
                $"[RTMS {api}] 파일 '{RtmsLogText.Sanitize(parts.FileName, 100) ?? "-"}' {parts.File.Count}바이트, " +
                $"fileLength={RtmsLogText.Sanitize(parts.FileLength, 40)}, fileProgHash={RtmsLogText.Sanitize(parts.FileHash, 80)}");
        }
        return result;
    }

    /// <summary>
    /// ④ 펌웨어 업데이트 완료 — <c>POST /tmstransfer/program/download/confirm?…</c> 쿼리 문자열(PRD §3.5).
    /// <c>model_code</c>·<c>prog_type_code</c>는 <see cref="ConfirmRequest.Program"/>에서(계약 C9).
    /// </summary>
    internal async Task<RtmsOutcome> ConfirmAsync(string token, ConfirmRequest request, CancellationToken cancellationToken = default)
    {
        const string api = "④";
        RequireToken(token);
        string path = RtmsConstants.BuildConfirmPathAndQuery(request);
        RawResponse raw = await SendAsync(api, HttpMethod.Post, path, token, null, false, null, cancellationToken)
            .ConfigureAwait(false);
        if (raw.Failure is not null)
        {
            FinishDump(raw, raw.Failure);
            return raw.Failure;
        }

        RtmsOutcome outcome = RtmsResponseClassifier.Classify(raw.Status, raw.ContentType, raw.Body, raw.Length);
        LogOutcome(api, outcome, null, raw.Length);
        FinishDump(raw, outcome);
        return outcome;
    }

    // ------------------------------------------------------------------
    // 송수신 본체
    // ------------------------------------------------------------------

    private readonly struct RawResponse
    {
        internal RawResponse(int status, string? contentType, byte[] body, int length, RtmsDumpEntry? dump)
        {
            Status = status;
            ContentType = contentType;
            Body = body;
            Length = length;
            Failure = null;
            Dump = dump;
        }

        internal RawResponse(RtmsOutcome failure, RtmsDumpEntry? dump)
        {
            Status = failure.HttpStatus ?? 0;
            ContentType = failure.ContentType;
            Body = Array.Empty<byte>();
            Length = 0;
            Failure = failure;
            Dump = dump;
        }

        internal int Status { get; }
        internal string? ContentType { get; }
        internal byte[] Body { get; }
        internal int Length { get; }

        /// <summary>본문을 끝까지 받지 못함(네트워크 오류·시간 초과·크기 상한). null이면 판별기로 넘긴다.</summary>
        internal RtmsOutcome? Failure { get; }

        /// <summary>원본 덤프(PRD §8, 계약 C20) — 꺼져 있거나 배포본이면 null. 판별 뒤 <see cref="FinishDump"/>가 파일을 쓴다.</summary>
        internal RtmsDumpEntry? Dump { get; }
    }

    /// <summary>원본 덤프 마무리(판별 결과 + 본문/파트 요약). 덤프가 꺼져 있으면 아무것도 하지 않고, 실패해도 결과에 영향이 없다.</summary>
    private static void FinishDump(in RawResponse raw, RtmsOutcome outcome) =>
        raw.Dump?.Complete(outcome, raw.Body, raw.Length, raw.ContentType);

    private async Task<RawResponse> SendAsync(
        string api, HttpMethod method, string pathAndQuery, string? bearerToken, string? jsonBody, bool isDownload,
        IProgress<(long received, long? total)>? progress, CancellationToken externalToken)
    {
        // 요청 로그 — 메서드·경로(쿼리 포함). 토큰은 쿼리에 없고, Authorization 헤더는 남기지 않는다.
        FileLogger.Info(LogCategory.Update,
            $"[RTMS {api}] 요청 {method.Method} {_baseUrl}{pathAndQuery}" +
            (jsonBody is null ? string.Empty : $" 본문 {jsonBody}") +
            (bearerToken is null ? string.Empty : $" 토큰 {RtmsLogText.MaskToken(bearerToken)}"));

        externalToken.ThrowIfCancellationRequested();

        // 원본 덤프(개발용 빌드 + RTMS 덤프 켜짐일 때만, 계약 C20) — 요청마다 켜짐을 읽는다. 배포본은 언제나 null.
        RtmsDumpEntry? dump = RtmsDump.Begin(api, method, _baseUrl + pathAndQuery);

        TimeSpan window = isDownload ? _noProgressTimeout : _requestTimeout;
        long cap = isDownload ? _maxDownloadBytes : MaxSmallResponseBytes;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        cts.CancelAfter(window);

        HttpResponseMessage? response = null;
        int? status = null;
        string? contentType = null;
        long received = 0;
        try
        {
            using var request = new HttpRequestMessage(method, _baseUrl + pathAndQuery);
            // ③만 multipart를 받는다고 밝힌다(PRD §10 S11 — tbiz는 application/json만이면 ③을 text/plain 내부 오류로 돌려줌).
            request.Headers.TryAddWithoutValidation("Accept", isDownload ? RtmsConstants.AcceptDownload : RtmsConstants.Accept);
            request.Headers.TryAddWithoutValidation("User-Agent", RtmsConstants.UserAgent);
            if (bearerToken is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            // net48 HttpWebRequest 기본값 "Expect: 100-continue"는 일부 서버·프록시에서 지연을 만든다 — 끈다.
            request.Headers.ExpectContinue = false;
            if (jsonBody is not null)
                request.Content = new StringContent(jsonBody, Utf8, "application/json");
            dump?.CaptureRequest(request, bearerToken);

            response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            HttpResponseMessage current = response;
            status = (int)current.StatusCode;
            contentType = ReadRawContentType(current);
            dump?.CaptureResponse(current, contentType);
            long? total = current.Content?.Headers.ContentLength;

            if (total.HasValue && total.Value > cap)
            {
                return Fail(api, dump, RtmsOutcome.Malformed(
                    $"응답 크기 상한 초과(Content-Length {total.Value} > {cap}바이트) — 받지 않음", null, status, contentType,
                    bodyPreviewNote: "(받지 않음)"));
            }
            if (current.Content is null)
                return new RawResponse(status.Value, contentType, Array.Empty<byte>(), 0, dump);

            // net48의 응답 스트림 ReadAsync는 취소 토큰을 지키지 않을 수 있다 — 취소(시간 초과·외부)되면 응답을 닫아 읽기를 깨운다.
            using (cts.Token.Register(() => current.Dispose()))
            using (Stream stream = await current.Content.ReadAsStreamAsync().ConfigureAwait(false))
            {
                int initialCapacity = total.HasValue ? (int)Math.Max(0, total.Value) : 64 * 1024;
                var buffer = new MemoryStream(initialCapacity);
                var chunk = new byte[ReadChunkBytes];
                progress?.Report((0, total));

                while (true)
                {
                    int read = await stream.ReadAsync(chunk, 0, chunk.Length, cts.Token).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    received += read;
                    if (received > cap)
                    {
                        return Fail(api, dump, RtmsOutcome.Malformed(
                            $"응답 크기 상한 초과({cap}바이트 넘게 받음) — 받기 중단", null, status, contentType,
                            bodyPreviewNote: "(받기 중단 — 기록 안 함)"));
                    }

                    buffer.Write(chunk, 0, read);
                    if (isDownload)
                        cts.CancelAfter(window); // 무진행 타이머 다시 걸기 — 전체 시간 제한이 아니다.
                    progress?.Report((received, total));
                }

                if (total.HasValue && received < total.Value)
                {
                    return Fail(api, dump, RtmsOutcome.NetworkError(
                        $"응답이 중간에 끊김(받은 {received} / Content-Length {total.Value}바이트)", status, contentType));
                }

                // GetBuffer — 다시 복사하지 않는다(x86 메모리). 유효 길이는 buffer.Length.
                return new RawResponse(status.Value, contentType, buffer.GetBuffer(), checked((int)buffer.Length), dump);
            }
        }
        catch (OutOfMemoryException ex)
        {
            dump?.CaptureException(ex, "메모리 부족");
            return Fail(api, dump, RtmsOutcome.Malformed($"메모리 부족(OutOfMemoryException) — 응답을 메모리에 담지 못함(받은 {received}바이트)",
                null, status, contentType, bodyPreviewNote: "(받기 중단 — 기록 안 함)"));
        }
        catch (Exception ex)
        {
            if (externalToken.IsCancellationRequested)
            {
                FileLogger.Info(LogCategory.Update, $"[RTMS {api}] 호출자가 취소함(받은 {received}바이트)");
                dump?.CaptureException(ex, "호출자 취소");
                dump?.Complete(null, null, 0, contentType);
                throw new OperationCanceledException($"RTMS {api} 호출자 취소", ex, externalToken);
            }

            if (cts.IsCancellationRequested)
            {
                dump?.CaptureException(ex, "시간 초과");
                string detail = isDownload
                    ? $"{window.TotalSeconds:0.#}초 동안 데이터를 받지 못함(받은 {received}바이트)"
                    : $"요청 전체 {window.TotalSeconds:0.#}초 초과";
                return Fail(api, dump, RtmsOutcome.Timeout(detail, status, contentType));
            }

            dump?.CaptureException(ex, "네트워크 오류");
            return Fail(api, dump, RtmsOutcome.NetworkError(DescribeException(ex), status, contentType));
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static RawResponse Fail(string api, RtmsDumpEntry? dump, RtmsOutcome failure)
    {
        LogOutcome(api, failure, null, 0);
        return new RawResponse(failure, dump);
    }

    // ------------------------------------------------------------------
    // 로그
    // ------------------------------------------------------------------

    /// <summary>
    /// 응답 한 줄: HTTP 상태·Content-Type·결과 종류·respCode·respMessage. Success는 INFO, 그 밖은 ERROR(PRD §7). Malformed는 상세 +
    /// 본문 앞 200자(텍스트일 때만). multipart는 파트 이름·길이만, 선언 Content-Length가 다른 파트는 WARN(위험 #3).
    /// </summary>
    private static void LogOutcome(string api, RtmsOutcome outcome, MultipartBody? multipart, int length)
    {
        var line = new StringBuilder();
        line.Append("[RTMS ").Append(api).Append("] 응답 HTTP ").Append(outcome.HttpStatus?.ToString(CultureInfo.InvariantCulture) ?? "-")
            .Append(" Content-Type=").Append(outcome.ContentType ?? "-")
            .Append(" 길이=").Append(length.ToString(CultureInfo.InvariantCulture))
            .Append(" 결과=").Append(outcome.Kind)
            .Append(" respCode=").Append(outcome.RespCode ?? "-")
            .Append(" respMessage=").Append(outcome.RespMessage ?? "-");
        if (multipart is not null)
            line.Append(" 파트: ").Append(multipart.Describe());
        if (outcome.Detail is not null)
            line.Append(" 상세=").Append(outcome.Detail);
        // 형식 오류·거절은 본문 앞부분(가린 미리보기) 또는 없는 이유를 남긴다(PRD §3.1.1, 2026-11-02 사용자 결정 — 거절도 남김).
        // 성공은 남기지 않는다(① 성공 본문에는 토큰이 있다. ③ 성공은 위 파트 요약으로 충분).
        if (outcome.Kind == RtmsOutcomeKind.Malformed || outcome.Kind == RtmsOutcomeKind.Rejected)
            line.Append(" 본문앞부분=").Append(outcome.BodyPreview is null
                ? outcome.BodyPreviewNote ?? "(없음)"
                : "\"" + outcome.BodyPreview + "\"");

        if (outcome.IsSuccess)
            FileLogger.Info(LogCategory.Update, line.ToString());
        else
            FileLogger.Error(LogCategory.Update, line.ToString());

        if (multipart is not null)
        {
            foreach (MultipartPart part in multipart.Parts.Where(p => p.IsLengthMismatch))
            {
                FileLogger.Warn(LogCategory.Update,
                    $"[RTMS {api}] 파트 '{RtmsLogText.Sanitize(part.Name, 40) ?? "?"}' Content-Length 선언 {part.DeclaredLength} ≠ 경계 기준 {part.Length}바이트 — 경계 기준으로 처리");
            }
        }
    }

    // ------------------------------------------------------------------
    // 도우미
    // ------------------------------------------------------------------

    private static HttpClient CreateHttpClient()
    {
        // |= — 이미 명시된 프로토콜이 있으면 끄지 않고 1.2를 더한다(development_plan.md "실수가 나기 쉬운 곳" ⑥). 프로세스 전역
        // 설정이며, 기본값 SystemDefault(0)에서는 결과가 "TLS 1.2만"이 된다(PRD §3.1 "TLS 1.2 명시", Win7은 SystemDefault로 1.2가 안 켜짐).
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var handler = new HttpClientHandler { UseCookies = false };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>
    /// 응답 Content-Type — <b>.NET이 정규화한 값</b>이다(예: <c>application/json;charset=UTF-8</c> → <c>application/json; charset=UTF-8</c>,
    /// CP2 L-3 실측). net48은 헤더를 파싱한 뒤 원 문자열을 공개 API로 돌려주지 않는다(파싱 실패한 값만 원문으로 남는다). 매개변수 이름·값과
    /// boundary 따옴표 유무는 그대로라 판정·multipart 파싱에는 영향이 없다. 로그의 Content-Type도 이 정규화된 값이다.
    /// </summary>
    private static string? ReadRawContentType(HttpResponseMessage response)
    {
        if (response.Content is null)
            return null;
        if (response.Content.Headers.TryGetValues("Content-Type", out IEnumerable<string>? values))
            return string.Join(", ", values);
        return response.Content.Headers.ContentType?.ToString();
    }

    private static string DescribeException(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e is not null && parts.Count < 4; e = e.InnerException)
        {
            string text = e is WebException web ? $"{e.GetType().Name}({web.Status}): {e.Message}" : $"{e.GetType().Name}: {e.Message}";
            parts.Add(text);
        }
        return string.Join(" ← ", parts);
    }

    private static void RequireProgram(RtmsProgram program)
    {
        if (program is null)
            throw new ArgumentNullException(nameof(program), "프로그램 구분값이 없음 — 앱은 RtmsProgram.App을 넘긴다");
    }

    private static void RequireToken(string token)
    {
        if (string.IsNullOrEmpty(token))
            throw new ArgumentException("토큰이 비어 있음 — ① 발급 결과를 넘겨야 한다", nameof(token));
    }

    private static void RequireVersionCode(string code, string paramName)
    {
        if (!RtmsVersion.TryParseCode(code, out _))
            throw new ArgumentException($"버전 코드가 숫자 4자리가 아님: \"{code}\"", paramName);
    }
}
