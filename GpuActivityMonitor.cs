using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TaskbarThermals;

internal sealed record DisplayAdapter(string DeviceId, string Name, ulong Luid, uint? PowerState)
{
    public bool IsNvidia => DeviceId.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase);
    public string CounterToken => $"_luid_0x{Luid >> 32:x8}_0x{Luid & uint.MaxValue:x8}_";
}

/// <summary>Uses Windows PnP and GPU Engine data only; never loads NVIDIA APIs or creates a graphics device.</summary>
internal sealed class GpuActivityMonitor
{
    private Dictionary<string, CounterSample> _previous = new(StringComparer.OrdinalIgnoreCase);

    // Do not change the default monitoring path on desktops or multi-NVIDIA systems.
    internal static DisplayAdapter? HybridGpu(IEnumerable<DisplayAdapter> devices)
    {
        var pci = devices.Where(d => d.DeviceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!pci.Any(d => d.DeviceId.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase)
                       || d.DeviceId.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase))) return null;
        return pci.Count(d => d.IsNvidia) == 1 ? pci.First(d => d.IsNvidia) : null;
    }

    public static DisplayAdapter? Detect()
    {
        try
        {
            var battery = SystemInformation.PowerStatus.BatteryChargeStatus;
            if (battery.HasFlag(BatteryChargeStatus.NoSystemBattery)) return null;
            return HybridGpu(DisplayDevices.Enumerate());
        }
        catch { return null; }
    }

    internal static bool Matches(DisplayAdapter? adapter, string id, ulong luid) =>
        adapter is { PowerState: 1 } && luid != 0 && adapter.Luid == luid &&
        adapter.DeviceId.Equals(id, StringComparison.OrdinalIgnoreCase);

    public DisplayAdapter? ActiveAdapter(string deviceId)
    {
        try
        {
            var adapter = HybridGpu(DisplayDevices.Enumerate());
            if (adapter == null || !Matches(adapter, deviceId, adapter.Luid))
            {
                _previous.Clear();
                return null;
            }

            var category = new PerformanceCounterCategory("GPU Engine");
            var counters = category.ReadCategory()["Utilization Percentage"];
            var current = new Dictionary<string, CounterSample>(StringComparer.OrdinalIgnoreCase);
            bool active = false;
            string token = adapter.CounterToken;
            foreach (InstanceData instance in counters.Values)
            {
                if (!instance.InstanceName.Contains(token, StringComparison.OrdinalIgnoreCase)) continue;
                var sample = instance.Sample;
                current[instance.InstanceName] = sample;
                // New engines have no earlier sample. Prime them without claiming a measured zero.
                if (!_previous.TryGetValue(instance.InstanceName, out var old)) continue;
                var value = CounterSample.Calculate(old, sample);
                if (float.IsFinite(value) && value > 0) active = true;
            }
            _previous = current;
            return active ? adapter : null;
        }
        catch
        {
            _previous.Clear();
            return null;
        }
    }
}

internal static class DisplayDevices
{
    private const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const uint PresentDisplayDevices = 0x200 | 0x100; // CM_GETIDLIST_FILTER_PRESENT | FILTER_CLASS
    private static readonly Guid DeviceProperties = new("a45c254e-df1c-4efd-8020-67d146a850e0");
    private static readonly Guid AdapterProperties = new("60b193cb-5276-4d0f-96fc-f173abad3ec6");

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Format; public uint Id; }

    public static List<DisplayAdapter> Enumerate()
    {
        var result = new List<DisplayAdapter>();
        uint size = 0;
        if (CM_Get_Device_ID_List_SizeW(out size, DisplayClass, PresentDisplayDevices) != 0 || size <= 1) return result;
        var buffer = new char[size];
        if (CM_Get_Device_ID_ListW(DisplayClass, buffer, size, PresentDisplayDevices) != 0) return result;
        foreach (var id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var adapter = Read(id);
            if (adapter != null) result.Add(adapter);
        }
        return result;
    }

    public static DisplayAdapter? Read(string id)
    {
        if (CM_Locate_DevNodeW(out var node, id, 0) != 0) return null;
        var nameData = Property(node, DeviceProperties, 14) ?? Property(node, DeviceProperties, 2);
        var name = nameData == null ? id : Encoding.Unicode.GetString(nameData).TrimEnd('\0');
        // DEVPKEY_Device_PowerData: CM_POWER_DATA.PD_MostRecentPowerState follows the size field.
        var power = Property(node, DeviceProperties, 32);
        uint? state = power is { Length: >= 8 } ? BitConverter.ToUInt32(power, 4) : null;
        // DEVPKEY_Gpu_Luid identifies this adapter in GPU Engine instance names.
        var luidData = Property(node, AdapterProperties, 2);
        ulong luid = luidData is { Length: >= 8 } ? BitConverter.ToUInt64(luidData, 0) : 0;
        return new(id, name, luid, state);
    }

    private static byte[]? Property(uint node, Guid format, uint id)
    {
        var key = new PropertyKey { Format = format, Id = id };
        uint size = 2048;
        var bytes = new byte[size];
        uint error = CM_Get_DevNode_PropertyW(node, ref key, out _, bytes, ref size, 0);
        if (error != 0 || size > bytes.Length) return null;
        return bytes.AsSpan(0, (int)size).ToArray();
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint size, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint size, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, [Out] byte[] buffer, ref uint size, uint flags);
}
