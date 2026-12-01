using System;
using System.Drawing;
using System.Windows.Forms;

namespace AntigravityDesktopBeautify
{
    /// <summary>
    /// 零延迟 4K 60fps 真动态桌面壁纸镜像层（基于官方 Windows DWM Live Thumbnail API）：
    /// - 直接由 Windows DWM GPU 合成 Wallpaper Engine 正在渲染的实时 4K 动态场景（粒子/雨滴/樱花/光效/着色器全部保留！）
    /// - 0% CPU 编解码开销、100% 原始清晰度、零拉伸发糊
    /// - 支持「透视玻璃对齐 (window-crop)」：将 Antigravity 窗口下方对应的精确屏幕坐标实时透射出来，宛如一块真实半透明磨砂玻璃
    /// - 也支持「完整画面适配 (full-fit)」将主屏壁纸完整缩放填充
    /// </summary>
    public class LiveDwmWallpaperForm : Form
    {
        private IntPtr _sourceHwnd = IntPtr.Zero;
        private IntPtr _thumbHandle = IntPtr.Zero;
        private bool _active;
        private double _alpha = 0.28;
        private string _mapMode = "window-crop";
        private RECT _lastTargetRect;
        private IntPtr _lastTargetHwnd = IntPtr.Zero;

        public bool IsActive { get { return _active; } }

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

        public LiveDwmWallpaperForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(11, 12, 21);
            Size = new Size(800, 600);

            Load += delegate
            {
                NativeWin32.ApplyClickThroughLayeredStyle(Handle, 0);
                NativeWin32.EnableRoundedCorners(Handle);
            };

            FormClosed += delegate
            {
                UnregisterThumb();
            };
        }

        /// <summary>
        /// 尝试绑定 Wallpaper Engine 的实时渲染宿主窗口。成功返回 true，失败返回 false 以便自动回退静态高清/视频方案。
        /// </summary>
        public bool EnsureConnected()
        {
            if (!IsHandleCreated) return false;

            if (_thumbHandle != IntPtr.Zero && _sourceHwnd != IntPtr.Zero && NativeWin32.IsWindow(_sourceHwnd))
            {
                PSIZE sz;
                if (NativeWin32.DwmQueryThumbnailSourceSize(_thumbHandle, out sz) == 0 && sz.cx >= 640 && sz.cy >= 400)
                {
                    return true;
                }
            }

            UnregisterThumb();

            IntPtr host = NativeWin32.FindWallpaperEngineHostWindow();
            if (host == IntPtr.Zero || host == Handle) return false;

            IntPtr hThumb;
            int hr = NativeWin32.DwmRegisterThumbnail(Handle, host, out hThumb);
            if (hr != 0 || hThumb == IntPtr.Zero) return false;

            PSIZE srcSize;
            if (NativeWin32.DwmQueryThumbnailSourceSize(hThumb, out srcSize) != 0 || srcSize.cx < 640 || srcSize.cy < 400)
            {
                NativeWin32.DwmUnregisterThumbnail(hThumb);
                return false;
            }

            _sourceHwnd = host;
            _thumbHandle = hThumb;
            return true;
        }

        public void SetConfig(bool enabled, int opacityPercent, string mapMode)
        {
            _active = enabled && opacityPercent > 0;
            _alpha = Math.Max(0.0, Math.Min(0.60, opacityPercent / 100.0));
            _mapMode = string.IsNullOrEmpty(mapMode) ? "window-crop" : mapMode;

            if (!_active)
            {
                HideLive();
                return;
            }

            if (IsHandleCreated)
            {
                NativeWin32.SetWindowAlpha(Handle, _alpha);
                if (_lastTargetRect.Width > 0 && _lastTargetHwnd != IntPtr.Zero)
                {
                    UpdateThumbnailRects(_lastTargetRect);
                }
            }
        }

        public void SyncToTargetRect(RECT targetRect, IntPtr targetHwnd, IntPtr insertAfterHwnd)
        {
            _lastTargetRect = targetRect;
            _lastTargetHwnd = targetHwnd;
            if (!IsHandleCreated || !_active) return;

            if (!EnsureConnected())
            {
                HideLive();
                return;
            }

            NativeWin32.SetOwnerWindow(Handle, targetHwnd);
            NativeWin32.SetCornerRounding(Handle, !NativeWin32.IsZoomed(targetHwnd));
            IntPtr after = (insertAfterHwnd != IntPtr.Zero && NativeWin32.IsWindowVisible(insertAfterHwnd))
                ? insertAfterHwnd
                : NativeWin32.HWND_TOP;
            NativeWin32.SetWindowPos(
                Handle,
                after,
                targetRect.Left,
                targetRect.Top,
                targetRect.Width,
                targetRect.Height,
                NativeWin32.SWP_NOACTIVATE | NativeWin32.SWP_SHOWWINDOW
            );

            NativeWin32.SetWindowAlpha(Handle, _alpha);
            UpdateThumbnailRects(targetRect);
        }

        public void HideLive()
        {
            if (!IsHandleCreated) return;
            NativeWin32.SetWindowPos(
                Handle,
                IntPtr.Zero,
                0, 0, 0, 0,
                NativeWin32.SWP_NOMOVE | NativeWin32.SWP_NOSIZE | NativeWin32.SWP_NOZORDER | NativeWin32.SWP_NOACTIVATE | NativeWin32.SWP_HIDEWINDOW
            );
        }

        private void UpdateThumbnailRects(RECT targetRect)
        {
            if (_thumbHandle == IntPtr.Zero || _sourceHwnd == IntPtr.Zero) return;

            PSIZE srcSize;
            if (NativeWin32.DwmQueryThumbnailSourceSize(_thumbHandle, out srcSize) != 0 || srcSize.cx <= 0 || srcSize.cy <= 0)
            {
                return;
            }

            RECT srcWinRect;
            NativeWin32.GetWindowRect(_sourceHwnd, out srcWinRect);

            RECT rcSource = new RECT { Left = 0, Top = 0, Right = srcSize.cx, Bottom = srcSize.cy };

            if (_mapMode == "window-crop" && srcWinRect.Width > 0 && srcWinRect.Height > 0)
            {
                // 将 Antigravity 的屏幕坐标精准映射到桌面壁纸宿主坐标（1:1 真玻璃透视，无拉伸变形）
                double scaleX = (double)srcSize.cx / (double)srcWinRect.Width;
                double scaleY = (double)srcSize.cy / (double)srcWinRect.Height;

                int sl = (int)Math.Round((targetRect.Left - srcWinRect.Left) * scaleX);
                int st = (int)Math.Round((targetRect.Top - srcWinRect.Top) * scaleY);
                int sr = (int)Math.Round((targetRect.Right - srcWinRect.Left) * scaleX);
                int sb = (int)Math.Round((targetRect.Bottom - srcWinRect.Top) * scaleY);

                sl = Math.Max(0, Math.Min(srcSize.cx - 2, sl));
                st = Math.Max(0, Math.Min(srcSize.cy - 2, st));
                sr = Math.Max(sl + 1, Math.Min(srcSize.cx, sr));
                sb = Math.Max(st + 1, Math.Min(srcSize.cy, sb));

                rcSource = new RECT { Left = sl, Top = st, Right = sr, Bottom = sb };
            }
            else if (srcWinRect.Width > 0 && srcWinRect.Height > 0)
            {
                // 完整主显示器壁纸映射（适合多屏时只取 Antigravity 所在屏幕的整张壁纸）
                Screen scr = Screen.FromRectangle(new Rectangle(targetRect.Left, targetRect.Top, targetRect.Width, targetRect.Height));
                Rectangle b = scr.Bounds;
                double scaleX = (double)srcSize.cx / (double)srcWinRect.Width;
                double scaleY = (double)srcSize.cy / (double)srcWinRect.Height;

                int sl = Math.Max(0, Math.Min(srcSize.cx - 2, (int)Math.Round((b.Left - srcWinRect.Left) * scaleX)));
                int st = Math.Max(0, Math.Min(srcSize.cy - 2, (int)Math.Round((b.Top - srcWinRect.Top) * scaleY)));
                int sr = Math.Max(sl + 1, Math.Min(srcSize.cx, (int)Math.Round((b.Right - srcWinRect.Left) * scaleX)));
                int sb = Math.Max(st + 1, Math.Min(srcSize.cy, (int)Math.Round((b.Bottom - srcWinRect.Top) * scaleY)));
                rcSource = new RECT { Left = sl, Top = st, Right = sr, Bottom = sb };
            }

            DWM_THUMBNAIL_PROPERTIES props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = NativeWin32.DWM_TNP_RECTDESTINATION | NativeWin32.DWM_TNP_RECTSOURCE | NativeWin32.DWM_TNP_OPACITY | NativeWin32.DWM_TNP_VISIBLE | NativeWin32.DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = new RECT { Left = 0, Top = 0, Right = targetRect.Width, Bottom = targetRect.Height },
                rcSource = rcSource,
                opacity = 255,
                fVisible = true,
                fSourceClientAreaOnly = false
            };

            NativeWin32.DwmUpdateThumbnailProperties(_thumbHandle, ref props);
        }

        public void UnregisterThumb()
        {
            if (_thumbHandle != IntPtr.Zero)
            {
                try { NativeWin32.DwmUnregisterThumbnail(_thumbHandle); } catch { }
                _thumbHandle = IntPtr.Zero;
            }
            _sourceHwnd = IntPtr.Zero;
        }
    }
}
