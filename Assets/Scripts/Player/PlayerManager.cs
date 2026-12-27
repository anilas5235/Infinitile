using Engine.Scripts.Render.Post;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Engine.Scripts.World.Collision;
using Unity.Mathematics;
using UnityEngine;

namespace Player{
    [RequireComponent(typeof(PlayerBody))]
    public class PlayerManager : MonoBehaviour{
        /// <summary>
        ///     Gap between the feet of a capsule and the ground when a held player that reaches into the ground is set
        ///     down; a box is set right onto it.
        /// </summary>
        private const float SetDownClearance = 0.25f;

        /// <summary>Free voxels above the ground a body needs to stand (the capsule is 1.8 high).</summary>
        private const int StandingRoom = 2;

        /// <summary>Fixed updates a capsule waits at least: the physics step between them knows the new colliders.</summary>
        private const int CapsuleHold = 2;

        private PlayerBody _body;
        private PlayerControllerManager _controllerManager;

        private bool _holding;
        private int _heldFor;
        private bool _playerEnabled = true;
        private VoxelPostProcessHandler _postProcessHandler;
        private bool _readyForPlayer;
        private VoxelEditor _voxelEditor;
        private VoxelRegistry _voxelRegistry;
        private VoxelWorld _world;

        private void Start(){
            DisablePlayer();
            if (_world) _world.DrawDistanceChanged += OnDrawDistanceChanged;
        }

        private void OnDestroy(){
            if (_world) _world.DrawDistanceChanged -= OnDrawDistanceChanged;
        }

        private void FixedUpdate(){
            if (_holding){
                TryReleaseHold();
                return;
            }

            if (_playerEnabled || _readyForPlayer) return;
            // a spectator flies through blocks and keeps the pose it was given while held
            if (_body.Kind == PlayerBodyKind.Box){
                int3 column = transform.position.Int3();
                Vector3 start = new(column.x + 0.5f, _body.Feet.y, column.z + 0.5f);
                if (!TryStand(start, out Vector3 ground)) return;
                if (!Spectating){
                    _body.MoveFeetTo(ground);
                    // From high up the ground was not going to be built; from here it is
                    if (!TryStand(ground, out _)) return;
                }
            }
            else{
                if (!ReadyForPlayer(out int3 firstCollidableVoxel)) return;
                if (!Spectating) _body.MoveTo(firstCollidableVoxel.GetVector3() + new Vector3(0.5f, 4f, 0.5f));
            }

            _readyForPlayer = true;
            EnablePlayer();
        }

        private void OnEnable(){
            _body = GetComponent<PlayerBody>();
            _controllerManager = GetComponent<PlayerControllerManager>();
            _voxelEditor = GetComponent<VoxelEditor>();
            _postProcessHandler = GetComponent<VoxelPostProcessHandler>();
            _world = VoxelWorld.Instance;
            _voxelRegistry = DataImporter.Instance.VoxelRegistry;
        }

        /// <summary>
        ///     Freezes the player where it is (no input, no gravity, no move) until the ground under it is loaded and built again
        ///     (for a capsule: its collider is ready), e.g. while the world is built anew at another draw distance, after
        ///     <see cref="VoxelWorld.Regenerate" /> or after a teleport. Then the player goes on from where it was; only
        ///     a body that is in something is set free (a capsule just above the ground, a box onto it or into the free room
        ///     beside it), and a spectator is never moved. A movement mode switched to while held applies on release
        ///     (<see cref="PlayerControllerManager.RequestedMode" />).
        /// </summary>
        public void HoldUntilGrounded(){
            DisablePlayer();
            _holding = true;
            _heldFor = 0;
        }

        /// <summary>Changes how the player moves through blocks and holds it until its ground is ready for that.</summary>
        public void SwitchBody(PlayerBodyKind kind){
            if (_body.Kind == kind) return;
            _body.SetKind(kind);
            // Before the first ground the start does the same
            if (_readyForPlayer || _playerEnabled || _holding) HoldUntilGrounded();
        }

        private void OnDrawDistanceChanged(int drawDistance){
            HoldUntilGrounded();
        }

        private void TryReleaseHold(){
            _heldFor++;
            if (_body.Kind == PlayerBodyKind.Box){
                Vector3 at = _body.Feet;
                if (!TryStand(at, out Vector3 ground)) return;
                // over its ground it falls from where it is; in something it goes to the free room
                bool free = Mathf.Abs(ground.x - at.x) + Mathf.Abs(ground.z - at.z) < VoxelBoxMover.Tolerance && ground.y <= at.y;
                if (!free && !Spectating) _body.MoveFeetTo(ground);
                _holding = false;
                EnablePlayer();
                return;
            }

            if (_heldFor <= CapsuleHold || !TryFindGround(out float groundTop)) return;

            float feet = _body.Feet.y;
            if (feet < groundTop && !Spectating){
                Vector3 position = transform.position;
                _body.MoveTo(new Vector3(position.x, position.y + groundTop + SetDownClearance - feet, position.z));
            }

            _holding = false;
            EnablePlayer();
        }

        /// <summary>Whether the player is, or once released will be, in spectator mode.</summary>
        private bool Spectating =>
            _controllerManager && _controllerManager.RequestedMode == PlayerControllerManager.MovementMode.Spectator;

        /// <summary>
        ///     Where a box set down at <paramref name="feet" /> stands, once the voxels there are loaded and every partition
        ///     under it is built. A partition further below than the world is drawn is never built from up here, so it is not
        ///     waited for: the voxels are enough to fall onto.
        /// </summary>
        private bool TryStand(Vector3 feet, out Vector3 ground){
            if (!_body.TryFindGround(feet, out ground)) return false;
            // The block the feet are on, in all the columns under the box
            int y = math.clamp((int)math.ceil(ground.y) - 1, 0, VoxelConstants.ChunkHeight - 1);
            float reach = _body.halfWidth - VoxelBoxMover.Tolerance;
            for (int corner = 0; corner < 4; corner++){
                float x = ground.x + ((corner & 1) == 0 ? -reach : reach), z = ground.z + ((corner & 2) == 0 ? -reach : reach);
                int3 cell = new((int)math.floor(x), y, (int)math.floor(z));
                int3 partition = VoxelConstants.WorldToPartitionPos(cell);
                if (_world.IsInDrawWindow(partition) && !_world.IsBuilt(partition)) return false;
            }

            return true;
        }

        /// <summary>
        ///     The top of the ground the player stands on or over, once the voxel data is loaded and the partition of
        ///     that ground has its collider. The ground is the first collidable voxel down from the head; if that
        ///     voxel reaches above the feet, the body is in the ground and the ground is the floor of the first free
        ///     space above it that the body fits in.
        /// </summary>
        private bool TryFindGround(out float groundTop){
            groundTop = 0f;
            Vector3 position = transform.position;
            if (!_world.IsChunkLoaded(position.Int3())) return false;

            float feet = _body.Feet.y;
            int top = VoxelConstants.ChunkHeight - 1;
            int3 ground = new((int)math.floor(position.x), 0, (int)math.floor(position.z));
            ground.y = math.min((int)math.floor(feet + _body.Height), top);
            while (ground.y >= 0 && !IsSolid(ground)) ground.y--;
            if (ground.y < 0) return false;

            if (ground.y + 1 > feet){
                // in the ground: climb to the first gap the body fits in
                int free = 0;
                int3 probe = ground;
                while (probe.y < top && free < StandingRoom){
                    probe.y++;
                    if (IsSolid(probe)){
                        free = 0;
                        ground.y = probe.y;
                    }
                    else{
                        free++;
                    }
                }
            }

            if (!_world.IsCollidable(VoxelConstants.WorldToPartitionPos(ground))) return false;
            groundTop = ground.y + 1;
            return true;
        }

        /// <summary>Whether the voxel there stops the player; an id the registry does not know counts as solid.</summary>
        private bool IsSolid(int3 position){
            ushort voxelId = _world.GetVoxel(position);
            if (voxelId == 0) return false;
            return !_voxelRegistry.TryGet(voxelId, out Voxel voxelDef) || voxelDef.collision;
        }

        /// <summary>False while the player is held, e.g. after a teleport until the ground is back.</summary>
        public bool PlayerEnabled => _playerEnabled;

        public void DisablePlayer(){
            if (!_playerEnabled) return;
            _playerEnabled = false;
            _controllerManager.enabled = false;
            _voxelEditor.enabled = false;
            _postProcessHandler.enabled = false;
        }

        public void EnablePlayer(){
            if (_playerEnabled) return;
            _playerEnabled = true;
            _controllerManager.enabled = true;
            _voxelEditor.enabled = true;
            _postProcessHandler.enabled = true;
        }

        private bool ReadyForPlayer(out int3 firstCollidableVoxel){
            int3 playerPos = transform.position.Int3();
            firstCollidableVoxel = playerPos + new int3(0, 1, 0);
            if (!_world.IsChunkLoaded(playerPos)) return false;

            firstCollidableVoxel.y = math.min(firstCollidableVoxel.y, VoxelConstants.ChunkHeight - 1);
            for (; firstCollidableVoxel.y >= 0; firstCollidableVoxel.y--){
                ushort voxelId = _world.GetVoxel(firstCollidableVoxel);
                if (voxelId == 0) continue;

                if (_voxelRegistry.TryGet(voxelId, out Voxel voxelDef) &&
                    !voxelDef.collision) continue;

                return _world.IsCollidable(VoxelConstants.WorldToPartitionPos(firstCollidableVoxel));
            }

            return false;
        }
    }
}
