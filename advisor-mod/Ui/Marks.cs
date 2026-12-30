using System.Collections.Generic;

namespace DD2Advisor
{
    internal sealed class Marks
    {
        private readonly Hud view;
        internal Marks(Hud view) { this.view = view; }
        internal void Hide() { view.HidePanel(); }

        internal void Draw(Bounds2 skill, IList<Bounds2> arrows, bool initial, bool contrast, float time, bool diamond)
        {
            float scale = view.Scale;
            var p = new UiPlan(contrast, scale, (s, size, bold) => 0);
            MarkerPlan.Draw(p, skill, arrows, scale, initial, contrast, time, diamond);
            view.Paint(p);
        }
    }
}
