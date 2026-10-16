using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using KFTCTaxCAP.ViewModels;

namespace KFTCTaxCAP.Views;

/// <summary>
/// 트레이 우클릭 메뉴(PRD_WPF.md §3.6). 마우스 위치 위쪽(자리가 없으면 아래쪽)에 띄우고, 항목을 고르거나 바깥을
/// 누르거나(창 비활성) ESC를 누르면 닫힌다. 항목 선택 결과는 <see cref="TrayMenuViewModel.ActionRequested"/>로
/// 알리며 실제 동작은 HomeWindow가 한다. 창 위치·활성화처럼 OS에 직접 묶인 부분만 여기(코드비하인드)에 있다.
/// </summary>
public partial class TrayMenuWindow : Window
{
    private bool _closing;

    public TrayMenuWindow(TrayMenuViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.ActionRequested += (_, _) => CloseMenu();
    }

    /// <summary>
    /// 메뉴 카드(그림자 여백 제외)를 커서 위쪽 가운데에 두고, 커서가 있는 모니터의 작업 영역 안으로 맞춘다
    /// (원본 CTrayPopup::Show와 같은 배치 + 작업 영역 기준 보정 — 작업 표시줄이 위/옆에 있어도 가려지지 않는다).
    /// </summary>
    public void ShowAtCursor()
    {
        var helper = new WindowInteropHelper(this);
        helper.EnsureHandle();
        var toDevice = HwndSource.FromHwnd(helper.Handle)?.CompositionTarget?.TransformToDevice
                       ?? System.Windows.Media.Matrix.Identity;
        double sx = toDevice.M11, sy = toDevice.M22;

        var root = (FrameworkElement)Content;
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var margin = root.Margin;
        double cardW = (root.DesiredSize.Width - margin.Left - margin.Right) * sx;
        double cardH = (root.DesiredSize.Height - margin.Top - margin.Bottom) * sy;

        var cursor = System.Windows.Forms.Cursor.Position;
        var work = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
        const int gap = 4;

        double cardX = cursor.X - cardW / 2;
        double cardY = cursor.Y - cardH - gap;
        if (cardY < work.Top + gap)
            cardY = cursor.Y + gap; // 작업 표시줄이 위에 있으면 커서 아래로

        cardX = Math.Max(work.Left + gap, Math.Min(cardX, work.Right - gap - cardW));
        cardY = Math.Max(work.Top + gap, Math.Min(cardY, work.Bottom - gap - cardH));

        Left = cardX / sx - margin.Left;
        Top = cardY / sy - margin.Top;

        Show();
        Activate();
        // 바깥 클릭으로 닫히려면(Deactivated) 이 창이 전면이어야 한다. 트레이 클릭 직후라 셸이 전면 전환을 허용한다.
        if (!IsActive)
            SetForegroundWindow(helper.Handle);
    }

    private void CloseMenu()
    {
        if (_closing)
            return;
        _closing = true;
        Close();
    }

    private void Window_Deactivated(object? sender, EventArgs e) => CloseMenu();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseMenu();
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
