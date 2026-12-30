using System;
using System.Collections.Generic;

namespace DD2Advisor
{
    internal static class MarkerPlan
    {
        internal static void Draw(UiPlan p, Bounds2 skill, IList<Bounds2> arrows,
            float scale, bool initial, bool contrast, float time, bool diamond)
        {
            if (initial) return;
            uint gold = p.Color(Ink.Gold);
            byte alpha = (byte)(255 * (contrast ? 1f : .65f + .35f * (float)Math.Sin(5 * time)));
            uint ink = UiPlan.Alpha(gold, alpha), black = UiPlan.Alpha(0, alpha);
            if (skill.Width > 0)
            {
                Bounds2 r = UiPlan.B(skill.X / scale, skill.Y / scale, skill.Width / scale, skill.Height / scale);
                float pad = contrast ? 3 : 4, stroke = contrast ? 4 : 3;
                float x = r.X - pad, y = r.Y - pad, w = r.Width + 2 * pad, h = r.Height + 2 * pad;
                if (diamond)
                {
                    float center = r.X + r.Width / 2, middle = r.Y + r.Height / 2;
                    float radius = 72 / (float)Math.Sqrt(2);
                    DrawEdge(p, center - radius, middle, center, middle - radius, stroke, ink, black);
                    DrawEdge(p, center, middle - radius, center + radius, middle, stroke, ink, black);
                    DrawEdge(p, center + radius, middle, center, middle + radius, stroke, ink, black);
                    DrawEdge(p, center, middle + radius, center - radius, middle, stroke, ink, black);
                    x = center - radius / 2; y = middle - radius / 2;
                }
                else
                {
                    p.Outline(UiPlan.B(x - 1, y - 1, w + 2, h + 2), stroke + 2, black);
                    p.Outline(UiPlan.B(x, y, w, h), stroke, ink);
                }
                p.Shape("box", UiPlan.B(x - 7, y - 7, 15, 15), black, 45);
                p.Shape("box", UiPlan.B(x - 6, y - 6, 13, 13), ink, 45);
            }
            foreach (var arrow in arrows)
            {
                float x = (arrow.X + arrow.Width / 2) / scale, y = arrow.Y / scale;
                uint edge = 0xff000000, fill = gold;
                DrawEdge(p, x - 18, y + 5, x, y + 29, 8, fill, edge, 3);
                DrawEdge(p, x, y + 29, x + 18, y + 5, 8, fill, edge, 3);
                p.Shape("box", UiPlan.B(x - 3, y + 24, 6, 6), fill, 45);
            }
        }

        private static void DrawEdge(UiPlan p, float x, float y, float x2, float y2, float w, uint fill, uint edge, float border = 1)
        {
            p.Line(x, y, x2, y2, w + 2 * border, edge);
            p.Line(x, y, x2, y2, w, fill);
        }
    }
}
