using System;
using System.Net.Http;
using KFTCTaxCAP.Protocol.Rtms;
#if !KFTC_DISTRIBUTION
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using KFTCTaxCAP.Services.Diagnostics;
using Microsoft.Win32;
#endif

namespace KFTCTaxCAP.Services.Update;

/// <summary>
/// RTMS ①~④ 원본 덤프(docs/app_update/PRD.md §8 "다른 PC 실측 자료 — 원본 덤프", development_plan.md Phase 50 계약 C20).
/// <list type="bullet">
/// <item><b>개발용 빌드만</b>: 배포본(<c>KFTC_DISTRIBUTION</c>)은 구현이 컴파일되지 않는다 — <see cref="Begin"/>이 언제나 null이고 레지스트리를
/// 읽지 않으며 값 이름 문자열도 exe에 없다(<see cref="RtmsEndpoint"/>의 <c>RTMS_BASE_URL</c>과 같은 규칙).</item>
/// <item><b>켜짐</b>: <c>HKCU\Software\KFTC_VAN\KFTCTaxCAP\UPDATE</c>의 문자열 값이 <c>"1"</c>일 때. <b>요청마다</b>(<see cref="Begin"/> 호출 때)
/// 읽는다 — 앱을 다시 띄우지 않고 켜고 끌 수 있다. 하네스는 <see cref="EnabledOverride"/>로 레지스트리 대신 정할 수 있다.</item>
/// <item><b>파일</b>: 요청 한 건 = 파일 한 개(UTF-8 BOM), <c>C:\KFTC_PosAgent\KFTCTaxLog\rtms_dump\yyyyMMdd\HHmmss_fff_&lt;api 번호 1~4&gt;.txt</c>
/// (시각은 요청 시작). 같은 이름이 있으면 <c>_2</c>, <c>_3</c>…을 붙인다. 하네스는 <see cref="DirectoryOverride"/>로 <c>rtms_dump</c> 대신 다른 폴더를 쓸 수
/// 있다(그 아래에 날짜 폴더가 생긴다).</item>
/// <item><b>가림</b>: 요청 <c>Authorization</c>은 토큰 앞 10자 + <c>…</c>만(스킴 이름도 쓰지 않는다), 응답 헤더·본문·파트 값·예외 문장은
/// <see cref="RtmsLogText.MaskSecrets"/>(JWT·<c>…token</c> 필드·<c>Bearer</c> 값)를 거친다.</item>
/// <item><b>본문</b>: 텍스트면 앞 64KB(바이트)까지 그대로(줄바꿈 유지). 텍스트가 아니면 바이트 수만. multipart는 파트 요약(이름·filename·Content-Type·
/// 바이트 수·선언 Content-Length·텍스트 파트 값)을 쓰고, 파일 파트(<c>fileAttachment</c> 또는 filename 있음)는 바이트 대신 SHA-256만 — 파일 파트가
/// 있으면 원문 본문은 쓰지 않는다(③ zip 바이트 미기록).</item>
/// <item><b>실패 무영향</b>: 덤프의 모든 예외는 여기서 삼키고 프로세스당 한 번만 WARN을 남긴다. 통신 결과는 바뀌지 않는다.</item>
/// </list>
/// </summary>
internal static class RtmsDump
{
    /// <summary>이 빌드에 덤프 구현이 들어 있는지(배포본 false). 하네스가 배포본에서 덤프 검사를 건너뛸 때 쓴다.</summary>
    internal static bool IsCompiledIn =>
#if KFTC_DISTRIBUTION
        false;
#else
        true;
#endif

    /// <summary>하네스용 — null이면 레지스트리 값을 따른다(운영). true/false면 레지스트리를 읽지 않고 그 값.</summary>
    internal static bool? EnabledOverride { get; set; }

    /// <summary>하네스용 — null이면 기본 폴더(<c>C:\KFTC_PosAgent\KFTCTaxLog\rtms_dump</c>). 값이 있으면 그 폴더 아래 날짜 폴더에 쓴다.</summary>
    internal static string? DirectoryOverride { get; set; }

    /// <summary>하네스용 — 이 프로세스에서 마지막으로 쓴 덤프 파일 경로(없으면 null).</summary>
    internal static string? LastWrittenPath { get; private set; }

    /// <summary>
    /// 요청 하나의 덤프를 시작한다. 꺼져 있거나 배포본이면 null(이후 호출은 모두 <c>?.</c>로 건너뛴다).
    /// </summary>
    /// <param name="api">①~④ 표기.</param>
    internal static RtmsDumpEntry? Begin(string api, HttpMethod method, string url)
    {
#if KFTC_DISTRIBUTION
        return null;
#else
        try
        {
            if (!IsEnabled())
                return null;
            return new RtmsDumpEntry(api, method.Method, url, DateTime.Now);
        }
        catch (Exception ex)
        {
            ReportFailure("시작", ex);
            return null;
        }
#endif
    }

#if !KFTC_DISTRIBUTION
    internal const string DefaultDirectory = LogPaths.LogDirectory + @"\" + LogPaths.RtmsDumpFolderName;
    private const string KeyPath = @"Software\KFTC_VAN\KFTCTaxCAP\UPDATE";
    private const string ValueName = "RTMS_DUMP";

    // 덤프 실패 WARN을 프로세스당 한 번만 남기기 위한 표시. 0 = 아직 안 남김.
    private static int _failureWarned;

    private static bool IsEnabled()
    {
        bool? forced = EnabledOverride;
        if (forced.HasValue)
            return forced.Value;
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue(ValueName) is string value && value.Trim() == "1";
    }

    internal static void ReportFailure(string stage, Exception ex)
    {
        if (Interlocked.Exchange(ref _failureWarned, 1) != 0)
            return;
        try
        {
            FileLogger.Warn(LogCategory.Update,
                $"[RTMS 덤프] {stage} 실패 — 통신 결과에는 영향 없음, 이후 덤프 실패는 기록하지 않음: {ex.GetType().Name}: {RtmsLogText.Sanitize(ex.Message)}");
        }
        catch
        {
            // 로그 자체가 실패해도 통신에는 영향을 주지 않는다.
        }
    }

    internal static void Written(string path) => LastWrittenPath = path;
#endif
}

/// <summary>
/// 덤프 한 건(요청 하나). <see cref="RtmsClient"/>가 요청 → 응답 헤더 → (예외) → 판별 결과 순으로 채우고 <see cref="Complete"/>에서 파일을 쓴다.
/// 모든 메서드는 예외를 밖으로 내보내지 않는다. 배포본에서는 만들어지지 않는다(<see cref="RtmsDump.Begin"/>이 null).
/// </summary>
internal sealed class RtmsDumpEntry
{
#if KFTC_DISTRIBUTION
    private RtmsDumpEntry()
    {
    }

    internal void CaptureRequest(HttpRequestMessage request, string? bearerToken) { }

    internal void CaptureResponse(HttpResponseMessage response, string? rawContentType) { }

    internal void CaptureException(Exception ex, string note) { }

    internal void Complete(RtmsOutcome? outcome, byte[]? body, int length, string? contentType) { }
#else
    private const int MaxTextBodyBytes = 64 * 1024;
    private const int MaxPartTextChars = 4000;
    private const string FileAttachmentName = "fileAttachment";

    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string _api;
    private readonly string _method;
    private readonly string _url;
    private readonly DateTime _startedAt;
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly List<string> _requestHeaders = new();
    private readonly List<string> _responseHeaders = new();
    private readonly List<string> _exceptions = new();
    private long? _headersAtMs;
    private string? _statusLine;
    private string? _rawContentType;
    private int _completed;

    internal RtmsDumpEntry(string api, string method, string url, DateTime startedAt)
    {
        _api = api;
        _method = method;
        _url = url;
        _startedAt = startedAt;
    }

    /// <summary>보낼 요청 헤더. <c>Authorization</c>은 토큰 앞 10자 + <c>…</c>만 남긴다(스킴 이름 생략).</summary>
    internal void CaptureRequest(HttpRequestMessage request, string? bearerToken)
    {
        try
        {
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
            {
                if (string.Equals(header.Key, "Authorization", StringComparison.OrdinalIgnoreCase))
                    continue;
                _requestHeaders.Add($"{header.Key}: {RtmsLogText.MaskSecrets(string.Join(", ", header.Value))}");
            }
            if (bearerToken is not null)
                _requestHeaders.Add($"Authorization: (스킴 생략, 토큰 앞 10자) {RtmsLogText.MaskToken(bearerToken)} (토큰 {bearerToken.Length}자)");
            if (request.Content is not null)
            {
                foreach (KeyValuePair<string, IEnumerable<string>> header in request.Content.Headers)
                    _requestHeaders.Add($"{header.Key}: {RtmsLogText.MaskSecrets(string.Join(", ", header.Value))}");
            }
            _requestHeaders.Add("(Host·Connection 등은 .NET이 보낼 때 붙인다 — 여기에는 없음)");
        }
        catch (Exception ex)
        {
            RtmsDump.ReportFailure("요청 헤더 기록", ex);
        }
    }

    /// <summary>응답 상태 줄과 헤더 전체(응답 헤더 + 콘텐츠 헤더). 본문을 읽기 전에 부른다.</summary>
    /// <param name="rawContentType">앱이 판별에 쓴 Content-Type(<c>RtmsClient.ReadRawContentType</c> 값). 헤더 목록이 .NET 재작성 값이라는 안내 줄에 쓴다(CP1 L-2).</param>
    internal void CaptureResponse(HttpResponseMessage response, string? rawContentType)
    {
        try
        {
            _rawContentType = rawContentType;
            _headersAtMs = _watch.ElapsedMilliseconds;
            _statusLine = $"HTTP/{response.Version} {(int)response.StatusCode} {response.ReasonPhrase}";
            foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers)
                _responseHeaders.Add($"{header.Key}: {RtmsLogText.MaskSecrets(string.Join(", ", header.Value))}");
            if (response.Content is not null)
            {
                foreach (KeyValuePair<string, IEnumerable<string>> header in response.Content.Headers)
                    _responseHeaders.Add($"{header.Key}: {RtmsLogText.MaskSecrets(string.Join(", ", header.Value))}");
            }
        }
        catch (Exception ex)
        {
            RtmsDump.ReportFailure("응답 헤더 기록", ex);
        }
    }

    /// <summary>실패 예외(안쪽 예외까지 4단계). <paramref name="note"/>는 앱이 붙인 분류(예: 시간 초과·호출자 취소).</summary>
    internal void CaptureException(Exception ex, string note)
    {
        try
        {
            _exceptions.Add($"[{note}]");
            int depth = 0;
            for (Exception? e = ex; e is not null && depth < 4; e = e.InnerException, depth++)
                _exceptions.Add($"  {new string(' ', depth * 2)}{e.GetType().FullName}: {RtmsLogText.MaskSecrets(e.Message)}");
        }
        catch (Exception failure)
        {
            RtmsDump.ReportFailure("예외 기록", failure);
        }
    }

    /// <summary>판별 결과와 본문(또는 파트 요약)을 붙여 파일을 쓴다. 한 번만 쓴다(두 번째 호출은 무시).</summary>
    /// <param name="body">받은 본문(없으면 null). 앞 <paramref name="length"/>바이트만 유효.</param>
    internal void Complete(RtmsOutcome? outcome, byte[]? body, int length, string? contentType)
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
            return;
        try
        {
            long totalMs = _watch.ElapsedMilliseconds;
            string text = Render(outcome, body, length, contentType, totalMs);
            string path = ReserveFilePath();
            File.WriteAllText(path, text, FileEncoding);
            RtmsDump.Written(path);
        }
        catch (Exception ex)
        {
            RtmsDump.ReportFailure("파일 쓰기", ex);
        }
    }

    // ------------------------------------------------------------------

    private string Render(RtmsOutcome? outcome, byte[]? body, int length, string? contentType, long totalMs)
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine($"# KFTCTaxCAP RTMS 원본 덤프 — {_api} (개발용 빌드, PRD §8)");
        sb.AppendLine($"시작 시각: {_startedAt:yyyy-MM-dd HH:mm:ss.fff}");
        sb.AppendLine($"앱 버전: {SafeAppVersion()}");
        sb.AppendLine();

        sb.AppendLine("## 요청");
        sb.AppendLine($"{_method} {RtmsLogText.MaskSecrets(_url)}");
        foreach (string line in _requestHeaders)
            sb.AppendLine(line);
        sb.AppendLine("본문: (없음 — 값은 전부 쿼리 문자열, PRD §3.1)");
        sb.AppendLine();

        sb.AppendLine("## 응답");
        if (_statusLine is null)
        {
            sb.AppendLine("(응답 헤더를 받지 못함)");
        }
        else
        {
            sb.AppendLine(_statusLine);
            sb.AppendLine("(헤더는 .NET이 해석한 값(공백·순서가 원문과 다를 수 있음). Content-Type 원문은: " +
                          (_rawContentType is null ? "(없음)" : RtmsLogText.MaskSecrets(_rawContentType)) + ")");
            foreach (string line in _responseHeaders)
                sb.AppendLine(line);
        }
        sb.AppendLine();

        AppendBody(sb, body, length, contentType);
        sb.AppendLine();

        sb.AppendLine("## 판별 결과");
        if (outcome is null)
        {
            sb.AppendLine("(판별 없음 — 호출자가 취소해 결과를 만들지 않음, 아래 예외 참고)");
        }
        else
        {
            AppendOutcome(sb, outcome);
        }
        sb.AppendLine();

        sb.AppendLine("## 시간");
        sb.AppendLine($"응답 헤더까지: {(_headersAtMs.HasValue ? _headersAtMs.Value.ToString(CultureInfo.InvariantCulture) + "ms" : "-")}");
        sb.AppendLine($"판별 끝까지(전체): {totalMs.ToString(CultureInfo.InvariantCulture)}ms");
        sb.AppendLine();

        sb.AppendLine("## 예외");
        if (_exceptions.Count == 0)
            sb.AppendLine("(없음)");
        else
            foreach (string line in _exceptions)
                sb.AppendLine(line);
        return sb.ToString();
    }

    private static void AppendOutcome(StringBuilder sb, RtmsOutcome outcome)
    {
        sb.AppendLine($"종류: {outcome.Kind}");
        sb.AppendLine($"respCode: {outcome.RespCode ?? "-"}");
        sb.AppendLine($"respMessage: {outcome.RespMessage ?? "-"}");
        sb.AppendLine($"상세: {outcome.Detail ?? "-"}");
        sb.AppendLine($"HTTP: {outcome.HttpStatus?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
        sb.AppendLine($"Content-Type: {outcome.ContentType ?? "-"}");
        sb.AppendLine($"본문 앞부분(결과 객체): {(outcome.BodyPreview is null ? outcome.BodyPreviewNote ?? "-" : "\"" + outcome.BodyPreview + "\"")}");
        sb.AppendLine($"서버 응답 받음(ServerAnswered): {outcome.ServerAnswered}");
    }

    private static void AppendBody(StringBuilder sb, byte[]? body, int length, string? contentType)
    {
        sb.AppendLine("## 응답 본문");
        if (body is null || length <= 0)
        {
            sb.AppendLine("(본문 없음 또는 받지 않음)");
            return;
        }
        sb.AppendLine($"바이트 수: {length.ToString(CultureInfo.InvariantCulture)}");

        string mediaType = RtmsHeaderValue.GetMediaType(contentType);
        if (mediaType.StartsWith("multipart/", StringComparison.Ordinal))
        {
            if (MultipartReader.TryParse(body, length, contentType, out MultipartBody? multipart, out string? error))
            {
                bool hasFile = AppendParts(sb, multipart!);
                if (hasFile)
                {
                    sb.AppendLine("원문: (파일 파트가 있어 기록 안 함 — 위 파트 요약 참고)");
                    return;
                }
            }
            else
            {
                sb.AppendLine($"multipart 해석 실패: {RtmsLogText.MaskSecrets(error ?? "-")}");
            }
        }

        string? text = DecodeStrictText(body, Math.Min(length, MaxTextBodyBytes), contentType, out bool truncatedChar);
        if (text is null)
        {
            sb.AppendLine("원문: (텍스트 아님 — 기록 안 함)");
            return;
        }
        bool truncated = length > MaxTextBodyBytes;
        sb.AppendLine(truncated
            ? $"원문(앞 {MaxTextBodyBytes}바이트까지{(truncatedChar ? ", 마지막 글자 잘림" : string.Empty)} — 이하 생략, 토큰 가림):"
            : "원문(토큰 가림):");
        sb.AppendLine("-----BEGIN BODY-----");
        sb.AppendLine(RtmsLogText.MaskSecrets(text));
        sb.AppendLine("-----END BODY-----");
    }

    /// <returns>파일 파트가 있었는지.</returns>
    private static bool AppendParts(StringBuilder sb, MultipartBody multipart)
    {
        sb.AppendLine($"multipart 파트 {multipart.Parts.Count}개:");
        bool hasFile = false;
        int index = 0;
        foreach (MultipartPart part in multipart.Parts)
        {
            index++;
            bool isFile = part.FileName is not null || string.Equals(part.Name, FileAttachmentName, StringComparison.Ordinal);
            var line = new StringBuilder();
            line.Append($"  [{index}] name={Quote(part.Name)}");
            if (part.FileName is not null)
                line.Append($" filename={Quote(part.FileName)}");
            line.Append($" Content-Type={RtmsLogText.MaskSecrets(part.ContentType ?? "-")}");
            line.Append($" 바이트={part.Length.ToString(CultureInfo.InvariantCulture)}");
            line.Append($" 선언 Content-Length={part.DeclaredLength?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
            if (part.IsLengthMismatch)
                line.Append(" (선언과 다름)");

            if (isFile)
            {
                hasFile = true;
                ArraySegment<byte> segment = multipart.GetSegment(part);
                line.Append($" SHA-256={Sha256Hex(segment)} (바이트 기록 안 함)");
            }
            else
            {
                ArraySegment<byte> segment = multipart.GetSegment(part);
                string? value = DecodeStrictText(segment.Array!, segment.Offset, segment.Count, part.ContentType, out _);
                if (value is null)
                    line.Append(" 값=(텍스트 아님 — 기록 안 함)");
                else
                {
                    string shown = value.Length > MaxPartTextChars ? value.Substring(0, MaxPartTextChars) + "…" : value;
                    line.Append($" 값=\"{RtmsLogText.MaskSecrets(shown).Replace("\r", "\\r").Replace("\n", "\\n")}\"");
                }
            }
            sb.AppendLine(line.ToString());
        }
        return hasFile;
    }

    private static string Quote(string? value) => value is null ? "-" : "\"" + RtmsLogText.MaskSecrets(value) + "\"";

    private static string? DecodeStrictText(byte[] buffer, int length, string? contentType, out bool truncatedChar) =>
        DecodeStrictText(buffer, 0, length, contentType, out truncatedChar);

    /// <summary>charset(없으면 UTF-8)으로 엄격하게 해석. 실패하거나 제어 문자(줄바꿈·탭 제외)가 있으면 null — 바이너리를 쓰지 않는다.</summary>
    private static string? DecodeStrictText(byte[] buffer, int offset, int count, string? contentType, out bool truncatedChar)
    {
        truncatedChar = false;
        if (count <= 0)
            return string.Empty;
        Encoding baseEncoding = RtmsHeaderValue.ResolveEncoding(RtmsHeaderValue.GetParameter(contentType, "charset")) ?? Utf8;
        Encoding strict;
        try
        {
            strict = Encoding.GetEncoding(baseEncoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch (ArgumentException)
        {
            return null;
        }

        var chars = new char[strict.GetMaxCharCount(count)];
        int charCount;
        try
        {
            // 64KB에서 자를 때 마지막 글자가 중간에서 잘릴 수 있다 — flush=false로 미완성 바이트는 버린다.
            Decoder decoder = strict.GetDecoder();
            charCount = decoder.GetChars(buffer, offset, count, chars, 0, flush: false);
            truncatedChar = !IsDecoderEmpty(decoder);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        int start = charCount > 0 && chars[0] == '\uFEFF' ? 1 : 0;
        for (int i = start; i < charCount; i++)
        {
            char c = chars[i];
            if (c < 0x20 && c != '\r' && c != '\n' && c != '\t')
                return null;
        }
        return new string(chars, start, charCount - start);
    }

    private static bool IsDecoderEmpty(Decoder decoder)
    {
        try
        {
            var probe = new char[4];
            return decoder.GetChars(Array.Empty<byte>(), 0, 0, probe, 0, flush: true) == 0;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static string Sha256Hex(ArraySegment<byte> segment)
    {
        using SHA256 sha = SHA256.Create();
        byte[] digest = sha.ComputeHash(segment.Array!, segment.Offset, segment.Count);
        return string.Concat(digest.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
    }

    private string ReserveFilePath()
    {
        string root = RtmsDump.DirectoryOverride ?? RtmsDump.DefaultDirectory;
        string folder = Path.Combine(root, _startedAt.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        string baseName = $"{_startedAt.ToString("HHmmss_fff", CultureInfo.InvariantCulture)}_{ApiNumber(_api)}";
        for (int n = 1; ; n++)
        {
            string path = Path.Combine(folder, (n == 1 ? baseName : $"{baseName}_{n}") + ".txt");
            try
            {
                // CreateNew — 같은 밀리초에 같은 API가 두 번 와도 덮어쓰지 않는다.
                using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                }
                return path;
            }
            catch (IOException) when (File.Exists(path) && n < 100)
            {
            }
        }
    }

    private static string ApiNumber(string api) => api switch
    {
        "①" => "1",
        "②" => "2",
        "③" => "3",
        "④" => "4",
        _ => "x",
    };

    private static string SafeAppVersion()
    {
        try
        {
            return AppVersionInfo.InformationalVersion;
        }
        catch
        {
            return "-";
        }
    }
#endif
}
