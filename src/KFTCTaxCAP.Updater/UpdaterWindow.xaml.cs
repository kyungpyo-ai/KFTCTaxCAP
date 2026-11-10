using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace KFTCTaxCAP.Updater;

/// <summary>
/// 로딩창 exe의 창(7차 Phase 49 P49-3, 계약 C14). 사용자가 닫을 수 없다(Alt+F4 포함) — 설치 도중 닫혀 반쯤 바뀐 상태가 생기지 않게(PRD §6.4·§9 #6).
/// 동작 순서가 끝나면 <see cref="CloseByUpdater"/>로만 닫힌다. 개발용 <c>--demo</c>는 <see cref="CloseOnClick"/>로 클릭하면 닫히게 한다.
/// <para>반복 애니메이션 두 가지는 앱 <c>UpdateProgressWindow.xaml.cs</c>와 같은 값·같은 키프레임이다 — ① 현재 단계 맥박 1.0초(공유 브러시 불투명도 +
/// 공유 확대 변환, 현재 단계 고리만 보임) ② 흐르는 막대 1.2초(막대 폭의 35%). 창이 닫히면 멈춘다.</para>
/// </summary>
public partial class UpdaterWindow : Window
{
    // 출처: 앱 Views/Update/UpdateProgressWindow.xaml.cs:18~19 PulseDuration·FlowDuration
    private static readonly Duration PulseDuration = new Duration(TimeSpan.FromSeconds(1.0));
    private static readonly Duration FlowDuration = new Duration(TimeSpan.FromSeconds(1.2));

    /// <summary>흐르는 막대 길이 = 막대 폭의 35%(출처: 앱 UpdateProgressWindow.xaml.cs:22 FlowWidthRatio).</summary>
    private const double FlowWidthRatio = 0.35;

    private bool _allowClose;
    private readonly SolidColorBrush _pulseBrush;
    private readonly ScaleTransform _pulseScale;

    public UpdaterWindow(UpdaterViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        Title = UpdaterTexts.WindowTitle;
        _pulseBrush = new SolidColorBrush((Color)FindResource("Blue500Color")) { Opacity = 0 };
        _pulseScale = new ScaleTransform(0.85, 0.85);
        DataContext = ViewModel;

        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;
        BarTrack.SizeChanged += OnBarTrackSizeChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 확정/흐르는 막대가 바뀌면 흐름을 다시 건다(앱 UpdateProgressWindow.xaml.cs ViewModel_PropertyChanged와 같음 — 계약 C23).
        if (e.PropertyName == nameof(UpdaterViewModel.IsIndeterminate))
            RestartFlow();
    }

    public UpdaterViewModel ViewModel { get; }

    /// <summary>클릭하면 닫힌다(개발용 <c>--demo</c>만 켬). 닫힌 뒤 <paramref name="onClosedByClick"/>를 부른다.</summary>
    public void CloseOnClick(Action onClosedByClick)
    {
        MouseLeftButtonUp += (_, _) =>
        {
            CloseByUpdater();
            onClosedByClick();
        };
        Cursor = Cursors.Hand;
    }

    public void CloseByUpdater()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose) e.Cancel = true;
        base.OnClosing(e);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachPulseRings(this);
        StartPulse();
        RestartFlow();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        StopPulse();
        StopFlow();
        BarTrack.SizeChanged -= OnBarTrackSizeChanged;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        Loaded -= OnLoaded;
    }

    private void OnBarTrackSizeChanged(object sender, SizeChangedEventArgs e) => RestartFlow();

    /// <summary>단계 표시기 템플릿이 만든 맥박 고리(이름 Pulse)에 공유 브러시·변환을 넣는다(템플릿 안 Freezable은 봉인돼 애니메이션 불가).</summary>
    private void AttachPulseRings(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is Ellipse ring && ring.Name == "Pulse")
            {
                ring.Stroke = _pulseBrush;
                ring.RenderTransform = _pulseScale;
            }
            AttachPulseRings(child);
        }
    }

    /// <summary>
    /// 현재 단계 맥박(출처: 앱 UpdateProgressWindow.xaml.cs:99~116 StartPulse — 0~45% 안 보임·0.85배 → 70% 불투명 0.45·1배 → 100% 0·1.12배, 1.0초 반복).
    /// </summary>
    private void StartPulse()
    {
        var opacity = new DoubleAnimationUsingKeyFrames { Duration = PulseDuration, RepeatBehavior = RepeatBehavior.Forever };
        opacity.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
        opacity.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0.45)));
        opacity.KeyFrames.Add(new EasingDoubleKeyFrame(0.45, KeyTime.FromPercent(0.70), new SineEase { EasingMode = EasingMode.EaseInOut }));
        opacity.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1.0), new SineEase { EasingMode = EasingMode.EaseInOut }));

        var scale = new DoubleAnimationUsingKeyFrames { Duration = PulseDuration, RepeatBehavior = RepeatBehavior.Forever };
        scale.KeyFrames.Add(new LinearDoubleKeyFrame(0.85, KeyTime.FromPercent(0)));
        scale.KeyFrames.Add(new LinearDoubleKeyFrame(0.85, KeyTime.FromPercent(0.45)));
        scale.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(0.70), new SineEase { EasingMode = EasingMode.EaseInOut }));
        scale.KeyFrames.Add(new EasingDoubleKeyFrame(1.12, KeyTime.FromPercent(1.0), new SineEase { EasingMode = EasingMode.EaseInOut }));

        _pulseBrush.BeginAnimation(Brush.OpacityProperty, opacity);
        _pulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
        _pulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
    }

    private void StopPulse()
    {
        _pulseBrush.BeginAnimation(Brush.OpacityProperty, null);
        _pulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _pulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    /// <summary>흐르는 막대(출처: 앱 UpdateProgressWindow.xaml.cs:126~144 RestartFlow) — 막대 폭이 정해지거나 바뀔 때·확정/흐르는 막대가 바뀔 때 다시 건다.
    /// 진행률을 모를 때만 돈다(3단계 파일 복사 중·뒤는 확정 막대 — 계약 C23).</summary>
    private void RestartFlow()
    {
        StopFlow();
        if (!IsLoaded || !ViewModel.IsIndeterminate)
            return;

        double trackWidth = BarTrack.ActualWidth;
        if (trackWidth <= 0)
            return;

        double flowWidth = trackWidth * FlowWidthRatio;
        FlowFill.Width = flowWidth;
        var animation = new DoubleAnimation(-flowWidth, trackWidth, FlowDuration)
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        FlowShift.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    private void StopFlow() => FlowShift.BeginAnimation(TranslateTransform.XProperty, null);
}
