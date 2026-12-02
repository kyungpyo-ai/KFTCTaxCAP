using System.Collections.Generic;
using System.Linq;

namespace KFTCTaxCAP.Protocol.Pos.Schemas;

/// <summary>
/// 리더기 상태 확인 전문 <c>999998</c>(PRD.md §19, Phase 53 P53-1) — POS가 리더기 설정 화면의 "상태체크"
/// (Reader <c>0x61</c> → <c>0x71</c>, §6.2)를 소켓으로 요청하는 POS-원캡 구간 전용 전문. 999999(§3.4,
/// <see cref="TransactionStatusInquirySchema"/>)처럼 KFTCVAN·인터넷지로로는 나가지 않는다.
///
/// <b>요청</b>: 공통부(#1~#13)만으로 <b>70바이트</b>, 개별부 없음(§19.3). 원캡이 실제로 읽는 값은 <c>#4</c>(라우팅)
/// 하나뿐이고 <c>#9</c>도 읽지 않는다(§19.2-8 — 찾을 원거래가 없다).
///
/// <b>응답</b>: 공통부 70바이트 + 정보부(리더기마다 상태 코드 AN3 · 인증 식별 번호 AN16 · 모듈 ID AN10) × 2 =
/// <b>항상 128바이트</b>(§19.4 — <c>#7</c>이 실패여도 같다). 999999와 달리 고정 길이라 <see cref="PosTelegramSchema"/>로
/// 그대로 표현된다. 응답 스키마는 레지스트리에 등록하지 않는다(레지스트리는 거래구분 코드당 요청 스키마 하나 —
/// 999999와 같은 처리) — 그래서 <see cref="PosSchemaRegistry.ValidateAtStartup"/>이 <see cref="ResponseSchema"/>에
/// 직접 접근해 기동 시점에 검증한다.
///
/// 공통부 필드 이름은 SPEC 반영 초안(§19.8)이 800000·902614와 같은 표기를 쓰므로 그 변형을 재사용한다.
/// </summary>
internal static class ReaderStatusInquirySchema
{
    /// <summary>SPEC <c>#4</c> 거래구분 코드(§19.2-7). <b>이 리터럴은 이 상수 한 곳에만 둔다</b>(P53 공통 규칙).</summary>
    internal const string FixedTransactionType = "999998";

    /// <summary>응답 정보부 <c>#14</c> 리더기1 상태 코드(AN3, POSITION 70).</summary>
    internal const int Reader1StatusCodeFieldNumber = 14;

    /// <summary>응답 정보부 <c>#15</c> 리더기1 리더기 인증 식별 번호(AN16, POSITION 73).</summary>
    internal const int Reader1AuthIdFieldNumber = 15;

    /// <summary>응답 정보부 <c>#16</c> 리더기1 모듈 ID(AN10, POSITION 89).</summary>
    internal const int Reader1ModuleIdFieldNumber = 16;

    /// <summary>응답 정보부 <c>#17</c> 리더기2 상태 코드(AN3, POSITION 99).</summary>
    internal const int Reader2StatusCodeFieldNumber = 17;

    /// <summary>응답 정보부 <c>#18</c> 리더기2 리더기 인증 식별 번호(AN16, POSITION 102).</summary>
    internal const int Reader2AuthIdFieldNumber = 18;

    /// <summary>응답 정보부 <c>#19</c> 리더기2 모듈 ID(AN10, POSITION 118).</summary>
    internal const int Reader2ModuleIdFieldNumber = 19;

    /// <summary>요청 본문 길이(공통부만, §19.3).</summary>
    internal const int RequestTotalLength = 70;

    /// <summary>응답 본문 길이(§19.4 — 70 + (3 + 16 + 10) × 2).</summary>
    internal const int ResponseTotalLength = 128;

    /// <summary>
    /// 공통부 SET 장소(§19.8 표). <c>#3</c>만 kiosk|원캡(요청 0200 / 응답 0210), <c>#7</c>만 원캡, 나머지는 kiosk가 채운
    /// 값을 원캡이 echo한다(<see cref="TransactionStatusInquirySchema"/>와 같은 배정).
    ///
    /// <b>선언 순서 주의</b>: 아래 <see cref="ResponseSchema"/>의 정적 초기화 식이 이 필드를 참조하므로 반드시 그보다
    /// <b>먼저</b> 선언한다 — C# 정적 필드 초기화는 선언 순서대로라, 순서가 바뀌면 <see cref="ResponseSchema"/> 초기화
    /// 시점에 이 배열이 <c>null</c>이라 <c>TypeInitializationException</c>이 난다(999999 스키마의 P26-3 결함 전례).
    /// </summary>
    private static readonly PosFieldOwner[] HeaderOwners =
    {
        PosFieldOwner.None, // 0 (미사용, 프레이머 담당)
        PosFieldOwner.Kiosk, // 1 업무 구분
        PosFieldOwner.Kiosk, // 2 요청기관 코드
        PosFieldOwner.Kiosk | PosFieldOwner.OneCap, // 3 전문 종별 코드(요청 0200 / 응답 0210)
        PosFieldOwner.Kiosk, // 4 거래 구분 코드(999998)
        PosFieldOwner.Kiosk, // 5 상태 코드
        PosFieldOwner.Kiosk, // 6 송·수신 FLAG
        PosFieldOwner.OneCap, // 7 응답 코드
        PosFieldOwner.Kiosk, // 8 전송 일시
        PosFieldOwner.Kiosk, // 9 은행/센터 전문 관리 번호(채우지 않음 — 원캡은 읽지 않고 echo만, §19.2-8)
        PosFieldOwner.Kiosk, // 10 이용기관/센터 전문 관리 번호
        PosFieldOwner.Kiosk, // 11 이용기관 발행기관 분류코드
        PosFieldOwner.Kiosk, // 12 이용기관 지로 번호
        PosFieldOwner.Kiosk, // 13 FILLER(응답 코드 구분)
    };

    /// <summary>
    /// 응답 스키마(128바이트). 정적 필드로 한 번만 만들어 공유한다 — <see cref="PosTelegramSchema"/> 생성자의 자체
    /// 검증(POSITION 연속·총 길이 일치)은 이 필드의 최초 접근 시점에 일어나므로 <see cref="PosSchemaRegistry.ValidateAtStartup"/>이
    /// 기동 시 건드린다.
    /// </summary>
    internal static readonly PosTelegramSchema ResponseSchema = CreateResponse();

    /// <summary>요청 스키마(70바이트, 개별부 없음) — §19.3. <see cref="PosSchemaRegistry"/>에 등록된다.</summary>
    internal static PosTelegramSchema CreateRequest()
    {
        IEnumerable<PosField> header = PosCommonHeader.Create(CommonHeaderNameVariant.Shared800000And902614, HeaderOwners);
        return new PosTelegramSchema(FixedTransactionType, header.ToList(), totalLength: RequestTotalLength);
    }

    private static PosTelegramSchema CreateResponse()
    {
        IEnumerable<PosField> header = PosCommonHeader.Create(CommonHeaderNameVariant.Shared800000And902614, HeaderOwners);

        var individual = new List<PosField>
        {
            new(Reader1StatusCodeFieldNumber, "리더기1 상태 코드", PosFieldType.AN, 3, 70, PosFieldOwner.OneCap),
            new(Reader1AuthIdFieldNumber, "리더기1 리더기 인증 식별 번호", PosFieldType.AN, 16, 73, PosFieldOwner.OneCap),
            new(Reader1ModuleIdFieldNumber, "리더기1 모듈 ID", PosFieldType.AN, 10, 89, PosFieldOwner.OneCap),
            new(Reader2StatusCodeFieldNumber, "리더기2 상태 코드", PosFieldType.AN, 3, 99, PosFieldOwner.OneCap),
            new(Reader2AuthIdFieldNumber, "리더기2 리더기 인증 식별 번호", PosFieldType.AN, 16, 102, PosFieldOwner.OneCap),
            new(Reader2ModuleIdFieldNumber, "리더기2 모듈 ID", PosFieldType.AN, 10, 118, PosFieldOwner.OneCap),
        };

        return new PosTelegramSchema(FixedTransactionType, header.Concat(individual).ToList(), totalLength: ResponseTotalLength);
    }
}
