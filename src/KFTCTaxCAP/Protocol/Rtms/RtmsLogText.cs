using System.Text;
using System.Text.RegularExpressions;

namespace KFTCTaxCAP.Protocol.Rtms;

/// <summary>
/// 서버 유래 문자열을 로그·화면·결과 객체에 담기 전에 거치는 도우미(docs/app_update/PRD.md §7 "토큰 원문은 로그에 남기지 않는다",
/// CP1 M-1·L-2). <see cref="RtmsOutcome"/>은 만드는 시점에 이 도우미를 적용하므로, 결과 객체를 어디서 꺼내 써도 토큰 원문·제어 문자·
/// 끝없이 긴 문자열이 나가지 않는다.
/// <list type="bullet">
/// <item><b>가리기</b>: JWT 모양(<c>eyJ</c>로 시작하는 base64url 덩어리 — 점으로 이어진 조각 포함)과 JSON·유사 JSON의 <c>…token</c>
/// 필드 값(따옴표 유무·공백 변형, 깨진 JSON 포함), <c>Bearer</c> 뒤의 값(JWT가 아닌 불투명 토큰 포함)을 앞 10자 + <c>…</c>로 바꾼다
/// (<see cref="MaskToken"/>).</item>
/// <item><b>정리</b>: 제어 문자는 줄바꿈·탭까지 모두 공백으로(로그 한 줄 계약), 길이는 상한에서 자르고 <c>…</c>를 붙인다.</item>
/// </list>
/// </summary>
internal static class RtmsLogText
{
    /// <summary>서버 유래 단일 문자열(respMessage·필드 값 등) 기본 상한.</summary>
    internal const int MaxServerTextChars = 200;

    /// <summary>JWT 모양 — <c>eyJ</c> + base64url, 뒤에 <c>.조각</c>이 몇 개든(0개 포함). 이미 가린 표기(<c>…</c>가 바로 뒤)는 건너뛴다(두 번 적용해도 같게).</summary>
    private static readonly Regex JwtLike = new(@"(?>eyJ[A-Za-z0-9_\-]*(?:\.[A-Za-z0-9_\-]*)*)(?!…)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// <c>token</c>으로 끝나는 키(대소문자 무시) + <c>:</c>/<c>=</c> + (따옴표?) 값. 키·값 따옴표 유무, 공백 변형, 깨진 JSON(<c>{token: abc</c>)을 모두 잡는다.
    /// </summary>
    private static readonly Regex TokenField = new(
        @"(?<key>[""']?[A-Za-z_]*token[""']?\s*[:=]\s*[""']?)(?<value>(?>[^""'\s,}\]]+))(?<!…)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// <c>Bearer 값</c>(대소문자 무시) — JWT가 아닌 불투명 토큰도 가린다(CP2 L-2: HTML 오류 페이지가 받은 <c>Authorization</c> 헤더를 되돌려
    /// 주는 경우). 이미 가린 값(끝이 <c>…</c>)은 건너뛴다.
    /// </summary>
    private static readonly Regex BearerValue = new(
        @"(?<key>\bBearer\s+)(?<value>(?>[^\s""'<>,;}\]]+))(?<!…)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>토큰 표기 — 앞 10자 + <c>…</c>. 10자 이하면 원문 전체가 남지 않도록 앞 절반만.</summary>
    internal static string MaskToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
            return "(없음)";
        int keep = token!.Length > 10 ? 10 : token.Length / 2;
        return token.Substring(0, keep) + "…";
    }

    /// <summary>토큰 원문만 가린다(길이·제어 문자는 그대로). 여러 번 적용해도 결과가 같다.</summary>
    internal static string MaskSecrets(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        string masked = JwtLike.Replace(text, m => MaskToken(m.Value));
        masked = TokenField.Replace(masked, m => m.Groups["key"].Value + MaskToken(m.Groups["value"].Value));
        return BearerValue.Replace(masked, m => m.Groups["key"].Value + MaskToken(m.Groups["value"].Value));
    }

    /// <summary>
    /// 서버 유래 문자열 정리: 토큰 가리기 → 제어 문자(줄바꿈·탭 포함) 공백 치환 → <paramref name="maxChars"/>에서 자르고 <c>…</c>. null은 null.
    /// </summary>
    internal static string? Sanitize(string? text, int maxChars = MaxServerTextChars)
    {
        if (text is null)
            return null;

        // 아주 긴 입력(예: 4MB 필드)은 가리기 전에 넉넉히 먼저 자른다 — 정규식 비용 제한. 잘린 끝의 토큰 조각도 아래에서 가려진다.
        string head = text.Length > maxChars * 4 ? text.Substring(0, maxChars * 4) : text;
        string masked = MaskSecrets(head);

        var builder = new StringBuilder(System.Math.Min(masked.Length, maxChars + 1));
        foreach (char c in masked)
        {
            if (builder.Length >= maxChars)
                break;
            builder.Append(char.IsControl(c) ? ' ' : c);
        }

        bool truncated = masked.Length > maxChars || head.Length < text.Length;
        return truncated ? builder.Append('…').ToString() : builder.ToString();
    }
}
