// DeskComb: a stripped-down second desktop using Windows child sessions.
// SPDX-License-Identifier: GPL-3.0-only
// Usage: DeskComb.exe                    start screen
//        DeskComb.exe [width] [height]   open the second desktop straight away at that size
//        DeskComb.exe --enable|--disable turn child sessions on or off (needs admin)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Windows.Forms.Automation;

// Without this, .NET falls back to its old, weaker screen reader support.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("DeskComb")]
[assembly: AssemblyProduct("DeskComb")]
[assembly: AssemblyDescription("A second desktop for your swarm. Free.")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]
[assembly: AssemblyInformationalVersion("0.1.0")]

// ---------------------------------------------------------------- Windows

static class Native
{
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WTSEnableChildSessions([MarshalAs(UnmanagedType.Bool)] bool enable);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WTSIsChildSessionsEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WTSGetChildSessionId(out uint id);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WTSLogoffSession(IntPtr server, uint id, [MarshalAs(UnmanagedType.Bool)] bool wait);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]
    static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]
    static extern bool IsHungAppWindow(IntPtr window);
    [DllImport("user32.dll")]
    static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr window, int what, out int value, int size);

    // Stops Windows from choosing a hidden window when another one closes. A click on the taskbar still opens it.
    public static void PassOver(IntPtr window, bool on)
    {
        const int EXSTYLE = -20, NOACTIVATE = 0x8000000;
        int style = GetWindowLong(window, EXSTYLE);
        SetWindowLong(window, EXSTYLE, on ? style | NOACTIVATE : style & ~NOACTIVATE);
    }

    // Gives the keyboard to the window behind this one, so nothing typed lands in a second desktop nobody sees.
    public static void FocusNext(IntPtr window)
    {
        if (GetForegroundWindow() != window) return;
        for (IntPtr w = GetWindow(window, 2); w != IntPtr.Zero; w = GetWindow(w, 2))
        {
            int cloaked; // Store apps that only look open
            if (IsWindowVisible(w) && IsWindowEnabled(w) && !IsIconic(w) && !IsHungAppWindow(w) && GetWindowTextLength(w) > 0
                && (GetWindowLong(w, -20) & 0x80000A8) == 0 // no overlays (on top or click-through), no tool windows, none that refuse the keyboard
                && (DwmGetWindowAttribute(w, 14, out cloaked, 4) != 0 || cloaked == 0) && SetForegroundWindow(w)) return;
        }
        SetForegroundWindow(GetShellWindow());
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AllowSetForegroundWindow(int process);
    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint state);

    // Windows forgets this by itself when DeskComb closes. The screen may still turn off.
    public static bool StayAwake(bool on)
    { return SetThreadExecutionState(on ? 0x80000001 : 0x80000000) != 0; } // CONTINUOUS, plus SYSTEM_REQUIRED

    [DllImport("kernel32.dll")]
    static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool K32GetProcessMemoryInfo(IntPtr process, [In, Out] ulong[] counters, int size);

    // Memory only this program uses, as in Task Manager. Counting shared memory once per program would
    // make many small programs look huge. Asks for basic information only. Returns -1 if Windows won't say.
    public static long OwnMemory(int id)
    {
        IntPtr p = OpenProcess(0x1000, false, id); // PROCESS_QUERY_LIMITED_INFORMATION
        if (p == IntPtr.Zero) return -1;
        try
        {
            ulong[] c = new ulong[12]; // PROCESS_MEMORY_COUNTERS_EX2; [10] is PrivateWorkingSetSize
            c[0] = 96;
            return K32GetProcessMemoryInfo(p, c, 96) ? (long)c[10] : -1;
        }
        finally { CloseHandle(p); }
    }

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}

static class Setup
{
    public static bool IsOn()
    { bool on; return Native.WTSIsChildSessionsEnabled(out on) && on; }

    // Every Home edition's ID starts with "Core" (Core, CoreSingleLanguage, CoreN...).
    public static bool IsHome()
    {
        object id = Microsoft.Win32.Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID", "");
        return Convert.ToString(id).StartsWith("Core", StringComparison.OrdinalIgnoreCase);
    }

    // "Only allow Windows Hello sign-in" hides passwords, and Remote Desktop may then reject a correct one.
    public static bool HelloOnly()
    {
        object v = Microsoft.Win32.Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\PasswordLess\Device", "DevicePasswordLessBuildVersion", 0);
        return v is int && (int)v == 2;
    }

    public static bool FindSession(out uint id)
    { return Native.WTSGetChildSessionId(out id) && id != 0xFFFFFFFF; }

    // The two choices DeskComb remembers. Both are on unless the user turned them off.
    const string Choices = @"HKEY_CURRENT_USER\Software\DeskComb";
    public static bool Chosen(string name)
    { object v = Microsoft.Win32.Registry.GetValue(Choices, name, 1); return !(v is int) || (int)v != 0; }
    public static void Choose(string name, bool on)
    { try { Microsoft.Win32.Registry.SetValue(Choices, name, on ? 1 : 0); } catch (Exception) { } }

    // Windows notes per session that startup apps have run, and then doesn't start them again. Writing that note
    // early keeps them off a new second desktop, without changing the user's own startup settings. The note
    // disappears by itself. This is not documented, so if Windows changes it, the apps simply open as usual.
    public static void SkipStartupApps(uint session)
    {
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\SessionInfo\" + session, true))
                if (k != null)
                    foreach (string note in new[] { "StartupHasBeenRun", "RunStuffHasBeenRun" })
                        k.CreateSubKey(note, Microsoft.Win32.RegistryKeyPermissionCheck.Default,
                            Microsoft.Win32.RegistryOptions.Volatile).Close();
        }
        catch (Exception) { }
    }

    // Only this one switch needs admin, so only a short-lived copy of DeskComb gets it.
    // Returns null when it worked, or a message to show.
    public static string Switch(bool on)
    {
        try
        {
            ProcessStartInfo info = new ProcessStartInfo(Application.ExecutablePath, on ? "--enable" : "--disable");
            info.Verb = "runas"; info.UseShellExecute = true;
            using (Process p = Process.Start(info))
            {
                if (!p.WaitForExit(15000)) return "Windows is taking too long to answer. Try again.";
                if (p.ExitCode != 0) return "Windows refused to change the setting (error " + p.ExitCode + ").";
            }
            return IsOn() == on ? null : "Windows accepted the change, but the setting did not move.";
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            if (ex.NativeErrorCode == 1223) return "Nothing changed: the Windows permission prompt was declined.";
            return "Could not ask Windows for permission: " + ex.Message;
        }
    }
}

// Off unless the user asks for it: a password kept on this PC, so a PIN is enough to open the second desktop.
// It is encrypted with a Windows Hello key that belongs to this user and PC. Windows asks for the PIN, face or
// fingerprint each time before that key works, so neither DeskComb nor another program can read it silently.
static class SavedSignIn
{
    const string Place = @"Software\DeskComb", Entry = "SignIn", Hello = "Microsoft Passport Key Storage Provider";
    const int Pkcs1 = 2, Overwrite = 0x80, MaxBytes = 245; // what one 2048-bit RSA block can hold

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PromptInfo { public int Size; public IntPtr Parent; public string Message, Caption; public IntPtr Banner; }
    [DllImport("credui.dll", CharSet = CharSet.Unicode)]
    static extern int CredUIPromptForWindowsCredentialsW(ref PromptInfo info, int error, ref uint package, IntPtr input,
        int inputSize, out IntPtr output, out int outputSize, [MarshalAs(UnmanagedType.Bool)] ref bool save, int flags);
    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CredUnPackAuthenticationBufferW(int flags, IntPtr buffer, int size, StringBuilder user, ref int userSize,
        StringBuilder domain, ref int domainSize, StringBuilder password, ref int passwordSize);
    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CredPackAuthenticationBufferW(int flags, string user, string password, IntPtr buffer, ref int size);
    [DllImport("cryptngc.dll", CharSet = CharSet.Unicode)]
    static extern int NgcGetDefaultDecryptionKeyName(string sid, int a, int b, out string name);
    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode)]
    static extern int NCryptOpenStorageProvider(out IntPtr provider, string name, int flags);
    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode)]
    static extern int NCryptCreatePersistedKey(IntPtr provider, out IntPtr key, string algorithm, string name, int spec, int flags);
    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode)]
    static extern int NCryptOpenKey(IntPtr provider, out IntPtr key, string name, int spec, int flags);
    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode)]
    static extern int NCryptSetProperty(IntPtr key, string name, byte[] value, int size, int flags);
    [DllImport("ncrypt.dll")] static extern int NCryptFinalizeKey(IntPtr key, int flags);
    [DllImport("ncrypt.dll")]
    static extern int NCryptEncrypt(IntPtr key, byte[] input, int size, IntPtr padding, byte[] output, int outputSize, out int used, int flags);
    [DllImport("ncrypt.dll")]
    static extern int NCryptDecrypt(IntPtr key, byte[] input, int size, IntPtr padding, byte[] output, int outputSize, out int used, int flags);
    [DllImport("ncrypt.dll")] static extern int NCryptDeleteKey(IntPtr key, int flags);
    [DllImport("ncrypt.dll")] static extern int NCryptFreeObject(IntPtr handle);

    static string Sid { get { return System.Security.Principal.WindowsIdentity.GetCurrent().User.Value; } }
    static string KeyName { get { return Sid + "//DeskComb//SignIn"; } }
    static void Check(int result) { if (result != 0) throw new COMException("Windows Hello", result); }
    // The key is gone, for example because the user reset their PIN. The saved password can never be opened again.
    public static bool KeyLost(int code)
    { return code == unchecked((int)0x80090016) || code == unchecked((int)0x8009000D) || code == unchecked((int)0x80090011); }
    public static bool WasCancelled(int code) { return code == unchecked((int)0x80090036) || code == unchecked((int)0x800704C7); }

    public static bool HelloReady()
    {
        try { string name; return NgcGetDefaultDecryptionKeyName(Sid, 0, 0, out name) == 0 && !String.IsNullOrEmpty(name); }
        catch (Exception) { return false; }
    }

    static byte[] Read()
    {
        using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Place))
            return k == null ? null : k.GetValue(Entry) as byte[];
    }
    public static bool Exists { get { try { return Read() != null; } catch (Exception) { return false; } } }
    public static void Keep(byte[] locked)
    {
        using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Place))
            k.SetValue(Entry, locked, Microsoft.Win32.RegistryValueKind.Binary);
    }

    // Removes the saved password and the key that could unlock it.
    public static void Forget()
    {
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Place, true))
                if (k != null) k.DeleteValue(Entry, false);
        }
        catch (Exception) { }
        IntPtr provider, key;
        if (NCryptOpenStorageProvider(out provider, Hello, 0) != 0) return;
        if (NCryptOpenKey(provider, out key, KeyName, 0, 0) == 0 && NCryptDeleteKey(key, 0) != 0) NCryptFreeObject(key);
        NCryptFreeObject(provider);
    }

    // The name Windows knows this user by: "MicrosoftAccount\name@example.com", or "PC\name" for a local account.
    static string Account(out bool microsoft)
    {
        using (System.Security.Principal.WindowsIdentity me = System.Security.Principal.WindowsIdentity.GetCurrent())
        {
            foreach (System.Security.Principal.IdentityReference g in me.Groups)
                if (g.Value.StartsWith("S-1-11-", StringComparison.Ordinal))
                    try
                    {
                        string name = g.Translate(typeof(System.Security.Principal.NTAccount)).Value;
                        if (name.IndexOf('@') > 0) { microsoft = true; return name; }
                    }
                    catch (SystemException) { } // Windows has no name for it
            microsoft = false;
            return me.Name;
        }
    }

    // Windows' own box, asking for a name and password only. Its usual one starts with the PIN, which can't open a
    // second desktop. Returns null when it worked, "" when cancelled, or a message to show.
    public static string Ask(IntPtr window, out string user, out string password)
    {
        user = password = null;
        PromptInfo info = new PromptInfo();
        info.Size = Marshal.SizeOf(typeof(PromptInfo)); info.Parent = window; info.Caption = "Type your password, not your PIN";
        bool microsoft; string account = Account(out microsoft);
        info.Message = (microsoft ? "Use the password of your Microsoft account." : "Use your Windows password.")
            + " You only do this once. After that, your PIN, face or fingerprint is enough.";
        const int PlainName = 4, PasswordOnly = 1;
        uint package = 0; bool save = false; IntPtr buffer; int size, result, known = 0;
        CredPackAuthenticationBufferW(PlainName, account, "", IntPtr.Zero, ref known); // asks for the size
        IntPtr filled = Marshal.AllocCoTaskMem(Math.Max(1, known));
        try
        {
            if (!CredPackAuthenticationBufferW(PlainName, account, "", filled, ref known)) known = 0; // then the name starts empty
            result = CredUIPromptForWindowsCredentialsW(ref info, 0, ref package, known > 0 ? filled : IntPtr.Zero, known,
                out buffer, out size, ref save, PasswordOnly);
        }
        finally { Marshal.FreeCoTaskMem(filled); }
        if (result == 1223) return "";
        if (result != 0) return "Windows could not show its password box (error " + result + ").";
        StringBuilder u = new StringBuilder(514), d = new StringBuilder(338), p = new StringBuilder(514);
        try
        {
            int ul = u.Capacity, dl = d.Capacity, pl = p.Capacity;
            bool ok = CredUnPackAuthenticationBufferW(1, buffer, size, u, ref ul, d, ref dl, p, ref pl);
            if (!ok || p.Length == 0 || u.ToString().StartsWith("@@"))
                return "No password was typed, so nothing was saved.";
            user = d.Length > 0 ? d + "\\" + u : u.ToString();
            password = p.ToString();
            return null;
        }
        finally
        {
            for (int i = 0; i < p.Length; i++) p[i] = '\0';
            for (int i = 0; i < size; i++) Marshal.WriteByte(buffer, i, 0);
            Marshal.FreeCoTaskMem(buffer);
        }
    }

    static void Prepare(IntPtr key, IntPtr window, string why)
    {
        NCryptSetProperty(key, "HWND Handle", BitConverter.GetBytes(window.ToInt64()), IntPtr.Size, 0);
        byte[] text = Encoding.Unicode.GetBytes(why + "\0");
        NCryptSetProperty(key, "Use Context", text, text.Length, 0);
    }

    // Both of these wait for the user's PIN, so call them away from the window's own thread.
    public static byte[] Lock(IntPtr window, string user, string password)
    {
        byte[] plain = Encoding.UTF8.GetBytes(user + "\n" + password);
        IntPtr provider = IntPtr.Zero, key = IntPtr.Zero;
        try
        {
            if (plain.Length > MaxBytes) throw new ArgumentException("That password is too long to lock with Windows Hello.");
            Check(NCryptOpenStorageProvider(out provider, Hello, 0));
            Check(NCryptCreatePersistedKey(provider, out key, "RSA", KeyName, 0, Overwrite));
            Check(NCryptSetProperty(key, "Length", BitConverter.GetBytes(2048), 4, 0));
            Check(NCryptSetProperty(key, "Key Usage", BitConverter.GetBytes(3), 4, 0));    // decrypt and sign
            Check(NCryptSetProperty(key, "NgcCacheType", BitConverter.GetBytes(1), 4, 0)); // always ask the user
            Prepare(key, window, "Lock your password for DeskComb");
            Check(NCryptFinalizeKey(key, 0));
            byte[] locked = new byte[256]; int used;
            Check(NCryptEncrypt(key, plain, plain.Length, IntPtr.Zero, locked, locked.Length, out used, Pkcs1));
            Array.Resize(ref locked, used);
            return locked;
        }
        finally
        {
            Array.Clear(plain, 0, plain.Length);
            if (key != IntPtr.Zero) NCryptFreeObject(key);
            if (provider != IntPtr.Zero) NCryptFreeObject(provider);
        }
    }

    public static void Unlock(IntPtr window, out string user, out string password)
    {
        IntPtr provider = IntPtr.Zero, key = IntPtr.Zero; byte[] plain = new byte[512];
        try
        {
            byte[] locked = Read(); int used;
            if (locked == null) throw new InvalidOperationException("There is no saved sign-in.");
            Check(NCryptOpenStorageProvider(out provider, Hello, 0));
            Check(NCryptOpenKey(provider, out key, KeyName, 0, 0));
            Prepare(key, window, "Open your second desktop");
            Check(NCryptSetProperty(key, "PinCacheIsGestureRequired", BitConverter.GetBytes(1), 4, 0)); // 1 byte gives "bad data"
            Check(NCryptDecrypt(key, locked, locked.Length, IntPtr.Zero, plain, plain.Length, out used, Pkcs1));
            string[] parts = Encoding.UTF8.GetString(plain, 0, used).Split(new[] { '\n' }, 2);
            user = parts[0]; password = parts[1];
        }
        finally
        {
            Array.Clear(plain, 0, plain.Length);
            if (key != IntPtr.Zero) NCryptFreeObject(key);
            if (provider != IntPtr.Zero) NCryptFreeObject(provider);
        }
    }
}

// CPU and memory of one session, split into the game and everything else.
class Usage
{
    public double GameCpu, RestCpu;
    public long GameMb, RestMb;
    Dictionary<int, TimeSpan> last = new Dictionary<int, TimeSpan>();
    DateTime lastTime = DateTime.UtcNow;

    public void Sample(int session)
    {
        GameCpu = RestCpu = 0; long gameMem = 0, restMem = 0;
        DateTime now = DateTime.UtcNow;
        double span = Math.Max(1, (now - lastTime).TotalMilliseconds * Environment.ProcessorCount);
        Dictionary<int, TimeSpan> cpu = new Dictionary<int, TimeSpan>();
        foreach (Process p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.SessionId != session) continue;
                    bool game = p.ProcessName.IndexOf("roblox", StringComparison.OrdinalIgnoreCase) >= 0;
                    long mem = Native.OwnMemory(p.Id);
                    if (mem < 0) mem = Math.Min(p.WorkingSet64, p.PrivateMemorySize64); // older or protected
                    if (game) gameMem += mem; else restMem += mem;
                    TimeSpan t = p.TotalProcessorTime, old;
                    cpu[p.Id] = t;
                    if (last.TryGetValue(p.Id, out old))
                    {
                        double pct = Math.Max(0, (t - old).TotalMilliseconds) / span * 100;
                        if (game) GameCpu += pct; else RestCpu += pct;
                    }
                }
                catch (Exception) { } // process exited, or Windows hides its CPU time
            }
        }
        last = cpu; lastTime = now;
        GameMb = gameMem >> 20; RestMb = restMem >> 20;
    }
}

// ---------------------------------------------------------------- Remote Desktop control

[ComImport, Guid("302D8188-0052-4807-806A-362B628F9AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMsRdpExtendedSettings
{
    void set_Property([MarshalAs(UnmanagedType.BStr)] string name, [In] ref object value);
    [return: MarshalAs(UnmanagedType.Struct)]
    object get_Property([MarshalAs(UnmanagedType.BStr)] string name);
}

// Only the one setting DeskComb needs; the gap skips the 60 entries before it.
[ComImport, Guid("4F6996D5-D7B1-412C-B0FF-063718566907"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMsRdpClientNonScriptable5
{
    void _VtblGap1_60();
    void set_AllowPromptingForCredentials([MarshalAs(UnmanagedType.VariantBool)] bool allow);
    [return: MarshalAs(UnmanagedType.VariantBool)]
    bool get_AllowPromptingForCredentials();
}

// The two control events DeskComb needs (IMsTscAxEvents)
[ComImport, Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
interface IRdpEvents
{
    [DispId(2)] void OnConnected();
    [DispId(4)] void OnDisconnected(int reason);
}

[ClassInterface(ClassInterfaceType.None)]
public class RdpEvents : IRdpEvents
{
    public Action Connected;
    public Action<int> Disconnected;
    public void OnConnected() { Connected(); }
    public void OnDisconnected(int reason) { Disconnected(reason); }
}

// Microsoft's own Remote Desktop control (MsRdpClient9NotSafeForScripting)
class RdpView : AxHost
{
    public readonly RdpEvents Rdp = new RdpEvents();
    ConnectionPointCookie cookie;
    readonly Size desktop;
    int zoom = 100; bool noZoom;
    public RdpView(int w, int h) : base("8B918B82-7985-4C24-89DF-C33AD2BBFBCD") { desktop = new Size(w, h); }
    public object Ocx { get { return GetOcx(); } }
    protected override void CreateSink()
    { cookie = new ConnectionPointCookie(GetOcx(), Rdp, typeof(IRdpEvents)); }
    protected override void DetachSink()
    { if (cookie != null) { cookie.Disconnect(); cookie = null; } }

    static void Set(object o, string name, object value)
    { o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new object[] { value }); }
    static object Get(object o, string name)
    { return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null); }
    // For savings that are optional: older controls may lack one.
    static void TrySet(object o, string name, object value)
    { try { Set(o, name, value); } catch (Exception ex) { Debug.WriteLine(name + ": " + ex.Message); } }
    void Call(string name)
    { Ocx.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, Ocx, null); }

    // ask = false: Windows signs in by itself or fails at once, and never shows a password box.
    // ask = true: Windows may show its own "Windows Security" sign-in, and DeskComb never sees that password.
    // user and password are null, except for a sign-in the user asked DeskComb to keep (see SavedSignIn).
    // Windows ignores sign-ins saved in its Credential Manager for child sessions (tested 2026-12-25).
    public void Open(bool ask, string user, string password)
    {
        object rdp = Ocx;
        Set(rdp, "Server", "localhost");
        Set(rdp, "DesktopWidth", desktop.Width);
        Set(rdp, "DesktopHeight", desktop.Height);
        TrySet(rdp, "ColorDepth", 16);
        object adv = Get(rdp, "AdvancedSettings9");
        Set(adv, "EnableCredSspSupport", true);
        TrySet(adv, "SmartSizing", true);
        // No wallpaper, window-drag contents, menu animation, themes, cursor shadow/blink
        TrySet(adv, "PerformanceFlags", 0x6F);
        TrySet(adv, "AudioRedirectionMode", 2); // no audio
        foreach (string p in new[] { "RedirectDrives", "RedirectPrinters", "RedirectPorts",
                                     "RedirectSmartCards", "RedirectClipboard", "RedirectDevices" })
            TrySet(adv, p, false);
        ((IMsRdpClientNonScriptable5)rdp).set_AllowPromptingForCredentials(ask);
        if (password != null) { Set(rdp, "UserName", user); Set(adv, "ClearTextPassword", password); }
        object yes = true;
        ((IMsRdpExtendedSettings)rdp).set_Property("ConnectToChildSession", ref yes);
        Call("Connect");
    }

    // Shows the whole picture in the middle of an area, as large as fits. Only the view changes: the second desktop
    // keeps its own size, so a macro that reads the screen sees no difference.
    public void FitIn(Rectangle area)
    {
        if (area.Width < 1 || area.Height < 1) return;
        double fit = Math.Min((double)area.Width / desktop.Width, (double)area.Height / desktop.Height);
        Zoom(Math.Max(100, (int)(fit * 100)));
        double scale = fit < 1 ? fit : zoom / 100.0;
        int w = (int)Math.Ceiling(desktop.Width * scale), h = (int)Math.Ceiling(desktop.Height * scale); // a pixel short means scroll bars
        Bounds = new Rectangle(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    // SmartSizing only shrinks the picture. ZoomLevel enlarges it, and Microsoft allows one of the two at a time.
    // Setting ZoomLevel while not connected crashes the whole program (tested 2026-12-25), so check right before.
    void Zoom(int percent)
    {
        if (percent == zoom || noZoom) return;
        object rdp = Ocx;
        if (rdp == null || Convert.ToInt32(Get(rdp, "Connected")) != 1) return;
        object adv = Get(rdp, "AdvancedSettings9");
        try
        {
            if (percent > 100) Set(adv, "SmartSizing", false);
            object value = (uint)percent;
            ((IMsRdpExtendedSettings)rdp).set_Property("ZoomLevel", ref value);
            zoom = percent;
        }
        catch (Exception ex) { noZoom = true; Debug.WriteLine("ZoomLevel: " + ex.Message); } // then it stays at normal size
        if (zoom == 100) TrySet(adv, "SmartSizing", true);
    }

    public void Cancel() { Call("Disconnect"); }
}

// ---------------------------------------------------------------- Look (all original art, drawn in code)

static class Theme
{
    public static readonly Color Ink = Color.FromArgb(58, 34, 8), Muted = Color.FromArgb(108, 74, 32),
        Honey = Color.FromArgb(255, 204, 64), Amber = Color.FromArgb(245, 170, 36), Edge = Color.FromArgb(168, 100, 8),
        Cream = Color.FromArgb(255, 245, 216), Card = Color.FromArgb(255, 253, 246), Line = Color.FromArgb(232, 202, 134),
        Sky = Color.FromArgb(150, 216, 255), Leaf = Color.FromArgb(38, 118, 48), LeafEdge = Color.FromArgb(18, 70, 26),
        Berry = Color.FromArgb(170, 36, 30);

    // Windows contrast themes: drop the art and use the user's own colors.
    public static bool Plain { get { return SystemInformation.HighContrast; } }
    public static Color Text1 { get { return Plain ? SystemColors.WindowText : Ink; } }
    public static Color Text2 { get { return Plain ? SystemColors.WindowText : Muted; } }

    // Starts from the user's Windows font, so a larger text size setting carries over.
    public static Font Text(float extra, bool bold)
    {
        Font f = SystemFonts.MessageBoxFont;
        return new Font(f.FontFamily, f.SizeInPoints + extra, bold ? FontStyle.Bold : FontStyle.Regular);
    }

    public static PointF[] Hex(float x, float y, float r)
    {
        PointF[] p = new PointF[6];
        for (int i = 0; i < 6; i++)
        {
            double a = Math.PI / 3 * i + Math.PI / 6;
            p[i] = new PointF(x + r * (float)Math.Cos(a), y + r * (float)Math.Sin(a));
        }
        return p;
    }

    public static GraphicsPath Round(RectangleF r, float d)
    {
        d = Math.Min(d, Math.Min(r.Width, r.Height));
        GraphicsPath p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Fill(Graphics g, RectangleF r, float d, Color c)
    { using (GraphicsPath p = Round(r, d)) using (Brush b = new SolidBrush(c)) g.FillPath(b, p); }

    public static void Stroke(Graphics g, RectangleF r, float d, Color c, float width)
    { using (GraphicsPath p = Round(r, d)) using (Pen pen = new Pen(c, width)) g.DrawPath(pen, p); }

    // Honeycomb in one soft color, getting stronger from left to right.
    public static void Pattern(Graphics g, RectangleF area, float r, Color c, int from, int to)
    {
        float dx = r * 1.732f; int row = 0;
        for (float y = area.Y; y < area.Bottom + r; y += r * 1.5f, row++)
        {
            int col = 0;
            for (float x = area.X + (row % 2) * dx / 2; x < area.Right + dx; x += dx, col++)
            {
                float t = Math.Max(0, Math.Min(1, (x - area.X) / Math.Max(1, area.Width)));
                float vary = .35f + .22f * ((col * 7 + row * 5) % 4);
                int alpha = Math.Max(0, Math.Min(255, (int)((from + (to - from) * t) * vary)));
                if (alpha < 3) continue;
                using (Brush b = new SolidBrush(Color.FromArgb(alpha, c))) g.FillPolygon(b, Hex(x, y, r * .92f));
            }
        }
    }

    // The logo: a honeycomb cell holding a monitor.
    public static void Logo(Graphics g, float x, float y, float r, Color cell)
    {
        using (Brush b = new SolidBrush(cell)) g.FillPolygon(b, Hex(x, y, r));
        using (Pen pen = new Pen(Ink, Math.Max(1.5f, r / 10)) { LineJoin = LineJoin.Round }) g.DrawPolygon(pen, Hex(x, y, r));
        Monitor(g, x, y - r * .08f, r * 1.12f, r * .74f, Sky);
        using (Brush b = new SolidBrush(Honey)) g.FillPolygon(b, Hex(x, y - r * .08f, r * .2f));
        using (Pen pen = new Pen(Ink, Math.Max(1f, r / 18))) g.DrawPolygon(pen, Hex(x, y - r * .08f, r * .2f));
    }

    public static void Monitor(Graphics g, float x, float y, float w, float h, Color screen)
    {
        float rim = Math.Max(1.5f, h * .1f);
        RectangleF box = new RectangleF(x - w / 2, y - h / 2, w, h);
        using (Brush ink = new SolidBrush(Ink))
        {
            g.FillRectangle(ink, x - w * .08f, box.Bottom - 1, w * .16f, h * .2f);
            g.FillRectangle(ink, x - w * .24f, box.Bottom + h * .16f, w * .48f, Math.Max(1.5f, h * .09f));
        }
        Fill(g, box, h * .28f, Ink);
        Fill(g, RectangleF.Inflate(box, -rim, -rim), h * .14f, screen);
    }

    public static Icon AppIcon()
    {
        using (Bitmap b = new Bitmap(32, 32))
        {
            using (Graphics g = Graphics.FromImage(b))
            { g.SmoothingMode = SmoothingMode.AntiAlias; Logo(g, 16, 16, 15, Honey); }
            return Icon.FromHandle(b.GetHicon());
        }
    }

    // Windows 11 can color the title bar to match. Older versions ignore this.
    public static void Caption(IntPtr window)
    {
        int back = Plain ? -1 : ColorTranslator.ToWin32(Honey), text = Plain ? -1 : ColorTranslator.ToWin32(Ink);
        try
        {
            Native.DwmSetWindowAttribute(window, 35, ref back, 4);
            Native.DwmSetWindowAttribute(window, 36, ref text, 4);
        }
        catch (Exception) { }
    }
}

// A drawing with words in it. Screen readers get the words.
class Picture : Control
{
    protected Picture()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.StaticText;
    }
}

// The name on a layer of honey that runs down over the page.
class Header : Picture
{
    readonly Font title = Theme.Text(19, true), line = Theme.Text(3, false);
    const string Tagline = "A second desktop for your swarm. Free.";
    public Header() { AccessibleName = "DeskComb. " + Tagline; }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; float s = g.DpiX / 96f, flat = Height - 30 * s;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Plain ? SystemColors.Window : Parent.BackColor);
        if (!Theme.Plain)
            using (GraphicsPath honey = new GraphicsPath())
            {
                float[] drip = { 10, 24, 6, 17, 28, 9, 20, 5, 14, 25, 8 };
                float step = 54 * s; int i = 0;
                honey.AddLine(0, 0, 0, flat);
                for (float x = 0; x < Width; x += step, i++)
                {
                    float d = drip[i % drip.Length] * s, q = step / 4;
                    honey.AddBezier(x, flat, x + q, flat, x + q, flat + d, x + 2 * q, flat + d);
                    honey.AddBezier(x + 2 * q, flat + d, x + 3 * q, flat + d, x + 3 * q, flat, x + step, flat);
                }
                honey.AddLine(i * step, flat, i * step, 0);
                honey.CloseFigure();
                GraphicsState saved = g.Save();
                g.TranslateTransform(0, 3 * s);
                using (Brush shade = new SolidBrush(Color.FromArgb(46, Theme.Edge))) g.FillPath(shade, honey);
                g.Restore(saved); saved = g.Save();
                using (Brush b = new LinearGradientBrush(new RectangleF(0, -1, Width + 1, Height + 2), Theme.Honey, Theme.Amber, 90f)) g.FillPath(b, honey);
                g.SetClip(honey, CombineMode.Intersect);
                Theme.Pattern(g, new RectangleF(Width * .42f, 0, Width * .58f, Height), 23 * s, Color.White, 0, 150);
                g.Restore(saved);
                Theme.Logo(g, 66 * s, flat / 2 + 2 * s, 38 * s, Theme.Card);
            }
        int left = (int)((Theme.Plain ? 24 : 118) * s);
        Size t = TextRenderer.MeasureText(g, "DeskComb", title), u = TextRenderer.MeasureText(g, Tagline, line);
        int top = (int)(flat - t.Height - u.Height) / 2 + (int)(2 * s);
        TextRenderer.DrawText(g, "DeskComb", title, new Point(left, top), Theme.Text1);
        TextRenderer.DrawText(g, Tagline, line, new Point(left + (int)(4 * s), top + t.Height - (int)(2 * s)), Theme.Text1);
    }
}

// Shown over the second desktop until it is ready.
class Cover : Picture
{
    readonly Font big = Theme.Text(9, true), small = Theme.Text(2, false);
    string heading = "", detail = "";
    public void Say(string heading, string detail)
    { this.heading = heading; this.detail = detail; AccessibleName = heading + " " + detail; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; float s = g.DpiX / 96f; int mid = Height / 2;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Plain ? SystemColors.Window : Theme.Cream);
        if (!Theme.Plain)
        {
            Theme.Pattern(g, ClientRectangle, 34 * s, Theme.Honey, 34, 90);
            if (Height > 260 * s) Theme.Logo(g, Width / 2f, mid - 72 * s, 46 * s, Theme.Honey);
        }
        TextFormatFlags f = TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        int pad = (int)(24 * s), w = Math.Max(1, Width - 2 * pad), gap = (int)(8 * s);
        int h = TextRenderer.MeasureText(g, heading, big, new Size(w, 0), f).Height;
        TextRenderer.DrawText(g, heading, big, new Rectangle(pad, mid, w, h), Theme.Text1, f);
        TextRenderer.DrawText(g, detail, small, new Rectangle(pad, mid + h + gap, w, Math.Max(1, Height - mid - h - gap)), Theme.Text2, f);
    }
}

// A rounded white panel that lays out its contents in rows.
class Card : TableLayoutPanel
{
    public Card()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; Dock = DockStyle.Fill;
        Padding = new Padding(22, 18, 22, 22); Margin = new Padding(8);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        Graphics g = e.Graphics; float s = g.DpiX / 96f;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent.BackColor);
        RectangleF r = new RectangleF(s, s, Width - 2 * s, Height - 5 * s);
        if (!Theme.Plain) { RectangleF low = r; low.Offset(0, 3 * s); Theme.Fill(g, low, 26 * s, Theme.Line); }
        Theme.Fill(g, r, 26 * s, BackColor);
        Theme.Stroke(g, r, 26 * s, Theme.Plain ? SystemColors.WindowText : Theme.Line, 1.5f * s);
    }
}

// A real Windows button underneath, so keyboard and screen readers work as usual.
class HoneyButton : Button
{
    public Color Face = Theme.Honey, Low = Theme.Edge, FaceText = Theme.Ink;
    bool hover, down;

    public HoneyButton(string text, EventHandler click)
    {
        Text = text; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; Cursor = Cursors.Hand;
        MinimumSize = new Size(100, 44); Padding = new Padding(12, 4, 12, 6); Margin = new Padding(4);
        Click += click;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; base.OnMouseUp(e); }

    // The top of the button is this much lighter than Face; dark buttons stay dark so white text stays readable.
    static Color Mix(Color a, Color b, float t)
    { return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t)); }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Theme.Plain) { base.OnPaint(e); return; }
        Graphics g = e.Graphics; float s = g.DpiX / 96f, lip = 4 * s, push = down ? 3 * s : 0, d = 18 * s;
        g.Clear(Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool dark = FaceText.GetBrightness() > .5f;
        Color face = Enabled ? Face : Color.FromArgb(226, 220, 206), low = Enabled ? Low : Color.FromArgb(170, 160, 140);
        if (hover && Enabled) face = Mix(face, dark ? Color.Black : Color.White, dark ? .12f : .3f);
        RectangleF r = new RectangleF(s, s + push, Width - 2 * s, Height - 2 * s - lip);
        Theme.Fill(g, new RectangleF(s, s + lip, Width - 2 * s, Height - 2 * s - lip), d, low);
        using (GraphicsPath p = Theme.Round(r, d))
        using (Brush b = new LinearGradientBrush(RectangleF.Inflate(r, 1, 1), dark ? face : Mix(face, Color.White, .35f), face, 90f)) g.FillPath(b, p);
        Theme.Stroke(g, r, d, low, 1.5f * s);
        Color text = Enabled ? FaceText : Color.FromArgb(90, 80, 60);
        if (Focused) Theme.Stroke(g, RectangleF.Inflate(r, -4 * s, -4 * s), d - 7 * s, text, 2 * s);
        TextFormatFlags f = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
        if (!ShowKeyboardCues) f |= TextFormatFlags.HidePrefix;
        TextRenderer.DrawText(g, Text, Font, Rectangle.Round(r), text, f);
    }
}

// One picture size. A real radio button, drawn as a tile with a monitor at its true relative size.
class SizeTile : RadioButton
{
    public readonly int W, H;
    readonly string name;
    bool hover;

    public SizeTile(string name, int w, int h)
    {
        this.name = name; W = w; H = h;
        Appearance = Appearance.Button; TextAlign = ContentAlignment.MiddleCenter; Cursor = Cursors.Hand;
        Text = name + "\n" + w + " × " + h; AccessibleName = name + ", " + w + " by " + h;
        Dock = DockStyle.Fill; Margin = new Padding(3); Font = Theme.Text(0, false);
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Theme.Plain) { base.OnPaint(e); return; }
        Graphics g = e.Graphics; float s = g.DpiX / 96f, d = 16 * s;
        g.Clear(Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF r = new RectangleF(1.5f * s, 1.5f * s, Width - 3 * s, Height - 3 * s);
        Theme.Fill(g, r, d, Checked ? Color.FromArgb(255, 226, 140) : hover ? Theme.Cream : Theme.Card);
        Theme.Stroke(g, r, d, Checked ? Theme.Ink : Theme.Line, (Checked ? 2.5f : 1.5f) * s);
        if (Focused) Theme.Stroke(g, RectangleF.Inflate(r, -4 * s, -4 * s), d - 6 * s, Theme.Ink, 1.5f * s);
        float k = Math.Min(50f / Math.Max(1600, W), 25f / Math.Max(900, H)) * s;
        Theme.Monitor(g, Width / 2f, 26 * s, W * k, H * k, Checked ? Theme.Honey : Theme.Sky);
        if (Checked) Mark.Draw(g, Width - 15 * s, 15 * s, 9 * s, 1);
        using (Font bold = new Font(Font, FontStyle.Bold))
        {
            TextFormatFlags f = TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            int line = Font.Height, top = Height - 2 * line - (int)(9 * s);
            TextRenderer.DrawText(g, name, bold, new Rectangle(0, top, Width, line), Theme.Ink, f);
            TextRenderer.DrawText(g, W + " × " + H, Font, new Rectangle(0, top + line, Width, line), Theme.Muted, f);
        }
    }
}

// A honeycomb cell with a tick, "!" or "i": shape and wording carry the meaning, not only color.
class Mark : Picture
{
    int kind;
    public Mark()
    { Size = new Size(30, 32); Margin = new Padding(0, 1, 12, 0); AccessibleRole = AccessibleRole.Graphic; Kind = 0; }

    public int Kind // 0 note, 1 good, 2 problem
    {
        get { return kind; }
        set { kind = value; AccessibleName = value == 1 ? "Good" : value == 2 ? "Problem" : "Note"; Invalidate(); }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias; e.Graphics.Clear(Parent.BackColor);
        Draw(e.Graphics, Width / 2f, Height / 2f, Math.Min(Width, Height) * .48f, kind);
    }

    public static void Draw(Graphics g, float x, float y, float r, int kind)
    {
        Color line = Theme.Plain ? SystemColors.WindowText : kind == 0 ? Theme.Ink : Color.White;
        if (Theme.Plain) using (Pen p = new Pen(line, 2)) g.DrawPolygon(p, Theme.Hex(x, y, r - 1));
        else using (Brush b = new SolidBrush(kind == 1 ? Theme.Leaf : kind == 2 ? Theme.Berry : Theme.Honey)) g.FillPolygon(b, Theme.Hex(x, y, r));
        using (Pen p = new Pen(line, r / 4.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            if (kind == 1)
                g.DrawLines(p, new[] { new PointF(x - r * .38f, y), new PointF(x - r * .1f, y + r * .3f), new PointF(x + r * .4f, y - r * .3f) });
            else
            {
                float d = kind == 2 ? 1 : -1; // "i" is "!" upside down
                g.DrawLine(p, x, y - d * r * .45f, x, y + d * r * .08f);
                g.DrawLine(p, x, y + d * r * .45f, x + .1f, y + d * r * .45f);
            }
        }
    }
}

// A label that fills with honey as CPU use rises.
class HoneyMeter : Label
{
    double fill;
    string all = "", little = ""; // Tiny only has room for the CPU
    bool brief;
    public bool Brief { set { brief = value; Write(); } }
    void Write() { Text = brief ? little : all; Invalidate(); }
    public HoneyMeter()
    {
        AutoSize = false; Dock = DockStyle.Fill; Margin = new Padding(5, 7, 5, 7);
        TextAlign = ContentAlignment.MiddleCenter; AutoEllipsis = true; DoubleBuffered = true;
    }
    public void Say(string text) { fill = 0; all = little = text; Write(); }
    public void Show(string name, double cpu, long mb)
    {
        fill = Math.Max(0, Math.Min(1, cpu / 100));
        all = String.Format("{0}: {1:0.0}% CPU, {2:N0} MB", name, cpu, mb);
        little = String.Format("{0}: {1:0}% CPU", name, cpu);
        Write();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (!Theme.Plain)
        {
            Graphics g = e.Graphics; float s = g.DpiX / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF r = new RectangleF(s, s, Width - 2 * s, Height - 2 * s);
            Theme.Fill(g, r, Height, Theme.Card);
            using (GraphicsPath p = Theme.Round(r, Height))
            using (Brush honey = new SolidBrush(Theme.Amber))
            {
                GraphicsState saved = g.Save();
                g.SetClip(p, CombineMode.Intersect);
                g.FillRectangle(honey, 0, 0, (float)(Width * fill), Height);
                g.Restore(saved);
            }
            Theme.Stroke(g, r, Height, Theme.Edge, 1.5f * s);
        }
        base.OnPaint(e);
    }
}

// ---------------------------------------------------------------- Window

class MainForm : Form
{
    readonly Panel home = new Panel(), desk = new Panel();
    readonly TableLayoutPanel body = new TableLayoutPanel(), bar = new TableLayoutPanel(), tiles = new TableLayoutPanel();
    readonly Card openCard = new Card(), checkCard = new Card();
    readonly Header header = new Header();
    readonly Cover cover = new Cover();
    readonly Label footer = new Label(), status = Words(2, false);
    readonly Label editionHead = Words(2, true), editionText = Words(1, false), switchHead = Words(2, true), switchText = Words(1, false),
        signInHead = Words(2, true), signInText = Words(1, false);
    readonly Mark editionMark = new Mark(), switchMark = new Mark(), signInMark = new Mark(), statusMark = new Mark();
    readonly HoneyButton switchButton, openButton, signInButton, pinButton, forgetButton, endHomeButton, tinyButton, hideButton, endButton;
    readonly HoneyMeter game = new HoneyMeter(), rest = new HoneyMeter();
    readonly CheckBox awake, skip;
    readonly Timer timer = new Timer(), closing = new Timer(), skipping = new Timer();
    readonly ToolTip tips = new ToolTip();
    readonly List<Label> quiet = new List<Label>(); // smaller explanations, in the softer text color
    RdpView view; // exists only while a second desktop is open, which keeps the start screen light
    Usage usage;
    bool tiny, away, wasTiny, connected, cancelled, asking, ending, fresh, supplied;
    Point shownAt;
    int closingChecks, lostCode, skipChecks;
    byte[] pending; // a locked password, kept only once Windows has accepted it
    Rectangle normalBounds;
    FormWindowState normalState;
    Size homeSize;

    static Label Words(float size, bool bold)
    {
        Label l = new Label(); l.AutoSize = true; l.Dock = DockStyle.Fill; l.UseMnemonic = false;
        l.Font = Theme.Text(size, bold); l.Margin = new Padding(0, 1, 0, 1);
        return l;
    }
    Label Quiet(Label l, string text) { l.Text = text; quiet.Add(l); return l; }
    static Label Heading(string text)
    { Label l = Words(6, true); l.Text = text; l.Margin = new Padding(0, 0, 0, 4); return l; }

    public MainForm(int w, int h, bool openNow)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        Text = "DeskComb"; Icon = Theme.AppIcon(); Font = Theme.Text(2, false);
        ClientSize = new Size(940, 676); MinimumSize = new Size(340, 250);
        StartPosition = FormStartPosition.CenterScreen;

        // Start screen, left: open it
        openButton = new HoneyButton("&Open second desktop", delegate { OpenDesk(false, null, null); });
        openButton.Face = Theme.Leaf; openButton.Low = Theme.LeafEdge; openButton.FaceText = Color.White;
        openButton.Font = Theme.Text(6, true); openButton.MinimumSize = new Size(240, 62);
        openButton.AutoSizeMode = AutoSizeMode.GrowOnly; openButton.Dock = DockStyle.Fill; openButton.Margin = new Padding(0, 6, 0, 12);
        signInButton = Soft("Use the &Windows sign-in", delegate { OpenDesk(true, null, null); });
        pinButton = Soft("Use my &PIN next time", delegate { SaveSignIn(); });
        endHomeButton = Soft("&End second desktop", delegate { EndSession(); });

        SizeTile[] options = { new SizeTile("Small", 800, 600), new SizeTile("Standard", 1024, 768),
            new SizeTile("Wide", 1280, 720), new SizeTile("Large", 1600, 900) };
        foreach (SizeTile t in options) { t.Checked = t.W == w && t.H == h; tiles.Controls.Add(t); }
        if (Picked() == null) { SizeTile own = new SizeTile("Custom", w, h); own.Checked = true; tiles.Controls.Add(own); }
        tiles.ColumnCount = tiles.Controls.Count; tiles.RowCount = 1; tiles.Height = 98; tiles.Margin = new Padding(-3, 2, -3, 0);
        tiles.Anchor = AnchorStyles.Left | AnchorStyles.Right; tiles.AccessibleName = "Picture size";
        tiles.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < tiles.ColumnCount; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / tiles.ColumnCount));
        Label sizeLabel = Words(2, true); sizeLabel.Text = "Picture size"; sizeLabel.Margin = new Padding(0, 14, 0, 2);

        awake = Choice("&Keep this PC awake", "KeepAwake", "Stops Windows going to sleep while the second desktop is open, which would stop your macro. The screen can still turn off.");
        skip = Choice("&Skip startup apps there", "SkipStartupApps", "Apps that start with Windows, such as Spotify or Teams, stay off a new second desktop. Your normal desktop doesn't change.");
        FlowLayoutPanel choices = new FlowLayoutPanel();
        choices.AutoSize = true; choices.Dock = DockStyle.Fill; choices.Margin = new Padding(0, 6, 0, 0);
        choices.Controls.Add(awake); choices.Controls.Add(skip);

        TableLayoutPanel news = new TableLayoutPanel();
        news.AutoSize = true; news.Dock = DockStyle.Fill; news.ColumnCount = 2; news.Margin = new Padding(0);
        news.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); news.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        FlowLayoutPanel extras = new FlowLayoutPanel();
        extras.AutoSize = true; extras.Dock = DockStyle.Fill; extras.Margin = new Padding(-4, 4, 0, 0);
        extras.Controls.Add(signInButton); extras.Controls.Add(pinButton); extras.Controls.Add(endHomeButton);
        status.Margin = new Padding(0, 5, 0, 0); status.LiveSetting = AutomationLiveSetting.Assertive; // spoken when it changes
        news.Controls.Add(statusMark, 0, 0); news.Controls.Add(status, 1, 0); news.Controls.Add(extras, 1, 1);

        openCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        openCard.Controls.Add(Heading("Your second desktop"));
        openCard.Controls.Add(Quiet(Words(1, false), "Run your macro there and keep using your own mouse and keyboard here."));
        openCard.Controls.Add(sizeLabel); openCard.Controls.Add(tiles);
        openCard.Controls.Add(choices); openCard.Controls.Add(openButton); openCard.Controls.Add(news);

        // Start screen, right: what Windows needs
        switchButton = new HoneyButton("&Turn on", delegate { FlipSwitch(); });
        switchButton.Margin = new Padding(0, 6, 0, 0);
        checkCard.ColumnCount = 2;
        checkCard.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); checkCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Label checks = Heading("Hive check"); checkCard.Controls.Add(checks, 0, 0); checkCard.SetColumnSpan(checks, 2);
        checkCard.RowCount = 1;
        AddCheck(editionMark, editionHead, Quiet(editionText, ""), null);
        AddCheck(switchMark, switchHead, Quiet(switchText, "A Windows setting. Changing it needs admin permission."), switchButton);
        forgetButton = Soft("&Forget it", delegate { SavedSignIn.Forget(); RefreshHome(); Say(1, "Your saved password is gone from this PC."); });
        forgetButton.AccessibleName = "Forget my saved password"; forgetButton.Margin = new Padding(0, 6, 0, 0); signInMark.Kind = 1;
        AddCheck(signInMark, signInHead, Quiet(signInText, ""), forgetButton);

        body.Dock = DockStyle.Top; body.AutoSize = true; body.Padding = new Padding(16, 2, 16, 4); body.ColumnCount = 2;
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58)); body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        body.Controls.Add(openCard, 0, 0); body.Controls.Add(checkCard, 1, 0);
        header.Dock = DockStyle.Top; header.Height = 130;
        footer.Dock = DockStyle.Bottom; footer.AutoSize = false; footer.Height = 32;
        footer.TextAlign = ContentAlignment.MiddleCenter; footer.Font = Theme.Text(0, false);
        quiet.Add(footer); footer.Text = "DeskComb " + Application.ProductVersion + ". Not affiliated with Bee Swarm Simulator.";
        home.Dock = DockStyle.Fill; home.AutoScroll = true;
        home.Controls.Add(body); home.Controls.Add(header); home.Controls.Add(footer);

        // Second desktop
        tinyButton = Soft("Tiny", delegate { ToggleTiny(); });
        hideButton = Soft("Hide", delegate { GoAway(); });
        endButton = Soft("End", delegate { if (connected) EndSession(); else CancelOpening(); });
        tinyButton.MinimumSize = hideButton.MinimumSize = endButton.MinimumSize = new Size(72, 44); // all of Tiny's bar has to fit
        tips.SetToolTip(hideButton, "Take DeskComb off the screen and keep it running. Click it on the taskbar or press Ctrl+Alt+Home to bring it back.");
        tips.SetToolTip(tinyButton, "Shrink to a corner, stay on top and keep running. Ctrl+Alt+Home jumps to these buttons.");
        tips.SetToolTip(endButton, "Close everything on the second desktop. Ctrl+Alt+Home jumps to these buttons.");
        bar.Dock = DockStyle.Top; bar.Height = 56; bar.ColumnCount = 5; bar.RowCount = 1; bar.Padding = new Padding(4, 2, 4, 2);
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (int i = 0; i < 3; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bar.Controls.Add(game, 0, 0); bar.Controls.Add(rest, 1, 0); bar.Controls.Add(tinyButton, 2, 0);
        bar.Controls.Add(hideButton, 3, 0); bar.Controls.Add(endButton, 4, 0);
        cover.Dock = DockStyle.Fill;
        desk.Dock = DockStyle.Fill; desk.Visible = false;
        desk.Controls.Add(cover); desk.Controls.Add(bar);

        Controls.Add(home); Controls.Add(desk);
        AcceptButton = openButton;
        ApplyColors();
        signInButton.Visible = pinButton.Visible = false;
        ResumeLayout(false); PerformLayout();

        timer.Interval = 3000;
        timer.Tick += delegate { if (away) StayAway(); else UpdateStats(); };
        closing.Interval = 500;
        closing.Tick += delegate { CheckClosed(); };
        skipping.Interval = 50;
        skipping.Tick += delegate
        {
            uint sid;
            if (!connected || --skipChecks <= 0) skipping.Stop();
            else if (Setup.FindSession(out sid)) Setup.SkipStartupApps(sid);
        };
        home.Resize += delegate { Arrange(); };
        desk.Resize += delegate { PlaceView(); };
        Activated += delegate
        {
            if (home.Visible) RefreshHome();
            if (away) BeginInvoke((Action)delegate { if (away && Native.GetForegroundWindow() == Handle) ComeBack(true); }); // the taskbar or Alt+Tab
        };
        Shown += delegate { homeSize = ClientSize; Arrange(); openButton.Focus(); if (openNow) OpenDesk(false, null, null); };
        RefreshHome();
        uint left;
        if (Setup.FindSession(out left)) Say(0, StillRunning);
        else if (Setup.IsOn()) Say(1, "Ready to open."); else Say(0, "The first time, Windows asks for admin permission.");
    }

    const string StillRunning = "Your second desktop is still running, without a picture. Return to it, or end it to free the memory it uses.";

    CheckBox Choice(string text, string name, string tip)
    {
        CheckBox c = new CheckBox(); c.Text = text; c.AutoSize = true; c.Cursor = Cursors.Hand;
        c.MinimumSize = new Size(0, 32); c.Margin = new Padding(2, 0, 14, 0); c.Checked = Setup.Chosen(name);
        c.CheckedChanged += delegate { Setup.Choose(name, c.Checked); };
        c.AccessibleDescription = tip; tips.SetToolTip(c, tip);
        return c;
    }

    static HoneyButton Soft(string text, EventHandler click)
    { HoneyButton b = new HoneyButton(text, click); b.Face = Theme.Card; return b; }

    SizeTile Picked()
    { foreach (SizeTile t in tiles.Controls) if (t.Checked) return t; return null; }

    void AddCheck(Mark mark, Label head, Label text, Control button)
    {
        int row = checkCard.RowCount;
        mark.Margin = new Padding(0, 15, 12, 0); head.Margin = new Padding(0, 14, 0, 0);
        checkCard.Controls.Add(mark, 0, row); checkCard.SetRowSpan(mark, 2);
        checkCard.Controls.Add(head, 1, row); checkCard.Controls.Add(text, 1, row + 1);
        if (button != null) checkCard.Controls.Add(button, 1, row + 2);
        checkCard.RowCount = row + 3;
    }

    // Side by side when there is room, stacked when there is not.
    void Arrange()
    {
        bool wide = home.ClientSize.Width >= Font.Height * 38;
        if (wide == (body.GetRow(checkCard) == 0)) return;
        body.SuspendLayout();
        body.ColumnStyles[0].Width = wide ? 58 : 100; body.ColumnStyles[1].Width = wide ? 42 : 0;
        body.SetCellPosition(checkCard, wide ? new TableLayoutPanelCellPosition(1, 0) : new TableLayoutPanelCellPosition(0, 1));
        body.ResumeLayout();
    }

    void ApplyColors()
    {
        bool p = Theme.Plain;
        BackColor = home.BackColor = body.BackColor = footer.BackColor = p ? SystemColors.Window : Theme.Cream;
        openCard.BackColor = checkCard.BackColor = p ? SystemColors.Window : Theme.Card;
        bar.BackColor = p ? SystemColors.Window : Theme.Honey;
        desk.BackColor = p ? SystemColors.Window : Theme.Ink; // around the picture, when the window has another shape
        ForeColor = home.ForeColor = Theme.Text1;
        foreach (Label l in quiet) l.ForeColor = Theme.Text2;
        if (IsHandleCreated) Theme.Caption(Handle);
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.Caption(Handle); }
    protected override void OnSystemColorsChanged(EventArgs e)
    { base.OnSystemColorsChanged(e); ApplyColors(); Invalidate(true); }

    void Say(int kind, string text)
    {
        statusMark.Kind = kind; status.Text = text;
        if (status.IsHandleCreated) status.AccessibilityObject.RaiseLiveRegionChanged();
    }

    void RefreshHome()
    {
        bool homeEdition = Setup.IsHome(), on = Setup.IsOn(); uint sid;
        bool running = Setup.FindSession(out sid);
        editionMark.Kind = homeEdition ? 0 : 1;
        editionHead.Text = homeEdition ? "Windows Home" : "Windows edition";
        editionText.Text = homeEdition ? "Microsoft doesn't officially support second desktops on Home, but they may work."
            : "This edition supports second desktops.";
        switchMark.Kind = on ? 1 : 0;
        switchHead.Text = on ? "Second desktops are on" : "Second desktops are off";
        switchButton.Text = on ? "&Turn off" : "&Turn on";
        switchButton.AccessibleName = on ? "Turn off second desktops" : "Turn on second desktops";
        switchButton.Face = on ? Theme.Card : Theme.Honey;
        openButton.Text = running ? "&Return to second desktop" : "&Open second desktop";
        endHomeButton.Visible = running && !closing.Enabled;
        bool saved = SavedSignIn.Exists;
        signInHead.Text = saved ? "Your PIN signs you in" : "Windows signs you in";
        signInText.Text = saved ? "Your password is saved on this PC, locked with Windows Hello."
            : "DeskComb doesn't see or save your password unless you ask it to.";
        forgetButton.Visible = saved;
    }

    void FlipSwitch()
    {
        bool on = !Setup.IsOn(); uint sid;
        if (!on && Setup.FindSession(out sid)) { Say(2, "End your second desktop first, then turn this off."); return; }
        string problem = Setup.Switch(on);
        RefreshHome();
        if (problem != null) Say(2, problem);
        else if (on) Say(1, "Turned on. You can open your second desktop now.");
        else Say(1, "Second desktops are off again.");
    }

    // Asks for the password once, locks it, and keeps it only if Windows then accepts it.
    void SaveSignIn()
    {
        if (MessageBox.Show(this, "Windows will ask for your password once. DeskComb locks it with Windows Hello and keeps it on this PC, "
            + "so your PIN, face or fingerprint opens the second desktop from then on.\n\n"
            + "DeskComb sees your password for a moment each time it uses it. It never sends it anywhere, and you can remove it at any time.\n\nContinue?",
            "DeskComb", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
        string user, password, problem = SavedSignIn.Ask(Handle, out user, out password);
        if (problem != null) { Say(problem == "" ? 0 : 2, problem == "" ? "Cancelled. Nothing was saved." : problem); return; }
        SavedSignIn.Forget(); RefreshHome();
        IntPtr window = Handle; byte[] locked = null;
        AskHello("Windows is asking for your PIN, face or fingerprint, to lock your password.",
            delegate { locked = SavedSignIn.Lock(window, user, password); },
            delegate
            {
                OpenDesk(false, user, password);
                if (view != null) pending = locked; else SavedSignIn.Forget();
            });
    }

    void OpenWithSaved()
    {
        IntPtr window = Handle; string user = null, password = null;
        AskHello("Windows is asking for your PIN, face or fingerprint.",
            delegate { SavedSignIn.Unlock(window, out user, out password); },
            delegate { OpenDesk(false, user, password); });
    }

    // Windows Hello waits for the user, so it runs on its own thread and the window keeps responding.
    void AskHello(string waiting, Action work, Action done)
    {
        Say(0, waiting);
        openButton.Enabled = signInButton.Visible = pinButton.Visible = false;
        System.Threading.Thread t = new System.Threading.Thread((System.Threading.ThreadStart)delegate
        {
            Exception problem = null;
            try { work(); } catch (Exception ex) { problem = ex; }
            try
            {
                BeginInvoke((Action)delegate
                {
                    openButton.Enabled = true; openButton.Focus();
                    if (problem == null) { done(); return; }
                    COMException hello = problem as COMException;
                    signInButton.Visible = true;
                    if (hello == null) Say(2, problem.Message);
                    else if (SavedSignIn.WasCancelled(hello.ErrorCode)) Say(0, "Cancelled. Nothing was opened.");
                    else if (SavedSignIn.KeyLost(hello.ErrorCode))
                    {
                        SavedSignIn.Forget(); RefreshHome(); pinButton.Visible = SavedSignIn.HelloReady();
                        Say(2, "Windows Hello was reset, so your saved password can't be opened any more. DeskComb removed it.");
                    }
                    else Say(2, "Windows Hello could not do that (code 0x" + hello.ErrorCode.ToString("X8") + "). Use the Windows sign-in instead.");
                });
            }
            catch (InvalidOperationException) { } // the window was closed meanwhile
        });
        t.IsBackground = true; t.Start();
    }

    void OpenDesk(bool ask, string user, string password)
    {
        if (!Setup.IsOn())
        {
            string problem = Setup.Switch(true);
            RefreshHome();
            if (problem != null) { Say(2, problem); return; }
        }
        SizeTile size = Picked();
        uint before;
        connected = cancelled = ending = false; asking = ask; supplied = password != null; pending = null;
        fresh = !Setup.FindSession(out before); // startup apps only open on a new one
        game.Say("Opening..."); ShowBar(false);
        endButton.Text = "Cancel"; signInButton.Visible = pinButton.Visible = false;
        if (ask) cover.Say("Windows is asking you to sign in", "That box is Windows' own. DeskComb doesn't read or save what you type. To go back, press Cancel in that box.");
        else cover.Say("Opening your second desktop", "This can take a moment. Once it opens, wait about 2 minutes before you lock your PC, so Windows can finish setting it up.");
        home.Visible = false; desk.Visible = true; cover.Visible = true;
        AcceptButton = null;
        try
        {
            RdpView v = view = new RdpView(size.W, size.H);
            ((System.ComponentModel.ISupportInitialize)view).BeginInit();
            // Handled after the control's own callback returns, so nothing here can block it.
            view.Rdp.Connected = delegate { BeginInvoke((Action)delegate { if (v == view) OnConnected(); }); };
            view.Rdp.Disconnected = delegate(int r) { BeginInvoke((Action)delegate { if (v == view) OnDisconnected(r); }); };
            desk.Controls.Add(view);
            ((System.ComponentModel.ISupportInitialize)view).EndInit();
            view.BringToFront(); cover.BringToFront(); // last in line fills what the bar leaves
            PlaceView();
            view.Open(ask, user, password);
            Native.RegisterHotKey(Handle, 1, 3, 0x24); // Ctrl+Alt+Home
            endButton.Focus();
        }
        catch (Exception ex)
        { GoHome(2, "Could not start the second desktop: " + (ex.InnerException ?? ex).Message); }
    }

    void PlaceView()
    {
        if (view != null) view.FitIn(new Rectangle(0, bar.Height, desk.ClientSize.Width, desk.ClientSize.Height - bar.Height));
    }

    // Until the desktop is open there is nothing to measure or shrink.
    void ShowBar(bool open)
    {
        rest.Visible = tinyButton.Visible = hideButton.Visible = open;
        bar.ColumnStyles[1].Width = open ? 50 : 0;
    }

    void CancelOpening()
    {
        cancelled = true; endButton.Enabled = false;
        try { view.Cancel(); } catch (Exception) { GoHome(0, "Cancelled. Nothing was opened."); }
    }

    void OnConnected()
    {
        if (view == null) return;
        connected = true; cover.Visible = false; endButton.Text = "End";
        if (WindowState == FormWindowState.Minimized) Native.ShowWindow(Handle, 4); // see KeepDrawing
        if (WindowState == FormWindowState.Normal) homeSize = ClientSize;
        FitTo(new Size(Picked().W, Picked().H + bar.Height));
        if (awake.Checked) Native.StayAwake(true);
        if (skip.Checked && fresh) { skipChecks = 500; skipping.Start(); } // up to 25 s, while Windows signs in
        if (pending != null)
            try { SavedSignIn.Keep(pending); } catch (Exception) { }
        pending = null;
        PlaceView();
        ShowBar(true); usage = new Usage(); UpdateStats(); timer.Start();
        view.Focus();
    }

    void OnDisconnected(int reason)
    {
        if (view == null) return;
        if (connected)
        {
            GoHome(0, "Closing your second desktop...");
            lostCode = reason; WaitForClose();
            return;
        }
        if (cancelled) { GoHome(0, "Cancelled. Nothing was opened."); return; }
        bool signIn = asking || (reason & 0xFF) == 7; // the control's sign-in errors all end in 7, such as 2055
        if (supplied && signIn) { SuppliedFailed(reason); return; }
        if (signIn && !asking && SavedSignIn.Exists) { GoHome(0, ""); OpenWithSaved(); return; }
        GoHome(signIn && (!asking || reason == 1) ? 0 : 2, WhyNotOpened(reason, signIn, asking));
        signInButton.Visible = signIn;
        pinButton.Visible = signIn && SavedSignIn.HelloReady();
    }

    // Never tries a refused password twice, because Windows locks accounts after too many wrong ones.
    void SuppliedFailed(int reason)
    {
        bool wasNew = pending != null, locked = reason == 3335;
        if (wasNew || !locked) SavedSignIn.Forget();
        GoHome(2, locked ? WhyNotOpened(reason, true, true)
            : wasNew ? "Windows didn't accept that password (code " + reason + "), so nothing was saved."
            : "Windows no longer accepts your saved password (code " + reason + "), so DeskComb removed it. If you changed it, save the new one.");
        signInButton.Visible = true; pinButton.Visible = !locked && SavedSignIn.HelloReady();
    }

    static string WhyNotOpened(int reason, bool signIn, bool asked)
    {
        if (reason == 3335)
            return "Windows has locked this account for now, after too many wrong passwords. Wait a while, then try again.";
        if (signIn && !asked)
            return "Windows needs your password, usually because you started it with a PIN. Starting Windows with your password skips this step.";
        if (signIn && reason == 1) return "Sign-in cancelled. Nothing was opened.";
        if (signIn)
            return "Windows did not complete the sign-in (code " + reason + "). " + (Setup.HelloOnly()
                ? "This PC allows only Windows Hello (PIN, face or fingerprint), so Windows may refuse even the right password."
                : "Check the password for this Windows account, then try again.");
        return "Windows did not open the second desktop (code " + reason + ")."
            + (Setup.IsHome() ? " Windows Home is not officially supported, which may be why." : "");
    }

    void GoHome(int kind, string message)
    {
        timer.Stop(); skipping.Stop(); Native.UnregisterHotKey(Handle, 1); Native.StayAwake(false);
        if (pending != null) { pending = null; SavedSignIn.Forget(); } // never used, so don't leave its key behind
        ComeBack(false);
        if (tiny) ToggleTiny();
        bool grew = connected;
        RdpView old = view; view = null; connected = false;
        if (old != null) { desk.Controls.Remove(old); old.Dispose(); }
        endButton.Enabled = true;
        desk.Visible = false; home.Visible = true;
        AcceptButton = openButton;
        if (grew) FitTo(homeSize);
        RefreshHome(); openButton.Focus();
        Say(kind, message);
    }

    // Windows needs a moment to close a desktop. Until then, opening or ending it again would only confuse things.
    void WaitForClose()
    {
        closingChecks = ending ? 60 : 10;
        openButton.Enabled = endHomeButton.Visible = false;
        closing.Start();
    }

    void CheckClosed()
    {
        uint sid;
        bool running = Setup.FindSession(out sid);
        if (running && --closingChecks > 0) return;
        closing.Stop();
        openButton.Enabled = true;
        RefreshHome(); openButton.Focus();
        if (!running) Say(1, "Your second desktop is closed.");
        else if (ending) Say(0, "Windows is still closing your second desktop. An app there may be waiting for you to save.");
        else Say(2, "DeskComb lost the picture (code " + lostCode + "). " + StillRunning);
        ending = false;
    }

    // Resizes around the window's center, without leaving the screen.
    void FitTo(Size client)
    {
        if (WindowState != FormWindowState.Normal) return;
        Rectangle a = Screen.FromControl(this).WorkingArea;
        Size s = SizeFromClientSize(client);
        s = new Size(Math.Min(s.Width, a.Width), Math.Min(s.Height, a.Height));
        int x = Left + (Width - s.Width) / 2, y = Top + (Height - s.Height) / 2;
        Bounds = new Rectangle(Math.Max(a.Left, Math.Min(x, a.Right - s.Width)),
            Math.Max(a.Top, Math.Min(y, a.Bottom - s.Height)), s.Width, s.Height);
    }

    void UpdateStats()
    {
        uint sid;
        if (!connected || !Setup.FindSession(out sid)) return;
        usage.Sample((int)sid);
        game.Show("Game", usage.GameCpu, usage.GameMb);
        rest.Show("Everything else", usage.RestCpu, usage.RestMb);
    }

    // Shrinks instead of minimizing: Windows can stop drawing a minimized remote desktop,
    // which would leave a screen-reading macro looking at a frozen picture.
    // Tiny stays on top of other windows, so the macro is always in sight.
    void ToggleTiny()
    {
        tiny = !tiny;
        tinyButton.Text = tiny ? "Full size" : "Tiny";
        rest.Visible = endButton.Visible = !tiny;
        bar.ColumnStyles[1].Width = tiny ? 0 : 50; game.Brief = tiny;
        if (tiny)
        {
            normalState = WindowState;
            WindowState = FormWindowState.Normal; // a maximized window ignores new bounds
            normalBounds = Bounds;
            Rectangle a = Screen.FromControl(this).WorkingArea;
            Size s = MinimumSize;
            Bounds = new Rectangle(a.Right - s.Width, a.Bottom - s.Height, s.Width, s.Height);
        }
        else { WindowState = FormWindowState.Normal; Bounds = normalBounds; WindowState = normalState; }
        // -1 is on top, -2 is normal. The TopMost property does the same but can take the focus; 0x13 keeps size, place and focus.
        Native.SetWindowPos(Handle, new IntPtr(tiny ? -1 : -2), 0, 0, 0, 0, 0x13);
    }

    // Moves Tiny off the screen, but not off the taskbar. Minimizing could stop Windows from drawing the second desktop.
    void GoAway()
    {
        if (!connected || away) return;
        wasTiny = tiny;
        if (!tiny) ToggleTiny();
        shownAt = Location; away = true;
        StayAway(); Native.PassOver(Handle, true); Native.FocusNext(Handle);
    }

    // Also runs every few seconds, because Windows can move windows back when a screen is added, removed or resized.
    void StayAway()
    {
        Rectangle all = SystemInformation.VirtualScreen;
        if (all.IntersectsWith(Bounds)) Location = new Point(all.Right + 200, all.Bottom + 200);
    }

    void ComeBack(bool focus)
    {
        if (away)
        {
            away = false;
            Rectangle a = Screen.FromPoint(shownAt).WorkingArea;
            Location = new Point(Math.Max(a.Left, Math.Min(shownAt.X, a.Right - Width)), Math.Max(a.Top, Math.Min(shownAt.Y, a.Bottom - Height)));
            Native.PassOver(Handle, false);
            if (!wasTiny) ToggleTiny();
        }
        if (focus) Activate();
    }

    // The maximize button, a double-click on the title bar or Win+Up while Tiny: leave Tiny, then fill the screen.
    void MaximizeFromTiny()
    {
        if (!tiny) return;
        normalState = FormWindowState.Maximized;
        ToggleTiny();
    }

    // Win+D and similar shortcuts minimize without asking first, so come back as Tiny, without taking the focus.
    void KeepDrawing()
    {
        if (!connected || WindowState != FormWindowState.Minimized) return;
        Native.ShowWindow(Handle, 4);
        if (away) StayAway(); else if (!tiny) ToggleTiny();
    }

    public static readonly int ShowMe = Native.RegisterWindowMessage("DeskComb.ShowMe");

    protected override void WndProc(ref Message m)
    {
        const int WM_SIZE = 5, SIZE_MINIMIZED = 1, SIZE_MAXIMIZED = 2, WM_SYSCOMMAND = 0x112, SC_MINIMIZE = 0xF020, SC_MAXIMIZE = 0xF030, WM_HOTKEY = 0x312;
        if (m.Msg == WM_SYSCOMMAND && (m.WParam.ToInt64() & 0xFFF0) == SC_MINIMIZE && connected)
        { if (!tiny) ToggleTiny(); return; }
        if (m.Msg == WM_SYSCOMMAND && (m.WParam.ToInt64() & 0xFFF0) == SC_MAXIMIZE && tiny) { MaximizeFromTiny(); return; }
        if (m.Msg == WM_HOTKEY) { ComeBack(true); (connected ? tinyButton : endButton).Focus(); return; }
        if (m.Msg == ShowMe && ShowMe != 0)
        { if (WindowState == FormWindowState.Minimized) Native.ShowWindow(Handle, 9); ComeBack(true); return; }
        base.WndProc(ref m);
        if (m.Msg == WM_SIZE && m.WParam.ToInt64() == SIZE_MINIMIZED && connected) BeginInvoke((Action)KeepDrawing);
        if (m.Msg == WM_SIZE && m.WParam.ToInt64() == SIZE_MAXIMIZED && tiny) BeginInvoke((Action)MaximizeFromTiny);
    }

    // Closing only the window would leave the second desktop running unseen.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        uint sid;
        if (e.Cancel || !connected || ending || e.CloseReason != CloseReason.UserClosing || !Setup.FindSession(out sid)) return;
        ComeBack(true); // closed from the taskbar while hidden
        DialogResult answer = MessageBox.Show(this, "End the second desktop too?\n\n"
            + "Yes: close everything there. Unsaved work there is lost.\n"
            + "No: leave it running without a picture. It keeps using memory, and a macro that reads the screen may stop.",
            "DeskComb", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button3);
        if (answer == DialogResult.Cancel || (answer == DialogResult.Yes && !LogOff())) e.Cancel = true;
    }

    void EndSession()
    {
        uint sid;
        if (!Setup.FindSession(out sid)) { RefreshHome(); return; }
        if (MessageBox.Show(this, "Close everything on the second desktop? Unsaved work there is lost.",
            "DeskComb", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (!LogOff()) return;
        ending = true;
        if (!connected) { Say(0, "Closing your second desktop..."); WaitForClose(); }
    }

    // Looks the session up again, because it may have closed while a question was on screen.
    bool LogOff()
    {
        uint sid;
        if (!Setup.FindSession(out sid) || Native.WTSLogoffSession(IntPtr.Zero, sid, false)) return true;
        MessageBox.Show(this, "Windows refused: error " + Marshal.GetLastWin32Error(), "DeskComb");
        return false;
    }
}

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 1 && (args[0] == "--enable" || args[0] == "--disable"))
            return Native.WTSEnableChildSessions(args[0] == "--enable") ? 0 : Marshal.GetLastWin32Error();

        Native.SetProcessDPIAware(); // otherwise Windows blurs the picture above 100% scaling
        Application.EnableVisualStyles();
        int w = 1024, h = 768;
        if (args.Length != 0 && (args.Length != 2 || !int.TryParse(args[0], out w) || !int.TryParse(args[1], out h)
            || w < 640 || h < 480 || w > 4096 || h > 2160))
        { MessageBox.Show("Usage: DeskComb.exe 1024 768", "DeskComb"); return 1; }
        bool first;
        using (new System.Threading.Mutex(true, @"Local\DeskComb.Window", out first))
        {
            // Only one second desktop can be open, so a second copy would cut off the first one's picture.
            if (first) Application.Run(new MainForm(w, h, args.Length == 2));
            else { Native.AllowSetForegroundWindow(-1); Native.PostMessage((IntPtr)0xFFFF, MainForm.ShowMe, IntPtr.Zero, IntPtr.Zero); }
        }
        return 0;
    }
}
