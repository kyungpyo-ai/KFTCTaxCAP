using System;
using System.Windows;
using KFTCTaxCAP.ViewModels.ReaderUpdate;

namespace KFTCTaxCAP.Views.ReaderUpdate;

/// <summary>
/// 리더기 펌웨어 전체 내역 창(8차 범위 Phase 55, 계약 C6) — 앱 업데이트 <c>UpdateHistoryWindow</c> 코드비하인드의 사본(창 높이 제한·닫기 요청 처리만).
/// 업데이트 창이 모달로 띄우고, 닫힌 뒤 <see cref="ReaderUpdateHistoryViewModel.ConfirmedVersion"/>으로 결과를 읽는다.
/// </summary>
public partial class ReaderUpdateHistoryWindow : Window
{
    public ReaderUpdateHistoryWindow(ReaderUpdateHistoryViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = ViewModel;

        ViewModel.CloseRequested += ViewModel_CloseRequested;
        Loaded += (_, _) => ApplyWorkAreaLimit();
        SizeChanged += (_, _) => KeepInsideWorkArea();
        Closed += (_, _) => ViewModel.CloseRequested -= ViewModel_CloseRequested;
    }

    public ReaderUpdateHistoryViewModel ViewModel { get; }

    private void ViewModel_CloseRequested(object? sender, EventArgs e) => Close();

    /// <summary>창 높이 = 작업 영역 안. 넘치는 만큼은 카드 목록만 줄어 스크롤된다.</summary>
    private void ApplyWorkAreaLimit()
    {
        Rect workArea = SystemParameters.WorkArea;
        double margin = TryFindResource("UpdateWindowWorkAreaMargin") is double m ? m : 0;
        MaxHeight = Math.Max(200, workArea.Height - margin * 2);
        KeepInsideWorkArea();
    }

    private void KeepInsideWorkArea()
    {
        if (!IsLoaded)
            return;
        Rect workArea = SystemParameters.WorkArea;
        if (Top + ActualHeight > workArea.Bottom)
            Top = Math.Max(workArea.Top, workArea.Bottom - ActualHeight);
        if (Top < workArea.Top)
            Top = workArea.Top;
        if (Left + ActualWidth > workArea.Right)
            Left = Math.Max(workArea.Left, workArea.Right - ActualWidth);
        if (Left < workArea.Left)
            Left = workArea.Left;
    }
}
