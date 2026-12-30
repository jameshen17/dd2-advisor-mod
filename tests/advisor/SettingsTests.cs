using Newtonsoft.Json.Linq;
using System.Threading.Tasks;

namespace DD2Advisor
{
    internal static partial class Tests
    {
        static partial void SettingsTests(string fixtures)
        {
            var keys = new[] { "F6", "F7", "F8", "F11" };
            Check(Hotkeys.Allowed("F6", new string[0], keys), "default mark key");
            Check(!Hotkeys.Allowed("F6", new[] { " f6 " }, keys), "native conflict");
            Check(!Hotkeys.Allowed("F6", new string[0], new[] { "F6", "F6" }), "duplicate");
            Check(!Hotkeys.Allowed("F9", new string[0], new[] { "F9" }), "reserved");
            Check(!Hotkeys.Allowed("F12", new string[0], new[] { "F12" }), "Steam screenshot");
            Check(!Hotkeys.Allowed("F13", new string[0], new[] { "F13" }), "unsupported Input System function key");
            Check(!Hotkeys.Allowed("Escape", new string[0], new[] { "Escape" }), "base input");
            Check(Hotkeys.RebindError("F4", new string[0], keys, 2, false) == null, "new key accepted");
            Check(Hotkeys.RebindError("F7", new string[0], keys, 2, false) == "advisor_key", "advisor conflict");
            Check(Hotkeys.RebindError("F4", new string[0], keys, 2, true) == "game_key", "game map conflict");
            var all = new[] { "F4", "F7", "F8", "F11", "F10" };
            Check(Hotkeys.RebindError("F10", new string[0], all, 4, false) == null &&
                Hotkeys.RebindError("F10", new string[0], all, 4, true) == "game_key" &&
                Hotkeys.RebindError("F10", new string[0], all, 0, false) != null, "F10 only for unoccupied auto binding");
            Storage();
            TestEvidence();
            Check(!Hotkeys.Bindable("F01") && Hotkeys.Display("Alpha1") == "1", "canonical hotkeys");
            BufferedSettingsClick();
            ModalInputRecovery();

            foreach (var viewport in new[] { new Bounds2(0, 0, 1280, 720),
                new Bounds2(0, 0, 1920, 1080), new Bounds2(0, 0, 3840, 2160), new Bounds2(48, 16, 3200, 1080) })
            {
                var panel = Layout.Panel(viewport, Corner.TopLeft, 160, 164, new Bounds2[0]);
                Check(panel.IsVisible(viewport.X + viewport.Width, viewport.Y + viewport.Height), "within safe area");
                var moved = Layout.Panel(viewport, Corner.TopLeft, 160, 164, new[] { panel });
                Check(moved.Width > 0 && !Layout.Overlaps(panel, moved), "avoid native region");
                Check(Layout.Panel(viewport, Corner.TopLeft, 100, 42, new[] { viewport }).Width == 0, "hide if covered");
            }
        }

        private static void BufferedSettingsClick()
        {
            var modal = new ModalClose();
            int gameClicks = 0, forwardedScroll = 0;
            var pendingMouse = new[] { "left", "right", "middle", "scroll" };
            // Exercise delayed button releases across frames.
            modal.Request(10, 100); // F11
            Check(!modal.CanProcess(10) && !modal.CanRelease(10, false), "close retains shield into a later update");
            Check(modal.CanProcess(11) && !modal.CanRelease(11, false), "pending module events hit the shield");
            foreach (var input in pendingMouse)
                if (modal.CanRelease(11, false))
                {
                    if (input == "scroll") forwardedScroll++;
                    else gameClicks++;
                }
            modal.Processed(11, true);
            Check(!modal.CanRelease(12, false), "wait for physical release and fresh process");
            modal.Processed(12, false);
            Check(!modal.CanRelease(12, false) && modal.CanRelease(13, false), "restore only after completed update");
            Check(gameClicks == 0 && forwardedScroll == 0, "F11 close never forwards buffered clicks or scroll");
        }

        private static void ModalInputRecovery()
        {
            var modal = new ModalClose();
            modal.Request(10, 100);
            Check(modal.Update(10, 100, false, false, false, false) == ModalUpdate.Block, "shield on F11 frame");
            Check(modal.Update(11, 100.1f, false, false, false, false) == ModalUpdate.Process,
                "null module allows EventSystem.Update to select a module");
            modal.Processed(12, false);
            Check(modal.Update(13, 100.3f, true, true, true, false) == ModalUpdate.Release,
                "selected module drains and releases");
            Check(modal.Update(13, 100.3f, true, true, false, false) == ModalUpdate.Process,
                "new EventSystem must drain its own module");
            modal.Processed(13, false);
            Check(modal.Update(14, 100.4f, true, true, true, false) == ModalUpdate.Release,
                "replacement EventSystem releases after its own update");
            Check(modal.Update(11, 100.1f, true, false, false, false) == ModalUpdate.Release,
                "unsupported module releases immediately");
            Check(!modal.Expired(101.9f) && modal.Expired(102), "LateUpdate releases with no EventSystem");
            modal.Request(20, 101);
            Check(modal.Update(20, 101, true, true, true, true) == ModalUpdate.Process &&
                modal.Update(21, 102, true, true, false, true) == ModalUpdate.Release,
                "held controls and repeated close do not extend the two-second timeout");
        }

        private static void TestReservedKeyNotice()
        {
            const string notice = "F5、F6 是游戏按键，请换一个";
            var prefs = new SettingsState(null);
            System.Func<bool> shown = () => {
                var plan = new UiPlan(false, 1, (label, size, bold) => label.Length * size);
                SettingsPlan.Draw(plan, 1920, 1080, prefs, -1, null, 0, "", "", "", null);
                return plan.Nodes.Exists(node => node.Text == notice);
            };
            Check(!shown(), "default keys do not show a native conflict");
            prefs.Keys[1] = "F6";
            Check(shown(), "an old F6 details binding prompts the player to rebind");
            prefs.Keys[1] = "F7";
            prefs.AutoKey = "F5";
            Check(shown(), "an old F5 autoplay binding prompts the player to rebind");
            prefs.AutoKey = "F10";
            Check(!shown(), "the guidance disappears once the bindings are fixed");
        }

        private static void TestEvidence()
        {
            var e = new EvidenceActions();
            e.Command("preview");
            Check(!e.Confirming && e.Message.Contains("未连接"), "offline is not a successful export");
            var requests = new System.Collections.Generic.List<JObject>();
            var manifest = new JObject { { "battle.json", "redacted" } };
            var ready = new JObject { { "ok", true }, { "ticket", "token" }, { "files", manifest }, { "number", 3 } };
            e.Request = request => {
                requests.Add(request);
                return Task.FromResult((string)request["op"] == "preview" ? ready : new JObject { { "ok", true } });
            };
            e.Command("preview"); e.Tick();
            Check(requests.Count == 1 && (string)requests[0]["battle"] == "latest" &&
                e.Confirming && e.Message.Contains("battle.json"), "preview before writing");
            e.Command("cancel"); e.Command("confirm");
            Check(requests.Count == 1, "cancel invalidates ticket");
            e.Command("preview"); e.Tick(); e.Command("confirm"); e.Tick(); e.Command("confirm");
            Check(requests.Count == 3 && (string)requests[2]["op"] == "write" &&
                (string)requests[2]["ticket"] == "token", "single write of reviewed bytes");
            e.Command("delete");
            Check(requests.Count == 3 && e.Confirming, "delete requires confirmation");
            e.Command("confirm"); e.Tick();
            Check((string)requests[3]["op"] == "delete" && !e.Confirming, "confirmed delete");
            manifest["raw"] = "unexpected";
            e.Command("preview"); e.Tick();
            Check(!e.Confirming && e.Message.Contains("失败"), "unknown manifest denied");
            var delayed = new TaskCompletionSource<JObject>();
            e.Request = request => delayed.Task;
            e.Command("preview"); e.Cancel(); delayed.SetResult(ready); e.Tick();
            Check(!e.Confirming && e.Message == null, "late preview ignored when settings closed");
        }

        private static void Storage()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.Guid.NewGuid() + ".json");
            try
            {
                var prefs = new SettingsState(path);
                Check(prefs.Position == Corner.TopLeft && prefs.Scale == 100, "design defaults");
                Check(prefs.StartWithGame && !prefs.AutoEveryFight && prefs.AutoDwell == 2, "automatic settings default");
                Check(!prefs.GuideSeen && prefs.RecordingMode == "summary", "new user guidance and recording");
                System.Func<bool> guideVisible = () => {
                    var plan = new UiPlan(false, 1, (label, size, bold) => label.Length * size);
                    PanelPlan.Draw(plan, 1920, 1080, Corner.TopLeft, 100, true, false, null, "connected", false,
                        null, false, "F11");
                    PanelPlan.Guide(plan, prefs, 1920, 1080);
                    return plan.Nodes.Exists(n => n.Action == "guide-seen");
                };
                Check(guideVisible(), "guide shown on first connection");
                prefs.GuideSeen = true;
                Check(!guideVisible(), "dismissed guide hidden");
                prefs.RecordingMode = "off";
                prefs.StartWithGame = false;
                prefs.AutoEveryFight = true;
                prefs.AutoDwell = 4;
                prefs.Panel = false;
                prefs.Details = true;
                prefs.Keys[2] = "F3";
                prefs.Save(1);
                prefs.Resize(157, 10, true);
                prefs.Tick(259);
                var reopened = new SettingsState(path);
                reopened.Load();
                Check(reopened.GuideSeen && reopened.RecordingMode == "off", "guide and privacy survive restart");
                Check(!reopened.StartWithGame && reopened.AutoEveryFight && reopened.AutoDwell == 4,
                    "automatic settings survive a restart");
                Check(!reopened.Panel && reopened.Details && reopened.Keys[2] == "F3" && reopened.Scale == 100,
                    "save toggles and key atomically; delay slider write");
                prefs.Tick(260);
                reopened.Load();
                Check(reopened.Scale == 155, "slider goes in five percent steps");
                prefs.Reset(300);
                reopened.Load();
                Check(reopened.GuideSeen, "reset does not repeat guide");
                Check(reopened.Keys[2] == "F8" && reopened.Panel && !reopened.Details, "restore and persist defaults");
                var legacy = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(path));
                legacy.Remove("startWithGame");
                legacy.Remove("autoEveryFight");
                legacy.Remove("autoDwell");
                Check((string)legacy["keys"][0] == "F4", "new marks default");
                legacy["keys"][0] = "F6";
                legacy["keys"][2] = "F4";
                legacy["autoKey"] = "F3";
                legacy["panel"] = false;
                legacy["future_setting"] = "retain";
                System.IO.File.WriteAllText(path, legacy.ToString());
                reopened.Load();
                Check(reopened.StartWithGame && !reopened.AutoEveryFight && reopened.AutoDwell == 2,
                    "legacy settings get safe defaults");
                Check(reopened.Keys[0] == "F2" && reopened.Keys[2] == "F4" && reopened.AutoKey == "F3",
                    "migrate F6 without replacing a configured binding");
                legacy["keys"][0] = "F2";
                Check(Newtonsoft.Json.Linq.JToken.DeepEquals(legacy,
                    Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(path))), "migration changes only the mark key");
                Check(Hotkeys.RebindError("F6", new string[0], reopened.Keys, 0, false) == "game_key" &&
                    Hotkeys.RebindError("F5", new string[0], reopened.Keys, 0, false) == "game_key", "native report and screenshot keys");
                reopened.RecordingMode = "detailed";
                reopened.Save(1);
                reopened.Load();
                Check(reopened.RecordingMode == "detailed" && (string)JObject.Parse(System.IO.File.ReadAllText(path))["future_setting"] == "retain",
                    "save preserves other preferences");
                System.IO.File.WriteAllText(path, "{ broken");
                reopened.Load();
                Check(reopened.Warning == UiStyle.BadConfig, "invalid configuration warning");
                var invalid = new SettingsState(System.IO.Path.Combine(path, "child.json"));
                invalid.Panel = false;
                invalid.Save(1);
                Check(invalid.SaveFailed && !invalid.Panel, "save failure retains live preference");
            }
            finally { System.IO.File.Delete(path); }
        }
    }
}
