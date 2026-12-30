using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using Assets.Code.Actor;
using Assets.Code.Combat;
using Assets.Code.Item;
using Assets.Code.Skill;

namespace UnityEngine
{
    public static class Resources
    {
        public static ResourceActor[] Loaded = Array.Empty<ResourceActor>();
        public static T[] FindObjectsOfTypeAll<T>() => Loaded.OfType<T>().ToArray();
    }
    public static class Application { public static bool isFocused = true; public const string version = "test"; }
    public static class Time { public static float timeScale = 1, realtimeSinceStartup; }
}
namespace BepInEx
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class BepInPlugin : Attribute { public BepInPlugin(string id, string name, string version) { } }
    public class BaseUnityPlugin { public readonly Log Logger = new Log(); }
    public sealed class Log
    {
        public bool ThrowOnWarning;
        public void LogInfo(string message) { }
        public void LogWarning(string message) { if (ThrowOnWarning) throw new Exception("fake logger"); }
    }
}
namespace HarmonyLib
{
    public sealed class Harmony
    {
        public Harmony(string id) { }
        public void Patch(MethodInfo method, HarmonyMethod prefix = null, HarmonyMethod postfix = null) { }
        public void UnpatchSelf() { }
    }
    public sealed class HarmonyMethod { public HarmonyMethod(Type type, string name) { } }
    public static class AccessTools
    {
        public static FieldInfo Field(Type type, string name) => type.GetField(name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
        public static MethodInfo DeclaredMethod(Type type, string name, Type[] args) => type.GetMethod(name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static,
            null, args, null);
    }
}
namespace Assets.Code.Utils
{
    public static class Singleton<T> { public static T Instance; }
    public static class SingletonMonoBehaviour<T> { public static T Instance; }
    public static class Names { public static string GetName(this Enum value) => value.ToString().ToLowerInvariant(); }
}
namespace Assets.Code.Utils.Serialization
{
    public static class JsonSerializationUtils
    {
        public static JToken PerFieldToJson(object value)
        {
            if (value is ActorInstance actor) return new JObject
            {
                ["m_ActorDataIds"] = new JArray(actor.ActorDataId), ["m_IsLiving"] = actor.IsLiving,
                ["m_RoundCount"] = 1, ["m_CombatSkills"] = new JArray(), ["m_SkillCooldowns"] = new JArray(),
                ["m_SkillUseHistory"] = new JArray(), ["m_SkillReceivedHistory"] = new JArray()
            };
            return new JObject();
        }
    }
}
namespace Assets.Code.Actor.ActorController
{
    public enum ActorControllerType { INPUT, AI }
    public sealed class SkillTargetEntry
    {
        public string m_SkillId;
        public uint[] m_ValidTargetActorGuids;
        public bool m_IsForcedSkill;
    }
    public sealed class Controller
    {
        public ActorControllerType m_ActorControllerType;
        public bool Valid = true;
        public readonly List<SkillTargetEntry> Skills = new List<SkillTargetEntry>();
        public bool GetIsInputValid() => Valid;
        public IReadOnlyList<SkillTargetEntry> GetValidSkillTargetEntries() => Skills;
        public bool GetIsValidSkillTarget(string skill, uint target) => Skills.Any(row =>
            row.m_SkillId == skill && row.m_ValidTargetActorGuids.Contains(target));
    }
}
namespace Assets.Code.Actor
{
    using ActorController;
    public sealed class ResourceActor
    {
        public string DataClassId;
        public ResourceActor m_DeathClassResource;
    }
    public sealed class ActorInstance
    {
        public uint ActorGuid;
        public int TeamIndex, Size = 1, Rank;
        public bool IsLiving = true, CanHaveDeathsDoor = true, Complete;
        public float HpRaw, DisplayedHp, CurrentHpMax = 30, Stress;
        public float HpRounded => (float)System.Math.Floor(HpRaw + 0.5);
        public string ActorDataId, DeathActorDataId, Skill;
        public uint Target;
        public Controller Controller = new Controller();
        public PathData ActorDataPath;
        public ActorDataSkill BossModifier;
        public string[] Tags = Array.Empty<string>();
        public Container ReadOnlyTokenContainer = new Container(), ReadOnlyBuffContainer = new Container(),
            ReadOnlyDotContainer = new Container(), QuirkContainer, BuffContainer = new Container();
        public ItemInventory Inventory = new ItemInventory(), Trinkets = new ItemInventory();
        public int GetFrontRank() => Rank;
        public bool GetIsSelectionComplete() => Complete;
        public bool GetCanHaveDeathsDoor() => CanHaveDeathsDoor;
        public string GetSelectedSkillId() => Skill;
        public uint GetSelectedTargetActorGuid() => Target;
        public IReadOnlyList<string> GetActiveTags() => Tags;
        public ItemInventory GetCombatSkillInventory() => Inventory;
        public ItemInventory GetTrinketInventory() => Trinkets;
        public int GetItemCountFromSkillId(string skill) => Inventory.Items
            .Where(x => x.Definition.m_actorDataSkillId == skill).Sum(x => x.Qty);
    }
    public sealed class PathData { public string Id; }
    public sealed class Container
    {
        public Row[] GetInstances() => Array.Empty<Row>();
        public ActorDataSkill[] GetStageCoachBuffs(Assets.Code.Source.SourceType type) => Array.Empty<ActorDataSkill>();
    }
    public sealed class Row { public JObject ToJson() => new JObject(); }
}
namespace Assets.Code.Actor.Events
{
    public sealed class EventSelectActor { public uint m_ActorGuid; public bool m_IsUserInput = true; }
}
namespace Assets.Code.Combat
{
    public enum BattleState { INACTIVE, START, BEFORE_TURN, START_TURN, IN_TURN_SELECT, IN_TURN_CALCULATE,
        IN_TURN_PERFORM, IN_TURN_APPLY, IN_TURN_AFTER_APPLY, END_TURN, SKIP_TURN, LOAD }
    public enum BattleTurnType { ROLL, EXTRA, END_ROUND }
    public sealed class BattleStateMachine
    {
        public BattleState State, Next;
        public bool ThrowOnState;
        public BattleTurnOrder m_BattleTurnOrder = new BattleTurnOrder();
        public BattleTeams m_BattleTeams = new BattleTeams();
        public BattleState GetState() => ThrowOnState ? throw new Exception("fake state reader") : State;
        public BattleState GetNextState() => Next;
        public void SetState(BattleState state) { State = state; }
        public void HandleEventBattlePass(Events.EventBattlePass pass) { CompletePass(); }
        private void CompletePass() { m_BattleTurnOrder.Current.Complete = true; }
        public void HandleEventSelectActor(Assets.Code.Actor.Events.EventSelectActor target) { }
    }
    public sealed class BattleTurnOrder
    {
        public int Round = 2, Turn, m_TotalTurns = 7;
        public ActorInstance Current;
        public List<BattleTurnOrderElement> m_TurnOrder = new List<BattleTurnOrderElement>();
        public ActorInstance GetCurrentActor() => Current;
        public int GetRound() => Round;
        public int GetTurn() => Turn;
        public BattleTurnType GetCurrentTurnType() => m_TurnOrder[Turn].m_TurnType;
    }
    public sealed class BattleTurnOrderElement { public uint m_ActorGuid; public BattleTurnType m_TurnType; }
    public sealed class BattleTeams
    {
        public Team[] Teams;
        public int GetNumberOfTeams() => Teams.Length;
        public Team GetTeam(int index) => Teams[index];
    }
    public sealed class Team
    {
        public int m_TeamIndex;
        public ActorInstance[] Actors;
        public Summon.SummonController m_SummonController = new Summon.SummonController();
    }
    public sealed class CombatScenarioData
    {
        public ActorDataSkill[] BattleConfigurations;
        public int CurrentBattleConfigurationIndex;
        public ActorDataSkill AdditionalBattleConfiguration;
        public bool m_IsExpeditionBoss;
        public string m_NodeSubType;
    }
    public sealed class CombatBhv { public ActorDataSkill CurrentBattleModifier; }
}
namespace Assets.Code.Combat.Summon { public sealed class SummonController { } }
namespace Assets.Code.Combat.Events
{
    public sealed class EventBattlePass { public uint m_ActorGuid; }
    public sealed class BattleResult { }
    public static class EventBattleResult { public static void Trigger(BattleResult value) { } }
    public static class EventBattleExit { public static void Trigger() { } }
}
namespace Assets.Code.Skill
{
    public sealed class ActorDataSkill
    {
        public string m_Id;
        public bool IsPassSkill, m_IsAutoSelectSelfTarget;
    }
    public sealed class SkillCalculation
    {
        public sealed class SkillResult
        {
            public uint m_PerformerActorGuid;
            public string m_SkillId;
            public uint[] m_TargetActorGuids;
        }
    }
}
namespace Assets.Code.Skill.Events
{
    public static class EventSkillFinalizeResults
    {
        public static void Trigger(SkillCalculation.SkillResult result, int team, BattleTurnType turn) { }
    }
}
namespace Assets.Code.Item
{
    public enum ItemSlotType { GENERAL, TROPHY, PET, FLAME }
    public sealed class ItemDefinition { public string m_id, m_actorDataSkillId; }
    public sealed class StackItem
    {
        public int Qty;
        public ItemDefinition Definition;
        public int GetQty() => Qty;
        public ItemDefinition GetItemDefinition() => Definition;
    }
    public sealed class ItemInventory
    {
        public readonly List<StackItem> Items = new List<StackItem>();
        public IReadOnlyList<StackItem> GetValidItems() => Items.FindAll(item => item.Qty > 0);
    }
}
namespace Assets.Code.Game
{
    public enum GameModeType { COMBAT, MAIN_MENU }
    public static class GameModeMgr
    {
        public static GameModeType CurrentMode;
        public static bool IsLoadingGameMode;
    }
    public enum RunValueType { TORCH }
    public sealed class Values { public int GetValue(RunValueType value) => 60; }
    public sealed class Manager { public Guid CombatGuid = Guid.Parse("11111111111111111111111111111111"); }
    public sealed class GameTypeMgr
    {
        public static GameModeType? ActiveBiome;
        public CombatScenarioData CombatScenarioData;
        public Manager CombatManager = new Manager();
        public Values RunValues = new Values();
        public StageCoach.StageCoach StageCoach;
        public ItemInventory PlayerInventory = new ItemInventory();
    }
}
namespace Assets.Code.Game.StageCoach
{
    public sealed class StageCoach
    {
        private readonly ItemInventory slots = new ItemInventory();
        public ItemInventory GetSlotInventory(ItemSlotType type) => slots;
    }
}
namespace Assets.Code.Library
{
    public sealed class Library<TKey, T>
    {
        public readonly Dictionary<TKey,T> Entries = new Dictionary<TKey,T>();
        public T GetLibraryElement(TKey key) => Entries.TryGetValue(key, out var entry) ? entry : default(T);
    }
}
namespace Assets.Code.Map
{
    public sealed class MapMgrBhv
    {
        public object m_map;
        public int GetCurrentBiomeIndex() => m_map == null ? throw new Exception("no map") : 3;
    }
}
namespace Assets.Code.Run
{
    public sealed class RunBhv { public RunContext RunManager; }
    public sealed class RunContext { public ActorDataSkill Boss; public int DoomResetCount; }
}
namespace Assets.Code.Source { public enum SourceType { STAGE_COACH_FLAME } }
namespace Assets.Code.UI.Screens
{
    public sealed class ScreenStackBhv
    {
        public enum Layer { Modal, PauseModal, Loading, Pause }
        public static ScreenStackBhv Instance = new ScreenStackBhv();
        public Screen Top;
        public Layer? CoveredLayer;
        public Screen GetTopMostScreenInstance() => Top;
        public int GetLayerScreenCount(Layer layer) => CoveredLayer == layer ? 1 : 0;
    }
    public sealed class Screen { public object m_screenObj; }
}
