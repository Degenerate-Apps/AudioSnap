using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AudioSnap.Core;

namespace AudioSnap.Windows;

/// <summary>Explicit-refresh Windows Core Audio inventory. Public instances are read-only. No audio streams or default-routing writes.</summary>
[SupportedOSPlatform("windows10.0.22000")]
public sealed class WindowsAudioReader : IAudioBackend
{
    private const uint AllEndpointStates = 0xF, ActiveEndpoint = 1, StgmRead = 0, ClsctxAll = 23;
    private const ushort VariantWideString = 31;
    public const string SoundSettingsUri = "ms-settings:sound";
#if AUDIOSNAP_SYNTHETIC_PROBE
    private const double NativeTolerance = 0.01;
    private readonly HashSet<(string Id, AudioDirection Direction)>? syntheticWriteEndpoints;
    public WindowsAudioReader() { }

    // Unavailable from the production UI. The hosted native harness must authenticate its exact synthetic fixtures first.
    internal WindowsAudioReader(IEnumerable<(string Id, AudioDirection Direction)> syntheticEndpoints)
    {
        syntheticWriteEndpoints = new(syntheticEndpoints);
        if (syntheticWriteEndpoints.Count == 0) throw new ArgumentException("No verified synthetic endpoints.", nameof(syntheticEndpoints));
    }

    public bool CanWriteLevels => syntheticWriteEndpoints is not null;
#else
    public bool CanWriteLevels => false;
#endif

    public AudioSnapshot ReadSnapshot()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            throw new PlatformNotSupportedException("AudioSnap's native inventory requires Windows 11.");
        object? instance = null;
        try
        {
            instance = OpenEnumerator();
            var enumerator = (IDeviceEnumerator)instance!;
            var endpoints = new List<AudioEndpoint>();
            var defaults = new List<DefaultEndpoint>();
            foreach (AudioDirection direction in Enum.GetValues<AudioDirection>())
            {
                int flow = direction == AudioDirection.Playback ? 0 : 1;
                ReadEndpoints(enumerator, flow, direction, endpoints);
                foreach (AudioRole role in Enum.GetValues<AudioRole>())
                    defaults.Add(new(direction, role, ReadDefault(enumerator, flow, (int)role)));
            }
            return new(endpoints.AsReadOnly(), defaults.AsReadOnly());
        }
        finally { Release(instance); }
    }

#if AUDIOSNAP_SYNTHETIC_PROBE
    public WriteResult CompareAndWrite(AudioEndpoint expected, AudioEndpoint desired)
    {
        // A production instance, any unmatched device, and malformed/multi-control requests cannot reach a setter.
        if (syntheticWriteEndpoints?.Contains((expected.Id, expected.Direction)) != true ||
            !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ||
            !expected.IsActive || !desired.IsActive || expected.Id != desired.Id || expected.Direction != desired.Direction ||
            !expected.IsMuted.HasValue || !desired.IsMuted.HasValue || !Valid(expected.VolumePercent) || !Valid(desired.VolumePercent))
            return WriteResult.Unchanged;
        bool changeLevel = !Equal(expected.VolumePercent, desired.VolumePercent);
        bool changeMute = expected.IsMuted != desired.IsMuted;
        if (changeLevel == changeMute) return WriteResult.Unchanged;
        IDeviceEnumerator? enumerator = null;
        IDevice? device = null;
        object? instance = null;
        bool mayHaveWritten = false;
        try
        {
            enumerator = OpenEnumerator();
            if (enumerator.GetDevice(expected.Id, out device) < 0 || ReadId(device) != expected.Id ||
                device.GetState(out uint state) < 0 || state != ActiveEndpoint ||
                device is not IEndpoint endpoint || endpoint.GetDataFlow(out int flow) < 0 ||
                flow != (expected.Direction == AudioDirection.Playback ? 0 : 1))
                return WriteResult.Unchanged;
            var iid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
            if (device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out instance) < 0 || instance is not IEndpointVolume volume)
                return WriteResult.Unchanged;
            // Windows exposes no atomic CAS; compare immediately on the same open device-specific handle and read
            // both controls back. App-level rollback will never overwrite a state it cannot identify as our own.
            foreach (AudioRole role in Enum.GetValues<AudioRole>())
                if (ReadDefault(enumerator, flow, (int)role) == expected.Id) return WriteResult.Unchanged;
            var before = ReadControls(volume);
            if (!Equal(before.Level, expected.VolumePercent) || before.IsMuted != expected.IsMuted)
                return WriteResult.Unchanged;
            Guid context = Guid.NewGuid();
            mayHaveWritten = true;
            int hr = changeLevel
                ? volume.SetMasterVolumeLevelScalar((float)(desired.VolumePercent!.Value / 100d), ref context)
                : volume.SetMute(desired.IsMuted == true ? 1 : 0, ref context);
            var after = ReadControls(volume);
            if (hr >= 0 && Equal(after.Level, desired.VolumePercent) && after.IsMuted == desired.IsMuted &&
                device.GetState(out uint afterState) >= 0 && afterState == ActiveEndpoint)
                return WriteResult.Applied;
            if (Equal(after.Level, expected.VolumePercent) && after.IsMuted == expected.IsMuted)
                return WriteResult.Unchanged;
            return WriteResult.Unknown;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return mayHaveWritten ? WriteResult.Unknown : WriteResult.Unchanged;
        }
        finally
        {
            Release(instance);
            Release(device);
            Release(enumerator);
        }
    }

    private static bool Valid(double? value) => value is >= 0 and <= 100;
    private static bool Equal(double? a, double? b) => Valid(a) && Valid(b) && Math.Abs(a!.Value - b!.Value) <= NativeTolerance;
#else
    public WriteResult CompareAndWrite(AudioEndpoint expected, AudioEndpoint desired) => WriteResult.Unchanged;
#endif

    private static IDeviceEnumerator OpenEnumerator()
    {
        var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), throwOnError: true)!;
        return (IDeviceEnumerator)Activator.CreateInstance(type)!;
    }

    private static void ReadEndpoints(IDeviceEnumerator enumerator, int flow, AudioDirection direction, List<AudioEndpoint> output)
    {
        IDeviceCollection? collection = null;
        try
        {
            Check(enumerator.EnumAudioEndpoints(flow, AllEndpointStates, out collection));
            Check(collection.GetCount(out uint count));
            if (count > 1024) throw new InvalidOperationException("Windows reported too many audio endpoints.");
            for (uint i = 0; i < count; i++)
            {
                IDevice? device = null;
                try
                {
                    Check(collection.Item(i, out device));
                    var id = ReadId(device);
                    Check(device.GetState(out uint state));
                    bool active = state == ActiveEndpoint;
                    var name = ReadName(device, direction);
                    double? volume = null;
                    bool? mute = null;
                    if (active) (volume, mute) = ReadControls(device);
                    output.Add(new(id, name, direction, active, volume, mute));
                }
                finally { Release(device); }
            }
        }
        finally { Release(collection); }
    }

    private static string? ReadDefault(IDeviceEnumerator enumerator, int flow, int role)
    {
        IDevice? device = null;
        try
        {
            int hr = enumerator.GetDefaultAudioEndpoint(flow, role, out device);
            if (hr == unchecked((int)0x80070490)) return null; // ERROR_NOT_FOUND: no default endpoint.
            Check(hr);
            return ReadId(device);
        }
        finally { Release(device); }
    }

    private static string ReadId(IDevice device)
    {
        IntPtr value = IntPtr.Zero;
        try
        {
            Check(device.GetId(out value));
            var id = Marshal.PtrToStringUni(value);
            if (string.IsNullOrEmpty(id) || id.Length > 1024) throw new InvalidOperationException("Windows returned an invalid endpoint ID.");
            return id; // Opaque: no parsing, name-based matching, fallback or analytics.
        }
        finally { if (value != IntPtr.Zero) Marshal.FreeCoTaskMem(value); }
    }

    private static string ReadName(IDevice device, AudioDirection direction)
    {
        IPropertyStore? store = null;
        PropVariant value = default;
        string fallback = direction == AudioDirection.Playback ? "Unnamed output" : "Unnamed microphone";
        try
        {
            if (device.OpenPropertyStore(StgmRead, out store) < 0) return fallback;
            var key = new PropertyKey { Format = new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 }; // PKEY_Device_FriendlyName
            if (store.GetValue(ref key, out value) < 0 || value.Type != VariantWideString || value.Pointer == IntPtr.Zero) return fallback;
            var text = Marshal.PtrToStringUni(value.Pointer);
            string clean = text is null ? "" : new string(text.Take(128).Where(c => !char.IsControl(c)).ToArray()).Trim();
            return clean.Length > 0 ? clean : fallback;
        }
        finally { if (value.Type != 0) _ = PropVariantClear(ref value); Release(store); }
    }

    private static (double? Level, bool? IsMuted) ReadControls(IDevice device)
    {
        object? instance = null;
        try
        {
            var iid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
            if (device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out instance) < 0 || instance is not IEndpointVolume volume)
                return (null, null);
            return ReadControls(volume);
        }
        finally { Release(instance); }
    }

    private static (double? Level, bool? IsMuted) ReadControls(IEndpointVolume volume)
    {
        double? percent = volume.GetMasterVolumeLevelScalar(out float scalar) >= 0 && float.IsFinite(scalar) && scalar is >= 0 and <= 1
            ? Math.Round(scalar * 100d, 2) : null;
        return (percent, volume.GetMute(out int mute) >= 0 ? mute != 0 : null);
    }

    private static void Check(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result); }
    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { internal Guid Format; internal uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant { [FieldOffset(0)] internal ushort Type; [FieldOffset(8)] internal IntPtr Pointer; }
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropVariant value);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IDeviceCollection collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
#if AUDIOSNAP_SYNTHETIC_PROBE
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
#endif
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint classContext, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object value);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
        [PreserveSig] int GetId(out IntPtr id);
        [PreserveSig] int GetState(out uint state);
    }

#if AUDIOSNAP_SYNTHETIC_PROBE
    [ComImport, Guid("1BE09788-6894-4089-8586-9A2A6C265AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpoint
    {
        [PreserveSig] int GetDataFlow(out int flow);
    }

#endif

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        // Slots match the documented IAudioEndpointVolume vtable through GetMute.
        [PreserveSig] int UnusedRegister();
        [PreserveSig] int UnusedUnregister();
        [PreserveSig] int UnusedChannelCount();
        [PreserveSig] int UnusedSetMasterDecibels();
#if AUDIOSNAP_SYNTHETIC_PROBE
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
#else
        [PreserveSig] int UnusedSetMasterScalar();
#endif
        [PreserveSig] int UnusedGetMasterDecibels();
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int UnusedSetChannelDecibels();
        [PreserveSig] int UnusedSetChannelScalar();
        [PreserveSig] int UnusedGetChannelDecibels();
        [PreserveSig] int UnusedGetChannelScalar();
#if AUDIOSNAP_SYNTHETIC_PROBE
        [PreserveSig] int SetMute(int mute, ref Guid context);
#else
        [PreserveSig] int UnusedSetMute();
#endif
        [PreserveSig] int GetMute(out int mute);
    }
}
