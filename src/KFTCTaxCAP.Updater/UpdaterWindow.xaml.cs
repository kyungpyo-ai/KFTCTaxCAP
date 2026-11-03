using System.ComponentModel;
using System.Windows;

namespace KFTCTaxCAP.Updater;

/// <summary>
/// 로딩창 exe의 창. 사용자가 닫을 수 없다(Alt+F4 포함) — 설치 도중 닫혀 반쯤 바뀐 상태가 생기지 않게(PRD §6.4·§9 #6).
/// 동작 순서가 끝나면 <see cref="CloseByUpdater"/>로만 닫힌다.
/// </summary>
public partial class UpdaterWindow : Window
{
    private bool _allowClose;

    public UpdaterWindow()
    {
        InitializeComponent();
    }

    public void CloseByUpdater()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose) e.Cancel = true;
        base.OnClosing(e);
    }
}
