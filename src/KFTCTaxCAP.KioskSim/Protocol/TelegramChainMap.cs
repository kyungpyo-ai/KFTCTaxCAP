using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace KFTCTaxCAP.KioskSim.Protocol
{
    // =====================================================================================
    // 전문 간 필드 연쇄 표 — "앞 전문의 응답값으로 뒤 전문의 요청 필드를 채우는" 규칙 전체
    //
    // 국세 납부는 501008(국고 상세 고지내역 조회) → 800000(카드 정보 조회) → 902614(국고 신용카드
    // 승인요청) 순서로 진행되고, 앞 전문의 응답 필드가 뒤 전문의 요청 필드로 들어갑니다(902614 납부 세액
    // 한 곳은 응답이 아니라 앞 전문으로 실제로 보낸 요청 값을 씁니다 — 아래 "금액 규칙"). 키오스크가
    // 구현해야 하는 이 규칙을 이 파일 하나에 모았습니다 — 이 파일만 읽어도 어느 응답 필드가 어느
    // 요청 필드로, 어떤 변환을 거쳐 들어가는지 알 수 있습니다. 화면(Forms/MainForm.cs)은 이 표를
    // 순서대로 적용하기만 합니다(ApplyChainFromResponse).
    //
    // ※ SPEC 원문이 정본(source of truth)이며, 이 소스의 테이블은 어디까지나 참고용 사본입니다.
    //    실제 연동 개발 시에는 반드시 발주처가 제공하는 최신 SPEC 문서와 대조해 확인하시기 바랍니다.
    //    이 소스와 SPEC이 어긋나는 부분을 발견하시면 SPEC을 우선하십시오. (README.md와 같은 문구)
    //
    // ※ SPEC 원문에 명문 근거가 있는 항목은 [SPEC 명문]으로 표시했습니다(800000 #15, 902614 #11/#12/#27/#28/#29 등).
    //    나머지 항목은 SPEC에 연쇄 규칙이 적혀 있지 않아, 업무 담당자가 확정한 값 출처를 옮긴 것입니다.
    //
    // 동작 규칙:
    //   1. 연쇄 대상 필드는 빈 칸으로 시작합니다. 앞 전문의 정상 응답을 받아야 채워집니다.
    //   2. 앞 전문 응답의 #7 응답 코드가 "000"일 때만 연쇄합니다.
    //   3. 앞 전문이 실패하면(#7 ≠ "000", 응답을 못 받음, 응답 길이가 맞지 않음) 그 전문에서 온
    //      값만 비웁니다. 다른 전문에서 온 값은 그대로 둡니다.
    //   4. 연쇄로 채운 값도 전송 전에 고칠 수 있습니다. 앞 전문을 다시 보내면 성공·실패 모두 덮어씁니다.
    //
    // 금액 규칙(SPEC 20261120판 p.11·p.12·p.14·p.17 — 분할 납부):
    //   - 800000 #15 납부세액은 501008 응답 #52 잔여 납부할 금액을 그대로 씁니다(#52가 없거나 0이면 빈 칸).
    //     #52는 #45 납부 금액 수정 허용 유무(Y/P/N)·#44 납기 내후 구분(B/A)과 상관없이 "지금 내야 할 금액"입니다
    //     — 납기 내/후를 반영했고, 부분 납부('P')면 잔여 금액입니다(SPEC p.12).
    //     납부자가 금액을 수정하면('P'는 #52 이내, 'Y'는 제한 없음, 'N'은 수정 불가) 수정한 금액을 #15에 넣어 보냅니다.
    //   - 902614 #27 납부 세액은 800000 응답이 정상(#7 = "000")일 때 그 800000 요청에 실어 보낸 #15 값을 그대로 씁니다.
    //     SPEC p.17은 902614 #27 = 501008 #52이고 "금액을 수정한 경우 (#28)수수료, (#29)총 납부 금액도 수정 금액 기준으로
    //     SET"이라 합니다 — 수수료(#28)는 800000이 조회한 금액 기준이므로, 800000으로 보낸 #15(= #52 또는 수정 금액)를
    //     받아 쓰면 조회 금액·수수료·승인 금액이 어긋나지 않습니다.
    //   - 902614 #27을 직접 고치면 #28 수수료가 고치기 전 금액 기준으로 남습니다. 금액을 바꾸려면 800000 #15를 고쳐
    //     800000부터 다시 보내십시오.
    //   - 902614 #24~#26(본세·교육세·농어촌특별세)은 분할 납부여도 501008 응답의 전체 금액 기준 값을 그대로 씁니다.
    //
    // 이 파일은 BCL(System.*) 타입만 씁니다 — 다른 KioskSim 소스에 의존하지 않으므로 그대로 떼어
    // 다른 프로젝트에 넣어도 컴파일됩니다.
    // =====================================================================================

    /// <summary>연쇄 값 변환 방식.</summary>
    public enum TelegramChainConversion
    {
        /// <summary>
        /// 그대로 옮긴다(뒤쪽 공백만 제거). 길이가 늘어나는 숫자 필드(예: N12 → N15)와 표현만 다른
        /// 필드(예: N3 → AN3, AN2 → N2)도 여기 속한다 — 앞 '0' 채움/뒤 공백 채움은 전문을 만들 때
        /// 필드 표현(N이면 우측 정렬 + 앞 '0', 그 외는 좌측 정렬 + 뒤 공백)대로 처리되므로
        /// 이 단계에서 따로 하지 않는다(Protocol/TelegramBuffer.cs의 Write 참고).
        /// </summary>
        Copy,

        /// <summary>
        /// 반글자 방지 절삭. 출처 필드가 대상 필드보다 길 때(예: AHN40 → AHN20) CP949 바이트 기준으로
        /// 대상 길이에 맞춰 자른다. 한글은 1글자가 2바이트라 한도 경계에서 글자가 반으로 쪼개질 수
        /// 있는데, 그 경우 그 글자를 통째로 버린다(남는 자리는 공백 채움).
        /// </summary>
        TruncateCp949,

        /// <summary>
        /// 앞 전문 <b>응답</b> 필드들을 더한다. 응답의 숫자 필드는 값이 없을 때 서버가 공백을
        /// 보낼 수 있으므로 <b>공백은 0으로 본다</b>. (지금 표에는 이 방식을 쓰는 항목이 없다 — 800000 #15가
        /// SPEC 20261119판부터 합산을 쓰지 않는다. 20261120판부터는 <see cref="CopyNonZero"/>.)
        /// </summary>
        SumResponseFields,

        /// <summary>
        /// 같은 전문의 <b>요청</b> 필드들을 더한다(예: 902614 총 납부 금액 = 납부 세액 + 수수료).
        /// 더할 값 중 <b>하나라도 비어 있으면 결과도 빈 칸</b>이다 — 수수료를 아직 받지 못했는데
        /// 납부 세액만으로 총액을 만들어 보내면 안 되기 때문이다. 입력 필드가 바뀔 때마다(응답으로
        /// 채워지거나 비워질 때, 사용자가 고칠 때) 다시 계산한다.
        /// </summary>
        SumRequestFields,

        /// <summary>
        /// 목록에서 고른다. 출처 값(예: 800000 카드 할부개월 LIST, AN60)을 2바이트씩 잘라 목록을
        /// 만들고, 기본값으로 첫 항목을 넣는다. 사용자는 화면에서 목록의 다른 항목을 고르거나 값을
        /// 직접 입력할 수 있다(<see cref="TelegramChainMap.SplitInstallmentList"/> 참고).
        /// </summary>
        SelectFirstFromList,

        /// <summary>
        /// 납기 내후 구분으로 금액을 고른다. 출처는 [납기 내후 구분, 납기내 금액, 납기후 금액] 순서 3개다.
        /// 구분이 'B'(납기 내)면 납기내 금액, 'A'(납기 후)면 납기후 금액, 그 밖(공백 등)이면 빈 칸이다
        /// (SPEC p.11 코드값). 지금 표에는 이 방식을 쓰는 항목이 없다(902614 #27은 800000 요청 #15, 800000 #15는 501008 #52).
        /// </summary>
        SelectByDueFlag,

        /// <summary>
        /// 그대로 옮기되, 값이 비었거나 0이면 빈 칸이다 — 0원 금액을 보내지 않는다.
        /// 800000 #15 납부세액 ← 501008 #52 잔여 납부할 금액이 쓴다(SPEC 20261120판 p.14).
        /// </summary>
        CopyNonZero,

        /// <summary>
        /// 납세자 유형 코드 — 값이 '10'/'20'/'30'/'40' 중 하나면 그대로, 그 밖(빈 값·SPACE·정해지지 않은 코드)이면 '10'(일괄인하, 기본값).
        /// 800000 #16 납세자 유형 ← 501008 #55 납세자 유형이 쓴다(SPEC 20261120판 p.12 #55).
        /// </summary>
        TaxpayerTypeOrDefault,
    }

    /// <summary>연쇄 표의 한 줄 — "대상 전문의 대상 필드 = 출처 전문의 출처 필드들을 변환한 값".</summary>
    public sealed class TelegramChainEntry
    {
        /// <summary>값을 채울 요청 전문(예: "902614").</summary>
        public string TargetTx { get; }

        /// <summary>값을 채울 요청 필드 번호.</summary>
        public int TargetField { get; }

        /// <summary>
        /// 값의 출처 전문. 대상 전문과 다르면 출처는 보통 그 전문의 <b>응답</b>이고(<see cref="IsFromSentRequest"/>면 그 전문으로
        /// <b>보낸 요청</b>), 같으면 같은 전문의 <b>요청</b> 필드다(<see cref="IsWithinSameRequest"/>).
        /// </summary>
        public string SourceTx { get; }

        /// <summary>
        /// 출처가 다른 전문의 응답이 아니라 <b>그 전문으로 실제로 보낸 요청</b>의 필드인가(예: 902614 #27 ← 800000 요청 #15).
        /// 적용 시점은 응답 항목과 같다 — 그 전문의 응답이 정상(#7 = "000")이면 보낸 요청 값으로 채우고, 실패하면 비운다.
        /// 화면의 현재 값이 아니라 보낸 순간의 값을 쓴다(보낸 뒤 칸을 고쳐도 영향 없음).
        /// </summary>
        public bool IsFromSentRequest { get; }

        /// <summary>출처 필드 번호들(합산은 여러 개, 나머지는 1개). 순서가 의미를 가진다(표기 순서 그대로).</summary>
        public IReadOnlyList<int> SourceFields { get; }

        /// <summary>변환 방식.</summary>
        public TelegramChainConversion Conversion { get; }

        /// <summary>출처가 다른 전문의 응답이 아니라 같은 전문의 요청 필드인가(예: 902614 #29 = #27 + #28).</summary>
        public bool IsWithinSameRequest => SourceTx == TargetTx;

        public TelegramChainEntry(string targetTx, int targetField, string sourceTx,
            TelegramChainConversion conversion, params int[] sourceFields)
            : this(targetTx, targetField, sourceTx, false, conversion, sourceFields)
        {
        }

        /// <param name="isFromSentRequest">true면 출처가 <paramref name="sourceTx"/>로 보낸 요청이다(<see cref="IsFromSentRequest"/>).</param>
        public TelegramChainEntry(string targetTx, int targetField, string sourceTx, bool isFromSentRequest,
            TelegramChainConversion conversion, params int[] sourceFields)
        {
            if (sourceFields == null || sourceFields.Length == 0)
                throw new ArgumentException("출처 필드가 하나 이상 있어야 한다.", nameof(sourceFields));

            TargetTx = targetTx;
            TargetField = targetField;
            SourceTx = sourceTx;
            IsFromSentRequest = isFromSentRequest;
            Conversion = conversion;
            SourceFields = Array.AsReadOnly((int[])sourceFields.Clone());
        }

        public override string ToString()
            => $"{TargetTx} #{TargetField} ← {SourceTx}{(IsFromSentRequest ? " 요청" : string.Empty)} #{string.Join("+#", SourceFields)} ({Conversion})";
    }

    /// <summary>연쇄 표와 변환 함수.</summary>
    public static class TelegramChainMap
    {
        private const string Notice501008 = "501008";   // 국고 상세 고지내역 조회
        private const string CardInfo800000 = "800000"; // 카드 정보 조회
        private const string Approval902614 = "902614"; // 국고 신용카드 승인요청

        /// <summary>CP949(전문 인코딩). 절삭 바이트 계산에 쓴다.</summary>
        private static readonly Encoding Cp949 = Encoding.GetEncoding(949);

        /// <summary>
        /// 연쇄 표 전체(24항목). 같은 전문 안에서 계산하는 항목(<see cref="TelegramChainEntry.IsWithinSameRequest"/>)은
        /// 그 입력이 되는 항목보다 뒤에 둔다 — 위에서부터 차례로 적용하면 입력이 먼저 채워진다.
        /// </summary>
        public static readonly IReadOnlyList<TelegramChainEntry> Entries = Array.AsReadOnly(new[]
        {
            // ---------------------------------------------------------------------------------
            // 800000 카드 정보 조회 ← 501008 응답
            // ---------------------------------------------------------------------------------

            // #15 납부세액(N15) ← 501008 #52 잔여 납부할 금액(N15). 그대로(#52가 없거나 0이면 빈 칸).
            //   #52는 #45(Y/P/N)·#44(B/A)와 상관없이 지금 내야 할 금액이다 — 납기 내/후를 반영했고, 부분 납부('P')면 잔여 금액.
            // [SPEC 명문] p.14 "501008 응답의 (#52) 잔여 납부 금액 SET", p.12 #52 설명.
            // 납부자가 금액을 수정하면 수정 금액을 넣어 보낸다(이 값이 902614 #27로 그대로 간다).
            new TelegramChainEntry(CardInfo800000, 15, Notice501008, TelegramChainConversion.CopyNonZero, 52),

            // #16 납세자 유형(AN2) ← 501008 #55 납세자 유형(AN2). '10'/'20'/'30'/'40'이면 그대로, 그 밖(빈 값·SPACE·정해지지 않은 코드)이면 '10'.
            // [SPEC 명문] p.12 #55 "인하시작 실시 전 체납 자료는 SPACE로 응답 가능함",
            //   "지정되지 않은 납세자 유형 코드인 경우, '10'(일괄인하)와 동일하게 처리함".
            new TelegramChainEntry(CardInfo800000, 16, Notice501008, TelegramChainConversion.TaxpayerTypeOrDefault, 55),

            // ---------------------------------------------------------------------------------
            // 902614 국고 신용카드 승인요청 ← 501008 응답
            // ---------------------------------------------------------------------------------

            // #11 이용기관 발행기관 분류코드(N2) ← 501008 #11 지로 이용기관 분류코드(N2). 그대로.
            // [SPEC 명문] "'501008' 응답부에 전달한 값 SET".
            new TelegramChainEntry(Approval902614, 11, Notice501008, TelegramChainConversion.Copy, 11),

            // #12 이용기관 지로 번호(N7) ← 501008 #12 지로 이용기관 지로번호(N7). 그대로.
            // [SPEC 명문] "'501008' 응답부에 전달한 값 SET".
            new TelegramChainEntry(Approval902614, 12, Notice501008, TelegramChainConversion.Copy, 12),

            // #14 주민(사업자,법인)등록번호(AN13) ← 501008 #17 납세 의무자 번호(AN13). 그대로.
            new TelegramChainEntry(Approval902614, 14, Notice501008, TelegramChainConversion.Copy, 17),

            // #15 전자납부번호(AN19) ← 501008 #14 전자납부번호(AN19). 그대로.
            new TelegramChainEntry(Approval902614, 15, Notice501008, TelegramChainConversion.Copy, 14),

            // #16 납부 순번(AN3) ← 501008 #15 납부 순번(N3). 자릿수가 같아 그대로(표현만 N → AN).
            new TelegramChainEntry(Approval902614, 16, Notice501008, TelegramChainConversion.Copy, 15),

            // (#17 예비 정보 FIELD는 연쇄 아님 — 공백)

            // #18 징수 과목 코드(N7) ← 501008 #20 징수 과목 코드(AN7). 자릿수가 같아 그대로(표현만 AN → N).
            new TelegramChainEntry(Approval902614, 18, Notice501008, TelegramChainConversion.Copy, 20),

            // #19 징수관 계좌번호(AN6) ← 501008 #22 징수관 계좌번호(AN6). 그대로.
            new TelegramChainEntry(Approval902614, 19, Notice501008, TelegramChainConversion.Copy, 22),

            // #20 징수 기관명(AHN20) ← 501008 #19 징수 기관명(AHN40). 대상이 짧아 반글자 방지 절삭.
            new TelegramChainEntry(Approval902614, 20, Notice501008, TelegramChainConversion.TruncateCp949, 19),

            // #21 징수 과목명(AHN20) ← 501008 #21 징수 과목명(AHN40). 대상이 짧아 반글자 방지 절삭.
            new TelegramChainEntry(Approval902614, 21, Notice501008, TelegramChainConversion.TruncateCp949, 21),

            // #22 소계정(N1) ← 501008 #23 소계정(N1). 그대로.
            new TelegramChainEntry(Approval902614, 22, Notice501008, TelegramChainConversion.Copy, 23),

            // #23 징수 결의 회계 년도(N4) ← 501008 #24 징수 결의 회계 년도(N4). 그대로.
            new TelegramChainEntry(Approval902614, 23, Notice501008, TelegramChainConversion.Copy, 24),

            // #24 납부세액(본세)(N15) ← 501008 #30 본세(N15). 그대로.
            new TelegramChainEntry(Approval902614, 24, Notice501008, TelegramChainConversion.Copy, 30),

            // #25 납부세액(교육세)(N15) ← 501008 #32 교육세(N15). 그대로. (번호 순서가 아니라 이름으로 맞춘다)
            new TelegramChainEntry(Approval902614, 25, Notice501008, TelegramChainConversion.Copy, 32),

            // #26 납부세액(농어촌특별세)(N15) ← 501008 #31 농어촌 특별세(N15). 그대로.
            new TelegramChainEntry(Approval902614, 26, Notice501008, TelegramChainConversion.Copy, 31),

            // (#27 납부 세액은 아래 "← 800000 보낸 요청" 묶음에 있다)

            // #30 납기 내후 구분(AN1) ← 501008 #44 납기 내후 구분(AN1). 그대로.
            new TelegramChainEntry(Approval902614, 30, Notice501008, TelegramChainConversion.Copy, 44),

            // #31 납기 일자(N8) ← 501008 #26 납기일(납기내)(N8). 납기내 일자로 고정.
            new TelegramChainEntry(Approval902614, 31, Notice501008, TelegramChainConversion.Copy, 26),

            // (#36 수취 세무서 사업자등록번호는 연쇄 아님 — #42 키오스크 고유번호 앞 10자리를 직접 입력)

            // #37 납부자 성명(AHNS10) ← 501008 #18 납세 의무자 명(AHN40). 대상이 짧아 반글자 방지 절삭.
            new TelegramChainEntry(Approval902614, 37, Notice501008, TelegramChainConversion.TruncateCp949, 18),

            // ---------------------------------------------------------------------------------
            // 902614 국고 신용카드 승인요청 ← 800000 응답
            // ---------------------------------------------------------------------------------

            // #28 수수료(N15) ← 800000 #24 납부대행 수수료 금액(N12). 그대로(길이 확장은 앞 '0' 채움).
            // [SPEC 명문] p.17 "카드정보조회 필드의 #24 사용".
            new TelegramChainEntry(Approval902614, 28, CardInfo800000, TelegramChainConversion.Copy, 24),

            // #33 카드사 코드(N2) ← 800000 #17 카드사 코드(AN2). 자릿수가 같아 그대로(표현만 AN → N).
            new TelegramChainEntry(Approval902614, 33, CardInfo800000, TelegramChainConversion.Copy, 17),

            // #34 할부 개월 수(N2) ← 800000 #22 카드 할부개월 LIST(AN60) 중 하나. 기본값 = 첫 항목.
            // #21 포인트 납부 가능 여부가 'Y'면 #23 포인트 할부개월 LIST에 60을 더해 목록 뒤에 붙인다
            // (포인트 납부 = 할부 개월 수 + 60 — 포인트 일시불 "60", 포인트 2개월 "62"). 출처 순서: #22, #21, #23.
            new TelegramChainEntry(Approval902614, 34, CardInfo800000, TelegramChainConversion.SelectFirstFromList, 22, 21, 23),

            // ---------------------------------------------------------------------------------
            // 902614 국고 신용카드 승인요청 ← 800000 보낸 요청(응답이 정상일 때)
            // ---------------------------------------------------------------------------------

            // #27 납부 세액(N15) ← 800000 요청으로 보낸 #15 납부세액(N15). 그대로. 800000 응답 #7 = "000"일 때 적용하고,
            // 800000이 실패하면 비운다(→ #29도 빈 칸). 501008이 실패해도 이 값은 남는다(출처가 800000이므로).
            // [SPEC 명문] p.17 "(#27)납부 세액 — 501008 응답의 (#52) 잔여 납부 금액 SET"(800000 #15와 같은 출처),
            // "금액을 수정한 경우 (#28)수수료, (#29)총 납부 금액도 수정 금액 기준으로 SET" — 800000으로 보낸 #15를 받아 쓰면 같은 결과다.
            new TelegramChainEntry(Approval902614, 27, CardInfo800000, true, TelegramChainConversion.Copy, 15),

            // ---------------------------------------------------------------------------------
            // 902614 국고 신용카드 승인요청 ← 같은 902614 요청(위 항목들이 채운 값)
            // ---------------------------------------------------------------------------------

            // #29 총 납부 금액(N15) ← 902614 #27 납부 세액 + #28 수수료. 하나라도 비면 빈 칸.
            // [SPEC 명문] 총 납부 금액 = 납부 세액 + 수수료.
            new TelegramChainEntry(Approval902614, 29, Approval902614, TelegramChainConversion.SumRequestFields, 27, 28),

            // (연쇄 아님: 902614 #32 납부 일자·#35 연락 전화 번호·#36 수취 세무서 사업자등록번호·#42 키오스크 고유번호는 키오스크가 직접 입력,
            //  #39 'O'·#41 'Q'·#49 '0'은 고정값, #38 카드소유주 주민(사업자)등록번호는 인터넷지로 담당이라 공백,
            //  800000 #11/#12는 공백)
        });

        /// <summary>이 전문의 이 필드를 채우는 표 항목을 찾는다. 연쇄 필드가 아니면 null.</summary>
        public static TelegramChainEntry? FindEntry(string txType, int fieldNumber)
        {
            foreach (var entry in Entries)
            {
                if (entry.TargetTx == txType && entry.TargetField == fieldNumber)
                    return entry;
            }
            return null;
        }

        /// <summary>이 전문의 이 필드가 연쇄로 채워지는 필드인가.</summary>
        public static bool IsChainTarget(string txType, int fieldNumber)
            => FindEntry(txType, fieldNumber) != null;

        /// <summary>
        /// 표 한 줄을 계산한다.
        /// </summary>
        /// <param name="entry">연쇄 표의 한 줄.</param>
        /// <param name="sourceValues">출처 필드 값들(<see cref="TelegramChainEntry.SourceFields"/>와 같은 순서).</param>
        /// <param name="targetByteLength">대상 필드 길이(바이트). 반글자 방지 절삭에만 쓴다.</param>
        /// <returns>대상 필드에 넣을 값. 빈 문자열이면 "빈 칸"이다.</returns>
        public static string Convert(TelegramChainEntry entry, IReadOnlyList<string> sourceValues, int targetByteLength)
        {
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));
            if (sourceValues == null || sourceValues.Count != entry.SourceFields.Count)
                throw new ArgumentException($"{entry}: 출처 값 개수가 출처 필드 개수와 다르다.", nameof(sourceValues));

            switch (entry.Conversion)
            {
                case TelegramChainConversion.Copy:
                    return (sourceValues[0] ?? string.Empty).TrimEnd(' ');

                case TelegramChainConversion.TruncateCp949:
                    return TruncateCp949(sourceValues[0], targetByteLength);

                case TelegramChainConversion.SumResponseFields:
                    return Sum(sourceValues, blankIsZero: true);

                case TelegramChainConversion.SumRequestFields:
                    return Sum(sourceValues, blankIsZero: false);

                case TelegramChainConversion.SelectFirstFromList:
                    var list = BuildInstallmentOptions(sourceValues);
                    return list.Count > 0 ? list[0] : string.Empty;

                case TelegramChainConversion.SelectByDueFlag:
                    return SelectByDueFlag(sourceValues[0], sourceValues[1], sourceValues[2]);

                case TelegramChainConversion.CopyNonZero:
                    // 값이 없거나 0이면 낼 금액이 없으므로 빈 칸(0을 보내지 않는다).
                    string amount = (sourceValues[0] ?? string.Empty).Trim();
                    return amount.Length == 0 || amount.TrimStart('0').Length == 0 ? string.Empty : (sourceValues[0] ?? string.Empty).TrimEnd(' ');

                case TelegramChainConversion.TaxpayerTypeOrDefault:
                    // 정해진 코드가 아니면(비었거나 SPACE 포함) '10'(일괄인하)으로 보낸다.
                    string taxpayerType = (sourceValues[0] ?? string.Empty).Trim();
                    return taxpayerType == "10" || taxpayerType == "20" || taxpayerType == "30" || taxpayerType == "40" ? taxpayerType : "10";

                default:
                    throw new NotSupportedException($"{entry}: 알 수 없는 변환 방식.");
            }
        }

        /// <summary>납기 내후 구분 'B'(납기 내) → 납기내 금액, 'A'(납기 후) → 납기후 금액, 그 밖 → 빈 칸(SPEC p.11).</summary>
        private static string SelectByDueFlag(string dueFlag, string withinPeriodAmount, string afterPeriodAmount)
        {
            string flag = (dueFlag ?? string.Empty).Trim();
            if (flag == "B")
                return (withinPeriodAmount ?? string.Empty).TrimEnd(' ');
            if (flag == "A")
                return (afterPeriodAmount ?? string.Empty).TrimEnd(' ');
            return string.Empty;
        }

        /// <summary>
        /// 반글자 방지 절삭. <paramref name="value"/>를 CP949 바이트 기준 <paramref name="maxBytes"/> 이하로
        /// 자르되, 한글처럼 2바이트인 글자가 경계에 걸리면 그 글자를 통째로 버린다. 뒤쪽 공백은 제거한다.
        /// 예: "서울특별시 강남구 세무서장"(AHN40) → AHN20이면 20바이트 안에 들어가는 글자까지만 남긴다.
        /// </summary>
        public static string TruncateCp949(string value, int maxBytes)
        {
            if (maxBytes <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxBytes), maxBytes, "대상 길이는 1 이상이어야 한다.");

            string text = (value ?? string.Empty).TrimEnd(' ');
            var result = new StringBuilder();
            int usedBytes = 0;
            int i = 0;
            while (i < text.Length)
            {
                // 서로게이트 쌍(CP949 밖의 문자)은 두 char를 한 글자로 묶어 센다.
                int charCount = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;
                string oneChar = text.Substring(i, charCount);
                int byteCount = Cp949.GetByteCount(oneChar);

                if (usedBytes + byteCount > maxBytes)
                    break; // 이 글자를 넣으면 한도를 넘는다(반 글자로 쪼개지 않고 통째로 버린다).

                result.Append(oneChar);
                usedBytes += byteCount;
                i += charCount;
            }
            return result.ToString().TrimEnd(' ');
        }

        /// <summary>
        /// 할부개월 LIST(800000 #22, AN60)를 2바이트씩 잘라 목록으로 만든다. SPEC: "할부개월수 2Byte 단위
        /// 코드를 연속하여 구성(space padding), 총 60Byte로 최대 30개". 구분자는 없다.
        /// <list type="bullet">
        /// <item>뒤쪽 공백(space padding)은 버린다.</item>
        /// <item>남은 길이가 홀수면 끝의 1글자는 항목이 될 수 없으므로 버린다.</item>
        /// <item>실제 값은 "00"(일시불)으로 시작한다(예: 신용카드 "000203…", 체크카드는 "00" 하나).
        ///       목록에 없는 "00"을 따로 끼워 넣지 않는다 — 받은 값만 보여준다.</item>
        /// </list>
        /// </summary>
        /// <summary>
        /// 902614 할부 개월 수의 선택 목록을 만든다. 출처 순서는 [800000 #22 카드 할부개월 LIST, #21 포인트 납부 가능 여부,
        /// #23 포인트 할부개월 LIST]다.
        /// <list type="bullet">
        /// <item>카드 할부개월 LIST 항목을 먼저 둔다(기본값 = 첫 항목).</item>
        /// <item>#21이 'Y'면 #23 항목마다 60을 더해 뒤에 붙인다 — 포인트 납부는 할부 개월 수 + 60이다
        ///       ("00" → "60" 포인트 일시불, "02" → "62" 포인트 2개월).</item>
        /// <item>숫자가 아닌 포인트 항목은 버리고, 이미 목록에 있는 값은 다시 넣지 않는다.</item>
        /// </list>
        /// </summary>
        public static IReadOnlyList<string> BuildInstallmentOptions(IReadOnlyList<string> sourceValues)
        {
            var items = new List<string>(SplitInstallmentList(sourceValues.Count > 0 ? sourceValues[0] : string.Empty));
            if (sourceValues.Count < 3 || (sourceValues[1] ?? string.Empty).Trim() != "Y")
                return items.AsReadOnly();

            foreach (string code in SplitInstallmentList(sourceValues[2] ?? string.Empty))
            {
                if (code.Length != 2 || code[0] < '0' || code[0] > '9' || code[1] < '0' || code[1] > '9')
                    continue;

                int months = (code[0] - '0') * 10 + (code[1] - '0');
                if (months + 60 > 99)
                    continue;

                string pointCode = (months + 60).ToString("D2", CultureInfo.InvariantCulture);
                if (!items.Contains(pointCode))
                    items.Add(pointCode);
            }

            return items.AsReadOnly();
        }

        public static IReadOnlyList<string> SplitInstallmentList(string list)
        {
            string text = (list ?? string.Empty).TrimEnd(' ');
            var items = new List<string>();
            for (int i = 0; i + 2 <= text.Length; i += 2)
                items.Add(text.Substring(i, 2));
            return items.AsReadOnly();
        }

        /// <summary>
        /// 할부 개월 수 코드를 사람이 읽는 문구로 바꾼다(화면 목록 표시용).
        /// "00"/"01" → "일시불", "03" → "3개월". 포인트 납부(할부 개월 수 + 60) 값은
        /// "60"/"61" → "포인트 일시불", "63" → "포인트 3개월". 숫자가 아니면 빈 문자열.
        /// </summary>
        public static string DescribeInstallment(string code)
        {
            if (!int.TryParse((code ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int months))
                return string.Empty;

            if (months >= 60)
            {
                int pointMonths = months - 60;
                return pointMonths <= 1 ? "포인트 일시불" : $"포인트 {pointMonths}개월";
            }
            return months <= 1 ? "일시불" : $"{months}개월";
        }

        /// <summary>
        /// 숫자 문자열들을 더한다. 공백(Trim 후 빈 문자열)을 <paramref name="blankIsZero"/>가 true면 0으로,
        /// false면 "계산할 수 없음"으로 본다(결과 빈 칸). 숫자가 아닌 값이 섞여 있으면 결과는 빈 칸이다.
        /// 결과는 앞 '0' 없이 돌려준다(전문을 만들 때 N 필드 규칙대로 앞 '0'이 채워진다). 결과가 대상
        /// 필드 자릿수를 넘으면 잘라 내지 않는다 — 전문을 만들 때 길이 초과로 드러난다.
        /// </summary>
        private static string Sum(IReadOnlyList<string> values, bool blankIsZero)
        {
            long total = 0;
            foreach (string raw in values)
            {
                string text = (raw ?? string.Empty).Trim();
                if (text.Length == 0)
                {
                    if (blankIsZero)
                        continue;
                    return string.Empty;
                }
                if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long number))
                    return string.Empty;
                total += number;
            }
            return total.ToString(CultureInfo.InvariantCulture);
        }
    }
}
