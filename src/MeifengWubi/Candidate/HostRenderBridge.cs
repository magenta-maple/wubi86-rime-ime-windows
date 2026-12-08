using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;

namespace MeifengWubi.Candidate;

// 服务进程写端：命名共享内存 + 事件。必须带 AppContainer / 低完整性 ACL，
// 否则 SearchHost 等壳层进程 Open 不到（管道已用同一套 SDDL）
internal static class HostRenderBridge
{
    private const uint Magic = 0x5248464Du; // 'MFHR'
    private const uint Version = 1;
    private const uint FlagVisible = 1;
    private const int MaxHits = 32;
    private const int MaxBufferBytes = 8 * 1024 * 1024;
    private static readonly int HeaderSize = Marshal.SizeOf<Header>();
    private static readonly int HitBytes = Marshal.SizeOf<HitRect>() * MaxHits;
    private static readonly uint MapBytes = (uint)(HeaderSize + HitBytes + MaxBufferBytes);

    // 与 PipeServer 一致：允许本用户、系统、管理员、应用容器，并带低完整性标签
    private static string ObjectSddl
    {
        get
        {
            var sid = WindowsIdentity.GetCurrent().User?.Value ?? "OW";
            return $"D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;{sid})(A;;GA;;;AC)(A;;GA;;;S-1-15-2-2)S:(ML;;NW;;;LW)";
        }
    }

    private static readonly object Gate = new();
    private static SafeFileHandle? _mapHandle;
    private static nint _view;
    private static SafeWaitHandle? _eventHandle;
    private static long _client;
    private static uint _sequence;

    public static bool Enabled { get; set; }

    public static void EnsureClient(long clientKey)
    {
        if (clientKey == 0) return;
        lock (Gate)
        {
            if (_client == clientKey && _view != 0) return;
            CloseUnlocked();
            _client = clientKey;
            var mapName = $"Local\\MeifengWubi.HostRender.{clientKey}";
            var evtName = $"Local\\MeifengWubi.HostRenderEvt.{clientKey}";
            CreateMapping(mapName);
            CreateEvent(evtName);
            Meifeng.Core.Log.Write($"host-render shm ready client={clientKey}");
        }
    }

    public static void Present(BitmapSource bitmap, int x, int y, IReadOnlyList<Int32Rect> hitRects)
    {
        if (!Enabled || _view == 0 || bitmap.Format != PixelFormats.Pbgra32) return;
        var w = bitmap.PixelWidth;
        var h = bitmap.PixelHeight;
        var stride = w * 4;
        if (w <= 0 || h <= 0 || stride * h > MaxBufferBytes) return;

        var pixels = new byte[stride * h];
        bitmap.CopyPixels(pixels, stride, 0);

        lock (Gate)
        {
            if (_view == 0) return;
            var header = new Header
            {
                Magic = Magic,
                Version = Version,
                Sequence = ++_sequence,
                Flags = FlagVisible,
                X = x,
                Y = y,
                Width = w,
                Height = h,
                Stride = (uint)stride,
                HitCount = (uint)Math.Min(hitRects.Count, MaxHits)
            };
            WriteStruct(0, header);
            var hitSize = Marshal.SizeOf<HitRect>();
            for (var i = 0; i < MaxHits; i++)
            {
                HitRect hit = default;
                if (i < hitRects.Count)
                {
                    var r = hitRects[i];
                    hit = new HitRect { X = r.X, Y = r.Y, W = r.Width, H = r.Height };
                }
                WriteStruct(HeaderSize + i * hitSize, hit);
            }
            Marshal.Copy(pixels, 0, _view + HeaderSize + HitBytes, pixels.Length);
            if (_eventHandle is { IsInvalid: false }) SetEvent(_eventHandle);
        }
    }

    public static void Hide()
    {
        lock (Gate)
        {
            if (_view == 0) return;
            var header = new Header
            {
                Magic = Magic,
                Version = Version,
                Sequence = ++_sequence,
                Flags = 0
            };
            WriteStruct(0, header);
            if (_eventHandle is { IsInvalid: false }) SetEvent(_eventHandle);
        }
    }

    public static void Dispose()
    {
        lock (Gate) CloseUnlocked();
    }

    private static void CreateMapping(string name)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(ObjectSddl, 1, out var sd, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                lpSecurityDescriptor = sd,
                bInheritHandle = 0
            };
            var handle = CreateFileMappingW(new IntPtr(-1), ref sa, PAGE_READWRITE, 0, MapBytes, name);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            _mapHandle = handle;
            _view = MapViewOfFile(handle, FILE_MAP_ALL_ACCESS, 0, 0, (nuint)MapBytes);
            if (_view == 0)
            {
                CloseUnlocked();
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        finally
        {
            LocalFree(sd);
        }
    }

    private static void CreateEvent(string name)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(ObjectSddl, 1, out var sd, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                lpSecurityDescriptor = sd,
                bInheritHandle = 0
            };
            // 自动复位；初始未激发
            var handle = CreateEventW(ref sa, false, false, name);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            _eventHandle = handle;
        }
        finally
        {
            LocalFree(sd);
        }
    }

    private static void CloseUnlocked()
    {
        if (_view != 0)
        {
            UnmapViewOfFile(_view);
            _view = 0;
        }
        _mapHandle?.Dispose();
        _mapHandle = null;
        _eventHandle?.Dispose();
        _eventHandle = null;
        _client = 0;
    }

    private static void WriteStruct<T>(int offset, T value) where T : struct
    {
        Marshal.StructureToPtr(value, _view + offset, false);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Header
    {
        public uint Magic;
        public uint Version;
        public uint Sequence;
        public uint Flags;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public uint Stride;
        public uint HitCount;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct HitRect
    {
        public int X, Y, W, H;
    }

    private const uint PAGE_READWRITE = 0x04;
    private const uint FILE_MAP_ALL_ACCESS = 0x000F001F;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public nint lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string sddl, uint revision, out nint sd, out uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LocalFree(nint h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileMappingW(
        nint file, ref SECURITY_ATTRIBUTES sa, uint protect, uint maxHigh, uint maxLow, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint MapViewOfFile(
        SafeFileHandle mapping, uint access, uint offsetHigh, uint offsetLow, nuint bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UnmapViewOfFile(nint address);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateEventW(
        ref SECURITY_ATTRIBUTES sa, bool manualReset, bool initialState, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetEvent(SafeWaitHandle handle);
}
