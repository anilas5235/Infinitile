using UnityEngine;

namespace Engine.Scripts.Diagnostics{
    /// <summary>
    ///     When the parts of the last start of a world were done, in seconds since the program started. All of them run
    ///     in one frame, while the game scene wakes up; what comes after it a measurement can see from outside.
    /// </summary>
    public static class WorldStartTimes{
        /// <summary>The scene is read and its first object wakes up.</summary>
        public static double Begun{ get; private set; }

        /// <summary>The voxels and biomes are registered.</summary>
        public static double VoxelsRead{ get; private set; }

        /// <summary>The voxel textures and materials are ready to draw with.</summary>
        public static double TexturesMade{ get; private set; }

        /// <summary>The world stands with its generator, its stores and its renderer; no chunk is there yet.</summary>
        public static double WorldMade{ get; private set; }

        private static double Now => Time.realtimeSinceStartupAsDouble;

        internal static void Begin() => Begun = VoxelsRead = TexturesMade = WorldMade = Now;
        internal static void HasVoxels() => VoxelsRead = Now;
        internal static void HasTextures() => TexturesMade = Now;
        internal static void HasWorld() => WorldMade = Now;
    }
}
