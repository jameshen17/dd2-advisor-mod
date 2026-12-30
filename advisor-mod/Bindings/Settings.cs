using System;
using UnityEngine;

namespace DD2Advisor
{
    internal sealed class Settings : IDisposable
    {
        internal readonly SettingsState State;
        internal string BindingError { get; private set; }
        internal int Binding { get; private set; }
        internal bool Open { get { return modal != null; } }
        internal long HintUntil, PanelClosedUntil;
        private IDisposable modal;
        private bool dragging;
        private string down;

        internal Settings(string path)
        {
            State = new SettingsState(path);
            State.Load();
            Binding = -1;
        }

        internal void Update(AdvisorInput input, bool allowPanelKeys, bool allowSettings, long now)
        {
            State.Tick(now);
            if (Open && (!allowSettings || !ModalInput.OwnerActive)) Close(now);
            if (!allowPanelKeys || input == null)
            {
                dragging = false;
                down = null;
                Cancel();
                if (State.Evidence.Confirming || State.Evidence.Busy) State.Evidence.Cancel();
                return;
            }
            var keys = Array.ConvertAll(State.Keys, value => (KeyCode)Enum.Parse(typeof(KeyCode), value));
            if (Binding >= 0)
            {
                var key = input.CaptureKey();
                if (!key.HasValue) return;
                if (key.Value == KeyCode.Escape) { Cancel(); return; }
                string name = key.Value.ToString();
                bool functionKey = name.StartsWith("F", StringComparison.Ordinal) && name.Length > 1;
                var configured = new string[5];
                Array.Copy(State.Keys, configured, 4);
                configured[4] = State.AutoKey;
                bool gameUses = input.GameUses(key.Value);
                string error = Hotkeys.RebindError(name, new string[0], configured, Binding, gameUses);
                if (!functionKey && !input.GameKeyMapKnown) error = "unsupported_key";
                if (error != null)
                {
                    int occupied = Array.IndexOf(configured, name);
                    BindingError = error == "game_key" ? UiText.GameKey
                        : error == "advisor_key" && occupied >= 0 ? Hotkeys.Display(name) + UiText.OccupiedPrefix + UiStyle.KeyNames[occupied] + UiText.OccupiedSuffix
                        : UiText.UnsupportedKey;
                    return;
                }
                if (Binding == 4) State.AutoKey = name;
                else State.Keys[Binding] = name;
                State.Save(now);
                Cancel();
                return;
            }
            if (input.Pressed(keys[3], keys, ""))
            {
                if (Open) Close(now);
                else if (allowSettings) OpenModal(keys[3]);
                else HintUntil = now + 2000;
                return;
            }
            if (Open) return;
            if (input.Pressed(keys[0], keys, "")) Command("marks", now);
            if (input.Pressed(keys[1], keys, "")) Command("details", now);
            if (input.Pressed(keys[2], keys, "")) Command("panel", now);
        }

        internal void RevealAutoPanel()
        {
            State.Panel = true;
            PanelClosedUntil = HintUntil = 0;
        }

        internal void HandlePointer(AdvisorInput input, Hud panel, Hud settings, bool canOpen, long now)
        {
            panel.Preferences = State;
            if (input == null) return;
            Vector2? pointer = input.Pointer();
            if (!pointer.HasValue) return;
            var view = Open ? settings : panel;
            if (input.PointerDown)
            {
                down = view.Hit(pointer.Value);
                if (Open && down == "slider") dragging = true;
            }
            if (Open && dragging)
            {
                Bounds2 track = SettingsPlan.Slider(view.Width, view.Height);
                float value = (pointer.Value.x / view.Scale - track.X) / track.Width;
                State.Resize(80 + Mathf.RoundToInt(80 * Mathf.Clamp01(value)), now, true);
            }
            if (!input.PointerUp) return;
            if (!dragging && down != null && view.Hit(pointer.Value) == down)
            {
                string action = down;
                down = null;
                if (action == "open")
                {
                    if (canOpen) OpenModal();
                    else HintUntil = now + 2000;
                }
                else if (action == "close") Close(now);
                else Command(action, now);
            }
            dragging = false;
            down = null;
        }

        private void OpenModal(KeyCode trigger = KeyCode.None)
        {
            if (modal == null && ModalInput.Available && !AdvisorInput.OtherControlsHeld(trigger))
                modal = ModalInput.Capture();
        }

        private void Close(long now)
        {
            if (modal == null) return;
            try { modal.Dispose(); }
            finally
            {
                modal = null;
                State.Evidence.Cancel();
                Cancel();
                dragging = false;
                down = null;
                State.Flush(now);
            }
        }

        private void Cancel() { Binding = -1; BindingError = null; }

        private void Command(string action, long now)
        {
            if (action.StartsWith("key", StringComparison.Ordinal))
            {
                int slot = action[3] - '0';
                if (Binding == slot) Cancel();
                else { Binding = slot; BindingError = null; }
                return;
            }
            if (Binding >= 0) return;
            if (action.StartsWith("evidence-", StringComparison.Ordinal))
            {
                State.Evidence.Command(action.Substring(9));
                return;
            }
            switch (action)
            {
                case "guide-seen": State.GuideSeen = true; break;
                case "record-off": case "record-summary": case "record-detailed":
                    State.RecordingMode = action.Substring(7);
                    State.Evidence.Cancel();
                    break;
                case "marks": State.Marks = !State.Marks; break;
                case "details": State.Details = !State.Details; break;
                case "panel":
                    State.Panel = !State.Panel;
                    PanelClosedUntil = State.Panel ? 0 : now + UiStyle.ClosedMs;
                    break;
                case "auto-items": State.AutoItems = !State.AutoItems; break;
                case "start-with-game": State.StartWithGame = !State.StartWithGame; break;
                case "auto-every-fight": State.AutoEveryFight = !State.AutoEveryFight; break;
                case "dwell0": State.AutoDwell = 0; break;
                case "dwell2": State.AutoDwell = 2; break;
                case "dwell4": State.AutoDwell = 4; break;
                case "contrast": State.Contrast = !State.Contrast; break;
                case "smaller": State.Resize(State.Scale - 5, now, false); return;
                case "larger": State.Resize(State.Scale + 5, now, false); return;
                case "reset": State.Reset(now); return;
                default:
                    if (!action.StartsWith("corner", StringComparison.Ordinal)) return;
                    State.Position = (Corner)(action[6] - '0');
                    break;
            }
            State.Save(now);
        }

        public void Dispose() { Close(0); }
    }
}
