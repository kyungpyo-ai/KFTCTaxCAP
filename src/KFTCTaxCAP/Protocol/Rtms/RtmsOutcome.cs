namespace KFTCTaxCAP.Protocol.Rtms;

/// <summary>
/// RTMS API 호출 결과 종류(docs/app_update/PRD.md §3.1·§3.1.1·§7).
/// </summary>
internal enum RtmsOutcomeKind
{
    /// <summary>본문 <c>respCode</c> = <c>000</c>이고 필요한 필드가 모두 있음.</summary>
    Success,

    /// <summary>본문 <c>respCode</c>가 있고 <c>000</c>이 아님 — 종류와 상관없이 재시도 없이 종료(§3.1.1).</summary>
    Rejected,

    /// <summary>응답 형식 오류 — <c>respCode</c>를 찾지 못함(text/HTML·빈 본문·잘린 multipart), 4자리가 아닌 버전 코드,
    /// 필수 필드 누락(§7).</summary>
    Malformed,

    /// <summary>연결 실패·연결 끊김 등 응답을 끝까지 받지 못함(Services 계층이 만든다).</summary>
    NetworkError,

    /// <summary>시간 제한 초과(Services 계층이 만든다).</summary>
    Timeout,
}

/// <summary>
/// RTMS API 호출 결과 한 건. 판정은 <see cref="Kind"/>로만 하고, <see cref="HttpStatus"/>·<see cref="ContentType"/>은
/// 로그에 남기기 위해 담기만 한다(PRD §3.1 — HTTP 상태는 판정에 쓰지 않는다).
/// </summary>
internal sealed class RtmsOutcome
{
    /// <summary>응답코드 정상값(PRD §3.1).</summary>
    internal const string SuccessCode = "000";

    /// <summary>형식 오류 시 로그·화면에 남기는 본문 앞부분 최대 글자 수(PRD §3.1.1-3).</summary>
    internal const int BodyPreviewMaxChars = 200;

    /// <summary>형식 오류 요약·네트워크 오류 설명 상한(여러 값을 엮은 문장이라 단일 값보다 넉넉히).</summary>
    internal const int DetailMaxChars = 400;

    private RtmsOutcome(
        RtmsOutcomeKind kind, string? respCode, string? respMessage, string? detail, string? bodyPreview,
        int? httpStatus, string? contentType, string? bodyPreviewNote = null)
    {
        // CP1 M-1·L-2 — 서버 유래 문자열은 만드는 시점에 정리한다(토큰 가리기, 제어 문자 공백, 길이 상한). 결과 객체에 원문이
        // 남지 않으므로 Phase 48 화면·이후 로그 경로가 어디서 꺼내 써도 안전하다.
        Kind = kind;
        RespCode = RtmsLogText.Sanitize(respCode, 20);
        RespMessage = RtmsLogText.Sanitize(respMessage);
        Detail = RtmsLogText.Sanitize(detail, DetailMaxChars);
        BodyPreview = RtmsLogText.Sanitize(bodyPreview, BodyPreviewMaxChars);
        BodyPreviewNote = bodyPreviewNote;
        HttpStatus = httpStatus;
        ContentType = RtmsLogText.Sanitize(contentType);
    }

    internal RtmsOutcomeKind Kind { get; }

    /// <summary>본문의 <c>respCode</c>(앞뒤 공백 제거, 정리됨). 찾지 못했으면 null. Malformed라도 찾았으면 담는다(로그용).</summary>
    internal string? RespCode { get; }

    /// <summary>본문의 <c>respMessage</c> — <see cref="RtmsLogText.Sanitize"/>를 거친 값(토큰 가림, 한 줄, 200자 상한). 없으면 null.</summary>
    internal string? RespMessage { get; }

    /// <summary>형식 오류 요약(Malformed) 또는 네트워크 오류·시간 초과 설명. Success는 null, Rejected는 깨진 JSON에서 읽은 경우(PRD §3.1.1 2-1)만
    /// "깨진 JSON에서 respCode 읽음(…)", 그 밖은 null.</summary>
    internal string? Detail { get; }

    /// <summary>
    /// 본문 앞부분(최대 <see cref="BodyPreviewMaxChars"/>자, 토큰 가림) — 텍스트로 해석 가능한 경우만. Malformed와 JSON Rejected에서 채운다
    /// (Success는 채우지 않는다 — ① 성공 본문에는 토큰이 있다).
    /// </summary>
    internal string? BodyPreview { get; }

    /// <summary>
    /// <see cref="BodyPreview"/>가 없는 이유(로그 표기용, 앱이 정한 고정 문구) — 예: 본문 없음, 텍스트 아님, 파트 요약으로 대체, 받지 않음.
    /// </summary>
    internal string? BodyPreviewNote { get; }

    /// <summary>HTTP 상태 코드(참고용). 응답 헤더를 받기 전 실패면 null.</summary>
    internal int? HttpStatus { get; }

    /// <summary>응답 <c>Content-Type</c> 원문(참고용).</summary>
    internal string? ContentType { get; }

    internal bool IsSuccess => Kind == RtmsOutcomeKind.Success;

    /// <summary>
    /// 서버가 해석 가능한 응답(<c>respCode</c>)을 돌려줬는지 — Success 또는 Rejected. Phase 47 ④ 완료 보고의 재전송 판단에
    /// 쓴다(PRD §4.2 "응답을 받지 못했을 때만" 재전송).
    /// </summary>
    internal bool ServerAnswered => Kind == RtmsOutcomeKind.Success || Kind == RtmsOutcomeKind.Rejected;

    internal static RtmsOutcome Success(string respCode, string? respMessage, int? httpStatus, string? contentType) =>
        new(RtmsOutcomeKind.Success, respCode, respMessage, null, null, httpStatus, contentType);

    /// <param name="bodyPreview">거절 응답의 본문 앞부분(JSON 응답일 때 — PRD §3.1.1 "모든 경우에 본문 앞부분", 2026-11-02 사용자 결정).
    /// 토큰 가림·한 줄·200자 정리는 생성자가 한다.</param>
    /// <param name="bodyPreviewNote"><paramref name="bodyPreview"/>가 없는 이유(예: multipart → 파트 요약으로 대체).</param>
    /// <param name="detail">보통 null. PRD §3.1.1 2-1(깨진 JSON에서 거절 코드를 읽음, Phase 50 계약 C19)일 때만 그 경로를 밝히는 문장
    /// (<see cref="RtmsResponseClassifier.BrokenJsonDetailPrefix"/>로 시작).</param>
    internal static RtmsOutcome Rejected(
        string respCode, string? respMessage, int? httpStatus, string? contentType,
        string? bodyPreview = null, string? bodyPreviewNote = null, string? detail = null) =>
        new(RtmsOutcomeKind.Rejected, respCode, respMessage, detail, bodyPreview, httpStatus, contentType, bodyPreviewNote);

    /// <param name="bodyPreviewNote"><paramref name="bodyPreview"/>가 null일 때 그 이유(고정 문구).</param>
    internal static RtmsOutcome Malformed(
        string detail, string? bodyPreview, int? httpStatus, string? contentType,
        string? respCode = null, string? respMessage = null, string? bodyPreviewNote = null) =>
        new(RtmsOutcomeKind.Malformed, respCode, respMessage, detail, bodyPreview, httpStatus, contentType, bodyPreviewNote);

    internal static RtmsOutcome NetworkError(string detail, int? httpStatus = null, string? contentType = null) =>
        new(RtmsOutcomeKind.NetworkError, null, null, detail, null, httpStatus, contentType);

    internal static RtmsOutcome Timeout(string detail, int? httpStatus = null, string? contentType = null) =>
        new(RtmsOutcomeKind.Timeout, null, null, detail, null, httpStatus, contentType);

    public override string ToString() =>
        $"{Kind} respCode={RespCode ?? "-"} respMessage={RespMessage ?? "-"} HTTP={HttpStatus?.ToString() ?? "-"} " +
        $"Content-Type={ContentType ?? "-"}{(Detail is null ? string.Empty : $" 상세={Detail}")}";
}

/// <summary>
/// 결과 + 모델. <see cref="Value"/>는 <see cref="RtmsOutcome.Kind"/>가 Success일 때만 null이 아니다.
/// multipart 응답이었으면 <see cref="Multipart"/>에 파싱 결과가 담긴다(파트 이름·길이 로그용 — 바이너리를 로그에 남기지 않는다).
/// </summary>
internal sealed class RtmsResult<T> where T : class
{
    internal RtmsResult(RtmsOutcome outcome, T? value, MultipartBody? multipart = null)
    {
        Outcome = outcome;
        Value = outcome.IsSuccess ? value : null;
        Multipart = multipart;
    }

    internal RtmsOutcome Outcome { get; }

    internal T? Value { get; }

    internal MultipartBody? Multipart { get; }

    internal static RtmsResult<T> Failed(RtmsOutcome outcome) => new(outcome, null);
}
