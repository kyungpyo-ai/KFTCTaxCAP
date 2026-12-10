using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using KFTCTaxCAP.Protocol.Pos.Schemas;
using KFTCTaxCAP.Services;
using KFTCTaxCAP.Services.Diagnostics;
using KFTCTaxCAP.Services.Payment;
using KFTCTaxCAP.Services.Pos;
using KFTCTaxCAP.Services.Reader;
using KFTCTaxCAP.Services.Settings;
using KFTCTaxCAP.Services.Storage;
using KFTCTaxCAP.Services.Van;
using KFTCTaxCAP.ViewModels;
using KFTCTaxCAP.Views;

namespace KFTCTaxCAP;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// 컴팩트 모드 판정 기준(96dpi 환산 px) — PRD 2.2/3.2 "화면 높이 ≤800px".
    /// docs/home_reader_setup/ROADMAP.md Phase 6 참고.
    /// </summary>
    private const double CompactHeightThreshold = 800.0;

    /// <summary>
    /// Phase 12(docs/payment_relay/development_plan.md P12-1) — 리더기1/2 포트의 앱 수명 소유자.
    /// 이 정적 프로퍼티가 유일한 접근점이다(DI 컨테이너를 도입하지 않는 이유는
    /// <see cref="ReaderConnectionManager"/> 클래스 주석 참고). <c>Views/ReaderSetupWindow.xaml.cs</c>가
    /// <c>ReaderSetupViewModel</c> 생성 시 이 값을 전달만 하고, ViewModel은 이 매니저를 생성하지 않는다.
    /// </summary>
    internal static ReaderConnectionManager? ReaderConnections { get; private set; }

    /// <summary>
    /// Phase 15(docs/payment_relay/development_plan.md P15-4) — <b>리더기 설정 화면과 가맹점 설정
    /// 화면(Phase 23, docs/operations/development_plan.md P23-2) 둘 다</b> 열려 있는지 결제 Flow가
    /// 판정하는 유일한 접근점(카운터 공유, PRD.md §2.7). <see cref="ReaderConnections"/>와 달리 다른
    /// 서비스에 의존하지 않아 <c>OnStartup</c>을 기다릴 필요가 없으므로 필드 초기화로 즉시 만든다 —
    /// <c>ReaderSetupWindow</c>/<c>ShopSetupWindow</c>가 <c>OnStartup</c> 이전(테스트 하네스 등)에
    /// 생성돼도 안전하다.
    /// </summary>
    internal static Views.SetupScreenGate SetupScreenGate { get; } = new();

    /// <summary>
    /// Phase 14(docs/payment_relay/development_plan.md P14-3) — 결제 요청을 순차 처리하는 유일한
    /// 워커/큐. <see cref="ReaderConnections"/>와 같은 이유로 정적 접근점 하나만 둔다(DI 컨테이너
    /// 미사용). Phase 15부터 이 큐의 처리 위임은 <see cref="Orchestrator"/>의 <c>ProcessAsync</c>다.
    /// </summary>
    internal static TransactionQueue? PaymentQueue { get; private set; }

    /// <summary>Phase 14(P14-2) — PRD §3.1 <c>localhost:8002</c> 소켓 서버의 앱 수명 소유자.</summary>
    internal static PosSocketServer? PosServer { get; private set; }

    /// <summary>
    /// Phase 15(docs/payment_relay/development_plan.md P15-6) — PRD §4.1 결제 처리 순서를 조립하는
    /// 자리. <see cref="ReaderConnections"/>와 같은 이유로 정적 접근점 하나만 둔다. 이 프로퍼티 자체는
    /// 진단/디버깅 외 다른 코드가 참조할 필요가 없다(<see cref="PaymentQueue"/>가 이미
    /// <c>Orchestrator.ProcessAsync</c>를 위임으로 들고 있다) — 다른 정적 프로퍼티들과의 일관성,
    /// 그리고 필요 시 진단 하네스가 인스턴스에 접근할 수 있도록 노출해 둔다.
    /// </summary>
    internal static PaymentOrchestrator? Orchestrator { get; private set; }

    /// <summary>
    /// 단일 인스턴스 가드용 Mutex(docs/operations/development_plan.md P22-0 보강, 2026-09-01) — 관리자
    /// 권한 승격(UAC) 과정에서 exe가 중복 기동되는 현상이 실물 검증 중 발견됐다. 소유권을 얻은
    /// (새 인스턴스로 판정된) 프로세스만 이 필드를 보관하며, 앱 종료 시 <see cref="OnExit"/>에서
    /// 명시적으로 해제한다. .NET Mutex는 프로세스 종료 시 OS가 자동 회수하므로 이 명시적 해제가
    /// 없어도 안전하지만, 정상 종료 경로에서 즉시 해제해 두는 편이 재실행 지연을 줄인다.
    /// </summary>
    private Mutex? _singleInstanceMutex;

    /// <summary>
    /// 실행 중 표시 파일(docs/operations/PRD.md §7.4.1, Phase 59). 단일 인스턴스를 확보한 정식 인스턴스만 만든다 — 하네스 인자 실행·중복 인스턴스는
    /// null이라 표시 파일을 건드리지 않는다(development_plan "실수가 나기 쉬운 곳" ②). <see cref="OnExit"/>가 지운다.
    /// </summary>
    private AbnormalExitMarkerFile? _abnormalExitMarker;

    /// <summary>
    /// PC 시작 자동 실행 표시 인자(PRD_WPF.md 3.2, 2026-10-16). 설치 파일이 작업 스케줄러에 붙인다.
    /// 이 인자로 기동하면 홈 화면을 띄우지 않고 트레이 아이콘만 표시한다.
    /// </summary>
    private const string TrayStartArg = "--tray";

    /// <summary>
    /// 이미 실행 중인 인스턴스에 "홈 화면을 띄워라"를 알리는 이벤트(PRD_WPF.md 3.2, 2026-10-16).
    /// 실행 중인 인스턴스가 만들어 기다리고, 중복 실행된 프로세스가 열어 Set한다.
    /// </summary>
    private const string ShowWindowEventName = @"Local\KFTCTaxCAP_ShowWindow";

    private EventWaitHandle? _showWindowEvent;
    private RegisteredWaitHandle? _showWindowWait;

    /// <summary>
    /// 개발용 업데이트 적용 인자(docs/app_update/development_plan.md 착수 전 확정 D8, P47-2) — <c>--update-apply latest|x.y.z [tray]</c>.
    /// 화면 없이 엔진을 E2E로 돌리는 진입점이다. 진단 인자라 배포본은 무시하지만, 단일 인스턴스 가드는 거친다(로딩창 exe가 새 앱의
    /// Mutex로 "떴다"를 판단하므로 이 프로세스도 정식 인스턴스처럼 Mutex를 잡아야 한다).
    /// </summary>
    private const string UpdateApplyArg = "--update-apply";

    /// <summary>
    /// 개발용 비정상 종료 시험 인자(Phase 59 P59-3, docs/operations/PRD.md §7.7) — <c>--crash-test ui|thread|av|native-thread|stackoverflow|failfast</c>.
    /// 진단 인자라 배포본은 무시하지만, <see cref="UpdateApplyArg"/>처럼 단일 인스턴스 가드를 거쳐 정식 인스턴스로 기동한다(표시 파일이 쓰여야
    /// 다음 기동의 <c>S13</c> 판정까지 확인된다). 홈 화면이 그려진 뒤 3초 뒤에 죽는다. 자동 업데이트 확인은 진단 인자 기동이라 원래 건너뛴다.
    /// </summary>
    private const string CrashTestArg = "--crash-test";

    /// <summary>④ 완료 보고 백그라운드 재전송(P47-3). 인자 없는 기동·<c>--tray</c>·<c>--update-apply</c>에서만 만든다.</summary>
    private Services.Update.UpdateConfirmReporter? _confirmReporter;

    /// <summary><c>--update-apply</c> 엔진 실행 취소(앱 종료 시).</summary>
    private CancellationTokenSource? _updateApplyCts;

    /// <summary>
    /// 기동 때 ④ 보고기 시작 <b>전에</b> 읽어 둔 <c>INSTALL_RESULT</c>(Phase 49 P49-1). 없으면 null, 형식 오류도 값은 있음(<see cref="Services.Update.InstallResultRecord.IsWellFormed"/>).
    /// 자동 업데이트 생략 판정(D19)과 결과 알림 판정(P49-2, 계약 C11)이 쓴다. 보고기를 돌리지 않는 진단 기동에서는 읽지 않아 null.
    /// </summary>
    private Services.Update.InstallResultRecord? _startupInstallResult;

    /// <summary>
    /// 기동 때 <see cref="_startupInstallResult"/>와 함께 읽어 둔 업데이트 시작 경로(<c>PENDING_TRIGGER</c>, 계약 C24). 수동이면 결과 알림을 카드 대신 알림창으로.
    /// 값은 ④ 보고기가 <c>INSTALL_RESULT</c>와 함께 지운다. 보고기를 돌리지 않는 진단 기동에서는 읽지 않아 <see cref="Services.Update.UpdateTrigger.Unspecified"/>.
    /// </summary>
    private Services.Update.UpdateTrigger _startupUpdateTrigger = Services.Update.UpdateTrigger.Unspecified;

    /// <summary>자동 업데이트 기동 확인 취소(앱 종료 시, Phase 49 P49-1).</summary>
    private CancellationTokenSource? _autoCheckCts;

    /// <summary>자동 업데이트 확인 로딩창 ViewModel(UI 스레드에서 만든다)과 창. 1초가 지나야 창을 만든다(D21).</summary>
    private ViewModels.Update.UpdateProgressViewModel? _autoCheckProgress;

    private Views.Update.UpdateProgressWindow? _autoCheckWindow;

    /// <summary>
    /// 로딩창 exe가 환경 변수로 넘긴 화면 준비 이벤트 이름(Phase 49 P49-2, 계약 C13). 기동 직후 읽고 환경 변수는 지운다. 화면 준비 뒤 Set하고 비운다.
    /// 없거나 형식 밖이면 null.
    /// </summary>
    private string? _appReadyEventName;

    /// <summary>확인 결과를 처리했음 — 늦게 도착한 표시 요청을 무시한다.</summary>
    private bool _autoCheckFinished;

    /// <summary>
    /// Phase 60(docs/operations/PRD.md §8.2) — 이 프로세스가 감시 모드(<c>--watchdog</c>)로 떴음. <see cref="OnExit"/>·<see cref="OnSessionEnding"/>이
    /// 로그·정리를 하지 않게 한다(감시는 앱이 살아 있는 동안 아무것도 쓰지 않는다 — 실수 ④).
    /// </summary>
    private bool _isWatchdog;

    /// <summary>
    /// Phase 60 — 감시 프로세스가 환경 변수로 넘긴 재시작 이력(기동 직후 읽고 환경 변수는 지운다). 없거나 형식 밖이면 <see cref="RestartHistory.Empty"/>.
    /// 10분 창으로 정리해 두고, 이 앱이 띄우는 자기 감시 프로세스에 <c>at</c>만 넘긴다.
    /// </summary>
    private RestartHistory _restartHistory = RestartHistory.Empty;

#if !KFTC_DISTRIBUTION
    /// <summary>
    /// Phase 60 P60-3(docs/operations/development_plan.md 착수 전 확정 #7) — 개발용 반복 비정상 종료 시험 환경 변수. 값은 <see cref="CrashTest.Kinds"/> 중 하나.
    /// 정식 인스턴스(표시 파일을 쓴 인스턴스)가 기동을 마친 3초 뒤 <see cref="CrashTest.Crash"/>로 죽는다. 앱은 이 변수를 <b>지우지 않는다</b> — 감시 프로세스가
    /// 현재 환경을 복사해 다시 켜는 앱에 물려주므로(<see cref="WatchdogLauncher.BuildEnvironmentBlock"/>) 재시작된 앱도 같은 방식으로 죽어 반복 제한(4번째 중단)까지 확인된다.
    /// 배포 빌드에는 이 코드 자체가 없다.
    /// </summary>
    private const string DevCrashTestEnvName = "KFTCTAXCAP_DEV_CRASH_TEST";

    /// <summary><see cref="DevCrashTestEnvName"/>에서 읽은 유효한 종류(정식 인스턴스일 때만). 없거나 틀리면 null.</summary>
    private string? _devCrashKind;
#endif

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    private const int ASFW_ANY = -1;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Phase 60(docs/operations/PRD.md §8.2, development_plan 착수 전 확정 #5): 감시 모드는 맨 앞에서 갈라진다 — --tray 처리·배포본 인자 버리기(#if
        // KFTC_DISTRIBUTION)·단일 인스턴스 뮤텍스·로그 싱크·리소스 병합보다 먼저(실수 ③: 뒤에 두면 배포본에서 감시가 정식 앱으로 떠 단일 인스턴스에
        // 막혀 조용히 끝난다). 감시는 대상 pid가 끝나기를 백그라운드에서 기다리고(UI 스레드는 디스패처를 돌린다 — 로그오프를 막지 않음) 끝나면 Shutdown(0).
        if (WatchdogRunner.IsWatchdogArgs(e.Args))
        {
            _isWatchdog = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            WatchdogRunner.Start(e.Args, code => Dispatcher.BeginInvoke(new Action(() => Shutdown(code))));
            return;
        }

        // 배포본(KFTC_DISTRIBUTION — scripts/make_installer.ps1이 켠다, 2026-10-15)은 개발용 진단 인자를 전부
        // 무시하고 인자 없는 정상 기동과 똑같이 동작한다. 하네스 중에는 실 VAN 호출·반복 거래처럼 현장에서
        // 실수로 돌면 안 되는 것이 있고, 인자가 있으면 아래 단일 인스턴스 가드도 건너뛰기 때문이다.
        // 개발 PC의 Debug/Release 빌드(--memory-clear-test 등 Release 증적 포함)는 그대로 인자를 받는다.
        string[] args = e.Args;

        // --tray(PC 시작 자동 실행)는 진단 인자가 아니라 정식 기동 인자다 — 배포본에서도 받고, 떼어 낸 뒤
        // 인자 없는 정상 기동과 똑같이 단일 인스턴스 가드를 거친다(PRD_WPF.md 3.2, 2026-10-16).
        bool startInTray = args.Length == 1 && string.Equals(args[0], TrayStartArg, StringComparison.OrdinalIgnoreCase);
        if (startInTray)
            args = Array.Empty<string>();
#if KFTC_DISTRIBUTION
        string[] ignoredArgs = args;
        args = Array.Empty<string>();
#endif

        // 단일 인스턴스 가드(docs/operations/development_plan.md P22-0 보강, 2026-09-01): 로그 싱크
        // 구성보다도 먼저 체크한다 — 이미 살아있는 인스턴스가 있으면 이 프로세스는 로그 한 줄 남기지
        // 않고 조용히 즉시 종료한다(살아있는 인스턴스가 있다면 그쪽 로그에 흔적을 남기는 편이 더
        // 유용하지만, 그건 이 인스턴스가 할 일이 아니다). 개발용 진단 하네스 인자(--payment-flow-test
        // 등, 아래 분기 참고)가 있을 때는 가드를 건너뛴다 — 프로덕션 기동은 인자 없이 이뤄지므로,
        // 인자가 있으면 개발자가 의도적으로 여러 인스턴스/여러 하네스를 동시에 띄우는 상황으로
        // 간주한다.
        // --update-apply(P47-2, D8)는 진단 인자지만 정식 인스턴스처럼 단일 인스턴스 가드를 거친다(필드 주석 참고).
        bool isUpdateApply = args.Length > 0 && string.Equals(args[0], UpdateApplyArg, StringComparison.OrdinalIgnoreCase);
        if (isUpdateApply && !TryAcquireSingleInstance())
        {
            FileLogger.Warn(LogCategory.Update, $"[{UpdateApplyArg}] 이미 실행 중인 KFTCTaxCAP이 있음 — 실행 중인 KFTCTaxCAP을 먼저 종료하세요");
            Shutdown();
            return;
        }

        // --crash-test(Phase 59 P59-3)도 같은 이유로 가드를 거친다 — 단일 인스턴스를 확보해야 표시 파일이 쓰여 다음 기동 판정까지 확인된다.
        // 실행 중인 인스턴스가 있으면 죽지 않고 끝난다(그쪽 표시 파일·로그를 건드리지 않음).
        bool isCrashTest = args.Length > 0 && string.Equals(args[0], CrashTestArg, StringComparison.OrdinalIgnoreCase);
        if (isCrashTest && !TryAcquireSingleInstance())
        {
            FileLogger.Warn(LogCategory.App, $"[{CrashTestArg}] 이미 실행 중인 KFTCTaxCAP이 있음 — 죽지 않고 종료. 실행 중인 KFTCTaxCAP을 먼저 종료하세요");
            Shutdown();
            return;
        }

        if (args.Length == 0 && !TryAcquireSingleInstance())
        {
            // 사용자가 직접 다시 실행한 경우 실행 중인 인스턴스의 홈 화면을 앞으로 띄운다(PRD_WPF.md 3.2).
            // 자동 실행이 겹친 경우(--tray)는 창을 띄우지 않는다.
            if (!startInTray)
                SignalRunningInstanceToShow();
            Shutdown();
            return;
        }

        if (args.Length == 0 || isUpdateApply || isCrashTest)
            ListenForShowWindowRequests();

        // Phase 22(docs/operations/development_plan.md P22-3/P22-4, PRD.md §1.3-a/§1.3-d): 로그 싱크
        // 목록을 앱 기동 시 한 번 구성한다. 다른 모든 FileLogger 호출보다 먼저 실행돼야 한다.
        // FileLogSink는 파일에 렌더링해 남긴다. Phase 27(P27-5)부터 장애정보 확보는 메모리 링버퍼
        // (RingBufferSink, 제거됨) 대신 LogFileReader가 파일을 직접 슬라이스하는 방식으로 대체됐다.
        // 장래 원격 싱크는 여기에 인자를 추가하는 것만으로 병렬 연결된다.
        FileLogger.ConfigureSinks(new FileLogSink());

        // 2026-10-15(외부 업체 테스트 배포 전): 처리되지 않은 예외의 원인(종류·메시지·호출 위치)을 로그에 남긴다.
        // 그전에는 앱이 기록 없이 꺼졌다. 종료 동작은 바꾸지 않는다 — 기록만 하고, 죽을 예외는 예전처럼 죽는다.
        // 오류로 죽은 뒤 자동 재시작은 감시 프로세스(--watchdog, Phase 60 — docs/operations/PRD.md §8)가 맡는다(StartAbnormalExitMonitoring에서 띄운다).
        RegisterUnhandledExceptionLogging();

        // Phase 22(docs/operations/development_plan.md P22-5, PRD.md §1.2): 90일 보관 정리를 앱 기동
        // 시 1회 백그라운드로 수행한다(기동 경로를 블로킹하지 않음). 날짜가 바뀌어 새 로그 파일을
        // 처음 만들 때의 재실행은 FileLogSink가 자체적으로 트리거한다.
        LogRetentionCleaner.RunAtStartup();

        // Phase 8(docs/payment_relay/development_plan.md P8-4): 앱 기동 시 두 네이티브 DLL의 로드
        // 가능 여부를 미리 확인해 로그로 남긴다. 실제 함수 호출은 Phase 9/17 몫이며, 여기서는 로드
        // 실패해도 앱 기동을 막지 않는다(PRD §9).
        // 2026-09-17 사용자 요청 — 사람이 로그 파일을 눈으로 스크롤할 때 "여기서 새 프로세스가
        // 시작됐다"를 한눈에 알아볼 수 있도록, 기동 로그의 맨 앞에 눈에 띄는 구분선을 남긴다.
        FileLogger.WriteStartupBanner();
        FileLogger.Info(LogCategory.App, "애플리케이션 기동 시작");
        FileLogger.Info(LogCategory.App,
            $"[버전] KFTCTaxCAP {AppVersionInfo.InformationalVersion}" +
            (AppVersionInfo.ReleaseLabel.Length > 0 ? $" ({AppVersionInfo.ReleaseLabel})" : string.Empty) +
            $" | ReaderSerial.dll {AppVersionInfo.ReaderModuleFileVersion}");
        // Phase 49(P49-2, 계약 C13): 로딩창 exe가 넘긴 "화면 준비" 이벤트 이름 — 기동 직후 읽고 이 프로세스 환경에서 바로 지운다(이 앱이 띄우는
        // 자식 프로세스 — 다음 업데이트의 로딩창 exe 등 — 가 지난 이름을 물려받지 않게). 진단 인자가 아니므로 배포본도 읽는다. Set은 화면 준비 뒤.
        _appReadyEventName = Services.Update.AppReadySignal.TakeFromEnvironment();

        // Phase 60(PRD §8.2·§8.4, 실수 ②): 감시 프로세스가 넘긴 재시작 이력 — 같은 이유로 기동 직후 읽고 이 프로세스 환경에서 바로 지운다(이 앱이 띄우는
        // 다른 자식 — 업데이트 로딩창 exe → 새 앱 — 가 물려받아 "자동 재시작으로 기동"이 잘못 찍히지 않게). 감시에서 온 값(exit 있음)일 때만 기동 줄.
        _restartHistory = WatchdogLauncher.TakeRestartHistoryFromEnvironment().Prune(DateTime.UtcNow);
        if (_restartHistory.IsValid && _restartHistory.LastExitCode is uint previousExitCode)
            FileLogger.Info(LogCategory.App,
                $"자동 재시작으로 기동(최근 10분 {_restartHistory.TimesUtc.Count}/{AutoRestartPolicy.Limit}회) — 이전 실행 종료 코드 {AutoRestartPolicy.FormatExitCode(previousExitCode)}");

        // Phase 59(PRD §7.4): 실행 중 표시 파일 — 정식 인스턴스(단일 인스턴스 확보)만. 이전 것을 먼저 읽고 새로 쓴다. 판정은 백그라운드 1회.
        StartAbnormalExitMonitoring();

#if !KFTC_DISTRIBUTION
        // Phase 60 P60-3(확정 #7): 개발용 반복 비정상 종료 시험 — 정식 인스턴스만 읽는다(예약은 ContinueStartup 끝).
        ReadDevCrashTestFromEnvironment();
#endif

#if KFTC_DISTRIBUTION
        if (ignoredArgs.Length > 0)
            FileLogger.Warn(LogCategory.App, $"배포본이라 실행 인자를 무시함: {string.Join(" ", ignoredArgs)}", code: null, transactionId: null);
#endif

        // 2026-09-17 사용자 요청 — 기동 시점에 레지스트리에 저장된 설정값을 로그 한 줄로 남긴다.
        // 실기 테스트/장애 재현 시 "이번 실행이 어떤 설정으로 동작했는지"를 레지스트리를 직접 열어
        // 대조하지 않고도 로그만으로 바로 알 수 있게 하기 위함이다. 카드/PIN 등 민감정보는 전혀
        // 포함되지 않는 값들이라 그대로 남긴다. ShopSettingsService.Load()가 이상값을 발견하면
        // 평소처럼 자체적으로 WARN도 함께 남긴다(ShopSettingsService 클래스 요약 참고) — 부수 효과로
        // 이상 설정값도 기동 시점에 바로 드러난다.
        ReaderSettings readerSettings = new ReaderSettingsService().Load();
        FileLogger.Info(LogCategory.Settings,
            $"[설정] 리더기(SERIALPORT): Port1={readerSettings.Port1} Multipad1={readerSettings.Multipad1} " +
            $"Port2={readerSettings.Port2} Multipad2={readerSettings.Multipad2}");

        ShopSettings shopSettings = new ShopSettingsService().Load();
        FileLogger.Info(LogCategory.Settings,
            $"[설정] 가맹점(TCP/SERIALPORT): VAN_MODE={shopSettings.VanMode} KIOSK_ID=\"{shopSettings.KioskId}\" " +
            $"CardReadTimeout={shopSettings.CardReadTimeoutSeconds}s " +
            $"AutoUpdate={shopSettings.AutoUpdate} KeyinDim={shopSettings.KeyinDim}");

        string baseDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppDomain.CurrentDomain.BaseDirectory;
        NativeDllLoadSmokeTest.RunAll(baseDirectory);

        // Phase 17(P17-2/P17-3, 체크포인트 1 검증 M-2 수정): POS 전문 스키마 3종을 기동 시점에 강제로
        // 초기화한다. 스키마 생성자가 POSITION 연속성·총 길이를 자체 검증하므로, SPEC 표를 옮겨 적다
        // 틀렸다면 첫 결제 요청 때가 아니라 지금 즉시 드러난다 — DLL 로드 스모크(위)와 같은 취지다.
        // DLL 로드와 달리 이건 우리 코드의 자체 모순이라 조용히 넘기지 않고 그대로 던진다.
        PosSchemaRegistry.ValidateAtStartup();
        FileLogger.Info(LogCategory.App, "POS 전문 스키마 3종 검증 완료(POSITION 연속성·총 길이·라우팅 상수 일치)");

        // 컴팩트 모드 판정(임의 판단, 2026-08-14 Phase 6): SystemParameters.WorkArea.Height(작업
        // 표시줄 등을 제외한 가용 영역) 대신 SystemParameters.PrimaryScreenHeight(모니터 자체의
        // 해상도 높이)를 사용한다. PRD 원문이 "화면 높이(screen height) ≤800px"라고 명시하고
        // 있어 "이 화면(모니터) 자체가 저해상도인가"를 묻는 것에 가깝다고 판단했다 — WorkArea는
        // 작업표시줄 위치/크기에 따라 매번 달라져(예: 작업표시줄을 위/아래로 옮기거나 두껍게
        // 하면) 같은 모니터에서도 판정이 오락가락할 수 있는 반면, PrimaryScreenHeight는 모니터
        // 해상도 자체라 원본 MFC 앱의 의도(저해상도 화면 대응)에 더 안정적으로 부합한다. 둘 다
        // WPF에서는 96dpi 논리 픽셀 단위로 반환되므로 별도 DPI 스케일링은 필요 없다.
        bool isCompact = SystemParameters.PrimaryScreenHeight <= CompactHeightThreshold;

        // 개발/검증용(docs/alert_dialog/development_plan.md P38-5): `--alert-gallery compact`는 화면 높이와
        // 무관하게 컴팩트 리소스로 띄운다 — 개발 PC(1080)에서 컴팩트 모드(Malgun Gothic) 알림창을 확인하기 위함.
        if (args.Length > 1 && args[0].ToLowerInvariant() == "--alert-gallery" && args[1].ToLowerInvariant() == "compact")
            isCompact = true;
        // Phase 48(docs/app_update/development_plan.md P48-2): `--update-gallery compact`도 같은 이유로 컴팩트 리소스를 강제한다.
        if (args.Length > 1 && args[0].ToLowerInvariant() == "--update-gallery" && args[1].ToLowerInvariant() == "compact")
            isCompact = true;
        // 8차 Phase 55(docs/reader_update/development_plan.md 계약 C8): `--reader-update-gallery compact`도 같은 방식으로 컴팩트 리소스를 강제한다.
        if (args.Length > 1 && args[0].ToLowerInvariant() == "--reader-update-gallery" && args[1].ToLowerInvariant() == "compact")
            isCompact = true;
        // 8차 Phase 55 P55-4(2026-12-09 사용자 요청): `--home compact` — 실제 흐름(홈 → 리더기 설정 → 업데이트 등)을 화면 높이와 무관하게 컴팩트 리소스로 확인한다.
        // 배포본은 진단 인자를 버리므로 영향 없음.
        if (args.Length > 1 && args[0].ToLowerInvariant() == "--home" && args[1].ToLowerInvariant() == "compact")
            isCompact = true;

        // Phase 49(docs/app_update/development_plan.md P49-1·계약 C12·D25): 앱이 실제로 고른 모드를 로딩창 exe 인자(--compact)용으로 기록한다.
        Services.Update.UpdaterDisplay.IsCompact = isCompact;

        var typographySource = isCompact
            ? new Uri("Themes/Typography.Compact.xaml", UriKind.Relative)
            : new Uri("Themes/Typography.xaml", UriKind.Relative);
        var layoutSource = isCompact
            ? new Uri("Themes/Layout.Compact.xaml", UriKind.Relative)
            : new Uri("Themes/Layout.xaml", UriKind.Relative);

        // 순서 중요: Buttons.xaml이 Layout.xaml 키를, Typography/Buttons/ComboBox 등이 Colors.xaml
        // 브러시를 자기 파싱 시점에 StaticResource로 즉시 참조하므로 반드시 이 순서로 병합해야
        // 한다(App.xaml 상단 주석 참고).
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("Themes/Colors.xaml", UriKind.Relative) });
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = typographySource });
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = layoutSource });
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("Themes/Buttons.xaml", UriKind.Relative) });
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("Themes/ComboBox.xaml", UriKind.Relative) });
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("Themes/ToggleSwitch.xaml", UriKind.Relative) });
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("Themes/TextBox.xaml", UriKind.Relative) });
        // Phase 38(docs/alert_dialog/PRD.md §5.1): 알림창 치수·스타일. Colors·Typography·Buttons 키를 참조하므로
        // 반드시 그 뒤에 병합한다.
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("Themes/Alert.xaml", UriKind.Relative) });
        // Phase 48(docs/app_update/PRD.md §5.6): 업데이트 창·전체 내역 창 공용 스타일. Colors·Typography·Layout·Buttons 키를 참조하므로 그 뒤에 병합한다.
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("Themes/Update.xaml", UriKind.Relative) });

        // Phase 12(P12-1): 리더기 설정 화면이 열리기 전에도 레지스트리에 설정된 포트를 앱 기동 시
        // 미리 연다(PRD §2.2.2 "항상 열어둔다"). 열기 실패해도 여기서 모달을 띄우지 않는다 — 이
        // 앱은 트레이 상주로 자동 최소화 기동하므로(원본 동작), 기동 직후 모달은 사용자가 보지도
        // 못한 채 포커스만 뺏는다. 실패한 포트는 다음 명령 시 SendCommandSafe(P10-3)가 자동으로
        // 재오픈을 시도한다.
        ReaderConnections = new ReaderConnectionManager(new ReaderSettingsService());
        ReaderConnections.InitializeFromSettings();

        // Phase 13(P13-1): 결제 알림창 배경 3장을 미리 디코드해 캐시(표시 지연 방지).
        PaymentNoticeBackgroundSource.WarmUp();

        // Phase 15(P15-6~P15-9), Phase 17(P17-5)에서 3전문 구조로 재구성: 결제 Flow 조립. 리더기1/2를
        // IReaderEndpoint로 감싸고(P15-2 어댑터), 하나의 IntegrityCheckStore/IntegrityCheckService를
        // 공유시킨다(App.ReaderConnections의 Reader1/Reader2 순서를 그대로 따름 — PaymentOrchestrator
        // 클래스 주석의 "인덱스 0=리더기1" 전제). VAN은 실제 FNAISCRDVAN(VanService, 2026-10-06 스텁에서 교체).
        var integrityStore = new IntegrityCheckStore();
        var observedIdentityStore = new ObservedIdentityStore();
        var lastTransactionResponseStore = new LastTransactionResponseStore();
        var integrityCheckService = new IntegrityCheckService(integrityStore);
        var readerEndpoints = new IReaderEndpoint[]
        {
            new ReaderEndpoint(ReaderConnections.Reader1, integrityCheckService),
            new ReaderEndpoint(ReaderConnections.Reader2, integrityCheckService),
        };
        IPaymentNoticePresenter paymentPresenter = new PaymentNoticePresenter();
        // Phase 51(docs/operations/development_plan.md P51-3): --memscan-test hw에서만 관측 장치를 켜고 알림창을 상태 알림
        // 데코레이터로 감싼다. 인자 없는 실행·배포 빌드(인자를 버림)는 이 분기를 타지 않아 관측 장치 null, 알림창·처리 위임 그대로.
        bool isMemscanHw = args.Length > 1 && args[0].ToLowerInvariant() == "--memscan-test" && args[1].ToLowerInvariant() == "hw";
        MemoryResidueRoundRunner? memscanHwRunner = null;
        if (isMemscanHw)
            paymentPresenter = MemoryResidueHwHarness.Install(paymentPresenter, out memscanHwRunner);
        // 2026-11-17 누수 측정(진단용) — --leak-test 902614에서만 PIN 화면 진입 시 테스트 PIN을 자동으로 넣는다(LeakTestHarness 주석).
        if (args.Length > 1 && args[0].ToLowerInvariant() == "--leak-test" && (args[1] == "902614" || args[1].ToLowerInvariant() == "soak"))
            paymentPresenter = LeakTestHarness.WrapForAutoPin(paymentPresenter);
        // 2026-10-06 — VAN 서버 개발 완료로 스텁(StubVanRelayService)에서 실제 FNAISCRDVAN 호출로 교체.
        // 스텁으로 되돌리려면 아래를 new StubVanRelayService()로 바꾼다(검증 하네스는 계속 스텁을 쓴다).
        var vanRelay = new VanService();
        Orchestrator = new PaymentOrchestrator(readerEndpoints, integrityStore, observedIdentityStore, lastTransactionResponseStore, paymentPresenter, SetupScreenGate, vanRelay);

        // Phase 14(P14-2/P14-3): 소켓 서버 + 단일 워커 Queue 기동. 8002 포트가 이미 사용 중이어도
        // (PRD §9) 앱 기동은 막지 않는다 — PosServer.Start()가 실패를 로그로만 남기고 넘어간다.
        // Phase 49(P49-1, 계약 C9): 여기까지가 기동 1단계다. 리스닝 시작(PosServer.Start)은 자동 업데이트 확인이 끝난 뒤 2단계(ContinueStartup)에서 한다.
        Func<Protocol.Pos.PosRequestTelegram, System.Threading.Tasks.Task<Protocol.Pos.IPosOutboundResponse>> paymentProcessor = Orchestrator.ProcessAsync;
        if (memscanHwRunner is not null)
            paymentProcessor = memscanHwRunner.WrapProcessor(paymentProcessor); // Phase 51 — POS 응답코드(경로 구분) 수집, hw 전용
        PaymentQueue = new TransactionQueue(paymentProcessor);
        PosServer = new PosSocketServer(PaymentQueue);

        // Phase 49(P49-1, 계약 C9·C11): INSTALL_RESULT는 2단계의 ④ 보고기가 읽고 지운다 — 자동 업데이트 생략 판정(D19)과 결과 알림(P49-2)은
        // 보고기 시작 전에 여기서 읽어 둔 값을 쓴다(보고기를 돌리는 기동에서만 읽는다 — 하네스 기동은 실제 값을 건드리지 않음).
        bool runsConfirmReporter = args.Length == 0 || isUpdateApply;
        _startupInstallResult = runsConfirmReporter ? new Services.Update.UpdatePendingStore().ReadInstallResult() : null;
        // 계약 C24: 시작 경로도 보고기 시작 전에 같이 읽는다(보고기가 INSTALL_RESULT와 함께 지움). 업데이트 직후 기동일 때만 로그에 남긴다.
        if (runsConfirmReporter)
        {
            _startupUpdateTrigger = new Services.Update.UpdatePendingStore().ReadTrigger(out string? rawTrigger);
            if (_startupInstallResult is not null || rawTrigger is not null)
                FileLogger.Info(LogCategory.Update,
                    $"[업데이트 시작 경로] PENDING_TRIGGER={(rawTrigger is null ? "(없음)" : "\"" + rawTrigger + "\"")} → {_startupUpdateTrigger}");
        }

        // 자동 업데이트 확인(PRD §6, D18~D21). 대상 = 인자 없는 기동·--tray(배포본은 인자를 버리므로 늘 대상).
#if KFTC_UPDATE_DISABLED
        // 업데이트 기능을 끈 빌드(make_installer.ps1 -DisableUpdate, 2026-11-04 외부 업체 1.0.1 제공용) — 설정과 관계없이 확인하지 않는다.
        bool autoUpdateOn = false;
        FileLogger.Info(LogCategory.Update, $"[자동 업데이트] 업데이트 기능을 끈 빌드 — 가맹점 설정 값({shopSettings.AutoUpdate})과 관계없이 확인하지 않음");
#else
        bool autoUpdateOn = shopSettings.AutoUpdate;
#endif
        var autoInput = new Services.Update.AutoUpdateCheckInput(
            isTargetLaunch: args.Length == 0,
            autoUpdateOn: autoUpdateOn,
            installResultPresent: _startupInstallResult is not null,
            relaunchInTray: startInTray);
        Services.Update.AutoUpdateSkipReason autoSkip = Services.Update.AutoUpdateCheck.Evaluate(autoInput);
        if (autoSkip == Services.Update.AutoUpdateSkipReason.None && BeginAutoUpdateCheck(autoInput, args, startInTray, isUpdateApply))
        {
            // 확인이 끝나면 FinishAutoUpdateCheck가 2단계로 잇는다(OnStartup이 돌아간 뒤라 StartupUri 대신 창을 직접 만든다).
            base.OnStartup(e);
            return;
        }

        // 비대상 기동(진단 인자·OFF·INSTALL_RESULT 있음)·확인 시작 실패 — 지금과 같은 순서로 곧바로 2단계.
        if (autoSkip != Services.Update.AutoUpdateSkipReason.None)
            Services.Update.AutoUpdateCheck.LogSkipped(autoSkip, autoInput);
        ContinueStartup(args, startInTray, isUpdateApply);
        base.OnStartup(e);
    }

    /// <summary>
    /// 기동 2단계(Phase 49 P49-1, 계약 C9) — 결제 소켓 서버 리스닝 → ④ 보고기 → 창 분기. 비대상 기동은 <see cref="OnStartup"/> 안에서 곧바로,
    /// 자동 업데이트 확인을 한 기동은 확인이 끝난 뒤(<see cref="FinishAutoUpdateCheck"/>) UI 스레드에서 부른다.
    /// 대상 기동(인자 없음·<c>--tray</c>)의 홈 창은 언제 불려도 같게 직접 만든다(<see cref="Application.StartupUri"/>는 <c>OnStartup</c> 뒤에는 쓰이지 않음).
    /// </summary>
    private void ContinueStartup(string[] args, bool startInTray, bool isUpdateApply)
    {
        // Phase 14(P14-2/P14-3): 소켓 서버 리스닝 시작. 8002 포트가 이미 사용 중이어도(PRD §9) 앱 기동은 막지 않는다 —
        // PosServer.Start()가 실패를 로그로만 남기고 넘어간다.
        PosServer!.Start();

        // Phase 47(docs/app_update/development_plan.md P47-3, PRD §4.2 8단계): 새 버전 첫 기동이면 ④ 완료 보고를 백그라운드로 보낸다.
        // Start()는 바로 돌아오고 레지스트리 읽기부터 전부 백그라운드라 결제 서버 시작·화면 표시를 기다리게 하지 않는다. 진단 인자
        // 기동(하네스)에서는 돌리지 않는다 — 실제 대기 값을 하네스가 지우면 안 되므로.
        if (args.Length == 0 || isUpdateApply)
        {
            _confirmReporter = Services.Update.UpdateConfirmReporter.CreateDefault();
            _confirmReporter.Start();
        }

        if (isUpdateApply)
        {
            StartUpdateApply(args);
        }
        else if (args.Length > 0 && string.Equals(args[0], CrashTestArg, StringComparison.OrdinalIgnoreCase))
        {
            StartCrashTest(args);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--gallery")
        {
            StartupUri = new Uri("Views/StyleGalleryWindow.xaml", UriKind.Relative);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--home")
        {
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--shop-setup")
        {
            // 개발/회귀 검증용(P23-3 완료 조건, 최종 산출물 아님) — app.manifest가
            // requireAdministrator라 UIPI 때문에 자동화 클릭으로 홈 화면 카드를 눌러 이 창을 여는
            // 경로를 재현할 수 없어(HomeWindow 자동화 시도, 2026-09-02), --home/--gallery와 같은
            // 패턴으로 이 창을 직접 띄워 스크린샷 대조가 가능하게 한다.
            StartupUri = new Uri("Views/ShopSetupWindow.xaml", UriKind.Relative);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--home-notice-test")
        {
            // 개발/회귀 검증용(docs/payment_relay/development_plan.md P13-4): 홈 화면을 먼저 띄운 뒤
            // 2초 후 알림창을 같은 프로세스에서 띄워, "알림창이 홈 화면을 전면에 끌어올리지 않는다"를
            // 실기로 재현할 수 있게 한다. StartupUri만으로는 창을 하나만 띄울 수 있어 별도 분기로 둔다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                new PaymentNoticeWindow().Show();
            };
            timer.Start();
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--notice-van-processing-test")
        {
            // 개발/회귀 검증용(P13-5 완료 조건 "VanProcessing 중 ESC를 눌러도 취소가 발생하지 않음"):
            // 3초 자동 순환 데모(PaymentNoticeWindow())는 상태가 계속 바뀌어 타이밍을 맞추기 어려우므로,
            // State를 VanProcessing으로 고정한 채(순환 없이) 띄워 ESC 게이팅을 정확히 재현/검증한다.
            var vm = new PaymentNoticeViewModel { State = PaymentNoticeState.VanProcessing };
            var window = new PaymentNoticeWindow(vm);
            MainWindow = window;
            // 취소하면 창을 닫아 종료한다(2026-10-12). VanProcessing 중 ESC가 게이트를 뚫는 결함이 있다면
            // 창이 닫히므로 오히려 더 잘 드러난다.
            vm.Canceled += (_, _) => window.Close();
            window.Show();

            // VanProcessing 상태에서는 취소 버튼이 항상 disabled로 보이므로(정상 게이팅이든, ESC가
            // 게이트를 뚫고 실제로 취소해버린 버그든 겉보기엔 똑같다), 5초 뒤 IcCardRequest로 전환해
            // "여전히 취소 가능한지"(_canceled가 실제로는 false인지)를 눈으로 구분할 수 있게 한다.
            // 화면 확인용: `--notice-van-processing-test hold`는 IC로 전환하지 않고 거래중을 계속 유지한다
            // (Phase 42, 실제 결제 흐름에서는 거래중이 너무 빨리 지나가 눈으로 보기 어려워 추가).
            bool hold = args.Length > 1 && args[1].ToLowerInvariant() == "hold";
            if (!hold)
            {
                var revealTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                revealTimer.Tick += (_, _) =>
                {
                    revealTimer.Stop();
                    vm.State = PaymentNoticeState.IcCardRequest;
                };
                revealTimer.Start();
            }
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--notice-card-test")
        {
            // 개발용(2026-11-11): 카드 요청(IC) 상태로 고정해 띄운다 — 맨 앞 유지·결제 화면 잠금 확인용. `lock`이면 차단막까지.
            // `retry`면 응답코드 12 뒤 IC 재삽입 안내 상태(2026-12-02 보안인증 수정사항 3).
            bool retry = System.Linq.Enumerable.Any(System.Linq.Enumerable.Skip(args, 1), a => a.ToLowerInvariant() == "retry");
            var vm = new PaymentNoticeViewModel { State = retry ? PaymentNoticeState.IcRetryCardRequest : PaymentNoticeState.IcCardRequest };
            var window = new PaymentNoticeWindow(vm) { LockScreen = System.Linq.Enumerable.Any(System.Linq.Enumerable.Skip(args, 1), a => a.ToLowerInvariant() == "lock") };
            MainWindow = window;
            vm.Canceled += (_, _) => window.Close();
            window.Show();
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--notice-pin-test")
        {
            // 개발/회귀 검증용(P18-2 완료 조건 "PIN 상태로 띄워 스크린샷 대조"): State를 PinEntry로
            // 고정한 채(순환 없이) 띄워 레이아웃을 확인한다. --notice-van-processing-test와 같은 패턴.
            var vm = new PaymentNoticeViewModel { State = PaymentNoticeState.PinEntry };
            // `--notice-pin-test lock` — 결제 화면 잠금(차단막)까지 켜서 확인(2026-11-11).
            var window = new PaymentNoticeWindow(vm) { LockScreen = args.Length > 1 && args[1].ToLowerInvariant() == "lock" };
            MainWindow = window;
            // 취소를 받아 줄 결제 흐름이 없으므로 취소하면 창을 닫아 종료한다(2026-10-12 사용자 요청).
            vm.Canceled += (_, _) => window.Close();
            window.Show();
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--presenter-test")
        {
            // 개발/회귀 검증용(P13-6 완료 조건): IPaymentNoticePresenter의 모든 메서드를 백그라운드
            // 스레드에서 호출해 예외 없이 동작하는지, 닫힌 뒤 ChangeState/Close가 조용히 무시되는지,
            // Canceled 이벤트가 취소 1회당 정확히 1번만 발생하는지 확인한다. 각 단계 사이에 사람이
            // 취소 버튼/ESC를 눌러볼 시간(대기 구간)을 둔다 — 로그(FileLogger)로 결과 확인.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var presenter = new PaymentNoticePresenter();
            int cancelCount = 0;
            presenter.Canceled += (_, _) =>
            {
                cancelCount++;
                FileLogger.Info($"[presenter-test] Canceled 이벤트 발생 (누적 {cancelCount}회)");
            };

            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    presenter.Show(PaymentNoticeState.IcCardRequest);
                    FileLogger.Info("[presenter-test][BG] Show(IcCardRequest) 성공");
                    System.Threading.Thread.Sleep(1000);

                    presenter.ChangeState(PaymentNoticeState.FallbackCardRequest);
                    FileLogger.Info("[presenter-test][BG] ChangeState(FallbackCardRequest) 성공");
                    System.Threading.Thread.Sleep(1000);

                    presenter.ChangeState(PaymentNoticeState.VanProcessing);
                    FileLogger.Info("[presenter-test][BG] ChangeState(VanProcessing) 성공");
                    System.Threading.Thread.Sleep(1000);

                    presenter.ChangeState(PaymentNoticeState.IcCardRequest);
                    FileLogger.Info("[presenter-test][BG] ChangeState(IcCardRequest) 성공 — 이제 취소 가능 상태, 15초 대기(수동 취소 테스트 구간)");
                    System.Threading.Thread.Sleep(15000);

                    presenter.Close();
                    FileLogger.Info("[presenter-test][BG] Close() 성공");

                    presenter.Close();
                    FileLogger.Info("[presenter-test][BG] Close() 재호출(이미 닫힘) — 예외 없이 통과했으면 성공, 위 경고 로그 확인");

                    presenter.ChangeState(PaymentNoticeState.IcCardRequest);
                    FileLogger.Info("[presenter-test][BG] 닫힌 뒤 ChangeState() — 예외 없이 통과했으면 성공, 위 경고 로그 확인");

                    FileLogger.Info($"[presenter-test] 전체 완료 — 예외 없음, Canceled 누적 {cancelCount}회");
                }
                catch (Exception ex)
                {
                    FileLogger.Error(LogCategory.App, $"[presenter-test][BG] 예외 발생: {ex}");
                }
            });
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--esc-hook-stress-test")
        {
            // 개발/회귀 검증용(docs/payment_relay/development_plan.md P13-5 완료 조건 "10회 연속
            // 열고 닫은 뒤에도 훅이 남아 있지 않음"): 알림창을 같은 프로세스에서 10회 연속 열고 닫아
            // ESC 훅 설치/해제(PaymentNoticeKeyboardHook.Install/Uninstall)가 누적 실패 없이 반복되는지
            // 확인한다. 훅 설치는 Loaded에서, 해제는 Closed에서 일어나며, Show()가 반환하기 전에
            // Loaded가 처리되므로(WPF가 Show() 안에서 그만큼 디스패처를 펌프함) 메시지 펌프 없이도
            // 안전하다. 예외 없이 끝까지 돌면 성공 — 끝나면 조용히 종료한다.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            for (int i = 0; i < 10; i++)
            {
                var window = new PaymentNoticeWindow();
                window.Show();
                window.Close();
            }
            FileLogger.Info("ESC 훅 스트레스 테스트(알림창 10회 연속 열고 닫기) 완료 — 예외 없음");
            Shutdown();
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--pos-client-test")
        {
            // 개발/회귀 검증용(P14-3/P14-4/P14-5 완료 조건, 최종 산출물 아님): 소켓 서버가 이미
            // 기동돼 있으므로(위에서 Start() 완료) 백그라운드에서 이 프로세스 자신에게 클라이언트로
            // 접속해 시나리오를 재현한다. UI는 홈 화면을 그대로 띄워 앱이 평소처럼 동작함을 같이 보여준다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(PosClientTestScenarios.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--rtms-test")
        {
            // 개발/회귀 검증용(docs/app_update/development_plan.md P46-1 완료 조건, 최종 산출물 아님): RTMS 프로토콜
            // 계층(Protocol/Rtms/ — 버전 변환·multipart 파서·응답 판별·JSON)을 네트워크 없이 검증한다. 모드는 두 번째
            // 인자 — self(오프라인) / mock [포트](P46-4, 가짜 서버 KFTCTaxCAP.RtmsMock 대상 시나리오 13개 — 가짜 서버를
            // 먼저 실행해 둬야 한다, 실행 방법은 RtmsMockTestScenarios 주석). UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);

            string rtmsTestMode = args.Length > 1 ? args[1].ToLowerInvariant() : string.Empty;
            if (rtmsTestMode == "self")
            {
                // P46-1(Protocol/Rtms) + P46-2(Services/Update — 주소·식별값·검증·클라이언트 오류 처리)를 함께 돌린다.
                System.Threading.Tasks.Task.Run(() =>
                {
                    bool protocolOk = RtmsProtocolSelfTest.RunAll();
                    bool serviceOk = RtmsServiceSelfTest.RunAll();
                    FileLogger.Info(
                        "[rtms-test self] [전체] 완료 — " +
                        $"P46-1={(protocolOk ? "통과" : "실패")}, P46-2={(serviceOk ? "통과" : "실패")}, " +
                        $"종합={(protocolOk && serviceOk ? "통과" : "실패")}");
                });
            }
            else if (rtmsTestMode == "mock"
                     && (args.Length < 3 || (int.TryParse(args[2], System.Globalization.NumberStyles.None,
                             System.Globalization.CultureInfo.InvariantCulture, out int parsedPort) && parsedPort is > 0 and <= 65535)))
            {
                int mockPort = args.Length >= 3 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 18080;
                System.Threading.Tasks.Task.Run(() => RtmsMockTestScenarios.RunAll(mockPort));
            }
            else
            {
                // 인자 누락·잘못된 모드·잘못된 포트 — 예외 없이 사용법만 로그로 남기고 정상 진행.
                FileLogger.Info("[rtms-test] 사용법: --rtms-test self | --rtms-test mock [포트(1~65535, 기본 18080)]");
            }
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--update-test")
        {
            // 개발/회귀 검증용(docs/app_update/development_plan.md P47-6 완료 조건, 최종 산출물 아님): 업데이트 적용 엔진·압축 해제·
            // 완료 보고 대기·핸드오프·④ 재전송을 검증한다. self(오프라인) / mock [포트](가짜 서버 KFTCTaxCAP.RtmsMock 대상 시나리오 16개 —
            // 가짜 서버를 먼저 실행해 둬야 한다, 실행 방법은 UpdateTestScenarios 주석). 실제 UPDATE 레지스트리 값·가맹점 설정·업데이트
            // 폴더는 건드리지 않는다(테스트 하위 키·임시 폴더만). ④ 보고기(UpdateConfirmReporter.CreateDefault)는 이 경로에서 시작하지 않는다.
            // UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);

            string updateTestMode = args.Length > 1 ? args[1].ToLowerInvariant() : string.Empty;
            if (updateTestMode == "self")
            {
                System.Threading.Tasks.Task.Run(UpdateTestScenarios.RunSelf);
            }
            else if (updateTestMode == "mock"
                     && (args.Length < 3 || (int.TryParse(args[2], System.Globalization.NumberStyles.None,
                             System.Globalization.CultureInfo.InvariantCulture, out int parsedUpdatePort) && parsedUpdatePort is > 0 and <= 65535)))
            {
                int updateMockPort = args.Length >= 3 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 18080;
                System.Threading.Tasks.Task.Run(() => UpdateTestScenarios.RunMock(updateMockPort));
            }
            else
            {
                // 인자 누락·잘못된 모드·잘못된 포트 — 예외 없이 사용법만 로그로 남기고 정상 진행.
                FileLogger.Info("[update-test] 사용법: --update-test self | --update-test mock [포트(1~65535, 기본 18080)]");
            }
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--update-ui-test")
        {
            // 개발/회귀 검증용(docs/app_update/development_plan.md P48-5 완료 조건, 최종 산출물 아님): 수동 업데이트 창 ViewModel을 운영 코드
            // 그대로 검증한다(알림·질문 응답·로딩창·앱 종료 처리기, 진행 중 거래, 키오스크 고유번호만 바꿔 끼움). self(오프라인) / mock [포트]
            // (가짜 서버 KFTCTaxCAP.RtmsMock 대상 시나리오 14개 + 뒷정리 — 가짜 서버를 먼저 실행해 둬야 한다, 실행 방법은 UpdateUiTestScenarios 주석).
            // 엔진은 운영 UpdateEngine + 핸드오프 기록만. 실제 UPDATE 레지스트리 값·가맹점 설정·업데이트 폴더는 건드리지 않는다. UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);

            string updateUiTestMode = args.Length > 1 ? args[1].ToLowerInvariant() : string.Empty;
            if (updateUiTestMode == "self")
            {
                System.Threading.Tasks.Task.Run(UpdateUiTestScenarios.RunSelf);
            }
            else if (updateUiTestMode == "mock"
                     && (args.Length < 3 || (int.TryParse(args[2], System.Globalization.NumberStyles.None,
                             System.Globalization.CultureInfo.InvariantCulture, out int parsedUpdateUiPort) && parsedUpdateUiPort is > 0 and <= 65535)))
            {
                int updateUiMockPort = args.Length >= 3 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 18080;
                System.Threading.Tasks.Task.Run(() => UpdateUiTestScenarios.RunMock(updateUiMockPort));
            }
            else
            {
                // 인자 누락·잘못된 모드·잘못된 포트 — 예외 없이 사용법만 로그로 남기고 정상 진행.
                FileLogger.Info("[update-ui-test] 사용법: --update-ui-test self | --update-ui-test mock [포트(1~65535, 기본 18080)]");
            }
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--update-auto-test")
        {
            // 개발/회귀 검증용(docs/app_update/development_plan.md P49-5 완료 조건, 최종 산출물 아님): 자동 업데이트 기동 확인(AutoUpdateCheck)·결과 알림
            // 판정·문구·로딩창 exe 디자인 값 일치(C14)를 운영 코드 그대로 검증한다. self(오프라인) / mock [포트](가짜 서버 KFTCTaxCAP.RtmsMock 대상 — 가짜 서버를
            // 먼저 실행해 둬야 한다, 실행 방법은 UpdateAutoTestScenarios 주석). 엔진은 운영 UpdateEngine(5초 클라이언트) + 핸드오프 기록만. 진단 인자라 이 기동 자체는
            // 자동 업데이트 확인 대상이 아니다(D18). 실제 UPDATE 레지스트리 값·가맹점 설정·업데이트 폴더는 건드리지 않는다. UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);

            string updateAutoTestMode = args.Length > 1 ? args[1].ToLowerInvariant() : string.Empty;
            if (updateAutoTestMode == "self")
            {
                System.Threading.Tasks.Task.Run(UpdateAutoTestScenarios.RunSelf);
            }
            else if (updateAutoTestMode == "mock"
                     && (args.Length < 3 || (int.TryParse(args[2], System.Globalization.NumberStyles.None,
                             System.Globalization.CultureInfo.InvariantCulture, out int parsedUpdateAutoPort) && parsedUpdateAutoPort is > 0 and <= 65535)))
            {
                int updateAutoMockPort = args.Length >= 3 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 18080;
                System.Threading.Tasks.Task.Run(() => UpdateAutoTestScenarios.RunMock(updateAutoMockPort));
            }
            else
            {
                // 인자 누락·잘못된 모드·잘못된 포트 — 예외 없이 사용법만 로그로 남기고 정상 진행.
                FileLogger.Info("[update-auto-test] 사용법: --update-auto-test self | --update-auto-test mock [포트(1~65535, 기본 18080)]");
            }
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--repeat-transactions-test")
        {
            // 개발/회귀 검증용(docs/payment_relay/development_plan.md P21-4 완료 조건, 최종 산출물
            // 아님): 501008(카드리딩 없음)을 50회 반복 처리하며 이 프로세스의 핸들/WorkingSet 추이를
            // 5회마다 로그에 남긴다 — PRD §9 "장시간 실행 시 메모리 누수 없음"을 확인하는 용도.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(RepeatedTransactionResourceTest.Run);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--leak-test")
        {
            // 2026-11-17 누수 측정(진단용, 최종 산출물 아님): 실제 리더기·알림창·VAN 배선 그대로 자기 8002에 같은 전문을 반복하고
            // 5회마다 강제 GC 뒤 메모리·핸들·GDI/USER를 기록한다. 사용법: --leak-test 501008|800000|902614 [횟수, 기본 30].
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            string leakType = args.Length > 1 ? args[1] : "501008";
            if (leakType.ToLowerInvariant() == "soak")
            {
                // --leak-test soak <간격초, 기본 60> [시간, 기본 24] — 장기 실행(LeakTestHarness.RunSoak).
                int soakSeconds = args.Length > 2 && int.TryParse(args[2], out int sec) && sec > 0 ? sec : 60;
                double soakHours = args.Length > 3 && double.TryParse(args[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double h) && h > 0 ? h : 24;
                System.Threading.Tasks.Task.Run(() => LeakTestHarness.RunSoak(TimeSpan.FromSeconds(soakSeconds), TimeSpan.FromHours(soakHours)));
            }
            else
            {
                int leakCount = args.Length > 2 && int.TryParse(args[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) && n > 0 ? n : 30;
                System.Threading.Tasks.Task.Run(() => LeakTestHarness.Run(leakType, leakCount));
            }
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--payment-flow-test")
        {
            // 개발/회귀 검증용(P15-10 완료 조건, 최종 산출물 아님): PaymentOrchestrator(P15-6~P15-9)를
            // FakeReaderEndpoint 등 가짜 부품으로 감싼 별도 인스턴스를 만들어 실장비 없이 15개
            // 시나리오를 재현한다 — App.Orchestrator(실제 하드웨어에 연결됨)는 건드리지 않는다.
            // UI는 홈 화면을 그대로 띄워 알림창(PaymentNoticeWindow)이 정상 동작함을 같이 보여준다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(PaymentFlowTestScenarios.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--van-call-test")
        {
            // 개발/회귀 검증용(docs/payment_relay/development_plan.md P20-3 완료 조건, 최종 산출물
            // 아님): VanService(Phase 20)를 직접 만들어 FNAISCRDVAN을 실제로 호출한다. App.Orchestrator
            // 의 VAN 배선(2026-10-06부터 VanService)과 별개로 동작한다 — VAN 배선은
            // 건드리지 않는다. VAN 서버가 아직 없어 기대 결과는 통신 실패(D01/D02)이고, 확인하는 것은
            // 호출이 크래시 없이 성립하는가다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(VanCallTestScenarios.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--keydown-test")
        {
            // 개발/회귀 검증용(docs/operations/development_plan.md P24-5 완료 조건, 최종 산출물
            // 아님): KeyDownloadService(P24-4)를 FakeKeyDownloadReaderEndpoint/FakeKeyDownloadVanClient
            // 로 감싼 별도 인스턴스를 만들어 실장비·VAN 서버 없이 5단계 시퀀스 전체(성공 경로 +
            // 실패 시나리오 7종)와 PRD.md §3.3 바이트 slicing을 재현한다 — 운영 배선(P24-6)은 건드리지
            // 않는다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(KeyDownloadTestScenarios.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--secure-clear-self-test")
        {
            // 개발/회귀 검증용(docs/operations/development_plan.md P25-1 완료 조건, 최종 산출물
            // 아님): SecureClear(Phase 25) 자체가 Release 빌드에서 JIT 최적화(dead store
            // elimination)로 무력화되지 않는지만 확인한다 — 전체 파이프라인 심사 증적 하네스는
            // P25-9(--memory-clear-test)가 별도로 만든다. UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(SecureClearSelfTest.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--pin-encryption-test")
        {
            // 개발/회귀 검증용(docs/payment_relay/development_plan.md P44-4 완료 조건, 최종 산출물
            // 아님): 902614 #51 SEED 암호화(SeedCipher RFC 4269 벡터, MASTKEY2.key 로드, 기존 시스템
            // 실데이터 KAT, 운영 경로 왕복, 오류 경로)를 확인한다. 소켓·리더기 불필요. UI는 홈 화면을
            // 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(PinEncryptionSelfTest.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--memory-clear-test")
        {
            // 개발/회귀 검증용(docs/operations/development_plan.md P25-9 완료 조건, 최종 산출물
            // 아님): 카드리딩 데이터(CardReadData)·PIN 버퍼·POS 전문 본문(PosTelegram)·키다운로드
            // 버퍼 등 실제 파이프라인 지점을 실제 형태로 채운 뒤 정식 클리어 경로를 호출해 확인한다
            // — 심사에서 실증을 요구받으면 이 하네스를 그대로 돌린다. Release 빌드로 실행한 결과만
            // 완료 조건 증적으로 인정한다(SecureClearSelfTest와 동일한 이유). UI는 홈 화면을 그대로
            // 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(MemoryClearTestScenarios.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--crash-report-test")
        {
            // 개발/회귀 검증용(docs/operations/development_plan.md P59-1, 최종 산출물 아님): 비정상 종료 판정(AbnormalExitJudge)과
            // 표시 파일(AbnormalExitMarkerFile)을 가짜 이벤트·임시 폴더로 확인한다. 실제 이벤트 로그·실제 표시 파일은 건드리지 않는다.
            // 창을 띄우지 않고, 끝나면 종료 코드(통과 0 / 실패 1)로 앱을 끝낸다. Release 빌드 결과만 완료 조건 증적으로 인정한다.
            string crashReportMode = args.Length > 1 ? args[1].ToLowerInvariant() : string.Empty;
            if (crashReportMode == "self")
            {
                System.Threading.Tasks.Task.Run(() =>
                {
                    bool ok = AbnormalExitSelfTest.RunAll();
                    _ = Dispatcher.BeginInvoke(new Action(() => Shutdown(ok ? 0 : 1)));
                });
            }
            else
            {
                FileLogger.Info("[crash-report-test] 사용법: --crash-report-test self");
                Shutdown(2);
            }
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--watchdog-test")
        {
            // 개발/회귀 검증용(docs/operations/development_plan.md P60-1, 최종 산출물 아님): 자동 재시작 판정(AutoRestartPolicy)과
            // 재시작 이력(RestartHistory)을 기대값 표(AutoRestartFixtures)로 확인한다. 프로세스·표시 파일은 건드리지 않는다.
            // 창을 띄우지 않고, 끝나면 종료 코드(통과 0 / 실패 1 / 사용법 2)로 앱을 끝낸다. Release 빌드 결과만 완료 조건 증적으로 인정한다.
            // e2e(P60-3): 실제 자식 프로세스 + 실제 WatchdogRunner.Execute로 대기·판정 경로를 돌린다 — 켜기만 가짜 실행기, 표시 파일은 임시 폴더(AutoRestartE2ETest).
            string watchdogTestMode = args.Length > 1 ? args[1].ToLowerInvariant() : string.Empty;
            Func<bool>? watchdogTest = watchdogTestMode switch
            {
                "self" => AutoRestartSelfTest.RunAll,
                "e2e" => AutoRestartE2ETest.RunAll,
                _ => null,
            };
            if (watchdogTest is not null)
            {
                System.Threading.Tasks.Task.Run(() =>
                {
                    bool ok = watchdogTest();
                    _ = Dispatcher.BeginInvoke(new Action(() => Shutdown(ok ? 0 : 1)));
                });
            }
            else
            {
                FileLogger.Info("[watchdog-test] 사용법: --watchdog-test self|e2e");
                Shutdown(2);
            }
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--memscan-test")
        {
            // 개발/회귀 검증용(docs/operations/development_plan.md Phase 51, 최종 산출물 아님): 거래 후 프로세스
            // 메모리 잔존 검사. scanner = 검사기 자가검사(P51-1, 리더기·소켓 불필요). hw = 실리더기·실카드 측정(P51-3) —
            // 홈 화면·결제 서버(8002)·리더기는 정상 기동과 같고, 관측 장치·알림창 데코레이터·처리 위임 감싸기는 OnStartup의
            // 결제 Flow 조립 자리(MemoryResidueHwHarness.Install)에서 이미 끝났다. self = 리더기 없는 자동 검사(P51-4).
            // 관측 장치(MemoryResidueProbe.Observer)는 이 분기(hw는 위 조립 자리)에서만 설정한다 — scanner 모드는 설정하지 않는다.
            // Release 빌드 결과만 완료 조건 증적으로 인정한다. UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);

            string memscanMode = args.Length > 1 ? args[1].ToLowerInvariant() : string.Empty;
            if (memscanMode == "scanner")
                System.Threading.Tasks.Task.Run(MemoryResidueScannerSelfTest.RunAll);
            else if (memscanMode == "hw")
                FileLogger.Info(LogCategory.App,
                    $"{MemoryResidueHwHarness.Tag} 측정 대기 — 결제창(또는 POS)으로 902614·800000을 보낸다. 회차마다 \"검사 완료 — 다음 거래 가능\" 로그를 본 뒤 다음 거래");
            else if (memscanMode == "self")
                // P51-4 — 리더기 없는 자동 검사. 관측 장치·회차 실행기·테스트 포트 소켓 서버를 하네스 안에서 따로 조립한다
                // (운영 Orchestrator/PosServer(8002)는 건드리지 않는다).
                System.Threading.Tasks.Task.Run(MemoryResidueSelfHarness.RunAll);
            else
                FileLogger.Info("[memscan-test] 사용법: --memscan-test scanner|hw|self");
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--pos-client-resilience-test")
        {
            // 개발/회귀 검증용(docs/payment_relay/development_plan.md P29-5 완료 조건, 최종 산출물
            // 아님): PosClient(P29-5)가 902614 타임아웃 여유(구조적 확인)와 서버 무응답 종료 내성(가짜
            // 리스너)을 갖추는지 확인한다. 실제 서버 대상 501008 왕복은 --pos-client-test의
            // 시나리오9가 담당한다. UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(PosClientResilienceSelfTest.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--random-value-generator-test")
        {
            // 개발/회귀 검증용(docs/payment_relay/development_plan.md P29-4 완료 조건, 최종 산출물
            // 아님): PosRandomValueGenerator가 501008/800000/902614 실제 스키마와 합성 홀수 길이 AHN
            // 경계 케이스에서 예외 없이 통과하는지 확인한다. 소켓·리더기 불필요, 순수 로직 테스트라
            // SecureClearSelfTest와 같은 성격. UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(PosRandomValueGeneratorSelfTest.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--realistic-test-value-test")
        {
            // 개발/회귀 검증용(docs/receipt_print/development_plan.md P37-1 완료 조건, 최종 산출물 아님):
            // RealisticTestValueGenerator(결제창·VAN 스텁 테스트값)의 규칙 커버리지·금액 정합·날짜·카드사 쌍과
            // 스텁 → 연쇄 → 902614 → 영수증 조립까지를 고정 시드로 확인한다. 리더기·프린터 불필요(스텁 VAN만
            // 사용, 소켓 미사용). UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(RealisticTestValueGeneratorSelfTest.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--field-chain-converter-test")
        {
            // 개발/회귀 검증용(docs/payment_relay/development_plan.md P30-3 완료 조건, 최종 산출물
            // 아님): TelegramFieldChainConverter의 절삭(반글자 방지)·합산 경계 케이스를 확인한다.
            // 소켓·리더기 불필요, 순수 로직 테스트라 PosRandomValueGeneratorSelfTest와 같은 성격.
            // UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(TelegramFieldChainConverterSelfTest.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--response-code-test")
        {
            // 개발/회귀 검증용(docs/payment_relay/development_plan.md P45-6 완료 조건, 최종 산출물 아님):
            // 응답코드 카탈로그(PosResponseCodeCatalog)·로그 설명 줄(LogCodeCatalog/FileLogSink)·결제창 해설띠
            // (PaymentTelegramTabViewModel)를 확인한다. 소켓·리더기 불필요. UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(ResponseCodeSelfTest.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--response-band-demo")
        {
            // 개발용 시연(docs/payment_relay/development_plan.md P45-4, 최종 산출물 아님): 결제 화면을 전송 함수를
            // 바꿔 끼운 ViewModel로 단독으로 연다 — 탭별로 전송할 때마다 응답코드 시나리오를 순환해 해설띠·배지를
            // 눈으로 확인한다. 실 소켓·리더기·VAN·프린터를 쓰지 않는다.
            var demoWindow = new PaymentScreenWindow(null, ResponseBandDemo.CreateViewModel())
            {
                Title = "결제 — 시연 모드 (응답코드 해설, 실제 전송 아님)",
            };
            MainWindow = demoWindow;
            demoWindow.Show();
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--log-file-reader-test")
        {
            // 개발/회귀 검증용(docs/operations/development_plan.md P27-4 완료 조건, 최종 산출물
            // 아님): LogFileReader(P27-2/P27-3)와 LogLineParser(P27-1)를 합성 로그 파일(2005년대
            // 과거 날짜, 실제 운영 로그와 겹치지 않음) + 오늘자 실제 로그 파일(동시성 검증 #6)로
            // 검증한다. UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            System.Threading.Tasks.Task.Run(LogFileReaderTestScenarios.RunAll);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--payment-screen-test")
        {
            // 개발/회귀 검증용(docs/payment_relay/development_plan.md P29-6 완료 조건, 최종 산출물
            // 아님): 결제 화면(P29-6)을 홈 화면 없이 직접 띄운다. 홈 카드(P29-7)에서 여는 정상 경로는
            // Owner가 있지만, 이 인자는 Owner 없이 단독으로 열어 SetupScreenGate 등록 여부(PRD §12.4,
            // 등록하지 않음)와 무관하게 화면 단독 동작(요청 표 임의값 채움, 전송, 응답 표시)만 확인한다.
            StartupUri = new Uri("Views/PaymentScreenWindow.xaml", UriKind.Relative);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--receipt-print-test")
        {
            // 개발/회귀 검증용(docs/receipt_print/development_plan.md P33-1~P33-4 완료 조건, 최종
            // 산출물 아님): Protocol/Printer/(CP949 폭 계산·줄바꿈·인코더·상태 파서)와 Services/Printer/
            // (시리얼 포트 열기·상태 조회·송신·닫기)를 검증한다. 모드는 두 번째 인자
            // (self/dump/print/status). UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);

            string mode = args.Length > 1 ? args[1].ToLowerInvariant() : string.Empty;
            if (mode == "self")
            {
                System.Threading.Tasks.Task.Run(ReceiptPrintSelfTest.RunAll);
            }
            else if (mode == "dump")
            {
                System.Threading.Tasks.Task.Run(ReceiptPrintDiagnosticHarness.RunDump);
            }
            else if (mode == "print" && args.Length > 3)
            {
                string portArg = args[2];
                string speedArg = args[3];
                System.Threading.Tasks.Task.Run(() => ReceiptPrintDiagnosticHarness.RunPrint(portArg, speedArg));
            }
            else if (mode == "status" && args.Length > 3)
            {
                string portArg = args[2];
                string speedArg = args[3];
                System.Threading.Tasks.Task.Run(() => ReceiptPrintDiagnosticHarness.RunStatus(portArg, speedArg));
            }
            else
            {
                // 인자 누락·잘못된 모드 — 예외 없이 사용법만 로그로 남기고 정상 종료(P33-4 완료 조건).
                FileLogger.Info(
                    "[receipt-print-test] 사용법: --receipt-print-test self | dump | " +
                    "print <포트번호> <속도> | status <포트번호> <속도>");
            }
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--tray-menu-test")
        {
            // 개발/검증용(PRD_WPF.md §3.6, 2026-10-16): 트레이 우클릭 메뉴를 상태별로 커서 위치에 띄운다.
            // `--tray-menu-test idle | payment | reader | shop [screen]` — screen이면 결제 화면 "열림". 메뉴가 닫히면 종료한다.
            var state = (args.Length > 1 ? args[1].ToLowerInvariant() : "idle") switch
            {
                "payment" => ViewModels.TrayMenuState.PaymentInProgress,
                "reader" => ViewModels.TrayMenuState.ReaderSetupOpen,
                "shop" => ViewModels.TrayMenuState.ShopSetupOpen,
                "update" => ViewModels.TrayMenuState.UpdateOpen,
                _ => ViewModels.TrayMenuState.Idle,
            };
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                bool screenOpen = args.Length > 2 && args[2].ToLowerInvariant() == "screen";
                var viewModel = new ViewModels.TrayMenuViewModel(state, screenOpen);
                viewModel.ActionRequested += (_, action) => FileLogger.Info($"[tray-menu-test] 선택: {action}");
                new Views.TrayMenuWindow(viewModel).ShowAtCursor();
            }));
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--alert-gallery")
        {
            // 개발/검증용(docs/alert_dialog/development_plan.md P38-2~P38-4 화면 검증, 최종 산출물 아님):
            // 원본 캡처와 같은 문구, 조합 선택(5종 × 본문 길이 × 버튼 구성), PRD §4.2 실제 문구 14행,
            // 특수 경우(백그라운드 스레드·owner 없음·owner 최소화·닫힌 owner)를 띄우고 반환 결과를 화면에 표시한다.
            StartupUri = new Uri("Views/Dialogs/AlertGalleryWindow.xaml", UriKind.Relative);
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--update-gallery")
        {
            // 개발/검증용(docs/app_update/development_plan.md P48-2·P48-4 실화면 확정, 최종 산출물 아님): 업데이트 창 4상태 + 로딩창
            // 4단계를 가짜 데이터로 한꺼번에 띄운다(서버 호출 없음). `compact`면 화면 높이와 무관하게 컴팩트 리소스(위 isCompact).
            // 배포본은 진단 인자를 버리므로 여기 오지 않는다. 창을 모두 닫으면 끝난다.
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            Dispatcher.BeginInvoke(new Action(Views.Update.UpdateGallery.ShowAll));
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--reader-update-gallery")
        {
            // 개발/검증용(docs/reader_update/development_plan.md 계약 C8·P55-4 실화면 확정, 최종 산출물 아님): 리더기 펌웨어 업데이트 창 상태 7개 + 전체 내역 창 +
            // 진행 카드 4단계 + 결과 알림창 2개를 가짜 서비스로 한꺼번에 띄운다(DLL·리더기·서버 호출 없음). `compact`면 컴팩트 리소스(위 isCompact).
            // 배포본은 진단 인자를 버리므로 여기 오지 않는다. 창을 모두 닫으면 끝난다.
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            Dispatcher.BeginInvoke(new Action(Views.ReaderUpdate.ReaderUpdateGallery.ShowAll));
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--reader-update-ui-test")
        {
            // 개발/회귀 검증용(docs/reader_update/development_plan.md P55-1~P55-3 확인, 최종 산출물 아님): 가짜 리더기 업데이트 서비스의 시나리오별 결과·진행 순서·
            // 취소 게이팅(계약 C3)과 리더기 업데이트 창 ViewModel(입력 검증·업데이트 흐름·결과 문구)을 창 없이 검증한다. 모드는 self. UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            if (args.Length > 1 && args[1].ToLowerInvariant() == "self")
                System.Threading.Tasks.Task.Run(ReaderUpdateUiTestScenarios.RunSelf);
            else
                FileLogger.Info("[reader-update-ui-test] 사용법: --reader-update-ui-test self");
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--reader-firmware-test")
        {
            // 개발/회귀 검증용(docs/reader_update/development_plan.md P56-2 확인, 최종 산출물 아님): 리더기 설정 전문(0D/1D) 조립·파서, F/W 버전 변환,
            // 0x71 버전 추출, 가짜 펌웨어 엔드포인트 시나리오, 실제 엔드포인트의 포트 미개방 경로를 창·리더기 없이 검증한다. 모드는 self.
            // P56-5가 --reader-update-test로 합칠 수 있다(ReaderFirmwareSelfTest.RunAll). UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            if (args.Length > 1 && args[1].ToLowerInvariant() == "self")
                System.Threading.Tasks.Task.Run(ReaderFirmwareSelfTest.RunAll);
            else
                FileLogger.Info("[reader-firmware-test] 사용법: --reader-firmware-test self");
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--reader-update-test")
        {
            // 개발/회귀 검증용(docs/reader_update/development_plan.md 계약 C19·P56-5, 최종 산출물 아님): 리더기 펌웨어 업데이트 실제 서비스를 리더기·DLL 없이 검증한다.
            // self = 전문·가짜 엔드포인트(P56-2) + 판정기·실제 서비스 × 프로세스 안 가짜 RTMS(P56-4) + 화면·종료 막기(C18·C20·C21),
            // mock [포트] = 실제 서비스 × 가짜 엔드포인트 × 실제 가짜 서버(KFTCTaxCAP.RtmsMock — 먼저 실행, 기본 18080). UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
            string readerUpdateTestMode = args.Length > 1 ? args[1].ToLowerInvariant() : string.Empty;
            if (readerUpdateTestMode == "self")
            {
                System.Threading.Tasks.Task.Run(ReaderUpdateTestHarness.RunSelf);
            }
            else if (readerUpdateTestMode == "mock"
                     && (args.Length < 3 || (int.TryParse(args[2], System.Globalization.NumberStyles.None,
                             System.Globalization.CultureInfo.InvariantCulture, out int parsedReaderMockPort) && parsedReaderMockPort is > 0 and <= 65535)))
            {
                int readerMockPort = args.Length >= 3 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 18080;
                System.Threading.Tasks.Task.Run(() => ReaderUpdateTestHarness.RunMock(readerMockPort));
            }
            else
            {
                FileLogger.Info("[reader-update-test] 사용법: --reader-update-test self | --reader-update-test mock [포트(1~65535, 기본 18080)]");
            }
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--alert-dialog-test")
        {
            // 개발/회귀 검증용(docs/alert_dialog/development_plan.md P38-1/P38-4 완료 조건, 최종 산출물
            // 아님): AlertTextSplitter/AlertBehavior/AlertDialogViewModel을 창을 띄우지 않고 순수 로직으로
            // 검증한다. 모드는 두 번째 인자(self). UI는 홈 화면을 그대로 띄운다.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);

            string alertTestMode = args.Length > 1 ? args[1].ToLowerInvariant() : string.Empty;
            if (alertTestMode == "self")
            {
                // Phase 39 P39-4(docs/alert_dialog/development_plan.md) — 종류·문구 대조 + 제목·본문 줄
                // 폭 자동 검증을 같은 인자에서 함께 돌린다. 두 SelfTest 모두 Task.Run의 백그라운드
                // 스레드에서 호출되지만, AlertFixedPhraseSelfTest 내부에서 FormattedText 측정·리소스
                // 조회가 필요한 부분만 Dispatcher.Invoke로 UI 스레드로 옮긴다(개발계획 "실수가 나기
                // 쉬운 곳" ⑤).
                System.Threading.Tasks.Task.Run(() =>
                {
                    bool phase38Ok = AlertDialogSelfTest.RunAll();
                    bool phase39Ok = AlertFixedPhraseSelfTest.RunAll();
                    FileLogger.Info(
                        "[alert-dialog-test self] [전체] 완료 — " +
                        $"Phase38={(phase38Ok ? "통과" : "실패")}, Phase39={(phase39Ok ? "통과" : "실패")}, " +
                        $"종합={(phase38Ok && phase39Ok ? "통과" : "실패")}");
                });
            }
            else
            {
                // 인자 누락·잘못된 모드 — 예외 없이 사용법만 로그로 남기고 정상 종료.
                FileLogger.Info("[alert-dialog-test] 사용법: --alert-dialog-test self");
            }
        }
        else if (args.Length > 0 && args[0].ToLowerInvariant() == "--notice-demo")
        {
            // 개발용 결제 알림창 실시간 애니메이션 데모(수동 실행 전용). 예전엔 인자 없는 기본
            // 실행이 곧장 이 데모로 갔는데(Opus 검증 리뷰 2026-08-24, H-2), 그러면 배포 빌드에서
            // exe를 그냥 실행했을 때도 알림창 데모가 뜬다 — 원본 앱은 트레이 상주로 홈 화면 기동이
            // 정상 동작이므로 어긋난다. 데모는 이 명시적 인자로만 접근하게 분리했다.
            StartupUri = new Uri("Views/PaymentNoticeWindow.xaml", UriKind.Relative);
        }
        else if (startInTray)
        {
            // PC 시작 자동 실행(PRD_WPF.md 3.2, 2026-10-16): 홈 화면을 만들되 띄우지 않고 트레이 아이콘만 둔다.
            // StartupUri로 만든 창은 Application이 곧바로 Show()하므로 직접 만든다.
            var home = new HomeWindow();
            MainWindow = home;
            home.StartHiddenInTray();
            FileLogger.Info(LogCategory.App, "자동 실행(--tray) — 트레이로 시작");
            // Phase 49(P49-2, 계약 C11·C13): 트레이 아이콘은 HomeWindow 생성자에서 이미 표시됐다 — 화면 준비 신호·결과 알림.
            AfterTargetHomeReady(home, inTray: true);
        }
        else if (args.Length == 0)
        {
            // 기본 실행: 홈 화면(원본 앱 정상 동작과 일치 — 1차 범위 완료 문서 참고). Phase 49부터 StartupUri 대신 직접 만든다 —
            // ① 자동 업데이트 확인 뒤(OnStartup이 돌아간 뒤)에는 StartupUri가 쓰이지 않고, ② 업데이트 직후 기동의 홈 활성화·화면 준비 신호·결과 알림이
            // 홈 창 ContentRendered에 걸려야 하기 때문(P49-1·P49-2). 확인 로딩창이 먼저 떠 MainWindow를 차지했을 수 있으므로 MainWindow를 명시한다
            // (창 표시 신호 ShowFromExternalRequest가 이 값을 본다).
            var home = new HomeWindow();
            MainWindow = home;
            PrepareTargetHomeRendered(home);
            home.Show();
        }
        else
        {
            // 모르는 진단 인자(개발 빌드) — 예전처럼 홈 화면.
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
        }

#if !KFTC_DISTRIBUTION
        // Phase 60 P60-3(확정 #7): 결제 서버 시작(위 PosServer.Start)·창 분기가 끝난 뒤 예약 — 홈 창이면 그려진 뒤, 트레이면 지금부터 3초.
        ScheduleDevCrashTest(args);
#endif
    }

#if !KFTC_DISTRIBUTION
    /// <summary>
    /// Phase 60 P60-3(확정 #7) — <see cref="DevCrashTestEnvName"/>을 읽는다(정식 인스턴스 = <see cref="_abnormalExitMarker"/>가 생긴 경우만). 읽었으면 <c>INFO</c> 한 줄.
    /// 종류가 틀리면 <c>INFO</c>만 남기고 죽지 않는다. 변수는 지우지 않는다(필드 주석 참고).
    /// </summary>
    private void ReadDevCrashTestFromEnvironment()
    {
        try
        {
            if (_abnormalExitMarker is null)
                return;

            string? raw = Environment.GetEnvironmentVariable(DevCrashTestEnvName);
            if (raw is null)
                return;

            string kind = raw.Trim().ToLowerInvariant();
            if (CrashTest.IsKnownKind(kind))
            {
                _devCrashKind = kind;
                FileLogger.Info(LogCategory.App, $"[개발용 {DevCrashTestEnvName}] {kind} — 기동을 마친 3초 뒤 종료(정식 인스턴스, 환경 변수는 지우지 않음)");
            }
            else
            {
                FileLogger.Info(LogCategory.App,
                    $"[개발용 {DevCrashTestEnvName}] 모르는 종류 \"{raw}\" — 죽지 않음 (받는 값: {string.Join("|", CrashTest.Kinds)})");
            }
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.App, $"[개발용 {DevCrashTestEnvName}] 읽기 실패(무시) — {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Phase 60 P60-3(확정 #7) — <see cref="ContinueStartup"/> 끝에서 한 번. 보이는 창(홈)이면 첫 렌더(<see cref="Window.ContentRendered"/>) 뒤, 트레이·창 없음이면 지금부터
    /// UI 스레드 <see cref="DispatcherTimer"/>로 3초 기다려 <see cref="CrashTest.Crash"/>. <c>--crash-test</c> 인스턴스는 그쪽이 이미 죽으므로 건너뛴다.
    /// </summary>
    private void ScheduleDevCrashTest(string[] args)
    {
        string? kind = _devCrashKind;
        if (kind is null)
            return;

        if (args.Length > 0 && string.Equals(args[0], CrashTestArg, StringComparison.OrdinalIgnoreCase))
        {
            FileLogger.Info(LogCategory.App, $"[개발용 {DevCrashTestEnvName}] {CrashTestArg} 기동이라 환경 변수 쪽 종료는 건너뜀");
            return;
        }

        void StartTimer(string when)
        {
            FileLogger.Info(LogCategory.App, $"[개발용 {DevCrashTestEnvName}] {kind} 3초 뒤 종료 시험({when})");
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                CrashTest.Crash(kind);
            };
            timer.Start();
        }

        if (MainWindow is Window window && window.IsVisible)
        {
            EventHandler? rendered = null;
            rendered = (_, _) =>
            {
                window.ContentRendered -= rendered;
                StartTimer("홈 창을 그린 뒤");
            };
            window.ContentRendered += rendered;
        }
        else
        {
            StartTimer("트레이 기동 — 결제 서버 시작 뒤");
        }
    }
#endif

    /// <summary>
    /// 대상 기동 홈 창(화면으로 뜨는 경우) — 첫 렌더(<see cref="Window.ContentRendered"/>) 뒤에 업데이트 직후 홈 활성화 → 화면 준비 신호 → 결과 알림
    /// (Phase 49 P49-2, 계약 C11·C13). <see cref="Window.Show"/> 전에 불러야 한다.
    /// </summary>
    private void PrepareTargetHomeRendered(HomeWindow home)
    {
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            home.ContentRendered -= handler;
            AfterTargetHomeReady(home, inTray: false);
        };
        home.ContentRendered += handler;
    }

    /// <summary>
    /// 대상 기동의 화면이 준비된 뒤(홈 창이 그려진 뒤 / 트레이 아이콘 준비 뒤) 한 번 — Phase 49 P49-2.
    /// ① 업데이트 직후 기동(<see cref="_startupInstallResult"/> 있음)이고 홈 화면이면 홈 창을 맨 앞으로(D23, 계약 C13) ② 로딩창 exe가 환경 변수로 넘긴
    /// 이벤트 Set(계약 C13) ③ 결과 알림(계약 C11 — 홈·트레이 같은 창). 어느 단계가 실패해도 다음 단계는 한다.
    /// </summary>
    private void AfterTargetHomeReady(HomeWindow home, bool inTray)
    {
        if (!inTray && _startupInstallResult is not null)
        {
            try
            {
                ActivateHomeAfterUpdate(home);
            }
            catch (Exception ex)
            {
                FileLogger.Warn(LogCategory.Update, $"[업데이트 뒤 홈 활성화] 실패(무시): {ex.GetType().Name}: {ex.Message}");
            }
        }

        // 이름은 기동 직후 읽어 둔 값(_appReadyEventName — 환경 변수는 그때 이미 지웠다). 한 번만 Set한다.
        string? readyEvent = _appReadyEventName;
        _appReadyEventName = null;
        if (readyEvent is not null)
            Services.Update.AppReadySignal.Signal(readyEvent, inTray ? "트레이 아이콘 준비 뒤" : "홈 창을 그린 뒤");

        ShowUpdateResultNoticeIfAny(home, inTray);
    }

    /// <summary>
    /// 업데이트 직후 홈 창을 맨 앞으로(D23 — 로딩창 exe의 <c>AllowSetForegroundWindow</c>와 함께). <see cref="Window.Activate"/> 뒤에도 전경이 아니면
    /// (포그라운드 잠금) 잠깐 <c>Topmost</c>를 켰다 꺼 Z 순서만이라도 맨 위로 올린다.
    /// </summary>
    private static void ActivateHomeAfterUpdate(HomeWindow home)
    {
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(home).Handle;
        bool activateResult = home.Activate();
        bool foreground = GetForegroundWindow() == hwnd;
        bool topmostToggled = false;
        if (!foreground)
        {
            home.Topmost = true;
            home.Topmost = false;
            topmostToggled = true;
        }
        FileLogger.Info(LogCategory.Update,
            $"[업데이트 뒤 홈 활성화] Activate={activateResult}, 전경={foreground}{(topmostToggled ? ", Topmost 잠깐 켰다 끔" : string.Empty)}" +
            $" → 지금 전경={GetForegroundWindow() == hwnd}");
    }

    /// <summary>
    /// 결과 알림(계약 C11) — 기동 때 읽어 둔 <c>INSTALL_RESULT</c>로 판정. 없음·형식 오류면 아무것도 안 한다.
    /// 모양은 계약 C24 — 수동 업데이트(<c>PENDING_TRIGGER=manual</c>)이고 홈 창이면 홈 창 위 알림창(확인 버튼), 그 밖은 오른쪽 아래 카드.
    /// </summary>
    private void ShowUpdateResultNoticeIfAny(HomeWindow home, bool inTray)
    {
        if (_startupInstallResult is null)
            return;
        try
        {
            string? runningCode = Protocol.Rtms.RtmsVersion.TryFromAppVersion(AppVersionInfo.AppVersion, out Protocol.Rtms.RtmsVersion running)
                ? running.ToCode()
                : null;
            Services.Update.UpdateResultNoticeDecision decision = Services.Update.UpdateResultNotice.Evaluate(_startupInstallResult, runningCode);
            if (decision.Kind == Services.Update.UpdateResultNoticeKind.None || decision.RunningVersion is null)
            {
                FileLogger.Info(LogCategory.Update, $"[업데이트 결과 알림] 표시 안 함 — {decision.Reason}");
                return;
            }

            bool success = decision.Kind == Services.Update.UpdateResultNoticeKind.Success;
            Services.Update.UpdateResultNoticePresentation presentation =
                Services.Update.UpdateResultNotice.ChoosePresentation(_startupUpdateTrigger, inTray);
            if (presentation == Services.Update.UpdateResultNoticePresentation.Alert)
            {
                ShowUpdateResultAlert(home, success, decision);
                return;
            }

            ViewModels.Update.UpdateResultNoticeViewModel viewModel = success
                ? ViewModels.Update.UpdateResultNoticeViewModel.ForSuccess(decision.RunningVersion.Value)
                : ViewModels.Update.UpdateResultNoticeViewModel.ForFailure(decision.RunningVersion.Value);
            new Views.Update.UpdateResultNoticeWindow(viewModel).Show();
            FileLogger.Info(LogCategory.Update,
                $"[업데이트 결과 알림] 표시(카드, 시작 경로 {_startupUpdateTrigger}) — {(success ? "성공" : "실패")} " +
                $"\"{viewModel.Title} / {viewModel.Body}\" ({decision.Reason})");
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.Update, $"[업데이트 결과 알림] 표시 실패(무시): {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// 수동 업데이트 뒤 결과 알림창(계약 C24) — 카드와 같은 제목·본문(<see cref="ViewModels.Update.UpdateMessages.ResultSuccessAlert"/>·
    /// <see cref="ViewModels.Update.UpdateMessages.ResultFailureAlert"/>), 성공 Success / 실패 Error, 확인 버튼, owner = 홈 창.
    /// 모달이라 첫 렌더 처리기(<see cref="Window.ContentRendered"/>)를 막지 않게, 그리고 홈 활성화(D23)가 끝난 뒤 뜨게 다음 유휴 시점으로 미룬다.
    /// </summary>
    private static void ShowUpdateResultAlert(HomeWindow home, bool success, Services.Update.UpdateResultNoticeDecision decision)
    {
        Protocol.Rtms.RtmsVersion running = decision.RunningVersion!.Value;
        string text = success
            ? ViewModels.Update.UpdateMessages.ResultSuccessAlert(running)
            : ViewModels.Update.UpdateMessages.ResultFailureAlert(running);
        ViewModels.Alerts.AlertKind kind = success ? ViewModels.Alerts.AlertKind.Success : ViewModels.Alerts.AlertKind.Error;
        _ = home.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            try
            {
                FileLogger.Info(LogCategory.Update,
                    $"[업데이트 결과 알림] 표시(알림창, 시작 경로 Manual) — {(success ? "성공" : "실패")} \"{text.Replace("\n", " / ")}\" ({decision.Reason})");
                Views.Dialogs.AlertDialog.Show(home, text, "KFTCTaxCAP", kind);
                FileLogger.Info(LogCategory.Update, "[업데이트 결과 알림] 알림창 닫힘(확인)");
            }
            catch (Exception ex)
            {
                FileLogger.Warn(LogCategory.Update, $"[업데이트 결과 알림] 알림창 표시 실패(무시): {ex.GetType().Name}: {ex.Message}");
            }
        }));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>
    /// 자동 업데이트 기동 확인 시작(Phase 49 P49-1, 계약 C9·C10). UI 스레드를 막지 않고 비동기로 돌리며, 확인하는 동안
    /// <see cref="ShutdownMode.OnExplicitShutdown"/>으로 둔다(창이 하나도 없거나 확인 로딩창만 닫혀도 앱이 끝나지 않게). 1초가 지나면 확인 로딩창
    /// (<see cref="Views.Update.UpdateProgressWindow"/>, 목표 없음 = "버전 확인" 단계)을 띄운다(D21 — 트레이 기동도 같음).
    /// </summary>
    /// <returns>확인을 시작했으면 true(2단계는 <see cref="FinishAutoUpdateCheck"/>가 잇는다). 시작하지 못했으면 false — 호출자가 곧바로 2단계로 간다.</returns>
    private bool BeginAutoUpdateCheck(Services.Update.AutoUpdateCheckInput input, string[] args, bool startInTray, bool isUpdateApply)
    {
        ShutdownMode modeBeforeCheck = ShutdownMode;
        try
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // 확인 로딩창 ViewModel은 UI 스레드에서 미리 만든다(엔진 진행률을 이 문맥으로 넘긴다). 앱 버전을 4자리로 못 바꾸면 엔진도 못 만드므로
            // 확인 자체가 실패 결과로 끝난다(로딩창 없음).
            if (Protocol.Rtms.RtmsVersion.TryFromAppVersion(AppVersionInfo.AppVersion, out Protocol.Rtms.RtmsVersion current))
                _autoCheckProgress = new ViewModels.Update.UpdateProgressViewModel(current, null, new System.Windows.Threading.DispatcherSynchronizationContext(Dispatcher));

            var check = Services.Update.AutoUpdateCheck.CreateDefault();
            check.ShowLoadingRequested += (_, _) => Dispatcher.BeginInvoke(new Action(ShowAutoCheckLoadingWindow));
            check.CloseLoadingRequested += (_, _) => Dispatcher.BeginInvoke(new Action(CloseAutoCheckLoadingWindow));

            _autoCheckCts = new CancellationTokenSource();
            System.Threading.Tasks.Task<Services.Update.AutoUpdateCheckResult> task =
                check.RunAsync(input, _autoCheckProgress?.ProgressSink, _autoCheckCts.Token);
            task.ContinueWith(
                t => Dispatcher.BeginInvoke(new Action(() => FinishAutoUpdateCheck(t, modeBeforeCheck, args, startInTray, isUpdateApply))),
                CancellationToken.None, System.Threading.Tasks.TaskContinuationOptions.None, System.Threading.Tasks.TaskScheduler.Default);
            return true;
        }
        catch (Exception ex)
        {
            FileLogger.Error(LogCategory.Update, $"[자동 업데이트] 확인을 시작하지 못함 — 현재 버전으로 정상 기동: {ex.GetType().Name}: {ex.Message}");
            _autoCheckProgress = null;
            ShutdownMode = modeBeforeCheck;
            return false;
        }
    }

    /// <summary>
    /// 자동 업데이트 확인 끝(UI 스레드). 핸드오프면 결제 서버를 연 적 없는 채로 앱을 끝낸다(<c>OnExit</c> 정리 경로). 그 밖의 결과·예외는 전부
    /// 확인 로딩창을 닫고 <see cref="ShutdownMode"/>를 되돌린 뒤 2단계로 간다 — 알림창 없음, 로그만(PRD §6.3·§7).
    /// </summary>
    private void FinishAutoUpdateCheck(
        System.Threading.Tasks.Task<Services.Update.AutoUpdateCheckResult> task, ShutdownMode modeBeforeCheck,
        string[] args, bool startInTray, bool isUpdateApply)
    {
        _autoCheckFinished = true;
        bool handedOff = false;
        try
        {
            if (task.Status == System.Threading.Tasks.TaskStatus.RanToCompletion)
            {
                handedOff = task.Result.IsHandedOff;
            }
            else
            {
                // RunAsync는 던지지 않게 만들었지만, 만일을 위해 — 무엇이든 정상 기동으로 잇는다.
                FileLogger.Error(LogCategory.Update,
                    $"[자동 업데이트] 확인 작업이 {task.Status}로 끝남 — 현재 버전으로 정상 기동: {task.Exception?.GetBaseException().Message ?? "-"}");
            }

            if (handedOff)
            {
                // 엔진은 앱을 끄지 않는다(계약 C5) — 결제 서버·④ 보고기를 시작하지 않은 채 끝낸다. 확인 로딩창은 Shutdown이 닫는다.
                FileLogger.Info(LogCategory.Update, "[자동 업데이트] 로딩창 exe로 넘김 — 결제 서버를 열지 않고 앱 종료");
                Shutdown();
                return;
            }
        }
        catch (Exception ex)
        {
            FileLogger.Error(LogCategory.Update, $"[자동 업데이트] 결과 처리 중 예외 — 현재 버전으로 정상 기동: {ex.GetType().Name}: {ex.Message}");
            handedOff = false;
        }
        finally
        {
            if (!handedOff)
            {
                CloseAutoCheckLoadingWindow();
                ShutdownMode = modeBeforeCheck;
            }
        }

        ContinueStartup(args, startInTray, isUpdateApply);
    }

    /// <summary>확인 로딩창 표시(서비스의 표시 요청 — UI 스레드). 확인이 이미 끝났거나 이미 떠 있으면 아무것도 안 한다.</summary>
    private void ShowAutoCheckLoadingWindow()
    {
        if (_autoCheckFinished || _autoCheckWindow is not null || _autoCheckProgress is null)
            return;
        try
        {
            _autoCheckWindow = new Views.Update.UpdateProgressWindow(_autoCheckProgress);
            _autoCheckWindow.Show();
            FileLogger.Info(LogCategory.Update, $"[자동 업데이트] 확인 로딩창 표시 — {_autoCheckProgress.Title}");
        }
        catch (Exception ex)
        {
            // 창을 못 띄워도 확인·기동은 계속한다.
            FileLogger.Warn(LogCategory.Update, $"[자동 업데이트] 확인 로딩창 표시 실패(무시): {ex.GetType().Name}: {ex.Message}");
            _autoCheckWindow = null;
        }
    }

    /// <summary>확인 로딩창 닫기(UI 스레드). 없으면 아무것도 안 한다. 두 번 불려도 된다.</summary>
    private void CloseAutoCheckLoadingWindow()
    {
        Views.Update.UpdateProgressWindow? window = _autoCheckWindow;
        _autoCheckWindow = null;
        if (window is null)
            return;
        try
        {
            window.CloseFromCode();
            FileLogger.Info(LogCategory.Update, "[자동 업데이트] 확인 로딩창 닫음");
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.Update, $"[자동 업데이트] 확인 로딩창 닫기 실패(무시): {ex.GetType().Name}: {ex.Message}");
        }
        if (ReferenceEquals(MainWindow, window))
            MainWindow = null;
    }

    /// <summary>
    /// <c>--crash-test &lt;종류&gt;</c>(Phase 59 P59-3) — 일반 기동처럼 홈 화면을 띄우고(결제 서버는 <see cref="ContinueStartup"/>이 이미 열었다),
    /// 홈 창이 처음 그려진 뒤 UI 스레드 <see cref="DispatcherTimer"/>로 3초를 기다려 <see cref="CrashTest.Crash"/>를 부른다.
    /// <c>ui</c>는 그 UI 스레드에서, <c>thread</c>·<c>native-thread</c>는 각 방식이 띄운 스레드에서 죽는다. 종류가 틀리면 사용법 로그 후 죽지 않고 일반 기동.
    /// </summary>
    private void StartCrashTest(string[] args)
    {
        var home = new HomeWindow();
        MainWindow = home;

        string kind = args.Length == 2 ? args[1].ToLowerInvariant() : string.Empty;
        if (!CrashTest.IsKnownKind(kind))
        {
            FileLogger.Info(LogCategory.App, $"[{CrashTestArg}] 사용법: {CrashTestArg} {string.Join("|", CrashTest.Kinds)} (받은 인자: {string.Join(" ", args)}) — 죽지 않고 일반 기동");
            home.Show();
            return;
        }

        EventHandler? rendered = null;
        rendered = (_, _) =>
        {
            home.ContentRendered -= rendered;
            FileLogger.Info(LogCategory.App, $"[crash-test] {kind} 3초 뒤 종료 시험");
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                CrashTest.Crash(kind);
            };
            timer.Start();
        };
        home.ContentRendered += rendered;
        home.Show();
    }

    /// <summary>
    /// <c>--update-apply latest|x.y.z [tray]</c>(P47-2, D8) — 일반 기동처럼 홈 화면(<c>tray</c>면 트레이)을 띄운 뒤 백그라운드에서
    /// <see cref="Services.Update.UpdateEngine.RunAsync"/>를 돌린다. <c>HandedOff</c>면 UI 스레드에서 <see cref="Application.Shutdown()"/>,
    /// 실패면 ERROR 로그만 남기고 앱은 계속 동작한다(D5). 인자가 틀리면 사용법 로그 후 엔진 없이 일반 기동.
    /// </summary>
    private void StartUpdateApply(string[] args)
    {
        string targetArg = args.Length > 1 ? args[1] : string.Empty;
        bool trayArg = args.Length > 2 && string.Equals(args[2], "tray", StringComparison.OrdinalIgnoreCase);
        bool argsOk = args.Length <= 3 && (args.Length <= 2 || trayArg);

        Services.Update.UpdateTarget? target = null;
        if (argsOk && string.Equals(targetArg, "latest", StringComparison.OrdinalIgnoreCase))
            target = Services.Update.UpdateTarget.Latest;
        else if (argsOk && Protocol.Rtms.RtmsVersion.TryParseDisplay(targetArg, out Protocol.Rtms.RtmsVersion version))
            target = Services.Update.UpdateTarget.Specific(version.ToCode());

        // 화면: 일반 기동과 같게(tray면 트레이로).
        if (trayArg)
        {
            var home = new HomeWindow();
            MainWindow = home;
            home.StartHiddenInTray();
        }
        else
        {
            StartupUri = new Uri("Views/HomeWindow.xaml", UriKind.Relative);
        }

        if (target is null)
        {
            FileLogger.Info(LogCategory.Update, $"[{UpdateApplyArg}] 사용법: {UpdateApplyArg} latest|x.y.z [tray] (받은 인자: {string.Join(" ", args)}) — 엔진 없이 일반 기동");
            return;
        }

        Services.Update.UpdateEngine engine;
        try
        {
            engine = Services.Update.UpdateEngine.CreateDefault();
        }
        catch (InvalidOperationException ex)
        {
            FileLogger.Error(LogCategory.Update, $"[{UpdateApplyArg}] 엔진을 만들 수 없음: {ex.Message}");
            return;
        }

        FileLogger.Info(LogCategory.Update, $"[{UpdateApplyArg}] 엔진 실행 — 목표 {target}, 재실행 {(trayArg ? "tray" : "normal")}");
        _updateApplyCts = new CancellationTokenSource();
        CancellationToken token = _updateApplyCts.Token;
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                Services.Update.UpdateRunResult result = await engine.RunAsync(target, trayArg, null, token).ConfigureAwait(false);
                if (result.IsHandedOff)
                {
                    FileLogger.Info(LogCategory.Update, $"[{UpdateApplyArg}] 로딩창 exe로 넘김 — 앱 종료");
                    // 엔진은 WPF를 모른다 — 종료는 UI 스레드에서(OnExit 정리 경로를 그대로 탄다).
                    _ = Dispatcher.BeginInvoke(new Action(() => Shutdown()));
                }
                else
                {
                    FileLogger.Error(LogCategory.Update, $"[{UpdateApplyArg}] 업데이트 안 함 — {result}. 현재 버전으로 계속 동작");
                }
            }
            catch (OperationCanceledException)
            {
                FileLogger.Info(LogCategory.Update, $"[{UpdateApplyArg}] 앱 종료로 취소됨");
            }
            catch (Exception ex)
            {
                FileLogger.Error(LogCategory.Update, $"[{UpdateApplyArg}] 예외 — 현재 버전으로 계속 동작: {ex}");
            }
        });
    }

    /// <summary>
    /// 전역 예외 기록(2026-10-15). UI 스레드·그 밖의 스레드·관찰되지 않은 Task 예외를 각각 ERROR/WARN으로 남긴다.
    /// <c>e.Handled</c>나 <c>SetObserved</c>를 건드리지 않으므로 앱이 계속 도는지 죽는지는 예전과 같다.
    /// FileLogSink는 동기 기록이라 프로세스가 곧 끝나도 이 줄은 파일에 남는다.
    /// </summary>
    private void RegisterUnhandledExceptionLogging()
    {
        DispatcherUnhandledException += (_, e) =>
            FileLogger.Error(LogCategory.App, $"[처리되지 않은 예외] UI 스레드 — {e.Exception}");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            FileLogger.Error(LogCategory.App,
                $"[처리되지 않은 예외] {(e.IsTerminating ? "프로세스 종료" : "계속 실행")} — {e.ExceptionObject}");

        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
            FileLogger.Warn(LogCategory.App, $"[관찰되지 않은 Task 예외] {e.Exception}");
    }

    /// <summary>
    /// Phase 59 P59-2(docs/operations/PRD.md §7.4) — 정식 인스턴스(<see cref="_singleInstanceMutex"/>가 있음)일 때만 표시 파일을 다룬다.
    /// ① 이전 표시 파일 읽기(메모리에 보관) → ② 이번 실행 표시 파일 쓰기 → ③ 이전 것이 있었으면 <c>Task.Run</c>으로 판정·로그.
    /// 기동 경로에서 하는 일은 파일 읽기·쓰기 각 1회뿐이다. 어떤 실패도 기동을 막지 않는다(파일 작업은 자체적으로 WARN만 남긴다).
    /// </summary>
    private void StartAbnormalExitMonitoring()
    {
        if (_singleInstanceMutex is null)
            return;

        try
        {
            var marker = new AbnormalExitMarkerFile();
            AbnormalExitMarker? previous = marker.ReadPrevious();

            DateTime startLocal;
            int pid;
            using (System.Diagnostics.Process self = System.Diagnostics.Process.GetCurrentProcess())
            {
                pid = self.Id;
                startLocal = self.StartTime;
            }

            bool markerWritten = marker.WriteCurrent(pid, startLocal, AppVersionInfo.InformationalVersion);
            _abnormalExitMarker = marker;

            // Phase 60(PRD §8.2, 착수 전 확정 #2·#3): 표시 파일을 쓴 정식 인스턴스만 감시 프로세스를 띄운다(CreateProcess, 핸들 상속 없음).
            // 표시 파일을 못 썼으면 감시가 판정할 근거가 없어 띄우지 않는다. 실패해도 앱은 그대로 동작한다(WARN은 런처가 남긴다).
            if (markerWritten)
                WatchdogLauncher.StartWatchdog(pid, _restartHistory);

            if (previous is not null)
                System.Threading.Tasks.Task.Run(() => AbnormalExitReporter.JudgeAndReport(previous));
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.App, $"[비정상 종료 감지] 표시 파일 처리 실패(무시) — {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Windows 로그오프·종료(PRD §7.4.1) — 표시 파일 상태를 <c>session-ending</c>으로 바꾸고 사유를 남긴다. OS가 <see cref="OnExit"/> 전에
    /// 프로세스를 끝내도 다음 기동 때 "Windows 종료·로그오프 중 종료"로 구분된다. <see cref="OnExit"/>까지 오면 표시 파일이 지워져 정상 종료로 본다.
    /// 종료를 취소하지 않는다.
    /// </summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (_isWatchdog)
        {
            base.OnSessionEnding(e);
            return;
        }

        // Phase 56(docs/reader_update/development_plan.md 계약 C20 ③) — Windows 종료·로그오프는 막지 못한다. 펌웨어 전송 중이면 로그 한 줄만 남긴다.
        try
        {
            if (ReaderConnections?.IsAnyFirmwareUpdateRunning == true)
                FileLogger.Warn(LogCategory.Reader,
                    $"[펌웨어 전송 중] Windows {(e.ReasonSessionEnding == ReasonSessionEnding.Logoff ? "로그오프" : "종료")} — 전송 중({ReaderConnections.FirmwareUpdateRunningLabels})에 앱이 끝남(막지 못함). 리더기 전원을 껐다 켠 뒤 다시 업데이트해야 할 수 있음");
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.App, $"[펌웨어 전송 중] 세션 종료 로그 실패(무시) — {ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            if (_abnormalExitMarker is not null)
            {
                string reason = e.ReasonSessionEnding == ReasonSessionEnding.Logoff ? "로그오프" : "종료";
                _abnormalExitMarker.MarkSessionEnding();
                FileLogger.Info(LogCategory.App, $"Windows {reason}로 앱 종료(세션 종료 — 표시 파일 상태 session-ending)");
            }
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.App, $"[비정상 종료 감지] 세션 종료 처리 실패(무시) — {ex.GetType().Name}: {ex.Message}");
        }

        base.OnSessionEnding(e);
    }

    /// <summary>Phase 12(P12-1)/Phase 14(P14-2/P14-3) — 앱 종료 시 리소스를 정리한다(PRD §9).</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        // Phase 60: 감시 모드는 아무것도 정리할 것이 없고 로그도 쓰지 않는다(실수 ④).
        if (_isWatchdog)
        {
            base.OnExit(e);
            return;
        }

        // P22-6(PRD.md §1.5 경계 표 "앱 수명" — 종료).
        FileLogger.Info(LogCategory.App, "애플리케이션 종료 시작");
        _showWindowWait?.Unregister(null);
        _showWindowEvent?.Dispose();
        // P47-3: ④ 재전송 대기·--update-apply 엔진을 멈춘다(기다리지 않음 — 백그라운드라 프로세스 종료를 막지 않는다).
        _confirmReporter?.Stop();
        // 8차 Phase 56(계약 C22): 리더기 펌웨어 ④ 보관소 — 아직 못 보낸 ④는 디스크에 남기지 않고 버린다(멈춤 로그에 남음).
        Services.Reader.ReaderFirmwareConfirmHolder.Shared.StopAll("KFTCTaxCAP 종료(재시작하면 다시 보내지 않음)");
        _updateApplyCts?.Cancel();
        _autoCheckCts?.Cancel();
        PosServer?.Stop();
        PaymentQueue?.Stop(TimeSpan.FromSeconds(5));
        ReaderConnections?.CloseAll();
        FileLogger.Info(LogCategory.App, "애플리케이션 종료 완료");

        // Phase 59(PRD §7.4.1): 정상 종료 — 표시 파일을 지운다(정식 인스턴스만). Mutex 해제보다 먼저 한다 — 해제 뒤에 지우면 그 사이 뜬 새
        // 인스턴스가 이 파일을 "이전 실행 비정상 종료"로 읽거나, 새 인스턴스가 막 쓴 파일을 이쪽이 지울 수 있다.
        _abnormalExitMarker?.Clear();
        _abnormalExitMarker = null;

        // 단일 인스턴스 가드 해제(P22-0 보강, 2026-09-01): 이 프로세스가 실제로 Mutex 소유권을
        // 획득했던 경우(=정상 실행된 인스턴스)에만 해제한다. 중복 인스턴스로 판정돼 Shutdown()된
        // 경로는 Mutex를 획득한 적이 없으므로(TryAcquireSingleInstance에서 실패 시 즉시 Dispose하고
        // null로 둔다) 여기서 할 일이 없다.
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // 이미 소유하지 않은 Mutex에 ReleaseMutex를 호출한 경우(방어적 처리) — 무시한다.
        }
        finally
        {
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }

    /// <summary>
    /// 단일 인스턴스 가드(P22-0 보강, 2026-09-01)를 시도한다. <c>Global\</c> 네임스페이스로 먼저
    /// 시도해 터미널 서비스/세션 분리 환경에서도 전역으로 단일 인스턴스를 보장한다. 이 앱은 항상
    /// 관리자 권한으로 기동하므로(app.manifest <c>requireAdministrator</c>) 모든 인스턴스가 같은
    /// 무결성 수준에서 Mutex를 만들고 열게 되어 <see cref="UnauthorizedAccessException"/>이 실제로
    /// 발생할 가능성은 낮지만, 방어적으로 <c>Local\</c> 네임스페이스로 한 번 더 시도한다(그래도
    /// 실패하면 가드를 포기하고 기동을 계속한다 — 가드 실패가 결제 기능 자체를 막아서는 안 된다).
    /// </summary>
    /// <returns>이 프로세스가 유일한 인스턴스로 인정되어 계속 기동해야 하면 true.</returns>
    private bool TryAcquireSingleInstance()
    {
        const string GlobalMutexName = @"Global\KFTCTaxCAP_SingleInstance";
        const string LocalMutexName = @"Local\KFTCTaxCAP_SingleInstance";

        Mutex mutex;
        bool createdNew;
        try
        {
            mutex = new Mutex(initiallyOwned: true, name: GlobalMutexName, createdNew: out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            // Global\ Mutex가 다른 무결성 수준(예: 비관리자 프로세스)에서 먼저 만들어져 있으면 DACL
            // 차이로 접근이 거부될 수 있다 — Local\로 우회한다.
            try
            {
                mutex = new Mutex(initiallyOwned: true, name: LocalMutexName, createdNew: out createdNew);
            }
            catch (UnauthorizedAccessException)
            {
                // 그래도 실패하면 가드를 포기한다(기동은 계속 진행) — 단일 인스턴스 보장보다 앱이
                // 아예 기동하지 못하는 쪽이 더 나쁘다.
                return true;
            }
        }

        if (!createdNew)
        {
            mutex.Dispose();
            return false;
        }

        _singleInstanceMutex = mutex;
        return true;
    }

    /// <summary>
    /// 실행 중인 인스턴스로서 "홈 화면을 띄워라" 신호를 기다린다(PRD_WPF.md 3.2, 2026-10-16).
    /// 실패해도 기동은 계속한다 — 다시 실행했을 때 창이 안 뜨는 것 외에는 영향이 없다.
    /// </summary>
    private void ListenForShowWindowRequests()
    {
        try
        {
            _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
            _showWindowWait = ThreadPool.RegisterWaitForSingleObject(
                _showWindowEvent,
                (_, _) => Dispatcher.BeginInvoke(new Action(() => (MainWindow as HomeWindow)?.ShowFromExternalRequest())),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch (Exception ex)
        {
            FileLogger.Warn(LogCategory.App, $"창 표시 신호 대기 등록 실패: {ex.Message}", code: null, transactionId: null);
        }
    }

    /// <summary>
    /// 중복 실행된 프로세스가 실행 중인 인스턴스에 창 표시를 요청한다. 사용자가 클릭해 얻은 포그라운드 권한을
    /// 넘겨줘야(AllowSetForegroundWindow) 실행 중인 인스턴스의 Activate()가 포커스 잠금에 막히지 않는다.
    /// </summary>
    private static void SignalRunningInstanceToShow()
    {
        try
        {
            using (EventWaitHandle showEvent = EventWaitHandle.OpenExisting(ShowWindowEventName))
            {
                AllowSetForegroundWindow(ASFW_ANY);
                showEvent.Set();
            }
        }
        catch (Exception)
        {
            // 실행 중인 인스턴스가 다른 세션이거나 아직 대기 등록 전이면 조용히 넘어간다.
        }
    }
}
