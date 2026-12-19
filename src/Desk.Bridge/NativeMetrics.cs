using System.Runtime.InteropServices;
using Desk.Core;

namespace Desk.Bridge;

public sealed record MetricsView(double? CpuPercent, double? MemoryPercent, ulong UsedMemoryBytes, ulong TotalMemoryBytes,
    string GpuName, double? GpuPercent, double? CpuTemperature = null, double? GpuTemperature = null, string CpuTemperatureStatus = "");

public sealed class NativeMetrics : IDisposable
{
    private ulong oldIdle, oldKernel, oldUser;
    private bool hasCpu;
    private IntPtr query, counter;
    private readonly Dictionary<string, string> adapters = new(StringComparer.OrdinalIgnoreCase);
    private readonly string preferredGpu;
    public NativeMetrics(string preferred)
    {
        preferredGpu = preferred;
        if (PdhOpenQuery(null, UIntPtr.Zero, out query) == 0)
        {
            if (PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", UIntPtr.Zero, out counter) == 0)
                _ = PdhCollectQueryData(query);
        }
        try
        {
            var iid = typeof(IDXGIFactory).GUID;
            if (CreateDXGIFactory(ref iid, out var factory) == 0)
            {
                try
                {
                    for (uint i = 0; factory.EnumAdapters(i, out var adapter) == 0; i++)
                    {
                        try
                        {
                            if (adapter.GetDesc(out var desc) == 0)
                                adapters[$"0x{unchecked((uint)desc.High):x8}_0x{desc.Low:x8}"] = desc.Description;
                        }
                        finally { Marshal.ReleaseComObject(adapter); }
                    }
                }
                finally { Marshal.ReleaseComObject(factory); }
            }
        }
        catch (COMException) { }
    }
    public MetricsView Read()
    {
        double? cpu = null, memoryPercent = null, gpuPercent = null;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var total = kernel - oldKernel + user - oldUser;
            if (hasCpu && total > 0) cpu = Math.Clamp(100.0 * (total - (idle - oldIdle)) / total, 0, 100);
            (oldIdle, oldKernel, oldUser, hasCpu) = (idle, kernel, user, true);
        }
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref memory) && memory.TotalPhysical > 0)
            memoryPercent = (memory.TotalPhysical - memory.AvailablePhysical) * 100.0 / memory.TotalPhysical;
        var values = new List<(string, double)>();
        if (counter != IntPtr.Zero && PdhCollectQueryData(query) == 0)
        {
            uint bytes = 0, count = 0;
            var status = PdhGetFormattedCounterArray(counter, 0x200, ref bytes, ref count, IntPtr.Zero);
            if (status == 0x800007D2 && bytes is > 0 and < 8000000)
            {
                var buffer = Marshal.AllocHGlobal((int)bytes);
                try
                {
                    if (PdhGetFormattedCounterArray(counter, 0x200, ref bytes, ref count, buffer) == 0)
                        for (var i = 0; i < count; i++)
                        {
                            var item = Marshal.PtrToStructure<CounterItem>(IntPtr.Add(buffer, i * Marshal.SizeOf<CounterItem>()));
                            if (item.Value.Status is 0 or 1) values.Add((Marshal.PtrToStringUni(item.Name) ?? "", item.Value.Value));
                        }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }
        var grouped = GpuMath.Aggregate(values);
        var selected = adapters.FirstOrDefault(a => a.Value.Contains(preferredGpu, StringComparison.OrdinalIgnoreCase));
        if (selected.Key is null) selected = adapters.FirstOrDefault();
        var name = selected.Value ?? "GPU";
        if (selected.Key is not null && grouped.TryGetValue(selected.Key, out var value)) gpuPercent = value;
        return new(cpu, memoryPercent, memory.TotalPhysical - memory.AvailablePhysical, memory.TotalPhysical, name, gpuPercent);
    }
    public void Dispose() { if (query != IntPtr.Zero) { _ = PdhCloseQuery(query); query = IntPtr.Zero; } }

    [StructLayout(LayoutKind.Sequential)] private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }
    [StructLayout(LayoutKind.Sequential)] private struct CounterValue { public uint Status; public double Value; }
    [StructLayout(LayoutKind.Sequential)] private struct CounterItem { public IntPtr Name; public CounterValue Value; }
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")] private static extern uint PdhOpenQuery(string? source, UIntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")] private static extern uint PdhAddEnglishCounter(IntPtr query, string path, UIntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")] private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bytes, ref uint count, IntPtr items);
    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory(ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory factory);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct AdapterDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint Low; public int High;
    }
    [ComImport, Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int EnumAdapters(uint index, out IDXGIAdapter adapter);
    }
    [ComImport, Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent(); void EnumOutputs();
        [PreserveSig] int GetDesc(out AdapterDesc desc);
    }
}
