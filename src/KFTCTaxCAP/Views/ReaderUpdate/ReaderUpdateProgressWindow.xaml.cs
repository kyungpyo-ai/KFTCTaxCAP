using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using KFTCTaxCAP.Services.Diagnostics;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Animation;
using KFTCTaxCAP.ViewModels.ReaderUpdate;

namespace KFTCTaxCAP.Views.ReaderUpdate;

/// <summary>
/// 리더기 펌웨어 진행 카드(8차 범위 Phase 55, docs/reader_update/PRD.md §5.4). 앱 업데이트 로딩창 코드비하인드의 사본 — 사용자 닫기 막기(Alt+F4,
/// 진행 중 창 닫기 차단 — PRD §5.4), 반복 애니메이션(현재 단계 맥박 1.0초·흐르는 막대 1.2초) 시작·정지. 취소는 창 닫기가 아니라 카드 안 "취소" 버튼
/// (ViewModel <c>CancelCommand</c>, 1·2단계만)이다. 닫기는 <see cref="CloseFromCode"/>로만 한다(리더기 업데이트 창이 결과를 받은 뒤 부른다).
/// </summary>
public partial class ReaderUpdateProgressWindow : Window
{
    private static readonly Duration PulseDuration = new(TimeSpan.FromSeconds(1.0));
    private static readonly Duration FlowDuration = new(TimeSpan.FromSeconds(1.2));

    /// <summary>흐르는 막대 길이 = 막대 폭의 35%(시안 .bar.flow &gt; i width).</summary>
    private const double FlowWidthRatio = 0.35;

    private bool _allowClose;
    private readonly SolidColorBrush _pulseBrush;
    private readonly ScaleTransform _pulseScale;

    public ReaderUpdateProgressWindow(ReaderUpdateProgressViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        _pulseBrush = new SolidColorBrush((Color)FindResource("Blue500Color")) { Opacity = 0 };
        _pulseScale = new ScaleTransform(0.85, 0.85);
        DataContext = ViewModel;

        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        Loaded += ReaderUpdateProgressWindow_Loaded;
        Closing += ReaderUpdateProgressWindow_Closing;
        Closed += ReaderUpdateProgressWindow_Closed;
        BarTrack.SizeChanged += (_, _) => RestartFlow();
    }

    public ReaderUpdateProgressViewModel ViewModel { get; }

    /// <summary>
    /// 프로그램이 진행 카드를 닫는다(업데이트가 끝남 — 업데이트 창 복귀). 사용자 닫기(Alt+F4)는 막혀 있다.
    /// <para><b>소유한 창 먼저 닫기</b>(계약 C28, Phase 58 실기 B1): 전송 중 종료 요청의 경고창(<c>HomeWindow.BlockExitIfFirmwareUpdating</c>, owner = 이 카드)처럼
    /// 이 카드가 소유한 모달 창이 떠 있으면 그 창을 먼저 정상 닫기(<see cref="Window.Close"/> → WM_CLOSE)로 닫는다. 카드만 닫으면 Win32가 소유 창을 WM_DESTROY로만
    /// 없애는데, WPF는 모달 대기 해제(<c>DoDialogHide</c> → <c>_dispatcherFrame.Continue = false</c>)를 WM_CLOSE 경로에서만 해서 그 <c>ShowDialog</c> 프레임이
    /// 영원히 남는다 — 그 아래 업데이트 창·리더기 설정 창의 <c>ShowDialog</c>도 돌아오지 못한다(dotnet/wpf#277).</para>
    /// </summary>
    public void CloseFromCode()
    {
        CloseOwnedWindows();
        _allowClose = true;
        Close();
    }

    private void CloseOwnedWindows()
    {
        // 닫으면 OwnedWindows가 바뀌므로 사본으로 돈다. 소유 창이 또 창을 소유하면 그 창의 닫기가 같은 규칙을 따르지 않으므로 깊은 쪽부터 닫는다.
        foreach (Window owned in OwnedWindows.Cast<Window>().ToArray())
            CloseOwnedTree(owned);
    }

    private static void CloseOwnedTree(Window window)
    {
        foreach (Window child in window.OwnedWindows.Cast<Window>().ToArray())
            CloseOwnedTree(child);
        try
        {
            FileLogger.Info(LogCategory.Ui, $"[리더기 업데이트 진행 카드] 닫기 전에 소유 창 닫음 — {window.GetType().Name} \"{window.Title}\"");
            window.Close();
        }
        catch (InvalidOperationException ex)
        {
            // 이미 닫히는 중인 창 등 — 카드 닫기는 계속한다.
            FileLogger.Warn(LogCategory.Ui, $"[리더기 업데이트 진행 카드] 소유 창 닫기 실패(무시) — {window.GetType().Name}: {ex.Message}");
        }
    }

    private void ReaderUpdateProgressWindow_Loaded(object sender, RoutedEventArgs e)
    {
        AttachPulseRings(this);
        StartPulse();
        RestartFlow();
    }

    /// <summary>진행 중 창 닫기 차단(PRD §5.4) — Alt+F4·작업 관리자 창 닫기 요청을 무시한다.</summary>
    private void ReaderUpdateProgressWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose)
            e.Cancel = true;
    }

    private void ReaderUpdateProgressWindow_Closed(object? sender, EventArgs e)
    {
        StopPulse();
        StopFlow();
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReaderUpdateProgressViewModel.IsIndeterminate))
            RestartFlow();
    }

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
    /// 현재 단계 맥박(시안 @keyframes pulse: 0~45% 안 보임·0.85배 → 70% 불투명 0.45·1배 → 100% 0·1.12배, 1.0초 반복). 고리는 현재 단계에만 보이고
    /// 모든 고리가 같은 브러시·변환을 공유하므로 애니메이션은 한 벌이다.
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

    /// <summary>흐르는 막대(진행률을 모를 때만) — 막대 폭이 정해지거나 바뀔 때·확정/불확정이 바뀔 때 다시 건다.</summary>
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
