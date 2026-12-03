using System;
using System.Linq;
using System.Windows.Forms;
using KFTCTaxCAP.KioskSim.Forms;

namespace KFTCTaxCAP.KioskSim
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // --compact: 화면이 커도 컴팩트 모드(1024×768 화면용 배치)로 띄운다 — 큰 모니터에서 작은 화면 배치를 확인할 때 쓴다.
            bool forceCompact = args.Any(a => string.Equals(a, "--compact", StringComparison.OrdinalIgnoreCase));
            Application.Run(new MainForm(forceCompact));
        }
    }
}
