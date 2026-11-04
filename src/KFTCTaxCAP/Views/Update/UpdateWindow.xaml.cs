using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KFTCTaxCAP.ViewModels.Alerts;
using KFTCTaxCAP.ViewModels.Update;
using KFTCTaxCAP.Views.Dialogs;

namespace KFTCTaxCAP.Views.Update;

/// <summary>
/// 업데이트 창(7차 범위 Phase 48 P48-2, docs/app_update/PRD.md §5). 동작은 전부 <see cref="UpdateWindowViewModel"/>에 있고, 이 코드비하인드는
/// 창에 묶인 일만 한다 — 창 높이를 작업 영역 안으로 제한, 스켈레톤 반짝임 시작·정지, 알림창·확인창 띄우기, 닫기 처리,
/// 결제 게이트 등록·해제(D12), 로딩창 열기·닫기(D16), 핸드오프 뒤 앱 종료(P48-3).
///
/// <para><b>결제 게이트(D12)</b>: <c>Loaded</c>에서 <see cref="App.SetupScreenGate"/>에 등록하고 <c>Closed</c>에서 한 번만 해제한다
/// (<c>ShopSetupWindow</c>와 같은 이중 등록·해제 방지). 로딩창 구간에도 이 창은 닫지 않고(숨기지도 않음 — 모달 창을 숨기면 ShowDialog가
/// 끝나 버린다) 로딩창이 Topmost로 위를 덮는다. 그래서 창을 연 순간부터 창을 닫거나 업데이트로 앱이 끝날 때까지 결제는 <c>E03</c>이다.</para>
/// </summary>
public partial class UpdateWindow : Window
{
    private const string AlertCaption = "KFTCTaxCAP";

    private readonly TranslateTransform _shimmerShift;
    private bool _shimmerRunning;

    /// <summary>게이트 등록 여부 — 등록·해제 짝을 한 번씩만(Loaded 재진입·Closed 중복에도 카운터가 새지 않게).</summary>
    private bool _registeredInGate;

    /// <summary>
    /// 핸드오프 성공으로 앱 종료를 요청했는가(CP1 메인 지적). 그 뒤 Application.Shutdown이 이 창을 닫아도 게이트를 해제하지 않는다 —
    /// 창 Closed는 <c>App.OnExit</c>의 <c>PosServer.Stop()</c>보다 먼저 오므로, 해제하면 그 틈에 들어온 결제 요청을 받아 버린다.
    /// 프로세스가 곧 끝나므로 카운터가 남는 것은 의미가 없다.
    /// </summary>
    private bool _shutdownRequested;

    /// <summary>지금 떠 있는 로딩창(업데이트 중에만).</summary>
    private UpdateProgressWindow? _progressWindow;

    public UpdateWindow(UpdateWindowViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        _shimmerShift = new TranslateTransform(-1, 0);
        ApplyShimmerBrush(CreateShimmerBrush(_shimmerShift));
        DataContext = ViewModel;

        ViewModel.AlertRequested += ViewModel_AlertRequested;
        ViewModel.QuestionRequested += ViewModel_QuestionRequested;
        ViewModel.CloseRequested += ViewModel_CloseRequested;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.ProgressWindowRequested += ViewModel_ProgressWindowRequested;
        ViewModel.ProgressWindowCloseRequested += ViewModel_ProgressWindowCloseRequested;
        ViewModel.ShutdownRequested += ViewModel_ShutdownRequested;
        ViewModel.FullHistoryRequested += ViewModel_FullHistoryRequested;

        Loaded += UpdateWindow_Loaded;
        SizeChanged += UpdateWindow_SizeChanged;
        Closing += UpdateWindow_Closing;
        Closed += UpdateWindow_Closed;
    }

    public UpdateWindowViewModel ViewModel { get; }

    private void UpdateWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_registeredInGate)
        {
            App.SetupScreenGate.Register();
            _registeredInGate = true;
        }

        ApplyWorkAreaLimit();

        UpdateShimmer();

        // 창을 열면 바로 ①②(PRD §5.1) — 실패는 ViewModel이 오류 상태로 바꾼다(예외를 밖으로 던지지 않음).
        _ = ViewModel.LoadAsync();
    }

    /// <summary>창 높이 = 작업 영역 안(PRD §5.6). 넘치는 만큼은 DockPanel 채움 칸(내역)만 줄어 스크롤된다.</summary>
    private void ApplyWorkAreaLimit()
    {
        Rect workArea = SystemParameters.WorkArea;
        double margin = TryFindResource("UpdateWindowWorkAreaMargin") is double m ? m : 0;
        MaxHeight = Math.Max(200, workArea.Height - margin * 2);
        KeepInsideWorkArea();
    }

    private void UpdateWindow_SizeChanged(object sender, SizeChangedEventArgs e) => KeepInsideWorkArea();

    /// <summary>내용이 바뀌어 창이 커졌을 때(불러오는 중 → 새 버전) 아래가 화면 밖으로 나가지 않게 위로 올린다.</summary>
    private void KeepInsideWorkArea()
    {
        if (!IsLoaded)
            return;
        Rect workArea = SystemParameters.WorkArea;
        if (Top + ActualHeight > workArea.Bottom)
            Top = Math.Max(workArea.Top, workArea.Bottom - ActualHeight);
        if (Top < workArea.Top)
            Top = workArea.Top;
        if (Left + ActualWidth > workArea.Right)
            Left = Math.Max(workArea.Left, workArea.Right - ActualWidth);
        if (Left < workArea.Left)
            Left = workArea.Left;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UpdateWindowViewModel.ShowsSkeleton))
            UpdateShimmer();
    }

    /// <summary>스켈레톤이 보일 때만 반짝임을 돌린다(시안 1.4초). 창이 닫히면 <see cref="StopShimmer"/>.</summary>
    private void UpdateShimmer()
    {
        if (ViewModel.ShowsSkeleton && IsLoaded)
        {
            if (_shimmerRunning)
                return;
            var animation = new DoubleAnimation(-1, 1, new Duration(TimeSpan.FromSeconds(1.4)))
            {
                RepeatBehavior = RepeatBehavior.Forever,
            };
            _shimmerShift.BeginAnimation(TranslateTransform.XProperty, animation);
            _shimmerRunning = true;
        }
        else
        {
            StopShimmer();
        }
    }

    private void StopShimmer()
    {
        _shimmerShift.BeginAnimation(TranslateTransform.XProperty, null);
        _shimmerRunning = false;
    }

    /// <summary>
    /// 스켈레톤 반짝임 브러시(시안 .sk — 바탕 → 밝은 띠 → 바탕). 고정되지 않은 인스턴스여야 <paramref name="shift"/>를 애니메이션할 수 있다.
    /// 색은 Colors.xaml 토큰에서 읽는다.
    /// </summary>
    /// <summary>스켈레톤 막대(Tag="Skeleton")에 반짝임 브러시를 직접 넣는다(스타일·템플릿을 거치면 봉인된다).</summary>
    private void ApplyShimmerBrush(Brush brush)
    {
        foreach (Border bar in FindSkeletonBars(this))
            bar.Background = brush;
    }

    private static IEnumerable<Border> FindSkeletonBars(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject node)
                continue;
            if (node is Border border && Equals(border.Tag, "Skeleton"))
                yield return border;
            foreach (Border nested in FindSkeletonBars(node))
                yield return nested;
        }
    }

    private LinearGradientBrush CreateShimmerBrush(TranslateTransform shift)
    {
        Color baseColor = (Color)FindResource("UpdateSkeletonColor");
        Color highlight = (Color)FindResource("UpdateSkeletonHighlightColor");
        return new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            RelativeTransform = shift,
            GradientStops =
            {
                new GradientStop(baseColor, 0),
                new GradientStop(baseColor, 0.3),
                new GradientStop(highlight, 0.5),
                new GradientStop(baseColor, 0.7),
                new GradientStop(baseColor, 1),
            },
        };
    }

    private void ViewModel_AlertRequested(object? sender, AlertMessage m) =>
        AlertDialog.Show(this, m.Text, AlertCaption, m.Kind);

    /// <summary>확인창(D15) — 예/아니요를 동기로 돌려준다(ViewModel 계약: 처리기가 <see cref="UpdateQuestionEventArgs.Accepted"/>를 채움).</summary>
    private void ViewModel_QuestionRequested(object? sender, UpdateQuestionEventArgs e) =>
        e.Accepted = AlertDialog.Show(this, e.Text, AlertCaption, AlertKind.Question, AlertButtons.YesNo) == AlertResult.Yes;

    private void ViewModel_CloseRequested(object? sender, EventArgs e) => Close();

    /// <summary>"전체 내역 보기"(PRD §5.6) — 전체 내역 창을 이 창 위에 모달로 띄운다. 결과(확정한 버전)는 ViewModel이 창이 닫힌 뒤 읽는다.</summary>
    private void ViewModel_FullHistoryRequested(object? sender, UpdateHistoryViewModel history) =>
        new UpdateHistoryWindow(history) { Owner = this }.ShowDialog();

    /// <summary>
    /// 업데이트 버튼 → 확인 "예" 뒤(PRD §5.4-4) — 로딩창을 띄운다. 소유자 없이 Topmost·화면 중앙(모달인 이 창에 묶이지 않게). 이 창은 그대로
    /// 두고 입력만 막는다(뒤에서 입력값이 바뀌지 않게 — D16 "입력값 유지").
    /// </summary>
    private void ViewModel_ProgressWindowRequested(object? sender, EventArgs e)
    {
        if (ViewModel.Progress is null)
            return;
        _progressWindow?.CloseFromCode();
        _progressWindow = new UpdateProgressWindow(ViewModel.Progress);
        RootCard.IsEnabled = false;
        _progressWindow.Show();
    }

    /// <summary>실패(D16) — 로딩창을 닫고 이 창을 다시 앞으로. 이어서 ViewModel이 Error 알림을 올리면 owner는 이 창이다.</summary>
    private void ViewModel_ProgressWindowCloseRequested(object? sender, EventArgs e)
    {
        CloseProgressWindow();
        RootCard.IsEnabled = true;
        Activate();
    }

    private void CloseProgressWindow()
    {
        _progressWindow?.CloseFromCode();
        _progressWindow = null;
    }

    /// <summary>
    /// 핸드오프 성공 — 로딩창 exe가 준비됐으니 UI 스레드에서 앱을 끝낸다(Phase 47 인계: 엔진은 앱을 끄지 않는다). 로딩창은 닫지 않는다 —
    /// Application.Shutdown이 창들을 닫는다(Shutdown 중에는 Closing의 Cancel이 무시되는 것을 확인함, P48-3).
    /// </summary>
    private void ViewModel_ShutdownRequested(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => ViewModel_ShutdownRequested(sender, e)));
            return;
        }

        _shutdownRequested = true;
        Application.Current?.Shutdown();
    }

    /// <summary>업데이트 중(로딩창 표시 중)에는 X·Alt+F4로도 닫히지 않는다.</summary>
    private void UpdateWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!ViewModel.IsCloseAllowed)
            e.Cancel = true;
    }

    private void UpdateWindow_Closed(object? sender, EventArgs e)
    {
        if (_registeredInGate && !_shutdownRequested)
        {
            App.SetupScreenGate.Unregister();
            _registeredInGate = false;
        }

        CloseProgressWindow();
        StopShimmer();
        ViewModel.OnWindowClosed();
        ViewModel.AlertRequested -= ViewModel_AlertRequested;
        ViewModel.QuestionRequested -= ViewModel_QuestionRequested;
        ViewModel.CloseRequested -= ViewModel_CloseRequested;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.ProgressWindowRequested -= ViewModel_ProgressWindowRequested;
        ViewModel.ProgressWindowCloseRequested -= ViewModel_ProgressWindowCloseRequested;
        ViewModel.ShutdownRequested -= ViewModel_ShutdownRequested;
        ViewModel.FullHistoryRequested -= ViewModel_FullHistoryRequested;
    }
}
