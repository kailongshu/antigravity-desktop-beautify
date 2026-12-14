using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AntigravityDesktopBeautify
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width { get { return Right - Left; } }
        public int Height { get { return Bottom - Top; } }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PSIZE
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DWM_THUMBNAIL_PROPERTIES
    {
        public uint dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fSourceClientAreaOnly;
    }

    public static class NativeWin32
    {
        public const uint DWM_TNP_RECTDESTINATION = 0x00000001;
        public const uint DWM_TNP_RECTSOURCE = 0x00000002;
        public const uint DWM_TNP_OPACITY = 0x00000004;
        public const uint DWM_TNP_VISIBLE = 0x00000008;
        public const uint DWM_TNP_SOURCECLIENTAREAONLY = 0x00000010;

        public const int VK_LBUTTON = 0x01;
        public const int VK_ESCAPE = 0x1B;
        public const int GWL_STYLE = -16;
        public const int GWL_EXSTYLE = -20;
        public const int GWLP_HWNDPARENT = -8;
        public const uint GW_OWNER = 4;

        public const uint WS_EX_TRANSPARENT = 0x00000020;
        public const uint WS_EX_TOOLWINDOW = 0x00000080;
        public const uint WS_EX_LAYERED = 0x00080000;
        public const uint WS_EX_NOACTIVATE = 0x08000000;

        public const uint LWA_ALPHA = 0x00000002;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public const uint SWP_HIDEWINDOW = 0x0080;

        public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWCP_DONOTROUND = 1;
        public const int DWMWCP_ROUND = 2;

        public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);
        public static readonly IntPtr HWND_TOP = new IntPtr(0);

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("dwmapi.dll")]
        public static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);

        [DllImport("dwmapi.dll")]
        public static extern int DwmUnregisterThumbnail(IntPtr thumb);

        [DllImport("dwmapi.dll")]
        public static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out PSIZE size);

        [DllImport("dwmapi.dll")]
        public static extern int DwmUpdateThumbnailProperties(IntPtr hThumbnail, ref DWM_THUMBNAIL_PROPERTIES props);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        private static extern IntPtr GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
        private static extern IntPtr SetWindowLong32(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        public static void EnablePerMonitorDpiAwareness()
        {
            try
            {
                if (!SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
                {
                    SetProcessDPIAware();
                }
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }
        }

        public static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex)
        {
            return IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);
        }

        public static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong)
        {
            return IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : SetWindowLong32(hWnd, nIndex, dwNewLong);
        }

        public static void SetOwnerWindow(IntPtr childHwnd, IntPtr ownerHwnd)
        {
            if (childHwnd == IntPtr.Zero) return;
            try
            {
                SetWindowLongPtr(childHwnd, GWLP_HWNDPARENT, ownerHwnd);
            }
            catch { }
        }

        public static void SetCornerRounding(IntPtr hwnd, bool rounded)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int pref = rounded ? DWMWCP_ROUND : DWMWCP_DONOTROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, Marshal.SizeOf(typeof(int)));
            }
            catch { }
        }

        public static void EnableRoundedCorners(IntPtr hwnd)
        {
            SetCornerRounding(hwnd, true);
        }

        public static void ApplyClickThroughLayeredStyle(IntPtr hwnd, byte alpha)
        {
            if (hwnd == IntPtr.Zero) return;
            long style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            style |= (long)(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style));
            SetLayeredWindowAttributes(hwnd, 0, alpha, LWA_ALPHA);
        }

        public static void SetWindowAlpha(IntPtr hwnd, double opacity)
        {
            if (hwnd == IntPtr.Zero) return;
            double clamped = Math.Max(0.0, Math.Min(1.0, opacity));
            byte alpha = (byte)Math.Round(clamped * 255.0);
            SetLayeredWindowAttributes(hwnd, 0, alpha, LWA_ALPHA);
        }

        public static bool TryGetVisibleBounds(IntPtr hwnd, out RECT rect)
        {
            rect = new RECT();
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;

            bool got = false;
            int hr = DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf(typeof(RECT)));
            if (hr == 0 && rect.Width > 0 && rect.Height > 0)
            {
                got = true;
            }
            else if (GetWindowRect(hwnd, out rect) && rect.Width > 0 && rect.Height > 0)
            {
                got = true;
            }
            if (!got) return false;

            // Electron/Chromium 窗口在最大化时会有约 7~8px 的隐形溢出边框，需精准裁齐到所在显示器的 WorkingArea，防止最大化脱节或偏移！
            if (IsZoomed(hwnd))
            {
                try
                {
                    System.Drawing.Rectangle wa = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
                    if (wa.Width > 0 && wa.Height > 0)
                    {
                        rect.Left = Math.Max(rect.Left, wa.Left);
                        rect.Top = Math.Max(rect.Top, wa.Top);
                        rect.Right = Math.Min(rect.Right, wa.Right);
                        rect.Bottom = Math.Min(rect.Bottom, wa.Bottom);
                        if (rect.Width < wa.Width - 40 || rect.Height < wa.Height - 40)
                        {
                            rect.Left = wa.Left;
                            rect.Top = wa.Top;
                            rect.Right = wa.Right;
                            rect.Bottom = wa.Bottom;
                        }
                    }
                }
                catch { }
            }

            return rect.Width > 0 && rect.Height > 0;
        }

        /// <summary>
        /// 探测当前运行的 Antigravity 桌面端主窗口句柄（绝不触碰或修改进程本身）。
        /// </summary>
        public static IntPtr FindTargetWindow(string targetProcessCsv)
        {
            int selfPid = Process.GetCurrentProcess().Id;
            string[] rawNames = (targetProcessCsv ?? "Antigravity").Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            HashSet<string> allowedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rawNames.Length; i++)
            {
                allowedNames.Add(rawNames[i].Trim().Replace(".exe", ""));
            }
            if (allowedNames.Count == 0)
            {
                allowedNames.Add("Antigravity");
            }

            IntPtr fg = GetForegroundWindow();
            IntPtr bestMatch = IntPtr.Zero;
            long bestArea = 0;
            Dictionary<uint, string> pidNameCache = new Dictionary<uint, string>();

            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hWnd)) return true;

                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid == 0 || (int)pid == selfPid) return true;

                string procName;
                if (!pidNameCache.TryGetValue(pid, out procName))
                {
                    try
                    {
                        using (Process p = Process.GetProcessById((int)pid))
                        {
                            procName = p.ProcessName;
                        }
                    }
                    catch
                    {
                        procName = "";
                    }
                    pidNameCache[pid] = procName;
                }

                bool nameMatch = !string.IsNullOrEmpty(procName) && allowedNames.Contains(procName);
                if (!nameMatch)
                {
                    return true;
                }

                // 排除模态弹窗、文件/文件夹选择对话框 (#32770)、工具浮窗等非主窗口
                if (GetWindow(hWnd, GW_OWNER) != IntPtr.Zero)
                {
                    return true;
                }
                long exStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
                if ((exStyle & (long)WS_EX_TOOLWINDOW) != 0)
                {
                    return true;
                }

                StringBuilder clsSb = new StringBuilder(64);
                GetClassName(hWnd, clsSb, clsSb.Capacity);
                string cls = clsSb.ToString();
                if (cls == "#32770" || cls == "CabinetWClass" || cls == "ExploreWClass" || cls == "OperationStatusWindow")
                {
                    return true;
                }
                // Electron/Chromium 主窗口类名为 Chrome_WidgetWin_1（排除内部辅助窗口如 Chrome_WidgetWin_0）
                if (cls.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal) && cls != "Chrome_WidgetWin_1")
                {
                    return true;
                }

                RECT r;
                if (!TryGetVisibleBounds(hWnd, out r)) return true;
                if (r.Width < 480 || r.Height < 320) return true;

                // 如果目标窗口恰好是前台窗口，最高优先级选中
                if (hWnd == fg)
                {
                    bestMatch = hWnd;
                    bestArea = long.MaxValue;
                    return false;
                }

                long area = (long)r.Width * (long)r.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    bestMatch = hWnd;
                }
                return true;
            }, IntPtr.Zero);

            return bestMatch;
        }

        /// <summary>
        /// 定位承载 Wallpaper Engine 实时 4K 60fps DirectX/OpenGL 渲染的顶层桌面宿主窗口
        /// （兼容 Windows 10/11 WorkerW 与 Windows 11 24H2+ Progman 两种层级）。
        /// </summary>
        public static IntPtr FindWallpaperEngineHostWindow()
        {
            HashSet<uint> wePids = new HashSet<uint>();
            try
            {
                Process[] p32 = Process.GetProcessesByName("wallpaper32");
                for (int i = 0; i < p32.Length; i++) wePids.Add((uint)p32[i].Id);
                Process[] p64 = Process.GetProcessesByName("wallpaper64");
                for (int i = 0; i < p64.Length; i++) wePids.Add((uint)p64[i].Id);
            }
            catch { }

            IntPtr foundHost = IntPtr.Zero;

            // 1. 最精确：寻找包含 wallpaper32/wallpaper64 渲染子窗口的顶层宿主（WorkerW 或 Progman）
            if (wePids.Count > 0)
            {
                EnumWindows(delegate(IntPtr topHwnd, IntPtr lParam)
                {
                    if (!IsWindowVisible(topHwnd)) return true;

                    // 检查顶层窗口本身是否就是小红车大尺寸渲染窗口
                    uint topPid;
                    GetWindowThreadProcessId(topHwnd, out topPid);
                    if (wePids.Contains(topPid))
                    {
                        RECT tr;
                        if (GetWindowRect(topHwnd, out tr) && tr.Width >= 800 && tr.Height >= 500)
                        {
                            foundHost = topHwnd;
                            return false;
                        }
                    }

                    // 检查顶层 WorkerW / Progman 是否承载了小红车渲染子窗口
                    StringBuilder cls = new StringBuilder(64);
                    GetClassName(topHwnd, cls, cls.Capacity);
                    string clsName = cls.ToString();
                    if (clsName == "WorkerW" || clsName == "Progman")
                    {
                        bool hasWeChild = false;
                        EnumChildWindows(topHwnd, delegate(IntPtr child, IntPtr lp2)
                        {
                            uint cpid;
                            GetWindowThreadProcessId(child, out cpid);
                            if (wePids.Contains(cpid) && IsWindowVisible(child))
                            {
                                hasWeChild = true;
                                return false;
                            }
                            return true;
                        }, IntPtr.Zero);

                        if (hasWeChild)
                        {
                            foundHost = topHwnd;
                            return false;
                        }
                    }
                    return true;
                }, IntPtr.Zero);
            }

            if (foundHost != IntPtr.Zero) return foundHost;

            // 2. 兜底：定位位于 SHELLDLL_DefView 后方的经典 WorkerW 桌面壁纸层
            IntPtr fallbackWorker = IntPtr.Zero;
            EnumWindows(delegate(IntPtr topHwnd, IntPtr lParam)
            {
                IntPtr defView = FindWindowEx(topHwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView != IntPtr.Zero)
                {
                    IntPtr nextWorker = FindWindowEx(IntPtr.Zero, topHwnd, "WorkerW", null);
                    if (nextWorker != IntPtr.Zero)
                    {
                        fallbackWorker = nextWorker;
                        return false;
                    }
                    fallbackWorker = topHwnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (fallbackWorker != IntPtr.Zero) return fallbackWorker;
            return FindWindow("Progman", null);
        }
    }
}
