using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using Assets.Code.Game;
using Assets.Code.Mod;
using DD2ProbeContract;

namespace DD2CombatProbe
{
    // Inspection must not change mod settings or create missing services.
    internal sealed class ModGuard
    {
        private static readonly FieldInfo Manager = typeof(ModMgr).BaseType.GetField("m_instance",
            BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo Mods = typeof(ModMgr).GetField("mods",
            BindingFlags.NonPublic | BindingFlags.Instance);
        // Publish names only from the exact set of files that passed the digest check.
        internal static volatile HashSet<string> VerifiedTables;
        private static readonly string[] CombatNames = {
            "combat", "actor", "skill", "hero", "enemy", "monster", "buff", "item", "token",
            "battle", "effect", "damage", "status", "trinket", "quirk", "stat_", "modifier", "boss"
        };
        private const int Data = 2; // Data-only category for compatibility checks.
        private const string Unknown = "无法确认当前存档的模组，仅显示文字建议";
        private sealed class Entry
        {
            internal string Path, Name;
            internal int Type;
            internal bool Loaded, Enabled;
            internal ulong Id;

            internal bool Same(ModInfo mod)
            {
                return Path == mod.path && Id == mod.id && Name == mod.modName && Type == mod.type &&
                    Loaded == mod.isLoaded && Enabled == mod.on;
            }
        }

        private Entry[] snapshot;
        private volatile string result;
        private volatile bool scanning;
        private readonly Stopwatch wait = new Stopwatch();
        private string Pending()
        {
            wait.Start();
            return wait.ElapsedMilliseconds < 8000 ? "pending" : Unknown;
        }

        internal string Current()
        {
            if (GameModeMgr.CurrentMode != GameModeType.COMBAT)
            {
                snapshot = null;
                wait.Reset();
                return null;
            }
            try
            {
                var manager = Manager.GetValue(null) as ModMgr;
                var mods = manager == null ? null : Mods.GetValue(manager) as List<ModInfo>;
                if (mods == null) return Unknown;
                if (manager.LoadingMods) { snapshot = null; return Pending(); }
                if (scanning) return Pending();
                wait.Reset();
                int i = 0;
                bool same = snapshot != null;
                foreach (var mod in mods)
                {
                    if (mod == null) return Unknown;
                    if (!mod.on && !mod.isLoaded) continue;
                    if (same && (i >= snapshot.Length || !snapshot[i].Same(mod))) same = false;
                    i++;
                }
                if (i == 0) { snapshot = null; return null; }
                if (same && i == snapshot.Length) return result;
                var selected = mods.Where(m => m.on || m.isLoaded).Select(m => new Entry {
                    Path = m.path, Name = m.modName, Type = m.type, Id = m.id, Enabled = m.on, Loaded = m.isLoaded
                }).ToArray();
                snapshot = selected;
                result = Unknown;
                scanning = true;
                new Thread(() => Inspect(selected)) { IsBackground = true, Name = "DD2 mod list" }.Start();
                return Pending();
            }
            catch (Exception) { scanning = false; snapshot = null; return Unknown; }
        }

        private void Inspect(Entry[] selected)
        {
            try
            {
                string warning = null;
                foreach (var mod in selected)
                {
                    string issue = Assess(mod.Path, mod.Type, mod.Name, mod.Id);
                    if (issue == null) continue;
                    warning = issue;
                    if (issue.StartsWith("!", StringComparison.Ordinal)) break;
                }
                result = warning;
            }
            catch (Exception) { result = Unknown; }
            finally { scanning = false; }
        }

        internal static string Assess(string path, int type, string name, ulong id)
        {
            if (String.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { '/', '\\', ':', '<', '>' }) >= 0)
                name = id == 0 ? "名称未知" : "#" + id;
            var label = "模组「" + new string(name.Where(c => !Char.IsControl(c)).Take(48).ToArray()) + "」";
            string uncertain = label + "的规则不明，仅显示文字建议";
            try
            {
                if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) || path.StartsWith(@"\\") ||
                    Path.GetFullPath(path).Length <= 3) return uncertain;
                var tables = VerifiedTables;
                if (tables == null) return uncertain;
                var directories = new Stack<string>();
                directories.Push(path);
                bool csv = false, unknown = false;
                int entries = 0;
                while (directories.Count > 0)
                {
                    var directory = directories.Pop();
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) { unknown = true; continue; }
                    foreach (var file in Directory.EnumerateFileSystemEntries(directory))
                    {
                        if (++entries > 20000) return uncertain;
                        var attributes = File.GetAttributes(file);
                        if ((attributes & FileAttributes.ReparsePoint) != 0) { unknown = true; continue; }
                        if ((attributes & FileAttributes.Directory) != 0) { directories.Push(file); continue; }
                        var table = Path.GetFileName(file).ToLowerInvariant();
                        if (table.EndsWith(".xls", StringComparison.Ordinal) ||
                            table.EndsWith(".xlsx", StringComparison.Ordinal)) unknown = true;
                        if (!table.EndsWith(".csv", StringComparison.Ordinal)) continue;
                        csv = true;
                        if (table == "stagecoach_skin_data_export.group.csv" ||
                            table == "cinematic_subtitles_data_export.group.csv" ||
                            tables.Contains(table) && (table.StartsWith("haptics_data_export_", StringComparison.Ordinal) ||
                                table.StartsWith("achievement_data_export", StringComparison.Ordinal) ||
                                table.StartsWith("narration_entry_data_export", StringComparison.Ordinal) ||
                                table.StartsWith("narration_type_data_export", StringComparison.Ordinal))) continue;
                        if (tables.Contains(table) || CombatNames.Any(table.Contains))
                            return "!" + label + "包含战斗规则表";
                        unknown = true;
                    }
                }
                return unknown || (!csv && (type & Data) != 0) ? uncertain : null;
            }
            catch (Exception) { return uncertain; }
        }
    }
}
