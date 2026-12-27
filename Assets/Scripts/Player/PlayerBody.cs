using System.Collections.Generic;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Engine.Scripts.World.Collision;
using Unity.Mathematics;
using UnityEngine;

namespace Player{
    /// <summary>
    ///     The player's body: a box moved on the voxel data (<see cref="VoxelBoxMover" />). It knows where its feet are and
    ///     whether it stands on something, and makes the moves the walk and the fly controller ask for.
    /// </summary>
    public class PlayerBody : MonoBehaviour{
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

        /// <summary>Height of the box while it sneaks; the eye sinks by the difference.</summary>
        [Tooltip("Height of the box in blocks while the player sneaks; the eye sinks by the difference")]
        [Range(0.5f, 3f)] public float sneakHeight = 1.5f;

        /// <summary>How far the player's position lies above the feet of the box; the eye keeps its height with it.</summary>
        [Tooltip("How far the player's position lies above the feet of the box")]
        public float feetToPosition = 1f;

        private Camera _camera;
        private float _cameraRest;
        private bool _solid;

        // The feet exactly as the mover gave them; the position rounds them. Valid while the position is the one set here
        private float3 _feet;
        private Vector3 _placed;
        private bool _feetKnown;

        private BodyWalk _walk;
        private float _lag; // height the eye still has to catch up

        /// <summary>The size of the box.</summary>
        public BodyBox Box => BoxOf(Sneaking);

        /// <summary>The body is as low as for sneaking: it was asked to, or there is no room above it to stand up.</summary>
        public bool Sneaking{ get; private set; }

        private BodyBox BoxOf(bool sneaking) => new(halfWidth, sneaking ? sneakHeight : height, stepHeight);

        private static CollisionShapes Shapes => DataImporter.Instance.VoxelRegistry.CollisionShapes;

        /// <summary>
        ///     Blocks stop the player and it can move (walking, flying); off for a spectator and while the player is held.
        /// </summary>
        public bool Solid{
            get => _solid;
            set{
                if (_solid != value) Rest();
                _solid = value;
            }
        }

        /// <summary>The body stood on something after its last move.</summary>
        public bool Grounded => _walk.Grounded;

        /// <summary>The middle of the body's bottom, in world space.</summary>
        public Vector3 Feet{
            get{
                Vector3 position = transform.position;
                // Exact comparison: anything else that moved the player counts
                if (_feetKnown && position.x == _placed.x && position.y == _placed.y && position.z == _placed.z) return _feet;
                return position - Vector3.up * feetToPosition;
            }
        }

        /// <summary>
        ///     Makes the body low for sneaking, or lets it stand up again, which waits until there is room above it. The eye
        ///     follows in about a tenth of a second.
        /// </summary>
        /// <returns><see cref="Sneaking" /></returns>
        internal bool Sneak(bool sneak){
            if (sneak == Sneaking) return Sneaking;
            if (!sneak && VoxelWorld.Instance){
                WorldVoxelSource world = new(VoxelWorld.Instance);
                if (!VoxelBoxMover.IsFree(ref world, Shapes, Feet, BoxOf(false))) return true;
            }

            SetSneaking(sneak);
            return sneak;
        }

        /// <summary>Stands up whatever is above, for a spectator, who has no body.</summary>
        internal void StandUp(){
            if (Sneaking) SetSneaking(false);
        }

        private void SetSneaking(bool sneaking){
            float before = EyeDrop;
            Sneaking = sneaking;
            _lag = math.clamp(_lag + EyeDrop - before, -MaxLag, MaxLag);
        }

        private float EyeDrop => Sneaking ? height - sneakHeight : 0f;

        /// <summary>Walks for a frame: sideways at <paramref name="speed" /> (x, z), with gravity and jumps.</summary>
        /// <param name="holdEdges">On the ground it does not go over an edge.</param>
        internal void Walk(Vector2 speed, bool jump, float jumpHeight, float gravity, float time, bool holdEdges = false){
            if (!VoxelWorld.Instance) return;
            WorldVoxelSource world = new(VoxelWorld.Instance);
            CollisionShapes shapes = Shapes;
            Take(_walk.Walk(ref world, shapes, Feet, speed, jump, jumpHeight, gravity, time, Box, holdEdges));
        }

        /// <summary>Moves by <paramref name="way" /> as far as the blocks allow, without gravity.</summary>
        internal void Fly(Vector3 way){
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
            transform.position = (Vector3)feet + Vector3.up * feetToPosition;
            _feet = feet;
            _placed = transform.position;
            _feetKnown = true;
        }

        /// <summary>Puts the player at a position at once, whatever is there; it is at rest afterwards.</summary>
        public void MoveTo(Vector3 position){
            transform.position = position;
            _feetKnown = false;
            Rest();
        }

        /// <summary>Puts the feet at a place at once.</summary>
        public void MoveFeetTo(Vector3 feet){
            Rest();
            SetFeet(feet);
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
            eye.localPosition = new Vector3(local.x, _cameraRest - EyeDrop + _lag, local.z);
        }
    }
}
