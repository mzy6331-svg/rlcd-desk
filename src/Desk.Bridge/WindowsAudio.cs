using System.Runtime.InteropServices;

namespace Desk.Bridge;

public sealed record ComputerAudioView(int? Volume = null, bool Muted = false, string Status = "等待电脑音量");

// Windows Core Audio: always reopen the current default multimedia output.
// This follows speaker/headphone changes and leaves individual app volumes alone.
public sealed class WindowsAudio
{
    private readonly object gate = new();
    public ComputerAudioView Read()
    {
        try { return WithEndpoint(ReadEndpoint); }
        catch (COMException) { return new(Status: "未检测到可用的默认扬声器"); }
    }
    public ComputerAudioView Set(int? volume = null, int? step = null, bool? muted = null)
    {
        if ((volume.HasValue ? 1 : 0) + (step.HasValue ? 1 : 0) + (muted.HasValue ? 1 : 0) != 1 ||
            volume is < 0 or > 100 || step is < -100 or > 100) throw new InvalidDataException("请指定一个有效的电脑音量操作。");
        try
        {
            return WithEndpoint(endpoint => {
                var current = ReadEndpoint(endpoint);
                var target = volume ?? (step is { } delta ? Math.Clamp(current.Volume!.Value + delta, 0, 100) : current.Volume!.Value);
                var mute = muted ?? target == 0;
                var context = Guid.Empty;
                if (volume.HasValue || step.HasValue) Check(endpoint.SetMasterVolumeLevelScalar(target / 100f, ref context));
                Check(endpoint.SetMute(mute, ref context));
                var result = ReadEndpoint(endpoint);
                if (Math.Abs(result.Volume!.Value - target) > 1 || result.Muted != mute) throw new IOException("未确认电脑音量已改变，请检查 Windows 声音设置。");
                return result;
            });
        }
        catch (COMException) { throw new IOException("无法调整电脑音量，请确认 Windows 默认扬声器已连接。"); }
    }
    private T WithEndpoint<T>(Func<IAudioEndpointVolume,T> operation)
    {
        lock (gate)
        {
            IMMDeviceEnumerator? enumerator = null; IMMDevice? device = null; object? endpoint = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                Check(enumerator.GetDefaultAudioEndpoint(0, 1, out device)); // eRender, eMultimedia
                var iid = typeof(IAudioEndpointVolume).GUID;
                Check(device.Activate(ref iid, 23, IntPtr.Zero, out endpoint));
                return operation((IAudioEndpointVolume)endpoint);
            }
            finally
            {
                if (endpoint is not null) Marshal.ReleaseComObject(endpoint);
                if (device is not null) Marshal.ReleaseComObject(device);
                if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
            }
        }
    }
    private static ComputerAudioView ReadEndpoint(IAudioEndpointVolume endpoint)
    {
        Check(endpoint.GetMasterVolumeLevelScalar(out var value)); Check(endpoint.GetMute(out var muted));
        return new((int)Math.Round(Math.Clamp(value, 0, 1) * 100), muted, "Windows 默认扬声器");
    }
    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints();
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr activation, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(); void UnregisterControlChangeNotify(); void GetChannelCount();
        void SetMasterVolumeLevel();
        [PreserveSig] int SetMasterVolumeLevelScalar(float value, ref Guid context);
        void GetMasterVolumeLevel();
        [PreserveSig] int GetMasterVolumeLevelScalar(out float value);
        void SetChannelVolumeLevel(); void SetChannelVolumeLevelScalar(); void GetChannelVolumeLevel(); void GetChannelVolumeLevelScalar();
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
