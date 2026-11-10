using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using KFTCTaxCAP.Protocol.Rtms;
using KFTCTaxCAP.Services.Update;
using KFTCTaxCAP.ViewModels.Update;

namespace KFTCTaxCAP.Views.Update;

/// <summary>
/// <c>--update-gallery [compact]</c>(개발 전용, docs/app_update/development_plan.md P48-2·P48-4) — 업데이트 창 5개(불러오는 중·새 버전 3개·
/// 새 버전 5개(최신 + 이전 2 + "외 2개 버전 · 전체 내역 보기")·최신·오류), 전체 내역 창 1개(한 카드 선택된 상태), 로딩창 4단계(버전 확인·
/// 내려받기 42%·설치·다시 시작)를 가짜 데이터로 한꺼번에 띄운다. 서버를 부르지 않는다 — 운영 ViewModel에
/// 가짜 ①② 조회·엔진만 끼운다. 배포본(KFTC_DISTRIBUTION)은 App이 진단 인자를 버리므로 이 경로에 오지 않는다.
/// 업데이트 창은 화면 왼쪽부터, 로딩창(Topmost)은 화면 오른쪽에 겹쳐 놓는다 — 캡처는 창 핸들로 하나씩.
/// Phase 49(P49-2): 업데이트 결과 알림 성공·실패 2종을 작업 영역 오른쪽 아래에 쌓아 띄운다(자동으로 닫지 않음).
/// 2026-11-10(계약 C24): 수동 업데이트 뒤 결과 알림창(AlertDialog) 성공·실패 2종을 작업 영역 아래쪽 가운데에 모달 없이 띄운다.
/// </summary>
internal static class UpdateGallery
{
    private const string GalleryKioskId = "123456789012";

    internal static void ShowAll()
    {
        RtmsVersion current = new(1, 0, 1);
        Rect workArea = SystemParameters.WorkArea;

        var windows = new (string Name, Func<CancellationToken, Task<RtmsResult<VersionResponse>>> Query)[]
        {
            ("불러오는 중", LoadingForever),
            ("새 버전 3개", _ => Task.FromResult(Success(BuildVersions(3)))),
            ("새 버전 5개", _ => Task.FromResult(Success(BuildVersions(5)))),
            ("최신", _ => Task.FromResult(Success(new VersionResponse(current, "국세 베리어프리", Array.Empty<UpdateEntry>())))),
            ("오류", _ => Task.FromResult(RtmsResult<VersionResponse>.Failed(
                RtmsOutcome.Rejected("320", "프로그램 버전 정보 없음", 200, "application/json")))),
        };

        for (int i = 0; i < windows.Length; i++)
        {
            var viewModel = new UpdateWindowViewModel(
                current, windows[i].Query, () => false, () => GalleryKioskId, FakeEngineAsync);
            var window = new UpdateWindow(viewModel)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = workArea.Left + 8 + i * 48,
                Top = workArea.Top + 8 + i * 36,
            };
            window.Show();
            window.Title = $"{UpdateMessages.WindowTitle} — 갤러리 {i + 1} {windows[i].Name}";
        }

        // 전체 내역 창(갤러리용 — 새 버전 5개 중 1.0.4 선택된 상태). 업데이트 창과 따로 띄우므로 결과는 쓰지 않는다.
        var historyEntries = BuildVersions(5).GetUpdatesNewestFirst()
            .Select(e => new UpdateEntryViewModel(e.Version, e.Summary, e.Detail, e.Version == new RtmsVersion(1, 0, 6)))
            .ToArray();
        var history = new UpdateHistoryViewModel(current, historyEntries);
        history.SelectCommand.Execute(history.Entries[2]);
        var historyWindow = new UpdateHistoryWindow(history)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = workArea.Left + 8 + windows.Length * 48 + 40,
            Top = workArea.Top + 8,
        };
        historyWindow.Show();
        historyWindow.Title = $"{UpdateHistoryViewModel.WindowTitle} — 갤러리 전체 내역(1.0.4 선택)";

        RtmsVersion target = new(1, 0, 4);
        long total = (long)(19.2 * 1024 * 1024);
        var stages = new (string Name, UpdateProgressViewModel ViewModel)[]
        {
            ("1 버전 확인", new UpdateProgressViewModel(current, null)),
            ("2 내려받기 42%", Applied(new UpdateProgressViewModel(current, target),
                new UpdateProgress(UpdateStage.Downloading, target.ToCode(), (total * 42 + 99) / 100, total))),
            ("3 설치", Applied(new UpdateProgressViewModel(current, target),
                new UpdateProgress(UpdateStage.Preparing, target.ToCode(), null, null))),
            ("4 다시 시작", Restarted(new UpdateProgressViewModel(current, target))),
        };

        for (int i = 0; i < stages.Length; i++)
        {
            var window = new UpdateProgressWindow(stages[i].ViewModel)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Title = $"업데이트 로딩창 — 갤러리 {stages[i].Name}",
                Top = workArea.Top + 8 + i * 60,
                Left = workArea.Right,
            };
            int index = i;
            window.Loaded += (_, _) =>
                window.Left = Math.Max(workArea.Left, workArea.Right - window.ActualWidth - 8 - (stages.Length - 1 - index) * 40);
            window.Show();
        }

        // Phase 49(P49-2): 업데이트 결과 알림 성공·실패 — 운영과 같은 창을 작업 영역 오른쪽 아래에 쌓는다(실패가 아래, 성공이 그 위).
        // 갤러리라 자동으로 닫지 않는다(누르면 닫힘).
        var notices = new[]
        {
            UpdateResultNoticeViewModel.WithoutAutoClose(UpdateResultNoticeViewModel.ForFailure(current)),
            UpdateResultNoticeViewModel.WithoutAutoClose(UpdateResultNoticeViewModel.ForSuccess(new RtmsVersion(1, 0, 4))),
        };
        double stack = 0;
        foreach (UpdateResultNoticeViewModel notice in notices)
        {
            var noticeWindow = new UpdateResultNoticeWindow(notice)
            {
                Title = $"업데이트 결과 알림 — 갤러리 {notice.Title}",
                StackOffset = stack,
            };
            noticeWindow.Show();
            // 다음 알림은 이 알림 카드 바로 위(창 높이에서 위·아래 그림자 여백만큼 겹쳐 카드 사이 간격을 그림자 여백 위쪽 값으로).
            Thickness margin = (Thickness)noticeWindow.FindResource("UpdateResultNoticeShadowMargin");
            stack += noticeWindow.ActualHeight - margin.Bottom;
        }

        // 2026-11-10(계약 C24): 수동 업데이트 뒤 결과 알림창 성공·실패 — 운영(App.ShowUpdateResultAlert)과 같은 문구·종류의 AlertDialog.
        // 운영은 홈 창 위 모달이지만 갤러리는 한꺼번에 보이도록 모달 없이 띄운다(확인을 누르면 닫힘). 작업 영역 아래쪽 가운데에 나란히.
        var alerts = new (string Name, string Text, ViewModels.Alerts.AlertKind Kind)[]
        {
            ("수동 성공 1.0.4", UpdateMessages.ResultSuccessAlert(new RtmsVersion(1, 0, 4)), ViewModels.Alerts.AlertKind.Success),
            ("수동 실패 1.0.3", UpdateMessages.ResultFailureAlert(new RtmsVersion(1, 0, 3)), ViewModels.Alerts.AlertKind.Error),
        };
        for (int i = 0; i < alerts.Length; i++)
        {
            var dialog = new Dialogs.AlertDialog(new ViewModels.Alerts.AlertDialogViewModel(alerts[i].Text, alerts[i].Kind, ViewModels.Alerts.AlertButtons.OK))
            {
                Title = $"업데이트 결과 알림창 — 갤러리 {alerts[i].Name}",
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = workArea.Left + workArea.Width / 2 - 460 + i * 460,
                Top = workArea.Bottom - 320,
            };
            dialog.Loaded += (_, _) => dialog.ApplyKeepAllWrap(System.Windows.Media.VisualTreeHelper.GetDpi(dialog).PixelsPerDip);
            dialog.Show();
        }
    }

    private static UpdateProgressViewModel Applied(UpdateProgressViewModel viewModel, UpdateProgress progress)
    {
        viewModel.Apply(progress);
        return viewModel;
    }

    private static UpdateProgressViewModel Restarted(UpdateProgressViewModel viewModel)
    {
        viewModel.EnterRestartStage();
        return viewModel;
    }

    /// <summary>창이 닫힐 때까지 끝나지 않는 ①②(닫히면 ViewModel이 취소한다).</summary>
    private static async Task<RtmsResult<VersionResponse>> LoadingForever(CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new OperationCanceledException(ct);
    }

    private static RtmsResult<VersionResponse> Success(VersionResponse response) =>
        new(RtmsOutcome.Success("000", "정상 완료", 200, "application/json"), response);

    /// <summary>현재 1.0.1 → 1.0.2부터 <paramref name="count"/>개(서버처럼 오름차순, 상세 줄 수는 버전마다 다름).</summary>
    private static VersionResponse BuildVersions(int count)
    {
        int[] detailLines = { 1, 2, 3, 3, 4 };
        UpdateEntry[] entries = Enumerable.Range(0, count).Select(i =>
        {
            var version = new RtmsVersion(1, 0, 2 + i);
            string code = version.ToCode().Substring(1);
            string detail = string.Join("\r\n", Enumerable.Range(1, detailLines[i % detailLines.Length]).Select(n => $"- KFTCTaxCAP {code} 버전 설명 Test{n}"));
            return new UpdateEntry(version, $"KFTCTaxCAP {code} 버전 개요 TEST {2 + i}", detail);
        }).ToArray();
        return new VersionResponse(new RtmsVersion(1, 0, 1 + count), "국세 베리어프리", entries);
    }

    /// <summary>갤러리 엔진 — 서버·설치 없이 바로 "준비 실패"로 끝난다(업데이트 버튼을 눌러도 아무것도 바뀌지 않음).</summary>
    private static Task<UpdateRunResult> FakeEngineAsync(UpdateTarget target, bool relaunchInTray, IProgress<UpdateProgress> progress, CancellationToken ct) =>
        Task.FromResult(new UpdateRunResult(UpdateRunResultKind.HandoffFailed, "갤러리 — 엔진 실행 안 함", "0101", target.VerCode));
}
