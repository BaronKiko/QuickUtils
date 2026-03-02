using Microsoft.VisualBasic.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

namespace UtilRunner
{
    // This code is stolen from GoToWindows, I only really care about grabbing the top level window so I just slapped it all into 1 file. Original repo: https://github.com/christianrondeau/GoToWindow

    public class WindowsList
    {
        public WindowsList(IList<IWindowEntry> windows)
        {
            Windows = windows;
        }

        public IList<IWindowEntry> Windows { get; private set; }
    }

    public class WindowsRuntimeHelper
    {
        private static readonly Version Win8Version = new Version(6, 2, 9200, 0);

        public static bool IsWindows8()
        {
            return Environment.OSVersion.Platform == PlatformID.Win32NT && Environment.OSVersion.Version >= Win8Version;
        }

        public static bool GetHasElevatedPrivileges()
        {
            if (!IsWindows8()) return true;

            var identity = WindowsIdentity.GetCurrent();

            if (identity == null)
                return false;

            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator) || principal.IsInRole(0x200);
        }
    }

    public static class WmiProcessWatcher
    {
        private static IDictionary<uint, string> _map;
        private static ManagementEventWatcher _processStartedWatcher;
        private static ManagementEventWatcher _processStoppedwatcher;

        public static void Start()
        {
            if (!WindowsRuntimeHelper.GetHasElevatedPrivileges())
                return;

            try
            {
                _map = new ConcurrentDictionary<uint, string>();

                _processStartedWatcher = new ManagementEventWatcher("SELECT ProcessID, ProcessName FROM Win32_ProcessStartTrace");
                _processStartedWatcher.EventArrived += ProcessStarted;
                _processStartedWatcher.Start();

                _processStoppedwatcher = new ManagementEventWatcher("SELECT ProcessID FROM Win32_ProcessStopTrace");
                _processStoppedwatcher.EventArrived += ProcessStopped;
                _processStoppedwatcher.Start();
            }
            catch (ManagementException exc)
            {
                //Log.Warn("Could not start listening to WMI events", exc);
                Stop();
            }
        }

        private static void ProcessStarted(object sender, EventArrivedEventArgs e)
        {
            var processName = (string)e.NewEvent["ProcessName"];
            var processId = (UInt32)e.NewEvent["ProcessId"];

            if (String.IsNullOrEmpty(processName))
                return;

            _map[processId] = Path.GetFileNameWithoutExtension(processName);
        }

        private static void ProcessStopped(object sender, EventArrivedEventArgs e)
        {
            var processId = (UInt32)e.NewEvent["ProcessId"];

            _map.Remove(processId);
        }

        public static void Stop()
        {
            if (_processStartedWatcher != null)
            {
                _processStartedWatcher.Stop();
                _processStartedWatcher.Dispose();
                _processStartedWatcher = null;
            }

            if (_processStoppedwatcher != null)
            {
                _processStoppedwatcher.Stop();
                _processStoppedwatcher.Dispose();
                _processStoppedwatcher = null;
            }
        }

        public static string GetProcessName(uint processId, Func<string> getProcessName)
        {
            if (_map == null)
                return getProcessName();

            string processName;
            if (_map.TryGetValue(processId, out processName))
            {
                return processName;
            }

            processName = getProcessName();
            _map[processId] = processName;
            return processName;
        }
    }

    public interface IWindowEntry
    {
        IntPtr HWnd { get; set; }
        uint ProcessId { get; set; }
        string ProcessName { get; set; }
        string Title { get; set; }
        IntPtr IconHandle { get; set; }
        bool IsVisible { get; set; }

        //bool Focus();
        //bool IsForeground();
        bool IsSameWindow(IWindowEntry other);
    }

    public class WindowEntry : IWindowEntry
    {
        private string _processName;

        public IntPtr HWnd { get; set; }
        public uint ProcessId { get; set; }
        public string Title { get; set; }
        public IntPtr IconHandle { get; set; }
        public bool IsVisible { get; set; }

        public string ProcessName
        {
            get { return _processName ?? (_processName = LoadProcessName(ProcessId)); }
            set { _processName = value; }
        }

        //public bool Focus()
        //{
        //    return WindowToForeground.ForceWindowToForeground(HWnd);
        //}

        //public bool IsForeground()
        //{
        //    return WindowToForeground.GetForegroundWindow() == HWnd;
        //}

        public bool IsSameWindow(IWindowEntry other)
        {
            if (other == null)
                return false;

            return ProcessId == other.ProcessId && HWnd == other.HWnd;
        }

        public override string ToString()
        {
            return String.Format("{0} ({1}): \"{2}\"", ProcessName, ProcessId, Title);
        }

        private static string LoadProcessName(uint processId)
        {
            using (var process = Process.GetProcessById((int)processId))
            {
                return process.ProcessName;
            }
        }
    }

    public static class WindowIcon
    {
        // ReSharper disable InconsistentNaming
        public const int ICON_SMALL = 0;
        public const int ICON_BIG = 1;
        public const int ICON_SMALL2 = 2;

        public const int WM_GETICON = 0x7F;
        // ReSharper restore InconsistentNaming

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = false)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        public static IntPtr GetAppIcon(IntPtr hwnd)
        {
            // http://codeutopia.net/blog/2007/12/18/find-an-applications-icon-with-winapi/
            var iconHandle = SendMessage(hwnd, WM_GETICON, ICON_BIG, 0);
            if (iconHandle == IntPtr.Zero)
                iconHandle = SendMessage(hwnd, WM_GETICON, ICON_SMALL, 0);
            if (iconHandle == IntPtr.Zero)
                iconHandle = SendMessage(hwnd, WM_GETICON, ICON_SMALL2, 0);

            return iconHandle;
        }
    }

    public static class WindowEntryFactory
    {
        [DllImport("user32.dll")]
        static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsIconic(IntPtr hWnd);

        public static WindowEntry Create(IntPtr hWnd)
        {
            var windowTitle = GetWindowTitle(hWnd);

            uint processId;
            GetWindowThreadProcessId(hWnd, out processId);

            var iconHandle = WindowIcon.GetAppIcon(hWnd);
            var isVisible = !IsIconic(hWnd);

            return new WindowEntry
            {
                HWnd = hWnd,
                Title = windowTitle,
                ProcessId = processId,
                IconHandle = iconHandle,
                IsVisible = isVisible
            };
        }

        private static string GetWindowTitle(IntPtr hWnd)
        {
            var lLength = GetWindowTextLength(hWnd);
            if (lLength == 0)
                return null;

            var builder = new StringBuilder(lLength);
            GetWindowText(hWnd, builder, lLength + 1);
            return builder.ToString();
        }
    }


    public static class WindowsListFactory
    {
        private const int MaxLastActivePopupIterations = 50;

        delegate bool EnumWindowsProc(IntPtr hWnd, int lParam);

        public enum GetAncestorFlags
        {
            GetParent = 1,
            GetRoot = 2,
            GetRootOwner = 3
        }

        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc enumFunc, int lParam);

        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern IntPtr GetShellWindow();

        [DllImport("user32.dll", ExactSpelling = true)]
        static extern IntPtr GetAncestor(IntPtr hwnd, GetAncestorFlags flags);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        static extern IntPtr GetLastActivePopup(IntPtr hWnd);

        public static WindowsList Load()
        {
            var lShellWindow = GetShellWindow();
            var windows = new List<IWindowEntry>();
            var currentProcessId = Process.GetCurrentProcess().Id;

            EnumWindows((hWnd, lParam) =>
            {
                if (!EligibleForActivation(hWnd, lShellWindow))
                    return true;

                var window = WindowEntryFactory.Create(hWnd);

                if (window == null || window.ProcessId == currentProcessId || window.Title == null)
                    return true;

                window.ProcessName = WmiProcessWatcher.GetProcessName(window.ProcessId, () => window.ProcessName);

                if (IsKnownException(window))
                    return true;

                windows.Add(window);

                return true;
            }, 0);

            return new WindowsList(windows);
        }

        private static bool IsKnownException(IWindowEntry window)
        {
            if (window.ProcessName == "Fiddler" && window.Title == "SSFiddlerMsgWin")
                return true;

            return false;
        }

        private static readonly string[] WindowsClassNamesToSkip =
        {
            "Shell_TrayWnd",
            "DV2ControlHost",
            "MsgrIMEWindowClass",
            "SysShadow",
            "Button"
        };

        private static bool EligibleForActivation(IntPtr hWnd, IntPtr lShellWindow)
        {
            // http://stackoverflow.com/questions/210504/enumerate-windows-like-alt-tab-does

            if (hWnd == lShellWindow)
                return false;

            var root = GetAncestor(hWnd, GetAncestorFlags.GetRootOwner);

            if (GetLastVisibleActivePopUpOfWindow(root) != hWnd)
                return false;

            var classNameStringBuilder = new StringBuilder(256);
            var length = GetClassName(hWnd, classNameStringBuilder, classNameStringBuilder.Capacity);
            if (length == 0)
                return false;

            var className = classNameStringBuilder.ToString();

            if (Array.IndexOf(WindowsClassNamesToSkip, className) > -1)
                return false;

            if (className.StartsWith("WMP9MediaBarFlyout")) //WMP's "now playing" taskbar-toolbar
                return false;

            return true;
        }

        private static IntPtr GetLastVisibleActivePopUpOfWindow(IntPtr window)
        {
            var level = MaxLastActivePopupIterations;
            var currentWindow = window;
            while (level-- > 0)
            {
                var lastPopUp = GetLastActivePopup(currentWindow);

                if (IsWindowVisible(lastPopUp))
                    return lastPopUp;

                if (lastPopUp == currentWindow)
                    return IntPtr.Zero;

                currentWindow = lastPopUp;
            }

            return IntPtr.Zero;
        }
    }
}
