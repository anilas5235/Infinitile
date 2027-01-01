using System;
using System.Collections.Generic;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig.Registry;
using Unity.Collections;
using UnityEngine;

namespace Engine.Scripts.World.Saves{
    /// <summary>
    ///     The names voxels had in earlier versions, from <c>Resources/voxel-renames.json</c>: a voxel whose asset gets another
    ///     name goes in there, or saved worlds show a stand-in where it was.
    /// </summary>
    internal static class VoxelRenames{
        [Serializable]
        private sealed class Table{
            public Rename[] renames = Array.Empty<Rename>();
        }

        [Serializable]
        private struct Rename{
            public string from, to;
        }

        private static (FixedString32Bytes from, FixedString32Bytes to)[] _all;

        /// <summary>Old and new full names, <c>package:Name</c>.</summary>
        internal static IReadOnlyList<(FixedString32Bytes from, FixedString32Bytes to)> All => _all ??= Parse(Resources.Load<TextAsset>("voxel-renames")?.text);

        internal static (FixedString32Bytes from, FixedString32Bytes to)[] Parse(string json){
            List<(FixedString32Bytes, FixedString32Bytes)> all = new();
            if (!string.IsNullOrEmpty(json))
                foreach (Rename rename in JsonUtility.FromJson<Table>(json).renames)
                    if (VoxelNames.TryMake(rename.from, out FixedString32Bytes from) && VoxelNames.TryMake(rename.to, out FixedString32Bytes to) && !from.IsEmpty && !to.IsEmpty)
                        all.Add((from, to));
                    else VoxelEngineLogger.Error<ChunkNames>($"The renamed voxel '{rename.from}' to '{rename.to}' is no pair of names");
            return all.ToArray();
        }

        /// <summary>Tests only: other names until null is set.</summary>
        internal static (FixedString32Bytes from, FixedString32Bytes to)[] ForTests{
            set => _all = value;
        }
    }
}
