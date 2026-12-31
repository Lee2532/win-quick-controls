// win-quick-controls: monitor brightness (DDC/CI) and sound output switching from hotkeys, a tray icon and a small panel.
// Default hotkeys (changeable in the settings window, saved in hotkeys.txt):
//   Ctrl+Alt+Up / Down       : all monitors +10 / -10
//   Ctrl+Alt+Shift+Up / Down : only the monitor the mouse pointer is on
//   Ctrl+Alt+B or tray icon  : open the panel (brightness sliders, sound output choice)
//   Ctrl+Alt+S               : switch the default sound output to the next device
//   Ctrl+Alt+PageUp/PageDown : fit the active window to the top / bottom half of its monitor
//   Ctrl+Alt+Shift+PageUp/PageDown : same, on the next monitor
// Command line (no UI, runs once and exits):
//   WinQuickControls.exe --up | --down | --get | --set <0-100> | --set <a,b,...>
//   WinQuickControls.exe --audio-list | --audio-next | --audio-set <device id> | --audio-volume [0-100]
//   WinQuickControls.exe --headset   (is a Corsair HS80 RGB Wireless switched on?)
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

class Mon { public IntPtr H; public int Value; public int Min; public int Max; }

static class Ddc
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PM { public IntPtr h; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string desc; }
    delegate bool EnumProc(IntPtr h, IntPtr dc, IntPtr r, IntPtr d);

    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, EnumProc cb, IntPtr d);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point pt, uint flags);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr h, out uint n);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr h, uint n, [Out] PM[] a);
    [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr h, out uint min, out uint cur, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr h, uint v);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint n, PM[] a);

    // The display the given screen point is on (nearest one if the point is off-screen).
    public static IntPtr MonitorAt(Point pt) { return MonitorFromPoint(pt, 2); }

    // Applies change(current) to every monitor that answers DDC/CI, or only to the display
    // `only` when it is not IntPtr.Zero; returns the resulting state of each monitor touched.
    public static List<Mon> Apply(Func<int, int> change, IntPtr only)
    {
        List<Mon> result = new List<Mon>();
        EnumProc cb = delegate(IntPtr h, IntPtr dc, IntPtr r, IntPtr d)
        {
            if (only != IntPtr.Zero && h != only) return true;
            uint n;
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(h, out n) || n == 0) return true;
            PM[] a = new PM[n];
            if (!GetPhysicalMonitorsFromHMONITOR(h, n, a)) return true;
            foreach (PM m in a)
            {
                uint mi = 0, cur = 0, ma = 0;
                bool ok = false;
                // DDC/CI is slow and sometimes drops a request right after a previous one; retry briefly.
                for (int attempt = 0; attempt < 5 && !ok; attempt++)
                {
                    ok = GetMonitorBrightness(m.h, out mi, out cur, out ma);
                    if (!ok) Thread.Sleep(80);
                }
                if (!ok) continue;
                int target = change((int)cur);
                if (target < (int)mi) target = (int)mi;
                if (target > (int)ma) target = (int)ma;
                if (target != (int)cur) SetMonitorBrightness(m.h, (uint)target);
                Mon mon = new Mon();
                mon.H = h; mon.Value = target; mon.Min = (int)mi; mon.Max = (int)ma;
                result.Add(mon);
            }
            DestroyPhysicalMonitors(n, a);
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
        return result;
    }

    public static string Format(List<Mon> mons)
    {
        return string.Join(" / ", mons.ConvertAll(delegate(Mon m) { return m.Value + "%"; }).ToArray());
    }
}

// Looks up the model name of the monitor attached to a screen (e.g. "DELL U2414H").
static class MonitorNames
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE dd, uint flags);

    static readonly Dictionary<string, string> cache = new Dictionary<string, string>();

    public static string For(Screen s)
    {
        string name;
        if (cache.TryGetValue(s.DeviceName, out name)) return name;
        name = Lookup(s);
        cache[s.DeviceName] = name;
        return name;
    }

    static string Lookup(Screen s)
    {
        try
        {
            DISPLAY_DEVICE dd = new DISPLAY_DEVICE();
            dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
            if (!EnumDisplayDevices(s.DeviceName, 0, ref dd, 1)) return null;
            // dd.DeviceID looks like \\?\DISPLAY#GSM5B7F#5&2c9b5d6&0&UID4352#{guid};
            // the matching WMI instance is DISPLAY\GSM5B7F\5&2c9b5d6&0&UID4352_0.
            string[] p = dd.DeviceID.Split('#');
            if (p.Length < 3) return null;
            string key = (p[1] + "\\" + p[2]).ToUpperInvariant();
            using (ManagementObjectSearcher q = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, UserFriendlyName FROM WmiMonitorID"))
            {
                foreach (ManagementObject o in q.Get())
                {
                    string inst = ((string)o["InstanceName"]).ToUpperInvariant();
                    if (!inst.Contains(key)) continue;
                    ushort[] raw = (ushort[])o["UserFriendlyName"];
                    if (raw == null) return null;
                    string text = "";
                    foreach (ushort c in raw) { if (c == 0) break; text += (char)c; }
                    return text.Trim().Length == 0 ? null : text.Trim();
                }
            }
        }
        catch { }
        return null;
    }
}

class AudioDev
{
    public string Id; public string Name; public bool IsDefault;
    public int Form; // Windows EndpointFormFactor: 1 speakers, 3 headphones, 5 headset, 9 monitor audio, ...
    public bool IsHeadset { get { return Form == 3 || Form == 5; } }
}

// Lists the active sound output devices and switches the Windows default between them.
static class Audio
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfigClient { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore props);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    // Undocumented but long-stable interface the Windows sound settings use themselves.
    // Only SetDefaultEndpoint is called; the ten methods before it are placeholders that keep its slot.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue();
        [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    }

    // Only the master-volume scalar methods are called; the earlier ones keep their slots.
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out int count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    }

    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] struct PROPVARIANT { [FieldOffset(0)] public short vt; [FieldOffset(8)] public IntPtr ptr; }
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);

    const int eRender = 0, DEVICE_STATE_ACTIVE = 1;

    public static List<AudioDev> List()
    {
        List<AudioDev> list = new List<AudioDev>();
        IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            string defaultId = null;
            IMMDevice def;
            if (en.GetDefaultAudioEndpoint(eRender, 0, out def) == 0 && def != null)
            {
                def.GetId(out defaultId);
                Marshal.ReleaseComObject(def);
            }
            IMMDeviceCollection col;
            if (en.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out col) != 0 || col == null) return list;
            int count;
            col.GetCount(out count);
            for (int i = 0; i < count; i++)
            {
                IMMDevice dev;
                if (col.Item(i, out dev) != 0 || dev == null) continue;
                AudioDev a = new AudioDev();
                dev.GetId(out a.Id);
                a.Name = FriendlyName(dev);
                if (a.Name == null) a.Name = "출력 장치 " + (i + 1);
                a.Form = FormFactor(dev);
                a.IsDefault = a.Id == defaultId;
                list.Add(a);
                Marshal.ReleaseComObject(dev);
            }
            Marshal.ReleaseComObject(col);
        }
        finally { Marshal.ReleaseComObject(en); }
        return list;
    }

    static int FormFactor(IMMDevice dev)
    {
        IPropertyStore store;
        if (dev.OpenPropertyStore(0, out store) != 0 || store == null) return -1;
        try
        {
            PROPERTYKEY key = new PROPERTYKEY();
            key.fmtid = new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"); // PKEY_AudioEndpoint_FormFactor
            key.pid = 0;
            PROPVARIANT pv;
            if (store.GetValue(ref key, out pv) != 0) return -1;
            int form = pv.vt == 19 ? (int)(pv.ptr.ToInt64() & 0xFFFF) : -1; // VT_UI4
            PropVariantClear(ref pv);
            return form;
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    static string FriendlyName(IMMDevice dev)
    {
        IPropertyStore store;
        if (dev.OpenPropertyStore(0, out store) != 0 || store == null) return null;
        try
        {
            PROPERTYKEY key = new PROPERTYKEY();
            key.fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"); // PKEY_Device_FriendlyName
            key.pid = 14;
            PROPVARIANT pv;
            if (store.GetValue(ref key, out pv) != 0) return null;
            string s = pv.vt == 31 ? Marshal.PtrToStringUni(pv.ptr) : null; // VT_LPWSTR
            PropVariantClear(ref pv);
            return s;
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    // Makes the device the default for all three roles (system sounds, media, calls).
    public static bool SetDefault(string id)
    {
        IPolicyConfig pc = (IPolicyConfig)new PolicyConfigClient();
        try
        {
            bool ok = true;
            for (int role = 0; role < 3; role++) ok &= pc.SetDefaultEndpoint(id, role) == 0;
            return ok;
        }
        finally { Marshal.ReleaseComObject(pc); }
    }

    static IAudioEndpointVolume DefaultVolume()
    {
        IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            IMMDevice dev;
            if (en.GetDefaultAudioEndpoint(eRender, 0, out dev) != 0 || dev == null) return null;
            try
            {
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                object o;
                if (dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out o) != 0) return null;
                return (IAudioEndpointVolume)o;
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        finally { Marshal.ReleaseComObject(en); }
    }

    // Master volume of the default output device, 0-100; -1 if it cannot be read.
    public static int GetVolume()
    {
        IAudioEndpointVolume vol = DefaultVolume();
        if (vol == null) return -1;
        try
        {
            float level;
            return vol.GetMasterVolumeLevelScalar(out level) == 0 ? (int)Math.Round(level * 100) : -1;
        }
        finally { Marshal.ReleaseComObject(vol); }
    }

    public static bool SetVolume(int percent)
    {
        IAudioEndpointVolume vol = DefaultVolume();
        if (vol == null) return false;
        try
        {
            Guid context = Guid.Empty;
            return vol.SetMasterVolumeLevelScalar(Math.Max(0, Math.Min(100, percent)) / 100f, ref context) == 0;
        }
        finally { Marshal.ReleaseComObject(vol); }
    }

    // Switches to the device after the current default and returns it (null if there is nothing to switch to).
    public static AudioDev Next()
    {
        List<AudioDev> list = List();
        if (list.Count == 0) return null;
        int cur = list.FindIndex(delegate(AudioDev a) { return a.IsDefault; });
        AudioDev next = list[(cur + 1) % list.Count];
        if (list.Count > 1) SetDefault(next.Id);
        return next;
    }
}

// Fits the active window to the top or bottom half of its monitor, which Windows 10 cannot do itself.
static class WindowSnap
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor; public RECT Work; public int Flags; }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder name, int max);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out RECT r, int size);

    delegate bool MonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);

    // Returns null on success, otherwise a message to show.
    public static string ToHalf(bool top, bool otherMonitor)
    {
        // Work in real pixels, so monitors with different scaling are measured correctly.
        IntPtr oldContext = IntPtr.Zero;
        try { oldContext = SetThreadDpiAwarenessContext(new IntPtr(-4)); } // per-monitor v2
        catch (EntryPointNotFoundException) { }
        try { return Snap(GetForegroundWindow(), top, otherMonitor); }
        finally { if (oldContext != IntPtr.Zero) SetThreadDpiAwarenessContext(oldContext); }
    }

    static string Snap(IntPtr h, bool top, bool otherMonitor)
    {
        const int GWL_STYLE = -16, WS_THICKFRAME = 0x00040000, SW_RESTORE = 9;
        if (h == IntPtr.Zero || h == GetShellWindow()) return "맞출 창이 없습니다";
        System.Text.StringBuilder cls = new System.Text.StringBuilder(64);
        GetClassName(h, cls, cls.Capacity);
        string name = cls.ToString();
        if (name == "WorkerW" || name == "Shell_TrayWnd" || name == "Shell_SecondaryTrayWnd") return "맞출 창이 없습니다";
        if ((GetWindowLong(h, GWL_STYLE) & WS_THICKFRAME) == 0) return "크기를 바꿀 수 없는 창입니다";

        // Pick the monitor first: restoring a maximized window can move it to another one.
        IntPtr monitor = MonitorFromWindow(h, 2);
        if (otherMonitor)
        {
            List<IntPtr> all = new List<IntPtr>();
            MonitorProc collect = delegate(IntPtr m, IntPtr dc, IntPtr r, IntPtr d) { all.Add(m); return true; };
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, collect, IntPtr.Zero);
            if (all.Count < 2) return "다른 모니터가 없습니다";
            monitor = all[(all.IndexOf(monitor) + 1) % all.Count];
        }
        MONITORINFO mi = new MONITORINFO();
        mi.Size = Marshal.SizeOf(typeof(MONITORINFO));
        if (!GetMonitorInfo(monitor, ref mi)) return "창을 옮기지 못했습니다";
        RECT t = mi.Work;
        int middle = t.Top + (t.Bottom - t.Top) / 2;
        if (top) t.Bottom = middle; else t.Top = middle;

        if (IsZoomed(h)) ShowWindow(h, SW_RESTORE);
        if (!Place(h, t)) return "창을 옮기지 못했습니다 (관리자 권한 창일 수 있음)";

        // Windows 10 windows have invisible resize borders; grow by them so the visible edges meet.
        RECT outer, visible;
        if (GetWindowRect(h, out outer) && DwmGetWindowAttribute(h, 9 /* EXTENDED_FRAME_BOUNDS */, out visible, 16) == 0)
        {
            t.Left -= Border(visible.Left - outer.Left);
            t.Top -= Border(visible.Top - outer.Top);
            t.Right += Border(outer.Right - visible.Right);
            t.Bottom += Border(outer.Bottom - visible.Bottom);
            Place(h, t);
        }
        return null;
    }

    static int Border(int n) { return n > 0 && n < 40 ? n : 0; }

    static bool Place(IntPtr h, RECT r)
    {
        return SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, 0x0014); // NOZORDER | NOACTIVATE
    }
}

// The configurable hotkeys. Index i in every array here is one action; its Windows hotkey id is i + 1.
// Saved as "name=Control+Alt+Up" lines in hotkeys.txt next to the exe; an empty value means "not used".
static class Hotkeys
{
    public static readonly string[] Names = { "all-up", "all-down", "one-up", "one-down", "panel", "audio", "top-half", "bottom-half", "other-top", "other-bottom" };
    public static readonly string[] Titles =
    {
        "모든 모니터 밝게", "모든 모니터 어둡게", "커서가 있는 모니터 밝게", "커서가 있는 모니터 어둡게", "조절 창 열기 / 닫기", "소리 출력 장치 전환",
        "현재 창을 위 절반에", "현재 창을 아래 절반에", "다른 모니터 위 절반으로", "다른 모니터 아래 절반으로"
    };
    public static readonly Keys[] Defaults =
    {
        Keys.Control | Keys.Alt | Keys.Up, Keys.Control | Keys.Alt | Keys.Down,
        Keys.Control | Keys.Alt | Keys.Shift | Keys.Up, Keys.Control | Keys.Alt | Keys.Shift | Keys.Down,
        Keys.Control | Keys.Alt | Keys.B, Keys.Control | Keys.Alt | Keys.S,
        Keys.Control | Keys.Alt | Keys.PageUp, Keys.Control | Keys.Alt | Keys.PageDown,
        Keys.Control | Keys.Alt | Keys.Shift | Keys.PageUp, Keys.Control | Keys.Alt | Keys.Shift | Keys.PageDown
    };

    static string FilePath { get { return Path.Combine(Program.Dir, "hotkeys.txt"); } }

    // Missing or unreadable entries fall back to their default.
    public static Keys[] Load()
    {
        Keys[] result = (Keys[])Defaults.Clone();
        if (!File.Exists(FilePath)) return result;
        try
        {
            foreach (string line in File.ReadAllLines(FilePath))
            {
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                int i = Array.IndexOf(Names, line.Substring(0, eq).Trim());
                if (i < 0) continue;
                string value = line.Substring(eq + 1).Trim();
                Keys parsed = Keys.None;
                try
                {
                    if (value.Length > 0)
                        foreach (string part in value.Split('+')) parsed |= (Keys)Enum.Parse(typeof(Keys), part.Trim(), true);
                }
                catch (ArgumentException) { continue; }
                if (parsed == Keys.None || IsUsable(parsed)) result[i] = parsed;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return result;
    }

    public static void Save(Keys[] keys)
    {
        string[] lines = new string[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            string v = "";
            if (keys[i] != Keys.None)
            {
                if ((keys[i] & Keys.Control) != 0) v += "Control+";
                if ((keys[i] & Keys.Alt) != 0) v += "Alt+";
                if ((keys[i] & Keys.Shift) != 0) v += "Shift+";
                v += (keys[i] & Keys.KeyCode).ToString();
            }
            lines[i] = Names[i] + "=" + v;
        }
        File.WriteAllLines(FilePath, lines);
    }

    // A global hotkey takes the key away from every other program, so ordinary keys need Ctrl or Alt.
    // Function and media keys may be used alone.
    public static bool IsUsable(Keys k)
    {
        Keys code = k & Keys.KeyCode;
        if (code == Keys.None || code == Keys.ControlKey || code == Keys.Menu || code == Keys.ShiftKey) return false;
        if ((k & (Keys.Control | Keys.Alt)) != 0) return true;
        return (code >= Keys.F1 && code <= Keys.F24) || (code >= Keys.BrowserBack && code <= Keys.LaunchApplication2);
    }

    public static string Text(Keys k)
    {
        if (k == Keys.None) return "사용 안 함";
        string t = "";
        if ((k & Keys.Control) != 0) t += "Ctrl + ";
        if ((k & Keys.Alt) != 0) t += "Alt + ";
        if ((k & Keys.Shift) != 0) t += "Shift + ";
        return t + KeyName(k & Keys.KeyCode);
    }

    static string KeyName(Keys code)
    {
        if (code >= Keys.D0 && code <= Keys.D9) return ((char)code).ToString();
        switch (code)
        {
            case Keys.Up: return "↑";
            case Keys.Down: return "↓";
            case Keys.Left: return "←";
            case Keys.Right: return "→";
            case Keys.PageUp: return "PageUp";
            case Keys.PageDown: return "PageDown";
            case Keys.Enter: return "Enter";
            case Keys.Back: return "Backspace";
            case Keys.Oemplus: return "=";
            case Keys.OemMinus: return "-";
            case Keys.Oemcomma: return ",";
            case Keys.OemPeriod: return ".";
            case Keys.OemQuestion: return "/";
            case Keys.OemSemicolon: return ";";
            case Keys.OemQuotes: return "'";
            case Keys.OemOpenBrackets: return "[";
            case Keys.OemCloseBrackets: return "]";
            case Keys.OemPipe: return "\\";
            case Keys.Oemtilde: return "`";
        }
        return code.ToString();
    }
}

// Read-only box that shows the key combination pressed while it has focus.
class HotkeyBox : TextBox
{
    Keys value;
    public event EventHandler Changed;
    public event EventHandler Rejected;

    public HotkeyBox()
    {
        ReadOnly = true;
        BackColor = Color.White;
        ImeMode = ImeMode.Disable; // otherwise the Korean IME swallows letter keys
        ShortcutsEnabled = false;
        TextAlign = HorizontalAlignment.Center;
        Text = Hotkeys.Text(Keys.None);
    }

    public Keys Value
    {
        get { return value; }
        set { this.value = value; Text = Hotkeys.Text(value); if (Changed != null) Changed(this, EventArgs.Empty); }
    }

    protected override void OnEnter(EventArgs e) { base.OnEnter(e); BackColor = Color.FromArgb(255, 248, 214); }
    protected override void OnLeave(EventArgs e) { base.OnLeave(e); BackColor = Color.White; }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        Keys code = keyData & Keys.KeyCode;
        // Leave the keys that operate the window itself alone.
        if (keyData == Keys.Tab || keyData == (Keys.Shift | Keys.Tab) || keyData == Keys.Escape || keyData == Keys.Enter || keyData == (Keys.Alt | Keys.F4))
            return base.ProcessCmdKey(ref msg, keyData);
        if (code == Keys.ControlKey || code == Keys.Menu || code == Keys.ShiftKey) return true; // wait for the main key
        if (keyData == Keys.Back || keyData == Keys.Delete) Value = Keys.None;
        else if (Hotkeys.IsUsable(keyData)) Value = keyData;
        else if (Rejected != null) Rejected(this, EventArgs.Empty);
        return true;
    }
}

class HotkeySettings : Form
{
    readonly Osd osd;
    readonly HotkeyBox[] boxes = new HotkeyBox[Hotkeys.Names.Length];
    readonly Label status = new Label();

    public HotkeySettings(Osd owner)
    {
        osd = owner;
        Text = "단축키 설정";
        Font = new Font("Malgun Gothic", 9f);
        BackColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;

        Label hint = new Label();
        hint.Text = "칸을 클릭하고 원하는 키 조합을 누르세요.\nBackspace를 누르면 그 단축키를 쓰지 않습니다.";
        hint.Location = new Point(16, 12);
        hint.Size = new Size(380, 38);
        Controls.Add(hint);

        int y = 58;
        for (int i = 0; i < boxes.Length; i++)
        {
            Label name = new Label();
            name.Text = Hotkeys.Titles[i];
            name.Location = new Point(16, y + 4);
            name.Size = new Size(180, 20);
            Controls.Add(name);

            HotkeyBox box = new HotkeyBox();
            box.Location = new Point(200, y);
            box.Size = new Size(196, 24);
            box.Value = osd.Current[i];
            box.Changed += delegate { status.Text = ""; };
            box.Rejected += delegate { Fail("Ctrl 또는 Alt와 함께 누르세요. (F1~F24, 미디어 키는 단독 가능)"); };
            Controls.Add(box);
            boxes[i] = box;
            y += 32;
        }

        status.ForeColor = Color.FromArgb(192, 0, 0);
        status.Location = new Point(16, y + 2);
        status.Size = new Size(380, 36);
        Controls.Add(status);
        y += 42;

        Button reset = AddButton("기본값", 16, y);
        reset.Click += delegate { for (int i = 0; i < boxes.Length; i++) boxes[i].Value = Hotkeys.Defaults[i]; };
        Button save = AddButton("저장", 220, y);
        save.Click += delegate { SaveAndClose(); };
        Button cancel = AddButton("취소", 312, y);
        cancel.Click += delegate { Close(); };
        AcceptButton = save;
        CancelButton = cancel;
        ClientSize = new Size(412, y + 42);
    }

    Button AddButton(string text, int x, int y)
    {
        Button b = new Button();
        b.Text = text;
        b.Location = new Point(x, y);
        b.Size = new Size(84, 28);
        Controls.Add(b);
        return b;
    }

    void Fail(string text) { status.Text = text; }

    void SaveAndClose()
    {
        Keys[] keys = new Keys[boxes.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i] = boxes[i].Value;
            int same = keys[i] == Keys.None ? -1 : Array.IndexOf(keys, keys[i], 0, i);
            if (same >= 0)
            {
                Fail(Hotkeys.Text(keys[i]) + " 이(가) 두 곳에 지정되어 있습니다.");
                boxes[i].Select();
                return;
            }
        }

        List<int> failed = osd.Register(keys);
        if (failed.Count > 0)
        {
            osd.Unregister(); // this window is still active, so keep them off
            Fail(Hotkeys.Text(keys[failed[0]]) + " 은(는) 다른 프로그램이나 Windows가 쓰고 있습니다.");
            boxes[failed[0]].Select();
            return;
        }
        try { Hotkeys.Save(keys); }
        catch (Exception ex)
        {
            osd.Unregister();
            Fail("저장하지 못했습니다: " + ex.Message);
            return;
        }
        osd.Current = keys;
        Program.ReportHotkeyFailures(failed, keys);
        Close();
    }

    // The global hotkeys are off while this window is active: otherwise pressing a combination
    // that is already in use would run its action instead of reaching the box.
    protected override void OnActivated(EventArgs e) { base.OnActivated(e); osd.Unregister(); }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); osd.Register(osd.Current); }
    protected override void OnFormClosed(FormClosedEventArgs e) { base.OnFormClosed(e); osd.Register(osd.Current); }
}

// Asks the USB receiver of a Corsair HS80 RGB Wireless whether the headset itself is switched on.
// Windows cannot tell: the receiver keeps presenting its sound device while the headset is off.
// The question is a read of the battery level, which only the headset answers. Message format as
// documented by the HeadsetControl and OpenLinkHub projects; nothing is ever written to the headset.
static class Hs80
{
    [StructLayout(LayoutKind.Sequential)] struct INTERFACE_DATA { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct CAPS
    {
        public ushort Usage, UsagePage, InputLength, OutputLength, FeatureLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest;
    }
    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, out CAPS caps);
    [DllImport("setupapi.dll")] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr parent, int flags);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr dev, ref Guid g, int index, ref INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref INTERFACE_DATA data, IntPtr detail, int size, out int needed, IntPtr dev);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string name, uint access, int share, IntPtr sec, int creation, int flags, IntPtr template);
    [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);

    public const int NoReceiver = -2, Off = -1;
    static string path; // the receiver's command channel, looked up again whenever it fails

    // Battery level in percent when the headset is on, otherwise Off or NoReceiver.
    public static int Battery()
    {
        if (path == null) path = FindReceiver();
        if (path == null) return NoReceiver;
        SafeFileHandle h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000 /* OVERLAPPED */, IntPtr.Zero);
        if (h.IsInvalid) { path = null; return NoReceiver; }
        try
        {
            using (FileStream fs = new FileStream(h, FileAccess.ReadWrite, 1, true))
            {
                byte[] ask = new byte[64];
                ask[0] = 0x02; ask[1] = 0x09; ask[2] = 0x02; ask[3] = 0x0F; // report, to headset, get, battery level
                byte[] reply = new byte[64];
                IAsyncResult read = fs.BeginRead(reply, 0, 64, null, null);
                int result = Off;
                System.Diagnostics.Stopwatch time = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    fs.Write(ask, 0, 64);
                    while (time.ElapsedMilliseconds < 400)
                    {
                        if (!read.AsyncWaitHandle.WaitOne(50)) continue;
                        fs.EndRead(read);
                        read = null;
                        if (reply[0] == 0x01 && reply[1] == 0x01 && reply[2] == 0x02) // relayed from the headset
                        {
                            if (reply[3] == 0) result = (reply[4] | reply[5] << 8) / 10;
                            break;
                        }
                        read = fs.BeginRead(reply, 0, 64, null, null); // unrelated event; keep waiting
                    }
                }
                finally
                {
                    if (read != null)
                    {
                        CancelIoEx(h, IntPtr.Zero);
                        try { fs.EndRead(read); } catch (IOException) { } catch (OperationCanceledException) { }
                    }
                }
                return result;
            }
        }
        catch (IOException) { path = null; return NoReceiver; }
    }

    static string FindReceiver()
    {
        Guid g;
        HidD_GetHidGuid(out g);
        IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); // present device interfaces
        if (set == new IntPtr(-1)) return null;
        try
        {
            INTERFACE_DATA data = new INTERFACE_DATA();
            data.Size = Marshal.SizeOf(typeof(INTERFACE_DATA));
            for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref data); i++)
            {
                int size, ignored;
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out size, IntPtr.Zero);
                if (size <= 0) continue;
                string p = null;
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, size, out ignored, IntPtr.Zero))
                        p = Marshal.PtrToStringUni(new IntPtr(buffer.ToInt64() + 4));
                }
                finally { Marshal.FreeHGlobal(buffer); }
                if (p == null || p.IndexOf("vid_1b1c&pid_0a73", StringComparison.OrdinalIgnoreCase) < 0) continue;
                using (SafeFileHandle h = CreateFile(p, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    IntPtr parsed;
                    if (h.IsInvalid || !HidD_GetPreparsedData(h, out parsed)) continue;
                    CAPS caps;
                    HidP_GetCaps(parsed, out caps);
                    HidD_FreePreparsedData(parsed);
                    if (caps.UsagePage == 0xFF42 && caps.InputLength == 64 && caps.OutputLength == 64) return p;
                }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return null;
    }
}

// Switches the sound output to a headset when it comes on and back when it goes off. Headsets whose
// sound device appears and disappears are followed through Windows, the HS80 through its receiver.
class HeadsetWatch
{
    const int POLL_MS = 3000;
    readonly Action<string> switched;
    readonly Dictionary<string, bool> known = new Dictionary<string, bool>(); // device id -> was on
    string lastOther; // the output used before the headset took over
    int misses;

    public HeadsetWatch(Action<string> onSwitched)
    {
        switched = onSwitched;
        Thread t = new Thread(Run);
        t.IsBackground = true;
        t.Start();
    }

    static string SettingPath { get { return Path.Combine(Program.Dir, "no-headset-switch"); } }

    // On unless the marker file exists.
    public static bool Enabled
    {
        get { return !File.Exists(SettingPath); }
        set { if (value) File.Delete(SettingPath); else File.WriteAllText(SettingPath, ""); }
    }

    void Run()
    {
        string lastError = null;
        while (true)
        {
            try
            {
                if (Enabled) Check(); else known.Clear();
                lastError = null;
            }
            catch (Exception ex)
            {
                if (ex.Message != lastError) Program.Log("headset check failed: " + ex.Message);
                lastError = ex.Message;
            }
            Thread.Sleep(POLL_MS);
        }
    }

    void Check()
    {
        List<AudioDev> list = Audio.List();
        AudioDev current = list.Find(delegate(AudioDev a) { return a.IsDefault; });
        if (current != null && !current.IsHeadset) lastOther = current.Id;

        Dictionary<string, bool> now = new Dictionary<string, bool>();
        foreach (string id in known.Keys) now[id] = false; // gone unless listed below
        AudioDev arrived = null;
        foreach (AudioDev dev in list)
        {
            if (!dev.IsHeadset) continue;
            bool before, on = true, asked = false;
            bool seen = known.TryGetValue(dev.Id, out before);
            if (dev.Name.IndexOf("HS80", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int battery = Hs80.Battery();
                if (battery != Hs80.NoReceiver)
                {
                    asked = true;
                    on = battery >= 0;
                    // One lost answer is not a switched-off headset.
                    misses = on ? 0 : misses + 1;
                    if (!on && seen && before && misses < 2) on = true;
                }
            }
            // First look: leave an ordinary headset as the user had it, but line up one that can be asked.
            if (!seen) before = asked ? !on : on;
            now[dev.Id] = on;
            if (on && !before) arrived = dev;
            else if (!on && before) Left(dev.Id, dev.Name, list, current);
        }
        foreach (KeyValuePair<string, bool> kv in known)
            if (kv.Value && !list.Exists(delegate(AudioDev a) { return a.Id == kv.Key; })) Left(kv.Key, "headset", list, current);

        known.Clear();
        foreach (KeyValuePair<string, bool> kv in now) known[kv.Key] = kv.Value;

        if (arrived != null)
        {
            Program.Log("headset on: " + arrived.Name);
            if (!arrived.IsDefault) Switch(arrived);
        }
    }

    void Left(string id, string name, List<AudioDev> list, AudioDev current)
    {
        Program.Log("headset off: " + name);
        // If something else is in use already (the user's choice), leave it.
        if (current != null && current.Id != id) return;
        AudioDev target = list.Find(delegate(AudioDev a) { return a.Id == lastOther; });
        if (target == null) target = list.Find(delegate(AudioDev a) { return a.Form == 1; });
        if (target == null) target = list.Find(delegate(AudioDev a) { return !a.IsHeadset; });
        if (target != null) Switch(target);
    }

    void Switch(AudioDev dev)
    {
        bool ok = Audio.SetDefault(dev.Id);
        Program.Log((ok ? "sound output -> " : "could not switch to ") + dev.Name);
        if (ok) switched("소리  " + dev.Name);
    }
}

// What to do once after signing in to Windows. Saved as "name=value" lines in routine.txt next to the
// exe; without that file nothing happens.
class Routine
{
    public bool Enabled;
    public int Delay = 5;        // seconds after the app starts
    public int Brightness = -1;  // -1: leave alone
    public int Volume = -1;
    public List<string> Open = new List<string>(); // programs, files, shortcuts, folders or web addresses

    static string FilePath { get { return Path.Combine(Program.Dir, "routine.txt"); } }
    public static bool Exists { get { return File.Exists(FilePath); } }

    public static Routine Load()
    {
        Routine r = new Routine();
        if (!Exists) return r;
        foreach (string line in File.ReadAllLines(FilePath))
        {
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            string name = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
            int n;
            bool number = int.TryParse(value, out n);
            if (name == "enabled") r.Enabled = value == "1";
            else if (name == "delay" && number) r.Delay = Math.Max(0, Math.Min(300, n));
            else if (name == "brightness" && number) r.Brightness = Math.Max(-1, Math.Min(100, n));
            else if (name == "volume" && number) r.Volume = Math.Max(-1, Math.Min(100, n));
            else if (name == "open" && value.Length > 0) r.Open.Add(value);
        }
        return r;
    }

    public void Save()
    {
        List<string> lines = new List<string>();
        lines.Add("enabled=" + (Enabled ? "1" : "0"));
        lines.Add("delay=" + Delay);
        lines.Add("brightness=" + Brightness);
        lines.Add("volume=" + Volume);
        foreach (string item in Open) lines.Add("open=" + item);
        File.WriteAllLines(FilePath, lines.ToArray());
    }

    // True only for the first call after signing in, so restarting the app does not repeat the routine.
    // The mark is a volatile registry key, which Windows itself drops when the user signs out.
    static bool FirstTimeThisSignIn()
    {
        const string name = @"Software\WinQuickControls-RoutineDone";
        using (Microsoft.Win32.RegistryKey old = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(name))
            if (old != null) return false;
        using (Microsoft.Win32.Registry.CurrentUser.CreateSubKey(name, Microsoft.Win32.RegistryKeyPermissionCheck.Default, Microsoft.Win32.RegistryOptions.Volatile)) { }
        return true;
    }

    public static void RunAtSignIn(Action<string> notify)
    {
        try
        {
            if (!FirstTimeThisSignIn()) return;
            Routine r = Load();
            if (r.Enabled) r.Start(r.Delay, notify);
        }
        catch (Exception ex) { Program.Log("routine: " + ex.Message); }
    }

    // Runs in the background; a step that fails is reported and does not stop the others.
    public void Start(int delay, Action<string> notify)
    {
        Thread t = new Thread(delegate()
        {
            Thread.Sleep(delay * 1000);
            List<string> problems = new List<string>();
            if (Brightness >= 0)
            {
                // Right after signing in the monitors may not answer yet.
                int count = 0;
                for (int attempt = 0; attempt < 5 && count == 0; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(2000);
                    count = Ddc.Apply(delegate(int c) { return Brightness; }, IntPtr.Zero).Count;
                }
                if (count == 0) problems.Add("밝기");
            }
            if (Volume >= 0)
            {
                bool ok = false;
                try { ok = Audio.SetVolume(Volume); } catch (Exception ex) { Program.Log("routine: volume: " + ex.Message); }
                if (!ok) problems.Add("음량");
            }
            foreach (string item in Open)
            {
                try
                {
                    System.Diagnostics.ProcessStartInfo info = new System.Diagnostics.ProcessStartInfo(Environment.ExpandEnvironmentVariables(item));
                    info.UseShellExecute = true;
                    if (File.Exists(info.FileName)) info.WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(info.FileName));
                    using (System.Diagnostics.Process.Start(info)) { }
                }
                catch (Exception ex)
                {
                    Program.Log("routine: could not open " + item + ": " + ex.Message);
                    problems.Add(ShortName(item));
                }
            }
            Program.Log("routine finished" + (problems.Count == 0 ? "" : ", failed: " + string.Join(", ", problems.ToArray())));
            notify(problems.Count == 0 ? "시작 루틴 완료" : "시작 루틴 실패: " + string.Join(", ", problems.ToArray()));
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA); // some shell handlers need it
        t.Start();
    }

    static string ShortName(string item)
    {
        int cut = item.TrimEnd('\\', '/').LastIndexOfAny(new char[] { '\\', '/' });
        return cut < 0 ? item : item.Substring(cut + 1);
    }
}

class RoutineSettings : Form
{
    readonly CheckBox enabled = new CheckBox(), useBrightness = new CheckBox(), useVolume = new CheckBox();
    readonly NumericUpDown brightness = new NumericUpDown(), volume = new NumericUpDown(), delay = new NumericUpDown();
    readonly ListBox list = new ListBox();
    readonly TextBox entry = new TextBox();
    readonly Label status = new Label();

    public RoutineSettings(Action<string> notify)
    {
        Text = "시작 루틴 설정";
        Font = new Font("Malgun Gothic", 9f);
        BackColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;

        Routine r = Routine.Load();
        AddCheck(enabled, "Windows에 로그인할 때 한 번 실행", 14, r.Enabled || !Routine.Exists);
        AddLabel("로그인 후 대기 (초)", 32, 47);
        AddNumber(delay, 44, 300, r.Delay);
        AddCheck(useBrightness, "모든 모니터 밝기", 76, r.Brightness >= 0);
        AddNumber(brightness, 76, 100, r.Brightness >= 0 ? r.Brightness : 50);
        AddCheck(useVolume, "음량", 108, r.Volume >= 0);
        AddNumber(volume, 108, 100, r.Volume >= 0 ? r.Volume : 30);
        // Changing a number means it is wanted.
        brightness.ValueChanged += delegate { useBrightness.Checked = true; };
        volume.ValueChanged += delegate { useVolume.Checked = true; };

        AddLabel("열기 (프로그램, 파일, 폴더, 웹 주소)", 16, 146);
        list.Location = new Point(16, 168);
        list.Size = new Size(380, 110);
        list.HorizontalScrollbar = true;
        foreach (string item in r.Open) list.Items.Add(item);
        list.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
        Controls.Add(list);

        entry.Location = new Point(16, 286);
        entry.Size = new Size(200, 24);
        Controls.Add(entry);
        AddButton("추가", 222, 284, 52).Click += delegate { AddEntry(); };
        AddButton("찾기...", 278, 284, 60).Click += delegate { Browse(); };
        AddButton("삭제", 342, 284, 54).Click += delegate { RemoveSelected(); };

        status.ForeColor = Color.FromArgb(192, 0, 0);
        status.Location = new Point(16, 318);
        status.Size = new Size(380, 20);
        Controls.Add(status);

        AddButton("지금 실행", 16, 342, 90).Click += delegate { Collect().Start(0, notify); };
        Button save = AddButton("저장", 220, 342, 84);
        save.Click += delegate
        {
            try { Collect().Save(); Close(); }
            catch (Exception ex) { status.Text = "저장하지 못했습니다: " + ex.Message; }
        };
        Button cancel = AddButton("취소", 312, 342, 84);
        cancel.Click += delegate { Close(); };
        CancelButton = cancel;
        // Enter adds the typed item while the cursor is in the text box, otherwise it saves.
        AcceptButton = save;
        entry.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { AddEntry(); e.SuppressKeyPress = true; } };
        entry.Enter += delegate { AcceptButton = null; };
        entry.Leave += delegate { AcceptButton = save; };
        ClientSize = new Size(412, 384);
    }

    Routine Collect()
    {
        AddEntry(); // include something typed but not yet added
        Routine r = new Routine();
        r.Enabled = enabled.Checked;
        r.Delay = (int)delay.Value;
        r.Brightness = useBrightness.Checked ? (int)brightness.Value : -1;
        r.Volume = useVolume.Checked ? (int)volume.Value : -1;
        foreach (string item in list.Items) r.Open.Add(item);
        return r;
    }

    void AddEntry()
    {
        string text = entry.Text.Trim().Trim('"');
        if (text.Length == 0) return;
        if (text.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) text = "https://" + text;
        if (!list.Items.Contains(text)) list.Items.Add(text);
        entry.Clear();
    }

    void Browse()
    {
        using (OpenFileDialog dialog = new OpenFileDialog())
        {
            dialog.Title = "로그인할 때 열 프로그램이나 파일";
            dialog.Filter = "모든 파일|*.*";
            dialog.DereferenceLinks = false; // keep shortcuts, they carry the program's arguments
            dialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
            dialog.Multiselect = true;
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            foreach (string file in dialog.FileNames) if (!list.Items.Contains(file)) list.Items.Add(file);
        }
    }

    void RemoveSelected()
    {
        int i = list.SelectedIndex;
        if (i < 0) return;
        list.Items.RemoveAt(i);
        if (list.Items.Count > 0) list.SelectedIndex = Math.Min(i, list.Items.Count - 1);
    }

    void AddCheck(CheckBox box, string text, int y, bool on)
    {
        box.Text = text;
        box.Location = new Point(16, y);
        box.Size = new Size(300, 24);
        box.Checked = on;
        Controls.Add(box);
    }

    void AddLabel(string text, int x, int y)
    {
        Label l = new Label();
        l.Text = text;
        l.AutoSize = true;
        l.Location = new Point(x, y);
        Controls.Add(l);
    }

    void AddNumber(NumericUpDown num, int y, int max, int value)
    {
        num.Maximum = max;
        num.Value = value;
        num.TextAlign = HorizontalAlignment.Right;
        num.Location = new Point(336, y);
        num.Size = new Size(60, 24);
        Controls.Add(num);
    }

    Button AddButton(string text, int x, int y, int width)
    {
        Button b = new Button();
        b.Text = text;
        b.Location = new Point(x, y);
        b.Size = new Size(width, 28);
        Controls.Add(b);
        return b;
    }
}

// Small on-screen readout shown after a hotkey; also owns the global hotkeys.
class Osd : Form
{
    const int WM_HOTKEY = 0x0312;
    const int ID_UP = 1, ID_DOWN = 2, ID_ONE_UP = 3, ID_ONE_DOWN = 4, ID_PANEL = 5, ID_AUDIO = 6, ID_TOP = 7, ID_BOTTOM = 8, ID_OTHER_TOP = 9, ID_OTHER_BOTTOM = 10;
    const int STEP = 10;

    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    readonly Label label = new Label();
    readonly System.Windows.Forms.Timer hideTimer = new System.Windows.Forms.Timer();
    public BrightnessPanel Panel;
    public event EventHandler HotkeysChanged;
    Keys[] current;
    HotkeySettings settings;
    RoutineSettings routineSettings;

    public Osd()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(260, 64);
        BackColor = Color.FromArgb(32, 32, 32);
        Opacity = 0.9;
        label.Dock = DockStyle.Fill;
        label.ForeColor = Color.White;
        label.Font = new Font("Segoe UI", 16f);
        label.TextAlign = ContentAlignment.MiddleCenter;
        Controls.Add(label);
        hideTimer.Interval = 1200;
        hideTimer.Tick += delegate { hideTimer.Stop(); Hide(); };

        IntPtr h = Handle; // force handle creation so hotkeys work while hidden
        current = Hotkeys.Load();
        Program.ReportHotkeyFailures(Register(current), current);
    }

    // The combinations in effect, in the order of Hotkeys.Names.
    public Keys[] Current
    {
        get { return current; }
        set { current = value; if (HotkeysChanged != null) HotkeysChanged(this, EventArgs.Empty); }
    }

    // Replaces all registered hotkeys; returns the indexes Windows refused (already taken elsewhere).
    public List<int> Register(Keys[] keys)
    {
        const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4;
        Unregister();
        List<int> failed = new List<int>();
        for (int i = 0; i < keys.Length; i++)
        {
            if (keys[i] == Keys.None) continue;
            uint mods = 0;
            if ((keys[i] & Keys.Control) != 0) mods |= MOD_CONTROL;
            if ((keys[i] & Keys.Alt) != 0) mods |= MOD_ALT;
            if ((keys[i] & Keys.Shift) != 0) mods |= MOD_SHIFT;
            if (!RegisterHotKey(Handle, i + 1, mods, (uint)(keys[i] & Keys.KeyCode))) failed.Add(i);
        }
        return failed;
    }

    public void Unregister()
    {
        for (int id = ID_UP; id <= ID_OTHER_BOTTOM; id++) UnregisterHotKey(Handle, id);
    }

    // Shows a message from a background thread.
    public void Notify(string text)
    {
        BeginInvoke((MethodInvoker)delegate
        {
            if (Panel != null && Panel.Visible) Panel.Reload();
            ShowText(text, Screen.PrimaryScreen);
        });
    }

    public void OpenRoutineSettings()
    {
        if (routineSettings == null || routineSettings.IsDisposed) routineSettings = new RoutineSettings(Notify);
        routineSettings.Show();
        routineSettings.Activate();
    }

    public void OpenSettings()
    {
        if (settings == null || settings.IsDisposed) settings = new HotkeySettings(this);
        settings.Show();
        settings.Activate();
    }
    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008; // NOACTIVATE | TOOLWINDOW | TOPMOST
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY)
        {
            int id = m.WParam.ToInt32();
            if (id == ID_PANEL)
            {
                if (Panel != null) Panel.Toggle();
            }
            else if (id == ID_AUDIO)
            {
                string text;
                try
                {
                    AudioDev dev = Audio.Next();
                    text = dev == null ? "소리 출력 장치 없음" : "소리  " + dev.Name;
                }
                catch (Exception ex) { text = "소리 전환 실패: " + ex.Message; }
                if (Panel != null && Panel.Visible) Panel.Reload();
                ShowText(text, Screen.FromPoint(Cursor.Position));
            }
            else if (id >= ID_TOP && id <= ID_OTHER_BOTTOM)
            {
                string problem = WindowSnap.ToHalf(id == ID_TOP || id == ID_OTHER_TOP, id >= ID_OTHER_TOP);
                if (problem != null) ShowText(problem, Screen.FromPoint(Cursor.Position));
            }
            else
            {
                int delta = (id == ID_UP || id == ID_ONE_UP) ? STEP : -STEP;
                // The Shift variants change only the monitor the mouse pointer is on.
                bool single = id == ID_ONE_UP || id == ID_ONE_DOWN;
                Point cursor = Cursor.Position;
                List<Mon> values = Ddc.Apply(delegate(int cur) { return cur + delta; }, single ? Ddc.MonitorAt(cursor) : IntPtr.Zero);
                if (Panel != null && Panel.Visible) Panel.Reload();
                else ShowText(values.Count == 0 ? "밝기 조절 불가" : "밝기  " + Ddc.Format(values), single ? Screen.FromPoint(cursor) : Screen.PrimaryScreen);
            }
        }
        base.WndProc(ref m);
    }

    void ShowText(string text, Screen screen)
    {
        label.Text = text;
        // Device names can be long; grow the readout to fit.
        Width = Math.Max(260, TextRenderer.MeasureText(text, label.Font).Width + 48);
        Rectangle wa = screen.WorkingArea;
        Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Bottom - Height - 80);
        if (!Visible) Show();
        hideTimer.Stop();
        hideTimer.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Unregister();
        base.OnFormClosed(e);
    }
}

// Popup with a brightness slider per monitor (plus one for all of them), the sound output choice
// and a volume slider; every slider has a number box next to it. Closes when it loses focus.
class BrightnessPanel : Form
{
    class Row { public IntPtr H; public TrackBar Bar; }

    readonly List<Row> rows = new List<Row>();
    readonly Dictionary<IntPtr, int> pending = new Dictionary<IntPtr, int>();
    readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer outsideClick = new System.Windows.Forms.Timer();
    TrackBar allBar;
    TrackBar volumeBar;
    bool loading;
    DateTime hiddenAt = DateTime.MinValue;
    public event EventHandler SettingsRequested;
    public event EventHandler RoutineRequested;

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr pid);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    // Windows refuses to give focus to a window opened from a global hotkey unless the calling
    // thread shares input state with the current foreground window, so attach for the switch.
    void ForceActivate()
    {
        uint me = GetCurrentThreadId();
        uint other = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
        bool attach = other != 0 && other != me;
        if (attach) AttachThreadInput(me, other, true);
        SetForegroundWindow(Handle);
        if (attach) AttachThreadInput(me, other, false);
        if (GetForegroundWindow() != Handle)
        {
            // Second attempt: Windows lifts its foreground lock for the process that received the
            // last input event, so inject a key press that no application reacts to and try again.
            keybd_event(0xFC, 0, 0, UIntPtr.Zero);
            keybd_event(0xFC, 0, 2, UIntPtr.Zero);
            SetForegroundWindow(Handle);
        }
        Activate();
    }

    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    void Dismiss()
    {
        outsideClick.Stop();
        // Reading Value commits a number that was typed but not yet confirmed with Enter.
        foreach (Control c in Controls)
        {
            NumericUpDown num = c as NumericUpDown;
            if (num != null) { decimal committed = num.Value; }
        }
        Flush();
        hiddenAt = DateTime.Now;
        Hide();
    }

    public BrightnessPanel()
    {
        // Safety net for when the panel never got focus (so Deactivate never fires):
        // close it on any mouse press outside its bounds.
        outsideClick.Interval = 100;
        outsideClick.Tick += delegate
        {
            if (!Visible) { outsideClick.Stop(); return; }
            bool pressed = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
            if (pressed && !Bounds.Contains(Cursor.Position)) Dismiss();
        };
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.White;
        Font = new Font("Malgun Gothic", 9f);
        KeyPreview = true;
        Width = 340;
        // Sliders fire many changes while dragging and DDC/CI is slow, so send only the latest value.
        debounce.Interval = 150;
        debounce.Tick += delegate { Flush(); };
    }

    public void Toggle()
    {
        if (Visible) { Dismiss(); return; }
        // A click on the tray icon first deactivates (hides) the panel; don't reopen it on that same click.
        if ((DateTime.Now - hiddenAt).TotalMilliseconds < 300) return;
        Reload();
        Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(wa.Right - Width - 12, wa.Bottom - Height - 12);
        Show();
        ForceActivate();
        outsideClick.Start();
        if (allBar != null) allBar.Select();
        else if (rows.Count > 0) rows[0].Bar.Select();
    }

    public void Reload()
    {
        loading = true;
        while (Controls.Count > 0) Controls[0].Dispose();
        rows.Clear();
        allBar = null;
        volumeBar = null;

        int y = 12;
        Label title = new Label();
        title.Text = "모니터 밝기";
        title.Font = new Font(Font, FontStyle.Bold);
        title.AutoSize = true;
        title.Location = new Point(14, y);
        Controls.Add(title);
        y += 30;

        // One entry per display; mirrored displays share a handle and are moved together.
        List<Mon> mons = new List<Mon>();
        foreach (Mon m in Ddc.Apply(delegate(int c) { return c; }, IntPtr.Zero))
        {
            IntPtr mh = m.H;
            if (!mons.Exists(delegate(Mon x) { return x.H == mh; })) mons.Add(m);
        }

        if (mons.Count == 0)
        {
            Label none = new Label();
            none.Text = "밝기를 조절할 수 있는 모니터가 없습니다.";
            none.AutoSize = true;
            none.Location = new Point(14, y);
            Controls.Add(none);
            y += 30;
        }
        else
        {
            if (mons.Count > 1)
            {
                int sum = 0;
                foreach (Mon m in mons) sum += m.Value;
                AddRow("모두", sum / mons.Count, 0, 100, out allBar, ref y);
                allBar.ValueChanged += delegate { OnAllChanged(); };
            }
            int index = 1;
            foreach (Mon m in mons)
            {
                Screen screen = ScreenOf(m.H);
                string name = screen == null ? null : MonitorNames.For(screen);
                string text = name != null ? name : "모니터 " + index;
                if (screen != null) text += "  (" + screen.Bounds.Width + "×" + screen.Bounds.Height + (screen.Primary ? ", 주 모니터" : "") + ")";
                Row row = new Row();
                row.H = m.H;
                AddRow(text, m.Value, m.Min, m.Max, out row.Bar, ref y);
                Row captured = row;
                row.Bar.ValueChanged += delegate { OnRowChanged(captured); };
                rows.Add(row);
                index++;
            }
        }
        // Sound output: one radio button per active device, the current default checked.
        List<AudioDev> outputs;
        try { outputs = Audio.List(); } catch { outputs = new List<AudioDev>(); }
        if (outputs.Count > 0)
        {
            y += 6;
            Label audioTitle = new Label();
            audioTitle.Text = "소리 출력";
            audioTitle.Font = new Font(Font, FontStyle.Bold);
            audioTitle.AutoSize = true;
            audioTitle.Location = new Point(14, y);
            Controls.Add(audioTitle);
            y += 28;
            foreach (AudioDev dev in outputs)
            {
                RadioButton rb = new RadioButton();
                rb.Text = dev.Name;
                rb.AutoSize = false;
                rb.AutoEllipsis = true;
                rb.Location = new Point(16, y);
                rb.Size = new Size(310, 24);
                rb.Checked = dev.IsDefault;
                string deviceId = dev.Id;
                rb.CheckedChanged += delegate
                {
                    if (loading || !rb.Checked) return;
                    try { Audio.SetDefault(deviceId); } catch { }
                    // Each device has its own volume; show the newly selected one's.
                    int now = -1;
                    try { now = Audio.GetVolume(); } catch { }
                    if (volumeBar != null && now >= 0) { loading = true; volumeBar.Value = now; loading = false; }
                };
                Controls.Add(rb);
                y += 26;
            }

            if (outputs.Exists(delegate(AudioDev a) { return a.IsHeadset; }))
            {
                CheckBox auto = new CheckBox();
                auto.Text = "헤드셋을 켜고 끌 때 자동 전환";
                auto.Location = new Point(16, y);
                auto.Size = new Size(310, 24);
                auto.Checked = HeadsetWatch.Enabled;
                auto.CheckedChanged += delegate { try { HeadsetWatch.Enabled = auto.Checked; } catch { } };
                Controls.Add(auto);
                y += 26;
            }

            int volume = -1;
            try { volume = Audio.GetVolume(); } catch { }
            if (volume >= 0)
            {
                y += 6;
                AddRow("음량", volume, 0, 100, out volumeBar, ref y);
                volumeBar.ValueChanged += delegate
                {
                    if (loading) return;
                    try { Audio.SetVolume(volumeBar.Value); } catch { }
                };
            }
        }
        LinkLabel link = new LinkLabel();
        link.Text = "단축키 설정";
        link.AutoSize = true;
        link.Location = new Point(14, y + 2);
        link.LinkClicked += delegate { if (SettingsRequested != null) SettingsRequested(this, EventArgs.Empty); };
        Controls.Add(link);
        LinkLabel routine = new LinkLabel();
        routine.Text = "시작 루틴 설정";
        routine.AutoSize = true;
        routine.Location = new Point(110, y + 2);
        routine.LinkClicked += delegate { if (RoutineRequested != null) RoutineRequested(this, EventArgs.Empty); };
        Controls.Add(routine);
        y += 24;

        Height = y + 8;
        loading = false;
        Invalidate();
    }

    // Adds a caption, a slider and a number box that mirror each other. Callers only listen to the
    // slider's ValueChanged; a number typed into the box arrives there too.
    void AddRow(string text, int value, int min, int max, out TrackBar bar, ref int y)
    {
        Label name = new Label();
        name.Text = text;
        name.AutoSize = true;
        name.Location = new Point(14, y);
        Controls.Add(name);
        y += 20;

        bar = new TrackBar();
        bar.AutoSize = false;
        bar.TickStyle = TickStyle.None;
        bar.Minimum = min;
        bar.Maximum = max;
        bar.SmallChange = 5;
        bar.LargeChange = 10;
        bar.Value = Math.Max(min, Math.Min(max, value));
        bar.Location = new Point(8, y);
        bar.Size = new Size(256, 30);
        Controls.Add(bar);

        NumericUpDown num = new NumericUpDown();
        num.Minimum = min;
        num.Maximum = max;
        num.Value = bar.Value;
        num.TextAlign = HorizontalAlignment.Right;
        num.Location = new Point(270, y + 1);
        num.Size = new Size(56, 23);
        Controls.Add(num);

        // Select the old number when the box gets focus so typing replaces it instead of appending.
        // Deferred, because a mouse click would otherwise clear the selection right after.
        num.Enter += delegate { BeginInvoke((MethodInvoker)delegate { if (!num.IsDisposed) num.Select(0, num.Text.Length); }); };

        TrackBar slider = bar;
        slider.ValueChanged += delegate { if (num.Value != slider.Value) num.Value = slider.Value; };
        num.ValueChanged += delegate { if (slider.Value != (int)num.Value) slider.Value = (int)num.Value; };
        y += 40;
    }

    void OnRowChanged(Row row)
    {
        if (loading) return;
        pending[row.H] = row.Bar.Value;
        debounce.Stop();
        debounce.Start();
    }

    void OnAllChanged()
    {
        if (loading) return;
        loading = true;
        foreach (Row row in rows)
        {
            row.Bar.Value = Math.Max(row.Bar.Minimum, Math.Min(row.Bar.Maximum, allBar.Value));
            pending[row.H] = row.Bar.Value;
        }
        loading = false;
        debounce.Stop();
        debounce.Start();
    }

    void Flush()
    {
        debounce.Stop();
        if (pending.Count == 0) return;
        List<KeyValuePair<IntPtr, int>> todo = new List<KeyValuePair<IntPtr, int>>(pending);
        pending.Clear();
        foreach (KeyValuePair<IntPtr, int> kv in todo)
        {
            int v = kv.Value;
            Ddc.Apply(delegate(int c) { return v; }, kv.Key);
        }
    }

    static Screen ScreenOf(IntPtr h)
    {
        foreach (Screen s in Screen.AllScreens)
        {
            Point center = new Point(s.Bounds.Left + s.Bounds.Width / 2, s.Bounds.Top + s.Bounds.Height / 2);
            if (Ddc.MonitorAt(center) == h) return s;
        }
        return null;
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (Visible) Dismiss();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) Dismiss();
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (Pen pen = new Pen(Color.FromArgb(160, 160, 160)))
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

static class Program
{
    internal static string Dir { get { return Path.GetDirectoryName(Application.ExecutablePath); } }

    internal static void Log(string message)
    {
        try
        {
            string path = Path.Combine(Dir, "app.log");
            if (File.Exists(path) && new FileInfo(path).Length > 200 * 1024) File.Delete(path);
            File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine);
        }
        catch { }
    }

    // error.log exists only while some hotkey could not be registered.
    internal static void ReportHotkeyFailures(List<int> failed, Keys[] keys)
    {
        try
        {
            string path = Path.Combine(Dir, "error.log");
            if (failed.Count == 0) { File.Delete(path); return; }
            string names = string.Join(", ", failed.ConvertAll(delegate(int i) { return Hotkeys.Text(keys[i]); }).ToArray());
            File.WriteAllText(path, DateTime.Now + " hotkey registration failed: " + names);
        }
        catch { }
    }

    static Icon MakeIcon()
    {
        using (Bitmap bmp = new Bitmap(32, 32))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (Pen ray = new Pen(Color.White, 3f))
                {
                    ray.StartCap = LineCap.Round;
                    ray.EndCap = LineCap.Round;
                    for (int i = 0; i < 8; i++)
                    {
                        double a = i * Math.PI / 4;
                        g.DrawLine(ray, 16 + (float)(Math.Cos(a) * 11), 16 + (float)(Math.Sin(a) * 11), 16 + (float)(Math.Cos(a) * 14.5), 16 + (float)(Math.Sin(a) * 14.5));
                    }
                }
                using (Brush sun = new SolidBrush(Color.FromArgb(255, 200, 40))) g.FillEllipse(sun, 8, 8, 16, 16);
                using (Pen edge = new Pen(Color.White, 1.5f)) g.DrawEllipse(edge, 8, 8, 16, 16);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            List<Mon> r;
            if (args[0] == "--headset")
            {
                int b = Hs80.Battery();
                File.WriteAllText(Path.Combine(Dir, "last.txt"), b == Hs80.NoReceiver ? "no receiver" : b == Hs80.Off ? "off" : "on " + b + "%");
                return 0;
            }
            if (args[0].StartsWith("--audio"))
            {
                // --audio-list | --audio-next | --audio-set <device id> | --audio-volume [0-100]
                if (args[0] == "--audio-volume")
                {
                    if (args.Length > 1) Audio.SetVolume(int.Parse(args[1]));
                    File.WriteAllText(Path.Combine(Dir, "last.txt"), Audio.GetVolume().ToString());
                    return 0;
                }
                if (args[0] == "--audio-next") Audio.Next();
                else if (args[0] == "--audio-set" && args.Length > 1) Audio.SetDefault(args[1]);
                else if (args[0] != "--audio-list") return 2;
                List<string> lines = new List<string>();
                foreach (AudioDev a in Audio.List()) lines.Add((a.IsDefault ? "* " : "  ") + a.Name + " | " + a.Id);
                File.WriteAllLines(Path.Combine(Dir, "last.txt"), lines.ToArray());
                return 0;
            }
            if (args[0] == "--up") r = Ddc.Apply(delegate(int c) { return c + 10; }, IntPtr.Zero);
            else if (args[0] == "--down") r = Ddc.Apply(delegate(int c) { return c - 10; }, IntPtr.Zero);
            else if (args[0] == "--get") r = Ddc.Apply(delegate(int c) { return c; }, IntPtr.Zero);
            else if (args[0] == "--set" && args.Length > 1)
            {
                // "--set 50" sets every monitor; "--set 40,50" sets them one by one in enumeration order.
                string[] parts = args[1].Split(',');
                int i = 0;
                r = Ddc.Apply(delegate(int c) { int v = int.Parse(parts[Math.Min(i, parts.Length - 1)]); i++; return v; }, IntPtr.Zero);
            }
            else return 2;
            File.WriteAllText(Path.Combine(Dir, "last.txt"), string.Join(",", r.ConvertAll(delegate(Mon m) { return m.Value.ToString(); }).ToArray()));
            return r.Count > 0 ? 0 : 1;
        }

        bool first;
        using (Mutex mx = new Mutex(true, "WinQuickControls_SingleInstance", out first))
        {
            if (!first) return 0;

            // Keep a small record of starts and exits, so that an unexplained disappearance can be
            // told apart: a start with no matching exit line means the process was killed from outside.
            Log("started (pid " + System.Diagnostics.Process.GetCurrentProcess().Id + ")");
            Application.ApplicationExit += delegate { Log("exited normally"); };
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log("error (kept running): " + e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log("fatal error: " + e.ExceptionObject); };
            Microsoft.Win32.SystemEvents.SessionEnding += delegate(object s, Microsoft.Win32.SessionEndingEventArgs e) { Log("Windows session ending (" + e.Reason + ")"); };

            Application.EnableVisualStyles();
            Osd osd = new Osd();
            BrightnessPanel panel = new BrightnessPanel();
            osd.Panel = panel;

            new HeadsetWatch(osd.Notify);
            Routine.RunAtSignIn(osd.Notify);
            panel.SettingsRequested += delegate { osd.OpenSettings(); };
            panel.RoutineRequested += delegate { osd.OpenRoutineSettings(); };

            NotifyIcon tray = new NotifyIcon();
            tray.Icon = MakeIcon();
            EventHandler updateTip = delegate
            {
                Keys open = osd.Current[Array.IndexOf(Hotkeys.Names, "panel")];
                tray.Text = "밝기 · 소리 출력" + (open == Keys.None ? "" : " (" + Hotkeys.Text(open) + ")");
            };
            updateTip(null, null);
            osd.HotkeysChanged += updateTip;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("밝기 · 소리 출력 열기", null, delegate { panel.Toggle(); });
            menu.Items.Add("단축키 설정...", null, delegate { osd.OpenSettings(); });
            menu.Items.Add("시작 루틴 설정...", null, delegate { osd.OpenRoutineSettings(); });
            menu.Items.Add("종료", null, delegate { Application.Exit(); });
            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) panel.Toggle(); };
            tray.Visible = true;

            Application.Run();
            tray.Visible = false;
            tray.Dispose();
        }
        return 0;
    }
}
