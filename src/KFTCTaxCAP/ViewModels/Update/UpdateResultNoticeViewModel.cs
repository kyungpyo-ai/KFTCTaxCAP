using System;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.ViewModels.Alerts;

namespace KFTCTaxCAP.ViewModels.Update;

/// <summary>
/// 업데이트 결과 알림(7차 Phase 49 P49-2, docs/app_update/PRD.md §5.6 "업데이트 결과 알림", 계약 C11) — 화면 오른쪽 아래 카드 창의 표시 값.
/// 아이콘·제목·본문 한 줄과 자동으로 닫히기까지의 시간만 들고 있다(창 위치·페이드·클릭 닫기는 View). WPF를 참조하지 않는다.
/// </summary>
public sealed class UpdateResultNoticeViewModel
{
    /// <summary>자동으로 닫히기까지(PRD §5.6 "5초 뒤 사라짐").</summary>
    public static readonly TimeSpan DefaultDisplayDuration = TimeSpan.FromSeconds(5);

    private UpdateResultNoticeViewModel(AlertKind kind, string title, string body, TimeSpan? displayDuration)
    {
        Kind = kind;
        Title = title;
        Body = body;
        DisplayDuration = displayDuration;
    }

    /// <summary>성공 — 녹색 체크 + "업데이트 완료" / "Ver x.y.z로 업데이트했습니다".</summary>
    internal static UpdateResultNoticeViewModel ForSuccess(RtmsVersion running, TimeSpan? displayDuration = null) =>
        new(AlertKind.Success, UpdateMessages.ResultSuccessTitle, UpdateMessages.ResultSuccessBody(running), displayDuration ?? DefaultDisplayDuration);

    /// <summary>실패(롤백) — 빨간 아이콘 + "업데이트에 실패했습니다" / "Ver x.y.z으로 계속 사용합니다".</summary>
    internal static UpdateResultNoticeViewModel ForFailure(RtmsVersion running, TimeSpan? displayDuration = null) =>
        new(AlertKind.Error, UpdateMessages.ResultFailureTitle, UpdateMessages.ResultFailureBody(running), displayDuration ?? DefaultDisplayDuration);

    /// <summary>갤러리용 — 자동으로 닫히지 않는다(클릭으로만 닫힘).</summary>
    internal static UpdateResultNoticeViewModel WithoutAutoClose(UpdateResultNoticeViewModel source) =>
        new(source.Kind, source.Title, source.Body, null);

    /// <summary>아이콘 종류(<see cref="AlertKind.Success"/> 또는 <see cref="AlertKind.Error"/>) — 알림창 아이콘을 그대로 쓴다.</summary>
    public AlertKind Kind { get; }

    public string Title { get; }

    public string Body { get; }

    /// <summary>자동으로 닫히기까지. null이면 자동으로 닫지 않는다(갤러리).</summary>
    public TimeSpan? DisplayDuration { get; }
}
