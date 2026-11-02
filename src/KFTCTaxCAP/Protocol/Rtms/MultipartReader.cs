using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace KFTCTaxCAP.Protocol.Rtms;

/// <summary>
/// multipart 응답의 파트 하나(docs/app_update/PRD.md §3.4). 본문은 복사하지 않고 원본 버퍼의 오프셋·길이로만 가리킨다.
/// </summary>
internal sealed class MultipartPart
{
    internal MultipartPart(string? name, string? fileName, string? contentType, long? declaredLength, int offset, int length)
    {
        Name = name;
        FileName = fileName;
        ContentType = contentType;
        DeclaredLength = declaredLength;
        Offset = offset;
        Length = length;
    }

    /// <summary><c>Content-Disposition</c>의 <c>name</c>. 없으면 null.</summary>
    internal string? Name { get; }

    /// <summary><c>Content-Disposition</c>의 <c>filename</c>(또는 <c>filename*</c>). 없으면 null.</summary>
    internal string? FileName { get; }

    /// <summary>파트 <c>Content-Type</c> 원문. 없으면 null.</summary>
    internal string? ContentType { get; }

    /// <summary>파트 <c>Content-Length</c> 헤더 값. 없거나 숫자가 아니면 null.</summary>
    internal long? DeclaredLength { get; }

    /// <summary>원본 버퍼에서 파트 본문 시작 위치.</summary>
    internal int Offset { get; }

    /// <summary>파트 본문 바이트 수(경계 기준 — 다음 경계 앞 줄바꿈 제외).</summary>
    internal int Length { get; }

    /// <summary>
    /// 선언된 <c>Content-Length</c>가 있는데 경계 기준 길이와 다름. 판정에는 쓰지 않는다 — Services가 WARN 로그만 남긴다
    /// (development_plan.md Phase 46 위험 #3, 판정은 <c>fileLength</c>·해시가 한다).
    /// </summary>
    internal bool IsLengthMismatch => DeclaredLength.HasValue && DeclaredLength.Value != Length;
}

/// <summary>
/// 파싱된 multipart 본문. <see cref="Buffer"/>는 호출자가 넘긴 원본 배열 그대로다(복사 없음).
/// </summary>
internal sealed class MultipartBody
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    internal MultipartBody(byte[] buffer, string boundary, IReadOnlyList<MultipartPart> parts)
    {
        Buffer = buffer;
        Boundary = boundary;
        Parts = parts;
    }

    internal byte[] Buffer { get; }

    internal string Boundary { get; }

    /// <summary>본문에 나온 순서대로의 파트 목록.</summary>
    internal IReadOnlyList<MultipartPart> Parts { get; }

    /// <summary>이름으로 파트를 찾는다(대소문자 구분, 순서 무관). 같은 이름이 여럿이면 첫 번째. 없으면 null.</summary>
    internal MultipartPart? Find(string name)
    {
        foreach (MultipartPart part in Parts)
        {
            if (string.Equals(part.Name, name, StringComparison.Ordinal))
                return part;
        }
        return null;
    }

    /// <summary>파트 본문 구간(원본 버퍼 + 오프셋 + 길이, 복사본 아님).</summary>
    internal ArraySegment<byte> GetSegment(MultipartPart part) => new(Buffer, part.Offset, part.Length);

    /// <summary>
    /// 텍스트 파트 값. 파트 <c>Content-Type</c>의 charset으로, 없거나 모르는 charset이면 UTF-8로 해석한다.
    /// 텍스트 파트(<c>respCode</c>·<c>fileLength</c> 등)에만 쓴다 — 파일 파트에는 쓰지 않는다.
    /// </summary>
    internal string GetText(MultipartPart part)
    {
        Encoding encoding = RtmsHeaderValue.ResolveEncoding(RtmsHeaderValue.GetParameter(part.ContentType, "charset")) ?? Utf8;
        string text = encoding.GetString(Buffer, part.Offset, part.Length);
        return text.Length > 0 && text[0] == '﻿' ? text.Substring(1) : text;
    }

    /// <summary>이름으로 찾은 텍스트 파트 값. 파트가 없으면 null.</summary>
    internal string? GetText(string name)
    {
        MultipartPart? part = Find(name);
        return part is null ? null : GetText(part);
    }

    /// <summary>
    /// 로그용 요약 — 파트 이름·길이·선언 길이만(바이너리 내용은 넣지 않는다, development_plan.md P46-2 로그 규칙).
    /// 예: <c>respCode(3) respMessage(13) fileAttachment(19576, 선언 19576)</c>.
    /// </summary>
    internal string Describe()
    {
        var builder = new StringBuilder();
        foreach (MultipartPart part in Parts)
        {
            if (builder.Length > 0)
                builder.Append(' ');
            builder.Append(RtmsLogText.Sanitize(part.Name, 40) ?? "(이름 없음)").Append('(').Append(part.Length.ToString(CultureInfo.InvariantCulture));
            if (part.IsLengthMismatch)
                builder.Append(", 선언 ").Append(part.DeclaredLength!.Value.ToString(CultureInfo.InvariantCulture)).Append(" 불일치");
            builder.Append(')');
        }
        return builder.Length == 0 ? "(파트 없음)" : builder.ToString();
    }
}

/// <summary>
/// multipart 응답 파서(PRD §3.4 — net48에는 multipart 응답 파서가 없어 직접 둔다). 본문을 문자열로 바꾸지 않고 바이트 단위로
/// 자른다(zip 바이트 보존).
///
/// <para>규칙(development_plan.md P46-1):
/// <list type="bullet">
/// <item>boundary는 응답 <c>Content-Type</c>에서 읽는다 — 따옴표 유무·매개변수 이름 대소문자·순서 무관.</item>
/// <item>첫 경계만 본문 맨 앞의 <c>--{boundary}</c>(앞에 preamble이 있으면 건너뜀). 그 뒤 경계는 줄바꿈을 포함한
/// <c>\r\n--{boundary}</c> 바이트열 <b>전체</b>로만 찾는다 — 파일 바이트 안의 <c>\r\n--</c>·경계 일부에 속지 않는다.</item>
/// <item>줄바꿈은 첫 경계 줄의 줄 끝으로 정한다. <c>\r\n</c>이 기본이고, <c>\n</c>만 쓴 본문이면 구분자를 <c>\n--{boundary}</c>로 한다
/// (위험 #2).</item>
/// <item>파트 본문 = 헤더 뒤 첫 빈 줄 다음부터 다음 구분자 직전까지. 구분자 맨 앞의 줄바꿈은 본문이 아니다(RFC 2046) —
/// 그래서 본문 끝 위치는 구분자의 시작 위치 그대로다(±2 오류 방지).</item>
/// <item>구분자 뒤가 <c>--</c>(끝 경계) 또는 공백*·줄바꿈이 아니면 진짜 경계가 아니므로 계속 찾는다.</item>
/// <item>끝 경계 <c>--{boundary}--</c>가 없으면(잘린 응답) 실패.</item>
/// </list></para>
/// </summary>
internal static class MultipartReader
{
    /// <summary>파트 헤더 블록 최대 크기 — 이 안에서 빈 줄을 못 찾으면 형식 오류(바이너리를 헤더로 끝없이 읽지 않게).</summary>
    private const int MaxHeaderBlockBytes = 16 * 1024;

    /// <summary>RFC 2046 boundary 최대 길이.</summary>
    private const int MaxBoundaryLength = 70;

    private static readonly Encoding HeaderEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// <c>Content-Type</c>에서 boundary를 읽는다(<c>boundary=abc</c>/<c>boundary="abc"</c>/<c>BOUNDARY=abc</c>, 다른 매개변수와
    /// 순서 무관). 없거나 비었거나 70자를 넘으면 false.
    /// </summary>
    internal static bool TryGetBoundary(string? contentType, out string boundary)
    {
        boundary = RtmsHeaderValue.GetParameter(contentType, "boundary") ?? string.Empty;
        if (boundary.Length == 0 || boundary.Length > MaxBoundaryLength)
            return false;
        foreach (char c in boundary)
        {
            if (c > 0x7E || c < 0x20)
                return false;
        }
        return true;
    }

    /// <summary>
    /// <paramref name="body"/>의 앞 <paramref name="length"/>바이트를 multipart로 파싱한다. 실패하면 false + <paramref name="error"/>
    /// (형식 오류 요약). 성공해도 파트가 0개일 수 있다(끝 경계만 있는 본문).
    /// </summary>
    internal static bool TryParse(byte[]? body, int length, string? contentType, out MultipartBody? result, out string? error)
    {
        result = null;
        error = null;

        if (body is null || length <= 0)
        {
            error = "본문 없음";
            return false;
        }
        if (length > body.Length)
            throw new ArgumentOutOfRangeException(nameof(length), "length가 버퍼 크기보다 크다.");

        if (!TryGetBoundary(contentType, out string boundary))
        {
            error = $"Content-Type에 boundary 없음({contentType ?? "-"})";
            return false;
        }

        byte[] dashBoundary = Encoding.ASCII.GetBytes("--" + boundary);

        // 1) 첫 경계 — 본문 맨 앞. 앞에 preamble이 있으면 줄바꿈 + 경계로 찾는다.
        int firstBoundary;
        if (StartsWithAt(body, length, 0, dashBoundary))
        {
            firstBoundary = 0;
        }
        else
        {
            int found = IndexOf(body, 0, length, Concat(new byte[] { (byte)'\n' }, dashBoundary));
            if (found < 0)
            {
                error = $"첫 경계(--{boundary}) 없음";
                return false;
            }
            firstBoundary = found + 1;
        }

        int position = firstBoundary + dashBoundary.Length;
        if (StartsWithAt(body, length, position, DoubleDash))
        {
            // 첫 경계가 곧 끝 경계 — 파트 없음.
            result = new MultipartBody(body, boundary, Array.Empty<MultipartPart>());
            return true;
        }

        // 2) 첫 경계 줄의 줄 끝으로 줄바꿈 방식을 정한다.
        position = SkipLinearWhitespace(body, length, position);
        bool crlf;
        if (StartsWithAt(body, length, position, Crlf))
        {
            crlf = true;
            position += 2;
        }
        else if (position < length && body[position] == (byte)'\n')
        {
            crlf = false;
            position += 1;
        }
        else
        {
            error = position >= length ? "첫 경계 뒤에서 본문이 끝남(잘린 응답)" : "첫 경계 줄 끝에 줄바꿈 없음";
            return false;
        }

        byte[] delimiter = Concat(crlf ? Crlf : Lf, dashBoundary);
        var parts = new List<MultipartPart>();

        // 3) 파트 반복: 헤더 → 빈 줄 → 본문 → 구분자.
        while (true)
        {
            if (!TryReadHeaders(body, length, position, out PartHeaders headers, out int bodyStart, out error))
                return false;

            int bodyEnd = FindDelimiter(body, length, bodyStart, delimiter, out int afterDelimiter, out bool isClose);
            if (bodyEnd < 0)
            {
                error = $"끝 경계(--{boundary}--) 없음 — 잘린 응답(파트 {parts.Count + 1}번째 '{headers.Name ?? "?"}' 본문 중)";
                return false;
            }

            parts.Add(new MultipartPart(headers.Name, headers.FileName, headers.ContentType, headers.ContentLength,
                bodyStart, bodyEnd - bodyStart));

            if (isClose)
                break;

            position = afterDelimiter;
        }

        result = new MultipartBody(body, boundary, parts);
        return true;
    }

    // ------------------------------------------------------------------
    // 구분자 검색
    // ------------------------------------------------------------------

    /// <summary>
    /// <paramref name="from"/>부터 진짜 구분자를 찾아 그 시작 위치(= 파트 본문 끝)를 돌려준다. 못 찾으면 -1.
    /// 구분자 바이트열 전체가 일치하고, 그 뒤가 <c>--</c>(끝 경계) 또는 공백*·줄바꿈일 때만 진짜로 본다.
    /// <paramref name="afterDelimiter"/>는 다음 파트 헤더 시작 위치(끝 경계면 의미 없음).
    /// </summary>
    private static int FindDelimiter(byte[] body, int length, int from, byte[] delimiter, out int afterDelimiter, out bool isClose)
    {
        afterDelimiter = -1;
        isClose = false;
        int searchFrom = from;
        while (true)
        {
            int index = IndexOf(body, searchFrom, length, delimiter);
            if (index < 0)
                return -1;

            int position = index + delimiter.Length;
            if (StartsWithAt(body, length, position, DoubleDash))
            {
                isClose = true;
                return index;
            }

            int lineEnd = SkipLinearWhitespace(body, length, position);
            if (StartsWithAt(body, length, lineEnd, Crlf))
            {
                afterDelimiter = lineEnd + 2;
                return index;
            }
            if (lineEnd < length && body[lineEnd] == (byte)'\n')
            {
                afterDelimiter = lineEnd + 1;
                return index;
            }

            // 본문 끝에서 끊긴 구분자(뒤에 아무것도 없음)는 잘린 응답 — 진짜 구분자로 보지 않는다.
            // 그 밖(경계 뒤에 다른 글자)은 파일 바이트 우연 일치이므로 한 바이트 뒤부터 다시 찾는다.
            searchFrom = index + 1;
        }
    }

    /// <summary>바이트열 전체 비교 검색(첫 바이트 후보를 찾은 뒤 나머지 전부를 비교한다).</summary>
    private static int IndexOf(byte[] body, int from, int length, byte[] pattern)
    {
        int last = length - pattern.Length;
        byte first = pattern[0];
        int i = from;
        while (i <= last)
        {
            int candidate = Array.IndexOf(body, first, i, last - i + 1);
            if (candidate < 0)
                return -1;
            if (StartsWithAt(body, length, candidate, pattern))
                return candidate;
            i = candidate + 1;
        }
        return -1;
    }

    private static bool StartsWithAt(byte[] body, int length, int position, byte[] pattern)
    {
        if (position < 0 || position + pattern.Length > length)
            return false;
        for (int k = 0; k < pattern.Length; k++)
        {
            if (body[position + k] != pattern[k])
                return false;
        }
        return true;
    }

    private static int SkipLinearWhitespace(byte[] body, int length, int position)
    {
        while (position < length && (body[position] == (byte)' ' || body[position] == (byte)'\t'))
            position++;
        return position;
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var result = new byte[a.Length + b.Length];
        System.Buffer.BlockCopy(a, 0, result, 0, a.Length);
        System.Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
        return result;
    }

    private static readonly byte[] Crlf = { (byte)'\r', (byte)'\n' };
    private static readonly byte[] Lf = { (byte)'\n' };
    private static readonly byte[] DoubleDash = { (byte)'-', (byte)'-' };

    // ------------------------------------------------------------------
    // 파트 헤더
    // ------------------------------------------------------------------

    private struct PartHeaders
    {
        internal string? Name;
        internal string? FileName;
        internal string? ContentType;
        internal long? ContentLength;
    }

    /// <summary>
    /// <paramref name="position"/>부터 헤더 줄을 읽어 첫 빈 줄에서 멈춘다(줄 끝 <c>\r\n</c> 또는 <c>\n</c>).
    /// <paramref name="bodyStart"/> = 빈 줄 바로 다음. 헤더 줄만 문자열로 해석한다(본문은 건드리지 않음).
    /// </summary>
    private static bool TryReadHeaders(byte[] body, int length, int position, out PartHeaders headers, out int bodyStart, out string? error)
    {
        headers = default;
        bodyStart = -1;
        error = null;
        int limit = Math.Min(length, position + MaxHeaderBlockBytes);
        int lineStart = position;

        while (true)
        {
            int newline = lineStart < limit ? Array.IndexOf(body, (byte)'\n', lineStart, limit - lineStart) : -1;
            if (newline < 0)
            {
                error = limit >= length ? "파트 헤더 중 본문이 끝남(잘린 응답)" : "파트 헤더 끝(빈 줄)을 찾지 못함";
                return false;
            }

            int lineEnd = newline > lineStart && body[newline - 1] == (byte)'\r' ? newline - 1 : newline;
            if (lineEnd == lineStart)
            {
                bodyStart = newline + 1;
                return true;
            }

            string line = HeaderEncoding.GetString(body, lineStart, lineEnd - lineStart);
            int colon = line.IndexOf(':');
            if (colon > 0)
            {
                string headerName = line.Substring(0, colon).Trim();
                string headerValue = line.Substring(colon + 1).Trim();
                if (headerName.Equals("Content-Disposition", StringComparison.OrdinalIgnoreCase))
                {
                    headers.Name = RtmsHeaderValue.GetParameter(headerValue, "name");
                    headers.FileName = RtmsHeaderValue.GetExtendedParameter(headerValue, "filename")
                                       ?? RtmsHeaderValue.GetParameter(headerValue, "filename");
                }
                else if (headerName.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    headers.ContentType = headerValue;
                }
                else if (headerName.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    headers.ContentLength = long.TryParse(headerValue, NumberStyles.None, CultureInfo.InvariantCulture, out long declared)
                        ? declared
                        : (long?)null;
                }
            }

            lineStart = newline + 1;
        }
    }
}

/// <summary>
/// 헤더 값(<c>type/subtype; key=value; key="value"</c>) 해석 도우미 — 응답 <c>Content-Type</c>과 파트 <c>Content-Disposition</c> 공용.
/// </summary>
internal static class RtmsHeaderValue
{
    /// <summary>미디어 타입(<c>;</c> 앞, 소문자, 공백 제거). 비었으면 빈 문자열.</summary>
    internal static string GetMediaType(string? headerValue)
    {
        if (string.IsNullOrWhiteSpace(headerValue))
            return string.Empty;
        int semicolon = headerValue!.IndexOf(';');
        string media = semicolon >= 0 ? headerValue.Substring(0, semicolon) : headerValue;
        return media.Trim().ToLowerInvariant();
    }

    /// <summary>매개변수 값(이름 대소문자 무시, 따옴표 제거·역슬래시 이스케이프 해제). 없으면 null.</summary>
    internal static string? GetParameter(string? headerValue, string name)
    {
        if (string.IsNullOrEmpty(headerValue))
            return null;
        foreach (KeyValuePair<string, string> pair in ParseParameters(headerValue!))
        {
            if (pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
                return pair.Value;
        }
        return null;
    }

    /// <summary>RFC 5987 확장 매개변수(<c>name*=UTF-8''%EC%..</c>) 값. 없거나 해석 불가면 null.</summary>
    internal static string? GetExtendedParameter(string? headerValue, string name)
    {
        string? raw = GetParameter(headerValue, name + "*");
        if (raw is null)
            return null;
        int first = raw.IndexOf('\'');
        int second = first >= 0 ? raw.IndexOf('\'', first + 1) : -1;
        if (second < 0)
            return null;
        string charset = raw.Substring(0, first);
        string encoded = raw.Substring(second + 1);
        Encoding encoding = ResolveEncoding(charset) ?? Encoding.UTF8;
        try
        {
            var bytes = new List<byte>(encoded.Length);
            for (int i = 0; i < encoded.Length; i++)
            {
                if (encoded[i] == '%' && i + 2 < encoded.Length
                    && byte.TryParse(encoded.Substring(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                {
                    bytes.Add(b);
                    i += 2;
                }
                else
                {
                    bytes.Add((byte)encoded[i]);
                }
            }
            return encoding.GetString(bytes.ToArray());
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>charset 이름 → 인코딩. 비었거나 모르는 이름이면 null.</summary>
    internal static Encoding? ResolveEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
            return null;
        try
        {
            return Encoding.GetEncoding(charset!.Trim().Trim('"'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static IEnumerable<KeyValuePair<string, string>> ParseParameters(string headerValue)
    {
        // 첫 토큰(미디어 타입 또는 disposition-type)은 건너뛴다. 따옴표 안의 ';'는 구분자가 아니다.
        int i = 0;
        int n = headerValue.Length;
        bool first = true;
        while (i < n)
        {
            bool quoted = false;
            var token = new StringBuilder();
            for (; i < n; i++)
            {
                char c = headerValue[i];
                if (quoted && c == '\\' && i + 1 < n)
                {
                    token.Append(c).Append(headerValue[++i]);
                    continue;
                }
                if (c == '"')
                    quoted = !quoted;
                else if (c == ';' && !quoted)
                    break;
                token.Append(c);
            }
            i++; // ';' 건너뜀

            if (first)
            {
                first = false;
                if (token.ToString().IndexOf('=') < 0)
                    continue; // 미디어 타입 토큰
            }

            string text = token.ToString();
            int eq = text.IndexOf('=');
            if (eq <= 0)
                continue;
            string key = text.Substring(0, eq).Trim();
            string value = text.Substring(eq + 1).Trim();
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                value = Unescape(value.Substring(1, value.Length - 2));
            yield return new KeyValuePair<string, string>(key, value);
        }
    }

    private static string Unescape(string quoted)
    {
        if (quoted.IndexOf('\\') < 0)
            return quoted;
        var builder = new StringBuilder(quoted.Length);
        for (int i = 0; i < quoted.Length; i++)
        {
            if (quoted[i] == '\\' && i + 1 < quoted.Length)
                i++;
            builder.Append(quoted[i]);
        }
        return builder.ToString();
    }
}
