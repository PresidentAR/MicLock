$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$IcoPath = Join-Path $ScriptDir "MicLock.ico"
$PreviewPath = Join-Path $ScriptDir "MicLock_256.png"

Add-Type -AssemblyName System.Drawing

$code = @"
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class IconBuilder {
    public static void Build(string icoPath, string preview256Path) {
        int[] sizes = new int[] { 256, 64, 48, 32, 24, 16 };
        var pngFrames = new List<byte[]>();

        // Render at 4x (1024px) before downscaling so small icon sizes stay crisp.
        using (var master = RenderMaster(1024)) {
            foreach (int sz in sizes) {
                using (var scaled = ResizeHighQuality(master, sz, sz)) {
                    if (sz == 256 && !string.IsNullOrEmpty(preview256Path)) {
                        scaled.Save(preview256Path, ImageFormat.Png);
                    }
                    using (var ms = new MemoryStream()) {
                        scaled.Save(ms, ImageFormat.Png);
                        pngFrames.Add(ms.ToArray());
                    }
                }
            }
        }

        WriteIco(icoPath, sizes, pngFrames);
    }

    private static Bitmap RenderMaster(int size) {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.Clear(Color.Transparent);

            float s = size / 256f;

            RectangleF bgRect = new RectangleF(10 * s, 10 * s, 236 * s, 236 * s);
            float cornerRadius = 56 * s;
            using (var bgPath = RoundedRect(bgRect, cornerRadius)) {
                using (var grad = new LinearGradientBrush(
                    new PointF(128 * s, 10 * s),
                    new PointF(128 * s, 246 * s),
                    Color.FromArgb(37, 45, 64),
                    Color.FromArgb(18, 22, 31))) {
                    g.FillPath(grad, bgPath);
                }

                using (var glowPath = new GraphicsPath()) {
                    glowPath.AddEllipse(36 * s, 24 * s, 184 * s, 184 * s);
                    using (var pgb = new PathGradientBrush(glowPath)) {
                        pgb.CenterColor = Color.FromArgb(72, 59, 130, 246);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, 59, 130, 246) };
                        g.SetClip(bgPath);
                        g.FillPath(pgb, glowPath);
                        g.ResetClip();
                    }
                }

                using (var rimPen = new Pen(Color.FromArgb(46, 255, 255, 255), 3f * s)) {
                    g.DrawPath(rimPen, bgPath);
                }
            }

            // Offset left of center (122 vs 128) to visually balance the bottom-right lock badge.
            float cx = 122 * s;

            RectangleF capRect = new RectangleF(cx - 28 * s, 44 * s, 56 * s, 90 * s);
            using (var capPath = RoundedRect(capRect, 28 * s))
            using (var capBrush = new LinearGradientBrush(
                new PointF(cx, 44 * s),
                new PointF(cx, 134 * s),
                Color.FromArgb(255, 255, 255),
                Color.FromArgb(215, 228, 248))) {
                g.FillPath(capBrush, capPath);
            }

            using (var grillePen = new Pen(Color.FromArgb(55, 37, 99, 235), 4.5f * s)) {
                grillePen.StartCap = LineCap.Round;
                grillePen.EndCap = LineCap.Round;
                g.DrawLine(grillePen, cx - 14 * s, 72 * s, cx + 14 * s, 72 * s);
                g.DrawLine(grillePen, cx - 14 * s, 88 * s, cx + 14 * s, 88 * s);
                g.DrawLine(grillePen, cx - 14 * s, 104 * s, cx + 14 * s, 104 * s);
            }

            using (var strokePen = new Pen(Color.FromArgb(241, 245, 249), 13.5f * s)) {
                strokePen.StartCap = LineCap.Round;
                strokePen.EndCap = LineCap.Round;
                strokePen.LineJoin = LineJoin.Round;

                RectangleF arcRect = new RectangleF(cx - 46 * s, 72 * s, 92 * s, 84 * s);
                g.DrawArc(strokePen, arcRect, 8, 164);
                g.DrawLine(strokePen, cx, 158 * s, cx, 194 * s);
                g.DrawLine(strokePen, cx - 32 * s, 194 * s, cx + 32 * s, 194 * s);
            }

            float bx = 186 * s;
            float by = 184 * s;
            float br = 44 * s;

            using (var ringBrush = new SolidBrush(Color.FromArgb(18, 22, 31))) {
                g.FillEllipse(ringBrush, bx - (br + 7 * s), by - (br + 7 * s), (br + 7 * s) * 2, (br + 7 * s) * 2);
            }

            RectangleF badgeRect = new RectangleF(bx - br, by - br, br * 2, br * 2);
            using (var badgeBrush = new LinearGradientBrush(
                new PointF(bx, by - br),
                new PointF(bx, by + br),
                Color.FromArgb(52, 211, 153),
                Color.FromArgb(22, 163, 74))) {
                g.FillEllipse(badgeBrush, badgeRect);
            }

            using (var shacklePen = new Pen(Color.White, 7.2f * s)) {
                shacklePen.StartCap = LineCap.Round;
                shacklePen.EndCap = LineCap.Round;
                RectangleF shackleRect = new RectangleF(bx - 12 * s, by - 23 * s, 24 * s, 24 * s);
                g.DrawArc(shacklePen, shackleRect, 180, 180);
                g.DrawLine(shacklePen, bx - 12 * s, by - 11 * s, bx - 12 * s, by - 3 * s);
                g.DrawLine(shacklePen, bx + 12 * s, by - 11 * s, bx + 12 * s, by - 3 * s);
            }

            RectangleF bodyRect = new RectangleF(bx - 19 * s, by - 5 * s, 38 * s, 29 * s);
            using (var bodyPath = RoundedRect(bodyRect, 7 * s))
            using (var bodyBrush = new SolidBrush(Color.White)) {
                g.FillPath(bodyBrush, bodyPath);
            }

            using (var holeBrush = new SolidBrush(Color.FromArgb(21, 128, 61))) {
                g.FillEllipse(holeBrush, bx - 4.2f * s, by + 4.5f * s, 8.4f * s, 8.4f * s);
                g.FillRectangle(holeBrush, bx - 2.3f * s, by + 9 * s, 4.6f * s, 7.5f * s);
            }
        }
        return bmp;
    }

    private static Bitmap ResizeHighQuality(Bitmap src, int width, int height) {
        var dst = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst)) {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(src, new Rectangle(0, 0, width, height), new Rectangle(0, 0, src.Width, src.Height), GraphicsUnit.Pixel);
        }
        return dst;
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius) {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void WriteIco(string path, int[] sizes, List<byte[]> pngFrames) {
        // ICO binary layout: 6-byte ICONDIR + 16-byte ICONDIRENTRY per frame + PNG payloads.
        using (var fs = File.Create(path))
        using (var bw = new BinaryWriter(fs)) {
            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)sizes.Length);

            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++) {
                int sz = sizes[i];
                // ICO spec encodes 256px dimensions as 0 in the 1-byte width/height fields.
                byte dim = (sz >= 256) ? (byte)0 : (byte)sz;
                bw.Write(dim);
                bw.Write(dim);
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((ushort)1);
                bw.Write((ushort)32);
                bw.Write((uint)pngFrames[i].Length);
                bw.Write((uint)offset);
                offset += pngFrames[i].Length;
            }

            foreach (var frame in pngFrames) {
                bw.Write(frame);
            }
        }
    }
}
"@

Add-Type -TypeDefinition $code -ReferencedAssemblies System.Drawing
[IconBuilder]::Build($IcoPath, $PreviewPath)
Write-Host "Generated: $IcoPath ($((Get-Item $IcoPath).Length) bytes)"
Write-Host "Preview:   $PreviewPath"
