using System;
using System.Drawing;

namespace Skypro.Core.Common
{
    // Pure display-safe 1-px micro-step selector matching src/common/sd_cursor_step.h.
    public static class CursorStep
    {
        public static void ChooseMicroStepInBounds(
            double tx,
            double ty,
            double curX,
            double curY,
            RectangleF bounds,
            out sbyte outStepX,
            out sbyte outStepY)
        {
            sbyte sx = 0;
            sbyte sy = 0;
            double dx = tx - curX;
            double dy = ty - curY;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist > 1.5)
            {
                if (Math.Abs(dx) >= Math.Abs(dy))
                {
                    sx = dx >= 0.0 ? (sbyte)1 : (sbyte)-1;
                }
                else
                {
                    sy = dy >= 0.0 ? (sbyte)1 : (sbyte)-1;
                }
            }
            else
            {
                sx = 1;
            }

            if (bounds.Width >= 2.0f && bounds.Height >= 2.0f)
            {
                sbyte[,] cand = new sbyte[4, 2]
                {
                    { sx, sy },
                    { (sbyte)(-sx), (sbyte)(-sy) },
                    { sy, sx },
                    { (sbyte)(-sy), (sbyte)(-sx) }
                };
                for (int i = 0; i < 4; i++)
                {
                    double px = tx - cand[i, 0];
                    double py = ty - cand[i, 1];
                    if (px >= bounds.X && px < bounds.X + bounds.Width &&
                        py >= bounds.Y && py < bounds.Y + bounds.Height)
                    {
                        sx = cand[i, 0];
                        sy = cand[i, 1];
                        break;
                    }
                }
            }
            else if (tx <= 1.0 && sx > 0)
            {
                sx = -1;
            }

            outStepX = sx;
            outStepY = sy;
        }
    }
}
