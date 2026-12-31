namespace Podsvetka;

// Native UI so WebView2 itself can be installed from a clean Windows desktop.
internal sealed class ComponentWizard : Form
{
    private readonly Dictionary<Dependency, (CheckBox Choice, Label State)> items = new();
    private readonly Button install = new() { Text = "Установить выбранное", AutoSize = true, Padding = new(12,6,12,6) };
    private readonly Button exit = new() { Text = "Пропустить", AutoSize = true, Padding = new(12,6,12,6) };
    private readonly Label summary = new() { AutoSize = true, MaximumSize = new Size(630,0) };
    private readonly CancellationTokenSource stop = new();
    private bool busy;

    internal ComponentWizard()
    {
        Text = "Podsvetka 0.3.8 · Компоненты";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(705, 500);
        MinimumSize = new Size(570,430);
        BackColor = Color.FromArgb(22,24,29);
        ForeColor = Color.WhiteSmoke;
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(20), AutoScroll = true,
            ColumnCount = 2, AutoSize = false
        };
        table.ColumnStyles.Add(new(SizeType.Percent, 64));
        table.ColumnStyles.Add(new(SizeType.Percent, 36));
        Controls.Add(table);
        void Row(Control control)
        {
            control.Margin = new Padding(4,6,4,8);
            table.Controls.Add(control,0,table.RowCount++);
            table.SetColumnSpan(control,2);
        }
        Row(new Label { Text = "Подготовка компьютера", Font = new Font(Font.FontFamily, 16, FontStyle.Bold), AutoSize = true });
        Row(new Label { AutoSize = true, MaximumSize = new Size(630,0),
            Text = ".NET и библиотека датчиков уже включены. Отметьте нужные компоненты. Windows может запросить права администратора." });
        foreach (var package in Dependency.Catalog)
        {
            bool exists = Components.Ready(package.Id);
            bool repair = exists && package.Id == "fan" && !Components.Running("FanControl");
            var choice = new CheckBox { Text = repair ? "Переустановить Fan Control 291" : package.Title, AutoSize = true,
                Checked = !exists, Enabled = !exists || repair, Margin = new Padding(4,7,0,7) };
            var state = new Label { Text = exists ? "Обнаружено" : "Не установлено", AutoSize = true,
                MaximumSize = new Size(225,0), ForeColor = Color.FromArgb(82,223,190), Margin = new Padding(4,7,0,7) };
            table.Controls.Add(choice,0,table.RowCount);
            table.Controls.Add(state,1,table.RowCount++);
            items.Add(package,(choice,state));
        }
        summary.Text = "Загрузка с сайтов разработчиков. Устанавливая выбранное, вы принимаете условия соответствующих пакетов и источника WinGet. Драйвер PawnIO нужен для части датчиков. Настройки помпы и вентиляторов не изменяются установщиком.";
        Row(summary);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        foreach (var b in new[] {install,exit})
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = b == install ? Color.FromArgb(82,223,190) : Color.FromArgb(55,60,70);
            if (b == install) b.ForeColor = BackColor;
            buttons.Controls.Add(b);
        }
        Row(buttons);
        if (!items.Values.Any(v => v.Choice.Enabled)) { install.Visible=false; exit.Text="Готово"; }
        install.Click += Run;
        exit.Click += (_,_) => { if (!busy) Close(); else CancelQueue(); };
        FormClosing += (_,e) => { if (busy) { e.Cancel = true; CancelQueue(); } };
    }

    private void CancelQueue()
    {
        stop.Cancel();
        summary.Text = "Остановка очереди. Дождитесь окончания уже запущенной установки.";
    }

    private async void Run(object? sender, EventArgs args)
    {
        busy = true;
        install.Enabled = false;
        exit.Text = "Остановить очередь";
        bool restart = false, error = false;
        foreach (var (_, row) in items) row.Choice.Enabled = false;
        foreach (var (package, row) in items)
        {
            if (stop.IsCancellationRequested) break;
            if (!row.Choice.Checked) continue;
            try
            {
                bool repair = package.Id == "fan" && Components.Ready("fan");
                if (repair && Components.Running("FanControl"))
                {
                    error = true;
                    row.State.Text = "Fan Control запущен. Установка пропущена.";
                    continue;
                }
                if (!repair && Components.Ready(package.Id)) { row.State.Text = "Обнаружено"; continue; }
                row.State.Text = "Подключение…";
                int code = await Components.Install(package, text => row.State.Text = text, stop.Token);
                if (code == 3010) { restart = true; row.State.Text = "Нужна перезагрузка"; }
                else if ((!repair || code == 0) && Components.Ready(package.Id)) row.State.Text = "Готово";
                else { error = true; row.State.Text = code==0 ? "Не обнаружено" : $"Код установки {code}"; }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                error = true;
                row.State.ForeColor = Color.LightSalmon;
                row.State.Text = ex switch
                {
                    OperationCanceledException => stop.IsCancellationRequested ? "Отменено" : "Истекло время",
                    System.ComponentModel.Win32Exception { NativeErrorCode: 1223 } => "Отменено в Windows",
                    HttpRequestException http => $"Ошибка загрузки {http.StatusCode}",
                    _ => ex.Message
                };
            }
        }
        busy = false;
        summary.Text = restart ? "Перезагрузите компьютер после завершения." :
            error || stop.IsCancellationRequested ? "Часть компонентов недоступна. Повторить можно через «Компоненты» или меню «Пуск»." :
            "Готово. Для подключения подсветки откройте «Подсветка», для настройки профилей — «Охлаждение».";
        exit.Text = Components.WebViewReady() ? "Продолжить" : "Закрыть";
        install.Visible = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) stop.Dispose();
        base.Dispose(disposing);
    }
}
