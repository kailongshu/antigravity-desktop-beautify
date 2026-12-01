using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AntigravityDesktopBeautify
{
    /// <summary>
    /// Obsidian Prism 统一内置浮动面板（WinForms + Edge WebView2）：
    /// - 收起态：停靠在 Antigravity 桌面端右侧边缘的超紧凑「512K 液态迷你试管胶囊」（几乎零遮挡）
    /// - 展开态：平滑展开为 Obsidian Prism 统一控制舱，内置三大无缝板块：
    ///   1) 512K 液态发光试管 + Token 拆分 + 5h 模型配额池 + 星空/液态银推理等级滑块
    ///   2) 小红车 (Wallpaper Engine) 133+ 已订阅壁纸内置画廊（点哪张立刻热换背景）
    ///   3) wynneceles/ai-boot-animations 官方开屏动画控制与透明度外观设置
    /// </summary>
    public class PrismDockForm : Form
    {
        private const int COLLAPSED_W = 58;
        private const int COLLAPSED_H = 136;
        private const int EXPANDED_W = 796;
        private const int EXPANDED_H = 518;

        private readonly WebView2 _webView;
        private readonly LocalMediaServer _server;
        private readonly WallpaperEngineService _wpService;
        private readonly PrismTelemetryService _telemetry;
        private DesktopBeautifyConfig _config;

        private bool _wvReady;
        private bool _expanded;
        private RECT _lastTargetRect;
        private IntPtr _lastTargetHwnd = IntPtr.Zero;
        private double _dpiScale = 1.0;

        public bool IsExpanded { get { return _expanded; } }

        public event Action<DesktopBeautifyConfig> SettingsChanged;
        public event Action<DesktopBeautifyConfig> OpacityChangedLive;
        public event Action PreviewBootRequested;
        public event Action<string> SelectWallpaperRequested;
        public event Action FollowDesktopRequested;
        public event Action RescanWallpapersRequested;
        public event Action<bool> StartupToggleRequested;
        public event Func<bool> StartupQueryRequested;
        public event Func<string> CreateShortcutRequested;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= (int)NativeWin32.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        public PrismDockForm(
            LocalMediaServer server,
            WallpaperEngineService wpService,
            PrismTelemetryService telemetry,
            DesktopBeautifyConfig cfg)
        {
            _server = server;
            _wpService = wpService;
            _telemetry = telemetry;
            _config = cfg;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(12, 14, 22);
            Size = new Size(COLLAPSED_W, COLLAPSED_H);

            _webView = new WebView2();
            _webView.Dock = DockStyle.Fill;
            _webView.DefaultBackgroundColor = Color.FromArgb(255, 12, 14, 22);
            Controls.Add(_webView);

            Load += OnDockLoad;
        }

        private async void OnDockLoad(object sender, EventArgs e)
        {
            NativeWin32.EnableRoundedCorners(Handle);
            UpdateDpiScale();

            try
            {
                string userDataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AntigravityDesktopBeautify",
                    "WebView2Prism"
                );
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
                await _webView.EnsureCoreWebView2Async(env);

                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                _webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.CoreWebView2.WebMessageReceived += OnWebMessage;
                _webView.CoreWebView2.NavigationCompleted += delegate
                {
                    _wvReady = true;
                    PushSnapshot(null);
                };

                _webView.CoreWebView2.Navigate(_server.BaseUrl + "/ui/prism-dock.html");
            }
            catch { }
        }

        public void SetExpanded(bool expand, string initialTab)
        {
            _expanded = expand;
            if (_lastTargetRect.Width > 0 && _lastTargetHwnd != IntPtr.Zero)
            {
                SyncToTargetRect(_lastTargetRect, _lastTargetHwnd);
            }
            if (_wvReady && _webView.CoreWebView2 != null)
            {
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["type"] = "expandState";
                payload["expanded"] = _expanded;
                if (!string.IsNullOrEmpty(initialTab)) payload["switchToTab"] = initialTab;
                try
                {
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    _webView.CoreWebView2.PostWebMessageAsJson(ser.Serialize(payload));
                }
                catch { }
            }
            if (_expanded)
            {
                Activate();
                PushTelemetryOnlyAsync();
            }
        }

        public void ToggleExpanded(string initialTab)
        {
            SetExpanded(!_expanded, initialTab);
        }

        public void SyncToTargetRect(RECT targetRect, IntPtr targetHwnd)
        {
            _lastTargetRect = targetRect;
            _lastTargetHwnd = targetHwnd;
            if (!IsHandleCreated || targetRect.Width <= 0) return;

            UpdateDpiScale();
            NativeWin32.SetOwnerWindow(Handle, targetHwnd);

            if (!_config.ShowPrismDock && !_expanded)
            {
                HideDock();
                return;
            }

            int w, h, x, y;
            if (_expanded)
            {
                w = Math.Min((int)Math.Round(EXPANDED_W * _dpiScale), Math.Max(360, targetRect.Width - (int)Math.Round(28 * _dpiScale)));
                h = Math.Min((int)Math.Round(EXPANDED_H * _dpiScale), Math.Max(320, targetRect.Height - (int)Math.Round(56 * _dpiScale)));
                x = targetRect.Right - w - (int)Math.Round(16 * _dpiScale);
                y = targetRect.Top + Math.Max((int)Math.Round(40 * _dpiScale), (targetRect.Height - h) / 2);
            }
            else
            {
                w = (int)Math.Round(COLLAPSED_W * _dpiScale);
                h = (int)Math.Round(COLLAPSED_H * _dpiScale);
                x = targetRect.Right - w - (int)Math.Round(8 * _dpiScale);
                double ratio = Math.Max(0.15, Math.Min(0.82, _config.PrismDockTopRatioPercent / 100.0));
                y = targetRect.Top + (int)Math.Round((targetRect.Height - h) * ratio);
            }

            NativeWin32.SetWindowPos(
                Handle,
                NativeWin32.HWND_TOP,
                x,
                y,
                w,
                h,
                NativeWin32.SWP_NOACTIVATE | NativeWin32.SWP_SHOWWINDOW
            );

            if (_webView.Width != w || _webView.Height != h)
            {
                _webView.Bounds = new Rectangle(0, 0, w, h);
            }
        }

        public void HideDock()
        {
            if (!IsHandleCreated) return;
            NativeWin32.SetWindowPos(
                Handle,
                IntPtr.Zero,
                0, 0, 0, 0,
                NativeWin32.SWP_NOMOVE | NativeWin32.SWP_NOSIZE | NativeWin32.SWP_NOZORDER | NativeWin32.SWP_NOACTIVATE | NativeWin32.SWP_HIDEWINDOW
            );
        }

        public void PushTelemetryOnlyAsync()
        {
            if (!_wvReady || !IsHandleCreated) return;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    PrismTelemetrySnapshot snap = _telemetry.Collect(_config);
                    if (!IsHandleCreated) return;
                    BeginInvoke(new Action(delegate
                    {
                        if (!_wvReady || _webView.CoreWebView2 == null) return;
                        Dictionary<string, object> payload = new Dictionary<string, object>();
                        payload["type"] = "telemetry";
                        payload["telemetry"] = snap;
                        try
                        {
                            JavaScriptSerializer ser = new JavaScriptSerializer();
                            _webView.CoreWebView2.PostWebMessageAsJson(ser.Serialize(payload));
                        }
                        catch { }
                    }));
                }
                catch { }
            });
        }

        public void PushActiveWallpaperOnly()
        {
            if (!_wvReady || _webView.CoreWebView2 == null) return;
            ActiveWallpaperState active = _wpService.CurrentWallpaper;
            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["type"] = "activeWallpaper";
            payload["activeProjectDir"] = active != null ? (active.ProjectDir ?? "") : "";
            payload["activeMode"] = active != null ? (active.Mode ?? "follow-desktop") : "follow-desktop";
            payload["activeTitle"] = active != null ? (active.Title ?? "") : "";
            payload["activeThumbUrl"] = (active != null && !string.IsNullOrEmpty(active.Id) && !string.IsNullOrEmpty(active.PreviewPath))
                ? (_server.BaseUrl + "/thumb/" + Uri.EscapeDataString(active.Id))
                : "";
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                _webView.CoreWebView2.PostWebMessageAsJson(ser.Serialize(payload));
            }
            catch { }
        }

        public void PushSnapshot(string switchToTab)
        {
            if (!_wvReady || _webView.CoreWebView2 == null) return;

            PrismTelemetrySnapshot snap = _telemetry.Collect(_config);
            List<Dictionary<string, object>> wpList = new List<Dictionary<string, object>>();
            List<SubscribedWallpaper> items = _wpService.SubscribedWallpapers;
            for (int i = 0; i < items.Count; i++)
            {
                SubscribedWallpaper it = items[i];
                Dictionary<string, object> row = new Dictionary<string, object>();
                row["id"] = it.Id;
                row["title"] = it.Title;
                row["source"] = it.Source;
                row["wallpaperType"] = it.WallpaperType;
                row["mediaKind"] = it.MediaKind;
                row["projectDir"] = it.ProjectDir;
                row["thumbUrl"] = !string.IsNullOrEmpty(it.PreviewPath)
                    ? (_server.BaseUrl + "/thumb/" + Uri.EscapeDataString(it.Id))
                    : "";
                row["accentHex"] = it.AccentHex ?? "#9ba4f8";
                row["tags"] = it.TagsText ?? "";
                wpList.Add(row);
            }

            ActiveWallpaperState active = _wpService.CurrentWallpaper;
            string bundledIntro = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "ai-boot-animations", "intro.mp4");
            bool hasBundledBoot = File.Exists(bundledIntro) && new FileInfo(bundledIntro).Length > 1024 * 1024;
            bool isStartup = StartupQueryRequested != null && StartupQueryRequested();

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["type"] = "snapshot";
            payload["expanded"] = _expanded;
            if (!string.IsNullOrEmpty(switchToTab)) payload["switchToTab"] = switchToTab;
            payload["config"] = _config;
            payload["telemetry"] = snap;
            payload["wallpapers"] = wpList;
            payload["workshopDirs"] = _wpService.DetectedWorkshopDirs;
            payload["steamAccountId"] = _wpService.ActiveSteamAccountId ?? "";
            payload["weRunning"] = _wpService.IsWallpaperEngineRunning();
            payload["wePausedOnMax"] = _wpService.IsPausedWhenOtherAppMaximized();
            payload["activeProjectDir"] = active != null ? (active.ProjectDir ?? "") : "";
            payload["activeMode"] = active != null ? (active.Mode ?? "follow-desktop") : "follow-desktop";
            payload["activeTitle"] = active != null ? (active.Title ?? "") : "";
            payload["activeThumbUrl"] = (active != null && !string.IsNullOrEmpty(active.Id) && !string.IsNullOrEmpty(active.PreviewPath))
                ? (_server.BaseUrl + "/thumb/" + Uri.EscapeDataString(active.Id))
                : "";
            payload["activeAccentHex"] = active != null ? (active.AccentHex ?? "#38bdf8") : "#38bdf8";
            payload["hasBundledBoot"] = hasBundledBoot;
            payload["startupEnabled"] = isStartup;

            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 32 * 1024 * 1024;
                _webView.CoreWebView2.PostWebMessageAsJson(ser.Serialize(payload));
            }
            catch { }
        }

        private void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> msg = ser.DeserializeObject(e.WebMessageAsJson) as Dictionary<string, object>;
                if (msg == null || !msg.ContainsKey("type")) return;

                string type = msg["type"] as string;
                if (type == "ready")
                {
                    PushSnapshot(null);
                }
                else if (type == "setExpanded")
                {
                    bool exp = Convert.ToBoolean(msg["expanded"]);
                    string tab = msg.ContainsKey("tab") ? msg["tab"] as string : null;
                    BeginInvoke(new Action(delegate { SetExpanded(exp, tab); }));
                }
                else if (type == "setReasoning")
                {
                    string lvl = msg.ContainsKey("level") ? msg["level"] as string : "Extra";
                    _config.ReasoningLevel = lvl;
                    if (msg.ContainsKey("model") && !string.IsNullOrEmpty(msg["model"] as string))
                    {
                        _config.PrismModel = msg["model"] as string;
                    }
                    if (msg.ContainsKey("routeId") && !string.IsNullOrEmpty(msg["routeId"] as string))
                    {
                        _config.PrismRouteId = msg["routeId"] as string;
                    }
                    _config.Save();
                    PushSnapshot(null);
                }
                else if (type == "cleanCache")
                {
                    double freed = _telemetry.CleanSafeTempCache();
                    PushSnapshot(null);
                    Dictionary<string, object> toast = new Dictionary<string, object>();
                    toast["type"] = "toast";
                    toast["text"] = freed > 0
                        ? string.Format("已安全清理临时缓存 {0:0.00} MB（未触碰任何对话记录）", freed)
                        : "临时缓存已处于干净状态（未触碰任何对话记录）";
                    _webView.CoreWebView2.PostWebMessageAsJson(ser.Serialize(toast));
                }
                else if (type == "selectWallpaper")
                {
                    string dir = msg.ContainsKey("projectDir") ? msg["projectDir"] as string : null;
                    if (!string.IsNullOrEmpty(dir) && SelectWallpaperRequested != null)
                    {
                        SelectWallpaperRequested(dir);
                    }
                }
                else if (type == "followDesktop")
                {
                    if (FollowDesktopRequested != null) FollowDesktopRequested();
                }
                else if (type == "rescan")
                {
                    if (RescanWallpapersRequested != null) RescanWallpapersRequested();
                }
                else if (type == "previewBoot")
                {
                    if (PreviewBootRequested != null) PreviewBootRequested();
                }
                else if (type == "liveOpacity")
                {
                    int val = Convert.ToInt32(msg["value"]);
                    _config.BackgroundOpacityPercent = Math.Max(0, Math.Min(60, val));
                    _config.Save();
                    if (OpacityChangedLive != null) OpacityChangedLive(_config);
                }
                else if (type == "toggleAccountFilter")
                {
                    _config.OnlyCurrentSteamAccount = Convert.ToBoolean(msg["value"]);
                    _config.Save();
                    if (RescanWallpapersRequested != null) RescanWallpapersRequested();
                }
                else if (type == "toggleStartup")
                {
                    bool enable = Convert.ToBoolean(msg["value"]);
                    if (StartupToggleRequested != null) StartupToggleRequested(enable);
                    PushSnapshot(null);
                }
                else if (type == "createShortcut")
                {
                    string res = CreateShortcutRequested != null ? CreateShortcutRequested() : "ERR:未绑定";
                    Dictionary<string, object> toast = new Dictionary<string, object>();
                    toast["type"] = "toast";
                    toast["text"] = res.StartsWith("ERR:")
                        ? ("创建桌面快捷方式失败：" + res.Substring(4))
                        : "已在桌面创建「Antigravity (美化版)」快捷方式（点它同启同退）！";
                    _webView.CoreWebView2.PostWebMessageAsJson(ser.Serialize(toast));
                }
                else if (type == "nudgeDockY")
                {
                    int delta = Convert.ToInt32(msg["deltaPercent"]);
                    _config.PrismDockTopRatioPercent = Math.Max(15, Math.Min(82, _config.PrismDockTopRatioPercent + delta));
                    _config.Save();
                    if (_lastTargetRect.Width > 0 && _lastTargetHwnd != IntPtr.Zero)
                    {
                        SyncToTargetRect(_lastTargetRect, _lastTargetHwnd);
                    }
                }
                else if (type == "pickFolder")
                {
                    string field = msg.ContainsKey("field") ? msg["field"] as string : "";
                    BeginInvoke(new Action(delegate { HandlePickFolder(field); }));
                }
                else if (type == "pickFile")
                {
                    string field = msg.ContainsKey("field") ? msg["field"] as string : "";
                    BeginInvoke(new Action(delegate { HandlePickFile(field); }));
                }
                else if (type == "updateSettings")
                {
                    Dictionary<string, object> d = msg.ContainsKey("data") ? msg["data"] as Dictionary<string, object> : null;
                    if (d != null)
                    {
                        ApplySettings(d);
                        _config.Save();
                        if (SettingsChanged != null) SettingsChanged(_config);
                        PushSnapshot(null);
                    }
                }
            }
            catch { }
        }

        private void ApplySettings(Dictionary<string, object> d)
        {
            if (d.ContainsKey("BootEnabled")) _config.BootEnabled = Convert.ToBoolean(d["BootEnabled"]);
            if (d.ContainsKey("BootAudioEnabled")) _config.BootAudioEnabled = Convert.ToBoolean(d["BootAudioEnabled"]);
            if (d.ContainsKey("BootAudioVolume")) _config.BootAudioVolume = Math.Max(0.0, Math.Min(1.0, Convert.ToDouble(d["BootAudioVolume"])));
            if (d.ContainsKey("BootPlaybackRate")) _config.BootPlaybackRate = Math.Max(0.5, Math.Min(4.0, Convert.ToDouble(d["BootPlaybackRate"])));
            if (d.ContainsKey("BootClickToSkip")) _config.BootClickToSkip = Convert.ToBoolean(d["BootClickToSkip"]);
            if (d.ContainsKey("BootAssetDir")) _config.BootAssetDir = (d["BootAssetDir"] as string ?? "").Trim();
            if (d.ContainsKey("BootMediaPath")) _config.BootMediaPath = (d["BootMediaPath"] as string ?? "").Trim();
            if (d.ContainsKey("BackgroundEnabled")) _config.BackgroundEnabled = Convert.ToBoolean(d["BackgroundEnabled"]);
            if (d.ContainsKey("BackgroundOpacityPercent")) _config.BackgroundOpacityPercent = Math.Max(0, Math.Min(60, Convert.ToInt32(d["BackgroundOpacityPercent"])));
            if (d.ContainsKey("BackgroundFitMode")) _config.BackgroundFitMode = (d["BackgroundFitMode"] as string) == "contain" ? "contain" : "cover";
            if (d.ContainsKey("SceneAmbientMotion")) _config.SceneAmbientMotion = Convert.ToBoolean(d["SceneAmbientMotion"]);
            if (d.ContainsKey("UseLiveDwmScene")) _config.UseLiveDwmScene = Convert.ToBoolean(d["UseLiveDwmScene"]);
            if (d.ContainsKey("LiveDwmMapMode")) _config.LiveDwmMapMode = (d["LiveDwmMapMode"] as string) == "full-fit" ? "full-fit" : "window-crop";
            if (d.ContainsKey("WallpaperEngineSync")) _config.WallpaperEngineSync = Convert.ToBoolean(d["WallpaperEngineSync"]);
            if (d.ContainsKey("PauseWhenMinimizedOrHidden")) _config.PauseWhenMinimizedOrHidden = Convert.ToBoolean(d["PauseWhenMinimizedOrHidden"]);
            if (d.ContainsKey("ShowPrismDock")) _config.ShowPrismDock = Convert.ToBoolean(d["ShowPrismDock"]);
        }

        private void HandlePickFolder(string field)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择素材或 Wallpaper Engine 目录";
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    if (field == "BootAssetDir") _config.BootAssetDir = dlg.SelectedPath;
                    else if (field == "WorkshopPath") _config.WorkshopPath = dlg.SelectedPath;
                    _config.Save();
                    if (SettingsChanged != null) SettingsChanged(_config);
                    PushSnapshot(null);
                }
            }
        }

        private void HandlePickFile(string field)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Filter = "媒体文件 (*.mp4;*.webm;*.gif;*.png;*.jpg;*.webp)|*.mp4;*.webm;*.gif;*.png;*.jpg;*.webp|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    if (field == "BootMediaPath") _config.BootMediaPath = dlg.FileName;
                    _config.Save();
                    if (SettingsChanged != null) SettingsChanged(_config);
                    PushSnapshot(null);
                }
            }
        }

        private void UpdateDpiScale()
        {
            try
            {
                using (Graphics g = CreateGraphics())
                {
                    _dpiScale = Math.Max(1.0, g.DpiX / 96.0);
                }
            }
            catch
            {
                _dpiScale = 1.0;
            }
        }
    }
}
