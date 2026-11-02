using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace KFTCTaxCAP.Protocol.Rtms;

/// <summary>
/// RTMS 응답 판별(docs/app_update/PRD.md §3.1·§3.1.1). 같은 API라도 실패 단계에 따라 응답 모양이 다르므로 <c>Content-Type</c>으로
/// 모양부터 가른 뒤 <c>respCode</c>를 찾는다.
/// <list type="number">
/// <item><c>multipart/*</c> → 파트에서 <c>respCode</c>·<c>respMessage</c>.</item>
/// <item><c>application/json</c>(또는 <c>+json</c>) → JSON에서. ③ 다운로드라도 토큰 오류는 JSON으로 온다.</item>
/// <item>그 밖(text/plain·HTML 등) 또는 1·2에서 <c>respCode</c>를 못 찾음 → 응답 형식 오류(본문 앞 최대 200자).</item>
/// <item>본문이 없거나 비어 있으면 3과 같이 처리.</item>
/// </list>
/// 판정은 <c>respCode</c>로만 한다 — <c>000</c>이면 Success, 그 밖이면 Rejected(재시도 없음). <b>HTTP 상태는 결과에 담기만 하고
/// 판정에 쓰지 않는다.</b>
/// </summary>
internal static class RtmsResponseClassifier
{
    private const string RespCodeName = "respCode";
    private const string RespMessageName = "respMessage";
    private const string FileAttachmentName = "fileAttachment";
    private const string FileLengthName = "fileLength";
    private const string FileDispositionName = "fileDisposition";
    private const string FileProgHashName = "fileProgHash";

    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    // 미리보기가 없는 이유(RtmsOutcome.BodyPreviewNote) — 로그에서 "왜 본문이 없는지"를 구분하게(CP1 L-3).
    internal const string PreviewNoteNoBody = "(본문 없음)";
    internal const string PreviewNoteNotText = "(텍스트 아님 — 기록 안 함)";
    internal const string PreviewNoteReplacedByParts = "(파트 요약으로 대체 — 상세의 받은 파트 참고)";

    /// <summary>
    /// 모델 없이 결과 종류만 판별한다(④ 완료 보고 등). <paramref name="body"/>의 앞 <paramref name="length"/>바이트만 본다.
    /// </summary>
    internal static RtmsOutcome Classify(int? httpStatus, string? contentType, byte[]? body, int length) =>
        ClassifyCore(httpStatus, contentType, body, length, out _, out _);

    /// <summary>① 토큰 발급 응답. Success인데 <c>token</c>이 없으면 Malformed.</summary>
    internal static RtmsResult<TokenResponse> ClassifyToken(int? httpStatus, string? contentType, byte[]? body, int length)
    {
        RtmsOutcome outcome = ClassifyCore(httpStatus, contentType, body, length, out var json, out var multipart);
        if (!outcome.IsSuccess)
            return new RtmsResult<TokenResponse>(outcome, null, multipart);
        if (json is null)
            return new RtmsResult<TokenResponse>(MalformedAfterSuccess(outcome, "토큰 응답이 JSON이 아님", body, length), null, multipart);
        if (!RtmsJson.TryReadToken(json, out TokenResponse? token, out string? error))
            return new RtmsResult<TokenResponse>(MalformedAfterSuccess(outcome, error!, body, length), null, multipart);
        return new RtmsResult<TokenResponse>(outcome, token, multipart);
    }

    /// <summary>② 버전 확인 응답. Success인데 버전 코드가 4자리 숫자가 아니거나 <c>latestProgVerCode</c>가 없으면 Malformed(PRD §2·§7).</summary>
    internal static RtmsResult<VersionResponse> ClassifyVersion(int? httpStatus, string? contentType, byte[]? body, int length)
    {
        RtmsOutcome outcome = ClassifyCore(httpStatus, contentType, body, length, out var json, out var multipart);
        if (!outcome.IsSuccess)
            return new RtmsResult<VersionResponse>(outcome, null, multipart);
        if (json is null)
            return new RtmsResult<VersionResponse>(MalformedAfterSuccess(outcome, "버전 응답이 JSON이 아님", body, length), null, multipart);
        if (!RtmsJson.TryReadVersion(json, out VersionResponse? version, out string? error))
            return new RtmsResult<VersionResponse>(MalformedAfterSuccess(outcome, error!, body, length), null, multipart);
        return new RtmsResult<VersionResponse>(outcome, version, multipart);
    }

    /// <summary>
    /// ③ 다운로드 응답. <c>respCode</c>를 먼저 판정하고 <c>000</c>일 때만 파일 파트를 찾는다(PRD §3.4). Success인데 multipart가 아니거나
    /// <c>fileAttachment</c>·<c>fileLength</c>·<c>fileProgHash</c> 파트가 없으면 Malformed. 크기·해시 검증은 하지 않는다(Services).
    /// </summary>
    internal static RtmsResult<DownloadParts> ClassifyDownload(int? httpStatus, string? contentType, byte[]? body, int length)
    {
        RtmsOutcome outcome = ClassifyCore(httpStatus, contentType, body, length, out _, out var multipart);
        if (!outcome.IsSuccess)
            return new RtmsResult<DownloadParts>(outcome, null, multipart);
        if (multipart is null)
            return new RtmsResult<DownloadParts>(MalformedAfterSuccess(outcome, "다운로드 성공 응답이 multipart가 아님", body, length), null, null);

        MultipartPart? file = multipart.Find(FileAttachmentName);
        string? fileLength = multipart.GetText(FileLengthName);
        string? fileHash = multipart.GetText(FileProgHashName);
        var missing = new List<string>();
        if (file is null) missing.Add(FileAttachmentName);
        if (fileLength is null) missing.Add(FileLengthName);
        if (fileHash is null) missing.Add(FileProgHashName);
        if (missing.Count > 0)
        {
            return new RtmsResult<DownloadParts>(
                MalformedAfterSuccess(outcome, $"파트 누락: {string.Join(", ", missing)} (받은 파트: {multipart.Describe()})", null, 0,
                    PreviewNoteReplacedByParts),
                null, multipart);
        }

        string? fileName = multipart.GetText(FileDispositionName)?.Trim();
        if (string.IsNullOrEmpty(fileName))
            fileName = file!.FileName;

        var parts = new DownloadParts(fileName, fileLength!.Trim(), fileHash!.Trim(), multipart.GetSegment(file!));
        return new RtmsResult<DownloadParts>(outcome, parts, multipart);
    }

    // ------------------------------------------------------------------
    // 판별 본체 — PRD §3.1.1 순서
    // ------------------------------------------------------------------

    private static RtmsOutcome ClassifyCore(
        int? httpStatus, string? contentType, byte[]? body, int length,
        out IDictionary<string, object?>? json, out MultipartBody? multipart)
    {
        json = null;
        multipart = null;
        if (body is not null && (length < 0 || length > body.Length))
            throw new ArgumentOutOfRangeException(nameof(length));

        // 4) 본문이 없거나 비어 있으면 3과 같이 처리 — 어느 모양이든 respCode를 찾을 수 없으므로 먼저 거른다(결과는 3과 같은 Malformed).
        if (body is null || length == 0)
            return RtmsOutcome.Malformed(
                $"본문 없음(HTTP {FormatStatus(httpStatus)})", null, httpStatus, contentType, bodyPreviewNote: PreviewNoteNoBody);

        string mediaType = RtmsHeaderValue.GetMediaType(contentType);

        // 1) multipart/* → 파트에서.
        if (mediaType.StartsWith("multipart/", StringComparison.Ordinal))
        {
            if (!MultipartReader.TryParse(body, length, contentType, out multipart, out string? multipartError))
                return MalformedWithBody($"multipart 해석 실패: {multipartError}", body, length, httpStatus, contentType);

            MultipartPart? codePart = multipart!.Find(RespCodeName);
            string? respCode = codePart is null ? null : multipart.GetText(codePart).Trim();
            string? respMessage = multipart.GetText(RespMessageName);
            if (string.IsNullOrEmpty(respCode))
                return MalformedWithBody($"multipart에 respCode 파트 없음(받은 파트: {multipart.Describe()})",
                    body, length, httpStatus, contentType, respMessage);
            return Decide(respCode!, respMessage, httpStatus, contentType, null, PreviewNoteReplacedByParts);
        }

        // 2) application/json(+json) → JSON에서.
        if (IsJson(mediaType))
        {
            string text = DecodeText(body, length, contentType);
            if (!RtmsJson.TryParseObject(text, out json, out string? jsonError))
                return MalformedWithBody(jsonError!, body, length, httpStatus, contentType);
            if (!RtmsJson.TryFindRespCode(json!, out string respCode, out string? respMessage))
                return MalformedWithBody("JSON에 respCode 없음", body, length, httpStatus, contentType, respMessage);
            string? rejectPreview = respCode == RtmsOutcome.SuccessCode ? null : Preview(body, length, contentType);
            return Decide(respCode, respMessage, httpStatus, contentType, rejectPreview, rejectPreview is null ? PreviewNoteNotText : null);
        }

        // 3) 그 밖 → 응답 형식 오류.
        return MalformedWithBody(
            $"respCode를 읽을 수 없는 응답 모양({(mediaType.Length == 0 ? "Content-Type 없음" : mediaType)})",
            body, length, httpStatus, contentType);
    }

    /// <summary>판정은 respCode로만(PRD §3.1). HTTP 상태는 보지 않는다.</summary>
    /// <remarks>거절이면 본문 앞부분(또는 없는 이유)을 결과에 담는다 — PRD §3.1.1 "모든 경우에 본문 앞부분"(2026-11-02 사용자 결정).
    /// 성공은 담지 않는다(① 성공 본문에는 토큰이 있다).</remarks>
    private static RtmsOutcome Decide(
        string respCode, string? respMessage, int? httpStatus, string? contentType, string? rejectPreview, string? rejectPreviewNote) =>
        respCode == RtmsOutcome.SuccessCode
            ? RtmsOutcome.Success(respCode, respMessage, httpStatus, contentType)
            : RtmsOutcome.Rejected(respCode, respMessage, httpStatus, contentType, rejectPreview, rejectPreviewNote);

    /// <summary>respCode는 000인데 필요한 필드가 없거나 형식이 틀림 → Malformed(§7 "필드 누락"·"4자리가 아님"). respCode는 로그용으로 남긴다.</summary>
    private static RtmsOutcome MalformedAfterSuccess(
        RtmsOutcome success, string detail, byte[]? body, int length, string? noteWhenNoBody = null)
    {
        if (body is not null)
            return MalformedWithBody(detail, body, length, success.HttpStatus, success.ContentType, success.RespMessage, success.RespCode);
        return RtmsOutcome.Malformed(detail, null, success.HttpStatus, success.ContentType, success.RespCode, success.RespMessage,
            noteWhenNoBody ?? PreviewNoteNoBody);
    }

    /// <summary>본문 앞부분을 붙인 Malformed. 텍스트로 해석할 수 없으면 미리보기 대신 그 이유를 적는다(CP1 L-3).</summary>
    private static RtmsOutcome MalformedWithBody(
        string detail, byte[] body, int length, int? httpStatus, string? contentType, string? respMessage = null, string? respCode = null)
    {
        string? preview = Preview(body, length, contentType);
        return RtmsOutcome.Malformed(detail, preview, httpStatus, contentType, respCode, respMessage,
            preview is null ? PreviewNoteNotText : null);
    }

    private static bool IsJson(string mediaType) =>
        mediaType == "application/json" || mediaType.EndsWith("+json", StringComparison.Ordinal);

    private static string FormatStatus(int? httpStatus) =>
        httpStatus?.ToString(CultureInfo.InvariantCulture) ?? "-";

    private static string DecodeText(byte[] body, int length, string? contentType)
    {
        Encoding encoding = RtmsHeaderValue.ResolveEncoding(RtmsHeaderValue.GetParameter(contentType, "charset")) ?? Utf8;
        string text = encoding.GetString(body, 0, length);
        return text.Length > 0 && text[0] == '﻿' ? text.Substring(1) : text;
    }

    /// <summary>
    /// 본문 앞부분 최대 200자(PRD §3.1.1-3). charset(없으면 UTF-8)으로 엄격하게 해석해 실패하거나 제어 문자(줄바꿈·탭 제외)가 섞여
    /// 있으면 바이너리로 보고 null — 로그에 바이너리를 남기지 않는다.
    /// </summary>
    internal static string? Preview(byte[] body, int length, string? contentType)
    {
        if (length <= 0)
            return null;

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

        int maxChars = RtmsOutcome.BodyPreviewMaxChars;
        int byteCount = Math.Min(length, maxChars * 4);
        var chars = new char[strict.GetMaxCharCount(byteCount)];
        int charCount;
        try
        {
            // flush=false — 앞부분만 자르면 마지막 글자가 중간에서 잘릴 수 있으므로 미완성 바이트는 버린다(예외로 보지 않음).
            charCount = strict.GetDecoder().GetChars(body, 0, byteCount, chars, 0, flush: byteCount == length);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        int start = charCount > 0 && chars[0] == '﻿' ? 1 : 0;
        int take = Math.Min(charCount - start, maxChars);
        for (int i = start; i < start + take; i++)
        {
            char c = chars[i];
            if (c < 0x20 && c != '\r' && c != '\n' && c != '\t')
                return null;
        }
        return new string(chars, start, take);
    }
}
