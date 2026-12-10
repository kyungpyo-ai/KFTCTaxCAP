using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace KFTCTaxCAP.ViewModels.ReaderUpdate;

/// <summary>
/// 리더기 펌웨어 전체 내역 창 ViewModel(docs/reader_update/PRD.md §5.2 "4개 이상이면 전체 내역 보기"). 앱 업데이트 <c>UpdateHistoryViewModel</c>을
/// 복사·변형했다(계약 C6·C7 — 버전이 문자열). 서버 내역 전부(최신순, 현재보다 이전 버전 포함 — 하향 허용이라 고를 수 있어야 한다)를 펼친 카드로 보이고,
/// 카드를 눌러 선택 → "{버전} 선택"으로 확정하면 <see cref="ConfirmedVersion"/>을 남기고 닫기를 요청한다(업데이트는 시작하지 않음). WPF 타입을 참조하지 않는다.
/// </summary>
public sealed partial class ReaderUpdateHistoryViewModel : ObservableObject
{
    public const string WindowTitle = "펌웨어 업데이트 내역";
    public const string ConfirmTextNoSelection = "이 버전 선택";

    internal ReaderUpdateHistoryViewModel(int readerNumber, string currentVersion, IEnumerable<ReaderUpdateEntryViewModel> entries)
    {
        ReaderNumber = readerNumber;
        CurrentVersion = currentVersion ?? string.Empty;
        Entries = (entries ?? throw new ArgumentNullException(nameof(entries))).Select(e => new ReaderUpdateEntryViewModel(e)).ToArray();
    }

    internal int ReaderNumber { get; }

    internal string CurrentVersion { get; }

    public string Title => WindowTitle;

    /// <summary>"리더기 1 · 현재 1100 · 서버 등록 6개 · 최신이 위".</summary>
    public string Subtitle =>
        $"리더기 {ReaderNumber} · 현재 {ReaderUpdateMessages.FormatVersion(CurrentVersion)} · 서버 등록 {Entries.Count}개 · 최신이 위";

    public IReadOnlyList<ReaderUpdateEntryViewModel> Entries { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfirmText))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private ReaderUpdateEntryViewModel? _selectedEntry;

    public string ConfirmText => SelectedEntry is null ? ConfirmTextNoSelection : $"{SelectedEntry.VersionText} 선택";

    /// <summary>확정한 버전(확정하지 않고 닫으면 null).</summary>
    public string? ConfirmedVersion { get; private set; }

    public event EventHandler? CloseRequested;

    [RelayCommand]
    private void Select(ReaderUpdateEntryViewModel? entry)
    {
        if (entry is null || !Entries.Contains(entry))
            return;
        foreach (ReaderUpdateEntryViewModel e in Entries)
            e.IsSelected = ReferenceEquals(e, entry);
        SelectedEntry = entry;
    }

    private bool CanConfirm() => SelectedEntry is not null;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        if (SelectedEntry is null)
            return;
        ConfirmedVersion = SelectedEntry.Version;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Close()
    {
        ConfirmedVersion = null;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
