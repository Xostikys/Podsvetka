using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Podsvetka;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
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
    private bool monitoring, busy, fullscreen;
    private int generation;

    public Dashboard()
    {
        Text = "Podsvetka 0.2";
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
            case "hardware":
                DiscoverHardware();
                break;
            case "rgbScan": case "rgbApply": case "rgbCheck":
                RgbCommand(msg.GetProperty("type").GetString()!, msg);
                break;
            case "fanConnect": case "fanBind": case "fanClear": case "fanApply":
                var action = msg.GetProperty("type").GetString()!;
                int profile = msg.GetProperty("index").GetInt32();
                // Modal dialogs must run after WebView2 has returned from its callback.
                BeginInvoke(() => FanCommand(action, profile));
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
                generation++;
                monitoring = msg.GetProperty("live").GetBoolean();
                wmiError = null;
                DisconnectRgb();
                break;
            case "status":
                var active = msg.GetProperty("profile").GetInt32();
                for (int i=0; i<profiles.Length; i++) profiles[i].Checked = i == active;
                lights.Checked = msg.GetProperty("light").GetBoolean();
                string mode = msg.GetProperty("live").GetBoolean() ? "WMI" : "Симуляция";
                info.Text = tray.Text = $"{mode} · CPU {msg.GetProperty("cpu")}° · GPU {msg.GetProperty("gpu")}°";
                break;
        }
    }

    private async void Poll(object? sender, EventArgs args)
    {
        var active = IsFullscreen();
        if (fullscreen != active)
        {
            fullscreen = active;
            Send(new { type = "fullscreen", active });
        }
        if (!monitoring) return;
        Send(systemLoad.Read());
        if (busy) return;
        var request = generation;
        busy = true;
        try
        {
            var result = await Task.Run(Sensors.Read);
            if (request == generation)
            {
                wmiError = null;
                Send(result);
            }
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or COMException
                                    or UnauthorizedAccessException or TimeoutException)
        {
            if (request != generation) return;
            string reason = ex is UnauthorizedAccessException or System.Management.ManagementException { ErrorCode: System.Management.ManagementStatus.AccessDenied }
                ? "Нет доступа к WMI LibreHardwareMonitor."
                : "Нет датчиков WMI. Запустите LibreHardwareMonitor с поддержкой WMI.";
            if (wmiError != reason) Send(new { type = "wmiError", reason });
            wmiError = reason;
        }
        finally { busy = false; }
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
