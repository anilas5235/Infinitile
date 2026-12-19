using System.Collections.Generic;
using Engine.Scripts.Commands;
using UnityEngine;

namespace Player{
    /// <summary>
    ///     The player for console commands: its feet position, teleporting, the view (eye, yaw, pitch), the movement
    ///     mode and the fly speed. A teleport or a new view keeps the movement mode; a walking player is held at the
    ///     target until the ground there is loaded (<see cref="PlayerManager.HoldUntilGrounded" />), so it does not
    ///     fall through ground that is not built yet.
    /// </summary>
    public sealed class PlayerCommands : ICommandPlayer, ICommandMovement, ICommandView{
        public const string Walk = "walk", Fly = "fly", Spectator = "spectator";

        private static readonly string[] ModeNames = { Walk, Fly, Spectator };

        private readonly CharacterController _body;
        private readonly Camera _camera;
        private readonly PlayerControllerManager _controllers;
        private readonly LookController _look;
        private readonly FlyController _fly;
        private readonly float _flySpeed, _spectatorSpeed;
        private readonly PlayerManager _manager;

        public PlayerCommands(PlayerManager manager){
            _manager = manager;
            _body = manager.GetComponent<CharacterController>();
            _controllers = manager.GetComponent<PlayerControllerManager>();
            _fly = manager.GetComponentInChildren<FlyController>(true);
            _look = manager.GetComponentInChildren<LookController>(true);
            _camera = manager.GetComponentInChildren<Camera>(true);
            if (_fly){
                _flySpeed = _fly.moveSpeed;
                _spectatorSpeed = _fly.spectatorSpeed;
            }
        }

        public Vector3 Position => _manager.transform.position + Vector3.up * FeetOffset;

        public void Teleport(Vector3 feet){
            MoveTo(feet - Vector3.up * FeetOffset);
        }

        /// <summary>Moves the player's position; a walking player then waits for the ground there.</summary>
        private void MoveTo(Vector3 position){
            // a character controller that is on puts the body back where it was; move it while it is off
            bool bodyOn = _body && _body.enabled;
            if (bodyOn) _body.enabled = false;
            _manager.transform.position = position;
            Physics.SyncTransforms();
            if (bodyOn) _body.enabled = true;

            if (_controllers && _controllers.RequestedMode == PlayerControllerManager.MovementMode.Walking)
                _manager.HoldUntilGrounded();
        }

        // ── View ─────────────────────────────────────────────────────────────

        public Vector3 Eye => _camera ? _camera.transform.position : _manager.transform.position;
        public float Yaw => _manager.transform.eulerAngles.y;
        public float Pitch => _look ? _look.Pitch : 0f;
        public float MaxPitch => _look ? _look.maxLookAngle : 90f;
        public Camera Camera => _camera;
        public bool Released => _manager.PlayerEnabled;

        public void SetView(Vector3 eye, float yaw, float pitch){
            Transform transform = _manager.transform;
            // yaw turns the player, pitch only the camera, so the eye's offset from the player follows the yaw alone
            transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            Vector3 offset = _camera ? _camera.transform.position - transform.position : Vector3.zero;
            MoveTo(eye - offset);
            if (_look) _look.SetPitch(pitch);
        }

        /// <summary>Height of the bottom of the body's capsule over the player's position.</summary>
        private float FeetOffset =>
            _body ? (_body.center.y - _body.height * 0.5f) * _manager.transform.lossyScale.y : 0f;

        // ── Movement ─────────────────────────────────────────────────────────

        public IReadOnlyList<string> Modes => ModeNames;

        public string Mode => !_controllers
            ? "none"
            : _controllers.RequestedMode switch{
                PlayerControllerManager.MovementMode.Walking => Walk,
                PlayerControllerManager.MovementMode.Flying => Fly,
                PlayerControllerManager.MovementMode.Spectator => Spectator,
                _ => "none"
            };

        public bool TrySetMode(string mode){
            if (!_controllers) return false;
            PlayerControllerManager.MovementMode? target = mode switch{
                Walk => PlayerControllerManager.MovementMode.Walking,
                Fly => PlayerControllerManager.MovementMode.Flying,
                Spectator => PlayerControllerManager.MovementMode.Spectator,
                _ => null
            };
            if (target == null) return false;
            // a player held until the ground is loaded takes the mode once it is released
            _controllers.SwitchMovementMode(target.Value);
            return true;
        }

        public float FlySpeed => _fly ? _fly.moveSpeed : 0f;
        public float SpectatorSpeed => _fly ? _fly.spectatorSpeed : 0f;

        public void SetSpeed(float blocksPerSecond){
            if (!_fly) return;
            _fly.moveSpeed = blocksPerSecond;
            _fly.spectatorSpeed = blocksPerSecond;
        }

        public void ResetSpeed(){
            if (!_fly) return;
            _fly.moveSpeed = _flySpeed;
            _fly.spectatorSpeed = _spectatorSpeed;
        }
    }
}
