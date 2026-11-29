using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Launcher
{
    private const string RuntimeHelp = "https://dotnet.microsoft.com/download/dotnet/10.0";

    [STAThread]
    private static int Main(string[] args)
    {
        var appDirectory = AppDomain.CurrentDomain.BaseDirectory;
        var dotnet = FindDotnet();
        if (dotnet == null)
        {
            var answer = MessageBox.Show(
                "NodePilot nécessite le runtime Microsoft .NET Desktop 10 (x64).\n\nOuvrir la page de téléchargement Microsoft ?",
                "NodePilot", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (answer == DialogResult.Yes)
                Process.Start(new ProcessStartInfo(RuntimeHelp) { UseShellExecute = true });
            return 2;
        }

        var smokeTest = args.Length == 2 && args[0] == "--ui-smoke";
        var arguments = Quote(Path.Combine(appDirectory, "NodePilot.dll"));
        if (smokeTest) arguments += " --ui-smoke " + Quote(Path.GetFullPath(args[1]));
        try
        {
            using (var app = Process.Start(new ProcessStartInfo(dotnet, arguments)
            {
                WorkingDirectory = appDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            }))
            {
                if (app == null) return 1;
                app.WaitForExit();
                if (app.ExitCode != 0 && !smokeTest)
                    MessageBox.Show("NodePilot n’a pas pu démarrer.", "NodePilot", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return app.ExitCode;
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show("Impossible de lancer le runtime .NET.", "NodePilot", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static string FindDotnet()
    {
        var roots = new List<string>();
        using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var key = machine.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64"))
        {
            var location = key == null ? null : key.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(location) && Path.IsPathRooted(location)) roots.Add(location);
        }
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"));
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var executable = Path.Combine(root, "dotnet.exe");
            var desktop = Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App");
            if (!File.Exists(executable) || !Directory.Exists(desktop)) continue;
            if (Directory.GetDirectories(desktop).Any(directory =>
            {
                Version version;
                return Version.TryParse(Path.GetFileName(directory), out version) && version.Major == 10;
            })) return executable;
        }
        return null;
    }

    private static string Quote(string file)
    {
        // Windows file names cannot contain quotes. A file argument must not end in a separator.
        return "\"" + file.TrimEnd('\\') + "\"";
    }
}
