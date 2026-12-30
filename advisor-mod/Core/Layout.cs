using System;

namespace DD2Advisor
{
    internal enum Corner { TopLeft, TopRight, BottomLeft, BottomRight }

    internal static class Layout
    {
        internal static float PanelWidth(Bounds2 safe, int percent)
        {
            float aspectWidth = Math.Min(safe.Width, safe.Height * 16 / 9);
            float scale = Math.Max(.8f, safe.Height / 1080) * percent / 100;
            return Math.Min(520 * scale, aspectWidth * .48f);
        }

        internal static Bounds2 Panel(Bounds2 safe, Corner preferred, int percent, float textHeight, Bounds2[] obstacles)
        {
            float aspectWidth = Math.Min(safe.Width, safe.Height * 16 / 9);
            float offset = (safe.Width - aspectWidth) / 2;
            float scale = Math.Max(.8f, safe.Height / 1080) * percent / 100;
            float width = PanelWidth(safe, percent);
            float height = Math.Max(42 * scale, textHeight + 16);
            if (width < 180 || height + 40 * scale > safe.Height) return new Bounds2();
            for (int attempt = 0; attempt < 4; attempt++)
            {
                int corner = ((int)preferred) ^ attempt;
                bool right = (corner & 1) != 0;
                bool bottom = (corner & 2) != 0;
                float margin = 20 * scale;
                float x = safe.X + offset + (right ? aspectWidth - width - margin : margin);
                float y = safe.Y + (bottom ? safe.Height - height - margin : margin);
                var candidate = new Bounds2(x, y, width, height);
                if (!Array.Exists(obstacles, item => Overlaps(candidate, item))) return candidate;
            }
            return new Bounds2();
        }

        internal static bool Overlaps(Bounds2 a, Bounds2 b)
        {
            return a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0 &&
                a.X < b.X + b.Width && a.X + a.Width > b.X &&
                a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
        }
    }
}
