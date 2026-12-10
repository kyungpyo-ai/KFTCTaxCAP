using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using KFTCTaxCAP.Services.Diagnostics;
using KFTCTaxCAP.ViewModels;
using KFTCTaxCAP.ViewModels.Alerts;
using KFTCTaxCAP.ViewModels.ReaderUpdate;
using KFTCTaxCAP.ViewModels.Update;
using KFTCTaxCAP.Views.Dialogs;
using KFTCTaxCAP.Views.ReaderUpdate;
using KFTCTaxCAP.Views.Update;

namespace KFTCTaxCAP.Views;

/// <summary>
/// 홈 화면.
/// Phase 2: 정적 레이아웃. Phase 3(ROADMAP.md "홈 화면: 인터랙션 &amp; 트레이"): 카드 호버/눌림
/// 애니메이션(Themes/Buttons.xaml HomeCardButtonStyle에 배선), 카드 클릭 시 서브 화면 오픈,
/// 최소화 버튼 → 시스템 트레이 이동, 트레이 우클릭 메뉴/더블클릭 복원을 이번 Phase에서 배선한다.
/// Phase 7(MVVM 전환, docs/payment_relay/development_plan.md P7-5): 카드 클릭이 "무엇을 할지"만
/// HomeViewModel의 Command/이벤트로 옮겨졌다. 트레이 아이콘/DWM 타이틀바/창 워밍업/눌림 애니메이션
/// 프레임 확보(Dispatcher.BeginInvoke)는 전부 View/OS 책임이라 그대로 이 코드비하인드에 남아 있다
/// (HomeViewModel 상단 주석 참고 — ViewModel로 옮기면 Window/WinForms 타입을 알아야 해서 계층
/// 규칙이 깨진다).
/// </summary>
public partial class HomeWindow : Window
{
    /// <summary>
    /// WPF에는 네이티브 트레이 아이콘 API가 없어 PRD 3.6 지침대로 WinForms interop을 사용한다
    /// (csproj UseWindowsForms=true). net48이라 Windows 7까지 문제없이 동작.
    /// </summary>
    private System.Windows.Forms.NotifyIcon? _trayIcon;

    /// <summary>Phase 29(P29-7) — 결제 화면 중복 실행 방지용 캐시. 이미 열려 있으면 새로 만들지 않고
    /// 기존 창을 Activate()한다(ReaderSetupWindow/ShopSetupWindow는 모달(ShowDialog)이라 이 캐시가
    /// 필요 없지만, 결제 화면은 비모달(Show)이라 여러 번 클릭하면 인스턴스가 계속 쌓일 수 있다).</summary>
    private PaymentScreenWindow? _paymentScreenWindow;

    /// <summary>결제 알림창 때문에 트레이로 내려갔는지(<see cref="MinimizeToTrayForPaymentNotice"/>) — 결제창을 닫을 때 복원 판단용.</summary>
    private bool _hiddenForPaymentNotice;
    private bool _exitConfirmOpen;

    /// <summary>지금 열려 있는 설정창(리더기/가맹점, 모달) — 트레이 메뉴가 잠금·"열림" 표시와 종료 처리에 쓴다
    /// (PRD 3.6, 2026-10-16). 워밍업 인스턴스는 넣지 않는다.</summary>
    private Window? _openSetupDialog;

    private TrayMenuWindow? _trayMenu;

    internal const string ExitQuestion = "프로그램을 종료하시겠습니까?";

    public HomeViewModel ViewModel { get; } = new();

    public HomeWindow()
    {
        InitializeComponent();
        DataContext = ViewModel;
        ViewModel.ReaderSetupRequested += OnReaderSetupRequested;
        ViewModel.ShopSetupRequested += OnShopSetupRequested;
        ViewModel.PaymentScreenRequested += OnPaymentScreenRequested;
        ViewModel.UpdateWindowRequested += OnUpdateWindowRequested;
        ViewModel.AlertRequested += (_, m) => AlertDialog.Show(this, m.Text, "KFTCTaxCAP", m.Kind);
        SourceInitialized += HomeWindow_SourceInitialized;

        // PRD 3.6(2026-10-16): 트레이 아이콘은 앱이 실행되는 동안 항상 표시한다(종료 시에만 제거).
        EnsureTrayIcon();
        _trayIcon!.Visible = true;
    }

    /// <summary>
    /// 흰색(라이트) 타이틀바 강제 적용.
    /// DWMWA_USE_IMMERSIVE_DARK_MODE 은 Windows 10 1809(빌드 17763)+ 전용 API이므로
    /// CLAUDE.md/PRD 1.4 지침대로 OS 버전을 확인한 뒤에만 호출하고, 미지원 OS(Windows 7 등)에서는
    /// 원본 MFC 앱과 동일하게 아무 동작도 하지 않는다(no-op).
    /// </summary>
    private void HomeWindow_SourceInitialized(object? sender, EventArgs e)
    {
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(CloseCommandHook);

        if (!IsWindows10Build17763OrGreater())
            return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        int useImmersiveDarkMode = 0; // 0 = 라이트(흰색) 타이틀바
        int attribute = Environment.OSVersion.Version.Build >= 18985
            ? DWMWA_USE_IMMERSIVE_DARK_MODE
            : DWMWA_USE_IMMERSIVE_DARK_MODE_OLD;

        DwmSetWindowAttribute(hwnd, attribute, ref useImmersiveDarkMode, sizeof(int));
    }

    private static bool IsWindows10Build17763OrGreater()
    {
        var v = Environment.OSVersion.Version;
        return v.Major > 10 || (v.Major == 10 && v.Build >= 17763);
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

    // ===================== 카드 클릭 (PRD 3.7) =====================
    // Phase 7(P7-5): 카드 Click 핸들러는 XAML의 Command 바인딩(HomeViewModel의 [RelayCommand])으로
    // 대체됐다. 아래 두 핸들러는 ViewModel이 "무엇을 할지" 알려온 이벤트를 받아 실제 Window/타이밍
    // 처리를 담당한다(ViewModel이 Window 타입을 몰라야 하므로 이 부분은 View 책임으로 남는다).

    /// <summary>
    /// 리더기 설정 카드. Phase 4(ROADMAP.md)부터 실제 ReaderSetupWindow를 모달로 연다
    /// (PRD 3.7/4.2). 확인/취소 버튼의 실제 저장/검증 로직은 Phase 5~6에서 배선 예정 —
    /// 지금은 창을 닫는 동작만 있다.
    ///
    /// 2026-08-14 수정(사용자 피드백: "리더기 버튼 눌렀을때만 살짝 끊기는것처럼 보임"): 클릭
    /// 즉시(Click 핸들러 안에서) 무거운 ReaderSetupWindow를 생성+ShowDialog()하면, 카드의
    /// 눌림 애니메이션(HomeCardButtonStyle, PRD 3.4)이 아직 재생 중인데 UI 스레드가 창 생성으로
    /// 막혀 그 프레임이 스킵되어 끊김으로 보인다 — PRD 3.4가 이미 예상한 케이스("클릭 즉시
    /// ShowDialog() 호출 전 짧은 딜레이 또는 Dispatcher.BeginInvoke로 근사 재현"). 창 생성/오픈을
    /// 한 프레임 뒤(Input 우선순위)로 미뤄 눌림 애니메이션이 먼저 렌더링을 마치도록 한다.
    /// </summary>
    private void OnReaderSetupRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(OpenReaderSetup));

    /// <summary>
    /// 가맹점 설정 카드(Phase 23, docs/operations/development_plan.md P23-4). 리더기 카드와 같은
    /// 이유로 한 프레임 뒤(Input 우선순위)로 미뤄 눌림 애니메이션이 먼저 렌더링을 마치도록 한다.
    /// </summary>
    private void OnShopSetupRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(OpenShopSetup));

    /// <summary>
    /// 결제 카드(Phase 29, docs/payment_relay/development_plan.md P29-7, PRD.md §12.1). 리더기/가맹점
    /// 설정 카드와 같은 이유로 한 프레임 뒤(Input 우선순위)로 미뤄 눌림 애니메이션이 먼저 렌더링을
    /// 마치도록 한다.
    /// </summary>
    private void OnPaymentScreenRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(OpenPaymentScreen));

    /// <summary>
    /// Phase 16(docs/payment_relay/development_plan.md P16-5) — 거래가 진행 중이면 리더기 설정 화면을
    /// 열지 않는다. P15-4가 만든 반대 방향 게이트(설정 화면이 열려 있으면 결제 거부)와 짝을 이뤄
    /// 같은 COM 포트를 설정 화면과 결제 워커가 동시에 쓰는 상황을 양방향 모두 막는다(PRD §6). 판정
    /// 기준은 <see cref="App.PaymentQueue"/>의 <c>IsProcessing</c> 하나뿐 — 새 잠금 장치를 만들지
    /// 않는다(<c>TransactionQueue</c>가 이미 유일한 직렬화 지점, P14-3).
    ///
    /// **안내 없이 조용히 무시한다**(2026-08-26, 실기 확인 후 사용자 확정) — 처음엔 안내
    /// <c>MessageBox</c>를 띄웠는데, 실기로 확인해 보니 결제 알림창이 <c>Topmost</c>라 그 뒤에 가려져
    /// 사용자가 알림 자체를 볼 수 없었다(알림창을 닫아야만 뒤에 있던 메시지박스가 보임 — 실사용에서는
    /// 무의미한 안내였다). 결제 알림창이 이미 화면 최상단에 떠서 "지금 결제 중"임을 스스로 보여주므로
    /// 별도 안내가 없어도 사용자가 혼란스럽지 않다는 것이 사용자 판단이었다 — 안내를 Topmost로 만들어
    /// 결제 화면 위에 끼어들게 하는 대안은 "결제가 먼저"라는 원칙에 어긋나 채택하지 않았다.
    ///
    /// 이 검사와 실제 <c>ShowDialog()</c> 사이에 거래가 막 시작되는 경합은 완전히 막을 수 없고 막을
    /// 필요도 없다 — 반대 방향 게이트(P15-4)가 "설정 화면이 열려 있으면 결제 거부"로 그 틈을 받아
    /// 낸다. 두 게이트가 서로의 빈틈을 덮는 구조다.
    /// </summary>
    private void OpenReaderSetup()
    {
        // 2026-11-17 P51-5 전 최종 점검 #3 — 위 주석의 "경합은 반대 방향 게이트가 받아 낸다"는 창 Loaded 등록 전까지의
        // 틈(창 생성·레이아웃)을 덮지 못했다. 게이트를 먼저 잡고 결제 중인지 확인한다(SetupScreenGate.TryReserve).
        if (!App.SetupScreenGate.TryReserve(IsPaymentProcessing))
        {
            return;
        }

        try
        {
            ShowSetupDialog(new ReaderSetupWindow { Owner = this });
        }
        finally
        {
            App.SetupScreenGate.Unregister();
        }
    }

    private static bool IsPaymentProcessing() => App.PaymentQueue?.IsProcessing == true;

    /// <summary>
    /// Phase 23(docs/operations/development_plan.md P23-4) — 리더기 설정 화면과 동일한 이유로
    /// 거래 진행 중이면 열지 않는다(안내 없이 조용히 무시, PRD.md §2.7 — 결제 알림창이 Topmost라
    /// 안내가 가려진다는 2026-08-26 실기 확인 결과가 그대로 적용된다). 반대 방향 게이트(설정 화면이
    /// 열려 있으면 결제 거부)는 <see cref="ShopSetupWindow"/> 자신의 Loaded/Closed가
    /// <see cref="App.SetupScreenGate"/>에 등록/해제한다(<c>ReaderSetupWindow</c>와 동일한 카운터
    /// 공유 — 워밍업 인스턴스가 없으므로 이 창은 <c>IsWarmupInstance</c> 분기가 필요 없다).
    /// </summary>
    private void OpenShopSetup()
    {
        // P51-5 전 최종 점검 #3 — OpenReaderSetup과 같은 이유로 게이트를 먼저 잡는다.
        if (!App.SetupScreenGate.TryReserve(IsPaymentProcessing))
        {
            return;
        }

        try
        {
            ShowSetupDialog(new ShopSetupWindow { Owner = this });
        }
        finally
        {
            App.SetupScreenGate.Unregister();
        }
    }

    /// <summary>
    /// "최신 버전 업데이트" 헤더 버튼(Phase 48, docs/app_update/PRD.md §5.1·development_plan.md P48-3). 카드와 같은 이유로 한 프레임 뒤에 연다.
    /// </summary>
    private void OnUpdateWindowRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(OpenUpdateWindow));

    /// <summary>
    /// 업데이트 창(모달). 설정창들과 달리 결제 진행 중이면 조용히 무시하지 않고 Warning 안내를 띄운다(PRD §5.1 사용자 확정).
    /// 설정창과 같은 <see cref="ShowSetupDialog"/> 경로라 트레이 메뉴 종료 처리·중복 오픈 방지를 함께 탄다. 결제 게이트 등록은 창 자신이 한다
    /// (<see cref="UpdateWindow"/> Loaded/Closed, D12).
    /// </summary>
    private void OpenUpdateWindow()
    {
        if (_openSetupDialog != null)
        {
            BringToFront(_openSetupDialog);
            return;
        }

        // P51-5 전 최종 점검 #3 — OpenReaderSetup과 같은 이유로 게이트를 먼저 잡는다(창 자신의 Loaded 등록·핸드오프 뒤 미해제 규칙은 그대로).
        if (!App.SetupScreenGate.TryReserve(IsPaymentProcessing))
        {
            AlertDialog.Show(this, UpdateMessages.PaymentInProgressMessage, "KFTCTaxCAP", AlertKind.Warning);
            return;
        }

        try
        {
            UpdateWindowViewModel viewModel;
            try
            {
                viewModel = UpdateWindowViewModel.CreateDefault(() => App.PaymentQueue?.IsProcessing == true);
            }
            catch (InvalidOperationException ex)
            {
                // CP1 L-1 — 앱 버전을 RTMS 4자리로 바꿀 수 없으면(PRD §2 제약 밖의 빌드) 앱을 죽이지 않고 준비 실패 공통 문구로 알린다(D10).
                FileLogger.Error(LogCategory.Update, $"[업데이트 창] 열기 실패 — {ex.Message}");
                AlertDialog.Show(this, UpdateMessages.PrepareFailedMessage, "KFTCTaxCAP", AlertKind.Error);
                return;
            }

            ShowSetupDialog(new UpdateWindow(viewModel) { Owner = this });
        }
        finally
        {
            App.SetupScreenGate.Unregister();
        }
    }

    /// <summary>설정창을 모달로 열고, 열려 있는 동안 <see cref="_openSetupDialog"/>에 기록한다. 이미 하나가 열려
    /// 있으면(트레이 메뉴 경로 등) 새로 열지 않고 그 창을 앞으로 가져온다 — 두 설정창이 겹치지 않게.</summary>
    private void ShowSetupDialog(Window dialog)
    {
        if (_openSetupDialog != null)
        {
            BringToFront(_openSetupDialog);
            return;
        }

        _openSetupDialog = dialog;
        try
        {
            dialog.ShowDialog();
        }
        finally
        {
            _openSetupDialog = null;
        }
    }

    /// <summary>
    /// 8차 Phase 56(계약 C20 ①) — 리더기 펌웨어 전송 중이면 Warning 알림창으로 종료를 막는다(true). 알림창은 맨 위 리더기 업데이트 창
    /// (진행 카드 → 업데이트 창 → 리더기 설정 순)에 띄운다 — 모달 체인 맨 위가 아니면 가려진다.
    /// </summary>
    private bool BlockExitIfFirmwareUpdating()
    {
        Services.Reader.ReaderConnectionManager? connections = App.ReaderConnections;
        if (connections is null || !connections.IsAnyFirmwareUpdateRunning)
            return false;

        FileLogger.Warn(LogCategory.App, $"[종료] 리더기 펌웨어 전송 중({connections.FirmwareUpdateRunningLabels})이라 프로그램 종료 요청을 막음");
        Window owner = FindTopReaderUpdateWindow() ?? _openSetupDialog ?? this;
        RestoreFromTray();
        if (owner != this)
            BringToFront(owner);

        _exitConfirmOpen = true;
        try
        {
            AlertDialog.Show(owner, ReaderUpdateMessages.ExitBlockedDuringTransferMessage, "KFTCTaxCAP", AlertKind.Warning);
        }
        finally
        {
            _exitConfirmOpen = false;
        }
        return true;
    }

    private static Window? FindTopReaderUpdateWindow()
    {
        Window? updateWindow = null;
        foreach (Window w in Application.Current.Windows)
        {
            if (w is ReaderUpdateProgressWindow { IsVisible: true })
                return w;
            if (w is ReaderUpdateWindow { IsVisible: true })
                updateWindow = w;
        }
        return updateWindow;
    }

    private static void BringToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    /// <summary>
    /// Phase 29(P29-7, PRD.md §12.1/§12.4) — 결제 화면. 리더기/가맹점 설정 화면과 달리 <b>모달로 열지
    /// 않는다</b>(<c>Show()</c>, <c>ShowDialog()</c> 아님) — 결제 화면이 떠 있는 동안에도 홈 화면과
    /// 다른 창이 계속 반응해야 한다.
    ///
    /// 이 화면은 <see cref="App.SetupScreenGate"/>에 등록하지 않는다 — 단일 워커 <c>TransactionQueue</c>가
    /// 결제 요청을 순차 처리하므로 리더기/VAN 동시 접근이 발생하지 않는다(PRD §12.4). 리더기 설정/가맹점
    /// 설정 화면이 그 게이트에 등록하는 것과 의도적으로 다르다 — 등록하면 이 화면 자신이 연 상태에서 이
    /// 화면이 보내는 요청조차 자기 자신 때문에 E03으로 거절되는 모순이 생긴다.
    ///
    /// 중복 실행 방지: 이미 열려 있으면 새 인스턴스를 만들지 않고 기존 창을 <c>Activate()</c>한다(비모달
    /// 이라 리더기/가맹점 설정 화면과 달리 이 창은 여러 번 클릭하면 인스턴스가 계속 쌓일 수 있어 별도
    /// 캐시(<see cref="_paymentScreenWindow"/>)로 관리한다).
    ///
    /// 2026-09-21 체크포인트 2 M-1 수정 — <c>Activate()</c>만으로는 창이 최소화(<c>WindowState.Minimized</c>)
    /// 되어 있을 때 복원되지 않는다(WPF 동작). 그 상태에서 카드를 다시 누르면 작업표시줄만 깜박이고
    /// 화면상 무반응이라 카드가 고장 난 것처럼 보였다 — <see cref="RestoreFromTray"/>가 이미 쓰는
    /// <c>Show(); WindowState = Normal; Activate();</c> 순서를 그대로 맞춘다.
    /// </summary>
    private void OpenPaymentScreen()
    {
        if (_paymentScreenWindow != null)
        {
            _paymentScreenWindow.Show();
            _paymentScreenWindow.WindowState = WindowState.Normal;
            _paymentScreenWindow.Activate();
            return;
        }

        var window = new PaymentScreenWindow(this);
        window.Closed += (_, _) =>
        {
            _paymentScreenWindow = null;
            // 2026-10-13 사용자 요청: 결제창에서 결제하면 결제 알림창이 홈 화면을 트레이로 내리는데
            // (MinimizeToTrayForPaymentNotice), 결제창을 닫은 뒤에도 홈 화면이 내려가 있어 불편했다.
            // 알림창 때문에 내려간 경우에만 복원한다 — 사용자가 직접 최소화한 경우는 그대로 둔다.
            if (_hiddenForPaymentNotice)
            {
                RestoreFromTray();
            }
        };
        _paymentScreenWindow = window;
        window.Show();
    }

    /// <summary>
    /// 홈 화면이 다 뜬 뒤 유휴 시간에 ReaderSetupWindow를 한 번 미리 만들었다가 바로 닫아
    /// "워밍업"한다(화면에 실제로 보이지 않도록 화면 밖에 배치 + 작업표시줄 숨김).
    ///
    /// 2026-08-14 추가(사용자 요청: "리더기설정창이 띄어질때 자체의 렉을 줄일방법은없어?"):
    /// 사용자가 실제로 카드를 처음 클릭하는 시점에 ReaderSetupWindow를 생성하면, 이 창의
    /// XAML(BAML) 최초 로드, 관련 .NET 타입(ItemsControl/Popup 등)의 최초 JIT, 리소스
    /// 딕셔너리 스타일의 최초 lookup/캐싱 비용이 전부 "그 클릭 순간"에 한꺼번에 발생해
    /// 체감 렉의 원인이 된다. 앱이 유휴 상태일 때 미리 한 번 만들어 버리면 이 비용들이
    /// 대부분 캐시/JIT되어, 실제 사용자가 여는 시점에는 새 인스턴스를 만들더라도 훨씬 빠르다.
    /// 워밍업 인스턴스는 화면 밖 좌표에 표시했다가 Loaded 직후 바로 닫아 사용자 눈에 보이지
    /// 않게 한다. 실패해도 앱 동작에 영향 없도록 전체를 try/catch로 감싼다.
    /// </summary>
    private void HomeWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(WarmUpReaderSetupWindow));
    }

    private void WarmUpReaderSetupWindow()
    {
        try
        {
            var warmup = new ReaderSetupWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
                ShowInTaskbar = false,
                ShowActivated = false,
                // 2026-08-20 추가(Opus 리뷰 후속): 이 인스턴스는 사용자가 조작한 적이 없으므로
                // ReaderSetupWindow.Closing의 dirty-check/DiscardPortChanges를 실행할 이유가 없다
                // (Views/ReaderSetupWindow.xaml.cs 참고).
                IsWarmupInstance = true,
            };
            warmup.Loaded += (_, _) => warmup.Close();
            warmup.Show();
        }
        catch
        {
            // 워밍업은 순수 최적화 목적 — 실패해도 실제 카드 클릭 시 정상 경로(OpenReaderSetup)로
            // 창이 열리므로 조용히 무시한다.
        }
    }

    // ===================== 최소화 / 종료 =====================

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        _hiddenForPaymentNotice = false;
        MinimizeToTray();
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e) => ShutdownApp();

    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_CLOSE = 0xF060;

    /// <summary>
    /// 타이틀바 X 버튼·Alt+F4·시스템 메뉴/작업 표시줄 "창 닫기"는 모두 WM_SYSCOMMAND(SC_CLOSE)로 들어온다 —
    /// 여기서 "프로그램 종료" 버튼과 같은 확인을 거친다. Closing 이벤트에서 묻지 않는 이유: Closing은
    /// Application.Shutdown()과 Windows 로그오프/종료 때도 불려 그때는 묻지 않고 닫혀야 한다.
    /// </summary>
    private IntPtr CloseCommandHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_SYSCOMMAND && (wParam.ToInt64() & 0xFFF0) == SC_CLOSE)
        {
            handled = true;
            ShutdownApp();
        }
        return IntPtr.Zero;
    }

    private void HomeWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // 타이틀바 X 버튼(또는 Alt+F4)으로 닫는 경우에도 트레이 아이콘 잔상이 남지 않도록 정리.
        _trayIcon?.Dispose();
        _trayIcon = null;
    }

    /// <summary>
    /// 홈 화면 "프로그램 종료" 버튼·트레이 메뉴 "프로그램 종료" 공통 — 원본 MFC와 같은 문구로 종료 여부를 먼저 묻는다.
    /// 알림창이 떠 있는 동안 트레이 메뉴를 다시 눌러 질문이 겹치지 않도록 막는다.
    /// 설정창이 열려 있으면(트레이 경로) 그 창을 앞으로 가져와 그 위에 묻고, "예"면 저장하지 않은 변경을 버리고
    /// 설정창을 닫은 뒤 종료한다 — 설정창 자체의 "저장하지 않고 닫을까요?" 질문은 다시 띄우지 않는다(PRD 3.6).
    /// </summary>
    private void ShutdownApp()
    {
        if (_exitConfirmOpen)
            return;

        // Phase 48(P48-3) — 업데이트 진행 중(로딩창 표시 중)에는 종료 확인을 띄우지 않고 무시한다. 곧 업데이트가 앱을 끝내거나,
        // 실패하면 업데이트 창으로 돌아온다.
        if (_openSetupDialog is UpdateWindow { ViewModel.IsUpdating: true })
            return;

        // 2026-11-17 P51-5 전 최종 점검 #6(사용자 확정) — 결제 진행 중에는 종료하지 않는다(조용히 무시). 종료하면 UI 스레드의
        // 큐 정지 대기(최대 5초)와 알림창 Dispatcher.Invoke가 서로 막히고, POS는 응답을 못 받으며 VAN 승인 결과도 저장되지 않는다.
        // 트레이 메뉴는 항목 자체를 잠그고(TrayMenuViewModel.IsExitEnabled), 홈 버튼·X·Alt+F4는 여기서 막는다. 안내 알림은 결제
        // 알림창(Topmost) 뒤에 가려지므로 띄우지 않는다. Windows 종료·로그오프(App.OnExit)는 막을 수 없어 기존 경로 그대로다.
        if (IsPaymentProcessing())
        {
            FileLogger.Info(LogCategory.App, "[종료] 결제 진행 중이라 프로그램 종료 요청을 무시함");
            return;
        }

        // 8차 Phase 56(docs/reader_update/development_plan.md 계약 C20 ①, 사용자 확정 2026-12-10) — 리더기 펌웨어 전송 중에는 종료하지 않는다.
        // 종료하면 전송이 끊겨 리더기가 펌웨어 없는 상태로 남을 수 있다. 결제와 달리 안내한다(진행 카드는 Topmost가 아니라 알림창이 가려지지 않는다).
        if (BlockExitIfFirmwareUpdating())
            return;

        var setupDialog = _openSetupDialog;
        Window owner = this;
        if (setupDialog != null)
        {
            RestoreFromTray();
            BringToFront(setupDialog);
            owner = setupDialog;
        }

        _exitConfirmOpen = true;
        AlertResult result;
        try
        {
            result = AlertDialog.Show(owner, ExitQuestion, "KFTCTaxCAP", AlertKind.Question, AlertButtons.YesNo);
        }
        finally
        {
            _exitConfirmOpen = false;
        }

        if (result != AlertResult.Yes)
            return;

        // 종료 질문이 떠 있는 동안 결제가 시작됐으면 그때도 종료하지 않는다(위와 같은 이유).
        if (IsPaymentProcessing())
        {
            FileLogger.Info(LogCategory.App, "[종료] 종료 확인 중 결제가 시작돼 프로그램 종료를 취소함");
            return;
        }

        if (BlockExitIfFirmwareUpdating())
            return;

        switch (setupDialog)
        {
            case ReaderSetupWindow reader:
                reader.CloseDiscardingChanges();
                break;
            case ShopSetupWindow shop:
                shop.CloseDiscardingChanges();
                break;
            case UpdateWindow update:
                update.Close();
                break;
        }

        _trayIcon?.Dispose();
        _trayIcon = null;
        Application.Current.Shutdown();
    }

    // ===================== 트레이 아이콘 (PRD 3.6) =====================

    private void MinimizeToTray()
    {
        Hide();
    }

    /// <summary>
    /// (docs/payment_relay/development_plan.md P13-4) 결제 알림창이 뜨기 직전, 홈 화면이 화면에
    /// 떠 있는 상태였다면 트레이로 내려 알림창이 홈 화면을 전면에 끌어올리지 않도록 한다
    /// (<see cref="PaymentNoticeWindow"/> 생성자에서 호출). 최소화 버튼 클릭과 완전히 같은 동작이라
    /// 기존 <see cref="MinimizeToTray"/>를 그대로 재사용한다 — 별도 경로를 만들면 트레이 아이콘 생성/
    /// 표시 로직이 두 곳으로 갈라져 어긋날 위험이 있다(P12-6에서 확인된 "정리 로직 복붙" 결함과
    /// 같은 종류).
    /// </summary>
    internal void MinimizeToTrayForPaymentNotice()
    {
        if (IsVisible)
        {
            MinimizeToTray();
            _hiddenForPaymentNotice = true;
        }
    }

    /// <summary>
    /// PRD 3.2(2026-10-16) — PC 시작 자동 실행(<c>--tray</c>)일 때 창을 띄우지 않고 트레이에만 둔다.
    /// Show() 대신 HWND만 만들어 두어(SourceInitialized 실행) 다른 창이 이 창을 소유자로 삼아도 안전하다.
    /// </summary>
    internal void StartHiddenInTray() => new WindowInteropHelper(this).EnsureHandle();

    /// <summary>PRD 3.2(2026-10-16) — 이미 실행 중일 때 바로가기를 다시 실행하면 App이 이 메서드로 창을 띄운다.</summary>
    internal void ShowFromExternalRequest() => RestoreFromTray();

    private void RestoreFromTray()
    {
        _hiddenForPaymentNotice = false;
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>
    /// NotifyIcon 생성(생성자에서 1회). 아이콘은 앱 아이콘(Assets/Icons/KFTCTaxCAP.ico, 2026-10-12)을 리소스에서 읽되
    /// 트레이 크기(SystemInformation.SmallIconSize — 100% 16px, 150% 24px 등)에 맞는 이미지를 고른다.
    /// 실행 파일에서 꺼내는 ExtractAssociatedIcon은 32px 하나만 돌려줘 트레이에서 축소돼 흐려진다.
    /// </summary>
    private void EnsureTrayIcon()
    {
        if (_trayIcon != null)
            return;

        System.Drawing.Icon icon;
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Icons/KFTCTaxCAP.ico"));
            using (var stream = resource.Stream)
            {
                icon = new System.Drawing.Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
            }
        }
        catch
        {
            icon = System.Drawing.SystemIcons.Application;
        }

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = icon,
            Text = "KFTCTaxCAP",
            Visible = false,
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        _trayIcon.MouseUp += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Right)
                ShowTrayMenu();
        };
    }

    /// <summary>
    /// PRD 3.6 트레이 우클릭 메뉴(2026-10-16 개편) — 원본 CTrayPopup 형태의 커스텀 메뉴(<see cref="TrayMenuWindow"/>).
    /// 열 때의 상태로 항목을 잠근다: 설정창이 열려 있으면 그 항목은 "열림"(누르면 앞으로), 다른 설정 항목은 잠금.
    /// 결제 진행 중이면 두 설정 항목 잠금. 결제는 홈 카드와 같다(설정창이 열려 있으면 잠금, 결제 화면이 열려 있으면
    /// "열림" — 누르면 앞으로). 종료 확인창이 떠 있으면 메뉴 대신 그 확인창을 앞으로 가져온다.
    /// 항목 동작은 메뉴가 닫힌 뒤(BeginInvoke) 실행한다 — 메뉴 창이 남은 채 모달이 뜨지 않게.
    /// </summary>
    private void ShowTrayMenu()
    {
        _trayMenu?.Close();

        if (_exitConfirmOpen)
        {
            foreach (Window w in Application.Current.Windows)
            {
                if (w is AlertDialog)
                    BringToFront(w);
            }
            return;
        }

        var state = _openSetupDialog switch
        {
            ReaderSetupWindow => TrayMenuState.ReaderSetupOpen,
            ShopSetupWindow => TrayMenuState.ShopSetupOpen,
            UpdateWindow => TrayMenuState.UpdateOpen,
            _ when App.PaymentQueue?.IsProcessing == true => TrayMenuState.PaymentInProgress,
            _ => TrayMenuState.Idle,
        };

        var viewModel = new TrayMenuViewModel(state, _paymentScreenWindow != null);
        var menu = new TrayMenuWindow(viewModel);
        viewModel.ActionRequested += (_, action) =>
            Dispatcher.BeginInvoke(new Action(() => OnTrayMenuAction(action)), DispatcherPriority.Background);
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_trayMenu, menu))
                _trayMenu = null;
        };
        _trayMenu = menu;
        menu.ShowAtCursor();
    }

    private void OnTrayMenuAction(TrayMenuAction action)
    {
        switch (action)
        {
            case TrayMenuAction.Open:
                RestoreFromTray();
                if (_openSetupDialog != null)
                    BringToFront(_openSetupDialog);
                break;
            case TrayMenuAction.ReaderSetup:
                RestoreFromTray();
                OpenReaderSetup();
                break;
            case TrayMenuAction.ShopSetup:
                RestoreFromTray();
                OpenShopSetup();
                break;
            case TrayMenuAction.PaymentScreen:
                RestoreFromTray();
                OpenPaymentScreen();
                break;
            case TrayMenuAction.Exit:
                ShutdownApp();
                break;
        }
    }
}
