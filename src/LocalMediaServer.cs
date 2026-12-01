using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace AntigravityDesktopBeautify
{
    /// <summary>
    /// 本地 127.0.0.1 媒体流与 UI 托管服务器：
    /// - 严格仅绑定本机回环地址 127.0.0.1
    /// - 支持 HTTP 206 Partial Content Range 分段流，确保大体积 MP4 / WebM 壁纸丝滑循环播放
    /// - 白名单路由注册（按 ID 映射缩略图与当前背景/开屏文件），杜绝任意本地路径遍历读取
    /// </summary>
    public class LocalMediaServer : IDisposable
    {
        private HttpListener _listener;
        private Thread _worker;
        private volatile bool _running;
        private readonly object _lock = new object();

        private string _uiDir;
        private string _bgMediaPath;
        private string _bootMediaPath;
        private string _bootAudioPath;
        private readonly Dictionary<string, string> _thumbAllowlist = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public int Port { get; private set; }
        public string BaseUrl { get { return "http://127.0.0.1:" + Port; } }

        public LocalMediaServer(string uiDir)
        {
            _uiDir = uiDir;
        }

        public void Start()
        {
            if (_running) return;
            Port = FindFreeLoopbackPort();
            _listener = new HttpListener();
            _listener.Prefixes.Add(BaseUrl + "/");
            _listener.Start();
            _running = true;

            _worker = new Thread(ListenLoop);
            _worker.IsBackground = true;
            _worker.Start();
        }

        public void SetActiveMedia(string bgPath, string bootPath, string bootAudioPath)
        {
            lock (_lock)
            {
                _bgMediaPath = bgPath;
                _bootMediaPath = bootPath;
                _bootAudioPath = bootAudioPath;
            }
        }

        public void RegisterThumbnails(List<SubscribedWallpaper> items)
        {
            lock (_lock)
            {
                _thumbAllowlist.Clear();
                if (items == null) return;
                for (int i = 0; i < items.Count; i++)
                {
                    SubscribedWallpaper it = items[i];
                    if (!string.IsNullOrEmpty(it.Id) && !string.IsNullOrEmpty(it.PreviewPath))
                    {
                        _thumbAllowlist[it.Id] = it.PreviewPath;
                    }
                }
            }
        }

        private void ListenLoop()
        {
            while (_running)
            {
                try
                {
                    HttpListenerContext ctx = _listener.GetContext();
                    ThreadPool.QueueUserWorkItem(HandleContextSafe, ctx);
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private void HandleContextSafe(object state)
        {
            HttpListenerContext ctx = (HttpListenerContext)state;
            try
            {
                HandleRequest(ctx);
            }
            catch
            {
                try { ctx.Response.Abort(); } catch { }
            }
        }

        private void HandleRequest(HttpListenerContext ctx)
        {
            HttpListenerRequest req = ctx.Request;
            HttpListenerResponse res = ctx.Response;
            res.AddHeader("Access-Control-Allow-Origin", "*");
            res.AddHeader("Cache-Control", "no-store");

            string path = (req.Url != null ? req.Url.AbsolutePath : "/").ToLowerInvariant();

            if (path == "/ui/overlay.html")
            {
                ServeFile(Path.Combine(_uiDir, "overlay.html"), req, res, false);
                return;
            }
            if (path == "/ui/prism-dock.html")
            {
                ServeFile(Path.Combine(_uiDir, "prism-dock.html"), req, res, false);
                return;
            }
            if (path == "/media/background")
            {
                string file;
                lock (_lock) { file = _bgMediaPath; }
                ServeFile(file, req, res, true);
                return;
            }
            if (path == "/media/boot")
            {
                string file;
                lock (_lock) { file = _bootMediaPath; }
                ServeFile(file, req, res, true);
                return;
            }
            if (path == "/media/boot-audio")
            {
                string file;
                lock (_lock) { file = _bootAudioPath; }
                ServeFile(file, req, res, true);
                return;
            }
            if (path.StartsWith("/thumb/"))
            {
                string id = Uri.UnescapeDataString(req.Url.AbsolutePath.Substring("/thumb/".Length));
                string thumbPath = null;
                lock (_lock)
                {
                    _thumbAllowlist.TryGetValue(id, out thumbPath);
                }
                ServeFile(thumbPath, req, res, false);
                return;
            }

            res.StatusCode = 404;
            res.Close();
        }

        private void ServeFile(string filePath, HttpListenerRequest req, HttpListenerResponse res, bool supportRange)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                res.StatusCode = 404;
                res.Close();
                return;
            }

            FileInfo fi = new FileInfo(filePath);
            long totalLen = fi.Length;
            res.ContentType = GetMimeType(filePath);
            res.AddHeader("Accept-Ranges", "bytes");

            long start = 0;
            long end = totalLen - 1;
            bool isPartial = false;

            string rangeHeader = req.Headers["Range"];
            if (supportRange && !string.IsNullOrEmpty(rangeHeader) && rangeHeader.StartsWith("bytes="))
            {
                string spec = rangeHeader.Substring(6).Trim();
                int dash = spec.IndexOf('-');
                if (dash >= 0)
                {
                    string s1 = spec.Substring(0, dash).Trim();
                    string s2 = spec.Substring(dash + 1).Trim();
                    long parsedStart;
                    long parsedEnd;
                    if (!string.IsNullOrEmpty(s1) && long.TryParse(s1, out parsedStart))
                    {
                        start = parsedStart;
                    }
                    if (!string.IsNullOrEmpty(s2) && long.TryParse(s2, out parsedEnd))
                    {
                        end = Math.Min(parsedEnd, totalLen - 1);
                    }
                    if (start < 0 || start >= totalLen || start > end)
                    {
                        res.StatusCode = 416;
                        res.AddHeader("Content-Range", "bytes */" + totalLen);
                        res.Close();
                        return;
                    }
                    isPartial = true;
                }
            }

            long contentLen = (end - start) + 1;
            res.StatusCode = isPartial ? 206 : 200;
            if (isPartial)
            {
                res.AddHeader("Content-Range", string.Format("bytes {0}-{1}/{2}", start, end, totalLen));
            }
            res.ContentLength64 = contentLen;

            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                fs.Seek(start, SeekOrigin.Begin);
                byte[] buffer = new byte[65536];
                long remaining = contentLen;
                while (remaining > 0)
                {
                    int toRead = (int)Math.Min(buffer.Length, remaining);
                    int read = fs.Read(buffer, 0, toRead);
                    if (read <= 0) break;
                    res.OutputStream.Write(buffer, 0, read);
                    remaining -= read;
                }
            }
            res.OutputStream.Close();
        }

        public static string GetMimeType(string filePath)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            switch (ext)
            {
                case ".mp4":
                case ".m4v": return "video/mp4";
                case ".webm": return "video/webm";
                case ".mov": return "video/quicktime";
                case ".ogv": return "video/ogg";
                case ".gif": return "image/gif";
                case ".webp": return "image/webp";
                case ".png": return "image/png";
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".svg": return "image/svg+xml";
                case ".mp3": return "audio/mpeg";
                case ".wav": return "audio/wav";
                case ".ogg": return "audio/ogg";
                case ".html":
                case ".htm": return "text/html; charset=utf-8";
                case ".css": return "text/css; charset=utf-8";
                case ".js": return "application/javascript; charset=utf-8";
                default: return "application/octet-stream";
            }
        }

        private static int FindFreeLoopbackPort()
        {
            TcpListener tl = new TcpListener(IPAddress.Loopback, 0);
            tl.Start();
            int port = ((IPEndPoint)tl.LocalEndpoint).Port;
            tl.Stop();
            return port;
        }

        public void Dispose()
        {
            _running = false;
            try
            {
                if (_listener != null)
                {
                    _listener.Stop();
                    _listener.Close();
                }
            }
            catch { }
        }
    }
}
