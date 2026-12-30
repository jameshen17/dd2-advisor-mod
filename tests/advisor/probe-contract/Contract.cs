using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class Contract
{
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

    private static int Main(string[] args)
    {
        string build = args[0];
        string[] references = { build, args[1], args[2] };
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) =>
        {
            string name = new AssemblyName(request.Name).Name + ".dll";
            string path = references.Select(dir => Path.Combine(dir, name)).FirstOrDefault(File.Exists);
            return path == null ? null : Assembly.LoadFrom(path);
        };
        try
        {
            Run(build, args[3], args[4], args[5]);
            return 0;
        }
        catch (Exception error)
        {
            for (; error != null; error = error.InnerException)
                Console.Error.WriteLine(error.GetType().FullName + " " + error.Message + "\n" + error.StackTrace);
            return 1;
        }
    }

    private static void Run(string build, string version, string input, string output)
    {
        var probeAssembly = Assembly.LoadFrom(Path.Combine(build, "DD2CombatProbe.dll"));
        var advisor = Assembly.LoadFrom(Path.Combine(build, "DD2Advisor.dll"));
        var native = Assembly.LoadFrom(Path.Combine(build, "DD2NativeCombatAction.dll"));
        var probe = probeAssembly.GetType("DD2CombatProbe.Probe", true);
        var iron = Assembly.Load("IronCrown");
        var actor = iron.GetType("Assets.Code.Actor.ActorInstance", true);
        var machine = iron.GetType("Assets.Code.Combat.BattleStateMachine", true);
        var state = iron.GetType("Assets.Code.Combat.BattleState", true);

        Require(AttributeArgument(probe, "BepInEx.BepInPlugin", 2) == version, "probe version");
        Require(AttributeArgument(native.GetType("NativeCombatAction", true), "BepInEx.BepInDependency", 1) == version,
            "native minimum probe version");
        foreach (var consumer in new[] { advisor, native })
        {
            var constants = consumer.GetType("DD2ProbeContract.ProbeVersion", true);
            Require(Constant(constants, "Value") == version, "consumer probe version");
            Require(Constant(constants, "Mvid") == probeAssembly.ManifestModule.ModuleVersionId.ToString(), "consumer probe MVID");
            using (var sha = SHA256.Create())
            using (var file = File.OpenRead(probeAssembly.Location))
                Require(Constant(constants, "Sha256") == BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""),
                    "consumer probe SHA-256");
        }

        var layout = advisor.GetType("DD2Advisor.ProbeLayout", true);
        var constructor = layout.GetConstructor(PrivateInstance, null, new[] { typeof(Type), typeof(Type), typeof(Type) }, null);
        Require(constructor.Invoke(new object[] { probe, actor, machine }) != null, "real advisor layout");
        CheckField(probe, "active", probe, PrivateStatic);
        CheckField(probe, "battle", typeof(string), PrivateInstance);
        CheckField(probe, "lastAction", typeof(JObject), PrivateInstance);
        var itemPending = probe.GetProperty("ItemResultPending", PrivateInstance);
        Require(itemPending != null && itemPending.CanRead && itemPending.PropertyType == typeof(bool),
            "native item result binding");
        var dispatch = probe.GetProperty("DispatchSubmission", PrivateInstance);
        var lost = probe.GetProperty("LostItemTurn", PrivateInstance);
        Require(dispatch != null && dispatch.CanWrite && dispatch.PropertyType == typeof(JObject) &&
            lost != null && lost.CanRead && lost.PropertyType == typeof(long), "input attribution bindings");
        Require(probe.GetMethod("Observe", PrivateInstance, null, new[] { machine, state }, null).ReturnType == typeof(void),
            "native Observe binding");
        var snapshot = probeAssembly.GetType("DD2CombatProbe.Snapshot", true);
        Require(snapshot.GetMethod("Actor", PrivateStatic, null, new[] { actor }, null).ReturnType == typeof(JObject),
            "native Snapshot.Actor binding");
        Console.WriteLine("Reflection, actual advisor layout, native bindings and binary pins passed.");

        var frames = probeAssembly.GetType("DD2CombatProbe.ProbeFrame", true);
        var pipe = probeAssembly.GetType("DD2CombatProbe.PipePublisher", true);
        var stamp = frames.GetMethod("Stamp", PrivateStatic);
        var heartbeat = frames.GetMethod("Heartbeat", PrivateStatic);
        var action = frames.GetMethod("Action", PrivateStatic);
        var order = iron.GetType("Assets.Code.Combat.BattleTurnOrder", true);
        CheckField(probe, "selectionOrder", order, PrivateInstance);
        Require(probe.GetMethod("PublishAction", PrivateInstance, null, new[] { typeof(JObject) }, null) != null,
            "journal action binding");
        var reviewed = new[] { probeAssembly, advisor, native }.Select(assembly =>
            Constant(assembly.GetType("DD2ProbeContract.Reviewed", true), "Suite")).ToArray();
        Require(reviewed.All(suite => suite == reviewed[0] && suite.Length == 64), "suite stamp");

        string suffix = "dd2-probe-contract-" + Guid.NewGuid().ToString("N");
        var publish = pipe.GetMethod("Publish", PrivateInstance);
        var server = (IDisposable)pipe.GetConstructor(PrivateInstance, null,
            new[] { typeof(string) }, null).Invoke(new object[] { @"\\.\pipe\" + suffix });
        var sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        using (server)
        using (var log = new StreamWriter(output, false, new UTF8Encoding(false)))
        {
            // Close the initial client while it owns an idle slot, then reconnect.
            using (var idle = Connect(suffix))
                Thread.Sleep(100);
            for (int attempt = 0; attempt < 12; attempt++)
                using (var transient = Connect(suffix)) { }

            var data = JObject.Parse(File.ReadAllText(input));
            string stream = (string)data["stream"];
            string battle = (string)data["battle"];
            long serial = (long)data["seq"];
            foreach (string key in new[] { "version", "plugin_version", "game_version", "assembly_sha256",
                "stream", "battle", "kind", "seq", "captured_at_ms", "selected_skill", "last_action" })
                data.Remove(key);
            var captured = (JObject)stamp.Invoke(null, new object[] {
                data, "state", "test", new string('f', 64), stream, battle, serial, sentAt, null, null
            });
            var live = (JObject)heartbeat.Invoke(null, new object[] { captured, null, sentAt + 10, null, serial });
            var risk = (JObject)captured["coach_risk"].DeepClone();
            risk["heroes"][0]["hp"] = 5;
            var change = (JObject)heartbeat.Invoke(null, new object[] {
                captured, "strike", sentAt + 20, risk, serial + 1
            });
            Require((string)captured["plugin_version"] == version, "wire probe version");
            Require((string)captured["selected_skill"] == null && captured["heartbeat_at_ms"] == null &&
                (long)change["seq"] == serial && (long)change["wire_seq"] == serial + 1 &&
                (long)change["captured_at_ms"] == sentAt && (long)change["heartbeat_at_ms"] == sentAt + 20 &&
                (int)change["coach_risk"]["heroes"][0]["hp"] == 5 && (int)captured["coach_risk"]["heroes"][0]["hp"] == 0,
                "heartbeat updates headers and risk without mutating capture");
            var pass = (JObject)action.Invoke(null, new object[] { serial, 11u, "pass", 0u, battle, 1L, 0L, 2, 0 });
            Require((uint)pass["target"] == 0 && (long)pass["turn_seq"] == serial &&
                (string)pass["battle"] == battle && (long)pass["action_generation"] == 1, "pass receipt");

            using (var client = Connect(suffix))
            using (var reader = new StreamReader(client, Encoding.UTF8))
            {
                log.WriteLine(Transfer(server, publish, reader, live).ToString(Formatting.None));
                log.WriteLine(Transfer(server, publish, reader, change).ToString(Formatting.None));
                foreach (string kind in new[] { "inactive", "battle_end" })
                {
                    var terminal = (JObject)stamp.Invoke(null, new object[] { null, kind, "test", new string('f', 64),
                        stream, battle, ++serial, sentAt, null, pass });
                    var message = (JObject)heartbeat.Invoke(null, new object[] { terminal, null, sentAt, null, serial + 1 });
                    var received = Transfer(server, publish, reader, message);
                    Require((string)received["kind"] == kind && received["last_action"].ToString(Formatting.None) == pass.ToString(Formatting.None),
                        "terminal frame receipt");
                    log.WriteLine(received.ToString(Formatting.None));
                }
            }
            Require(pipe.GetProperty("Failure", PrivateInstance).GetValue(server, null) == null, "publisher failed");
        }
        Console.WriteLine("PASS real_dll_pipe_reflection_and_pins");
    }

    private static JObject Transfer(IDisposable server, MethodInfo publish, StreamReader reader, JObject packet)
    {
        publish.Invoke(server, new object[] { packet });
        var read = reader.ReadLineAsync();
        Require(read.Wait(TimeSpan.FromSeconds(3)) && read.Result != null, "pipe frame timeout or EOF");
        Require(read.Result == packet.ToString(Formatting.None), "pipe changed frame");
        return JObject.Parse(read.Result);
    }

    private static NamedPipeClientStream Connect(string suffix)
    {
        var client = new NamedPipeClientStream(".", suffix, PipeDirection.In, PipeOptions.Asynchronous);
        try
        {
            client.Connect(3000);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static string Constant(Type type, string name)
    {
        return (string)type.GetField(name, PrivateStatic).GetRawConstantValue();
    }

    private static string AttributeArgument(Type type, string name, int index)
    {
        return (string)type.GetCustomAttributesData().Single(a => a.AttributeType.FullName == name)
            .ConstructorArguments[index].Value;
    }

    private static void CheckField(Type type, string name, Type expected, BindingFlags flags)
    {
        var field = type.GetField(name, flags);
        Require(field != null && field.FieldType == expected, "field " + name);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
