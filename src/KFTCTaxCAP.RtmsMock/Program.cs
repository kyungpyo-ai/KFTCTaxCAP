using System;
using System.Globalization;
using System.Windows.Forms;

namespace KFTCTaxCAP.RtmsMock
{
    /// <summary>실행 인자. <c>--port N --file 경로 --start</c>(하네스·에이전트 자동 실행용).</summary>
    internal sealed class StartupOptions
    {
        public int Port { get; set; } = MockConstants.DefaultPort;
        public string? FilePath { get; set; }
        public bool AutoStart { get; set; }

        public static StartupOptions Parse(string[] args)
        {
            var options = new StartupOptions();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    if (int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p > 0 && p < 65536)
                        options.Port = p;
                }
                else if (string.Equals(a, "--file", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    options.FilePath = args[++i];
                }
                else if (string.Equals(a, "--start", StringComparison.OrdinalIgnoreCase))
                {
                    options.AutoStart = true;
                }
            }
            return options;
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(StartupOptions.Parse(args)));
        }
    }
}
