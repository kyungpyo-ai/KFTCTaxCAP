using KFTCTaxCAP.Protocol.Rtms;

namespace KFTCTaxCAP.Services.Update;

/// <summary>
/// RTMS API에 보내는 단말 식별값(docs/app_update/PRD.md §3.2·§3.5, development_plan.md P46-2). 고정값은 모두 사용자 확정·지정값이며
/// 출처를 항목마다 남긴다. <c>model_code</c>·<c>prog_type_code</c>는 프로그램 구분값 <see cref="RtmsProgram"/>에 있다.
/// </summary>
internal static class UpdateIdentity
{
    /// <summary>① <c>terminal_product_number</c> — PRD §3.2 "두 값 모두 010000160000GIRO"(사용자 확정).</summary>
    internal const string TerminalProductNumber = "010000160000GIRO";

    /// <summary>① <c>terminal_id</c> — PRD §3.2(사용자 확정).</summary>
    internal const string TerminalId = "010000160000GIRO";

    /// <summary>
    /// ④ <c>term_no</c> — 실제 값(PRD §3.5·§10 S6, 사용자 확정 2026-11-10). 서버는 <c>reg_no</c>+<c>term_no</c> 쌍이 등록된 값인지 검증해
    /// 아니면 <c>323 터미널 정보 없음</c>을 준다. 서버 DB <c>term_no</c>가 16자리로 늘어(2026-11-10) 예전 테스트 쌍(<c>1048145690</c>/<c>KO97111399</c>) 대신
    /// 실제 쌍을 쓴다 — tbiz 실측 <c>000</c>(2026-11-10).
    /// </summary>
    internal const string TermNo = "010000160000GIRO";

    /// <summary>④ <c>reg_no</c> — 실제 값(<see cref="TermNo"/>와 한 쌍으로 서버에 등록됨, 사용자 확정 2026-11-10).</summary>
    internal const string RegNo = "2208201439";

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

    /// <summary>④ 완료 보고 요청 값(앱 — <see cref="RtmsProgram.App"/>). 키오스크 고유번호가 비었으면 null.</summary>
    internal static ConfirmRequest? CreateConfirmRequest(string? kioskId, string installedProgVerCode) =>
        CreateConfirmRequest(RtmsProgram.App, kioskId, installedProgVerCode);

    /// <summary>
    /// ④ 완료 보고 요청 값 — <c>model_code</c>·<c>prog_type_code</c>는 <paramref name="program"/>에서, 나머지 식별값(<c>term_unique_no</c>·<c>reg_no</c>·<c>term_no</c>)은
    /// 앱과 같다(docs/reader_update/PRD.md §4.1). 키오스크 고유번호가 비었으면 null.
    /// </summary>
    internal static ConfirmRequest? CreateConfirmRequest(RtmsProgram program, string? kioskId, string installedProgVerCode)
    {
        string? posUniqueNo = ToPosUniqueNo(kioskId);
        return posUniqueNo is null ? null : new ConfirmRequest(program, posUniqueNo, installedProgVerCode, RegNo, TermNo);
    }
}
