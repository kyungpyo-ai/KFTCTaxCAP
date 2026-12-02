using System.Collections.Generic;

namespace KFTCTaxCAP.Protocol.Pos;

/// <summary>
/// 값 변환 종류(PRD.md §13.7, Phase 30 P30-3가 실제 변환 로직을 구현한다). 이 열거형은 <see
/// cref="TelegramFieldChainMap"/>이 "무엇을 해야 하는지"만 표시하고, "어떻게 하는지"는 P30-3의 변환기가
/// 담당한다 — 매핑 테이블과 변환 로직을 분리해 SPEC이 바뀔 때 이 파일만 고치면 되게 한다.
/// </summary>
public enum FieldChainConversion
{
    /// <summary>출처 값을 그대로 옮긴다(표현·길이가 같음).</summary>
    Direct,

    /// <summary>바이트 한도를 넘는 값을 자른다 — CP949 한글 반글자 방지 절삭(§13.7).</summary>
    Truncate,

    /// <summary>더 짧은 필드(N형)의 값을 더 긴 필드로 옮긴다 — <see cref="PosField.Pad"/>의 0-패딩이
    /// 그대로 처리하므로 별도 변환 로직이 없다(§13.7, §10.1).</summary>
    Widen,

    /// <summary>자릿수는 같고 표현(<see cref="PosFieldType"/>)만 다르다 — 값을 그대로 옮긴다(§13.7).</summary>
    RepresentationChange,

    /// <summary><see cref="TelegramFieldChainMap.ChainEntry.SourceFieldNumbers"/> 여러 <b>응답</b> 필드의 정수합.
    /// <b>공백 입력 = 0</b>(전부 공백이면 <c>"0"</c>) — 실 VAN이 일부 업무부(501008 #31/#32 등)를 공백으로 돌려줄 수
    /// 있어서다(Phase 30 P30 체크포인트 L-5). <b>현재 표 항목 없음</b> — 800000 #15가 쓰다가 20261119판(Phase 52)부터
    /// 다른 규칙으로 바뀌었다(20261120판부터 <see cref="DirectNonZero"/>). 합산 규칙이 다시 필요할 수 있어 열거값·변환 분기는 남겨 둔다.</summary>
    Sum,

    /// <summary>같은 전문 <b>요청</b> 필드끼리의 정수합(자기참조 — 902614 #29 = #27+#28). <b>입력 하나라도 공백이면
    /// 결과도 공백</b>(PRD §14.3 — 실패로 비워진 #28로 #29가 #27만 계산되면 안 된다, Phase 40). 응답 필드 합산용
    /// <see cref="Sum"/>과 규칙이 다르다.</summary>
    SumAllRequired,

    /// <summary>
    /// 출처 값(2바이트 단위 코드를 연속한 LIST, 예: 800000 <c>#22</c> AN60)을 2바이트씩 잘라 목록으로 만들고
    /// <b>첫 항목</b>을 대상 값으로 쓴다(목록이 비면 빈 문자열). 목록 자체는
    /// <see cref="TelegramFieldChainConverter.SplitInstallmentList"/>가 만든다(PRD §14.4).
    /// </summary>
    SelectFromList,

    /// <summary>
    /// 출처 3개 [납기 내후 구분, 납기내 값, 납기후 값] 중 구분값으로 하나를 고른다 — <c>'B'</c>(납기 내)면 두 번째,
    /// <c>'A'</c>(납기 후)면 세 번째, 그 밖의 값(공백 포함)이면 빈 문자열(SPEC 20261028판 p.11 납기 내후 구분 코드,
    /// p.17 902614 #27 대응표). <b>현재 표 항목 없음</b> — 902614 #27이 20261028판~Phase 51까지 썼고, Phase 52(20261119판)부터
    /// 902614 #27은 800000 요청 #15를 그대로 받는다. 납기 내후로 금액을 고르는 규칙이 다시 필요할 수 있어 열거값·변환 분기는 남겨 둔다.
    /// </summary>
    SelectByDueFlag,

    /// <summary>
    /// 출처 값 1개를 그대로 옮기되, 비었거나 전부 <c>'0'</c>이면 빈 칸 — 0원 금액을 보내지 않는다. 800000 #15(납부세액) ←
    /// 501008 #52(잔여 납부할 금액)가 쓴다(SPEC 20261120판 p.14 "501008 응답의 (#52) 잔여 납부 금액 SET", PRD §18.1-2 —
    /// 비었거나 0이면 빈 칸은 2026-11-20 사용자 확정). 20261119판의 <c>#45</c> 납부 금액 수정 허용 유무별 규칙(Phase 52 첫 구현)을 대신한다.
    /// </summary>
    DirectNonZero,

    /// <summary>
    /// 납세자 유형 코드 — 출처 값이 지정 코드(<c>'10'</c>/<c>'20'</c>/<c>'30'</c>/<c>'40'</c>)면 그대로, 그 밖(빈 값·SPACE·미지정 코드)이면
    /// <c>'10'</c>(일괄인하, Default). 800000 #16 ← 501008 #55가 쓴다(SPEC 20261120판 p.12 #55 "인하시작 실시 전 체납 자료는 SPACE로 응답 가능",
    /// "지정되지 않은 납세자 유형 코드인 경우 '10'(일괄인하)와 동일하게 처리" — 키오스크 연쇄에서 '10'을 채운다, 2026-12-01 사용자 확정).
    /// </summary>
    TaxpayerTypeOrDefault,

    /// <summary>출처 전문과 무관한 고정값(<see cref="TelegramFieldChainMap.ChainEntry.FixedValue"/>).
    /// <b>현재 사용처 없음</b>(902614 <c>#34</c>가 Phase 40에서 <see cref="SelectFromList"/>로 바뀜) — SPEC이 다시
    /// 고정값을 요구할 수 있어 열거값·변환 분기는 남겨 둔다.</summary>
    Fixed,
}

/// <summary>
/// 전문 간 필드 연쇄 매핑 정본(PRD.md §3.3.2, Phase 30 P30-2). 앞 전문(<c>501008</c>/<c>800000</c>) 응답값이
/// 뒤 전문(<c>800000</c>/<c>902614</c>) 요청 필드로 들어가는 규칙을 선언적 테이블 하나에 모은다.
///
/// <b>이 테이블 하나가 유일한 출처다</b> — 화면(ViewModel)이나 P30-3 값 변환기는 이 테이블의 필드번호만
/// 참조하고, 연쇄용 필드번호 리터럴을 직접 흩뿌리지 않는다. SPEC이 또 바뀌면(2026-09-18 → 09-21 →
/// 09-22로 세 번 바뀐 전례가 있다) 이 파일 하나만 고치면 된다.
///
/// <b>근거 수준이 항목마다 다르다.</b> 501008 → 902614 항목은 20261028판 p.17 대응표("902614 전문 항목 ↔
/// 501008 고지내역 조회 응답값 항목")로 전부 SPEC 명문 근거가 생겼다. 그 밖에 명문 근거가 있는 항목은 <c>#29</c>(2026-09-22
/// 재배포본에서 p.16 자기참조 오탈자가 정정돼 근거가 생겼다), 공통부 <c>#11</c>/<c>#12</c>(p.7, 2026-10-01 추가), 800000 <c>#15</c>(20261119판
/// p.14)·902614 <c>#28</c>(20261119판 p.17)이고, 나머지(800000 관련)는 필드명 일치 또는 사용자 확정만 근거다 — SPEC은 이 저장소 개발팀이 직접 작성·관리하는 문서이며(발주처 질의
/// 대상이 아니다), 미기재 항목의 조사 기록과 확정 상태는 <c>docs/payment_relay/spec_open_questions.md</c>
/// §4(Q1~Q10)가 정본이다. 각 항목의 <see cref="ChainEntry.Evidence"/>가 그 Q번호를 가리킨다.
///
/// <b>연쇄 대상에서 제외한 필드</b>(PRD.md §3.3.1-c, §3.3.2): <c>902614 #38</c>(인터넷지로 담당, kiosk가
/// 채우지 않음), <c>902614 #42</c>(전문 간 연쇄가 아니라 가맹점 설정값 — 이 테이블의 범위 밖),
/// <c>902614 #36</c>(20261028판부터 수취 세무서 사업자등록번호 — <c>#42</c> 앞 10자리, 역시 가맹점 설정값),
/// <c>800000 #11</c>/<c>#12</c>(2026-09-22 SPEC 개정으로 공백 확정, spec_open_questions.md Q9).
/// </summary>
public static class TelegramFieldChainMap
{
    /// <summary>SPEC #4 거래 구분 코드 — 501008/800000/902614 세 스키마의
    /// <see cref="PosTelegramSchema.TransactionTypeCode"/>와 반드시 일치해야 한다.</summary>
    public const string Notice501008 = "501008";
    public const string CardInfo800000 = "800000";
    public const string CardApproval902614 = "902614";

    /// <summary>
    /// 연쇄 매핑 한 항목. <see cref="SourceTelegram"/>이 <see langword="null"/>이면
    /// <see cref="Conversion"/>은 반드시 <see cref="FieldChainConversion.Fixed"/>이고 <see cref="FixedValue"/>를
    /// 쓴다(현재 이런 항목은 없다). <see cref="SourceTelegram"/>이 <see cref="TargetTelegram"/>과 같으면(현재 <c>902614 #29</c> 1건)
    /// 같은 전문 안의 다른 연쇄 필드(<c>#27</c>/<c>#28</c>)가 먼저 채워진 뒤에 계산해야 하는 2단계
    /// 항목이라는 뜻이다(§13.7, P30-4가 적용 순서를 지킨다).
    /// </summary>
    public sealed class ChainEntry
    {
        public ChainEntry(
            string targetTelegram,
            int targetFieldNumber,
            string? sourceTelegram,
            IReadOnlyList<int> sourceFieldNumbers,
            FieldChainConversion conversion,
            string evidence,
            string? fixedValue = null,
            bool sourceIsRequest = false)
        {
            TargetTelegram = targetTelegram;
            TargetFieldNumber = targetFieldNumber;
            SourceTelegram = sourceTelegram;
            SourceFieldNumbers = sourceFieldNumbers;
            Conversion = conversion;
            Evidence = evidence;
            FixedValue = fixedValue;
            SourceIsRequest = sourceIsRequest;
        }

        /// <summary>연쇄로 채워지는 요청 전문(<see cref="CardInfo800000"/> 또는 <see cref="CardApproval902614"/>).</summary>
        public string TargetTelegram { get; }

        public int TargetFieldNumber { get; }

        /// <summary>값이 오는 전문. 보통은 그 전문의 <b>응답</b>이고, <see cref="SourceIsRequest"/>면 그 전문의 <b>보낸 요청</b>이다.
        /// <see cref="FieldChainConversion.Fixed"/>면 <see langword="null"/>.</summary>
        public string? SourceTelegram { get; }

        /// <summary>
        /// <see langword="true"/>면 출처 필드가 <see cref="SourceTelegram"/>의 응답이 아니라 <b>그 전문으로 실제로 보낸 요청</b>의
        /// 필드다(Phase 52 — 902614 #27 ← 800000 요청 #15, PRD §18.1-1). 적용 시점은 응답 항목과 같다(그 전문의 응답 <c>#7</c> =
        /// <c>000</c>일 때 적용, 실패하면 비움 — PRD §14.3). 화면 칸의 현재 값이 아니라 송신 스냅샷을 읽는다(보낸 뒤 칸을 고쳐도
        /// 영향 없음). 기본값 <see langword="false"/>.
        /// </summary>
        public bool SourceIsRequest { get; }

        /// <summary>출처 필드 번호(들). <see cref="FieldChainConversion.Sum"/>/<see cref="FieldChainConversion.SumAllRequired"/>이면
        /// 2개 이상, <see cref="FieldChainConversion.SelectByDueFlag"/>는 3개, 그 외에는 정확히 1개, <see cref="FieldChainConversion.Fixed"/>면 빈 목록.</summary>
        public IReadOnlyList<int> SourceFieldNumbers { get; }

        public FieldChainConversion Conversion { get; }

        /// <summary>SPEC 명문 근거인지 사용자 확정인지, 그리고 spec_open_questions.md §4의 어느 Q번호에
        /// 대응하는지 사람이 읽을 수 있게 적은 주석.</summary>
        public string Evidence { get; }

        /// <summary><see cref="FieldChainConversion.Fixed"/> 전용 — 이 고정 문자열을 그대로 쓴다.</summary>
        public string? FixedValue { get; }
    }

    /// <summary>
    /// 연쇄 매핑 전체 목록(24건 — 501008→902614 공통부 #11/#12 2건(2026-10-01 추가, SPEC p.7 명문) + 501008→902614 15건 +
    /// 800000 응답→902614 3건(#28/#33 + LIST 선택 #34, Phase 40) + 800000 <b>요청</b>→902614 1건(#27, <c>SourceIsRequest</c>, Phase 52) +
    /// 902614 내부 합산 1건(#29, <c>SumAllRequired</c> — 공백 있으면 빈 칸) + 501008→800000 2건(#15 <c>DirectNonZero</c>(SPEC 20261120), #16)
    /// = PRD.md §3.3.2 표의 모든 필드를 빠짐없이 옮긴 것, #36/#38/#42/800000 #11·#12는 의도적 제외(클래스 주석 참고)).
    /// </summary>
    public static readonly IReadOnlyList<ChainEntry> Entries = new[]
    {
        // ── 501008 응답 → 902614 요청 공통부 #11/#12 (2026-10-01 사용자 지시 — SPEC 원문 근거 있음) ──
        new ChainEntry(CardApproval902614, 11, Notice501008, new[] { 11 }, FieldChainConversion.Direct,
            "SPEC 20260930 p.7 원문 \"'501008' 응답부에 전달한 값 SET\"(이용기관 발행기관 분류코드, N2=N2)"),
        new ChainEntry(CardApproval902614, 12, Notice501008, new[] { 12 }, FieldChainConversion.Direct,
            "SPEC 20260930 p.7 원문 \"'501008' 응답부에 전달한 값 SET\"(이용기관 지로 번호, N7=N7)"),

        // ── 501008 응답 → 902614 요청 (PRD §3.3.2 — 20261028판 p.17 대응표로 SPEC 명문 근거가 생겼다.
        //    아래 Evidence의 "이름 일치"는 그 이전에 짝을 지은 근거로, 대응표와 전부 일치함을 확인했다) ──
        new ChainEntry(CardApproval902614, 14, Notice501008, new[] { 17 }, FieldChainConversion.Direct,
            "SPEC 20261028 p.17 대응표 — 501008 #17(납세의무자 번호) (예전 Q7의 #14/#36 동일 출처는 #36 개정으로 폐기)"),
        new ChainEntry(CardApproval902614, 15, Notice501008, new[] { 14 }, FieldChainConversion.Direct,
            "이름 일치(전자납부번호, AN19=AN19), SPEC 20261028 p.17 대응표 명문"),
        new ChainEntry(CardApproval902614, 16, Notice501008, new[] { 15 }, FieldChainConversion.RepresentationChange,
            "이름 일치(납부 순번), 501008 N3 → 902614 AN3, SPEC 20261028 p.17 대응표 명문"),
        new ChainEntry(CardApproval902614, 18, Notice501008, new[] { 20 }, FieldChainConversion.RepresentationChange,
            "이름 일치(징수 과목 코드), 501008 AN7 → 902614 N7, SPEC 20261028 p.17 대응표 명문"),
        new ChainEntry(CardApproval902614, 19, Notice501008, new[] { 22 }, FieldChainConversion.Direct,
            "이름 일치(징수관 계좌번호, AN6=AN6), SPEC 20261028 p.17 대응표 명문"),
        new ChainEntry(CardApproval902614, 20, Notice501008, new[] { 19 }, FieldChainConversion.Truncate,
            "이름 일치(징수 기관명), 501008 AHN40 → 902614 AHN20 — 반글자 방지 절삭(P30-3), SPEC 20261028 p.17 대응표 명문"),
        new ChainEntry(CardApproval902614, 21, Notice501008, new[] { 21 }, FieldChainConversion.Truncate,
            "이름 일치(징수 과목명), 501008 AHN40 → 902614 AHN20 — 반글자 방지 절삭(P30-3), SPEC 20261028 p.17 대응표 명문"),
        new ChainEntry(CardApproval902614, 22, Notice501008, new[] { 23 }, FieldChainConversion.Direct,
            "이름 일치(소계정, N1=N1), SPEC 20261028 p.17 대응표 명문"),
        new ChainEntry(CardApproval902614, 23, Notice501008, new[] { 24 }, FieldChainConversion.Direct,
            "이름 일치(징수 결의 회계 년도, N4=N4), SPEC 20261028 p.17 대응표 명문"),
        new ChainEntry(CardApproval902614, 24, Notice501008, new[] { 30 }, FieldChainConversion.Direct,
            "이름 유사(본세, N15=N15) — 902614 #24 '납부세액(본세)' ← 501008 #30 '본세', SPEC 20261028 p.17 대응표 명문"),
        new ChainEntry(CardApproval902614, 25, Notice501008, new[] { 32 }, FieldChainConversion.Direct,
            "이름 유사(교육세, N15=N15) — 902614 #25 '납부세액(교육세)' ← 501008 #32 '교육세'" +
            "(501008 #31/#32 순서가 902614 #25/#26과 반대이니 번호가 아니라 이름으로 짝지었다), SPEC 20261028 p.17 대응표 명문"),
        new ChainEntry(CardApproval902614, 26, Notice501008, new[] { 31 }, FieldChainConversion.Direct,
            "이름 유사(농어촌특별세, N15=N15) — 902614 #26 '납부세액(농어촌특별세)' ← 501008 #31 '농어촌 특별세', SPEC 20261028 p.17 대응표 명문"),
        new ChainEntry(CardApproval902614, 30, Notice501008, new[] { 44 }, FieldChainConversion.Direct,
            "이름 일치(납기 내후 구분, AN1=AN1), SPEC 20261028 p.17 대응표 명문"),
        new ChainEntry(CardApproval902614, 31, Notice501008, new[] { 26 }, FieldChainConversion.Direct,
            "spec_open_questions.md Q6 — 501008 #26(납기일-납기내)/#28(납기일-납기후) 중 #26 — SPEC 20261028 p.17 대응표 명문(#26 납기일(납기내))"),
        new ChainEntry(CardApproval902614, 37, Notice501008, new[] { 18 }, FieldChainConversion.Truncate,
            "이름 일치(납세 의무자 명 → 납부자 성명), 501008 AHN40 → 902614 AHNS10 — 절삭 + 표현 변환(P30-3), SPEC 20261028 p.17 대응표 명문"),

        // ── 800000 보낸 요청 → 902614 요청 (Phase 52 — 출처가 응답이 아니라 요청이다) ──
        new ChainEntry(CardApproval902614, 27, CardInfo800000, new[] { 15 }, FieldChainConversion.Direct,
            "PRD §18.1-1(2026-11-19 사용자 확정) — 800000 응답 #7=000일 때 그 800000 요청에 실어 보낸 #15(납부세액, N15=N15) 그대로. " +
            "SPEC 20261119 p.17 902614 #27 설명은 800000 #15와 같은 501008 #45 규칙('P' → #52 / 'Y'·'N' → #44에 따라 #25·#27)이고 " +
            "\"금액을 수정한 경우 (#28)수수료, (#29)총 납부 금액도 수정 금액 기준으로 SET\"이라 결과가 같다 — 규칙은 800000 #15 한 곳에서만 " +
            "계산한다. 그 전에는 501008 #44로 #25/#27 선택(20261028판), 더 전에는 spec_open_questions.md Q5의 #30+#31+#32 합산",
            sourceIsRequest: true),

        // ── 800000 응답 → 902614 요청 ──
        new ChainEntry(CardApproval902614, 28, CardInfo800000, new[] { 24 }, FieldChainConversion.Widen,
            "SPEC 20261119 p.17 명문 \"카드정보조회 필드의 #24 사용\"(그 전에는 spec_open_questions.md Q3 사용자 확정) — " +
            "800000 #24(납부대행 수수료 금액) N12 → 902614 #28(수수료) N15, 0패딩은 PosField.Pad가 처리"),
        new ChainEntry(CardApproval902614, 33, CardInfo800000, new[] { 17 }, FieldChainConversion.RepresentationChange,
            "spec_open_questions.md Q1 — 800000 #17(카드사 코드) AN2 → 902614 #33 N2"),

        // ── 902614 내부 파생(2단계 — #27/#28이 먼저 채워진 뒤 계산) ──
        new ChainEntry(CardApproval902614, 29, CardApproval902614, new[] { 27, 28 }, FieldChainConversion.SumAllRequired,
            "spec_open_questions.md Q4 — SPEC 명문 있음: p.16 자기참조 오탈자 '(#27)+(#29)'가 2026-09-22 재배포본에서 " +
            "'(#27)+(#28)'로 정정돼 #29=#27+#28과 일치한다. 같은 전문 요청 필드 합산이라 입력 하나라도 비면 결과도 " +
            "빈 칸(PRD §14.3 — 실패로 비워진 #28로 #29가 계산되지 않게, Phase 40)"),

        // ── 800000 응답 LIST → 902614 #34 (Phase 40, 2026-10-06) ──
        new ChainEntry(CardApproval902614, 34, CardInfo800000, new[] { 22, 21, 23 }, FieldChainConversion.SelectFromList,
            "PRD §14.4(2026-10-06 사용자 확정) — 800000 #22 카드 할부개월 LIST(AN60)를 2바이트씩 잘라 목록으로 만들고 " +
            "첫 항목을 기본 선택(사용자가 목록에서 고르거나 직접 입력). SPEC 20260930 p.13~14 LIST 형식 원문 근거. " +
            "2026-12-02 — #21 포인트 납부 가능 여부가 'Y'면 #23 포인트 할부개월 LIST를 +60 해 뒤에 붙인다(포인트 결제 SPEC 확인: " +
            "#34 = 할부 개월 + 60, 60·61 포인트 일시불). " +
            "이전(Phase 30~39)에는 spec_open_questions.md Q2의 일시불 \"00\" 고정이었다"),

        // ── 501008 응답 → 800000 요청 ──
        new ChainEntry(CardInfo800000, 15, Notice501008, new[] { 52 }, FieldChainConversion.DirectNonZero,
            "SPEC 20261120 p.14 명문 \"501008 응답의 (#52) 잔여 납부 금액 SET\"(p.12 #52 = 납기 내/후를 반영한 현재 최종 납부 대상 금액, " +
            "부분납부 'P'면 잔여 금액) — 비었거나 0이면 빈 칸(2026-11-20 사용자 확정, PRD §18.1-2). " +
            "20261119판은 #45에 따라 'P' → #52 / 'Y'·'N' → #44로 #25·#27, 그 전에는 501008 #30+#31+#32 합산(spec_open_questions.md Q5)"),
        new ChainEntry(CardInfo800000, 16, Notice501008, new[] { 55 }, FieldChainConversion.TaxpayerTypeOrDefault,
            "이름 일치(납세자 유형, AN2=AN2, 연쇄 자체는 SPEC 명문 없음). 지정 코드 10/20/30/40은 그대로, 빈 값·SPACE·미지정 코드는 '10' " +
            "(SPEC 20261120 p.12 #55 \"지정되지 않은 납세자 유형 코드인 경우 '10'(일괄인하)와 동일하게 처리\", 2026-12-01 사용자 확정)"),
    };
}
