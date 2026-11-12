using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using KFTCTaxCAP.Services.Diagnostics;

namespace KFTCTaxCAP.Views;

/// <summary>
/// 결제 알림창(<see cref="PaymentNoticeWindow"/>)을 화면 맨 앞에 유지한다 — 2026-11-11 사용자 결정.
/// <list type="bullet">
/// <item><b>항상(옵션과 무관)</b>: 다른 맨 앞(TopMost) 창 — 예: 전체 화면 키오스크 프로그램 — 이 눌려 알림창 위로 올라오면
/// 곧바로 알림창을 다시 맨 앞으로 올린다(포커스는 빼앗지 않음). 이 PC 실측(2026-11-11): 가짜 TopMost 키오스크 창을 한 번 누르면
/// PIN 창이 완전히 가려졌다. 이 방식은 순간적으로 가려졌다 다시 나오므로 짧은 깜빡임이 있을 수 있고, 바깥 클릭은 그 창에 전달된다.</item>
/// <item><b>결제 화면 잠금(<c>KEYIN_DIM</c>)을 켜면</b>: 위에 더해 <see cref="PaymentNoticeClickBlockerWindow"/>를 알림창 바로 아래에 깔아
/// 바깥 클릭 자체를 먹는다(원본 MFC <c>CDimDlg</c> — 깜빡임 없음).</item>
/// </list>
/// 확인은 알림창이 비활성화될 때 즉시 + 150ms 주기. 주기 확인은 "알림창보다 위에 겹친 다른 프로세스의 보이는 창이 있을 때만"
/// 다시 올리므로, 상대 프로그램과 쓸데없이 z-순서를 다투지 않는다.
/// </summary>
internal sealed class PaymentNoticeTopmostGuard
{
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;
    private const uint GW_HWNDPREV = 3;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(150);

    private readonly Window _window;
    private readonly bool _lockScreen;
    private readonly uint _ownPid = (uint)Process.GetCurrentProcess().Id;
    private DispatcherTimer? _timer;
    private PaymentNoticeClickBlockerWindow? _blocker;
    private IntPtr _hwnd;
    private int _raisedCount;

    private PaymentNoticeTopmostGuard(Window window, bool lockScreen)
    {
        _window = window;
        _lockScreen = lockScreen;
    }

    /// <summary>알림창이 화면에 뜬 뒤(Loaded) 호출한다. 닫힐 때 스스로 정리한다.</summary>
    internal static PaymentNoticeTopmostGuard Attach(Window window, bool lockScreen)
    {
        var guard = new PaymentNoticeTopmostGuard(window, lockScreen);
        guard.Start();
        return guard;
    }

    private void Start()
    {
        _hwnd = new WindowInteropHelper(_window).Handle;
        if (_hwnd == IntPtr.Zero)
            return;

        if (_lockScreen)
        {
            try
            {
                _blocker = new PaymentNoticeClickBlockerWindow();
                _blocker.Show();
                FileLogger.Info(LogCategory.Ui, "[결제 화면 잠금] 차단막 표시 — 결제 알림창이 닫힐 때까지 바깥 클릭 차단");
            }
            catch (Exception ex)
            {
                _blocker = null;
                FileLogger.Warn(LogCategory.Ui, $"[결제 화면 잠금] 차단막 표시 실패(무시 — 맨 앞 유지만 동작): {ex.GetType().Name}: {ex.Message}");
            }
        }

        Raise(force: true);
        _window.Deactivated += OnDeactivated;
        _window.Closed += OnClosed;
        _timer = new DispatcherTimer(DispatcherPriority.Normal, _window.Dispatcher) { Interval = CheckInterval };
        _timer.Tick += (_, _) => Raise(force: false);
        _timer.Start();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        Raise(force: true);
        // 상대 창의 z-순서 변경이 활성화 통지보다 늦게 끝나는 경우를 위해 한 번 더(입력 처리 뒤).
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Raise(force: false)));
    }

    private void Raise(bool force)
    {
        if (_hwnd == IntPtr.Zero)
            return;
        try
        {
            if (!force && !IsCoveredByOtherProcess())
                return;

            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            if (_blocker is { Handle: var b } && b != IntPtr.Zero)
                SetWindowPos(b, _hwnd, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);

            if (!force)
            {
                _raisedCount++;
                if (_raisedCount == 1)
                    FileLogger.Info(LogCategory.Ui, "[결제 알림창] 다른 창이 위로 올라와 다시 맨 앞으로 올림(이후 같은 알림창에서는 닫힐 때 횟수만 기록)");
            }
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.Ui, $"[결제 알림창] 맨 앞 유지 실패(무시): {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>z-순서에서 알림창보다 위에 있는 창 중, 다른 프로세스의 보이는 창이 알림창과 겹치면 true.</summary>
    private bool IsCoveredByOtherProcess()
    {
        if (!GetWindowRect(_hwnd, out RECT me))
            return false;
        for (IntPtr h = GetWindow(_hwnd, GW_HWNDPREV); h != IntPtr.Zero; h = GetWindow(h, GW_HWNDPREV))
        {
            if (!IsWindowVisible(h))
                continue;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == _ownPid)
                continue;
            if (GetWindowRect(h, out RECT r) && r.Left < me.Right && r.Right > me.Left && r.Top < me.Bottom && r.Bottom > me.Top)
                return true;
        }
        return false;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _timer?.Stop();
        _timer = null;
        _window.Deactivated -= OnDeactivated;
        _window.Closed -= OnClosed;
        if (_raisedCount > 1)
            FileLogger.Info(LogCategory.Ui, $"[결제 알림창] 맨 앞으로 다시 올린 횟수 {_raisedCount}회");
        if (_blocker != null)
        {
            try
            {
                _blocker.Close();
                FileLogger.Info(LogCategory.Ui, "[결제 화면 잠금] 차단막 닫음");
            }
            catch (Exception ex)
            {
                FileLogger.Warn(LogCategory.Ui, $"[결제 화면 잠금] 차단막 닫기 실패(무시): {ex.GetType().Name}: {ex.Message}");
            }
            _blocker = null;
        }
        _hwnd = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
}
