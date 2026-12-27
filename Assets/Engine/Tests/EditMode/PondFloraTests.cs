using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Density;
using Engine.Scripts.WorldGen.Flora;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The multi-block plants and the small ponds (P6c, §10.10): the ponds are cut after the ground every chunk decides
    ///     its plants on, so a plant's ground may turn into a pond. Each chunk is made three times: as shipped, without the
    ///     flora, and without the flora and the ponds, so the water at a plant's foot is known and whose it is.
    /// </summary>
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

        private bool RollsAPond(int2 chunk, uint seed){
            int2 origin = chunk * Size;
            return Hash.Hash01(origin.x, origin.y, seed, HashSalts.Pond) < _cfg.Strata.Ponds.Chance;
        }

        /// <summary>The standing plants anchored in chunk <paramref name="chunk" />, floating ones and those that live under water left out.</summary>
        private List<Stand> Stands(int2 chunk, uint seed){
            int2 origin = chunk * Size;
            WorldGenConfig full = _cfg;
            full.Seed = seed;
            WorldGenConfig bare = full;
            bare.FloraRules = _noRules;
            WorldGenConfig dry = bare;
            dry.Strata.Ponds.Chance = 0f;
            using DensityProbeResult a = DensityProbe.RunFlora(_graph, full, origin);
            using DensityProbeResult b = DensityProbe.Run(_graph, bare, origin);
            using DensityProbeResult c = RollsAPond(chunk, seed) ? DensityProbe.Run(_graph, dry, origin) : null;
            List<Stand> stands = new();
            NativeList<FloraVoxel> plant = new(256, Allocator.Temp);
            const int side = FloraPass.ProbeGridSide, off = DensityLayout.FloraRing;
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++){
                int g = (x + off) * side + z + off, rule = a.FloraRule[g];
                if (rule < 0 || a.FloraAnchor[g] == 0 || !FloraPlacement.IsMultiBlock(rule, full)) continue;
                FloraRuleDef d = full.FloraRules[rule];
                if (d.WaterGround != 0) continue;
                List<int2> columns = new(){ new int2(x, z) };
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
                    plant.Clear();
                    TemplateShape.Build(s.At.x, s.At.y, seed, pick, set, full.Templates, ref plant);
                    foreach (FloraVoxel v in plant) s.Crosses |= !Inside(new int2(x, z) + v.Offset.xz);
                }

                bool stands_ = false;
                foreach (int2 at in columns){
                    if (!Inside(at)) continue;
                    int column = (at.x * Size + at.y) * Height;
                    for (int y = math.max(0, s.BaseY - 4); y < math.min(Height, s.BaseY + 4) && !stands_; y++)
                        stands_ = a.Voxels[column + y] != b.Voxels[column + y];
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
                        s.Water = math.max(s.Water, water);
                    }
                    else if (pond && s.Biome < full.Strata.PondFloors.Length && full.Strata.Ponds.Dry.Contains((byte)s.Biome) &&
                             b.Voxels[column + ground] == full.Strata.PondFloors[s.Biome]) s.Pan = true;
                }

                if (stands_) stands.Add(s);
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
        ///     Counts the multi-block plants with water over their ground, per biome and kind, for four seeds: over every fifth
        ///     chunk of a square (what a player meets) and over the chunks around it that roll a pond.
        /// </summary>
        [Test]
        [Category(TestTiers.Report)]
        [Explicit(TestTiers.ReportReason)]
        public void PlantsInWater_Report(){
            StringBuilder sb = new();
            int2 owner = new(-2, 3);
            sb.AppendLine($"seed 1337, chunk {owner}, rolls a pond: {RollsAPond(owner, 1337u)}");
            foreach (Stand s in Stands(owner, 1337u))
                sb.AppendLine($"  {RuleName(s.Rule)} at ({s.At.x}, {s.BaseY}, {s.At.y}), {BiomeName(s.Biome)}: {s.Water} water{(s.Pond ? ", a pond's" : "")}{(s.Crosses ? ", crosses the border" : "")}");
            uint[] seeds ={ 1337u, 1u, 42u, 20261u };
            List<int2> square = new();
            for (int x = -40; x <= 40; x += 5)
            for (int z = -40; z <= 40; z += 5)
                square.Add(new int2(x, z));
            foreach (bool rolled in new[]{ false, true }){
                Dictionary<(string, string), int[]> rows = new();
                int chunks = 0, wetChunks = 0;
                List<string> spots = new();
                foreach (uint seed in seeds){
                    IEnumerable<int2> list = square;
                    if (rolled) list = from x in Enumerable.Range(-60, 121) from z in Enumerable.Range(-60, 121) where RollsAPond(new int2(x, z), seed) select new int2(x, z);
                    foreach (int2 chunk in list){
                        chunks++;
                        bool wet = false;
                        foreach (Stand s in Stands(chunk, seed)){
                            (string, string) key = (BiomeName(s.Biome), RuleName(s.Rule));
                            if (!rows.TryGetValue(key, out int[] n)) rows[key] = n = new int[6];
                            n[0]++;
                            if (s.Water > 0 && s.Pond) n[1]++;
                            if (s.Water > 0 && s.Pond && s.Crosses) n[2]++;
                            if (s.Water > 0 && !s.Pond) n[3]++;
                            if (s.Pan) n[4]++;
                            if (s.Pan && s.Crosses) n[5]++;
                            if (s.Water > 0 && !s.Pond && spots.Count < 30) spots.Add($"seed {seed} {key} ({s.At.x}, {s.BaseY}, {s.At.y}) {s.Water} deep");
                            wet |= s.Water > 0 && s.Pond;
                        }

                        if (wet) wetChunks++;
                    }
                }

                sb.AppendLine(rolled ? $"\nchunks that roll a pond: {chunks}, {wetChunks} with a plant in one" : $"\nevery fifth chunk: {chunks}, {wetChunks} with a plant in a pond");
                sb.AppendLine($"{"biome",-20}{"plant",-28}{"all",8}{"in pond",9}{"crossing",10}{"other water",13}{"in pan",8}{"crossing",10}");
                foreach (((string biome, string kind), int[] n) in rows.OrderBy(k => k.Key.Item1).ThenBy(k => k.Key.Item2))
                    if (n[1] + n[3] + n[4] > 0)
                        sb.AppendLine($"{biome,-20}{kind,-28}{n[0],8}{n[1],9}{n[2],10}{n[3],13}{n[4],8}{n[5],10}");
                int[] sum = Enumerable.Range(0, 6).Select(k => rows.Values.Sum(n => n[k])).ToArray();
                sb.AppendLine($"{"sum",-48}{sum[0],8}{sum[1],9}{sum[2],10}{sum[3],13}{sum[4],8}{sum[5],10}");
                foreach (string s in spots) sb.AppendLine("  other water: " + s);
            }

            TestContext.WriteLine(sb.ToString());
        }
    }
}
