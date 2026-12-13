using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BatteryCard;

internal sealed record DeviceLocation(double Latitude, double Longitude, long? TimestampMs, bool IsOld);
internal sealed record CloudStorage(long UsedBytes, long TotalBytes, Dictionary<string, long> Categories);
internal sealed record CloudReply(string Status, BatteryReading[]? Devices = null, string? Method = null,
    DeviceLocation? Location = null, CloudStorage? Storage = null);

internal sealed class CloudClient(string dataPath) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };
    private static readonly UTF8Encoding Utf8 = new(false);
    private Process? worker;

    // Called serially from the UI. A timed-out command retires its pipe so a late response
    // can never be mistaken for the next command's response.
    public async Task<CloudReply> RunAsync(string command, string? email = null, string? password = null,
        string? code = null, bool chinaMainland = false, string? deviceId = null)
    {
        var restarted = worker is null || worker.HasExited;
        try
        {
            var process = Start();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
            if (restarted && command is "poll" or "storage" or "locate" or "sound")
            {
                var restored = await ExchangeAsync(process, new { command = "restore" }, deadline.Token);
                if (command == "poll" || restored.Status != "authenticated") return restored;
            }
            return await ExchangeAsync(process, new { command, email, password, code, chinaMainland, deviceId }, deadline.Token);
        }
        catch (OperationCanceledException)
        {
            Dispose();
            return new("timeout");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception)
        {
            Dispose();
            return new("worker_error");
        }
    }

    private static async Task<CloudReply> ExchangeAsync(Process process, object message, CancellationToken token)
    {
        var request = JsonSerializer.Serialize(message, Json);
        await process.StandardInput.WriteLineAsync(request.AsMemory(), token);
        await process.StandardInput.FlushAsync(token);
        var reply = await process.StandardOutput.ReadLineAsync(token);
        if (reply is null) throw new EndOfStreamException();
        return JsonSerializer.Deserialize<CloudReply>(reply, Json) ?? new("worker_error");
    }

    private Process Start()
    {
        if (worker is { HasExited: false }) return worker;
        Dispose();
        var root = AppContext.BaseDirectory;
        var info = new ProcessStartInfo(Path.Combine(root, "runtime", "python.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8
        };
        foreach (var part in new[] { "-X", "utf8", "-u", Path.Combine(root, "worker", "cloud.py"), dataPath })
            info.ArgumentList.Add(part);
        worker = Process.Start(info) ?? throw new InvalidOperationException("Unable to start iCloud worker");
        worker.BeginErrorReadLine();
        return worker;
    }

    public void Dispose()
    {
        if (worker is not { } process) return;
        worker = null;
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        process.Dispose();
    }
}
