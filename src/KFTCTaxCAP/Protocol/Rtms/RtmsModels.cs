using System;
using System.Collections.Generic;
using System.Linq;

namespace KFTCTaxCAP.Protocol.Rtms;

/// <summary>
/// RTMS API 요청 고정값·경로(docs/app_update/PRD.md §3.1~§3.5). 서버 주소(<c>https://biz…</c>/<c>tbiz…</c>)와
/// 단말 식별값은 Services 계층(<c>RtmsEndpoint</c>/<c>UpdateIdentity</c>)이 정한다 — 여기에는 API 계약상 고정인 값만 둔다.
/// </summary>
internal static class RtmsConstants
{
    /// <summary>모델코드 <c>model_code</c>(PRD §3.1, 사용자 지정).</summary>
    internal const string ModelCode = "P92";

    /// <summary>프로그램 유형 <c>prog_type_code</c>(PRD §3.1, 사용자 지정).</summary>
    internal const string ProgTypeCode = "1100";

    /// <summary>고정 헤더 <c>User-Agent</c>(PRD §3.1).</summary>
    internal const string UserAgent = "TMSTRANSFER";

    /// <summary>고정 헤더 <c>Accept</c> — ①②④(PRD §3.1).</summary>
    internal const string Accept = "application/json";

    /// <summary>
    /// ③ 다운로드의 <c>Accept</c>(PRD §3.1·§10 S11). tbiz 실측(2026-11-09): <c>application/json</c>만 보내면 HTTP 200 <c>text/plain</c>
    /// "내부 오류"가 오고, 이 값이면 multipart <c>000</c>. <c>application/json</c>을 함께 넣어 ③ 거절이 JSON으로 와도 받을 수 있게 한다.
    /// </summary>
    internal const string AcceptDownload = "multipart/form-data, application/json";

    /// <summary>① POS 토큰 발급 — GET(PRD §3.2).</summary>
    internal const string TokenPath = "/token/tmstransfer";

    /// <summary>② 펌웨어 버전 확인 — GET(PRD §3.3).</summary>
    internal const string VersionPath = "/tmstransfer/program/version";

    /// <summary>③ 펌웨어 업데이트(다운로드) — POST, 파라미터는 쿼리 문자열(PRD §3.4).</summary>
    internal const string DownloadPath = "/tmstransfer/program/download";

    /// <summary>④ 펌웨어 업데이트 완료 — POST, 파라미터는 쿼리 문자열(PRD §3.5).</summary>
    internal const string ConfirmPath = "/tmstransfer/program/download/confirm";

    /// <summary>
    /// ① 경로 + 쿼리. 쿼리 이름은 스네이크 표기(PRD §3.2 — 설계서 URL 칸의 카멜 표기는 틀림, 2026-10-26 확정).
    /// </summary>
    internal static string BuildTokenPathAndQuery(string terminalProductNumber, string terminalId) =>
        TokenPath
        + "?terminal_product_number=" + Uri.EscapeDataString(terminalProductNumber)
        + "&terminal_id=" + Uri.EscapeDataString(terminalId);

    /// <summary>② 경로 + 쿼리. GET이므로 설계서의 "Request Body" 값을 쿼리로 보낸다(PRD §3.3).</summary>
    internal static string BuildVersionPathAndQuery(string currentProgVerCode) =>
        VersionPath
        + "?model_code=" + Uri.EscapeDataString(ModelCode)
        + "&prog_type_code=" + Uri.EscapeDataString(ProgTypeCode)
        + "&prog_ver_code=" + Uri.EscapeDataString(currentProgVerCode);

    /// <summary>
    /// ③ 경로 + 쿼리. POST이지만 값은 본문이 아니라 쿼리 문자열로 보낸다 — 서버팀 확인(2026-11-04, 설계서의 JSON 본문 표기는 틀림).
    /// <paramref name="targetProgVerCode"/> = 받을 버전 4자리.
    /// </summary>
    internal static string BuildDownloadPathAndQuery(string targetProgVerCode)
    {
        if (!RtmsVersion.TryParseCode(targetProgVerCode, out _))
            throw new ArgumentException($"버전 코드가 숫자 4자리가 아님: \"{targetProgVerCode}\"", nameof(targetProgVerCode));

        return DownloadPath
            + "?model_code=" + Uri.EscapeDataString(ModelCode)
            + "&prog_type_code=" + Uri.EscapeDataString(ProgTypeCode)
            + "&prog_ver_code=" + Uri.EscapeDataString(targetProgVerCode);
    }

    /// <summary>④ 경로 + 쿼리(PRD §3.5, 서버팀 확인 2026-11-04 — 본문 없음). 파라미터 순서는 설계서 표 순서, 철자 <c>term_unique_no</c> 그대로.</summary>
    internal static string BuildConfirmPathAndQuery(ConfirmRequest request)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrEmpty(request.PosUniqueNo))
            throw new ArgumentException("term_unique_no가 비어 있음 — 호출 전에 중단해야 한다(PRD §3.5).", nameof(request));
        if (!RtmsVersion.TryParseCode(request.ProgVerCode, out _))
            throw new ArgumentException($"버전 코드가 숫자 4자리가 아님: \"{request.ProgVerCode}\"", nameof(request));

        return ConfirmPath
            + "?term_unique_no=" + Uri.EscapeDataString(request.PosUniqueNo)
            + "&model_code=" + Uri.EscapeDataString(ModelCode)
            + "&prog_type_code=" + Uri.EscapeDataString(ProgTypeCode)
            + "&prog_ver_code=" + Uri.EscapeDataString(request.ProgVerCode)
            + "&reg_no=" + Uri.EscapeDataString(request.RegNo)
            + "&term_no=" + Uri.EscapeDataString(request.TermNo);
    }
}

/// <summary>① 토큰 발급 응답(PRD §3.2). 토큰은 메모리로만 쓰고 저장하지 않는다.</summary>
internal sealed class TokenResponse
{
    internal TokenResponse(string token, string? expireDatetime)
    {
        Token = token;
        ExpireDatetime = expireDatetime;
    }

    /// <summary>JWT 원문 — 로그에는 앞 10자 + <c>…</c>만 남긴다(PRD §7).</summary>
    internal string Token { get; }

    /// <summary><c>expireDatetime</c>(<c>yyyyMMddHHmmss</c>) 원문. 응답에 없으면 null.</summary>
    internal string? ExpireDatetime { get; }
}

/// <summary>② 응답의 <c>updateList[]</c> 항목(PRD §3.3). 서버 철자 <c>progVerCode</c>/<c>progSummary</c>/<c>progDetail</c>.</summary>
internal sealed class UpdateEntry
{
    internal UpdateEntry(RtmsVersion version, string summary, string detail)
    {
        Version = version;
        Summary = summary;
        Detail = detail;
    }

    internal RtmsVersion Version { get; }

    /// <summary>4자리 코드(<c>progVerCode</c>).</summary>
    internal string VerCode => Version.ToCode();

    /// <summary><c>progSummary</c>. 없으면 빈 문자열.</summary>
    internal string Summary { get; }

    /// <summary><c>progDetail</c> — <c>\r\n</c> 구분 여러 줄 문자열 원문. 없으면 빈 문자열.</summary>
    internal string Detail { get; }

    /// <summary><see cref="Detail"/>을 줄 단위로(<c>\r\n</c>/<c>\n</c>) 나눈 목록. 빈 줄은 뺀다(PRD §3.3 "줄 단위로 그대로").</summary>
    internal IReadOnlyList<string> DetailLines =>
        Detail.Replace("\r\n", "\n").Split('\n').Where(line => line.Length > 0).ToArray();
}

/// <summary>② 펌웨어 버전 확인 응답(PRD §3.3).</summary>
internal sealed class VersionResponse
{
    internal VersionResponse(RtmsVersion latestVersion, string progTypeName, IReadOnlyList<UpdateEntry> updates)
    {
        LatestVersion = latestVersion;
        ProgTypeName = progTypeName;
        Updates = updates;
    }

    /// <summary><c>latestProgVerCode</c>.</summary>
    internal RtmsVersion LatestVersion { get; }

    /// <summary><c>latestProgVerCode</c> 4자리 코드.</summary>
    internal string LatestVerCode => LatestVersion.ToCode();

    /// <summary><c>progTypeName</c>. 없으면 빈 문자열.</summary>
    internal string ProgTypeName { get; }

    /// <summary><c>updateList[]</c> — 서버가 준 순서 그대로. 없으면 빈 목록.</summary>
    internal IReadOnlyList<UpdateEntry> Updates { get; }

    /// <summary>
    /// 버전 내림차순으로 정렬한 목록(최신이 맨 앞). 서버 정렬을 믿지 않는다(PRD §3.3) — 화면의 "최근 3개"는 이 목록의 앞 3개(Phase 48).
    /// </summary>
    internal IReadOnlyList<UpdateEntry> GetUpdatesNewestFirst() =>
        Updates.OrderByDescending(entry => entry.Version).ToArray();
}

/// <summary>
/// ③ 다운로드 성공 응답의 파트 값(PRD §3.4). 파일 본체는 복사하지 않고 응답 버퍼의 구간(<see cref="File"/>)으로 넘긴다(x86 메모리).
/// 크기·해시 검증은 Services 계층(<c>DownloadVerifier</c>)이 한다 — 여기서는 원문 문자열만 담는다.
/// </summary>
internal sealed class DownloadParts
{
    internal DownloadParts(string? fileName, string fileLength, string fileHash, ArraySegment<byte> file)
    {
        FileName = fileName;
        FileLength = fileLength;
        FileHash = fileHash;
        File = file;
    }

    /// <summary><c>fileDisposition</c> 파트(파일명만). 없으면 <c>fileAttachment</c> 파트의 <c>filename</c>, 둘 다 없으면 null.</summary>
    internal string? FileName { get; }

    /// <summary><c>fileLength</c> 파트 원문(숫자 문자열이어야 함 — 숫자 여부는 검증 단계가 판단).</summary>
    internal string FileLength { get; }

    /// <summary><c>fileProgHash</c> 파트 원문(SHA-256 소문자 hex 64자 기대).</summary>
    internal string FileHash { get; }

    /// <summary><c>fileAttachment</c> 파트 본문 — 응답 버퍼 원본·오프셋·길이(복사본 아님).</summary>
    internal ArraySegment<byte> File { get; }
}

/// <summary>④ 완료 보고 요청 값(PRD §3.5). <c>model_code</c>·<c>prog_type_code</c>는 <see cref="RtmsConstants"/> 고정값을 쓴다.</summary>
internal sealed class ConfirmRequest
{
    internal ConfirmRequest(string posUniqueNo, string progVerCode, string regNo, string termNo)
    {
        PosUniqueNo = posUniqueNo;
        ProgVerCode = progVerCode;
        RegNo = regNo;
        TermNo = termNo;
    }

    /// <summary><c>term_unique_no</c>(서버 필드명 — 설계서의 pos_uniqure_no는 틀림) — 키오스크 고유번호 앞 10자리 + 12번째 자리(11자리)(산출은 Services).</summary>
    internal string PosUniqueNo { get; }

    /// <summary><c>prog_ver_code</c> — 설치를 마친(지금 실행 중인) 버전 4자리.</summary>
    internal string ProgVerCode { get; }

    /// <summary><c>reg_no</c>.</summary>
    internal string RegNo { get; }

    /// <summary><c>term_no</c>.</summary>
    internal string TermNo { get; }
}
