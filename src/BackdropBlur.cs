using System;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlassSwitcher
{
    /// <summary>
    /// Ultra-fast frosted-glass backdrop capture (~5ms total):
    /// StretchBlt directly from screen DC into a quarter-resolution 32bpp DIBSection
    /// (zero GDI+ Bitmap copies), then runs an in-place 3-pass separable box blur
    /// (~0.2ms on quarter-res pixels) + macOS vibrancy saturation boost.
    /// </summary>
    internal static class BackdropBlur
    {
        private const int COLORONCOLOR = 3;

        private static byte[] _bufA;
        private static byte[] _bufB;

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

        [DllImport("gdi32.dll")]
        private static extern int SetStretchBltMode(IntPtr hdc, int mode);

        [DllImport("gdi32.dll")]
        private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, int rop);

        public static unsafe BitmapSource CaptureBlurredRegion(int physX, int physY, int physW, int physH, bool isLightTheme)
        {
            if (physW <= 8 || physH <= 8) return null;

            // Expand capture margin slightly so blur edges never pull black borders
            const int margin = 24;
            int capX = physX - margin;
            int capY = physY - margin;
            int capW = physW + margin * 2;
            int capH = physH + margin * 2;

            // Quarter-resolution capture: 16x fewer pixels than full-res, visually identical after heavy frosted blur
            int dsW = Math.Max(8, capW / 4);
            int dsH = Math.Max(8, capH / 4);

            IntPtr screenDC = IntPtr.Zero;
            IntPtr memDC = IntPtr.Zero;
            IntPtr hDib = IntPtr.Zero;
            IntPtr oldObj = IntPtr.Zero;

            try
            {
                screenDC = NativeMethods.GetDC(IntPtr.Zero);
                memDC = NativeMethods.CreateCompatibleDC(screenDC);

                BITMAPINFO bmi = new BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
                bmi.bmiHeader.biWidth = dsW;
                bmi.bmiHeader.biHeight = -dsH; // top-down BGRA
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = 0;

                IntPtr bitsPtr;
                hDib = CreateDIBSection(memDC, ref bmi, 0, out bitsPtr, IntPtr.Zero, 0);
                if (hDib == IntPtr.Zero || bitsPtr == IntPtr.Zero) return null;

                oldObj = NativeMethods.SelectObject(memDC, hDib);
                SetStretchBltMode(memDC, COLORONCOLOR);
                StretchBlt(memDC, 0, 0, dsW, dsH, screenDC, capX, capY, capW, capH, NativeMethods.SRCCOPY);

                int byteLen = dsW * dsH * 4;
                if (_bufA == null || _bufA.Length < byteLen) _bufA = new byte[byteLen];
                if (_bufB == null || _bufB.Length < byteLen) _bufB = new byte[byteLen];

                Marshal.Copy(bitsPtr, _bufA, 0, byteLen);

                // 3-pass separable box blur (radius 6 on 0.25x image ~= smooth 24px Gaussian frost in ~0.2ms)
                const int radius = 6;
                for (int pass = 0; pass < 3; pass++)
                {
                    BoxBlurH(_bufA, _bufB, dsW, dsH, radius);
                    BoxBlurV(_bufB, _bufA, dsW, dsH, radius);
                }

                // Crop out the expanded margin and apply subtle macOS vibrancy saturation lift
                int cropPad = margin / 4;
                int cropW = Math.Max(2, dsW - cropPad * 2);
                int cropH = Math.Max(2, dsH - cropPad * 2);
                int cropStride = cropW * 4;
                byte[] outPixels = new byte[cropStride * cropH];

                float satBoost = isLightTheme ? 1.26f : 1.35f;

                fixed (byte* pSrc = _bufA)
                fixed (byte* pDst = outPixels)
                {
                    for (int y = 0; y < cropH; y++)
                    {
                        byte* sRow = pSrc + ((y + cropPad) * dsW + cropPad) * 4;
                        byte* dRow = pDst + y * cropStride;
                        for (int x = 0; x < cropW; x++)
                        {
                            int o = x * 4;
                            float b = sRow[o];
                            float g = sRow[o + 1];
                            float r = sRow[o + 2];

                            float luma = 0.299f * r + 0.587f * g + 0.114f * b;
                            r = luma + (r - luma) * satBoost;
                            g = luma + (g - luma) * satBoost;
                            b = luma + (b - luma) * satBoost;

                            dRow[o] = b < 0f ? (byte)0 : (b > 255f ? (byte)255 : (byte)b);
                            dRow[o + 1] = g < 0f ? (byte)0 : (g > 255f ? (byte)255 : (byte)g);
                            dRow[o + 2] = r < 0f ? (byte)0 : (r > 255f ? (byte)255 : (byte)r);
                            dRow[o + 3] = 255;
                        }
                    }
                }

                BitmapSource bmpSrc = BitmapSource.Create(cropW, cropH, 96, 96, PixelFormats.Bgra32, null, outPixels, cropStride);
                bmpSrc.Freeze();
                return bmpSrc;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (oldObj != IntPtr.Zero && memDC != IntPtr.Zero) NativeMethods.SelectObject(memDC, oldObj);
                if (hDib != IntPtr.Zero) NativeMethods.DeleteObject(hDib);
                if (memDC != IntPtr.Zero) NativeMethods.DeleteDC(memDC);
                if (screenDC != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screenDC);
            }
        }

        private static unsafe void BoxBlurH(byte[] src, byte[] dst, int w, int h, int r)
        {
            int div = r * 2 + 1;
            int wMinus1 = w - 1;
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                for (int y = 0; y < h; y++)
                {
                    byte* sRow = pSrc + y * w * 4;
                    byte* dRow = pDst + y * w * 4;
                    int sumB = 0, sumG = 0, sumR = 0;

                    for (int i = -r; i <= r; i++)
                    {
                        int xi = i < 0 ? 0 : (i > wMinus1 ? wMinus1 : i);
                        int o = xi * 4;
                        sumB += sRow[o];
                        sumG += sRow[o + 1];
                        sumR += sRow[o + 2];
                    }

                    for (int x = 0; x < w; x++)
                    {
                        int o = x * 4;
                        dRow[o] = (byte)(sumB / div);
                        dRow[o + 1] = (byte)(sumG / div);
                        dRow[o + 2] = (byte)(sumR / div);

                        int l = x - r; if (l < 0) l = 0;
                        int ri = x + r + 1; if (ri > wMinus1) ri = wMinus1;
                        int lo = l * 4;
                        int ro = ri * 4;
                        sumB += sRow[ro] - sRow[lo];
                        sumG += sRow[ro + 1] - sRow[lo + 1];
                        sumR += sRow[ro + 2] - sRow[lo + 2];
                    }
                }
            }
        }

        private static unsafe void BoxBlurV(byte[] src, byte[] dst, int w, int h, int r)
        {
            int div = r * 2 + 1;
            int hMinus1 = h - 1;
            int stride = w * 4;
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                for (int x = 0; x < w; x++)
                {
                    int colOff = x * 4;
                    int sumB = 0, sumG = 0, sumR = 0;

                    for (int i = -r; i <= r; i++)
                    {
                        int yi = i < 0 ? 0 : (i > hMinus1 ? hMinus1 : i);
                        byte* p = pSrc + yi * stride + colOff;
                        sumB += p[0];
                        sumG += p[1];
                        sumR += p[2];
                    }

                    for (int y = 0; y < h; y++)
                    {
                        byte* d = pDst + y * stride + colOff;
                        d[0] = (byte)(sumB / div);
                        d[1] = (byte)(sumG / div);
                        d[2] = (byte)(sumR / div);

                        int t = y - r; if (t < 0) t = 0;
                        int b = y + r + 1; if (b > hMinus1) b = hMinus1;
                        byte* pt = pSrc + t * stride + colOff;
                        byte* pb = pSrc + b * stride + colOff;
                        sumB += pb[0] - pt[0];
                        sumG += pb[1] - pt[1];
                        sumR += pb[2] - pt[2];
                    }
                }
            }
        }
    }
}
