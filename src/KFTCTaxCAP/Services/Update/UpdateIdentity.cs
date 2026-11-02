using KFTCTaxCAP.Protocol.Rtms;

namespace KFTCTaxCAP.Services.Update;

/// <summary>
/// RTMS API에 보내는 단말 식별값(docs/app_update/PRD.md §3.2·§3.5, development_plan.md P46-2). 고정값은 모두 사용자 확정·지정값이며
/// 출처를 항목마다 남긴다. <c>model_code</c>·<c>prog_type_code</c>는 API 계약 고정값이라 <see cref="RtmsConstants"/>에 있다.
/// </summary>
internal static class UpdateIdentity
{
    /// <summary>① <c>terminal_product_number</c> — PRD §3.2 "두 값 모두 010000160000GIRO"(사용자 확정).</summary>
    internal const string TerminalProductNumber = "010000160000GIRO";

    /// <summary>① <c>terminal_id</c> — PRD §3.2(사용자 확정).</summary>
    internal const string TerminalId = "010000160000GIRO";

    /// <summary>④ <c>term_no</c> — PRD §3.5(사용자 확정. 설계서 길이 10과 맞지 않음 → 서버팀 확인 항목).</summary>
    internal const string TermNo = "010000160000GIRO";

    /// <summary>④ <c>reg_no</c> — PRD §3.5 "1234567890"(사용자 지정 임의값).</summary>
    internal const string RegNo = "1234567890";

    /// <summary>④ <c>pos_uniqure_no</c> 최대 길이 — PRD §3.5(서버 DB가 11자리까지만 받음, 사용자 확정).</summary>
    internal const int PosUniqueNoMaxLength = 11;

    /// <summary>
    /// 키오스크 고유번호(<c>ShopSettings.KioskId</c>) → <c>pos_uniqure_no</c>. 앞뒤 공백 제거 후 앞 11자리, 11자 미만은 그대로(PRD §3.5).
    /// 비었으면(null·빈 값·공백만) null — 호출자는 업데이트를 시작하지 않는다(PRD §3.5·§5.4·§6.3).
    /// </summary>
    internal static string? ToPosUniqueNo(string? kioskId)
    {
        string trimmed = (kioskId ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return null;
        return trimmed.Length > PosUniqueNoMaxLength ? trimmed.Substring(0, PosUniqueNoMaxLength) : trimmed;
    }

    /// <summary>④ 완료 보고 요청 값. 키오스크 고유번호가 비었으면 null.</summary>
    internal static ConfirmRequest? CreateConfirmRequest(string? kioskId, string installedProgVerCode)
    {
        string? posUniqueNo = ToPosUniqueNo(kioskId);
        return posUniqueNo is null ? null : new ConfirmRequest(posUniqueNo, installedProgVerCode, RegNo, TermNo);
    }
}
