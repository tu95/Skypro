using System;
using System.Drawing;
using System.Drawing.Imaging;
using Skypro.Core.Native;

namespace Skypro.Core.Mirror
{
    public struct CaptureFrameResult
    {
        public bool Succeeded;
        public bool KernelBlockedBlank;
        public Bitmap Frame;
    }

    // Pluggable capture source interface so zero-injection mirror rendering can consume
    // PrintWindow frames today or future virtual display/loopback capture sources cleanly.
    public interface ICaptureSource
    {
        string Name { get; }
        CaptureFrameResult CaptureWindow(IntPtr hwnd, Size targetSize, uint displayAffinity);
    }

    public sealed class PrintWindowCaptureSource : ICaptureSource
    {
        public string Name
        {
            get { return "PrintWindow"; }
        }

        public CaptureFrameResult CaptureWindow(IntPtr hwnd, Size targetSize, uint displayAffinity)
        {
            CaptureFrameResult res = new CaptureFrameResult();
            if (hwnd == IntPtr.Zero || targetSize.Width <= 0 || targetSize.Height <= 0)
            {
                return res;
            }

            Bitmap bmp = new Bitmap(targetSize.Width, targetSize.Height, PixelFormat.Format32bppArgb);
            bool captured = false;
            using (Graphics g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                try
                {
                    captured = Win32Native.PrintWindow(hwnd, hdc, 0u);
                    if (!captured)
                    {
                        captured = Win32Native.PrintWindow(hwnd, hdc, Win32Native.PW_RENDERFULLCONTENT);
                    }
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }

            if (!captured)
            {
                bmp.Dispose();
                return res;
            }

            // Detect Windows DWM/win32kfull kernel zeroing of cross-process WDA_EXCLUDEFROMCAPTURE windows.
            if (displayAffinity != Win32Native.WDA_NONE && LooksUniformlyBlank(bmp))
            {
                bmp.Dispose();
                res.KernelBlockedBlank = true;
                return res;
            }

            res.Succeeded = true;
            res.Frame = bmp;
            return res;
        }

        private static bool LooksUniformlyBlank(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            int[] xs = new int[] { w / 4, w / 2, (w * 3) / 4 };
            int[] ys = new int[] { h / 4, h / 2, (h * 3) / 4 };
            for (int yi = 0; yi < ys.Length; yi++)
            {
                for (int xi = 0; xi < xs.Length; xi++)
                {
                    int x = Math.Max(0, Math.Min(w - 1, xs[xi]));
                    int y = Math.Max(0, Math.Min(h - 1, ys[yi]));
                    Color c = bmp.GetPixel(x, y);
                    if (c.R != 0 || c.G != 0 || c.B != 0)
                    {
                        return false;
                    }
                }
            }
            return true;
        }
    }
}
