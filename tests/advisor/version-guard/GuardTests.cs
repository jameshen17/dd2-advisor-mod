using System;
using System.IO;
using System.Linq;
using System.Reflection;
using DD2ProbeContract;
using DD2CombatProbe;

internal static class GuardTests
{
    private static int checks;

    private static void Require(bool ok, string message)
    {
        ++checks;
        if (!ok) throw new InvalidOperationException(message);
    }

    private static bool Rejected(Action check)
    {
        try { check(); return false; }
        catch (IOException) { return true; }
        catch (InvalidDataException) { return true; }
    }

    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, request) => {
            var file = new AssemblyName(request.Name).Name + ".dll";
            var path = args.Take(3).Select(dir => Path.Combine(dir, file)).FirstOrDefault(File.Exists);
            return path == null ? null : Assembly.LoadFrom(path);
        };
        try { Run(args[0], args[1], args[3]); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void CheckLifecycle(string valid, string pin)
    {
        var guard = new Compatibility();
        bool ready = true;
        string mod = null, files = valid;
        Action<string, object> inject = (key, value) => typeof(Compatibility)
            .GetField(key, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(guard, value);
        inject("pin", pin);
        inject("evidence", new Func<string>(() => files));
        inject("mods", new Func<string>(() => mod));
        inject("probeReady", new Func<bool>(() => ready));
        files = "pending";
        Require(!guard.Poll() && guard.Failure == null && !guard.Ready, "hash scan in progress");
        files = valid;
        Require(guard.Poll(), "verified start");
        mod = "pending";
        Require(!guard.Poll() && guard.Failure == null, "pending mod scan");
        mod = "!mod";
        Require(!guard.Poll() && guard.ModBlock == "mod", "active rule mod");
        mod = "unknown";
        Require(guard.Poll() && guard.TextOnly == "unknown" && guard.ModBlock == null, "active unclassified mod");
        mod = null;
        Require(guard.Poll() && guard.TextOnly == null, "back to clean profile");
        ready = false;
        Require(!guard.Poll() && guard.Failure != null, "deactivated probe");
        ready = true;
        Require(!guard.Poll(), "failed guard stays closed");
        guard = new Compatibility();
        inject("pin", pin);
        inject("evidence", new Func<string>(() => files));
        inject("mods", new Func<string>(() => null));
        Require(guard.Poll(), "new process");
        files = "!rules";
        Require(!guard.Poll() && guard.Failure == "rules", "late rule change");
    }

    private static void CheckWatcher(string build)
    {
        var directory = Directory.CreateDirectory(Path.Combine(build, "DD2Advisor")).FullName;
        foreach (var file in new[] { "DD2CombatProbe.dll", "DD2NativeCombatAction.dll", "DD2Advisor.dll", "DD2Suite.sha256" })
        {
            var member = Path.Combine(directory, file);
            File.WriteAllText(member, "original");
            using (var changed = new System.Threading.ManualResetEventSlim())
            using (GuardChecks.WatchSuite(directory, reason => changed.Set()))
            {
                foreach (var subdir in new[] { "runtime", "strategies/1.0.0", "logs", "." })
                {
                    var path = Directory.CreateDirectory(Path.Combine(directory, subdir)).FullName;
                    var temp = Path.Combine(path, "DD2Advisor.tmp");
                    File.WriteAllText(temp, "new");
                    File.Move(temp, temp + ".log");
                    File.Delete(temp + ".log");
                }
                Require(!changed.Wait(200), "portable runtime churn");
                if (file == "DD2Advisor.dll") File.Move(member, member + ".old");
                else File.AppendAllText(member, "modified");
                Require(changed.Wait(3000), "suite change: " + file);
            }
        }
    }

    private static void Run(string build, string managed, string excel)
    {
        CheckWatcher(build);
        var gamePath = Path.Combine(managed, "IronCrown.dll");
        var game = Assembly.LoadFrom(gamePath);
        Require(game.ManifestModule.ModuleVersionId.ToString() == Reviewed.GameMvid, "MVID");
        var gameHash = GuardChecks.FileHash(gamePath);
        string action;
        var error = GuardChecks.BindingFailure(game, Reviewed.Bindings, out action);
        Require(error == null && action == null, "real bindings " + error + " " + action);
        Require(GuardChecks.BindingFailure(game, Reviewed.Bindings.Replace("m_BattleTeams", "missing"), out action) != null,
            "missing read member");
        Require(GuardChecks.BindingFailure(game, Reviewed.Bindings.Replace("SetSelectedSkill", "missing"), out action) == null &&
            action != null, "only action member missing");
        Require(GuardChecks.BindingFailure(game, Reviewed.Bindings.Replace("System.Int32", "System.Int16"), out action) != null,
            "changed field type");

        var names = new[] { "DD2CombatProbe.dll", "DD2NativeCombatAction.dll", "DD2Advisor.dll" };
        var paths = names.Select(name => Path.Combine(build, name)).ToArray();
        var dlls = paths.Select(Assembly.LoadFrom).ToArray();
        Require(GuardChecks.ProbeLayout(dlls[0].GetType("DD2CombatProbe.Probe"), game), "actual probe fields");
        Require(!GuardChecks.ProbeLayout(typeof(GuardTests), game), "missing probe fields");
        var modules = dlls.Select(a => a.ManifestModule.ModuleVersionId.ToString()).ToArray();
        var probePin = GuardChecks.Package(paths, modules);
        foreach (var dll in dlls)
        {
            Require(GuardChecks.Constant(dll, "Reviewed", "Suite") == Reviewed.Suite, "suite stamp");
            Require(GuardChecks.Constant(dll, "Reviewed", "Protocols") == Reviewed.Protocols, "protocols");
            Require(GuardChecks.Constant(dll, "Reviewed", "Rules") == Reviewed.Rules, "rules pin");
        }
        foreach (var dll in dlls.Skip(1))
        {
            Require(GuardChecks.Constant(dll, "ProbeVersion", "Sha256").ToLowerInvariant() == probePin, "consumer SHA");
            Require(GuardChecks.Constant(dll, "ProbeVersion", "Mvid") == modules[0], "consumer MVID");
        }
        var tables = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rules = GuardChecks.Rules(excel, tables);
        Require(rules == Reviewed.Rules && tables.Count > 0, "verified rule names");
        ModGuard.VerifiedTables = tables;
        Require(GuardChecks.CheckFiles(gameHash + "|" + rules + "|" + probePin, probePin) == null,
            "installed CSV hash " + rules);
        CheckLifecycle(gameHash + "|" + rules + "|" + probePin, probePin);
        Require(GuardChecks.CheckFiles("changed|" + rules + "|" + probePin, probePin) != null, "game hash");
        Require(GuardChecks.CheckFiles(gameHash + "|old|" + probePin, probePin) != null, "old tables");
        Require(GuardChecks.CheckFiles(gameHash + "|" + rules + "|altered", probePin) ==
            GuardChecks.PackageMismatch, "altered probe repair message");
        Require(!GuardChecks.Peer(Reviewed.Probe, Reviewed.Probe, Reviewed.Suite, "0/2/1"), "wrong protocol");
        Require(!GuardChecks.Peer("old", Reviewed.Probe, Reviewed.Suite, Reviewed.Protocols), "old version");
        Require(!GuardChecks.Peer(Reviewed.Native, Reviewed.Native, "different", Reviewed.Protocols), "same version mix");

        // Real output bytes copied into an isolated directory. Never mutate the loaded DLLs.
        var stage = Directory.CreateDirectory(Path.Combine(build, "mixed")).FullName;
        var copies = names.Select(n => Path.Combine(stage, n)).ToArray();
        var manifest = Path.Combine(stage, "DD2Suite.sha256");
        File.Copy(Path.Combine(build, "DD2Suite.sha256"), manifest);
        for (int mask = 0; mask < 8; mask++)
        {
            for (int i = 0; i < 3; i++)
            {
                File.Copy(paths[i], copies[i], true);
                if ((mask & (1 << i)) != 0) File.AppendAllText(copies[i], "old");
            }
            Require(Rejected(() => GuardChecks.Package(copies, modules)) == (mask != 0), "mix " + mask);
        }
        for (int i = 0; i < 3; i++) File.Copy(paths[i], copies[i], true);
        for (int i = 0; i < 3; i++)
        {
            var wrong = (string[])modules.Clone();
            wrong[i] = Guid.NewGuid().ToString();
            Require(Rejected(() => GuardChecks.Package(copies, wrong)), "loaded module " + i);
            File.Delete(copies[i]);
            Require(Rejected(() => GuardChecks.Package(copies, modules)), "missing part " + i);
            File.Copy(paths[i], copies[i]);
        }
        File.AppendAllText(manifest, "extra");
        Require(Rejected(() => GuardChecks.Package(copies, modules)), "extra manifest line");
        File.Delete(manifest);
        Require(Rejected(() => GuardChecks.Package(copies, modules)), "missing manifest");

        var folder = Directory.CreateDirectory(Path.Combine(build, "mod")).FullName;
        var dlc = Directory.CreateDirectory(Path.Combine(folder, "dlc", "Excel")).FullName;
        var csv = Path.Combine(dlc, "hero_data_export.Group.csv");
        File.WriteAllText(Path.Combine(folder, "portrait.png"), "fixture");
        Require(ModGuard.Assess(folder, 1, "Skin", 1) == null, "skin");
        Require(ModGuard.Assess(folder, 2, "Missing", 1) != null, "missing data");
        File.WriteAllText(Path.Combine(dlc, "stagecoach_skin_data_export.Group.csv"), "fixture");
        Require(ModGuard.Assess(folder, 3, "Paint", 1) == null, "cosmetic CSV");
        File.WriteAllText(Path.Combine(dlc, "narration_entry_data_export_combat.Group.csv"), "fixture");
        Require(ModGuard.Assess(folder, 2, "Narrator", 1) == null, "non-combat narration table");
        var initial = GuardChecks.Rules(folder);
        File.WriteAllText(csv, "old");
        var old = GuardChecks.Rules(folder);
        File.WriteAllText(csv, "new");
        Require(old != initial && old != GuardChecks.Rules(folder), "DLC add or same-size change");
        Require(ModGuard.Assess(folder, 2, "CombatMod", 1).StartsWith("!") &&
            ModGuard.Assess(folder, 2, "CombatMod", 1).Contains("CombatMod"), "combat CSV");
        var beforeRename = GuardChecks.Rules(folder);
        File.Move(csv, Path.Combine(dlc, "unclassified.Group.csv"));
        Require(GuardChecks.Rules(folder) != beforeRename, "rename");
        var unknown = ModGuard.Assess(folder, 2, "Unknown", 1);
        Require(!unknown.StartsWith("!") && unknown.Contains("Unknown"), "text only");
        Require(ModGuard.Assess(null, 0, "Missing", 2).Contains("Missing"), "unreadable");
        Console.WriteLine("Compatibility checks passed: " + checks);
    }
}
