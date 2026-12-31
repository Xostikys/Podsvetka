using System.Diagnostics;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;

namespace Podsvetka;

internal static class Components
{
    internal static bool WebViewReady()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (WebView2RuntimeNotFoundException) { return false; }
    }

    private static bool RegistryEntry(string path, string value = "DisplayVersion")
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key?.GetValue(value) != null;
    }

    internal static bool Ready(string id) => id switch
    {
        "web" => WebViewReady(),
        "vc" => Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64")?.GetValue("Installed") is 1,
        "pawn" => RegistryEntry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO") ||
                  RegistryEntry(@"SYSTEM\CurrentControlSet\Services\PawnIO", "ImagePath"),
        "rgb" => Find("OpenRGB") != null || Running("OpenRGB"),
        "fan" => Find("FanControl") != null || Running("FanControl"),
        _ => false
    };

    internal static bool Running(string name)
    {
        var processes = Process.GetProcessesByName(name);
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }

    internal static string? Find(string name)
    {
        string[] dirs = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")];
        string[] folders = name == "FanControl" ? ["FanControl", "Fan Control"] : ["OpenRGB"];
        foreach (var dir in dirs)
        foreach (var folder in folders)
        {
            string path = Path.Combine(dir, folder, name + ".exe");
            if (File.Exists(path)) return path;
        }
        // Support a custom installation path from the registered Windows installer.
        string key = name == "FanControl" ? "{141A88F8-31AC-49EA-B428-2BE8C19DED83}_is1" :
            "{F489BC39-265B-4B86-9D77-DD7AE4843A63}";
        foreach (string prefix in new[] { @"SOFTWARE", @"SOFTWARE\WOW6432Node" })
        {
            using var item = Registry.LocalMachine.OpenSubKey(prefix + @"\Microsoft\Windows\CurrentVersion\Uninstall\" + key);
            if (item?.GetValue("InstallLocation") is string location &&
                Path.IsPathFullyQualified(location) && !location.StartsWith(@"\\"))
            {
                string path = Path.Combine(location, name + ".exe");
                if (File.Exists(path)) return path;
            }
        }
        return null;
    }

    internal static async Task<int> Install(Dependency package, Action<string> progress, CancellationToken token)
    {
        string winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "winget.exe");
        if (package.Id is "web" or "vc" && File.Exists(winget))
        {
            string id = package.Id == "web" ? "Microsoft.EdgeWebView2Runtime" : "Microsoft.VCRedist.2015+.x64";
            var start = new ProcessStartInfo(winget)
            {
                UseShellExecute = false, CreateNoWindow = true,
                Arguments = $"install --source winget --id {id} --exact --silent --no-upgrade --disable-interactivity --accept-package-agreements --accept-source-agreements"
            };
            try
            {
                progress("Установка через WinGet");
                using var process = Process.Start(start);
                if (process != null)
                {
                    await process.WaitForExitAsync();
                    if (process.ExitCode is 0 or 3010 || Ready(package.Id)) return process.ExitCode;
                }
            }
            catch (System.ComponentModel.Win32Exception) { /* Use the pinned Microsoft installer below. */ }
        }
        token.ThrowIfCancellationRequested();
        return await package.Install(progress, token);
    }
}
