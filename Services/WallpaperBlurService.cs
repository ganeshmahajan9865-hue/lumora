using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Lumora.Services
{
    public static class WallpaperBlurService
    {
        private static BitmapSource _cachedBlurred;
        private static BitmapSource _cachedRaw;
        private static string _cachedSourceKey;
        private static double _cachedScreenW;
        private static double _cachedScreenH;

        public static BitmapSource GetBlurredWallpaper(double screenW, double screenH)
        {
            EnsureLoaded(screenW, screenH);
            return _cachedBlurred;
        }

        public static BitmapSource GetRawWallpaper(double screenW, double screenH)
        {
            EnsureLoaded(screenW, screenH);
            return _cachedRaw;
        }

        public static void Invalidate()
        {
            _cachedBlurred = null;
            _cachedRaw = null;
            _cachedSourceKey = null;
        }

        public static ImageBrush CreateWidgetBrush(double screenX, double screenY, double width, double height, double screenW, double screenH)
        {
            BitmapSource bmp = GetBlurredWallpaper(screenW, screenH);
            if (bmp == null || screenW <= 0 || screenH <= 0 || width <= 0 || height <= 0)
            {
                return null;
            }

            double scaleX = bmp.PixelWidth / screenW;
            double scaleY = bmp.PixelHeight / screenH;

            double vx = Math.Max(0, screenX * scaleX);
            double vy = Math.Max(0, screenY * scaleY);
            double vw = Math.Max(1, width * scaleX);
            double vh = Math.Max(1, height * scaleY);

            if (vx + vw > bmp.PixelWidth) vx = Math.Max(0, bmp.PixelWidth - vw);
            if (vy + vh > bmp.PixelHeight) vy = Math.Max(0, bmp.PixelHeight - vh);
            vw = Math.Min(vw, bmp.PixelWidth - vx);
            vh = Math.Min(vh, bmp.PixelHeight - vy);

            ImageBrush brush = new ImageBrush(bmp);
            brush.ViewboxUnits = BrushMappingMode.Absolute;
            brush.Viewbox = new Rect(vx, vy, vw, vh);
            brush.Stretch = Stretch.Fill;
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear);
            return brush;
        }

        private static void EnsureLoaded(double screenW, double screenH)
        {
            if (screenW <= 0 || screenH <= 0)
            {
                screenW = SystemParameters.PrimaryScreenWidth;
                screenH = SystemParameters.PrimaryScreenHeight;
            }

            string path = ResolveWallpaperPath();
            string stamp = "";
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    FileInfo fi = new FileInfo(path);
                    stamp = path + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                }
                catch
                {
                    stamp = path;
                }
            }

            if (_cachedBlurred != null &&
                _cachedSourceKey == stamp &&
                Math.Abs(_cachedScreenW - screenW) < 2 &&
                Math.Abs(_cachedScreenH - screenH) < 2)
            {
                return;
            }

            _cachedSourceKey = stamp;
            _cachedScreenW = screenW;
            _cachedScreenH = screenH;
            _cachedBlurred = null;
            _cachedRaw = null;

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return;
            }

            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (System.Drawing.Image src = System.Drawing.Image.FromStream(fs))
                {
                    // Build cover-scaled raw wallpaper matching screen aspect
                    int rawW = (int)Math.Max(320, Math.Min(1920, Math.Round(screenW)));
                    int rawH = (int)Math.Max(200, Math.Min(1200, Math.Round(screenH)));
                    using (Bitmap rawBmp = CoverScale(src, rawW, rawH))
                    {
                        _cachedRaw = ToBitmapSource(rawBmp);

                        // Downscale -> fast multi-pass box blur (smooth Gaussian approximation) -> freeze
                        int blurW = Math.Max(160, rawW / 4);
                        int blurH = Math.Max(90, rawH / 4);
                        using (Bitmap small = new Bitmap(blurW, blurH, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                        {
                            using (Graphics g = Graphics.FromImage(small))
                            {
                                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                                g.DrawImage(rawBmp, new Rectangle(0, 0, blurW, blurH));
                            }

                            ApplyFastBlur(small, 7, 3);
                            // Optical glass contrast: keep vibrant wallpaper color, slight dim so white text pops even on bright surf/sky
                            ApplyGlassTint(small, 0.86f, 1.18f, 0.02f);
                            _cachedBlurred = ToBitmapSource(small);
                        }
                    }
                }
            }
            catch
            {
                _cachedBlurred = null;
                _cachedRaw = null;
            }
        }

        private static string ResolveWallpaperPath()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                {
                    if (key != null)
                    {
                        string val = key.GetValue("WallPaper") as string;
                        if (!string.IsNullOrEmpty(val) && File.Exists(val))
                        {
                            return val;
                        }
                    }
                }
            }
            catch
            {
            }

            string transcoded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Themes\TranscodedWallpaper");
            if (File.Exists(transcoded))
            {
                return transcoded;
            }
            return null;
        }

        private static Bitmap CoverScale(System.Drawing.Image src, int targetW, int targetH)
        {
            Bitmap dst = new Bitmap(targetW, targetH, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            float scaleX = (float)targetW / src.Width;
            float scaleY = (float)targetH / src.Height;
            float scale = Math.Max(scaleX, scaleY);

            float drawW = src.Width * scale;
            float drawH = src.Height * scale;
            float offsetX = (targetW - drawW) * 0.5f;
            float offsetY = (targetH - drawH) * 0.5f;

            using (Graphics g = Graphics.FromImage(dst))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, offsetX, offsetY, drawW, drawH);
            }
            return dst;
        }

        private static void ApplyFastBlur(Bitmap bmp, int radius, int passes)
        {
            BitmapData data = bmp.LockBits(
                new Rectangle(0, 0, bmp.Width, bmp.Height),
                ImageLockMode.ReadWrite,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);

            int w = bmp.Width;
            int h = bmp.Height;
            int stride = data.Stride;
            byte[] src = new byte[stride * h];
            byte[] tmp = new byte[stride * h];
            Marshal.Copy(data.Scan0, src, 0, src.Length);

            int div = radius * 2 + 1;

            for (int p = 0; p < passes; p++)
            {
                // Horizontal pass
                for (int y = 0; y < h; y++)
                {
                    int row = y * stride;
                    int rSum = 0, gSum = 0, bSum = 0;
                    for (int kx = -radius; kx <= radius; kx++)
                    {
                        int x = Clamp(kx, 0, w - 1);
                        int idx = row + x * 4;
                        bSum += src[idx];
                        gSum += src[idx + 1];
                        rSum += src[idx + 2];
                    }
                    for (int x = 0; x < w; x++)
                    {
                        int outIdx = row + x * 4;
                        tmp[outIdx] = (byte)(bSum / div);
                        tmp[outIdx + 1] = (byte)(gSum / div);
                        tmp[outIdx + 2] = (byte)(rSum / div);
                        tmp[outIdx + 3] = 255;

                        int xOut = Clamp(x - radius, 0, w - 1);
                        int xIn = Clamp(x + radius + 1, 0, w - 1);
                        int outP = row + xOut * 4;
                        int inP = row + xIn * 4;
                        bSum += src[inP] - src[outP];
                        gSum += src[inP + 1] - src[outP + 1];
                        rSum += src[inP + 2] - src[outP + 2];
                    }
                }

                // Vertical pass
                for (int x = 0; x < w; x++)
                {
                    int col = x * 4;
                    int rSum = 0, gSum = 0, bSum = 0;
                    for (int ky = -radius; ky <= radius; ky++)
                    {
                        int y = Clamp(ky, 0, h - 1);
                        int idx = y * stride + col;
                        bSum += tmp[idx];
                        gSum += tmp[idx + 1];
                        rSum += tmp[idx + 2];
                    }
                    for (int y = 0; y < h; y++)
                    {
                        int outIdx = y * stride + col;
                        src[outIdx] = (byte)(bSum / div);
                        src[outIdx + 1] = (byte)(gSum / div);
                        src[outIdx + 2] = (byte)(rSum / div);
                        src[outIdx + 3] = 255;

                        int yOut = Clamp(y - radius, 0, h - 1);
                        int yIn = Clamp(y + radius + 1, 0, h - 1);
                        int outP = yOut * stride + col;
                        int inP = yIn * stride + col;
                        bSum += tmp[inP] - tmp[outP];
                        gSum += tmp[inP + 1] - tmp[outP + 1];
                        rSum += tmp[inP + 2] - tmp[outP + 2];
                    }
                }
            }

            Marshal.Copy(src, 0, data.Scan0, src.Length);
            bmp.UnlockBits(data);
        }

        private static void ApplyGlassTint(Bitmap bmp, float brightness, float saturation, float whiteLift)
        {
            BitmapData data = bmp.LockBits(
                new Rectangle(0, 0, bmp.Width, bmp.Height),
                ImageLockMode.ReadWrite,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            byte[] px = new byte[data.Stride * bmp.Height];
            Marshal.Copy(data.Scan0, px, 0, px.Length);

            for (int i = 0; i < px.Length; i += 4)
            {
                float b = px[i] / 255f;
                float g = px[i + 1] / 255f;
                float r = px[i + 2] / 255f;

                float luma = 0.299f * r + 0.587f * g + 0.114f * b;
                r = luma + (r - luma) * saturation;
                g = luma + (g - luma) * saturation;
                b = luma + (b - luma) * saturation;

                r = r * brightness + whiteLift;
                g = g * brightness + whiteLift;
                b = b * brightness + whiteLift;

                px[i] = (byte)Clamp((int)(b * 255f), 0, 255);
                px[i + 1] = (byte)Clamp((int)(g * 255f), 0, 255);
                px[i + 2] = (byte)Clamp((int)(r * 255f), 0, 255);
                px[i + 3] = 255;
            }

            Marshal.Copy(px, 0, data.Scan0, px.Length);
            bmp.UnlockBits(data);
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static BitmapSource ToBitmapSource(Bitmap bmp)
        {
            IntPtr hBitmap = bmp.GetHbitmap();
            try
            {
                BitmapSource src = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,
                    IntPtr.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
