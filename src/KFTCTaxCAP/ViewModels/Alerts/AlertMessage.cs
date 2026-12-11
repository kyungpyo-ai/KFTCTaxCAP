using System;
using System.Collections.Generic;
using System.Linq;

namespace KFTCTaxCAP.ViewModels.Alerts;

/// <summary>
/// ViewModel → View로 알림창 요청을 전달하는 불변 페이로드(docs/alert_dialog/PRD.md §3.1·§4.3).
/// <c>AlertRequested</c> 이벤트(<see cref="System.EventHandler{AlertMessage}"/>)가 이 타입 하나로
/// 통일된다 — ShopSetup/ReaderSetup/PaymentScreen 세 ViewModel이 모두 같은 이름·타입을 쓴다(Phase 39).
/// WPF 타입을 참조하지 않는다 — <see cref="Text"/>는 "첫 줄 = 제목, 나머지 = 본문" 원문 문자열을
/// 그대로 들고 있고, 분리는 <see cref="AlertTextSplitter"/>가 View 쪽에서 담당한다.
/// <see cref="InfoRows"/>는 선택 정보 줄(PRD §3.1, 8차 계약 C26) — 없으면 빈 목록이고 알림창은 예전과 똑같다.
/// </summary>
public sealed class AlertMessage
{
    public AlertMessage(AlertKind kind, string? text, IEnumerable<AlertInfoRow>? infoRows = null)
    {
        Kind = kind;
        Text = text ?? string.Empty;
        InfoRows = infoRows?.Where(r => r != null).ToArray() ?? Array.Empty<AlertInfoRow>();
    }

    public AlertKind Kind { get; }

    public string Text { get; }

    /// <summary>정보 줄(표시 순서대로). 없으면 빈 목록.</summary>
    public IReadOnlyList<AlertInfoRow> InfoRows { get; }
}
