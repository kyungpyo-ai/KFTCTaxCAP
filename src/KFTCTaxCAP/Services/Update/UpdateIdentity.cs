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

    /// <summary>
    /// ④ <c>term_no</c> — <b>개발·테스트용 고정값</b>(사용자 확정 2026-11-05). 서버는 <c>term_no</c>를 10자리까지만 받고, <c>reg_no</c>+<c>term_no</c> 쌍이
    /// 서버에 등록된 값인지 검증해 아니면 오류를 준다(서버 로직 확인, PRD §3.5). 그래서 서버에 등록된 테스트 쌍을 쓴다.
    /// 실제 값은 <c>010000160000GIRO</c> — 서버의 10자리 제한이 풀리면 이 값으로 바꾼다.
    /// </summary>
    internal const string TermNo = "KO97111399";

    /// <summary>
    /// ④ <c>reg_no</c> — <b>개발·테스트용 고정값</b>(<see cref="TermNo"/>와 한 쌍으로 서버에 등록됨). 실제 값은 <c>2208201439</c>.
    /// </summary>
    internal const string RegNo = "1048145690";

    /// <summary>
    /// 키오스크 고유번호(<c>ShopSettings.KioskId</c>) → ④ <c>term_unique_no</c>(서버 DB가 11자리까지만 받음, 사용자 확정 2026-11-05).
    /// 앞뒤 공백을 지운 뒤 <b>숫자 12자리</b>(사업자등록번호 10 + 일련번호 2)일 때만 변환한다 — <b>앞 10자리 + 12번째 자리(일련번호 끝 1자리)</b> = 11자리.
    /// (앞 11자리를 쓰면 일련번호 01~09가 모두 같은 값이 되어 구분되지 않는다.) 비었거나 12자리 숫자가 아니면 null —
    /// 호출자는 업데이트를 시작하지 않는다(PRD §3.5·§5.4·§6.3).
    /// </summary>
    internal static string? ToPosUniqueNo(string? kioskId)
    {
        string trimmed = (kioskId ?? string.Empty).Trim();
        if (!KFTCTaxCAP.Services.Settings.ShopSettings.IsValidKioskId(trimmed))
            return null;
        return trimmed.Substring(0, 10) + trimmed[11];
    }

    /// <summary>④ 완료 보고 요청 값. 키오스크 고유번호가 비었으면 null.</summary>
    internal static ConfirmRequest? CreateConfirmRequest(string? kioskId, string installedProgVerCode)
    {
        string? posUniqueNo = ToPosUniqueNo(kioskId);
        return posUniqueNo is null ? null : new ConfirmRequest(posUniqueNo, installedProgVerCode, RegNo, TermNo);
    }
}
