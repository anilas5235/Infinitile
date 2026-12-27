using System;
using System.Collections.Generic;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Engine.Scripts.World.Collision;
using Unity.Mathematics;
using UnityEngine;

namespace Player{
    /// <summary>How the player moves through the blocks.</summary>
    public enum PlayerBodyKind{
        /// <summary>A box moved on the voxel data (<see cref="VoxelBoxMover" />); Unity's physics does not step.</summary>
        Box,

        /// <summary>The CharacterController against the chunk colliders.</summary>
        Capsule
    }

    /// <summary>
    ///     The player's body: where its feet are, whether it stands on something, and the moves the walk and the fly
    ///     controller ask for. It keeps the two kinds of body (<see cref="PlayerBodyKind" />) behind one interface; the
    ///     start option <c>-body capsule</c> begins with the CharacterController.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public class PlayerBody : MonoBehaviour{
        /// <summary>The start option that picks the kind of body: <c>-body box</c> or <c>-body capsule</c>.</summary>
        public const string StartOption = "-body";

        // The picture catches up with a step in about a tenth of a second, and lags no further than one step
        private const float EaseTime = 0.04f, MaxLag = 0.6f;

        /// <summary>Half the width of the box in blocks.</summary>
        [Tooltip("Half the width of the box in blocks")]
        [Range(0.1f, 0.49f)] public float halfWidth = 0.3f;

        /// <summary>Height of the box in blocks.</summary>
        [Tooltip("Height of the box in blocks")]
        [Range(0.5f, 3f)] public float height = 1.8f;

        /// <summary>The highest edge the box walks up without a jump.</summary>
        [Tooltip("The highest edge the box walks up without a jump, in blocks")]
        [Range(0f, 1f)] public float stepHeight = 0.55f;

        /// <summary>How far the player's position lies above the feet of the box; the eye keeps its height with it.</summary>
        [Tooltip("How far the player's position lies above the feet of the box")]
        public float feetToPosition = 1f;

        // The body that switched Unity's physics steps off, so that a second player (a test's) leaves them alone
        private static PlayerBody _stepOwner;

        private Camera _camera;
        private float _cameraRest;
        private CharacterController _controller;
        private PlayerBodyKind? _kind;
        private bool _solid;

        // The feet exactly as the mover gave them; the position rounds them. Valid while the position is the one set here
        private float3 _feet;
        private Vector3 _placed;
        private bool _feetKnown;

        private BodyWalk _walk;
        private float _lag; // height the eye still has to catch up

        private CharacterController Controller => _controller ? _controller : _controller = GetComponent<CharacterController>();

        public PlayerBodyKind Kind => _kind ??= StartKind(Environment.GetCommandLineArgs());

        /// <summary>The size of the box.</summary>
        public BodyBox Box => new(halfWidth, height, stepHeight);

        private static CollisionShapes Shapes => DataImporter.Instance.VoxelRegistry.CollisionShapes;

        /// <summary>The kind the command line asks for, a box without the option.</summary>
        public static PlayerBodyKind StartKind(IReadOnlyList<string> arguments){
            for (int i = 0; i + 1 < arguments.Count; i++)
                if (arguments[i] == StartOption && Enum.TryParse(arguments[i + 1], true, out PlayerBodyKind kind))
                    return kind;
            return PlayerBodyKind.Box;
        }

        /// <summary>
        ///     Blocks stop the player and it can move (walking, flying); off for a spectator and while the player is held.
        /// </summary>
        public bool Solid{
            get => _solid;
            set{
                if (_solid != value) Rest();
                _solid = value;
                Controller.enabled = value && Kind == PlayerBodyKind.Capsule;
            }
        }

        /// <summary>The body stood on something after its last move.</summary>
        public bool Grounded => Kind == PlayerBodyKind.Box ? _walk.Grounded : Controller.isGrounded;

        /// <summary>Height of the feet over the player's position (negative).</summary>
        public float FeetOffset => Kind == PlayerBodyKind.Box
            ? -feetToPosition
            : (Controller.center.y - Controller.height * 0.5f) * transform.lossyScale.y;

        /// <summary>The middle of the body's bottom, in world space.</summary>
        public Vector3 Feet{
            get{
                Vector3 position = transform.position;
                // Exact comparison: anything else that moved the player counts
                if (_feetKnown && position.x == _placed.x && position.y == _placed.y && position.z == _placed.z) return _feet;
                return position + Vector3.up * FeetOffset;
            }
        }

        /// <summary>Height of the body from the feet up.</summary>
        public float Height => Kind == PlayerBodyKind.Box ? height : Controller.height * transform.lossyScale.y;

        private void OnEnable(){
            ApplyPhysics();
        }

        private void OnDestroy(){
            if (_stepOwner != this) return;
            _stepOwner = null;
            Physics.simulationMode = SimulationMode.FixedUpdate;
        }

        /// <summary>Nothing in the game asks Unity's physics while the player is a box, so it need not step.</summary>
        private void ApplyPhysics(){
            if (Kind == PlayerBodyKind.Box){
                if (_stepOwner) return;
                _stepOwner = this;
                Physics.simulationMode = SimulationMode.Script;
            }
            else if (_stepOwner == this){
                _stepOwner = null;
                Physics.simulationMode = SimulationMode.FixedUpdate;
                Physics.SyncTransforms(); // the colliders built meanwhile
            }
        }

        /// <summary>
        ///     Changes the kind of body where the player is. A capsule needs the ground's collider and a physics step first:
        ///     go through <see cref="PlayerManager.SwitchBody" />, which holds the player until then.
        /// </summary>
        internal void SetKind(PlayerBodyKind kind){
            if (kind == Kind) return;
            Rest();
            _kind = kind;
            _feetKnown = false;
            ApplyPhysics();
            Solid = _solid;
        }

        /// <summary>Walks for a frame: sideways at <paramref name="speed" /> (x, z), with gravity and jumps. Box only.</summary>
        internal void Walk(Vector2 speed, bool jump, float jumpHeight, float gravity, float time){
            if (!VoxelWorld.Instance) return;
            WorldVoxelSource world = new(VoxelWorld.Instance);
            CollisionShapes shapes = Shapes;
            Take(_walk.Walk(ref world, shapes, Feet, speed, jump, jumpHeight, gravity, time, Box));
        }

        /// <summary>Moves by <paramref name="way" /> as far as the blocks allow, without gravity.</summary>
        internal void Fly(Vector3 way){
            if (Kind == PlayerBodyKind.Capsule){
                Controller.Move(way);
                return;
            }

            if (!VoxelWorld.Instance) return;
            WorldVoxelSource world = new(VoxelWorld.Instance);
            CollisionShapes shapes = Shapes;
            BodyMoveResult move = VoxelBoxMover.Move(ref world, shapes, Feet, way, Box, _walk.Grounded, false);
            _walk.Grounded = move.Grounded;
            _walk.VerticalSpeed = 0f;
            Take(move);
        }

        private void Take(in BodyMoveResult move){
            if (move.Waiting) return;
            SetFeet(move.Feet);
            _lag = math.clamp(_lag - move.Stepped, -MaxLag, MaxLag);
        }

        private void SetFeet(float3 feet){
            transform.position = (Vector3)feet - Vector3.up * FeetOffset;
            _feet = feet;
            _placed = transform.position;
            _feetKnown = true;
        }

        /// <summary>Puts the player at a position at once, whatever is there; it is at rest afterwards.</summary>
        public void MoveTo(Vector3 position){
            // a character controller that is on puts the body back where it was; move it while it is off
            bool on = Controller.enabled;
            if (on) Controller.enabled = false;
            transform.position = position;
            _feetKnown = false;
            Rest();
            if (Kind == PlayerBodyKind.Capsule) Physics.SyncTransforms();
            if (on) Controller.enabled = true;
        }

        /// <summary>Puts the feet at a place at once.</summary>
        public void MoveFeetTo(Vector3 feet){
            MoveTo(feet - Vector3.up * FeetOffset);
            if (Kind == PlayerBodyKind.Box) SetFeet(feet);
        }

        /// <summary>No speed, not on the ground yet, and the eye at its height.</summary>
        public void Rest(){
            _walk = default;
            _lag = 0f;
            ApplyLag();
        }

        /// <summary>
        ///     Where the box stands if it is set down at <paramref name="feet" /> (<see cref="VoxelBoxMover.TryFindGround{T}" />);
        ///     false while the voxels there are not loaded.
        /// </summary>
        public bool TryFindGround(Vector3 feet, out Vector3 ground){
            WorldVoxelSource world = new(VoxelWorld.Instance);
            bool found = VoxelBoxMover.TryFindGround(ref world, Shapes, feet, Box, out float3 place);
            ground = place;
            return found;
        }

        /// <summary>Whether the voxels may be placed without ending up in the box; always for a player without a body.</summary>
        public bool AllowsPlacing(IReadOnlyList<(int3 position, ushort id)> writes){
            if (!_solid) return true;
            WorldVoxelSource world = new(VoxelWorld.Instance);
            return VoxelBoxMover.CanPlace(ref world, Shapes, writes, Feet, Box);
        }

        private void LateUpdate(){
            if (_lag == 0f) return;
            _lag *= Mathf.Exp(-Time.deltaTime / EaseTime);
            if (Mathf.Abs(_lag) < 0.002f) _lag = 0f;
            // Going down, the eye stays behind above the head: not through a ceiling
            if (_lag > 0f && VoxelWorld.Instance){
                WorldVoxelSource world = new(VoxelWorld.Instance);
                BodyMoveResult up = VoxelBoxMover.Move(ref world, Shapes, Feet, new float3(0f, _lag, 0f), Box, false, false);
                _lag = math.clamp(up.Feet.y - Feet.y, 0f, _lag);
            }

            ApplyLag();
        }

        private void ApplyLag(){
            if (!_camera){
                _camera = GetComponentInChildren<Camera>(true);
                if (!_camera) return;
                _cameraRest = _camera.transform.localPosition.y;
            }

            Transform eye = _camera.transform;
            if (!eye.IsChildOf(transform)) return; // a measuring flight takes the camera away
            Vector3 local = eye.localPosition;
            eye.localPosition = new Vector3(local.x, _cameraRest + _lag, local.z);
        }
    }
}
