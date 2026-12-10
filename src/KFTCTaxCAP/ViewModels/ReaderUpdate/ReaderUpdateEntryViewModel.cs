using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;

namespace KFTCTaxCAP.ViewModels.ReaderUpdate;

/// <summary>
/// 리더기 펌웨어 내역 한 버전(docs/reader_update/PRD.md §5.2). 앱 업데이트의 <c>UpdateEntryViewModel</c>을 복사·변형했다(계약 C7 — 버전이
/// <c>RtmsVersion</c>이 아니라 문자열이라 공유 기반 클래스를 만들지 않음). 속성 이름(<see cref="VersionText"/>·<see cref="Summary"/>·
/// <see cref="HasSummary"/>·<see cref="DetailLines"/>·<see cref="IsLatest"/>·<see cref="IsSelected"/>·<see cref="IsExpanded"/>)은 앱 업데이트와 같게
/// 맞춰 <c>Themes/Update.xaml</c>의 카드·한 줄 행 템플릿을 그대로 쓴다. WPF 타입을 참조하지 않는다.
/// </summary>
public sealed partial class ReaderUpdateEntryViewModel : ObservableObject
{
    /// <summary>요약·상세 한 줄 글자 상한(앱 업데이트와 같은 200자).</summary>
    internal const int MaxServerTextChars = 200;

    internal ReaderUpdateEntryViewModel(string version, string? summary, string? detail, bool isLatest)
    {
        Version = version ?? string.Empty;
        Summary = Sanitize(summary);
        DetailLines = SplitDetailLines(detail).Select(line => Sanitize(StripBullet(line))).Where(line => line.Length > 0).ToArray();
        IsLatest = isLatest;
    }

    /// <summary>같은 값으로 새 인스턴스(선택 상태는 따로) — 전체 내역 창이 업데이트 창과 상태를 나누지 않게.</summary>
    internal ReaderUpdateEntryViewModel(ReaderUpdateEntryViewModel source)
    {
        Version = source.Version;
        Summary = source.Summary;
        DetailLines = source.DetailLines;
        IsLatest = source.IsLatest;
    }

    /// <summary>서버 버전 문자열 그대로(입력칸에 채울 값, 문자열 일치 비교 기준).</summary>
    public string Version { get; }

    /// <summary>표시용 버전(<see cref="ReaderUpdateMessages.VersionPrefix"/> + 버전).</summary>
    public string VersionText => ReaderUpdateMessages.FormatVersion(Version);

    public string Summary { get; }

    public bool HasSummary => Summary.Length > 0;

    public IReadOnlyList<string> DetailLines { get; }

    public bool IsLatest { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExpanded))]
    private bool _isSelected;

    /// <summary>선택된 이전 버전 줄을 사용자가 접었는지(앱 업데이트와 같은 규칙, 2026-12-09 "펼침과 선택 분리"). 선택이 바뀌면 펼친 상태로 돌아간다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExpanded))]
    private bool _isDetailCollapsed;

    partial void OnIsSelectedChanged(bool value) => IsDetailCollapsed = false;

    /// <summary>이전 버전 한 줄 행 펼침 = 선택됨이고 접지 않음(앱 업데이트와 같은 규칙 — 펼침은 늘 최대 한 줄).</summary>
    public bool IsExpanded => IsSelected && !IsDetailCollapsed;

    /// <summary>서버 문자열 정리 — 제어 문자 → 공백, 앞뒤 공백 정리, <see cref="MaxServerTextChars"/>자 + …(RTMS 계층을 참조하지 않으려고 따로 둔다).</summary>
    internal static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var sb = new StringBuilder(text!.Length);
        foreach (char c in text)
            sb.Append(char.IsControl(c) ? ' ' : c);
        string t = sb.ToString().Trim();
        return t.Length > MaxServerTextChars ? t.Substring(0, MaxServerTextChars) + "…" : t;
    }

    /// <summary>줄 앞 머리표(<c>-</c>·<c>•</c>·<c>*</c> + 공백) 떼기(앱 업데이트와 같은 규칙).</summary>
    internal static string StripBullet(string line)
    {
        string t = line.Trim();
        if (t.Length > 0 && (t[0] == '-' || t[0] == '•' || t[0] == '*') && (t.Length == 1 || char.IsWhiteSpace(t[1])))
            return t.Substring(1).Trim();
        return t;
    }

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
