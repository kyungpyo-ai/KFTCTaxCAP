using System;
using System.Linq;
using System.Windows;
using KFTCTaxCAP.Services.Reader;
using KFTCTaxCAP.ViewModels.Alerts;
using KFTCTaxCAP.ViewModels.ReaderUpdate;
using KFTCTaxCAP.Views.Dialogs;

namespace KFTCTaxCAP.Views.ReaderUpdate;

/// <summary>
/// <c>--reader-update-gallery [compact]</c>(개발 전용, docs/reader_update/development_plan.md 계약 C8·P55-4) — 리더기 업데이트 창 5개(불러오는 중·새 버전 3개·
/// 새 버전 5개·최신·서버 오류) + 낮은 화면 흉내 1개(펼친 줄 자동 스크롤 확인용), 전체 내역 창 1개(한 카드 선택), 진행 카드 4단계(확인 · 내려받기 42% · 리더기 전송 62% · 버전 확인),
/// 알림창 4개(창을 열기 전 리더기 확인의 XMODEM 미지원 Warning·리더기 응답 없음 Error, 업데이트 결과 성공·실패)를 가짜 서비스(<see cref="FakeReaderFirmwareUpdateService"/>,
/// 지연 0)로 한꺼번에 띄운다. DLL·리더기·서버를 부르지 않는다. XMODEM 미지원·리더기 응답 없음은 2026-12-09부터 창이 아니라 알림창이다(PRD §5.1).
/// 배포본(KFTC_DISTRIBUTION)은 App이 진단 인자를 버리므로 이 경로에 오지 않는다. 앱 업데이트 갤러리(<c>UpdateGallery</c>)와 같은 배치 방식 — 업데이트 창은
/// 화면 왼쪽부터 겹쳐, 진행 카드는 오른쪽에. 캡처는 창 핸들로 하나씩.
/// </summary>
internal static class ReaderUpdateGallery
{
    private const string GalleryPort = "COM 03";

    /// <summary>키오스크 고유번호 고정 값(계약 C21 — 이 PC 가맹점 설정과 무관하게 갤러리에서 업데이트 흐름을 볼 수 있게).</summary>
    private const string GalleryKioskId = "123456789012";

    /// <summary>낮은 화면 흉내 창의 높이 상한(DIP).</summary>
    private const double SmallScreenMaxHeight = 760;

    internal static void ShowAll()
    {
        Rect workArea = SystemParameters.WorkArea;
        TimeSpan zero = TimeSpan.Zero;

        var windows = new (string Name, FakeReaderFirmwareScenario Scenario)[]
        {
            ("불러오는 중", FakeReaderFirmwareScenario.LoadingForever),
            ("새 버전 3개", FakeReaderFirmwareScenario.Normal),
            ("새 버전 5개", FakeReaderFirmwareScenario.NormalManyVersions),
            ("최신", FakeReaderFirmwareScenario.UpToDate),
            ("서버 오류", FakeReaderFirmwareScenario.ServerError),
        };

        for (int i = 0; i < windows.Length; i++)
        {
            var service = new FakeReaderFirmwareUpdateService(1, windows[i].Scenario, queryDelay: zero, stageDelay: TimeSpan.FromSeconds(3));
            var viewModel = new ReaderUpdateWindowViewModel(service, GalleryPort, CheckedInfo(service), () => GalleryKioskId);
            var window = new ReaderUpdateWindow(viewModel)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = true,
                Left = workArea.Left + 8 + i * 40,
                Top = workArea.Top + 8 + i * 30,
            };
            window.Show();
            window.Title = $"{viewModel.WindowTitle} — 갤러리 {i + 1} {windows[i].Name}";
        }

        // 낮은 화면 흉내(창 높이 상한 760) — 이전 줄을 펼치면 내역 목록에 스크롤이 생기는 상황에서 "펼친 줄 자동 스크롤"(2026-12-09 사용자 결정)을 눈으로 확인한다.
        // 창 자신의 Loaded(작업 영역으로 상한 계산) 뒤에 덮어쓴다.
        {
            var service = new FakeReaderFirmwareUpdateService(1, FakeReaderFirmwareScenario.NormalManyVersions, queryDelay: zero, stageDelay: TimeSpan.FromSeconds(3));
            var viewModel = new ReaderUpdateWindowViewModel(service, GalleryPort, CheckedInfo(service), () => GalleryKioskId);
            var window = new ReaderUpdateWindow(viewModel)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = true,
                Left = workArea.Left + 8 + windows.Length * 40,
                Top = workArea.Top + 8 + windows.Length * 30,
            };
            window.Loaded += (_, _) => window.MaxHeight = SmallScreenMaxHeight;
            window.Show();
            window.Title = $"{viewModel.WindowTitle} — 갤러리 {windows.Length + 1} 낮은 화면(최대 {SmallScreenMaxHeight})";
        }

        // 전체 내역 창(새 버전 5개 + 이전 1개, 1180 선택).
        var historyEntries = FakeReaderFirmwareUpdateService.BuildVersions(FakeReaderFirmwareScenario.NormalManyVersions).Entries
            .Select((e, idx) => new ReaderUpdateEntryViewModel(e.Version, e.Summary, e.Detail, idx == 0))
            .ToArray();
        var history = new ReaderUpdateHistoryViewModel(1, FakeReaderFirmwareUpdateService.DefaultCurrentVersion, historyEntries);
        history.SelectCommand.Execute(history.Entries[2]);
        var historyWindow = new ReaderUpdateHistoryWindow(history)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = true,
            Left = workArea.Left + 8 + windows.Length * 40 + 40,
            Top = workArea.Top + 8,
        };
        historyWindow.Show();
        historyWindow.Title = $"{ReaderUpdateHistoryViewModel.WindowTitle} — 갤러리 전체 내역(1180 선택)";

        // 진행 카드 4단계(1·2단계는 취소 버튼이 보이게 빈 취소 동작을 넣는다).
        string current = FakeReaderFirmwareUpdateService.DefaultCurrentVersion;
        string target = FakeReaderFirmwareUpdateService.DefaultLatestVersion;
        long total = FakeReaderFirmwareUpdateService.FakeFirmwareBytes;
        Action noCancel = () => { };
        var stages = new (string Name, ReaderUpdateProgressViewModel ViewModel)[]
        {
            ("1 확인", Applied(new ReaderUpdateProgressViewModel(1, current, target, noCancel, null),
                new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Checking))),
            ("2 내려받기 42%", Applied(new ReaderUpdateProgressViewModel(1, current, target, noCancel, null),
                new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Downloading, (total * 42 + 99) / 100, total))),
            ("3 리더기 전송 62%", Applied(new ReaderUpdateProgressViewModel(1, current, target, noCancel, null),
                new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Transferring, 412L * 1024, total))),
            ("4 버전 확인", Applied(new ReaderUpdateProgressViewModel(1, current, target, noCancel, null),
                new ReaderFirmwareUpdateProgress(ReaderFirmwareUpdateStage.Verifying))),
        };

        for (int i = 0; i < stages.Length; i++)
        {
            var window = new ReaderUpdateProgressWindow(stages[i].ViewModel)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = true,
                Title = $"리더기 진행 카드 — 갤러리 {stages[i].Name}",
                Top = workArea.Top + 8 + i * 60,
                Left = workArea.Right,
            };
            int index = i;
            window.Loaded += (_, _) =>
                window.Left = Math.Max(workArea.Left, workArea.Right - window.ActualWidth - 8 - (stages.Length - 1 - index) * 40);
            window.Show();
        }

        // 알림창(운영과 같은 문구·종류 — 운영은 리더기 설정 창·업데이트 창 위 모달, 갤러리는 모달 없이 아래쪽 가운데에 나란히).
        var alerts = new (string Name, string Text, AlertKind Kind)[]
        {
            ("리더기 확인 XMODEM 미지원", ReaderUpdateMessages.NotSupportedAlert, AlertKind.Warning),
            ("리더기 확인 응답 없음", ReaderUpdateMessages.ReaderCheckFailedAlert(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.ReaderNoResponse)), AlertKind.Error),
            ("성공 1200", ReaderUpdateMessages.SuccessAlert(1, target), AlertKind.Success),
            ("실패 전송", ReaderUpdateMessages.ForOutcome(ReaderFirmwareUpdateOutcome.Of(ReaderFirmwareUpdateOutcomeKind.TransferFailed))!, AlertKind.Error),
        };
        for (int i = 0; i < alerts.Length; i++)
        {
            var dialog = new AlertDialog(new AlertDialogViewModel(alerts[i].Text, alerts[i].Kind, AlertButtons.OK))
            {
                Title = $"리더기 업데이트 알림창 — 갤러리 {alerts[i].Name}",
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = true,
                Left = workArea.Left + workArea.Width / 2 - 920 + i * 460,
                Top = workArea.Bottom - 320,
            };
            dialog.Loaded += (_, _) => dialog.ApplyKeepAllWrap(System.Windows.Media.VisualTreeHelper.GetDpi(dialog).PixelsPerDip);
            dialog.Show();
        }
    }

    /// <summary>운영처럼 창을 열기 전에 `CKMOD`를 끝낸 결과(지연 0이라 바로 끝난다).</summary>
    private static ReaderFirmwareInfo CheckedInfo(FakeReaderFirmwareUpdateService service) =>
        service.CheckReaderAsync(System.Threading.CancellationToken.None).GetAwaiter().GetResult().Info
        ?? throw new InvalidOperationException("갤러리 가짜 서비스의 CKMOD가 정보를 돌려주지 않았습니다.");

    private static ReaderUpdateProgressViewModel Applied(ReaderUpdateProgressViewModel viewModel, ReaderFirmwareUpdateProgress progress)
    {
        viewModel.Apply(progress);
        return viewModel;
    }
}
