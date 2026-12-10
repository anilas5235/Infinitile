using System.Collections.Generic;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Noise;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>
    ///     The console's view of the running <see cref="VoxelWorld" /> and the voxel registry: the base voxels by full
    ///     id (turned variants are placed from their base), reading and setting voxels, locating places, what the
    ///     generator put in a column, and building the world again.
    /// </summary>
    public sealed class VoxelWorldCommands : ICommandWorld, ICommandLocator, ICommandWorldInfo, ICommandWorldControl{
        private int _indexedCount = -1;
        private VoxelNameIndex _voxels = new(System.Array.Empty<(ushort, string)>());

        /// <summary>Built anew when the registry's base voxel count changes (it fills in the DataImporter's Awake).</summary>
        public VoxelNameIndex Voxels{
            get{
                VoxelRegistry registry = DataImporter.Instance ? DataImporter.Instance.VoxelRegistry : null;
                int count = registry?.BaseCount ?? 0;
                if (count != _indexedCount){
                    _indexedCount = count;
                    _voxels = new VoxelNameIndex(BaseVoxels(registry));
                }

                return _voxels;
            }
        }

        public int Height => VoxelConstants.ChunkHeight;

        public bool IsLoaded(Vector3Int position){
            VoxelWorld world = VoxelWorld.Instance;
            return world && world.IsChunkLoaded(new int3(position.x, position.y, position.z));
        }

        public bool SetVoxel(ushort id, Vector3Int position){
            VoxelWorld world = VoxelWorld.Instance;
            return world && world.SetVoxel(id, position);
        }

        public bool TryGetVoxel(Vector3Int position, out ushort id){
            id = 0;
            VoxelWorld world = VoxelWorld.Instance;
            return world && world.TryGetVoxel(new int3(position.x, position.y, position.z), out id);
        }

        public int SetVoxels(IReadOnlyList<VoxelWrite> writes){
            VoxelWorld world = VoxelWorld.Instance;
            if (!world || writes == null) return 0;
            List<(int3, ushort)> cells = new(writes.Count);
            foreach (VoxelWrite write in writes)
                cells.Add((new int3(write.Position.x, write.Position.y, write.Position.z), write.Id));
            return world.SetVoxels(cells);
        }

        /// <summary>Reused by <see cref="ReadColumn" /> and <see cref="WriteColumns" />, which run every frame while an edit runs.</summary>
        private readonly List<(int3 bottom, int height, ushort id)> _runs = new(), _changed = new();

        public bool ReadColumn(Vector3Int bottom, int height, List<VoxelRun> into){
            VoxelWorld world = VoxelWorld.Instance;
            _runs.Clear();
            if (!world || !world.ReadColumn(ToInt3(bottom), height, _runs)) return false;
            foreach ((int3 b, int h, ushort id) in _runs) into.Add(new VoxelRun(new Vector3Int(b.x, b.y, b.z), h, id));
            return true;
        }

        public int WriteColumns(IReadOnlyList<VoxelRun> runs, List<VoxelRun> changed, out int missed){
            missed = 0;
            VoxelWorld world = VoxelWorld.Instance;
            if (!world){
                foreach (VoxelRun run in runs) missed += run.Height;
                return 0;
            }

            _runs.Clear();
            foreach (VoxelRun run in runs) _runs.Add((ToInt3(run.Bottom), run.Height, run.Id));
            _changed.Clear();
            int set = world.WriteColumns(_runs, _changed, out missed);
            foreach ((int3 b, int h, ushort id) in _changed) changed.Add(new VoxelRun(new Vector3Int(b.x, b.y, b.z), h, id));
            return set;
        }

        private static int3 ToInt3(Vector3Int v){
            return new int3(v.x, v.y, v.z);
        }

        public void RefreshVoxels(Vector3Int min, Vector3Int max){
            VoxelWorld world = VoxelWorld.Instance;
            if (world) world.RefreshVoxels(new int3(min.x, min.y, min.z), new int3(max.x, max.y, max.z));
        }

        // ── Locate ───────────────────────────────────────────────────────────

        public IReadOnlyList<string> LocateTargets{
            get{
                VoxelWorld world = VoxelWorld.Instance;
                return world ? world.LocateTargets : System.Array.Empty<string>();
            }
        }

        public bool Locate(string target, Vector3 from, out Vector3Int position, out string error){
            VoxelWorld world = VoxelWorld.Instance;
            if (world) return world.TryLocate(target, from, out position, out error);
            position = default;
            error = "There is no world.";
            return false;
        }

        public bool Locate(string target, Vector3 from, int count, List<Vector3Int> into, out string error){
            VoxelWorld world = VoxelWorld.Instance;
            if (world) return world.TryLocate(target, from, count, into, out error);
            error = "There is no world.";
            return false;
        }

        // ── Info ─────────────────────────────────────────────────────────────

        public int Seed{
            get{
                VoxelWorld world = VoxelWorld.Instance;
                return world ? world.Settings.Seed : 0;
            }
        }

        public bool TryGetColumn(int x, int z, out CommandColumnInfo info){
            info = new CommandColumnInfo{ Top = -1 };
            VoxelWorld world = VoxelWorld.Instance;
            if (!world || !world.TrySampleColumn(x, z, out ColumnSample sample)) return false;
            WorldFields f = sample.Fields;
            info.Biome = world.BiomeName(sample.HardBiome);
            info.Top = sample.ColumnHeight;
            info.Climate = new[]{ f.T, f.F, f.C, f.E, f.W };
            if (world.TryGetProvince(x, z, out string province)) info.Province = province;
            return true;
        }

        // ── Control ──────────────────────────────────────────────────────────

        public int DrawDistance{
            get{
                VoxelWorld world = VoxelWorld.Instance;
                return world ? world.DrawDistance : 0;
            }
        }

        public int MinDrawDistance => VoxelWorld.MinDrawDistance;
        public int MaxDrawDistance => VoxelWorld.MaxDrawDistance;

        public bool SetDrawDistance(int chunks){
            VoxelWorld world = VoxelWorld.Instance;
            return world && world.ChangeDrawDistance(chunks);
        }

        public bool Regenerate(){
            VoxelWorld world = VoxelWorld.Instance;
            if (!world) return false;
            world.Regenerate();
            return true;
        }

        /// <summary>The base voxels plus the height variants of layered voxels (std:SnowLayer#2 … #7).</summary>
        private static IEnumerable<(ushort, string)> BaseVoxels(VoxelRegistry registry){
            if (registry == null) yield break;
            foreach (KeyValuePair<ushort, FixedString32Bytes> entry in registry.GetAllEntries())
                if (entry.Key < registry.BaseCount || registry.LayersOf(entry.Key) > 1)
                    yield return (entry.Key, entry.Value.ToString());
        }
    }
}
