using System;
using System.Collections.Generic;
using Engine.Scripts.WorldGen;
using Engine.Scripts.WorldGen.Settings;

namespace Saves{
    /// <summary>
    ///     What the player should know before a saved world is played with this version of the game. Nothing in here keeps the world
    ///     from being opened; that is what <see cref="WorldNotOpenedException" /> is for.
    /// </summary>
    public sealed class WorldCheck{
        /// <summary>Full names of blocks the world had and this version does not have (DEC-1352); empty for none.</summary>
        public IReadOnlyList<string> MissingVoxels{ get; private set; } = Array.Empty<string>();

        /// <summary>Another generator or other settings than the last time: new land will look different from the land around it (DEC-1353).</summary>
        public bool GeneratorChanged{ get; private set; }

        public bool Anything => MissingVoxels.Count > 0 || GeneratorChanged;

        private static WorldGenSettings _hashed;
        private static string _hash; // takes a text of about 1 MB, so once per run

        /// <param name="session">Held, with its blocks opened.</param>
        /// <param name="settings">What the game scene will generate with.</param>
        internal static WorldCheck Of(WorldSession session, WorldGenSettings settings){
            WorldCheck check = new();
            if (session.Blocks != null) check.MissingVoxels = session.Blocks.FindMissingVoxels();
            check.GeneratorChanged = Changed(session.World.generator, WorldGenerators.DensityVersion, Hash(settings));
            return check;
        }

        /// <summary><see cref="GeneratorChanged" /> for a row of the list. The first call takes a moment.</summary>
        internal static bool IsOlder(WorldEntry world, WorldGenSettings settings){
            return world.Generator is{ } last && Changed(last, WorldGenerators.DensityVersion, Hash(settings));
        }

        private static string Hash(WorldGenSettings settings){
            if (_hashed == settings && _hash != null) return _hash;
            _hash = settings.SettingsHash();
            _hashed = settings;
            return _hash;
        }

        /// <summary>A world that was made and never played has no stamp yet, and no land either.</summary>
        internal static bool Changed(in WorldFile.GeneratorStamp last, int version, string hash){
            return !string.IsNullOrEmpty(last.settingsHash) && (last.generatorVersion != version || last.settingsHash != hash);
        }

        /// <summary>Whether <paramref name="seen" />, which the player has agreed to, has everything of this one.</summary>
        internal bool IsCoveredBy(WorldCheck seen){
            if (!Anything) return true;
            if (seen == null || (GeneratorChanged && !seen.GeneratorChanged)) return false;
            HashSet<string> known = new(seen.MissingVoxels);
            foreach (string name in MissingVoxels)
                if (!known.Contains(name)) return false;
            return true;
        }
    }
}
