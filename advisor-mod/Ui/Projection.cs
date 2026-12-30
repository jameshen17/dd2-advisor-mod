using UnityEngine;

namespace DD2Advisor
{
    internal sealed class Projection
    {
        private readonly Vector3[] corners = new Vector3[4];

        internal bool ScreenBounds(RectTransform anchor, out Bounds2 screen)
        {
            screen = new Bounds2();
            if (anchor == null || !anchor.gameObject.activeInHierarchy) return false;
            var canvas = anchor.GetComponentInParent<Canvas>();
            if (canvas == null) return false;
            var root = canvas.rootCanvas;
            Camera camera = null;
            if (root.renderMode != RenderMode.ScreenSpaceOverlay)
            {
                camera = root.worldCamera != null ? root.worldCamera : Camera.main;
                if (camera == null) return false;
            }
            anchor.GetWorldCorners(corners);
            float xmin = float.PositiveInfinity, ymin = float.PositiveInfinity;
            float xmax = float.NegativeInfinity, ymax = float.NegativeInfinity;
            foreach (var corner in corners)
            {
                Vector3 point = camera == null ? corner : camera.WorldToScreenPoint(corner);
                if (camera != null && point.z <= 0) return false;
                float y = Screen.height - point.y;
                xmin = Mathf.Min(xmin, point.x);
                xmax = Mathf.Max(xmax, point.x);
                ymin = Mathf.Min(ymin, y);
                ymax = Mathf.Max(ymax, y);
            }
            screen = new Bounds2(xmin, ymin, xmax - xmin, ymax - ymin);
            return screen.IsVisible(Screen.width, Screen.height);
        }
    }
}
