using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Update;

namespace KFTCTaxCAP.ViewModels.Update;

/// <summary>로딩창 4단계 중 한 단계의 상태(지난 단계 체크 / 현재 단계 맥박 / 아직).</summary>
public enum UpdateStepState
{
    Pending,
    Current,
    Done,
}

/// <summary>로딩창 단계 표시기의 점 하나(시안 ③ A안).</summary>
public sealed partial class UpdateStepViewModel : ObservableObject
{
    internal UpdateStepViewModel(int number, string label)
    {
        Number = number;
        Label = label;
    }

    /// <summary>1~4.</summary>
    public int Number { get; }

    public string Label { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDone))]
    [NotifyPropertyChangedFor(nameof(IsCurrent))]
    private UpdateStepState _state;

    public bool IsDone => State == UpdateStepState.Done;

    public bool IsCurrent => State == UpdateStepState.Current;
}

/// <summary>
/// 업데이트 로딩창(A안) ViewModel(docs/app_update/PRD.md §5.5·§5.6·§6.4, development_plan.md 계약 C7). 엔진 진행 단계
/// (<see cref="UpdateStage"/>)를 4단계로 묶는다 — <c>CheckingVersion</c> → 1 버전 확인, <c>Downloading</c> → 2 내려받기(%·MB, 전체를 모르면
/// 흐르는 막대), <c>Verifying</c>·<c>Preparing</c>·<c>StartingInstall</c> → 3 설치(흐르는 막대), 4 다시 시작은 로딩창 exe 구간
/// (<see cref="EnterRestartStage"/> — 갤러리·Phase 49용).
///
/// <para><b>스레드</b>: 엔진은 진행률을 백그라운드 스레드에서 동기로 보고한다(<c>UpdateEngine.InlineProgress</c>). 이 객체의
/// <see cref="ProgressSink"/>(<see cref="IProgress{T}"/>)를 엔진에 그대로 넘기면 되고, 만든 스레드의 <see cref="SynchronizationContext"/>(UI 스레드에서 만들면 WPF
/// 디스패처 문맥)로 <c>Post</c>해 속성을 갱신한다 — WPF 타입(<c>Dispatcher</c>)을 참조하지 않는다. 문맥이 없으면(하네스 콘솔 스레드)
/// 그 자리에서 갱신한다. <c>Post</c>는 순서를 지키므로 단계가 뒤바뀌지 않는다.</para>
/// </summary>
public sealed partial class UpdateProgressViewModel : ObservableObject
{
    public const string TitleUpdating = "프로그램을 업데이트하고 있습니다";
    public const string TitleChecking = "새 버전이 있는지 확인하고 있습니다";

    /// <summary>부제 뒷부분(View가 목표 버전만 굵게 이어 붙일 때 쓴다).</summary>
    public const string SubtitleUpdatingSuffix = " · 잠시 후 자동으로 다시 시작됩니다";

    public const string CaptionChecking = "업데이트 서버에 확인하는 중";
    public const string CaptionDownloading = "업데이트 파일을 내려받는 중";
    public const string CaptionInstalling = "새 버전을 설치하는 중";
    public const string CaptionRestarting = "프로그램을 다시 시작하는 중";

    public const string FooterWait = "잠시만 기다려 주세요.";
    public const string FooterNoPayment = "업데이트하는 동안에는 결제를 받을 수 없습니다.";
    public const string FooterDoNotTurnOff = "컴퓨터를 끄거나 프로그램을 실행하지 마세요.";

    private const double BytesPerMegabyte = 1024d * 1024d;
    private const double BytesPerKilobyte = 1024d;

    private readonly SynchronizationContext? _context;
    private RtmsVersion? _target;

    /// <param name="current">현재(실행 중) 버전.</param>
    /// <param name="target">목표 버전. 모르면 null(자동 업데이트의 버전 확인 단계 — 첫 <c>Downloading</c> 보고의 목표로 채운다).</param>
    /// <param name="context">갱신을 넘길 문맥. 생략하면 만든 스레드의 <see cref="SynchronizationContext.Current"/>.</param>
    internal UpdateProgressViewModel(RtmsVersion current, RtmsVersion? target, SynchronizationContext? context = null)
    {
        Current = current;
        _target = target;
        _context = context ?? SynchronizationContext.Current;
        Steps = new[]
        {
            new UpdateStepViewModel(1, "버전 확인"),
            new UpdateStepViewModel(2, "내려받기"),
            new UpdateStepViewModel(3, "설치"),
            new UpdateStepViewModel(4, "다시 시작"),
        };
        ApplyStep(1);
    }

    internal RtmsVersion Current { get; }

    internal RtmsVersion? Target => _target;

    /// <summary>단계 표시기 4개(버전 확인 → 내려받기 → 설치 → 다시 시작).</summary>
    public IReadOnlyList<UpdateStepViewModel> Steps { get; }

    /// <summary>현재 단계 번호 1~4.</summary>
    [ObservableProperty]
    private int _currentStep;

    /// <summary>제목 — 목표를 알면 "프로그램을 업데이트하고 있습니다", 모르면(자동, 버전 확인) "새 버전이 있는지 확인하고 있습니다".</summary>
    public string Title => _target.HasValue ? TitleUpdating : TitleChecking;

    /// <summary>부제 전체 문자열.</summary>
    public string Subtitle => _target.HasValue
        ? $"{CurrentVersionText} → {TargetVersionText}{SubtitleUpdatingSuffix}"
        : $"현재 {CurrentVersionText} · 확인이 끝나면 바로 시작됩니다";

    /// <summary><c>Ver 1.0.1</c>(부제 조각 — 시안은 목표 쪽만 굵게).</summary>
    public string CurrentVersionText => "Ver " + Current.ToDisplay();

    /// <summary><c>Ver 1.0.4</c>. 목표를 모르면 빈 문자열.</summary>
    public string TargetVersionText => _target.HasValue ? "Ver " + _target.Value.ToDisplay() : string.Empty;

    public bool HasTarget => _target.HasValue;

    /// <summary>흐르는 막대(진행률을 모름) — 1·3·4단계, 2단계에서 전체 크기를 모를 때.</summary>
    [ObservableProperty]
    private bool _isIndeterminate = true;

    /// <summary>진행 막대 채움 0~100(내려받기, 전체를 알 때).</summary>
    [ObservableProperty]
    private double _percent;

    /// <summary><c>42%</c>. 진행률을 모르면 빈 문자열.</summary>
    [ObservableProperty]
    private string _percentText = string.Empty;

    /// <summary><c>8.1 / 19.2 MB</c>(전체를 모르면 <c>8.1 MB</c>). 내려받기가 아니면 빈 문자열.</summary>
    [ObservableProperty]
    private string _sizeText = string.Empty;

    /// <summary>막대 아래 왼쪽 설명.</summary>
    [ObservableProperty]
    private string _caption = string.Empty;

    /// <summary>카드 아래 안내(ⓘ 아이콘은 View).</summary>
    [ObservableProperty]
    private string _footer = string.Empty;

    /// <summary>엔진에 넘길 진행률 받이(<see cref="Report"/>로 이어짐).</summary>
    internal IProgress<UpdateProgress> ProgressSink => _sink ??= new Sink(this);

    private IProgress<UpdateProgress>? _sink;

    /// <summary>엔진 진행률 — 어느 스레드에서 와도 된다.</summary>
    internal void Report(UpdateProgress value)
    {
        if (value is null)
            return;
        if (_context is null || SynchronizationContext.Current == _context)
        {
            Apply(value);
            return;
        }

        _context.Post(state => Apply((UpdateProgress)state!), value);
    }

    /// <summary>4단계 "다시 시작"(로딩창 exe 구간 — 갤러리·Phase 49가 쓴다). 호출한 스레드에서 바로 갱신한다.</summary>
    public void EnterRestartStage() => ApplyStep(4);

    /// <summary>진행률 한 건 적용(문맥 스레드). 하네스는 문맥 없이 이 경로를 그대로 탄다.</summary>
    internal void Apply(UpdateProgress value)
    {
        if (_target is null && value.TargetVerCode is not null && RtmsVersion.TryParseCode(value.TargetVerCode, out RtmsVersion target))
        {
            _target = target;
            OnPropertyChanged(nameof(Target));
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Subtitle));
            OnPropertyChanged(nameof(TargetVersionText));
            OnPropertyChanged(nameof(HasTarget));
            ApplyStep(CurrentStep); // 안내 문구가 목표 유무에 따라 다르다
        }

        int step = StepFor(value.Stage);
        if (step != CurrentStep)
            ApplyStep(step);

        if (value.Stage == UpdateStage.Downloading)
            ApplyBytes(value.ReceivedBytes, value.TotalBytes);
    }

    /// <summary>엔진 단계 → 표시 단계(계약 C7).</summary>
    internal static int StepFor(UpdateStage stage) =>
        stage switch
        {
            UpdateStage.CheckingVersion => 1,
            UpdateStage.Downloading => 2,
            _ => 3, // Verifying·Preparing·StartingInstall
        };

    private void ApplyStep(int step)
    {
        CurrentStep = step;
        foreach (UpdateStepViewModel s in Steps)
            s.State = s.Number < step ? UpdateStepState.Done : s.Number == step ? UpdateStepState.Current : UpdateStepState.Pending;

        Caption = step switch
        {
            1 => CaptionChecking,
            2 => CaptionDownloading,
            3 => CaptionInstalling,
            _ => CaptionRestarting,
        };
        Footer = step >= 3 ? FooterDoNotTurnOff : _target.HasValue ? FooterNoPayment : FooterWait;

        // 내려받기가 아닌 단계는 흐르는 막대 + 숫자 없음. 내려받기 진입 시점에는 바이트 보고 전까지 흐르는 막대.
        IsIndeterminate = true;
        Percent = 0;
        PercentText = string.Empty;
        SizeText = string.Empty;
    }

    private void ApplyBytes(long? received, long? total)
    {
        long got = Math.Max(0, received ?? 0);
        if (total is long all && all > 0)
        {
            double pct = Math.Min(100d, Math.Floor(got * 100d / all));
            IsIndeterminate = false;
            Percent = pct;
            PercentText = pct.ToString("0", CultureInfo.InvariantCulture) + "%";
            SizeText = FormatSize(got, all);
        }
        else
        {
            IsIndeterminate = true;
            Percent = 0;
            PercentText = string.Empty;
            SizeText = got > 0 ? FormatSize(got, null) : string.Empty;
        }
    }

    /// <summary>
    /// 용량 표시(2026-11-03 사용자 결정) — 기준 크기(전체, 모르면 받은 크기)를 KB로 반올림한 값이 1024 미만이면 KB 정수(<c>20 / 40 KB</c>),
    /// 그 이상이면 MB 소수 1자리(<c>8.1 / 19.2 MB</c>). 반올림 뒤로 판정하는 것은 1,048,575바이트처럼 "1024 KB"가 되는 경우를 MB로 보내려는 것
    /// (Phase 48 CP2 L-4). 받은 크기는 내림(다 받기 전에 전체와 같은 숫자가 되지 않게), 전체는 반올림.
    /// </summary>
    internal static string FormatSize(long received, long? total)
    {
        long basis = total ?? received;
        if (Math.Round(basis / BytesPerKilobyte, MidpointRounding.AwayFromZero) < 1024)
        {
            string got = Math.Floor(received / BytesPerKilobyte).ToString("0", CultureInfo.InvariantCulture);
            return total is long all
                ? $"{got} / {Math.Round(all / BytesPerKilobyte, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture)} KB"
                : got + " KB";
        }

        return total is long allMb
            ? $"{FormatMegabytes(received)} / {FormatMegabytes(allMb)} MB"
            : FormatMegabytes(received) + " MB";
    }

    internal static string FormatMegabytes(long bytes) =>
        (bytes / BytesPerMegabyte).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>
    /// 엔진에 넘기는 진행률 받이(CP1 L-4). 내려받기 바이트 보고는 조각(80KB)마다 와서 큰 파일이면 수천 번이 된다 — UI 스레드로 넘기는 것은
    /// 마지막 반영 뒤 <see cref="MinPostInterval"/>이 지났거나 %가 바뀌었을 때, 그리고 마지막(받은 = 전체)일 때만 한다. 단계가 바뀌는 보고와
    /// 내려받기가 아닌 보고는 항상 넘긴다. 엔진은 한 스레드에서 차례로 보고하지만 잠금으로 감싸 둔다.
    /// </summary>
    private sealed class Sink : IProgress<UpdateProgress>
    {
        private readonly UpdateProgressViewModel _owner;
        private readonly Func<long> _nowTicks;
        private readonly object _gate = new();
        private UpdateStage? _lastStage;
        private long _lastPostTicks = long.MinValue;
        private int _lastPercent = -1;

        internal Sink(UpdateProgressViewModel owner, Func<long>? nowTicks = null)
        {
            _owner = owner;
            _nowTicks = nowTicks ?? (() => System.Diagnostics.Stopwatch.GetTimestamp() * TimeSpan.TicksPerSecond / System.Diagnostics.Stopwatch.Frequency);
        }

        internal int Forwarded { get; private set; }

        public void Report(UpdateProgress value)
        {
            if (value is null)
                return;
            lock (_gate)
            {
                if (!ShouldForward(value))
                    return;
                Forwarded++;
            }
            _owner.Report(value);
        }

        private bool ShouldForward(UpdateProgress value)
        {
            long now = _nowTicks();
            bool stageChanged = _lastStage != value.Stage;
            _lastStage = value.Stage;

            if (value.Stage != UpdateStage.Downloading || stageChanged)
            {
                Remember(now, value);
                return true;
            }

            long got = value.ReceivedBytes ?? 0;
            bool complete = value.TotalBytes is long all && all > 0 && got >= all;
            int percent = value.TotalBytes is long t && t > 0 ? (int)Math.Min(100, got * 100 / t) : -1;
            bool due = now - _lastPostTicks >= MinPostInterval.Ticks;
            if (complete || due || percent != _lastPercent)
            {
                Remember(now, value);
                return true;
            }
            return false;
        }

        private void Remember(long now, UpdateProgress value)
        {
            _lastPostTicks = now;
            _lastPercent = value.TotalBytes is long t && t > 0 ? (int)Math.Min(100, (value.ReceivedBytes ?? 0) * 100 / t) : -1;
        }
    }

    /// <summary>내려받기 진행률을 UI로 넘기는 최소 간격(CP1 L-4).</summary>
    internal static readonly TimeSpan MinPostInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>자체 검사용 — 시계를 주입한 받이(운영은 <see cref="ProgressSink"/>).</summary>
    internal IProgress<UpdateProgress> CreateSinkForTest(Func<long> nowTicks) => new Sink(this, nowTicks);

    /// <summary>자체 검사용 — 받이가 실제로 넘긴 보고 수.</summary>
    internal static int ForwardedCount(IProgress<UpdateProgress> sink) => sink is Sink s ? s.Forwarded : -1;
}
