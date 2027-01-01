using System;
using Engine.Scripts.Utils.Collections;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.WorldGen.Caves;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Data{
    /// <summary>
    ///     In-memory representation of a chunk with run-length compressed voxel and light data.
    /// </summary>
    [BurstCompile]
    public class Chunk : IDisposable{
        public ChunkLightData LightData;

        public ChunkVoxelData VoxelData;

        /// <summary>When the <see cref="ChunkVoxelData.Links" /> count; the chunk manager keeps it.</summary>
        internal readonly ChunkViewLinks ViewLinks = new();

        /// <summary>
        ///     Per partition the sides, a bit each in the order of <c>FaceDirections</c>, over which an edit changed the faces of both
        ///     partitions since they were last built; the chunk manager keeps it (<c>ChunkManager.SwapSides</c>).
        /// </summary>
        internal readonly byte[] SwapSides = new byte[PartitionsPerChunk];

        /// <summary>
        ///     Those of the <see cref="SwapSides" /> over which the partition there may not be drawn later than this one, or a face is
        ///     missing for that long. Over the others it may: then a face too many is there, hidden by the block of the old mesh.
        /// </summary>
        internal readonly byte[] SwapAfter = new byte[PartitionsPerChunk];

        /// <summary>
        ///     True once <see cref="LightData" /> holds the result of a light job (or later incremental
        ///     updates). Meshing waits until the chunk and its 8 neighbours are lit.
        /// </summary>
        public bool LightReady{ get; internal set; }

        /// <summary>True if the chunk was lit before and its light was invalidated (re-light needs a remesh).</summary>
        internal bool WasLit{ get; set; }

        /// <summary>
        ///     Constructs a new chunk with position and size; initializes data structure.
        /// </summary>
        public Chunk(int2 position){
            Position = position;
            VoxelData = default;
            LightData = new ChunkLightData(128);
        }

        /// <summary>An empty object for the manager's chunk pool; <see cref="Reinit" /> runs before use.</summary>
        internal Chunk(){
            VoxelData = default;
            LightData = default;
        }

        /// <summary>
        ///     World-space position (chunk origin coordinate).
        /// </summary>
        public int2 Position{ get; private set; }

        /// <summary>
        ///     Re-initialises a disposed chunk object the manager keeps for reuse, so loading a chunk does
        ///     not allocate a managed object. The caller assigns <see cref="VoxelData" />.
        /// </summary>
        internal void Reinit(int2 position){
            Position = position;
            VoxelData = default;
            LightData = new ChunkLightData(128);
            LightReady = false;
            WasLit = false;
            Array.Clear(SwapSides, 0, SwapSides.Length);
            Array.Clear(SwapAfter, 0, SwapAfter.Length);
        }

        public void Dispose(){
            VoxelData.Dispose();
            LightData.Dispose();
        }
    }

    /// <summary>
    ///     Allocator of the voxel and light lists of a chunk.
    /// </summary>
    internal static class ChunkLists{
        /// <summary>
        ///     <c>Persistent</c>, not <c>Domain</c>: the chunk and light jobs create and grow these lists on worker
        ///     threads, and Unity's bookkeeping for <c>Allocator.Domain</c> (<c>DomainUnloadAutoFree</c>) is not safe
        ///     against that. Its maintenance pass on the main thread edits the tracking lists without a lock while
        ///     workers push to them, so a pointer the engine has freed can stay tracked, and the next domain reload
        ///     frees it a second time: the Editor crashed there on a script reload after Play mode. Persistent
        ///     memory is not tracked. It is also not freed at a domain reload, so every list needs an owner that
        ///     disposes it: its <see cref="Chunk" />, or the scheduler whose result map still holds it.
        /// </summary>
        internal const Allocator Allocator = Unity.Collections.Allocator.Persistent;
    }

    /// <summary>
    ///     Light of a whole chunk, one 16-bit value per voxel (sky(4) | R(4) | G(4) | B(4), see
    ///     <see cref="VoxelLight" />), stored as an interval list in the same Flatten order as
    ///     <see cref="ChunkVoxelData" /> so the GPU upload reuses the voxel-data path. A new chunk is dark until
    ///     its light job has run.
    /// </summary>
    [BurstCompile]
    public struct ChunkLightData : IDisposable{
        internal UnsafeIntervalList<ushort> Data;

        public bool IsCreated => Data.Length > 0;

        /// <summary>Creates a dark chunk (all light 0).</summary>
        public ChunkLightData(int initCapacity){
            Data = new UnsafeIntervalList<ushort>(initCapacity, ChunkLists.Allocator);
            Data.AddInterval(0, VoxelsPerChunk);
        }

        /// <summary>Creates an empty list that the caller fills with <see cref="AddLights" /> (light job output).</summary>
        internal static ChunkLightData CreateEmpty(int initCapacity){
            return new ChunkLightData{ Data = new UnsafeIntervalList<ushort>(initCapacity, ChunkLists.Allocator) };
        }

        public UnsafeIntervalList<ushort> GetData(){
            return Data;
        }

        /// <summary>
        ///     Adds a run of identical light values (during the light job).
        /// </summary>
        public void AddLights(ushort light, int count){
            Data.AddInterval(light, count);
        }

        /// <summary>
        ///     Sets the light of a chunk-local voxel; returns true if it changed.
        /// </summary>
        public bool SetLight(int3 pos, ushort light){
            return Data.Set(ChunkSize.Flatten(pos), light);
        }

        /// <summary>
        ///     Reads the light of a chunk-local voxel.
        /// </summary>
        public ushort GetLight(int3 pos){
            return Data.Get(ChunkSize.Flatten(pos));
        }

        /// <summary>
        ///     Disposes native resources.
        /// </summary>
        public void Dispose(){
            Data.Dispose();
        }
    }

    [BurstCompile]
    public struct ChunkVoxelData : IDisposable{
        private const uint AllPartitions = (1u << PartitionsPerChunk) - 1;

        internal UnsafeIntervalList<ushort> Data;

        /// <summary>
        ///     Bit p is set when partition p of the chunk (its layers p x 32 to p x 32 + 31) may hold a voxel that
        ///     is not air. A partition whose bit is clear holds only air: it has no geometry, so
        ///     the mesh stage does not build it. The bit is set when a voxel is added or placed and never cleared;
        ///     a partition that edits emptied again is still built (to an empty mesh).
        /// </summary>
        internal uint OccupiedPartitions;

        /// <summary>
        ///     Hard biome of every column (index into the active biome set), ChunkWidth x ChunkDepth bytes in column
        ///     order (<c>z + x * ChunkDepth</c>), written by the chunk job; the water's biome colour reads it
        ///     (<c>BiomeTintMap</c>, underwater fog). Not created for data that did not come from the generator.
        /// </summary>
        internal UnsafeList<byte> Biomes;

        /// <summary>True when <see cref="Biomes" /> holds the column biomes.</summary>
        public bool HasBiomes => Biomes.IsCreated && Biomes.Length == ChunkWidth * ChunkDepth;

        /// <summary>Hard biome of the chunk-local column (<paramref name="x" />, <paramref name="z" />); 0 without biomes.</summary>
        public byte GetBiome(int x, int z){
            return HasBiomes ? Biomes[z + x * ChunkDepth] : (byte)0;
        }

        /// <summary>Allocates <see cref="Biomes" /> (all 0); the chunk job fills it.</summary>
        internal void CreateBiomes(){
            if (Biomes.IsCreated) return;
            Biomes = new UnsafeList<byte>(ChunkWidth * ChunkDepth, ChunkLists.Allocator);
            Biomes.Resize(ChunkWidth * ChunkDepth, NativeArrayOptions.ClearMemory);
        }

        /// <summary>
        ///     Surface-source biome of every column (DistanceBlend's pick, WorldGen v2 §12), same order as
        ///     <see cref="Biomes" />: the grass and plant tints read it, so the colour changes on the same wavy line as the
        ///     material (DEC-194). The chunk job writes it; without it the tints read <see cref="Biomes" />.
        /// </summary>
        internal UnsafeList<byte> SurfaceBiomes;

        /// <summary>True when <see cref="SurfaceBiomes" /> holds the column surface biomes.</summary>
        public bool HasSurfaceBiomes => SurfaceBiomes.IsCreated && SurfaceBiomes.Length == ChunkWidth * ChunkDepth;

        /// <summary>Surface-source biome of the chunk-local column, or its hard biome when the chunk has none.</summary>
        public byte GetSurfaceBiome(int x, int z){
            return HasSurfaceBiomes ? SurfaceBiomes[z + x * ChunkDepth] : GetBiome(x, z);
        }

        /// <summary>Allocates <see cref="SurfaceBiomes" /> (all 0); the chunk job fills it.</summary>
        internal void CreateSurfaceBiomes(){
            if (SurfaceBiomes.IsCreated) return;
            SurfaceBiomes = new UnsafeList<byte>(ChunkWidth * ChunkDepth, ChunkLists.Allocator);
            SurfaceBiomes.Resize(ChunkWidth * ChunkDepth, NativeArrayOptions.ClearMemory);
        }

        /// <summary>
        ///     Cave biome of every 8 × 8 × 8 cell up to the generation top (<see cref="CaveBiomes.Index" />, WorldGen v2
        ///     §10.19), derived from the seed and never saved. Not created for a chunk whose cells are all stone.
        /// </summary>
        internal UnsafeList<byte> CaveBiomeCells;

        /// <summary>True when the chunk has a cell that is not stone.</summary>
        public bool HasCaveBiomes => CaveBiomeCells.IsCreated && CaveBiomeCells.Length == CaveBiomes.Cells;

        /// <summary>Cave biome of the cell that holds the chunk-local voxel (<paramref name="x" />, <paramref name="y" />, <paramref name="z" />).</summary>
        public CaveBiome GetCaveBiome(int x, int y, int z){
            int cy = y / CaveBiomes.Cell;
            return HasCaveBiomes && y >= 0 && cy < CaveBiomes.CellsY
                ? (CaveBiome)CaveBiomeCells[CaveBiomes.Index(x / CaveBiomes.Cell, cy, z / CaveBiomes.Cell)]
                : CaveBiome.Stone;
        }

        /// <summary>Keeps <paramref name="cells" /> when one of them is not stone; the chunk job calls it once.</summary>
        internal void SetCaveBiomes(NativeArray<byte> cells){
            bool any = false;
            for (int i = 0; i < cells.Length && !any; i++) any = cells[i] != 0;
            if (!any || CaveBiomeCells.IsCreated) return;
            CaveBiomeCells = new UnsafeList<byte>(cells.Length, ChunkLists.Allocator);
            CaveBiomeCells.Resize(cells.Length);
            for (int i = 0; i < cells.Length; i++) CaveBiomeCells[i] = cells[i];
        }

        /// <summary>
        ///     The joined sides of every partition (<see cref="PartitionLinks" />), bottom first, made from the voxels by the
        ///     chunk job. Not created for data the chunk job did not write.
        /// </summary>
        internal UnsafeList<ulong> Links;

        /// <summary>Makes <see cref="Links" /> from the voxels as they are; nothing without a table.</summary>
        internal void CreateLinks(in VoxelViewTable table){
            if (Links.IsCreated || !table.IsCreated) return;
            Links = new UnsafeList<ulong>(PartitionsPerChunk, ChunkLists.Allocator);
            Links.Resize(PartitionsPerChunk);
            PartitionLinks.OfChunk(Data, table, Links);
        }

        /// <summary>True when partition <paramref name="partitionY" /> may hold a voxel that is not air.</summary>
        public bool PartitionHasVoxels(int partitionY){
            return (uint)partitionY < PartitionsPerChunk && (OccupiedPartitions & (1u << partitionY)) != 0;
        }

        public UnsafeIntervalList<ushort> GetData(){
            return Data;
        }

        public ChunkVoxelData(int initCapacity){
            Data = new UnsafeIntervalList<ushort>(initCapacity, ChunkLists.Allocator);
            OccupiedPartitions = 0;
            Biomes = default;
            SurfaceBiomes = default;
            CaveBiomeCells = default;
            Links = default;
        }

        /// <summary>A copy of the voxels and biomes as they are, without the <see cref="Links" />; the caller disposes it.</summary>
        internal readonly ChunkVoxelData CloneVoxels(){
            return new ChunkVoxelData{
                Data = Data.Clone(ChunkLists.Allocator), OccupiedPartitions = OccupiedPartitions,
                Biomes = Clone(Biomes), SurfaceBiomes = Clone(SurfaceBiomes), CaveBiomeCells = Clone(CaveBiomeCells)
            };
        }

        private static UnsafeList<byte> Clone(in UnsafeList<byte> from){
            if (!from.IsCreated) return default;
            UnsafeList<byte> copy = new(from.Length, ChunkLists.Allocator);
            copy.AddRangeNoResize(from);
            return copy;
        }

        /// <summary>
        ///     Adds a run of identical voxels (during initialization / generation).
        /// </summary>
        public void AddVoxels(ushort voxelId, int count){
            if (voxelId != 0 && count > 0) MarkOccupied(Data.Length, count);
            Data.AddInterval(voxelId, count);
        }

        /// <summary>
        ///     Sets the bits of the partitions a run of <paramref name="count" /> voxels from flat index
        ///     <paramref name="start" /> touches. The height is the innermost axis of the flat order, so a run is a
        ///     piece of one column, or it runs over the top of a column into the next ones.
        /// </summary>
        private void MarkOccupied(int start, int count){
            if (count >= ChunkHeight){
                OccupiedPartitions = AllPartitions;
                return;
            }

            int end = start + count - 1;
            int first = start % ChunkHeight / PartitionHeight;
            int last = end % ChunkHeight / PartitionHeight;
            uint fromFirst = AllPartitions & ~((1u << first) - 1);
            uint upToLast = (1u << (last + 1)) - 1;
            // In one column the run covers first..last; over a column border it covers first..top and bottom..last
            OccupiedPartitions |= start / ChunkHeight == end / ChunkHeight ? fromFirst & upToLast : fromFirst | upToLast;
        }

        /// <summary>
        ///     Sets voxel by int3 position; returns true if it changed.
        /// </summary>
        public bool SetVoxel(int3 pos, ushort voxelId){
            bool result = Data.Set(GetIndex(pos), voxelId);
            if (voxelId != 0) OccupiedPartitions |= 1u << (pos.y / PartitionHeight);
            return result;
        }

        /// <summary>
        ///     Sets <paramref name="height" /> voxels of one column, from <paramref name="bottom" /> upwards, to one voxel
        ///     (in the stored order a column is one range).
        /// </summary>
        public void SetColumn(int3 bottom, int height, ushort voxelId){
            int start = GetIndex(bottom);
            Data.SetRange(start, height, voxelId);
            if (voxelId != 0) MarkOccupied(start, height);
        }

        /// <summary>
        ///     The voxel at <paramref name="pos" /> and how many cells upwards in its column (from it, at least 1) hold
        ///     the same voxel, up to <paramref name="limit" />.
        /// </summary>
        public int RunUp(int3 pos, int limit, out ushort voxelId){
            int start = GetIndex(pos);
            return math.min(Data.RunEnd(start, out voxelId) - start, limit);
        }

        /// <summary>
        ///     The highest cell of the chunk-local column (<paramref name="x" />, <paramref name="z" />) whose voxel counts; -1
        ///     without one. <paramref name="counts" /> gets the voxel and the other voxel its run lies on (0 for air or none).
        /// </summary>
        internal int TopOf(int x, int z, Func<ushort, ushort, bool> counts){
            int top = -1;
            ushort below = 0;
            for (int y = 0; y < ChunkHeight;){
                int height = RunUp(new int3(x, y, z), ChunkHeight - y, out ushort id);
                if (id != 0 && counts(id, below)) top = y + height - 1;
                below = id;
                y += height;
            }

            return top;
        }

        /// <summary>
        ///     Reads voxel at int3 position.
        /// </summary>
        public ushort GetVoxel(int3 pos){
            return Data.Get(GetIndex(pos));
        }

        /// <summary>
        ///     Disposes native resources.
        /// </summary>
        public void Dispose(){
            Data.Dispose();
            if (Biomes.IsCreated) Biomes.Dispose();
            if (SurfaceBiomes.IsCreated) SurfaceBiomes.Dispose();
            if (CaveBiomeCells.IsCreated) CaveBiomeCells.Dispose();
            if (Links.IsCreated) Links.Dispose();
        }

        private static int GetIndex(in int3 pos){
            return ChunkSize.Flatten(pos);
        }
    }
}
