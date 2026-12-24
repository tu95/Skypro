using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Skypro.App
{
    // Programmatic tri-state paper-plane tray icon matching macOS status bar:
    //   0 active = hollow outline
    //   1 active = half-filled
    //   2 active = solid dark
    public static class TrayIconRenderer
    {
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static Icon CreatePaperPlaneIcon(int activeCount, bool darkTaskbar)
        {
            const int size = 32;
            using (Bitmap bmp = new Bitmap(size, size))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                Color strokeColor = darkTaskbar ? Color.FromArgb(245, 248, 255) : Color.FromArgb(20, 28, 46);
                Color fillColor = activeCount >= 2
                    ? (darkTaskbar ? Color.FromArgb(245, 248, 255) : Color.FromArgb(20, 28, 46))
                    : Color.FromArgb(26, 117, 252);

                PointF[] wing = new PointF[]
                {
                    new PointF(4f, 15.5f),
                    new PointF(28f, 5f),
                    new PointF(21f, 27f),
                    new PointF(14.5f, 18.5f)
                };

                PointF[] halfUpper = new PointF[]
                {
                    new PointF(4f, 15.5f),
                    new PointF(28f, 5f),
                    new PointF(14.5f, 18.5f)
                };

                if (activeCount >= 2)
                {
                    using (Brush b = new SolidBrush(fillColor))
                    {
                        g.FillPolygon(b, wing);
                    }
                }
                else if (activeCount == 1)
                {
                    using (Brush b = new SolidBrush(fillColor))
                    {
                        g.FillPolygon(b, halfUpper);
                    }
                }

                using (Pen pen = new Pen(strokeColor, 2.2f))
                {
                    pen.LineJoin = LineJoin.Round;
                    g.DrawPolygon(pen, wing);
                    g.DrawLine(pen, 28f, 5f, 14.5f, 18.5f);
                }

                if (activeCount == 2)
                {
                    using (Brush dot = new SolidBrush(Color.FromArgb(13, 173, 115)))
                    {
                        g.FillEllipse(dot, 21f, 20f, 8f, 8f);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }
    }
}
