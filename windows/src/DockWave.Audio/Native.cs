// Dock Wave · the Windows calls the audio engine needs: WASAPI process loopback (to hear one app's sound and its
// children's), the device and session lists (to hear when an app starts making sound), the shell hook (to hear when
// an app opens) and the process list. Every COM method returns its HRESULT, so a failure can be named exactly.
// Needs: nothing. Gives: Native (the audio part's Windows calls and COM interfaces).
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DockWave.Audio;

internal static class Native
{
    // process loopback
    public const string VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK = @"VAD\Process_Loopback";
    public const int AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK = 1;
    public const int PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE = 0;
    public const ushort VT_BLOB = 65;
    public const int AUDCLNT_SHAREMODE_SHARED = 0;
    public const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000, AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000,
                      AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = 0x80000000;
    public const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
    public const int AUDCLNT_S_BUFFER_EMPTY = 0x08890001;
    public const ushort WAVE_FORMAT_IEEE_FLOAT = 3;
    public static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    public static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    public static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    public const int eRender = 0;
    public const uint DEVICE_STATE_ACTIVE = 1, CLSCTX_ALL = 0x17;

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessLoopbackParams { public int ActivationType; public uint TargetProcessId; public int ProcessLoopbackMode; }

    /// A PROPVARIANT holding a BLOB (same size and layout as the real one on 32 and 64 bit).
    [StructLayout(LayoutKind.Sequential)]
    public struct PropVariantBlob { public ushort vt, r1, r2, r3; public uint cbSize; public IntPtr pBlobData; }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct WaveFormatEx { public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec; public ushort nBlockAlign, wBitsPerSample, cbSize; }

    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyKey { public Guid fmtid; public uint pid; }

    [DllImport("Mmdevapi.dll", ExactSpelling = true)]
    public static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath, ref Guid riid,
        IntPtr activationParams, IActivateAudioInterfaceCompletionHandler completionHandler, out IActivateAudioInterfaceAsyncOperation operation);

    // waiting, the hidden window and the shell hook
    public const uint INFINITE = 0xFFFFFFFF, WAIT_TIMEOUT = 258, WAIT_FAILED = 0xFFFFFFFF;
    public const uint QS_ALLINPUT = 0x04FF, MWMO_INPUTAVAILABLE = 0x0004, PM_REMOVE = 1;
    public const uint WS_POPUP = 0x80000000;
    public const int HSHELL_WINDOWCREATED = 1;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint MsgWaitForMultipleObjectsEx(uint nCount, IntPtr[] pHandles, uint dwMilliseconds, uint dwWakeMask, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; public uint lPrivate; }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PeekMessageW(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] public static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll")] public static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    public delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEX
    {
        public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassExW(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h,
                                                IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool RegisterShellHookWindow(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool DeregisterShellHookWindow(IntPtr hwnd);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandleW(string? name);

    // processes
    public const uint TH32CS_SNAPPROCESS = 2;
    public static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, SYNCHRONIZE = 0x00100000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern SafeWaitHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessTimes(SafeWaitHandle h, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(SafeWaitHandle h, uint ms);

    /// "Initialize failed, 0x88890008 AUDCLNT_E_UNSUPPORTED_FORMAT": the step, the code and its name or system text.
    public static string Describe(string step, int hr)
    {
        string? name = unchecked((uint)hr) switch
        {
            0x88890001 => "AUDCLNT_E_NOT_INITIALIZED", 0x88890002 => "AUDCLNT_E_ALREADY_INITIALIZED",
            0x88890003 => "AUDCLNT_E_WRONG_ENDPOINT_TYPE", 0x88890004 => "AUDCLNT_E_DEVICE_INVALIDATED",
            0x88890005 => "AUDCLNT_E_NOT_STOPPED", 0x88890006 => "AUDCLNT_E_BUFFER_TOO_LARGE",
            0x88890008 => "AUDCLNT_E_UNSUPPORTED_FORMAT", 0x88890009 => "AUDCLNT_E_INVALID_SIZE",
            0x8889000A => "AUDCLNT_E_DEVICE_IN_USE", 0x88890010 => "AUDCLNT_E_SERVICE_NOT_RUNNING",
            0x88890016 => "AUDCLNT_E_BUFFER_SIZE_ERROR", 0x88890021 => "AUDCLNT_E_INVALID_STREAM_FLAG",
            0x88890020 => "AUDCLNT_E_RESOURCES_INVALIDATED", 0x80070005 => "E_ACCESSDENIED", 0x80070057 => "E_INVALIDARG",
            0x80004001 => "E_NOTIMPL", 0x80004002 => "E_NOINTERFACE", 0x8000FFFF => "E_UNEXPECTED", 0x80004005 => "E_FAIL",
            0x8007000E => "E_OUTOFMEMORY", 0x80070490 => "ERROR_NOT_FOUND", 0x8007139F => "ERROR_INVALID_STATE",
            _ => null,
        };
        if (name == null && (hr >> 16 & 0x1FFF) == 7) name = new Win32Exception(hr & 0xFFFF).Message.TrimEnd('.');
        return $"{step} failed, 0x{hr:X8}" + (name != null ? " " + name : "");
    }
}

// MARK: COM interfaces (only the methods used, in vtable order)

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr format, IntPtr sessionGuid);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
    [PreserveSig] int GetMixFormat(out IntPtr format);
    [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr handle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
    [PreserveSig] int ReleaseBuffer(uint frames);
    [PreserveSig] int GetNextPacketSize(out uint frames);
}

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivateAudioInterfaceAsyncOperation
{
    [PreserveSig] int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);
}

[ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivateAudioInterfaceCompletionHandler
{
    [PreserveSig] int ActivateCompleted(IntPtr operation);
}

/// Marks a callback object as callable from any thread, which ActivateAudioInterfaceAsync requires.
[ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAgileObject { }

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumeratorCo { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
}

[ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMNotificationClient
{
    [PreserveSig] int OnDeviceStateChanged(IntPtr deviceId, uint newState);
    [PreserveSig] int OnDeviceAdded(IntPtr deviceId);
    [PreserveSig] int OnDeviceRemoved(IntPtr deviceId);
    [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, IntPtr deviceId);
    [PreserveSig] int OnPropertyValueChanged(IntPtr deviceId, Native.PropertyKey key);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, uint flags, out IntPtr control);
    [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, uint flags, out IntPtr volume);
    [PreserveSig] int GetSessionEnumerator([MarshalAs(UnmanagedType.IUnknown)] out object sessions);
    [PreserveSig] int RegisterSessionNotification(IAudioSessionNotification notification);
    [PreserveSig] int UnregisterSessionNotification(IAudioSessionNotification notification);
}

[ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionNotification
{
    [PreserveSig] int OnSessionCreated(IntPtr newSession);
}

// MARK: callbacks (they run on Windows' own threads, so each only sets a flag and wakes the audio thread)

[ComVisible(true)]
internal sealed class ActivationDone : IActivateAudioInterfaceCompletionHandler, IAgileObject
{
    public readonly ManualResetEventSlim Done = new(false);
    public int ActivateCompleted(IntPtr operation) { Done.Set(); return 0; }
}

[ComVisible(true)]
internal sealed class SoundWatch : IAudioSessionNotification, IMMNotificationClient, IAgileObject
{
    readonly Action onSession, onDevices;
    public SoundWatch(Action onSession, Action onDevices) { this.onSession = onSession; this.onDevices = onDevices; }
    // an app started making sound: it may be a listed app that just opened
    public int OnSessionCreated(IntPtr newSession) { onSession(); return 0; }
    // the outputs changed: watch the new list of devices for new sound
    public int OnDeviceStateChanged(IntPtr deviceId, uint newState) { onDevices(); return 0; }
    public int OnDeviceAdded(IntPtr deviceId) { onDevices(); return 0; }
    public int OnDeviceRemoved(IntPtr deviceId) { onDevices(); return 0; }
    public int OnDefaultDeviceChanged(int flow, int role, IntPtr deviceId) { if (flow == Native.eRender) onDevices(); return 0; }
    public int OnPropertyValueChanged(IntPtr deviceId, Native.PropertyKey key) => 0;
}
