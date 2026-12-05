// The drop catcher: lets pictures be dragged onto the Brick Studio window while the program runs as administrator.
//
// Why it exists: with "Full sensor access" on, Brick Studio runs as administrator, and Windows never delivers a
// drag from a normal program (a browser, Explorer) to an administrator's window - there is no setting for it.
// The catcher is the same program started again with the desktop's own, normal rights. It owns one invisible
// window. While something is being dragged from another program and the pointer is over the Brick Studio window,
// that invisible window lies exactly on top of it and takes the drop instead. What is dropped is checked to be a
// picture, GIF or video by its first bytes, saved into the library folder, and its path is left in a small inbox
// file that the main window reads. Nothing that is dropped is ever executed. The catcher ends with the window.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

static class DropZone
{
    static string Inbox { get { return Path.Combine(Paths.ConfigDir, "drop-inbox.txt"); } }

    // ---- main window side -------------------------------------------------------------------------------
    // what the catcher has left since the last call: file paths (the caller still checks each file itself),
    // or a line starting with "!" - a sentence saying why a drop could not be used
    public static List<string> Take()
    {
        List<string> list = new List<string>();
        try
        {
            if (!File.Exists(Inbox)) return list;
            string[] lines = File.ReadAllLines(Inbox, Encoding.UTF8);
            File.Delete(Inbox);
            foreach (string l in lines) if (l.Trim().Length > 0) list.Add(l.Trim());
        }
        catch { }
        return list;
    }

    // Starts the catcher for the window with this handle. Returns an error sentence or null.
    public static string Open(IntPtr window)
    {
        string args = "--drop-zone " + Process.GetCurrentProcess().Id + " " + window.ToInt64();
        try
        {
            if (!Startup.IsAdmin()) { Process.Start(Paths.Exe, args); return null; }
            return StartAsDesktopUser("\"" + Paths.Exe + "\" " + args) ? null : "Windows did not allow starting the helper for dropped pictures.";
        }
        catch (Exception e) { return "Could not start the helper for dropped pictures: " + e.Message; }
    }

    // ---- starting a program with the desktop's (not the administrator's) rights ---------------------------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO { public int cb; public string lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attrs, int impersonation, int type, out IntPtr dup);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessWithTokenW(IntPtr token, int logonFlags, string app, StringBuilder cmd, int flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    // the documented way: borrow the token of the shell (the desktop itself always runs with the user's normal rights)
    static bool StartAsDesktopUser(string commandLine)
    {
        IntPtr proc = IntPtr.Zero, tok = IntPtr.Zero, dup = IntPtr.Zero;
        try
        {
            uint pid; GetWindowThreadProcessId(GetShellWindow(), out pid);
            if (pid == 0) return false;
            proc = OpenProcess(0x0400 /* QUERY_INFORMATION */, false, pid);
            if (proc == IntPtr.Zero || !OpenProcessToken(proc, 0x0002 /* DUPLICATE */, out tok)) return false;
            if (!DuplicateTokenEx(tok, 0x018B /* QUERY | DUPLICATE | ASSIGN_PRIMARY | ADJUST_DEFAULT | ADJUST_SESSIONID */, IntPtr.Zero, 2, 1, out dup)) return false;
            STARTUPINFO si = new STARTUPINFO(); si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            PROCESS_INFORMATION pi;
            if (!CreateProcessWithTokenW(dup, 0, null, new StringBuilder(commandLine), 0, IntPtr.Zero, Paths.Dir, ref si, out pi)) return false;
            CloseHandle(pi.hProcess); CloseHandle(pi.hThread);
            return true;
        }
        finally { if (dup != IntPtr.Zero) CloseHandle(dup); if (tok != IntPtr.Zero) CloseHandle(tok); if (proc != IntPtr.Zero) CloseHandle(proc); }
    }

    // ---- the catcher process:  BrickStudio.exe --drop-zone <parent pid> <window handle> ---------------------
    public static int Run(string[] args)
    {
        int parent = 0; long window = 0;
        if (args.Length > 1) int.TryParse(args[1], out parent);
        if (args.Length > 2) long.TryParse(args[2], out window);
        if (parent <= 0 || window == 0) return 0;
        bool first; Mutex one = new Mutex(true, "BrickStudio.DropCatcher." + window, out first);
        if (!first) return 0;                                   // this window already has one
        Application app = new Application();
        app.Run(new DropCatcher(parent, new IntPtr(window)));
        GC.KeepAlive(one);
        return 0;
    }

    public static void Deliver(string line) { File.AppendAllText(Inbox, line.Replace('\r', ' ').Replace('\n', ' ') + "\r\n", Encoding.UTF8); }
}

class DropCatcher : Window
{
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, int flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, int flags);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);

    const int Parked = -32000;
    readonly IntPtr target; readonly int parentPid;
    readonly Border hint; readonly TextBlock hintText;
    IntPtr me;
    bool wasDown, fromOutside, covering, working;
    DateTime releasedAt = DateTime.MinValue, checkedAt = DateTime.MinValue;

    public DropCatcher(int parentPid, IntPtr target)
    {
        this.parentPid = parentPid; this.target = target;
        StudioWindow.LoadFonts(); FontFamily = StudioWindow.Ui;
        Title = "Brick Studio drop helper"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize; Topmost = true; ShowInTaskbar = false; ShowActivated = false; AllowDrop = true;
        WindowStartupLocation = WindowStartupLocation.Manual; Left = Parked; Top = Parked; Width = 64; Height = 64;

        // a window the eye cannot see but the pointer can hit: one step above fully transparent
        Grid g = new Grid(); g.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        hint = new Border(); hint.BorderBrush = StudioWindow.Matcha; hint.BorderThickness = new Thickness(2); hint.Background = new SolidColorBrush(Color.FromArgb(150, 0x15, 0x17, 0x15)); hint.Visibility = Visibility.Collapsed;
        Border pill = new Border(); pill.Background = StudioWindow.Bg1; pill.BorderBrush = StudioWindow.Matcha; pill.BorderThickness = new Thickness(1); pill.CornerRadius = new CornerRadius(8); pill.Padding = new Thickness(18, 10, 18, 10);
        pill.HorizontalAlignment = HorizontalAlignment.Center; pill.VerticalAlignment = VerticalAlignment.Center;
        hintText = StudioWindow.T("Drop the picture here to use it", 14, StudioWindow.Ink); pill.Child = hintText;
        hint.Child = pill; g.Children.Add(hint); Content = g;

        SourceInitialized += delegate
        {
            me = new WindowInteropHelper(this).Handle;
            SetWindowLong(me, -20, GetWindowLong(me, -20) | 0x08000000 /* NOACTIVATE */ | 0x00000080 /* TOOLWINDOW */);
        };
        DragEnter += delegate(object s, DragEventArgs e) { e.Effects = DragDropEffects.Copy; e.Handled = true; Say("Drop the picture here to use it"); };
        DragOver += delegate(object s, DragEventArgs e) { e.Effects = DragDropEffects.Copy; e.Handled = true; };
        DragLeave += delegate { hint.Visibility = Visibility.Collapsed; };
        Drop += delegate(object s, DragEventArgs e)
        {
            e.Handled = true; working = true;
            try
            {
                Say("Getting the picture..."); StudioWindow.Pump(30);
                DropZone.Deliver(StudioWindow.SaveDropped(e.Data));
            }
            catch (Exception ex) { try { DropZone.Deliver("!" + (ex.Message.Length > 200 ? ex.Message.Substring(0, 200) : ex.Message)); } catch { } }
            working = false; Park();
        };

        DispatcherTimer t = new DispatcherTimer(DispatcherPriority.Input); t.Interval = TimeSpan.FromMilliseconds(30);
        t.Tick += delegate { try { Watch(); } catch { } };
        t.Start();
    }

    void Say(string text) { hintText.Text = text; hint.Visibility = Visibility.Visible; }

    void Park()
    {
        hint.Visibility = Visibility.Collapsed; covering = false;
        if (me != IntPtr.Zero) SetWindowPos(me, IntPtr.Zero, Parked, Parked, 64, 64, 0x0010 /* NOACTIVATE */ | 0x0004 /* NOZORDER */);
    }

    IntPtr TopAt(POINT p) { IntPtr h = WindowFromPoint(p); return h == IntPtr.Zero ? h : GetAncestor(h, 2 /* GA_ROOT */); }

    // Covers the Brick Studio window only while a drag that began in another program is over it.
    void Watch()
    {
        DateTime now = DateTime.UtcNow;
        if ((now - checkedAt).TotalSeconds > 1)
        {
            checkedAt = now;
            bool alive = IsWindow(target);
            if (alive) try { Process.GetProcessById(parentPid); } catch { alive = false; }
            if (!alive) { Close(); return; }
        }
        if (me == IntPtr.Zero) return;
        bool down = (GetAsyncKeyState(GetSystemMetrics(23 /* SM_SWAPBUTTON */) != 0 ? 2 : 1) & 0x8000) != 0;
        POINT p; GetCursorPos(out p);
        if (down && !wasDown) { IntPtr top = TopAt(p); fromOutside = top != target && top != me; }     // a press inside Brick Studio is its own business
        if (!down && wasDown) releasedAt = now;
        wasDown = down;
        if (down && fromOutside && !covering && IsWindowVisible(target) && !IsIconic(target) && TopAt(p) == target)
        {
            RECT r; if (!GetWindowRect(target, out r) || r.R - r.L < 100 || r.B - r.T < 100) return;
            SetWindowPos(me, new IntPtr(-1) /* TOPMOST */, r.L, r.T, r.R - r.L, r.B - r.T, 0x0010 /* NOACTIVATE */ | 0x0040 /* SHOWWINDOW */);
            covering = true;
        }
        // the drop itself arrives just after the button is let go: stay a moment, then get out of the way
        if (!down && covering && !working && (now - releasedAt).TotalMilliseconds > 400) Park();
    }
}
