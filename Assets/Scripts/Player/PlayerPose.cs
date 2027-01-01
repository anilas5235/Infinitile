using UnityEngine;

namespace Player{
    /// <summary>Where the player is, where it looks and how it moves: what a saved world remembers of it.</summary>
    public struct PlayerPose{
        /// <summary>The middle of the body's underside.</summary>
        public Vector3 Feet;

        /// <summary>In degrees: the turn of the body, and how far the view is tilted down.</summary>
        public float Yaw, Pitch;

        public PlayerControllerManager.MovementMode Mode;
    }
}
