using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Unity.Collections;
using UnityEngine;

namespace Engine.Scripts.VoxelConfig{
    /// <summary>
    ///     The voxel packages in the order they are registered in, which the ids of voxels and biomes follow (AD-468): the game's
    ///     own first, then by prefix. Unity does not promise an order for what it finds, and the same packages have to give the
    ///     same ids on every start and every machine.
    /// </summary>
    internal static class VoxelPackages{
        /// <summary>The prefix of the game's own package.</summary>
        internal const string Standard = "std";

        /// <summary>Every package there is, in no order.</summary>
        internal static VoxelDataPackage[] All(){
            return Resources.LoadAll<VoxelDataPackage>("VoxelDataPackages");
        }

        /// <summary>Every package that can be used, in order.</summary>
        internal static List<(FixedString32Bytes prefix, VoxelDataPackage package)> Find(){
            return InOrder(All());
        }

        /// <summary>
        ///     The packages that can be used. One without a prefix, with one that is too long, or with one another package has is left
        ///     out with a message; of two with the same prefix the one whose asset's name comes first stays.
        /// </summary>
        internal static List<(FixedString32Bytes prefix, VoxelDataPackage package)> InOrder(IEnumerable<VoxelDataPackage> found){
            List<(FixedString32Bytes prefix, VoxelDataPackage package)> packages = new();
            string last = null;
            foreach (VoxelDataPackage package in found.Where(package => package)
                         .OrderBy(package => package.packagePrefix == Standard ? 0 : 1)
                         .ThenBy(package => package.packagePrefix, StringComparer.Ordinal)
                         .ThenBy(package => package.name, StringComparer.Ordinal)){
                if (!VoxelNames.TryMake(package.packagePrefix, out FixedString32Bytes prefix)){
                    VoxelEngineLogger.Error<DataImporter>($"VoxelDataPackage prefix '{package.packagePrefix}' exceeds the maximum length of {VoxelNames.MaxBytes} bytes. Package will be ignored.");
                    continue;
                }

                if (prefix.IsEmpty){
                    VoxelEngineLogger.Warn<DataImporter>("VoxelDataPackage prefix is empty. Package will be ignored.");
                    continue;
                }

                if (package.packagePrefix == last){
                    VoxelEngineLogger.Error<DataImporter>($"The VoxelDataPackages '{packages[^1].package.name}' and '{package.name}' have the same prefix '{prefix}'. '{package.name}' will be ignored; give it a prefix of its own.");
                    continue;
                }

                last = package.packagePrefix;
                packages.Add((prefix, package));
            }

            return packages;
        }
    }
}
