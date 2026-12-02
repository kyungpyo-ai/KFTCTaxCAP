using System;
using KFTCTaxCAP.Protocol.Pos.Schemas;
using KFTCTaxCAP.Security;

namespace KFTCTaxCAP.Protocol.Pos;

/// <summary>
/// 리더기 상태 확인 응답 <c>999998</c>(PRD.md §19.4/§19.5, Phase 53 P53-1) — <b>모든 경로에서 128바이트</b>
/// (<see cref="ReaderStatusInquirySchema.ResponseSchema"/>). 공통부는 요청받은 70바이트를 그대로 돌려주되 <c>#3</c>을
/// <c>0210</c>으로, <c>#7</c>을 결과 코드로 채운다(999999 <see cref="PosInquiryResponseTelegram.Build"/>와 같은 규칙 —
/// §19.4 "999999 §3.4.5와 같은 규칙"). 정보부는 리더기마다 상태 코드·인증 식별 번호·모듈 ID다.
///
/// 두 생성 경로:
/// <list type="bullet">
/// <item><see cref="Build"/> — 상태 확인을 실제로 수행한 경우(<c>#7</c> = <c>000</c> 또는 <c>R24</c>~<c>R33</c>).</item>
/// <item><see cref="BuildFailure"/> — 상태 확인을 수행하지 못한 경우(<c>E03</c>/<c>E04</c>/<c>E99</c>). 정보부 전부 space.</item>
/// </list>
///
/// 정보부에 <c>0x00</c>을 넣지 않는다(§19.4 빈 칸 규칙). 빈 값은 <see cref="PosField.Pad"/>가 space로 채우고, 리더기 원문에
/// 섞여 올 수 있는 <c>0x00</c>은 space로 바꿔 쓴다(<see cref="NulToSpace"/>).
/// </summary>
public sealed class ReaderStatusInquiryResponseTelegram : IPosOutboundResponse
{
    private const string ResponseTransactionTypeSuffix = "0210";
    private const int TransactionTypeSuffixFieldNumber = 3;
    private const int ResultCodeFieldNumber = 7;

    private ReaderStatusInquiryResponseTelegram(PosTelegram telegram)
    {
        Telegram = telegram;
    }

    /// <summary>128바이트 응답 본문.</summary>
    internal PosTelegram Telegram { get; }

    /// <summary>
    /// 상태 확인 결과로 응답을 조립한다.
    /// </summary>
    /// <param name="request">이 999998 요청(70바이트) — 공통부를 그대로 echo하는 원본.</param>
    /// <param name="resultCode"><c>#7</c>(§19.5) — 처리 클래스가 정한 <c>000</c> 또는 대표 실패 코드.</param>
    /// <param name="reader1">리더기1 슬롯(<c>#14</c>~<c>#16</c>). 미사용이면 <see cref="ReaderStatusSlot.Unused"/>.</param>
    /// <param name="reader2">리더기2 슬롯(<c>#17</c>~<c>#19</c>). 미사용이면 <see cref="ReaderStatusSlot.Unused"/>.</param>
    internal static ReaderStatusInquiryResponseTelegram Build(
        PosRequestTelegram request, string resultCode, ReaderStatusSlot reader1, ReaderStatusSlot reader2)
    {
        PosTelegram telegram = CreateFromRequest(request, resultCode);
        WriteSlot(telegram, reader1,
            ReaderStatusInquirySchema.Reader1StatusCodeFieldNumber,
            ReaderStatusInquirySchema.Reader1AuthIdFieldNumber,
            ReaderStatusInquirySchema.Reader1ModuleIdFieldNumber);
        WriteSlot(telegram, reader2,
            ReaderStatusInquirySchema.Reader2StatusCodeFieldNumber,
            ReaderStatusInquirySchema.Reader2AuthIdFieldNumber,
            ReaderStatusInquirySchema.Reader2ModuleIdFieldNumber);
        return new ReaderStatusInquiryResponseTelegram(telegram);
    }

    /// <summary>
    /// 상태 확인을 수행하지 못한 응답(<c>E03</c> 설정 화면 사용 중 / <c>E04</c> 리더기 미설정 / <c>E99</c> 내부 오류) —
    /// 정보부 전부 space, 길이 128(§19.5). 999999의 <c>E03</c>/<c>E99</c> 70바이트 응답(<see cref="PosResponseTelegram.Failure(PosRequestTelegram, string)"/>)과
    /// 다르다(§19.2-10 — 999999는 바꾸지 않는다).
    /// </summary>
    internal static ReaderStatusInquiryResponseTelegram BuildFailure(PosRequestTelegram request, string resultCode) =>
        new(CreateFromRequest(request, resultCode));

    private static PosTelegram CreateFromRequest(PosRequestTelegram request, string resultCode)
    {
        PosTelegramSchema schema = ReaderStatusInquirySchema.ResponseSchema;
        byte[] requestBody = request.Telegram.ToBody();
        try
        {
            // 128바이트를 space로 채우고 요청 70바이트(공통부)를 앞에 그대로 복사한다 — 공통부 값을 필드별로 다시 읽고
            // 옮겨 적지 않는다(§3.4.5/§4.10 relay 원칙, PosInquiryResponseTelegram.Build와 같은 방식).
            byte[] body = new byte[schema.TotalLength];
            for (int i = 0; i < body.Length; i++)
                body[i] = (byte)' ';

            Buffer.BlockCopy(requestBody, 0, body, 0, Math.Min(requestBody.Length, ReaderStatusInquirySchema.RequestTotalLength));

            // FromBytes는 배열을 복제하지 않고 소유한다 — body가 이 telegram의 원본이다.
            var telegram = PosTelegram.FromBytes(schema, body);
            telegram.Write(TransactionTypeSuffixFieldNumber, ResponseTransactionTypeSuffix);
            telegram.Write(ResultCodeFieldNumber, resultCode);
            return telegram;
        }
        finally
        {
            SecureClear.Clear(requestBody);
        }
    }

    private static void WriteSlot(PosTelegram telegram, ReaderStatusSlot slot, int statusField, int authIdField, int moduleIdField)
    {
        telegram.Write(statusField, NulToSpace(slot.StatusCode));
        telegram.Write(authIdField, NulToSpace(slot.ReaderAuthId));
        telegram.Write(moduleIdField, NulToSpace(slot.ModuleId));
    }

    /// <summary>리더기 원문(ASCII 디코딩 결과)에 <c>0x00</c>이 섞여 와도 응답 정보부에는 space로 나가게 한다(§19.4 "<c>0x00</c>은
    /// 쓰지 않는다"). 그 밖의 문자는 그대로 둔다(원문 그대로 SET, §19.4).</summary>
    private static string NulToSpace(string value) =>
        value.IndexOf('\0') < 0 ? value : value.Replace('\0', ' ');

    public string Read(int fieldNumber) => Telegram.Read(fieldNumber);

    /// <summary>정보부에 카드·PIN 정보가 없어(§19.6) 민감 사본이 아닌 일반 사본을 준다. 호출부(<c>PosSocketServer</c>)가 지운다.</summary>
    public byte[] BodyForLog() => Telegram.ToBody();

    /// <summary>999998. <c>TelegramLogRedactor</c>는 레지스트리의 요청 스키마(70)와 길이가 달라 원문 그대로 남긴다(999999 응답과 같은 처지 —
    /// 정보부에 카드·PIN 정보가 없다, §19.6).</summary>
    public string RedactionTransactionTypeCode => Telegram.Schema.TransactionTypeCode;

    public byte[] ToFrame()
    {
        byte[] bodyBytes = Telegram.ToBody();
        try
        {
            return PosMessageFramer.BuildFrame(bodyBytes);
        }
        finally
        {
            SecureClear.Clear(bodyBytes);
        }
    }

    public void ClearBody() => Telegram.ClearBody();
}
