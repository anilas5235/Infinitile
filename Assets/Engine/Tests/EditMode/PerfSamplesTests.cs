using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Editor.Performance;
using Engine.Editor.WorldGen;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.WorldGen.Geology;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The performance suite covers the shipped world. New content (a biome, a feature row, a template set, a cave kind)
    ///     has to be named in <see cref="PerfSamples" />, and what is named there has to exist, in the names and in the chunks.
    /// </summary>
    [Category(TestAreas.Geology)]
    public class PerfSamplesTests{
        private PerfWorld _world;

        [OneTimeSetUp]
        public void Load(){
            _world = PerfWorld.Load();
        }

        [OneTimeTearDown]
        public void Dispose(){
            _world?.Dispose();
        }

        /// <summary>
        ///     Fails when the world got a place, a template set or a cave counter the suite does not know: give it a row, let a row
        ///     carry it, or leave it out with a reason. Other new content is not seen (<see cref="PerfSamples.Required" />).
        /// </summary>
        [Test]
        public void EveryPlaceTemplateSetAndCaveCounter_HasAnEntry(){
            HashSet<string> covered = PerfSamples.Covered();
            string[] missing = PerfSamples.Required(_world).Where(n => !covered.Contains(n)).ToArray();
            Assert.IsEmpty(missing, $"without an entry in PerfSamples: {string.Join(", ", missing)}");
        }

        /// <summary>Fails when an entry names content the world no longer has.</summary>
        [Test]
        public void EveryEntry_NamesSomethingThatExists(){
            HashSet<string> required = new(PerfSamples.Required(_world).Concat(PerfFacts.KindNames)), voxels = new(_world.VoxelNames);
            string[] own ={ "lava.open", "coral.high", "river.points", "river.frozen", "fault.columns" };
            bool Known(string fact){
                if (own.Contains(fact) || PerfFacts.IsCounter(fact) || voxels.Contains(fact)) return true;
                int colon = fact.IndexOf(':');
                if (colon < 0) return false;
                string name = fact[(colon + 1)..];
                return fact[..colon] switch{
                    "biome" => _world.BiomeNames.Contains(name),
                    "province" => GeologyNames.Provinces.Contains(name),
                    "feature" => _world.Config.WorldGen.Features.TypeIndex(name) >= 0,
                    _ => required.Contains(fact)
                };
            }

            IEnumerable<string> facts = PerfSamples.Rows.SelectMany(r => r.Needs).Concat(PerfSamples.Carried.Select(c => c.Need)).SelectMany(n => n.Facts)
                .Concat(PerfSamples.Carried.SelectMany(c => c.Covers)).Concat(PerfSamples.Rows.Where(r => r.Target != null).Select(r => "target:" + r.Target))
                .Concat(PerfSamples.LeftOut.Select(l => l.Name).Where(n => n.Contains(':')));
            string[] unknown = facts.Distinct().Where(f => !Known(f)).ToArray();
            Assert.IsEmpty(unknown, $"not in the shipped world: {string.Join(", ", unknown)}");
            Assert.IsEmpty(PerfSamples.WorkCounters.Except(PerfFacts.CaveCounters), "work counters that are gone");
        }

        [Test]
        public void Rows_HaveNamesOfTheirOwn_AndHoldWhatIsCarried(){
            CollectionAssert.AllItemsAreUnique(PerfSamples.Rows.Select(r => r.Name));
            CollectionAssert.AllItemsAreUnique(PerfSamples.Carried.Select(c => c.Name));
            string[] lost = PerfSamples.Carried.Where(c => PerfSamples.Rows.All(r => r.Name != c.Host)).Select(c => $"{c.Name} in {c.Host}").ToArray();
            Assert.IsEmpty(lost, "carried by a row that does not exist");
            foreach (PerfRow row in PerfSamples.Rows.Where(r => r.Area != PerfArea.Fixed && r.Area != PerfArea.Anywhere && r.Area != PerfArea.Biome))
                Assert.IsNotEmpty(row.Needs, $"{row.Name}: without a need nothing shows that its chunks hold it");
        }

        [Test]
        public void SampleFile_KeepsEveryValue(){
            PerfSampleFile file = new();
            PerfSample sample = new(){
                row = "Cave.geode", chunks = new[]{ new PerfChunk{ x = -3, z = 12 }, new PerfChunk{ x = 4, z = 0 } }, content = new[]{ new PerfCount{ name = "Amethyst", count = 1234 } },
                lost = new[]{ "x" }, place = new Vector3Int(-90, 41, 400), eye = new Vector3(-89.5f, 42.6f, 400.5f), flight = new PerfTourFlight{ x = 1f, y = 245f, z = 2f, yaw = 45f, share = .5f }, underground = true, visible = false
            };
            file.Set(sample);
            PerfSampleFile read = PerfSampleFile.Parse(file.ToJson());
            PerfSample back = read.Of("Cave.geode");
            Assert.AreEqual(1337, read.seed);
            CollectionAssert.AreEqual(sample.chunks, back.chunks);
            Assert.AreEqual(1234, back.Count("Amethyst"));
            Assert.AreEqual(0, back.Count("Citrine"));
            CollectionAssert.AreEqual(sample.lost, back.lost);
            Assert.AreEqual(sample.place, back.place);
            Assert.IsTrue(back.underground);
            Assert.IsFalse(back.visible);
            Assert.AreEqual(sample.eye, back.eye);
            Assert.AreEqual(sample.flight, back.flight);
            read.Set(new PerfSample{ row = "Cave.geode", chunks = new PerfChunk[1] });
            Assert.AreEqual(1, read.samples.Length, "a row is in the list once");
            Assert.Throws<FormatException>(() => PerfSampleFile.Parse("{\"seed\":1337,\"samples\":[{\"row\":\"a\",\"chunks\":[]}]}"));
            Assert.Throws<FormatException>(() => PerfSampleFile.Parse("{\"seed\":1,\"samples\":[]}"));
        }

        /// <summary>The player reads its tour from the same file: the places it can see, with an eye and a biome's flight.</summary>
        [Test]
        public void Tour_ReadsTheSampleFile(){
            PerfSampleFile file = new();
            PerfTourFlight flight = new(){ x = -300f, y = 260f, z = 16f, yaw = 90f, share = .75f };
            file.Set(new PerfSample{ row = "Biome.Taiga", chunks = new PerfChunk[1], eye = new Vector3(1.5f, 140.6f, 2.5f), flight = flight, visible = true });
            file.Set(new PerfSample{ row = "Cave.geode", chunks = new PerfChunk[1] });
            PerfTourList list = PerfTourList.Parse(file.ToJson());
            Assert.AreEqual(1337, list.seed);
            Assert.AreEqual(1, list.samples.Length, "a row nobody can see is no stop");
            Assert.AreEqual("Biome.Taiga", list.samples[0].row);
            Assert.AreEqual(new Vector3(1.5f, 140.6f, 2.5f), list.samples[0].eye);
            Assert.AreEqual(flight, list.samples[0].flight);
            file.Set(new PerfSample{ row = "Land.river", chunks = new PerfChunk[1], visible = true });
            Assert.Throws<FormatException>(() => PerfTourList.Parse(file.ToJson()), "a list without eyes");
        }

        /// <summary>The report script is tested with the example file, so its names have to be the ones the player writes.</summary>
        [Test]
        public void TourResult_HasTheNamesTheReportReads(){
            PerfTourResult result = new(){ stops = new[]{ new PerfTourStop{ parts = new[]{ new PerfTourPart() } } } };
            string[] Names(string json) => Regex.Matches(json, "\"(\\w+)\":").Select(m => m.Groups[1].Value).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(Names(File.ReadAllText("Docs/Tools/perf_suite/tour-example.json")), Names(JsonUtility.ToJson(result)));
        }

        /// <summary>
        ///     The same chunks on every run, spread over the world, each with the row's content; and a pinned list gives them back.
        /// </summary>
        [Test]
        public void Sampler_FindsTheSameChunksAgain(){
            PerfRow row = PerfSamples.Rows.First(r => r.Name == "Biome.Desert");
            PerfSample a = new PerfSampler(_world).Sample(row), b = new PerfSampler(_world).Sample(row);
            Assert.AreEqual(row.Chunks, a.chunks.Length);
            CollectionAssert.AllItemsAreUnique(a.chunks);
            CollectionAssert.AreEqual(a.chunks, b.chunks);
            Assert.IsEmpty(a.lost);
            Assert.Greater(a.Count("biome:Desert"), 0.6 * 8 * 1024);
            foreach (PerfChunk c in a.chunks)
                Assert.LessOrEqual(a.chunks.Count(o => math.distance(new float2(o.x, o.z), new float2(c.x, c.z)) < 16), 4, "no patch makes most of the row");
            PerfSample pinned = new PerfSampler(_world).Pinned(row, a);
            CollectionAssert.AreEqual(a.chunks, pinned.chunks);
            CollectionAssert.AreEqual(a.content, pinned.content);
        }

        /// <summary>The places a row is searched from lie anywhere, not along a line; and no chunk is in a row twice.</summary>
        [Test]
        public void Sampler_FavoursNoDirection(){
            PerfSample typical = new PerfSampler(_world).Sample(PerfSamples.Rows.First(r => r.Name == "Typical"));
            CollectionAssert.AllItemsAreUnique(typical.chunks);
            int[] steps = typical.chunks.SelectMany((a, i) => typical.chunks.Take(i).Select(b => new int2(a.x - b.x, a.z - b.z))).GroupBy(d => math.abs(d.x) * 4096 + d.y * (d.x < 0 ? -1 : 1)).Select(g => g.Count()).ToArray();
            Assert.LessOrEqual(steps.Max(), 2, "many chunks lie the same step apart");
            foreach (int sign in new[]{ -1, 1 })
                Assert.Greater(typical.chunks.Select(c => c.x + sign * c.z).Distinct().Count(), 20, "the chunks lie on diagonals");
        }

        /// <summary>A pinned list whose chunks no longer hold the row's content says so.</summary>
        [Test]
        public void Pinned_NamesTheLostContent(){
            PerfRow row = PerfSamples.Rows.First(r => r.Name == "Volcanic.active_volcano");
            int2 sea = DensityFixture.Chunks(DensityChunkClass.Ocean)[0];
            PerfSample pinned = new PerfSampler(_world).Pinned(row, new PerfSample{ row = row.Name, chunks = new[]{ new PerfChunk{ x = sea.x, z = sea.y } } });
            CollectionAssert.Contains(pinned.lost, "volcano:active_volcano ≥ 1");
        }

        /// <summary>Every row finds its chunks and its carried content, without a timing; prints what they hold.</summary>
        [Test, SlowTest]
        [Timeout(600000)]
        public void EveryRow_FindsItsContent(){
            PerfSampler sampler = new(_world);
            PerfSampleFile file = new();
            List<string> failed = new();
            foreach (PerfRow row in PerfSamples.Rows){
                double start = EditorApplication.timeSinceStartup;
                try{
                    PerfSample sample = sampler.Sample(row);
                    file.Set(sample);
                    if (sample.lost.Length > 0) failed.Add($"{row.Name}: lost {string.Join(", ", sample.lost)}");
                    TestContext.WriteLine($"{row.Name} {EditorApplication.timeSinceStartup - start:F1} s: {string.Join(" ", sample.chunks.Select(c => $"({c.x} {c.z})"))}; eye {sample.eye}{(sample.flight.share > 0f ? $", flight {sample.flight.yaw}° at y {sample.flight.y} over {sample.flight.share:P0}" : "")}");
                }
                catch (InvalidOperationException e){
                    failed.Add(e.Message);
                }
            }

            file.Write(PerfSampleFile.FoundPath);
            Assert.IsEmpty(failed, string.Join("\n", failed));
        }
    }
}
