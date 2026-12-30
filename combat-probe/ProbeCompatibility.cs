using System;
using System.IO;
using System.Threading;
using DD2ProbeContract;

namespace DD2CombatProbe
{
    public sealed partial class Probe
    {
        private readonly Compatibility compatibility = new Compatibility();
        private ModGuard modGuard;
        public string CurrentModStatus => ReferenceEquals(active, this)
            ? (modGuard ?? (modGuard = new ModGuard())).Current() : null;
        private volatile string evidence, changed;
        private FileSystemWatcher rulesWatcher, pluginWatcher, gameWatcher;
        private bool stopped;

        public string CompatibilityEvidence => changed ?? evidence;
        public string CompatibilityFailure => compatibility.Failure;
        public bool CompatibilityReady => compatibility.Ready && ReferenceEquals(active, this) && isActiveAndEnabled;

        private void Start()
        {
            compatibility.Begin(PluginId);
            if (compatibility.Failure != null) return;
            try
            {
                var managed = Path.GetDirectoryName(compatibility.GamePath);
                var rules = Path.Combine(Path.GetDirectoryName(managed), "StreamingAssets", "Excel");
                rulesWatcher = Watch(rules, "*", true, "!规则表或 DLC 已变化");
                pluginWatcher = GuardChecks.WatchSuite(Path.GetDirectoryName(compatibility.Paths[0]), reason => changed = reason);
                gameWatcher = Watch(managed, "IronCrown.dll", false, "!游戏程序集已变化");
                // Exactly one reader. It never calls Unity or waits on the game thread.
                evidence = "pending";
                new Thread(() => InspectFiles(rules)) { IsBackground = true, Name = "DD2 compatibility" }.Start();
            }
            catch (Exception) { compatibility.Stop("无法监测游戏或规则目录"); }
        }

        private FileSystemWatcher Watch(string path, string filter, bool recursive, string reason)
        {
            var watch = new FileSystemWatcher(path, filter) {
                IncludeSubdirectories = recursive,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size
            };
            watch.Changed += (sender, e) => changed = reason;
            watch.Created += (sender, e) => changed = reason;
            watch.Deleted += (sender, e) => changed = reason;
            watch.Renamed += (sender, e) => changed = reason;
            watch.Error += (sender, e) => changed = "!文件监测已中断";
            try { watch.EnableRaisingEvents = true; return watch; }
            catch { watch.Dispose(); throw; }
        }

        private void InspectFiles(string rules)
        {
            try
            {
                var probe = GuardChecks.Package(compatibility.Paths, compatibility.Modules);
                var tables = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var digest = GuardChecks.Rules(rules, tables);
                if (digest == Reviewed.Rules) ModGuard.VerifiedTables = tables;
                evidence = GuardChecks.FileHash(compatibility.GamePath) + "|" + digest + "|" + probe;
            }
            catch (InvalidDataException) { evidence = "!" + GuardChecks.PackageMismatch; }
            catch (Exception) { evidence = "!无法读取插件清单、游戏或规则表"; }
        }

        private void Update()
        {
            if (stopped) return;
            if (!compatibility.Poll())
            {
                if (compatibility.Failure == null && ReferenceEquals(active, this))
                {
                    try { InvalidateSelection(); }
                    catch (Exception error) { Disable(error); }
                }
                if (compatibility.Failure != null)
                {
                    Logger.LogWarning(compatibility.Failure);
                    if (ReferenceEquals(active, this)) OnDestroy();
                    else StopCompatibility();
                }
                return;
            }
            if (ReferenceEquals(active, this)) return;
            try { ActivateProbe(); }
            catch (Exception error) { Disable(error); }
            if (!ReferenceEquals(active, this)) compatibility.Stop("战斗读取组件启动失败");
        }

        private void StopCompatibility()
        {
            stopped = true;
            compatibility.Stop("战斗读取组件已停止");
            foreach (var watcher in new[] { rulesWatcher, pluginWatcher, gameWatcher })
                if (watcher != null)
                    try { watcher.Dispose(); } catch (Exception) { }
        }
    }
}
