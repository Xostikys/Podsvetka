using System.Diagnostics;
using System.Security.Cryptography;

namespace Podsvetka;

// The catalog only allows pinned upstream Windows x64 installers.
// Sources: Microsoft WinGet manifests and the publishers' GitHub release digests.
internal record Dependency(string Id, string Title, string Url, string Sha256, string Args)
{
    internal static readonly Dependency[] Catalog =
    [
        new("web", "Microsoft WebView2 · интерфейс",
            "https://msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/d12b912b-206f-4527-a4ae-0133f69b69e6/MicrosoftEdgeWebView2RuntimeInstallerX64.exe",
            "6CC7C2C8B4B220AAC1D593AA80B1BEC425933CFC5C57F2A0156409FC13580E01", "/silent /install"),
        new("vc", "Microsoft Visual C++ x64 · для OpenRGB",
            "https://download.visualstudio.microsoft.com/download/pr/78d061c5-9ef3-42ab-98ed-3309d1095dc4/9C02C9ED120F671B900E6B9471D890E3B2414117A7E53F4AE2E855466FA2B7C9/VC_redist.x64.exe",
            "9C02C9ED120F671B900E6B9471D890E3B2414117A7E53F4AE2E855466FA2B7C9", "/install /passive /norestart"),
        new("pawn", "PawnIO 2.2 · драйвер доступа к датчикам и RGB",
            "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe",
            "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032", "-install -silent"),
        new("rgb", "OpenRGB 1.1 · подсветка",
            "https://github.com/CalcProgrammer1/OpenRGB/releases/download/release_1.1/OpenRGB_1.1_Windows_64_8e16de2.msi",
            "A4CE48A5E1532750AD4F5248424D42F7F2C710775CEE88DB070CCDB63C549CAA", "/passive /norestart"),
        new("fan", "Fan Control 291 · охлаждение",
            "https://github.com/Rem0o/FanControl.Releases/releases/download/V291/FanControl_291_net_4_8_Installer.exe",
            "191E5CBA7F5F9670614E67186C85E1698C7810D8ADC6804BE328A5CFF478F8F2",
            "/SILENT /NORESTART /NOCLOSEAPPLICATIONS /NORESTARTAPPLICATIONS")
    ];

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    internal async Task Verify(Stream file, CancellationToken token)
    {
        byte[] actual = await SHA256.HashDataAsync(file, token);
        if (!actual.SequenceEqual(Convert.FromHexString(Sha256)))
            throw new InvalidDataException("Не совпала контрольная сумма. Запуск заблокирован.");
    }

    internal async Task<int> Install(Action<string> progress, CancellationToken token)
    {
        var temp = Directory.CreateTempSubdirectory("Podsvetka-");
        string path = Path.Combine(temp.FullName, Path.GetFileName(new Uri(Url).LocalPath));
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            using var response = await Http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            await using (var input = await response.Content.ReadAsStreamAsync(timeout.Token))
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                byte[] buffer = new byte[65536];
                int n;
                long last = -1;
                while ((n = await input.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0,n), timeout.Token);
                    if (output.Length > 512L*1024*1024) throw new InvalidDataException("Слишком большой файл.");
                    long mb = output.Length / 1048576;
                    if (last != mb) { last = mb; progress($"Загружено {mb} МБ"); }
                }
            }
            progress("Проверка SHA-256");
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            await Verify(file, token);
            token.ThrowIfCancellationRequested();
            progress("Установка…");
            bool msi = path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);
            var info = new ProcessStartInfo(msi ? Path.Combine(Environment.SystemDirectory,"msiexec.exe") : path)
            {
                UseShellExecute = true,
                WorkingDirectory = temp.FullName,
                Arguments = msi ? $"/i \"{path}\" {Args}" : Args,
                Verb = Id == "web" ? "open" : "runas"
            };
            using var process = Process.Start(info) ?? throw new IOException("Не удалось запустить установщик.");
            // Never interrupt an MSI or driver operation already in progress.
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        finally
        {
            try { File.Delete(path); temp.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
