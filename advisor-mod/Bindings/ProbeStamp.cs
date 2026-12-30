using System;
using System.Globalization;
using Assets.Code.Actor;
using Assets.Code.Combat;
using BepInEx;
using BepInEx.Bootstrap;
using DD2ProbeContract;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal sealed class ProbeStamp
    {
        internal const string ProbeId = Compatibility.ProbeId;
        private readonly TurnGuard live;
        private readonly Compatibility compatibility;
        private readonly BaseUnityPlugin probe;
        private readonly ProbeLayout layout;
        private string stream, battle, stampedBattle, stampedStream;
        private long sequence;

        internal string Stream { get { return stream; } }
        internal string Battle { get { return battle; } }
        internal long Sequence { get { return sequence; } }
        internal int Round { get { return combatRound; } }
        internal string Key { get; private set; }
        internal string Selected { get; private set; }
        internal string Fingerprint { get; private set; }
        private JObject stamped;
        internal string CombatRound { get; private set; }
        private int combatRound = -1;
        internal ActorInstance Actor { get; private set; }

        internal ProbeStamp(Compatibility compatibility)
        {
            this.compatibility = compatibility;
            PluginInfo info;
            if (!compatibility.Poll() || !Chainloader.PluginInfos.TryGetValue(ProbeId, out info) || info.Instance == null)
                throw new InvalidOperationException("probe_missing");
            probe = info.Instance;
            var type = probe.GetType();
            if (info.Metadata.Version.ToString() != ProbeVersion.Value ||
                type.Module.ModuleVersionId.ToString() != ProbeVersion.Mvid)
                throw new InvalidOperationException("probe_version");
            live = new TurnGuard(probe);
            layout = new ProbeLayout(type, typeof(ActorInstance), typeof(BattleStateMachine));
        }

        internal bool Oversized { get; private set; }

        internal bool Refresh()
        {
            Actor = null;
            Oversized = false;
            var machine = (BattleStateMachine)layout.Machine.GetValue(probe);
            if (machine == null || machine.GetState() != BattleState.IN_TURN_SELECT ||
                !(bool)layout.Selecting.GetValue(probe)) return false;
            var actor = (ActorInstance)layout.Actor.GetValue(probe);
            var row = (JObject)layout.Frame.GetValue(probe);
            Oversized = row != null && ReferenceEquals(row, layout.Oversized.GetValue(probe));
            if (Oversized) return false;
            if (row != null && (string)row["kind"] == "state" && !SnapshotStamp.HasCurrentHp(row))
            {
                compatibility.Stop(GuardChecks.PackageMismatch);
                return false;
            }
            if (row != null && (string)row["kind"] == "state" &&
                (row["action_generation"] == null || row["action_step"] == null || row["total_turns"] == null))
            {
                compatibility.Stop("战斗读取组件缺少行动编号");
                return false;
            }
            if (!live.Current(machine, actor, row)) return false;
            var nextStream = (string)row["stream"];
            var nextBattle = (string)row["battle"];
            var nextSequence = (long?)row["seq"];
            if (String.IsNullOrEmpty(nextStream) || String.IsNullOrEmpty(nextBattle) ||
                !nextSequence.HasValue || nextSequence <= 0 ||
                nextSequence != (long)layout.SelectionTurn.GetValue(probe))
                return false;
            if (stream != nextStream || battle != nextBattle || sequence != nextSequence)
            {
                stream = nextStream;
                battle = nextBattle;
                sequence = nextSequence.Value;
                Key = stream + ":" + battle + ":" + sequence.ToString(CultureInfo.InvariantCulture);
            }
            if (!Object.ReferenceEquals(stamped, row))
            {
                Fingerprint = SnapshotStamp.Compute(row);
                stamped = row;
            }
            if (Fingerprint == null) return false;
            int round = (int?)row["round"] ?? 0;
            if (round != combatRound || CombatRound == null || stampedBattle != battle || stampedStream != stream)
            {
                combatRound = round;
                stampedBattle = battle;
                stampedStream = stream;
                CombatRound = stream + ":" + battle + ":" + round.ToString(CultureInfo.InvariantCulture);
            }
            Selected = actor.GetSelectedSkillId() ?? "";
            Actor = actor;
            return true;
        }

        internal bool WasLiving(uint target)
        {
            var actor = stamped == null ? null : (stamped["actors"] as JObject);
            var unit = actor == null ? null : actor["ActorGUID" + target.ToString(CultureInfo.InvariantCulture)];
            return unit != null && (bool?)unit["m_IsLiving"] == true;
        }

        internal bool Accepts(Decision row)
        {
            if (Actor == null || row.Key != Key || row.Actor != Actor.ActorGuid || row.Fingerprint != Fingerprint) return false;
            var frame = (JObject)layout.Frame.GetValue(probe);
            var legal = frame == null ? null : frame["legal"] as JArray;
            if (!Object.ReferenceEquals(stamped, frame) || legal == null || (string)frame["stream"] != stream ||
                (long?)frame["seq"] != sequence || (string)frame["battle"] != battle)
                return false;
            foreach (var entry in legal)
            {
                if ((string)entry["action"] != (row.Action ?? row.Skill) ||
                    (string)entry["skill"] != row.Skill || !(entry["targets"] is JArray)) continue;
                foreach (var target in (JArray)entry["targets"])
                    if ((uint?)target == row.Target) return true;
            }
            return false;
        }
    }

    // Keep the preflight and its fallback display independent of the game-bound update loop.
    public sealed partial class Plugin
    {
        private readonly Compatibility compatibility = new Compatibility();
        private bool initialized, noticeShown, pausedForMods, noticeHidden;
        private string actionFailure, blockedMod;
        private float noticeWidth, noticeScale;
        public string CompatibilityStatus
        {
            get { return "游戏 " + UnityEngine.Application.version + " · 顾问 " + UiStyle.Version + " · " +
                (packageError ?? compatibility.Failure ?? compatibility.ModBlock ?? compatibility.TextOnly ??
                 actionFailure ?? (compatibility.Ready ? "已就绪" : "正在核对版本")); }
        }

        private bool CheckCompatibility()
        {
            if (!inspected) return false;
            if (packageError != null) compatibility.Stop(packageError);
            if (launcher != null && launcher.Failure != null) compatibility.Stop(launcher.Failure);
            bool verified = compatibility.Poll();
            if (verified && !initialized)
            {
                initialized = true;
                if (!Guard("initialize", Initialize)) compatibility.Stop("顾问初始化失败");
            }
            if (compatibility.Failure != null)
            {
                if (!noticeShown)
                {
                    noticeShown = true;
                    noticeHidden = false;
                    noticeWidth = 0;
                    Logger.LogWarning(CompatibilityStatus);
                    Guard("stop battle", () => StopAutoBattle("版本不匹配", error: true));
                    Guard("clear", ClearAdvice);
                    if (modalHud != null) modalHud.HidePanel();
                    if (settings != null) Guard("close settings", settings.Dispose);
                    if (client != null) Guard("disconnect", client.Dispose);
                    client = null;
                }
                Guard("version notice", () => ShowCompatibility(packageError ?? compatibility.Failure, false));
                return false;
            }
            if (!verified || compatibility.TextOnly != null)
            {
                if (initialized && !pausedForMods)
                {
                    pausedForMods = true;
                    Guard("stop battle", () => StopAutoBattle("正在核对模组"));
                    Guard("clear", ClearAdvice);
                    if (settings != null) Guard("close settings", settings.Dispose);
                    if (modalHud != null) modalHud.HidePanel();
                }
                if (blockedMod != compatibility.ModBlock)
                {
                    blockedMod = compatibility.ModBlock;
                    noticeHidden = false;
                    if (blockedMod != null)
                    {
                        Logger.LogWarning(CompatibilityStatus);
                        noticeWidth = 0;
                    }
                }
                if (blockedMod != null) Guard("mod notice", () => ShowCompatibility(blockedMod, true));
                else if (!verified && hud != null) hud.HidePanel();
                if (!verified) return false;
            }
            else { pausedForMods = false; blockedMod = null; }
            return true;
        }

        private void ShowCompatibility(string reason, bool mod, bool textOnly = false, Decision pick = null)
        {
            if (hud == null || fonts == null) return;
            if (!textOnly)
            {
                if (UnityEngine.Application.isFocused && input != null && !input.ModifiersHeld &&
                    input.AutoKeyEdge(UnityEngine.KeyCode.F8))
                {
                    noticeHidden = !noticeHidden;
                    noticeWidth = 0;
                }
                if (noticeHidden) { hud.HidePanel(); return; }
                if (noticeWidth == hud.Width && noticeScale == hud.Scale) return;
            }
            var plan = new UiPlan(false, hud.Scale, fonts.Measure);
            PanelPlan.DrawCompatibility(plan, hud.Width, reason, mod, textOnly, pick,
                "游戏 " + UnityEngine.Application.version + " · 顾问 " + UiStyle.Version);
            hud.Opacity = 1;
            hud.Paint(plan);
            noticeWidth = textOnly ? 0 : hud.Width;
            noticeScale = hud.Scale;
        }
    }
}
