using System;
using System.Reflection;
using System.Threading;
using System.Windows;

[assembly: AssemblyTitle("定时休眠")]
[assembly: AssemblyDescription("简洁可靠的 Windows 定时休眠工具")]
[assembly: AssemblyCompany("CodexTools")]
[assembly: AssemblyProduct("定时休眠")]
[assembly: AssemblyCopyright("Copyright © 2026")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace HibernateTimer
{
    internal static class Program
    {
        [STAThread]
        private static int Main()
        {
            string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value.Replace('-', '_');
            bool created;
            using (var mutex = new Mutex(true, "Global\\CodexHibernateTimerUI_" + sid, out created))
            {
                if (!created)
                {
                    MessageBox.Show("定时休眠窗口已经打开。", "定时休眠", MessageBoxButton.OK, MessageBoxImage.Information);
                    return 0;
                }
                var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                var window = new MainWindow();
                application.Run(window);
                try { mutex.ReleaseMutex(); } catch { }
                return 0;
            }
        }
    }
}
