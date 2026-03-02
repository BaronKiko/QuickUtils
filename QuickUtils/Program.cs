using Microsoft.WindowsAPICodePack.Taskbar;
using System.Diagnostics;
using System.Runtime.InteropServices;
using UtilRunner;

public class Program
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    internal static extern IntPtr SetForegroundWindow(IntPtr hWnd);

    private const int SW_NORMAL = 1;
    private const int SW_MAXIMIZE = 3;
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    // Task list, add new features here if desired
    public static List<(string Cmd, string Name, Action method)> TaskList = new()
    {
        ("focus_monitor_max", "Maximize on Current Monitor", () => FocusOnMonitor(true)),
        ("focus_monitor_reg", "Focus on Current Monitor", () => FocusOnMonitor(false)),
        ("bluetooth_settings", "Open Bluetooth Settings", OpenBluetoothSettings),
        ("display_settings", "Open Display Settings", OpenDisplaySettings),
    };


    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length == 0)
        {
            DummyApp.Start();
            return;
        }

        var cmd = args[0];
        foreach (var task in TaskList)
        {
            if (task.Cmd == cmd)
            {
                task.method();
                return;
            }
        }

        MessageBox.Show($"Couldn't find task: {cmd}");
    }

    private static bool FocusOnMonitor(bool maximize, string title = "", bool quiet = false)
    {
        var focusedWindow = IntPtr.Zero;
        var windowsList = WindowsListFactory.Load();
        var windows = windowsList?.Windows ?? [];

        // No open windows
        if (windows.Count == 0)
        {
            if (!quiet)
                MessageBox.Show("No open windows");
            return false;
        }

        // Get most recently focused window
        if (title == "")
            focusedWindow = windows[0].HWnd;
        else
        {
            // Search for window with given title
            foreach (var win in windows)
                if (win.Title == title)
                    focusedWindow = win.HWnd;
        }

        if (focusedWindow ==  IntPtr.Zero)
        {
            if (!quiet)
                MessageBox.Show($"Failed to find window: {title}");
            return false;
        }

        // Select screen with mouse on it
        var allScreens = Screen.AllScreens;
        var mousePos = Cursor.Position;
        var targetScreen = allScreens[0];

        foreach (var screen in allScreens)
        {
            if (screen.Bounds.Contains(mousePos))
            {
                targetScreen = screen;
                break;
            }
        }

        // Calc window size making sure it doesn't exceed the bounds of the monitor, if not it remains the same
        GetWindowRect(focusedWindow, out RECT focusedWindowRect);
        var targetWidth = Math.Min(targetScreen.WorkingArea.Width, Math.Abs(focusedWindowRect.Right - focusedWindowRect.Left));
        var targetHeight = Math.Min(targetScreen.WorkingArea.Height, Math.Abs(focusedWindowRect.Bottom - focusedWindowRect.Top));

        // If we want to maximise we need to first restore it to regular size, this is because some applications don't see movement as restoring it so they ignore the subsequent maximize call
        if (maximize)
            ShowWindow(focusedWindow, SW_NORMAL);

        // Calculate top left so the final window placement is in the centre of the monitor
        var centreLeft = (targetScreen.WorkingArea.Width - targetWidth) / 2 + targetScreen.WorkingArea.Left;
        var centreTop = (targetScreen.WorkingArea.Height - targetHeight) / 2 + targetScreen.WorkingArea.Top;
        MoveWindow(focusedWindow, centreLeft, centreTop, targetWidth, targetHeight, true);

        if (maximize)
            ShowWindow(focusedWindow, SW_MAXIMIZE);

        // Ensure it's left focused
        SetForegroundWindow(focusedWindow);

        return true;
    }

    private static void OpenBluetoothSettings()
    {
        var proc = Process.Start("control", "bthprops.cpl");
        Thread.Sleep(1000); // Settings takes a while to open, so give it a second
        if (!FocusOnMonitor(false, "Settings", true))
        {
            // First try failed, maybe windows is being really slow so give it another go
            Thread.Sleep(1000);
            FocusOnMonitor(false, "Settings");
        }
    }

    private static void OpenDisplaySettings()
    {
        Process.Start("Rundll32.exe", "shell32.dll,Control_RunDLL desk.cpl");
        Thread.Sleep(1000); // Settings takes a while to open, so give it a second
        if (!FocusOnMonitor(false, "Settings", true))
        {
            // First try failed, maybe windows is being really slow so give it another go
            Thread.Sleep(1000);
            FocusOnMonitor(false, "Settings");
        }
    }
}

public class DummyApp : System.Windows.Application
{
    // We need a window to configure the jump list because windows logic
    public static void Start()
    {
        var app = new DummyApp();
        var root = new System.Windows.Window();

        root.Title = "Dummy App";
        root.Show();
        app.MainWindow = root;
        SetupJumpList();
    }

    private static void SetupJumpList()
    {
        // get where the app is running from
        string cmdPath = Application.ExecutablePath;

        // create a jump list
        JumpList jumpList = JumpList.CreateJumpList();

        foreach (var task in Program.TaskList)
        {
            jumpList.AddUserTasks(
                new JumpListLink(cmdPath, task.Name) { Arguments = task.Cmd }
            );
        }
        jumpList.Refresh();
    }
}