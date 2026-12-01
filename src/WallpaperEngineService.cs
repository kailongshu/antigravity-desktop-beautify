using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AntigravityDesktopBeautify
{
    public class SubscribedWallpaper
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Source { get; set; } // workshop | myprojects | default
        public string WallpaperType { get; set; } // video | scene | web | image
        public string MediaKind { get; set; } // video | image
        public string MediaPath { get; set; }
        public string PreviewPath { get; set; }
        public string ProjectDir { get; set; }
        public string AccentHex { get; set; }
        public int AccentR { get; set; }
        public int AccentG { get; set; }
        public int AccentB { get; set; }
        public bool HasAccent { get; set; }
        public string TagsText { get; set; }
        public long UpdatedAtTicks { get; set; }
    }

    public class ActiveWallpaperState
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string WallpaperType { get; set; }
        public string MediaKind { get; set; }
        public string MediaPath { get; set; }
        public string PreviewPath { get; set; }
        public string ProjectDir { get; set; }
        public string Mode { get; set; } // follow-desktop | pinned-subscribed
        public string AccentHex { get; set; }
        public int AccentR { get; set; }
        public int AccentG { get; set; }
        public int AccentB { get; set; }
        public bool HasAccent { get; set; }
    }

    /// <summary>
    /// Wallpaper Engine（小红车）引擎：
    /// - 自动探测注册表 SteamPath 与 libraryfolders.vdf 下的所有 Steam 库
    /// - 完整扫描已订阅的 Steam 创意工坊壁纸 (steamapps/workshop/content/431960/*) 与本地项目
    /// - 支持「锁定某张订阅壁纸」与「FileSystemWatcher 实时监听 config.json 跟随桌面壁纸」双模式
    /// - 自动提取 project.json 中的 schemecolor 同步到悬浮限额卡片边框高光
    /// </summary>
    public class WallpaperEngineService : IDisposable
    {
        private static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".webm", ".mov", ".m4v", ".ogv"
        };

        private static readonly HashSet<string> ImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".gif", ".webp", ".png", ".jpg", ".jpeg", ".bmp"
        };

        private FileSystemWatcher _watcher;
        private System.Threading.Timer _debounceTimer;
        private string _lastSignature = "";

        public string DetectedWallpaperEngineDir { get; private set; }
        public List<string> DetectedWorkshopDirs { get; private set; }
        public string ActiveSteamAccountId { get; private set; }
        public List<SubscribedWallpaper> SubscribedWallpapers { get; private set; }
        public ActiveWallpaperState CurrentWallpaper { get; private set; }

        public event Action<ActiveWallpaperState> WallpaperChanged;

        public WallpaperEngineService()
        {
            DetectedWorkshopDirs = new List<string>();
            SubscribedWallpapers = new List<SubscribedWallpaper>();
        }

        public void InitializeAndStart(DesktopBeautifyConfig cfg)
        {
            StopWatching();
            DetectedWallpaperEngineDir = DetectWallpaperEngineDir(cfg.WallpaperEnginePath);
            DetectedWorkshopDirs = DetectWorkshopDirs(cfg.WorkshopPath, DetectedWallpaperEngineDir);
            ActiveSteamAccountId = DetectActiveSteamAccountId();
            ScanSubscribedWallpapers(cfg.IncludeDefaultWallpapers, cfg.OnlyCurrentSteamAccount);

            if (!cfg.WallpaperEngineSync)
            {
                CurrentWallpaper = null;
                _lastSignature = "";
                RaiseWallpaperChanged(null);
                return;
            }

            // 1. 若用户锁定了某张订阅壁纸，优先加载
            if (!string.IsNullOrEmpty(cfg.SelectedWallpaperDir) && Directory.Exists(cfg.SelectedWallpaperDir))
            {
                ActiveWallpaperState pinned = LoadFromProjectDir(cfg.SelectedWallpaperDir, "pinned-subscribed", true);
                if (pinned != null)
                {
                    ApplyState(pinned, true);
                    return;
                }
            }

            // 2. 跟随桌面壁纸模式：读取并实时监听 config.json
            if (!string.IsNullOrEmpty(DetectedWallpaperEngineDir))
            {
                string cfgPath = Path.Combine(DetectedWallpaperEngineDir, "config.json");
                SyncFromConfigJson(cfgPath, true, true);
                StartWatchingConfig(DetectedWallpaperEngineDir, cfgPath, cfg);
            }
        }

        public List<SubscribedWallpaper> ScanSubscribedWallpapers(bool includeDefaults, bool onlyCurrentSteamAccount)
        {
            List<SubscribedWallpaper> results = new List<SubscribedWallpaper>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrEmpty(ActiveSteamAccountId))
            {
                ActiveSteamAccountId = DetectActiveSteamAccountId();
            }

            // 读取 Steam appworkshop_431960.acf，精准识别当前 Steam 账号真正订阅的创意工坊 ID
            // （防止电脑上曾登录过多个 Steam 账号时，把其他账号残留的壁纸混进列表）
            HashSet<string> allowedWorkshopIds = null;
            if (onlyCurrentSteamAccount && !string.IsNullOrEmpty(ActiveSteamAccountId))
            {
                allowedWorkshopIds = LoadSubscribedIdsForAccount(ActiveSteamAccountId);
            }

            List<KeyValuePair<string, string>> roots = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < DetectedWorkshopDirs.Count; i++)
            {
                roots.Add(new KeyValuePair<string, string>(DetectedWorkshopDirs[i], "workshop"));
            }
            if (!string.IsNullOrEmpty(DetectedWallpaperEngineDir))
            {
                string myProj = Path.Combine(DetectedWallpaperEngineDir, "projects", "myprojects");
                if (Directory.Exists(myProj))
                {
                    roots.Add(new KeyValuePair<string, string>(myProj, "myprojects"));
                }
                if (includeDefaults)
                {
                    string defProj = Path.Combine(DetectedWallpaperEngineDir, "projects", "defaultprojects");
                    if (Directory.Exists(defProj))
                    {
                        roots.Add(new KeyValuePair<string, string>(defProj, "default"));
                    }
                }
            }

            for (int r = 0; r < roots.Count; r++)
            {
                string rootPath = roots[r].Key;
                string source = roots[r].Value;
                string[] dirs;
                try { dirs = Directory.GetDirectories(rootPath); }
                catch { continue; }

                for (int d = 0; d < dirs.Length; d++)
                {
                    string dir = dirs[d];
                    if (seen.Contains(dir)) continue;
                    seen.Add(dir);

                    // 若为创意工坊目录且已获取到当前账号订阅清单，则严格只保留当前账号已订阅的壁纸
                    if (source == "workshop" && allowedWorkshopIds != null)
                    {
                        string folderId = Path.GetFileName(dir);
                        if (!allowedWorkshopIds.Contains(folderId))
                        {
                            continue;
                        }
                    }

                    SubscribedWallpaper item = ParseProjectFolder(dir, source);
                    if (item != null)
                    {
                        results.Add(item);
                    }
                }
            }

            results.Sort(delegate(SubscribedWallpaper a, SubscribedWallpaper b)
            {
                return b.UpdatedAtTicks.CompareTo(a.UpdatedAtTicks);
            });

            SubscribedWallpapers = results;
            return results;
        }

        /// <summary>
        /// 探测当前登录/最近使用的 Steam Account32 ID（对应 appworkshop_431960.acf 中的 subscribedby 字段）：
        /// 1. 优先读取 HKCU\Software\Valve\Steam\ActiveProcess\ActiveUser (Steam 运行时 100% 精确)
        /// 2. 兜底解析 Steam\config\loginusers.vdf 中 MostRecent="1" 或 Timestamp 最新的账号
        /// </summary>
        private string DetectActiveSteamAccountId()
        {
            // 1. 注册表 ActiveUser (REG_DWORD)
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("ActiveUser");
                        if (val is int)
                        {
                            uint uid = unchecked((uint)(int)val);
                            if (uid > 0) return uid.ToString(CultureInfo.InvariantCulture);
                        }
                    }
                }
            }
            catch { }

            // 2. 兜底：从 Steam 安装目录下的 config\loginusers.vdf 查找最近登录账号
            List<string> libs = DetectAllSteamLibraries();
            long bestTs = -1;
            string bestAccount32 = null;

            for (int i = 0; i < libs.Count; i++)
            {
                string lu = Path.Combine(libs[i], "config", "loginusers.vdf");
                if (!File.Exists(lu)) continue;
                try
                {
                    string text = File.ReadAllText(lu, Encoding.UTF8);
                    MatchCollection users = Regex.Matches(text, "\"(7656\\d+)\"\\s*\\{([^}]*)\\}");
                    for (int u = 0; u < users.Count; u++)
                    {
                        long id64;
                        if (!long.TryParse(users[u].Groups[1].Value, out id64)) continue;
                        long id32 = id64 - 76561197960265728L;
                        if (id32 <= 0) continue;

                        string block = users[u].Groups[2].Value;
                        Match mr = Regex.Match(block, "\"mostrecent\"\\s+\"1\"", RegexOptions.IgnoreCase);
                        if (mr.Success)
                        {
                            return id32.ToString(CultureInfo.InvariantCulture);
                        }

                        Match tsMatch = Regex.Match(block, "\"timestamp\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase);
                        long ts = 0;
                        if (tsMatch.Success) long.TryParse(tsMatch.Groups[1].Value, out ts);
                        if (ts > bestTs)
                        {
                            bestTs = ts;
                            bestAccount32 = id32.ToString(CultureInfo.InvariantCulture);
                        }
                    }
                }
                catch { }
            }

            return bestAccount32;
        }

        /// <summary>
        /// 解析各 Steam 库中的 steamapps\workshop\appworkshop_431960.acf -> WorkshopItemDetails，
        /// 仅提取 subscribedby 包含当前 Steam Account32 ID 的创意工坊条目。
        /// </summary>
        private HashSet<string> LoadSubscribedIdsForAccount(string account32Id)
        {
            HashSet<string> subscribed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool foundAnyAcf = false;

            HashSet<string> acfPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < DetectedWorkshopDirs.Count; i++)
            {
                string wsDir = DetectedWorkshopDirs[i];
                // ...\steamapps\workshop\content\431960 -> ...\steamapps\workshop\appworkshop_431960.acf
                try
                {
                    string acf = Path.GetFullPath(Path.Combine(wsDir, "..", "..", "appworkshop_431960.acf"));
                    if (File.Exists(acf)) acfPaths.Add(acf);
                }
                catch { }
            }

            List<string> libs = DetectAllSteamLibraries();
            for (int i = 0; i < libs.Count; i++)
            {
                string acf = Path.Combine(libs[i], "steamapps", "workshop", "appworkshop_431960.acf");
                if (File.Exists(acf)) acfPaths.Add(Path.GetFullPath(acf));
            }

            foreach (string acf in acfPaths)
            {
                try
                {
                    string raw = File.ReadAllText(acf, Encoding.UTF8);
                    int detailsIdx = raw.IndexOf("\"WorkshopItemDetails\"", StringComparison.OrdinalIgnoreCase);
                    if (detailsIdx < 0) continue;
                    foundAnyAcf = true;

                    string section = raw.Substring(detailsIdx);
                    MatchCollection entries = Regex.Matches(section, "\"(\\d{6,15})\"\\s*\\{([^}]*)\\}");
                    for (int m = 0; m < entries.Count; m++)
                    {
                        string itemId = entries[m].Groups[1].Value;
                        string body = entries[m].Groups[2].Value;
                        Match subMatch = Regex.Match(body, "\"subscribedby\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                        if (!subMatch.Success) continue;

                        string[] accounts = subMatch.Groups[1].Value.Split(new char[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
                        for (int a = 0; a < accounts.Length; a++)
                        {
                            if (accounts[a].Trim().Equals(account32Id, StringComparison.OrdinalIgnoreCase))
                            {
                                subscribed.Add(itemId);
                                break;
                            }
                        }
                    }
                }
                catch { }
            }

            return foundAnyAcf ? subscribed : null;
        }

        public bool IsWallpaperEngineRunning()
        {
            try
            {
                return Process.GetProcessesByName("wallpaper32").Length > 0 ||
                       Process.GetProcessesByName("wallpaper64").Length > 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// 调用 Wallpaper Engine 官方 CLI (-control openWallpaper) 即刻切换实时 4K 动态场景壁纸。
        /// </summary>
        public bool OpenWallpaperInEngine(string projectDir)
        {
            if (string.IsNullOrEmpty(projectDir) || string.IsNullOrEmpty(DetectedWallpaperEngineDir))
            {
                return false;
            }
            string projectJson = Path.Combine(projectDir, "project.json");
            if (!File.Exists(projectJson)) return false;

            string cliExe = null;
            try
            {
                if (Process.GetProcessesByName("wallpaper64").Length > 0)
                {
                    cliExe = Path.Combine(DetectedWallpaperEngineDir, "wallpaper64.exe");
                }
                else if (Process.GetProcessesByName("wallpaper32").Length > 0)
                {
                    cliExe = Path.Combine(DetectedWallpaperEngineDir, "wallpaper32.exe");
                }
            }
            catch { }

            if (string.IsNullOrEmpty(cliExe) || !File.Exists(cliExe))
            {
                string c64 = Path.Combine(DetectedWallpaperEngineDir, "wallpaper64.exe");
                string c32 = Path.Combine(DetectedWallpaperEngineDir, "wallpaper32.exe");
                cliExe = File.Exists(c64) ? c64 : (File.Exists(c32) ? c32 : null);
            }
            if (string.IsNullOrEmpty(cliExe)) return false;

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = cliExe,
                    Arguments = string.Format("-control openWallpaper -file \"{0}\"", projectJson),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 只读检查小红车 config.json 是否设置了“其他应用程序最大化时暂停”，用于在 UI 中给出友好提示。
        /// </summary>
        public bool IsPausedWhenOtherAppMaximized()
        {
            if (string.IsNullOrEmpty(DetectedWallpaperEngineDir)) return false;
            string cfgPath = Path.Combine(DetectedWallpaperEngineDir, "config.json");
            if (!File.Exists(cfgPath)) return false;
            try
            {
                string raw = File.ReadAllText(cfgPath, Encoding.UTF8);
                Match m = Regex.Match(raw, "\"otherapplicationmaximized\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    string v = m.Groups[1].Value.Trim().ToLowerInvariant();
                    return v == "pause" || v == "stop" || v == "mute";
                }
            }
            catch { }
            return false;
        }

        public ActiveWallpaperState SelectSubscribedWallpaper(string projectDir, DesktopBeautifyConfig cfg)
        {
            StopWatching();
            cfg.WallpaperEngineSync = true;
            cfg.SelectedWallpaperDir = projectDir;
            cfg.Save();

            ActiveWallpaperState initial = LoadFromProjectDir(projectDir, "pinned-subscribed", true, false);
            if (initial != null)
            {
                // 严格独立渲染：绝不调用小红车 CLI 篡改用户的 Windows 桌面壁纸！
                if (initial.WallpaperType != "video" && initial.MediaKind != "video")
                {
                    string cachedHd = Path.Combine(ScenePkgExtractor.GetCacheDir(), initial.Id + ".jpg");
                    if (File.Exists(cachedHd) && new FileInfo(cachedHd).Length > 10240)
                    {
                        initial.MediaPath = cachedHd;
                        initial.MediaKind = "image";
                        ApplyState(initial, true);
                        return initial;
                    }

                    ApplyState(initial, true);
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        string hdPath = ScenePkgExtractor.TryExtractHdBackground(initial.ProjectDir, initial.Id);
                        if (!string.IsNullOrEmpty(hdPath) && File.Exists(hdPath))
                        {
                            if (CurrentWallpaper != null && string.Equals(CurrentWallpaper.ProjectDir, initial.ProjectDir, StringComparison.OrdinalIgnoreCase))
                            {
                                initial.MediaPath = hdPath;
                                initial.MediaKind = "image";
                                ApplyState(initial, true);
                            }
                        }
                    });
                    return initial;
                }
                ApplyState(initial, true);
            }
            return initial;
        }

        public ActiveWallpaperState ResumeFollowDesktop(DesktopBeautifyConfig cfg)
        {
            cfg.WallpaperEngineSync = true;
            cfg.SelectedWallpaperDir = "";
            cfg.Save();
            InitializeAndStart(cfg);
            return CurrentWallpaper;
        }

        private void StartWatchingConfig(string dir, string cfgPath, DesktopBeautifyConfig cfg)
        {
            try
            {
                _watcher = new FileSystemWatcher(dir);
                _watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
                _watcher.Filter = "*";
                _watcher.Changed += delegate(object s, FileSystemEventArgs e) { OnFsEvent(e.Name, cfgPath, cfg); };
                _watcher.Created += delegate(object s, FileSystemEventArgs e) { OnFsEvent(e.Name, cfgPath, cfg); };
                _watcher.Renamed += delegate(object s, RenamedEventArgs e) { OnFsEvent(e.Name, cfgPath, cfg); };
                _watcher.EnableRaisingEvents = true;
            }
            catch { }
        }

        private void OnFsEvent(string name, string cfgPath, DesktopBeautifyConfig cfg)
        {
            if (string.IsNullOrEmpty(name) || !name.Equals("config.json", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (_debounceTimer != null)
            {
                _debounceTimer.Dispose();
            }
            _debounceTimer = new System.Threading.Timer(delegate
            {
                SyncFromConfigJson(cfgPath, true, false);
            }, null, 450, Timeout.Infinite);
        }

        private void SyncFromConfigJson(string cfgPath, bool syncAccent, bool force)
        {
            if (!File.Exists(cfgPath)) return;
            Dictionary<string, object> obj = ReadJsonObjectWithRetry(cfgPath, 3);
            if (obj == null) return;

            string projectJsonPath = ExtractActiveProjectJsonPath(obj, Path.GetDirectoryName(cfgPath));
            if (string.IsNullOrEmpty(projectJsonPath) || !File.Exists(projectJsonPath)) return;

            ActiveWallpaperState state = LoadFromProjectDir(Path.GetDirectoryName(projectJsonPath), "follow-desktop", syncAccent);
            if (state != null)
            {
                ApplyState(state, force);
            }
        }

        private void ApplyState(ActiveWallpaperState state, bool force)
        {
            string sig = state.Mode + "|" + state.MediaPath + "|" + (state.AccentHex ?? "");
            if (!force && sig == _lastSignature) return;
            _lastSignature = sig;
            CurrentWallpaper = state;
            RaiseWallpaperChanged(state);
        }

        private void RaiseWallpaperChanged(ActiveWallpaperState state)
        {
            Action<ActiveWallpaperState> handler = WallpaperChanged;
            if (handler != null)
            {
                handler(state);
            }
        }

        private ActiveWallpaperState LoadFromProjectDir(string projectDir, string mode, bool syncAccent)
        {
            return LoadFromProjectDir(projectDir, mode, syncAccent, true);
        }

        private ActiveWallpaperState LoadFromProjectDir(string projectDir, string mode, bool syncAccent, bool extractSceneHd)
        {
            SubscribedWallpaper item = ParseProjectFolder(projectDir, "workshop");
            if (item == null) return null;

            string mediaPath = item.MediaPath;
            string mediaKind = item.MediaKind;

            // 对 Scene 类型壁纸自动从 scene.pkg 提取 2K/4K 高清主背景原图，彻底告别 224x224 低清缩略图发糊
            if (extractSceneHd && item.WallpaperType == "scene" && mediaKind != "video")
            {
                string hd = ScenePkgExtractor.TryExtractHdBackground(item.ProjectDir, item.Id);
                if (!string.IsNullOrEmpty(hd) && File.Exists(hd))
                {
                    mediaPath = hd;
                    mediaKind = "image";
                }
            }

            return new ActiveWallpaperState
            {
                Id = item.Id,
                Title = item.Title,
                WallpaperType = item.WallpaperType,
                MediaKind = mediaKind,
                MediaPath = mediaPath,
                PreviewPath = item.PreviewPath,
                ProjectDir = item.ProjectDir,
                Mode = mode,
                HasAccent = syncAccent && item.HasAccent,
                AccentHex = syncAccent ? item.AccentHex : "#9ba4f8",
                AccentR = item.AccentR,
                AccentG = item.AccentG,
                AccentB = item.AccentB
            };
        }

        private SubscribedWallpaper ParseProjectFolder(string projectDir, string source)
        {
            string projectJson = Path.Combine(projectDir, "project.json");
            if (!File.Exists(projectJson)) return null;

            Dictionary<string, object> dict = ReadJsonObjectWithRetry(projectJson, 1);
            if (dict == null) return null;

            string folderId = Path.GetFileName(projectDir);
            string title = GetString(dict, "title");
            if (string.IsNullOrEmpty(title)) title = folderId;
            string wpType = (GetString(dict, "type") ?? "").ToLowerInvariant();
            string fileField = GetString(dict, "file");
            string previewField = GetString(dict, "preview");

            // 解析缩略图路径
            string previewPath = null;
            if (!string.IsNullOrEmpty(previewField))
            {
                string p = SafeCombine(projectDir, previewField);
                if (File.Exists(p) && ImageExts.Contains(Path.GetExtension(p)))
                {
                    previewPath = p;
                }
            }
            if (string.IsNullOrEmpty(previewPath))
            {
                string[] fallbacks = new string[] { "preview.gif", "preview.webp", "preview.jpg", "preview.png" };
                for (int i = 0; i < fallbacks.Length; i++)
                {
                    string p = Path.Combine(projectDir, fallbacks[i]);
                    if (File.Exists(p))
                    {
                        previewPath = p;
                        break;
                    }
                }
            }

            // 解析播放媒体路径：优先视频/静图 file，scene/web 优雅回退 preview
            string mediaPath = null;
            string mediaKind = null;
            if (!string.IsNullOrEmpty(fileField))
            {
                string cand = SafeCombine(projectDir, fileField);
                if (File.Exists(cand))
                {
                    string ext = Path.GetExtension(cand);
                    if (VideoExts.Contains(ext))
                    {
                        mediaPath = cand;
                        mediaKind = "video";
                    }
                    else if (ImageExts.Contains(ext))
                    {
                        mediaPath = cand;
                        mediaKind = "image";
                        if (string.IsNullOrEmpty(previewPath)) previewPath = cand;
                    }
                }
            }

            if (string.IsNullOrEmpty(mediaPath) && !string.IsNullOrEmpty(previewPath))
            {
                mediaPath = previewPath;
                mediaKind = "image";
            }

            if (string.IsNullOrEmpty(mediaPath)) return null;

            // 提取 schemecolor 主色调
            string schemeRaw = ExtractSchemeColorRaw(dict);
            int r = 155, g = 164, b = 248;
            string hex = "#9ba4f8";
            bool hasAccent = TryParseSchemeColor(schemeRaw, out r, out g, out b, out hex);

            // 提取标签
            string tagsText = ExtractTagsText(dict);

            long ticks = 0;
            try { ticks = File.GetLastWriteTimeUtc(projectJson).Ticks; } catch { }

            return new SubscribedWallpaper
            {
                Id = folderId,
                Title = title.Trim(),
                Source = source,
                WallpaperType = string.IsNullOrEmpty(wpType) ? mediaKind : wpType,
                MediaKind = mediaKind,
                MediaPath = mediaPath,
                PreviewPath = previewPath ?? "",
                ProjectDir = projectDir,
                AccentHex = hex,
                AccentR = r,
                AccentG = g,
                AccentB = b,
                HasAccent = hasAccent,
                TagsText = tagsText,
                UpdatedAtTicks = ticks
            };
        }

        private string ExtractActiveProjectJsonPath(Dictionary<string, object> configObj, string weRootDir)
        {
            string username = Environment.UserName ?? "";
            List<string> keys = new List<string>();
            foreach (string k in configObj.Keys)
            {
                if (k.Equals(username, StringComparison.OrdinalIgnoreCase))
                {
                    keys.Insert(0, k);
                }
                else
                {
                    keys.Add(k);
                }
            }

            for (int i = 0; i < keys.Count; i++)
            {
                Dictionary<string, object> sec = configObj[keys[i]] as Dictionary<string, object>;
                if (sec == null) continue;
                Dictionary<string, object> general = sec.ContainsKey("general") ? sec["general"] as Dictionary<string, object> : null;
                if (general == null) continue;
                Dictionary<string, object> wpCfg = general.ContainsKey("wallpaperconfig") ? general["wallpaperconfig"] as Dictionary<string, object> : null;
                if (wpCfg == null) continue;
                Dictionary<string, object> selected = wpCfg.ContainsKey("selectedwallpapers") ? wpCfg["selectedwallpapers"] as Dictionary<string, object> : null;
                if (selected == null || selected.Count == 0) continue;

                string chosenMonitor = null;
                foreach (string mk in selected.Keys)
                {
                    if (mk.IndexOf("Monitor0", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        mk.IndexOf("DISPLAY1", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        chosenMonitor = mk;
                        break;
                    }
                    if (chosenMonitor == null) chosenMonitor = mk;
                }

                if (chosenMonitor == null) continue;
                object entry = selected[chosenMonitor];
                string fileField = entry as string;
                if (fileField == null)
                {
                    Dictionary<string, object> entryDict = entry as Dictionary<string, object>;
                    if (entryDict != null) fileField = GetString(entryDict, "file");
                }
                if (string.IsNullOrEmpty(fileField)) continue;

                string norm = fileField.Replace('/', Path.DirectorySeparatorChar);
                if (Path.IsPathRooted(norm) && File.Exists(norm)) return norm;

                string rel = SafeCombine(weRootDir, norm);
                if (File.Exists(rel)) return rel;
            }
            return null;
        }

        private List<string> DetectAllSteamLibraries()
        {
            List<string> libs = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string> addSteamRoot = delegate(string root)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
                string norm = Path.GetFullPath(root);
                if (seen.Add(norm)) libs.Add(norm);

                string vdf = Path.Combine(norm, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(vdf)) return;
                try
                {
                    string text = File.ReadAllText(vdf, Encoding.UTF8);
                    MatchCollection matches = Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                    for (int i = 0; i < matches.Count; i++)
                    {
                        string p = matches[i].Groups[1].Value.Replace("\\\\", "\\");
                        if (Directory.Exists(p))
                        {
                            string fp = Path.GetFullPath(p);
                            if (seen.Add(fp)) libs.Add(fp);
                        }
                    }
                }
                catch { }
            };

            // 1. 注册表 HKCU\Software\Valve\Steam\SteamPath
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    if (key != null)
                    {
                        string sp = key.GetValue("SteamPath") as string;
                        if (!string.IsNullOrEmpty(sp))
                        {
                            addSteamRoot(sp.Replace('/', Path.DirectorySeparatorChar));
                        }
                    }
                }
            }
            catch { }

            // 2. 常见盘符兜底
            string[] drives = new string[] { "C:", "D:", "E:", "F:", "G:" };
            string[] subs = new string[] { @"Program Files (x86)\Steam", @"Program Files\Steam", "Steam", "SteamLibrary", @"Games\Steam" };
            for (int i = 0; i < drives.Length; i++)
            {
                for (int j = 0; j < subs.Length; j++)
                {
                    addSteamRoot(drives[i] + "\\" + subs[j]);
                }
            }

            return libs;
        }

        private string DetectWallpaperEngineDir(string manual)
        {
            if (!string.IsNullOrEmpty(manual) && File.Exists(Path.Combine(manual, "config.json")))
            {
                return manual;
            }
            List<string> libs = DetectAllSteamLibraries();
            for (int i = 0; i < libs.Count; i++)
            {
                string cand = Path.Combine(libs[i], "steamapps", "common", "wallpaper_engine");
                if (File.Exists(Path.Combine(cand, "config.json")))
                {
                    return cand;
                }
            }
            return null;
        }

        private List<string> DetectWorkshopDirs(string manual, string weDir)
        {
            List<string> list = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> addDir = delegate(string d)
            {
                if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) return;
                string fp = Path.GetFullPath(d);
                if (seen.Add(fp)) list.Add(fp);
            };

            if (!string.IsNullOrEmpty(manual))
            {
                addDir(manual);
                addDir(Path.Combine(manual, "431960"));
            }
            if (!string.IsNullOrEmpty(weDir))
            {
                addDir(Path.GetFullPath(Path.Combine(weDir, "..", "..", "workshop", "content", "431960")));
            }
            List<string> libs = DetectAllSteamLibraries();
            for (int i = 0; i < libs.Count; i++)
            {
                addDir(Path.Combine(libs[i], "steamapps", "workshop", "content", "431960"));
            }
            return list;
        }

        private static Dictionary<string, object> ReadJsonObjectWithRetry(string path, int retries)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 16 * 1024 * 1024;
            for (int i = 0; i <= retries; i++)
            {
                try
                {
                    string raw = File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF');
                    return ser.DeserializeObject(raw) as Dictionary<string, object>;
                }
                catch
                {
                    if (i < retries) Thread.Sleep(180);
                }
            }
            return null;
        }

        private static string GetString(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return null;
            return dict[key] as string;
        }

        private static string ExtractSchemeColorRaw(Dictionary<string, object> dict)
        {
            Dictionary<string, object> gen = dict.ContainsKey("general") ? dict["general"] as Dictionary<string, object> : null;
            if (gen != null && gen.ContainsKey("properties"))
            {
                Dictionary<string, object> props = gen["properties"] as Dictionary<string, object>;
                if (props != null && props.ContainsKey("schemecolor"))
                {
                    Dictionary<string, object> sc = props["schemecolor"] as Dictionary<string, object>;
                    if (sc != null)
                    {
                        string v = GetString(sc, "value");
                        if (!string.IsNullOrEmpty(v)) return v;
                    }
                }
            }
            return GetString(dict, "schemecolor");
        }

        private static string ExtractTagsText(Dictionary<string, object> dict)
        {
            if (!dict.ContainsKey("tags")) return "";
            object[] arr = dict["tags"] as object[];
            if (arr == null || arr.Length == 0) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < arr.Length; i++)
            {
                string s = arr[i] as string;
                if (!string.IsNullOrEmpty(s))
                {
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(s);
                }
            }
            return sb.ToString();
        }

        private static bool TryParseSchemeColor(string raw, out int r, out int g, out int b, out string hex)
        {
            r = 155; g = 164; b = 248; hex = "#9ba4f8";
            if (string.IsNullOrEmpty(raw)) return false;

            string[] parts = raw.Trim().Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return false;

            double dr, dg, db;
            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out dr)) return false;
            if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out dg)) return false;
            if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out db)) return false;

            double scale = (dr <= 1.0 && dg <= 1.0 && db <= 1.0) ? 255.0 : 1.0;
            r = ClampByte((int)Math.Round(dr * scale));
            g = ClampByte((int)Math.Round(dg * scale));
            b = ClampByte((int)Math.Round(db * scale));

            double luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            if (luma < 75.0)
            {
                if (luma < 12.0)
                {
                    r = ClampByte(r * 4 + 110);
                    g = ClampByte(g * 4 + 118);
                    b = ClampByte(b * 4 + 165);
                }
                else
                {
                    double boost = Math.Min(2.4, 95.0 / luma);
                    r = ClampByte((int)Math.Round(r * boost + 14));
                    g = ClampByte((int)Math.Round(g * boost + 14));
                    b = ClampByte((int)Math.Round(b * boost + 18));
                }
            }

            hex = string.Format("#{0:x2}{1:x2}{2:x2}", r, g, b);
            return true;
        }

        private static int ClampByte(int v)
        {
            return v < 0 ? 0 : (v > 255 ? 255 : v);
        }

        private static string SafeCombine(string baseDir, string sub)
        {
            try { return Path.GetFullPath(Path.Combine(baseDir, sub)); }
            catch { return ""; }
        }

        public void StopWatching()
        {
            if (_debounceTimer != null)
            {
                _debounceTimer.Dispose();
                _debounceTimer = null;
            }
            if (_watcher != null)
            {
                try
                {
                    _watcher.EnableRaisingEvents = false;
                    _watcher.Dispose();
                }
                catch { }
                _watcher = null;
            }
        }

        public void Dispose()
        {
            StopWatching();
        }
    }
}
