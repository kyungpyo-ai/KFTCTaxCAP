using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services;
using KFTCTaxCAP.Services.Diagnostics;
using KFTCTaxCAP.Services.Settings;
using KFTCTaxCAP.Services.Update;
using KFTCTaxCAP.ViewModels.Alerts;

namespace KFTCTaxCAP.ViewModels.Update;

/// <summary>업데이트 창 상태(계약 C6).</summary>
public enum UpdateWindowState
{
    /// <summary>①② 진행 중 — 스켈레톤.</summary>
    Loading,

    /// <summary>새 버전 있음(<c>latestProgVerCode</c> &gt; 현재).</summary>
    Available,

    /// <summary>이미 최신 — 하향 입력만 가능, 입력칸 비어 있음.</summary>
    UpToDate,

    /// <summary>①② 실패 — "버전 정보를 가져오지 못했습니다" + 다시 시도.</summary>
    Error,

    /// <summary>업데이트 버튼 뒤 엔진 실행 중(로딩창 표시 중).</summary>
    Updating,
}

/// <summary>입력칸 검증 결과(PRD §5.3, 계약 C6 — 순서대로 판정).</summary>
public enum UpdateInputStatus
{
    /// <summary>버전 정보를 아직 받지 못함(불러오는 중·오류).</summary>
    NotReady,

    Empty,

    InvalidFormat,

    /// <summary>최신 초과 — 막음.</summary>
    AboveLatest,

    /// <summary>현재와 같음 — 막음(D13).</summary>
    SameAsCurrent,

    /// <summary>하향 — 경고, 허용.</summary>
    Downgrade,

    /// <summary>최신 버전.</summary>
    Latest,

    /// <summary>현재 초과·최신 미만.</summary>
    Upgrade,
}

/// <summary>입력칸 아래 안내 색(View가 정보 파랑 / 경고 주황 / 오류 빨강으로 바꾼다).</summary>
public enum UpdateInputMessageKind
{
    None,
    Info,
    Warning,
    Error,
}

/// <summary>예/아니오 질문(확인창, D15). View가 알림창(Question, YesNo)을 띄우고 <see cref="Accepted"/>를 동기로 채운다.</summary>
public sealed class UpdateQuestionEventArgs : EventArgs
{
    public UpdateQuestionEventArgs(string text) => Text = text;

    /// <summary>알림창 문구("첫 줄 = 제목, 나머지 = 본문").</summary>
    public string Text { get; }

    /// <summary>"예"면 true. 처리기가 없거나 채우지 않으면 false(진행 안 함).</summary>
    public bool Accepted { get; set; }
}

/// <summary>
/// 업데이트 창 ViewModel(docs/app_update/PRD.md §3.2·§5.1~§5.4·§7, development_plan.md 계약 C6·C8·D10~D17). WPF 타입을 참조하지 않는다 —
/// 알림·질문·로딩창 열기/닫기·창 닫기·앱 종료는 전부 이벤트로 View에 알린다.
///
/// <para><b>토큰 시점(PRD §3.2)</b>: 창을 열 때 <see cref="LoadAsync"/>가 ①② 조회 함수를 부르고, 그 안의 토큰은 지역 변수로만 쓴다(이 객체는
/// 토큰을 들고 있지 않다). 업데이트 버튼은 엔진을 <see cref="UpdateTarget.Specific"/>(입력 버전)로 실행해 엔진이 ①을 새로 발급한다.</para>
/// <para><b>업데이트 순서(계약 C6·PRD §5.4)</b>: 키오스크 고유번호 → 진행 중 거래 → 확인창 → <see cref="UpdateWindowState.Updating"/> + 로딩창 → 엔진
/// (지정 버전, <c>relaunchInTray=false</c> — D11) → <c>HandedOff</c>면 앱 종료 요청 / 실패면 로딩창 닫기 + 원래 상태 복귀(입력값 유지) + Error 알림(D16).
/// 성공 판정은 <see cref="UpdateRunResult.Kind"/>·<see cref="RtmsOutcome.IsSuccess"/>로만 한다.</para>
/// <para><b>입력 검증</b>은 이 클래스 한 곳(<see cref="Validate"/>)이고 버전 해석·비교는 <see cref="RtmsVersion"/>만 쓴다.</para>
/// </summary>
public sealed partial class UpdateWindowViewModel : ObservableObject
{
    /// <summary>내역에 보이는 최대 개수(PRD §5.2 "최근 3개").</summary>
    public const int MaxVisibleEntries = 3;

    private readonly Func<CancellationToken, Task<RtmsResult<VersionResponse>>> _queryVersion;
    private readonly Func<bool> _isPaymentInProgress;
    private readonly Func<string?> _readKioskId;
    private readonly Func<UpdateTarget, bool, IProgress<UpdateProgress>, CancellationToken, Task<UpdateRunResult>> _runEngine;

    private CancellationTokenSource? _loadCts;
    private bool _loadInProgress;
    private bool _closed;
    private RtmsVersion? _latest;
    private RtmsVersion? _validatedTarget;

    /// <param name="current">현재(실행 중) 버전.</param>
    /// <param name="queryVersion">①→② 조회(토큰은 함수 안 지역 변수). 운영: <see cref="DefaultQueryVersionAsync"/>.</param>
    /// <param name="isPaymentInProgress">진행 중 거래 판정(운영: 결제 큐 <c>IsProcessing</c> — View가 넘긴다).</param>
    /// <param name="readKioskId">키오스크 고유번호 읽기. 운영: <see cref="DefaultReadKioskId"/>.</param>
    /// <param name="runEngine">엔진 실행(목표, 트레이 재실행 여부, 진행률, 취소). 운영: <see cref="DefaultRunEngineAsync"/>.</param>
    internal UpdateWindowViewModel(
        RtmsVersion current,
        Func<CancellationToken, Task<RtmsResult<VersionResponse>>> queryVersion,
        Func<bool> isPaymentInProgress,
        Func<string?> readKioskId,
        Func<UpdateTarget, bool, IProgress<UpdateProgress>, CancellationToken, Task<UpdateRunResult>> runEngine)
    {
        Current = current;
        _queryVersion = queryVersion ?? throw new ArgumentNullException(nameof(queryVersion));
        _isPaymentInProgress = isPaymentInProgress ?? throw new ArgumentNullException(nameof(isPaymentInProgress));
        _readKioskId = readKioskId ?? throw new ArgumentNullException(nameof(readKioskId));
        _runEngine = runEngine ?? throw new ArgumentNullException(nameof(runEngine));
    }

    // ===================== 운영 기본 팩토리 =====================

    /// <summary>
    /// 운영 ViewModel — 현재 버전은 <see cref="AppVersionInfo.AppVersion"/>, ①②·고유번호·엔진은 운영 기본값. 진행 중 거래 판정은
    /// <c>App.PaymentQueue</c>(WPF <c>Application</c> 쪽)에 있으므로 View가 넘긴다(이 폴더는 <c>App</c>을 참조하지 않는다).
    /// </summary>
    internal static UpdateWindowViewModel CreateDefault(Func<bool> isPaymentInProgress)
    {
        if (!RtmsVersion.TryFromAppVersion(AppVersionInfo.AppVersion, out RtmsVersion current))
            throw new InvalidOperationException($"앱 버전 '{AppVersionInfo.AppVersion}'을 RTMS 버전으로 바꿀 수 없음(PRD §2 제약)");
        return new UpdateWindowViewModel(
            current,
            ct => DefaultQueryVersionAsync(current, ct),
            isPaymentInProgress,
            DefaultReadKioskId,
            DefaultRunEngineAsync);
    }

    /// <summary>운영 ①→②. 주소는 <see cref="RtmsEndpoint.Resolve(string?)"/>(VAN Mode + 개발용 덮어쓰기). 토큰은 이 함수의 지역 변수로만.</summary>
    internal static async Task<RtmsResult<VersionResponse>> DefaultQueryVersionAsync(RtmsVersion current, CancellationToken ct)
    {
        ShopSettings settings = new ShopSettingsService().Load();
        var client = new RtmsClient(RtmsEndpoint.Resolve(settings.VanMode));
        RtmsResult<TokenResponse> token = await client.IssueTokenAsync(ct).ConfigureAwait(false);
        if (token.Value is null)
            return RtmsResult<VersionResponse>.Failed(token.Outcome);
        return await client.GetVersionAsync(token.Value.Token, current.ToCode(), ct).ConfigureAwait(false);
    }

    /// <summary>운영 키오스크 고유번호(가맹점 설정).</summary>
    internal static string? DefaultReadKioskId() => new ShopSettingsService().Load().KioskId;

    /// <summary>
    /// 운영 엔진(<see cref="UpdateEngine.CreateDefault"/>, 실행마다 새로 — ①을 새로 발급한다). 시작 경로는 수동(계약 C24 — 새 앱이 카드 대신 알림창).
    /// </summary>
    internal static Task<UpdateRunResult> DefaultRunEngineAsync(
        UpdateTarget target, bool relaunchInTray, IProgress<UpdateProgress> progress, CancellationToken ct) =>
        UpdateEngine.CreateDefault().RunAsync(target, relaunchInTray, progress, ct, UpdateTrigger.Manual);

    // ===================== 이벤트 (View에 알리는 것) =====================

    /// <summary>알림창(5차 <see cref="AlertMessage"/> 패턴).</summary>
    public event EventHandler<AlertMessage>? AlertRequested;

    /// <summary>확인창(예/아니오). View가 동기로 <see cref="UpdateQuestionEventArgs.Accepted"/>를 채운다.</summary>
    public event EventHandler<UpdateQuestionEventArgs>? QuestionRequested;

    /// <summary>로딩창 열기 — 보일 ViewModel은 <see cref="Progress"/>.</summary>
    public event EventHandler? ProgressWindowRequested;

    /// <summary>로딩창 닫기(실패 — 업데이트 창으로 복귀).</summary>
    public event EventHandler? ProgressWindowCloseRequested;

    /// <summary>앱 종료 요청(<c>HandedOff</c>) — UI 스레드에서 올라온다(이 객체를 만든 스레드의 문맥으로 이어짐).</summary>
    public event EventHandler? ShutdownRequested;

    /// <summary>창 닫기(닫기 버튼).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// 전체 내역 창 열기(PRD §5.6 "전체 내역 창") — View가 <see cref="UpdateHistoryViewModel"/>로 모달 창을 띄우고 닫힐 때까지 기다린다(동기).
    /// 돌아오면 이 객체가 <see cref="UpdateHistoryViewModel.ConfirmedVersion"/>으로 입력칸을 채운다(업데이트는 시작하지 않음).
    /// </summary>
    public event EventHandler<UpdateHistoryViewModel>? FullHistoryRequested;

    // ===================== 표시 값 =====================

    internal RtmsVersion Current { get; }

    internal RtmsVersion? Latest => _latest;

    public string WindowTitle => UpdateMessages.WindowTitle;

    /// <summary><c>Ver 1.0.1</c>.</summary>
    public string CurrentVersionText => "Ver " + Current.ToDisplay();

    /// <summary><c>x.y.z</c>(현재).</summary>
    public string CurrentVersionDisplay => Current.ToDisplay();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    [NotifyPropertyChangedFor(nameof(IsAvailable))]
    [NotifyPropertyChangedFor(nameof(IsUpToDate))]
    [NotifyPropertyChangedFor(nameof(IsError))]
    [NotifyPropertyChangedFor(nameof(IsUpdating))]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    [NotifyPropertyChangedFor(nameof(IsCloseAllowed))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResetToLatestCommand))]
    [NotifyCanExecuteChangedFor(nameof(SelectEntryCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenFullHistoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    private UpdateWindowState _state = UpdateWindowState.Loading;

    public bool IsLoading => State == UpdateWindowState.Loading;
    public bool IsAvailable => State == UpdateWindowState.Available;
    public bool IsUpToDate => State == UpdateWindowState.UpToDate;
    public bool IsError => State == UpdateWindowState.Error;
    public bool IsUpdating => State == UpdateWindowState.Updating;

    /// <summary>닫기 허용(업데이트 중에는 막는다 — X·Alt+F4도 View가 이 값을 본다).</summary>
    public bool IsCloseAllowed => State != UpdateWindowState.Updating;

    /// <summary>머리 부제.</summary>
    public string Subtitle => State == UpdateWindowState.Loading ? UpdateMessages.SubtitleLoading : UpdateMessages.SubtitleDefault;

    /// <summary><c>Ver 1.0.4</c>. 받기 전이면 빈 문자열.</summary>
    [ObservableProperty]
    private string _latestVersionText = string.Empty;

    /// <summary><c>x.y.z</c>(최신). 받기 전이면 빈 문자열.</summary>
    [ObservableProperty]
    private string _latestVersionDisplay = string.Empty;

    /// <summary>현재보다 높은 내역 수(시안 "새 버전 3개").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewVersionCountText))]
    private int _newVersionCount;

    public string NewVersionCountText => $"새 버전 {NewVersionCount}개";

    /// <summary>내역 최근 3개(현재보다 높은 버전, 내림차순, 맨 위 최신) — <see cref="LatestEntry"/> + <see cref="OlderEntries"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LatestEntry))]
    [NotifyPropertyChangedFor(nameof(OlderEntries))]
    [NotifyPropertyChangedFor(nameof(HasOlderEntries))]
    private IReadOnlyList<UpdateEntryViewModel> _entries = Array.Empty<UpdateEntryViewModel>();

    /// <summary>최신 버전 카드(A안 — 크게, 상세 전부). 내역이 없으면 null.</summary>
    public UpdateEntryViewModel? LatestEntry => Entries.Count > 0 ? Entries[0] : null;

    /// <summary>"함께 적용되는 이전 버전" 한 줄 행 — 최근 3개 중 나머지 최대 <see cref="MaxOlderEntries"/>개.</summary>
    public IReadOnlyList<UpdateEntryViewModel> OlderEntries => Entries.Skip(1).Take(MaxOlderEntries).ToArray();

    public bool HasOlderEntries => Entries.Count > 1;

    /// <summary>이전 버전 한 줄 행 최대 개수(최근 3개 = 최신 1 + 이전 2).</summary>
    public const int MaxOlderEntries = MaxVisibleEntries - 1;

    /// <summary>새 버전 전부(내림차순) — 전체 내역 창에 넘긴다.</summary>
    private IReadOnlyList<UpdateEntryViewModel> _allNewer = Array.Empty<UpdateEntryViewModel>();

    /// <summary>3개를 넘어 숨긴 내역 수(D14).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHiddenEntries))]
    [NotifyPropertyChangedFor(nameof(HiddenEntriesText))]
    [NotifyPropertyChangedFor(nameof(FullHistoryLinkText))]
    [NotifyCanExecuteChangedFor(nameof(OpenFullHistoryCommand))]
    private int _hiddenEntryCount;

    public bool HasHiddenEntries => HiddenEntryCount > 0;

    /// <summary>"외 N개 버전"(D14). 없으면 빈 문자열.</summary>
    public string HiddenEntriesText => HiddenEntryCount > 0 ? $"외 {HiddenEntryCount}개 버전" : string.Empty;

    /// <summary>"전체 내역 보기 (총 M개) ›"(숨긴 버전이 있을 때만, PRD §5.6). 없으면 빈 문자열.</summary>
    public string FullHistoryLinkText => HiddenEntryCount > 0 ? $"전체 내역 보기 (총 {_allNewer.Count}개) ›" : string.Empty;

    /// <summary>최신 상태 아래 줄 — <c>Ver 1.0.4 · 업데이트할 새 버전이 없습니다.</c>(시안 ②).</summary>
    public string UpToDateDetail => $"{LatestVersionText} · 업데이트할 새 버전이 없습니다.";

    /// <summary>입력칸 오른쪽 안내 — 새 버전: <c>예) 1.0.4</c>, 최신: "비워 두면 업데이트하지 않습니다"(시안 ①②).</summary>
    public string InputHint => ContentState == UpdateWindowState.UpToDate
        ? UpdateMessages.UpToDateInputHint
        : _latest.HasValue ? "예) " + _latest.Value.ToDisplay() : string.Empty;

    // 오류 상태(①② 실패) — 시안 ②: "서버 응답: <code>320</code> 프로그램 버전 정보 없음" + "잠시 후 다시 시도해 주세요."

    public string ErrorTitle => UpdateMessages.LoadErrorTitle;

    /// <summary>거절일 때 서버 <c>respCode</c>(그 밖 null) — View가 "서버 응답: " 뒤에 코드 모양으로 보인다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorRespCode))]
    private string? _errorRespCode;

    public bool HasErrorRespCode => !string.IsNullOrEmpty(ErrorRespCode);

    /// <summary>오류 설명 — 거절: 정리된 <c>respMessage</c>, 형식 오류: "서버 응답을 해석할 수 없습니다.", 네트워크: "서버에 연결하지 못했습니다."</summary>
    [ObservableProperty]
    private string _errorMessage = string.Empty;

    /// <summary>오류 아래 안내 줄.</summary>
    [ObservableProperty]
    private string _errorHint = string.Empty;

    // ===================== 입력칸 =====================

    /// <summary>업데이트할 버전 입력(<c>x.y.z</c>). 바뀔 때마다 <see cref="Validate"/>.</summary>
    [ObservableProperty]
    private string _inputText = string.Empty;

    [ObservableProperty]
    private UpdateInputStatus _inputStatus = UpdateInputStatus.NotReady;

    /// <summary>입력칸 아래 안내 한 줄(없으면 빈 문자열).</summary>
    [ObservableProperty]
    private string _inputMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInputError))]
    private UpdateInputMessageKind _inputMessageKind;

    /// <summary>입력칸 빨간 테두리(시안 <c>.bad</c>).</summary>
    public bool IsInputError => InputMessageKind == UpdateInputMessageKind.Error;

    /// <summary>업데이트 버튼 활성(입력 검증 통과 + 새 버전/최신 상태).</summary>
    public bool CanUpdate =>
        (State == UpdateWindowState.Available || State == UpdateWindowState.UpToDate) && _validatedTarget.HasValue;

    /// <summary>로딩창 ViewModel(<see cref="UpdateWindowState.Updating"/> 동안만).</summary>
    [ObservableProperty]
    private UpdateProgressViewModel? _progress;

    partial void OnInputTextChanged(string value) => Validate();

    /// <summary>
    /// 창 안에 보일 내용의 상태 — <see cref="State"/>와 같되, <see cref="UpdateWindowState.Updating"/> 동안에는 직전 상태
    /// (새 버전/최신)를 유지한다. 로딩창이 떠 있는 동안·실패 복귀 때 업데이트 창 배치가 바뀌지 않게 하려는 View용 값이다.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsVersionChip))]
    [NotifyPropertyChangedFor(nameof(ShowsHistory))]
    [NotifyPropertyChangedFor(nameof(ShowsSkeleton))]
    [NotifyPropertyChangedFor(nameof(ShowsInput))]
    [NotifyPropertyChangedFor(nameof(ShowsLatestLink))]
    [NotifyPropertyChangedFor(nameof(ShowsUpToDateBlock))]
    [NotifyPropertyChangedFor(nameof(ShowsErrorBlock))]
    [NotifyPropertyChangedFor(nameof(InputHint))]
    [NotifyPropertyChangedFor(nameof(InputSectionNote))]
    private UpdateWindowState _contentState = UpdateWindowState.Loading;

    /// <summary>"업데이트할 버전" 섹션 오른쪽 보조 문구(최신 상태만 — 시안 ②).</summary>
    public string InputSectionNote => ContentState == UpdateWindowState.UpToDate ? UpdateMessages.UpToDateInputSectionNote : string.Empty;

    /// <summary>버전 요약 칩(불러오는 중·새 버전).</summary>
    public bool ShowsVersionChip => ContentState is UpdateWindowState.Loading or UpdateWindowState.Available;

    /// <summary>"업데이트 내역" 섹션(불러오는 중은 스켈레톤).</summary>
    public bool ShowsHistory => ContentState is UpdateWindowState.Loading or UpdateWindowState.Available;

    public bool ShowsSkeleton => ContentState == UpdateWindowState.Loading;

    /// <summary>"업데이트할 버전" 섹션(새 버전·최신).</summary>
    public bool ShowsInput => ContentState is UpdateWindowState.Available or UpdateWindowState.UpToDate;

    /// <summary>"최신 버전으로" 링크·"예) x.y.z" 힌트(새 버전만).</summary>
    public bool ShowsLatestLink => ContentState == UpdateWindowState.Available;

    /// <summary>"최신 버전을 사용 중입니다" 블록.</summary>
    public bool ShowsUpToDateBlock => ContentState == UpdateWindowState.UpToDate;

    /// <summary>"버전 정보를 가져오지 못했습니다" 블록(+ 다시 시도 버튼).</summary>
    public bool ShowsErrorBlock => ContentState == UpdateWindowState.Error;

    partial void OnStateChanged(UpdateWindowState value)
    {
        if (value != UpdateWindowState.Updating)
            ContentState = value;
        OnPropertyChanged(nameof(CanUpdate));
        OnPropertyChanged(nameof(InputHint));
    }

    partial void OnLatestVersionTextChanged(string value) => OnPropertyChanged(nameof(UpToDateDetail));

    // ===================== 불러오기(①②) =====================

    /// <summary>
    /// 창을 열 때·다시 시도 — ①→② 조회 후 상태 결정. 진행 중이면 다시 부르지 않는다(재진입 막기). 창이 닫힌 뒤 도착한 결과는 버린다.
    /// </summary>
    public async Task LoadAsync()
    {
        if (_loadInProgress || _closed || State == UpdateWindowState.Updating)
            return;

        _loadInProgress = true;
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        CancellationToken ct = _loadCts.Token;
        try
        {
            ResetLoaded();
            State = UpdateWindowState.Loading;

            RtmsResult<VersionResponse> result;
            try
            {
                result = await _queryVersion(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                FileLogger.Error(LogCategory.Update, $"[업데이트 창] 버전 조회 예외 — {ex.GetType().Name}: {ex.Message}");
                if (!_closed)
                    ApplyLoadFailure(RtmsOutcome.NetworkError($"{ex.GetType().Name}: {ex.Message}"));
                return;
            }

            if (_closed)
                return;

            if (result.Outcome.IsSuccess && result.Value is VersionResponse version)
                ApplyVersion(version);
            else
                ApplyLoadFailure(result.Outcome);
        }
        finally
        {
            _loadInProgress = false;
        }
    }

    /// <summary>창이 닫힐 때(View의 <c>Closed</c>) — 진행 중인 ①② 취소, 이후 결과 무시.</summary>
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

    private bool CanRetry() => State == UpdateWindowState.Error;

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync() => LoadAsync();

    private void ResetLoaded()
    {
        _latest = null;
        LatestVersionText = string.Empty;
        LatestVersionDisplay = string.Empty;
        NewVersionCount = 0;
        _allNewer = Array.Empty<UpdateEntryViewModel>();
        Entries = Array.Empty<UpdateEntryViewModel>();
        HiddenEntryCount = 0;
        ErrorRespCode = null;
        ErrorMessage = string.Empty;
        ErrorHint = string.Empty;
    }

    private void ApplyVersion(VersionResponse version)
    {
        RtmsVersion latest = version.LatestVersion;
        _latest = latest;
        LatestVersionText = "Ver " + latest.ToDisplay();
        LatestVersionDisplay = latest.ToDisplay();

        // 정렬은 서버를 믿지 않는다(PRD §3.3) — 내림차순 앞 3개, 나머지는 "외 N개 버전".
        // 새 버전 = 현재보다 높은 버전만(PRD §5.6 "전체 내역 창" — ②의 updateList 중 현재 초과). 서버는 현재 이후만 주지만 다시 거른다.
        IReadOnlyList<UpdateEntry> newestFirst = version.GetUpdatesNewestFirst().Where(e => e.Version > Current).ToArray();
        _allNewer = newestFirst
            .Select(e => new UpdateEntryViewModel(e.Version, e.Summary, e.Detail, e.Version == latest))
            .ToArray();
        Entries = _allNewer.Take(MaxVisibleEntries).ToArray();
        HiddenEntryCount = Math.Max(0, _allNewer.Count - MaxVisibleEntries);
        OnPropertyChanged(nameof(FullHistoryLinkText));
        NewVersionCount = _allNewer.Count;

        bool hasNewer = latest > Current;
        FileLogger.Info(LogCategory.Update,
            $"[업데이트 창] 버전 확인 — 현재 {Current.ToDisplay()}, 최신 {latest.ToDisplay()}, 내역 {newestFirst.Count}건 → {(hasNewer ? "새 버전 있음" : "최신")}");

        // 상태를 먼저 바꾸고 입력을 채운다(검증이 상태에 따라 빈 값 안내를 달리한다).
        State = hasNewer ? UpdateWindowState.Available : UpdateWindowState.UpToDate;
        string initial = hasNewer ? latest.ToDisplay() : string.Empty;
        if (InputText == initial)
            Validate();
        else
            InputText = initial;
    }

    private void ApplyLoadFailure(RtmsOutcome outcome)
    {
        switch (outcome.Kind)
        {
            case RtmsOutcomeKind.Rejected:
                ErrorRespCode = outcome.RespCode;
                ErrorMessage = string.IsNullOrWhiteSpace(outcome.RespMessage) ? string.Empty : outcome.RespMessage!;
                ErrorHint = UpdateMessages.RetryLaterHint;
                break;
            case RtmsOutcomeKind.NetworkError:
            case RtmsOutcomeKind.Timeout:
                ErrorRespCode = null;
                ErrorMessage = UpdateMessages.NetworkErrorTitleLine;
                ErrorHint = UpdateMessages.NetworkErrorHintLine;
                break;
            default: // Malformed(그리고 Success인데 값이 없는 있을 수 없는 경우)
                ErrorRespCode = null;
                ErrorMessage = UpdateMessages.MalformedMessage;
                ErrorHint = UpdateMessages.RetryLaterHint;
                break;
        }

        FileLogger.Warn(LogCategory.Update, $"[업데이트 창] 버전 확인 실패 — {outcome.Kind} respCode={outcome.RespCode ?? "-"}");
        State = UpdateWindowState.Error;
        Validate();
    }

    // ===================== 입력 검증 (한 곳) =====================

    /// <summary>
    /// 입력칸 검증(PRD §5.3, 계약 C6, 시안 ① 스크립트 순서) — 빈 값 / 형식 오류 / 최신 초과 / 현재와 같음 / 하향(경고, 허용) / 최신 / 그 밖 상향.
    /// 빈 값은 새 버전 상태에서는 형식 오류 안내(시안 스크립트), 최신 상태에서는 안내 없음("비워 두면 업데이트하지 않습니다"). 내역 카드 선택 표시도 함께 갱신한다.
    /// </summary>
    internal void Validate()
    {
        string text = (InputText ?? string.Empty).Trim();
        bool parsed = RtmsVersion.TryParseDisplay(text, out RtmsVersion input);

        // 선택 표시와 이전 줄 펼침(= 선택됨)을 여기 한 곳에서 정한다 — 입력값과 같은 버전의 줄만 펼쳐지고 나머지는 접힌다.
        foreach (UpdateEntryViewModel entry in Entries)
            entry.IsSelected = parsed && entry.Version == input;

        UpdateInputStatus status;
        UpdateInputMessageKind kind;
        string message;
        RtmsVersion? target = null;

        if (_latest is not RtmsVersion latest || (State != UpdateWindowState.Available && State != UpdateWindowState.UpToDate && State != UpdateWindowState.Updating))
        {
            status = UpdateInputStatus.NotReady;
            kind = UpdateInputMessageKind.None;
            message = string.Empty;
        }
        else if (text.Length == 0)
        {
            status = UpdateInputStatus.Empty;
            if (State == UpdateWindowState.UpToDate)
            {
                kind = UpdateInputMessageKind.None;
                message = string.Empty;
            }
            else
            {
                kind = UpdateInputMessageKind.Error;
                message = UpdateMessages.InputInvalidFormat;
            }
        }
        else if (!parsed)
        {
            status = UpdateInputStatus.InvalidFormat;
            kind = UpdateInputMessageKind.Error;
            message = UpdateMessages.InputInvalidFormat;
        }
        else if (input > latest)
        {
            status = UpdateInputStatus.AboveLatest;
            kind = UpdateInputMessageKind.Error;
            message = UpdateMessages.InputAboveLatest(latest);
        }
        else if (input == Current)
        {
            status = UpdateInputStatus.SameAsCurrent;
            kind = UpdateInputMessageKind.Error;
            message = UpdateMessages.InputSameAsCurrent;
        }
        else if (input < Current)
        {
            status = UpdateInputStatus.Downgrade;
            kind = UpdateInputMessageKind.Warning;
            message = UpdateMessages.InputDowngrade(Current);
            target = input;
        }
        else if (input == latest)
        {
            status = UpdateInputStatus.Latest;
            kind = UpdateInputMessageKind.Info;
            message = UpdateMessages.InputLatest(latest);
            target = input;
        }
        else
        {
            status = UpdateInputStatus.Upgrade;
            kind = UpdateInputMessageKind.Info;
            message = UpdateMessages.InputUpgrade(input, latest);
            target = input;
        }

        _validatedTarget = target;
        InputStatus = status;
        InputMessageKind = kind;
        InputMessage = message;
        OnPropertyChanged(nameof(CanUpdate));
        UpdateCommand.NotifyCanExecuteChanged();
    }

    // ===================== 명령 =====================

    private bool CanSelectEntry(UpdateEntryViewModel? entry) =>
        entry is not null && (State == UpdateWindowState.Available || State == UpdateWindowState.UpToDate);

    /// <summary>
    /// 내역 카드·이전 버전 줄 클릭 → 그 버전을 입력칸에 채움(PRD §5.3). 선택 표시와 이전 줄 펼침은 입력값에서 <see cref="Validate"/>가 정한다
    /// (선택한 줄만 펼침, 2026-11-04 사용자 결정). 이미 선택된 이전 버전 줄을 다시 누르면 상세만 접거나 다시 펼친다 — 선택·입력칸은 그대로
    /// (2026-12-09 사용자 결정 "펼침과 선택 분리"). 최신 카드는 상세가 늘 펼쳐져 있어 접기 대상이 아니다.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSelectEntry))]
    private void SelectEntry(UpdateEntryViewModel? entry)
    {
        if (entry is null || !CanSelectEntry(entry))
            return;
        if (entry.IsSelected && !entry.IsLatest)
        {
            entry.IsDetailCollapsed = !entry.IsDetailCollapsed;
            return;
        }
        InputText = entry.DisplayVersion;
    }

    private bool CanOpenFullHistory() => State == UpdateWindowState.Available && HiddenEntryCount > 0;

    /// <summary>"전체 내역 보기" — 전체 내역 창(모달)을 띄우고, "Ver x.y.z 선택"으로 확정했으면 입력칸을 그 버전으로 채운다.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenFullHistory))]
    private void OpenFullHistory()
    {
        if (!CanOpenFullHistory())
            return;
        var history = new UpdateHistoryViewModel(Current, _allNewer);
        FullHistoryRequested?.Invoke(this, history);
        if (history.ConfirmedVersion is RtmsVersion chosen && State == UpdateWindowState.Available)
            InputText = chosen.ToDisplay();
    }

    private bool CanResetToLatest() => State == UpdateWindowState.Available;

    /// <summary>"최신 버전으로" — 입력칸을 최신 버전으로 되돌림.</summary>
    [RelayCommand(CanExecute = nameof(CanResetToLatest))]
    private void ResetToLatest()
    {
        if (_latest is RtmsVersion latest)
            InputText = latest.ToDisplay();
    }

    private bool CanClose() => IsCloseAllowed;

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        if (IsCloseAllowed)
            CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 업데이트 버튼(계약 C6·PRD §5.4). 비동기 명령이라 실행 중에는 다시 실행되지 않고(<c>AllowConcurrentExecutions</c> 기본 false),
    /// <see cref="UpdateWindowState.Updating"/> 동안 모든 명령이 꺼진다.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateAsync()
    {
        if (!CanUpdate || _validatedTarget is not RtmsVersion target)
            return;
        bool isDowngrade = target < Current;

        // 1) 키오스크 고유번호(PRD §5.4-1) — 엔진과 같은 기준(UpdateIdentity.ToPosUniqueNo)
        string? kioskId;
        try
        {
            kioskId = _readKioskId();
        }
        catch (Exception ex)
        {
            FileLogger.Error(LogCategory.Update, $"[업데이트 창] 키오스크 고유번호 읽기 실패 — {ex.GetType().Name}: {ex.Message}");
            kioskId = null;
        }
        if (UpdateIdentity.ToPosUniqueNo(kioskId) is null)
        {
            FileLogger.Warn(LogCategory.Update, "[업데이트 창] 키오스크 고유번호 빈 값 — 업데이트하지 않음(PRD §5.4-1)");
            AlertRequested?.Invoke(this, new AlertMessage(AlertKind.Error, UpdateMessages.NoKioskIdMessage));
            return;
        }

        // 2) 진행 중 거래(PRD §5.4-2 — 창을 연 뒤 결제가 시작됐을 수 있음)
        if (_isPaymentInProgress())
        {
            FileLogger.Warn(LogCategory.Update, "[업데이트 창] 결제 진행 중 — 업데이트하지 않음(PRD §5.4-2)");
            AlertRequested?.Invoke(this, new AlertMessage(AlertKind.Warning, UpdateMessages.PaymentInProgressMessage));
            return;
        }

        // 3) 확인창(D15 — 1개, 하향은 첫 줄만 다름)
        var question = new UpdateQuestionEventArgs(UpdateMessages.ConfirmQuestion(target, isDowngrade));
        QuestionRequested?.Invoke(this, question);
        if (!question.Accepted)
        {
            FileLogger.Info(LogCategory.Update, $"[업데이트 창] 확인창 아니요 — {target.ToDisplay()} 업데이트 안 함");
            return;
        }

        // 4) 로딩창 → 엔진(지정 버전 — 엔진이 ①을 새로 발급, D11 일반 모드 재실행)
        UpdateWindowState resumeState = State;
        State = UpdateWindowState.Updating;
        var progress = new UpdateProgressViewModel(Current, target);
        Progress = progress;
        ProgressWindowRequested?.Invoke(this, EventArgs.Empty);
        FileLogger.Info(LogCategory.Update,
            $"[업데이트 창] 업데이트 시작 — {Current.ToDisplay()} → {target.ToDisplay()}{(isDowngrade ? " (하향)" : string.Empty)}");

        UpdateRunResult? result = null;
        try
        {
            result = await _runEngine(UpdateTarget.Specific(target.ToCode()), false, progress.ProgressSink, CancellationToken.None);
        }
        catch (Exception ex)
        {
            FileLogger.Error(LogCategory.Update, $"[업데이트 창] 엔진 예외 — {ex.GetType().Name}: {ex.Message}");
        }

        // 5) 성공 판정은 Kind로만
        if (result is { IsHandedOff: true })
        {
            FileLogger.Info(LogCategory.Update, "[업데이트 창] 핸드오프 완료 — 앱 종료 요청");
            ShutdownRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        // 6) 실패(D16) — 로딩창 닫기 → 원래 상태(입력값 그대로) → Error 알림
        ProgressWindowCloseRequested?.Invoke(this, EventArgs.Empty);
        Progress = null;
        State = resumeState;
        Validate();
        string text = (result is null ? null : UpdateMessages.ForRunResult(result)) ?? UpdateMessages.PrepareFailedMessage;
        AlertRequested?.Invoke(this, new AlertMessage(AlertKind.Error, text));
    }
}
