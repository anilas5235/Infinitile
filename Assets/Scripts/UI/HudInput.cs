using System;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace UI{
    /// <summary>
    ///     The "Hud" map of the project-wide input actions (InputSystem_Actions): panels, inventory (with its gamepad
    ///     actions), menu, hotbar and the culling debug keys. Unlike the "Player" map it stays on while the menu or
    ///     the inventory is open, so the key that closes it still works. The player's own keys are on it, see
    ///     <see cref="KeyBindings" />.
    /// </summary>
    public static class HudInput{
        /// <summary>The console or the inventory is open: letters are text there.</summary>
        public static bool Typing{ get; set; }

        /// <summary>The "Hud" action map, enabled; null when the project has no project-wide actions with that map.</summary>
        public static InputActionMap Map(){
            KeyBindings.Ensure();
            InputActionMap map = InputSystem.actions ? InputSystem.actions.FindActionMap("Hud") : null;
            if (map is{ enabled: false }) map.Enable();
            return map;
        }

        /// <summary>
        ///     The action's key went down. While the player types, a key that types something does not count, so a debug key
        ///     on a letter does not switch while the letter is written.
        /// </summary>
        public static bool PressedOutsideText(InputAction action){
            if (action == null || !action.WasPressedThisFrame()) return false;
            if (!Typing) return true;
            if (action.activeControl is KeyControl key) return KeyNames.Character(KeyNames.Key(key.name)) == '\0';
            foreach (InputBinding binding in action.bindings)
                if (KeyNames.Character(binding.effectivePath) != '\0') return false;
            return true;
        }

        /// <summary>The first key of an action as the player reads it ("F3", "Esc"), "" without one.</summary>
        public static string KeyOf(InputAction action){
            if (action == null) return "";
            foreach (InputBinding binding in action.bindings){
                string path = binding.effectivePath;
                if (string.IsNullOrEmpty(path) || path.StartsWith("<Gamepad>", StringComparison.Ordinal)) continue;
                string name = KeyNames.Of(path);
                return path is KeyNames.LeftButton or KeyNames.RightButton or KeyNames.MiddleButton ? name + " button" : name;
            }

            return "";
        }
    }
}
