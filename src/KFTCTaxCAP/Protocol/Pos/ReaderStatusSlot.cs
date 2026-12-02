namespace KFTCTaxCAP.Protocol.Pos;

/// <summary>
/// 999998 응답 정보부의 리더기 한 대분(PRD.md §19.4, Phase 53 P53-1) — 상태 코드(AN3) · 리더기 인증 식별 번호(AN16) ·
/// 모듈 ID(AN10) 세 문자열. <c>Protocol</c> 계층이라 리더기 결과 타입(<c>StatusCommandOutcome</c>)을 모른다 — 처리 클래스
/// (<c>Services/Payment/ReaderStatusInquiryHandler</c>)가 매핑을 끝낸 문자열만 받는다. 빈 문자열은 응답에서 space로 채워진다.
/// </summary>
internal sealed class ReaderStatusSlot
{
    /// <summary>미사용 리더기(포트 <c>미사용</c>) — 세 필드 전부 빈 값(응답에서 space).</summary>
    internal static readonly ReaderStatusSlot Unused = new(string.Empty, string.Empty, string.Empty);

    internal ReaderStatusSlot(string statusCode, string readerAuthId, string moduleId)
    {
        StatusCode = statusCode ?? string.Empty;
        ReaderAuthId = readerAuthId ?? string.Empty;
        ModuleId = moduleId ?? string.Empty;
    }

    /// <summary>상태 코드(<c>R00</c>~<c>R33</c>, 미사용이면 빈 값).</summary>
    internal string StatusCode { get; }

    /// <summary>리더기 인증 식별 번호(0x71 원문, 리더기가 응답하지 않았거나 미사용이면 빈 값). 로그에 넣지 않는다.</summary>
    internal string ReaderAuthId { get; }

    /// <summary>모듈 ID(0x71 원문, 리더기가 응답하지 않았거나 미사용이면 빈 값). 로그에 넣지 않는다.</summary>
    internal string ModuleId { get; }
}
