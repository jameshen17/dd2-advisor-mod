using System;
using System.Collections.Generic;

namespace DD2Advisor
{
    internal struct Bounds2
    {
        internal readonly float X, Y, Width, Height;
        internal Bounds2(float x, float y, float width, float height)
        {
            X = x; Y = y; Width = width; Height = height;
        }

        internal bool IsVisible(float screenWidth, float screenHeight)
        {
            return Width > 0 && Height > 0 && X >= 0 && Y >= 0 &&
                X + Width <= screenWidth && Y + Height <= screenHeight;
        }
    }

    internal static class Anchor
    {
        internal static T Unique<T>(IEnumerable<T> candidates, Func<T, bool> matches) where T : class
        {
            T match = null;
            foreach (T candidate in candidates)
            {
                if (!matches(candidate)) continue;
                if (match != null) return null;
                match = candidate;
            }
            return match;
        }

        internal static Bounds2 Aim(Bounds2 target)
        {
            return new Bounds2(target.X + target.Width / 2 - 20, target.Y - 28, 40, 24);
        }
    }
}
