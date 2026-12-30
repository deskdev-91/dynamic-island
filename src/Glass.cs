using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace DynamicIslandApp
{
    /// <summary>液态玻璃参数（可在设置里调）</summary>
    internal sealed class GlassParams
    {
        public bool Enabled = true;
        public float BlurDiv = 2.5f;       // 降采样比：越大越糊
        public float RefractBand = 36f;    // 边缘折射带宽度（逻辑像素）
        public float RefractPower = 1.60f; // 折射强度 0..1.8
        public float TintAlpha = 0.26f;    // 玻璃暗层不透明度（0 全透，1 全黑）
        public float Saturation = 1.55f;   // 背景饱和度增强
        public float Dim = 0.10f;          // 背景整体压暗（保证白字可读）
        public float Highlight = 0.10f;    // 边缘高光强度（默认几乎无白边）
        public float Chroma = 0.40f;       // 色散强度（边缘 RGB 分离）
        public float SharpMix = 1.60f;     // 边缘清晰层（折射进来的画面有多清晰）
        public float LayerAlpha = 0.91f;   // 整窗送屏不透明度：越小越透，背后画面越明显
        public Color Tint = Color.FromArgb(255, 8, 10, 15);

        public GlassParams Clone()
        {
            GlassParams p = new GlassParams();
            p.Enabled = Enabled;
            p.BlurDiv = BlurDiv;
            p.RefractBand = RefractBand;
            p.RefractPower = RefractPower;
            p.TintAlpha = TintAlpha;
            p.Saturation = Saturation;
            p.Dim = Dim;
            p.Highlight = Highlight;
            p.Chroma = Chroma;
            p.SharpMix = SharpMix;
            p.LayerAlpha = LayerAlpha;
            p.Tint = Tint;
            return p;
        }
    }

    /// <summary>
    /// 液态玻璃渲染：抓取卡片背后的桌面画面 → 强模糊 → 按圆角矩形边缘做透镜折射位移
    /// → 边缘色散 + 边缘高光 + 内部凹槽暗边 → 叠一层冷色调。输出整窗大小的位图。
    /// </summary>
    internal sealed class LiquidGlass
    {
        [DllImport("user32.dll")]
        static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
        [DllImport("dwmapi.dll")]
        static extern int DwmFlush();
        const int SW_SHOWNOACTIVATE = 4;

        // 自身上一层（用于从抓屏里反解掉自己，做到取样零闪烁）
        byte[] _ownBuf;
        int _ownW, _ownH;
        string _ownKey;

        public void SetOwn(Bitmap bmp, string key)
        {
            if (bmp == null) return;
            try
            {
                int stride = bmp.Width * 4;
                byte[] buf = new byte[stride * bmp.Height];
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { Marshal.Copy(bd.Scan0, buf, 0, buf.Length); }
                finally { bmp.UnlockBits(bd); }
                _ownBuf = buf;
                _ownW = bmp.Width;
                _ownH = bmp.Height;
                _ownKey = key;
            }
            catch { }
        }

        Bitmap _full;
        string _key;
        DateTime _stamp = DateTime.MinValue;
        Bitmap _soft;       // 模糊后的背景（整窗）
        Bitmap _sharp;      // 未模糊的背景，供边缘做清晰折射
        string _softKey;

        /// <summary>从测试图 1:1 裁一块当背景（不做缩放，否则纹理被压糊）</summary>
        static Bitmap CropCap(Bitmap src, int w, int h)
        {
            Bitmap b = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                int cw = Math.Min(w, src.Width);
                int ch = Math.Min(h, src.Height);
                int sx = Math.Max(0, (src.Width - cw) / 2);
                int sy = Math.Max(0, (src.Height - ch) / 2);
                g.DrawImage(src, new Rectangle(0, 0, cw, ch), new Rectangle(sx, sy, cw, ch), GraphicsUnit.Pixel);
            }
            return b;
        }

        public string DebugCapturePath;

        /// <summary>调试用：用一张图片代替真实抓屏（离屏渲染清晰度自检，不碰屏幕）</summary>
        public static Bitmap CapOverride;

        /// <summary>把整层 alpha 压到 a255/255，留出一点透明度，才能在抓屏里反解掉自己（也因此玻璃会透一点点真实背景，反而更像玻璃）</summary>
        /// <summary>ULW 要求预乘 alpha：颜色必须先乘上 alpha，否则半透明处会发白/发亮（就是那圈白边）</summary>
        public static void Premultiply(Bitmap bmp)
        {
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int n = bd.Stride * bmp.Height;
                byte[] buf = new byte[n];
                Marshal.Copy(bd.Scan0, buf, 0, n);
                for (int i = 0; i + 3 < n; i += 4)
                {
                    int a = buf[i + 3];
                    if (a == 255) continue;
                    buf[i] = (byte)(buf[i] * a / 255);
                    buf[i + 1] = (byte)(buf[i + 1] * a / 255);
                    buf[i + 2] = (byte)(buf[i + 2] * a / 255);
                }
                Marshal.Copy(buf, 0, bd.Scan0, n);
            }
            finally { bmp.UnlockBits(bd); }
        }

        public static void ApplyGlobalAlpha(Bitmap bmp, int a255)
        {
            int w = bmp.Width, h = bmp.Height;
            int stride = w * 4;
            byte[] buf = new byte[stride * h];
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
                for (int i = 3; i < buf.Length; i += 4)
                {
                    int a = buf[i];
                    if (a == 0) continue;
                    buf[i] = (byte)(a * a255 / 255);
                }
                Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }

        // ---------------------------------------------------------------
        //  对外入口
        // ---------------------------------------------------------------
        /// <summary>quick=true 时只做模糊+色调（动画中用它，省 CPU）。</summary>
        public Bitmap Get(IntPtr hwnd, int winX, int winY, int w, int h, RectangleF shape, float radius, float scale, GlassParams p, bool quick, bool allowCapture)
        {
            if (!p.Enabled || w <= 0 || h <= 0) return null;

            string softKey = winX + "|" + winY + "|" + w + "|" + h + "|" + p.BlurDiv;
            bool needCap = _soft == null || _softKey != softKey ||
                           (DateTime.Now - _stamp).TotalMilliseconds > 180;

            if (needCap && (allowCapture || CapOverride != null))
            {
                Bitmap cap = CapOverride != null
                    ? CropCap(CapOverride, w, h)
                    : Capture(hwnd, winX, winY, w, h, allowCapture,
                        winX + "|" + winY + "|" + w + "|" + h);
                if (cap == null)
                {
                    if (_soft == null) return null;
                }
                else
                {
                    Bitmap nb = Blur(cap, p.BlurDiv, 1);
                    if (_soft != null) _soft.Dispose();
                    if (_sharp != null) _sharp.Dispose();
                    _soft = nb;
                    _sharp = (Bitmap)cap.Clone();
                    _softKey = softKey;
                    _stamp = DateTime.Now;
                    cap.Dispose();
                }
            }

            if (_soft == null) return null;

            if (quick)
                return TintOnly(_soft, w, h, p);

            string key = softKey + "|" + _stamp.Ticks + "|" + shape.X.ToString("0.0") + "," + shape.Y.ToString("0.0") + ","
                       + shape.Width.ToString("0.0") + "," + shape.Height.ToString("0.0") + "|"
                       + radius.ToString("0.0") + "|" + scale.ToString("0.00") + "|"
                       + p.RefractBand + "|" + p.RefractPower + "|" + p.TintAlpha + "|"
                       + p.Saturation + "|" + p.Highlight + "|" + p.Chroma + "|" + p.Dim + "|" + p.SharpMix;
            if (_full != null && _key == key) return _full;

            Bitmap built = Refract(_soft, _sharp, w, h, shape, radius, scale, p);
            if (_full != null) _full.Dispose();
            _full = built;
            _key = key;
            return _full;
        }

        public void Invalidate()
        {
            _stamp = DateTime.MinValue;
            _key = null;
        }

        public void Dispose()
        {
            if (_full != null) { _full.Dispose(); _full = null; }
            if (_soft != null) { _soft.Dispose(); _soft = null; }
            if (_sharp != null) { _sharp.Dispose(); _sharp = null; }
        }

        // ---------------------------------------------------------------
        //  抓屏（临时把自身排除在捕获之外，避免抓到胶囊自己）
        // ---------------------------------------------------------------
        Bitmap Capture(IntPtr hwnd, int x, int y, int w, int h, bool allowHide, string capKey)
        {
            Bitmap bmp = null;
            try
            {
                bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                int sx = Math.Max(0, x);
                int sy = Math.Max(0, y);
                Rectangle vs = System.Windows.Forms.SystemInformation.VirtualScreen;
                int ex = Math.Min(x + w, vs.Right);
                int ey = Math.Min(y + h, vs.Bottom);
                int cw = Math.Max(1, ex - sx);
                int chh = Math.Max(1, ey - sy);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Black);
                    g.CopyFromScreen(sx, sy, sx - x, sy - y, new Size(cw, chh), CopyPixelOperation.SourceCopy);
                    // 屏幕外部分用边缘像素拉伸填充，避免黑块被模糊扩散进来
                    int offY = sy - y;
                    if (offY > 0 && chh > 1)
                        g.DrawImage(bmp, new Rectangle(0, 0, w, offY), new Rectangle(0, offY, w, 1), GraphicsUnit.Pixel);
                    int offX = sx - x;
                    if (offX > 0 && cw > 1)
                        g.DrawImage(bmp, new Rectangle(0, 0, offX, h), new Rectangle(offX, 0, 1, h), GraphicsUnit.Pixel);
                }

                // 把抓到的画面里"自己这一层"按 alpha 反解掉 —— 不需要隐藏窗口，所以完全不闪
                if (_ownBuf != null && _ownKey == capKey && _ownW == w && _ownH == h)
                    Unblend(bmp);

                if (DebugCapturePath != null)
                {
                    try { bmp.Save(DebugCapturePath, ImageFormat.Png); } catch { }
                    try
                    {
                        System.IO.File.WriteAllText(DebugCapturePath + ".txt",
                            "ownKey=" + _ownKey + "\r\ncapKey=" + capKey +
                            "\r\nownWH=" + _ownW + "x" + _ownH + "\r\nwh=" + w + "x" + h +
                            "\r\nunblended=" + (_ownBuf != null && _ownKey == capKey && _ownW == w && _ownH == h));
                    }
                    catch { }
                }
            }
            catch
            {
                if (bmp != null) { bmp.Dispose(); bmp = null; }
            }
            return bmp;
        }

        /// <summary>displayed = own*a + bg*(1-a)  →  bg = (displayed - own*a) / (1-a)</summary>
        void Unblend(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            int stride = w * 4;
            byte[] buf = new byte[stride * h];
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
                for (int i = 0; i < buf.Length; i += 4)
                {
                    byte oa = _ownBuf[i + 3];
                    if (oa == 0) continue;
                    float a = oa / 255f;
                    float inv = 1f - a;
                    if (inv < 0.05f) inv = 0.05f;
                    for (int c = 0; c < 3; c++)
                    {
                        // _ownBuf 来自已 Premultiply 的最终图层，颜色分量已经是 ownColor * alpha，
                        // 这里不能再乘一次 alpha；否则会残留自身控件/文字残影。
                        float v = (buf[i + c] - _ownBuf[i + c]) / inv;
                        if (v < 0f) v = 0f;
                        else if (v > 255f) v = 255f;
                        buf[i + c] = (byte)v;
                    }
                }
                Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }

        // ---------------------------------------------------------------
        //  模糊：降采样 + 多次盒式模糊 + 双线性放大
        // ---------------------------------------------------------------
        static Bitmap Blur(Bitmap src, float div, int passes)
        {
            int sw = Math.Max(2, (int)(src.Width / Math.Max(2f, div)));
            int sh = Math.Max(2, (int)(src.Height / Math.Max(2f, div)));

            Bitmap small = new Bitmap(sw, sh, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, sw, sh), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
            }

            for (int i = 0; i < passes; i++) BoxBlur(small);

            Bitmap big = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(big))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(small, new Rectangle(0, 0, src.Width, src.Height), 0, 0, sw, sh, GraphicsUnit.Pixel);
            }
            small.Dispose();
            return big;
        }

        static void BoxBlur(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            int stride = w * 4;
            byte[] buf = new byte[stride * h];
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
                byte[] tmp = new byte[buf.Length];

                // 水平
                for (int y = 0; y < h; y++)
                {
                    int row = y * stride;
                    for (int x = 0; x < w; x++)
                    {
                        int b = 0, g2 = 0, r = 0, a = 0, n = 0;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int sx = x + dx;
                            if (sx < 0 || sx >= w) continue;
                            int o = row + sx * 4;
                            b += buf[o]; g2 += buf[o + 1]; r += buf[o + 2]; a += buf[o + 3]; n++;
                        }
                        int t = row + x * 4;
                        tmp[t] = (byte)(b / n); tmp[t + 1] = (byte)(g2 / n);
                        tmp[t + 2] = (byte)(r / n); tmp[t + 3] = (byte)(a / n);
                    }
                }
                // 垂直
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        int b = 0, g2 = 0, r = 0, a = 0, n = 0;
                        for (int dy = -1; dy <= 1; dy++)
                        {
                            int sy = y + dy;
                            if (sy < 0 || sy >= h) continue;
                            int o = sy * stride + x * 4;
                            b += tmp[o]; g2 += tmp[o + 1]; r += tmp[o + 2]; a += tmp[o + 3]; n++;
                        }
                        int o2 = y * stride + x * 4;
                        buf[o2] = (byte)(b / n); buf[o2 + 1] = (byte)(g2 / n);
                        buf[o2 + 2] = (byte)(r / n); buf[o2 + 3] = (byte)(a / n);
                    }
                }
                Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }

        // ---------------------------------------------------------------
        //  只加色调（动画中的快速版）
        // ---------------------------------------------------------------
        static Bitmap TintOnly(Bitmap soft, int w, int h, GlassParams p)
        {
            Bitmap dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dst))
            {
                g.CompositingMode = CompositingMode.SourceOver;
                g.InterpolationMode = InterpolationMode.Low;
                g.DrawImage(soft, new Rectangle(0, 0, w, h), 0, 0, soft.Width, soft.Height, GraphicsUnit.Pixel);
                using (SolidBrush tb = new SolidBrush(Color.FromArgb((int)(p.TintAlpha * 255), p.Tint)))
                    g.FillRectangle(tb, 0, 0, w, h);
            }
            return dst;
        }

        // ---------------------------------------------------------------
        //  圆角矩形有符号距离场（内部为负）
        // ---------------------------------------------------------------
        static float SdRoundRect(float px, float py, float cx, float cy, float hw, float hh, float r)
        {
            if (r > hw) r = hw;
            if (r > hh) r = hh;
            float qx = Math.Abs(px - cx) - (hw - r);
            float qy = Math.Abs(py - cy) - (hh - r);
            float ax = qx > 0 ? qx : 0f;
            float ay = qy > 0 ? qy : 0f;
            float outd = (float)Math.Sqrt(ax * ax + ay * ay);
            float ind = Math.Min(Math.Max(qx, qy), 0f);
            return outd + ind - r;
        }

        // ---------------------------------------------------------------
        //  核心：逐像素透镜折射 + 色散 + 高光
        // ---------------------------------------------------------------
        static Bitmap Refract(Bitmap soft, Bitmap sharp, int w, int h, RectangleF shape, float radius, float scale, GlassParams p)
        {
            int stride = w * 4;
            byte[] src = new byte[stride * h];
            BitmapData sb = soft.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(sb.Scan0, src, 0, src.Length); }
            finally { soft.UnlockBits(sb); }

            byte[] srcS = src;
            if (sharp != null && sharp.Width == w && sharp.Height == h)
            {
                srcS = new byte[stride * h];
                BitmapData sb2 = sharp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { Marshal.Copy(sb2.Scan0, srcS, 0, srcS.Length); }
                finally { sharp.UnlockBits(sb2); }
            }

            byte[] dst = new byte[stride * h];

            float cx = (shape.X + shape.Width * 0.5f) * scale;
            float cy = (shape.Y + shape.Height * 0.5f) * scale;
            float hw = shape.Width * 0.5f * scale;
            float hh = shape.Height * 0.5f * scale;
            float rad = radius * scale;

            float band = Math.Max(4f, p.RefractBand * scale);
            float power = p.RefractPower;
            float tintA = Math.Min(1f, Math.Max(0f, p.TintAlpha));
            float sat = p.Saturation;
            float hi = p.Highlight;
            float chroma = p.Chroma;
            float rimW = Math.Max(1.6f, 2.2f * scale);
            float rimDarkW = Math.Max(4f, 7f * scale);

            float tr = p.Tint.R, tg = p.Tint.G, tb2 = p.Tint.B;

            int x0 = (int)Math.Max(0, Math.Floor(cx - hw - 2));
            int x1 = (int)Math.Min(w - 1, Math.Ceiling(cx + hw + 2));
            int y0 = (int)Math.Max(0, Math.Floor(cy - hh - 2));
            int y1 = (int)Math.Min(h - 1, Math.Ceiling(cy + hh + 2));

            for (int y = y0; y <= y1; y++)
            {
                int row = y * stride;
                float py = y + 0.5f;
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f;
                    float d = SdRoundRect(px, py, cx, cy, hw, hh, rad);
                    if (d > 0.6f) continue;           // 形状外：保持透明

                    int o = row + x * 4;
                    float inside = -d;
                    float t = inside / band;
                    if (t > 1f) t = 1f;

                    // 边缘折射：越靠边偏移越大，向形状外侧取样（透镜把外面的画面折进来）
                    float k = 0f;
                    if (t < 1f) k = (1f - t) * (1f - t) * power * band;

                    float sx = px, sy = py;
                    if (k > 0.5f)
                    {
                        // 用解析梯度：最近边界的法线方向
                        float qx = px - cx, qy = py - cy;
                        float ex = Math.Abs(qx) - (hw - rad);
                        float ey = Math.Abs(qy) - (hh - rad);
                        float nx, ny;
                        if (ex > 0f && ey > 0f)
                        {
                            // 圆角区域：方向为 (ex,ey) 归一化
                            nx = (qx >= 0 ? 1f : -1f) * ex;
                            ny = (qy >= 0 ? 1f : -1f) * ey;
                        }
                        else if (ex > ey)
                        {
                            nx = (qx >= 0 ? 1f : -1f); ny = 0f;
                            if (ey > -rad * 0.5f) { ny = 0f; }
                        }
                        else
                        {
                            nx = 0f; ny = (qy >= 0 ? 1f : -1f);
                        }
                        float len = (float)Math.Sqrt(nx * nx + ny * ny);
                        if (len < 0.0001f) { nx = 0f; ny = -1f; len = 1f; }
                        nx /= len; ny /= len;
                        sx = px + nx * k;
                        sy = py + ny * k;
                    }

                    int bi, ri, gi;
                    float ab, ag, ar;
                    SampleBilinear(src, w, h, sx, sy, out ab, out ag, out ar);
                    bi = (int)ab; gi = (int)ag; ri = (int)ar;

                    // 边缘：混入未模糊的清晰采样 —— 这就是"透镜把外面的画面折进来"的观感
                    if (srcS != src)
                    {
                        float wSharp = (t < 0.75f) ? (1f - t / 0.75f) : 0f;
                        wSharp = wSharp * wSharp * p.SharpMix;
                        // 中心也保留一层基础清晰度：玻璃是"薄"的，背后的画面能看清
                        float baseS = 0.45f * p.SharpMix * (1f - 0.40f * t);
                        if (baseS > wSharp) wSharp = baseS;
                        if (wSharp > 1f) wSharp = 1f;
                        float sb2, sg2, sr2;
                        SampleBilinear(srcS, w, h, sx, sy, out sb2, out sg2, out sr2);
                        bi = (int)(bi * (1f - wSharp) + sb2 * wSharp);
                        gi = (int)(gi * (1f - wSharp) + sg2 * wSharp);
                        ri = (int)(ri * (1f - wSharp) + sr2 * wSharp);
                    }

                    // 色散：边缘处按通道再做一次轻微错位（红/蓝分开）
                    if (chroma > 0.01f && t < 1f)
                    {
                        float off = chroma * (1f - t) * 3.2f * scale;
                        float dr, dg, db;
                        SampleBilinear(src, w, h, sx + off, sy, out db, out dg, out dr);
                        ri = (ri + (int)dr * 1) / 2 + (int)(((int)dr - ri) * 0.75f);
                        bi = (bi + (int)db * 1) / 2 + (int)(((int)db - bi) * 0.75f);
                    }

                    // 饱和度
                    float lum = 0.299f * ri + 0.587f * gi + 0.114f * bi;
                    ri = Clamp255(lum + (ri - lum) * sat);
                    gi = Clamp255(lum + (gi - lum) * sat);
                    bi = Clamp255(lum + (bi - lum) * sat);

                    // 整体压暗，保证玻璃上的白字清晰
                    float dimv = p.Dim;
                    ri = Clamp255(ri * dimv);
                    gi = Clamp255(gi * dimv);
                    bi = Clamp255(bi * dimv);

                    // 冷色调覆盖（中心更浓保护文字，边缘更透露出折射光）
                    float ta = tintA * (0.78f + 0.22f * t);
                    ri = Clamp255(ri * (1f - ta) + tr * ta);
                    gi = Clamp255(gi * (1f - ta) + tg * ta);
                    bi = Clamp255(bi * (1f - ta) + tb2 * ta);

                    // 边缘内侧凹槽暗边
                    if (inside < rimDarkW)
                    {
                        float dk = 1f - inside / rimDarkW;
                        float f = 1f - 0.30f * dk * dk;
                        ri = Clamp255(ri * f);
                        gi = Clamp255(gi * f);
                        bi = Clamp255(bi * f);
                    }

                    // 边缘高光
                    if (inside < rimW * 2.2f)
                    {
                        float e = 1f - inside / (rimW * 2.2f);
                        float add = e * e * hi * 190f;
                        ri = Clamp255(ri + add);
                        gi = Clamp255(gi + add);
                        bi = Clamp255(bi + add * 1.04f);
                    }

                    // 边缘抗锯齿
                    float alpha = 1f;
                    if (d > 0f) alpha = 1f - d / 0.6f;
                    if (alpha < 0f) alpha = 0f;
                    int a = (int)(alpha * 255f);
                    if (a <= 0) continue;

                    dst[o] = (byte)bi;
                    dst[o + 1] = (byte)gi;
                    dst[o + 2] = (byte)ri;
                    dst[o + 3] = (byte)a;
                }
            }

            Bitmap outBmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            BitmapData od = outBmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(dst, 0, od.Scan0, dst.Length); }
            finally { outBmp.UnlockBits(od); }
            return outBmp;
        }

        static int Clamp255(float v)
        {
            if (v < 0f) return 0;
            if (v > 255f) return 255;
            return (int)v;
        }

        static void SampleBilinear(byte[] s, int w, int h, float fx, float fy, out float b, out float g, out float r)
        {
            if (fx < 0f) fx = 0f;
            if (fy < 0f) fy = 0f;
            if (fx > w - 1.001f) fx = w - 1.001f;
            if (fy > h - 1.001f) fy = h - 1.001f;

            int x0 = (int)fx, y0 = (int)fy;
            int x1 = x0 + 1 < w ? x0 + 1 : x0;
            int y1 = y0 + 1 < h ? y0 + 1 : y0;
            float tx = fx - x0, ty = fy - y0;

            int i00 = (y0 * w + x0) * 4, i10 = (y0 * w + x1) * 4;
            int i01 = (y1 * w + x0) * 4, i11 = (y1 * w + x1) * 4;

            float b00 = s[i00], g00 = s[i00 + 1], r00 = s[i00 + 2];
            float b10 = s[i10], g10 = s[i10 + 1], r10 = s[i10 + 2];
            float b01 = s[i01], g01 = s[i01 + 1], r01 = s[i01 + 2];
            float b11 = s[i11], g11 = s[i11 + 1], r11 = s[i11 + 2];

            float w00 = (1 - tx) * (1 - ty), w10 = tx * (1 - ty), w01 = (1 - tx) * ty, w11 = tx * ty;
            b = b00 * w00 + b10 * w10 + b01 * w01 + b11 * w11;
            g = g00 * w00 + g10 * w10 + g01 * w01 + g11 * w11;
            r = r00 * w00 + r10 * w10 + r01 * w01 + r11 * w11;
        }
    }
}
