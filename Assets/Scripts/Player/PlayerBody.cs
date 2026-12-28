using System.Collections.Generic;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using Engine.Scripts.World.Collision;
using Unity.Mathematics;
using UnityEngine;

namespace Player{
    /// <summary>
    ///     The player's body: a box moved on the voxel data (<see cref="VoxelBoxMover" />). It knows where its feet are,
    ///     whether it stands on something and whether it swims, and makes the moves the walk and the fly controller ask for.
    /// </summary>
    public class PlayerBody : MonoBehaviour{
        // The picture catches up with a step in about a tenth of a second. It lags no further than one step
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

        /// <summary>Height of the box while it lies: swimming under water, and crawling.</summary>
        [Tooltip("Height of the box in blocks while the player swims lying down or crawls")]
        [Range(0.3f, 0.95f)] public float lyingHeight = 0.6f;

        /// <summary>Height of the eye above the feet while the box lies.</summary>
        [Tooltip("Height of the eye above the feet while the player swims lying down or crawls")]
        [Range(0.1f, 0.9f)] public float lyingEye = 0.4f;

        /// <summary>How far the player's position lies above the feet of the box; the eye keeps its height with it.</summary>
        [Tooltip("How far the player's position lies above the feet of the box")]
        public float feetToPosition = 1f;

        private Camera _camera;
        private float _cameraRest;
        private bool _solid;
        private bool _placedAnew; // set somewhere, or solid again: the stance has to fit there before the next move

        // The feet exactly as the mover gave them; the position rounds them. Valid while the position is the one set here
        private float3 _feet;
        private Vector3 _placed;
        private bool _feetKnown;

        private BodyWalk _walk;
        private EyeGlide _eye; // the eye over the feet, on its way between two stances
        private SurfaceBob _bob; // and its slow swing at the surface of a liquid
        private float _lag; // height the eye still has to catch up after a step

        /// <summary>The size of the box.</summary>
        public BodyBox Box => Sizes.Of(Stance);

        /// <summary>How the body holds itself: as it was asked to, or lower where there is no room.</summary>
        public BodyStance Stance{ get; private set; }

        /// <summary>The body is as low as for sneaking, or lower.</summary>
        public bool Sneaking => Stance != BodyStance.Standing;

        /// <summary>The body was deep enough in a liquid to swim in its last move.</summary>
        public bool Swims => _walk.Swims;

        private BodySizes Sizes => new(){ HalfWidth = halfWidth, StepHeight = stepHeight, Standing = height, Sneaking = sneakHeight, Lying = lyingHeight };

        private static CollisionShapes Shapes => DataImporter.Instance.VoxelRegistry.CollisionShapes;

        /// <summary>
        ///     Blocks stop the player and it can move (walking, flying); off for a spectator and while the player is held.
        /// </summary>
        public bool Solid{
            get => _solid;
            set{
                if (_solid != value) Rest();
                _placedAnew |= value && !_solid;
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
        ///     glides after it.
        /// </summary>
        /// <returns><see cref="Sneaking" /></returns>
        internal bool Sneak(bool sneak){
            Change(sneak ? BodyStance.Sneaking : BodyStance.Standing);
            return Sneaking;
        }

        /// <summary>
        ///     Takes the stance for what the player asks for (<see cref="BodySizes.Wanted" />), as far as there is room above
        ///     the feet. The eye glides after it (<see cref="EyeGlide" />).
        /// </summary>
        /// <param name="ahead">Sprints forward: under water it lies down for it.</param>
        internal BodyStance Hold(bool sneak, bool ahead){
            Change(BodySizes.Wanted(_walk, Stance, sneak, ahead, EyeOver(Stance)));
            return Stance;
        }

        /// <summary>Stands up whatever is above, for a spectator, who has no body.</summary>
        internal void StandUp(){
            if (Sneaking) SetStance(BodyStance.Standing, 0f);
        }

        /// <summary>
        ///     A body that was set somewhere, or that was a spectator, takes the highest stance it has room for at its feet,
        ///     once the voxels there are loaded. Else a crawling one would stand in the rock and be moved out above it.
        /// </summary>
        internal void Fit(){
            if (!_placedAnew || !VoxelWorld.Instance) return;
            WorldVoxelSource world = new(VoxelWorld.Instance);
            float3 feet = Feet;
            for (int corner = 0; corner < 4; corner++){
                float3 at = feet + new float3((corner & 1) == 0 ? -halfWidth : halfWidth, 0f, (corner & 2) == 0 ? -halfWidth : halfWidth);
                int3 cell = (int3)math.floor(at);
                cell.y = math.clamp(cell.y, 0, VoxelConstants.ChunkHeight - 1);
                if (!world.TryGetVoxel(cell, out _)) return;
            }

            _placedAnew = false;
            float before = feet.y;
            BodyStance stance = Sizes.Fit(ref world, Shapes, ref feet, Stance);
            if (stance == Stance) return;
            if (feet.y != before) SetFeet(feet);
            SetStance(stance, feet.y - before);
        }

        private void Change(BodyStance wanted){
            Fit();
            if (wanted == Stance) return;
            if (!VoxelWorld.Instance){
                SetStance(wanted, 0f);
                return;
            }

            WorldVoxelSource world = new(VoxelWorld.Instance);
            float3 before = Feet, feet = before;
            BodyStance stance = Sizes.Change(ref world, Shapes, ref feet, Stance, wanted);
            if (stance == Stance) return;
            if (math.any(feet != before)) SetFeet(feet);
            SetStance(stance, feet.y - before.y);
        }

        // The eye goes on from where it was, also when the feet were moved
        private void SetStance(BodyStance stance, float raised){
            bool lies = Stance == BodyStance.Lying || stance == BodyStance.Lying;
            Stance = stance;
            _eye.Raise(raised);
            _eye.To(EyeOver(stance), lies ? EyeGlide.LyingTime : EyeGlide.SneakingTime);
            ApplyEye();
        }

        // Height of the eye over the feet; the camera's place in the scene is the one of a standing player
        private float EyeOver(BodyStance stance){
            FindCamera();
            float standing = feetToPosition + _cameraRest;
            return stance switch{
                BodyStance.Standing => standing,
                BodyStance.Sneaking => standing - (height - sneakHeight),
                _ => lyingEye
            };
        }

        /// <summary>Walks for a frame: sideways at <paramref name="speed" /> (x, z), with gravity and jumps.</summary>
        /// <param name="holdEdges">On the ground it does not go over an edge.</param>
        internal void Walk(Vector2 speed, bool jump, float jumpHeight, float gravity, float time, bool holdEdges = false){
            WalkOrSwim(speed, jump, jumpHeight, gravity, time, holdEdges, default);
        }

        /// <summary>Walks for a frame, and swims where it is in a liquid (<see cref="BodyWalk" />).</summary>
        /// <param name="swim">What it does in a liquid.</param>
        internal void WalkOrSwim(Vector2 speed, bool jump, float jumpHeight, float gravity, float time, bool holdEdges, in BodySwim swim){
            if (!VoxelWorld.Instance) return;
            Fit();
            WorldVoxelSource world = new(VoxelWorld.Instance);
            CollisionShapes shapes = Shapes;
            Take(_walk.Walk(ref world, shapes, Feet, speed, jump, jumpHeight, gravity, time, Box, holdEdges, swim));
        }

        /// <summary>Moves by <paramref name="way" /> as far as the blocks allow, without gravity.</summary>
        internal void Fly(Vector3 way){
            if (!VoxelWorld.Instance) return;
            Fit();
            WorldVoxelSource world = new(VoxelWorld.Instance);
            CollisionShapes shapes = Shapes;
            BodyMoveResult move = VoxelBoxMover.Move(ref world, shapes, Feet, way, Box, _walk.Grounded, false);
            _walk = new BodyWalk{ Grounded = move.Grounded };
            Take(move);
        }

        private void Take(in BodyMoveResult move){
            if (move.Waiting) return;
            SetFeet(move.Feet);
            if (move.Stepped == 0f) return;
            _lag = math.clamp(_lag - move.Stepped, -MaxLag, MaxLag);
            ApplyEye();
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
            _placedAnew = true;
            Rest();
        }

        /// <summary>Puts the feet at a place at once.</summary>
        public void MoveFeetTo(Vector3 feet){
            Rest();
            SetFeet(feet);
            _placedAnew = true;
        }

        /// <summary>No speed, not on the ground yet, and the eye at its height.</summary>
        public void Rest(){
            _walk = default;
            _lag = 0f;
            _bob = default;
            _eye.Set(EyeOver(Stance));
            ApplyEye();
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

        /// <summary>
        ///     The place at the surface of the liquid above <paramref name="ground" />, where the body swims at rest; the
        ///     ground itself where there is too little liquid or no room up there.
        /// </summary>
        public Vector3 AtSurface(Vector3 ground){
            WorldVoxelSource world = new(VoxelWorld.Instance);
            BodyLiquid liquid = VoxelBoxMover.LiquidAt(ref world, Shapes, ground, Box.Height, VoxelConstants.ChunkHeight);
            float rise = liquid.Surface - BodyWalk.RestDepth(Box);
            if (liquid.Depth < BodyWalk.SwimDepth(Box) || rise <= 0f || !math.isfinite(rise)) return ground;
            Vector3 surface = ground + Vector3.up * rise;
            return VoxelBoxMover.IsFree(ref world, Shapes, surface, Box) ? surface : ground;
        }

        /// <summary>Whether the voxels may be placed without ending up in the box; always for a player without a body.</summary>
        public bool AllowsPlacing(IReadOnlyList<(int3 position, ushort id)> writes){
            if (!_solid) return true;
            WorldVoxelSource world = new(VoxelWorld.Instance);
            return VoxelBoxMover.CanPlace(ref world, Shapes, writes, Feet, Box);
        }

        private void LateUpdate(){
            bool rests = _walk.RestsAtSurface;
            if (_lag == 0f && !_eye.Moving && !_bob.Moving && !rests) return;
            _bob.Advance(rests, Time.deltaTime);
            _lag *= Mathf.Exp(-Time.deltaTime / EaseTime);
            if (Mathf.Abs(_lag) < 0.002f) _lag = 0f;
            _eye.Advance(Time.deltaTime);
            if (VoxelWorld.Instance && (_lag > 0f || _eye.Moving)){
                WorldVoxelSource world = new(VoxelWorld.Instance);
                _eye.KeepClear(ref world, Shapes, Feet, _walk.Speed, Box, _walk.Swims);
                // Going down a step, the eye stays behind above the head: not through a ceiling
                if (_lag > 0f) _lag = math.max(0f, EyeGlide.Under(ref world, Shapes, Feet, _eye.Height + _lag, Box) - _eye.Height);
            }

            ApplyEye();
        }

        private bool FindCamera(){
            if (_camera) return true;
            _camera = GetComponentInChildren<Camera>(true);
            if (!_camera) return false;
            _cameraRest = _camera.transform.localPosition.y;
            _eye.Set(EyeOver(Stance));
            return true;
        }

        private void ApplyEye(){
            if (!FindCamera()) return;
            Transform eye = _camera.transform;
            if (!eye.IsChildOf(transform)) return; // a measuring flight takes the camera away
            Vector3 local = eye.localPosition;
            eye.localPosition = new Vector3(local.x, _eye.Height - feetToPosition + _lag + _bob.Height, local.z);
        }
    }
}
