using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using KFTCTaxCAP.ViewModels.Alerts;
using KFTCTaxCAP.ViewModels.ReaderUpdate;
using KFTCTaxCAP.Views.Dialogs;

namespace KFTCTaxCAP.Views.ReaderUpdate;

/// <summary>
/// 리더기 펌웨어 업데이트 창(8차 범위 Phase 55, docs/reader_update/PRD.md §5). 동작은 전부 <see cref="ReaderUpdateWindowViewModel"/>에 있고, 이 코드비하인드는
/// 창에 묶인 일만 한다 — 창 높이 제한, 스켈레톤 반짝임, 알림창·확인창, 진행 카드 열기·닫기, 전체 내역 창, 진행 중 닫기 막기(앱 업데이트 창과 같은 패턴).
///
/// <para><b>결제 게이트</b>: 이 창은 리더기 설정 창(이미 <see cref="App.SetupScreenGate"/>에 등록, 모달)이 소유하는 모달이라 따로 등록하지 않는다 — 이 창과
/// 진행 카드가 열린 동안 리더기 설정 창도 열려 있으므로 결제는 <c>E03</c>이다(PRD §5.1, 새 코드 없음).</para>
/// <para><b>진행 카드</b>: 소유자 = 이 창, Topmost 아님(모달 체인 리더기 설정 → 업데이트 창 → 진행 카드 — 앱 로딩창과 다르다, development_plan.md 위험).
/// 진행 중에는 이 창의 내용을 끄고(<c>RootCard.IsEnabled=false</c>) 닫기를 막는다.</para>
/// <para><b>펼친 줄 자동 스크롤</b>(2026-12-09 사용자 결정): 이전 버전 줄이 펼쳐지면(클릭 선택·토글 펼침·입력칸 일치 모두 — 항목의 <c>IsExpanded</c>가 true가 됨)
/// 레이아웃이 끝난 뒤 그 줄 전체가 내역 목록 안에 보이게 <c>BringIntoView</c>한다. 스크롤이 필요 없으면 아무 일 없고, 접힐 때는 하지 않는다.
/// ViewModel은 WPF를 모른다 — 줄 버튼의 Loaded/Unloaded에서 항목 PropertyChanged를 구독·해제한다.</para>
/// </summary>
public partial class ReaderUpdateWindow : Window
{
    private const string AlertCaption = "리더기 업데이트";

    private readonly TranslateTransform _shimmerShift;
    private bool _shimmerRunning;
    private ReaderUpdateProgressWindow? _progressWindow;

    public ReaderUpdateWindow(ReaderUpdateWindowViewModel viewModel)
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
        ViewModel.FullHistoryRequested += ViewModel_FullHistoryRequested;

        Loaded += ReaderUpdateWindow_Loaded;
        SizeChanged += (_, _) => KeepInsideWorkArea();
        Closing += ReaderUpdateWindow_Closing;
        Closed += ReaderUpdateWindow_Closed;
    }

    public ReaderUpdateWindowViewModel ViewModel { get; }

    /// <summary>갤러리용 — 창을 열 때 조회를 시작하지 않는다(ViewModel 상태를 미리 만들어 넣은 경우).</summary>
    internal bool SkipLoadOnOpen { get; set; }

    private void ReaderUpdateWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Rect workArea = SystemParameters.WorkArea;
        double margin = TryFindResource("UpdateWindowWorkAreaMargin") is double m ? m : 0;
        MaxHeight = Math.Max(200, workArea.Height - margin * 2);
        KeepInsideWorkArea();
        UpdateShimmer();

        // 창을 열면 바로 서버 ①②(PRD §5.2 — CKMOD는 창을 열기 전에 리더기 설정 화면이 끝냈다). 실패는 ViewModel이 오류 상태로 바꾼다.
        if (!SkipLoadOnOpen)
            _ = ViewModel.LoadAsync();
    }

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
        if (e.PropertyName is nameof(ReaderUpdateWindowViewModel.ShowsSkeleton))
            UpdateShimmer();
    }

    private void UpdateShimmer()
    {
        if (ViewModel.ShowsSkeleton && IsLoaded)
        {
            if (_shimmerRunning)
                return;
            var animation = new DoubleAnimation(-1, 1, new Duration(TimeSpan.FromSeconds(1.4))) { RepeatBehavior = RepeatBehavior.Forever };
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

    /// <summary>스켈레톤 막대(Tag="Skeleton")에 반짝임 브러시를 직접 넣는다(스타일·템플릿을 거치면 봉인된다 — 앱 업데이트 창과 같음).</summary>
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

    // ===================== 펼친 줄 자동 스크롤 =====================

    private void OlderRow_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement row && row.DataContext is ReaderUpdateEntryViewModel entry)
        {
            entry.PropertyChanged -= Entry_PropertyChanged;
            entry.PropertyChanged += Entry_PropertyChanged;
            if (entry.IsExpanded)
                ScheduleBringIntoView(row);
        }
    }

    private void OlderRow_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement row && row.DataContext is ReaderUpdateEntryViewModel entry)
            entry.PropertyChanged -= Entry_PropertyChanged;
    }

    private void Entry_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ReaderUpdateEntryViewModel.IsExpanded) || sender is not ReaderUpdateEntryViewModel { IsExpanded: true } entry)
            return;
        if (FindOlderRow(HistoryScroll, entry) is FrameworkElement row)
            ScheduleBringIntoView(row);
    }

    /// <summary>
    /// 상세가 보이고 창 높이(SizeToContent·상한)가 정해진 뒤에 스크롤해야 줄 전체가 들어온다 — 레이아웃 뒤(ContextIdle)에 맞추고, 처음 펼치는 줄은 상세 목록이
    /// 이때 처음 만들어져 한 번 더 자리가 바뀔 수 있어 유휴 시점(ApplicationIdle)에 한 번 더 맞춘다(같은 계산이라 두 번째는 보통 아무 일 없음).
    /// </summary>
    private void ScheduleBringIntoView(FrameworkElement row)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => ScrollRowIntoView(row)));
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => ScrollRowIntoView(row)));
    }

    /// <summary>
    /// 펼친 줄이 내역 목록 보이는 영역 안에 들어오게 세로 위치를 직접 맞춘다. WPF 기본 BringIntoView는 줄이 보이는 높이보다 크고 위에서 들어오면 줄 아래쪽에
    /// 맞춰 머리 줄(버전·요약)이 잘리므로 쓰지 않는다 — 줄이 보이는 높이보다 크면 위쪽 맞춤, 아니면 가장 적게 움직인다. 이미 다 보이면 아무 일 없음.
    /// </summary>
    private void ScrollRowIntoView(FrameworkElement row)
    {
        if (!row.IsLoaded || row.DataContext is not ReaderUpdateEntryViewModel { IsExpanded: true })
            return;
        if (FindDescendant<ScrollContentPresenter>(HistoryScroll) is not ScrollContentPresenter viewport || !viewport.IsAncestorOf(row))
            return;
        HistoryScroll.UpdateLayout();
        double viewportHeight = HistoryScroll.ViewportHeight;
        if (viewportHeight <= 0 || HistoryScroll.ScrollableHeight <= 0)
            return;
        Point top = row.TransformToAncestor(viewport).Transform(new Point(0, 0));
        double rowTop = top.Y;
        double rowBottom = rowTop + row.ActualHeight;
        double delta;
        if (row.ActualHeight >= viewportHeight || rowTop < 0)
            delta = rowTop;
        else if (rowBottom > viewportHeight)
            delta = rowBottom - viewportHeight;
        else
            return;
        HistoryScroll.ScrollToVerticalOffset(Math.Max(0, Math.Min(HistoryScroll.ScrollableHeight, HistoryScroll.VerticalOffset + delta)));
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;
            if (FindDescendant<T>(child) is T nested)
                return nested;
        }
        return null;
    }

    private static FrameworkElement? FindOlderRow(DependencyObject root, ReaderUpdateEntryViewModel entry)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button && ReferenceEquals(button.DataContext, entry))
                return button;
            if (FindOlderRow(child, entry) is FrameworkElement found)
                return found;
        }
        return null;
    }

    // 정보 줄(계약 C26 — 성공 알림의 모델/이전 버전/현재 버전)까지 넘기는 오버로드.
    private void ViewModel_AlertRequested(object? sender, AlertMessage m) =>
        AlertDialog.Show(this, m, AlertCaption);

    private void ViewModel_QuestionRequested(object? sender, ReaderUpdateQuestionEventArgs e) =>
        e.Accepted = AlertDialog.Show(this, e.Text, AlertCaption, AlertKind.Question, AlertButtons.YesNo) == AlertResult.Yes;

    private void ViewModel_CloseRequested(object? sender, EventArgs e) => Close();

    private void ViewModel_FullHistoryRequested(object? sender, ReaderUpdateHistoryViewModel history) =>
        new ReaderUpdateHistoryWindow(history) { Owner = this }.ShowDialog();

    /// <summary>진행 카드 열기 — 소유자 = 이 창(가운데), 이 창 내용은 끈다.</summary>
    private void ViewModel_ProgressWindowRequested(object? sender, EventArgs e)
    {
        if (ViewModel.Progress is null)
            return;
        _progressWindow?.CloseFromCode();
        _progressWindow = new ReaderUpdateProgressWindow(ViewModel.Progress) { Owner = this };
        RootCard.IsEnabled = false;
        _progressWindow.Show();
    }

    /// <summary>진행 카드 닫기(끝남) — 이 창을 다시 켜고 앞으로. 이어서 ViewModel이 결과 알림을 올리면 owner는 이 창이다.</summary>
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

    /// <summary>진행 중(진행 카드 표시 중)에는 X·Alt+F4로도 닫히지 않는다(PRD §5.4).</summary>
    private void ReaderUpdateWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!ViewModel.IsCloseAllowed)
            e.Cancel = true;
    }

    private void ReaderUpdateWindow_Closed(object? sender, EventArgs e)
    {
        CloseProgressWindow();
        StopShimmer();
        ViewModel.OnWindowClosed();
        ViewModel.AlertRequested -= ViewModel_AlertRequested;
        ViewModel.QuestionRequested -= ViewModel_QuestionRequested;
        ViewModel.CloseRequested -= ViewModel_CloseRequested;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.ProgressWindowRequested -= ViewModel_ProgressWindowRequested;
        ViewModel.ProgressWindowCloseRequested -= ViewModel_ProgressWindowCloseRequested;
        ViewModel.FullHistoryRequested -= ViewModel_FullHistoryRequested;
    }
}
