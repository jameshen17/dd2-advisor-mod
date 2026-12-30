using System;
using System.Collections.Generic;
using Assets.Code.Inputs;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace DD2Advisor
{
    internal static class ModalInput
    {
        private const string PatchId = "local.dd2.advisor.settings-input";
        private static CaptureLease current;
        internal static bool Available
        {
            get
            {
                var events = EventSystem.current;
                if (events == null || current != null) return false;
                return Supported(events.currentInputModule);
            }
        }

        private static bool Supported(BaseInputModule module)
        {
            return module is InputSystemUIInputModule || module is StandaloneInputModule;
        }

        internal static bool OwnerActive
        {
            get
            {
                var events = EventSystem.current;
                return current != null && events != null && events.isActiveAndEnabled &&
                    events == current.Owner && Supported(events.currentInputModule);
            }
        }

        internal static void Tick()
        {
            var lease = current;
            if (lease != null && lease.Close.Expired(Time.realtimeSinceStartup)) lease.Release();
        }

        internal static IDisposable Capture()
        {
            if (!Available) throw new InvalidOperationException("No supported active EventSystem input module");
            var lease = new CaptureLease();
            current = lease;
            try { lease.Install(EventSystem.current); return lease; }
            catch { lease.Release(); throw; }
        }

        private static bool AllowGameInput() { return current == null; }

        private static bool Pointer(ref InputPointerValues __result)
        {
            if (AllowGameInput()) return true;
            __result = default(InputPointerValues);
            return false;
        }

        private static bool Axis(ref float __result)
        {
            if (AllowGameInput()) return true;
            __result = 0f;
            return false;
        }

        private static bool VectorAxis(ref Vector2 __result)
        {
            if (AllowGameInput()) return true;
            __result = Vector2.zero;
            return false;
        }

        private static bool BeforeUpdate(EventSystem __instance)
        {
            var lease = current;
            if (lease == null) return true;
            if (__instance != EventSystem.current) return false;
            var module = __instance.currentInputModule;
            bool drained = module != null && lease.DrainedSystem == __instance && lease.DrainedModule == module;
            var action = lease.Close.Update(Time.frameCount, Time.realtimeSinceStartup, module != null,
                Supported(module), drained, drained && AdvisorInput.OtherControlsHeld());
            if (action == ModalUpdate.Release)
            {
                lease.Release();
                return true;
            }
            if (action == ModalUpdate.Block) return false;
            if (module == null) { lease.DrainedSystem = null; lease.DrainedModule = null; }
            lease.Bind(__instance);
            lease.ModuleProcessed = false;
            return true;
        }

        private static void AfterProcess(BaseInputModule __instance)
        {
            var events = EventSystem.current;
            if (current != null && events != null && events.currentInputModule == __instance)
                current.ModuleProcessed = true;
        }

        private static void AfterUpdate(EventSystem __instance)
        {
            if (current == null || __instance != EventSystem.current || !current.ModuleProcessed) return;
            bool held = AdvisorInput.OtherControlsHeld();
            current.Close.Processed(Time.frameCount, held);
            current.DrainedModule = held ? null : __instance.currentInputModule;
            current.DrainedSystem = held ? null : __instance;
            current.ModuleProcessed = false;
        }

        private static void FenceRaycasts(List<RaycastResult> __1)
        {
            var lease = current;
            if (lease == null || !lease.Close.Closing) return;
            // Keep pending button and scroll input inside the modal,
            // even if another canvas moves above it.
            __1.RemoveAll(result => result.gameObject != lease.Target);
        }

        private sealed class CaptureLease : IDisposable
        {
            internal readonly ModalClose Close = new ModalClose();
            internal bool ModuleProcessed;
            internal BaseInputModule DrainedModule;
            internal EventSystem DrainedSystem;
            internal EventSystem Owner { get; private set; }
            private readonly Harmony harmony = new Harmony(PatchId);
            private readonly Dictionary<EventSystem, Focus> focus = new Dictionary<EventSystem, Focus>();
            private GameObject shield;
            private Image fill;
            internal GameObject Target { get { return fill == null ? null : fill.gameObject; } }

            private struct Focus
            {
                internal GameObject Selected;
                internal bool Navigation;
            }

            internal void Install(EventSystem system)
            {
                Owner = system;
                shield = new GameObject("Advisor input shield", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
                UnityEngine.Object.DontDestroyOnLoad(shield);
                var canvas = shield.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = UiStyle.SettingsLayer - 1;
                fill = Hud.CreateGraphic<Image>("Consume pending pointer input", shield.transform);
                fill.raycastTarget = true;
                fill.color = Color.clear;
                fill.rectTransform.anchorMin = Vector2.zero;
                fill.rectTransform.anchorMax = Vector2.one;
                fill.rectTransform.offsetMin = fill.rectTransform.offsetMax = Vector2.zero;

                Patch(typeof(InputSource_Unity), "OnInput", "AllowGameInput");
                Patch(typeof(InputSource_Unity), "GetAxis", "Axis");
                Patch(typeof(InputSource_Unity), "Get2DAxis", "VectorAxis");
                Patch(typeof(InputSystemBhv), "GetPointerValues_Internal", "Pointer");
                Patch(typeof(InputSystemBhv), "GetAxis", "Axis");
                Patch(typeof(InputSystemBhv), "Get2DAxis", "VectorAxis");
                Patch(typeof(ReplayInputModule), "Process", "AllowGameInput");
                Patch(typeof(EventSystem), "Update", "BeforeUpdate", "AfterUpdate");
                Patch(typeof(EventSystem), "RaycastAll", null, "FenceRaycasts");
                Patch(typeof(InputSystemUIInputModule), "Process", null, "AfterProcess");
                Patch(typeof(StandaloneInputModule), "Process", null, "AfterProcess");
                Bind(system);
            }

            internal void Bind(EventSystem system)
            {
                if (!focus.ContainsKey(system))
                    focus.Add(system, new Focus { Selected = system.currentSelectedGameObject, Navigation = system.sendNavigationEvents });
                system.sendNavigationEvents = false;
                if (system.currentSelectedGameObject != null) system.SetSelectedGameObject(null);
            }

            private void Patch(Type target, string method, string prefix = null, string postfix = null)
            {
                var original = AccessTools.DeclaredMethod(target, method);
                if (original == null) throw new MissingMethodException(target.FullName, method);
                harmony.Patch(original, prefix: prefix == null ? null : new HarmonyMethod(typeof(ModalInput), prefix),
                    postfix: postfix == null ? null : new HarmonyMethod(typeof(ModalInput), postfix));
            }

            public void Dispose()
            {
                Close.Request(Time.frameCount, Time.realtimeSinceStartup);
                if (fill != null) fill.color = new Color(0, 0, 0, .35f);
            }

            internal void Release()
            {
                if (current != this) return;
                current = null;
                try
                {
                    foreach (var row in focus)
                    {
                        var system = row.Key;
                        if (system == null) continue;
                        system.sendNavigationEvents = row.Value.Navigation;
                        var selected = row.Value.Selected;
                        if (system == EventSystem.current && (selected == null || selected.activeInHierarchy))
                            system.SetSelectedGameObject(selected);
                    }
                }
                finally
                {
                    if (shield != null)
                    {
                        shield.SetActive(false);
                        UnityEngine.Object.Destroy(shield);
                    }
                    harmony.UnpatchSelf();
                }
            }
        }
    }
}
