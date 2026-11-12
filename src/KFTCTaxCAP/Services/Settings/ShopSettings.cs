namespace KFTCTaxCAP.Services.Settings;

/// <summary>
/// 가맹점 설정 화면(Phase 23, docs/operations/development_plan.md P23-1)이 다루는 옵션 8개
/// (Phase 31, P31-1에서 전표 설정 3개 추가, 2026-10-13 자동 리부팅 제거 — 레지스트리 AUTO_REBOOT 값은
/// 읽지도 쓰지도 지우지도 않는다). 레지스트리의 반전 인코딩(AUTO_UPDATE/KEYIN_DIM:
/// ON→"0", OFF→"1")과 "0=미설정" 규칙(<see cref="CardReadTimeoutSeconds"/>)은
/// <see cref="ShopSettingsService"/> 안에서만 다루고, 이 모델은 화면에 그대로 보여줄 값만 담는다
/// (docs/payment_relay/development_plan.md P7-1의 ReaderSettings와 동일한 패턴).
/// </summary>
public sealed class ShopSettings
{
    /// <summary>금융결제원 서버 — <c>FNAISCRDVAN</c>의 Mode 인자(PRD §2.2). "R"/"OT"/"IT" 중 하나.</summary>
    public string VanMode { get; set; } = "R";

    /// <summary>키오스크 고유번호(PRD §2.3). SPEC 20261028판 p.19 체계 — 수취 세무서 사업자등록번호 10자리 +
    /// 일련번호 2자리 = 숫자 12자리(<see cref="IsValidKioskId"/>). 빈 값은 "미설정"(결제 시 E06 거부).</summary>
    public string KioskId { get; set; } = string.Empty;

    /// <summary>키오스크 고유번호 자릿수(SPEC 20261028판 p.19 — 세무서 사업자등록번호 10 + 일련번호 2).</summary>
    public const int KioskIdLength = 12;

    /// <summary>키오스크 고유번호 앞부분 = 수취 세무서 사업자등록번호 자릿수(902614 #36에 들어가는 값).</summary>
    public const int TaxOfficeBusinessNumberLength = 10;

    /// <summary>숫자 12자리인지(SPEC 20261028판 p.19). 빈 값은 false — 빈 값 허용 여부는 호출자가 따로 판단한다.</summary>
    public static bool IsValidKioskId(string? kioskId)
    {
        if (kioskId is null || kioskId.Length != KioskIdLength)
            return false;
        foreach (char c in kioskId)
            if (c < '0' || c > '9')
                return false;
        return true;
    }

    /// <summary>키오스크 고유번호에서 902614 #36(수취 세무서 사업자등록번호)에 넣을 앞 10자리를 뗀다.
    /// 10자리보다 짧으면(형식 오류 — 저장 단계에서 막지만 방어적으로) 있는 그대로 돌려준다.</summary>
    public static string KioskTaxOfficeBusinessNumber(string kioskId)
        => kioskId.Length > TaxOfficeBusinessNumberLength ? kioskId.Substring(0, TaxOfficeBusinessNumberLength) : kioskId;

    /// <summary>
    /// 카드입력 타임아웃(초, PRD §2.4). <b>레지스트리 원본이 <c>0</c>이거나 값이 없으면 이미
    /// <c>120</c>으로 변환된 값</b> — 화면과 <c>PaymentOrchestrator</c>는 "0=미설정" 규칙을
    /// 모른다(<see cref="ShopSettingsService"/>에서만 처리).
    /// </summary>
    public int CardReadTimeoutSeconds { get; set; } = 120;

    /// <summary>자동 업데이트(운영 PRD §2.5, 7차 Phase 49에서 동작 구현). 기본값 ON(2026-11-12 사용자 결정 — 레지스트리에 값이 없을 때).</summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>결제 화면 잠금(PRD §2.5). 값 저장만.</summary>
    public bool KeyinDim { get; set; }

    /// <summary>전표 인쇄 사용(PRD §2.8.2). ON="1"/OFF="0" — 같은 SERIALPORT 키의 AutoUpdate 등과
    /// 달리 반전 인코딩이 아니다(인코딩은 <see cref="ShopSettingsService"/> 안에서만 다룬다).</summary>
    public bool SlipPrintEnabled { get; set; }

    /// <summary>프린터 속도(PRD §2.8.2, bps 단위). 저장값은 숫자만(<c>9600</c>/<c>38400</c>/
    /// <c>57600</c>/<c>115200</c>) — 화면 표시용 "bps" 접미사는 ViewModel 안에서만 붙이고 뗀다.</summary>
    public int PrinterSpeed { get; set; } = 57600;

    /// <summary>프린터 포트번호(PRD §2.8.2). 숫자 문자열(예: <c>"3"</c>) 또는 빈 값. <c>COM3</c> 같은
    /// 접두사 없이 숫자만 저장한다(2026-09-28 사용자 확정).</summary>
    public string PrinterPort { get; set; } = string.Empty;
}
