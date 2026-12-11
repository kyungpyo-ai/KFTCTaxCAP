using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using KFTCTaxCAP.Protocol.Rtms;

namespace KFTCTaxCAP.ViewModels.Update;

/// <summary>
/// 업데이트 내역 한 버전(docs/app_update/PRD.md §5.2·§5.6 "업데이트 내역 배치(A안)"·"전체 내역 창", 시안 mockups/update_window_first_screen.html).
/// 서버 <c>updateList[]</c> 항목 하나를 화면용으로 바꾼다 — 버전·요약·상세 줄(줄바꿈으로 나누고 빈 줄 제거, 원문 머리 기호·들여쓰기 유지 — 계약 C27)·최신 배지·선택됨·펼침.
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
        // 계약 C27(2026-12-11) — 서버 원문 그대로: 머리 기호(`-`·`□` 등)와 줄 앞 들여쓰기를 남긴다(머리표 떼기·View 글머리 점 없음).
        DetailLines = RawDetailLines
            .Select(SanitizeDetailLine)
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

    /// <summary><c>progDetail</c> 원문 줄 목록(빈 줄·공백만 있는 줄 제외, 서버 머리 기호·줄 앞 공백 그대로, 정리 전 — 화면에 쓰지 않는다).</summary>
    public IReadOnlyList<string> RawDetailLines { get; }

    /// <summary>표시용 상세 줄 — 원문 줄을 줄마다 정리한 것(탭 → 공백 4칸, 제어 문자 → 공백, 토큰 모양 가림, 줄 끝 공백 버림,
    /// <see cref="MaxDetailLineChars"/>자 + …). 서버 머리 기호와 줄 앞 들여쓰기는 그대로 두고, View는 글머리 점을 그리지 않는다
    /// (계약 C27, 사용자 확정 2026-12-11 — 이전 2026-11-03 "머리표 떼고 View가 점" 규칙을 대체).</summary>
    public IReadOnlyList<string> DetailLines { get; }

    public bool HasDetail => DetailLines.Count > 0;

    /// <summary>최신 배지(<c>latestProgVerCode</c>와 같은 버전).</summary>
    public bool IsLatest { get; }

    /// <summary>선택됨(파란 테두리) — 업데이트 창은 입력칸 값과 같은 버전(<c>UpdateWindowViewModel.Validate</c> 한 곳에서 정함), 전체 내역 창은 누른 카드.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExpanded))]
    private bool _isSelected;

    /// <summary>
    /// 선택된 이전 버전 줄의 상세를 사용자가 접었는지(2026-12-09 사용자 결정 "펼침과 선택 분리" — 선택된 줄을 다시 누르면 상세만 접히고, 또 누르면 펼친다).
    /// 선택이 바뀌면(<see cref="IsSelected"/> 변경) 항상 펼친 상태로 돌아간다 — 새로 선택된 줄은 펼쳐지고, 선택이 풀린 줄은 어차피 접힌다.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExpanded))]
    private bool _isDetailCollapsed;

    partial void OnIsSelectedChanged(bool value) => IsDetailCollapsed = false;

    /// <summary>
    /// 이전 버전 한 줄 행의 상세 펼침 = 선택됨이고 사용자가 접지 않음(2026-11-04 "선택한 줄만 펼침" + 2026-12-09 "선택된 줄 재클릭 = 접기/펼치기 토글").
    /// 펼침은 늘 최대 한 줄(선택된 줄)뿐이다. 최신 카드·전체 내역 창은 이 값과 상관없이 늘 펼쳐 보인다.
    /// </summary>
    public bool IsExpanded => IsSelected && !IsDetailCollapsed;

    /// <summary>탭 하나를 바꿀 공백(계약 C27 — 탭은 공백으로, 들여쓰기 의도가 화면에 남도록 4칸).</summary>
    internal const string TabAsSpaces = "    ";

    /// <summary>
    /// 상세 한 줄 정리(계약 C27) — 탭 → 공백 4칸 뒤 <see cref="RtmsLogText.Sanitize"/>(토큰 모양 가림, 제어 문자 → 공백, 길이 상한 + …),
    /// 줄 끝 공백만 버린다(줄 앞 들여쓰기·머리 기호 유지). 공백만 남으면 빈 문자열(빈 줄로 보고 버린다).
    /// </summary>
    internal static string SanitizeDetailLine(string? line)
    {
        string t = (RtmsLogText.Sanitize(line?.Replace("\t", TabAsSpaces), MaxDetailLineChars) ?? string.Empty).TrimEnd();
        return t.Trim().Length == 0 ? string.Empty : t;
    }

    /// <summary>상세 문자열 → 줄 목록. <c>\r\n</c>·<c>\n</c>·<c>\r</c>로 나누고 공백만 있는 줄을 뺀다 — 줄 앞 공백은 남긴다(계약 C27 들여쓰기 보존).</summary>
    internal static IReadOnlyList<string> SplitDetailLines(string? detail)
    {
        if (string.IsNullOrEmpty(detail))
            return Array.Empty<string>();
        return detail!.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Where(line => line.Trim().Length > 0)
            .ToArray();
    }
}
