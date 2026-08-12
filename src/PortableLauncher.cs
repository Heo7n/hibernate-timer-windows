using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("定时休眠")]
[assembly: AssemblyDescription("简洁可靠的 Windows 定时休眠工具")]
[assembly: AssemblyCompany("CodexTools")]
[assembly: AssemblyProduct("定时休眠")]
[assembly: AssemblyCopyright("Copyright © 2026")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

internal static class PortableLauncher
{
    private const string ScriptResource = "HibernateTimer.Script";
    private const string IconResource = "HibernateTimer.Icon";

    [STAThread]
    private static int Main()
    {
        string runtimeDirectory = null;
        try
        {
            runtimeDirectory = Path.Combine(
                Path.GetTempPath(),
                "CodexTools-HibernateTimer",
                Process.GetCurrentProcess().Id + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runtimeDirectory);

            string scriptPath = Path.Combine(runtimeDirectory, "HibernateTimer.ps1");
            string iconPath = Path.Combine(runtimeDirectory, "hibernate-timer.ico");
            ExtractResource(ScriptResource, scriptPath);
            ExtractResource(IconResource, iconPath);

            string powershellPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell",
                "v1.0",
                "powershell.exe");
            if (!File.Exists(powershellPath))
                throw new FileNotFoundException("未找到 Windows PowerShell。", powershellPath);

            var startInfo = new ProcessStartInfo
            {
                FileName = powershellPath,
                Arguments = "-NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File " + Quote(scriptPath),
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = runtimeDirectory
            };

            using (Process child = Process.Start(startInfo))
            {
                if (child == null) throw new InvalidOperationException("无法启动定时休眠窗口。");
                child.WaitForExit();
                return child.ExitCode;
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                "定时休眠无法启动。\r\n\r\n" + FriendlyMessage(exception),
                "定时休眠",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return 1;
        }
        finally
        {
            if (!string.IsNullOrEmpty(runtimeDirectory)) TryDeleteDirectory(runtimeDirectory);
        }
    }

    private static void ExtractResource(string resourceName, string destination)
    {
        Assembly assembly = Assembly.GetExecutingAssembly();
        using (Stream source = assembly.GetManifestResourceStream(resourceName))
        {
            if (source == null) throw new InvalidOperationException("程序资源不完整：" + resourceName);
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                source.CopyTo(output);
        }
    }

    private static string Quote(string value)
    {
        return "\"" + value.Replace("\"", "\\\"") + "\"";
    }

    private static string FriendlyMessage(Exception exception)
    {
        if (exception is UnauthorizedAccessException)
            return "Windows 没有允许程序创建临时运行文件。请检查临时目录权限。";
        if (exception is FileNotFoundException)
            return exception.Message;
        return exception.Message;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            string parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent) && Directory.GetFileSystemEntries(parent).Length == 0)
                Directory.Delete(parent, false);
        }
        catch
        {
            // A terminated child can briefly keep the icon open. Windows will
            // clear the remaining temp data through its normal maintenance.
        }
    }
}
