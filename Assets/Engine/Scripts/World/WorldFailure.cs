using System;
using Engine.Scripts.Utils.Logger;

namespace Engine.Scripts.World{
    /// <summary>
    ///     Whether the world could not be built, at the start of the scene or again at another draw distance. Then there is no
    ///     world, its object is switched off, and the game can only say so (the HUD does). Forgotten when a scene starts again.
    /// </summary>
    public static class WorldFailure{
        /// <summary>What went wrong, the message of the first error; null while all is well.</summary>
        public static string Reason{ get; private set; }

        public static bool Happened => Reason != null;

        /// <summary>Logs the error in full and keeps the first one for the game.</summary>
        internal static void Report<T>(Exception error){
            VoxelEngineLogger.Error<T>($"The world could not be built: {error}");
            Reason ??= error.Message;
        }

        internal static void Clear(){
            Reason = null;
        }
    }
}
