using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace KFTCTaxCAP.Updater;

/// <summary>
/// 업데이트 로딩창 exe 진입점(7차 Phase 47 P47-4·Phase 49 P49-3, PRD §4.3, 실행계획서 계약 C1~C3·C12~C14).
/// 1단계: 인자 검사 → 창 표시(3단계 "설치") → (창이 화면에 그려진 뒤) 준비됨 이벤트 Set. 이후 2~6단계는 <see cref="UpdaterFlow"/>가
/// 백그라운드 스레드에서 돌고(앱 재실행 직전에 창을 4단계 "다시 시작"으로), 끝나면 창을 닫고 종료한다.
/// <para>
/// 인자 검사·준비됨 이벤트 열기에서 실패하면 창을 띄우지 않고 아무것도 설치·실행하지 않는다 — 앱은 준비됨을 받지 못해
/// 업데이트를 취소하고 현재 버전으로 계속 동작한다(실행계획서 D5·계약 C2).
/// </para>
/// <para>개발용 <c>--demo [compact] [3|4]</c>(계약 C14): 아무것도 설치·실행하지 않고 창만 띄운다(클릭하면 닫힘, 준비됨 이벤트·로그 없음). 실화면 대조용.
/// Debug 빌드만 <c>--demo [compact] install "&lt;시험 설치 파일&gt;" "&lt;폴더&gt;"</c>(P50-13) — 시험 설치 파일을 실제로 돌려 3단계 설치 진행을 보인다.</para>
/// </summary>
internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitBadArguments = 2;
    private const int ExitReadyFailed = 3;

    private const string DemoName = "--demo";

    /// <summary>개발용 <c>--demo</c>의 버전 — 앱 <c>--update-gallery</c> 로딩창과 같은 값(현재 1.0.1 → 목표 1.0.4, 앱 Views/Update/UpdateGallery.cs).</summary>
    private const string DemoCurrent = "0101";
    private const string DemoTarget = "0104";

    [STAThread]
    private static int Main(string[] args)
    {
        // 계약 C13 — 이 exe가 이전 업데이트 체인에서 물려받은 준비됨 이벤트 이름이 있으면 지운다. ShellExecute 대체 경로로 앱을 띄울 때
        // (환경 변수를 따로 줄 수 없어 이 exe의 환경이 그대로 넘어감) 옛 이름이 새 앱에 가지 않게.
        try { Environment.SetEnvironmentVariable(UpdaterFlow.AppReadyEnvironmentVariable, null); }
        catch (Exception) { /* 환경 변수 정리 실패는 무시 — 이름은 PID별이라 옛 이벤트는 이미 없다 */ }

        if (args.Length > 0 && args[0] == DemoName)
            return RunDemo(args);

        UpdaterLog.Info($"로딩창 exe 시작 — PID {CurrentProcessId()}, 인자 {args.Length}개, 관리자 권한 {(IsElevated() ? "있음" : "없음")}");

        UpdaterArguments? parsed = UpdaterArguments.TryParse(args, out string error);
        if (parsed == null)
        {
            UpdaterLog.Error($"인자 오류 — {error}. 설치·재실행 없이 종료합니다 (인자: {string.Join(" ", args)})");
            return ExitBadArguments;
        }
        UpdaterLog.Info($"인자 확인 — {parsed}");

        // 준비됨 이벤트는 앱이 만들어 두고 이름을 넘긴다(계약 C2). 열지 못하면 앱에 신호를 보낼 수 없으므로 진행하지 않는다
        // — 진행하면 앱이 살아 있는 채로(앱은 10초 뒤 취소) 설치 파일의 taskkill이 앱을 끄게 된다.
        EventWaitHandle ready;
        try
        {
            ready = EventWaitHandle.OpenExisting(parsed.ReadyEventName);
        }
        catch (Exception ex)
        {
            UpdaterLog.Error($"준비됨 이벤트를 열 수 없습니다({parsed.ReadyEventName}) — {ex.GetType().Name}: {ex.Message}. 설치·재실행 없이 종료합니다");
            return ExitBadArguments;
        }

        int exitCode = ExitOk;
        using (ready)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (_, e) =>
            {
                UpdaterLog.Error($"화면 예외 — {e.Exception.GetType().Name}: {e.Exception.Message}");
                e.Handled = true;
            };

            UpdaterWindow window;
            UpdaterViewModel viewModel;
            try
            {
                UpdaterTheme.Merge(app, parsed.Compact);
                viewModel = new UpdaterViewModel(parsed.Target, parsed.Current);
                window = new UpdaterWindow(viewModel);
            }
            catch (Exception ex)
            {
                // 창을 만들지 못하면(리소스·글꼴 로드 실패 등) 준비됨을 보내지 않는다 — 앱은 10초 뒤 업데이트를 취소하고 계속 동작한다(D5).
                // 이 시점에는 아무것도 설치하지 않았으므로 앱을 다시 띄울 필요가 없다(앱이 살아 있음).
                UpdaterLog.Error($"창을 만들지 못했습니다 — {ex.GetType().Name}: {ex.Message}. 설치·재실행 없이 종료합니다");
                return ExitReadyFailed;
            }
            UpdaterLog.Info($"창 준비 — {(parsed.Compact ? "컴팩트(맑은 고딕)" : "일반(Pretendard)")}, 부제 \"{viewModel.CurrentPrefixText}{viewModel.TargetVersionText}{viewModel.SubtitleSuffix}\"");

            bool started = false;
            window.ContentRendered += (_, _) =>
            {
                if (started) return;
                started = true;

                // 창을 화면에 띄운 뒤 Set(계약 C2) — 앱은 이 신호를 받은 뒤에만 종료한다(로딩창이 끊김 없이 이어지게).
                try
                {
                    ready.Set();
                    UpdaterLog.Info("창 표시 완료 — 준비됨 신호 보냄");
                }
                catch (Exception ex)
                {
                    UpdaterLog.Error($"준비됨 신호 실패 — {ex.GetType().Name}: {ex.Message}. 설치·재실행 없이 종료합니다");
                    exitCode = ExitReadyFailed;
                    window.CloseByUpdater();
                    app.Shutdown(exitCode);
                    return;
                }

                // 앱 재실행 직전 4단계 "다시 시작"(계약 C13) — 흐름은 백그라운드 스레드라 UI 스레드로 넘긴다(기다리지 않음).
                Action onRestartStage = () => app.Dispatcher.BeginInvoke(new Action(viewModel.EnterRestartStage));
                // 설치 진행(계약 C23) — 같은 디스패처 큐라 4단계 전환보다 앞서 보낸 알림이 먼저 처리되고, 늦은 알림은 ViewModel이 무시한다.
                Action<InstallProgressSnapshot> onInstallProgress = snap => app.Dispatcher.BeginInvoke(new Action(() => viewModel.ApplyInstallProgress(snap)));

                Task.Run(() =>
                {
                    try
                    {
                        new UpdaterFlow(parsed, onRestartStage, onInstallProgress).Run();
                    }
                    catch (Exception ex)
                    {
                        UpdaterLog.Error($"동작 순서 예외 — {ex.GetType().Name}: {ex.Message}");
                    }
                    finally
                    {
                        app.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            window.CloseByUpdater();
                            app.Shutdown(exitCode);
                        }));
                    }
                });
            };

            window.Show();
            app.Run();
        }

        UpdaterLog.Info($"로딩창 exe 종료 — 종료 코드 {exitCode}");
        return exitCode;
    }

    /// <summary>
    /// <c>--demo [compact] [3|4]</c> — 창만 띄운다(설치·앱 실행·레지스트리·준비됨 이벤트·로그 없음). 클릭하면 닫히고 끝난다.
    /// 단계 기본값 3. 모르는 토큰이 있으면 아무것도 띄우지 않고 종료 코드 2.
    /// </summary>
    private static int RunDemo(string[] args)
    {
        bool compact = false;
        int step = 3;
#if DEBUG
        string? demoSetup = null;
        string? demoAppDir = null;
#endif
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "compact": compact = true; break;
                case "3": step = 3; break;
                case "4": step = 4; break;
#if DEBUG
                // 개발용(Debug 빌드만, P50-13): --demo [compact] install "<시험 설치 파일>" "<예상 파일 수를 셀 폴더>" — 운영과 같은 인자로
                // 설치 파일을 실제로 돌려 3단계 설치 진행을 보인다. 끝나면 4단계로 넘어가고 클릭하면 닫힌다. 레지스트리·updater 로그·앱 재실행 없음.
                case "install" when i + 2 < args.Length:
                    demoSetup = args[++i];
                    demoAppDir = args[++i];
                    break;
#endif
                default: return ExitBadArguments;
            }
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        UpdaterTheme.Merge(app, compact);
        var viewModel = new UpdaterViewModel(DemoTarget, DemoCurrent);
        viewModel.ApplyStep(step);
        var window = new UpdaterWindow(viewModel);
        window.Title = $"{UpdaterTexts.WindowTitle} — 데모 {(compact ? "컴팩트 " : "")}{step}단계";
        window.CloseOnClick(() => app.Shutdown(ExitOk));
#if DEBUG
        if (demoSetup != null && demoAppDir != null)
        {
            string setupPath = demoSetup;
            string appDir = demoAppDir;
            window.Title = $"{UpdaterTexts.WindowTitle} — 데모 {(compact ? "컴팩트 " : "")}설치 진행";
            bool started = false;
            window.ContentRendered += (_, _) =>
            {
                if (started) return;
                started = true;
                Task.Run(() => RunDemoInstall(app, viewModel, setupPath, appDir));
            };
        }
#endif
        window.Show();
        app.Run();
        return ExitOk;
    }

#if DEBUG
    /// <summary>개발용 설치 진행 데모(P50-13) — 운영 <see cref="UpdaterFlow"/> 3단계와 같은 인자·같은 <see cref="InstallProgressPump"/>로 돌린다. 요약은 표준 출력이 아닌 로그 파일 옆 .summary.txt에.</summary>
    private static void RunDemoInstall(Application app, UpdaterViewModel viewModel, string setupPath, string appDir)
    {
        string logDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "KFTCTaxCAP_UpdaterDemo");
        string summary;
        try
        {
            System.IO.Directory.CreateDirectory(logDir);
            string logPath = System.IO.Path.Combine(logDir, "install_demo_" + DateTime.Now.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".log");
            int expected = InstallLogTracker.CountExpectedFiles(appDir);
            var psi = new System.Diagnostics.ProcessStartInfo(setupPath, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=\"{logPath}\"")
            {
                UseShellExecute = false,
                WorkingDirectory = System.IO.Path.GetDirectoryName(setupPath) ?? "",
            };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var setup = System.Diagnostics.Process.Start(psi)!;
            var tracker = new InstallLogTracker(logPath);
            bool exited = InstallProgressPump.WaitForExit(setup, sw, TimeSpan.FromMinutes(5), tracker, expected,
                snap => app.Dispatcher.BeginInvoke(new Action(() => viewModel.ApplyInstallProgress(snap))));
            summary = tracker.Summarize(expected, sw.Elapsed) + $", 종료 {(exited ? setup.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) : "TIMEOUT")}, 로그 {logPath}";
            System.IO.File.WriteAllText(logPath + ".summary.txt", summary);
            Thread.Sleep(1500); // 99/100% 상태를 잠깐 보이게(데모 전용)
        }
        catch (Exception ex)
        {
            summary = "데모 설치 예외 — " + ex.GetType().Name + ": " + ex.Message;
            try { System.IO.File.WriteAllText(System.IO.Path.Combine(logDir, "install_demo_error.txt"), summary); } catch (Exception) { }
        }
        app.Dispatcher.BeginInvoke(new Action(viewModel.EnterRestartStage));
    }
#endif

    /// <summary>
    /// 관리자 권한으로 떠 있는지(로그용). 앱은 ShellExecute로 이 exe를 띄운다(P49-6 A0 — 핸들 상속 방지). 이 exe는 asInvoker라 관리자 앱이
    /// 띄우면 관리자 토큰을 그대로 받아야 정상이다 — 설치 파일·새 앱도 그 권한을 이어받아 UAC 창이 뜨지 않는다(PRD §4.2).
    /// </summary>
    private static bool IsElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static int CurrentProcessId()
    {
        using var p = System.Diagnostics.Process.GetCurrentProcess();
        return p.Id;
    }
}

/// <summary>
/// 로딩창 exe 리소스 병합(계약 C14·D25). 앱 <c>App.OnStartup</c>과 같은 순서로 Colors → Typography(일반/컴팩트) → Layout(일반/컴팩트) → Alert → Update를
/// 병합한다(뒤 사전이 앞 사전 키를 StaticResource로 참조할 수 있게). 컴팩트 여부는 앱이 실제로 쓴 모드(<c>--compact</c>) — 이 exe는 화면 높이로 판정하지 않는다.
/// </summary>
internal static class UpdaterTheme
{
    private const string ThemeRoot = "pack://application:,,,/KFTCTaxCAP.Updater;component/Themes/";

    internal static void Merge(Application app, bool compact)
    {
        string[] files =
        {
            "Colors.xaml",
            compact ? "Typography.Compact.xaml" : "Typography.xaml",
            compact ? "Layout.Compact.xaml" : "Layout.xaml",
            "Alert.xaml",
            "Update.xaml",
        };
        foreach (string file in files)
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(ThemeRoot + file, UriKind.Absolute) });
    }
}
