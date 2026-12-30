using System;
using System.IO;
using System.Reflection;
using Assets.Code.Actor;
using Assets.Code.Actor.Events;
using Assets.Code.Combat;
using Assets.Code.Combat.Events;
using BepInEx;
using BepInEx.Bootstrap;
using DD2ProbeContract;
using Newtonsoft.Json.Linq;

[BepInPlugin("local.dd2.nativecombat", "DD2 Native Combat Action", ProbeVersion.Value)]
[BepInDependency("dd2trainer.combatprobe", ProbeVersion.Value)]
public sealed partial class NativeCombatAction : BaseUnityPlugin
{
    private const BindingFlags InstanceField = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string folder = Path.Combine(Paths.BepInExRootPath, "native-combat-action");
    private FieldInfo frame, selecting, actor, machine;
    private BaseUnityPlugin probe;
    private float readAfter;
    private readonly SubmissionFence submissions = new SubmissionFence();
    private readonly Compatibility compatibility = new Compatibility();
    private TurnGuard live;
    private bool initialized;
    private const string ApprovedProbeSha256 = ProbeVersion.Sha256;
    public bool CompatibilityReady { get { return compatibility.Ready && isActiveAndEnabled && JournalReady; } }
    public string CompatibilityFailure { get { return compatibility.Failure; } }
    public string ActionFailure { get { return compatibility.ActionFailure ?? compatibility.TextOnly; } }
    private FieldInfo activeProbe;
    private bool pinnedProbe;
    private string actionSha256;
    private void Awake()
    {
        advisorThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        ConfigureInput();
    }
    private bool ProbeReady { get { return compatibility.Ready && pinnedProbe && activeProbe != null
        && ReferenceEquals(activeProbe.GetValue(null), probe) && frame != null && selecting != null
        && actor != null && machine != null; } }
    private bool JournalReady { get { return ProbeReady && journalOwner == this; } }

    private void Start()
    {
        compatibility.Begin(Compatibility.NativeId);
    }

    private void Initialize()
    {
        try
        {
            using (var hash = System.Security.Cryptography.SHA256.Create())
            using (var dll = File.OpenRead(GetType().Assembly.Location))
                actionSha256 = BitConverter.ToString(hash.ComputeHash(dll)).Replace("-", "").ToLowerInvariant();
            Logger.LogInfo("Loaded native action SHA-256 " + actionSha256);
        }
        catch (Exception error)
        {
            Logger.LogError("Cannot verify loaded native action: " + error.Message);
            return;
        }
        PluginInfo info;
        if (!Chainloader.PluginInfos.TryGetValue("dd2trainer.combatprobe", out info) ||
            info.Instance == null || info.Metadata.Version.ToString() != ProbeVersion.Value)
        {
            Logger.LogError("Probe version is incompatible");
            return;
        }
        probe = info.Instance;
        Type type = probe.GetType();
        live = new TurnGuard(probe);
        using (var hash = System.Security.Cryptography.SHA256.Create())
        using (var dll = File.OpenRead(type.Assembly.Location))
            pinnedProbe = BitConverter.ToString(hash.ComputeHash(dll)).Replace("-", "") == ApprovedProbeSha256 &&
                type.Module.ModuleVersionId.ToString() == ProbeVersion.Mvid;
        activeProbe = type.GetField("active", BindingFlags.Static | BindingFlags.NonPublic);
        frame = type.GetField("currentFrame", InstanceField);
        selecting = type.GetField("selecting", InstanceField);
        actor = type.GetField("selectionActor", InstanceField);
        machine = type.GetField("machine", InstanceField);
        Directory.CreateDirectory(folder);
        NativeRequestPolicy.RecoverClaims(folder);
        if (!ProbeReady)
        {
            Logger.LogError("Probe layout is incompatible");
            return;
        }
        try { StartJournal(type); }
        catch (Exception error)
        {
            if (journalHarmony != null) journalHarmony.UnpatchSelf();
            Logger.LogWarning("Battle journal disabled: " + error.Message);
        }
        Logger.LogInfo("Native combat action ready");
    }

    private void PublishResult(string id, string data)
    {
        var result = Path.Combine(folder, id + ".result.json");
        var temporary = result + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, data);
            File.Move(temporary, result);
        }
        finally { File.Delete(temporary); }
    }

    private void Update()
    {
        if (!compatibility.Poll())
        {
            if (advisorLease != Guid.Empty) EndAdvisorBattle(advisorLease);
            if (compatibility.Failure != null && journalOwner == this)
            {
                try { OnDestroy(); }
                catch (Exception error) { Logger.LogWarning("Journal cleanup failed: " + error.GetType().Name); }
            }
            return;
        }
        if (!initialized)
        {
            initialized = true;
            try { Initialize(); }
            catch (Exception error) { Logger.LogWarning("Native binding failed: " + error.GetType().Name); }
            if (!JournalReady) compatibility.Stop("\u6218\u6597\u8bfb\u53d6\u63a5\u53e3\u542f\u52a8\u5931\u8d25");
        }
        if (!CompatibilityReady) return;
        float now = UnityEngine.Time.realtimeSinceStartup;
        if (now < readAfter) return;
        readAfter = now + 0.1f;
        DetectWriter();
        BeforeAdvisorReads();
        CheckAdvisorRequests();
        if (!JournalReady) return;
        try { RefreshAfterItem(); }
        catch (Exception error)
        {
            itemUser = null;
            Logger.LogWarning("Combat item refresh failed: " + error.Message);
        }
        AfterAdvisorReads();
    }

    partial void ConfigureInput();
    partial void BeforeAdvisorReads();
    partial void AfterAdvisorReads();

    private string Execute(JObject request, out string resolvedSkill)
    {
        resolvedSkill = null;
        bool advisor = request["displayed_skill"] != null;
        if (!CanWrite(advisor)) return "revoked";
        if (!SceneMatches(request))
            return "stale_scene";
        long expires = (long?)request["expires_at_ms"] ?? 0;
        long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;
        if (!SubmissionFence.Fresh(expires, now, advisor)) return "expired";

        JObject state = frame.GetValue(probe) as JObject;
        var battle = machine.GetValue(probe) as BattleStateMachine;
        var hero = actor.GetValue(probe) as ActorInstance;
        if (state == null || battle == null || hero == null || !(bool)selecting.GetValue(probe)
            || battle.GetState() != BattleState.IN_TURN_SELECT || (string)state["kind"] != "state")
            return "not_selecting";
        if (!SubmissionFence.Identity(state, request) || !live.Current(battle, hero, state))
            return "stale_turn";
        if (!String.IsNullOrEmpty(hero.GetSelectedSkillId())) return advisor ? "player_selected" : "revoked";

        string actionId = (string)request["skill"];
        string skill = actionId;
        uint target = (uint)request["target"];
        if ((actionId == "repair" || actionId == "taproot_tangle_c") && target != hero.ActorGuid)
            return "illegal_action";
        bool pass = actionId == "pass";
        bool item = actionId != null && (actionId.StartsWith("item:", StringComparison.Ordinal)
            || hero.HasCombatSkillItemWithId(actionId));
        JArray actions = state["legal"] as JArray;
        bool allowed = false;
        if (actions != null)
        {
            bool supportedForced = NativeRequestPolicy.SupportsForcedSkill(skill, actions.Count, target, hero.ActorGuid);
            foreach (JToken action in actions)
            {
                if ((string)action["action"] != actionId || (!pass && !item && (string)action["skill"] != skill)
                    || ((bool?)action["forced"] == true && !supportedForced)
                    || !(action["targets"] is JArray)) continue;
                foreach (JToken candidate in action["targets"])
                    if ((uint)candidate == target)
                    {
                        string underlying = (string)action["skill"];
                        if (pass && underlying != "pass" && underlying != "pass_heal" && underlying != "pass_stress")
                            continue;
                        if (item && (string.IsNullOrEmpty(underlying)
                            || !hero.HasCombatSkillItemWithId(underlying))) continue;
                        skill = underlying;
                        allowed = true;
                        break;
                    }
                if (allowed) break;
            }
        }
        var controller = hero.Controller;
        if (!allowed || hero.ActorGuid != (uint)request["actor"] || controller == null
            || !controller.GetIsInputValid() || (!pass && (!controller.GetIsValidSkill(skill)
                || !controller.GetIsValidSkillTarget(skill, target))))
            return "illegal_action";
        if (request["displayed_skill"] != null && (string)request["displayed_skill"] != skill)
            return "illegal_action";
        bool stillLegal = false;
        foreach (var entry in controller.GetValidSkillTargetEntries())
            if (entry.m_SkillId == skill)
                foreach (var candidate in entry.m_ValidTargetActorGuids)
                    if (candidate == target) stillLegal = true;
        if (!stillLegal || pass && target != hero.ActorGuid) return "illegal_action";
        if (!CanWrite(advisor) || !ReferenceEquals(state, frame.GetValue(probe)) ||
            !live.Current(battle, hero, state)) return "revoked";
        if (!String.IsNullOrEmpty(hero.GetSelectedSkillId())) return advisor ? "player_selected" : "revoked";
        if (!SubmissionFence.Fresh(expires, NowMs(), advisor)) return "expired";
        if (!submissions.Reserve(state)) return "already_submitted";
        resolvedSkill = skill;

        if (pass)
        {
            TrackSubmission(state, actionId, skill, target);
            DispatchInput(() => EventBattlePass.Trigger(hero.ActorGuid));
            return "submitted";
        }
        hero.SetSelectedSkill(skill);
        if (hero.GetSelectedSkillId() != skill) return "skill_rejected";
        if (!CanWrite(advisor) || !ReferenceEquals(state, frame.GetValue(probe)) ||
            !live.Current(battle, hero, state) || !SubmissionFence.Fresh(expires, NowMs(), advisor))
            return "revoked";
        TrackSubmission(state, actionId, skill, target);
        if (item && probeObserve != null && probeBattle != null)
        {
            itemUser = hero;
            itemId = skill;
            itemBattleId = (string)state["battle"];
            itemTurnSequence = (long)state["seq"];
            itemCountBefore = hero.GetItemCountFromSkillId(itemId);
        }
        DispatchInput(() => EventSelectActor.Trigger(target, true));
        return "submitted";
    }

    private void DispatchInput(Action trigger)
    {
        // The token belongs to this synchronous call, not to the rest of the turn.
        if (probeDispatch == null) { trigger(); return; }
        probeDispatch.SetValue(probe, pendingCombatAction, null);
        try { trigger(); }
        finally { probeDispatch.SetValue(probe, null, null); }
    }

    private void TrackSubmission(JObject state, string action, string skill, uint target)
    {
        TrackJournalSubmission(new JObject {
            { "type", "action_execution" }, { "battle", state["battle"] }, { "turn_seq", state["seq"] },
            { "action_generation", state["action_generation"] }, { "action_step", state["action_step"] },
            { "actor", state["actor"] }, { "action", action }, { "skill", skill }, { "target", target }
        });
    }
}
