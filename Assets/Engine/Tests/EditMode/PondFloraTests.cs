using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.Jobs.Chunk;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The multi-block plants and the small ponds (P6c, §10.10): the ponds are cut after the ground every chunk decides
    ///     its plants on, so a plant's ground may turn into a pond. Each chunk is made three times: as shipped, without the
    ///     flora, and without the flora and the ponds, so the water at a plant's foot is known and whose it is.
    /// </summary>
    [Category(TestAreas.Flora)]
    public class PondFloraTests{
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";
        private const int Size = DensityLayout.ChunkSize, Height = DensityLayout.Height;

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _cfg;
        private NativeArray<FloraRuleDef> _noRules;
        private WorldGenSettings _shipped;

        /// <summary>One multi-block plant of a chunk whose voxels stand in it.</summary>
        private struct Stand{
            public int2 At;
            public int Rule, BaseY, Biome;

            /// <summary>The most water over the ground under one of its columns, and whether a pond brought it.</summary>
            public int Water;

            public bool Pond, Pan, Crosses;

            /// <summary>The ground under the plant's foot is the pond's or the pan's; false where only another part of it reaches over the edge.</summary>
            public bool Foot;
        }

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            FixtureVoxelIds ids = new();
            _cfg = _shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent, ids.VariantOf, ids.InLiquidOf, ids.LayersOf);
            _cfg.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _cfg, _graph);
            _noRules = new NativeArray<FloraRuleDef>(0, Allocator.Persistent);
        }

        [OneTimeTearDown]
        public void TearDown(){
            _graph?.Dispose();
            _cfg.Dispose();
            if (_noRules.IsCreated) _noRules.Dispose();
        }

        private bool RollsAPond(int2 chunk, uint seed, float chance){
            int2 origin = chunk * Size;
            return Hash.Hash01(origin.x, origin.y, seed, HashSalts.Pond) < chance;
        }

        /// <summary>A chunk made three times: as shipped, without the flora, and without the flora and the ponds (null where it rolls none).</summary>
        private sealed class Made : IDisposable{
            public int2 Chunk;
            public uint Seed;
            public WorldGenConfig Config;
            public DensityProbeResult Full, Bare, Dry;

            public void Dispose(){
                Full?.Dispose();
                Bare?.Dispose();
                Dry?.Dispose();
            }
        }

        /// <summary>Makes the chunks a few at a time on the worker threads and hands each to <paramref name="read" />.</summary>
        private void Make(IEnumerable<(int2 chunk, uint seed)> chunks, float chance, bool bare, Action<Made> read){
            const int batch = 8;
            List<(int2 chunk, uint seed)> all = chunks.ToList();
            for (int from = 0; from < all.Count; from += batch){
                List<Made> made = new();
                List<NativeArray<DensityWorkCounters>> counters = new();
                JobHandle handle = default;
                try{
                    foreach ((int2 chunk, uint seed) in all.Skip(from).Take(batch)){
                        WorldGenConfig full = _cfg;
                        full.Seed = seed;
                        full.Strata.Ponds.Chance = chance;
                        Made m = new(){ Chunk = chunk, Seed = seed, Config = full };
                        made.Add(m);
                        m.Full = Schedule(full, chunk, true, counters, ref handle);
                        if (!bare) continue;
                        full.FloraRules = _noRules;
                        m.Bare = Schedule(full, chunk, false, counters, ref handle);
                        if (!RollsAPond(chunk, seed, chance)) continue;
                        full.Strata.Ponds.Chance = 0f;
                        m.Dry = Schedule(full, chunk, false, counters, ref handle);
                    }

                    handle.Complete();
                    foreach (Made m in made) read(m);
                }
                finally{
                    handle.Complete();
                    foreach (Made m in made) m.Dispose();
                    foreach (NativeArray<DensityWorkCounters> c in counters) c.Dispose();
                }
            }
        }

        private DensityProbeResult Schedule(in WorldGenConfig cfg, int2 chunk, bool flora, List<NativeArray<DensityWorkCounters>> counters, ref JobHandle handle){
            DensityProbeJob<ShippedNoiseGraphCode> job = DensityProbe.Create<ShippedNoiseGraphCode>(_graph, cfg, chunk * Size, DensityChunk.PassFill, out DensityProbeResult result);
            job.ProbeFlora = flora;
            counters.Add(job.Counters);
            handle = JobHandle.CombineDependencies(handle, job.Schedule());
            return result;
        }

        /// <summary>The standing plants anchored in a chunk, floating ones and those that live under water left out.</summary>
        private List<Stand> Stands(Made made){
            int2 origin = made.Chunk * Size;
            uint seed = made.Seed;
            WorldGenConfig full = made.Config;
            DensityProbeResult a = made.Full, b = made.Bare, c = made.Dry;
            List<Stand> stands = new();
            NativeList<FloraVoxel> plant = new(256, Allocator.Temp);
            const int side = FloraPass.ProbeGridSide, off = DensityLayout.FloraRing;
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++){
                int g = (x + off) * side + z + off, rule = a.FloraRule[g];
                if (rule < 0 || a.FloraAnchor[g] == 0 || !FloraPlacement.IsMultiBlock(rule, full)) continue;
                FloraRuleDef d = full.FloraRules[rule];
                if (d.WaterGround != 0) continue;
                List<int2> columns = new(){ new int2(x, z) }, feet = new(){ new int2(x, z) };
                Stand s = new(){ At = origin + new int2(x, z), Rule = rule, BaseY = a.FloraTop[g] + 1, Biome = a.Surface[x * Size + z] };
                if (d.TemplateSet >= 0){
                    TemplateSetDef set = full.Templates.Sets[d.TemplateSet];
                    if (set.Water != 0) continue;
                    TemplatePick pick = TemplateShape.Pick(s.At.x, s.At.y, seed, set, full.Templates);
                    TemplateDef t = full.Templates.Templates[pick.Template];
                    s.BaseY -= pick.Sink;
                    columns.Clear();
                    for (int i = t.ContactStart; i < t.ContactStart + t.ContactCount; i++)
                        columns.Add(new int2(x, z) + TemplateShape.Orient(full.Templates.Columns[i], pick.Orientation));
                    if (t.TrunkCount > 0) feet.Clear();
                    for (int k = 0; k < t.TrunkCount; k++) feet.Add(new int2(x, z) + TemplateShape.Orient(full.Templates.Columns[t.TrunkStart + 2 * k], pick.Orientation));
                    columns.AddRange(feet.Except(columns).ToList());
                    plant.Clear();
                    TemplateShape.Build(s.At.x, s.At.y, seed, pick, set, full.Templates, ref plant);
                    foreach (FloraVoxel v in plant) s.Crosses |= !Inside(new int2(x, z) + v.Offset.xz);
                }

                // Another tree's leaves may lie where the plant would stand: it is there when most of its own voxels are, and one
                // of its foot unless it is sunk into the ground.
                int own = 0, found = 0;
                bool foot = false, sunk = s.BaseY <= a.FloraTop[g];
                if (d.TemplateSet >= 0)
                    foreach (FloraVoxel v in plant){
                        int2 at = new int2(x, z) + v.Offset.xz;
                        int y = s.BaseY + v.Offset.y;
                        if (!Inside(at) || (uint)y >= Height) continue;
                        own++;
                        if (a.Voxels[(at.x * Size + at.y) * Height + y] != v.Voxel) continue;
                        found++;
                        foot |= v.Offset.y == 0 && feet.Contains(at);
                    }
                else{
                    own++;
                    foot = a.Voxels[(x * Size + z) * Height + s.BaseY] == d.Voxel;
                    if (foot) found++;
                }

                if (2 * found <= own || !foot && !sunk) continue;
                foreach (int2 at in columns){
                    if (!Inside(at)) continue;
                    int column = (at.x * Size + at.y) * Height;
                    // The ground without the flora, from a few blocks over the plant's base down.
                    int ground = math.min(Height - 1, s.BaseY + 1), water = 0;
                    while (ground > 0 && (b.Voxels[column + ground] == 0 || b.Voxels[column + ground] == full.WaterVoxel)){
                        if (b.Voxels[column + ground] == full.WaterVoxel) water++;
                        ground--;
                    }

                    if (ground < s.BaseY - 5) continue;
                    bool pond = c != null && b.Voxels[column + ground] != c.Voxels[column + ground] || c != null && c.Voxels[column + ground + 1] != b.Voxels[column + ground + 1];
                    if (water > 0){
                        s.Pond |= pond;
                        s.Foot |= pond && feet.Contains(at);
                        s.Water = math.max(s.Water, water);
                    }
                    else if (pond && s.Biome < full.Strata.PondFloors.Length && full.Strata.Ponds.Dry.Contains((byte)s.Biome) &&
                             b.Voxels[column + ground] == full.Strata.PondFloors[s.Biome]){
                        s.Pan = true;
                        s.Foot |= feet.Contains(at);
                    }
                }

                stands.Add(s);
            }

            plant.Dispose();
            return stands;
        }

        private static bool Inside(int2 c){
            return math.all(c >= 0) && math.all(c < Size);
        }

        private string BiomeName(int b){
            return b < _shipped.Biomes.Biomes.Count && _shipped.Biomes.Biomes[b] ? _shipped.Biomes.Biomes[b].name : $"biome {b}";
        }

        /// <summary>The template set (or voxel) of a rule by name.</summary>
        private string RuleName(int rule){
            for (int b = 0; b < _cfg.BiomeCount; b++){
                Biome.BiomeDef def = _cfg.Biomes[b];
                if (rule < def.floraRuleStart || rule >= def.floraRuleStart + def.floraRuleCount) continue;
                List<FloraRule> rules = _shipped.Biomes.Biomes[b].FloraRules.Where(r => r is{ IsValid: true }).ToList();
                if (rules.Count != def.floraRuleCount) return $"rule {rule}";
                FloraRule own = rules[rule - def.floraRuleStart];
                return own.TemplateSet ? own.TemplateSet.name : own.SpeciesVoxel ? own.SpeciesVoxel.name : $"rule {rule}";
            }

            return rule == _cfg.FloraDeadTree - 1 ? "field dead tree" : rule == _cfg.FloraPalm - 1 ? "island palm" : $"rule {rule}";
        }

        /// <summary>
        ///     Counts the multi-block plants with a pond or a pan under them, per biome and kind: in the chunks that roll a pond around
        ///     the origin of four seeds, and with a pond tried in every chunk of a few squares, for the plants that cross a chunk's
        ///     border. Prints a hash of the chunks without a pond and of the neighbours of those with one, which no pond may change.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        public void PlantsInPonds_Report(){
            float chance = _cfg.Strata.Ponds.Chance;
            uint[] seeds ={ 1337u, 1u, 42u, 20261u };
            List<(int2, uint)> rolled = new(), forced = new();
            foreach (uint seed in seeds){
                for (int x = -45; x <= 45; x++)
                for (int z = -45; z <= 45; z++)
                    if (RollsAPond(new int2(x, z), seed, chance)) rolled.Add((new int2(x, z), seed));
                for (int x = -32; x <= 32; x += 8)
                for (int z = -32; z <= 32; z += 8)
                    forced.Add((new int2(x, z), seed));
            }

            StringBuilder sb = new();
            Count(sb, "chunks that roll a pond", rolled, chance);
            Count(sb, "chunks with a pond tried in each", forced, 1f);
            HashSet<(int2, uint)> others = new();
            foreach ((int2 chunk, uint seed) in rolled.Where((_, i) => i % 12 == 0))
                for (int k = 0; k < 9; k++) others.Add((chunk + new int2(k % 3 - 1, k / 3 - 1), seed));
            foreach (uint seed in seeds)
                for (int x = -40; x <= 40; x += 10)
                for (int z = -40; z <= 40; z += 10)
                    others.Add((new int2(x, z), seed));
            others.RemoveWhere(o => RollsAPond(o.Item1, o.Item2, chance));
            ulong hash = 14695981039346656037UL;
            Make(others, chance, false, m => {
                foreach (ushort v in m.Full.Voxels) hash = (hash ^ v) * 1099511628211UL;
            });
            sb.AppendLine($"\nvoxel hash of {others.Count} chunks that roll no pond, neighbours of ponds among them: 0x{hash:X16}");
            TestContext.WriteLine(sb.ToString());
        }

        private void Count(StringBuilder sb, string what, List<(int2, uint)> chunks, float chance){
            Dictionary<(string, string), int[]> rows = new();
            List<string> spots = new();
            int withPlants = 0;
            Make(chunks, chance, true, m => {
                int inPond = 0, water = 0;
                foreach (Stand s in Stands(m)){
                    (string, string) key = (BiomeName(s.Biome), RuleName(s.Rule));
                    if (!rows.TryGetValue(key, out int[] n)) rows[key] = n = new int[6];
                    n[0]++;
                    bool pond = s.Water > 0 && s.Pond;
                    if (pond && s.Foot) n[1]++;
                    if (pond && !s.Foot) n[2]++;
                    if (s.Pan && s.Foot) n[3]++;
                    if ((pond || s.Pan) && s.Foot && s.Crosses) n[4]++;
                    if (s.Water > 0 && !s.Pond) n[5]++;
                    if ((pond || s.Pan) && s.Foot) inPond++;
                }

                if (inPond == 0) return;
                withPlants++;
                for (int i = 0; i < DensityLayout.Voxels; i++) if (m.Bare.Voxels[i] != m.Dry.Voxels[i] && m.Bare.Voxels[i] == _cfg.WaterVoxel) water++;
                spots.Add($"{BiomeName(m.Full.Surface[Size / 2 * Size + Size / 2])}, seed {m.Seed}: {inPond,3} plants, {water,4} water, chunk ({m.Chunk.x}, {m.Chunk.y})");
            });
            sb.AppendLine($"\n{what}: {chunks.Count}, {withPlants} with a plant in it");
            sb.AppendLine($"{"biome",-16}{"plant",-20}{"all",8}{"foot in pond",14}{"leans over",12}{"foot in pan",13}{"crossing",10}{"other water",13}");
            foreach (((string biome, string kind), int[] n) in rows.OrderBy(k => k.Key.Item1).ThenBy(k => k.Key.Item2))
                if (n.Skip(1).Sum() > 0) sb.AppendLine($"{biome,-16}{kind,-20}{n[0],8}{n[1],14}{n[2],12}{n[3],13}{n[4],10}{n[5],13}");
            int[] sum = Enumerable.Range(0, 6).Select(k => rows.Values.Sum(n => n[k])).ToArray();
            sb.AppendLine($"{"sum",-36}{sum[0],8}{sum[1],14}{sum[2],12}{sum[3],13}{sum[4],10}{sum[5],13}");
            foreach (IGrouping<string, string> biome in spots.GroupBy(s => s.Split(':')[0]).OrderBy(g => g.Key))
                sb.AppendLine(string.Join("; ", biome.OrderByDescending(s => s).Take(3)));
        }

        /// <summary>
        ///     No plant has its foot in a pond or a dry pan: six chunks with a pond among trees and bushes and one with a salt pan among cacti, the
        ///     Swamp's willows aside, which wade. The chunks keep the plants beside the pond.
        /// </summary>
        [Test]
        public void Plants_StandInNoPond(){
            List<string> failures = new();
            int stands = 0, ponds = 0, taken = 0;
            Make(PondChunks, _cfg.Strata.Ponds.Chance, true, m => {
                int cut = 0;
                for (int i = 0; i < DensityLayout.Voxels; i++) if (m.Bare.Voxels[i] != m.Dry.Voxels[i]) cut++;
                if (cut > 0) ponds++;
                taken += AnchorsOnThePond(m);
                foreach (Stand s in Stands(m)){
                    stands++;
                    int wades = math.max(0, -_cfg.FloraRules[s.Rule].MinHeightAboveWater);
                    if (s.Foot && !s.Crosses && (s.Pan || s.Pond && s.Water > wades))
                        failures.Add($"seed {m.Seed}: {BiomeName(s.Biome)} {RuleName(s.Rule)} at ({s.At.x}, {s.BaseY}, {s.At.y}), {s.Water} water");
                }
            });
            Assert.AreEqual(PondChunks.Length, ponds, "every chunk has a pond or a pan");
            Assert.Greater(stands, 40, "plants beside the ponds");
            Assert.Greater(taken, 20, "plants decided on the ground the ponds took");
            Assert.IsEmpty(failures, $"{failures.Count} plants stand in a pond:\n" + string.Join("\n", failures));
        }

        /// <summary>The multi-block plants a chunk decided on columns its pond or pan then cut.</summary>
        private static int AnchorsOnThePond(Made m){
            const int side = FloraPass.ProbeGridSide, off = DensityLayout.FloraRing;
            int anchors = 0;
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++){
                int g = (x + off) * side + z + off, column = (x * Size + z) * Height;
                if (m.Full.FloraRule[g] < 0 || m.Full.FloraAnchor[g] == 0 || !FloraPlacement.IsMultiBlock(m.Full.FloraRule[g], m.Config)) continue;
                for (int y = 0; y < Height; y++)
                    if (m.Bare.Voxels[column + y] != m.Dry.Voxels[column + y]){
                        anchors++;
                        break;
                    }
            }

            return anchors;
        }

        /// <summary>
        ///     A tree in a pond that reaches into another chunk stays whole: the other chunk draws its part without knowing the pond. A
        ///     pond is tried in the chunk, whose own roll gives none.
        /// </summary>
        [Test]
        public void Plants_AcrossTheBorder_StayInThePond(){
            int across = 0;
            Make(new[]{ (new int2(8, 8), 1337u) }, 1f, true, m => across = Stands(m).Count(s => s.Foot && s.Pond && s.Crosses));
            Assert.Greater(across, 0, "an oak with its foot in the pond and its crown over the border");
        }

        /// <summary>
        ///     The chunks round one with a pond know the plants on its columns as it decides them itself, the pond's columns too, so a
        ///     plant across the border is whole.
        /// </summary>
        [Test]
        public void Neighbours_DecideThePlantsOfAPondChunkAlike(){
            Dictionary<(int2, uint), (int[] rule, byte[] anchor)> made = new();
            Make(PondChunks.SelectMany(p => Enumerable.Range(0, 9).Select(k => (p.chunk + new int2(k % 3 - 1, k / 3 - 1), p.seed))).Distinct(), _cfg.Strata.Ponds.Chance, false,
                m => made[(m.Chunk, m.Seed)] = (m.Full.FloraRule.ToArray(), m.Full.FloraAnchor.ToArray()));
            const int side = FloraPass.ProbeGridSide, off = DensityLayout.FloraRing;
            List<string> failures = new();
            int compared = 0;
            foreach ((int2 chunk, uint seed) in PondChunks)
                for (int k = 0; k < 9; k++){
                    if (k == 4) continue;
                    int2 d = new(k % 3 - 1, k / 3 - 1);
                    (int[] rule, byte[] anchor) own = made[(chunk, seed)], other = made[(chunk + d, seed)];
                    for (int x = 0; x < Size; x++)
                    for (int z = 0; z < Size; z++){
                        int2 near = new int2(x, z) + d * -Size, at = near + off;
                        if (math.any(near < -_cfg.FloraPadding) || math.any(near >= Size + _cfg.FloraPadding)) continue;
                        int i = at.x * side + at.y, o = (x + off) * side + z + off;
                        if (other.rule[i] == FloraPass.Undecided) continue;
                        bool multi = FloraPlacement.IsMultiBlock(own.rule[o], _cfg);
                        compared++;
                        if (other.rule[i] != (multi ? own.rule[o] : -1)) failures.Add($"seed {seed} chunk {chunk} column ({x}, {z}): rule {own.rule[o]}, the chunk at {d} says {other.rule[i]}");
                    }
                }

            Assert.Greater(compared, 1000);
            Assert.IsEmpty(failures, $"{failures.Count} of {compared} columns differ:\n" + string.Join("\n", failures.Take(12)));
        }

        private static readonly (int2 chunk, uint seed)[] PondChunks ={
            (new int2(-2, 3), 1337u), (new int2(-40, 15), 1337u), (new int2(-41, 23), 1337u), (new int2(26, -4), 1u), (new int2(-13, -10), 20261u), (new int2(-2, -22), 42u), (new int2(-16, 44), 1u)
        };
    }
}
