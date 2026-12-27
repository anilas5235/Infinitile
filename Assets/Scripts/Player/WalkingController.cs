using Engine.Scripts.Controls;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Player{
    /// <summary>
    ///     Character controller that handles grounded walking, sprinting, sneaking and jumping with the player's
    ///     <see cref="PlayerBody" />.
    /// </summary>
    [RequireComponent(typeof(PlayerBody))]
    public class WalkingController : MonoBehaviour{
        /// <summary>
        ///     Base walking speed in units per second.
        /// </summary>
        [Range(1f, 100f)] public float moveSpeed = 20f;

        /// <summary>
        ///     Speed in units per second while sneaking.
        /// </summary>
        [Range(0.1f, 100f)] public float sneakSpeed = 2f;

        /// <summary>
        ///     Jump height in world units.
        /// </summary>
        [Range(1f, 20f)] public float jumpHeight = 1.25f;

        /// <summary>
        ///     Gravity value applied to the character (negative for downward acceleration).
        /// </summary>
        public float gravity = -9.81f;

        [SerializeField] private Camera targetCamera;

        /// <summary>
        ///     Indicates whether the character is currently grounded.
        /// </summary>
        public bool isGrounded;

        private PlayerBody _body;

        private bool _jumpInput;
        private Vector2 _moveInput;
        private bool _sneakInput;
        private bool _sprintInput;

        private void Update(){
            // Without room to stand up the body stays low and slow, but only the key holds it back at an edge
            bool sneaks = _body.Sneak(_sneakInput);
            float speedModifier = _sprintInput ? 1.5f : 1.0f;

            // Create movement vector relative to camera orientation
            Vector3 forward = transform.forward;
            Vector3 right = transform.right;

            // Normalize to prevent faster diagonal movement
            if (forward.magnitude > 0.01f) forward.Normalize();
            if (right.magnitude > 0.01f) right.Normalize();
            // Create movement direction
            Vector3 moveDirection = forward * _moveInput.y + right * _moveInput.x;

            Vector3 speed = moveDirection.normalized * (sneaks ? sneakSpeed : moveSpeed * speedModifier);
            _body.Walk(new Vector2(speed.x, speed.z), _jumpInput, jumpHeight, gravity, Time.deltaTime, _sneakInput);
            isGrounded = _body.Grounded;
        }

        private InputAction _sprintAction, _jumpAction, _crouchAction;

        private void Awake(){
            // Hooked for the whole life, not only while enabled: the messages reach a disabled controller as well
            _sprintAction = ButtonCancel.Hook(this, "Player/Sprint", OnSprintCanceled);
            _jumpAction = ButtonCancel.Hook(this, "Player/Jump", OnJumpCanceled);
            _crouchAction = ButtonCancel.Hook(this, "Player/Crouch", OnCrouchCanceled);
            ControlSettings.SwitchesChanged += ReleaseSwitches;
        }

        private void OnDestroy(){
            ControlSettings.SwitchesChanged -= ReleaseSwitches;
            ButtonCancel.Unhook(_sprintAction, OnSprintCanceled);
            ButtonCancel.Unhook(_jumpAction, OnJumpCanceled);
            ButtonCancel.Unhook(_crouchAction, OnCrouchCanceled);
        }

        private void OnEnable(){
            _body = GetComponent<PlayerBody>();
        }

        // Someone who takes off sneaking does not land sneaking
        private void OnDisable(){
            if (ControlSettings.SwitchSneak) _sneakInput = false;
        }

        private void ReleaseSwitches(){
            _sprintInput = _sneakInput = false;
        }

        private void OnSprintCanceled(InputAction.CallbackContext context){
            _sprintInput = HoldOrSwitch.After(_sprintInput, false, ControlSettings.SwitchSprint);
        }

        private void OnJumpCanceled(InputAction.CallbackContext context){
            _jumpInput = false;
        }

        private void OnCrouchCanceled(InputAction.CallbackContext context){
            _sneakInput = HoldOrSwitch.After(_sneakInput, false, ControlSettings.SwitchSneak);
        }

        /// <summary>
        ///     Input System callback for movement input (WASD / left stick).
        /// </summary>
        /// <param name="value">2D movement vector.</param>
        public void OnMove(InputValue value){
            _moveInput = value.Get<Vector2>();
        }

        /// <summary>
        ///     Input System callback for sprint, held or switched (<see cref="ControlSettings.SwitchSprint" />).
        /// </summary>
        /// <param name="value">Button state indicating whether sprint is active.</param>
        public void OnSprint(InputValue value){
            _sprintInput = HoldOrSwitch.After(_sprintInput, value.isPressed, ControlSettings.SwitchSprint);
        }

        /// <summary>
        ///     Input System callback for jump.
        /// </summary>
        /// <param name="value">Button state indicating whether jump is pressed.</param>
        public void OnJump(InputValue value){
            _jumpInput = value.isPressed;
        }

        /// <summary>
        ///     Input System callback for crouch: the player sneaks while it is held, or it switches sneaking
        ///     (<see cref="ControlSettings.SwitchSneak" />). In flight the same button goes down and switches nothing.
        /// </summary>
        /// <param name="value">Button state indicating whether sneak is active.</param>
        public void OnCrouch(InputValue value){
            if (ControlSettings.SwitchSneak && !isActiveAndEnabled) return;
            _sneakInput = HoldOrSwitch.After(_sneakInput, value.isPressed, ControlSettings.SwitchSneak);
        }
    }
}
