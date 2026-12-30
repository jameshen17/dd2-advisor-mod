// Compiled into all three plugins. Keep Unity/game code out of the preflight.
namespace DD2ProbeContract
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Reflection;
    using System.Security.Cryptography;
    using System.Text;
    using BepInEx;
    using BepInEx.Bootstrap;

    internal static class GuardChecks
    {
        internal const string PackageMismatch = "文件版本不一致，请重新解压完整安装包并重启游戏";

        internal static string Hash(Stream stream)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        internal static string FileHash(string path)
        {
            using (var file = File.OpenRead(path)) return Hash(file);
        }

        internal static string Rules(string root, ISet<string> names = null)
        {
            var rows = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var directories = new Stack<string>();
            directories.Push(root);
            while (directories.Count > 0)
            {
                var directory = directories.Pop();
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked rule directory");
                foreach (var child in Directory.GetDirectories(directory)) directories.Push(child);
                foreach (var path in Directory.GetFiles(directory))
                {
                    if (!String.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase)) continue;
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Linked rule file");
                    var name = path.Substring(root.Length + 1).Replace('\\', '/');
                    rows.Add(name, FileHash(path));
                    if (names != null) names.Add(Path.GetFileName(path));
                }
            }
            var contents = new StringBuilder();
            foreach (var row in rows)
                contents.Append("table|").Append(row.Key).Append('|').Append(row.Value).Append('\n');
            using (var bytes = new MemoryStream(Encoding.UTF8.GetBytes(contents.ToString()))) return Hash(bytes);
        }

        private static string TypeName(Type type)
        {
            if (type.IsGenericParameter) return type.Name;
            if (!type.IsGenericType) return type.FullName.Replace('+', '/');
            return type.GetGenericTypeDefinition().FullName.Replace('+', '/') + "<" +
                String.Join(",", type.GetGenericArguments().Select(TypeName)) + ">";
        }

        internal static bool Matches(Assembly game, string key, string expected)
        {
            int split = key.IndexOf("::", StringComparison.Ordinal);
            var owner = game.GetType(key.Substring(0, split));
            if (owner == null) return false;
            var members = owner.GetMember(key.Substring(split + 2),
                BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (members.Length != 1) return false;
            var field = members[0] as FieldInfo;
            var method = members[0] as MethodInfo;
            if (field != null)
                return expected == (field.IsStatic ? "static " : "instance ") + TypeName(field.FieldType) + " " + key;
            return method != null && expected == (method.IsStatic ? "static " : "instance ") +
                TypeName(method.ReturnType) + " " + key + "(" +
                String.Join(",", method.GetParameters().Select(p => TypeName(p.ParameterType))) + ")";
        }

        internal static string BindingFailure(Assembly game, string bindings, out string actionFailure)
        {
            actionFailure = null;
            foreach (var line in bindings.Split('\n'))
            {
                var parts = line.TrimEnd('\r').Split('|');
                if (Matches(game, parts[1], parts[2])) continue;
                if (parts[0] != "action") return "读取接口不兼容 · " + parts[1];
                actionFailure = "动作接口不兼容 · " + parts[1];
            }
            return null;
        }

        private static readonly string[] PluginNames = { "DD2CombatProbe.dll", "DD2NativeCombatAction.dll", "DD2Advisor.dll" };
        private const string SuiteFile = "DD2Suite.sha256";

        private static bool SuiteMember(string name)
        {
            return String.Equals(name, SuiteFile, StringComparison.OrdinalIgnoreCase) ||
                PluginNames.Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        internal static FileSystemWatcher WatchSuite(string path, Action<string> report)
        {
            var watch = new FileSystemWatcher(path, "*") {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
            };
            FileSystemEventHandler check = (sender, e) => {
                if (SuiteMember(e.Name)) report("!" + PackageMismatch);
            };
            watch.Changed += check;
            watch.Created += check;
            watch.Deleted += check;
            watch.Renamed += (sender, e) => {
                if (SuiteMember(e.OldName) || SuiteMember(e.Name)) report("!" + PackageMismatch);
            };
            watch.Error += (sender, e) => report("!文件监测已中断");
            try { watch.EnableRaisingEvents = true; return watch; }
            catch { watch.Dispose(); throw; }
        }

        internal static string Package(string[] paths, string[] modules)
        {
            var directory = Path.GetDirectoryName(paths[0]);
            var contract = Path.Combine(directory, SuiteFile);
            if (!File.Exists(contract) || new FileInfo(contract).Length > 1024) throw new InvalidDataException();
            var rows = File.ReadAllLines(contract);
            if (rows.Length != 4 || rows[0] != "suite|" + Reviewed.Suite)
                throw new InvalidDataException();
            var names = PluginNames;
            string probe = null;
            for (int i = 0; i < names.Length; i++)
            {
                if (!String.Equals(paths[i], Path.Combine(directory, names[i]), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                var hash = FileHash(paths[i]);
                if (rows[i + 1] != names[i] + "|" + hash + "|" + modules[i])
                    throw new InvalidDataException();
                if (i == 0) probe = hash;
            }
            return probe;
        }

        internal static bool ProbeLayout(Type type, Assembly game)
        {
            var fields = new Dictionary<string, Type> {
                { "active", type }, { "currentFrame", typeof(Newtonsoft.Json.Linq.JObject) },
                { "lastAction", typeof(Newtonsoft.Json.Linq.JObject) }, { "selecting", typeof(bool) },
                { "actionGeneration", typeof(long) }, { "actionStep", typeof(long) }, { "actionEnded", typeof(bool) },
                { "selectionTurn", typeof(long) }, { "stream", typeof(string) }, { "battle", typeof(string) },
                { "selectedSkill", typeof(string) }, { "selectionActor", game.GetType("Assets.Code.Actor.ActorInstance") },
                { "selectionOrder", game.GetType("Assets.Code.Combat.BattleTurnOrder") },
                { "machine", game.GetType("Assets.Code.Combat.BattleStateMachine") }
            };
            foreach (var pair in fields)
            {
                var field = type.GetField(pair.Key, BindingFlags.NonPublic |
                    (pair.Key == "active" ? BindingFlags.Static : BindingFlags.Instance));
                if (field == null || field.FieldType != pair.Value) return false;
            }
            var pending = type.GetProperty("ItemResultPending", BindingFlags.Instance | BindingFlags.NonPublic);
            if (pending == null || !pending.CanRead || pending.PropertyType != typeof(bool)) return false;
            var dispatch = type.GetProperty("DispatchSubmission", BindingFlags.Instance | BindingFlags.NonPublic);
            var lost = type.GetProperty("LostItemTurn", BindingFlags.Instance | BindingFlags.NonPublic);
            if (dispatch == null || !dispatch.CanWrite || dispatch.PropertyType != typeof(Newtonsoft.Json.Linq.JObject) ||
                lost == null || !lost.CanRead || lost.PropertyType != typeof(long)) return false;
            var observe = type.GetMethod("Observe", BindingFlags.Instance | BindingFlags.NonPublic, null,
                new[] { fields["machine"], game.GetType("Assets.Code.Combat.BattleState") }, null);
            var publish = type.GetMethod("PublishSelection", BindingFlags.Instance | BindingFlags.NonPublic, null,
                new[] { fields["currentFrame"], typeof(long) }, null);
            var receipt = type.GetMethod("PublishAction", BindingFlags.Instance | BindingFlags.NonPublic, null,
                new[] { fields["lastAction"] }, null);
            var snapshot = type.Assembly.GetType("DD2CombatProbe.Snapshot", true).GetMethod("Actor",
                BindingFlags.Static | BindingFlags.NonPublic, null, new[] { fields["selectionActor"] }, null);
            return observe != null && observe.ReturnType == typeof(void) && snapshot != null &&
                publish != null && publish.ReturnType == typeof(void) && receipt != null && receipt.ReturnType == typeof(void) &&
                snapshot.ReturnType == typeof(Newtonsoft.Json.Linq.JObject);
        }

        internal static string CheckFiles(string evidence, string probePin)
        {
            var hashes = evidence.Split('|');
            if (hashes.Length != 3) return "无法验证游戏文件";
            if (hashes[0] != Reviewed.GameHash) return "游戏程序集已更新";
            if (hashes[1] != Reviewed.Rules) return "规则表或 DLC 已变化";
            if (hashes[2] != probePin) return PackageMismatch;
            return null;
        }

        internal static bool Peer(string version, string expected, string suite, string protocols)
        {
            return version == expected && suite == Reviewed.Suite && protocols == Reviewed.Protocols;
        }

        internal static string Constant(Assembly assembly, string type, string name)
        {
            var field = assembly.GetType("DD2ProbeContract." + type, true)
                .GetField(name, BindingFlags.NonPublic | BindingFlags.Static);
            return (string)field.GetRawConstantValue();
        }
    }

    internal sealed class Compatibility
    {
        internal const string ProbeId = "dd2trainer.combatprobe", NativeId = "local.dd2.nativecombat",
            AdvisorId = "local.dd2.advisor";
        private readonly Stopwatch elapsed = new Stopwatch();
        private Func<string> evidence, probeError, nativeError, mods;
        private Func<bool> probeReady, nativeReady;
        private string pin;
        internal string Failure { get; private set; }
        internal string ModBlock { get; private set; }
        internal string TextOnly { get; private set; }
        internal string ActionFailure { get; private set; }
        internal bool Ready { get; private set; }
        internal string GamePath;
        internal string[] Paths, Modules;

        private static BaseUnityPlugin Peer(string id, string expected)
        {
            PluginInfo info;
            if (!Chainloader.PluginInfos.TryGetValue(id, out info) || info.Instance == null)
                throw new InvalidOperationException("缺少插件 · " + id);
            var assembly = info.Instance.GetType().Assembly;
            if (!GuardChecks.Peer(info.Metadata.Version.ToString(), expected,
                GuardChecks.Constant(assembly, "Reviewed", "Suite"), GuardChecks.Constant(assembly, "Reviewed", "Protocols")))
                throw new InvalidOperationException(GuardChecks.PackageMismatch);
            return info.Instance;
        }

        private static Func<T> Getter<T>(BaseUnityPlugin plugin, string name)
        {
            return (Func<T>)Delegate.CreateDelegate(typeof(Func<T>), plugin,
                plugin.GetType().GetProperty(name).GetGetMethod());
        }

        // Defer the check until the loader has registered the whole suite.
        internal void Begin(string role)
        {
            elapsed.Restart();
            try
            {
                var game = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a => a.GetName().Name == "IronCrown");
                if (game == null || game.ManifestModule.ModuleVersionId.ToString() != Reviewed.GameMvid)
                {
                    Failure = "游戏模块版本不匹配";
                    return;
                }
                GamePath = game.Location;
                var probe = Peer(ProbeId, Reviewed.Probe);
                var native = Peer(NativeId, Reviewed.Native);
                var advisor = Peer(AdvisorId, Reviewed.Advisor);
                if (!Getter<bool>(native, "AdvisorExclusive")())
                {
                    Failure = "战斗操作权限冲突，请检查插件后重启";
                    return;
                }
                if (!GuardChecks.ProbeLayout(probe.GetType(), game))
                {
                    Failure = "战斗读取组件缺少必要字段";
                    return;
                }
                var assembly = probe.GetType().Assembly;
                var assemblies = new[] { assembly, native.GetType().Assembly, advisor.GetType().Assembly };
                Paths = assemblies.Select(a => a.Location).ToArray();
                Modules = assemblies.Select(a => a.ManifestModule.ModuleVersionId.ToString()).ToArray();
                foreach (var consumer in new[] { native, advisor })
                {
                    var dll = consumer.GetType().Assembly;
                    var sha = GuardChecks.Constant(dll, "ProbeVersion", "Sha256").ToLowerInvariant();
                    if (GuardChecks.Constant(dll, "ProbeVersion", "Mvid") != assembly.ManifestModule.ModuleVersionId.ToString() ||
                        (pin != null && pin != sha))
                    {
                        Failure = GuardChecks.PackageMismatch;
                        return;
                    }
                    pin = sha;
                }
                mods = Getter<string>(probe, "CurrentModStatus");
                evidence = Getter<string>(probe, "CompatibilityEvidence");
                if (role != ProbeId)
                {
                    probeReady = Getter<bool>(probe, "CompatibilityReady");
                    probeError = Getter<string>(probe, "CompatibilityFailure");
                }
                if (role == AdvisorId)
                {
                    nativeReady = Getter<bool>(native, "CompatibilityReady");
                    nativeError = Getter<string>(native, "CompatibilityFailure");
                }
                string action;
                Failure = GuardChecks.BindingFailure(game, Reviewed.Bindings, out action);
                ActionFailure = action;
            }
            catch (InvalidOperationException error) { Failure = "版本检查失败 · " + error.Message; }
            catch (Exception) { Failure = "插件混装或缺少兼容接口"; }
        }

        internal void Stop(string reason)
        {
            Ready = false;
            if (Failure == null) Failure = reason;
        }

        // Poll from the main thread without joining the probe's file reader.
        internal bool Poll()
        {
            if (Failure != null) return false;
            try
            {
                var observed = evidence();
                if (observed != null && observed.StartsWith("!", StringComparison.Ordinal))
                    Stop(observed.Substring(1));
                else if (probeError != null && probeError() != null) Stop(probeError());
                else if (nativeError != null && nativeError() != null) Stop(nativeError());
                else if (!Ready && observed == "pending")
                {
                    elapsed.Restart();
                    return false;
                }
                else if (observed != null && (probeReady == null || probeReady()) && (nativeReady == null || nativeReady()))
                {
                    if (!Ready)
                    {
                        Failure = GuardChecks.CheckFiles(observed, pin);
                        Ready = Failure == null;
                    }
                }
                else if (Ready || elapsed.ElapsedMilliseconds >= 30000) Stop("读取插件已停止或检查超时");
                if (Ready)
                {
                    string reason = mods();
                    ModBlock = TextOnly = null;
                    if (reason == "pending") return false;
                    if (reason != null && reason.StartsWith("!", StringComparison.Ordinal))
                    {
                        ModBlock = reason.Substring(1);
                        return false;
                    }
                    TextOnly = reason;
                }
            }
            catch (Exception) { Stop("读取插件状态异常"); }
            return Ready;
        }
    }
}
