using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Podsvetka;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["--sensors", var key] && Guid.TryParseExact(key, "N", out _))
        {
            SensorWorker.Run(key);
            return;
        }
        using var guard = new Mutex(true, @"Local\PodsvetkaDesktop", out bool first);
        if (!first) { MessageBox.Show("Podsvetka уже запущена. Проверьте значок в трее."); return; }
        ApplicationConfiguration.Initialize();
        if (args.Contains("--setup") || !Components.WebViewReady())
        {
            using var setup = new ComponentWizard();
            setup.ShowDialog();
            if (!Components.WebViewReady()) return;
        }
        Application.Run(new Dashboard());
    }
}

internal sealed partial class Dashboard : Form
{
    private const string Home = "https://podsvetka.example/index.html";
    private readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(14,15,18) };
    private readonly SystemLoad systemLoad = new();
    private readonly Telemetry telemetry = new();
    private readonly NotifyIcon tray = new();
    private readonly ContextMenuStrip menu = new();
    private readonly ToolStripMenuItem info = new("Симуляция") { Enabled = false };
    private readonly ToolStripMenuItem lights = new("Подсветка");
    private readonly ToolStripMenuItem[] profiles;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private bool monitoring, fullscreen;
    private CancellationTokenSource? sensorSession;


    public Dashboard()
    {
        Text = "Podsvetka 0.3.6";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(980, 680);
        ClientSize = new Size(1360, 865);
        var bounds = Screen.PrimaryScreen?.WorkingArea;
        if (bounds.HasValue && (Width > bounds.Value.Width || Height > bounds.Value.Height))
            WindowState = FormWindowState.Maximized;
        Controls.Add(web);
        menu.Items.Add(info);
        menu.Items.Add(new ToolStripSeparator());
        profiles = new[] { "Тихий", "Баланс", "Игры", "Ночной" }.Select((label,index) =>
            new ToolStripMenuItem(label, null, (_,_) => Send(new { type = "profile", index }))).ToArray();
        menu.Items.AddRange(profiles);
        lights.Click += (_,_) => Send(new { type = "light" });
        menu.Items.Add(lights);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Открыть", null, (_,_) => Restore());
        menu.Items.Add("Выход", null, (_,_) => Close());
        tray.ContextMenuStrip = menu;
        tray.Icon = Icon;
        tray.Text = Text;
        tray.MouseClick += (_,e) => { if (e.Button == MouseButtons.Left) Restore(); };
        Resize += (_,_) => { if (tray.Visible && WindowState == FormWindowState.Minimized) Hide(); };
        timer.Tick += Poll;
        Shown += Start;
    }

    private async void Start(object? sender, EventArgs args)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                      "Podsvetka", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: folder);
            await web.EnsureCoreWebView2Async(env);
            var core = web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("podsvetka.example",
                Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.Deny);
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.NavigationStarting += (_,e) => e.Cancel = e.Uri != Home;
            core.NewWindowRequested += (_,e) => e.Handled = true;
            core.WebMessageReceived += Receive;
            core.Navigate(Home);
            tray.Visible = true;
            timer.Start();
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            MessageBox.Show("Не удалось открыть интерфейс. Проверьте Microsoft Edge WebView2 Runtime.\n"+ex.Message, Text);
            Close();
        }
    }

    private void Restore()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void Send(object message)
    {
        if (!IsDisposed && !Disposing && web.CoreWebView2?.Source == Home)
            web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    private void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (args.Source != Home) return;
        using var doc = JsonDocument.Parse(args.WebMessageAsJson);
        var msg = doc.RootElement;
        switch (msg.GetProperty("type").GetString())
        {
            case "components":
                BeginInvoke(ManageComponents);
                break;
            case "openRgb":
                BeginInvoke(StartRgb);
                break;
            case "sensorAccess":
                BeginInvoke(() => { if (monitoring) StartSensors(true); });
                break;
            case "hardware":
                DiscoverHardware();
                break;
            case "rgbScan": case "rgbApply": case "rgbCheck":
                RgbCommand(msg.GetProperty("type").GetString()!, msg);
                break;
            case "fanFolder": case "fanGenerate": case "fanAuto": case "fanAutoStop": case "fanChoose": case "fanOpen": case "fanRefresh":
            case "fanConnect": case "fanBind": case "fanClear": case "fanApply":
                var action = msg.GetProperty("type").GetString()!;
                int profile = msg.GetProperty("index").GetInt32();
                // Modal dialogs must run after WebView2 has returned from its callback.
                string? choice = msg.TryGetProperty("choice", out var selected) ? selected.GetString() : null;
                string? curves = msg.TryGetProperty("curves", out var graph) ? graph.GetRawText() : null;
                BeginInvoke(() => FanCommand(action, profile, choice, curves));
                break;
            case "record":
            case "stop":
                try
                {
                    if (msg.TryGetProperty("csv", out _)) telemetry.Append(msg);
                    else telemetry.Dispose();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Send(new { type = "logError" });
                }
                break;
            case "source":
                monitoring = msg.GetProperty("live").GetBoolean();
                StartSensors(false);
                DisconnectRgb();
                break;
            case "status":
                var active = msg.GetProperty("profile").GetInt32();
                for (int i=0; i<profiles.Length; i++) profiles[i].Checked = i == active;
                lights.Checked = msg.GetProperty("light").GetBoolean();
                string mode = msg.GetProperty("live").GetBoolean() ? "ПК" : "Симуляция";
                info.Text = tray.Text = $"{mode} · CPU {msg.GetProperty("cpu")}° · GPU {msg.GetProperty("gpu")}°";
                break;
        }
    }

    private void Poll(object? sender, EventArgs args)
    {
        var active = IsFullscreen();
        if (fullscreen != active)
        {
            fullscreen = active;
            Send(new { type = "fullscreen", active });
        }
        if (!monitoring) return;
        if (fanProfiles.Tick() is object result) Send(result);
        Send(systemLoad.Read());
    }

    private async void StartSensors(bool elevated)
    {
        if (fanProfiles.StopAuto() is object stopped) Send(stopped);
        sensorSession?.Cancel();
        if (!monitoring) return;
        using var session = new CancellationTokenSource();
        sensorSession = session;
        try
        {
            await SensorWorker.Receive(elevated, reading =>
            {
                if (session.IsCancellationRequested) return;
                fanProfiles.Reading(reading);
                Send(reading);
            }, session.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.ComponentModel.Win32Exception
            or InvalidOperationException or UnauthorizedAccessException or JsonException)
        {
            if (session.IsCancellationRequested) return;
            if (elevated) {
                Send(new { type = "accessError" });
                StartSensors(false);
                return;
            }
            Send(new { type = "sensorError", reason = "Датчики не отвечают. Проверьте PawnIO в разделе «Компоненты»." });
        }
        finally { if (sensorSession == session) sensorSession = null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect bounds);

    private bool IsFullscreen()
    {
        var window = GetForegroundWindow();
        if (window == Handle || window == IntPtr.Zero || window == GetShellWindow() ||
            !GetWindowRect(window, out var r)) return false;
        var screen = Screen.FromHandle(window).Bounds;
        return r.Left <= screen.Left && r.Top <= screen.Top && r.Right >= screen.Right && r.Bottom >= screen.Bottom;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            sensorSession?.Cancel();
            timer.Dispose();
            DisconnectRgb();
            try { telemetry.Dispose(); }
            catch (IOException ex) { MessageBox.Show(ex.Message, "Ошибка сохранения CSV"); }
            tray.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }
}
