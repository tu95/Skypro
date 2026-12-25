using System;
using System.Windows.Forms;

namespace Skypro.Tester
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            int parentPid = 0;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--parent-pid" && i + 1 < args.Length)
                {
                    int.TryParse(args[++i], out parentPid);
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TesterForm(parentPid));
            return 0;
        }
    }
}
