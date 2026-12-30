// Minimal event counters and state for exercising the actual native submission path.
using System;
using System.Collections.Generic;
using System.Reflection;
using Assets.Code.Actor;
using Assets.Code.Combat;
using Newtonsoft.Json.Linq;

namespace UnityEngine
{
    public static class Time { public static float timeScale = 1, realtimeSinceStartup; }
    public static class Application { public static bool isFocused = true; }
}
namespace UnityEngine.SceneManagement
{
    public class SceneManager
    {
        public int handle;
        public static readonly SceneManager Current = new SceneManager();
        public static SceneManager GetActiveScene() => Current;
    }
}
namespace Assets.Code.Mod
{
    public class ModInfo
    {
        public string path, modName;
        public bool on, isLoaded;
        public int type;
        public ulong id;
    }
    public class Singleton { protected static ModMgr m_instance; }
    public class ModMgr : Singleton
    {
        private readonly List<ModInfo> mods = new List<ModInfo>();
        public bool LoadingMods;
        public ModMgr() { m_instance = this; }
        public void Add(ModInfo mod) { mods.Add(mod); }
    }
}
namespace Assets.Code.Game
{
    public enum GameModeType { COMBAT, OTHER }
    public static class GameModeMgr { public static GameModeType CurrentMode; public static bool IsLoadingGameMode; }
}
namespace Assets.Code.UI.Screens
{
    public class ScreenStackBhv
    {
        public static ScreenStackBhv Instance = new ScreenStackBhv();
        public enum Layer { Modal, PauseModal, Loading, Pause }
        public object m_screenObj;
        public Layer? Covered;
        public int GetLayerScreenCount(Layer layer) => Covered == layer ? 1 : 0;
        public ScreenStackBhv GetTopMostScreenInstance() => this;
    }
}
namespace Assets.Code.Actor.ActorController { public enum ActorControllerType { INPUT, AI } }
namespace Assets.Code.Actor
{
    public class ActorInstance
    {
        public int TeamIndex;
        public bool IsLiving = true, Complete;
        public uint ActorGuid = 7;
        public string ActorDataId, Selected;
        public int Setters, Items = 2;
        public Action OnSet;
        public ActorInstance Controller => this;
        public ActorController.ActorControllerType m_ActorControllerType;
        public bool GetIsSelectionComplete() => Complete;
        public bool GetIsInputValid() => true;
        public string GetSelectedSkillId() => Selected;
        public void SetSelectedSkill(string skill) { ++Setters; Selected = skill; OnSet?.Invoke(); }
        public bool GetIsValidSkill(string skill) => true;
        public bool GetIsValidSkillTarget(string skill, uint target) => true;
        public bool HasCombatSkillItemWithId(string skill) => skill == "potion";
        public int GetItemCountFromSkillId(string skill) => Items;
        public ActorInstance GetCombatSkillInventory() => this;
        public ActorInstance[] GetValidItems() => new[] { this };
        public ActorInstance GetItemDefinition() => this;
        public string m_id = "potion";
        public int GetQty() => Items;
        public string m_SkillId = "hit";
        public uint[] m_ValidTargetActorGuids = { 8 };
        public ActorInstance[] GetValidSkillTargetEntries() => new[] { this };
    }
}
namespace Assets.Code.Actor.Events
{
    public static class EventSelectActor
    {
        public static int Writes;
        public static Action CheckInput;
        public static void Trigger(uint target, bool input) { CheckInput?.Invoke(); if (!input || target != 8) throw new Exception("target"); Writes++; }
    }
}
namespace Assets.Code.Combat.Events
{
    public static class EventBattlePass
    {
        public static int Writes;
        public static void Trigger(uint actor) { if (actor != 7) throw new Exception("pass actor"); Writes++; }
    }
}
namespace Assets.Code.Combat
{
    public enum BattleState { IN_TURN_SELECT, OTHER }
    public enum BattleTurnType { NORMAL, END_ROUND }
    public class BattleStateMachine
    {
        private BattleTurnOrder m_BattleTurnOrder = new BattleTurnOrder();
        public BattleTurnOrder Order { get => m_BattleTurnOrder; set => m_BattleTurnOrder = value; }
        public BattleState State;
        public BattleState GetState() => State;
    }
    public class BattleTurnOrder
    {
        private int m_TotalTurns = 4;
        public void Advance() { ++m_TotalTurns; }
        public int Round = 1, Turn;
        public ActorInstance Hero = new ActorInstance();
        public ActorInstance GetCurrentActor() => Hero;
        public int GetRound() => Round;
        public int GetTurn() => Turn;
        public BattleTurnType GetCurrentTurnType() => BattleTurnType.NORMAL;
    }
}
namespace BepInEx
{
    public class BepInPlugin : Attribute { public BepInPlugin(string id, string name, string version) {} }
    public class BepInDependency : Attribute { public BepInDependency(string id, string version) {} }
    public static class Paths { public static string BepInExRootPath; }
    public class PluginInfo { public BaseUnityPlugin Instance; public Version MetadataVersion; public PluginInfo Metadata => this; public Version Version => MetadataVersion; }
    public class BaseUnityPlugin
    {
        public bool isActiveAndEnabled = true;
        public BaseUnityPlugin Logger => this;
        public void LogWarning(string value) {}
        public void LogInfo(string value) {}
        public void LogError(string value) {}
    }
}
namespace BepInEx.Bootstrap
{
    public static class Chainloader { public static Dictionary<string, PluginInfo> PluginInfos = new Dictionary<string, PluginInfo>(); }
}
namespace DD2ProbeContract
{
    internal static class ProbeVersion { public const string Value = "1", Mvid = "test", Sha256 = "test"; }
    internal static class Reviewed { public const string Probe = "1", GameHash = "test"; }
    internal class Compatibility
    {
        public const string NativeId = "test";
        public bool Ready = true;
        public string Failure, ActionFailure, TextOnly;
        public void Begin(string id) {}
        public bool Poll() => Ready;
        public void Stop(string reason) { Failure = reason; Ready = false; }
    }
}

public sealed partial class NativeCombatAction
{
    private FieldInfo probeBattle, BattleOrderField;
    private PropertyInfo probeItemPending, probeDispatch, probeLostItem;
    private MethodInfo probeObserve;
    private string activeBattleId, itemId, itemBattleId;
    private int itemCountBefore;
    private long itemTurnSequence;
    private ActorInstance itemUser;
    private JObject pendingCombatAction;
    private NativeCombatAction journalOwner;
    private NativeCombatAction journalHarmony;
    private class BattleJournal { public JObject Terminal, LastAction; public long Sequence, ManualExecution, UnknownExecution; }
    private readonly Dictionary<string, BattleJournal> journals = new Dictionary<string, BattleJournal>();
    private void StartJournal(Type type) {}
    private void OnDestroy() { journalOwner = null; }
    private void UnpatchSelf() {}
    private BattleJournal CurrentJournal()
    {
        activeBattleId = (string)probeBattle.GetValue(probe);
        if (!journals.ContainsKey(activeBattleId)) journals[activeBattleId] = new BattleJournal();
        return journals[activeBattleId];
    }
    private void ReadExecution(BattleJournal journal) {}
    private void TrackJournalSubmission(JObject entry) { pendingCombatAction = entry; }
    private void RefreshAfterItem() {}
    private void CheckAdvisorRequests() {}
}
