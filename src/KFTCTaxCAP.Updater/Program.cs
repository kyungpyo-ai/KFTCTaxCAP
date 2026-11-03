using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace KFTCTaxCAP.Updater;

/// <summary>
/// 업데이트 로딩창 exe 진입점(7차 Phase 47 P47-4, PRD §4.3, 실행계획서 계약 C1~C3).
/// 1단계: 인자 검사 → 창 표시 → (창이 화면에 그려진 뒤) 준비됨 이벤트 Set. 이후 2~6단계는 <see cref="UpdaterFlow"/>가
/// 백그라운드 스레드에서 돌고, 끝나면 창을 닫고 종료한다.
/// <para>
/// 인자 검사·준비됨 이벤트 열기에서 실패하면 창을 띄우지 않고 아무것도 설치·실행하지 않는다 — 앱은 준비됨을 받지 못해
/// 업데이트를 취소하고 현재 버전으로 계속 동작한다(실행계획서 D5·계약 C2).
/// </para>
/// </summary>
internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitBadArguments = 2;
    private const int ExitReadyFailed = 3;

    [STAThread]
    private static int Main(string[] args)
    {
        UpdaterLog.Info($"로딩창 exe 시작 — PID {CurrentProcessId()}, 인자 {args.Length}개");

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

            var window = new UpdaterWindow();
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

                Task.Run(() =>
                {
                    try
                    {
                        new UpdaterFlow(parsed).Run();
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

    private static int CurrentProcessId()
    {
        using var p = System.Diagnostics.Process.GetCurrentProcess();
        return p.Id;
    }
}
