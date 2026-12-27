using UnityEngine;
using UnityEngine.InputSystem;

namespace Player{
    /// <summary>
    ///     Character controller that handles grounded walking, sprinting and jumping with the player's
    ///     <see cref="PlayerBody" />.
    /// </summary>
    [RequireComponent(typeof(PlayerBody))]
    public class WalkingController : MonoBehaviour{
        /// <summary>
        ///     Base walking speed in units per second.
        /// </summary>
        [Range(1f, 100f)] public float moveSpeed = 20f;

        /// <summary>
        ///     Jump height in world units.
        /// </summary>
        [Range(1f, 20f)] public float jumpHeight = 1.25f;

        /// <summary>
        ///     Jump height in world units of the capsule (<see cref="PlayerBodyKind.Capsule" />).
        /// </summary>
        [Tooltip("Jump height with the CharacterController")]
        [Range(1f, 20f)] public float capsuleJumpHeight = 1f;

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
        private CharacterController _controller;

        private bool _jumpInput;
        private Vector2 _moveInput;
        private bool _sprintInput;

        private Vector3 _velocity;

        private void Update(){
            float speedModifier = _sprintInput ? 1.5f : 1.0f;
            isGrounded = _body.Grounded;

            // Create movement vector relative to camera orientation
            Vector3 forward = transform.forward;
            Vector3 right = transform.right;

            // Normalize to prevent faster diagonal movement
            if (forward.magnitude > 0.01f) forward.Normalize();
            if (right.magnitude > 0.01f) right.Normalize();
            // Create movement direction
            Vector3 moveDirection = forward * _moveInput.y + right * _moveInput.x;

            Vector3 speed = moveDirection.normalized * (moveSpeed * speedModifier);
            if (_body.Kind == PlayerBodyKind.Box){
                _body.Walk(new Vector2(speed.x, speed.z), _jumpInput, jumpHeight, gravity, Time.deltaTime);
                isGrounded = _body.Grounded;
                return;
            }

            _controller.Move(speed * Time.deltaTime);

            // Handle jumping
            if (isGrounded){
                // Apply gravity
                if (_velocity.y < 0) _velocity.y = -2f; // small downward force to keep grounded

                if (_jumpInput) _velocity.y = Mathf.Sqrt(2f * -gravity * capsuleJumpHeight);
            }

            _velocity.y += gravity * Time.deltaTime;
            _controller.Move(_velocity * Time.deltaTime);
        }

        private InputAction _sprintAction, _jumpAction;

        private void Awake(){
            // Hooked for the whole life, not only while enabled: the messages reach a disabled controller as well
            _sprintAction = ButtonCancel.Hook(this, "Player/Sprint", OnSprintCanceled);
            _jumpAction = ButtonCancel.Hook(this, "Player/Jump", OnJumpCanceled);
        }

        private void OnDestroy(){
            ButtonCancel.Unhook(_sprintAction, OnSprintCanceled);
            ButtonCancel.Unhook(_jumpAction, OnJumpCanceled);
        }

        private void OnEnable(){
            _body = GetComponent<PlayerBody>();
            _controller = GetComponent<CharacterController>();
        }

        private void OnSprintCanceled(InputAction.CallbackContext context){
            _sprintInput = false;
        }

        private void OnJumpCanceled(InputAction.CallbackContext context){
            _jumpInput = false;
        }

        /// <summary>
        ///     Input System callback for movement input (WASD / left stick).
        /// </summary>
        /// <param name="value">2D movement vector.</param>
        public void OnMove(InputValue value){
            _moveInput = value.Get<Vector2>();
        }

        /// <summary>
        ///     Input System callback for sprint toggle.
        /// </summary>
        /// <param name="value">Button state indicating whether sprint is active.</param>
        public void OnSprint(InputValue value){
            _sprintInput = value.isPressed;
        }

        /// <summary>
        ///     Input System callback for jump.
        /// </summary>
        /// <param name="value">Button state indicating whether jump is pressed.</param>
        public void OnJump(InputValue value){
            _jumpInput = value.isPressed;
        }
    }
}
