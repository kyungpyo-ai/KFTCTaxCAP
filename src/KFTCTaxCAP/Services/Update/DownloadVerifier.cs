using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Diagnostics;

namespace KFTCTaxCAP.Services.Update;

/// <summary>③ 다운로드 검증 결과(PRD §3.4·§7 "크기·해시 불일치 — ERROR(기대값·실제값)").</summary>
internal sealed class DownloadVerification
{
    internal DownloadVerification(bool isValid, string? failure, string expectedLength, long actualLength, string expectedHash, string actualHash)
    {
        IsValid = isValid;
        Failure = failure;
        // CP1 L-2 — 서버 유래 원문(fileLength·fileProgHash)은 정리해서 담는다(바이너리·제어 문자·과도한 길이 방지).
        ExpectedLength = RtmsLogText.Sanitize(expectedLength, 40) ?? string.Empty;
        ActualLength = actualLength;
        ExpectedHash = RtmsLogText.Sanitize(expectedHash, 80) ?? string.Empty;
        ActualHash = actualHash;
    }

    internal bool IsValid { get; }

    /// <summary>실패 요약(크기·해시 중 어느 쪽이 왜 틀렸는지). 통과면 null.</summary>
    internal string? Failure { get; }

    /// <summary><c>fileLength</c> 파트 원문.</summary>
    internal string ExpectedLength { get; }

    /// <summary><c>fileAttachment</c> 파트 실제 바이트 수.</summary>
    internal long ActualLength { get; }

    /// <summary><c>fileProgHash</c> 파트 원문.</summary>
    internal string ExpectedHash { get; }

    /// <summary><c>fileAttachment</c> 파트 바이트의 SHA-256(소문자 hex 64자).</summary>
    internal string ActualHash { get; }

    public override string ToString() =>
        $"{(IsValid ? "통과" : "실패")} — 크기 기대 {ExpectedLength} 실제 {ActualLength}, 해시 기대 {ExpectedHash} 실제 {ActualHash}" +
        (Failure is null ? string.Empty : $" ({Failure})");
}

/// <summary>
/// ③ 다운로드 파일 검증(PRD §3.4): <c>fileAttachment</c> 파트 바이트 수 = <c>fileLength</c>(ASCII 숫자가 아니면 실패),
/// SHA-256 소문자 hex = <c>fileProgHash</c>(대소문자 무시). 하나라도 다르면 설치하지 않는다. 파일 바이트는 복사하지 않고 응답 버퍼 구간
/// 그대로 해시한다(x86 메모리).
/// </summary>
internal static class DownloadVerifier
{
    /// <param name="log">true면 결과를 UPDATE 로그로 남긴다(통과 INFO / 실패 ERROR + 기대값·실제값, PRD §7). 자체 검사는 false.</param>
    internal static DownloadVerification Verify(DownloadParts parts, bool log = true)
    {
        if (parts is null)
            throw new ArgumentNullException(nameof(parts));

        ArraySegment<byte> file = parts.File;
        string actualHash = ComputeSha256Hex(file);
        var failures = new List<string>();

        if (!TryParseLength(parts.FileLength, out long expectedLength))
            failures.Add($"fileLength가 숫자가 아님('{RtmsLogText.Sanitize(parts.FileLength, 40)}')");
        else if (expectedLength != file.Count)
            failures.Add($"크기 불일치(기대 {expectedLength}, 실제 {file.Count})");

        if (!string.Equals(parts.FileHash, actualHash, StringComparison.OrdinalIgnoreCase))
            failures.Add("SHA-256 불일치");

        var result = new DownloadVerification(failures.Count == 0, failures.Count == 0 ? null : string.Join(", ", failures),
            parts.FileLength, file.Count, parts.FileHash, actualHash);
        if (log)
        {
            if (result.IsValid)
                FileLogger.Info(LogCategory.Update, $"[DownloadVerifier] '{RtmsLogText.Sanitize(parts.FileName, 100) ?? "-"}' {result}");
            else
                FileLogger.Error(LogCategory.Update, $"[DownloadVerifier] '{RtmsLogText.Sanitize(parts.FileName, 100) ?? "-"}' {result}");
        }
        return result;
    }

    /// <summary>SHA-256 소문자 hex 64자.</summary>
    internal static string ComputeSha256Hex(ArraySegment<byte> data)
    {
        using SHA256 sha = SHA256.Create();
        byte[] digest = sha.ComputeHash(data.Array ?? Array.Empty<byte>(), data.Offset, data.Count);
        var builder = new StringBuilder(digest.Length * 2);
        foreach (byte b in digest)
            builder.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        return builder.ToString();
    }

    /// <summary>ASCII 숫자만(부호·공백·소수점 거부). 너무 길면 실패.</summary>
    private static bool TryParseLength(string? text, out long value)
    {
        value = 0;
        if (string.IsNullOrEmpty(text) || text!.Length > 18)
            return false;
        foreach (char c in text)
        {
            if (c < '0' || c > '9')
                return false;
            value = value * 10 + (c - '0');
        }
        return true;
    }
}
