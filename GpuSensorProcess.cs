using System.Diagnostics;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;

namespace TaskbarThermals;

internal sealed record GpuReading(float? Temp, float? Load, float? Power, float? MemoryClock, float? MemoryTemp);

/// <summary>Native GPU calls live in a disposable child to isolate driver failures from CPU sampling.</summary>
internal sealed class GpuSensorProcess : IDisposable
{
    private Process? _process;
    private Task<string?>? _pending;
    private long _requestTime;
    private long _readingTime;
    private long _retryAfter;
    private string? _adapterKey;
    private GpuReading? _reading;

    public GpuReading? Read(DisplayAdapter? adapter)
    {
        if (adapter == null) { Stop(); return null; }
        string key = adapter.DeviceId + ":" + adapter.Luid;
        if (_adapterKey != key) Stop();
        try
        {
            if (_process is { HasExited: true }) return RetryLater();
            if (Environment.TickCount64 < _retryAfter) return null;
            if (_process == null)
            {
                var start = new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
                start.ArgumentList.Add("--gpu-worker");
                start.ArgumentList.Add(adapter.DeviceId);
                start.ArgumentList.Add(adapter.Luid.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _process = Process.Start(start) ?? throw new InvalidOperationException("GPU worker did not start.");
                _adapterKey = key;
            }
            if (_pending is { IsCompleted: true })
            {
                string? json = _pending.GetAwaiter().GetResult();
                _pending = null;
                if (json == null) return RetryLater();
                _reading = JsonSerializer.Deserialize<GpuReading>(json);
                _readingTime = _requestTime;
            }
            if (_pending != null && Environment.TickCount64 - _requestTime > 10_000)
                return RetryLater();
            if (_pending == null)
            {
                _process.StandardInput.WriteLine("read");
                _process.StandardInput.Flush();
                _pending = _process.StandardOutput.ReadLineAsync();
                _requestTime = Environment.TickCount64;
            }
            return Environment.TickCount64 - _readingTime <= 5_000 ? _reading : null;
        }
        catch (Exception ex)
        {
            AppPaths.LogError(ex);
            return RetryLater();
        }
    }

    private GpuReading? RetryLater()
    {
        Stop();
        _retryAfter = Environment.TickCount64 + 30_000;
        return null;
    }

    private void Stop()
    {
        var process = _process;
        _process = null; _pending = null; _adapterKey = null; _reading = null;
        if (process == null) return;
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) {}
        catch (System.ComponentModel.Win32Exception) {}
        finally { process.Dispose(); }
    }

    public void Dispose() => Stop();

    // Parent is the only producer. EOF ends the worker if the parent exits/crashes.
    // Deliberately do not call LHM Close after a GPU disappears: it may call the stale driver again.
    public static int RunWorker(string deviceId, ulong expectedLuid)
    {
        Computer? computer = null;
        IHardware? gpu = null;
        while (Console.ReadLine() is { } command)
        {
            if (command != "read") continue;
            GpuReading? reading = null;
            try
            {
                var adapter = GpuActivityMonitor.HybridGpu(DisplayDevices.Enumerate());
                if (!GpuActivityMonitor.Matches(adapter, deviceId, expectedLuid)) return 0;
                if (computer == null)
                {
                    computer = new Computer { IsGpuEnabled = true };
                    computer.Open();
                    gpu = computer.Hardware.SingleOrDefault(h => h.HardwareType == HardwareType.GpuNvidia);
                }
                if (gpu == null || !GpuActivityMonitor.Matches(DisplayDevices.Read(deviceId), deviceId, expectedLuid))
                    return 0;
                gpu.Update();
                reading = SensorReader.ReadGpu(gpu);
            }
            catch { return 1; }
            Console.WriteLine(JsonSerializer.Serialize(reading));
            Console.Out.Flush();
        }
        GC.KeepAlive(computer);
        return 0;
    }
}
