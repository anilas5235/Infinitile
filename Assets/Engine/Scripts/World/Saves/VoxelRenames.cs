using System;
using System.Collections.Generic;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig.Registry;
using Unity.Collections;
using UnityEngine;

namespace Engine.Scripts.World.Saves{
    /// <summary>
    ///     The names voxels had in earlier versions, from <c>Resources/voxel-renames.json</c>: a voxel whose asset gets another
    ///     name goes in there, at the end, or saved worlds show a stand-in where it was. The order tells what a name stood for at
    ///     the time: after A to B and B to C, an old A is a C.
    /// </summary>
    public static class VoxelRenames{
        [Serializable]
        private sealed class Table{
            public Rename[] renames = Array.Empty<Rename>();
        }

        [Serializable]
        private struct Rename{
            public string from, to;
        }

        private static (FixedString32Bytes from, FixedString32Bytes to)[] _all;

        /// <summary>Old full names, <c>package:Name</c>, and what each is called today.</summary>
        internal static IReadOnlyList<(FixedString32Bytes from, FixedString32Bytes to)> All => _all ??= Parse(Resources.Load<TextAsset>("voxel-renames")?.text);

        internal static (FixedString32Bytes from, FixedString32Bytes to)[] Parse(string json){
            List<(FixedString32Bytes, FixedString32Bytes)> all = new();
            if (!string.IsNullOrEmpty(json))
                foreach (Rename rename in JsonUtility.FromJson<Table>(json).renames)
                    if (VoxelNames.TryMake(rename.from, out FixedString32Bytes from) && VoxelNames.TryMake(rename.to, out FixedString32Bytes to) && !from.IsEmpty && !to.IsEmpty)
                        all.Add((from, to));
                    else VoxelEngineLogger.Error<ChunkNames>($"The renamed voxel '{rename.from}' to '{rename.to}' is no pair of names");
            // Only later lines carry a name on, so a name that came back ends where it is, and there is no circle
            for (int i = 0; i < all.Count; i++)
            for (int later = i + 1; later < all.Count; later++)
                if (all[later].Item1.Equals(all[i].Item2))
                    all[i] = (all[i].Item1, all[later].Item2);
            return all.ToArray();
        }

        /// <summary>What a voxel of an earlier version is called today; the name itself when it was never renamed.</summary>
        public static FixedString32Bytes Today(FixedString32Bytes name){
            foreach ((FixedString32Bytes from, FixedString32Bytes to) in All)
                if (from.Equals(name)) return to;
            return name;
        }

        /// <summary>Tests only: other names until null is set.</summary>
        internal static (FixedString32Bytes from, FixedString32Bytes to)[] ForTests{
            set => _all = value;
        }
    }
}
