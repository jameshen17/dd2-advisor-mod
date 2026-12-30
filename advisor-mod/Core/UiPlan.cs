using System;
using System.Collections.Generic;
using System.Globalization;

namespace DD2Advisor
{
    internal sealed class UiNode
    {
        internal Bounds2 Rect;
        internal string Text, Action, Shape;
        internal uint Color;
        internal float Font, Angle;
        internal bool Bold, Center;
    }

    internal sealed class UiPlan
    {
        internal readonly List<UiNode> Nodes = new List<UiNode>();
        private readonly uint[] palette;
        private readonly Func<string, float, bool, float> measure;
        private readonly float absoluteMinimum;
        internal Bounds2 Main, Expanded;
        internal bool AllowGuide;

        internal UiPlan(bool contrast, float screenScale, Func<string, float, bool, float> measure)
        {
            palette = contrast ? UiStyle.Contrast : UiStyle.Normal;
            absoluteMinimum = 10 / Math.Max(.1f, screenScale);
            this.measure = measure;
        }

        internal uint Color(Ink ink) { return palette[(int)ink]; }
        internal static uint Alpha(uint color, byte alpha) { return color & 0xffffff | (uint)alpha << 24; }

        internal void Shape(string kind, Bounds2 rect, uint color, float angle = 0)
        {
            if (rect.Width > 0 && rect.Height > 0)
                Nodes.Add(new UiNode { Shape = kind, Rect = rect, Color = color, Angle = angle });
        }

        internal void Line(float x1, float y1, float x2, float y2, float stroke, uint color)
        {
            double dx = x2 - x1, dy = y2 - y1;
            float width = (float)Math.Sqrt(dx * dx + dy * dy);
            Shape("box", B((x1 + x2 - width) / 2, (y1 + y2 - stroke) / 2, width, stroke),
                color, (float)(Math.Atan2(dy, dx) * 180 / Math.PI));
        }

        internal void Frame(Bounds2 r, Ink edge, float stroke, bool pins, uint? fill = null)
        {
            Shape("box", r, fill ?? Color(Ink.Background));
            Outline(r, stroke, Color(edge));
            if (!pins) return;
            Shape("box", B(r.X - 3.5f, r.Y - 3.5f, 7, 7), Color(edge == Ink.Bad ? edge : Ink.Gold), 45);
            Shape("box", B(r.X + r.Width - 3.5f, r.Y - 3.5f, 7, 7), Color(edge == Ink.Bad ? edge : Ink.Gold), 45);
        }

        internal void Outline(Bounds2 r, float stroke, uint color)
        {
            Shape("box", B(r.X, r.Y, r.Width, stroke), color);
            Shape("box", B(r.X, r.Y + r.Height - stroke, r.Width, stroke), color);
            Shape("box", B(r.X, r.Y, stroke, r.Height), color);
            Shape("box", B(r.X + r.Width - stroke, r.Y, stroke, r.Height), color);
        }

        internal void Label(string text, Bounds2 rect, float size, Ink ink, bool bold = false,
                            bool centered = false, bool clip = true)
        {
            if (String.IsNullOrEmpty(text) || rect.Width <= 0 || rect.Height <= 0) return;
            float font = Math.Max(absoluteMinimum, size);
            string value = clip ? Fit(text, rect.Width, font, bold) : text;
            if (value.Length != 0) Nodes.Add(new UiNode {
                Rect = rect, Text = value, Color = Color(ink), Font = font, Bold = bold, Center = centered
            });
        }

        internal float Measure(string text, float size, bool bold)
        {
            return measure(text, Math.Max(absoluteMinimum, size), bold);
        }

        internal string Fit(string text, float width, float size, bool bold)
        {
            if (Measure(text, size, bold) <= width) return text;
            if (Measure("…", size, bold) > width) return "";
            var chars = StringInfo.ParseCombiningCharacters(text);
            int low = 0, high = chars.Length - 1;
            while (low < high)
            {
                int mid = (low + high + 1) / 2;
                if (Measure(text.Substring(0, chars[mid]) + "…", size, bold) <= width) low = mid;
                else high = mid - 1;
            }
            return text.Substring(0, chars[low]) + "…";
        }

        internal void Control(string text, string action, Bounds2 rect, Ink edge, float size = UiStyle.Body,
                              bool selected = false, string icon = null, float? hitHeight = null)
        {
            Frame(rect, edge, 1, false, Alpha(Color(edge), selected ? (byte)54 : (byte)20));
            if (icon != null) Icon(icon, rect, Color(edge));
            else Label(text, B(rect.X + 3, rect.Y, rect.Width - 6, rect.Height), size, edge, false, true);
            float height = hitHeight ?? rect.Height;
            Nodes.Add(new UiNode { Rect = B(rect.X, rect.Y + (rect.Height - height) / 2, rect.Width, height), Action = action });
        }

        internal void Toggle(string prefix, string state, string action, Bounds2 rect, float size,
            Ink ink, bool on, byte? alpha = null, float? hitHeight = null, float scale = 1)
        {
            Frame(rect, ink, 1, false, alpha.HasValue ? Alpha(Color(ink), alpha.Value)
                : on ? Alpha(Color(ink), 51) : 0x0dffffff);
            float prefixW = Measure(prefix, size, false), stateW = Measure(state, size, false);
            float x = rect.X + (rect.Width - prefixW - stateW - 15 * scale) / 2;
            Label(prefix, B(x, rect.Y, prefixW + 1, rect.Height), size, ink);
            Shape("box", B(x + prefixW + 4 * scale, rect.Y + (rect.Height - 7 * scale) / 2,
                7 * scale, 7 * scale), Color(ink), 45);
            Label(state, B(x + prefixW + 15 * scale, rect.Y, stateW + 1, rect.Height), size, ink);
            if (action != null)
            {
                float h = hitHeight ?? rect.Height;
                Nodes.Add(new UiNode { Rect = B(rect.X, rect.Y + (rect.Height - h) / 2, rect.Width, h), Action = action });
            }
        }

        internal void Icon(string icon, Bounds2 rect, uint color)
        {
            float x = rect.X + rect.Width / 2, y = rect.Y + rect.Height / 2;
            if (icon == "close")
            {
                Line(x - 4, y - 4, x + 4, y + 4, 1.5f, color);
                Line(x + 4, y - 4, x - 4, y + 4, 1.5f, color);
                return;
            }
            if (icon == "check")
            {
                Line(x - 5, y, x - 1, y + 4, 1.6f, color);
                Line(x - 1, y + 4, x + 5, y - 4, 1.6f, color);
                return;
            }
            for (int i = 0; i < 8; i++)
            {
                double angle = i * Math.PI / 4;
                Shape("box", B(x - 1.3f + 5 * (float)Math.Cos(angle),
                    y - 1.3f + 5 * (float)Math.Sin(angle), 2.6f, 2.6f), color, i * 45);
            }
            Shape("ring", B(x - 4, y - 4, 8, 8), color);
        }

        internal static Bounds2 B(float x, float y, float w, float h) { return new Bounds2(x, y, w, h); }
    }
}
