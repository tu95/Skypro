using System;
using System.Drawing;

namespace Skypro.Core.Common
{
    // Windows taskbar-aware anchored popover placement (mirroring src/ui/PanelGeometry.swift).
    // Supports bottom, top, left, and right taskbar edges and multi-monitor WorkingArea clamping.
    public static class PanelGeometry
    {
        private const int EdgeMargin = 10;
        private const int BarGap = 8;

        public static Rectangle FallbackFrame(Size size, Rectangle workingArea)
        {
            int x = workingArea.Right - size.Width - EdgeMargin;
            int y = workingArea.Bottom - size.Height - BarGap;
            x = Math.Max(workingArea.Left + EdgeMargin, x);
            y = Math.Max(workingArea.Top + EdgeMargin, y);
            return new Rectangle(x, y, size.Width, size.Height);
        }

        public static Rectangle AnchoredFrame(Size size, Point anchorPoint, Rectangle monitorBounds, Rectangle workingArea)
        {
            int x;
            int y;

            bool taskbarTop = workingArea.Top > monitorBounds.Top;
            bool taskbarLeft = workingArea.Left > monitorBounds.Left;
            bool taskbarRight = workingArea.Right < monitorBounds.Right;

            if (taskbarTop)
            {
                x = anchorPoint.X - size.Width / 2;
                y = workingArea.Top + BarGap;
            }
            else if (taskbarLeft)
            {
                x = workingArea.Left + BarGap;
                y = anchorPoint.Y - size.Height / 2;
            }
            else if (taskbarRight)
            {
                x = workingArea.Right - size.Width - BarGap;
                y = anchorPoint.Y - size.Height / 2;
            }
            else
            {
                // Standard bottom taskbar
                x = anchorPoint.X - size.Width / 2;
                y = workingArea.Bottom - size.Height - BarGap;
            }

            if (x + size.Width > workingArea.Right - EdgeMargin)
            {
                x = workingArea.Right - size.Width - EdgeMargin;
            }
            if (x < workingArea.Left + EdgeMargin)
            {
                x = workingArea.Left + EdgeMargin;
            }
            if (y + size.Height > workingArea.Bottom - EdgeMargin)
            {
                y = workingArea.Bottom - size.Height - EdgeMargin;
            }
            if (y < workingArea.Top + EdgeMargin)
            {
                y = workingArea.Top + EdgeMargin;
            }

            return new Rectangle(x, y, size.Width, size.Height);
        }
    }
}
