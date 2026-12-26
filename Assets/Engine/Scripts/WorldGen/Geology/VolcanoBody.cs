using System;
using System.Collections.Generic;
using Engine.Scripts.WorldGen.Caves;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using VoxelAsset = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>The cone rock as the jobs read it (<see cref="VolcanoBodySettings" />); off without a rock or a registry.</summary>
    public struct VolcanoBodyConfig : IDisposable{
        public ushort Rock, FootRock, Obsidian, Sulfur, Ash;

        /// <summary>The colour springs' blocks (<see cref="ColourSprings" />); no Sinter: no springs. A missing floor, mat or Travertine falls back to Sinter.</summary>
        public ushort Sinter, SpringFloor, MatYellow, MatOrange, Travertine;

        /// <summary>The fields' dead fringe (<see cref="ColourSprings.Fringe" />): its bare ground (0: none) and its plants (0: none).</summary>
        public ushort DirtCoarse, DeadGrass, DeadBush, DryGrass;

        /// <summary>The crater rim's and the orange mat's slabs (DEC-850, DEC-862); 0: whole blocks there.</summary>
        public ushort TravertineSlab, MatOrangeSlab;

        /// <summary>
        ///     The lower slabs' in-water forms for the water floors' half-deep rings (DEC-853), the orange and Travertine ones for
        ///     the cascades' pools (DEC-865); 0: whole blocks there.
        /// </summary>
        public ushort MatYellowSlabWet, SpringFloorSlabWet, MatOrangeSlabWet, TravertineSlabWet;

        /// <summary>1 per voxel id the cone takes over: the rock hosts, the ores, veins and geodes, the strata rock. Ids past its end stay.</summary>
        [ReadOnly] public NativeArray<byte> Foreign;

        /// <summary>The deepslate ore an ore turns into inside the cone (DEC-566); 0: the cone rock. As long as <see cref="Foreign" />.</summary>
        [ReadOnly] public NativeArray<ushort> Deep;

        /// <summary>
        ///     1 per voxel id the cave dressing writes (its rows, swaps, pool and rim voxels): the cone takes these over too, under
        ///     its column's top voxel, so a cave inside the cone, its pipe, plug or dykes stays cone rock. Ids past its end stay.
        /// </summary>
        [ReadOnly] public NativeArray<byte> Dressed;

        public readonly bool IsCreated => Foreign.IsCreated;

        /// <summary>True when the cone rock is written.</summary>
        public readonly bool On => Rock != 0 && Foreign.IsCreated && Foreign.Length > 0;

        public static VolcanoBodyConfig Empty(Allocator allocator){
            return new VolcanoBodyConfig{
                Foreign = new NativeArray<byte>(0, allocator), Deep = new NativeArray<ushort>(0, allocator), Dressed = new NativeArray<byte>(0, allocator)
            };
        }

        /// <summary>
        ///     The cone rock of <paramref name="s" />, with the foreign rock from the built <paramref name="caves" /> and
        ///     <paramref name="strata" />; empty without a rock or without <paramref name="voxelId" />. What a cave carries of the
        ///     voxels of the surface <paramref name="dress" /> goes back to rock too, except its columnar basalt.
        /// </summary>
        public static VolcanoBodyConfig Create(VolcanoBodySettings s, in VolcanoDressConfig dress, in CaveConfig caves, in StrataConfig strata, Func<VoxelAsset, ushort> voxelId,
            Allocator allocator, NativeArray<VoxelConfig.Data.Generation.Biome.BiomeDef> biomes = default,
            Func<ushort, ushort> inLiquidOf = null){
            if (s == null || voxelId == null || !s.Rock) return Empty(allocator);
            ushort Id(VoxelAsset v){
                return v ? voxelId(v) : (ushort)0;
            }

            VolcanoBodyConfig c = new(){
                Rock = Id(s.Rock), FootRock = Id(s.FootRock), Obsidian = Id(s.Obsidian), Sulfur = Id(s.Sulfur), Ash = Id(s.Ash), Sinter = Id(s.Sinter),
                SpringFloor = Id(s.SpringFloor), MatYellow = Id(s.MatYellow), MatOrange = Id(s.MatOrange), Travertine = Id(s.Travertine),
                DirtCoarse = Id(s.DirtCoarse), DeadGrass = Id(s.DeadGrass), DeadBush = Id(s.DeadBush), DryGrass = Id(s.DryGrass)
            };
            if (c.Rock == 0) return Empty(allocator);
            if (c.FootRock == 0) c.FootRock = c.Rock;
            if (c.SpringFloor == 0) c.SpringFloor = c.Sinter;
            if (c.MatYellow == 0) c.MatYellow = c.Sinter;
            if (c.MatOrange == 0) c.MatOrange = c.Sinter;
            if (c.Travertine == 0) c.Travertine = c.Sinter;
            c.TravertineSlab = Id(s.TravertineSlab);
            c.MatOrangeSlab = Id(s.MatOrangeSlab);
            if (inLiquidOf != null){
                ushort Wet(VoxelAsset v){
                    ushort id = Id(v);
                    return id != 0 ? inLiquidOf(id) : (ushort)0;
                }

                c.MatYellowSlabWet = Wet(s.MatYellowSlab);
                c.SpringFloorSlabWet = Wet(s.SpringFloorSlab);
                c.MatOrangeSlabWet = Wet(s.MatOrangeSlab);
                c.TravertineSlabWet = Wet(s.TravertineSlab);
            }

            List<ushort> ids = new();
            if (caves.HostClass.IsCreated)
                for (int v = 1; v < caves.HostClass.Length; v++)
                    if (caves.HostClass[v] != 0) ids.Add((ushort)v);
            if (caves.Ores.IsCreated)
                foreach (OreRuleDef o in caves.Ores){
                    ids.Add(o.Ore);
                    ids.Add(o.DeepOre);
                }

            if (caves.LimeOre.IsCreated) ids.AddRange(caves.LimeOre);
            foreach (LargeVeinDef d in new[]{ caves.VeinPositive, caves.VeinNegative, caves.VeinThird }){
                ids.Add(d.Ore);
                ids.Add(d.DeepOre);
                ids.Add(d.Filler);
                ids.Add(d.Raw);
            }

            for (int i = 0; i < 4; i++) ids.Add(caves.GeodeCrystals[i]);
            ids.Add(caves.GeodeMiddle);
            ids.Add(caves.GeodeOuter);
            ids.Add(caves.DeepSlateVoxel);
            if (strata.Rules.IsCreated)
                foreach (StrataRuleDef r in strata.Rules) ids.Add(r.Voxel);
            if (strata.Bodies.IsCreated)
                foreach (StrataBodyDef d in strata.Bodies){
                    ids.Add(d.Voxel);
                    ids.Add(d.Halo);
                }

            if (strata.Ribbons.IsCreated)
                foreach (StrataRibbonDef r in strata.Ribbons) ids.Add(r.Voxel);
            // Each biome's own rock fill and its band palette (DEC-821: the Badlands' terracotta is no strata rule).
            if (biomes.IsCreated)
                foreach (VoxelConfig.Data.Generation.Biome.BiomeDef b in biomes){
                    ids.Add(b.stoneBlock);
                    ids.Add(b.strataBlock);
                    ids.Add(b.strataBlock1);
                    ids.Add(b.strataBlock2);
                    ids.Add(b.strataBlock3);
                }

            int length = 1;
            foreach (ushort id in ids) length = math.max(length, id + 1);
            byte[] table = new byte[length];
            foreach (ushort id in ids)
                if (id != 0) table[id] = 1;
            // The cone's own rock and nests are never foreign.
            foreach (ushort own in new[]{ c.Rock, c.FootRock, c.Obsidian, c.Sulfur, c.Ash })
                if (own < length) table[own] = 0;
            c.Foreign = new NativeArray<byte>(table, allocator);
            // The ores stay as their deepslate kind, which suits the dark rock; an ore without one becomes cone rock.
            ushort[] deep = new ushort[length];
            void Deepen(ushort ore, ushort deepOre){
                if (ore != 0 && deepOre != 0 && ore < length && deepOre < length){
                    deep[ore] = deepOre;
                    deep[deepOre] = deepOre;
                }
            }

            if (caves.Ores.IsCreated)
                foreach (OreRuleDef o in caves.Ores) Deepen(o.Ore, o.DeepOre);
            foreach (LargeVeinDef d in new[]{ caves.VeinPositive, caves.VeinNegative, caves.VeinThird }) Deepen(d.Ore, d.DeepOre);
            // A limestone version becomes the deepslate kind of its ore.
            if (caves.LimeOre.IsCreated)
                for (int ore = 0; ore < caves.LimeOre.Length && ore < length; ore++)
                    if (caves.LimeOre[ore] != 0 && caves.LimeOre[ore] < length && deep[ore] != 0) deep[caves.LimeOre[ore]] = deep[ore];
            c.Deep = new NativeArray<ushort>(deep, allocator);
            c.Dressed = DressedOf(caves, c, dress, allocator);
            return c;
        }

        private static NativeArray<byte> DressedOf(in CaveConfig caves, in VolcanoBodyConfig c, in VolcanoDressConfig dress, Allocator allocator){
            HashSet<ushort> ids = new();
            if (caves.Dressing){
                if (caves.DressRows.IsCreated)
                    foreach (CaveDressDef d in caves.DressRows) ids.Add(d.Voxel);
                if (caves.SwapRows.IsCreated)
                    foreach (CaveSwapDef d in caves.SwapRows) ids.Add(d.Voxel);
                ids.Add(caves.PoolClay);
                ids.Add(caves.PoolIce);
                ids.Add(caves.RimstoneVoxel);
                ids.Add(caves.SinterVoxel);
            }

            // The cone's own rock and nests are never taken. The volcanoes' dress comes after this pass, so what the caves have of its voxels goes too, except the columnar basalt.
            foreach (ushort own in new[]{ (ushort)0, c.Rock, c.FootRock, c.Obsidian, c.Sulfur, c.Ash, dress.Columns }) ids.Remove(own);
            int length = 0;
            foreach (ushort id in ids) length = math.max(length, id + 1);
            byte[] table = new byte[length];
            foreach (ushort id in ids) table[id] = 1;
            return new NativeArray<byte>(table, allocator);
        }

        public void Dispose(){
            if (Foreign.IsCreated) Foreign.Dispose();
            if (Deep.IsCreated) Deep.Dispose();
            if (Dressed.IsCreated) Dressed.Dispose();
        }
    }

    /// <summary>
    ///     The land volcanoes' cone rock (§10.18, DEC-558, DEC-559), after the ores and the ore-free skin: inside a volcano's
    ///     shape radius every foreign rock (<see cref="VolcanoBodyConfig.Foreign" />) from a little under the volcano's base
    ///     up to the top becomes the cone's rock, its foot rock on the outer flank, an ore its deepslate kind (DEC-566);
    ///     under the top voxel soil and sand go too; the top's dress, snow and fluids stay. Then small nests of obsidian,
    ///     sulfur and ash inside the cone, never at its surface. Everything
    ///     reads only the world position and the chunk's feature list, so chunks agree at their borders.
    /// </summary>
    public static unsafe class VolcanoBody{
        private const int N = DensityLayout.ChunkSize, H = ChunkHeight;

        /// <summary>The cone rock reaches this far under the volcano's base, × its weight (AD-216).</summary>
        public const float BodyDepth = 12f;

        /// <summary>
        ///     The cone rock reaches up to the cone's own height plus this margin (DEC-568), about the graph's smooth maximum of
        ///     cone and ground: ground standing higher inside the outline, a mountain spur, keeps its rock.
        /// </summary>
        public const int ConeMargin = 6;

        /// <summary>The highest y the cone rock of volcano <paramref name="f" /> takes at world column (<paramref name="x" />, <paramref name="z" />) (DEC-568).</summary>
        public static int Ceiling(in Feature f, float x, float z){
            float dx = x - f.Centre.x, dz = z - f.Centre.y;
            return (int)math.floor(VolcanoShapes.ConeHeight(f, dx, dz, math.sqrt(dx * dx + dz * dz), out _)) + ConeMargin;
        }

        /// <summary>The foot rock from r / R ≥ 0.7, the line moved by up to ±0.08 per column hash (AD-216).</summary>
        public const float FootFrom = .7f, FootJitter = .08f;

        /// <summary>
        ///     The nests (AD-217): one cell in <see cref="NestChance" /> of a 10-block grid holds a nest of radius 1…2, at
        ///     least <see cref="NestDepth" /> under its column's top. Sulfur under r / R 0.35 on an active or dormant cone,
        ///     obsidian under 0.55, ash anywhere.
        /// </summary>
        public const int NestCell = 10, NestDepth = 3;

        public const float NestChance = .4f, SulfurReach = .35f, SulfurShare = .2f, ObsidianReach = .55f, ObsidianShare = .5f;

        public static void Run(NativeArray<ushort> voxels, in WorldGenConfig cfg, int2 origin, ref DensityChunkBuffers b, int top){
            VolcanoBodyConfig body = cfg.VolcanoBody;
            if (b.FeatureNodes == 0 || !body.On) return;
            ushort* to = (ushort*)voxels.GetUnsafePtr();
            byte* foreign = (byte*)body.Foreign.GetUnsafeReadOnlyPtr();
            ushort* deep = (ushort*)body.Deep.GetUnsafeReadOnlyPtr();
            int length = body.Foreign.Length, upTo = math.min(top, H - 1);
            byte* dressed = body.Dressed.IsCreated ? (byte*)body.Dressed.GetUnsafeReadOnlyPtr() : null;
            int dressedLength = body.Dressed.IsCreated ? body.Dressed.Length : 0;
            byte* ground = cfg.PlantGround.IsCreated ? (byte*)cfg.PlantGround.GetUnsafeReadOnlyPtr() : null;
            int grounds = cfg.PlantGround.IsCreated ? cfg.PlantGround.Length : 0;
            short* from = stackalloc short[N * N], till = stackalloc short[N * N];
            int lo = H, hi = -1;
            for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++){
                int c = x * N + z;
                from[c] = -1;
                till[c] = -1;
                int wx = origin.x + x, wz = origin.y + z;
                if (!Dominant(ref b, wx, wz, out Feature f, out float r, out float w) || b.Heightmap[c] < 0) continue;
                int start = math.max(1, (int)math.floor(f.BaseY - BodyDepth * w) + 1);
                int end = math.min(upTo, Ceiling(f, wx, wz));
                if (start > end) continue;
                ushort rock = body.Rock;
                if (body.FootRock != body.Rock && r / f.ShapeRadius + FootJitter * (2f * Hash.Hash01(wx, wz, cfg.Seed, HashSalts.VolcanoBody) - 1f) >= FootFrom)
                    rock = body.FootRock;
                ushort* column = to + c * H;
                byte* solid = b.Solid + c * H;
                int surface = b.Heightmap[c];
                // Only terrain: a frozen lake's ice or an open voxel keeps its block. Under the column's top voxel the
                // soil and sand go too (no dirt band in the cone, DEC-558); the top keeps its dress.
                for (int y = start; y <= end; y++){
                    ushort v = column[y];
                    if (solid[y] == 0) continue;
                    bool take = v < length && foreign[v] != 0 || y < surface && v < dressedLength && dressed[v] != 0;
                    if (!take && y < surface && v < grounds){
                        byte g = ground[v];
                        take = g == (byte)VoxelPlantGround.Soil || g == (byte)VoxelPlantGround.Sand;
                    }

                    if (take) column[y] = v < length && deep[v] != 0 ? deep[v] : rock;
                }

                from[c] = (short)start;
                till[c] = (short)end;
                lo = math.min(lo, start);
                hi = math.max(hi, math.min(end, b.Heightmap[c]));
            }

            Underground(to, body, origin, ref b, upTo, ground, grounds);
            if (hi >= lo) Nests(to, body, cfg.Seed, origin, ref b, from, till, lo, hi - NestDepth);
            Plugs(to, body, origin, ref b, upTo, ground, grounds);
            Islands(to, body, origin, ref b, upTo, ground, grounds, cfg.IceVoxel);
        }

        /// <summary>The island rock reaches this far under the sea (DEC-537): the coasts are basalt.</summary>
        public const int IslandRoot = 24, IslandDress = 3;

        /// <summary>Under a sand top the rock turns to that sand this deep, so a beach's steps show sand faces, not basalt.</summary>
        public const int IslandSandKeep = 5;

        /// <summary>
        ///     The sea islands' bodies (DEC-537): on a shield or forested island, out to the lift's
        ///     end, the foreign rock from <see cref="IslandRoot" /> under the sea up to the top (on the sea floor up to
        ///     <see cref="IslandDress" /> under it) becomes the cone rock, ores included, so no strata band or ore shows in
        ///     their coasts; the soil and the sand stay, and the rock and other sand <see cref="IslandSandKeep" /> under a sand
        ///     top become that sand; an ice top stays. Guyots keep theirs.
        /// </summary>
        private static void Islands(ushort* to, in VolcanoBodyConfig body, int2 origin, ref DensityChunkBuffers b, int upTo, byte* ground, int grounds, ushort ice){
            byte* foreign = (byte*)body.Foreign.GetUnsafeReadOnlyPtr();
            int length = body.Foreign.Length, start = (int)IslandShapes.Sea - IslandRoot;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                byte shape = b.FeatureTypes[f.Type].Shape;
                if (f.ShapeRadius <= 0 || shape != (byte)FeatureShape.Hotspot || f.Variant == IslandShapes.Guyot) continue;
                float reach = IslandShapes.LiftEnd * f.ShapeRadius;
                if (f.Centre.x + reach < origin.x || f.Centre.x - reach > origin.x + N || f.Centre.y + reach < origin.y || f.Centre.y - reach > origin.y + N) continue;
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    float dx = origin.x + x - f.Centre.x, dz = origin.y + z - f.Centre.y;
                    if (dx * dx + dz * dz > reach * reach) continue;
                    int c = x * N + z, top = b.Heightmap[c], end = math.min(upTo, top > IslandShapes.Sea ? top : top - IslandDress);
                    ushort* column = to + c * H;
                    ushort surface = top >= 0 && top < H ? column[top] : (ushort)0;
                    bool sandTop = surface < grounds && ground[surface] == (byte)VoxelPlantGround.Sand;
                    int sandFrom = sandTop ? top - IslandSandKeep : int.MaxValue;
                    // Under a soil top the old beach sand near the surface turns to that soil (or the cone rock), so no
                    // pale band shows in the steps' faces.
                    ushort below = top >= 1 && top < H ? column[top - 1] : (ushort)0;
                    ushort soil = !sandTop && below < grounds && ground[below] == (byte)VoxelPlantGround.Soil ? below : body.Rock;
                    byte* solid = b.Solid + c * H;
                    for (int y = math.max(1, start); y <= end; y++){
                        ushort v = column[y];
                        if (solid[y] == 0) continue;
                        if ((v >= length || foreign[v] == 0) && (y >= top || v >= body.Dressed.Length || body.Dressed[v] == 0)) continue;
                        // The cold islands' ice patches are the surface rules' dress, not foreign rock, on the steps' faces too.
                        if (y > top - IslandDress && v == ice) continue;
                        byte g = v < grounds ? ground[v] : (byte)0;
                        if (y > sandFrom){
                            // Under a sand top any other sand and rock turn to that sand.
                            if (y < top && g != (byte)VoxelPlantGround.Soil) column[y] = surface;
                        }
                        else if (g == (byte)VoxelPlantGround.Sand){
                            if (!sandTop && y > top - IslandSandKeep && y < top) column[y] = soil;
                        }
                        else if (g != (byte)VoxelPlantGround.Soil) column[y] = body.Rock;
                    }
                }
            }
        }

        /// <summary>A plug's body reaches this far under its base (AD-227).</summary>
        public const int PlugRoot = 20;

        /// <summary>
        ///     The plugs' bodies (AD-227): inside the tower and its wall, the foreign rock and the buried soil from
        ///     <see cref="PlugRoot" /> under the base up to the top become the cone rock; the top voxel keeps its dress.
        /// </summary>
        private static void Plugs(ushort* to, in VolcanoBodyConfig body, int2 origin, ref DensityChunkBuffers b, int upTo, byte* ground, int grounds){
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (f.ShapeRadius <= 0 || b.FeatureTypes[f.Type].Shape != (byte)FeatureShape.Plug) continue;
                float reach = f.Crater + RelativeShapes.PlugWall;
                if (f.Centre.x + reach < origin.x || f.Centre.x - reach > origin.x + N || f.Centre.y + reach < origin.y || f.Centre.y - reach > origin.y + N) continue;
                int start = math.max(1, (int)math.floor(f.BaseY) - PlugRoot), end = math.min(upTo, (int)math.ceil(f.Top) + 1);
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    float dx = origin.x + x - f.Centre.x, dz = origin.y + z - f.Centre.y;
                    if (dx * dx + dz * dz > reach * reach) continue;
                    int c = x * N + z, surface = b.Heightmap[c];
                    if (surface < 0) continue;
                    ushort* column = to + c * H;
                    byte* solid = b.Solid + c * H;
                    for (int y = start; y <= math.min(end, surface); y++) Take(body, column, solid, y, surface, ground, grounds);
                }
            }
        }

        /// <summary>
        ///     Whether the cone rock takes voxel <paramref name="v" /> at <paramref name="y" /> under a column whose top voxel is
        ///     <paramref name="surface" />: foreign rock, and under the top soil and sand.
        /// </summary>
        private static bool Takes(in VolcanoBodyConfig body, ushort v, int y, int surface, byte* ground, int grounds){
            if (v < body.Foreign.Length && body.Foreign[v] != 0) return true;
            if (y >= surface) return false;
            if (v < body.Dressed.Length && body.Dressed[v] != 0) return true;
            if (v >= grounds) return false;
            byte g = ground[v];
            return g == (byte)VoxelPlantGround.Soil || g == (byte)VoxelPlantGround.Sand;
        }

        /// <summary>Writes the cone rock (or an ore's deepslate kind) over voxel y of a column where <see cref="Takes" /> holds.</summary>
        private static void Take(in VolcanoBodyConfig body, ushort* column, byte* solid, int y, int surface, byte* ground, int grounds){
            if (solid[y] == 0) return;
            ushort v = column[y];
            if (!Takes(body, v, y, surface, ground, grounds)) return;
            column[y] = v < body.Deep.Length && body.Deep[v] != 0 ? body.Deep[v] : body.Rock;
        }

        /// <summary>
        ///     The volcano's rock underground (AD-218): the basalt plug of a quiet pipe (DEC-569), the radial dykes (DEC-816)
        ///     and a one-block basalt rim round the lava tubes (DEC-533), over foreign rock and buried soil only. The plug
        ///     and the dykes stay under the cone's height (the plug's top voxel keeps its dress), so a mountain spur standing
        ///     over the cone keeps its rock (DEC-568).
        /// </summary>
        private static void Underground(ushort* to, in VolcanoBodyConfig body, int2 origin, ref DensityChunkBuffers b, int upTo, byte* ground, int grounds){
            VolcanoUnderground.Dyke* dyke = stackalloc VolcanoUnderground.Dyke[VolcanoUnderground.DykeMax];
            float3* axis = stackalloc float3[H];
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (f.IsMember || f.ShapeRadius <= 0 || b.FeatureTypes[f.Type].Shape != (byte)FeatureShape.Volcano) continue;
                if (f.Centre.x + f.ShapeRadius < origin.x || f.Centre.x - f.ShapeRadius > origin.x + N ||
                    f.Centre.y + f.ShapeRadius < origin.y || f.Centre.y - f.ShapeRadius > origin.y + N) continue;
                VolcanoUnderground.Pipe shape = VolcanoUnderground.PipeOf(f);
                int radius = shape.Radius, bottom = shape.Lowest;
                bool plug = !VolcanoUnderground.HasLavaPipe(f);
                float plugReach = radius + VolcanoUnderground.PipeSwing;
                if (plug)
                    for (int y = math.max(0, bottom); y < H; y++)
                        axis[y] = new float3(shape.Axis(y), shape.RadiusAt(y));
                int dykes = VolcanoUnderground.DykeCount(f);
                for (int k = 0; k < dykes; k++) dyke[k] = VolcanoUnderground.DykeOf(f, k);
                for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++){
                    int c = x * N + z, surface = b.Heightmap[c];
                    if (surface < 0) continue;
                    int wx = origin.x + x, wz = origin.y + z;
                    ushort* column = to + c * H;
                    byte* solid = b.Solid + c * H;
                    float cx = wx - f.Centre.x, cz = wz - f.Centre.y;
                    if (plug && cx * cx + cz * cz <= plugReach * plugReach){
                        int end = math.min(math.min(upTo, surface - 1), Ceiling(f, wx, wz));
                        for (int y = math.max(1, bottom); y <= end; y++){
                            float2 d = new float2(wx, wz) - axis[y].xy;
                            if (d.x * d.x + d.y * d.y <= axis[y].z * axis[y].z) Take(body, column, solid, y, surface, ground, grounds);
                        }
                    }

                    for (int k = 0; k < dykes; k++){
                        if (!VolcanoUnderground.InDyke(f, dyke[k], wx, wz)) continue;
                        int end = math.min(math.min(upTo, surface - (int)dyke[k].Below), Ceiling(f, wx, wz) - ConeMargin);
                        for (int y = math.max(1, bottom); y <= end; y++) Take(body, column, solid, y, surface, ground, grounds);
                        break;
                    }
                }
            }

            // The tubes' rim: the rock within a block of a tube's air, under its volcano's cone height (DEC-568).
            for (int s = 0; s < b.TubeSegmentCount; s++){
                LavaTubes.Segment seg = b.TubeSegments[s];
                if (seg.Kind != LavaTubes.Tube) continue;
                Feature owner = b.Features[seg.Owner];
                seg.Bounds(H, out int3 lo, out int3 hi);
                int x0 = math.max(0, lo.x - 1 - origin.x), x1 = math.min(N - 1, hi.x + 1 - origin.x);
                int z0 = math.max(0, lo.z - 1 - origin.y), z1 = math.min(N - 1, hi.z + 1 - origin.y);
                for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++){
                    int c = x * N + z, surface = b.Heightmap[c];
                    ushort* column = to + c * H;
                    byte* solid = b.Solid + c * H;
                    int wx = origin.x + x, wz = origin.y + z;
                    int end = math.min(math.min(upTo, hi.y + 1), Ceiling(owner, wx, wz));
                    for (int y = math.max(1, lo.y - 1); y <= end; y++){
                        if (solid[y] == 0 || seg.Contains(wx, y, wz, surface) || !seg.Contains(wx, y, wz, surface, 1f)) continue;
                        Take(body, column, solid, y, surface, ground, grounds);
                    }
                }
            }
        }

        /// <summary>
        ///     The nests whose sphere reaches the chunk, written over the cone rock between each column's start and the lower of
        ///     its top − <see cref="NestDepth" /> and the cone rock's ceiling.
        /// </summary>
        private static void Nests(ushort* to, in VolcanoBodyConfig body, uint seed, int2 origin, ref DensityChunkBuffers b, short* from, short* till, int lo, int hi){
            if (hi < lo) return;
            const int reach = 2;
            int cx0 = FloorDiv(origin.x - reach, NestCell), cx1 = FloorDiv(origin.x + N - 1 + reach, NestCell);
            int cz0 = FloorDiv(origin.y - reach, NestCell), cz1 = FloorDiv(origin.y + N - 1 + reach, NestCell);
            int cy0 = FloorDiv(lo - reach, NestCell), cy1 = FloorDiv(hi + reach, NestCell);
            for (int cx = cx0; cx <= cx1; cx++)
            for (int cz = cz0; cz <= cz1; cz++)
            for (int cy = cy0; cy <= cy1; cy++){
                uint salt = HashSalts.VolcanoNest;
                if (Hash.Hash01(cx, cy, cz, seed, salt) >= NestChance) continue;
                int3 centre = new int3(cx, cy, cz) * NestCell + 1 + new int3(
                    (int)(Hash.Hash01(cx, cy, cz, seed, salt + 1u) * (NestCell - 2)),
                    (int)(Hash.Hash01(cx, cy, cz, seed, salt + 2u) * (NestCell - 2)),
                    (int)(Hash.Hash01(cx, cy, cz, seed, salt + 3u) * (NestCell - 2)));
                int radius = Hash.Hash01(cx, cy, cz, seed, salt + 4u) < .5f ? 1 : 2;
                if (!Dominant(ref b, centre.x, centre.z, out Feature f, out float r, out float _)) continue;
                float d = r / f.ShapeRadius;
                ushort nest = body.Ash;
                if (f.Activity != VolcanoShapes.Extinct && d < SulfurReach && Hash.Hash01(cx, cy, cz, seed, salt + 5u) < SulfurShare) nest = body.Sulfur;
                else if (d < ObsidianReach && Hash.Hash01(cx, cy, cz, seed, salt + 6u) < ObsidianShare) nest = body.Obsidian;
                if (nest == 0) continue;

                float r2 = radius * radius + .5f;
                for (int x = math.max(0, centre.x - radius - origin.x); x <= math.min(N - 1, centre.x + radius - origin.x); x++)
                for (int z = math.max(0, centre.z - radius - origin.y); z <= math.min(N - 1, centre.z + radius - origin.y); z++){
                    int c = x * N + z;
                    if (from[c] < 0) continue;
                    int yMax = math.min(math.min(b.Heightmap[c] - NestDepth, till[c]), H - 1);
                    float dx = origin.x + x - centre.x, dz = origin.y + z - centre.z;
                    ushort* column = to + c * H;
                    for (int y = math.max(from[c], centre.y - radius); y <= math.min(yMax, centre.y + radius); y++){
                        float dy = y - centre.y;
                        if (dx * dx + dy * dy + dz * dz > r2) continue;
                        ushort v = column[y];
                        if (v == body.Rock || v == body.FootRock) column[y] = nest;
                    }
                }
            }
        }

        /// <summary>The volcano (not a cinder cone) with the highest weight at world column (x, z); false when none weighs there.</summary>
        private static bool Dominant(ref DensityChunkBuffers b, float x, float z, out Feature best, out float bestR, out float bestW){
            best = default;
            bestR = 0f;
            bestW = 0f;
            for (int i = 0; i < b.FeatureCount; i++){
                Feature f = b.Features[i];
                if (f.IsMember || b.FeatureTypes[f.Type].Shape != (byte)FeatureShape.Volcano || f.ShapeRadius <= 0) continue;
                float dx = x - f.Centre.x, dz = z - f.Centre.y, d2 = dx * dx + dz * dz;
                if (d2 >= (float)f.ShapeRadius * f.ShapeRadius) continue;
                float r = VolcanoShapes.Reach(f, dx, dz, math.sqrt(d2)), w = VolcanoShapes.Weight(f, r);
                if (w <= bestW) continue;
                best = f;
                bestR = r;
                bestW = w;
            }

            return bestW > 0f;
        }

        private static int FloorDiv(int a, int b){
            return (int)math.floor(a / (float)b);
        }
    }
}
