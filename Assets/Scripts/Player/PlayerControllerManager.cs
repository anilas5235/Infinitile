using Engine.Scripts.Controls;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Player{
    /// <summary>
    ///     Manages switching between walking, flying and spectator controllers based on input
    ///     and current grounded state. The cycle-mode action (G) steps through walking, flying and spectator;
    ///     spectator flies through blocks without a solid <see cref="PlayerBody" />. Tapping jump twice starts flying
    ///     and ends it again (DEC-1248). The mode survives the player being disabled, e.g. while
    ///     <see cref="PlayerManager.HoldUntilGrounded" /> waits for the ground.
    /// </summary>
    [RequireComponent(typeof(PlayerBody))]
    public class PlayerControllerManager : MonoBehaviour{
        public enum MovementMode{
            None,
            Walking,
            Flying,
            Spectator
        }

        /// <summary>
        ///     Fly controller used when the player is in flying mode.
        /// </summary>
        [SerializeField] private FlyController flyController;

        /// <summary>
        ///     Look controller responsible for camera rotation.
        /// </summary>
        [SerializeField] private LookController lookController;

        /// <summary>
        ///     Walking controller used when the player is in walking mode.
        /// </summary>
        [SerializeField] private WalkingController walkingController;

        private PlayerBody _body;
        private bool _crouchPressed;
        private DoubleTap _jumps;
        private MovementMode _resumeMode = MovementMode.Walking;

        public MovementMode Mode{ get; private set; } = MovementMode.Walking;

        /// <summary>
        ///     The mode the player moves in: <see cref="Mode" /> while the manager is on, and while it is off (the player
        ///     is held) the mode it takes once it is on again.
        /// </summary>
        public MovementMode RequestedMode => isActiveAndEnabled ? Mode : _resumeMode;

        private void Update(){
            if (Mode == MovementMode.Flying && _crouchPressed && _body.Grounded)
                SwitchMovementMode(MovementMode.Walking);
        }

        private InputAction _crouchAction, _jumpAction;

        private void Awake(){
            // Hooked for the whole life, not only while enabled: the messages reach a disabled manager as well
            _crouchAction = ButtonCancel.Hook(this, "Player/Crouch", OnCrouchCanceled);
            PlayerInput input = GetComponent<PlayerInput>();
            _jumpAction = input && input.actions ? input.actions.FindAction("Player/Jump") : null;
            if (_jumpAction != null) _jumpAction.performed += OnJumpKey;
        }

        private void OnDestroy(){
            ButtonCancel.Unhook(_crouchAction, OnCrouchCanceled);
            if (_jumpAction != null) _jumpAction.performed -= OnJumpKey;
        }

        private void OnEnable(){
            _body = GetComponent<PlayerBody>();
            SwitchMovementMode(_resumeMode, true);
        }

        private void OnCrouchCanceled(InputAction.CallbackContext context){
            _crouchPressed = false;
        }

        private void OnDisable(){
            if (Mode != MovementMode.None) _resumeMode = Mode;
            SwitchMovementMode(MovementMode.None, true);
        }

        private static MovementMode Next(MovementMode mode){
            return mode switch{
                MovementMode.Walking => MovementMode.Flying,
                MovementMode.Flying => MovementMode.Spectator,
                _ => MovementMode.Walking
            };
        }

        // The action itself, not its message, because the message does not say when: performed on press and on release.
        // Its double tap below allows long pauses, so tapping to rise a little would end flying
        private void OnJumpKey(InputAction.CallbackContext context){
            if (context.ReadValueAsButton()) _jumps.Press(context.time);
            else if (Mode == MovementMode.Flying && _jumps.EndsWith(context.time)) SwitchByJump(MovementMode.Walking);
        }

        private void SwitchByJump(MovementMode mode){
            _jumps.Use();
            SwitchMovementMode(mode);
        }

        /// <summary>
        ///     Input System callback for the "double jump" action, which starts flying when currently walking. The taps that
        ///     ended flying do not start it again.
        /// </summary>
        /// <param name="value">Button state for the double jump action.</param>
        public void OnDoubleJump(InputValue value){
            if (Mode == MovementMode.Walking && !value.isPressed && _jumps.IsNew) SwitchByJump(MovementMode.Flying);
        }

        /// <summary>
        ///     Input System callback for the "cycle mode" action: walking, flying, spectator, walking again. Ignored
        ///     while the look controller is off, i.e. while the HUD frees the cursor.
        /// </summary>
        /// <param name="value">Button state of the action.</param>
        public void OnCycleMode(InputValue value){
            if (value.isPressed && lookController && lookController.enabled) SwitchMovementMode(Next(Mode));
        }

        /// <summary>
        ///     Input System callback for crouch, used to return to walking mode when grounded in fly mode.
        /// </summary>
        /// <param name="value">Button state for crouch.</param>
        public void OnCrouch(InputValue value){
            _crouchPressed = value.isPressed;
        }

        /// <summary>
        ///     Switches to <paramref name="newMode" />. While the manager is off (the player is held until the ground is
        ///     ready) the mode is kept and taken on when the manager is on again; the controllers stay off until then.
        /// </summary>
        public void SwitchMovementMode(MovementMode newMode, bool force = false){
            if (!isActiveAndEnabled && newMode != MovementMode.None){
                _resumeMode = newMode;
                return;
            }

            if (Mode == newMode && !force) return;
            Mode = newMode;

            _body.Solid = Mode is MovementMode.Walking or MovementMode.Flying;
            if (lookController) lookController.enabled = Mode != MovementMode.None;
            if (flyController){
                flyController.PassThrough = Mode == MovementMode.Spectator;
                flyController.enabled = Mode is MovementMode.Flying or MovementMode.Spectator;
            }

            if (walkingController) walkingController.enabled = Mode == MovementMode.Walking;
        }
    }
}
