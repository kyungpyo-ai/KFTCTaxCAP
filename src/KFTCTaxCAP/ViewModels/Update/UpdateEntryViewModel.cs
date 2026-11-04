using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using KFTCTaxCAP.Protocol.Rtms;

namespace KFTCTaxCAP.ViewModels.Update;

/// <summary>
/// 업데이트 내역 한 버전(docs/app_update/PRD.md §5.2·§5.6 "업데이트 내역 배치(A안)"·"전체 내역 창", 시안 mockups/update_window_first_screen.html).
/// 서버 <c>updateList[]</c> 항목 하나를 화면용으로 바꾼다 — 버전·요약·상세 줄(줄바꿈으로 나누고 빈 줄 제거)·최신 배지·선택됨·펼침.
/// 업데이트 창에서는 최신 카드(상세 전부 표시)와 이전 버전 한 줄 행(선택된 줄만 상세 펼침, <see cref="IsExpanded"/>)으로, 전체 내역 창에서는
/// 상세까지 펼친 카드로 쓴다. 누름 처리는 부모 ViewModel 명령이 맡는다. WPF 타입을 참조하지 않는다.
/// </summary>
public sealed partial class UpdateEntryViewModel : ObservableObject
{
    /// <summary>요약 글자 상한(서버 문자열 정리, RtmsLogText 기본값과 같음).</summary>
    internal const int MaxSummaryChars = RtmsLogText.MaxServerTextChars;

    /// <summary>상세 한 줄 글자 상한.</summary>
    internal const int MaxDetailLineChars = RtmsLogText.MaxServerTextChars;

    internal UpdateEntryViewModel(RtmsVersion version, string? summary, string? detail, bool isLatest)
    {
        Version = version;
        // CP1 L-3 — 서버 문자열 정리(제어 문자 → 공백, 토큰 모양 가림, 길이 상한 + …). 상세는 줄로 나눈 뒤 줄마다 정리한다
        // (먼저 정리하면 줄바꿈이 공백이 되어 줄 구분이 사라진다).
        Summary = (RtmsLogText.Sanitize(summary, MaxSummaryChars) ?? string.Empty).Trim();
        RawDetailLines = SplitDetailLines(detail);
        DetailLines = RawDetailLines
            .Select(line => (RtmsLogText.Sanitize(StripBullet(line), MaxDetailLineChars) ?? string.Empty).Trim())
            .Where(line => line.Length > 0)
            .ToArray();
        IsLatest = isLatest;
    }

    /// <summary>같은 서버 값으로 새 인스턴스(선택·펼침 상태는 따로) — 전체 내역 창이 업데이트 창과 상태를 나누지 않게.</summary>
    internal UpdateEntryViewModel(UpdateEntryViewModel source)
    {
        Version = source.Version;
        Summary = source.Summary;
        RawDetailLines = source.RawDetailLines;
        DetailLines = source.DetailLines;
        IsLatest = source.IsLatest;
    }

    internal RtmsVersion Version { get; }

    /// <summary><c>x.y.z</c>(입력칸에 채울 값).</summary>
    public string DisplayVersion => Version.ToDisplay();

    /// <summary><c>Ver x.y.z</c>.</summary>
    public string VersionText => "Ver " + Version.ToDisplay();

    /// <summary><c>progSummary</c> — 정리된 값(제어 문자 → 공백, 토큰 모양 가림, <see cref="MaxSummaryChars"/>자 + …). 최신 카드·전체 내역 창은
    /// 줄바꿈해서 전부, 이전 버전 한 줄 행은 한 줄 말줄임으로 보인다(PRD §5.6, View 몫).</summary>
    public string Summary { get; }

    public bool HasSummary => Summary.Length > 0;

    /// <summary><c>progDetail</c> 원문 줄 목록(빈 줄·공백만 있는 줄 제외, 서버 머리표 "- " 그대로, 정리 전 — 화면에 쓰지 않는다).</summary>
    public IReadOnlyList<string> RawDetailLines { get; }

    /// <summary>표시용 상세 줄 — 원문 줄에서 앞 머리표(<c>-</c>·<c>•</c>·<c>*</c>)와 공백을 떼고 줄마다 정리한 것(제어 문자 → 공백, 토큰 모양 가림,
    /// <see cref="MaxDetailLineChars"/>자 + …). 글머리 점은 View가 그린다(2026-11-03 메인 확정).</summary>
    public IReadOnlyList<string> DetailLines { get; }

    public bool HasDetail => DetailLines.Count > 0;

    /// <summary>최신 배지(<c>latestProgVerCode</c>와 같은 버전).</summary>
    public bool IsLatest { get; }

    /// <summary>선택됨(파란 테두리) — 업데이트 창은 입력칸 값과 같은 버전(<c>UpdateWindowViewModel.Validate</c> 한 곳에서 정함), 전체 내역 창은 누른 카드.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExpanded))]
    private bool _isSelected;

    /// <summary>
    /// 이전 버전 한 줄 행의 상세 펼침 = 선택됨(2026-11-04 사용자 결정 "선택한 줄만 펼침"). 별도 상태를 두지 않고 <see cref="IsSelected"/>에서 계산한다 —
    /// 줄을 누르거나 입력칸에 그 버전을 치면 펼쳐지고, 다른 값이 되면 접힌다. 최신 카드·전체 내역 창은 이 값과 상관없이 늘 펼쳐 보인다.
    /// </summary>
    public bool IsExpanded => IsSelected;

    /// <summary>
    /// 줄 앞 머리표 떼기 — 앞 공백 뒤 <c>-</c>·<c>•</c>·<c>*</c> 한 글자가 공백(또는 줄 끝)과 이어질 때만 그 머리표와 공백을 뗀다
    /// (<c>-5%</c>처럼 내용인 기호는 남긴다).
    /// </summary>
    internal static string StripBullet(string line)
    {
        string t = line.Trim();
        if (t.Length > 0 && (t[0] == '-' || t[0] == '•' || t[0] == '*') && (t.Length == 1 || char.IsWhiteSpace(t[1])))
            return t.Substring(1).Trim();
        return t;
    }

    /// <summary>상세 문자열 → 줄 목록. <c>\r\n</c>·<c>\n</c>·<c>\r</c>로 나누고 앞뒤 공백을 다듬어 빈 줄을 뺀다.</summary>
    internal static IReadOnlyList<string> SplitDetailLines(string? detail)
    {
        if (string.IsNullOrEmpty(detail))
            return Array.Empty<string>();
        return detail!.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
    }
}
