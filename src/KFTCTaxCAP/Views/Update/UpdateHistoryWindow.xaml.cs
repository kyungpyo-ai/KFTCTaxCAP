using System;
using System.Windows;
using KFTCTaxCAP.ViewModels.Update;

namespace KFTCTaxCAP.Views.Update;

/// <summary>
/// 전체 내역 창(7차 범위 Phase 48, docs/app_update/PRD.md §5.6 "전체 내역 창"). 동작은 <see cref="UpdateHistoryViewModel"/>에 있고, 이 코드비하인드는
/// 창 높이를 작업 영역 안으로 제한하고 ViewModel의 닫기 요청으로 창을 닫는 일만 한다. 업데이트 창이 모달로 띄우고, 닫힌 뒤
/// <see cref="UpdateHistoryViewModel.ConfirmedDisplayVersion"/>으로 결과를 읽는다(X로 닫으면 확정 없음 = "닫기"와 같다).
/// </summary>
public partial class UpdateHistoryWindow : Window
{
    public UpdateHistoryWindow(UpdateHistoryViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = ViewModel;

        ViewModel.CloseRequested += ViewModel_CloseRequested;
        Loaded += (_, _) => ApplyWorkAreaLimit();
        SizeChanged += (_, _) => KeepInsideWorkArea();
        Closed += (_, _) => ViewModel.CloseRequested -= ViewModel_CloseRequested;
    }

    public UpdateHistoryViewModel ViewModel { get; }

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
