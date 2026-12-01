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
    /// 100% 无侵入、点击穿透的 Antigravity 桌面端动态背景 & 开启动画覆盖层：
    /// - 宿主：WinForms + Microsoft Edge WebView2（支持硬件加速 H.264 MP4 / WebM / GIF / SVG）
    /// - 风格：WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
    /// - Z-Order：通过 GWLP_HWNDPARENT 挂载至 Antigravity.exe 窗口，切到其他软件时自然被覆盖
    /// - 交互：开启动画以高不透明度平滑展示，随后 1.2s 丝滑过渡到设定透明度 (0%~60%) 的半透明循环背景
    /// </summary>
    public class OverlayForm : Form
    {
        private readonly WebView2 _webView;
        private readonly LocalMediaServer _server;
        private readonly System.Windows.Forms.Timer _fadeTimer;
        private readonly System.Windows.Forms.Timer _skipPollTimer;

        private bool _wvReady;
        private bool _isPlayingBoot;
        private bool _isFadingBoot;
        private bool _suppressBackgroundForLiveDwm;
        private bool _skipArmed;
        private bool _prevLeftDown;
        private long _bootStartTicks;
        private bool _isPaused;
        private double _currentAlpha = 0.0;
        private double _targetBgAlpha = 0.28;
        private double _fadeFromAlpha = 0.96;
        private double _fadeToAlpha = 0.28;
        private int _fadeDurationMs = 950;
        private long _fadeStartTicks;
        private RECT _currentBounds;

        private DesktopBeautifyConfig _lastConfig;
        private ActiveWallpaperState _lastWallpaper;
        private int _mediaVersion = 1;

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= (int)(NativeWin32.WS_EX_LAYERED | NativeWin32.WS_EX_TRANSPARENT | NativeWin32.WS_EX_NOACTIVATE | NativeWin32.WS_EX_TOOLWINDOW);
                return cp;
            }
        }

        public OverlayForm(LocalMediaServer server)
        {
            _server = server;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(11, 12, 21);
            Size = new Size(900, 600);

            _webView = new WebView2();
            _webView.Dock = DockStyle.Fill;
            _webView.DefaultBackgroundColor = Color.FromArgb(255, 11, 12, 21);
            Controls.Add(_webView);

            _fadeTimer = new System.Windows.Forms.Timer();
            _fadeTimer.Interval = 16;
            _fadeTimer.Tick += OnFadeTick;

            _skipPollTimer = new System.Windows.Forms.Timer();
            _skipPollTimer.Interval = 32;
            _skipPollTimer.Tick += OnSkipPollTick;

            Load += OnFormLoad;
        }

        private async void OnFormLoad(object sender, EventArgs e)
        {
            NativeWin32.ApplyClickThroughLayeredStyle(Handle, 0);
            NativeWin32.EnableRoundedCorners(Handle);

            try
            {
                string userDataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AntigravityDesktopBeautify",
                    "WebView2Overlay"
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
                    PushVisualState(_lastConfig, _lastWallpaper, _lastConfig != null && _lastConfig.BootEnabled);
                };

                _webView.CoreWebView2.Navigate(_server.BaseUrl + "/ui/overlay.html");
            }
            catch { }
        }

        private void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string raw = e.TryGetWebMessageAsString();
                if (raw == "bootFadeStart")
                {
                    BeginInvoke(new Action(StartFadeOutFromBoot));
                }
            }
            catch { }
        }

        public void SetLiveDwmActive(bool liveDwmActive)
        {
            _suppressBackgroundForLiveDwm = liveDwmActive;
            if (_lastConfig != null)
            {
                _targetBgAlpha = (!_suppressBackgroundForLiveDwm && _lastConfig.BackgroundEnabled)
                    ? Math.Max(0.0, Math.Min(0.60, _lastConfig.BackgroundOpacityPercent / 100.0))
                    : 0.0;
                if (!_isPlayingBoot)
                {
                    if (_suppressBackgroundForLiveDwm)
                    {
                        HideOverlay();
                    }
                    else
                    {
                        SetAlphaImmediate(_targetBgAlpha);
                    }
                }
            }
        }

        public bool IsPlayingBoot { get { return _isPlayingBoot; } }

        public void PushVisualState(DesktopBeautifyConfig cfg, ActiveWallpaperState wp, bool playBoot)
        {
            if (cfg == null) return;
            _lastConfig = cfg;
            _lastWallpaper = wp;
            _targetBgAlpha = (!_suppressBackgroundForLiveDwm && cfg.BackgroundEnabled)
                ? Math.Max(0.0, Math.Min(0.60, cfg.BackgroundOpacityPercent / 100.0))
                : 0.0;
            _fadeDurationMs = Math.Max(250, cfg.BootFadeOutMs);
            _mediaVersion++;

            // 解析本地开屏素材 & 背景素材
            string bootPath;
            string bootKind;
            string bootAudioPath;
            string bgPath;
            string bgKind;
            ResolveMediaPaths(cfg, wp, out bootPath, out bootKind, out bootAudioPath, out bgPath, out bgKind);
            _server.SetActiveMedia(bgPath, bootPath, bootAudioPath);

            if (playBoot && cfg.BootEnabled)
            {
                _isPlayingBoot = true;
                _isFadingBoot = false;
                _skipArmed = false;
                _prevLeftDown = (NativeWin32.GetAsyncKeyState(NativeWin32.VK_LBUTTON) & 0x8000) != 0;
                _bootStartTicks = Environment.TickCount;
                _fadeTimer.Stop();
                SetAlphaImmediate(0.96);
                if (cfg.BootClickToSkip)
                {
                    _skipPollTimer.Start();
                }
                else
                {
                    _skipPollTimer.Stop();
                }
            }
            else if (!_isPlayingBoot)
            {
                _skipPollTimer.Stop();
                SetAlphaImmediate(_targetBgAlpha);
            }

            if (!_wvReady || _webView.CoreWebView2 == null) return;

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["type"] = "state";
            payload["version"] = _mediaVersion;
            payload["playBoot"] = playBoot && cfg.BootEnabled;
            payload["bootKind"] = bootKind;
            payload["bootHasMedia"] = !string.IsNullOrEmpty(bootPath);
            payload["bootHasAudio"] = !string.IsNullOrEmpty(bootAudioPath);
            payload["bootAudioEnabled"] = cfg.BootAudioEnabled;
            payload["bootAudioVolume"] = cfg.BootAudioVolume;
            payload["bootPlaybackRate"] = Math.Max(0.5, Math.Min(4.0, cfg.BootPlaybackRate));
            payload["bootClickToSkip"] = cfg.BootClickToSkip;
            payload["bootDurationMs"] = cfg.BootDurationMs;
            payload["bootFadeOutMs"] = cfg.BootFadeOutMs;
            payload["bgEnabled"] = cfg.BackgroundEnabled && !_suppressBackgroundForLiveDwm;
            payload["bgKind"] = bgKind;
            payload["bgHasMedia"] = !string.IsNullOrEmpty(bgPath);
            payload["bgFitMode"] = string.IsNullOrEmpty(cfg.BackgroundFitMode) ? "cover" : cfg.BackgroundFitMode;
            payload["sceneAmbientMotion"] = cfg.SceneAmbientMotion;
            payload["accentHex"] = (wp != null && !string.IsNullOrEmpty(wp.AccentHex)) ? wp.AccentHex : "#7dd3fc";

            PostJson(payload);

            if (!playBoot && _suppressBackgroundForLiveDwm && !_isPlayingBoot)
            {
                HideOverlay();
            }
        }

        public void UpdateOpacityOnly(DesktopBeautifyConfig cfg)
        {
            if (cfg == null) return;
            _lastConfig = cfg;
            _targetBgAlpha = (!_suppressBackgroundForLiveDwm && cfg.BackgroundEnabled)
                ? Math.Max(0.0, Math.Min(0.60, cfg.BackgroundOpacityPercent / 100.0))
                : 0.0;
            if (!_isPlayingBoot)
            {
                SetAlphaImmediate(_targetBgAlpha);
            }
        }

        public void TriggerBootPreview(DesktopBeautifyConfig cfg, ActiveWallpaperState wp)
        {
            PushVisualState(cfg, wp, true);
        }

        public void SetPaused(bool paused)
        {
            if (_isPaused == paused) return;
            _isPaused = paused;
            if (!_wvReady || _webView.CoreWebView2 == null) return;

            Dictionary<string, object> msg = new Dictionary<string, object>();
            msg["type"] = paused ? "pause" : "resume";
            PostJson(msg);
        }

        public void SyncToTargetRect(RECT targetRect, IntPtr targetHwnd, IntPtr cardHwnd)
        {
            _currentBounds = targetRect;
            if (!IsHandleCreated) return;
            // 当实时 4K DWM 背景接管且当前未播放开屏动画时，隐藏 WebView2 背景层避免双重叠加与多余开销
            if (_suppressBackgroundForLiveDwm && !_isPlayingBoot)
            {
                HideOverlay();
                return;
            }
            NativeWin32.SetOwnerWindow(Handle, targetHwnd);
            NativeWin32.SetCornerRounding(Handle, !NativeWin32.IsZoomed(targetHwnd));

            // 仅当 cardHwnd 处于可见状态时排在其下方，否则直接排在目标窗口顶部，避免最大化后 Z-Order 脱节
            IntPtr insertAfter = (cardHwnd != IntPtr.Zero && NativeWin32.IsWindowVisible(cardHwnd))
                ? cardHwnd
                : NativeWin32.HWND_TOP;
            NativeWin32.SetWindowPos(
                Handle,
                insertAfter,
                targetRect.Left,
                targetRect.Top,
                targetRect.Width,
                targetRect.Height,
                NativeWin32.SWP_NOACTIVATE | NativeWin32.SWP_SHOWWINDOW
            );

            // 强制同步内部 WebView2 尺寸（解决窗口最大化/还原瞬间 WebView2 子窗口偶发滞后脱节）
            if (_webView.Width != targetRect.Width || _webView.Height != targetRect.Height)
            {
                _webView.Bounds = new Rectangle(0, 0, targetRect.Width, targetRect.Height);
            }

            if (!_isPlayingBoot)
            {
                SetAlphaImmediate(_targetBgAlpha);
            }
        }

        public void HideOverlay()
        {
            if (!IsHandleCreated) return;
            NativeWin32.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                NativeWin32.SWP_NOMOVE | NativeWin32.SWP_NOSIZE | NativeWin32.SWP_NOZORDER | NativeWin32.SWP_NOACTIVATE | NativeWin32.SWP_HIDEWINDOW);
            SetPaused(true);
        }

        public void SkipBootNow()
        {
            if (!_isPlayingBoot || _isFadingBoot) return;
            _skipPollTimer.Stop();
            if (_wvReady && _webView.CoreWebView2 != null)
            {
                Dictionary<string, object> msg = new Dictionary<string, object>();
                msg["type"] = "skipBoot";
                PostJson(msg);
            }
            StartFadeOutFromBoot(320);
        }

        private void OnSkipPollTick(object sender, EventArgs e)
        {
            if (!_isPlayingBoot || _isFadingBoot)
            {
                _skipPollTimer.Stop();
                return;
            }

            int elapsed = Environment.TickCount - (int)_bootStartTicks;
            bool leftDown = (NativeWin32.GetAsyncKeyState(NativeWin32.VK_LBUTTON) & 0x8000) != 0;
            bool escDown = (NativeWin32.GetAsyncKeyState(NativeWin32.VK_ESCAPE) & 0x8000) != 0;

            // 先等待启动点击释放并经过 420ms 防误触保护窗口，再监听“再次点击屏幕”
            if (!_skipArmed)
            {
                if (elapsed >= 420 && !leftDown)
                {
                    _skipArmed = true;
                }
                _prevLeftDown = leftDown;
                return;
            }

            if (escDown)
            {
                SkipBootNow();
                return;
            }

            if (leftDown && !_prevLeftDown)
            {
                POINT pt;
                if (NativeWin32.GetCursorPos(out pt))
                {
                    if (pt.X >= _currentBounds.Left && pt.X <= _currentBounds.Right &&
                        pt.Y >= _currentBounds.Top && pt.Y <= _currentBounds.Bottom)
                    {
                        SkipBootNow();
                        return;
                    }
                }
            }
            _prevLeftDown = leftDown;
        }

        private void StartFadeOutFromBoot()
        {
            StartFadeOutFromBoot(_fadeDurationMs);
        }

        private void StartFadeOutFromBoot(int durationMs)
        {
            if (_isFadingBoot) return;
            _isFadingBoot = true;
            _skipPollTimer.Stop();
            _fadeDurationMs = Math.Max(200, durationMs);
            _fadeFromAlpha = _currentAlpha;
            _fadeToAlpha = _targetBgAlpha;
            _fadeStartTicks = Environment.TickCount;
            _fadeTimer.Start();
        }

        private void OnFadeTick(object sender, EventArgs e)
        {
            int elapsed = Environment.TickCount - (int)_fadeStartTicks;
            double t = Math.Max(0.0, Math.Min(1.0, (double)elapsed / Math.Max(1, _fadeDurationMs)));
            double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
            double alpha = _fadeFromAlpha + (_fadeToAlpha - _fadeFromAlpha) * eased;
            SetAlphaImmediate(alpha);

            if (t >= 1.0)
            {
                _fadeTimer.Stop();
                _isPlayingBoot = false;
                _isFadingBoot = false;
                if (_suppressBackgroundForLiveDwm)
                {
                    HideOverlay();
                }
                else
                {
                    SetAlphaImmediate(_targetBgAlpha);
                }
            }
        }

        private void SetAlphaImmediate(double alpha)
        {
            _currentAlpha = Math.Max(0.0, Math.Min(1.0, alpha));
            if (IsHandleCreated)
            {
                NativeWin32.SetWindowAlpha(Handle, _currentAlpha);
            }
        }

        private void PostJson(Dictionary<string, object> obj)
        {
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                _webView.CoreWebView2.PostWebMessageAsJson(ser.Serialize(obj));
            }
            catch { }
        }

        private static void ResolveMediaPaths(
            DesktopBeautifyConfig cfg,
            ActiveWallpaperState wp,
            out string bootPath,
            out string bootKind,
            out string bootAudioPath,
            out string bgPath,
            out string bgKind)
        {
            bootPath = null;
            bootKind = "builtin";
            bootAudioPath = null;
            bgPath = null;
            bgKind = "builtin";

            // 1. 扫描 bootAssetDir（兼容 ai-boot-animations/antigravity 目录）
            if (!string.IsNullOrEmpty(cfg.BootAssetDir) && Directory.Exists(cfg.BootAssetDir))
            {
                string scanRoot = cfg.BootAssetDir;
                string agSub = Path.Combine(scanRoot, "antigravity");
                if (Directory.Exists(agSub)) scanRoot = agSub;

                try
                {
                    string[] files = Directory.GetFiles(scanRoot, "*.*", SearchOption.AllDirectories);
                    for (int i = 0; i < files.Length; i++)
                    {
                        string f = files[i];
                        string name = Path.GetFileName(f).ToLowerInvariant();
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        bool isVid = ext == ".mp4" || ext == ".webm" || ext == ".mov";
                        bool isImg = ext == ".gif" || ext == ".webp" || ext == ".png" || ext == ".jpg" || ext == ".svg";
                        bool isAud = ext == ".mp3" || ext == ".wav" || ext == ".ogg";

                        if (isVid && bootPath == null && (name.Contains("boot") || name.Contains("intro") || name.Contains("splash")))
                        {
                            bootPath = f;
                            bootKind = "video";
                        }
                        else if (isVid && bgPath == null && (name.Contains("loop") || name.Contains("bg") || name.Contains("background")))
                        {
                            bgPath = f;
                            bgKind = "video";
                        }
                        else if (isAud && bootAudioPath == null)
                        {
                            bootAudioPath = f;
                        }
                        else if (isImg && bootPath == null && (name.Contains("boot") || name.Contains("splash")))
                        {
                            bootPath = f;
                            bootKind = "image";
                        }
                    }
                }
                catch { }
            }

            // 2. 显式指定的开屏单文件
            if (!string.IsNullOrEmpty(cfg.BootMediaPath) && File.Exists(cfg.BootMediaPath))
            {
                string ext = Path.GetExtension(cfg.BootMediaPath).ToLowerInvariant();
                bootPath = cfg.BootMediaPath;
                bootKind = (ext == ".mp4" || ext == ".webm" || ext == ".mov") ? "video" : "image";
            }

            // 2.5 默认自动使用内置的 wynneceles/ai-boot-animations 官方 Antigravity 开屏动画 (intro.mp4 / loop.mp4)
            string bundledBootDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "ai-boot-animations");
            if (bootPath == null)
            {
                string bundledIntro = Path.Combine(bundledBootDir, "intro.mp4");
                if (File.Exists(bundledIntro) && new FileInfo(bundledIntro).Length > 1024 * 1024)
                {
                    bootPath = bundledIntro;
                    bootKind = "video";
                }
            }

            // 3. 背景优先级：小红车订阅/实时壁纸 > 自定义背景 > 素材目录循环视频 > 内置 ai-boot-animations loop.mp4 > 极光兜底
            if (cfg.WallpaperEngineSync && wp != null && !string.IsNullOrEmpty(wp.MediaPath) && File.Exists(wp.MediaPath))
            {
                bgPath = wp.MediaPath;
                bgKind = wp.MediaKind;
            }
            else if (!string.IsNullOrEmpty(cfg.CustomBackgroundPath) && File.Exists(cfg.CustomBackgroundPath))
            {
                string ext = Path.GetExtension(cfg.CustomBackgroundPath).ToLowerInvariant();
                bgPath = cfg.CustomBackgroundPath;
                bgKind = (ext == ".mp4" || ext == ".webm" || ext == ".mov") ? "video" : "image";
            }
            else if (bgPath == null)
            {
                string bundledLoop = Path.Combine(bundledBootDir, "loop.mp4");
                if (File.Exists(bundledLoop) && new FileInfo(bundledLoop).Length > 1024 * 1024)
                {
                    bgPath = bundledLoop;
                    bgKind = "video";
                }
            }
        }
    }
}
