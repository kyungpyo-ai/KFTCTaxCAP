using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using KFTCTaxCAP.ViewModels.Update;

namespace KFTCTaxCAP.Views.Update;

/// <summary>
/// 업데이트 결과 알림 창(7차 Phase 49 P49-2, docs/app_update/PRD.md §5.6, 계약 C11). 표시 값은 <see cref="UpdateResultNoticeViewModel"/>이고,
/// 이 코드비하인드는 창·OS에 묶인 일만 한다 — 작업 영역 오른쪽 아래 배치, 포커스를 가져가지 않게 하는 창 스타일(<c>WS_EX_NOACTIVATE</c>·
/// <c>WS_EX_TOOLWINDOW</c>), 표시 시간 타이머, 페이드 닫기, 클릭 닫기. 닫힐 때 타이머·애니메이션을 정리한다.
/// </summary>
public partial class UpdateResultNoticeWindow : Window
{
    private static readonly Duration FadeDuration = new(TimeSpan.FromMilliseconds(300));

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private DispatcherTimer? _timer;
    private bool _fading;
    private bool _closed;

    public UpdateResultNoticeWindow(UpdateResultNoticeViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = ViewModel;

        SourceInitialized += UpdateResultNoticeWindow_SourceInitialized;
        Loaded += UpdateResultNoticeWindow_Loaded;
        MouseLeftButtonUp += UpdateResultNoticeWindow_MouseLeftButtonUp;
        Closed += UpdateResultNoticeWindow_Closed;
    }

    public UpdateResultNoticeViewModel ViewModel { get; }

    /// <summary>갤러리가 두 알림을 쌓아 보일 때 — 오른쪽 아래 위치에서 위로 이만큼 올린다(DIP). 운영은 0.</summary>
    internal double StackOffset { get; set; }

    /// <summary>창 가장자리를 작업 영역 오른쪽 아래 모서리에 맞춘다(카드와 모서리 사이 = 그림자 여백). 첫 렌더 전이라 깜빡이지 않는다.</summary>
    private void UpdateResultNoticeWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Right - ActualWidth;
        Top = workArea.Bottom - ActualHeight - StackOffset;

        if (ViewModel.DisplayDuration is TimeSpan duration && duration > TimeSpan.Zero)
        {
            _timer = new DispatcherTimer { Interval = duration };
            _timer.Tick += Timer_Tick;
            _timer.Start();
        }
    }

    /// <summary>포커스를 가져가지 않는 창 — 눌러도 활성화되지 않아 홈 창의 포커스가 그대로다. Alt+Tab 목록에도 나오지 않는다.</summary>
    private void UpdateResultNoticeWindow_SourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;
        int style = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        StopTimer();
        FadeOutAndClose();
    }

    private void UpdateResultNoticeWindow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CloseNow();
    }

    private void FadeOutAndClose()
    {
        if (_fading || _closed)
            return;
        _fading = true;
        var fade = new DoubleAnimation(1.0, 0.0, FadeDuration) { FillBehavior = FillBehavior.HoldEnd };
        fade.Completed += (_, _) => CloseNow();
        BeginAnimation(OpacityProperty, fade);
    }

    private void CloseNow()
    {
        if (_closed)
            return;
        Close();
    }

    private void StopTimer()
    {
        if (_timer is null)
            return;
        _timer.Stop();
        _timer.Tick -= Timer_Tick;
        _timer = null;
    }

    private void UpdateResultNoticeWindow_Closed(object? sender, EventArgs e)
    {
        _closed = true;
        StopTimer();
        BeginAnimation(OpacityProperty, null);
        SourceInitialized -= UpdateResultNoticeWindow_SourceInitialized;
        Loaded -= UpdateResultNoticeWindow_Loaded;
        MouseLeftButtonUp -= UpdateResultNoticeWindow_MouseLeftButtonUp;
    }
}
