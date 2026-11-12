using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace KFTCTaxCAP.Views;

/// <summary>
/// 결제 화면 잠금(가맹점 설정 <c>KEYIN_DIM</c>, docs/operations/PRD.md §2.5) 차단막 — 2026-11-11 사용자 결정.
/// 원본 MFC <c>CDimDlg</c>와 같은 방식: 모든 모니터(가상 화면 전체)를 거의 투명한(5/255) 맨 앞 창으로 덮고,
/// <c>WM_MOUSEACTIVATE</c>에 <c>MA_NOACTIVATE</c>를 돌려 바깥 클릭을 먹는다 — 다른 창(키오스크 프로그램 등)이
/// 활성화되지도, 결제 알림창 위로 올라오지도 않는다(깜빡임 없음). 자신도 활성화되지 않는다(<c>WS_EX_NOACTIVATE</c>).
/// 결제 알림창 바로 아래 z-순서는 <see cref="PaymentNoticeTopmostGuard"/>가 맞춘다.
/// </summary>
internal sealed class PaymentNoticeClickBlockerWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

    internal PaymentNoticeClickBlockerWindow()
    {
        Title = "KFTCTaxCAP 결제 화면 잠금";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        // 완전 투명(0)이면 레이어드 창이 클릭을 아래로 흘려보내므로 원본과 같은 5/255.
        Background = new SolidColorBrush(Color.FromArgb(5, 0, 0, 0));
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
    }

    internal IntPtr Handle { get; private set; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Handle = new WindowInteropHelper(this).Handle;
        int ex = GetWindowLong(Handle, GWL_EXSTYLE);
        SetWindowLong(Handle, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        // 모니터마다 DPI가 달라도 빈틈없이 덮도록 물리 픽셀 기준 가상 화면으로 다시 맞춘다(원본과 같은 값).
        SetWindowPos(Handle, IntPtr.Zero,
            GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
            GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN),
            SWP_NOZORDER | SWP_NOACTIVATE);
        HwndSource.FromHwnd(Handle)?.AddHook(WndProc);
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
}
