using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using BepInEx;
using BepInEx.Bootstrap;
using DD2ProbeContract;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

namespace DD2Advisor
{
    [BepInPlugin("local.dd2.advisor", "DD2 Advisor", UiStyle.Version)]
    [BepInDependency("local.dd2.nativecombat", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(ProbeStamp.ProbeId, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly System.Collections.Generic.List<Bounds2> arrows = new System.Collections.Generic.List<Bounds2>();
        private readonly Projection projection = new Projection();
        private Reducer reducer;
        private ProbeStamp probe;
        private Client client;
        private AdvisorAutoStart launcher;
        private volatile bool quitting, inspected;
        private volatile string packageError;
        private string lastService;
        private Hud hud, modalHud, markerHud;
        private FontSet fonts;
        private bool hasConnected, wasBattle, useLeft, lowerShift, desiredShift;
        private long disconnectedAt, turnAt, turnEpoch, shiftAt;
        private double panelAlpha;
        private string previousStatus;
        private Combat combat;
        private Marks marks;
        private Settings settings;
        private AdvisorInput input;
        private bool panelReady, gateReady, menuChecked;
        private string folderName, failure;
        private BaseUnityPlugin nativePlugin;
        private int mainThread, menuFrames, slowFrames, menuIntervals;
        private float maxFrame;
        private long nextPing, menuSince;
        private Type observedInputModule;

        private void Start()
        {
            var directory = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
            new Thread(() => {
                try { AdvisorAutoStart.Validate(directory); }
                catch (InvalidDataException error) { packageError = error.Message; }
                catch (PathTooLongException) { packageError = "路径过长，请用较短的 Steam 库路径"; }
                catch (UnauthorizedAccessException) { packageError = "请检查顾问文件的读取权限和保护历史"; }
                catch (Exception) { packageError = "顾问文件不完整，请删除顾问文件夹后重新解压"; }
                finally { inspected = true; }
            }) { IsBackground = true, Name = "DD2 Advisor integrity" }.Start();
            compatibility.Begin(Compatibility.AdvisorId);
            mainThread = Thread.CurrentThread.ManagedThreadId;
            Check("settings", () => { settings = new Settings(Path.Combine(Paths.ConfigPath, "local.dd2.advisor-ui.json")); return "configuration loaded"; });
            Check("input", () => {
                input = new AdvisorInput();
                return "Unity Input System, keyboard=" + input.HasKeyboard + ", mouse=" + input.HasPointer;
            }, () => input = null);
            Check("canvas", () => {
                fonts = new FontSet(transform);
                markerHud = new Hud(transform, UiStyle.MarkLayer, "Advisor markers", null, false);
                hud = new Hud(transform, UiStyle.PanelLayer, "Advisor HUD", fonts, true);
                modalHud = new Hud(transform, UiStyle.SettingsLayer, "Advisor settings", fonts, true);
                hud.CheckCanvas();
                marks = new Marks(markerHud);
                panelReady = true;
                return "three overlay canvases; Chinese font ready";
            }, () => { if (hud != null) Destroy(hud.Root); hud = null; });
        }

        private void Initialize()
        {
            gateReady = Check("screen gate", () => {
                ScreenGate.BattleVisible(false);
                ScreenGate.SettingsVisible();
                SceneManager.activeSceneChanged += SceneChanged;
                return "scene changes subscribed";
            });
            if (marks != null)
                Check("object lookup", () => {
                    combat = new Combat();
                    return "combat fields verified; " + combat.CheckLookup();
                }, () => combat = null);
            Check("probe binding", () => {
                probe = new ProbeStamp(compatibility);
                probe.Refresh();
                return "combat probe " + DD2ProbeContract.ProbeVersion.Value + ". Player turn data is checked in battle.";
            }, () => probe = null);
            if (probe == null && failure == null) failure = "probe_binding";
            PluginInfo native;
            if (failure == null)
            {
                if (!Chainloader.PluginInfos.TryGetValue("local.dd2.nativecombat", out native) ||
                    native.Metadata.Version.ToString() != Reviewed.Native) failure = "native_version";
                else
                {
                    nativePlugin = native.Instance;
                    if (nativePlugin == null) failure = "native_version";
                }
            }
            if (!gateReady || failure != null)
            {
                compatibility.Stop("战斗读取接口不兼容");
                return;
            }
            actionFailure = compatibility.ActionFailure;
            if (actionFailure == null && !Check("auto battle binding", () => {
                BindAutoBattle(); return "scoped native battle actions ready";
            })) actionFailure = "自动出招接口不兼容";
            if (actionFailure != null) Logger.LogWarning(CompatibilityStatus);
            if (probe != null && failure == null &&
                !Check("transport setup", () => {
                    reducer = new Reducer(Guid.NewGuid().ToString("N"));
                    int pid;
                    long started;
                    using (var process = Process.GetCurrentProcess())
                    {
                        pid = process.Id;
                        started = process.StartTime.ToFileTimeUtc();
                    }
                    folderName = String.Format(CultureInfo.InvariantCulture, "{0}-{1}", pid, started);
                    var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "DD2Advisor", "live", folderName);
                    Directory.CreateDirectory(folder);
                    client = new Client(folder, message => Logger.LogWarning(message));
                    if (settings != null) settings.State.Evidence.Request = client.RequestEvidence;
                    var dll = typeof(Plugin).Assembly.Location;
                    launcher = new AdvisorAutoStart(() => {
                        if (quitting) return 0;
                        using (var process = Process.Start(AdvisorAutoStart.Command(dll, pid, started,
                            Directory.GetParent(folder).Parent.FullName, settings.State.RecordingMode)))
                            return AdvisorAutoStart.WaitForLauncher(process, () => quitting, message => Logger.LogWarning(message));
                    }, message => Logger.LogWarning(message));
                    return "background exchange started: " + folderName;
                })) failure = "transport_setup";
        }

        private bool Check(string feature, Func<string> inspect, Action recover = null)
        {
            return Guard(feature, () => Logger.LogInfo("Advisor self-check " + feature + ": " + inspect()), recover);
        }

        private bool Guard(string feature, Action update, Action recover = null)
        {
            try { update(); return true; }
            catch (Exception error)
            {
                Logger.LogWarning("Advisor " + feature + " unavailable: " + error.GetType().Name);
                if (recover != null) recover();
                return false;
            }
        }

        private void SceneChanged(Scene previous, Scene current)
        {
            StopAutoBattle("离开了战斗");
            ClearAdvice();
            if (combat != null) combat.Clear();
            menuSince = 0;
            menuFrames = slowFrames = 0;
            maxFrame = 0;
            Logger.LogInfo("Advisor scene transition: advice and target cache cleared");
        }

        private void LateUpdate()
        {
            if (CheckCompatibility()) UpdateVerified();
        }

        private void UpdateVerified()
        {
            Guard("settings input release", ModalInput.Tick);
            if (settings == null || hud == null) { StopAutoBattle("面板出错"); return; }
            var now = clock.ElapsedMilliseconds;
            bool autoInBattle = false, combatMode = false, loading = false, covering = true;
            bool focused = Application.isFocused;
            bool allowSettings = false, mainMenu = false;
            if (gateReady)
                gateReady = Guard("screen gate", () => {
                    loading = ScreenGate.Loading;
                    combatMode = ScreenGate.InCombatMode;
                    covering = ScreenGate.Covering;
                    autoInBattle = ScreenGate.BattleVisible(false);
                    allowSettings = ScreenGate.SettingsVisible();
                    mainMenu = ScreenGate.MainMenu;
                });
            var events = EventSystem.current;
            var inputModule = events == null ? null : events.currentInputModule;
            var moduleType = inputModule == null ? null : inputModule.GetType();
            if (moduleType != observedInputModule)
            {
                observedInputModule = moduleType;
                if (moduleType != null) Logger.LogInfo("Advisor scene EventSystem input module: " + moduleType.FullName);
            }
            if (mainMenu && !menuChecked && SceneManager.GetActiveScene().isLoaded && Screen.width > 0 &&
                (client == null || client.Ready || now > 10000))
            {
                menuChecked = true;
                Logger.LogInfo("Advisor screen: " + Screen.width + " x " + Screen.height + ", layer " + UiStyle.PanelLayer);
            }
            MonitorMenu(mainMenu, now);
            if (!gateReady && failure == null) failure = "screen_gate";
            Guard("settings input", () => settings.Update(input, !loading && Application.isFocused, allowSettings, now),
                () => settings.Dispose());
            bool workerRestarting = false, heartbeatWaiting = false;
            var reading = new ServiceHeartbeat.Reading { Failure = "NoClient" };
            string connection = client != null ? client.ReadConnection(out workerRestarting, out heartbeatWaiting, out reading) : "disconnected";
            if (launcher != null)
                launcher.Update(now, settings.State.StartWithGame && failure == null, connection);
            var service = client == null ? null : client.ServiceInstance;
            if (service != null && service != lastService)
            {
                if (lastService != null)
                {
                    StopAutoBattle("刚重新连上", error: true);
                    ClearAdvice();
                }
                lastService = service;
            }
            if (loading || (covering && !settings.Open))
            {
                Guard("auto battle screen", () => UpdateAutoBattle(null, false,
                    connection, workerRestarting, heartbeatWaiting, reading, now, focused,
                    loading ? "离开了战斗" : "打开了菜单"),
                    () => StopAutoBattle("读不到战斗", error: true));
                ClearAdvice();
                modalHud.HidePanel();
                return;
            }
            bool autoRunning = autoBattle != null && autoBattle.Active;
            if (!focused && !autoRunning && (autoBattle == null || !autoBattle.Settling))
            {
                ClearAdvice();
                modalHud.HidePanel();
                return;
            }
            if (!combatMode || !wasBattle) { useLeft = false; lowerShift = desiredShift = false; }
            wasBattle = combatMode;
            Decision visible = null;
            if (connection == "connected") { hasConnected = true; disconnectedAt = 0; }
            else if (connection == "disconnected" && hasConnected)
            {
                if (disconnectedAt == 0) disconnectedAt = now;
            }
            if (probe != null && client != null)
                Guard("combat advice", () => visible = UpdateAdvice(autoInBattle && (focused || autoRunning) && failure == null &&
                    connection == "connected", now), () => {
                    ClearAdvice();
                    probe = null;
                    failure = "probe_binding";
                });
            if (compatibility.Failure != null)
            {
                CheckCompatibility();
                return;
            }
            if (reducer != null && turnEpoch != reducer.Epoch)
            {
                turnEpoch = reducer.Epoch;
                turnAt = now;
            }
            bool playerTurn = reducer != null && reducer.Key != null;
            var status = PanelText.Status(connection, failure, combatMode, playerTurn,
                playerTurn ? reducer.Status : null);
            if (failure == null && autoInBattle && connection == "connected" && probe != null && probe.Oversized)
                status = "frame_oversize";
            if (status == "waiting" && now - turnAt < UiStyle.WaitMs) status = "blank";
            if (status == "disconnected" && disconnectedAt != 0 && now - disconnectedAt < UiStyle.DisconnectMs)
                status = combatMode ? "blank" : "connecting";
            if (failure == null && connection != "connected" && launcher != null && launcher.Status != null)
                status = launcher.Status;
            if (compatibility.TextOnly != null)
            {
                Guard("text advice", () => {
                    if (marks != null) marks.Hide();
                    if (!settings.Open && focused && autoInBattle && settings.State.Panel)
                        ShowCompatibility(compatibility.TextOnly, false, true, failureSelection ? null : visible);
                    else hud.HidePanel();
                    if (settings.Open)
                    {
                        Draw(null, status, connection, combatMode, now, true);
                        if (focused) settings.HandlePointer(input, hud, modalHud, allowSettings, now);
                    }
                    else modalHud.HidePanel();
                }, () => { hud.HidePanel(); modalHud.HidePanel(); });
                return;
            }
            Guard("auto battle", () => UpdateAutoBattle(visible, autoInBattle, connection, workerRestarting, heartbeatWaiting, reading, now, focused),
                () => StopAutoBattle("出招时出错", error: true));
            if (!focused && (autoBattle == null || !autoBattle.Active))
            {
                hud.HidePanel();
                modalHud.HidePanel();
                if (marks != null) marks.Hide();
                return;
            }
            if (failureSelection) visible = null;
            if (covering) { visible = null; hud.HidePanel(); marks.Hide(); }
            Guard("advisor display", () => {
                Draw(covering ? null : visible, status, connection, combatMode, now, covering);
                if (focused) settings.HandlePointer(input, hud, modalHud, allowSettings, now);
            }, () => { StopAutoBattle("面板出错", error: true); hud.HidePanel(); modalHud.HidePanel(); marks.Hide(); settings.Dispose(); });
        }

        private void MonitorMenu(bool mainMenu, long now)
        {
            if (!mainMenu || !menuChecked || menuIntervals >= 10)
            {
                menuSince = 0;
                menuFrames = slowFrames = 0;
                maxFrame = 0;
                return;
            }
            if (menuSince == 0) menuSince = now;
            float elapsed = Time.unscaledDeltaTime;
            menuFrames++;
            if (elapsed > .05f) slowFrames++;
            maxFrame = Mathf.Max(maxFrame, elapsed);
            long window = now - menuSince;
            if (window < 60000) return;
            menuIntervals++;
            Logger.LogInfo(String.Format(CultureInfo.InvariantCulture,
                "Advisor main menu sample {0}/10: {1} ms, {2} frames, {3} over 50 ms, max {4:0.0} ms",
                menuIntervals, window, menuFrames, slowFrames, maxFrame * 1000));
            menuFrames = slowFrames = 0;
            maxFrame = 0;
            menuSince = now;
        }

        private Decision UpdateAdvice(bool inBattle, long now)
        {
            bool available = inBattle &&
                ((settings.State.Panel && panelReady) || (settings.State.Marks && combat != null) ||
                 (autoBattle != null && (autoBattle.Active || settings.State.AutoEveryFight))) && probe.Refresh();
            if (available && combat != null) combat.SetRound(probe.CombatRound);
            string key = available ? probe.Key : null;
            var epoch = reducer.Epoch;
            reducer.Visible(now);
            reducer.Context(key, available ? probe.Selected : null, reducer.Reconnect, available ? probe.Fingerprint : null);
            if (now >= nextPing || epoch != reducer.Epoch)
            {
                client.Send(reducer, key == null ? 0 : reducer.Sent(now));
                nextPing = now + 250;
            }
            var reply = client.Take();
            if (reply != null)
                reducer.Receive(reply, now, reply.Type != "advice" || (available && probe.Accepts(reply)));
            var visible = reducer.Visible(now);
            if (visible != null && (!probe.Accepts(visible) ||
                (combat != null && (combat.TargetDied(visible.Target, probe) ||
                    Array.Exists(visible.TargetIds, id => combat.TargetDied(id, probe))))))
            {
                ClearAdvice();
                return null;
            }
            return visible;
        }

        private void Draw(Decision visible, string status, string connection, bool battle, long now, bool covering)
        {
            var prefs = settings.State;
            Bounds2 skill = new Bounds2();
            arrows.Clear();
            bool preview = autoBattle != null && autoBattle.IsPreview(visible);
            if (!covering && visible != null && combat != null && (prefs.Marks || preview) &&
                PanelText.ShowRecommendationMarks(visible, prefs.Panel))
            {
                combat.Locate(visible, hud.Scale, out skill, arrows);
                marks.Draw(skill, arrows, visible.Stage == "initial", prefs.Contrast,
                    (float)(clock.Elapsed.TotalSeconds % 1000), visible.TargetKind == "move" || visible.TargetKind == "pass");
            }
            else if (marks != null) marks.Hide();

            Corner corner = useLeft && prefs.Position == Corner.TopRight ? Corner.TopLeft : prefs.Position;
            bool hint = !failureSelection && (!prefs.Panel && settings.PanelClosedUntil > now || settings.HintUntil > now);
            string hintText = !prefs.Panel && settings.PanelClosedUntil > now
                ? UiStyle.PanelClosed(prefs.Keys[2]) : UiStyle.BattleSettings;
            if (!covering && panelReady)
            {
                if (autoBattle != null && autoBattle.ShowNextStop(now))
                {
                    hint = true;
                    hintText = battle ? UiText.StopHeld.Replace("{key}", prefs.AutoKey) : UiText.StopNext;
                }
                bool autoActive = autoBattle != null && autoBattle.Active;
                bool desiredOn = prefs.Panel || hint;
                bool existingAdviceInvalid = previousStatus == "advice" && visible == null;
                bool statusChanged = previousStatus != (visible == null ? status : "advice");
                previousStatus = visible == null ? status : "advice";
                panelAlpha = desiredOn ? Math.Min(1, panelAlpha + Time.unscaledDeltaTime * 1000 / UiStyle.FadeMs)
                    : Math.Max(0, panelAlpha - Time.unscaledDeltaTime * 1000 / UiStyle.FadeMs);
                if (!desiredOn && existingAdviceInvalid) panelAlpha = 0;
                if (!desiredOn)
                {
                    if (panelAlpha > 0) hud.Opacity = (float)panelAlpha;
                    else hud.HidePanel();
                }
                else if (panelAlpha > 0 || statusChanged)
                {
                    double pulse = .7 + .3 * Math.Sin(now * Math.PI * 2 / 1200);
                    var p = new UiPlan(prefs.Contrast, hud.Scale, fonts.Measure);
                    if (battle && combat != null)
                    {
                        bool avoid = combat.BottomCovered(corner, hud.Scale);
                        if (avoid != desiredShift) { desiredShift = avoid; shiftAt = now; }
                        if (now - shiftAt >= UiStyle.AvoidMs) lowerShift = desiredShift;
                    }
                    if (visible != null && visible.TargetKind == "area" && combat != null)
                        visible.AreaLabel = combat.AreaLabel(visible.Target);
                    var autoPanel = autoBattle != null ? new AutoBattlePanel(autoActive,
                        autoStartVisible, probe == null ? 0 : probe.Round, prefs.AutoKey, autoBattle.StopReason,
                        autoBattle.StartHint, autoBattle.ShowStopCard, failureSelection)
                        {
                            Outcome = autoBattle.Outcome, PlayerStopped = autoBattle.PlayerStopped,
                            EveryFight = autoBattle.EveryFight(prefs.AutoEveryFight),
                            EveryFightEnabled = prefs.AutoEveryFight,
                            EveryFightPaused = autoBattle.EveryFightPaused(prefs.AutoEveryFight),
                            Dwell = autoBattle.DwellProgress(autoClock.Now)
                        } : null;
                    PanelPlan.Draw(p, hud.Width, hud.Height, corner, prefs.Scale, prefs.Panel,
                        hint, hintText, status, battle, visible, prefs.Details, prefs.Keys[3], lowerShift ? 1 : 0, pulse, autoPanel,
                        trainer4K: !battle && corner == Corner.TopLeft && Screen.width >= 3840 && Screen.height >= 2160 &&
                            ScreenGate.InnTrainer);
                    if (battle && corner == Corner.TopRight && combat != null &&
                        combat.RightCovered(p.Main, default(Bounds2), arrows, hud.Scale))
                    {
                        useLeft = true;
                        p = new UiPlan(prefs.Contrast, hud.Scale, fonts.Measure);
                        PanelPlan.Draw(p, hud.Width, hud.Height, Corner.TopLeft, prefs.Scale, prefs.Panel,
                            hint, hintText, status, battle, visible, prefs.Details, prefs.Keys[3], blink: pulse, auto: autoPanel);
                        corner = Corner.TopLeft;
                    }
                    if (battle && corner == Corner.TopLeft && p.Expanded.Width > 0 &&
                        arrows.Exists(arrow => Combat.Intersects(p.Expanded, default(Bounds2), arrow, hud.Scale)))
                    {
                        p = new UiPlan(prefs.Contrast, hud.Scale, fonts.Measure);
                        PanelPlan.Draw(p, hud.Width, hud.Height, corner, prefs.Scale, prefs.Panel,
                            hint, hintText, status, battle, visible, prefs.Details, prefs.Keys[3],
                            blink: pulse, auto: autoPanel, collapse: true);
                    }
                    if (prefs.Panel && !hint && autoBattle != null && !ScreenGate.InnTrainer)
                        PanelPlan.DrawHistory(p, hud.Width, hud.Height, corner, autoBattle.History,
                            prefs.Details, battle && autoBattle.Outcome == null);
                    hud.Opacity = (float)panelAlpha;
                    hud.Paint(p);
                    if (preview && battle && !hint && !covering && prefs.Panel && panelAlpha > 0 &&
                        Application.isFocused && p.Main.Width > 0)
                        autoBattle.Presented(visible, autoClock.Now);
                }
                else hud.HidePanel();
            }
            if (settings.Open)
            {
                var p = new UiPlan(prefs.Contrast, modalHud.Scale, fonts.Measure);
                SettingsPlan.Draw(p, modalHud.Width, modalHud.Height, prefs, settings.Binding,
                    settings.BindingError, now, SettingsPlan.ConnectionLabel(connection, launcher == null ? null : launcher.Status),
                    actionFailure == null && compatibility.TextOnly == null ? UiStyle.SelfCheck(connection, failure) : CompatibilityStatus,
                    client == null ? UiStyle.NoRecordingConnection : client.Recording,
                    useLeft && prefs.Position == Corner.TopRight ? UiStyle.AvoidRight : "");
                modalHud.Paint(p);
            }
            else modalHud.HidePanel();
        }

        private void ClearAdvice()
        {
            if (reducer != null) reducer.Context(null, null);
            if (client != null && reducer != null) client.Send(reducer, 0);
            if (hud != null) hud.HidePanel();
            if (marks != null) marks.Hide();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (autoBattle != null) autoBattle.FocusChanged();
            autoPressed = null;
            autoClock.Observe(clock.ElapsedMilliseconds, CanAdvanceAutoBattle(focused));
        }

        private void OnApplicationPause(bool paused)
        {
            autoAppPaused = paused;
            autoClock.Observe(clock.ElapsedMilliseconds, CanAdvanceAutoBattle(Application.isFocused));
        }

        private void OnApplicationQuit()
        {
            quitting = true;
            StopAutoBattle("游戏正在退出");
        }

        private void OnDisable()
        {
            StopAutoBattle("模组已关闭");
            if (settings != null) settings.Dispose();
            SceneManager.activeSceneChanged -= SceneChanged;
            ClearAdvice();
            if (modalHud != null) modalHud.HidePanel();
            if (fonts != null) fonts.Dispose();
            if (client != null)
            {
                client.Dispose();
                client = null;
            }
        }
    }
}
