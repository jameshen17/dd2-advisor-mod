using UnityEngine;
using Assets.Code.Inputs;
using System.Reflection;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace DD2Advisor
{
    internal sealed class AdvisorInput
    {
        internal static bool OtherControlsHeld(KeyCode freshKey = KeyCode.None, bool checkPressEdges = false)
        {
            var keyboard = Keyboard.current;
            Key allowed;
            if (!ResolveKey(freshKey, out allowed)) allowed = Key.None;
            if (keyboard != null)
                foreach (var control in keyboard.allKeys)
                    if ((control.isPressed || (checkPressEdges && control.wasPressedThisFrame)) && !(control.keyCode == allowed && control.wasPressedThisFrame)) return true;
            var mouse = Mouse.current;
            if (mouse != null && (mouse.leftButton.isPressed || mouse.rightButton.isPressed || mouse.middleButton.isPressed ||
                mouse.backButton.isPressed || mouse.forwardButton.isPressed ||
                (checkPressEdges && (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame ||
                mouse.middleButton.wasPressedThisFrame || mouse.backButton.wasPressedThisFrame || mouse.forwardButton.wasPressedThisFrame)))) return true;
            foreach (var gamepad in Gamepad.all)
                foreach (var control in gamepad.allControls)
                    {
                    var button = control as UnityEngine.InputSystem.Controls.ButtonControl;
                    if (button != null && (button.isPressed || (checkPressEdges && button.wasPressedThisFrame)))
                        return true;
                }
            return false;
        }

        internal bool ModifiersHeld
        {
            get
            {
                var keyboard = Keyboard.current;
                return keyboard != null && (keyboard.altKey.isPressed || keyboard.shiftKey.isPressed ||
                    keyboard.ctrlKey.isPressed || keyboard.leftMetaKey.isPressed || keyboard.rightMetaKey.isPressed);
            }
        }

        private static bool Modifier(Key key)
        {
            return key == Key.LeftAlt || key == Key.RightAlt || key == Key.LeftCtrl || key == Key.RightCtrl ||
                key == Key.LeftShift || key == Key.RightShift || key == Key.LeftMeta || key == Key.RightMeta;
        }

        internal bool AutoKeyHeld(KeyCode code)
        {
            Key key;
            var keyboard = Keyboard.current;
            return keyboard != null && ResolveKey(code, out key) && keyboard[key].isPressed;
        }

        internal bool AutoKeyEdge(KeyCode code)
        {
            Key key;
            var keyboard = Keyboard.current;
            return keyboard != null && ResolveKey(code, out key) && keyboard[key].wasPressedThisFrame;
        }

        internal bool BattleControlsHeld(KeyCode trigger, string[] advisorKeys, bool mouseInside, bool panelControl)
        {
            Key triggerKey;
            ResolveKey(trigger, out triggerKey);
            var keyboard = Keyboard.current;
            if (keyboard != null)
                foreach (var key in keyboard.allKeys)
                {
                    if (key.keyCode == triggerKey || Modifier(key.keyCode) || !key.isPressed && !key.wasPressedThisFrame)
                        continue;
                    bool advisorKey = false;
                    foreach (var configured in advisorKeys)
                    {
                        Key bound;
                        if (ResolveKey((KeyCode)System.Enum.Parse(typeof(KeyCode), configured), out bound) && bound == key.keyCode)
                        {
                            advisorKey = true;
                            break;
                        }
                    }
                    if (!advisorKey) return true;
                }
            var mouse = Mouse.current;
            if (mouseInside && mouse != null &&
                ((!panelControl && Held(mouse.leftButton)) || Held(mouse.rightButton) ||
                 Held(mouse.middleButton) || Held(mouse.backButton) || Held(mouse.forwardButton))) return true;
            foreach (var gamepad in Gamepad.all)
                foreach (var control in gamepad.allControls)
                {
                    var button = control as UnityEngine.InputSystem.Controls.ButtonControl;
                    if (button != null && Held(button)) return true;
                }
            return false;
        }

        private static bool Held(UnityEngine.InputSystem.Controls.ButtonControl button)
        {
            return button.isPressed || button.wasPressedThisFrame;
        }

        internal bool SwitchingWindow
        {
            get
            {
                var keyboard = Keyboard.current;
                return keyboard != null && (keyboard.altKey.isPressed ||
                    keyboard.leftMetaKey.isPressed || keyboard.rightMetaKey.isPressed);
            }
        }

        internal bool HasKeyboard { get { return Keyboard.current != null; } }
        private static readonly FieldInfo GamePlayer = typeof(InputSystemBhv).GetField("m_unityInput",
            BindingFlags.Instance | BindingFlags.NonPublic);

        private InputActionAsset GameActions()
        {
            if (GamePlayer == null) return null;
            var source = Object.FindObjectOfType<InputSystemBhv>();
            var player = source == null ? null : GamePlayer.GetValue(source) as PlayerInput;
            return player == null ? null : player.actions;
        }

        internal bool GameKeyMapKnown { get { return GameActions() != null; } }
        internal bool HasPointer { get { return Mouse.current != null; } }

        internal bool PointerDown { get { return Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame; } }
        internal bool PointerUp { get { return Mouse.current != null && Mouse.current.leftButton.wasReleasedThisFrame; } }

        internal Vector2? Pointer()
        {
            var mouse = Mouse.current;
            return mouse == null ? (Vector2?)null : mouse.position.ReadValue();
        }

        private static bool ResolveKey(KeyCode code, out Key key)
        {
            string name = code.ToString();
            if (name.StartsWith("Alpha", System.StringComparison.Ordinal)) name = "Digit" + name.Substring(5);
            return System.Enum.TryParse(name, out key) && key != Key.None;
        }

        internal KeyCode? CaptureKey()
        {
            var keyboard = Keyboard.current;
            if (!Application.isFocused || keyboard == null) return null;
            foreach (var control in keyboard.allKeys)
            {
                if (!control.wasPressedThisFrame) continue;
                if (control.keyCode != Key.Escape && (keyboard.shiftKey.isPressed || keyboard.ctrlKey.isPressed ||
                    keyboard.altKey.isPressed || keyboard.leftMetaKey.isPressed || keyboard.rightMetaKey.isPressed))
                    return KeyCode.None;
                string name = control.keyCode.ToString();
                if (name.StartsWith("Digit", System.StringComparison.Ordinal)) name = "Alpha" + name.Substring(5);
                KeyCode code;
                if (System.Enum.TryParse(name, out code)) return code;
            }
            return null;
        }

        internal bool GameUses(KeyCode key)
        {
            if (Hotkeys.GameReserved(key.ToString())) return true;
            var keyboard = Keyboard.current;
            Key inputKey;
            if (keyboard == null || !ResolveKey(key, out inputKey)) return false;
            var control = keyboard[inputKey];
            var game = GameActions();
            if (game != null)
                foreach (var map in game.actionMaps)
                    foreach (var binding in map.bindings)
                        if (!binding.isComposite && !System.String.IsNullOrEmpty(binding.effectivePath) &&
                            InputControlPath.Matches(binding.effectivePath, control)) return true;
            foreach (var action in InputSystem.ListEnabledActions())
                foreach (var bound in action.controls)
                    if (bound == control || (bound == keyboard && action.activeControl == control)) return true;
            return false;
        }

        internal bool Good(KeyCode key, KeyCode[] configured, string occupied)
        {
            var names = System.Array.ConvertAll(configured, value => value.ToString());
            return Hotkeys.Allowed(key.ToString(), occupied.Split(','), names);
        }

        internal bool AutoPressed(KeyCode key)
        {
            return PressedKey(key);
        }

        internal bool Pressed(KeyCode key, KeyCode[] keys, string occupied)
        {
            return Good(key, keys, occupied) && PressedKey(key);
        }

        private bool PressedKey(KeyCode key)
        {
            var keyboard = Keyboard.current;
            Key inputKey;
            if (!Application.isFocused || keyboard == null ||
                !ResolveKey(key, out inputKey) || !keyboard[inputKey].wasPressedThisFrame ||
                keyboard.shiftKey.isPressed || keyboard.ctrlKey.isPressed || keyboard.altKey.isPressed ||
                keyboard.leftMetaKey.isPressed || keyboard.rightMetaKey.isPressed || GameUses(key))
                return false;
            var events = EventSystem.current;
            var focused = events == null ? null : events.currentSelectedGameObject;
            for (var node = focused == null ? null : focused.transform; node != null; node = node.parent)
                if (node.GetComponent<InputField>() != null || node.GetComponent("TMP_InputField") != null)
                    return false;
            return true;
        }
    }
}
