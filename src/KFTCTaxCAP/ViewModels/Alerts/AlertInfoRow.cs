namespace KFTCTaxCAP.ViewModels.Alerts;

/// <summary>
/// 정보 줄 보조 문구의 강조 종류(docs/alert_dialog/PRD.md §3.1 "정보 줄", 8차 계약 C26). 색은 View(<c>Themes/Alert.xaml</c>)가 정한다 —
/// <see cref="Normal"/> = 회색 보조 글자, <see cref="Warning"/> = 앱 경고 글자 주황(<c>UpdateWarningTextColor</c>, 예: 리더기 하향 "(이전 버전으로 되돌림)").
/// </summary>
public enum AlertInfoNoteKind
{
    Normal,
    Warning,
}

/// <summary>
/// 알림창 정보 줄 한 개(이름 · 값 · 값 오른쪽 보조 문구 선택) — docs/alert_dialog/PRD.md §3.1(2026-12-11 사용자 확정). 이름은 회색 보조 글자, 값은 굵게,
/// 이름 열 폭을 맞춰 값이 세로로 정렬된다. WPF 타입을 참조하지 않는다(ViewModel이 쓰는 계약).
/// </summary>
public sealed class AlertInfoRow
{
    public AlertInfoRow(string? name, string? value, string? note = null, AlertInfoNoteKind noteKind = AlertInfoNoteKind.Normal)
    {
        Name = name ?? string.Empty;
        Value = value ?? string.Empty;
        Note = note ?? string.Empty;
        NoteKind = noteKind;
    }

    public string Name { get; }

    public string Value { get; }

    /// <summary>값 오른쪽 작은 글씨. 없으면 빈 문자열.</summary>
    public string Note { get; }

    public AlertInfoNoteKind NoteKind { get; }

    public bool HasNote => Note.Length > 0;

    /// <summary>Ctrl+C 복사용 한 줄 — 앱의 기존 "라벨 : 값" 표기와 같은 모양.</summary>
    public string ToCopyLine() => HasNote ? $"{Name} : {Value} {Note}" : $"{Name} : {Value}";
}
