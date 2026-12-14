using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AntigravityDesktopBeautify
{
    public static class Program
    {
        private static Mutex _singleInstanceMutex;

        [STAThread]
        public static void Main(string[] args)
        {
            NativeWin32.EnablePerMonitorDpiAwareness();

            bool expandOnStart = false;
            bool silentStart = false;
            bool followLifecycle = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Equals("--expand", StringComparison.OrdinalIgnoreCase) ||
                    args[i].Equals("--studio", StringComparison.OrdinalIgnoreCase))
                {
                    expandOnStart = true;
                }
                else if (args[i].Equals("--silent", StringComparison.OrdinalIgnoreCase))
                {
                    silentStart = true;
                }
                else if (args[i].Equals("--follow-lifecycle", StringComparison.OrdinalIgnoreCase))
                {
                    followLifecycle = true;
                    silentStart = true;
                }
            }

            bool createdNew;
            _singleInstanceMutex = new Mutex(true, "AntigravityDesktopBeautify_SingleInstance_v2", out createdNew);
            if (!createdNew)
            {
                if (!silentStart && !followLifecycle)
                {
                    MessageBox.Show(
                        "Antigravity Obsidian Prism 桌面美化已在运行！请点击 Antigravity 右侧边缘的 512K 迷你试管胶囊或右下角托盘 ✦ 图标。",
                        "Antigravity Desktop Beautify",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information
                    );
                }
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (BeautifyAppContext ctx = new BeautifyAppContext(expandOnStart, silentStart, followLifecycle))
            {
                Application.Run(ctx);
            }
        }
    }

    public class BeautifyAppContext : ApplicationContext
    {
        private readonly DesktopBeautifyConfig _config;
        private readonly LocalMediaServer _mediaServer;
        private readonly WallpaperEngineService _wpService;
        private readonly PrismTelemetryService _telemetry;
        private readonly LiveDwmWallpaperForm _liveDwmForm;
        private readonly OverlayForm _overlayForm;
        private readonly PrismDockForm _prismDock;
        private readonly NotifyIcon _trayIcon;
        private readonly System.Windows.Forms.Timer _trackTimer;
        private readonly System.Windows.Forms.Timer _telemetryTimer;

        private readonly bool _followLifecycle;
        private IntPtr _trackedHwnd = IntPtr.Zero;
        private uint _bootPlayedForPid;
        private RECT _lastRect;
        private bool _lastWasVisible;
        private bool _lastZoomed;
        private int _settleSyncCountdown;
        private bool _everAttachedTarget;
        private int _missingTargetTicks;

        public BeautifyAppContext(bool expandOnStart, bool silentStart, bool followLifecycle)
        {
            _followLifecycle = followLifecycle;
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string uiDir = Path.Combine(baseDir, "ui");

            _config = DesktopBeautifyConfig.Load();
            _mediaServer = new LocalMediaServer(uiDir);
            _mediaServer.Start();

            _wpService = new WallpaperEngineService();
            _wpService.InitializeAndStart(_config);
            _mediaServer.RegisterThumbnails(_wpService.SubscribedWallpapers);

            _telemetry = new PrismTelemetryService();

            _liveDwmForm = new LiveDwmWallpaperForm();
            _liveDwmForm.Show();
            _liveDwmForm.HideLive();

            _overlayForm = new OverlayForm(_mediaServer);
            _overlayForm.Show();
            _overlayForm.HideOverlay();

            _prismDock = new PrismDockForm(_mediaServer, _wpService, _telemetry, _config);
            _prismDock.Show();
            _prismDock.HideDock();

            // 事件绑定
            _wpService.WallpaperChanged += OnWallpaperChanged;

            _prismDock.OpacityChangedLive += delegate(DesktopBeautifyConfig cfg)
            {
                _overlayForm.UpdateOpacityOnly(cfg);
                if (ShouldUseLiveDwm())
                {
                    _liveDwmForm.SetConfig(true, cfg.BackgroundOpacityPercent, cfg.LiveDwmMapMode);
                }
            };

            _prismDock.SettingsChanged += delegate(DesktopBeautifyConfig cfg)
            {
                _wpService.InitializeAndStart(cfg);
                _mediaServer.RegisterThumbnails(_wpService.SubscribedWallpapers);
                SyncBackgroundEngineMode(false);
                if (_trackedHwnd != IntPtr.Zero && _lastRect.Width > 0)
                {
                    SyncAllWindowsToTarget(_lastRect, _trackedHwnd);
                }
            };

            _prismDock.PreviewBootRequested += delegate
            {
                _overlayForm.TriggerBootPreview(_config, _wpService.CurrentWallpaper);
                if (_trackedHwnd != IntPtr.Zero && _lastRect.Width > 0)
                {
                    _overlayForm.SyncToTargetRect(_lastRect, _trackedHwnd, _prismDock.IsHandleCreated ? _prismDock.Handle : IntPtr.Zero);
                }
            };

            _prismDock.SelectWallpaperRequested += delegate(string projectDir)
            {
                _wpService.SelectSubscribedWallpaper(projectDir, _config);
            };

            _prismDock.FollowDesktopRequested += delegate
            {
                _wpService.ResumeFollowDesktop(_config);
            };

            _prismDock.RescanWallpapersRequested += delegate
            {
                _wpService.ScanSubscribedWallpapers(_config.IncludeDefaultWallpapers, _config.OnlyCurrentSteamAccount);
                _mediaServer.RegisterThumbnails(_wpService.SubscribedWallpapers);
                _prismDock.PushSnapshot(null);
            };

            _prismDock.StartupQueryRequested += IsStartupEnabled;
            _prismDock.StartupToggleRequested += SetStartupEnabled;
            _prismDock.CreateShortcutRequested += CreateDesktopLauncherShortcut;

            _trayIcon = BuildTrayIcon();

            // 窗口追踪主循环：Antigravity 未打开时自动降频 500ms 休眠，打开后瞬间恢复 33ms 平滑追踪
            _trackTimer = new System.Windows.Forms.Timer();
            _trackTimer.Interval = 33;
            _trackTimer.Tick += OnTrackTick;
            _trackTimer.Start();

            // 后台线程异步刷新 512K 上下文液态试管与本地轨迹缓存统计（绝不卡顿 UI 或重绘壁纸库）
            _telemetryTimer = new System.Windows.Forms.Timer();
            _telemetryTimer.Interval = 15000;
            _telemetryTimer.Tick += delegate { _prismDock.PushTelemetryOnlyAsync(); };
            _telemetryTimer.Start();

            if (!silentStart)
            {
                int wpCount = _wpService.SubscribedWallpapers.Count;
                _trayIcon.ShowBalloonTip(
                    3000,
                    "Antigravity Obsidian Prism 已就绪 ✦",
                    string.Format("已内置双剑少女开屏动画，并精准读取当前账号 {0} 张小红车订阅壁纸！", wpCount),
                    ToolTipIcon.Info
                );
            }

            if (expandOnStart)
            {
                _prismDock.SetExpanded(true, "prism");
            }
        }

        private bool ShouldUseLiveDwm()
        {
            if (!_config.BackgroundEnabled || !_config.WallpaperEngineSync || !_config.UseLiveDwmScene)
            {
                return false;
            }
            if (!_wpService.IsWallpaperEngineRunning())
            {
                return false;
            }
            ActiveWallpaperState wp = _wpService.CurrentWallpaper;
            // 仅在用户主动选择「跟随桌面当前壁纸」时使用 DWM 透视镜像；
            // 在内置画廊选定壁纸时始终 100% 独立渲染，绝不改动或绑定你的桌面壁纸！
            bool isFollowDesktop = (wp == null) || (wp.Mode == "follow-desktop");
            return isFollowDesktop && _liveDwmForm.EnsureConnected();
        }

        private void SyncBackgroundEngineMode(bool playBoot)
        {
            bool useLive = ShouldUseLiveDwm();
            _overlayForm.SetLiveDwmActive(useLive);
            _liveDwmForm.SetConfig(useLive, _config.BackgroundOpacityPercent, _config.LiveDwmMapMode);
            _overlayForm.PushVisualState(_config, _wpService.CurrentWallpaper, playBoot);

            if (_trackedHwnd != IntPtr.Zero && _lastRect.Width > 0 && _lastWasVisible)
            {
                SyncAllWindowsToTarget(_lastRect, _trackedHwnd);
            }
        }

        private void SyncAllWindowsToTarget(RECT rect, IntPtr target)
        {
            _prismDock.SyncToTargetRect(rect, target);
            IntPtr dockHwnd = _prismDock.IsHandleCreated ? _prismDock.Handle : IntPtr.Zero;

            bool useLive = ShouldUseLiveDwm();
            _overlayForm.SetLiveDwmActive(useLive);
            _liveDwmForm.SetConfig(useLive, _config.BackgroundOpacityPercent, _config.LiveDwmMapMode);

            _overlayForm.SyncToTargetRect(rect, target, dockHwnd);

            if (useLive)
            {
                IntPtr aboveLive = (_overlayForm.IsPlayingBoot && _overlayForm.IsHandleCreated) ? _overlayForm.Handle : dockHwnd;
                _liveDwmForm.SyncToTargetRect(rect, target, aboveLive);
            }
            else
            {
                _liveDwmForm.HideLive();
            }
        }

        private void OnWallpaperChanged(ActiveWallpaperState wp)
        {
            if (_overlayForm.IsHandleCreated)
            {
                _overlayForm.BeginInvoke(new Action(delegate
                {
                    SyncBackgroundEngineMode(false);
                    _prismDock.PushActiveWallpaperOnly();
                }));
            }
        }

        private void OnTrackTick(object sender, EventArgs e)
        {
            IntPtr target = NativeWin32.FindTargetWindow(_config.TargetProcesses);

            // 若 Antigravity 进程完全退出（原句柄失效），重置追踪状态，确保下次重新打开时能自动播放开屏动画
            if (target == IntPtr.Zero)
            {
                if (_trackedHwnd != IntPtr.Zero && !NativeWin32.IsWindow(_trackedHwnd))
                {
                    _trackedHwnd = IntPtr.Zero;
                    _bootPlayedForPid = 0;
                    _lastRect = new RECT();
                }

                if (_lastWasVisible)
                {
                    _lastWasVisible = false;
                    _liveDwmForm.HideLive();
                    _overlayForm.HideOverlay();
                    _prismDock.HideDock();
                }

                // 未运行 Antigravity 时自动降频至 500ms 深度省电待命
                if (_trackTimer.Interval != 500) _trackTimer.Interval = 500;

                // 同启同退模式（通过桌面「Antigravity (美化版)」快捷方式启动）：Antigravity 彻底关闭 3 秒后自动退出
                if (_followLifecycle && _everAttachedTarget)
                {
                    _missingTargetTicks++;
                    if (_missingTargetTicks >= 6)
                    {
                        ExitApp();
                    }
                }
                return;
            }

            _missingTargetTicks = 0;

            if (NativeWin32.IsIconic(target) || !NativeWin32.IsWindowVisible(target))
            {
                if (_lastWasVisible)
                {
                    _lastWasVisible = false;
                    _liveDwmForm.HideLive();
                    _overlayForm.HideOverlay();
                    _prismDock.HideDock();
                }
                if (_trackTimer.Interval != 250) _trackTimer.Interval = 250;
                return;
            }

            // Antigravity 正常显示中，恢复 33ms 丝滑窗口追踪
            if (_trackTimer.Interval != 33) _trackTimer.Interval = 33;

            RECT rect;
            if (!NativeWin32.TryGetVisibleBounds(target, out rect))
            {
                return;
            }

            bool isZoomed = NativeWin32.IsZoomed(target);
            bool zoomChanged = isZoomed != _lastZoomed;
            if (zoomChanged)
            {
                _lastZoomed = isZoomed;
                // 最大化或还原瞬间，在接下来约 400ms (12 帧) 持续强制重对齐，彻底消除动画期间脱节
                _settleSyncCountdown = 12;
            }

            bool newlyAttached = (target != _trackedHwnd) || !_lastWasVisible;
            bool rectChanged =
                rect.Left != _lastRect.Left ||
                rect.Top != _lastRect.Top ||
                rect.Width != _lastRect.Width ||
                rect.Height != _lastRect.Height;

            bool targetSwitched = target != _trackedHwnd;
            _trackedHwnd = target;
            _everAttachedTarget = true;
            _lastRect = rect;

            bool needSettle = _settleSyncCountdown > 0;
            if (needSettle) _settleSyncCountdown--;

            if (newlyAttached || rectChanged || zoomChanged || needSettle)
            {
                _lastWasVisible = true;
                if (targetSwitched)
                {
                    uint targetPid;
                    NativeWin32.GetWindowThreadProcessId(target, out targetPid);
                    // 同一个 Antigravity 进程生命周期内仅在首次启动时播一次开屏动画（打开文件夹/新建窗口/切窗口绝不重复弹窗播放）
                    bool shouldPlayBoot = _config.BootEnabled && targetPid != 0 && targetPid != _bootPlayedForPid;
                    if (shouldPlayBoot)
                    {
                        _bootPlayedForPid = targetPid;
                    }
                    SyncBackgroundEngineMode(shouldPlayBoot);
                }
                SyncAllWindowsToTarget(rect, target);
                _overlayForm.SetPaused(false);
            }
        }

        private NotifyIcon BuildTrayIcon()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem openPrismItem = new ToolStripMenuItem("🧪 展开 512K 试管与推理滑块");
            openPrismItem.Font = new Font(openPrismItem.Font, FontStyle.Bold);
            openPrismItem.Click += delegate { _prismDock.SetExpanded(true, "prism"); };
            menu.Items.Add(openPrismItem);

            ToolStripMenuItem openWpItem = new ToolStripMenuItem("🖼 打开内置小红车订阅壁纸库");
            openWpItem.Click += delegate { _prismDock.SetExpanded(true, "wallpaper"); };
            menu.Items.Add(openWpItem);

            ToolStripMenuItem bootPreviewItem = new ToolStripMenuItem("✨ 立即播放双剑少女开启动画");
            bootPreviewItem.Click += delegate
            {
                _overlayForm.TriggerBootPreview(_config, _wpService.CurrentWallpaper);
                if (_trackedHwnd != IntPtr.Zero && _lastRect.Width > 0)
                {
                    _overlayForm.SyncToTargetRect(_lastRect, _trackedHwnd, _prismDock.IsHandleCreated ? _prismDock.Handle : IntPtr.Zero);
                }
            };
            menu.Items.Add(bootPreviewItem);

            ToolStripMenuItem followItem = new ToolStripMenuItem("🔄 恢复跟随小红车桌面壁纸");
            followItem.Click += delegate { _wpService.ResumeFollowDesktop(_config); };
            menu.Items.Add(followItem);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem toggleBgItem = new ToolStripMenuItem("开启半透明动态背景");
            toggleBgItem.Checked = _config.BackgroundEnabled;
            toggleBgItem.Click += delegate
            {
                _config.BackgroundEnabled = !_config.BackgroundEnabled;
                toggleBgItem.Checked = _config.BackgroundEnabled;
                _config.Save();
                SyncBackgroundEngineMode(false);
                _prismDock.PushSnapshot(null);
            };
            menu.Items.Add(toggleBgItem);

            ToolStripMenuItem startupItem = new ToolStripMenuItem("开机自动启动");
            startupItem.Checked = IsStartupEnabled();
            startupItem.Click += delegate
            {
                bool next = !IsStartupEnabled();
                SetStartupEnabled(next);
                startupItem.Checked = next;
                _prismDock.PushSnapshot(null);
            };
            menu.Items.Add(startupItem);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出 Antigravity 桌面美化");
            exitItem.Click += delegate { ExitApp(); };
            menu.Items.Add(exitItem);

            NotifyIcon ni = new NotifyIcon
            {
                Icon = CreateSparkleTrayIcon(),
                Text = "Antigravity Obsidian Prism ✦ (左键展开/收起面板)",
                ContextMenuStrip = menu,
                Visible = true
            };

            ni.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    _prismDock.ToggleExpanded("prism");
                }
            };

            return ni;
        }

        private static Icon CreateSparkleTrayIcon()
        {
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (SolidBrush bg = new SolidBrush(Color.FromArgb(245, 14, 16, 28)))
                {
                    g.FillEllipse(bg, 1, 1, 30, 30);
                }
                using (Pen ring = new Pen(Color.FromArgb(200, 125, 211, 252), 1.5f))
                {
                    g.DrawEllipse(ring, 2, 2, 28, 28);
                }

                GraphicsPath star = new GraphicsPath();
                PointF[] pts = new PointF[]
                {
                    new PointF(16, 4),
                    new PointF(19.2f, 12.8f),
                    new PointF(28, 16),
                    new PointF(19.2f, 19.2f),
                    new PointF(16, 28),
                    new PointF(12.8f, 19.2f),
                    new PointF(4, 16),
                    new PointF(12.8f, 12.8f)
                };
                star.AddPolygon(pts);
                using (LinearGradientBrush starBrush = new LinearGradientBrush(
                    new Point(4, 4), new Point(28, 28),
                    Color.FromArgb(255, 56, 189, 248),
                    Color.FromArgb(255, 192, 132, 252)))
                {
                    g.FillPath(starBrush, star);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        private static bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    return key != null && key.GetValue("AntigravityDesktopBeautify") != null;
                }
            }
            catch { return false; }
        }

        private static void SetStartupEnabled(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (enable)
                        key.SetValue("AntigravityDesktopBeautify", "\"" + Application.ExecutablePath + "\" --silent");
                    else
                        key.DeleteValue("AntigravityDesktopBeautify", false);
                }
            }
            catch { }
        }

        private static string CreateDesktopLauncherShortcut()
        {
            try
            {
                string projectRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
                string vbsPath = Path.Combine(projectRoot, "Launch-Antigravity.vbs");
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string shortcutPath = Path.Combine(desktop, "Antigravity (美化版).lnk");
                string agExe = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "antigravity", "Antigravity.exe"
                );
                string iconLoc = File.Exists(agExe) ? (agExe + ",0") : (Application.ExecutablePath + ",0");

                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
                Type scType = shortcut.GetType();
                scType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { "wscript.exe" });
                scType.InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { "\"" + vbsPath + "\"" });
                scType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { projectRoot });
                scType.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { iconLoc });
                scType.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { "一键同时启动 Antigravity 桌面端与 Obsidian Prism 美化" });
                scType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
                return shortcutPath;
            }
            catch (Exception ex)
            {
                return "ERR:" + ex.Message;
            }
        }

        private void ExitApp()
        {
            _trackTimer.Stop();
            _telemetryTimer.Stop();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _wpService.Dispose();
            _mediaServer.Dispose();
            try { _prismDock.Close(); } catch { }
            try { _overlayForm.Close(); } catch { }
            try { _liveDwmForm.Close(); } catch { }
            ExitThread();
        }
    }
}
