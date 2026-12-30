# Build multi-size app.ico (16/24/32/48/64/128/256, 32bpp DIB entries)
$ErrorActionPreference = 'Stop'
$out = Join-Path (Split-Path $PSScriptRoot -Parent) 'desktop\icon.ico'
New-Item -ItemType Directory -Force -Path (Split-Path $out -Parent) | Out-Null

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

public static class IconGen
{
    public static void Save(string path, int[] sizes)
    {
        MemoryStream ms = new MemoryStream();
        BinaryWriter bw = new BinaryWriter(ms);
        bw.Write((short)0); bw.Write((short)1); bw.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        byte[][] frames = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++) frames[i] = MakeFrame(sizes[i]);
        for (int i = 0; i < sizes.Length; i++)
        {
            int s = sizes[i];
            bw.Write((byte)(s >= 256 ? 0 : s));
            bw.Write((byte)(s >= 256 ? 0 : s));
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((short)1);
            bw.Write((short)32);
            bw.Write(frames[i].Length);
            bw.Write(offset);
            offset += frames[i].Length;
        }
        for (int i = 0; i < sizes.Length; i++) bw.Write(frames[i]);
        bw.Flush();
        File.WriteAllBytes(path, ms.ToArray());
    }

    static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        GraphicsPath p = new GraphicsPath();
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static byte[] MakeFrame(int s)
    {
        byte[] px = new byte[s * s * 4];
        using (Bitmap bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                RectangleF bg = new RectangleF(0, 0, s, s);
                float rad = s * (s <= 24 ? 0.20f : 0.235f);
                using (GraphicsPath path = RoundRect(bg, rad))
                using (LinearGradientBrush lb = new LinearGradientBrush(bg, Color.FromArgb(255, 30, 42, 60), Color.FromArgb(255, 4, 5, 9), 50f))
                    g.FillPath(lb, path);

                // 中央胶囊
                float pillH = s * 0.26f;
                float pillW = s * 0.72f;
                float pillX = (s - pillW) / 2f;
                float pillY = (s - pillH) / 2f + s * 0.02f;
                using (GraphicsPath pill = RoundRect(new RectangleF(pillX, pillY, pillW, pillH), pillH / 2f))
                {
                    g.FillPath(Brushes.Black, pill);
                    using (Pen pen = new Pen(Color.FromArgb(90, 90, 200, 250), Math.Max(1f, s * 0.012f)))
                        g.DrawPath(pen, pill);
                }

                // 蓝色光点
                float dotR = Math.Max(1.1f, s * 0.062f);
                float dcx = pillX + pillW * 0.24f;
                float dcy = pillY + pillH / 2f;
                using (SolidBrush glow = new SolidBrush(Color.FromArgb(48, 90, 200, 250)))
                    g.FillEllipse(glow, dcx - dotR * 2.0f, dcy - dotR * 2.0f, dotR * 4.0f, dotR * 4.0f);
                using (SolidBrush dot = new SolidBrush(Color.FromArgb(255, 90, 200, 250)))
                    g.FillEllipse(dot, dcx - dotR, dcy - dotR, dotR * 2f, dotR * 2f);
            }

            BitmapData data = bmp.LockBits(new Rectangle(0, 0, s, s), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                for (int y = 0; y < s; y++)
                {
                    IntPtr row = (IntPtr)((long)data.Scan0 + (long)(s - 1 - y) * stride);
                    Marshal.Copy(row, px, y * s * 4, s * 4);
                }
            }
            finally { bmp.UnlockBits(data); }
        }

        int maskRow = ((s + 31) >> 5) * 4;
        int maskSize = maskRow * s;
        byte[] all = new byte[40 + px.Length + maskSize];
        BitConverter.GetBytes(40).CopyTo(all, 0);
        BitConverter.GetBytes(s).CopyTo(all, 4);
        BitConverter.GetBytes(s * 2).CopyTo(all, 8);
        BitConverter.GetBytes((short)1).CopyTo(all, 12);
        BitConverter.GetBytes((short)32).CopyTo(all, 14);
        BitConverter.GetBytes(0).CopyTo(all, 16);
        BitConverter.GetBytes(s * s * 4).CopyTo(all, 20);
        px.CopyTo(all, 40);
        return all;
    }
}
'@

[IconGen]::Save($out, @(16, 24, 32, 48, 64, 128, 256))
Write-Output ("icon: " + $out + " (" + (Get-Item $out).Length + " bytes)")
