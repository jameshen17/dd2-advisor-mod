using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace DD2Advisor
{
    internal sealed class Hud
    {
        internal readonly GameObject Root;
        internal readonly RectTransform Surface;
        private readonly Canvas canvas;
        private readonly FontSet fonts;
        private readonly List<Visual> slots = new List<Visual>();
        private readonly List<UiNode> actions = new List<UiNode>();
        internal SettingsState Preferences;
        private CanvasGroup group;
        private static Sprite circle;

        internal Hud(Transform owner, int order, string name, FontSet fonts, bool acceptsPointer)
        {
            this.fonts = fonts;
            Root = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(CanvasGroup));
            Root.transform.SetParent(owner, false);
            canvas = Root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = order;
            var scaler = Root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(UiStyle.ReferenceWidth, UiStyle.ReferenceHeight);
            scaler.matchWidthOrHeight = .5f;
            group = Root.GetComponent<CanvasGroup>();
            group.blocksRaycasts = acceptsPointer;
            group.interactable = acceptsPointer;
            if (acceptsPointer) Root.AddComponent<GraphicRaycaster>();
            Surface = Root.GetComponent<RectTransform>();
        }

        internal float Scale
        {
            get { return Mathf.Sqrt(Mathf.Max(1, Screen.width) / (float)UiStyle.ReferenceWidth *
                (Mathf.Max(1, Screen.height) / (float)UiStyle.ReferenceHeight)); }
        }
        internal float Width { get { return Screen.width / Scale; } }
        internal float Height { get { return Screen.height / Scale; } }
        internal float Opacity { set { group.alpha = value; } }

        internal void CheckCanvas()
        {
            if (!canvas.isActiveAndEnabled || canvas.renderMode != RenderMode.ScreenSpaceOverlay)
                throw new InvalidOperationException("overlay canvas unavailable");
        }

        internal void HidePanel()
        {
            actions.Clear();
            Root.SetActive(false);
        }

        internal string Hit(Vector2 point)
        {
            if (!Root.activeSelf) return null;
            float x = point.x / Scale, y = (Screen.height - point.y) / Scale;
            for (int i = actions.Count - 1; i >= 0; --i)
            {
                var rect = actions[i].Rect;
                if (x >= rect.X && x < rect.X + rect.Width && y >= rect.Y && y < rect.Y + rect.Height)
                    return actions[i].Action;
            }
            return null;
        }

        internal void Paint(UiPlan plan)
        {
            if (plan.Nodes.Count == 0) { HidePanel(); return; }
            if (Preferences != null) PanelPlan.Guide(plan, Preferences, Width, Height);
            Root.SetActive(true);
            actions.Clear();
            int count = 0;
            foreach (var node in plan.Nodes)
            {
                if (node.Action != null) actions.Add(node);
                while (slots.Count <= count) slots.Add(new Visual(Surface, fonts));
                slots[count++].Paint(node);
            }
            for (int i = count; i < slots.Count; i++) slots[i].Hide();
        }

        internal static T CreateGraphic<T>(string name, Transform parent) where T : Graphic
        {
            var node = new GameObject(name, typeof(RectTransform));
            node.transform.SetParent(parent, false);
            var graphic = node.AddComponent<T>();
            graphic.raycastTarget = false;
            return graphic;
        }

        private static Color32 ToColor(uint rgba)
        {
            return new Color32((byte)(rgba >> 16), (byte)(rgba >> 8), (byte)rgba, (byte)(rgba >> 24));
        }

        private static Sprite Ring()
        {
            if (circle != null) return circle;
            const int side = 32;
            var texture = new Texture2D(side, side, TextureFormat.RGBA32, false);
            var pixels = new Color32[side * side];
            for (int i = 0; i < pixels.Length; i++)
            {
                float x = i % side - 15.5f, y = i / side - 15.5f;
                float radius = Mathf.Sqrt(x * x + y * y);
                pixels[i] = new Color32(255, 255, 255, radius >= 9 && radius <= 15 ? (byte)255 : (byte)0);
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            circle = Sprite.Create(texture, new Rect(0, 0, side, side), new Vector2(.5f, .5f));
            return circle;
        }

        private sealed class Visual
        {
            private readonly RectTransform root;
            private readonly Image image;
            private readonly Text fallback;
            private readonly TextMeshProUGUI tmp;
            private readonly FontSet fonts;
            private UiNode previous;

            internal Visual(Transform parent, FontSet fonts)
            {
                this.fonts = fonts;
                root = new GameObject("Advisor draw element", typeof(RectTransform)).GetComponent<RectTransform>();
                root.SetParent(parent, false);
                image = CreateGraphic<Image>("Shape", root);
                fallback = CreateGraphic<Text>("System text", root);
                fallback.supportRichText = false;
                fallback.horizontalOverflow = HorizontalWrapMode.Overflow;
                fallback.verticalOverflow = VerticalWrapMode.Overflow;
                var outline = fallback.gameObject.AddComponent<Outline>();
                outline.effectColor = Color.black;
                outline.effectDistance = new Vector2(1, -1);
                if (fonts != null && fonts.Tmp != null)
                {
                    tmp = CreateGraphic<TextMeshProUGUI>("Game text", root);
                    tmp.font = fonts.Tmp;
                    tmp.richText = false;
                    tmp.textWrappingMode = TextWrappingModes.NoWrap;
                    tmp.overflowMode = TextOverflowModes.Overflow;
                    tmp.outlineWidth = .13f;
                    tmp.outlineColor = Color.black;
                    Stretch(tmp.rectTransform);
                }
                Stretch(image.rectTransform);
                Stretch(fallback.rectTransform);
            }

            private static void Stretch(RectTransform rect)
            {
                rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
                rect.offsetMin = rect.offsetMax = Vector2.zero;
            }

            internal void Hide() { root.gameObject.SetActive(false); }

            internal void Paint(UiNode node)
            {
                if (!root.gameObject.activeSelf) root.gameObject.SetActive(true);
                if (previous != null && previous.Text == node.Text && previous.Action == node.Action &&
                    previous.Shape == node.Shape && previous.Color == node.Color && previous.Font == node.Font &&
                    previous.Angle == node.Angle && previous.Bold == node.Bold && previous.Center == node.Center &&
                    previous.Rect.Equals(node.Rect)) return;
                previous = node;
                Bounds2 rect = node.Rect;
                root.anchorMin = root.anchorMax = new Vector2(0, 1);
                root.pivot = new Vector2(.5f, .5f);
                root.anchoredPosition = new Vector2(rect.X + rect.Width / 2, -rect.Y - rect.Height / 2);
                root.sizeDelta = new Vector2(rect.Width, rect.Height);
                root.localRotation = Quaternion.Euler(0, 0, -node.Angle);
                bool text = node.Text != null;
                bool gameFont = text && tmp != null && fonts.UseTmp(node.Text);
                bool hit = node.Action != null || node.Shape == "modal";
                image.enabled = !text;
                image.raycastTarget = hit;
                image.color = node.Action != null ? (Color32)Color.clear : ToColor(node.Color);
                image.sprite = node.Shape == "ring" ? Ring() : null;
                if (tmp != null)
                {
                    tmp.enabled = gameFont;
                    if (gameFont)
                    {
                        tmp.SetText(node.Text);
                        tmp.fontSize = node.Font;
                        tmp.fontStyle = node.Bold ? FontStyles.Bold : FontStyles.Normal;
                        tmp.alignment = node.Center ? TextAlignmentOptions.Center : TextAlignmentOptions.MidlineLeft;
                        tmp.color = ToColor(node.Color);
                    }
                }
                fallback.enabled = text && !gameFont;
                if (!fallback.enabled) return;
                fallback.font = fonts.SystemFont;
                fallback.text = node.Text;
                fallback.fontSize = Mathf.CeilToInt(node.Font);
                fallback.fontStyle = node.Bold ? FontStyle.Bold : FontStyle.Normal;
                fallback.alignment = node.Center ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
                fallback.color = ToColor(node.Color);
            }
        }
    }

    internal sealed class FontSet : IDisposable
    {
        private readonly TextGenerator generator = new TextGenerator();
        private readonly TextMeshProUGUI measureTmp;
        private readonly Dictionary<string, bool> supported = new Dictionary<string, bool>();
        private readonly Dictionary<string, float> measured = new Dictionary<string, float>();
        internal readonly Font SystemFont;
        internal readonly TMP_FontAsset Tmp;

        internal FontSet(Transform parent)
        {
            const string sample = "战斗顾问 · 自动出招 → 老兵 · 胜率 72%…";
            foreach (var candidate in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                if (candidate != null && sample.ToCharArray().AllGlyphs(candidate))
                { Tmp = candidate; break; }
            SystemFont = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei" }, 20);
            if (SystemFont == null && Tmp == null) throw new InvalidOperationException("Chinese font unavailable");
            if (Tmp != null)
            {
                measureTmp = Hud.CreateGraphic<TextMeshProUGUI>("Measure", parent);
                measureTmp.font = Tmp;
                measureTmp.richText = false;
                measureTmp.gameObject.SetActive(false);
            }
        }

        internal bool UseTmp(string text)
        {
            bool value;
            if (Tmp == null) return false;
            if (supported.TryGetValue(text, out value)) return value;
            if (supported.Count > 2048) supported.Clear();
            return supported[text] = text.ToCharArray().AllGlyphs(Tmp);
        }

        internal float Measure(string text, float font, bool bold)
        {
            if (text.Length == 0) return 0;
            string key = (bold ? "b" : "n") + font.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "|" + text;
            float result;
            if (measured.TryGetValue(key, out result)) return result;
            if (measured.Count > 4096) measured.Clear();
            if (UseTmp(text))
            {
                measureTmp.fontSize = font;
                measureTmp.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
                result = measureTmp.GetPreferredValues(text, 10000, 10000).x + 1;
            }
            else
            {
                var settings = new TextGenerationSettings {
                    font = SystemFont, fontSize = Mathf.CeilToInt(font), scaleFactor = 1,
                    fontStyle = bold ? FontStyle.Bold : FontStyle.Normal, color = Color.white,
                    generationExtents = new Vector2(10000, 1000), horizontalOverflow = HorizontalWrapMode.Overflow
                };
                result = SystemFont == null ? text.Length * font : generator.GetPreferredWidth(text, settings) + 1;
            }
            return measured[key] = result;
        }

        public void Dispose()
        {
            ((IDisposable)generator).Dispose();
            if (measureTmp != null) UnityEngine.Object.Destroy(measureTmp.gameObject);
            if (SystemFont != null) UnityEngine.Object.Destroy(SystemFont);
        }
    }

    internal static class Glyphs
    {
        internal static bool AllGlyphs(this char[] chars, TMP_FontAsset font)
        {
            foreach (char c in chars)
                if (!Char.IsWhiteSpace(c) && !font.HasCharacter(c, true, false)) return false;
            return true;
        }
    }
}
