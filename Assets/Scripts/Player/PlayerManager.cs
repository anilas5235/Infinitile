using Engine.Scripts.Render.Post;
using Engine.Scripts.Utils;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.World;
using Engine.Scripts.World.Collision;
using Unity.Mathematics;
using UnityEngine;

namespace Player{
    [RequireComponent(typeof(PlayerBody))]
    public class PlayerManager : MonoBehaviour{
        private PlayerBody _body;
        private PlayerControllerManager _controllerManager;

        private bool _holding;
        private LookController _look;
        private bool _playerEnabled = true;
        private VoxelPostProcessHandler _postProcessHandler;
        private bool _readyForPlayer;
        private VoxelEditor _voxelEditor;
        private VoxelWorld _world;

        private void Start(){
            DisablePlayer();
            if (_world) _world.DrawDistanceChanged += OnDrawDistanceChanged;
        }

        private void OnDestroy(){
            if (_world) _world.DrawDistanceChanged -= OnDrawDistanceChanged;
        }

        private void Update(){
            if (!_playerEnabled) HeldFor += Mathf.Min(Time.unscaledDeltaTime, LongestFrame);
        }

        private void FixedUpdate(){
            if (WorldFailure.Happened){
                DisablePlayer(); // it may have been playing in the world that is gone now
                return;
            }

            if (_holding){
                TryReleaseHold();
                return;
            }

            if (_playerEnabled || _readyForPlayer) return;
            // a spectator flies through blocks and keeps the pose it was given while held
            int3 column = transform.position.Int3();
            Vector3 start = new(column.x + 0.5f, _body.Feet.y, column.z + 0.5f);
            if (!TryStand(start, out Vector3 ground)) return;
            if (!Spectating){
                // Over water it starts at the surface, not on the ground of the sea
                _body.MoveFeetTo(_body.AtSurface(ground));
                // From high up the ground was not going to be built; from here it is
                if (!TryStand(ground, out _)) return;
            }

            _readyForPlayer = true;
            EnablePlayer();
        }

        private void OnEnable(){
            _body = GetComponent<PlayerBody>();
            _controllerManager = GetComponent<PlayerControllerManager>();
            _look = GetComponentInChildren<LookController>(true);
            _voxelEditor = GetComponent<VoxelEditor>();
            _postProcessHandler = GetComponent<VoxelPostProcessHandler>();
            _world = VoxelWorld.Instance;
        }

        /// <summary>
        ///     Freezes the player where it is (no input, no gravity, no move) until the ground under it is loaded and built
        ///     again, e.g. while the world is built anew at another draw distance, after
        ///     <see cref="VoxelWorld.Regenerate" /> or after a teleport. Then the player goes on from where it was; only
        ///     a body that is in something is set free (onto the ground or into the free room beside it), and a spectator
        ///     is never moved. A movement mode switched to while held applies on release
        ///     (<see cref="PlayerControllerManager.RequestedMode" />).
        /// </summary>
        public void HoldUntilGrounded(){
            DisablePlayer();
            HeldFor = 0f; // also for one held already: this wait is a new one
            _holding = true;
        }

        /// <summary>Where the player is and how it moves, or will move once it is let go.</summary>
        public PlayerPose Pose => new(){
            Feet = _body.Feet,
            Yaw = transform.eulerAngles.y,
            Pitch = _look ? _look.Pitch : 0f,
            Mode = _controllerManager.RequestedMode
        };

        /// <summary>
        ///     Puts the player back into a pose it had, held until the ground is there (<see cref="HoldUntilGrounded" />). Call it
        ///     before the world's Start, so that the world loads around this place at once.
        /// </summary>
        public void Resume(in PlayerPose pose){
            HoldUntilGrounded();
            _readyForPlayer = true; // the way a new player is set down is over
            transform.rotation = Quaternion.Euler(0f, pose.Yaw, 0f);
            if (_look) _look.SetPitch(pose.Pitch);
            _body.MoveFeetTo(pose.Feet);
            _controllerManager.SwitchMovementMode(pose.Mode);
        }

        /// <summary>The place a new player is set down at, on the ground under it. Call it before the world's Start.</summary>
        public void StartAt(Vector3 feet, float yaw){
            transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            _body.MoveFeetTo(feet);
        }

        private void OnDrawDistanceChanged(int drawDistance){
            HoldUntilGrounded();
        }

        private void TryReleaseHold(){
            if (!Spectating) _body.Fit();
            Vector3 at = _body.Feet;
            if (!TryStand(at, out Vector3 ground)) return;
            // over its ground it falls from where it is; in something it goes to the free room
            bool free = Mathf.Abs(ground.x - at.x) + Mathf.Abs(ground.z - at.z) < VoxelBoxMover.Tolerance && ground.y <= at.y;
            if (!free && !Spectating) _body.MoveFeetTo(ground);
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

        /// <summary>False while the player is held, e.g. after a teleport until the ground is back.</summary>
        public bool PlayerEnabled => _playerEnabled;

        private const float LongestFrame = 0.5f; // seconds

        /// <summary>
        ///     How long the player has been held, in seconds. A frame counts as half a second at most: in one long frame, as
        ///     the first ones may be, the world had no more turns than in a short one, so it says nothing about the wait.
        /// </summary>
        public float HeldFor{ get; private set; }

        /// <summary>
        ///     The ground will not come: the one a held player waits for, or the one a free player stands still in, because its
        ///     chunk was given up under it.
        /// </summary>
        public bool GroundFailed{
            get{
                if (!_world || (_playerEnabled && Spectating)) return false;
                Vector3 feet = _body.Feet;
                float reach = _body.halfWidth - VoxelBoxMover.Tolerance; // all the columns TryStand waits for
                for (int corner = 0; corner < 4; corner++){
                    int3 column = new((int)math.floor(feet.x + ((corner & 1) == 0 ? -reach : reach)), 0,
                        (int)math.floor(feet.z + ((corner & 2) == 0 ? -reach : reach)));
                    if (_playerEnabled ? _world.IsLeftOut(column) : _world.CouldNotLoad(column)) return true;
                }

                return false;
            }
        }

        public void DisablePlayer(){
            if (!_playerEnabled) return;
            _playerEnabled = false;
            HeldFor = 0f;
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
    }
}
