using System.Management;
using System.Net.Sockets;
using System.Text.Json;

namespace Podsvetka;

internal sealed partial class Dashboard
{
    private readonly FanProfiles fanProfiles = new();
    private OpenRgb? rgb;
    private bool rgbBusy;
    private int rgbGeneration;
    private bool configuring;

    private void ManageComponents()
    {
        if (configuring) return;
        configuring = true;
        try
        {
            sensorSession?.Cancel();
            using var wizard = new ComponentWizard();
            wizard.ShowDialog(this);
            if (!IsDisposed && monitoring)
            {
                DiscoverHardware();
                StartSensors(false);
                Send(new { type = "configured" });
            }
        }
        finally { configuring = false; }
    }

    private void StartRgb()
    {
        if (!monitoring || configuring) return;
        if (Components.Running("OpenRGB"))
        {
            Send(new { type = "rgbError", reason = "OpenRGB уже запущен. В нём выберите SDK Server → Start Server и повторите поиск." });
            return;
        }
        var path = Components.Find("OpenRGB");
        if (path == null)
        {
            Send(new { type = "rgbError", reason = "OpenRGB не найден. Откройте «Компоненты»." });
            return;
        }
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
            {
                WorkingDirectory = Path.GetDirectoryName(path)!,
                Arguments = "--gui --server --server-host 127.0.0.1 --server-port 6742 --noautoconnect",
                UseShellExecute = true
            });
            Send(new { type = "rgbStarting" });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Send(new { type = "rgbError", reason = "Не удалось запустить OpenRGB. " + e.Message });
        }
    }

    private async void DiscoverHardware()
    {
        Send(fanProfiles.Status());
        Send(new { type = "packages", rgb = Components.Ready("rgb"), pawn = Components.Ready("pawn") });
        var machine = await Task.Run(() => new
        {
            type = "machine",
            board = QueryNames("Win32_BaseBoard", "Product"),
            gpu = QueryNames("Win32_VideoController", "Name"),
            cpu = QueryNames("Win32_Processor", "Name")
        });
        Send(machine);
    }

    private static string QueryNames(string table, string key)
    {
        try
        {
            using var query = new ManagementObjectSearcher($"SELECT {key} FROM {table}");
            query.Options.Timeout = TimeSpan.FromSeconds(3);
            using var rows = query.Get();
            return string.Join(", ", rows.Cast<ManagementObject>().Select(row =>
            {
                using (row) return row[key]?.ToString()?.Trim();
            }).Distinct());
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException
            or System.Runtime.InteropServices.COMException or TimeoutException) { return ""; }
    }

    private async void FanCommand(string action, int index, string? choice, string? curves)
    {
        if (!monitoring) return;
        try
        {
            var request = fanProfiles.Handle(this, action, index, choice, curves);
            if (!request.IsCompleted) Send(fanProfiles.Status("Проверяю окно Fan Control…"));
            var result = await request;
            if (monitoring && result != null) Send(result);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException
                or IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            Send(fanProfiles.Status("Ошибка Fan Control. " + e.Message));
        }
    }

    private void DisconnectRgb()
    {
        rgbGeneration++;
        rgb?.Dispose();
        rgb = null;
        rgbBusy = false;
    }

    private async void RgbCommand(string action, JsonElement message)
    {
        if (!monitoring) return;
        if (action == "rgbScan") DisconnectRgb();
        if (rgbBusy) return;
        rgbBusy = true;
        int session = rgbGeneration;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(action == "rgbScan" ? 7 : 3));
        try
        {
            if (action == "rgbScan")
            {
                rgb = new OpenRgb();
                var devices = await rgb.Discover(timeout.Token);
                if (session == rgbGeneration)
                    Send(new { type = "rgbDevices", devices = devices.Select(d => new { d.name, d.kind, d.zones, animated = d.Animated, mode = d.Mode?.Name }) });
                return;
            }
            if (rgb == null) throw new InvalidDataException("Сначала выполните поиск OpenRGB.");
            if (action == "rgbCheck") await rgb.Check(timeout.Token);
            else
            {
                int[][] colors = message.GetProperty("colors").Deserialize<int[][]>() ?? [];
                await rgb.Apply(colors, message.GetProperty("verify").GetBoolean(), timeout.Token,
                    message.TryGetProperty("waveDepth", out var depth) ? depth.GetInt32() : 0,
                    message.TryGetProperty("wavePhase", out var phase) ? phase.GetDouble() : 0);
            }
            if (session == rgbGeneration) Send(new { type = "rgbAck", action });
        }
        catch (Exception e) when (e is IOException or SocketException or InvalidDataException
            or OperationCanceledException or ObjectDisposedException or JsonException)
        {
            if (session != rgbGeneration) return;
            DisconnectRgb();
            string reason = e switch
            {
                InvalidDataException => e.Message,
                OperationCanceledException => "OpenRGB не ответил вовремя.",
                _ => "Нет связи с OpenRGB. Запустите SDK Server на этом ПК, порт 6742."
            };
            Send(new { type = "rgbError", reason });
        }
        finally { if (session == rgbGeneration) rgbBusy = false; }
    }
}
