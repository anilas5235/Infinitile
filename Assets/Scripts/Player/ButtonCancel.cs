using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Player{
    /// <summary>
    ///     PlayerInput (Send Messages) sends a Button action's press and release as messages, but not its cancel. A
    ///     device reset when the window loses focus, or the player's actions turned off, cancels a held button without
    ///     a release. A component that keeps a button held in a flag hooks the cancel here to let go of it.
    /// </summary>
    internal static class ButtonCancel{
        /// <summary>
        ///     Calls <paramref name="onCanceled" /> whenever the action at <paramref name="path" /> ("Map/Action") of
        ///     the PlayerInput on <paramref name="owner" />'s object is cancelled.
        /// </summary>
        /// <returns>The hooked action, or null when there is none; pass it to <see cref="Unhook" />.</returns>
        public static InputAction Hook(Component owner, string path, Action<InputAction.CallbackContext> onCanceled){
            PlayerInput input = owner.GetComponent<PlayerInput>();
            InputActionAsset actions = input ? input.actions : null;
            InputAction action = actions ? actions.FindAction(path) : null;
            if (action != null) action.canceled += onCanceled;
            return action;
        }

        /// <summary>Removes a hook made by <see cref="Hook" />; a null action is ignored.</summary>
        public static void Unhook(InputAction action, Action<InputAction.CallbackContext> onCanceled){
            if (action != null) action.canceled -= onCanceled;
        }
    }
}
