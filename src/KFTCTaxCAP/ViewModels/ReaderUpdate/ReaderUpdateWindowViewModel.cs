using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KFTCTaxCAP.Services.Diagnostics;
using KFTCTaxCAP.Services.Reader;
using KFTCTaxCAP.Services.Update;
using KFTCTaxCAP.ViewModels.Alerts;
using KFTCTaxCAP.ViewModels.Update;

namespace KFTCTaxCAP.ViewModels.ReaderUpdate;

/// <summary>리더기 업데이트 창 상태(docs/reader_update/PRD.md §5.2 "상태").</summary>
public enum ReaderUpdateWindowState
{
    /// <summary>서버 ①② 진행 중 — 버전·내역 스켈레톤(리더기 정보는 창을 열기 전 `CKMOD`로 이미 채워져 있다).</summary>
    Loading,

    /// <summary>새 버전 있음.</summary>
    Available,

    /// <summary>이미 최신 — 하향 입력만.</summary>
    UpToDate,

    /// <summary>
    /// 불러오기 실패 — 다시 시도. 서버 ①② 실패, 또는 업데이트 성공 뒤 재조회에서 리더기 재확인(`CKMOD`) 실패(2026-12-09). XMODEM 미지원·리더기 응답 없음은
    /// 창을 열기 전에 리더기 설정 화면이 알림창으로 끝내므로(<c>ReaderSetupViewModel</c>) 이 창의 상태가 아니다.
    /// </summary>
    LoadFailed,

    /// <summary>진행 카드 표시 중.</summary>
    Updating,
}

/// <summary>입력칸 검증 결과(PRD §5.2 — 앱 업데이트와 같은 규칙, 계약 C25).</summary>
public enum ReaderUpdateInputStatus
{
    NotReady,
    Empty,
    InvalidFormat,
    AboveLatest,
    SameAsCurrent,
    Downgrade,
    Latest,
    Upgrade,
}

/// <summary>예/아니오 질문(확인창). View가 알림창(Question, YesNo)을 띄우고 <see cref="Accepted"/>를 동기로 채운다.</summary>
public sealed class ReaderUpdateQuestionEventArgs : EventArgs
{
    public ReaderUpdateQuestionEventArgs(string text) => Text = text;

    public string Text { get; }

    public bool Accepted { get; set; }
}

/// <summary>
/// 리더기 업데이트 창 ViewModel(docs/reader_update/PRD.md §5, development_plan.md 계약 C1~C7). 앱 업데이트 창 ViewModel(<c>UpdateWindowViewModel</c>)을
/// 복사·변형했다 — 버전이 문자열(F/W 4자리, 형식 미정)이라 공유 기반 클래스를 만들지 않는다(계약 C7). WPF 타입을 참조하지 않고, 서비스는
/// <see cref="IReaderFirmwareUpdateService"/>에만 기댄다(DLL·전문·RTMS를 모른다).
///
/// <para><b>열기</b>: 리더기 확인(`CKMOD`)은 창을 열기 전에 리더기 설정 화면이 끝내고 그 결과(<see cref="ReaderFirmwareInfo"/>, XMODEM 지원)를 넘긴다
/// (PRD §5.1, 2026-12-09). <see cref="LoadAsync"/>는 서버 ①②만 조회한다 — 다시 시도도 ①②만. 업데이트 성공 뒤 재조회만 `CKMOD` + ①②다(F/W가 바뀌므로).</para>
/// <para><b>비교 기준</b>: 현재 버전은 F/W 버전(PRD §9 #13 확정 2026-12-09). 비교 기준을 바꾸는 지점은 <see cref="ComparisonCurrentVersion"/> 하나,
/// 두 버전의 앞뒤 판정은 <see cref="CompareVersions"/> 하나다. 입력 허용은 서버 내역 문자열 일치만(<see cref="Validate"/>).</para>
/// <para><b>업데이트</b>: 확인창(1번) → 진행 카드 → 서비스 <see cref="IReaderFirmwareUpdateService.UpdateAsync"/> → 진행 카드 닫기 → 성공 알림 + 재조회 / 실패
/// 알림(입력값 유지) / 취소는 알림 없음(PRD §5.5). 진행 중에는 닫기 불가(<see cref="IsCloseAllowed"/>).</para>
/// </summary>
public sealed partial class ReaderUpdateWindowViewModel : ObservableObject
{
    /// <summary>내역에 보이는 최대 개수(최신 카드 1 + 이전 2, 앱 업데이트 A안과 같음).</summary>
    public const int MaxVisibleEntries = 3;

    public const int MaxOlderEntries = MaxVisibleEntries - 1;

    private readonly IReaderFirmwareUpdateService _service;
    private readonly Func<string?> _readKioskId;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _updateCts;
    private bool _loadInProgress;
    private bool _closed;
    private ReaderFirmwareVersions? _versions;
    private string? _validatedTarget;

    /// <summary>다시 시도가 `CKMOD`부터 할지 — 성공 뒤 재조회가 실패했을 때만 true(그때의 리더기 정보는 업데이트 전 값이라 믿을 수 없다).</summary>
    private bool _retryRechecksReader;

    /// <summary>업데이트는 끝났는데 재부팅 대기 시간 안에 리더기가 응답하지 않은 상태(<see cref="ReaderFirmwareUpdateOutcomeKind.RestartNoResponse"/>) —
    /// 다시 시도가 또 실패해도 같은 문구를 유지한다. 리더기 재확인이 성공하면 풀린다.</summary>
    private bool _restartPending;
    private IReadOnlyList<ReaderUpdateEntryViewModel> _allEntries = Array.Empty<ReaderUpdateEntryViewModel>();

    /// <param name="service">리더기 하나를 맡은 서비스(리더기 번호는 서비스가 안다).</param>
    /// <param name="portLabel">부제에 보일 포트(<c>COM 03</c>).</param>
    /// <param name="info">창을 열기 전에 확인한 리더기 정보(`CKMOD` 성공, XMODEM 지원 — PRD §5.1).</param>
    /// <param name="readKioskId">키오스크 고유번호 읽기(계약 C21). null이면 운영 값(<see cref="UpdateWindowViewModel.DefaultReadKioskId"/> — 가맹점 설정 레지스트리).</param>
    internal ReaderUpdateWindowViewModel(IReaderFirmwareUpdateService service, string portLabel, ReaderFirmwareInfo info, Func<string?>? readKioskId = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _readKioskId = readKioskId ?? UpdateWindowViewModel.DefaultReadKioskId;
        PortLabel = portLabel ?? string.Empty;
        _info = info ?? throw new ArgumentNullException(nameof(info));
    }

    // ===================== 이벤트 =====================

    public event EventHandler<AlertMessage>? AlertRequested;

    public event EventHandler<ReaderUpdateQuestionEventArgs>? QuestionRequested;

    /// <summary>진행 카드 열기 — 보일 ViewModel은 <see cref="Progress"/>.</summary>
    public event EventHandler? ProgressWindowRequested;

    /// <summary>진행 카드 닫기(끝남 — 결과 알림 전에 온다).</summary>
    public event EventHandler? ProgressWindowCloseRequested;

    public event EventHandler? CloseRequested;

    /// <summary>전체 내역 창(모달, 동기) — 돌아오면 <see cref="ReaderUpdateHistoryViewModel.ConfirmedVersion"/>으로 입력칸을 채운다.</summary>
    public event EventHandler<ReaderUpdateHistoryViewModel>? FullHistoryRequested;

    // ===================== 표시 값 =====================

    public int ReaderNumber => _service.ReaderNumber;

    internal string PortLabel { get; }

    public string WindowTitle => ReaderUpdateMessages.WindowTitle(ReaderNumber);

    public string Subtitle => ReaderUpdateMessages.Subtitle(PortLabel);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCloseAllowed))]
    [NotifyPropertyChangedFor(nameof(CanUpdate))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResetToLatestCommand))]
    [NotifyCanExecuteChangedFor(nameof(SelectEntryCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenFullHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    private ReaderUpdateWindowState _state = ReaderUpdateWindowState.Loading;

    /// <summary>닫기 허용(진행 중에는 막는다 — X·Alt+F4도 View가 이 값을 본다).</summary>
    public bool IsCloseAllowed => State != ReaderUpdateWindowState.Updating;

    /// <summary>창 안에 보일 상태 — <see cref="ReaderUpdateWindowState.Updating"/> 동안에는 직전 상태를 유지한다(앱 업데이트와 같은 이유).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsVersionChip))]
    [NotifyPropertyChangedFor(nameof(ShowsHistory))]
    [NotifyPropertyChangedFor(nameof(ShowsSkeleton))]
    [NotifyPropertyChangedFor(nameof(ShowsInput))]
    [NotifyPropertyChangedFor(nameof(ShowsLatestLink))]
    [NotifyPropertyChangedFor(nameof(ShowsUpToDateBlock))]
    [NotifyPropertyChangedFor(nameof(ShowsErrorBlock))]
    [NotifyPropertyChangedFor(nameof(ShowsUpdateButton))]
    [NotifyPropertyChangedFor(nameof(InputHint))]
    [NotifyPropertyChangedFor(nameof(InputSectionNote))]
    [NotifyPropertyChangedFor(nameof(ShowsUpToDateHistoryLink))]
    private ReaderUpdateWindowState _contentState = ReaderUpdateWindowState.Loading;

    partial void OnStateChanged(ReaderUpdateWindowState value)
    {
        if (value != ReaderUpdateWindowState.Updating)
            ContentState = value;
    }

    // ---- 리더기 정보 ----

    private ReaderFirmwareInfo _info;

    /// <summary>
    /// `CKMOD` 결과(서비스 계약 타입이 internal이라 수동 속성 — 화면은 아래 글자 속성만 바인딩한다). 생성자가 채우고, 업데이트 성공 뒤 재조회의 `CKMOD`가
    /// 성공하면 바뀐다(재확인이 실패하면 직전 값 유지 — 모델명·고유번호는 업데이트로 바뀌지 않는다).
    /// </summary>
    internal ReaderFirmwareInfo Info
    {
        get => _info;
        private set
        {
            if (ReferenceEquals(_info, value))
                return;
            _info = value;
            OnPropertyChanged(nameof(ModelNameText));
            OnPropertyChanged(nameof(SerialNumberText));
            OnPropertyChanged(nameof(CurrentVersionText));
        }
    }

    public string ModelNameText => Info.ModelName;

    public string SerialNumberText => Info.SerialNumber;

    // ---- 펌웨어 버전 ----

    /// <summary>비교 기준 현재 버전 — F/W 버전(PRD §9 #13 확정). <b>비교 기준을 바꾸는 지점은 여기 하나.</b></summary>
    internal string? ComparisonCurrentVersion => Info.FirmwareVersion;

    /// <summary>칩 왼쪽(현재 F/W 버전).</summary>
    public string CurrentVersionText => ReaderUpdateMessages.FormatVersion(ComparisonCurrentVersion);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpToDateDetail))]
    private string _latestVersionText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewVersionCountText))]
    private int _newVersionCount;

    public string NewVersionCountText => $"새 버전 {NewVersionCount}개";

    public string UpToDateDetail => ReaderUpdateMessages.UpToDateDetail(_versions?.LatestVersion ?? string.Empty);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LatestEntry))]
    [NotifyPropertyChangedFor(nameof(OlderEntries))]
    [NotifyPropertyChangedFor(nameof(HasOlderEntries))]
    private IReadOnlyList<ReaderUpdateEntryViewModel> _entries = Array.Empty<ReaderUpdateEntryViewModel>();

    public ReaderUpdateEntryViewModel? LatestEntry => Entries.Count > 0 ? Entries[0] : null;

    public IReadOnlyList<ReaderUpdateEntryViewModel> OlderEntries => Entries.Skip(1).Take(MaxOlderEntries).ToArray();

    public bool HasOlderEntries => Entries.Count > 1;

    /// <summary>화면에 안 보이는 서버 내역 수(전체 - 보이는 새 버전). 이전 버전도 포함된다 — 하향을 고를 수 있게 전체 내역 창으로 보낸다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHiddenEntries))]
    [NotifyPropertyChangedFor(nameof(HiddenEntriesText))]
    [NotifyPropertyChangedFor(nameof(FullHistoryLinkText))]
    [NotifyPropertyChangedFor(nameof(ShowsUpToDateHistoryLink))]
    [NotifyCanExecuteChangedFor(nameof(OpenFullHistoryCommand))]
    private int _hiddenEntryCount;

    public bool HasHiddenEntries => HiddenEntryCount > 0;

    public string HiddenEntriesText => HiddenEntryCount > 0 ? $"외 {HiddenEntryCount}개 버전" : string.Empty;

    public string FullHistoryLinkText => _allEntries.Count > 0 ? $"전체 내역 보기 (총 {_allEntries.Count}개) ›" : string.Empty;

    // ---- 상태 블록 ----

    public bool ShowsVersionChip => ContentState is ReaderUpdateWindowState.Loading or ReaderUpdateWindowState.Available;

    public bool ShowsHistory => ContentState is ReaderUpdateWindowState.Loading or ReaderUpdateWindowState.Available;

    public bool ShowsSkeleton => ContentState == ReaderUpdateWindowState.Loading;

    public bool ShowsInput => ContentState is ReaderUpdateWindowState.Available or ReaderUpdateWindowState.UpToDate;

    public bool ShowsLatestLink => ContentState == ReaderUpdateWindowState.Available;

    public bool ShowsUpToDateBlock => ContentState == ReaderUpdateWindowState.UpToDate;

    /// <summary>최신 상태에서도 서버 내역(이전 버전)을 볼 수 있게 최신 블록 아래 "전체 내역 보기" 링크(하향 허용 — PRD §5.2).</summary>
    public bool ShowsUpToDateHistoryLink => ContentState == ReaderUpdateWindowState.UpToDate && _allEntries.Count > 0;

    public bool ShowsErrorBlock => ContentState == ReaderUpdateWindowState.LoadFailed;

    /// <summary>업데이트 버튼(오류면 숨김 — "다시 시도"가 대신).</summary>
    public bool ShowsUpdateButton => ContentState is ReaderUpdateWindowState.Loading or ReaderUpdateWindowState.Available or ReaderUpdateWindowState.UpToDate;

    [ObservableProperty]
    private string _errorTitle = string.Empty;

    /// <summary>코드 앞 글("서버 응답: " / "리더기 응답: ").</summary>
    [ObservableProperty]
    private string _errorCodeLabel = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorCode))]
    private string? _errorCode;

    public bool HasErrorCode => !string.IsNullOrEmpty(ErrorCode);

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string _errorHint = string.Empty;

    public string UpToDateTitle => ReaderUpdateMessages.UpToDateTitle;

    // ===================== 입력칸 =====================

    [ObservableProperty]
    private string _inputText = string.Empty;

    [ObservableProperty]
    private ReaderUpdateInputStatus _inputStatus = ReaderUpdateInputStatus.NotReady;

    [ObservableProperty]
    private string _inputMessage = string.Empty;

    /// <summary>안내 색 — 앱 업데이트와 같은 열거형(공유 스타일 <c>UpdateInputMessageTextStyle</c>이 이 값을 본다).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInputError))]
    private UpdateInputMessageKind _inputMessageKind;

    public bool IsInputError => InputMessageKind == UpdateInputMessageKind.Error;

    public string InputHint => ContentState == ReaderUpdateWindowState.UpToDate
        ? ReaderUpdateMessages.UpToDateInputHint
        : _versions is null ? string.Empty : "예) " + _versions.LatestVersion;

    public string InputSectionNote => ContentState == ReaderUpdateWindowState.UpToDate ? ReaderUpdateMessages.UpToDateInputSectionNote : string.Empty;

    public bool CanUpdate =>
        (State == ReaderUpdateWindowState.Available || State == ReaderUpdateWindowState.UpToDate) && _validatedTarget is not null;

    [ObservableProperty]
    private ReaderUpdateProgressViewModel? _progress;

    partial void OnInputTextChanged(string value) => Validate();

    // ===================== 불러오기 =====================

    /// <summary>창을 열 때·다시 시도 — 서버 ①②만(리더기 정보는 이미 있다). 진행 중이면 다시 부르지 않는다. 창이 닫힌 뒤 결과는 버린다.</summary>
    public Task LoadAsync() => RunLoadAsync(recheckReader: false);

    /// <summary>
    /// 불러오기 본체. <paramref name="recheckReader"/>면 `CKMOD`부터(업데이트 성공 뒤 재조회와 그 실패 뒤 다시 시도 — F/W가 바뀌었으므로 현재 버전을
    /// 리더기에서 다시 읽는다). 재확인 실패는 서버 실패와 같은 <see cref="ReaderUpdateWindowState.LoadFailed"/>(다시 시도 가능)로 둔다 — 창을 닫지 않는다.
    /// </summary>
    private async Task RunLoadAsync(bool recheckReader)
    {
        if (_loadInProgress || _closed || State == ReaderUpdateWindowState.Updating)
            return;

        _loadInProgress = true;
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        CancellationToken ct = _loadCts.Token;
        try
        {
            ResetLoaded();
            State = ReaderUpdateWindowState.Loading;
            Validate();

            if (recheckReader)
            {
                ReaderFirmwareInfoResult check;
                try
                {
                    // 재부팅 대기와 같은 반복 조회(3초 간격·최대 60초, 2026-12-10) — 성공 직후에는 첫 시도에 끝난다.
                    check = await _service.WaitForReaderAsync(ct);
                }
                catch (Exception ex)
                {
                    FileLogger.Error(LogCategory.Reader, $"[리더기{ReaderNumber} 업데이트 창] 재확인 CKMOD 예외 — {ex.GetType().Name}: {ex.Message}");
                    check = new ReaderFirmwareInfoResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse, ex.GetType().Name), null);
                }

                if (_closed || check.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.Cancelled)
                    return;

                if (!check.Outcome.IsSuccess || check.Info is null)
                {
                    ApplyReaderRecheckFailure(check.Outcome, notSupported: false);
                    return;
                }

                Info = check.Info;
                _restartPending = false;
                if (!check.Info.SupportsXmodem)
                {
                    // 업데이트한 F/W가 XMODEM을 지원하지 않게 된 경우(드묾) — 서버 조회 없이 멈춘다.
                    ApplyReaderRecheckFailure(check.Outcome, notSupported: true);
                    return;
                }
            }

            _retryRechecksReader = false;

            ReaderFirmwareVersionsResult versions;
            try
            {
                versions = await _service.GetVersionsAsync(ct);
            }
            catch (Exception ex)
            {
                FileLogger.Error(LogCategory.Reader, $"[리더기{ReaderNumber} 업데이트 창] 버전 조회 예외 — {ex.GetType().Name}: {ex.Message}");
                versions = new ReaderFirmwareVersionsResult(ReaderFirmwareUpdateOutcome.ServerError(null, null, ex.GetType().Name), null);
            }

            if (_closed || versions.Outcome.Kind == ReaderFirmwareUpdateOutcomeKind.Cancelled)
                return;

            if (!versions.Outcome.IsSuccess || versions.Versions is null)
            {
                ApplyServerFailure(versions.Outcome);
                return;
            }

            ApplyVersions(versions.Versions);
        }
        finally
        {
            _loadInProgress = false;
        }
    }

    /// <summary>창이 닫힐 때 — 진행 중인 조회 취소, 이후 결과 무시. 업데이트는 진행 중이면 창이 닫히지 않는다.</summary>
    public void OnWindowClosed()
    {
        _closed = true;
        try
        {
            _loadCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ResetLoaded()
    {
        _versions = null;
        _allEntries = Array.Empty<ReaderUpdateEntryViewModel>();
        LatestVersionText = string.Empty;
        NewVersionCount = 0;
        Entries = Array.Empty<ReaderUpdateEntryViewModel>();
        HiddenEntryCount = 0;
        OnPropertyChanged(nameof(FullHistoryLinkText));
        OnPropertyChanged(nameof(InputHint));
        ErrorTitle = string.Empty;
        ErrorCodeLabel = string.Empty;
        ErrorCode = null;
        ErrorMessage = string.Empty;
        ErrorHint = string.Empty;
    }

    /// <summary>업데이트 성공 뒤 재조회의 `CKMOD` 실패 — 다시 시도는 `CKMOD`부터(<see cref="_retryRechecksReader"/>).</summary>
    private void ApplyReaderRecheckFailure(ReaderFirmwareUpdateOutcome outcome, bool notSupported)
    {
        _retryRechecksReader = true;
        if (_restartPending && !notSupported)
        {
            ApplyRestartTexts();
        }
        else if (notSupported)
        {
            ErrorTitle = ReaderUpdateMessages.NotSupportedTitle;
            ErrorCodeLabel = string.Empty;
            ErrorCode = null;
            ErrorMessage = ReaderUpdateMessages.NotSupportedBody;
        }
        else
        {
            ErrorTitle = ReaderUpdateMessages.ReaderErrorTitle;
            if (outcome.Kind == ReaderFirmwareUpdateOutcomeKind.ReaderRejected)
            {
                ErrorCodeLabel = ReaderUpdateMessages.ReaderCodeLabel;
                ErrorCode = outcome.ResponseCode;
                ErrorMessage = string.Empty;
            }
            else
            {
                ErrorCodeLabel = string.Empty;
                ErrorCode = null;
                ErrorMessage = ReaderUpdateMessages.ReaderNoResponseBody;
            }
        }
        ErrorHint = ReaderUpdateMessages.ReaderErrorHint;
        FileLogger.Warn(LogCategory.Reader,
            $"[리더기{ReaderNumber} 업데이트 창] 성공 뒤 리더기 재확인 실패 — {(notSupported ? "XMODEM 미지원" : outcome.ToString())}");
        State = ReaderUpdateWindowState.LoadFailed;
        Validate();
    }

    /// <summary>
    /// 업데이트는 끝났지만 재부팅 대기 시간 안에 리더기가 응답하지 않음(2026-12-10 사용자 확정) — 알림창 없이 창 안 오류 블록 + [다시 시도]/[닫기].
    /// 다시 시도는 같은 반복 조회(<see cref="IReaderFirmwareUpdateService.WaitForReaderAsync"/>) 뒤 서버 ①②.
    /// </summary>
    private void ApplyRestartNoResponse(ReaderFirmwareUpdateOutcome outcome)
    {
        ResetLoaded();
        _restartPending = true;
        _retryRechecksReader = true;
        ApplyRestartTexts();
        FileLogger.Warn(LogCategory.Reader, $"[리더기{ReaderNumber} 업데이트 창] 업데이트 완료, 재부팅 대기 시간 초과 — {outcome}");
        State = ReaderUpdateWindowState.LoadFailed;
        Validate();
    }

    private void ApplyRestartTexts()
    {
        ErrorTitle = ReaderUpdateMessages.RestartNoResponseTitle;
        ErrorCodeLabel = string.Empty;
        ErrorCode = null;
        ErrorMessage = ReaderUpdateMessages.RestartNoResponseBody;
        ErrorHint = ReaderUpdateMessages.ReaderErrorHint;
    }

    private void ApplyServerFailure(ReaderFirmwareUpdateOutcome outcome)
    {
        ErrorTitle = ReaderUpdateMessages.ServerErrorTitle;
        if (outcome.IsNetworkError)
        {
            // 서버 연결 실패(시간 초과·연결 불가, 계약 C29) — 앱 업데이트 창 오류 상태와 같은 두 줄, 응답코드 없음.
            ErrorCodeLabel = string.Empty;
            ErrorCode = null;
            ErrorMessage = ReaderUpdateMessages.NetworkErrorBody;
            ErrorHint = ReaderUpdateMessages.NetworkErrorHint;
        }
        else
        {
            ErrorCodeLabel = ReaderUpdateMessages.ServerCodeLabel;
            ErrorCode = outcome.ResponseCode;
            ErrorMessage = string.IsNullOrWhiteSpace(outcome.Message)
                ? (string.IsNullOrEmpty(outcome.ResponseCode) ? ReaderUpdateMessages.ServerErrorWithoutMessage : string.Empty)
                : ReaderUpdateEntryViewModel.Sanitize(outcome.Message);
            ErrorHint = ReaderUpdateMessages.ServerErrorHint;
        }
        FileLogger.Warn(LogCategory.Reader, $"[리더기{ReaderNumber} 업데이트 창] 버전 확인 실패 — {outcome}");
        State = ReaderUpdateWindowState.LoadFailed;
        Validate();
    }

    private void ApplyVersions(ReaderFirmwareVersions versions)
    {
        _versions = versions;
        string latest = versions.LatestVersion;
        LatestVersionText = ReaderUpdateMessages.FormatVersion(latest);
        string? current = ComparisonCurrentVersion;

        // 서버 내역 전부(최신순) — 전체 내역 창. 화면 첫 줄은 현재보다 새 버전만 최대 3개.
        _allEntries = versions.Entries
            .Select(e => new ReaderUpdateEntryViewModel(e.Version, e.Summary, e.Detail, e.Version == latest))
            .ToArray();
        ReaderUpdateEntryViewModel[] newer = _allEntries.Where(e => CompareVersions(e.Version, current) > 0).ToArray();
        Entries = newer.Take(MaxVisibleEntries).ToArray();
        NewVersionCount = newer.Length;
        HiddenEntryCount = Math.Max(0, _allEntries.Count - Entries.Count);
        OnPropertyChanged(nameof(FullHistoryLinkText));
        OnPropertyChanged(nameof(UpToDateDetail));
        OnPropertyChanged(nameof(InputHint));

        bool hasNewer = CompareVersions(latest, current) > 0;
        FileLogger.Info(LogCategory.Reader,
            $"[리더기{ReaderNumber} 업데이트 창] 버전 확인 — 현재 F/W {current}, 최신 {latest}, 내역 {_allEntries.Count}건 → {(hasNewer ? "새 버전 있음" : "최신")}");

        State = hasNewer ? ReaderUpdateWindowState.Available : ReaderUpdateWindowState.UpToDate;
        OnPropertyChanged(nameof(ShowsUpToDateHistoryLink));
        string initial = hasNewer ? latest : string.Empty;
        if (InputText == initial)
            Validate();
        else
            InputText = initial;
    }

    // ===================== 비교·검증 (한 곳) =====================

    /// <summary>
    /// 두 버전의 앞뒤(양수 = <paramref name="a"/>가 더 새 버전). 형식이 서버팀 확정 전이라(PRD §9 #13 — 지금은 F/W 4자리 숫자) 둘 다 같은 길이의 숫자면
    /// 숫자 순서, 아니면 서버 내역의 순서(최신순 — 앞일수록 새 버전)로 판정한다. 어느 쪽도 정할 수 없으면 0. <b>앞뒤 판정은 여기 하나.</b>
    /// </summary>
    internal int CompareVersions(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            return 0;
        if (string.Equals(a, b, StringComparison.Ordinal))
            return 0;
        if (a!.Length == b!.Length && a.All(char.IsDigit) && b.All(char.IsDigit))
            return Math.Sign(string.CompareOrdinal(a, b));

        IReadOnlyList<ReaderFirmwareVersionEntry> list = _versions?.Entries ?? Array.Empty<ReaderFirmwareVersionEntry>();
        int ia = IndexOf(list, a);
        int ib = IndexOf(list, b);
        if (ia < 0 || ib < 0)
            return 0;
        return Math.Sign(ib - ia);
    }

    private static int IndexOf(IReadOnlyList<ReaderFirmwareVersionEntry> list, string version)
    {
        for (int i = 0; i < list.Count; i++)
            if (string.Equals(list[i].Version, version, StringComparison.Ordinal))
                return i;
        return -1;
    }

    /// <summary>
    /// 입력칸 검증(PRD §5.2, 계약 C25 — 앱 업데이트와 같은 규칙) — 빈 값 / 숫자 4자리 아님 / 최신 초과 / 현재와 같음 / 하향(경고, 허용) / 최신 / 그 밖 상향.
    /// 서버 내역 일치는 보지 않는다(운영 서버 ②는 현재보다 높은 버전만 주므로 하향 버전이 내역에 없다 — 없는 버전은 ③에서 서버가 거절).
    /// 내역 카드 선택 표시도 여기서 함께 정한다.
    /// </summary>
    internal void Validate()
    {
        string text = (InputText ?? string.Empty).Trim();
        foreach (ReaderUpdateEntryViewModel entry in Entries)
            entry.IsSelected = text.Length > 0 && string.Equals(entry.Version, text, StringComparison.Ordinal);

        ReaderUpdateInputStatus status;
        UpdateInputMessageKind kind;
        string message;
        string? target = null;
        string? current = ComparisonCurrentVersion;
        bool ready = _versions is not null && current is not null
            && (State is ReaderUpdateWindowState.Available or ReaderUpdateWindowState.UpToDate or ReaderUpdateWindowState.Updating);

        if (!ready)
        {
            status = ReaderUpdateInputStatus.NotReady;
            kind = UpdateInputMessageKind.None;
            message = string.Empty;
        }
        else if (text.Length == 0)
        {
            status = ReaderUpdateInputStatus.Empty;
            bool upToDate = State == ReaderUpdateWindowState.UpToDate;
            kind = upToDate ? UpdateInputMessageKind.None : UpdateInputMessageKind.Error;
            message = upToDate ? string.Empty : ReaderUpdateMessages.InputEmpty;
        }
        else if (!(text.Length == 4 && text.All(c => c >= '0' && c <= '9')))
        {
            status = ReaderUpdateInputStatus.InvalidFormat;
            kind = UpdateInputMessageKind.Error;
            message = ReaderUpdateMessages.InputInvalidFormat;
        }
        else if (CompareVersions(text, _versions!.LatestVersion) > 0)
        {
            status = ReaderUpdateInputStatus.AboveLatest;
            kind = UpdateInputMessageKind.Error;
            message = ReaderUpdateMessages.InputAboveLatest(_versions.LatestVersion);
        }
        else if (string.Equals(text, current, StringComparison.Ordinal))
        {
            status = ReaderUpdateInputStatus.SameAsCurrent;
            kind = UpdateInputMessageKind.Error;
            message = ReaderUpdateMessages.InputSameAsCurrent;
        }
        else if (CompareVersions(text, current) < 0)
        {
            status = ReaderUpdateInputStatus.Downgrade;
            kind = UpdateInputMessageKind.Warning;
            message = ReaderUpdateMessages.InputDowngrade(current!);
            target = text;
        }
        else if (string.Equals(text, _versions.LatestVersion, StringComparison.Ordinal))
        {
            status = ReaderUpdateInputStatus.Latest;
            kind = UpdateInputMessageKind.Info;
            message = ReaderUpdateMessages.InputLatest(text);
            target = text;
        }
        else
        {
            status = ReaderUpdateInputStatus.Upgrade;
            kind = UpdateInputMessageKind.Info;
            message = ReaderUpdateMessages.InputUpgrade(text, _versions.LatestVersion);
            target = text;
        }

        _validatedTarget = target;
        InputStatus = status;
        InputMessageKind = kind;
        InputMessage = message;
        OnPropertyChanged(nameof(CanUpdate));
        UpdateCommand.NotifyCanExecuteChanged();
    }

    // ===================== 명령 =====================

    private bool CanRetry() => State == ReaderUpdateWindowState.LoadFailed;

    /// <summary>다시 시도 — 서버 ①②만. 성공 뒤 재조회의 리더기 재확인이 실패했을 때만 `CKMOD`부터.</summary>
    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync() => RunLoadAsync(_retryRechecksReader);

    private bool CanSelectEntry(ReaderUpdateEntryViewModel? entry) =>
        entry is not null && (State == ReaderUpdateWindowState.Available || State == ReaderUpdateWindowState.UpToDate);

    /// <summary>
    /// 내역 줄 클릭 → 입력칸 채움. 이미 선택된 이전 버전 줄을 다시 누르면 상세만 접거나 다시 펼친다(선택·입력칸 그대로, 앱 업데이트와 같은 규칙 —
    /// 2026-12-09 사용자 결정). 최신 카드는 접기 대상이 아니다.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSelectEntry))]
    private void SelectEntry(ReaderUpdateEntryViewModel? entry)
    {
        if (entry is null || !CanSelectEntry(entry))
            return;
        if (entry.IsSelected && !entry.IsLatest)
        {
            entry.IsDetailCollapsed = !entry.IsDetailCollapsed;
            return;
        }
        InputText = entry.Version;
    }

    private bool CanOpenFullHistory() =>
        (State == ReaderUpdateWindowState.Available && HiddenEntryCount > 0)
        || (State == ReaderUpdateWindowState.UpToDate && _allEntries.Count > 0);

    [RelayCommand(CanExecute = nameof(CanOpenFullHistory))]
    private void OpenFullHistory()
    {
        if (!CanOpenFullHistory())
            return;
        var history = new ReaderUpdateHistoryViewModel(ReaderNumber, ComparisonCurrentVersion ?? string.Empty, _allEntries);
        FullHistoryRequested?.Invoke(this, history);
        if (history.ConfirmedVersion is string chosen && (State == ReaderUpdateWindowState.Available || State == ReaderUpdateWindowState.UpToDate))
            InputText = chosen;
    }

    private bool CanResetToLatest() => State == ReaderUpdateWindowState.Available;

    [RelayCommand(CanExecute = nameof(CanResetToLatest))]
    private void ResetToLatest()
    {
        if (_versions is not null)
            InputText = _versions.LatestVersion;
    }

    private bool CanClose() => IsCloseAllowed;

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        if (IsCloseAllowed)
            CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 업데이트 버튼(PRD §5.3~§5.5). 확인창 → 진행 카드 → 서비스 → 진행 카드 닫기 → 결과. 취소는 진행 카드의 취소 버튼이 <see cref="_updateCts"/>를 당긴다
    /// (1·2단계만 — 진행 카드 ViewModel이 게이팅, 서비스도 전송 뒤 취소 무시).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateAsync()
    {
        if (!CanUpdate || _validatedTarget is not string target)
            return;
        string current = ComparisonCurrentVersion ?? string.Empty;
        string modelNameBefore = ModelNameText;
        bool isDowngrade = CompareVersions(target, current) < 0;

        // 키오스크 고유번호(계약 C21, 사용자 확정 2026-12-10 — 앱 업데이트 UpdateWindowViewModel과 같은 기준·문구). 없으면 확인창 없이 Error 알림창.
        string? kioskId;
        try
        {
            kioskId = _readKioskId();
        }
        catch (Exception ex)
        {
            FileLogger.Error(LogCategory.Reader, $"[리더기{ReaderNumber} 업데이트 창] 키오스크 고유번호 읽기 실패 — {ex.GetType().Name}: {ex.Message}");
            kioskId = null;
        }
        if (UpdateIdentity.ToPosUniqueNo(kioskId) is null)
        {
            FileLogger.Warn(LogCategory.Reader, $"[리더기{ReaderNumber} 업데이트 창] 키오스크 고유번호 빈 값 — 업데이트하지 않음(확인창 안 띄움)");
            AlertRequested?.Invoke(this, new AlertMessage(AlertKind.Error, UpdateMessages.NoKioskIdMessage));
            return;
        }

        var question = new ReaderUpdateQuestionEventArgs(ReaderUpdateMessages.ConfirmQuestion(ReaderNumber, target, isDowngrade));
        QuestionRequested?.Invoke(this, question);
        if (!question.Accepted)
        {
            FileLogger.Info(LogCategory.Reader, $"[리더기{ReaderNumber} 업데이트 창] 확인창 아니요 — {target} 업데이트 안 함");
            return;
        }

        ReaderUpdateWindowState resumeState = State;
        State = ReaderUpdateWindowState.Updating;
        _updateCts?.Dispose();
        var cts = new CancellationTokenSource();
        _updateCts = cts;
        var progress = new ReaderUpdateProgressViewModel(ReaderNumber, current, target, () => SafeCancel(cts));
        Progress = progress;
        ProgressWindowRequested?.Invoke(this, EventArgs.Empty);
        FileLogger.Info(LogCategory.Reader,
            $"[리더기{ReaderNumber} 업데이트 창] 업데이트 시작 — F/W {current} → {target}{(isDowngrade ? " (하향)" : string.Empty)}");

        ReaderFirmwareUpdateResult result;
        try
        {
            result = await _service.UpdateAsync(target, progress.ProgressSink, cts.Token);
        }
        catch (Exception ex)
        {
            FileLogger.Error(LogCategory.Reader, $"[리더기{ReaderNumber} 업데이트 창] 업데이트 예외 — {ex.GetType().Name}: {ex.Message}");
            result = new ReaderFirmwareUpdateResult(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.TransferFailed, ex.GetType().Name));
        }

        FileLogger.Info(LogCategory.Reader, $"[리더기{ReaderNumber} 업데이트 창] 업데이트 결과 — {result.Outcome} (F/W {current} → {target})");

        ProgressWindowCloseRequested?.Invoke(this, EventArgs.Empty);
        Progress = null;
        State = resumeState;
        Validate();

        ReaderFirmwareUpdateOutcome outcome = result.Outcome;
        if (outcome.IsSuccess)
        {
            // 계약 C26 — 모델·이전 버전은 업데이트 전 창 상태(CKMOD 결과)에서, 현재 버전은 서비스 결과(재부팅 뒤 리더기 버전)에서.
            // 재조회(RunLoadAsync)가 Info를 바꾸기 전에 알린다.
            string newVersion = result.NewFirmwareVersion ?? target;
            AlertRequested?.Invoke(this, ReaderUpdateMessages.SuccessAlert(
                modelNameBefore, current, newVersion, isDowngrade: CompareVersions(newVersion, current) < 0));
            // 성공 — 업데이트 창 정보 다시 조회(PRD §5.5): F/W가 바뀌었으므로 `CKMOD` + ①②(창 안에서).
            await RunLoadAsync(recheckReader: true);
            return;
        }

        if (outcome.Kind == ReaderFirmwareUpdateOutcomeKind.RestartNoResponse)
        {
            ApplyRestartNoResponse(outcome);
            return;
        }

        string? text = ReaderUpdateMessages.ForOutcome(outcome);
        if (text is not null) // 취소(1·2단계)는 알림 없이 업데이트 창으로(PRD §5.5)
            AlertRequested?.Invoke(this, new AlertMessage(AlertKind.Error, text));
    }

    private static void SafeCancel(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
