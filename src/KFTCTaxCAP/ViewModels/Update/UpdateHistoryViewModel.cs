using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KFTCTaxCAP.Protocol.Rtms;

namespace KFTCTaxCAP.ViewModels.Update;

/// <summary>
/// 전체 내역 창 ViewModel(docs/app_update/PRD.md §5.6 "전체 내역 창", 시안 mockups/update_window_first_screen.html 스크립트, 2026-11-03 사용자 확정).
/// 새 버전 전부(현재보다 높은 버전, 내림차순)를 상세까지 펼친 카드로 보이고, 카드를 누르면 선택 → "Ver x.y.z 선택"으로 확정하면
/// <see cref="ConfirmedVersion"/>을 남기고 닫기를 요청한다(업데이트는 시작하지 않음 — 업데이트 창이 입력칸만 채운다). "닫기"는 아무것도 바꾸지 않는다.
/// WPF 타입을 참조하지 않는다.
/// </summary>
public sealed partial class UpdateHistoryViewModel : ObservableObject
{
    public const string WindowTitle = "업데이트 내역";
    public const string ConfirmTextNoSelection = "이 버전 선택";

    /// <param name="current">현재 버전(부제).</param>
    /// <param name="entries">새 버전 전부, 내림차순(맨 앞 최신). 업데이트 창과 상태를 나누지 않게 복사해 쓴다.</param>
    internal UpdateHistoryViewModel(RtmsVersion current, IEnumerable<UpdateEntryViewModel> entries)
    {
        Current = current;
        Entries = (entries ?? throw new ArgumentNullException(nameof(entries))).Select(e => new UpdateEntryViewModel(e)).ToArray();
    }

    internal RtmsVersion Current { get; }

    public string Title => WindowTitle;

    /// <summary>"Ver 1.0.1 이후 새 버전 5개 · 최신이 위".</summary>
    public string Subtitle => $"Ver {Current.ToDisplay()} 이후 새 버전 {Entries.Count}개 · 최신이 위";

    /// <summary>새 버전 전부(내림차순).</summary>
    public IReadOnlyList<UpdateEntryViewModel> Entries { get; }

    /// <summary>누른 카드. 없으면 null(확정 버튼 꺼짐).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfirmText))]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private UpdateEntryViewModel? _selectedEntry;

    public bool HasSelection => SelectedEntry is not null;

    /// <summary>"이 버전 선택"(선택 전) / "Ver x.y.z 선택".</summary>
    public string ConfirmText => SelectedEntry is null ? ConfirmTextNoSelection : $"{SelectedEntry.VersionText} 선택";

    /// <summary>확정한 버전(확정하지 않고 닫으면 null).</summary>
    internal RtmsVersion? ConfirmedVersion { get; private set; }

    /// <summary>확정한 버전 <c>x.y.z</c>(없으면 null).</summary>
    public string? ConfirmedDisplayVersion => ConfirmedVersion?.ToDisplay();

    /// <summary>창 닫기 요청(확정·닫기 모두).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>카드 누름 → 선택(파란 테두리).</summary>
    [RelayCommand]
    private void Select(UpdateEntryViewModel? entry)
    {
        if (entry is null || !Entries.Contains(entry))
            return;
        foreach (UpdateEntryViewModel e in Entries)
            e.IsSelected = ReferenceEquals(e, entry);
        SelectedEntry = entry;
    }

    private bool CanConfirm() => SelectedEntry is not null;

    /// <summary>"Ver x.y.z 선택" — 확정하고 닫기.</summary>
    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        if (SelectedEntry is null)
            return;
        ConfirmedVersion = SelectedEntry.Version;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>"닫기" — 아무것도 바꾸지 않고 닫기.</summary>
    [RelayCommand]
    private void Close()
    {
        ConfirmedVersion = null;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
