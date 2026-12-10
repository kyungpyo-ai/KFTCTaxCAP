using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KFTCTaxCAP.Services.Reader;
using KFTCTaxCAP.ViewModels.Update;

namespace KFTCTaxCAP.ViewModels.ReaderUpdate;

/// <summary>
/// 리더기 펌웨어 진행 카드 ViewModel(docs/reader_update/PRD.md §5.4, development_plan.md 계약 C3). 앱 업데이트 로딩창 ViewModel(<c>UpdateProgressViewModel</c>)을
/// 복사·변형했다(계약 C7). 단계 표시기 한 칸은 앱 업데이트의 <see cref="UpdateStepViewModel"/>을 그대로 쓴다(버전과 무관한 표시 값뿐이라 공유 템플릿
/// <c>UpdateStepItemTemplate</c>과 짝을 맞춘다). 용량 문구는 앱 로딩창 규칙(<see cref="UpdateProgressViewModel.FormatSize"/>)을 그대로 부른다.
///
/// <para><b>취소 게이팅(계약 C3)</b>: <see cref="CanCancel"/>은 단계가 <see cref="ReaderFirmwareUpdateStage.Transferring"/>에 들어가는 순간 false가 되고 다시
/// true가 되지 않는다(단조). 취소를 한 번 누른 뒤에도 false. 서비스도 그 뒤의 취소를 무시한다(이중 안전).</para>
/// <para><b>스레드</b>: 서비스는 진행을 백그라운드 스레드에서 보고할 수 있다 — <see cref="ProgressSink"/>는 만든 스레드의 <see cref="SynchronizationContext"/>로
/// <c>Post</c>한다(문맥이 없으면 그 자리에서). 단계가 바뀌는 보고는 항상, 바이트 보고는 %가 바뀔 때만 넘긴다.</para>
/// </summary>
public sealed partial class ReaderUpdateProgressViewModel : ObservableObject
{
    private readonly SynchronizationContext? _context;
    private readonly Action? _cancel;
    private bool _transferStarted;

    /// <param name="readerNumber">리더기 번호.</param>
    /// <param name="currentVersion">현재 F/W 버전.</param>
    /// <param name="targetVersion">목표 버전.</param>
    /// <param name="cancel">취소 버튼이 부를 동작(업데이트 창 ViewModel의 취소 토큰). null이면 취소 버튼 없음(갤러리).</param>
    /// <param name="context">갱신을 넘길 문맥. 생략하면 만든 스레드의 문맥.</param>
    internal ReaderUpdateProgressViewModel(int readerNumber, string currentVersion, string targetVersion, Action? cancel, SynchronizationContext? context = null)
    {
        ReaderNumber = readerNumber;
        CurrentVersion = currentVersion ?? string.Empty;
        TargetVersion = targetVersion ?? string.Empty;
        _cancel = cancel;
        _context = context ?? SynchronizationContext.Current;
        Steps = new[]
        {
            new UpdateStepViewModel(1, "확인"),
            new UpdateStepViewModel(2, "내려받기"),
            new UpdateStepViewModel(3, "리더기 전송"),
            new UpdateStepViewModel(4, "버전 확인"),
        };
        ApplyStage(ReaderFirmwareUpdateStage.Checking);
    }

    internal int ReaderNumber { get; }

    internal string CurrentVersion { get; }

    internal string TargetVersion { get; }

    public string Title => ReaderUpdateMessages.ProgressTitle;

    public string Subtitle => ReaderUpdateMessages.ProgressSubtitle(ReaderNumber, CurrentVersion, TargetVersion);

    /// <summary>부제 조각 "리더기 N · "(View가 목표 버전만 굵게 이어 붙인다).</summary>
    public string SubtitlePrefix => $"리더기 {ReaderNumber} · ";

    public string CurrentVersionText => ReaderUpdateMessages.FormatVersion(CurrentVersion);

    public string TargetVersionText => ReaderUpdateMessages.FormatVersion(TargetVersion);

    public string Footer => ReaderUpdateMessages.ProgressFooter;

    /// <summary>아래 안내 둘째 줄 — 리더기 전송 단계에서만 보인다(계약 C18).</summary>
    public string TransferHint => ReaderUpdateMessages.TransferDurationHint;

    /// <summary>리더기 전송 단계(3단계)인가 — <see cref="TransferHint"/> 표시.</summary>
    public bool ShowsTransferHint => Stage == ReaderFirmwareUpdateStage.Transferring;

    public string CancelText => ReaderUpdateMessages.CancelButton;

    public IReadOnlyList<UpdateStepViewModel> Steps { get; }

    /// <summary>현재 단계(서비스 계약 타입이 internal이라 수동 속성 — 화면은 <see cref="CanCancel"/>·<see cref="Steps"/>·글자만 본다).</summary>
    internal ReaderFirmwareUpdateStage Stage { get; private set; }

    [ObservableProperty]
    private bool _isIndeterminate = true;

    [ObservableProperty]
    private double _percent;

    [ObservableProperty]
    private string _percentText = string.Empty;

    [ObservableProperty]
    private string _sizeText = string.Empty;

    [ObservableProperty]
    private string _caption = string.Empty;

    /// <summary>취소 요청됨(버튼을 한 번 누름).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isCancelRequested;

    /// <summary>취소 버튼 표시·활성 — 1·2단계이고 아직 누르지 않았을 때만(계약 C3). 전송이 시작되면 다시 켜지지 않는다.</summary>
    public bool CanCancel => _cancel is not null && !_transferStarted && !IsCancelRequested;

    /// <summary>취소 버튼 자리(1·2단계 동안 보임 — 누른 뒤에는 꺼진 채로 남고, 전송부터 사라진다).</summary>
    public bool ShowsCancel => _cancel is not null && !_transferStarted;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (!CanCancel)
            return;
        IsCancelRequested = true;
        Caption = ReaderUpdateMessages.CaptionCancelling;
        _cancel?.Invoke();
    }

    internal IProgress<ReaderFirmwareUpdateProgress> ProgressSink => _sink ??= new Sink(this);

    private IProgress<ReaderFirmwareUpdateProgress>? _sink;

    /// <summary>진행 한 건 — 어느 스레드에서 와도 된다.</summary>
    internal void Report(ReaderFirmwareUpdateProgress value)
    {
        if (value is null)
            return;
        if (_context is null || SynchronizationContext.Current == _context)
        {
            Apply(value);
            return;
        }

        _context.Post(state => Apply((ReaderFirmwareUpdateProgress)state!), value);
    }

    /// <summary>진행 한 건 적용(문맥 스레드). 단계는 뒤로 가지 않는다.</summary>
    internal void Apply(ReaderFirmwareUpdateProgress value)
    {
        if (value.Stage > Stage)
            ApplyStage(value.Stage);
        if (value.Stage == Stage && value.Stage is ReaderFirmwareUpdateStage.Downloading or ReaderFirmwareUpdateStage.Transferring)
            ApplyBytes(value.DoneBytes, value.TotalBytes);
    }

    private void ApplyStage(ReaderFirmwareUpdateStage stage)
    {
        Stage = stage;
        OnPropertyChanged(nameof(ShowsTransferHint));
        int step = (int)stage + 1;
        foreach (UpdateStepViewModel s in Steps)
            s.State = s.Number < step ? UpdateStepState.Done : s.Number == step ? UpdateStepState.Current : UpdateStepState.Pending;

        if (stage >= ReaderFirmwareUpdateStage.Transferring && !_transferStarted)
        {
            _transferStarted = true;
            OnPropertyChanged(nameof(CanCancel));
            OnPropertyChanged(nameof(ShowsCancel));
            CancelCommand.NotifyCanExecuteChanged();
        }

        Caption = IsCancelRequested && stage < ReaderFirmwareUpdateStage.Transferring
            ? ReaderUpdateMessages.CaptionCancelling
            : stage switch
            {
                ReaderFirmwareUpdateStage.Checking => ReaderUpdateMessages.CaptionChecking,
                ReaderFirmwareUpdateStage.Downloading => ReaderUpdateMessages.CaptionDownloading,
                ReaderFirmwareUpdateStage.Transferring => ReaderUpdateMessages.CaptionTransferring,
                _ => ReaderUpdateMessages.CaptionVerifying,
            };

        IsIndeterminate = true;
        Percent = 0;
        PercentText = string.Empty;
        SizeText = string.Empty;
    }

    private void ApplyBytes(long? done, long? total)
    {
        long got = Math.Max(0, done ?? 0);
        if (total is long all && all > 0)
        {
            double pct = Math.Min(100d, Math.Floor(got * 100d / all));
            IsIndeterminate = false;
            Percent = pct;
            PercentText = pct.ToString("0", CultureInfo.InvariantCulture) + "%";
            SizeText = UpdateProgressViewModel.FormatSize(Math.Min(got, all), all);
        }
        else
        {
            IsIndeterminate = true;
            Percent = 0;
            PercentText = string.Empty;
            SizeText = got > 0 ? UpdateProgressViewModel.FormatSize(got, null) : string.Empty;
        }
    }

    /// <summary>진행 받이 — 단계가 바뀌거나 %가 바뀔 때만 UI로 넘긴다(큰 파일 바이트 보고 폭주 방지, 앱 로딩창 CP1 L-4와 같은 취지).</summary>
    private sealed class Sink : IProgress<ReaderFirmwareUpdateProgress>
    {
        private readonly ReaderUpdateProgressViewModel _owner;
        private readonly object _gate = new();
        private ReaderFirmwareUpdateStage? _lastStage;
        private int _lastPercent = -1;

        internal Sink(ReaderUpdateProgressViewModel owner) => _owner = owner;

        public void Report(ReaderFirmwareUpdateProgress value)
        {
            if (value is null)
                return;
            lock (_gate)
            {
                int percent = value.TotalBytes is long t && t > 0 ? (int)Math.Min(100, (value.DoneBytes ?? 0) * 100 / t) : -1;
                bool stageChanged = _lastStage != value.Stage;
                if (!stageChanged && percent == _lastPercent)
                    return;
                _lastStage = value.Stage;
                _lastPercent = percent;
            }
            _owner.Report(value);
        }
    }
}
