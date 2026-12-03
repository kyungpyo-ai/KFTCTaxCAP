using System;
using System.Collections.Generic;
using System.Linq;

namespace KFTCTaxCAP.KioskSim.Protocol
{
    /// <summary>
    /// 전문 하나(501008 / 800000 / 902614)의 필드 전체를 담는 스키마.
    ///
    /// 생성자가 <b>자기 검증(self-validating)</b>을 수행한다: 필드들의 POSITION이 0부터
    /// 빈틈·겹침 없이 이어지고, 마지막 필드의 끝이 전문 총 길이와 정확히 일치해야 한다.
    /// 어긋나면 생성 시점(즉, 이 클래스를 참조하는 순간 static 초기화 시점)에 바로 예외가
    /// 발생한다 — 필드를 잘못 고쳐도 실행 즉시 알 수 있게 하기 위함이다.
    /// </summary>
    public sealed class TelegramSchema
    {
        /// <summary>거래 구분 코드(예: "501008").</summary>
        public string TxType { get; }

        /// <summary>전문 본문 총 길이(바이트). 프레임 길이 헤더 4바이트는 포함하지 않는다.</summary>
        public int TotalLength { get; }

        /// <summary>SPEC 표 순서 그대로의 필드 목록(번호 오름차순과 동일).</summary>
        public IReadOnlyList<TelegramField> Fields { get; }

        public TelegramSchema(string txType, int totalLength, IReadOnlyList<TelegramField> fields)
        {
            if (string.IsNullOrWhiteSpace(txType))
                throw new ArgumentException("거래 구분 코드가 비어 있다.", nameof(txType));
            if (totalLength <= 0)
                throw new ArgumentOutOfRangeException(nameof(totalLength), totalLength, $"{txType} 전문 총 길이는 1 이상이어야 한다.");
            if (fields == null || fields.Count == 0)
                throw new ArgumentException($"{txType} 전문에 필드가 하나도 없다.", nameof(fields));

            // POSITION 기준으로 정렬해 빈틈/겹침을 검사한다(선언 순서가 이미 POSITION 순이어야
            // 정상이지만, 정렬 후 검사해야 "순서를 실수로 바꿔 적었을 때"도 잡아낼 수 있다).
            var ordered = fields.OrderBy(f => f.Position).ToList();

            int expected = 0;
            foreach (var field in ordered)
            {
                if (field.Position != expected)
                {
                    throw new InvalidOperationException(
                        $"{txType} 전문 필드 POSITION 불일치: #{field.Number}({field.Name})의 POSITION={field.Position}, " +
                        $"기대값={expected}(직전 필드까지의 누적 길이). 빈틈 또는 겹침이 있다.");
                }
                expected = field.End;
            }

            if (expected != totalLength)
            {
                var last = ordered[ordered.Count - 1];
                throw new InvalidOperationException(
                    $"{txType} 전문 총 길이 불일치: 필드 누적 끝={expected}(마지막 필드 #{last.Number} {last.Name} 기준), " +
                    $"기대 총 길이={totalLength}.");
            }

            // 번호 중복도 함께 검사한다 — POSITION 검사만으로는 "같은 번호를 두 번 적은 실수"를
            // 잡을 수 없다.
            var duplicateNumbers = fields
                .GroupBy(f => f.Number)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();
            if (duplicateNumbers.Count > 0)
            {
                throw new InvalidOperationException(
                    $"{txType} 전문에 번호가 중복된 필드가 있다: #{string.Join(", #", duplicateNumbers)}.");
            }

            TxType = txType;
            TotalLength = totalLength;
            Fields = fields;
        }

        /// <summary>필드 번호로 조회한다. 없으면 예외.</summary>
        public TelegramField ByNumber(int number)
        {
            foreach (var field in Fields)
            {
                if (field.Number == number)
                    return field;
            }
            throw new KeyNotFoundException($"{TxType} 전문에 #{number} 필드가 없다.");
        }

        /// <summary>SET 장소가 kiosk가 아닌 필드만 뽑는다(화면의 "회색 비활성" 판정에 쓴다).</summary>
        public IEnumerable<TelegramField> NonKioskFields()
            => Fields.Where(f => f.SetLocation != TelegramSetLocation.Kiosk).OrderBy(f => f.Number);
    }

    /// <summary>
    /// 3전문(501008/800000/902614)의 필드 테이블 정의.
    ///
    /// SPEC 원문(국세 베리어프리 키오스크용 전산설계서(POS-원캡), 2026-10-13판 기준)을 손으로 옮겨
    /// 적은 참고용 사본이다. SPEC 원문이 정본이며, 어긋나면 SPEC을 우선한다.
    ///
    /// 공통부(#1~#13, POSITION 0~70)는 3전문 모두 POSITION·길이·표현은 완전히 동일하지만,
    /// <b>SET 장소(누가 채우는가)는 전문마다 다르다</b> — SPEC이 이 표를 전문마다 통째로 다시
    /// 그려 두었고, 실제로 체크된 열이 전문마다 다르다(예: #13 FILLER는 501008/800000은 kiosk
    /// 열이 체크되어 있지만 902614는 체크되어 있지 않다 — 인터넷지로 열만 체크). 그래서 아래 3개
    /// Build*Fields 메서드는 공통부를 공유하지 않고 각자 채운다 — SPEC 원문과 똑같은 구조다.
    /// </summary>
    public static class TelegramSchemas
    {
        // ------------------------------------------------------------------
        // 나. 국고 상세 고지내역 조회 전문 (501008) — SPEC 2-나(p.7~8), 총 길이 706
        //
        // 조회정보부(#14~#56)는 실 납부자번호(#16, 조회 키)와 전자납부번호(#14, 조회 대상 식별자)만
        // kiosk가 채우고, 나머지는 전부 디지털예산(dBrain)이 응답으로 채워 돌려주는 조회 결과다.
        // ------------------------------------------------------------------
        private static List<TelegramField> BuildNotice501008Fields()
        {
            var fields = new List<TelegramField>
            {
                // 공통부(#1~13, p.7 표: 디지털예산/인터넷지로/kiosk 3열).
                new TelegramField(1, "업무 구분", TelegramRepresentation.A, 3, 0, TelegramSetLocation.Kiosk,
                    "고정값 \"IGN\"."),
                new TelegramField(2, "요청기관 코드", TelegramRepresentation.N, 3, 3, TelegramSetLocation.Kiosk,
                    "고정값 \"095\"."),
                new TelegramField(3, "전문 종별 코드", TelegramRepresentation.N, 4, 6, TelegramSetLocation.Kiosk,
                    "요청 시 \"0200\". SPEC 표는 디지털예산/인터넷지로/kiosk 3열 모두 체크 — 응답 시 " +
                    "\"0210\"으로 재기록되지만, 요청을 만드는 kiosk를 대표값으로 선택."),
                new TelegramField(4, "거래 구분 코드", TelegramRepresentation.N, 6, 10, TelegramSetLocation.Kiosk,
                    "\"501008\" 고정."),
                new TelegramField(5, "상태 코드", TelegramRepresentation.N, 3, 16, TelegramSetLocation.Kiosk,
                    "SPEC 표(p.7)는 이 전문에서 디지털예산/인터넷지로/kiosk 3열 모두 체크되어 있다 " +
                    "(800000의 #5는 kiosk 열이 체크되어 있지 않아 다르다 — 전문마다 SET 장소가 다르다는 " +
                    "것을 보여주는 실제 사례. 902614는 kiosk 열이 체크되어 있으나 동일하게 공백으로 " +
                    "충분하다 — 이 필드 자체가 요청 시 채울 필요가 없는 필드이기 때문, 바로 아래 참고). " +
                    "**kiosk가 값을 정하지 않는 필드다 — 서버 요구로 \"000\"을 채워 보낸다. " +
                    "전송 화면에서는 편집을 막아 둔다.**", alwaysBlank: true, zeroFilled: true),
                new TelegramField(6, "송·수신 FLAG", TelegramRepresentation.AN, 1, 19, TelegramSetLocation.Kiosk,
                    "SPEC 표 3열 모두 체크. 요청 시 \"G\"(실장비 왕복 확인된 값)."),
                new TelegramField(7, "응답 코드", TelegramRepresentation.AN, 3, 20, TelegramSetLocation.InternetGiro,
                    "요청 전문에서는 SPACE(SPEC #7 설명). SPEC 표는 디지털예산+인터넷지로 열만 체크, " +
                    "kiosk 열은 체크되어 있지 않다."),
                new TelegramField(8, "전송 일시", TelegramRepresentation.N, 12, 23, TelegramSetLocation.Kiosk,
                    "YYMMDDhhmmss. SPEC 표 3열 모두 체크 — 요청을 보내는 kiosk가 현재 시각을 채운다."),
                new TelegramField(9, "요청기관 전문 관리 번호", TelegramRepresentation.AN, 12, 35, TelegramSetLocation.Kiosk,
                    "구분코드(AN,3,\"0EC\")+\"0\"(Reserved)+일련번호(8). 800000/902614 표는 같은 자리를 " +
                    "\"은행/센터 전문 관리 번호\"라는 이름으로 쓰지만 POSITION·길이·SET(kiosk)은 동일하다."),
                new TelegramField(10, "이용기관/센터 전문 관리 번호", TelegramRepresentation.AN, 12, 47, TelegramSetLocation.InternetGiro,
                    "SPEC 표는 디지털예산 열만 체크 — 센터/dBrain이 부여하는 응답 전용 일련번호."),
                new TelegramField(11, "지로 이용기관 분류코드", TelegramRepresentation.N, 2, 59, TelegramSetLocation.Kiosk,
                    "고정값 \"01\". SPEC 표는 디지털예산+kiosk 열 체크."),
                new TelegramField(12, "지로 이용기관 지로번호", TelegramRepresentation.N, 7, 61, TelegramSetLocation.Kiosk,
                    "SPEC 표는 디지털예산+kiosk 열 체크."),
                new TelegramField(13, "FILLER", TelegramRepresentation.N, 2, 68, TelegramSetLocation.Kiosk,
                    "SPEC 표 3열 모두 체크. FILLER라 정의된 값이 없다 — 서버 요구로 \"00\"을 채워 보낸다. " +
                    "전송 화면에서는 편집을 막아 둔다.", alwaysBlank: true, zeroFilled: true),

                // 조회정보부(#14~56, p.7~8).
                new TelegramField(14, "전자납부번호", TelegramRepresentation.AN, 19, 70, TelegramSetLocation.Kiosk,
                    "조회 대상 전자납부번호. SPEC 표(p.7)는 kiosk 열만 체크되어 있다 — 이 전문의 1차 " +
                    "조회 키다(#16 실 납부자번호는 국세청 연대 납부 등 특수 케이스의 보조 키)."),
                new TelegramField(15, "납부 순번", TelegramRepresentation.N, 3, 89, TelegramSetLocation.InternetGiro,
                    "dBrain이 '001'부터 순차 채번(SPEC 설명). 응답 전용.", zeroFilled: true),
                new TelegramField(16, "실 납부자번호(고객관리번호)", TelegramRepresentation.AN, 13, 92, TelegramSetLocation.InternetGiro,
                    "국세청 연대 납부인 경우 필수(SPEC 설명). SPEC 20261028판부터 표는 디지털예산 열만 체크 — " +
                    "키오스크는 채우지 않고 공백으로 보낸다(이전 판은 디지털예산+kiosk)."),
                new TelegramField(17, "납세 의무자 번호", TelegramRepresentation.AN, 13, 105, TelegramSetLocation.InternetGiro),
                new TelegramField(18, "납세 의무자 명", TelegramRepresentation.AHN, 40, 118, TelegramSetLocation.InternetGiro),
                new TelegramField(19, "징수 기관명", TelegramRepresentation.AHN, 40, 158, TelegramSetLocation.InternetGiro),
                new TelegramField(20, "징수 과목 코드(세목 코드)", TelegramRepresentation.AN, 7, 198, TelegramSetLocation.InternetGiro),
                new TelegramField(21, "징수 과목명", TelegramRepresentation.AHN, 40, 205, TelegramSetLocation.InternetGiro),
                new TelegramField(22, "징수관 계좌번호", TelegramRepresentation.AN, 6, 245, TelegramSetLocation.InternetGiro),
                new TelegramField(23, "소계정", TelegramRepresentation.N, 1, 251, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(24, "징수 결의 회계 년도", TelegramRepresentation.N, 4, 252, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(25, "납기내 금액", TelegramRepresentation.N, 15, 256, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(26, "납기일 (납기내)", TelegramRepresentation.N, 8, 271, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(27, "납기후 금액", TelegramRepresentation.N, 15, 279, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(28, "납기일 (납기후)", TelegramRepresentation.N, 8, 294, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(29, "고지서 유형", TelegramRepresentation.AN, 1, 302, TelegramSetLocation.InternetGiro,
                    "1: 본세+가산금, 2: 본세+농특세+교육세+가산금, 3: 그 외 전세목 포함(SPEC 설명 표)."),
                new TelegramField(30, "본세", TelegramRepresentation.N, 15, 303, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(31, "농어촌 특별세", TelegramRepresentation.N, 15, 318, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(32, "교육세", TelegramRepresentation.N, 15, 333, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(33, "특별 소비세", TelegramRepresentation.N, 15, 348, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(34, "주세", TelegramRepresentation.N, 15, 363, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(35, "부가가치세", TelegramRepresentation.N, 15, 378, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(36, "교통세", TelegramRepresentation.N, 15, 393, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(37, "방위세", TelegramRepresentation.N, 15, 408, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(38, "예비 정보 FIELD", TelegramRepresentation.N, 15, 423, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(39, "가산금", TelegramRepresentation.N, 15, 438, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(40, "회계명", TelegramRepresentation.AHN, 40, 453, TelegramSetLocation.InternetGiro),
                new TelegramField(41, "소관명", TelegramRepresentation.AHN, 40, 493, TelegramSetLocation.InternetGiro,
                    "수납 소관 기관명. 예) 경찰청(SPEC 설명)."),
                new TelegramField(42, "납부자 주소", TelegramRepresentation.AHN, 80, 533, TelegramSetLocation.InternetGiro,
                    "특허청은 \"출원인 명칭(40)+사건 번호(15)+서류명(25)\"으로 구성(SPEC 설명)."),
                new TelegramField(43, "수입 신고 번호", TelegramRepresentation.AN, 15, 613, TelegramSetLocation.InternetGiro),
                new TelegramField(44, "납기 내후 구분", TelegramRepresentation.AN, 1, 628, TelegramSetLocation.InternetGiro),
                new TelegramField(45, "납부 금액 수정 허용 유무", TelegramRepresentation.AN, 1, 629, TelegramSetLocation.InternetGiro,
                    "Y: 수정 허용(제한 없음), P: 부분 납부 허용(고지 금액 이내), N: 수정 금지(SPEC 설명)."),
                new TelegramField(46, "연대 납부 대상 유무", TelegramRepresentation.AN, 1, 630, TelegramSetLocation.InternetGiro,
                    "Y: 연대 납부 대상, N: 대상 아님(SPEC 설명)."),
                new TelegramField(47, "수납은행 점별 코드", TelegramRepresentation.N, 7, 631, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(48, "납부 일시", TelegramRepresentation.N, 14, 638, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(49, "고지 일자", TelegramRepresentation.N, 8, 652, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(50, "대리 납부 허용 유무", TelegramRepresentation.N, 1, 660, TelegramSetLocation.InternetGiro,
                    "0: 대리 납부 불허, 1: 대리 납부 허용. 국세 간편계좌납부는 이 값과 무관하게 항상 허용(SPEC 설명).", zeroFilled: true),
                new TelegramField(51, "기 납부 금액", TelegramRepresentation.N, 15, 661, TelegramSetLocation.InternetGiro,
                    "분납 시 발생하는 기 납부 금액(SPEC 설명).", zeroFilled: true),
                new TelegramField(52, "잔여 납부할 금액", TelegramRepresentation.N, 15, 676, TelegramSetLocation.InternetGiro,
                    "분납 시 발생하는 잔여 납부할 금액(SPEC 설명).", zeroFilled: true),
                new TelegramField(53, "분야(기능) 코드", TelegramRepresentation.AN, 3, 691, TelegramSetLocation.InternetGiro),
                new TelegramField(54, "신용카드 납부 가능 여부", TelegramRepresentation.AN, 1, 694, TelegramSetLocation.InternetGiro,
                    "Y: 가능, N: 제한(SPEC 설명)."),
                new TelegramField(55, "납세자 유형", TelegramRepresentation.AN, 2, 695, TelegramSetLocation.InternetGiro,
                    "'10' 일괄인하(Default) / '20','30' 영세사업자 추가인하 / '40' 대형사업자 인하제외(SPEC 표)."),
                new TelegramField(56, "예비 정보 FIELD", TelegramRepresentation.AN, 9, 697, TelegramSetLocation.InternetGiro),
            };
            return fields;
        }

        // ------------------------------------------------------------------
        // 다. 카드 정보 조회 전문 (800000) — SPEC 2-다(p.12), 총 길이 500
        //
        // 정보부(#14~#27) 중 #14~16만 요청 입력(kiosk가 채워야 조회가 성립)이고, #17~27은 조회
        // 결과(인터넷지로 응답 전용)다. #14~16 중에서는 #14 마스킹 카드번호(SPEC 20260930 이전엔 BIN)만 kiosk가 아니라 원캡이 채운다 —
        // 리더기로 카드를 태그해야 얻을 수 있는 값이기 때문(SPEC 표에서 #14 행은 "원캡" 열만
        // 체크되어 있다).
        // ------------------------------------------------------------------
        private static List<TelegramField> BuildCardInfo800000Fields()
        {
            var fields = new List<TelegramField>
            {
                // 공통부(#1~13, p.12 표: 인터넷지로/VAN/kiosk/원캡 4열).
                new TelegramField(1, "업무 구분", TelegramRepresentation.A, 3, 0, TelegramSetLocation.Kiosk,
                    "고정값 \"IGN\"."),
                new TelegramField(2, "요청기관 코드", TelegramRepresentation.N, 3, 3, TelegramSetLocation.Kiosk,
                    "고정값 \"095\"."),
                new TelegramField(3, "전문 종별 코드", TelegramRepresentation.N, 4, 6, TelegramSetLocation.Kiosk,
                    "요청 시 \"0200\". SPEC 표는 VAN+kiosk 열 체크(인터넷지로 열은 체크 안 됨 — 501008과 " +
                    "다른 점)."),
                new TelegramField(4, "거래 구분 코드", TelegramRepresentation.N, 6, 10, TelegramSetLocation.Kiosk,
                    "\"800000\" 고정."),
                new TelegramField(5, "상태 코드", TelegramRepresentation.N, 3, 16, TelegramSetLocation.InternetGiro,
                    "SPEC 표는 인터넷지로+VAN 열만 체크, kiosk 열은 체크되어 있지 않다(501008/902614와 다름 " +
                    "— 다만 요청 값 관점에서는 3전문 모두 \"000\"을 채워 보내므로 결과가 같다).", zeroFilled: true),
                new TelegramField(6, "송·수신 FLAG", TelegramRepresentation.AN, 1, 19, TelegramSetLocation.Kiosk,
                    "SPEC 표는 이 행에서 인터넷지로+**kiosk** 열이 체크되어 있다(VAN 열과 헷갈리기 쉬우니 " +
                    "주의). 요청 시 \"G\"(실장비 왕복 확인된 값)."),
                new TelegramField(7, "응답 코드", TelegramRepresentation.AN, 3, 20, TelegramSetLocation.InternetGiro,
                    "요청 시 SPACE. SPEC 표는 인터넷지로 열만 체크."),
                new TelegramField(8, "전송 일시", TelegramRepresentation.N, 12, 23, TelegramSetLocation.Kiosk,
                    "SPEC 표는 이 행에서도 인터넷지로+**kiosk** 열이 체크되어 있다(#5 상태 코드는 " +
                    "인터넷지로+VAN이라 #6/#8과 다르다 — 한 표 안에서도 행마다 두 번째 체크 열이 VAN/kiosk로 " +
                    "갈린다). 요청 시 YYMMDDhhmmss."),
                new TelegramField(9, "은행/센터 전문 관리 번호", TelegramRepresentation.AN, 12, 35, TelegramSetLocation.Kiosk,
                    "SPEC 표는 kiosk 열만 체크."),
                new TelegramField(10, "이용기관/센터 전문 관리 번호", TelegramRepresentation.AN, 12, 47, TelegramSetLocation.Kiosk,
                    "SPEC 표에 SET 장소 체크가 전혀 없다(공란) — 공통부 규칙(체크 없는 필드는 kiosk가 " +
                    "space로 채움)에 따라 Kiosk로 분류했다. 현재 정의된 실제 값이 없어 전송 화면에서는 편집을 " +
                    "막아 둔다.", alwaysBlank: true),
                new TelegramField(11, "이용기관 발행기관 분류코드", TelegramRepresentation.N, 2, 59, TelegramSetLocation.Kiosk,
                    "SPEC 표에 SET 장소 표시가 없다 — kiosk가 값을 정하지 않는 필드다(이용기관은 #2로 " +
                    "식별된다). 서버 요구로 \"00\"을 채워 보내며 전송 화면에서는 편집을 막아 둔다.", alwaysBlank: true, zeroFilled: true),
                new TelegramField(12, "이용기관 지로 번호", TelegramRepresentation.N, 7, 61, TelegramSetLocation.Kiosk,
                    "SPEC 표에 SET 장소 표시가 없다 — #11과 같은 이유로 \"0000000\"을 채워 보내며 " +
                    "편집을 막아 둔다.", alwaysBlank: true, zeroFilled: true),
                new TelegramField(13, "FILLER (응답 코드 구분)", TelegramRepresentation.N, 2, 68, TelegramSetLocation.Kiosk,
                    "SPEC 표에 SET 장소 체크가 전혀 없다(공란) — #10과 같은 이유로 Kiosk로 분류. FILLER라 " +
                    "정의된 값이 없어 서버 요구로 \"00\"을 채워 보내며 편집을 막아 둔다.", alwaysBlank: true, zeroFilled: true),

                // 정보부(#14~27, p.12).
                // 참고: 2026-09-30판 SPEC부터 #14가 "BIN"(AN8)에서 "마스킹 카드번호"(AN19)로 바뀌었다.
                // 그 이전 판을 보고 있다면 #15~#28 POSITION이 11씩 다르다.
                new TelegramField(14, "마스킹 카드번호", TelegramRepresentation.AN, 19, 70, TelegramSetLocation.OneCap,
                    "카드 리딩 결과에서 나오는 카드번호 중 구분자(D/=) 앞의 숫자·'*' 부분(리더기가 이미 " +
                    "9~12번째·마지막 자리를 마스킹, 앞 8자리 BIN은 마스킹 제외 — SPEC 항목설명). 원캡이 " +
                    "왼쪽 정렬 + 공백 채움으로 넣는다. SPEC 표에서 \"원캡\" 열만 체크되어 있다 — " +
                    "kiosk가 채우지 않는 유일한 요청-입력 필드(#14~16 중)."),
                new TelegramField(15, "납부세액", TelegramRepresentation.N, 15, 89, TelegramSetLocation.Kiosk),
                new TelegramField(16, "납세자 유형", TelegramRepresentation.AN, 2, 104, TelegramSetLocation.Kiosk,
                    "501008 #55와 같은 코드 체계('10'/'20'/'30'/'40')."),
                new TelegramField(17, "카드사 코드", TelegramRepresentation.AN, 2, 106, TelegramSetLocation.InternetGiro,
                    "조회 결과(응답 전용). #14 앞 8자리(BIN)에 해당하는 카드사를 인터넷지로가 응답."),
                new TelegramField(18, "카드사명", TelegramRepresentation.AHN, 30, 108, TelegramSetLocation.InternetGiro),
                new TelegramField(19, "체크카드 여부", TelegramRepresentation.AN, 1, 138, TelegramSetLocation.InternetGiro),
                new TelegramField(20, "납부가능 시간 여부", TelegramRepresentation.AN, 1, 139, TelegramSetLocation.InternetGiro),
                new TelegramField(21, "포인트 납부 가능 여부", TelegramRepresentation.AN, 1, 140, TelegramSetLocation.InternetGiro),
                new TelegramField(22, "카드 할부개월 LIST", TelegramRepresentation.AN, 60, 141, TelegramSetLocation.InternetGiro,
                    "할부개월수 2Byte 단위 코드를 연속 구성. 예: 01020304 (space padding), 총 60Byte로 최대 30개(SPEC 각주)."),
                new TelegramField(23, "포인트 할부개월 LIST", TelegramRepresentation.AN, 60, 201, TelegramSetLocation.InternetGiro,
                    "형식은 #22와 동일."),
                new TelegramField(24, "납부대행 수수료 금액", TelegramRepresentation.N, 12, 261, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(25, "합계금액", TelegramRepresentation.N, 12, 273, TelegramSetLocation.InternetGiro, zeroFilled: true),
                new TelegramField(26, "납부대행 수수료율", TelegramRepresentation.N, 4, 285, TelegramSetLocation.InternetGiro,
                    "인터넷지로 열만 체크(응답 전용, kiosk/원캡/VAN 전부 공란). " +
                    "소수점 2자리 기준(0050 = 0.5%, SPEC 항목설명).", zeroFilled: true),
                new TelegramField(27, "API 세부 응답코드", TelegramRepresentation.AN, 6, 289, TelegramSetLocation.InternetGiro),
                new TelegramField(28, "예비 정보 FIELD", TelegramRepresentation.AN, 205, 295, TelegramSetLocation.InternetGiro,
                    "SPEC 표는 인터넷지로 열이 체크되어 있다 — 응답 전용."),
            };
            return fields;
        }

        // ------------------------------------------------------------------
        // 라. 국고 신용카드 승인 요청 전문 (보안단말기 거래용, 902614) — SPEC 2-라(p.13~14), 총 길이 1500
        //
        // 납부정보부(#14~#54) 중 카드 하드웨어 관련 필드(#43/44/45/46/48/50/53)는 원캡이 채운다
        // (SPEC 표에서 "원캡" 열이 체크됨). #51(암호화된 비밀번호 정보)은 SPEC 표 자체는 kiosk
        // 열을 체크해 두었던 적이 있으나, PIN은 kiosk가 평문으로 다루지 않고 원캡이 입력받아
        // 암호화해 채운다 — 원캡(OneCap)으로 분류한다(아래 필드 주석 참고).
        // #52(선불카드/포인트 잔액, 20261203판 이름 변경)는 인터넷지로 응답 전용(승인 후 돌아오는 잔액 정보)이라 kiosk도
        // 원캡도 아니다 — "kiosk가 아닌 필드" 목록에는 들어가지만 카드 하드웨어 관련 8개 필드와는
        // 성격이 다르므로 구분해서 기록한다.
        // ------------------------------------------------------------------
        private static List<TelegramField> BuildCardApproval902614Fields()
        {
            var fields = new List<TelegramField>
            {
                // 공통부(#1~13, p.13 표: 인터넷지로/kiosk/원캡 3열, VAN 열 없음).
                new TelegramField(1, "업무 구분", TelegramRepresentation.A, 3, 0, TelegramSetLocation.Kiosk,
                    "고정값 \"IGN\"."),
                new TelegramField(2, "요청기관 코드", TelegramRepresentation.N, 3, 3, TelegramSetLocation.Kiosk,
                    "고정값 \"095\"."),
                new TelegramField(3, "전문 종별 코드", TelegramRepresentation.N, 4, 6, TelegramSetLocation.Kiosk,
                    "요청 시 \"0200\". SPEC 표는 인터넷지로+kiosk 열 체크."),
                new TelegramField(4, "거래 구분 코드", TelegramRepresentation.N, 6, 10, TelegramSetLocation.Kiosk,
                    "\"902614\" 고정."),
                new TelegramField(5, "상태 코드", TelegramRepresentation.N, 3, 16, TelegramSetLocation.Kiosk,
                    "SPEC 표는 인터넷지로+kiosk 열 체크(800000과 달리 kiosk 열도 체크되어 있다 — 직접 대조로 " +
                    "확인). **다만 kiosk가 값을 정하지 않는 필드다 — 서버 요구로 \"000\"을 채워 보낸다. " +
                    "전송 화면에서는 편집을 막아 둔다.**",
                    alwaysBlank: true, zeroFilled: true),
                new TelegramField(6, "송·수신 FLAG", TelegramRepresentation.AN, 1, 19, TelegramSetLocation.Kiosk,
                    "SPEC 표는 인터넷지로+kiosk 열 체크. 요청 시 \"G\"(실장비 왕복 확인된 값)."),
                new TelegramField(7, "응답 코드", TelegramRepresentation.AN, 3, 20, TelegramSetLocation.InternetGiro,
                    "요청 시 SPACE. SPEC 표는 인터넷지로 열만 체크."),
                new TelegramField(8, "전송 일시", TelegramRepresentation.N, 12, 23, TelegramSetLocation.Kiosk,
                    "SPEC 표는 인터넷지로+kiosk 열 체크."),
                new TelegramField(9, "은행/센터 전문 관리 번호", TelegramRepresentation.AN, 12, 35, TelegramSetLocation.Kiosk,
                    "SPEC 표는 kiosk 열만 체크. 구분코드(AN,3,\"0EC\")+\"0\"(Reserved)+일련번호(8)."),
                new TelegramField(10, "이용기관/센터 전문 관리 번호", TelegramRepresentation.AN, 12, 47, TelegramSetLocation.InternetGiro,
                    "SPEC 표는 인터넷지로 열만 체크 — 응답 전용."),
                new TelegramField(11, "이용기관 발행기관 분류코드", TelegramRepresentation.N, 2, 59, TelegramSetLocation.Kiosk,
                    "고정값 \"01\". SPEC 표는 인터넷지로+kiosk 열 체크."),
                new TelegramField(12, "이용기관 지로 번호", TelegramRepresentation.N, 7, 61, TelegramSetLocation.Kiosk,
                    "SPEC 표는 인터넷지로+kiosk 열 체크."),
                new TelegramField(13, "FILLER (응답 코드 구분)", TelegramRepresentation.N, 2, 68, TelegramSetLocation.InternetGiro,
                    "SPEC 표는 인터넷지로 열만 체크, kiosk 열은 체크되어 있지 않다(501008/800000과 다름).", zeroFilled: true),

                // 납부정보부(#14~54, p.13~14).
                new TelegramField(14, "주민(사업자,법인)등록번호", TelegramRepresentation.AN, 13, 70, TelegramSetLocation.Kiosk),
                new TelegramField(15, "전자납부번호", TelegramRepresentation.AN, 19, 83, TelegramSetLocation.Kiosk),
                new TelegramField(16, "납부 순번", TelegramRepresentation.AN, 3, 102, TelegramSetLocation.Kiosk),
                new TelegramField(17, "예비 정보 FIELD", TelegramRepresentation.AN, 8, 105, TelegramSetLocation.Kiosk,
                    "SPEC 표에 SET 장소 체크가 없다 — 미사용 예비 필드. 공통부 규칙(체크 없는 필드는 kiosk가 " +
                    "space로 채움)에 따라 Kiosk로 분류했다. FILLER류라 정의된 값이 없어 " +
                    "전송 화면에서는 편집을 막아 둔다.", alwaysBlank: true),
                new TelegramField(18, "징수 과목 코드(세목 코드)", TelegramRepresentation.N, 7, 113, TelegramSetLocation.Kiosk),
                new TelegramField(19, "징수관 계좌번호", TelegramRepresentation.AN, 6, 120, TelegramSetLocation.Kiosk),
                new TelegramField(20, "징수 기관명", TelegramRepresentation.AHN, 20, 126, TelegramSetLocation.Kiosk),
                new TelegramField(21, "징수 과목명", TelegramRepresentation.AHN, 20, 146, TelegramSetLocation.Kiosk),
                new TelegramField(22, "소계정", TelegramRepresentation.N, 1, 166, TelegramSetLocation.Kiosk),
                new TelegramField(23, "징수 결의 회계 년도", TelegramRepresentation.N, 4, 167, TelegramSetLocation.Kiosk),
                new TelegramField(24, "납부세액(본세)", TelegramRepresentation.N, 15, 171, TelegramSetLocation.Kiosk,
                    "SPEC 표는 \"납부 세액\" 열 아래 \"본세\"로 표기(구성 필드 24~26)."),
                new TelegramField(25, "납부세액(교육세)", TelegramRepresentation.N, 15, 186, TelegramSetLocation.Kiosk),
                new TelegramField(26, "납부세액(농어촌특별세)", TelegramRepresentation.N, 15, 201, TelegramSetLocation.Kiosk),
                new TelegramField(27, "납부 세액", TelegramRepresentation.N, 15, 216, TelegramSetLocation.Kiosk,
                    "이번에 납부할 금액 — 800000 요청으로 보낸 #15 그대로(분할 납부면 잔여 금액, #24~26 전체 금액과는 별개 필드)."),
                new TelegramField(28, "수수료", TelegramRepresentation.N, 15, 231, TelegramSetLocation.Kiosk),
                new TelegramField(29, "총 납부 금액", TelegramRepresentation.N, 15, 246, TelegramSetLocation.Kiosk),
                new TelegramField(30, "납기 내후 구분", TelegramRepresentation.AN, 1, 261, TelegramSetLocation.Kiosk),
                new TelegramField(31, "납기 일자", TelegramRepresentation.N, 8, 262, TelegramSetLocation.Kiosk),
                new TelegramField(32, "납부 일자", TelegramRepresentation.N, 8, 270, TelegramSetLocation.Kiosk),
                new TelegramField(33, "카드사 코드", TelegramRepresentation.N, 2, 278, TelegramSetLocation.Kiosk),
                new TelegramField(34, "할부 개월 수", TelegramRepresentation.N, 2, 280, TelegramSetLocation.Kiosk),
                new TelegramField(35, "연락 전화 번호", TelegramRepresentation.ANS, 14, 282, TelegramSetLocation.Kiosk),
                new TelegramField(36, "수취 세무서 사업자등록번호", TelegramRepresentation.AN, 13, 296, TelegramSetLocation.Kiosk,
                    "키오스크가 설치된 세무서의 사업자등록번호 10자리(SPEC 20261028판 p.18). #42 키오스크 고유번호의 " +
                    "앞 10자리와 같은 값이다(p.19)."),
                new TelegramField(37, "납부자 성명", TelegramRepresentation.AHNS, 10, 309, TelegramSetLocation.Kiosk),
                new TelegramField(38, "카드소유주 주민(사업자)등록번호", TelegramRepresentation.AN, 13, 319, TelegramSetLocation.Kiosk,
                    "SPEC 표에 SET 장소 체크가 없다 — 카드 소유주가 납부자와 다른 경우에 대비한 선택 입력으로 " +
                    "보이며, 공통부 규칙에 따라 Kiosk로 분류(체크 없으면 kiosk가 space 또는 값 채움)."),
                new TelegramField(39, "납부 이용 시스템", TelegramRepresentation.AN, 1, 332, TelegramSetLocation.Kiosk,
                    "고정값 \"O\"(SPEC 표에는 별도 설명 없음, 실장비 왕복 확인된 값)."),
                new TelegramField(40, "기 납부 이용 시스템", TelegramRepresentation.AN, 1, 333, TelegramSetLocation.InternetGiro,
                    "SPEC 표에서 \"인터넷지로\" 열만 체크됨 — 과거(기존) 납부 채널을 응답으로 알려주는 필드로 보인다."),
                new TelegramField(41, "납부 형태 구분", TelegramRepresentation.AN, 1, 334, TelegramSetLocation.Kiosk,
                    "베리어프리 조회납부는 \"Q\"(실장비 왕복 확인된 값)."),
                new TelegramField(42, "키오스크 고유번호", TelegramRepresentation.AN, 20, 335, TelegramSetLocation.Kiosk,
                    "베리어프리 키오스크 기기 관리 번호 12자리 = #36 수취 세무서 사업자등록번호(10) + 일련번호(숫자 2)" +
                    "(SPEC 20261028판 p.19). 원캡 가맹점 설정의 키오스크 고유번호와 같아야 한다(다르면 E06)."),
                new TelegramField(43, "보안단말기 인증번호", TelegramRepresentation.ANS, 32, 355, TelegramSetLocation.OneCap,
                    "리더기(보안단말기)가 만들어내는 인증번호. 원캡이 ReaderSerial.dll로 리딩해 채운다."),
                new TelegramField(44, "FALLBACK CODE", TelegramRepresentation.N, 2, 387, TelegramSetLocation.OneCap),
                new TelegramField(45, "복호화 정보", TelegramRepresentation.AN, 18, 389, TelegramSetLocation.OneCap),
                new TelegramField(46, "암호화된 카드정보", TelegramRepresentation.AN, 196, 407, TelegramSetLocation.OneCap),
                new TelegramField(47, "예비 정보 FIELD", TelegramRepresentation.AN, 6, 603, TelegramSetLocation.Kiosk,
                    "SPEC 표에 SET 장소 체크가 없다 — 미사용 예비 필드. 전송 화면에서는 편집을 막아 " +
                    "둔다.", alwaysBlank: true),
                new TelegramField(48, "거래 입력 유형 (IC 전문 전용)", TelegramRepresentation.AN, 1, 609, TelegramSetLocation.OneCap,
                    "SPEC 표에서 \"원캡\" 열만 체크되어 있다(kiosk로 잘못 읽기 쉬우니 주의). IC 카드 리딩 " +
                    "결과에 따라 원캡이 채운다."),
                new TelegramField(49, "납부카드 구분", TelegramRepresentation.AN, 1, 610, TelegramSetLocation.Kiosk,
                    "0: 개인카드(실장비 왕복 확인된 값)."),
                new TelegramField(50, "신용카드 승인 인증방식", TelegramRepresentation.AN, 1, 611, TelegramSetLocation.OneCap),
                new TelegramField(51, "암호화된 비밀번호 정보", TelegramRepresentation.ANS, 100, 612, TelegramSetLocation.OneCap,
                    "**kiosk는 이 필드를 채우지 않는다.** PIN은 kiosk가 평문으로 다루지 않고, 원캡이 자기 " +
                    "화면의 키패드로 입력받아 SEED로 암호화해 채운다(SPEC 원캡 SET). kiosk는 공백으로 보낸다."),
                new TelegramField(52, "선불카드/포인트 잔액", TelegramRepresentation.AN, 12, 712, TelegramSetLocation.InternetGiro,
                    "승인 후 응답으로 돌아오는 선불카드 잔여 잔액(현재 선불카드 거래는 서버에서 거절) — 요청 입력이 아니라 응답 전용 필드다. 카드 " +
                    "하드웨어 리딩 필드(#43~50)와는 성격이 다르다(SPEC 표에서 \"인터넷지로\" 열만 체크)."),
                new TelegramField(53, "EMV DATA", TelegramRepresentation.ANS, 604, 724, TelegramSetLocation.OneCap,
                    "SPEC 표는 \"인터넷지로\"와 \"원캡\" 두 열이 동시에 체크되어 있다 — EMV 원본 데이터는 IC 카드 " +
                    "리더기가 만들어 원캡이 채워 넣고(요청), 인터넷지로/VAN은 승인 처리를 위해 그 값을 그대로 " +
                    "중계·소비하는 것으로 해석해 OneCap을 대표값으로 선택했다(원캡이 채우는 8개 필드 중 하나)."),
                new TelegramField(54, "예비 정보 FIELD", TelegramRepresentation.AN, 172, 1328, TelegramSetLocation.Kiosk,
                    "SPEC 표에 SET 장소 체크가 없다 — 미사용 예비 필드. 전송 화면에서는 편집을 막아 " +
                    "둔다.", alwaysBlank: true),
            };
            return fields;
        }

        /// <summary>국고 상세 고지내역 조회 전문(501008). 총 길이 706바이트.</summary>
        public static readonly TelegramSchema Notice501008 =
            new TelegramSchema("501008", 706, BuildNotice501008Fields());

        /// <summary>카드 정보 조회 전문(800000). 총 길이 500바이트.</summary>
        public static readonly TelegramSchema CardInfo800000 =
            new TelegramSchema("800000", 500, BuildCardInfo800000Fields());

        /// <summary>국고 신용카드 승인 요청 전문(보안단말기 거래용, 902614). 총 길이 1500바이트.</summary>
        public static readonly TelegramSchema CardApproval902614 =
            new TelegramSchema("902614", 1500, BuildCardApproval902614Fields());

        /// <summary>거래 구분 코드 문자열로 스키마를 찾는다. 3종 외에는 예외.</summary>
        public static TelegramSchema ByTxType(string txType)
        {
            switch (txType)
            {
                case "501008": return Notice501008;
                case "800000": return CardInfo800000;
                case "902614": return CardApproval902614;
                default:
                    throw new KeyNotFoundException($"알 수 없는 거래 구분 코드: \"{txType}\". 501008/800000/902614만 지원한다.");
            }
        }

        // ------------------------------------------------------------------
        // 마. 직전 거래 조회 전문 (999999) — SPEC 2-마. POS↔원캡 구간 전용이며(VAN/인터넷지로/
        // 디지털예산으로 나가지 않는다), 응답을 받지 못한 원거래(501008/800000/902614)의 결과를
        // 원캡이 직접 보관했다가 되돌려주는 봉투 역할만 한다.
        //
        // 요청은 공통부(#1~#13)만으로 70바이트, 개별부 없음 — 조회 대상은 #9(요청기관 전문 관리
        // 번호)에 원거래 값을 그대로 재사용해 식별한다(별도 조회 키 필드가 필요 없다). 응답
        // 고정부는 공통부 70 + #14(원거래 거래구분 코드, N6) + #15(원거래 응답 전문 길이, N4) =
        // 80바이트다. 그 뒤에 이어 붙는 원거래 응답 원문(가변, 결과 있음일 때만)은 이 프로젝트의
        // TelegramSchema가 고정 길이 전제라 표현할 수 없으므로 스키마 밖에서(호출부가 직접
        // 바이트를 슬라이스해) 다룬다 — 잘라낸 뒤에는 원거래 거래구분 코드(#14 값)로
        // <see cref="ByTxType"/>을 다시 호출해 기존 3종 스키마로 그대로 파싱한다(키오스크는 기존
        // 파서를 재사용하면 된다).
        //
        // 원캡이 이 요청에서 실제로 읽는(값을 검증하는) 필드는 #4(라우팅 판별)와 #9(원거래 매칭 키)
        // 둘뿐이다.
        // 나머지 순수 업무값 필드(#1/#2/#5/#6/#8/#10/#11/#12/#13)는 요청 바이트를 그대로 응답에
        // 복사만 할 뿐 값을 해석·검증하지 않는다 — 그래서 이 필드들은 AlwaysBlank로 표시해 그리드
        // 편집을 막고 공백(0x20)으로 보낸다(70바이트 프레이밍 자체는 유지해야 하므로 자리는 있어야
        // 하지만 값의 의미는 없다). 단 #3(전문 종별 코드)은 예외다 — "요청/응답 구분"을 나타내는
        // 프로토콜 골격 필드라 값 검증 여부와 무관하게 다른 3전문처럼 요청 시 "0200"을 채운다.
        // 아래 필드 목록의 AlwaysBlank 표시는 이 구분(#3/#4/#9 제외 나머지)을 그대로 따른다.
        // ------------------------------------------------------------------

        /// <summary>
        /// #4 거래 구분 코드 — 직전 거래 조회 전용 코드 <c>999999</c>(SPEC 2-마).
        /// </summary>
        public const string StatusInquiryTransactionType = "999999";

        /// <summary>응답 개별부 1번 — 원거래 거래구분 코드(N6, POSITION 70). 결과 없으면 "000000".</summary>
        public const int StatusInquiryOriginalTypeFieldNumber = 14;

        /// <summary>응답 개별부 2번 — 원거래 응답 전문 길이(N4, POSITION 76). 결과 없으면 "0000".</summary>
        public const int StatusInquiryOriginalLengthFieldNumber = 15;

        private static List<TelegramField> BuildStatusInquiryCommonFields()
        {
            return new List<TelegramField>
            {
                new TelegramField(1, "업무 구분", TelegramRepresentation.A, 3, 0, TelegramSetLocation.Kiosk,
                    "원캡이 값을 읽지 않는다 — 공백으로 보낸다.", alwaysBlank: true),
                new TelegramField(2, "요청기관 코드", TelegramRepresentation.N, 3, 3, TelegramSetLocation.Kiosk,
                    "원캡이 값을 읽지 않는다 — 공백으로 보낸다.", alwaysBlank: true),
                new TelegramField(3, "전문 종별 코드", TelegramRepresentation.N, 4, 6, TelegramSetLocation.Kiosk,
                    "원캡이 요청 값을 검증하진 않지만 \"요청/응답 구분\"을 나타내는 프로토콜 골격 " +
                    "필드라 다른 3전문과 동일하게 요청 시 \"0200\"을 채운다. 응답 시에는 원캡이 " +
                    "\"0210\"으로 채운다."),
                new TelegramField(4, "거래 구분 코드", TelegramRepresentation.N, 6, 10, TelegramSetLocation.Kiosk,
                    $"필수 — 원캡이 이 값으로 조회 요청임을 판별한다(라우팅). \"{StatusInquiryTransactionType}\" 고정."),
                new TelegramField(5, "상태 코드", TelegramRepresentation.N, 3, 16, TelegramSetLocation.Kiosk,
                    "기존 3전문과 동일하게 요청 시 채우지 않아도 된다 — 공백으로 보낸다.", alwaysBlank: true),
                new TelegramField(6, "송·수신 FLAG", TelegramRepresentation.AN, 1, 19, TelegramSetLocation.Kiosk,
                    "원캡이 값을 읽지 않는다 — 공백으로 보낸다.", alwaysBlank: true),
                new TelegramField(7, "응답 코드", TelegramRepresentation.AN, 3, 20, TelegramSetLocation.OneCap,
                    "요청 시 SPACE. \"이 조회 요청 자체가 성공했는가\"만 나타낸다 — 직전 거래를 찾았으면 " +
                    "\"000\"(고정), 못 찾았으면 E07(불일치/기록없음). 원거래 응답의 " +
                    "#7을 그대로 전달하지 않는다(원거래 승인/거절은 이 값과 무관 — 뒤에 붙은 원거래 " +
                    "응답 원문을 파싱해서 판단한다)."),
                new TelegramField(8, "전송 일시", TelegramRepresentation.N, 12, 23, TelegramSetLocation.Kiosk,
                    "원캡이 값을 읽지 않는다 — 공백으로 보낸다.", alwaysBlank: true),
                new TelegramField(9, "요청기관 전문 관리 번호", TelegramRepresentation.AN, 12, 35, TelegramSetLocation.Kiosk,
                    "필수 — 원거래(501008/800000/902614)에 실제로 보냈던 값을 그대로 재사용한다. 원캡이 이 " +
                    "값으로 원거래를 찾는다. 새로 채번하지 않는다."),
                new TelegramField(10, "이용기관/센터 전문 관리 번호", TelegramRepresentation.AN, 12, 47, TelegramSetLocation.Kiosk,
                    "기존 3전문 요청과 동일하게 공백으로 보낸다.", alwaysBlank: true),
                new TelegramField(11, "지로 이용기관 분류코드", TelegramRepresentation.N, 2, 59, TelegramSetLocation.Kiosk,
                    "원캡이 값을 읽지 않는다 — 공백으로 보낸다.", alwaysBlank: true),
                new TelegramField(12, "지로 이용기관 지로번호", TelegramRepresentation.N, 7, 61, TelegramSetLocation.Kiosk,
                    "원캡이 값을 읽지 않는다 — 공백으로 보낸다.", alwaysBlank: true),
                new TelegramField(13, "FILLER", TelegramRepresentation.N, 2, 68, TelegramSetLocation.Kiosk,
                    "요청 시 kiosk가 space로 채운다.", alwaysBlank: true),
            };
        }

        /// <summary>직전 거래 조회 요청 전문(999999). 총 길이 70바이트, 개별부 없음.</summary>
        public static readonly TelegramSchema StatusInquiryRequest =
            new TelegramSchema(StatusInquiryTransactionType, 70, BuildStatusInquiryCommonFields());

        private static List<TelegramField> BuildStatusInquiryResponseFixedFields()
        {
            var fields = BuildStatusInquiryCommonFields();
            fields.Add(new TelegramField(StatusInquiryOriginalTypeFieldNumber, "원거래 거래구분 코드",
                TelegramRepresentation.N, 6, 70, TelegramSetLocation.OneCap,
                "결과 없음(기록 없음/#9 불일치)이면 \"000000\"."));
            fields.Add(new TelegramField(StatusInquiryOriginalLengthFieldNumber, "원거래 응답 전문 길이",
                TelegramRepresentation.N, 4, 76, TelegramSetLocation.OneCap,
                "결과 없음이면 \"0000\". 이 값만큼 이 고정부(80바이트) 뒤에 원거래 응답 원문이 그대로 이어 붙는다."));
            return fields;
        }

        /// <summary>
        /// 직전 거래 조회 응답 고정부(999999). 총 길이 80바이트 — 뒤따르는 원거래
        /// 응답 원문(가변)은 이 스키마 밖에서(호출부가 직접 바이트를 슬라이스해) 다룬다.
        /// </summary>
        public static readonly TelegramSchema StatusInquiryResponseFixedPart =
            new TelegramSchema(StatusInquiryTransactionType, 80, BuildStatusInquiryResponseFixedFields());

        // ------------------------------------------------------------------
        // 바. 리더기 상태 확인 전문 (999998) — SPEC 반영 초안(PRD §19.8). POS↔원캡 구간 전용이며
        // KFTCVAN·인터넷지로로 나가지 않는다. 원캡이 리더기 1·2에 상태체크를 보내 결과를 한 응답에 담는다.
        //
        // 요청은 공통부(#1~#13)만으로 70바이트, 개별부 없음. 원캡이 실제로 읽는 값은 #4(라우팅) 하나뿐이다.
        // #9는 999999와 달리 채우지 않는다(찾을 원거래가 없다). SPEC 20261203 표(2장 바, p.23)의 SET 장소: #0 kiosk, #3 kiosk·원캡,
        // #4 kiosk, #7 원캡, #14~#19 원캡, 나머지는 체크 없음(→ kiosk가 space로 채움, SPEC p.5). 체크 없는 필드는
        // 이 시뮬레이터의 분류 규칙(TelegramSetLocation 문서)대로 Kiosk + AlwaysBlank(공백 고정)로 둔다 — N 필드도
        // 0이 아니라 space다(PRD §19.3 "그 외 space").
        //
        // 응답은 #7과 관계없이 항상 128바이트(공통부 70 + 리더기마다 상태 코드 AN3 · 인증 식별 번호 AN16 ·
        // 모듈 ID AN10). 유일한 예외는 원캡 파싱 단계 오류(E40~E43 — 전문 종류를 확정하기 전이라 128 보장 밖).
        // 연쇄 대상이 아니다(TelegramChainMap에 없음).
        // ------------------------------------------------------------------

        /// <summary>#4 거래 구분 코드 — 리더기 상태 확인 전용 코드 <c>999998</c>(PRD §19.2-7).</summary>
        public const string ReaderStatusTransactionType = "999998";

        /// <summary>응답 정보부 — 리더기1 상태 코드(AN3, POSITION 70).</summary>
        public const int ReaderStatusReader1CodeFieldNumber = 14;
        /// <summary>응답 정보부 — 리더기1 리더기 인증 식별 번호(AN16, POSITION 73).</summary>
        public const int ReaderStatusReader1AuthIdFieldNumber = 15;
        /// <summary>응답 정보부 — 리더기1 모듈 ID(AN10, POSITION 89).</summary>
        public const int ReaderStatusReader1ModuleIdFieldNumber = 16;
        /// <summary>응답 정보부 — 리더기2 상태 코드(AN3, POSITION 99).</summary>
        public const int ReaderStatusReader2CodeFieldNumber = 17;
        /// <summary>응답 정보부 — 리더기2 리더기 인증 식별 번호(AN16, POSITION 102).</summary>
        public const int ReaderStatusReader2AuthIdFieldNumber = 18;
        /// <summary>응답 정보부 — 리더기2 모듈 ID(AN10, POSITION 118).</summary>
        public const int ReaderStatusReader2ModuleIdFieldNumber = 19;

        /// <summary>999998 요청 본문 길이(공통부만).</summary>
        public const int ReaderStatusRequestLength = 70;

        /// <summary>999998 응답 본문 길이 — #7과 관계없이 항상 이 길이(PRD §19.4).</summary>
        public const int ReaderStatusResponseLength = 128;

        private const string ReaderStatusUncheckedNote =
            "SPEC 표(20261203판 2장 바)에 SET 장소 체크가 없다 — kiosk가 space로 채운다(SPEC p.5 \"O 체크 없는 필드는 " +
            "space\"). 원캡은 읽지 않고 응답에 그대로 돌려준다.";

        private static List<TelegramField> BuildReaderStatusCommonFields()
        {
            return new List<TelegramField>
            {
                new TelegramField(1, "업무 구분", TelegramRepresentation.A, 3, 0, TelegramSetLocation.Kiosk,
                    ReaderStatusUncheckedNote, alwaysBlank: true),
                new TelegramField(2, "요청기관 코드", TelegramRepresentation.N, 3, 3, TelegramSetLocation.Kiosk,
                    ReaderStatusUncheckedNote, alwaysBlank: true),
                new TelegramField(3, "전문 종별 코드", TelegramRepresentation.N, 4, 6, TelegramSetLocation.Kiosk,
                    "SPEC 표: kiosk·원캡 둘 다 체크 — 요청 시 kiosk가 \"0200\", 응답 시 원캡이 \"0210\"으로 채운다."),
                new TelegramField(4, "거래 구분 코드", TelegramRepresentation.N, 6, 10, TelegramSetLocation.Kiosk,
                    $"필수 — SPEC 표: kiosk 체크. \"{ReaderStatusTransactionType}\"을 SET한다. 원캡이 실제로 읽는 유일한 값(라우팅)."),
                new TelegramField(5, "상태 코드", TelegramRepresentation.N, 3, 16, TelegramSetLocation.Kiosk,
                    ReaderStatusUncheckedNote, alwaysBlank: true),
                new TelegramField(6, "송·수신 FLAG", TelegramRepresentation.AN, 1, 19, TelegramSetLocation.Kiosk,
                    ReaderStatusUncheckedNote, alwaysBlank: true),
                new TelegramField(7, "응답 코드", TelegramRepresentation.AN, 3, 20, TelegramSetLocation.OneCap,
                    "SPEC 표: 원캡 체크. 요청 시 space. 설정된 리더기 중 1대 이상 응답 → \"000\"(응답 내용이 실패여도), " +
                    "모두 무응답 → 리더기1 상태 코드(리더기1 미사용이면 리더기2), 상태 확인 불가 → E03/E04/E99(정보부 전부 space)."),
                new TelegramField(8, "전송 일시", TelegramRepresentation.N, 12, 23, TelegramSetLocation.Kiosk,
                    ReaderStatusUncheckedNote, alwaysBlank: true),
                new TelegramField(9, "은행/센터 전문 관리 번호", TelegramRepresentation.AN, 12, 35, TelegramSetLocation.Kiosk,
                    "채우지 않음 — 원캡이 사용하지 않음(PRD §19.3). 값이 있어도 원캡은 사용하지 않고 응답에 그대로 " +
                    "돌려준다. 999999와 달리 찾을 원거래가 없다.", alwaysBlank: true),
                new TelegramField(10, "이용기관/센터 전문 관리 번호", TelegramRepresentation.AN, 12, 47, TelegramSetLocation.Kiosk,
                    ReaderStatusUncheckedNote, alwaysBlank: true),
                new TelegramField(11, "이용기관 발행기관 분류코드", TelegramRepresentation.N, 2, 59, TelegramSetLocation.Kiosk,
                    ReaderStatusUncheckedNote, alwaysBlank: true),
                new TelegramField(12, "이용기관 지로 번호", TelegramRepresentation.N, 7, 61, TelegramSetLocation.Kiosk,
                    ReaderStatusUncheckedNote, alwaysBlank: true),
                new TelegramField(13, "FILLER (응답 코드 구분)", TelegramRepresentation.N, 2, 68, TelegramSetLocation.Kiosk,
                    ReaderStatusUncheckedNote, alwaysBlank: true),
            };
        }

        /// <summary>리더기 상태 확인 요청 전문(999998). 총 길이 70바이트, 개별부 없음.</summary>
        public static readonly TelegramSchema ReaderStatusRequest =
            new TelegramSchema(ReaderStatusTransactionType, ReaderStatusRequestLength, BuildReaderStatusCommonFields());

        private static List<TelegramField> BuildReaderStatusResponseFields()
        {
            const string codeNote =
                "SPEC 표: 원캡 체크. R00(정상)·R08(IC 카드 삽입되어 있음)은 정상, 그 외 R 코드는 실패(SPEC 3장 2) " +
                "리더기 관련 오류), space 3자리는 미사용(리더기 설정의 포트가 미사용).";
            const string authIdNote =
                "SPEC 표: 원캡 체크. 리더기가 응답한 경우(상태 코드 R00~R23) 리더기 응답 값 그대로" +
                "(H/W 모델명 12 + F/W 버전 4). 그 외에는 space.";
            const string moduleIdNote =
                "SPEC 표: 원캡 체크. 리더기가 응답한 경우(상태 코드 R00~R23) 리더기 응답 값 그대로. 그 외에는 space.";

            var fields = BuildReaderStatusCommonFields();
            fields.Add(new TelegramField(ReaderStatusReader1CodeFieldNumber, "리더기1 상태 코드",
                TelegramRepresentation.AN, 3, 70, TelegramSetLocation.OneCap, codeNote));
            fields.Add(new TelegramField(ReaderStatusReader1AuthIdFieldNumber, "리더기1 리더기 인증 식별 번호",
                TelegramRepresentation.AN, 16, 73, TelegramSetLocation.OneCap, authIdNote));
            fields.Add(new TelegramField(ReaderStatusReader1ModuleIdFieldNumber, "리더기1 모듈 ID",
                TelegramRepresentation.AN, 10, 89, TelegramSetLocation.OneCap, moduleIdNote));
            fields.Add(new TelegramField(ReaderStatusReader2CodeFieldNumber, "리더기2 상태 코드",
                TelegramRepresentation.AN, 3, 99, TelegramSetLocation.OneCap, codeNote));
            fields.Add(new TelegramField(ReaderStatusReader2AuthIdFieldNumber, "리더기2 리더기 인증 식별 번호",
                TelegramRepresentation.AN, 16, 102, TelegramSetLocation.OneCap, authIdNote));
            fields.Add(new TelegramField(ReaderStatusReader2ModuleIdFieldNumber, "리더기2 모듈 ID",
                TelegramRepresentation.AN, 10, 118, TelegramSetLocation.OneCap, moduleIdNote));
            return fields;
        }

        /// <summary>리더기 상태 확인 응답 전문(999998). 총 길이 128바이트(#7과 관계없이 고정).</summary>
        public static readonly TelegramSchema ReaderStatusResponse =
            new TelegramSchema(ReaderStatusTransactionType, ReaderStatusResponseLength, BuildReaderStatusResponseFields());
    }
}
