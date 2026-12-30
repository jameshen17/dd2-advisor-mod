using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using Assets.Code.Actor;
using Assets.Code.UI;
using Assets.Code.UI.Canvases;
using Assets.Code.UI.Tooltips;
using UnityEngine;
using UnityEngine.UI;

namespace DD2Advisor
{
    internal sealed class Combat
    {
        private readonly FieldInfo button = Required(typeof(SkillButtonBhv), "m_ButtonBhv", typeof(Button));
        private readonly FieldInfo cachedActor = Required(typeof(CombatActorHitboxBhv), "m_CachedActorBhv", typeof(ActorBhv));
        private readonly FieldInfo image = Required(typeof(CombatActorHitboxBhv), "m_hitboxImage", typeof(Image));
        private readonly FieldInfo health = Required(typeof(ActorInfoUiBhv), "m_HealthBarObj", typeof(RectTransform));
        private readonly FieldInfo resistance = Required(typeof(AcademicViewUiBhv), "m_enemyResistancePosition", typeof(Transform));
        private readonly FieldInfo cachedInstance = Required(typeof(ActorBhv), "m_CachedActorInstance", typeof(ActorInstance));
        private readonly Projection projection = new Projection();
        private SkillButtonBhv[] buttons;
        private CombatActorHitboxBhv[] targets;
        private ActorInfoUiBhv[] bars;
        private SkillTooltipCanvasElementBhv[] tooltips;
        private AcademicViewUiBhv[] academic;
        private string round;
        private float nextLookup;
        private bool anchorMissing;

        internal void Clear() { buttons = null; round = null; }

        internal void SetRound(string value)
        {
            if (value == round) return;
            buttons = null;
            round = value;
        }

        private static T[] Loaded<T>() where T : Component
        {
            return Resources.FindObjectsOfTypeAll<T>().Where(item =>
                item != null && item.gameObject.scene.IsValid() && item.gameObject.scene.isLoaded).ToArray();
        }

        private void RefreshAnchors()
        {
            float now = Time.realtimeSinceStartup;
            if (buttons != null && (!anchorMissing || now < nextLookup)) return;
            anchorMissing = false;
            nextLookup = now + .25f;
            buttons = Loaded<SkillButtonBhv>();
            targets = Loaded<CombatActorHitboxBhv>();
            bars = Loaded<ActorInfoUiBhv>();
            tooltips = Loaded<SkillTooltipCanvasElementBhv>();
            academic = Loaded<AcademicViewUiBhv>();
        }

        internal string CheckLookup()
        {
            RefreshAnchors();
            string counts = buttons.Length + " skill buttons, " + targets.Length + " target hitboxes, " + bars.Length + " health bars";
            Clear();
            return counts;
        }

        private static FieldInfo Required(Type type, string name, Type fieldType)
        {
            var field = type.GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (field == null || field.FieldType != fieldType) throw new MissingFieldException(type.FullName, name);
            return field;
        }

        private RectTransform Hitbox(CombatActorHitboxBhv view)
        {
            if (view == null || !view.gameObject.activeInHierarchy) return null;
            var graphic = (Image)image.GetValue(view);
            return graphic == null ? null : graphic.rectTransform;
        }

        internal string AreaLabel(uint target)
        {
            RefreshAnchors();
            foreach (var hitbox in targets)
            {
                if (hitbox == null) continue;
                var actor = (ActorBhv)cachedActor.GetValue(hitbox);
                if (actor == null || actor.GetActorGuid() != target) continue;
                var instance = (ActorInstance)cachedInstance.GetValue(actor);
                if (instance != null)
                    return instance.TeamIndex == 0 ? "范围内队友" : instance.TeamIndex == 1 ? "范围内敌人" : null;
            }
            return null;
        }

        internal bool TargetDied(uint target, ProbeStamp probe)
        {
            if (!probe.WasLiving(target)) return false;
            RefreshAnchors();
            foreach (var hitbox in targets)
            {
                if (hitbox == null) continue;
                var actor = (ActorBhv)cachedActor.GetValue(hitbox);
                if (actor == null || actor.GetActorGuid() != target) continue;
                var instance = (ActorInstance)cachedInstance.GetValue(actor);
                return instance != null && !instance.IsLiving;
            }
            return false;
        }

        internal void Locate(Decision row, float scale, out Bounds2 skill, List<Bounds2> arrows)
        {
            skill = new Bounds2();
            RefreshAnchors();
            var source = Anchor.Unique(buttons, view => {
                if (view == null || !view.isActiveAndEnabled || view.ActorGuid != row.Actor || view.SkillId != row.Skill)
                    return false;
                var control = (Button)button.GetValue(view);
                return control != null && control.isActiveAndEnabled;
            });
            if (source != null)
                projection.ScreenBounds(((Button)button.GetValue(source)).transform as RectTransform, out skill);
            else if (row.TargetKind != "pass" && row.TargetKind != "move") anchorMissing = true;
            if (row.TargetKind == "pass" || row.TargetKind == "move" || row.TargetKind == "area") return;
            foreach (uint id in row.TargetIds.Length == 0 ? new[] { row.Target } : row.TargetIds)
            {
                var destination = Anchor.Unique(targets, view => {
                    if (Hitbox(view) == null) return false;
                    var actor = (ActorBhv)cachedActor.GetValue(view);
                    return actor != null && actor.isActiveAndEnabled && actor.GetActorGuid() == id;
                });
                var status = Anchor.Unique(bars, view => view != null && view.isActiveAndEnabled && view.ActorGuid == id);
                Bounds2 hitbox, bar;
                if (destination == null || status == null || !projection.ScreenBounds(Hitbox(destination), out hitbox) ||
                    !projection.ScreenBounds((RectTransform)health.GetValue(status), out bar))
                {
                    if (destination == null || status == null) anchorMissing = true;
                    arrows.Clear();
                    return;
                }
                float x = bar.X + bar.Width / 2 - 22 * scale;
                float y = hitbox.Y / scale < 150 ? 150 * scale : hitbox.Y - 42 * scale;
                arrows.Add(new Bounds2(x, y, 44 * scale, 34 * scale));
            }
            arrows.Sort((a, b) => a.X.CompareTo(b.X));
            for (int i = 1; i < arrows.Count; i++)
            {
                var left = arrows[i - 1];
                var right = arrows[i];
                float intrusion = left.X + left.Width - right.X;
                if (intrusion <= 0) continue;
                arrows[i - 1] = new Bounds2(Mathf.Max(0, left.X - intrusion / 2), left.Y, left.Width, left.Height);
                arrows[i] = new Bounds2(Mathf.Min(Screen.width - right.Width, right.X + intrusion / 2), right.Y, right.Width, right.Height);
            }
        }

        internal bool BottomCovered(Corner corner, float scale)
        {
            if (corner != Corner.BottomLeft && corner != Corner.BottomRight) return false;
            RefreshAnchors();
            Bounds2 box;
            if (corner == Corner.BottomLeft)
            {
                foreach (var tooltip in tooltips)
                    if (tooltip != null && tooltip.isActiveAndEnabled &&
                        projection.ScreenBounds(tooltip.transform as RectTransform, out box) &&
                        box.X < Screen.width / 3f && box.Y + box.Height > 970 * scale) return true;
            }
            else
            {
                foreach (var view in academic)
                {
                    if (view == null || !view.isActiveAndEnabled) continue;
                    var panel = resistance.GetValue(view) as RectTransform;
                    if (panel != null && panel.gameObject.activeInHierarchy && projection.ScreenBounds(panel, out box) &&
                        box.X > Screen.width * .66f && box.Y + box.Height > 950 * scale) return true;
                }
            }
            return false;
        }

        internal bool RightCovered(Bounds2 card, Bounds2 details, IList<Bounds2> arrows, float scale)
        {
            if (card.Width == 0) return false;
            RefreshAnchors();
            foreach (var arrow in arrows)
                if (Intersects(card, details, arrow, scale)) return true;
            foreach (var view in targets)
            {
                Bounds2 hit;
                if (projection.ScreenBounds(Hitbox(view), out hit) && Intersects(card, details, hit, scale)) return true;
            }
            return false;
        }

        internal static bool Intersects(Bounds2 a, Bounds2 b, Bounds2 physical, float scale)
        {
            var box = new Bounds2(physical.X / scale, physical.Y / scale, physical.Width / scale, physical.Height / scale);
            return Layout.Overlaps(a, box) || Layout.Overlaps(b, box);
        }
    }
}
