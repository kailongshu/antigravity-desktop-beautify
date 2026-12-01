using System;
using System.IO;
using System.Web.Script.Serialization;

namespace AntigravityDesktopBeautify
{
    public class DesktopBeautifyConfig
    {
        public string TargetProcesses { get; set; }

        // 开启动画配置（默认直接内置 wynneceles/ai-boot-animations 官方 Antigravity 开屏）
        public bool BootEnabled { get; set; }
        public string BootAssetDir { get; set; }
        public string BootMediaPath { get; set; }
        public bool BootAudioEnabled { get; set; }
        public double BootAudioVolume { get; set; }
        public double BootPlaybackRate { get; set; } // 1.0 ~ 3.0 倍速
        public bool BootClickToSkip { get; set; } // 再次点击屏幕或按 Esc 立即跳过
        public int BootDurationMs { get; set; }
        public int BootFadeOutMs { get; set; }

        // 半透明动态背景配置
        public bool BackgroundEnabled { get; set; }
        public string CustomBackgroundPath { get; set; }
        public int BackgroundOpacityPercent { get; set; } // 0 ~ 60
        public string BackgroundFitMode { get; set; } // cover | contain
        public bool SceneAmbientMotion { get; set; } // 对 2K Scene 高清底图叠加轻盈呼吸视差与氛围微粒子动效
        public bool PauseWhenMinimizedOrHidden { get; set; }

        // Wallpaper Engine（小红车）订阅壁纸与联动配置
        public bool WallpaperEngineSync { get; set; }
        public string WallpaperEnginePath { get; set; }
        public string WorkshopPath { get; set; }
        public string SelectedWallpaperDir { get; set; } // 非空=锁定该订阅壁纸，空=跟随桌面壁纸
        public bool UseLiveDwmScene { get; set; } // true=对 Scene/Web/跟随桌面使用 DWM 4K 60fps 真动态镜像（保留全部特效）
        public string LiveDwmMapMode { get; set; } // window-crop (真玻璃透视对齐) | full-fit (整屏缩放)
        public bool OnlyCurrentSteamAccount { get; set; } // true=严格按 Steam appworkshop_431960.acf 仅显示当前账号订阅
        public bool IncludeDefaultWallpapers { get; set; }

        // Obsidian Prism 512K 试管与推理滑块配置
        public bool ShowPrismDock { get; set; }
        public string PrismModel { get; set; }
        public string PrismRouteId { get; set; }
        public string ReasoningLevel { get; set; } // Auto | Low | Medium | High | Extra
        public int PrismDockTopRatioPercent { get; set; } // 迷你胶囊在右边缘的垂直位置百分比 15~85

        public DesktopBeautifyConfig()
        {
            TargetProcesses = "Antigravity";
            BootEnabled = true;
            BootAssetDir = "";
            BootMediaPath = "";
            BootAudioEnabled = false;
            BootAudioVolume = 0.45;
            BootPlaybackRate = 1.5;
            BootClickToSkip = true;
            BootDurationMs = 2400;
            BootFadeOutMs = 950;

            BackgroundEnabled = true;
            CustomBackgroundPath = "";
            BackgroundOpacityPercent = 28;
            BackgroundFitMode = "cover";
            SceneAmbientMotion = true;
            PauseWhenMinimizedOrHidden = true;

            WallpaperEngineSync = true;
            WallpaperEnginePath = "";
            WorkshopPath = "";
            SelectedWallpaperDir = "";
            UseLiveDwmScene = true;
            LiveDwmMapMode = "window-crop";
            OnlyCurrentSteamAccount = true;
            IncludeDefaultWallpapers = false;

            ShowPrismDock = true;
            PrismModel = "Gemini 4 Flash";
            PrismRouteId = "gemini-4-carbon-001";
            ReasoningLevel = "Extra";
            PrismDockTopRatioPercent = 52;
        }

        public static string GetConfigFilePath()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "AntigravityDesktopBeautify"
            );
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            return Path.Combine(dir, "config.json");
        }

        public static DesktopBeautifyConfig Load()
        {
            string file = GetConfigFilePath();
            if (!File.Exists(file))
            {
                DesktopBeautifyConfig def = new DesktopBeautifyConfig();
                def.Save();
                return def;
            }
            try
            {
                string json = File.ReadAllText(file);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                DesktopBeautifyConfig loaded = ser.Deserialize<DesktopBeautifyConfig>(json);
                if (loaded == null) return new DesktopBeautifyConfig();
                if (!json.Contains("OnlyCurrentSteamAccount")) loaded.OnlyCurrentSteamAccount = true;
                if (!json.Contains("UseLiveDwmScene")) loaded.UseLiveDwmScene = true;
                if (string.IsNullOrEmpty(loaded.LiveDwmMapMode)) loaded.LiveDwmMapMode = "window-crop";
                if (!json.Contains("BootClickToSkip")) loaded.BootClickToSkip = true;
                if (loaded.BootPlaybackRate < 0.5 || loaded.BootPlaybackRate > 4.0) loaded.BootPlaybackRate = 1.5;
                if (string.IsNullOrEmpty(loaded.BackgroundFitMode)) loaded.BackgroundFitMode = "cover";
                if (!json.Contains("SceneAmbientMotion")) loaded.SceneAmbientMotion = true;
                if (string.IsNullOrEmpty(loaded.ReasoningLevel)) loaded.ReasoningLevel = "Extra";
                if (string.IsNullOrEmpty(loaded.PrismModel)) loaded.PrismModel = "Gemini 4 Flash";
                if (string.IsNullOrEmpty(loaded.PrismRouteId)) loaded.PrismRouteId = "gemini-4-carbon-001";
                if (loaded.PrismDockTopRatioPercent < 10 || loaded.PrismDockTopRatioPercent > 90) loaded.PrismDockTopRatioPercent = 52;
                return loaded;
            }
            catch
            {
                return new DesktopBeautifyConfig();
            }
        }

        public void Save()
        {
            try
            {
                string file = GetConfigFilePath();
                JavaScriptSerializer ser = new JavaScriptSerializer();
                File.WriteAllText(file, ser.Serialize(this));
            }
            catch { }
        }
    }
}
