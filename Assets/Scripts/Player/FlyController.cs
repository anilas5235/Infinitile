using Engine.Scripts.Controls;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Player{
    /// <summary>
    ///     Simple free-fly character controller driven by the Unity Input System,
    ///     moving relative to a target camera orientation.
    /// </summary>
    [RequireComponent(typeof(PlayerBody))]
    public class FlyController : MonoBehaviour{
        /// <summary>
        ///     Base movement speed in units per second.
        /// </summary>
        [Range(1f, 100f)] public float moveSpeed = 20f;

        /// <summary>
        ///     Base movement speed in spectator mode, where the player flies through blocks.
        /// </summary>
        [Range(1f, 200f)] public float spectatorSpeed = 40f;

        [SerializeField] private Camera targetCamera;
        private PlayerBody _body;
        private bool _crouchInput;

        private bool _jumpInput;
        private Vector2 _moveInput;
        private float _pitch; // vertical rotation
        private bool _sprintInput;
        private float _verticalInput; // for up/down movement

        /// <summary>
        ///     Moves the transform directly instead of the <see cref="PlayerBody" />, so the player passes through blocks
        ///     (spectator mode).
        /// </summary>
        public bool PassThrough{ get; set; }

        private void Update(){
            _verticalInput = 0f;
            if (_jumpInput) _verticalInput += 1f;
            if (_crouchInput) _verticalInput -= 1f;
            float speedModifier = 1f;
            if (_sprintInput) speedModifier = 2f; // Shift

            // Create movement vector relative to camera orientation
            Vector3 forward = targetCamera.transform.forward;
            Vector3 right = targetCamera.transform.right;

            // Normalize to prevent faster diagonal movement
            if (forward.magnitude > 0.01f) forward.Normalize();
            if (right.magnitude > 0.01f) right.Normalize();
            // Create movement direction
            Vector3 moveDirection = forward * _moveInput.y + right * _moveInput.x;

            // Add vertical movement
            moveDirection.y = _verticalInput;

            float speed = (PassThrough ? spectatorSpeed : moveSpeed) * speedModifier;
            Vector3 delta = moveDirection.normalized * (speed * Time.deltaTime);
            if (PassThrough){
                _body.StandUp();
                transform.position += delta;
            }
            else{
                _body.Sneak(false); // still low where a gap leaves no room
                _body.Fly(delta);
            }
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

        private void ReleaseSwitches(){
            _sprintInput = false;
        }

        private void OnSprintCanceled(InputAction.CallbackContext context){
            _sprintInput = HoldOrSwitch.After(_sprintInput, false, ControlSettings.SwitchSprint);
        }

        private void OnJumpCanceled(InputAction.CallbackContext context){
            _jumpInput = false;
        }

        private void OnCrouchCanceled(InputAction.CallbackContext context){
            _crouchInput = false;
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
        ///     Input System callback for jump (ascend) in fly mode.
        /// </summary>
        /// <param name="value">Button state indicating whether ascend is active.</param>
        public void OnJump(InputValue value){
            _jumpInput = value.isPressed;
        }

        /// <summary>
        ///     Input System callback for crouch (descend) in fly mode.
        /// </summary>
        /// <param name="value">Button state indicating whether descend is active.</param>
        public void OnCrouch(InputValue value){
            _crouchInput = value.isPressed;
        }
    }
}
