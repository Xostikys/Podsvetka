using System.Diagnostics;
using System.Text.Json;

namespace Podsvetka;

// The WebView never supplies executable paths, filenames or command lines.
internal sealed class FanProfiles
{
    private readonly string directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Podsvetka");
    private string? executable;
    private string?[] files = new string?[4];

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
        found = executable != null || Running() != null,
        names = files.Select(f => Path.GetFileName(f)).ToArray(),
        note
    };

    internal object Handle(Form owner, string action, int index)
    {
        if (index is < 0 or > 3) return Status("Неизвестный профиль.");
        if (action == "fanConnect")
        {
            if (executable != null)
            {
                executable = null;
                return Status("Связь отключена. Fan Control продолжает работу.");
            }
            string? path = Running();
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
        if (action is "fanBind" or "fanClear")
        {
            string? file = null;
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
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "profiles.json"), JsonSerializer.Serialize(updated));
            files = updated;
            return Status("Привязка сохранена. Для применения нажмите профиль вверху.");
        }
        if (action != "fanApply" || files[index] is not string config || !Valid(config))
            return Status("Нет доступной конфигурации для этого профиля. Обороты не менялись.");
        using var process = Process.Start(Command(executable, config));
        return Status(process == null ? "Не удалось запустить Fan Control." :
            $"Запрос для {Path.GetFileName(config)} отправлен. Проверьте профиль и обороты в Fan Control.");
    }

    // Fan Control resolves -c by filename. Reject ambiguous matches and unrelated folders.
    private bool Valid(string file)
    {
        if (executable == null || !Path.IsPathFullyQualified(file) || !File.Exists(file) ||
            file.StartsWith(@"\\") || Path.GetFileName(file).StartsWith('-') ||
            !Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase)) return false;
        string[] roots = [
            Path.GetDirectoryName(executable)!,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FanControl"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FanControl"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FanControl")
        ];
        var matches = roots.Select(root => Path.Combine(root, "Configurations", Path.GetFileName(file)))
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
