using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Generation;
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
    ///     The flora rules' position conditions (AD-180, AD-181) in the shipped world: the mountain forest thinning under the
    ///     tree line, the krummholz band, the foot belt and the cold-Plains erratics. Their inputs are pure functions of the
    ///     position, so on massif chunks the decisions a chunk computes for its ring equal the owning chunk's, and the rules
    ///     do place plants there.
    /// </summary>
    [Category(TestAreas.Flora)]
    public class DensityPositionFloraTests{
        private const int Size = DensityLayout.ChunkSize;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;
        private readonly Dictionary<int2, DensityProbeResult> _probes = new();

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            FixtureVoxelIds ids = new();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent, inLiquidOf: ids.InLiquidOf);
            _worldGen.Seed = DensityFixture.Seed;
            DensityFixture.UseShippedSurface(ref _worldGen, _graph);
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (DensityProbeResult p in _probes.Values) p.Dispose();
            _probes.Clear();
            _worldGen.Dispose();
            _graph?.Dispose();
        }

        /// <summary>
        ///     Chunks at the foot of steep rises in the shipped world, two fixture massifs and one Mountain chunk under its
        ///     meadow edge. The six belt chunks are belt spots that <see cref="FootField_Report" /> lists (its last line gives
        ///     each spot's chunk); pick new ones from it when the terrain or the foot field changes. Some belt chunks lie in
        ///     the cloud forest, which has no krummholz band, so the last chunk brings krummholz anchors of the Mountain.
        /// </summary>
        private static IEnumerable<int2> Centres(){
            return new[]{ new int2(23, -16), new int2(9, -12), new int2(16, -9), new int2(9, -3), new int2(21, 6), new int2(12, 18) }
                .Concat(DensityFixture.Chunks(DensityChunkClass.Massif).Take(1)).Concat(DensityFixture.Chunks(DensityChunkClass.TallMassif).Take(1))
                .Append(new int2(60, 52));
        }

        private DensityProbeResult Probe(int2 chunk){
            if (!_probes.TryGetValue(chunk, out DensityProbeResult p)){
                p = DensityProbe.RunFlora(_graph, _worldGen, chunk * Size);
                _probes[chunk] = p;
            }

            return p;
        }

        private static int2 Owner(int x, int z, out int lx, out int lz){
            int2 d = new(x < 0 ? -1 : x >= Size ? 1 : 0, z < 0 ? -1 : z >= Size ? 1 : 0);
            lx = x - d.x * Size;
            lz = z - d.y * Size;
            return d;
        }

        [Test]
        public void ShippedRules_CarryTheirPositionConditions(){
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            Dictionary<string, int> belt = new();
            int fade = 0, band = 0, cold = 0, ceiling = 0;
            foreach (Biome biome in settings.Biomes.Biomes)
            foreach (FloraRule rule in biome.FloraRules){
                if (rule.OnlyInFootBelt) belt[biome.name] = belt.TryGetValue(biome.name, out int n) ? n + 1 : 1;
                if (rule.TreeLineFade > 0){
                    fade++;
                    Assert.That(biome.name, Is.EqualTo("Mountain").Or.EqualTo("CloudForest"), "only the mountain forest and the cloud forest thin out under the tree line");
                }

                if (rule.TreeLineBand > 0){
                    band++;
                    Assert.IsTrue(rule.StopsAtTreeLine, "the krummholz band ends at the tree line");
                }

                if (rule.TreeLineCeiling > 0){
                    ceiling++;
                    // The Mountain meadow ends at y 200 plus the tree-line wobble (surface rule "meadow").
                    Assert.That(biome.name, Is.EqualTo("Mountain").Or.EqualTo("CloudForest"), "only the Mountain and its child cap the tree line at the meadow edge");
                    Assert.AreEqual(200, rule.TreeLineCeiling, "the ceiling is the meadow edge");
                }

                if (biome.name is "Mountain" or "CloudForest" && (rule.TreeLineFade > 0 || rule.TreeLineBand > 0))
                    Assert.Greater(rule.TreeLineCeiling, 0, "a Mountain thinning or band rule measures from the meadow edge");

                if (!rule.TemplateSet || rule.TemplateSet.name != "Erratic.set") continue;
                cold++;
                Assert.IsTrue(rule.TemplateSwaps != null && rule.TemplateSwaps.Any(s => s.To && s.To.name == "Granite"), $"{biome.name}: erratics are granite");
                // DEC-719: lone granite erratics, only the big boulder shapes, in the Taiga and in Plains colder than T −0.087, spread evenly.
                Assert.That(biome.name, Is.EqualTo("Taiga").Or.EqualTo("Plains").Or.EqualTo("CherryGrove"), "the Cherry Grove copies the Plains erratic (AD-184)");
                Assert.AreEqual(0f, rule.DensityInfluence, $"{biome.name}: erratics follow no density noise");
                if (biome.name is "Plains" or "CherryGrove") Assert.LessOrEqual(rule.TemperatureRange.y, -0.087f, "Plains erratics only on the cold side");
            }

            CollectionAssert.AreEquivalent(new[]{ "Mountain", "CloudForest", "Taiga", "Forest", "BirchForest", "AutumnForest", "Plains", "CherryGrove", "Savanna", "Jungle" }, belt.Keys, "the biomes with a foot belt (DEC-717; the children copy it, AD-184)");
            Assert.AreEqual(8, fade, "Mountain spruce, pine and the belt's spruce and larch thin out; so do the cloud forest's trees, bushes, fallen logs and belt trees");
            Assert.AreEqual(1, band, "one krummholz rule");
            Assert.AreEqual(9, ceiling, "the thinning rules of the Mountain and the cloud forest and the krummholz");
            Assert.AreEqual(3, cold, "one erratic rule each in the Taiga, the Plains and its Cherry Grove");
        }

        /// <summary>The foot field's spread over a land square of the shipped world: the share of lattice points per rise, for tuning AD-181.</summary>
        [Test, Explicit, Category(TestTiers.Report)]
        public void FootField_Report(){
            const int half = 1024, step = DensityLayout.CellXZ, r = FloraPass.FootBeltCells;
            int side = 2 * half / step + 1;
            int2[] points = new int2[side * side];
            for (int j = 0; j < side; j++)
            for (int i = 0; i < side; i++) points[j * side + i] = new int2(-half + i * step, -half + j * step);
            float[] v = GraphEvaluator.SamplePoints(_graph, DensityFixture.Seed, points, new[]{ GraphOutputs.PreliminarySurface, GraphOutputs.Continentalness }, out _);
            int[] limits ={ 4, 8, 10, 12, 16, 24 };
            long land = 0, massif = 0;
            long[] over = new long[limits.Length], overMassif = new long[limits.Length];
            List<int2> spots = new();
            for (int j = r; j < side - r; j++)
            for (int i = r; i < side - r; i++){
                float own = v[(j * side + i) * 2], c = v[(j * side + i) * 2 + 1];
                if (own < _worldGen.WaterLevel) continue;
                float top = own;
                for (int dj = -r; dj <= r; dj++)
                for (int di = -r; di <= r; di++)
                    if (di * di + dj * dj <= r * r) top = math.max(top, v[((j + dj) * side + i + di) * 2]);
                land++;
                bool m = c >= FloraPass.FootBeltMinContinentalness;
                if (m) massif++;
                if (top - own >= FloraPass.FootBeltRise && m && spots.Count < 40 && spots.All(q => math.distance(q, points[j * side + i]) > 256f))
                    spots.Add(points[j * side + i]);
                for (int k = 0; k < limits.Length; k++)
                    if (top - own >= limits[k]){
                        over[k]++;
                        if (m) overMassif[k]++;
                    }
            }

            System.Text.StringBuilder sb = new();
            sb.AppendLine($"foot field over {2 * half}² blocks: land points {land}, of them C ≥ {FloraPass.FootBeltMinContinentalness}: {massif}");
            for (int k = 0; k < limits.Length; k++)
                sb.AppendLine($"rise ≥ {limits[k]}: land {100.0 * over[k] / math.max(1, land):F1} %, massif {100.0 * overMassif[k] / math.max(1, massif):F1} %");
            sb.AppendLine("belt spots (chunk): " + string.Join(" ", spots.Select(q => $"{q.x},{q.y}({(int)math.floor(q.x / 32f)},{(int)math.floor(q.y / 32f)})")));
            TestContext.WriteLine(sb.ToString());
        }

        [Test]
        public void Ring_PositionRuleDecisionsEqualTheOwningChunks(){
            List<string> failures = new();
            int reach = _worldGen.FloraReach, side = FloraPass.ProbeGridSide, off = DensityLayout.FloraRing;
            long beltAnchors = 0, fadeAnchors = 0, bandAnchors = 0, ringPositionAnchors = 0;
            foreach (int2 centre in Centres()){
                DensityProbeResult a = Probe(centre);
                for (int x = -reach; x < Size + reach; x++)
                for (int z = -reach; z < Size + reach; z++){
                    int ia = (x + off) * side + z + off;
                    int rule = a.FloraRule[ia];
                    bool own = x >= 0 && x < Size && z >= 0 && z < Size;
                    if (rule >= 0 && a.FloraAnchor[ia] != 0){
                        FloraRuleDef def = _worldGen.FloraRules[rule];
                        byte checks = def.PositionChecks;
                        if (own && (checks & FloraRuleDef.CheckFootBelt) != 0) beltAnchors++;
                        if (own && (checks & FloraRuleDef.CheckFade) != 0) fadeAnchors++;
                        if (own && (checks & FloraRuleDef.CheckBand) != 0) bandAnchors++;
                        if (!own && checks != 0) ringPositionAnchors++;
                        if (own) CheckLine(def, a, x, z, a.FloraTop[ia], $"chunk {centre}, column ({x}, {z}), rule {rule}", failures);
                    }

                    if (own) continue;
                    int2 d = Owner(x, z, out int lx, out int lz);
                    DensityProbeResult b = Probe(centre + d);
                    int ib = (lx + off) * side + lz + off;
                    int ruleA = FloraPlacement.IsMultiBlock(rule, _worldGen) ? rule : -1;
                    int ruleB = FloraPlacement.IsMultiBlock(b.FloraRule[ib], _worldGen) ? b.FloraRule[ib] : -1;
                    string where = $"chunk {centre}, column ({x}, {z})";
                    if (ruleA != ruleB) failures.Add($"{where}: ring rule {ruleA}, owner rule {ruleB}");
                    if (a.FloraAnchor[ia] != b.FloraAnchor[ib]) failures.Add($"{where}: ring anchor {a.FloraAnchor[ia]}, owner anchor {b.FloraAnchor[ib]}");
                }
            }

            TestContext.WriteLine($"anchors in the centre chunks: foot belt {beltAnchors}, thinning {fadeAnchors}, krummholz {bandAnchors}; " +
                                  $"position-rule anchors in the rings {ringPositionAnchors}");
            Assert.IsEmpty(failures, $"{failures.Count} decisions differ or lie off their line:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(beltAnchors, 0, "the foot belt grows plants on the massif chunks");
            Assert.Greater(fadeAnchors, 0, "the thinning mountain forest grows on the massif chunks");
            Assert.Greater(bandAnchors, 0, "the krummholz grows on the massif chunks");
            Assert.Greater(ringPositionAnchors, 0, "the rings hold position-rule anchors, so the equality covers them");
        }

        /// <summary>
        ///     The line an anchor's tree-line checks measured from, checked against the probe's own climate: below the
        ///     meadow edge (floor(ceiling + tree-line wobble)) for a rule with a ceiling, and 1 … band blocks under the line
        ///     for a band rule (DEC-777, AD-180).
        /// </summary>
        private static void CheckLine(in FloraRuleDef d, DensityProbeResult p, int x, int z, int top, string where, List<string> failures){
            if ((d.PositionChecks & (FloraRuleDef.CheckCeiling | FloraRuleDef.CheckBand)) == 0) return;
            int c = x * Size + z;
            int line = p.TreeLine[c];
            if ((d.PositionChecks & FloraRuleDef.CheckCeiling) != 0){
                int meadow = (int)math.floor(d.TreeLineCeiling + p.TreeLineWobble[c]);
                if (top >= meadow) failures.Add($"{where}: top {top} at or above the meadow edge {meadow}");
                line = math.min(line, meadow);
            }

            if ((d.PositionChecks & FloraRuleDef.CheckBand) != 0 && (line - top < 1 || line - top > d.TreeLineBand))
                failures.Add($"{where}: top {top} is {line - top} under the line {line}, outside the band 1…{d.TreeLineBand}");
        }
    }
}
