using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;

namespace Podsvetka;

// The optional elevated worker can only send readings. It never accepts commands.
internal static class SensorWorker
{
    internal static async Task Receive(bool elevated, Action<JsonElement> send, CancellationToken token)
    {
        var key = Guid.NewGuid().ToString("N");
        var acl = new PipeSecurity();
        acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!,
            PipeAccessRights.FullControl, AccessControlType.Allow));
        await using var pipe = NamedPipeServerStreamAcl.Create("Podsvetka-" + key, PipeDirection.In, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, acl);
        var start = new ProcessStartInfo(Application.ExecutablePath, "--sensors " + key)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = elevated,
            Verb = elevated ? "runas" : ""
        };
        using var child = Process.Start(start) ?? throw new IOException();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        lifetime.CancelAfter(TimeSpan.FromSeconds(30));
        await pipe.WaitForConnectionAsync(lifetime.Token);
        using var reader = new StreamReader(pipe);
        while (!token.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(lifetime.Token);
            if (line == null) throw new EndOfStreamException();
            lifetime.CancelAfter(TimeSpan.FromSeconds(12));
            using var json = JsonDocument.Parse(line);
            if (json.RootElement.GetProperty("type").GetString() != "sensors") throw new IOException();
            send(json.RootElement);
        }
    }

    internal static void Run(string key)
    {
        using var pipe = new NamedPipeClientStream(".", "Podsvetka-" + key,
            PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Identification);
        var computer = new Computer
        {
            IsCpuEnabled = true, IsGpuEnabled = true,
            IsMotherboardEnabled = true, IsStorageEnabled = true
        };
        try
        {
            pipe.Connect(5000);
            using var output = new StreamWriter(pipe) { AutoFlush = true };
            using var identity = WindowsIdentity.GetCurrent();
            bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            computer.Open();
            var timer = Stopwatch.StartNew();
            while (pipe.IsConnected)
            {
                timer.Restart();
                output.WriteLine(JsonSerializer.Serialize(new Sensors().Read(computer, elevated)));
                Thread.Sleep(Math.Max(0, 1000 - (int)timer.ElapsedMilliseconds));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine(ex.Message);
        }
        finally { computer.Close(); }
    }
}
