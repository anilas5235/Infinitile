using System.Collections.Generic;
using System.Linq;
using Engine.Editor.WorldGen;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Biomes;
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
    ///     River and lake banks in the shipped world (AD-182, DEC-497, DEC-711…714): sand stays on sea shores (the coast band,
    ///     continentalness below −0.11) and on Desert and Badlands banks; inland banks are grass with a lip on steep banks,
    ///     mud in a narrow strip in Jungle and Swamp. Reeds stand on bank columns or in water at most one deep, lily pads
    ///     float on water one to three deep, and the bank trees a chunk decides for its ring equal the owning chunk's.
    /// </summary>
    [Category(TestAreas.Water)]
    public class DensityBankTests{
        private const int Size = DensityLayout.ChunkSize;
        private const int Height = DensityLayout.Height;
        private const string ShippedSettingsPath = "Assets/EngineSettings/WorldGenSettings.asset";

        /// <summary>The coast band's edge in the rules, and the margin kept from it (the test interpolates the lattice corners itself).</summary>
        private const float CoastEdge = -0.11f, Margin = 0.02f;

        /// <summary>The rules' near_water distance, the mud strip's, and the shore rule's cliff rise.</summary>
        private const int NearWater = 16, MudStrip = 6, CliffRise = 3;

        private CompiledNoiseGraph _graph;
        private WorldGenConfig _worldGen;
        private FixtureVoxelIds _ids;
        private BiomeLayout _layout;
        private readonly Dictionary<int2, DensityProbeResult> _probes = new();
        private List<int2> _rivers, _coasts;

        [OneTimeSetUp]
        public void SetUp(){
            GraphCompileResult r = ShippedNoiseGraph.Compile();
            Assert.IsTrue(r.Succeeded, string.Join("\n", r.Messages));
            _graph = r.Graph;
            _ids = new FixtureVoxelIds();
            WorldGenSettings shipped = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            _worldGen = shipped.ToConfigWithVoxelIds((int)DensityFixture.Seed, _ids.Id, Allocator.Persistent, inLiquidOf: _ids.InLiquidOf);
            _worldGen.Seed = DensityFixture.Seed;
            _ids = DensityFixture.UseShippedSurface(ref _worldGen, _graph);
            _layout = BiomeLayout.FromBiomeSet(AssetDatabase.LoadAssetAtPath<BiomeSet>(DensityFixture.BiomeSetPath));
            FindChunks(out _rivers, out _coasts);
        }

        [OneTimeTearDown]
        public void TearDown(){
            foreach (DensityProbeResult p in _probes.Values) p.Dispose();
            _probes.Clear();
            _worldGen.Dispose();
            _graph?.Dispose();
        }

        /// <summary>
        ///     Chunks of the shipped world whose centre lies in an inland river (river output ≥ 0.5, continentalness ≥ 0) and
        ///     chunks on the sea shore (continentalness in the coast band, the preliminary surface near the sea level), at
        ///     least 6 chunks apart, nearest to the origin first.
        /// </summary>
        private void FindChunks(out List<int2> rivers, out List<int2> coasts){
            const int half = 64;
            List<int2> chunks = new();
            for (int cx = -half; cx <= half; cx++)
            for (int cz = -half; cz <= half; cz++)
                chunks.Add(new int2(cx, cz));
            chunks = chunks.OrderBy(c => math.abs(c.x) + math.abs(c.y)).ThenBy(c => c.x).ThenBy(c => c.y).ToList();
            int2[] points = chunks.Select(c => c * Size + Size / 2).ToArray();
            string[] outputs ={ GraphOutputs.River, GraphOutputs.Continentalness, GraphOutputs.PreliminarySurface };
            float[] v = GraphEvaluator.SamplePoints(_graph, DensityFixture.Seed, points, outputs, out _);
            rivers = new List<int2>();
            coasts = new List<int2>();
            for (int i = 0; i < chunks.Count; i++){
                float river = v[i * 3], c = v[i * 3 + 1], surface = v[i * 3 + 2];
                if (river >= 0.5f && c >= 0f && rivers.Count < 12 && Apart(rivers, chunks[i])) rivers.Add(chunks[i]);
                if (c >= -0.17f && c < -0.13f && math.abs(surface - _worldGen.WaterLevel) <= 3f && coasts.Count < 8 && Apart(coasts, chunks[i]))
                    coasts.Add(chunks[i]);
            }

            TestContext.WriteLine($"river chunks: {string.Join(" ", rivers)}; coast chunks: {string.Join(" ", coasts)}");
        }

        private static bool Apart(List<int2> list, int2 c){
            return list.All(q => math.cmax(math.abs(q - c)) >= 6);
        }

        private DensityProbeResult Probe(int2 chunk){
            if (!_probes.TryGetValue(chunk, out DensityProbeResult p)){
                p = DensityProbe.RunFlora(_graph, _worldGen, chunk * Size);
                _probes[chunk] = p;
            }

            return p;
        }

        /// <summary>The rules' near_water on the probe's wet flags: a wet probe (multiples of 4 of the padded biome map) within <paramref name="r" /> blocks.</summary>
        private static bool NearWet(DensityProbeResult p, int x, int z, int r){
            const int span = DensityLayout.BiomeSpan, pad = DensityLayout.BiomePadding;
            int px = x + pad, pz = z + pad;
            int x0 = math.max(0, px - r), x1 = math.min(span - 1, px + r), z0 = math.max(0, pz - r), z1 = math.min(span - 1, pz + r);
            for (int qz = (z0 + 3) & ~3; qz <= z1; qz += 4)
            for (int qx = (x0 + 3) & ~3; qx <= x1; qx += 4){
                int dx = qx - px, dz = qz - pz;
                if (dx * dx + dz * dz <= r * r && p.PaddedWet[qz * span + qx] != 0) return true;
            }

            return false;
        }

        /// <summary>The continentalness of every chunk column, [x · 32 + z], bilinear between the lattice corners as the rules read it.</summary>
        private float[] Continentalness(int2 chunk){
            const int cell = DensityLayout.CellXZ, n = Size / cell + 1;
            int2[] corners = new int2[n * n];
            for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                corners[i * n + j] = chunk * Size + new int2(i, j) * cell;
            float[] l = GraphEvaluator.SamplePoints(_graph, DensityFixture.Seed, corners, new[]{ GraphOutputs.Continentalness }, out _);
            float[] c = new float[Size * Size];
            for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++){
                int i = x / cell, j = z / cell;
                float fx = (x - i * cell) / (float)cell, fz = (z - j * cell) / (float)cell;
                float a = math.lerp(l[i * n + j], l[(i + 1) * n + j], fx), b = math.lerp(l[i * n + j + 1], l[(i + 1) * n + j + 1], fx);
                c[x * Size + z] = math.lerp(a, b, fz);
            }

            return c;
        }

        private bool Named(int biome, params string[] names){
            return names.Contains(_layout.NameOf(biome));
        }

        [Test]
        public void ShippedRules_CarryTheBankFlora(){
            WorldGenSettings settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(ShippedSettingsPath);
            Assert.IsNotNull(settings, ShippedSettingsPath);
            HashSet<string> bank = new(), lilies = new();
            foreach (Biome biome in settings.Biomes.Biomes)
            foreach (FloraRule rule in biome.FloraRules){
                string what = $"{biome.name}: {(rule.SpeciesVoxel ? rule.SpeciesVoxel.name : rule.TemplateSet ? rule.TemplateSet.name : "?")}";
                // The density generator's beach ground is sand; the Swamp's bank plants carry the bank flag instead.
                Assert.IsFalse(rule.RequiresBeachGround, $"{what} needs beach ground");
                if (rule.RequiresBankGround) bank.Add(biome.name);
                if (rule.SpeciesVoxel && rule.SpeciesVoxel.name == "LilyPad"){
                    lilies.Add(biome.name);
                    Assert.IsTrue(rule.RequiresWaterGround, $"{what}: lily pads float on water");
                    Assert.IsTrue(rule.RequiresBankGround, $"{what}: lily pads only inland of the coast band (DEC-785)");
                    Assert.AreEqual(-3, rule.MinHeightAboveWater, $"{what}: lily pads on water 1–3 deep");
                }

                if (rule.SpeciesVoxel && rule.SpeciesVoxel.name == "Reeds" && rule.RequiresBankGround)
                    Assert.GreaterOrEqual(rule.MinHeightAboveWater, -1, $"{what}: bank reeds stand in water at most 1 deep");
                if (rule.SpeciesVoxel && rule.SpeciesVoxel.name == "Reeds"){
                    Assert.AreEqual(("ReedsTall", "ReedsTallTop"), (rule.TallVoxel ? rule.TallVoxel.name : null, rule.TallTopVoxel ? rule.TallTopVoxel.name : null), $"{what}: the tall form");
                    Assert.GreaterOrEqual(rule.MinHeightAboveWater, biome.name == "Swamp" ? -2 : -1, $"{what}: tall reeds in shallow water only");
                }
            }

            CollectionAssert.AreEquivalent(new[]{ "Plains", "CherryGrove", "Forest", "BirchForest", "AutumnForest", "Taiga", "Savanna", "Jungle", "Swamp", "Desert" }, bank, "the biomes with bank flora");
            CollectionAssert.AreEquivalent(new[]{ "Plains", "CherryGrove", "Forest", "BirchForest", "AutumnForest", "Swamp" }, lilies, "lily pads: the Swamp and calm water in Forest (and its children, AD-184) and Plains (and the Cherry Grove, AD-184, DEC-713)");
        }

        /// <summary>
        ///     Dry columns 0–1 above the water within the rules' near-water distance: inland (continentalness above the coast
        ///     band) outside Desert, Badlands and the frozen banks no sand; in Jungle within the mud strip mud; on the
        ///     sea shores of the coast band sand on most flat shore columns.
        /// </summary>
        [Test]
        public void Banks_SandOnlyOnSeaShores_MudInJungle(){
            int sand = _ids.ByName("std:Sand"), redSand = _ids.ByName("std:SandRed"), mud = _ids.ByName("std:Mud");
            int surfaceY = _worldGen.WaterLevel - 1;
            List<string> failures = new();
            Dictionary<string, int> inland = new(), muddy = new();
            int shore = 0, shoreSand = 0;
            foreach (int2 chunk in _rivers.Concat(_coasts).Concat(SwampChunks)){
                DensityProbeResult p = Probe(chunk);
                float[] c = Continentalness(chunk);
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int col = x * Size + z, top = p.Heightmap[col];
                    if (top < 0 || top - surfaceY < 0 || top - surfaceY >= 2 || p.Rise[col] >= CliffRise || p.FrozenRiver[col] != 0) continue;
                    if (!NearWet(p, x, z, NearWater)) continue;
                    int biome = p.Surface[col];
                    if (biome >= _worldGen.BiomeCount || _layout.Biomes[biome].IsWater) continue;
                    int block = p.Voxels[col * Height + top];
                    string name = _layout.NameOf(biome), where = $"chunk {chunk}, column ({x}, {z}), {name}, C {c[col]:F3}: {_ids.Name(block)}";
                    if (c[col] >= CoastEdge + Margin){
                        if (Named(biome, "Desert", "Badlands")) continue;
                        inland[name] = inland.TryGetValue(name, out int n) ? n + 1 : 1;
                        if (block == sand || block == redSand) failures.Add($"{where}: sand on an inland bank");
                        if (Named(biome, "Jungle") && NearWet(p, x, z, MudStrip)){
                            muddy[name] = muddy.TryGetValue(name, out int m) ? m + 1 : 1;
                            if (block != mud) failures.Add($"{where}: no mud in the strip along the water");
                        }
                    }
                    else if (c[col] < CoastEdge - Margin && Named(biome, "Plains", "CherryGrove", "Forest", "BirchForest", "AutumnForest", "Taiga", "Savanna", "Jungle")){
                        shore++;
                        if (block == sand) shoreSand++;
                    }
                }
            }

            TestContext.WriteLine($"inland bank columns: {string.Join(", ", inland.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value}"))}; " +
                                  $"mud strip: {string.Join(", ", muddy.Select(k => $"{k.Key} {k.Value}"))}; sea shore columns {shore}, sand {shoreSand}");
            Assert.IsEmpty(failures, $"{failures.Count} bank columns:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(inland.Values.Sum(), 200, "the river chunks hold inland banks");
            Assert.Greater(shore, 50, "the coast chunks hold sea shores");
            Assert.Greater(shoreSand, shore / 2, "sea shores keep their sand");
        }

        /// <summary>The reeds of one column: none, the short plant, or the tall form with its lower part, in-water part and top.</summary>
        private enum Reed{
            None,
            Short,
            TallOnLand,
            TallInWater
        }

        /// <summary>
        ///     The reeds on column (x, z) and the rules they break: short reeds stand on dry ground; the tall form stands on the
        ///     floor of water at most <paramref name="deepest" /> deep and reaches 1 or 2 blocks above it, or is two blocks tall
        ///     right at the water (DEC-1064…1067). No part lies anywhere else.
        /// </summary>
        private Reed ReedAt(DensityProbeResult p, int x, int z, int deepest, out int above, out string error){
            int tall = _ids.ByName("std:ReedsTall"), top = _ids.ByName("std:ReedsTallTop"), wet = _ids.InLiquidOf((ushort)tall);
            int reeds = _ids.ByName("std:Reeds"), col = x * Size + z, ground = p.Heightmap[col], level = _worldGen.WaterLevel;
            int first = p.Voxels[col * Height + ground + 1], depth = math.max(0, level - 1 - ground), y = ground + 1;
            above = 0;
            error = null;
            if (first == reeds){
                if (depth > 0) error = "short reeds in the water";
                y++;
            }
            else if (first == tall || first == wet){
                for (; p.Voxels[col * Height + y] == (y < level ? wet : tall); y++){ }
                if (p.Voxels[col * Height + y] != top) error = $"no top at y {y}";
                above = y - math.max(ground, level - 1);
                if (above < 1 || above > 2 || depth == 0 && above != 2) error = $"{above} blocks high over water {depth} deep";
                if (depth > deepest) error = $"in water {depth} deep";
                if (depth == 0 && !AtEdge(p, x, z, 1)) error = "tall away from the water";
                y++;
            }

            for (int k = y; k < math.min(Height, ground + 6); k++)
                if (p.Voxels[col * Height + k] is var id && (id == reeds || id == tall || id == wet || id == top)) error = $"a loose reed part at y {k}";
            return first == reeds ? Reed.Short : first == tall || first == wet ? depth > 0 ? Reed.TallInWater : Reed.TallOnLand : Reed.None;
        }

        /// <summary>Swamp chunks with water two deep, found once by a scan of the shipped world.</summary>
        private static readonly int2[] SwampChunks ={ new int2(62, 33), new int2(16, 87) };

        /// <summary>
        ///     Reeds stand on the ground, never on the water: short on land, tall in water at most one deep (two in the Swamp) and
        ///     for about a third right at the water (DEC-1064…1067). Outside the Swamp, whose own reeds also grow off the banks,
        ///     they stand on bank columns. Every lily pad sits on the water surface over water one to three deep. On the river and
        ///     the shore chunks no reed and no lily pad lies in the coast band (bank ground is inland, DEC-785).
        /// </summary>
        [Test]
        public void BankPlants_StandOnBanksAndInShallowWater(){
            int lily = _ids.ByName("std:LilyPad"), water = _ids.ByName("std:Water");
            int swamp = _layout.IdOf("Swamp"), level = _worldGen.WaterLevel;
            List<string> failures = new();
            int lilyCount = 0, twoAbove = 0, edgeShort = 0;
            int[] count = new int[4];
            foreach (int2 chunk in _rivers.Concat(_coasts).Concat(SwampChunks)){
                DensityProbeResult p = Probe(chunk);
                float[] c = Continentalness(chunk);
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int col = x * Size + z, top = p.Heightmap[col];
                    if (top < 0) continue;
                    int4 blend = p.BlendBiomes[col];
                    float4 w = p.BlendWeights[col];
                    bool nearSwamp = math.any((blend == swamp) & (w > 0f));
                    string where = $"chunk {chunk}, column ({x}, {z}), top {top}";
                    Reed reed = ReedAt(p, x, z, nearSwamp ? 2 : 1, out int above, out string error);
                    if (error != null) failures.Add($"{where}: {error}");
                    count[(int)reed]++;
                    if (reed == Reed.TallInWater && above == 2) twoAbove++;
                    if (reed == Reed.Short && AtEdge(p, x, z, 1)) edgeShort++;
                    if (reed != Reed.None && !nearSwamp){
                        if (c[col] < CoastEdge - Margin) failures.Add($"{where}: reeds in the coast band, C {c[col]:F3}");
                        if (top - (level - 1) >= FloraPass.BankHeight || !NearWet(p, x, z, FloraPass.BankReach)) failures.Add($"{where}: reeds off the bank");
                    }

                    for (int y = top + 1; y < math.min(Height, top + 5); y++){
                        if (p.Voxels[col * Height + y] != lily) continue;
                        lilyCount++;
                        if (c[col] < CoastEdge - Margin) failures.Add($"{where}: lily pad in the coast band, C {c[col]:F3}");
                        if (y != level || p.Voxels[col * Height + y - 1] != water || level - 1 - top > 3)
                            failures.Add($"{where}: lily pad not on the surface of water 1–3 deep");
                    }
                }
            }

            int inWater = count[(int)Reed.TallInWater], onLand = count[(int)Reed.TallOnLand];
            TestContext.WriteLine($"shore columns with reeds: short {count[(int)Reed.Short]}, tall on land {onLand} (short at the edge {edgeShort}), in water {inWater}, " +
                                  $"of them two above {twoAbove}; lily pads {lilyCount}");
            Assert.IsEmpty(failures, $"{failures.Count} bank plants:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(inWater, 40, "tall reeds stand in the shallows");
            Assert.That((float)twoAbove / inWater, Is.InRange(0.1f, 0.4f), "about a quarter reaches two blocks above the water");
            Assert.That((float)onLand / math.max(1, onLand + edgeShort), Is.InRange(0.18f, 0.5f), "about a third at the edge is tall");
            Assert.Greater(lilyCount, 0, "lily pads grow on calm water");
        }

        /// <summary>Two flat swamp chunks, then swamps where a hill was lowered to the water.</summary>
        private static readonly int2[] LoweredSwampChunks ={ new(62, 27), new(63, 35), new(198, -112), new(199, -112), new(198, -111), new(455, -219), new(455, -218), new(456, -219) };

        /// <summary>
        ///     The swamp is flat, wet ground at the water (DEC-1193, DEC-1195): no higher than the hummocks, with pools, whose bed is
        ///     mud or peat; mud and peat on the ground lie at the water and at most one block above it. Moss is a small minority,
        ///     and no side that shows is brown earth or rock.
        /// </summary>
        [Test]
        public void Swamp_LiesAtTheWater_WithMudOnlyThere(){
            const int highest = 7, highestMud = 1;
            int mud = _ids.ByName("std:Mud"), peat = _ids.ByName("std:Peat"), swamp = _layout.IdOf("Swamp"), surfaceY = _worldGen.WaterLevel - 1;
            int moss = _ids.ByName("std:Moss"), dry = 0, mossy = 0;
            int[] wrongSides ={ _ids.ByName("std:Grass"), _ids.ByName("std:Dirt"), _ids.ByName("std:DirtCoarse"), _ids.ByName("std:Stone") };
            int[] wrongBeds = { _ids.ByName("std:Sand"), _ids.ByName("std:Clay"), _ids.ByName("std:Gravel"), _ids.ByName("std:Stone"), _ids.ByName("std:Dirt") };
            List<string> failures = new();
            int[] columns = new int[highest + 2], patches = new int[highest + 2];
            int pools = 0;
            foreach (int2 chunk in SwampChunks.Concat(LoweredSwampChunks)){
                DensityProbeResult p = Probe(chunk);
                for (int col = 0; col < Size * Size; col++){
                    if (p.Surface[col] != swamp) continue;
                    int above = p.Heightmap[col] - surfaceY, block = p.Voxels[col * Height + p.Heightmap[col]];
                    string where = $"chunk {chunk}, column ({col / Size}, {col % Size}): {_ids.Name(block)} {above} above the water";
                    if (above < 0){
                        pools++;
                        if (wrongBeds.Contains(block)) failures.Add(where + ", in a bed");
                        continue;
                    }

                    int row = math.min(above, highest + 1);
                    columns[row]++;
                    if (above > highest) failures.Add(where + ", too high for a swamp");
                    dry++;
                    if (block == moss) mossy++;
                    for (int d = 0, drop = math.min(Drop(p, col), 4); d < drop; d++)
                        if (p.Voxels[col * Height + p.Heightmap[col] - d] is var side && wrongSides.Contains(side)) failures.Add($"{where}, {_ids.Name(side)} shows {d} below the top");
                    if (block != mud && block != peat) continue;
                    patches[row]++;
                    if (above > highestMud) failures.Add(where + ", not at the water");
                }
            }

            TestContext.WriteLine($"moss on {mossy} of {dry} dry columns");
            TestContext.WriteLine($"blocks above the water 0…{highest} and higher: columns {string.Join(" ", columns)}; mud or peat {string.Join(" ", patches)}; under water {pools}");
            Assert.IsEmpty(failures, $"{failures.Count} columns:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(pools, 1000, "the swamps hold pools");
            Assert.Less(mossy * 8, dry, "moss is a small minority");
            Assert.Greater(patches[0] + patches[1], 100, "mud and peat lie at the water");
        }

        /// <summary>Two swamps of the shipped world whose ground was lowered into a canyon and into caves.</summary>
        private static readonly int2[] CaveUnderSwamp ={ new(344, -21), new(197, -114) };

        /// <summary>
        ///     No cave, canyon or carved tunnel opens the ground of a swamp: the graph shuts the cave mouths, the canyons end
        ///     before it as before water, and the cave carver keeps the top blocks.
        /// </summary>
        [Test]
        public void Swamp_HasNoHoleInItsGround(){
            int swamp = _layout.IdOf("Swamp"), columns = 0, carved = 0;
            List<string> failures = new();
            foreach (int2 at in CaveUnderSwamp)
            for (int cx = -2; cx <= 2; cx++)
            for (int cz = -2; cz <= 2; cz++){
                DensityProbeResult p = Probe(at + new int2(cx, cz));
                for (int col = 0; col < Size * Size; col++){
                    if (p.Surface[col] != swamp) continue;
                    columns++;
                    int top = p.Heightmap[col];
                    // A pond's water or bank lies up to two blocks under the ground it was dug into.
                    int ground = top;
                    while (ground > 0 && p.Voxels[col * Height + ground] == 0) ground--;
                    if (top - ground > 2) failures.Add($"chunk {at + new int2(cx, cz)}, column ({col / Size}, {col % Size}): open from y {top} down to {ground}");
                    for (int y = top - 40; y < top - 20; y++)
                        if (p.Solid[col * Height + y] >= 2) carved++;
                }
            }

            TestContext.WriteLine($"{columns} swamp columns, {failures.Count} open, {carved} carved voxels 20 to 40 below");
            Assert.Greater(columns, 10000, "the chunks hold swamp");
            Assert.Greater(carved, 0, "there are caves further down");
            Assert.IsEmpty(failures, $"{failures.Count} columns:\n" + string.Join("\n", failures.Take(12)));
        }

        /// <summary>How much lower the lowest direct neighbour column inside the chunk lies.</summary>
        private static int Drop(DensityProbeResult p, int col){
            int x = col / Size, z = col % Size, top = p.Heightmap[col], low = top;
            if (x > 0) low = math.min(low, p.Heightmap[col - Size]);
            if (x < Size - 1) low = math.min(low, p.Heightmap[col + Size]);
            if (z > 0) low = math.min(low, p.Heightmap[col - 1]);
            if (z < Size - 1) low = math.min(low, p.Heightmap[col + 1]);
            return top - low;
        }

        /// <summary>
        ///     The belt over which the land falls to the swamp ends inside the swamp's climate box (DEC-1195): no swamp stays on a
        ///     hill, and no pool lies outside. Fails when the box moves and the graph's swamp_weight does not.
        /// </summary>
        [Test]
        public void LoweredGround_FitsTheSwampsClimateBox(){
            const int side = 320, step = 96;
            int swamp = _layout.IdOf("Swamp"), count = 0, high = 0, max = 0;
            float2[] at = new float2[side * side];
            for (int i = 0; i < at.Length; i++) at[i] = new float2(i % side - side / 2, i / side - side / 2) * step;
            using BiomeColumns c = BiomeColumnSampler.Sample(_graph, _worldGen.Layout, DensityFixture.Seed, at, true, true, _worldGen.WaterLevel);
            for (int i = 0; i < at.Length; i++){
                if (c.Biome[i] != swamp || c.Wet[i] != 0) continue;
                count++;
                max = math.max(max, c.Top[i]);
                if (c.Top[i] > _worldGen.WaterLevel + 9) high++;
            }

            TestContext.WriteLine($"{count} dry swamp columns, the highest at y {max}, {high} more than 9 above the water level");
            Assert.Greater(count, 300, "the sample holds swamp");
            Assert.Less(high, count / 100 + 1, "the swamp lies at the water");
        }

        /// <summary>
        ///     A pond of 65 columns in the coast band, a dent of the small noise in ground that lies above the water: it gives no
        ///     sand, its banks are the ground of the biome. A real lake begins 22 columns further west and keeps its beach: with
        ///     the pond filled in, the same columns lie in it.
        /// </summary>
        [Test]
        public unsafe void Ponds_HaveNoSand(){
            const int span = DensityLayout.BiomeSpan, pad = DensityLayout.BiomePadding;
            int2 pond = new(-879, -7044), origin = pond - new int2(22, 16);
            int sand = _ids.ByName("std:Sand"), bank = 0, lakeSand = 0;
            byte[] wet = new byte[span * span], filled = new byte[span * span];
            for (int z = 0; z < span; z++)
            for (int x = 0; x < span; x++){
                int2 at = origin + new int2(x, z) - pad, chunk = (int2)math.floor((float2)at / Size);
                wet[z * span + x] = filled[z * span + x] = Probe(chunk).PaddedWetAt(at.x - chunk.x * Size, at.y - chunk.y * Size) ? (byte)1 : (byte)0;
            }

            int Index(int2 at) => (at.y - origin.y + pad) * span + at.x - origin.x + pad;
            List<int2> body = Enumerable.Range(0, 41 * 41).Select(i => pond + new int2(i % 41 - 20, i / 41 - 20)).Where(at => filled[Index(at)] != 0)
                .OrderBy(at => math.lengthsq(at - pond)).Take(1).ToList();
            Assert.IsNotEmpty(body, "the pond is there");
            filled[Index(body[0])] = 0;
            for (int i = 0; i < body.Count; i++)
                for (int k = 0; k < 9; k++){
                    int2 at = body[i] + new int2(k % 3 - 1, k / 3 - 1);
                    if (math.cmax(math.abs(at - pond)) > 20 || filled[Index(at)] == 0) continue;
                    filled[Index(at)] = 0;
                    body.Add(at);
                }

            Assert.That(body.Count, Is.InRange(50, 90), "a body of water of its own");
            List<string> failures = new();
            ShoreMap with = ShoreMap.Allocate(Allocator.Temp), without = ShoreMap.Allocate(Allocator.Temp);
            fixed (byte* a = wet, b = filled){
                ShorePass.Make(ref with, a);
                ShorePass.Make(ref without, b);
                for (int x = pond.x - 20; x <= pond.x + 11; x++)
                for (int z = pond.y - 18; z <= pond.y + 17; z++){
                    int2 at = new(x, z), chunk = (int2)math.floor((float2)at / Size), local = at - chunk * Size, rel = at - origin;
                    DensityProbeResult p = Probe(chunk);
                    if (p.PaddedWetAt(local.x, local.y)) continue; // its floor may be sand
                    int col = local.x * Size + local.y, top = p.Heightmap[col];
                    float near = body.Min(w => math.distance(w, at));
                    if (top >= 0 && top < _worldGen.WaterLevel + 2 && near < 6f) bank++;
                    float inside = ShorePass.Inside(ref with, rel.x, rel.y, 3.4f, 14f, out _), lake = ShorePass.Inside(ref without, rel.x, rel.y, 3.4f, 14f, out _);
                    if (inside > lake) failures.Add($"{at}: the pond widens the beach from {lake} to {inside}");
                    if (top < 0 || p.Voxels[col * Height + top] != sand) continue;
                    if (near < 6f || lake < -4f) failures.Add($"{at}, y {top}: sand {near:F1} from the pond, {lake:F1} inside the lake's beach");
                    else lakeSand++;
                }
            }

            with.Free(Allocator.Temp);
            without.Free(Allocator.Temp);
            TestContext.WriteLine($"pond columns {body.Count}, bank columns {bank}, sand of the lake {lakeSand}");
            Assert.IsEmpty(failures, $"{failures.Count} columns:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(bank, 60, "low banks round the pond");
        }

        /// <summary>
        ///     Ponds of 127 to 132 columns in the Jungle's coast band, two of them close beside a lake with a beach: mud lies at
        ///     the water or not at all, never behind a ring of sand.
        /// </summary>
        [TestCase(-368, -1885)]
        [TestCase(681, -2476)]
        [TestCase(-8431, 7289)]
        public void JunglePonds_HaveNoSandInsideTheMud(int px, int pz){
            const int reach = 24;
            int sand = _ids.ByName("std:Sand"), mud = _ids.ByName("std:Mud"), mudCount = 0, sandCount = 0;
            int2 pond = new(px, pz);
            DensityProbeResult At(int2 at, out int2 local){
                int2 chunk = (int2)math.floor((float2)at / Size);
                local = at - chunk * Size;
                return Probe(chunk);
            }

            bool Wet(int2 at) => At(at, out int2 l).PaddedWetAt(l.x, l.y);
            int Top(int2 at){
                DensityProbeResult p = At(at, out int2 l);
                int col = l.x * Size + l.y, top = p.Heightmap[col];
                return top < 0 || p.PaddedWetAt(l.x, l.y) ? -1 : p.Voxels[col * Height + top];
            }

            List<string> failures = new();
            for (int dz = -reach; dz <= reach; dz++)
            for (int dx = -reach; dx <= reach; dx++){
                int2 at = pond + new int2(dx, dz);
                int block = Top(at);
                if (block == sand) sandCount++;
                if (block != mud) continue;
                mudCount++;
                int best = MudStrip * MudStrip + 1;
                int2 wet = at;
                for (int qz = -MudStrip; qz <= MudStrip; qz++)
                for (int qx = -MudStrip; qx <= MudStrip; qx++)
                    if (qx * qx + qz * qz < best && Wet(at + new int2(qx, qz))){
                        best = qx * qx + qz * qz;
                        wet = at + new int2(qx, qz);
                    }

                for (int step = 1; step < MudStrip; step++){
                    int2 between = (int2)math.round(math.lerp(at, wet, step / (float)MudStrip));
                    if (Top(between) == sand) failures.Add($"mud at {at} behind sand at {between}");
                }
            }

            TestContext.WriteLine($"pond {pond}: mud {mudCount}, sand {sandCount}");
            Assert.IsEmpty(failures, $"{failures.Count}:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(mudCount, 40, "the pond has its mud");
        }

        /// <summary>
        ///     A sea beach of 40 blocks along a straight shore in the shipped world: its edge has no row of one-block teeth, four
        ///     blocks apart, as a hard distance to the probes gives.
        /// </summary>
        [Test]
        public void ABeach_HasNoTeeth(){
            int sand = _ids.ByName("std:Sand"), columns = 0;
            DensityProbeResult p = Probe(new int2(1, 4));
            bool Sand(int x, int z){
                int col = x * Size + z, top = p.Heightmap[col];
                return !p.PaddedWetAt(x, z) && top >= 0 && p.Voxels[col * Height + top] == sand;
            }

            bool Tooth(int x, int z) => z > 0 && z < Size - 1 && Sand(x, z) && !Sand(x, z - 1) && !Sand(x, z + 1) && Sand(x + 1, z - 1) && Sand(x + 1, z + 1);
            for (int x = 0; x < Size - 1; x++)
            for (int z = 0; z < Size; z++){
                if (Sand(x, z)) columns++;
                Assert.IsFalse(Tooth(x, z) && Tooth(x, z + 4) && Tooth(x, z + 8), $"three teeth in a row from {new int2(1, 4) * Size + new int2(x, z)}");
            }

            Assert.Greater(columns, 150, "the beach is there");
        }

        /// <summary>A desert lake, a wide river, a narrow river and a small lake: the 4 × 4 chunks around each.</summary>
        private static readonly int2[] DesertWaters ={ new(-5504, 32), new(-2112, -2944), new(-5152, -160), new(-2364, 4044) };

        /// <summary>A column of the other kind within <paramref name="r" /> columns (the rules' water_edge), across the chunk border.</summary>
        private static bool AtEdge(DensityProbeResult p, int x, int z, int r){
            bool self = p.PaddedWetAt(x, z);
            for (int dx = -r; dx <= r; dx++)
            for (int dz = -r; dz <= r; dz++)
                if (dx * dx + dz * dz <= r * r + 1 && p.PaddedWetAt(x + dx, z + dz) != self) return true;
            return false;
        }

        private static bool Wide(DensityProbeResult p, int x, int z){
            const int pad = DensityLayout.BiomePadding, r = FloraPass.WideWaterReach;
            int n = 0;
            for (int dx = -r; dx <= r; dx++)
            for (int dz = -r; dz <= r; dz++)
                if (((x + dx + pad) & 3) == 0 && ((z + dz + pad) & 3) == 0 && dx * dx + dz * dz <= r * r && x + dx + pad < DensityLayout.BiomeSpan &&
                    z + dz + pad < DensityLayout.BiomeSpan && p.PaddedWetAt(x + dx, z + dz)) n++;
            return n >= FloraPass.WideWaterProbes;
        }

        /// <summary>
        ///     Desert lakes and rivers (DEC-1069…1071): the damp soil lies only within three columns of the water's edge (one at
        ///     narrow water) and two under it, on about half of a wide shore and less of a narrow one, hardly ever as a single
        ///     block. Reeds and grass stand on the ground (reeds also in the shallows), in groups, more on wide shores.
        /// </summary>
        [Test]
        public void DesertShores_HaveDampRunsAndPlantGroups(){
            int loess = _ids.ByName("std:Loess"), surfaceY = _worldGen.WaterLevel - 1;
            int[] plants ={ _ids.ByName("std:Reeds"), _ids.ByName("std:ReedsTall"), _ids.ByName("std:GrassFTall"), _ids.ByName("std:GrassF") };
            int[] grass ={ _ids.ByName("std:GrassFTall"), _ids.ByName("std:GrassF") };
            int[] logs ={ _ids.ByName("std:LogPalm") };
            List<string> failures = new();
            int[] shore = new int[2], damp = new int[2], planted = new int[2];
            int single = 0, bed = 0;
            List<int2> palms = new();
            foreach (int2 at in DesertWaters)
            for (int cx = -2; cx < 2; cx++)
            for (int cz = -2; cz < 2; cz++){
                int2 chunk = (int2)math.floor((float2)at / Size) + new int2(cx, cz);
                DensityProbeResult p = Probe(chunk);
                float[] c = Continentalness(chunk);
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int col = x * Size + z, top = p.Heightmap[col];
                    if (top < 0 || top > surfaceY + 8 || !Named(p.Surface[col], "Desert") || c[col] < CoastEdge + Margin) continue;
                    string where = $"chunk {chunk}, column ({x}, {z}), top {top}";
                    bool soil = p.Voxels[col * Height + top] == loess, wet = p.PaddedWetAt(x, z), wide = Wide(p, x, z);
                    ReedAt(p, x, z, 1, out _, out string reedError);
                    if (reedError != null) failures.Add($"{where}: {reedError}");
                    for (int y = top + 1; y < top + 3; y++){
                        int id = p.Voxels[col * Height + y];
                        if (grass.Contains(id) && y != top + 1) failures.Add($"{where}: {_ids.Name(id)} not on the ground");
                        if (logs.Contains(id) && y == top + 1){
                            palms.Add(chunk * Size + new int2(x, z));
                            if (AtEdge(p, x, z, 1)) failures.Add($"{where}: a palm at the water line");
                        }
                    }

                    if (wet){
                        if (!soil) continue;
                        bed++;
                        if (!AtEdge(p, x, z, 2)) failures.Add($"{where}: damp soil deep in the water");
                        continue;
                    }

                    if (top > surfaceY + 1) continue;
                    if (soil && !AtEdge(p, x, z, wide ? 3 : 1)) failures.Add($"{where}: damp soil away from the water, wide {wide}");
                    if (p.Rise[col] >= CliffRise || !AtEdge(p, x, z, 1)) continue;
                    int k = wide ? 1 : 0;
                    shore[k]++;
                    if (plants.Contains(p.Voxels[col * Height + top + 1])) planted[k]++;
                    if (!soil) continue;
                    damp[k]++;
                    if (x is 0 or Size - 1 || z is 0 or Size - 1) continue;
                    bool alone = true;
                    for (int dx = -1; dx <= 1 && alone; dx++)
                    for (int dz = -1; dz <= 1; dz++){
                        int n = (x + dx) * Size + z + dz;
                        if ((dx != 0 || dz != 0) && p.Voxels[n * Height + p.Heightmap[n]] == loess) alone = false;
                    }

                    if (alone) single++;
                }
            }

            float Share(int[] part, int k){
                return part[k] / math.max(1f, shore[k]);
            }

            TestContext.WriteLine($"shore columns narrow {shore[0]}, wide {shore[1]}; damp {Share(damp, 0):P0} / {Share(damp, 1):P0}; plants {Share(planted, 0):P0} / {Share(planted, 1):P0}; " +
                                  $"single soil blocks {single}, bed soil {bed}; palms {string.Join(" ", palms.Select(a => $"({a.x} {a.y}: {palms.Count(b => math.distancesq(a, b) <= 400) - 1})"))}");
            foreach (int2 a in palms){
                if (palms.Any(b => !a.Equals(b) && math.distancesq(a, b) < 16)) failures.Add($"palm at {a}: another trunk within four blocks");
                if (palms.Count(b => math.distancesq(a, b) <= 64) > 3) failures.Add($"palm at {a}: more than three palms within eight blocks, two groups stand together");
            }

            Assert.IsEmpty(failures, $"{failures.Count} columns:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(shore[0], 200, "narrow shores");
            Assert.Greater(shore[1], 500, "wide shores");
            Assert.That(Share(damp, 1), Is.InRange(0.35f, 0.65f), "damp share of wide shores");
            Assert.That(Share(damp, 0), Is.InRange(0.15f, 0.45f), "damp share of narrow shores");
            Assert.That(Share(planted, 1), Is.InRange(0.12f, 0.35f), "planted share of wide shores");
            Assert.Less(Share(planted, 0), Share(planted, 1), "narrow shores carry fewer plants");
            Assert.Less(single, (damp[0] + damp[1]) * 0.03f, "single soil blocks");
            Assert.Greater(bed, 0, "the soil goes on under water");
        }

        /// <summary>
        ///     Palm groups on the shores of 400 desert chunks with water (DEC-1071): a few, but never fewer than one per 20
        ///     chunks; each group at least 12 columns from the next; every trunk off the water line and not next to another.
        ///     And the single reeds in the shallows: in water 1 deep, at most 5 columns from land, never on rock, every reed whole.
        /// </summary>
        [Test]
        public void DesertShores_HavePalmGroupsAndSingleReeds(){
            int desert = _layout.IdOf("Desert"), log = _ids.ByName("std:LogPalm");
            List<float2> points = new();
            for (int x = -6144; x <= 6144; x += 48)
            for (int z = -6144; z <= 6144; z += 48)
                points.Add(new float2(x, z));
            HashSet<int2> near = new();
            using (BiomeColumns c = BiomeColumnSampler.Sample(_graph, _worldGen.Layout, DensityFixture.Seed, points.ToArray(), true, true, _worldGen.WaterLevel))
                for (int i = 0; i < c.Count; i++)
                    if (c.Wet[i] != 0 && c.Biome[i] == desert && c.Climate[2 * c.Count + i] >= 0f)
                        for (int k = 0; k < 9; k++) near.Add((int2)math.floor(points[i] / Size) + new int2(k % 3 - 1, k / 3 - 1));
            List<int2> chunks = near.OrderBy(q => q.x).ThenBy(q => q.y).Take(400).ToList(), groups = new(), trunks = new();
            List<string> failures = new();
            int wet = _ids.InLiquidOf((ushort)_ids.ByName("std:ReedsTall")), singles = 0, inWater = 0;
            foreach (DensityProbeResult p in Probes.Each(_graph, _worldGen, chunks.Select(c => c * Size), flora: true)){
                int2 chunk = p.Origin / Size;
                failures.AddRange(HalfReeds(p, chunk, out _));
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++){
                    int2 at = chunk * Size + new int2(x, z);
                    int g = (x + DensityLayout.FloraRing) * FloraPass.ProbeGridSide + z + DensityLayout.FloraRing, col = x * Size + z;
                    if (p.FloraAnchor[g] != 0 && p.FloraRule[g] >= 0 && _worldGen.FloraRules[p.FloraRule[g]].GroupCell > 0) groups.Add(at);
                    if (p.Heightmap[col] < 0) continue;
                    int above = p.Voxels[col * Height + p.Heightmap[col] + 1];
                    if (above == wet){
                        inWater++;
                        if (p.FloraRule[g] < 0 || _worldGen.FloraRules[p.FloraRule[g]].MaxShoreDistance == 0) continue;
                        singles++;
                        if (p.Heightmap[col] != _worldGen.WaterLevel - 2) failures.Add($"reed at {at}: the water is not 1 deep");
                        if (!AtEdge(p, x, z, 5)) failures.Add($"reed at {at}: too far from land");
                        if (_worldGen.PlantGroundOf(p.Voxels[col * Height + p.Heightmap[col]]) == (byte)VoxelPlantGround.Rock) failures.Add($"reed at {at}: on rock");
                    }

                    if (above != log) continue;
                    trunks.Add(at);
                    if (AtEdge(p, x, z, 1)) failures.Add($"trunk at {at}: at the water line");
                }
            }

            foreach (int2 a in groups)
                if (groups.Any(b => !a.Equals(b) && math.cmax(math.abs(a - b)) < FloraPlacement.GroupGap + 1)) failures.Add($"group at {a}: another group too near");
            foreach (int2 a in trunks)
                if (trunks.Any(b => !a.Equals(b) && math.distancesq(a, b) < 16)) failures.Add($"trunk at {a}: another trunk within four blocks");
            TestContext.WriteLine($"palm groups at desert water: {groups.Count} with {trunks.Count} trunks in {chunks.Count} chunks; {inWater} reeds in water, {singles} of them single");
            Assert.IsEmpty(failures, string.Join("\n", failures.Take(12)));
            Assert.Greater(groups.Count, chunks.Count / 20, "palm groups at desert water");
            Assert.Greater(trunks.Count, groups.Count, "the groups hold two or three palms");
            Assert.Greater(singles, chunks.Count / 2, "single reeds in the desert's shallows");
        }

        /// <summary>The voxels of tall reeds that have lost their partner: a top with no lower part under it, a lower part with nothing on it or no ground.</summary>
        private List<string> HalfReeds(DensityProbeResult p, int2 chunk, out int whole){
            int tall = _ids.ByName("std:ReedsTall"), top = _ids.ByName("std:ReedsTallTop"), wet = _ids.InLiquidOf((ushort)tall), water = _ids.ByName("std:Water");
            List<string> halves = new();
            whole = 0;
            ushort[] voxels = p.Voxels.ToArray();
            for (int i = 1; i < DensityLayout.Voxels - 1; i++){
                int id = voxels[i];
                if (id != tall && id != top && id != wet) continue;
                int above = voxels[i + 1], below = voxels[i - 1];
                bool lowerBelow = below == tall || below == wet;
                if (id == top && lowerBelow) whole++;
                if (id == top ? lowerBelow : (above == tall || above == wet || above == top) && below != 0 && below != water && below != top) continue;
                halves.Add($"chunk {chunk}, column ({i / Height / Size}, {i / Height % Size}), y {i % Height}: {_ids.Name(id)} between {_ids.Name(below)} and {_ids.Name(above)}");
            }

            return halves;
        }

        /// <summary>
        ///     No multi-block plant cuts a tall reed apart: each template set in turn on every tree, bush and rock rule, dense,
        ///     over shores with reeds. The same chunks with those plants refused tell how many reeds the templates stood on.
        /// </summary>
        [Test]
        public void TallReeds_StayWholeUnderEveryTemplate(){
            int2[] chunks = SwampChunks.Concat(_rivers.Take(3)).ToArray();
            using NativeArray<FloraRuleDef> dense = new(_worldGen.FloraRules, Allocator.Persistent), refused = new(_worldGen.FloraRules, Allocator.Persistent);
            WorldGenConfig cfg = _worldGen;
            NativeArray<FloraRuleDef> rules = dense, off = refused;
            for (int i = 0; i < rules.Length; i++){
                FloraRuleDef d = rules[i];
                if (d.MultiBlock == 0 || d.WaterGround != 0 || d.TemplateSet < 0) continue;
                d.Probability = 0.2f;
                rules[i] = d;
                d.MinHeightAboveWater = Height;
                off[i] = d;
            }

            cfg.FloraRules = refused;
            HashSet<(int2, int)> alone = new();
            foreach (DensityProbeResult p in Probes.Each(_graph, cfg, chunks.Select(c => c * Size), flora: true)) alone.UnionWith(TallColumns(p).Select(c => (p.Origin / Size, c)));

            cfg.FloraRules = dense;
            List<string> halves = new();
            int displaced = 0, sets = 0;
            for (int s = 0; s < cfg.Templates.Sets.Length; s++){
                if (cfg.Templates.Sets[s].Water != 0) continue;
                sets++;
                for (int i = 0; i < rules.Length; i++){
                    FloraRuleDef d = rules[i];
                    if (d.MultiBlock == 0 || d.WaterGround != 0 || d.TemplateSet < 0) continue;
                    d.TemplateSet = s;
                    rules[i] = d;
                }

                foreach (DensityProbeResult p in Probes.Each(_graph, cfg, chunks.Select(c => c * Size), flora: true)){
                    int2 chunk = p.Origin / Size;
                    halves.AddRange(HalfReeds(p, chunk, out _).Select(h => $"set {s}, {h}"));
                    HashSet<int> left = TallColumns(p).ToHashSet();
                    displaced += alone.Count(a => a.Item1.Equals(chunk) && !left.Contains(a.Item2));
                }
            }

            TestContext.WriteLine($"{alone.Count} tall reeds in {chunks.Length} chunks; {sets} sets stood on {displaced} of them, {halves.Count} half reeds");
            Assert.IsEmpty(halves, $"{halves.Count} half reeds:\n" + string.Join("\n", halves.Take(12)));
            Assert.Greater(alone.Count, 40, "the chunks hold tall reeds");
            Assert.Greater(displaced, 100, "the templates stand on reeds");
        }

        /// <summary>The columns with the top of a tall reed.</summary>
        private IEnumerable<int> TallColumns(DensityProbeResult p){
            int top = _ids.ByName("std:ReedsTallTop");
            List<int> columns = new();
            ushort[] voxels = p.Voxels.ToArray();
            for (int i = 0; i < DensityLayout.Voxels; i++)
                if (voxels[i] == top) columns.Add(i / Height);
            return columns;
        }

        /// <summary>No half reed in 200 chunks along rivers and in swamps; the Swamp's reeds also root in the gravel and clay of its waters.</summary>
        [Test]
        public void TallReeds_AreWholeInTheWorld(){
            const int half = 64;
            List<int2> all = new();
            for (int cx = -half; cx <= half; cx++)
            for (int cz = -half; cz <= half; cz++)
                all.Add(new int2(cx, cz));
            float[] v = GraphEvaluator.SamplePoints(_graph, DensityFixture.Seed, all.Select(c => c * Size + Size / 2).ToArray(),
                new[]{ GraphOutputs.River, GraphOutputs.Continentalness }, out _);
            List<int2> rivers = Enumerable.Range(0, all.Count).Where(i => v[i * 2] >= 0.5f && v[i * 2 + 1] >= 0f).Select(i => all[i]).ToList();
            List<int2> chunks = rivers.Where((_, i) => i % math.max(1, rivers.Count / 136) == 0).Take(136).ToList();
            foreach (int2 swamp in SwampChunks)
                for (int k = 0; k < 32; k++) chunks.Add(swamp + new int2(k % 8 - 4, k / 8 - 2));
            List<string> halves = new();
            int reeds = 0, inWater = 0, onRock = 0, wet = _ids.InLiquidOf((ushort)_ids.ByName("std:ReedsTall")), swampBiome = _layout.IdOf("Swamp");
            foreach (DensityProbeResult p in Probes.Each(_graph, _worldGen, chunks.Distinct().Select(c => c * Size), flora: true)){
                int2 chunk = p.Origin / Size;
                halves.AddRange(HalfReeds(p, chunk, out int whole));
                reeds += whole;
                for (int col = 0; col < Size * Size; col++){
                    int top = p.Heightmap[col];
                    if (top < 0 || p.Surface[col] != swampBiome || p.Voxels[col * Height + top + 1] != wet) continue;
                    inWater++;
                    if (_worldGen.PlantGroundOf(p.Voxels[col * Height + top]) == (byte)VoxelPlantGround.Rock) onRock++;
                }
            }

            TestContext.WriteLine($"{reeds} tall reeds in {chunks.Count} chunks, {halves.Count} half reeds; in the Swamp's water {inWater}, {onRock} of them on gravel or clay");
            Assert.IsEmpty(halves, $"{halves.Count} half reeds:\n" + string.Join("\n", halves.Take(12)));
            Assert.Greater(reeds, 500, "the chunks hold tall reeds");
            Assert.Greater(onRock, 0, "swamp reeds on gravel or clay");
        }

        /// <summary>
        ///     Only the Desert has shore rules that stay out of the roll away from the water, and its chunks far from water grow
        ///     exactly what they grow without those rules.
        /// </summary>
        [Test]
        public void ShoreRules_TakeNothingFromTheInlandPlants(){
            int desert = _layout.IdOf("Desert");
            for (int i = 0; i < _worldGen.BiomeCount; i++)
                Assert.AreEqual(i == desert ? 10 : 0, _worldGen.Biomes[i].floraShoreRules, $"{_layout.NameOf(i)}: shore rules");
            using NativeArray<Biome.BiomeDef> biomes = new(_worldGen.Biomes, Allocator.Persistent);
            NativeArray<Biome.BiomeDef> cut = biomes;
            Biome.BiomeDef def = cut[desert];
            def.floraRuleCount -= def.floraShoreRules;
            def.floraShoreRules = 0;
            cut[desert] = def;
            WorldGenConfig without = _worldGen;
            without.Biomes = biomes;
            List<int2> inland = new();
            long plants = 0;
            for (int k = 0; k < 400 && inland.Count < 8; k++){
                int2 chunk = (int2)math.floor((float2)DesertWaters[k % DesertWaters.Length] / Size) + new int2(k / 4 % 10 - 5, k / 40 - 5) * 4;
                using DensityProbeResult p = DensityProbe.RunFlora(_graph, _worldGen, chunk * Size);
                if (p.Surface.Any(s => s != desert) || p.PaddedWet.Any(w => w != 0) || inland.Contains(chunk)) continue;
                inland.Add(chunk);
                using DensityProbeResult q = DensityProbe.RunFlora(_graph, without, chunk * Size);
                for (int c = 0; c < Size * Size; c++) plants += p.Voxels[c * Height + p.Heightmap[c] + 1] != 0 ? 1 : 0;
                Assert.IsTrue(p.Voxels.SequenceEqual(q.Voxels), $"chunk {chunk} changes with the shore rules");
            }

            TestContext.WriteLine($"desert chunks away from water: {string.Join(" ", inland)}; {plants} plants");
            Assert.GreaterOrEqual(inland.Count, 4, "desert chunks away from water");
            Assert.Greater(plants, 20, "they grow plants");
        }

        /// <summary>
        ///     The patches of the group cells: one of 21 columns per cell, none wider than 5 (one template's spacing), at least
        ///     11 columns free between two, and their places do not repeat from row to row.
        /// </summary>
        [Test]
        public void GroupPatches_HoldOneGroupAndStandApart([Values(1, 17, 24)] int cell, [Values(1u, 1337u)] uint seed){
            const int span = 480, off = 240;
            int step = math.max(cell, FloraPlacement.GroupPatch + FloraPlacement.GroupGap);
            bool[,] seen = new bool[span, span];
            List<List<int2>> patches = new();
            for (int x = 0; x < span; x++)
            for (int z = 0; z < span; z++){
                if (seen[x, z] || !FloraPlacement.InGroupPatch(new int2(x, z) - off, cell, seed)) continue;
                List<int2> patch = new(){ new int2(x, z) };
                seen[x, z] = true;
                for (int i = 0; i < patch.Count; i++)
                    foreach (int2 d in new int2[]{ new(1, 0), new(-1, 0), new(0, 1), new(0, -1) }){
                        int2 n = patch[i] + d;
                        if (math.any(n < 0 | n >= span) || seen[n.x, n.y] || !FloraPlacement.InGroupPatch(n - off, cell, seed)) continue;
                        seen[n.x, n.y] = true;
                        patch.Add(n);
                    }

                patches.Add(patch);
            }

            List<List<int2>> inside = patches.Where(p => p.All(q => math.all(q > 0 & q < span - 1))).ToList();
            foreach (List<int2> p in inside){
                Assert.AreEqual(21, p.Count, $"patch at {p[0]}");
                Assert.LessOrEqual(p.SelectMany(a => p.Select(b => math.distancesq(a, b))).Max(), 25, $"patch at {p[0]}: room for two groups");
            }

            for (int i = 0; i < patches.Count; i++)
            for (int j = i + 1; j < patches.Count; j++)
                if (math.cmax(math.abs(patches[i][0] - patches[j][0])) < 24)
                    Assert.Greater(patches[i].SelectMany(a => patches[j].Select(b => math.cmax(math.abs(a - b)))).Min(), FloraPlacement.GroupGap, $"patches at {patches[i][0]} and {patches[j][0]}");
            double cells = (double)span * span / (step * (step + FloraPlacement.GroupSlope));
            Assert.AreEqual(cells, inside.Count, 0.12 * cells, "one patch per cell");
            Assert.Greater(inside.Select(p => p.Min(q => q.y) % (step + FloraPlacement.GroupSlope)).Distinct().Count(), step - 2, "a straight bank along x meets patches wherever it runs");
            Assert.Greater(inside.Select(p => (p.Min(q => q.x) % step + step) % step).Distinct().Count(), step / 2, "the patches lie on a grid");
        }

        private static int2 Owner(int x, int z, out int lx, out int lz){
            int2 d = new(x < 0 ? -1 : x >= Size ? 1 : 0, z < 0 ? -1 : z >= Size ? 1 : 0);
            lx = x - d.x * Size;
            lz = z - d.y * Size;
            return d;
        }

        /// <summary>
        ///     The ring columns of chunk <paramref name="centre" /> whose multi-block rule or anchor differs from the owning chunk's;
        ///     counts the chunk's own and the ring's anchors <paramref name="counted" /> takes.
        /// </summary>
        private void CompareRing(int2 centre, System.Func<int, bool> counted, List<string> failures, ref long own, ref long ring){
            int reach = _worldGen.FloraReach, side = FloraPass.ProbeGridSide, off = DensityLayout.FloraRing;
            DensityProbeResult a = Probe(centre);
            for (int x = -reach; x < Size + reach; x++)
            for (int z = -reach; z < Size + reach; z++){
                int ia = (x + off) * side + z + off;
                int rule = a.FloraRule[ia];
                bool inside = x >= 0 && x < Size && z >= 0 && z < Size;
                if (rule >= 0 && a.FloraAnchor[ia] != 0 && counted(rule)){
                    if (inside) own++;
                    else ring++;
                }

                if (inside) continue;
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

        /// <summary>The multi-block decisions a river chunk makes for its ring equal the owning chunk's, bank trees among them.</summary>
        [Test]
        public void Ring_BankDecisionsEqualTheOwningChunks(){
            List<string> failures = new();
            long bankAnchors = 0, ringBankAnchors = 0;
            foreach (int2 centre in _rivers.Take(6))
                CompareRing(centre, r => (_worldGen.FloraRules[r].PositionChecks & FloraRuleDef.CheckBank) != 0, failures, ref bankAnchors, ref ringBankAnchors);
            TestContext.WriteLine($"bank tree anchors: centre chunks {bankAnchors}, rings {ringBankAnchors}");
            Assert.IsEmpty(failures, $"{failures.Count} decisions differ:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(bankAnchors + ringBankAnchors, 0, "bank trees grow on the river chunks");
        }

        /// <summary>
        ///     The trees a beach chunk decides for its ring equal the owning chunk's, although the width of a beach on the far side
        ///     depends on water past the chunk's padded biome map: the wet columns it computes there
        ///     (<see cref="ShorePass.Ensure{TPrograms}" />) are those of the chunks that own them.
        /// </summary>
        [Test]
        public void Ring_BeachDecisionsEqualTheOwningChunks(){
            const int side = ShoreMap.Side, margin = ShoreMap.Margin, near = DensityLayout.BiomePadding;
            List<string> failures = new();
            long anchors = 0, ringAnchors = 0;
            int asked = 0;
            int[] far = new int[2];
            foreach (int2 coast in _coasts)
                for (int k = 0; k < 9; k++){
                    int2 centre = coast + new int2(k % 3 - 1, k / 3 - 1);
                    DensityProbeResult p = Probe(centre);
                    if (p.Counters.Biomes.ShoreTiles == 0) continue;
                    asked++;
                    CompareRing(centre, _ => true, failures, ref anchors, ref ringAnchors);
                    for (int z = -margin; z < side - margin; z++)
                    for (int x = -margin; x < side - margin; x++){
                        int wet = p.ShoreWet[(z + margin) * side + x + margin];
                        bool inside = math.min(x, z) >= -near && math.max(x, z) < Size + near;
                        if (inside || wet == 2) continue;
                        int2 owner = Owner(x, z, out int lx, out int lz);
                        far[wet]++;
                        if (Probe(centre + owner).PaddedWetAt(lx, lz) != (wet == 1)) failures.Add($"chunk {centre}, column ({x}, {z}): wet {wet}, its chunk says otherwise");
                    }
                }

            TestContext.WriteLine($"beach chunks {asked} of {9 * _coasts.Count}, far columns dry {far[0]}, wet {far[1]}; anchors: centre chunks {anchors}, rings {ringAnchors}");
            Assert.IsEmpty(failures, $"{failures.Count} differ:\n" + string.Join("\n", failures.Take(12)));
            Assert.Greater(asked, 3, "beach chunks whose ring reads further");
            Assert.Greater(math.min(far[0], far[1]), 1000, "land and water in the far columns");
            Assert.Greater(ringAnchors, 0, "trees in their rings");
        }

        /// <summary>
        ///     Beaches end with the coast band but in Desert and Badlands, where they go on along lakes and rivers. So a chunk
        ///     further inland never computes far water flags for the trees of its ring.
        /// </summary>
        [Test]
        public void InlandChunks_ReadNoFarWater(){
            HashSet<int> dry = new();
            int coast = 0;
            for (int i = 0; i < _worldGen.Biomes.Length; i++){
                string name = _layout.NameOf(i);
                float inland = _worldGen.SurfaceRules.Biomes[i].BeachInland;
                if (name is "Desert" or "Badlands"){
                    dry.Add(i);
                    Assert.AreEqual(float.PositiveInfinity, inland, name);
                }
                else{
                    // −∞: a biome with a list of its own and no beach in it. In Jungle and CloudForest the mud keeps off the end of the beaches.
                    Assert.LessOrEqual(inland, name is "Jungle" or "CloudForest" ? CoastEdge + Margin : CoastEdge, name);
                    if (!float.IsInfinity(inland)) coast++;
                }
            }

            Assert.Greater(coast, 10, "biomes with a beach at the coast");
            int chunks = 0;
            foreach (int2 river in _rivers){
                DensityProbeResult p = Probe(river);
                if (p.PaddedHard.Any(id => dry.Contains(id))) continue;
                chunks++;
                Assert.AreEqual(0, p.Counters.Biomes.ShoreTiles, $"river chunk {river}");
            }

            Assert.Greater(chunks, 3, "river chunks outside the deserts");
        }
    }
}
