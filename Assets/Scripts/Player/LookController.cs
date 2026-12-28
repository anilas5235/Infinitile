using UnityEngine;
using UnityEngine.InputSystem;

namespace Player{
    /// <summary>
    ///     Handles first-person style camera look using mouse or gamepad input,
    ///     rotating the target camera and player transform. The mouse reports how far it moved, so its turn does not
    ///     depend on the frame rate; a stick reports how far it is pushed, so it turns the view at a speed.
    /// </summary>
    public class LookController : MonoBehaviour{
        /// <summary>
        ///     Degrees the view turns for one count of the mouse at sensitivity 1.
        /// </summary>
        public const float DegreesPerCount = 10f / 120f;

        /// <summary>
        ///     Degrees per second the view turns with the stick fully pushed at sensitivity 1.
        /// </summary>
        public const float DegreesPerSecond = 150f;

        /// <summary>
        ///     Maximum absolute pitch angle in degrees.
        /// </summary>
        [Range(1f, 89f)] public float maxLookAngle = 80f;

        [SerializeField] private Camera targetCamera;
        private InputAction _lookAction;
        private Vector2 _lookInput;
        private bool _lookIsMovement;
        private float _pitch; // vertical rotation

        private void Awake(){
            PlayerInput input = GetComponentInParent<PlayerInput>();
            _lookAction = input && input.actions ? input.actions.FindAction("Player/Look") : null;
        }

        private void Start(){
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        private void Update(){
            if (!(_lookInput.sqrMagnitude > 0.0001f)) return;

            // Pitch (vertical, clamped) turns the camera, yaw (horizontal) turns the player
            Vector2 turn = _lookInput * (ControlSettings.Sensitivity *
                                         (_lookIsMovement ? DegreesPerCount : DegreesPerSecond * Time.deltaTime));
            if (_lookIsMovement) _lookInput = Vector2.zero; // a movement counts once
            _pitch -= ControlSettings.InvertLook ? -turn.y : turn.y;
            _pitch = Mathf.Clamp(_pitch, -maxLookAngle, maxLookAngle);

            Vector3 currentEuler = targetCamera.transform.eulerAngles;
            targetCamera.transform.eulerAngles = new Vector3(_pitch, currentEuler.y, 0f);
            transform.Rotate(Vector3.up * turn.x);
        }

        /// <summary>
        ///     Current camera pitch in degrees.
        /// </summary>
        public float Pitch => _pitch;

        /// <summary>
        ///     Sets the camera pitch in degrees (clamped).
        /// </summary>
        public void SetPitch(float pitch){
            _pitch = Mathf.Clamp(pitch, -maxLookAngle, maxLookAngle);
            Vector3 currentEuler = targetCamera.transform.eulerAngles;
            targetCamera.transform.eulerAngles = new Vector3(_pitch, currentEuler.y, 0f);
        }

        /// <summary>
        ///     Input System callback for look input (mouse delta / right stick).
        /// </summary>
        /// <param name="value">2D look delta.</param>
        public void OnLook(InputValue value){
            _lookInput = value.Get<Vector2>();
            _lookIsMovement = _lookAction?.activeControl?.device is Pointer;
        }
    }
}
