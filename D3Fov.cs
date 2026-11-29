// D3Fov v4 - raises Diablo III's zoom-out limit.
//
// The camera's zoom value is always 0.5 when fully zoomed in, but its ADDRESS changes every launch.
// This tool finds that address for you:
//   One-time setup: in game tap F7. The tool scrolls in/out by itself (~30 s), finds the zoom value
//   (0.5 -> changed -> 0.5, like a Cheat Engine scan), tests which address really controls the camera,
//   and saves pointer paths to it.
//   Every launch after that: it follows the saved paths to the new address by itself and writes your
//   zoom value (default -1). Nothing to press.
//
// Keys (only while Diablo is the focused window):
//   F6 = further out, F5 = closer (0.1 per press), F7 = on/off, hold F7 2 s = redo the setup.
//
// Settings window: opens on start, on a double-click on the tray icon, or by starting D3Fov again.
// Closing the window leaves D3Fov running in the tray. "-tray" starts without the window.
// Works on its own; Mod Control (in D4BarFiller) can also drive it through settings.ini and named events.
//
// Written for the .NET Framework csc (C# 5) that Setup.bat uses.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class Native
{
    [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] public static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
    [DllImport("kernel32.dll")] public static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);
    [DllImport("kernel32.dll")] public static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MBI info, IntPtr len);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern uint SendInput(uint n, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    public struct MBI
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public uint Pad1;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
        public uint Pad2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    public const int PROCESS_ALL = 0x1F0FFF;
    public const uint MEM_COMMIT = 0x1000, MEM_PRIVATE = 0x20000, MEM_IMAGE = 0x1000000;
    public const uint PAGE_GUARD = 0x100;
    public const uint MOUSEEVENTF_WHEEL = 0x0800;
}

class Settings
{
    public const int CurrentVersion = 4;
    public int ConfigVersion = 0;
    public float Zoom = -1f;
    public float Step = 0.1f;
    public bool Enabled = true;
    public float InValue = 0.5f;
    public bool WheelUpZoomsIn = true;
    public bool AutoWheel = true;
    public int MaxDepth = 4;
    public long MaxOffset = 0x1000;
    public long SetupAddress = 0;
    public int CloserKey = 0x74, FurtherKey = 0x75, ToggleKey = 0x76;   // F5, F6, F7

    static readonly CultureInfo IC = CultureInfo.InvariantCulture;

    public static Settings Load(string file)
    {
        Settings s = new Settings();
        if (File.Exists(file))
        {
            foreach (string raw in File.ReadAllLines(file))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim();
                try
                {
                    switch (k)
                    {
                        case "configversion": s.ConfigVersion = int.Parse(v, IC); break;
                        case "zoom": s.Zoom = float.Parse(v, IC); break;
                        case "step": s.Step = float.Parse(v, IC); break;
                        case "enabled": s.Enabled = Bool(v); break;
                        case "invalue": s.InValue = float.Parse(v, IC); break;
                        case "wheelupzoomsin": s.WheelUpZoomsIn = Bool(v); break;
                        case "autowheel": s.AutoWheel = Bool(v); break;
                        case "maxdepth": s.MaxDepth = int.Parse(v, IC); break;
                        case "maxoffset": s.MaxOffset = Hex(v); break;
                        case "setupaddress": s.SetupAddress = v.Length == 0 ? 0 : Hex(v); break;
                        case "closerkey": s.CloserKey = (int)Hex(v); break;
                        case "furtherkey": s.FurtherKey = (int)Hex(v); break;
                        case "togglekey": s.ToggleKey = (int)Hex(v); break;
                    }
                }
                catch { }
            }
        }
        if (s.ConfigVersion < CurrentVersion)
        {
            s.Zoom = -1f;
            s.Step = 0.1f;
            s.Enabled = true;
            s.CloserKey = 0x74;
            s.FurtherKey = 0x75;
            s.ToggleKey = 0x76;
            s.ConfigVersion = CurrentVersion;
        }
        if (s.Step <= 0) s.Step = 0.1f;
        if (s.MaxDepth < 1 || s.MaxDepth > 6) s.MaxDepth = 4;
        return s;
    }

    static bool Bool(string v) { v = v.ToLowerInvariant(); return v == "1" || v == "true" || v == "yes"; }

    static long Hex(string v)
    {
        if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) v = v.Substring(2);
        return long.Parse(v, NumberStyles.HexNumber, IC);
    }

    public void Save(string file)
    {
        StringBuilder b = new StringBuilder();
        b.AppendLine("; D3Fov settings");
        b.AppendLine(";");
        b.AppendLine("; Zoom = the value written into the camera (same number you used in Cheat Engine).");
        b.AppendLine(";   Zoomed in the game uses 0.5, its normal max zoom-out is 0.");
        b.AppendLine(";   Further out = lower: -1 is your old value, -2 is even further.");
        b.AppendLine(";   In game: F6 = further out, F5 = closer (by Step per press), F7 = on/off.");
        b.AppendLine(";   Or use the D3Fov window (double-click the tray icon). Edits saved here apply by themselves.");
        b.AppendLine("Zoom=" + Zoom.ToString("0.###", IC));
        b.AppendLine("Step=" + Step.ToString("0.###", IC));
        b.AppendLine("Enabled=" + (Enabled ? "true" : "false"));
        b.AppendLine();
        b.AppendLine("; SetupAddress = optional: paste the zoom address you found in Cheat Engine (e.g. 1EA90F54458)");
        b.AppendLine(";   while Diablo is running and save - the tool sets itself up from it, then clears this line.");
        b.AppendLine("SetupAddress=" + (SetupAddress == 0 ? "" : SetupAddress.ToString("X")));
        b.AppendLine();
        b.AppendLine("; Setup details - leave these alone unless told otherwise.");
        b.AppendLine(";   AutoWheel=false: setup by hand - tap F7 zoomed in, then F6 zoomed out / F5 zoomed in, repeat.");
        b.AppendLine("InValue=" + InValue.ToString("R", IC));
        b.AppendLine("WheelUpZoomsIn=" + (WheelUpZoomsIn ? "true" : "false"));
        b.AppendLine("AutoWheel=" + (AutoWheel ? "true" : "false"));
        b.AppendLine("MaxDepth=" + MaxDepth.ToString(IC));
        b.AppendLine("MaxOffset=" + MaxOffset.ToString("X"));
        b.AppendLine();
        b.AppendLine("; Hotkeys (hex key codes), only active while Diablo is the focused window.");
        b.AppendLine(";   74=F5 closer, 75=F6 further, 76=F7 on/off (hold 2 seconds = redo setup)");
        b.AppendLine("CloserKey=" + CloserKey.ToString("X"));
        b.AppendLine("FurtherKey=" + FurtherKey.ToString("X"));
        b.AppendLine("ToggleKey=" + ToggleKey.ToString("X"));
        b.AppendLine();
        b.AppendLine("ConfigVersion=" + ConfigVersion.ToString(IC));
        File.WriteAllText(file, b.ToString());
    }
}

// A camera zoom value found by the setup (its zoomed-out value) ...
class CameraField
{
    public float Out;
    public byte[] Tail;   // the 12 bytes at +0x0C after the pair
}

// ... and a pointer path to it: module offset, then offsets.
class Chain
{
    public int Field;
    public long[] Off;
    public string Text;
}

partial class App : Form
{
    const string ProcName = "Diablo III64";
    const int ChunkSize = 16 * 1024 * 1024;
    const int FrontierCap = 200000;
    const int MaxChains = 300;
    static readonly CultureInfo IC = CultureInfo.InvariantCulture;

    string iniFile, logFile, camFile;
    Settings cfg;
    NotifyIcon tray;
    System.Windows.Forms.Timer timer;
    readonly object logLock = new object(), saveLock = new object(), dataLock = new object();

    IntPtr hProc = IntPtr.Zero;
    int pid = 0;
    long modBase = 0, modSize = 0;
    DateTime lastAttachCheck = DateTime.MinValue;

    // saved camera data
    List<CameraField> fields = new List<CameraField>();
    List<Chain> chains = new List<Chain>();
    bool confirmed = false;
    int setupPid = 0;

    // addresses found directly by the setup (valid only in that game session)
    long[] sessAddr = new long[0];
    int sessPid = 0;

    // where each field is right now (index = field), valid for curPid
    long[] cur = new long[0];
    int curPid = 0;
    long[] lastPick = new long[0];
    int pickStreak = 0;
    DateTime lastRefresh = DateTime.MinValue, lastDiag = DateTime.MinValue;
    float lastWritten = float.NaN;
    DateTime lastIniCheck = DateTime.MinValue, iniTime = DateTime.MinValue;
    DateTime attachTime = DateTime.MinValue, lastFound = DateTime.MinValue, lastFingerprint = DateTime.MinValue;

    volatile bool busy = false;       // setup running: no writing
    volatile bool scanning = false;   // pointer scan running
    volatile string pendingTip = null;
    string lastTip = "";

    List<long> cands = null;
    List<float> candOut = null;
    int manualRounds = 0;

    bool kCloser, kFurther;
    bool f7Down = false, f7Fired = false;
    DateTime f7Since = DateTime.MinValue;

    static Mutex single;

    [STAThread]
    static void Main(string[] args)
    {
        bool quiet = Array.IndexOf(args, "-tray") >= 0;
        bool created;
        try { single = new Mutex(true, "D3Fov_single_instance", out created); }
        catch (UnauthorizedAccessException) { created = false; }   // the running copy has admin rights
        if (!created) { if (!quiet) ShowRunningInstance(); return; }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new App(!quiet));
        GC.KeepAlive(single);
    }

    App(bool showWindow)
    {
        openOnStart = showWindow;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        Opacity = 0;

        string dir = AppDomain.CurrentDomain.BaseDirectory;
        iniFile = Path.Combine(dir, "settings.ini");
        logFile = Path.Combine(dir, "log.txt");
        camFile = Path.Combine(dir, "camera.txt");
        try { if (File.Exists(logFile) && new FileInfo(logFile).Length > 512 * 1024) File.Delete(logFile); } catch { }
        foreach (string stale in new string[] { "chains.txt" })
            try { File.Delete(Path.Combine(dir, stale)); } catch { }
        Log("=== D3Fov v4 started ===");

        cfg = Settings.Load(iniFile);
        SaveCfg();
        LoadCamera();
        InitLink();
        WriteStatus("starting");

        ContextMenu menu = new ContextMenu();
        menu.MenuItems.Add("Open D3Fov window", delegate { ShowWindow(); }).DefaultItem = true;
        menu.MenuItems.Add("-");
        menu.MenuItems.Add("On / off (F7)", delegate { ToggleEnabled(); });
        menu.MenuItems.Add("Zoom further out (F6)", delegate { ChangeZoom(+1); });
        menu.MenuItems.Add("Zoom closer (F5)", delegate { ChangeZoom(-1); });
        menu.MenuItems.Add("-");
        menu.MenuItems.Add("Exit", delegate { ExitTool(); });

        tray = new NotifyIcon();
        appIcon = MakeIcon();
        tray.Icon = appIcon;
        tray.ContextMenu = menu;
        tray.DoubleClick += delegate { ShowWindow(); };
        tray.Visible = true;
        Tip(StateText());

        timer = new System.Windows.Forms.Timer();
        timer.Interval = 16;
        timer.Tick += Tick;
        timer.Start();
    }

    protected override void SetVisibleCore(bool value) { base.SetVisibleCore(false); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Detach(); if (tray != null) tray.Dispose(); }
        base.Dispose(disposing);
    }

    // ---------- status / logging ----------

    void Log(string s)
    {
        lock (logLock)
        {
            try { File.AppendAllText(logFile, DateTime.Now.ToString("HH:mm:ss") + "  " + s + "\r\n"); } catch { }
        }
    }

    void Tip(string s, bool log = true)
    {
        if (s == lastTip) return;
        lastTip = s;
        string t = "D3Fov: " + s;
        if (t.Length > 63) t = t.Substring(0, 63);
        tray.Text = t;
        if (log) Log("status: " + s);
        WriteStatus(s);
    }

    void WriteStatus(string s)
    {
        try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "status.txt"), s); } catch { }
    }

    void Status(string s) { Log("status: " + s); pendingTip = s; }   // from worker threads

    string ZoomText() { return cfg.Zoom.ToString("0.0#", IC); }

    int FoundCount()
    {
        int n = 0;
        lock (dataLock) { if (curPid == pid) foreach (long a in cur) if (a != 0) n++; }
        return n;
    }

    string StateText()
    {
        if (pid == 0) return "waiting for Diablo III";
        if (fields.Count == 0) return "setup needed - tap F7 in game";
        if (FoundCount() == 0) return "looking for the camera...";
        return (cfg.Enabled ? "on, zoom " : "OFF, zoom ") + ZoomText();
    }

    void SaveCfg()
    {
        lock (saveLock)
        {
            try { cfg.Save(iniFile); } catch (Exception ex) { Log("saving settings failed: " + ex.Message); }
            try { iniTime = File.GetLastWriteTime(iniFile); } catch { }
        }
    }

    // ---------- outside control: second start, Mod Control, edits of settings.ini ----------

    const string ShowEventName = "D3Fov_Show";
    EventWaitHandle showEvt, quitEvt, resetEvt;
    DateTime lastLinkCheck = DateTime.MinValue;

    void InitLink()
    {
        showEvt = CreateSignal(ShowEventName);
        quitEvt = CreateSignal("D3Fov_Quit");
        resetEvt = CreateSignal("D3Fov_Reset");
        try { iniTime = File.GetLastWriteTime(iniFile); } catch { }
    }

    // The current user may signal it even if this copy runs with admin rights and the caller does not.
    EventWaitHandle CreateSignal(string name)
    {
        try
        {
            EventWaitHandleSecurity access = new EventWaitHandleSecurity();
            access.AddAccessRule(new EventWaitHandleAccessRule(WindowsIdentity.GetCurrent().User,
                EventWaitHandleRights.FullControl, AccessControlType.Allow));
            bool created;
            return new EventWaitHandle(false, EventResetMode.AutoReset, name, out created, access);
        }
        catch (Exception ex) { Log(name + " event failed: " + ex.Message); return null; }
    }

    static bool Signalled(EventWaitHandle e) { return e != null && e.WaitOne(0); }

    // called by a second start: ask the running D3Fov to open its window
    static void ShowRunningInstance()
    {
        try
        {
            using (EventWaitHandle e = EventWaitHandle.OpenExisting(ShowEventName)) e.Set();
        }
        catch { MessageBox.Show("D3Fov is already running - double-click its tray icon.", "D3Fov"); }
    }

    // returns true when the tool is exiting
    bool LinkTick()
    {
        if ((DateTime.Now - lastLinkCheck).TotalMilliseconds < 400) return false;
        lastLinkCheck = DateTime.Now;
        if (Signalled(quitEvt)) { Log("exit requested by Mod Control"); ExitTool(); return true; }
        if (Signalled(resetEvt)) { Log("setup reset requested by Mod Control"); ResetSetup(); }
        if (Signalled(showEvt)) ShowWindow();
        if (busy || scanning) return false;
        try
        {
            DateTime m = File.GetLastWriteTime(iniFile);
            if (m == iniTime) return false;
            iniTime = m;
            Settings ns = Settings.Load(iniFile);
            if (ns.SetupAddress != 0) cfg.SetupAddress = ns.SetupAddress;
            cfg.Zoom = ns.Zoom;
            cfg.Step = ns.Step;
            cfg.InValue = ns.InValue;
            cfg.WheelUpZoomsIn = ns.WheelUpZoomsIn;
            cfg.AutoWheel = ns.AutoWheel;
            cfg.MaxDepth = ns.MaxDepth;
            cfg.MaxOffset = ns.MaxOffset;
            cfg.CloserKey = ns.CloserKey;
            cfg.FurtherKey = ns.FurtherKey;
            cfg.ToggleKey = ns.ToggleKey;
            Log("settings.ini changed - reloaded (zoom " + ZoomText() + ", " + (ns.Enabled ? "on" : "off") + ")");
            if (ns.Enabled != cfg.Enabled) ToggleEnabled();   // restores the normal camera when switched off
            else Tip(StateText());
        }
        catch (Exception ex) { Log("settings reload failed: " + ex.Message); }
        return false;
    }

    // ---------- camera.txt ----------

    static long[] ParseOffsets(string s)
    {
        try
        {
            string[] parts = s.Split(',');
            long[] r = new long[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                r[i] = long.Parse(parts[i].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return r.Length >= 2 ? r : null;
        }
        catch { return null; }
    }

    void LoadCamera()
    {
        List<CameraField> fl = new List<CameraField>();
        List<Chain> ch = new List<Chain>();
        bool conf = false, sawVersion = false;
        int spid = 0;
        try
        {
            if (File.Exists(camFile))
            {
                foreach (string raw in File.ReadAllLines(camFile))
                {
                    string l = raw.Trim();
                    if (l.Length == 0 || l[0] == '#') continue;
                    string[] p = l.Split(' ');
                    if (p[0] == "version") sawVersion = p[1] == "5";
                    if (p[0] == "version" && p[1] != "5") { Log("old camera.txt - setup needed"); fl.Clear(); ch.Clear(); break; }
                    if (p[0] == "setup_pid") spid = int.Parse(p[1], IC);
                    else if (p[0] == "confirmed") conf = p[1] == "1";
                    else if (p[0] == "field") { CameraField f = new CameraField(); f.Out = float.Parse(p[1], IC); f.Tail = p.Length >= 3 ? UnHex(p[2]) : null; fl.Add(f); }
                    else if (p[0] == "chain" && p.Length >= 3)
                    {
                        Chain c = new Chain();
                        c.Field = int.Parse(p[1], IC);
                        c.Off = ParseOffsets(p[2]);
                        c.Text = p[2];
                        if (c.Off != null && c.Field >= 0 && c.Field < fl.Count) ch.Add(c);
                    }
                }
            }
        }
        catch (Exception ex) { Log("camera.txt unreadable - setup needed: " + ex.Message); fl.Clear(); ch.Clear(); }
        if (!sawVersion) { fl.Clear(); ch.Clear(); }
        lock (dataLock)
        {
            fields = fl; chains = ch; confirmed = conf; setupPid = spid;
            cur = new long[fl.Count]; curPid = 0; lastPick = new long[fl.Count]; pickStreak = 0;
        }
        if (fl.Count > 0) Log("camera data loaded: " + fl.Count + " value(s), " + ch.Count + " paths, " + (conf ? "confirmed" : "not confirmed yet"));
    }

    void SaveCamera()
    {
        List<CameraField> fl;
        List<Chain> ch;
        bool conf;
        int spid;
        lock (dataLock) { fl = fields; ch = chains; conf = confirmed; spid = setupPid; }
        StringBuilder b = new StringBuilder();
        b.AppendLine("# D3Fov camera data - written by the setup, don't edit");
        b.AppendLine("version 5");
        b.AppendLine("setup_pid " + spid);
        b.AppendLine("confirmed " + (conf ? "1" : "0"));
        foreach (CameraField f in fl) b.AppendLine("field " + f.Out.ToString("R", IC) + " " + Hex(f.Tail));
        foreach (Chain c in ch) b.AppendLine("chain " + c.Field + " " + c.Text);
        try { File.WriteAllText(camFile, b.ToString()); } catch (Exception ex) { Log("saving camera.txt failed: " + ex.Message); }
    }

    // ---------- process memory ----------

    void CheckAttach()
    {
        Process[] ps = Process.GetProcessesByName(ProcName);
        if (ps.Length == 0)
        {
            if (hProc != IntPtr.Zero) { Detach(); Log("Diablo closed"); }
            Tip(StateText());
            return;
        }
        Process p = ps[0];
        if (hProc != IntPtr.Zero && p.Id == pid) return;
        Detach();
        IntPtr h = Native.OpenProcess(Native.PROCESS_ALL, false, p.Id);
        if (h == IntPtr.Zero) { Tip("can't open Diablo - run D3Fov as administrator"); return; }
        try
        {
            ProcessModule m = p.MainModule;
            modBase = m.BaseAddress.ToInt64();
            modSize = m.ModuleMemorySize;
        }
        catch (Exception ex)
        {
            Native.CloseHandle(h);
            Log("reading Diablo module failed (game still starting?): " + ex.Message);
            return;
        }
        hProc = h;
        pid = p.Id;
        pickStreak = 0;
        attachTime = DateTime.Now;
        lastFound = DateTime.MinValue;
        Log("attached to Diablo pid " + pid + ", base 0x" + modBase.ToString("X"));
        Tip(StateText());
    }

    void Detach()
    {
        if (hProc != IntPtr.Zero) Native.CloseHandle(hProc);
        hProc = IntPtr.Zero;
        pid = 0;
        modBase = 0;
        modSize = 0;
    }

    int ReadInto(long addr, byte[] buf, int len)
    {
        IntPtr got;
        Native.ReadProcessMemory(hProc, new IntPtr(addr), buf, new IntPtr(len), out got);
        return (int)got.ToInt64();
    }

    bool ReadFloat(long addr, out float v)
    {
        byte[] b = new byte[4];
        v = float.NaN;
        if (ReadInto(addr, b, 4) != 4) return false;
        v = BitConverter.ToSingle(b, 0);
        return true;
    }

    bool Read8(long addr, out long v)
    {
        byte[] b = new byte[8];
        v = 0;
        if (ReadInto(addr, b, 8) != 8) return false;
        v = BitConverter.ToInt64(b, 0);
        return true;
    }

    bool WriteFloat(long addr, float v)
    {
        IntPtr w;
        byte[] b = BitConverter.GetBytes(v);
        return Native.WriteProcessMemory(hProc, new IntPtr(addr), b, new IntPtr(4), out w);
    }

    // only ever write into the game's own heap memory (never into program/DLL code or data)
    bool IsHeap(long addr)
    {
        Native.MBI m;
        if (Native.VirtualQueryEx(hProc, new IntPtr(addr), out m, new IntPtr(Marshal.SizeOf(typeof(Native.MBI)))) == IntPtr.Zero) return false;
        uint prot = m.Protect & 0xFF;
        return m.State == Native.MEM_COMMIT && m.Type == Native.MEM_PRIVATE && (prot == 0x04 || prot == 0x40);
    }

    long Resolve(long[] chain)
    {
        long a = modBase + chain[0];
        for (int k = 1; k < chain.Length; k++)
        {
            long p;
            if (!Read8(a, out p)) return 0;
            if (p < 0x10000 || p > 0x7FFFFFFFFFFFL) return 0;
            a = p + chain[k];
        }
        return a;
    }

    struct MemRegion { public long Base, Size; }

    List<MemRegion> GetRegions()
    {
        List<MemRegion> list = new List<MemRegion>();
        long addr = 0;
        int mbiSize = Marshal.SizeOf(typeof(Native.MBI));
        while (addr < 0x7FFFFFFFFFFFL)
        {
            Native.MBI m;
            if (Native.VirtualQueryEx(hProc, new IntPtr(addr), out m, new IntPtr(mbiSize)) == IntPtr.Zero) break;
            long b = m.BaseAddress.ToInt64(), size = m.RegionSize.ToInt64();
            if (size <= 0) break;
            uint prot = m.Protect & 0xFF;
            bool writable = prot == 0x04 || prot == 0x08 || prot == 0x40 || prot == 0x80;
            if (m.State == Native.MEM_COMMIT && writable && (m.Protect & Native.PAGE_GUARD) == 0 &&
                (m.Type == Native.MEM_PRIVATE || m.Type == Native.MEM_IMAGE))
            {
                MemRegion r;
                r.Base = b;
                r.Size = size;
                list.Add(r);
            }
            long next = b + size;
            if (next <= addr) break;
            addr = next;
        }
        return list;
    }

    // addrs must be ascending
    float[] ReadFloats(List<long> addrs)
    {
        float[] res = new float[addrs.Count];
        byte[] page = new byte[4096];
        int i = 0;
        while (i < addrs.Count)
        {
            long start = addrs[i] & ~0xFFFL;
            int got = ReadInto(start, page, 4096);
            while (i < addrs.Count && addrs[i] >= start && addrs[i] < start + 4096)
            {
                int off = (int)(addrs[i] - start);
                res[i] = off + 4 <= got ? BitConverter.ToSingle(page, off) : float.NaN;
                i++;
            }
            if (i < addrs.Count && addrs[i] < start) { res[i] = float.NaN; i++; }
        }
        return res;
    }

    // ---------- setup: find the zoom value ----------
    // The camera zoom is a PAIR of floats next to each other (target + current, e.g. ...458 and ...45C):
    // both 0.5 zoomed in, both 0 zoomed out. Looking for the pair instead of single values
    // throws away almost everything else that happens to be 0.5.

    void ReadPairs(List<long> addrs, out float[] a, out float[] b)
    {
        int n = addrs.Count;
        a = new float[n];
        b = new float[n];
        byte[] page = new byte[4096];
        int i = 0;
        while (i < n)
        {
            long start = addrs[i] & ~0xFFFL;
            int got = ReadInto(start, page, 4096);
            while (i < n && addrs[i] >= start && addrs[i] < start + 4096)
            {
                int off = (int)(addrs[i] - start);
                if (off + 8 <= got) { a[i] = BitConverter.ToSingle(page, off); b[i] = BitConverter.ToSingle(page, off + 4); }
                else { a[i] = float.NaN; b[i] = float.NaN; }
                i++;
            }
            if (i < n && addrs[i] < start) { a[i] = float.NaN; b[i] = float.NaN; i++; }
        }
    }

    List<long> FirstScan()
    {
        List<long> res = new List<long>();
        int pat = BitConverter.ToInt32(BitConverter.GetBytes(cfg.InValue), 0);
        byte[] buf = new byte[ChunkSize];
        foreach (MemRegion r in GetRegions())
        {
            for (long off = 0; off < r.Size; off += ChunkSize)
            {
                int len = (int)Math.Min((long)ChunkSize, r.Size - off);
                int got = ReadInto(r.Base + off, buf, len);
                long b = r.Base + off;
                for (int i = 0; i + 8 <= got; i += 8)
                    if (BitConverter.ToInt32(buf, i) == pat && BitConverter.ToInt32(buf, i + 4) == pat) res.Add(b + i);
            }
        }
        return res;
    }

    bool NearIn(float v) { return !float.IsNaN(v) && Math.Abs(v - cfg.InValue) < 0.003f; }

    // zoomed out: both floats of the pair moved away from 0.5 to the same value and hold still
    void FilterOut()
    {
        float[] a, b;
        ReadPairs(cands, out a, out b);
        List<long> c2 = new List<long>();
        List<float> o2 = new List<float>();
        for (int i = 0; i < a.Length; i++)
            if (!float.IsNaN(a[i]) && !NearIn(a[i]) && Math.Abs(a[i]) < 1000f && Math.Abs(a[i] - b[i]) < 0.001f) { c2.Add(cands[i]); o2.Add(a[i]); }
        Thread.Sleep(300);
        ReadPairs(c2, out a, out b);
        cands = new List<long>();
        candOut = new List<float>();
        for (int i = 0; i < a.Length; i++)
            if (!float.IsNaN(a[i]) && Math.Abs(a[i] - o2[i]) < 0.0005f && Math.Abs(a[i] - b[i]) < 0.001f) { cands.Add(c2[i]); candOut.Add(a[i]); }
    }

    // zoomed in: both floats back at 0.5 and holding still
    void FilterIn()
    {
        float[] a, b;
        ReadPairs(cands, out a, out b);
        List<long> c2 = new List<long>();
        List<float> o2 = new List<float>();
        for (int i = 0; i < a.Length; i++)
            if (NearIn(a[i]) && NearIn(b[i])) { c2.Add(cands[i]); o2.Add(candOut != null && i < candOut.Count ? candOut[i] : float.NaN); }
        Thread.Sleep(300);
        ReadPairs(c2, out a, out b);
        cands = new List<long>();
        candOut = new List<float>();
        for (int i = 0; i < a.Length; i++)
            if (NearIn(a[i]) && NearIn(b[i])) { cands.Add(c2[i]); candOut.Add(o2[i]); }
    }

    bool GameFocused()
    {
        if (pid == 0) return false;
        uint fp;
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out fp);
        return fp == (uint)pid;
    }

    bool WaitFocus(int ms)
    {
        DateTime end = DateTime.Now.AddMilliseconds(ms);
        while (DateTime.Now < end)
        {
            if (GameFocused()) return true;
            Thread.Sleep(100);
        }
        return GameFocused();
    }

    bool Wheel(int notches)
    {
        int n = Math.Abs(notches);
        int delta = notches > 0 ? 120 : -120;
        Native.INPUT[] inp = new Native.INPUT[1];
        inp[0].type = 0;
        inp[0].mi.dwFlags = Native.MOUSEEVENTF_WHEEL;
        inp[0].mi.mouseData = unchecked((uint)delta);
        for (int i = 0; i < n; i++)
        {
            if (!GameFocused())
            {
                Log("Diablo lost focus - waiting up to 6 s");
                if (!WaitFocus(6000)) return false;
                Thread.Sleep(300);
            }
            Native.SendInput(1, inp, Marshal.SizeOf(typeof(Native.INPUT)));
            Thread.Sleep(35);
        }
        return true;
    }

    void StartSetup()
    {
        if (busy || scanning) return;
        if (hProc == IntPtr.Zero) { Tip("Diablo III not running"); return; }
        if (!cfg.AutoWheel) { ManualStep(true); return; }
        busy = true;
        Thread t = new Thread(AutoSetup);
        t.IsBackground = true;
        t.Start();
    }

    void AutoSetup()
    {
        try
        {
            List<long> found = null;
            List<float> outs = null;
            bool upIn = cfg.WheelUpZoomsIn;
            for (int attempt = 0; attempt < 3 && found == null; attempt++)
            {
                Status("setup running - don't touch the mouse");
                Log("setup attempt " + (attempt + 1) + ": wheel " + (upIn ? "up" : "down") + " = zoom in");
                if (!Wheel(upIn ? 12 : -12)) throw new Exception("Diablo lost focus");
                Thread.Sleep(1500);
                cands = FirstScan();
                candOut = null;
                Log("first scan: " + cands.Count + " values equal " + cfg.InValue.ToString(IC));
                int prev = -1, stable = 0;
                bool wheelWorks = false;
                for (int r = 1; r <= 8 && cands.Count > 0; r++)
                {
                    // zoom out: keep what changed
                    if (!Wheel(upIn ? -12 : 12)) throw new Exception("Diablo lost focus");
                    Thread.Sleep(1500);
                    List<long> bc = cands;
                    List<float> bo = candOut;
                    FilterOut();
                    if (cands.Count == 0) { Thread.Sleep(1500); cands = bc; candOut = bo; FilterOut(); }
                    Log("round " + r + " zoomed out: " + cands.Count + " left");
                    if (cands.Count == 0) break;
                    wheelWorks = true;

                    // zoom in: keep what came back to 0.5
                    if (!Wheel(upIn ? 12 : -12)) throw new Exception("Diablo lost focus");
                    Thread.Sleep(1500);
                    bc = cands;
                    bo = candOut;
                    FilterIn();
                    if (cands.Count == 0) { Thread.Sleep(1500); cands = bc; candOut = bo; FilterIn(); }
                    Log("round " + r + " zoomed in: " + cands.Count + " left");
                    if (cands.Count == 0)
                    {
                        if (bc.Count <= 32)
                        {
                            float[] now = ReadFloats(bc);
                            StringBuilder sb = new StringBuilder();
                            for (int i = 0; i < now.Length; i++) sb.Append(" " + now[i].ToString("0.####", IC) + "(out " + bo[i].ToString("0.####", IC) + ")");
                            Log("the last " + bc.Count + " didn't return to 0.5, now:" + sb);
                            if (r >= 2) { cands = bc; candOut = bo; Log("using those " + bc.Count + " values"); }
                        }
                        break;
                    }
                    if (cands.Count == prev) stable++; else stable = 0;
                    prev = cands.Count;
                    if (r >= 2 && (cands.Count <= 3 || stable >= 2)) break;
                }
                if (cands.Count >= 1 && cands.Count <= 32)
                {
                    found = new List<long>(cands);
                    outs = new List<float>(candOut);
                }
                else if (!wheelWorks)
                {
                    upIn = !upIn;   // nothing changed when scrolling: try the other wheel direction
                }
            }
            if (found == null) { Status("setup failed - see log.txt"); return; }
            cfg.WheelUpZoomsIn = upIn;
            if (!Wheel(upIn ? -12 : 12)) throw new Exception("Diablo lost focus"); // back to normal zoom-out
            Thread.Sleep(1500);
            Finish(found, outs);
        }
        catch (Exception ex)
        {
            Log("setup error: " + ex.Message);
            Status("setup stopped: " + ex.Message);
        }
        finally { busy = false; }
    }

    void ManualStep(bool zoomedIn)
    {
        if (busy || scanning) return;
        if (!zoomedIn && cands == null) return;
        busy = true;
        Thread t = new Thread(delegate ()
        {
            try
            {
                if (zoomedIn && cands == null)
                {
                    cands = FirstScan();
                    candOut = null;
                    manualRounds = 0;
                    Log("manual first scan: " + cands.Count);
                    Status(cands.Count + " found - zoom OUT, press F6");
                }
                else if (zoomedIn)
                {
                    FilterIn();
                    manualRounds++;
                    Log("manual round " + manualRounds + " zoomed in: " + cands.Count);
                    if (cands.Count == 0) { cands = null; Status("lost it - zoom in, tap F7 to restart"); }
                    else if ((manualRounds >= 2 && cands.Count <= 3) || (manualRounds >= 4 && cands.Count <= 32))
                        Status("found - now zoom OUT fully and press F6 once more");
                    else Status(cands.Count + " left - zoom OUT, press F6");
                }
                else
                {
                    FilterOut();
                    Log("manual zoomed out: " + cands.Count);
                    if (cands.Count == 0) { cands = null; Status("lost it - zoom in, tap F7 to restart"); }
                    else if ((manualRounds >= 2 && cands.Count <= 3) || (manualRounds >= 4 && cands.Count <= 32))
                        Finish(new List<long>(cands), new List<float>(candOut));
                    else Status(cands.Count + " left - zoom IN, press F5");
                }
            }
            catch (Exception ex) { Log("manual step error: " + ex.Message); }
            finally { busy = false; }
        });
        t.IsBackground = true;
        t.Start();
    }

    // called on the setup thread with the camera zoomed out
    // ---------- which found pair really is the camera ----------

    // Writes the zoom value into the first float of a pair for a moment: on the real camera the game
    // moves the second float ("current zoom") towards it. Restores the value if it doesn't follow.
    bool Follows(long a, out string info)
    {
        byte[] b = new byte[8];
        info = "unreadable";
        if (ReadInto(a, b, 8) != 8) return false;
        float a0 = BitConverter.ToSingle(b, 0), c0 = BitConverter.ToSingle(b, 4);
        float test = cfg.Zoom;
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 700) { WriteFloat(a, test); Thread.Sleep(10); }
        float c1 = float.NaN;
        if (ReadInto(a, b, 8) == 8) c1 = BitConverter.ToSingle(b, 4);
        bool follows = !float.IsNaN(c1) && Math.Abs(c1 - test) < 0.5f * Math.Abs(c0 - test);
        info = "second value " + c0.ToString("0.####", IC) + " -> " + c1.ToString("0.####", IC) + (follows ? " (follows = camera)" : " (doesn't follow)");
        if (!follows)
        {
            sw.Restart();
            while (sw.ElapsedMilliseconds < 200) { WriteFloat(a, a0); Thread.Sleep(10); }
        }
        return follows;
    }

    List<int> FollowTest(List<long> addrs)
    {
        List<int> ok = new List<int>();
        for (int i = 0; i < addrs.Count; i++)
        {
            string info;
            bool f = Follows(addrs[i], out info);
            Log("test #" + (i + 1) + " 0x" + addrs[i].ToString("X") + ": " + info);
            if (f) ok.Add(i);
            Thread.Sleep(300);
        }
        if (ok.Count == 0)
        {
            Log("no pair clearly followed - using all " + addrs.Count);
            for (int i = 0; i < addrs.Count; i++) ok.Add(i);
        }
        return ok;
    }

    byte[] ReadTail(long a)
    {
        byte[] b = new byte[24];
        if (ReadInto(a, b, 24) != 24) return null;
        byte[] t = new byte[12];
        Array.Copy(b, 12, t, 0, 12);   // bytes +0x0C .. +0x17 after the pair (FF FF ... in your memory view)
        return t;
    }

    static string Hex(byte[] t)
    {
        if (t == null) return "";
        StringBuilder sb = new StringBuilder();
        foreach (byte x in t) sb.Append(x.ToString("X2"));
        return sb.ToString();
    }

    static byte[] UnHex(string s)
    {
        if (s == null || s.Length != 24) return null;
        byte[] t = new byte[12];
        for (int i = 0; i < 12; i++) t[i] = byte.Parse(s.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return t;
    }

    static bool Distinctive(byte[] t)
    {
        if (t == null) return false;
        foreach (byte x in t) if (x != 0) return true;
        return false;
    }

    // ---------- pointer scan (paths from Diablo III64.exe to the zoom value) ----------

    static int CompareChains(Chain a, Chain b)
    {
        if (a.Off.Length != b.Off.Length) return a.Off.Length.CompareTo(b.Off.Length);
        long sa = 0, sb = 0;
        for (int i = 1; i < a.Off.Length; i++) sa += a.Off[i];
        for (int i = 1; i < b.Off.Length; i++) sb += b.Off[i];
        return sa.CompareTo(sb);
    }

    static int LowerBound(long[] a, long v)
    {
        int lo = 0, hi = a.Length;
        while (lo < hi)
        {
            int m = (lo + hi) >> 1;
            if (a[m] < v) lo = m + 1; else hi = m;
        }
        return lo;
    }

    List<string> PointerScan(long target, int which)
    {
        List<string> result = new List<string>();
        List<MemRegion> regions = GetRegions();
        long maxOff = cfg.MaxOffset, modEnd = modBase + modSize;
        List<long[]> lvAddr = new List<long[]>();
        List<int[]> lvPar = new List<int[]>();
        List<long[]> lvOff = new List<long[]>();
        lvAddr.Add(new long[] { target });
        lvPar.Add(new int[] { -1 });
        lvOff.Add(new long[] { 0 });
        byte[] buf = new byte[ChunkSize];

        for (int d = 1; d <= cfg.MaxDepth && result.Count < MaxChains; d++)
        {
            Status("setup: building paths " + which + " (" + d + "/" + cfg.MaxDepth + ")");
            long[] prev = lvAddr[d - 1];
            if (prev.Length == 0) break;
            long[] sorted = (long[])prev.Clone();
            int[] idx = new int[prev.Length];
            for (int i = 0; i < idx.Length; i++) idx[i] = i;
            Array.Sort(sorted, idx);
            long minT = sorted[0] - maxOff, maxT = sorted[sorted.Length - 1];

            List<long> nA = new List<long>();
            List<int> nP = new List<int>();
            List<long> nO = new List<long>();
            List<int> hits = new List<int>();
            bool full = false;
            foreach (MemRegion r in regions)
            {
                for (long off = 0; off < r.Size; off += ChunkSize)
                {
                    int len = (int)Math.Min((long)ChunkSize, r.Size - off);
                    int got = ReadInto(r.Base + off, buf, len);
                    long b = r.Base + off;
                    for (int i = 0; i + 8 <= got; i += 8)
                    {
                        long v = BitConverter.ToInt64(buf, i);
                        if (v < minT || v > maxT) continue;
                        for (int k = LowerBound(sorted, v); k < sorted.Length && sorted[k] - v <= maxOff; k++)
                        {
                            long a = b + i;
                            bool isStatic = a >= modBase && a < modEnd;
                            if (!isStatic && full) break;
                            nA.Add(a);
                            nP.Add(idx[k]);
                            nO.Add(sorted[k] - v);
                            if (isStatic) hits.Add(nA.Count - 1);
                            else if (nA.Count >= FrontierCap) full = true;
                        }
                    }
                }
            }
            lvAddr.Add(nA.ToArray());
            lvPar.Add(nP.ToArray());
            lvOff.Add(nO.ToArray());
            foreach (int h in hits)
            {
                StringBuilder sb = new StringBuilder((lvAddr[d][h] - modBase).ToString("X"));
                int c = h;
                for (int L = d; L >= 1; L--)
                {
                    sb.Append(',').Append(lvOff[L][c].ToString("X"));
                    c = lvPar[L][c];
                }
                result.Add(sb.ToString());
                if (result.Count >= MaxChains) break;
            }
            Log("paths " + which + " step " + d + ": " + nA.Count + " pointers, " + hits.Count + " from the game exe" + (full ? " (capped)" : ""));
        }
        return result;
    }

    // ---------- finishing the setup ----------

    // called on a worker thread (camera zoomed out)
    void Finish(List<long> found, List<float> outs)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < found.Count; i++) sb.Append("  #" + (i + 1) + " 0x" + found[i].ToString("X") + " out " + outs[i].ToString("R", IC));
        Log("setup found " + found.Count + " pair(s):" + sb);
        Status("setup: testing which one is the camera...");
        List<int> ctrl = FollowTest(found);
        if (ctrl.Count > 3) ctrl.RemoveRange(3, ctrl.Count - 3);

        List<CameraField> fl = new List<CameraField>();
        long[] sa = new long[ctrl.Count];
        for (int i = 0; i < ctrl.Count; i++)
        {
            CameraField f = new CameraField();
            f.Out = outs[ctrl[i]];
            f.Tail = ReadTail(found[ctrl[i]]);
            fl.Add(f);
            sa[i] = found[ctrl[i]];
            Log("camera value #" + (i + 1) + ": 0x" + sa[i].ToString("X") + ", zoomed out " + f.Out.ToString("R", IC) + ", bytes after it " + Hex(f.Tail));
        }
        lock (dataLock)
        {
            fields = fl; chains = new List<Chain>(); confirmed = false; setupPid = pid;
            sessAddr = sa; sessPid = pid;
            cur = new long[fl.Count]; curPid = 0; lastPick = new long[fl.Count]; pickStreak = 0;
        }
        cands = null;
        candOut = null;
        manualRounds = 0;
        SaveCfg();
        SaveCamera();
        BuildPaths(sa, "setup");
    }

    // pointer scan from the exe to the camera value(s); runs with the zoom already active
    void BuildPaths(long[] sa, string why)
    {
        scanning = true;
        busy = false;
        Status("zoom " + ZoomText() + " on - saving the camera for next launches (~1 min)...");
        try
        {
            List<Chain> ch = new List<Chain>();
            HashSet<string> seen = new HashSet<string>();
            for (int i = 0; i < sa.Length; i++)
            {
                foreach (string t in PointerScan(sa[i], i + 1))
                {
                    if (!seen.Add(i + ":" + t)) continue;
                    Chain c = new Chain();
                    c.Field = i;
                    c.Text = t;
                    c.Off = ParseOffsets(t);
                    if (c.Off != null) ch.Add(c);
                }
            }
            ch.Sort(CompareChains);
            if (ch.Count > MaxChains * 2) ch.RemoveRange(MaxChains * 2, ch.Count - MaxChains * 2);
            lock (dataLock) { chains = ch; confirmed = false; setupPid = pid; }
            SaveCamera();
            if (ch.Count == 0)
                Log("no pointer paths found (" + why + ") - the tool will find the camera by its fingerprint instead");
            else
                Log(why + ": " + ch.Count + " pointer paths saved to camera.txt");
            Status("done - zoom " + ZoomText());
        }
        catch (Exception ex)
        {
            Log("path scan error: " + ex.Message);
            Status("zoom " + ZoomText() + " on (path scan failed - see log)");
        }
        finally { scanning = false; }
    }

    // setup from an address you found yourself in Cheat Engine (SetupAddress= in settings.ini)
    void AddressSetup(long a)
    {
        try
        {
            byte[] b = new byte[8];
            if (ReadInto(a, b, 8) != 8 || !IsHeap(a)) { Status("SetupAddress not readable - check the number"); return; }
            float v0 = BitConverter.ToSingle(b, 0), v1 = BitConverter.ToSingle(b, 4);
            Log("setup from SetupAddress 0x" + a.ToString("X") + ": values " + v0.ToString("0.####", IC) + " / " + v1.ToString("0.####", IC));
            if (float.IsNaN(v0) || float.IsNaN(v1) || Math.Abs(v0) > 50 || Math.Abs(v1) > 50) { Status("SetupAddress doesn't look like the camera (game restarted?)"); return; }
            List<long> f = new List<long>();
            f.Add(a);
            List<float> o = new List<float>();
            o.Add(0f);   // the game's normal zoomed-out value (you saw 0 in Cheat Engine)
            Finish(f, o);
        }
        catch (Exception ex) { Log("address setup error: " + ex.Message); Status("setup failed - see log.txt"); }
        finally { busy = false; }
    }

    // ---------- finding the camera each launch ----------

    // Is A the camera pair? first float = a believable zoom (0.5 / zoomed-out value / ours),
    // second float in the same range; a 0/0 pair also needs the bytes after it to match.
    bool ValidPair(long A, CameraField f, out float a)
    {
        a = float.NaN;
        byte[] b = new byte[24];
        if (ReadInto(A, b, 24) != 24) return false;
        a = BitConverter.ToSingle(b, 0);
        float c = BitConverter.ToSingle(b, 4);
        if (float.IsNaN(a) || float.IsNaN(c)) return false;
        bool aOk = NearIn(a) || Math.Abs(a - f.Out) < 0.0001f || Math.Abs(a - cfg.Zoom) < 0.0001f ||
                   (!float.IsNaN(lastWritten) && Math.Abs(a - lastWritten) < 0.0001f);
        if (!aOk) return false;
        float lo = Math.Min(Math.Min(cfg.InValue, f.Out), cfg.Zoom), hi = Math.Max(Math.Max(cfg.InValue, f.Out), cfg.Zoom);
        if (!float.IsNaN(lastWritten)) { lo = Math.Min(lo, lastWritten); hi = Math.Max(hi, lastWritten); }
        if (c < lo - 0.01f || c > hi + 0.01f) return false;
        if (Math.Abs(a) < 0.000001f && Math.Abs(c) < 0.000001f && Distinctive(f.Tail))
        {
            for (int i = 0; i < 12; i++) if (b[12 + i] != f.Tail[i]) return false;
        }
        return true;
    }

    void RefreshCamera()
    {
        List<CameraField> fl;
        List<Chain> ch;
        bool conf;
        int spid, sp;
        long[] sa, old;
        lock (dataLock) { fl = fields; ch = chains; conf = confirmed; spid = setupPid; sa = sessAddr; sp = sessPid; old = cur; }
        int nf = fl.Count;
        long[] pick = new long[nf];
        int[] agree = new int[nf];
        float[] val = new float[nf];
        bool fromSession = sp == pid && sa.Length == nf;

        if (fromSession)
        {
            for (int k = 0; k < nf; k++)
                if (sa[k] != 0 && ValidPair(sa[k], fl[k], out val[k])) { pick[k] = sa[k]; agree[k] = 1; }
        }
        else
        {
            Dictionary<long, int>[] counts = new Dictionary<long, int>[nf];
            for (int k = 0; k < nf; k++) counts[k] = new Dictionary<long, int>();
            int resolved = 0, valid = 0;
            foreach (Chain c in ch)
            {
                long a = Resolve(c.Off);
                if (a == 0) continue;
                resolved++;
                float v;
                if (!ValidPair(a, fl[c.Field], out v)) continue;
                valid++;
                int n;
                counts[c.Field].TryGetValue(a, out n);
                counts[c.Field][a] = n + 1;
            }
            for (int k = 0; k < nf; k++)
            {
                List<KeyValuePair<long, int>> g = new List<KeyValuePair<long, int>>(counts[k]);
                g.Sort(delegate (KeyValuePair<long, int> x, KeyValuePair<long, int> y) { return y.Value.CompareTo(x.Value); });
                foreach (KeyValuePair<long, int> kv in g)
                {
                    if (!IsHeap(kv.Key)) continue;
                    pick[k] = kv.Key;
                    agree[k] = kv.Value;
                    ValidPair(kv.Key, fl[k], out val[k]);
                    break;
                }
            }
            bool none = true;
            for (int k = 0; k < nf; k++) if (pick[k] != 0) none = false;
            if (none && (DateTime.Now - lastDiag).TotalSeconds >= 10)
            {
                lastDiag = DateTime.Now;
                Log("looking: " + resolved + " of " + ch.Count + " paths lead somewhere, " + valid + " to the camera");
            }

            // first launch after the setup: wait until the same spot wins 4 times in a row, then keep only
            // the paths that lead there (permanent from then on)
            if (!conf && pid != spid && ch.Count > 0)
            {
                bool any = false, same = lastPick.Length == nf;
                for (int k = 0; k < nf; k++) { if (pick[k] != 0) any = true; if (same && pick[k] != lastPick[k]) same = false; }
                pickStreak = any ? (same ? pickStreak + 1 : 1) : 0;
                lastPick = pick;
                if (any && pickStreak >= 4) Confirm(pick, ch);
                else pick = new long[nf];   // don't write anything before it is confirmed
            }
        }

        bool found = false;
        for (int k = 0; k < nf; k++)
        {
            if (pick[k] != 0) found = true;
            long before = (k < old.Length && curPid == pid) ? old[k] : 0;
            if (pick[k] != before)
                Log("camera value #" + (k + 1) + ": " + (pick[k] == 0 ? "gone (menu / loading screen?)" :
                    "0x" + pick[k].ToString("X") + " = " + val[k].ToString("0.####", IC) + (fromSession ? "" : " (" + agree[k] + " paths agree)")));
        }
        if (found) { lastFound = DateTime.Now; }
        lock (dataLock) { cur = pick; curPid = pid; }
        Tip(StateText());

        // paths didn't find it for a while: search by fingerprint instead (and rebuild the paths)
        if (!found && !fromSession && !scanning && !busy &&
            (DateTime.Now - attachTime).TotalSeconds >= 15 && (DateTime.Now - lastFound).TotalSeconds >= 15 &&
            (DateTime.Now - lastFingerprint).TotalSeconds >= 30)
        {
            bool canFingerprint = false;
            foreach (CameraField f in fl) if (Distinctive(f.Tail)) canFingerprint = true;
            if (canFingerprint)
            {
                lastFingerprint = DateTime.Now;
                scanning = true;
                Thread t = new Thread(FingerprintScan);
                t.IsBackground = true;
                t.Start();
            }
        }
    }

    // Looks for "same float twice (0 or 0.5), then the remembered 12 bytes" and tests each hit by
    // checking that the second float follows when the first one is changed.
    void FingerprintScan()
    {
        int scanPid = pid;
        try
        {
            List<CameraField> fl;
            lock (dataLock) { fl = fields; }
            CameraField f = null;
            foreach (CameraField x in fl) if (Distinctive(x.Tail)) { f = x; break; }
            if (f == null) return;
            int pin = BitConverter.ToInt32(BitConverter.GetBytes(cfg.InValue), 0);
            int pout = BitConverter.ToInt32(BitConverter.GetBytes(f.Out), 0);
            List<long> hits = new List<long>();
            Stopwatch sw = Stopwatch.StartNew();
            byte[] buf = new byte[ChunkSize];
            foreach (MemRegion r in GetRegions())
            {
                for (long off = 0; off < r.Size; off += ChunkSize)
                {
                    int len = (int)Math.Min((long)ChunkSize, r.Size - off);
                    int got = ReadInto(r.Base + off, buf, len);
                    long b = r.Base + off;
                    for (int i = 0; i + 24 <= got; i += 8)
                    {
                        int v = BitConverter.ToInt32(buf, i);
                        if (v != pin && v != pout) continue;
                        if (BitConverter.ToInt32(buf, i + 4) != v) continue;
                        bool tail = true;
                        for (int j = 0; j < 12 && tail; j++) if (buf[i + 12 + j] != f.Tail[j]) tail = false;
                        if (tail) hits.Add(b + i);
                        if (hits.Count > 64) break;
                    }
                    if (hits.Count > 64) break;
                }
                if (hits.Count > 64) break;
            }
            Log("fingerprint search: " + hits.Count + " candidate(s) in " + sw.ElapsedMilliseconds + " ms");
            if (hits.Count == 0 || hits.Count > 16 || pid != scanPid) return;

            List<long> cams = new List<long>();
            foreach (long h in hits)
            {
                if (!IsHeap(h)) continue;
                string info;
                bool ok = Follows(h, out info);
                Log("  0x" + h.ToString("X") + ": " + info);
                if (ok) cams.Add(h);
                if (cams.Count >= fl.Count) break;
            }
            if (cams.Count == 0 || pid != scanPid) return;
            long[] sa = new long[fl.Count];
            for (int k = 0; k < sa.Length && k < cams.Count; k++) sa[k] = cams[k];
            lock (dataLock) { sessAddr = sa; sessPid = scanPid; }
            Log("camera found by fingerprint at 0x" + sa[0].ToString("X") + " - rebuilding pointer paths");
            BuildPaths(sa, "rebuild");
        }
        catch (Exception ex) { Log("fingerprint search error: " + ex.Message); }
        finally { scanning = false; }
    }

    void Confirm(long[] pick, List<Chain> ch)
    {
        List<Chain> keep = new List<Chain>();
        foreach (Chain c in ch)
            if (pick[c.Field] != 0 && Resolve(c.Off) == pick[c.Field]) keep.Add(c);
        keep.Sort(CompareChains);
        if (keep.Count > 40) keep.RemoveRange(40, keep.Count - 40);
        lock (dataLock) { chains = keep; confirmed = true; }
        SaveCamera();
        Log("paths confirmed after restart: kept " + keep.Count + " of " + ch.Count + " - permanent now");
    }

    // ---------- UI actions ----------

    float FurtherSign()
    {
        List<CameraField> fl = fields;
        if (fl.Count == 0) return -1f;
        return fl[0].Out < cfg.InValue ? -1f : 1f;
    }

    void ToggleEnabled()
    {
        cfg.Enabled = !cfg.Enabled;
        SaveCfg();
        if (!cfg.Enabled && hProc != IntPtr.Zero)
        {
            List<CameraField> fl;
            long[] c;
            int cp;
            lock (dataLock) { fl = fields; c = cur; cp = curPid; }
            if (cp == pid)
                for (int k = 0; k < c.Length && k < fl.Count; k++) if (c[k] != 0) WriteFloat(c[k], fl[k].Out);
        }
        Tip(cfg.Enabled ? "on, zoom " + ZoomText() : "OFF - normal camera");
    }

    void ChangeZoom(int further)
    {
        float z = cfg.Zoom + further * cfg.Step * FurtherSign();
        cfg.Zoom = (float)Math.Round(z, 3);
        SaveCfg();
        Tip("zoom " + ZoomText() + (fields.Count == 0 ? " - setup not done" : ""));
    }

    bool ResetSetup()
    {
        if (busy || scanning) return false;
        try { File.Delete(camFile); } catch { }
        lock (dataLock)
        {
            fields = new List<CameraField>(); chains = new List<Chain>(); confirmed = false; setupPid = 0;
            sessAddr = new long[0]; sessPid = 0; cur = new long[0]; curPid = 0;
        }
        cands = null;
        candOut = null;
        Log("setup reset");
        Tip(StateText());
        return true;
    }

    static bool Pressed(int vk, ref bool was)
    {
        bool down = (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
        bool edge = down && !was;
        was = down;
        return edge;
    }

    void Tick(object sender, EventArgs e)
    {
        if (openOnStart) { openOnStart = false; ShowWindow(); }
        if (LinkTick()) return;
        string pt = pendingTip;
        if (pt != null) { pendingTip = null; Tip(pt, false); }

        // ----- keys -----
        bool eCloser = Pressed(cfg.CloserKey, ref kCloser);
        bool eFurther = Pressed(cfg.FurtherKey, ref kFurther);
        bool manualSetup = !cfg.AutoWheel && cands != null;
        if ((eCloser || eFurther) && GameFocused())
        {
            Log("key " + (eCloser ? "F5" : "F6"));
            if (manualSetup)
            {
                if (eCloser) ManualStep(true);    // F5 = "I'm zoomed in now"
                if (eFurther) ManualStep(false);  // F6 = "I'm zoomed out now"
            }
            else
            {
                if (eCloser) ChangeZoom(-1);
                if (eFurther) ChangeZoom(+1);
            }
        }

        // F7: tap = on/off (or start the setup if there is none), hold 2 s = redo setup
        bool f7 = (Native.GetAsyncKeyState(cfg.ToggleKey) & 0x8000) != 0;
        if (f7 && !f7Down) { f7Down = true; f7Fired = false; f7Since = DateTime.Now; }
        else if (f7 && f7Down && !f7Fired && (DateTime.Now - f7Since).TotalMilliseconds >= 2000)
        {
            f7Fired = true;
            if (GameFocused()) { Log("key F7 held - setup"); StartSetup(); }
        }
        else if (!f7 && f7Down)
        {
            f7Down = false;
            if (!f7Fired && GameFocused())
            {
                Log("key F7");
                if (fields.Count == 0 && cands == null) StartSetup(); else if (cands == null) ToggleEnabled();
            }
        }

        // ----- game process -----
        if (!busy && !scanning && (DateTime.Now - lastAttachCheck).TotalMilliseconds > 1000)
        {
            lastAttachCheck = DateTime.Now;
            CheckAttach();
        }
        // address from Cheat Engine pasted into settings.ini
        if (hProc != IntPtr.Zero && !busy && !scanning && (DateTime.Now - lastIniCheck).TotalSeconds >= 2)
        {
            lastIniCheck = DateTime.Now;
            try
            {
                DateTime m = File.GetLastWriteTime(iniFile);
                if (m != iniTime) { iniTime = m; Settings ns = Settings.Load(iniFile); if (ns.SetupAddress != 0) cfg.SetupAddress = ns.SetupAddress; }
            }
            catch { }
            if (cfg.SetupAddress != 0)
            {
                long a = cfg.SetupAddress;
                cfg.SetupAddress = 0;
                SaveCfg();
                try { iniTime = File.GetLastWriteTime(iniFile); } catch { }
                busy = true;
                Status("setting up from your address...");
                Thread t = new Thread(delegate () { AddressSetup(a); });
                t.IsBackground = true;
                t.Start();
            }
        }
        if (hProc == IntPtr.Zero || busy || fields.Count == 0) return;

        if ((DateTime.Now - lastRefresh).TotalMilliseconds >= 500)
        {
            lastRefresh = DateTime.Now;
            RefreshCamera();
        }

        // ----- apply the zoom -----
        if (!cfg.Enabled) return;
        long[] c;
        int cp;
        lock (dataLock) { c = cur; cp = curPid; }
        if (cp != pid) return;
        bool wrote = false;
        foreach (long a in c) if (a != 0) { WriteFloat(a, cfg.Zoom); wrote = true; }
        if (wrote) lastWritten = cfg.Zoom;
    }
}

// ======================================================================
//  Settings window (black with white text)
// ======================================================================

static class Theme
{
    public static readonly Color Back = Color.Black, Fore = Color.White;
    public static readonly Color Dim = Color.FromArgb(170, 170, 170);
    public static readonly Color Line = Color.FromArgb(80, 80, 80);
    public static readonly Color Hover = Color.FromArgb(40, 40, 40);
    public static readonly Color Ok = Color.FromArgb(120, 230, 120);
    public static readonly Color Bad = Color.FromArgb(255, 110, 110);
    public static readonly Font Normal = new Font("Segoe UI", 10f);
    public static readonly Font Bold = new Font("Segoe UI", 10f, FontStyle.Bold);
    public static readonly Font Head = new Font("Segoe UI", 13f, FontStyle.Bold);
    public static readonly Font Small = new Font("Segoe UI", 9f);
}

partial class App
{
    SettingsWindow window;
    Icon appIcon;
    bool openOnStart;

    void ShowWindow()
    {
        if (window == null || window.IsDisposed) window = new SettingsWindow(this);
        window.Show();
        window.WindowState = FormWindowState.Normal;
        window.Activate();
    }

    void ExitTool()
    {
        if (window != null && !window.IsDisposed) window.Close();   // writes any pending change
        timer.Stop();
        tray.Visible = false;
        WriteStatus("stopped");
        Application.Exit();
    }

    static Icon MakeIcon()
    {
        using (Bitmap b = new Bitmap(32, 32))
        using (Graphics g = Graphics.FromImage(b))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(Brushes.Black, 1, 1, 30, 30);
            using (Pen p = new Pen(Color.White, 2)) g.DrawEllipse(p, 2, 2, 28, 28);
            using (Font f = new Font("Segoe UI", 12f, FontStyle.Bold))
                TextRenderer.DrawText(g, "D3", f, new Rectangle(0, 0, 32, 32), Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return Icon.FromHandle(b.GetHicon());
        }
    }

    // The window works directly on the running tool's settings, so every change is live at once.
    class SettingsWindow : Form
    {
        const int FirstFKey = 0x70;   // F1
        const decimal MinZoom = -5m, MaxZoom = 0.5m;

        readonly App app;
        readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer();
        readonly Label state, message, zoomText;
        readonly CheckBox enabled;
        readonly TrackBar bar;
        readonly NumericUpDown zoom, step;
        readonly ComboBox keyCloser, keyFurther, keyToggle;
        readonly TextBox address;
        bool loading;          // controls are being filled from the settings
        bool dirty;            // settings changed, file not written yet
        float shownZoom, shownStep;
        int shownCloser, shownFurther, shownToggle;

        public SettingsWindow(App owner)
        {
            app = owner;
            Text = "D3Fov - Diablo 3 camera zoom";
            Icon = app.appIcon;
            BackColor = Theme.Back; ForeColor = Theme.Fore; Font = Theme.Normal;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(720, 520);
            loading = true;

            AddLabel("D3Fov - Diablo 3 camera zoom", 16, 12, 500, Theme.Head, Theme.Fore);
            state = AddLabel("", 16, 42, 688, Theme.Bold, Theme.Dim);
            AddLine(76);

            enabled = new CheckBox();
            enabled.Text = "Zoom on   (in game: toggle key)";
            enabled.SetBounds(16, 88, 400, 26);
            enabled.CheckedChanged += delegate { if (!loading && enabled.Checked != app.cfg.Enabled) app.ToggleEnabled(); };
            Controls.Add(enabled);

            AddLabel("Zoom", 16, 124, 70, Theme.Bold, Theme.Fore);
            zoom = AddNumber(MinZoom, MaxZoom, 0.05m, 90, 124);
            zoomText = AddLabel("", 190, 124, 514, Theme.Normal, Theme.Dim);

            bar = new TrackBar();                      // value = zoom * 100
            bar.Minimum = (int)(MinZoom * 100); bar.Maximum = (int)(MaxZoom * 100);
            bar.TickFrequency = 50; bar.SmallChange = 5; bar.LargeChange = 25;
            bar.BackColor = Theme.Back;
            bar.SetBounds(16, 156, 688, 45);
            Controls.Add(bar);
            AddLabel("further out", 16, 200, 200, Theme.Small, Theme.Dim);
            AddLabel("closer", 504, 200, 200, Theme.Small, Theme.Dim).TextAlign = ContentAlignment.MiddleRight;

            AddLabel("Quick:", 16, 232, 60, Theme.Normal, Theme.Fore);
            decimal[] presets = { 0m, -0.5m, -1m, -1.1m, -1.5m, -2m };
            for (int i = 0; i < presets.Length; i++)
            {
                decimal v = presets[i];
                AddButton(v == 0m ? "0 (game max)" : v.ToString("0.##", IC), 78 + i * 105, 230, 100, delegate { zoom.Value = v; });
            }

            AddLabel("Step per key press", 16, 272, 160, Theme.Normal, Theme.Fore);
            step = AddNumber(0.01m, 2m, 0.05m, 180, 272);
            AddLine(310);

            AddLabel("Hotkeys (only while Diablo 3 is the focused window)", 16, 320, 600, Theme.Bold, Theme.Fore);
            keyCloser = AddKeyBox("Closer", 16);
            keyFurther = AddKeyBox("Further", 200);
            keyToggle = AddKeyBox("On / off", 384);
            AddLabel("Hold on/off 2 s = redo setup", 536, 352, 180, Theme.Small, Theme.Dim);
            AddLine(390);

            AddLabel("Cheat Engine address", 16, 404, 160, Theme.Normal, Theme.Fore);
            address = new TextBox();
            address.BackColor = Theme.Hover; address.ForeColor = Theme.Fore;
            address.BorderStyle = BorderStyle.FixedSingle;
            address.CharacterCasing = CharacterCasing.Upper;
            address.SetBounds(180, 404, 170, 26);
            Controls.Add(address);
            AddButton("Use address", 358, 401, 110, delegate { UseAddress(); });
            AddButton("Reset setup", 594, 401, 110, delegate { ConfirmReset(); });
            AddLabel("Only needed if the zoom stops working after a game patch.", 16, 436, 600, Theme.Small, Theme.Dim);

            AddButton("Open log", 16, 474, 100, delegate { Open("notepad.exe", app.logFile); });
            AddButton("Open folder", 124, 474, 110, delegate { Open("explorer.exe", AppDomain.CurrentDomain.BaseDirectory); });
            AddButton("Quit D3Fov", 594, 474, 110, delegate { app.ExitTool(); });
            message = AddLabel("Closing this window keeps D3Fov running in the tray.", 244, 478, 344, Theme.Small, Theme.Dim);

            zoom.ValueChanged += delegate
            {
                bar.Value = (int)Math.Round(zoom.Value * 100m);
                DescribeZoom();
                if (loading) return;
                app.cfg.Zoom = shownZoom = (float)zoom.Value;
                dirty = true;
            };
            bar.ValueChanged += delegate { if (!loading) zoom.Value = bar.Value / 100m; };
            step.ValueChanged += delegate { if (!loading) { app.cfg.Step = shownStep = (float)step.Value; dirty = true; } };
            EventHandler keysChanged = delegate { if (!loading) ApplyKeys(); };
            keyCloser.SelectedIndexChanged += keysChanged;
            keyFurther.SelectedIndexChanged += keysChanged;
            keyToggle.SelectedIndexChanged += keysChanged;

            shownZoom = shownStep = float.NaN;
            loading = false;
            Sync();
            refresh.Interval = 300;
            refresh.Tick += delegate { Flush(); Sync(); };
            refresh.Start();
        }

        // show what the tool holds now (hotkeys, tray menu and settings.ini change it too)
        void Sync()
        {
            Settings c = app.cfg;
            loading = true;
            enabled.Checked = c.Enabled;
            if (c.Zoom != shownZoom) { shownZoom = c.Zoom; zoom.Value = Fit((decimal)c.Zoom, zoom); DescribeZoom(); }
            if (c.Step != shownStep) { shownStep = c.Step; step.Value = Fit((decimal)c.Step, step); }
            if (c.CloserKey != shownCloser) SelectKey(keyCloser, shownCloser = c.CloserKey);
            if (c.FurtherKey != shownFurther) SelectKey(keyFurther, shownFurther = c.FurtherKey);
            if (c.ToggleKey != shownToggle) SelectKey(keyToggle, shownToggle = c.ToggleKey);
            loading = false;
            state.Text = "Status: " + app.lastTip;
            state.ForeColor = app.lastTip.StartsWith("on,") || app.lastTip.StartsWith("done") ? Theme.Ok : Theme.Dim;
        }

        // slider drags change the value many times a second: write the file at most every 300 ms
        void Flush()
        {
            if (!dirty) return;
            dirty = false;
            app.SaveCfg();
            app.Tip(app.StateText());
        }

        static decimal Fit(decimal v, NumericUpDown n)
        {
            return Math.Max(n.Minimum, Math.Min(n.Maximum, Math.Round(v, 2)));
        }

        void DescribeZoom()
        {
            decimal z = zoom.Value;
            zoomText.Text = z >= MaxZoom ? "fully zoomed in (game value)"
                : z > 0m ? "closer than the game's normal maximum"
                : z == 0m ? "the game's normal maximum zoom-out"
                : "further out than the game allows";
        }

        static void SelectKey(ComboBox box, int vk)
        {
            while (box.Items.Count > 12) box.Items.RemoveAt(12);
            int i = vk - FirstFKey;
            if (i < 0 || i >= 12) { box.Items.Add("Key 0x" + vk.ToString("X")); i = 12; }   // custom key from settings.ini
            box.SelectedIndex = i;
        }

        static int KeyOf(ComboBox box, int current)
        {
            return box.SelectedIndex >= 0 && box.SelectedIndex < 12 ? FirstFKey + box.SelectedIndex : current;
        }

        void ApplyKeys()
        {
            Settings c = app.cfg;
            int closer = KeyOf(keyCloser, c.CloserKey), further = KeyOf(keyFurther, c.FurtherKey), toggle = KeyOf(keyToggle, c.ToggleKey);
            if (closer == further || closer == toggle || further == toggle)
            {
                Say("Each hotkey needs its own key - not saved.", true);
                return;
            }
            c.CloserKey = shownCloser = closer;
            c.FurtherKey = shownFurther = further;
            c.ToggleKey = shownToggle = toggle;
            dirty = true;
            Say("Hotkeys saved.", false);
        }

        void UseAddress()
        {
            string a = address.Text.Trim();
            if (a.StartsWith("0X")) a = a.Substring(2);
            long v;
            if (!long.TryParse(a, NumberStyles.HexNumber, IC, out v) || v <= 0) { Say("Not a valid hex address (e.g. 1EA90F54458).", true); return; }
            if (app.hProc == IntPtr.Zero) { Say("Start Diablo 3 first.", true); return; }
            if (app.busy || app.scanning) { Say("A setup is running - wait a moment.", true); return; }
            app.cfg.SetupAddress = v;     // picked up by the tool's next tick
            app.SaveCfg();
            address.Text = "";
            Say("Address sent - watch the status line.", false);
        }

        void ConfirmReset()
        {
            if (MessageBox.Show(this, "This deletes the saved camera setup.\nAfterwards you must redo it in game with the on/off key.\n\nReset now?",
                    "Reset setup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            if (app.ResetSetup()) Say("Setup reset.", false);
            else Say("A setup is running - wait a moment.", true);
        }

        void Say(string text, bool error)
        {
            message.Text = text;
            message.ForeColor = error ? Theme.Bad : Theme.Dim;
        }

        static void Open(string program, string path)
        {
            try { Process.Start(program, "\"" + path.TrimEnd('\\') + "\""); } catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            Flush();
            refresh.Dispose();
            base.OnFormClosing(e);
        }

        Label AddLabel(string text, int x, int y, int w, Font font, Color color)
        {
            Label l = new Label();
            l.Text = text; l.Font = font; l.ForeColor = color;
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.SetBounds(x, y, w, 26);
            Controls.Add(l);
            return l;
        }

        void AddLine(int y)
        {
            Panel line = new Panel();
            line.BackColor = Theme.Line;
            line.SetBounds(16, y, 688, 1);
            Controls.Add(line);
        }

        void AddButton(string text, int x, int y, int w, EventHandler click)
        {
            Button b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Theme.Line;
            b.FlatAppearance.MouseOverBackColor = Theme.Hover;
            b.BackColor = Theme.Back; b.ForeColor = Theme.Fore;
            b.Cursor = Cursors.Hand;
            b.SetBounds(x, y, w, 32);
            b.Click += click;
            Controls.Add(b);
        }

        NumericUpDown AddNumber(decimal min, decimal max, decimal increment, int x, int y)
        {
            NumericUpDown n = new NumericUpDown();
            n.Minimum = min; n.Maximum = max; n.Increment = increment; n.DecimalPlaces = 2;
            n.BackColor = Theme.Back; n.ForeColor = Theme.Fore; n.BorderStyle = BorderStyle.FixedSingle;
            n.SetBounds(x, y, 90, 26);
            Controls.Add(n);
            return n;
        }

        ComboBox AddKeyBox(string label, int x)
        {
            AddLabel(label, x, 352, 70, Theme.Normal, Theme.Fore);
            ComboBox c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.FlatStyle = FlatStyle.Flat;
            c.BackColor = Theme.Back; c.ForeColor = Theme.Fore;
            for (int i = 1; i <= 12; i++) c.Items.Add("F" + i);
            c.SetBounds(x + 74, 352, 80, 26);
            Controls.Add(c);
            return c;
        }
    }
}
