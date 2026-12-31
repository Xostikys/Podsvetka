using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Podsvetka;

// The WebView never supplies executable paths, filenames or command lines.
internal sealed class FanProfiles
{
    private readonly string directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Podsvetka");
    private string? executable;
    private string?[] files = new string?[4];

    private FanAutomation? automation;
    private long lastReading;
    private JsonElement latest;
    private float? cpu, gpu;
    private bool Ready => files[1] is string normal && files[2] is string high &&
        !string.Equals(normal, high, StringComparison.OrdinalIgnoreCase) && Valid(normal) && Valid(high);

    internal void Reading(JsonElement reading)
    {
        latest = reading.Clone();
        var temps = reading.GetProperty("temps");
        cpu = temps[0].ValueKind == JsonValueKind.Number ? temps[0].GetSingle() : null;
        gpu = temps[1].ValueKind == JsonValueKind.Number ? temps[1].GetSingle() : null;
        lastReading = Environment.TickCount64;
    }

    private bool Fresh(bool gpuOnly) => Environment.TickCount64 - lastReading < 3500 &&
        FanAutomation.Valid(gpu) && (gpuOnly || FanAutomation.Valid(cpu));

    private bool CanGenerate => Environment.TickCount64 - lastReading < 3500 && FanAutomation.Valid(cpu);

    internal object? Tick()
    {
        if (automation == null) return null;
        if (!Fresh(automation.GpuOnly)) return StopAuto();
        int? target = automation.Next(cpu, gpu, Environment.TickCount64);
        if (!target.HasValue) return null;
        if (!Ready) return StopAuto();
        return RequestProfile(target.Value);
    }

    internal object? StopAuto()
    {
        if (automation == null) return null;
        automation = null;
        // Best effort only. Never infer actual PWM from a process launch.
        if (files[2] is string high && Valid(high))
            return RequestProfile(2, "Авто остановлено. ");
        return Status("Авто остановлено. Профиль «Игры» недоступен. Проверьте охлаждение.");
    }

    private object RequestProfile(int index, string prefix = "")
    {
        string config = files[index]!;
        try
        {
            using var process = Process.Start(Command(executable!, config));
            if (process != null)
                return Status(prefix + $"Запрос для {Path.GetFileName(config)} отправлен. Проверьте профиль и обороты в Fan Control.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
                or IOException or UnauthorizedAccessException or ArgumentException) { }
        automation = null;
        return Status("Не удалось запустить Fan Control. Авто выключено. Проверьте охлаждение.");
    }

    internal FanProfiles()
    {
        try
        {
            string path = Path.Combine(directory, "profiles.json");
            if (File.Exists(path) && JsonSerializer.Deserialize<string?[]>(File.ReadAllText(path)) is {Length: 4} saved)
                files = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private static string? Running()
    {
        foreach (var process in Process.GetProcessesByName("FanControl"))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is string path &&
                        string.Equals(Path.GetFileName(path), "FanControl.exe", StringComparison.OrdinalIgnoreCase))
                        return path;
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
        return null;
    }

    internal object Status(string? note = null) => new
    {
        type = "fans",
        enabled = executable != null,
        ready = Ready,
        auto = automation != null,
        threshold = automation?.Threshold,
        gpuOnly = automation?.GpuOnly,
        requested = automation?.Current,
        found = executable != null || Components.Ready("fan"),
        options = Available().Select(Path.GetFileName).ToArray(),
        names = files.Select(f => Path.GetFileName(f)).ToArray(),
        note
    };

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr handle, int command);

    private static bool ShowExisting()
    {
        bool found = false;
        foreach (var process in Process.GetProcessesByName("FanControl"))
        {
            using (process)
            {
                try
                {
                    if (found || process.MainWindowHandle == IntPtr.Zero) continue;
                    ShowWindowAsync(process.MainWindowHandle, 9);
                    SetForegroundWindow(process.MainWindowHandle);
                    found = true;
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return found;
    }

    private int revision;
    private async Task<object?> OpenWindow(string path, string hint)
    {
        int request = revision;
        if (!ShowExisting())
        {
            using var started = Process.Start(new ProcessStartInfo(path,"-w")
            {
                WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Normal
            });
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(500);
                if (request != revision || path != executable) return null;
                if (ShowExisting()) return Status("Окно Fan Control найдено. " + hint);
            }
            string code = started is { HasExited: true } ? $" Код выхода 0x{started.ExitCode:X8}." : "";
            return Status(Components.Running("FanControl")
                ? "Процесс Fan Control есть, окно не найдено. Проверьте скрытые значки в трее и запросы Windows."
                : "Fan Control не запущен." + code + " В «Компонентах» доступна переустановка Fan Control. Проверьте log.txt в папке программы.");
        }
        return Status("Окно Fan Control найдено. " + hint);
    }

    internal async Task<object?> Handle(Form owner, string action, int index, string? choice, string? curves)
    {
        revision++;
        if (index is < 0 or > 3) return Status("Неизвестный профиль.");
        if (action == "fanAutoStop") {
            automation = null;
            return Status("Авто выключено. Последняя кривая продолжает работать в Fan Control.");
        }
        if (automation != null && action != "fanRefresh")
            return Status("Сначала отключите автоматическое переключение профилей.");
        if (action == "fanConnect")
        {
            if (executable != null)
            {
                executable = null;
                return Status("Связь отключена. Fan Control продолжает работу.");
            }
            string? path = Components.Find("FanControl") ?? Running();
            if (path == null)
            {
                using var dialog = new OpenFileDialog
                {
                    Title = "Выберите установленный FanControl.exe (Rem0o)",
                    Filter = "Fan Control|FanControl.exe", CheckFileExists = true
                };
                if (dialog.ShowDialog(owner) != DialogResult.OK) return Status();
                path = dialog.FileName;
            }
            if (!string.Equals(Path.GetFileName(path), "FanControl.exe", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(@"\\"))
                return Status("Укажите локальный FanControl.exe.");
            if (MessageBox.Show(owner,
                $"Разрешить запуск {path} для переключения профилей охлаждения до выхода из Podsvetka?\n\nИспользуйте только проверенные настройки этого ПК. Кривые симуляции не передаются.",
                "Подключить Fan Control", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                executable = path;
            return Status();
        }
        if (executable == null) return Status("Сначала подключите Fan Control.");
        if (action == "fanGenerate")
        {
            if (!CanGenerate) return Status("Для создания профилей включите датчик CPU на обзоре.");
            var bases = Available().Where(f => !Path.GetFileName(f).StartsWith("Podsvetka-", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc).ToArray();
            if (bases.Length == 0)
            {
                return await OpenWindow(executable, "Нет исходной конфигурации. Сопоставьте и откалибруйте только вентиляторы, сохраните конфигурацию и повторите создание.");
            }
            try { return Generate(owner, bases[0], choice, FanPresetBuilder.ParseDrafts(curves ?? "null")); }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or InvalidOperationException
                or KeyNotFoundException or FormatException or OverflowException or ArgumentException)
            {
                return Status(ex is InvalidDataException ? ex.Message :
                    "Не удалось проверить конфигурацию. Откройте и сохраните её в Fan Control 291, проверьте датчики и калибровку.");
            }
            catch (UnauthorizedAccessException)
            {
                return Status("Нет прав на создание файлов рядом с конфигурацией. Проверьте права на папку Configurations.");
            }
        }
        if (action == "fanAuto")
        {
            if (!Ready) return Status("Выберите разные проверенные конфигурации для «Баланс» и «Игры».");
            if (!int.TryParse(choice, out int limit) || limit is < 45 or > 75 || index > 1)
                return Status("Проверьте порог температуры.");
            bool gpuOnly = index == 1;
            if (!Fresh(gpuOnly)) return Status("Нет свежих температур. Проверьте датчики или источник.");
            var prompt = $"При {limit} °C или потере данных будет запрошен профиль «Игры» ({Path.GetFileName(files[2])}). " +
                $"При остывании — «Баланс» ({Path.GetFileName(files[1])}).\n\n" +
                (gpuOnly ? "Учитывается только GPU. Охлаждение CPU должно работать самостоятельно.\n" : "") +
                "Обе кривые должны самостоятельно защищать ПК при любой нагрузке. «Игры» должен обеспечивать усиленное охлаждение. Вы проверили их на этом ПК?";
            if (MessageBox.Show(owner,prompt,"Автоматическое охлаждение",MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return Status();
            if (!Fresh(gpuOnly)) return Status("Датчики недоступны.");
            automation = new FanAutomation(limit, gpuOnly);
            return Tick() ?? Status();
        }
        if (action == "fanOpen") return await OpenWindow(executable, "После сохранения нажмите «Обновить список».");
        if (action == "fanFolder")
        {
            using var explorer = Process.Start(new ProcessStartInfo(Path.GetDirectoryName(executable)!) { UseShellExecute = true });
            return Status("Проверьте запуск FanControl.exe и файл log.txt в этой папке.");
        }
        if (action == "fanRefresh") return Status();
        if (action is "fanBind" or "fanClear" or "fanChoose")
        {
            string? file = null;
            if (action == "fanChoose")
            {
                file = Available().FirstOrDefault(f => Path.GetFileName(f) == choice);
                if (file == null) return Status("Файл изменился. Обновите список.");
            }
            if (action == "fanBind")
            {
                using var dialog = new OpenFileDialog
                {
                    Title = "Выберите проверенный профиль из Configurations этого Fan Control",
                    InitialDirectory = Path.Combine(Path.GetDirectoryName(executable)!, "Configurations"),
                    Filter = "Конфигурация Fan Control|*.json", CheckFileExists = true
                };
                if (dialog.ShowDialog(owner) != DialogResult.OK) return Status();
                file = dialog.FileName;
                if (!Valid(file)) return Status("Выберите JSON с уникальным именем в Configurations установленного Fan Control.");
            }
            var updated = (string?[])files.Clone();
            updated[index] = file;
            Bind(updated);
            return Status("Привязка сохранена. Для применения нажмите профиль вверху.");
        }
        if (action != "fanApply" || files[index] is not string config || !Valid(config))
            return Status("Нет доступной конфигурации для этого профиля. Обороты не менялись.");
        return RequestProfile(index);
    }

    private void Bind(string?[] updated)
    {
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(updated));
            File.Move(temp, Path.Combine(directory, "profiles.json"), true);
            files = updated;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private object Generate(Form owner, string template, string? pump, FanPresetBuilder.DraftSet drafts)
    {
        if (new FileInfo(template).Length > 4_000_000) throw new InvalidDataException("Слишком большой файл конфигурации.");
        string json = File.ReadAllText(template);
        var builder = new FanPresetBuilder(json, latest, pump);
        if (builder.Channels.Count == 0)
            return Status("Нет подходящих каналов в " + Path.GetFileName(template) +
                ". Проверьте пары датчик–регулятор, калибровку и RPM в Fan Control. Помпы и ручное управление исключены.");
        if (drafts.selected.Length > 0 && !builder.Channels.Any(c => c.Fan == drafts.selected))
            return Status("Выбранный вентилятор не найден среди откалиброванных каналов. Проверьте привязку RPM в Fan Control.");
        using var dialog = new Form {
            Text = "Создание профилей охлаждения", ClientSize = new Size(630, 405),
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false, AutoScaleMode = AutoScaleMode.Dpi
        };
        var list = new CheckedListBox { Left = 18, Top = 105, Width = 590, Height = 145, CheckOnClick = true };
        foreach (var channel in builder.Channels)
        {
            string type = drafts.individual.ContainsKey(channel.Fan) ? "своя" : "общая";
            list.Items.Add($"{channel.Label} · {type} · от {channel.Floor}%", channel.Fan == drafts.selected);
        }
        var ok = new Button { Left = 310, Top = 350, Width = 180, Height = 36,
            Text = "Создать 4 профиля", DialogResult = DialogResult.OK, Enabled = list.CheckedItems.Count > 0 };
        var cancel = new Button { Left = 504, Top = 350, Width = 100, Height = 36, Text = "Отмена", DialogResult = DialogResult.Cancel };
        list.ItemCheck += (_, e) => ok.Enabled = list.CheckedItems.Count + (e.NewValue == CheckState.Checked ? 1 : -1) > 0;
        dialog.CancelButton = cancel;
        dialog.Controls.AddRange([
            new Label { Left = 18, Top = 18, Width = 590, Height = 85, UseMnemonic = false,
                Text = $"Основа — {Path.GetFileName(template)}. Датчик — {builder.SensorLabel}.\nОтметьте только проверенные вентиляторы платы. Не выбирайте помпу или неизвестные разъёмы. Настройки остальных каналов берутся из исходного файла." },
            list, ok, cancel,
            new Label { Left = 18, Top = 258, Width = 590, Height = 85,
                Text = "Подготовим новые файлы и заменим привязки четырёх кнопок. Исходные файлы сохранятся. Профили не включатся автоматически. Перед включением авто проверьте кривые и обороты в Fan Control." }
        ]);
        if (dialog.ShowDialog(owner) != DialogResult.OK) return Status("Создание отменено.");
        int[] selected = list.CheckedIndices.Cast<int>().Select(i => builder.Channels[i].Index).ToArray();
        if (!CanGenerate || !Valid(template) || File.ReadAllText(template) != json)
            return Status("Изменились датчики или исходный файл. Повторите создание.");
        var current = new FanPresetBuilder(json, latest, pump);
        if (current.SensorLabel != builder.SensorLabel ||
            !current.Channels.Select(c => c.Index).ToHashSet().IsSupersetOf(selected))
            return Status("Изменились датчики или исходный файл. Повторите создание.");
        current.Write(Path.GetDirectoryName(template)!, selected, drafts, paths =>
        {
            if (!paths.All(Valid)) throw new InvalidDataException("Не удалось проверить новые файлы.");
            Bind(paths);
        });
        return Status("Четыре профиля созданы и назначены. Проверьте кривые и обороты в Fan Control до включения авто.");
    }

    private string[] Roots()
    {
        return [
            Path.GetDirectoryName(executable!)!,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FanControl"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FanControl"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FanControl")
        ];
    }

    private string[] Available()
    {
        if (executable == null) return [];
        var candidates = new List<string>();
        foreach (var root in Roots())
        {
            try { candidates.AddRange(Directory.GetFiles(Path.Combine(root, "Configurations"), "*.json")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return candidates.Distinct(StringComparer.OrdinalIgnoreCase).Where(Valid)
            .OrderBy(Path.GetFileName).ToArray();
    }

    // Fan Control resolves -c by filename. Reject ambiguous matches and unrelated folders.
    private bool Valid(string file)
    {
        if (executable == null || !Path.IsPathFullyQualified(file) || !File.Exists(file) ||
            file.StartsWith(@"\\") || Path.GetFileName(file).StartsWith('-') ||
            !Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase)) return false;
        var matches = Roots().Select(root => Path.Combine(root, "Configurations", Path.GetFileName(file)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToArray();
        return matches.Length == 1 && string.Equals(matches[0], file, StringComparison.OrdinalIgnoreCase);
    }

    internal static ProcessStartInfo Command(string exe, string config)
    {
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = true
        };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(Path.GetFileName(config));
        return start;
    }
}
