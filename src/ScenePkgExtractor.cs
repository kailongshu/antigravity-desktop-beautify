using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AntigravityDesktopBeautify
{
    /// <summary>
    /// 纯 C# 零依赖 Wallpaper Engine scene.pkg 高清原图提取器：
    /// - 解决 Scene 类型壁纸默认 preview.jpg / preview.gif 仅 192x192 ~ 512x512 拉伸发糊的问题
    /// - 直接解析 scene.pkg (PKGV****) 内的高清主背景纹理 (TEXV0005 / TEXI0001 / TEXB0001~0004)
    /// - 完整支持：原始 JPEG / PNG / GIF / BMP、LZ4 压缩块解压、RGBA8888 / DXT1 / DXT3 / DXT5 纹理硬解码
    /// - 智能过滤遮罩/粒子/法线/纯前景图，自动挑选主背景大图，并缓存为最高 2560px 高清 JPEG 供秒开复用
    /// </summary>
    public static class ScenePkgExtractor
    {
        private class PkgEntry
        {
            public string Name;
            public int Offset;
            public int Length;
        }

        private class TexCandidate
        {
            public PkgEntry Entry;
            public int Format;
            public int FreeImageFormat;
            public int ImgWidth;
            public int ImgHeight;
            public int MipWidth;
            public int MipHeight;
            public bool IsLz4;
            public int DecompressedSize;
            public int ByteCount;
            public long DataFileOffset;
            public double Score;
        }

        public static string GetCacheDir()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AntigravityDesktopBeautify",
                "SceneHdCache"
            );
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            return dir;
        }

        /// <summary>
        /// 为指定的 scene 壁纸目录按需提取高清背景图（优先命中本地磁盘缓存）。
        /// 提取失败时返回 null，由调用方平滑回退 preview。
        /// </summary>
        public static string TryExtractHdBackground(string projectDir, string wallpaperId)
        {
            if (string.IsNullOrEmpty(projectDir) || string.IsNullOrEmpty(wallpaperId))
            {
                return null;
            }

            string pkgPath = Path.Combine(projectDir, "scene.pkg");
            if (!File.Exists(pkgPath))
            {
                return null;
            }

            string cacheFile = Path.Combine(GetCacheDir(), wallpaperId + ".jpg");
            try
            {
                if (File.Exists(cacheFile) && new FileInfo(cacheFile).Length > 10240)
                {
                    if (File.GetLastWriteTimeUtc(cacheFile) >= File.GetLastWriteTimeUtc(pkgPath))
                    {
                        return cacheFile;
                    }
                }
            }
            catch { }

            try
            {
                using (FileStream fs = new FileStream(pkgPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (BinaryReader br = new BinaryReader(fs, Encoding.UTF8, true))
                {
                    int verLen = br.ReadInt32();
                    if (verLen <= 0 || verLen > 64) return null;
                    string ver = Encoding.ASCII.GetString(br.ReadBytes(verLen));
                    if (!ver.StartsWith("PKGV", StringComparison.Ordinal)) return null;

                    int entryCount = br.ReadInt32();
                    if (entryCount <= 0 || entryCount > 20000) return null;

                    List<PkgEntry> entries = new List<PkgEntry>(entryCount);
                    for (int i = 0; i < entryCount; i++)
                    {
                        int nLen = br.ReadInt32();
                        if (nLen <= 0 || nLen > 1024) return null;
                        string name = Encoding.UTF8.GetString(br.ReadBytes(nLen));
                        int off = br.ReadInt32();
                        int len = br.ReadInt32();
                        entries.Add(new PkgEntry { Name = name, Offset = off, Length = len });
                    }

                    long dataStart = fs.Position;
                    List<TexCandidate> candidates = new List<TexCandidate>();

                    for (int i = 0; i < entries.Count; i++)
                    {
                        PkgEntry ent = entries[i];
                        if (!ent.Name.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)) continue;
                        if (ent.Length < 80) continue;
                        if (IsExcludedTextureName(ent.Name)) continue;

                        TexCandidate cand = TryInspectTexHeader(fs, br, dataStart + ent.Offset, ent);
                        if (cand != null)
                        {
                            candidates.Add(cand);
                        }
                    }

                    if (candidates.Count == 0) return null;

                    candidates.Sort(delegate(TexCandidate a, TexCandidate b)
                    {
                        return b.Score.CompareTo(a.Score);
                    });

                    // 按得分从高到低尝试解码，直到成功生成高清图
                    for (int i = 0; i < Math.Min(4, candidates.Count); i++)
                    {
                        if (TryDecodeCandidateToJpeg(fs, br, candidates[i], cacheFile))
                        {
                            return cacheFile;
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        private static bool IsExcludedTextureName(string rawName)
        {
            string lower = rawName.Replace('\\', '/').ToLowerInvariant();
            if (lower.Contains("/masks/") || lower.Contains("/effects/") || lower.Contains("/particle/") || lower.Contains("/particles/"))
                return true;
            if (lower.Contains("materials/workshop/") || lower.Contains("materials/presets/"))
                return true;

            string file = Path.GetFileNameWithoutExtension(lower);
            if (file.EndsWith("_mask") || file.EndsWith("_depth") || file.EndsWith("_normal") ||
                file.EndsWith("_normals") || file.Contains("opacitymap") || file.Contains("waterripple") ||
                file.Contains("particle") || file.Contains("bokeh") || file.Contains("spark"))
                return true;

            return false;
        }

        private static TexCandidate TryInspectTexHeader(FileStream fs, BinaryReader br, long texOffset, PkgEntry entry)
        {
            try
            {
                fs.Position = texOffset;
                string m1 = ReadFixedMagic(br, 9);
                if (!m1.StartsWith("TEXV", StringComparison.Ordinal)) return null;
                string m2 = ReadFixedMagic(br, 9);
                if (!m2.StartsWith("TEXI", StringComparison.Ordinal)) return null;

                int format = br.ReadInt32();
                int flags = br.ReadInt32();
                int texW = br.ReadInt32();
                int texH = br.ReadInt32();
                int imgW = br.ReadInt32();
                int imgH = br.ReadInt32();
                int unk = br.ReadInt32();

                string m3 = ReadFixedMagic(br, 9);
                if (!m3.StartsWith("TEXB", StringComparison.Ordinal)) return null;

                int imageCount = br.ReadInt32();
                if (imageCount <= 0) return null;

                int fif = -1;
                if (m3 == "TEXB0003" || m3 == "TEXB0004")
                {
                    fif = br.ReadInt32();
                }
                if (m3 == "TEXB0004")
                {
                    int isVideo = br.ReadInt32();
                    if (isVideo != 0 && fif < 0) return null;
                }

                int mipCount = br.ReadInt32();
                if (mipCount <= 0) return null;

                int mipW = br.ReadInt32();
                int mipH = br.ReadInt32();

                bool isLz4 = false;
                int decSize = 0;
                if (m3 != "TEXB0001")
                {
                    isLz4 = br.ReadInt32() == 1;
                    decSize = br.ReadInt32();
                }

                int byteCount = br.ReadInt32();
                long payloadOffset = fs.Position;

                if (imgW < 400 || imgH < 300 || byteCount <= 128 || byteCount > 80 * 1024 * 1024)
                {
                    return null;
                }

                // 综合分辨率、横屏画幅比例、文件名特征计算主背景得分
                double pixels = (double)imgW * (double)imgH;
                double aspect = (double)imgW / Math.Max(1.0, (double)imgH);
                double score = Math.Min(pixels / (1920.0 * 1080.0), 8.0) * 100.0;

                // 优先标准宽屏背景（1.4 ~ 2.5 比例）
                if (aspect >= 1.35 && aspect <= 2.55) score += 140.0;
                else if (aspect < 0.7 || aspect > 3.2) score -= 120.0;

                // 原始 JPEG / PNG 编码质量最好且解码最快
                if (fif == 2 || fif == 13) score += 60.0;

                string lowerFile = Path.GetFileNameWithoutExtension(entry.Name).ToLowerInvariant();
                if (lowerFile.Contains("bg") || lowerFile.Contains("background") || lowerFile.Contains("wallpaper"))
                    score += 55.0;
                if (lowerFile.EndsWith("_fg") || lowerFile.Contains("eyes") || lowerFile.Contains("hair") || lowerFile.Contains("arm"))
                    score -= 110.0;
                // 避免 1 通道 R8 / 2 通道 RG88 灰度遮罩图
                if (fif < 0 && (format == 8 || format == 9))
                    score -= 300.0;

                return new TexCandidate
                {
                    Entry = entry,
                    Format = format,
                    FreeImageFormat = fif,
                    ImgWidth = imgW,
                    ImgHeight = imgH,
                    MipWidth = mipW,
                    MipHeight = mipH,
                    IsLz4 = isLz4,
                    DecompressedSize = decSize,
                    ByteCount = byteCount,
                    DataFileOffset = payloadOffset,
                    Score = score
                };
            }
            catch
            {
                return null;
            }
        }

        private static bool TryDecodeCandidateToJpeg(FileStream fs, BinaryReader br, TexCandidate c, string outputJpgPath)
        {
            try
            {
                fs.Position = c.DataFileOffset;
                byte[] raw = br.ReadBytes(c.ByteCount);
                if (raw.Length != c.ByteCount) return false;

                if (c.IsLz4)
                {
                    if (c.DecompressedSize <= 0 || c.DecompressedSize > 160 * 1024 * 1024) return false;
                    raw = DecompressLz4Block(raw, c.DecompressedSize);
                    if (raw == null) return false;
                }

                // 情况 A：内嵌标准图像文件（JPEG / PNG / GIF / BMP）
                if (c.FreeImageFormat == 2 || c.FreeImageFormat == 13 || c.FreeImageFormat == 18 || c.FreeImageFormat == 0 || LooksLikeStandardImage(raw))
                {
                    using (MemoryStream ms = new MemoryStream(raw))
                    using (Image img = Image.FromStream(ms, false, false))
                    {
                        SaveResizedHighQualityJpeg(img, outputJpgPath, 2560);
                        return File.Exists(outputJpgPath);
                    }
                }

                // 情况 B：原始 RGBA8888 / DXT1 / DXT3 / DXT5 纹理像素解码
                byte[] bgra = null;
                if (c.Format == 0) // RGBA8888
                {
                    bgra = DecodeRgba8888ToBgra(raw, c.MipWidth, c.MipHeight);
                }
                else if (c.Format == 7) // DXT1
                {
                    bgra = DecodeDxt1ToBgra(raw, c.MipWidth, c.MipHeight);
                }
                else if (c.Format == 6) // DXT3
                {
                    bgra = DecodeDxt3ToBgra(raw, c.MipWidth, c.MipHeight);
                }
                else if (c.Format == 4) // DXT5
                {
                    bgra = DecodeDxt5ToBgra(raw, c.MipWidth, c.MipHeight);
                }

                if (bgra == null) return false;

                int cropW = Math.Min(c.ImgWidth, c.MipWidth);
                int cropH = Math.Min(c.ImgHeight, c.MipHeight);
                if (cropW <= 0 || cropH <= 0) return false;

                using (Bitmap fullBmp = new Bitmap(c.MipWidth, c.MipHeight, PixelFormat.Format32bppArgb))
                {
                    BitmapData bd = fullBmp.LockBits(
                        new Rectangle(0, 0, c.MipWidth, c.MipHeight),
                        ImageLockMode.WriteOnly,
                        PixelFormat.Format32bppArgb
                    );
                    try
                    {
                        Marshal.Copy(bgra, 0, bd.Scan0, bgra.Length);
                    }
                    finally
                    {
                        fullBmp.UnlockBits(bd);
                    }

                    if (cropW != c.MipWidth || cropH != c.MipHeight)
                    {
                        using (Bitmap cropped = fullBmp.Clone(new Rectangle(0, 0, cropW, cropH), PixelFormat.Format32bppArgb))
                        {
                            SaveResizedHighQualityJpeg(cropped, outputJpgPath, 2560);
                        }
                    }
                    else
                    {
                        SaveResizedHighQualityJpeg(fullBmp, outputJpgPath, 2560);
                    }
                    return File.Exists(outputJpgPath);
                }
            }
            catch
            {
                return false;
            }
        }

        private static void SaveResizedHighQualityJpeg(Image src, string outputPath, int maxDim)
        {
            int dstW = src.Width;
            int dstH = src.Height;
            if (dstW > maxDim || dstH > maxDim)
            {
                double scale = Math.Min((double)maxDim / dstW, (double)maxDim / dstH);
                dstW = Math.Max(1, (int)Math.Round(dstW * scale));
                dstH = Math.Max(1, (int)Math.Round(dstH * scale));
            }

            using (Bitmap dst = new Bitmap(dstW, dstH, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(dst))
                {
                    g.Clear(Color.FromArgb(11, 12, 21));
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, 0, 0, dstW, dstH);
                }

                ImageCodecInfo jpgCodec = GetJpegCodec();
                if (jpgCodec != null)
                {
                    using (EncoderParameters ep = new EncoderParameters(1))
                    {
                        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
                        dst.Save(outputPath, jpgCodec, ep);
                    }
                }
                else
                {
                    dst.Save(outputPath, ImageFormat.Jpeg);
                }
            }
        }

        private static ImageCodecInfo GetJpegCodec()
        {
            ImageCodecInfo[] codecs = ImageCodecInfo.GetImageEncoders();
            for (int i = 0; i < codecs.Length; i++)
            {
                if (codecs[i].FormatID == ImageFormat.Jpeg.Guid) return codecs[i];
            }
            return null;
        }

        private static bool LooksLikeStandardImage(byte[] data)
        {
            if (data == null || data.Length < 12) return false;
            // PNG
            if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) return true;
            // JPEG
            if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return true;
            // GIF
            if (data[0] == 0x47 && data[1] == 0x49 && data[2] == 0x46) return true;
            // BMP
            if (data[0] == 0x42 && data[1] == 0x4D) return true;
            return false;
        }

        private static string ReadFixedMagic(BinaryReader br, int len)
        {
            byte[] bytes = br.ReadBytes(len);
            return Encoding.ASCII.GetString(bytes).TrimEnd('\0');
        }

        /// <summary>
        /// 标准 LZ4 Raw Block 纯 C# 解压算法
        /// </summary>
        private static byte[] DecompressLz4Block(byte[] src, int expectedLen)
        {
            byte[] dst = new byte[expectedLen];
            int sp = 0;
            int dp = 0;
            int srcLen = src.Length;

            while (sp < srcLen)
            {
                int token = src[sp++];
                int litLen = token >> 4;
                if (litLen == 15)
                {
                    while (sp < srcLen)
                    {
                        int add = src[sp++];
                        litLen += add;
                        if (add != 255) break;
                    }
                }

                if (sp + litLen > srcLen || dp + litLen > expectedLen) return null;
                Buffer.BlockCopy(src, sp, dst, dp, litLen);
                sp += litLen;
                dp += litLen;

                if (sp >= srcLen) break;
                if (sp + 2 > srcLen) return null;

                int offset = src[sp] | (src[sp + 1] << 8);
                sp += 2;
                if (offset <= 0 || offset > dp) return null;

                int matchLen = (token & 0x0F) + 4;
                if ((token & 0x0F) == 15)
                {
                    while (sp < srcLen)
                    {
                        int add = src[sp++];
                        matchLen += add;
                        if (add != 255) break;
                    }
                }

                if (dp + matchLen > expectedLen) return null;
                int matchPos = dp - offset;
                for (int i = 0; i < matchLen; i++)
                {
                    dst[dp++] = dst[matchPos++];
                }
            }
            return dst;
        }

        private static byte[] DecodeRgba8888ToBgra(byte[] src, int w, int h)
        {
            int needed = w * h * 4;
            if (src.Length < needed) return null;
            byte[] dst = new byte[needed];
            for (int i = 0; i < needed; i += 4)
            {
                dst[i] = src[i + 2];     // B
                dst[i + 1] = src[i + 1]; // G
                dst[i + 2] = src[i];     // R
                dst[i + 3] = src[i + 3]; // A
            }
            return dst;
        }

        private static byte[] DecodeDxt1ToBgra(byte[] src, int w, int h)
        {
            int bw = (w + 3) / 4;
            int bh = (h + 3) / 4;
            if (src.Length < bw * bh * 8) return null;

            byte[] dst = new byte[w * h * 4];
            byte[] cr = new byte[4];
            byte[] cg = new byte[4];
            byte[] cb = new byte[4];
            byte[] ca = new byte[4];

            int pos = 0;
            for (int by = 0; by < bh; by++)
            {
                for (int bx = 0; bx < bw; bx++)
                {
                    ushort c0 = (ushort)(src[pos] | (src[pos + 1] << 8));
                    ushort c1 = (ushort)(src[pos + 2] | (src[pos + 3] << 8));
                    uint bits = (uint)(src[pos + 4] | (src[pos + 5] << 8) | (src[pos + 6] << 16) | (src[pos + 7] << 24));
                    pos += 8;

                    UnpackRgb565(c0, out cr[0], out cg[0], out cb[0]);
                    UnpackRgb565(c1, out cr[1], out cg[1], out cb[1]);
                    ca[0] = 255; ca[1] = 255; ca[2] = 255;

                    if (c0 > c1)
                    {
                        cr[2] = (byte)((2 * cr[0] + cr[1]) / 3);
                        cg[2] = (byte)((2 * cg[0] + cg[1]) / 3);
                        cb[2] = (byte)((2 * cb[0] + cb[1]) / 3);
                        cr[3] = (byte)((cr[0] + 2 * cr[1]) / 3);
                        cg[3] = (byte)((cg[0] + 2 * cg[1]) / 3);
                        cb[3] = (byte)((cb[0] + 2 * cb[1]) / 3);
                        ca[3] = 255;
                    }
                    else
                    {
                        cr[2] = (byte)((cr[0] + cr[1]) / 2);
                        cg[2] = (byte)((cg[0] + cg[1]) / 2);
                        cb[2] = (byte)((cb[0] + cb[1]) / 2);
                        cr[3] = 0; cg[3] = 0; cb[3] = 0; ca[3] = 0;
                    }

                    for (int py = 0; py < 4; py++)
                    {
                        int y = by * 4 + py;
                        for (int px = 0; px < 4; px++)
                        {
                            int idx = (int)((bits >> ((py * 4 + px) * 2)) & 0x3);
                            int x = bx * 4 + px;
                            if (x < w && y < h)
                            {
                                int o = (y * w + x) * 4;
                                dst[o] = cb[idx];
                                dst[o + 1] = cg[idx];
                                dst[o + 2] = cr[idx];
                                dst[o + 3] = ca[idx];
                            }
                        }
                    }
                }
            }
            return dst;
        }

        private static byte[] DecodeDxt3ToBgra(byte[] src, int w, int h)
        {
            int bw = (w + 3) / 4;
            int bh = (h + 3) / 4;
            if (src.Length < bw * bh * 16) return null;

            byte[] dst = new byte[w * h * 4];
            byte[] cr = new byte[4];
            byte[] cg = new byte[4];
            byte[] cb = new byte[4];

            int pos = 0;
            for (int by = 0; by < bh; by++)
            {
                for (int bx = 0; bx < bw; bx++)
                {
                    int alphaOff = pos;
                    pos += 8;
                    ushort c0 = (ushort)(src[pos] | (src[pos + 1] << 8));
                    ushort c1 = (ushort)(src[pos + 2] | (src[pos + 3] << 8));
                    uint bits = (uint)(src[pos + 4] | (src[pos + 5] << 8) | (src[pos + 6] << 16) | (src[pos + 7] << 24));
                    pos += 8;

                    DecodeColorPalette4(c0, c1, cr, cg, cb);

                    for (int py = 0; py < 4; py++)
                    {
                        int y = by * 4 + py;
                        ushort aRow = (ushort)(src[alphaOff + py * 2] | (src[alphaOff + py * 2 + 1] << 8));
                        for (int px = 0; px < 4; px++)
                        {
                            int idx = (int)((bits >> ((py * 4 + px) * 2)) & 0x3);
                            int a4 = (aRow >> (px * 4)) & 0xF;
                            byte alpha = (byte)(a4 * 17);
                            int x = bx * 4 + px;
                            if (x < w && y < h)
                            {
                                int o = (y * w + x) * 4;
                                dst[o] = cb[idx];
                                dst[o + 1] = cg[idx];
                                dst[o + 2] = cr[idx];
                                dst[o + 3] = alpha;
                            }
                        }
                    }
                }
            }
            return dst;
        }

        private static byte[] DecodeDxt5ToBgra(byte[] src, int w, int h)
        {
            int bw = (w + 3) / 4;
            int bh = (h + 3) / 4;
            if (src.Length < bw * bh * 16) return null;

            byte[] dst = new byte[w * h * 4];
            byte[] cr = new byte[4];
            byte[] cg = new byte[4];
            byte[] cb = new byte[4];
            byte[] al = new byte[8];

            int pos = 0;
            for (int by = 0; by < bh; by++)
            {
                for (int bx = 0; bx < bw; bx++)
                {
                    al[0] = src[pos];
                    al[1] = src[pos + 1];
                    ulong aBits =
                        (ulong)src[pos + 2] |
                        ((ulong)src[pos + 3] << 8) |
                        ((ulong)src[pos + 4] << 16) |
                        ((ulong)src[pos + 5] << 24) |
                        ((ulong)src[pos + 6] << 32) |
                        ((ulong)src[pos + 7] << 40);
                    pos += 8;

                    if (al[0] > al[1])
                    {
                        al[2] = (byte)((6 * al[0] + 1 * al[1]) / 7);
                        al[3] = (byte)((5 * al[0] + 2 * al[1]) / 7);
                        al[4] = (byte)((4 * al[0] + 3 * al[1]) / 7);
                        al[5] = (byte)((3 * al[0] + 4 * al[1]) / 7);
                        al[6] = (byte)((2 * al[0] + 5 * al[1]) / 7);
                        al[7] = (byte)((1 * al[0] + 6 * al[1]) / 7);
                    }
                    else
                    {
                        al[2] = (byte)((4 * al[0] + 1 * al[1]) / 5);
                        al[3] = (byte)((3 * al[0] + 2 * al[1]) / 5);
                        al[4] = (byte)((2 * al[0] + 3 * al[1]) / 5);
                        al[5] = (byte)((1 * al[0] + 4 * al[1]) / 5);
                        al[6] = 0;
                        al[7] = 255;
                    }

                    ushort c0 = (ushort)(src[pos] | (src[pos + 1] << 8));
                    ushort c1 = (ushort)(src[pos + 2] | (src[pos + 3] << 8));
                    uint bits = (uint)(src[pos + 4] | (src[pos + 5] << 8) | (src[pos + 6] << 16) | (src[pos + 7] << 24));
                    pos += 8;

                    DecodeColorPalette4(c0, c1, cr, cg, cb);

                    for (int py = 0; py < 4; py++)
                    {
                        int y = by * 4 + py;
                        for (int px = 0; px < 4; px++)
                        {
                            int pi = py * 4 + px;
                            int cIdx = (int)((bits >> (pi * 2)) & 0x3);
                            int aIdx = (int)((aBits >> (pi * 3)) & 0x7);
                            int x = bx * 4 + px;
                            if (x < w && y < h)
                            {
                                int o = (y * w + x) * 4;
                                dst[o] = cb[cIdx];
                                dst[o + 1] = cg[cIdx];
                                dst[o + 2] = cr[cIdx];
                                dst[o + 3] = al[aIdx];
                            }
                        }
                    }
                }
            }
            return dst;
        }

        private static void DecodeColorPalette4(ushort c0, ushort c1, byte[] cr, byte[] cg, byte[] cb)
        {
            UnpackRgb565(c0, out cr[0], out cg[0], out cb[0]);
            UnpackRgb565(c1, out cr[1], out cg[1], out cb[1]);
            cr[2] = (byte)((2 * cr[0] + cr[1]) / 3);
            cg[2] = (byte)((2 * cg[0] + cg[1]) / 3);
            cb[2] = (byte)((2 * cb[0] + cb[1]) / 3);
            cr[3] = (byte)((cr[0] + 2 * cr[1]) / 3);
            cg[3] = (byte)((cg[0] + 2 * cg[1]) / 3);
            cb[3] = (byte)((cb[0] + 2 * cb[1]) / 3);
        }

        private static void UnpackRgb565(ushort c, out byte r, out byte g, out byte b)
        {
            int r5 = (c >> 11) & 0x1F;
            int g6 = (c >> 5) & 0x3F;
            int b5 = c & 0x1F;
            r = (byte)((r5 << 3) | (r5 >> 2));
            g = (byte)((g6 << 2) | (g6 >> 4));
            b = (byte)((b5 << 3) | (b5 >> 2));
        }
    }
}
