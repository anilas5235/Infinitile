using Engine.Scripts.World;
using Engine.Scripts.WorldGen.Settings;

namespace Saves{
    /// <summary>
    ///     Opens a saved world for the game scene, which only takes it over (AD-472): the world is held, read and looked at while
    ///     the menu is still there to say what is wrong with it.
    /// </summary>
    internal static class WorldOpener{
        /// <summary>
        ///     Makes this world the next one to be played. Gives back what the player should know first, and lets the world go
        ///     again; null when nothing is left to ask. Throws a <see cref="WorldNotOpenedException" /> when it cannot be played.
        /// </summary>
        /// <param name="settings">What the game scene will generate with.</param>
        /// <param name="seen">What the player has agreed to already, null for nothing.</param>
        internal static WorldCheck Take(string folder, string name, WorldGenSettings settings, WorldCheck seen){
            try{
                return Take(WorldSession.OpenHeld(folder, name), settings, seen);
            }
            catch (WorldNotOpenedException e){
                WorldList.Remember(folder, e);
                throw;
            }
        }

        /// <summary>The same for a world that is held already, as a new one is.</summary>
        internal static WorldCheck Take(WorldSession session, WorldGenSettings settings, WorldCheck seen){
            try{
                session.OpenBlocks();
                WorldCheck check = WorldCheck.Of(session, settings);
                if (!check.IsCoveredBy(seen)){
                    session.Release();
                    return check;
                }

                WorldSession.Current = session;
                return null;
            }
            catch{
                session.Release();
                throw;
            }
        }

        /// <summary>A world that nothing remembers, where this run keeps none (<see cref="SaveFolder" />).</summary>
        internal static void TakeUnsaved(int seed){
            WorldSession.Current = null;
            VoxelWorld.RequestedWorld = new WorldDescription(seed);
        }
    }
}
