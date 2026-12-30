using Assets.Code.Game;
using Assets.Code.UI.Screens;
using UnityEngine;

namespace DD2Advisor
{
    internal static class ScreenGate
    {
        private static GameObject innScreen;
        private static MonoBehaviour trainer;
        internal static bool Loading
        {
            get
            {
                if (GameModeMgr.IsLoadingGameMode || GameModeMgr.CurrentMode == GameModeType.CINEMATIC ||
                    GameModeMgr.CurrentMode == GameModeType.REALTIME_CINEMATIC ||
                    GameModeMgr.CurrentMode == GameModeType.LOADING) return true;
                if (GameModeMgr.CurrentMode != GameModeType.MAIN_MENU) return false;
                var stack = ScreenStackBhv.Instance;
                var top = stack == null ? null : stack.GetTopMostScreenInstance();
                var menu = top == null || top.m_screenObj == null ? null :
                    top.m_screenObj.GetComponent<MainMenuUiScreenBhv>();
                return menu != null && (menu.IsLoadingGameOrCinematic || menu.IsCinematicPanelActive());
            }
        }

        internal static bool InCombatMode { get { return GameModeMgr.CurrentMode == GameModeType.COMBAT; } }

        internal static bool InnTrainer
        {
            get
            {
                if (GameModeMgr.CurrentMode != GameModeType.INN) return false;
                var stack = ScreenStackBhv.Instance;
                var top = stack == null ? null : stack.GetTopMostScreenInstance();
                var root = top == null ? null : top.m_screenObj;
                if (root != innScreen)
                {
                    innScreen = root;
                    trainer = null;
                    if (root != null)
                        foreach (var component in root.GetComponentsInChildren<MonoBehaviour>(true))
                            if (component != null && component.GetType().Name == "InnUpgradeSkillsBhv")
                            {
                                trainer = component;
                                break;
                            }
                }
                return trainer != null && trainer.isActiveAndEnabled;
            }
        }

        internal static bool MainMenu
        {
            get { return GameModeMgr.CurrentMode == GameModeType.MAIN_MENU && !GameModeMgr.IsLoadingGameMode; }
        }

        internal static bool CanShow(bool focused, bool loading, bool combat, bool covering)
        {
            return focused && !loading && combat && !covering;
        }

        internal static bool BattleVisible(bool requireFocus = true)
        {
            var stack = ScreenStackBhv.Instance;
            var top = stack == null ? null : stack.GetTopMostScreenInstance();
            return CanShow(!requireFocus || Application.isFocused, GameModeMgr.IsLoadingGameMode,
                GameModeMgr.CurrentMode == GameModeType.COMBAT, top != null && top.m_screenObj != null);
        }

        internal static bool Covering
        {
            get
            {
                var stack = ScreenStackBhv.Instance;
                return stack != null && (stack.GetLayerScreenCount(ScreenStackBhv.Layer.Modal) != 0 ||
                    stack.GetLayerScreenCount(ScreenStackBhv.Layer.PauseModal) != 0 ||
                    stack.GetLayerScreenCount(ScreenStackBhv.Layer.Loading) != 0 ||
                    stack.GetLayerScreenCount(ScreenStackBhv.Layer.Pause) != 0);
            }
        }

        internal static bool SettingsVisible()
        {
            if (!Application.isFocused || Loading) return false;
            var stack = ScreenStackBhv.Instance;
            if (stack == null) return MainMenu;
            if (stack.GetLayerScreenCount(ScreenStackBhv.Layer.Modal) != 0 ||
                stack.GetLayerScreenCount(ScreenStackBhv.Layer.PauseModal) != 0 ||
                stack.GetLayerScreenCount(ScreenStackBhv.Layer.Loading) != 0) return false;
            // UI hit tests alone cannot prove that all battle input is blocked.
            // During combat, require the pause layer before opening settings.
            return !InCombatMode || stack.GetLayerScreenCount(ScreenStackBhv.Layer.Pause) != 0;
        }
    }
}
