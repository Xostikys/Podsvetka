using System.Text;
using System.Text.Json;

namespace Podsvetka;

// One file per UTC hour per session. Never overwrite or remove earlier recordings.
internal sealed class Telemetry : IDisposable
{
    private readonly string directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Podsvetka", "Logs");
    private StreamWriter? writer;
    private DateTime hour;
    private int buffered;

    public void Append(JsonElement message)
    {
        var now = DateTime.UtcNow;
        var bucket = now.Date.AddHours(now.Hour);
        if (writer is null || hour != bucket)
        {
            Dispose();
            Directory.CreateDirectory(directory);
            string file = $"telemetry-{bucket:yyyyMMdd-HH}-{Guid.NewGuid():N}.csv";
            var stream = new FileStream(Path.Combine(directory, file), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            writer = new StreamWriter(stream, new UTF8Encoding(true));
            writer.WriteLine(message.GetProperty("header").GetString());
            hour = bucket;
            buffered = 0;
        }
        writer.WriteLine(message.GetProperty("csv").GetString());
        if (++buffered >= 10)
        {
            writer.Flush();
            buffered = 0;
        }
    }

    public void Dispose()
    {
        var open = writer;
        writer = null;
        open?.Dispose();
    }
}
