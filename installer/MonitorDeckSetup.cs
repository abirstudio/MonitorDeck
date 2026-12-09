using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("MonitorDeck Setup")]
[assembly: AssemblyDescription("MonitorDeck installer")]
[assembly: AssemblyProduct("MonitorDeck")]
[assembly: AssemblyCompany("Abir Hasan")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

static class Program
{
    private const string AppName = "MonitorDeck";
    private const string AppVersion = "1.0.0";
    private const string Publisher = "Abir Hasan";
    private const string ResourceName = "MonitorDeck.zip";

    private static readonly string InstallDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", AppName);

    private static readonly string ShortcutPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        AppName + ".lnk");

    private static readonly string UninstallKey =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppName;

    [STAThread]
    private static int Main(string[] args)
    {
        bool silent = HasArg(args, "/S") || HasArg(args, "/silent") || HasArg(args, "/quiet");
        bool uninstall = HasArg(args, "/uninstall") || HasArg(args, "/u");
        bool fromTemp = HasArg(args, "/fromtemp");

        try
        {
            if (uninstall)
            {
                Uninstall(silent, fromTemp);
                return 0;
            }

            Install(silent);
            return 0;
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                MessageBox.Show(
                    "MonitorDeck setup failed.\n\n" + ex.Message,
                    "MonitorDeck Setup",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            return 1;
        }
    }

    private static void Install(bool silent)
    {
        StopApp();

        string tempDir = Path.Combine(Path.GetTempPath(), "MonitorDeckSetup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string zipPath = Path.Combine(tempDir, "MonitorDeck.zip");
            ExtractResource(zipPath);

            string extractDir = Path.Combine(tempDir, "app");
            ZipFile.ExtractToDirectory(zipPath, extractDir);

            if (Directory.Exists(InstallDir))
            {
                Directory.Delete(InstallDir, true);
            }
            Directory.CreateDirectory(InstallDir);

            foreach (string file in Directory.GetFiles(extractDir, "*", SearchOption.AllDirectories))
            {
                string relative = file.Substring(extractDir.Length).TrimStart(Path.DirectorySeparatorChar);
                string destination = Path.Combine(InstallDir, relative);
                string parent = Path.GetDirectoryName(destination);
                if (!Directory.Exists(parent))
                {
                    Directory.CreateDirectory(parent);
                }
                File.Copy(file, destination, true);
            }

            string selfPath = Assembly.GetExecutingAssembly().Location;
            string installedSetup = Path.Combine(InstallDir, "MonitorDeckSetup.exe");
            if (!string.Equals(selfPath, installedSetup, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(selfPath, installedSetup, true);
            }

            CreateShortcut(Path.Combine(InstallDir, "MonitorDeck.exe"));
            WriteUninstallEntry();

            if (!silent)
            {
                DialogResult answer = MessageBox.Show(
                    "MonitorDeck is installed.\n\nLaunch it now?",
                    "MonitorDeck Setup",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);

                if (answer == DialogResult.Yes)
                {
                    Process.Start(Path.Combine(InstallDir, "MonitorDeck.exe"));
                }
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
            catch
            {
            }
        }
    }

    private static void Uninstall(bool silent, bool fromTemp)
    {
        string selfPath = Assembly.GetExecutingAssembly().Location;
        bool runningFromInstallDir = selfPath.StartsWith(InstallDir, StringComparison.OrdinalIgnoreCase);

        if (runningFromInstallDir && !fromTemp)
        {
            string tempCopy = Path.Combine(
                Path.GetTempPath(),
                "MonitorDeckUninstall-" + Guid.NewGuid().ToString("N") + ".exe");
            File.Copy(selfPath, tempCopy, true);

            ProcessStartInfo relaunch = new ProcessStartInfo(tempCopy, "/uninstall /fromtemp" + (silent ? " /S" : ""));
            relaunch.UseShellExecute = false;
            Process.Start(relaunch);
            return;
        }

        StopApp();

        if (File.Exists(ShortcutPath))
        {
            File.Delete(ShortcutPath);
        }

        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);

        if (Directory.Exists(InstallDir))
        {
            Directory.Delete(InstallDir, true);
        }

        if (fromTemp)
        {
            ProcessStartInfo cleanup = new ProcessStartInfo(
                "cmd.exe",
                "/c ping 127.0.0.1 -n 2 >nul & del \"" + selfPath + "\"");
            cleanup.CreateNoWindow = true;
            cleanup.UseShellExecute = false;
            cleanup.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(cleanup);
        }
        else if (!silent)
        {
            MessageBox.Show(
                "MonitorDeck was removed.",
                "MonitorDeck Setup",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }

    private static void WriteUninstallEntry()
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", AppName);
            key.SetValue("DisplayVersion", AppVersion);
            key.SetValue("Publisher", Publisher);
            key.SetValue("DisplayIcon", Path.Combine(InstallDir, "MonitorDeck.exe"));
            key.SetValue("InstallLocation", InstallDir);
            key.SetValue("UninstallString", "\"" + Path.Combine(InstallDir, "MonitorDeckSetup.exe") + "\" /uninstall /S");
            key.SetValue("QuietUninstallString", "\"" + Path.Combine(InstallDir, "MonitorDeckSetup.exe") + "\" /uninstall /S");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("EstimatedSize", EstimateSizeKb(), RegistryValueKind.DWord);
        }
    }

    private static int EstimateSizeKb()
    {
        long total = 0;
        foreach (string file in Directory.GetFiles(InstallDir, "*", SearchOption.AllDirectories))
        {
            total += new FileInfo(file).Length;
        }
        return (int)(total / 1024);
    }

    private static void CreateShortcut(string targetPath)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(shellType);
        object shortcut = shellType.InvokeMember(
            "CreateShortcut",
            BindingFlags.InvokeMethod,
            null,
            shell,
            new object[] { ShortcutPath });

        Type shortcutType = shortcut.GetType();
        shortcutType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetPath });
        shortcutType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { InstallDir });
        shortcutType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { targetPath + ",0" });
        shortcutType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { "MonitorDeck" });
        shortcutType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
    }

    private static void ExtractResource(string destination)
    {
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName))
        {
            if (stream == null)
            {
                throw new InvalidOperationException("Installer payload is missing.");
            }

            using (FileStream file = File.Create(destination))
            {
                stream.CopyTo(file);
            }
        }
    }

    private static void StopApp()
    {
        Process[] processes = Process.GetProcessesByName(AppName);
        foreach (Process process in processes)
        {
            try
            {
                process.Kill();
                process.WaitForExit(3000);
            }
            catch
            {
            }
        }
    }

    private static bool HasArg(string[] args, string value)
    {
        foreach (string arg in args)
        {
            if (string.Equals(arg, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
