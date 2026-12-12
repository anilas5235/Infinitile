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
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, ids.Id, Allocator.Persistent);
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

        private static IEnumerable<int2> Centres(){
            return DensityFixture.Chunks(DensityChunkClass.Massif).Take(4).Concat(DensityFixture.Chunks(DensityChunkClass.TallMassif).Take(2));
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
            int fade = 0, band = 0, cold = 0;
            foreach (Biome biome in settings.Biomes.Biomes)
            foreach (FloraRule rule in biome.FloraRules){
                if (rule.OnlyInFootBelt) belt[biome.name] = belt.TryGetValue(biome.name, out int n) ? n + 1 : 1;
                if (rule.TreeLineFade > 0){
                    fade++;
                    Assert.AreEqual("Mountain", biome.name, "only the mountain forest thins out under the tree line");
                }

                if (rule.TreeLineBand > 0){
                    band++;
                    Assert.IsTrue(rule.StopsAtTreeLine, "the krummholz band ends at the tree line");
                }

                bool granite = rule.TemplateSwaps != null && rule.TemplateSwaps.Any(s => s.To && s.To.name == "Granite");
                if (!granite) continue;
                cold++;
                // DEC-719: lone granite erratics in the Taiga and in Plains colder than T −0.087, spread evenly.
                Assert.That(biome.name, Is.EqualTo("Taiga").Or.EqualTo("Plains"));
                Assert.AreEqual(0f, rule.DensityInfluence, $"{biome.name}: erratics follow no density noise");
                if (biome.name == "Plains") Assert.LessOrEqual(rule.TemperatureRange.y, -0.087f, "Plains erratics only on the cold side");
            }

            CollectionAssert.AreEquivalent(new[]{ "Mountain", "Taiga", "Forest", "Plains", "Savanna", "Jungle" }, belt.Keys, "the biomes with a foot belt (DEC-717)");
            Assert.AreEqual(4, fade, "Mountain spruce, pine and the belt's spruce and larch thin out");
            Assert.AreEqual(1, band, "one krummholz rule");
            Assert.AreEqual(2, cold, "one erratic rule each in the Taiga and the Plains");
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
                        byte checks = _worldGen.FloraRules[rule].PositionChecks;
                        if (own && (checks & FloraRuleDef.CheckFootBelt) != 0) beltAnchors++;
                        if (own && (checks & FloraRuleDef.CheckFade) != 0) fadeAnchors++;
                        if (own && (checks & FloraRuleDef.CheckBand) != 0) bandAnchors++;
                        if (!own && checks != 0) ringPositionAnchors++;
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
            Assert.IsEmpty(failures, $"{failures.Count} decisions differ:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(beltAnchors, 0, "the foot belt grows plants on the massif chunks");
            Assert.Greater(fadeAnchors, 0, "the thinning mountain forest grows on the massif chunks");
            Assert.Greater(ringPositionAnchors, 0, "the rings hold position-rule anchors, so the equality covers them");
        }
    }
}
