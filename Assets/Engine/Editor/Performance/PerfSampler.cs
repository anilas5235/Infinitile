using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.World;
using Engine.Scripts.WorldGen.Geology;
using Unity.Mathematics;
using UnityEngine;
using VoxelLimits = Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Editor.Performance{
    /// <summary>
    ///     Finds the chunks of a row of the performance suite. The order in which chunks are looked at comes from a hash of
    ///     their coordinates and the row's name, so the choice is the same on every run, favours no direction and does not
    ///     change when another row comes in. A chunk counts only when <see cref="PerfFacts" /> show the row's content in it.
    /// </summary>
    public sealed class PerfSampler{
        /// <summary>At most this many chunks of a row lie within <see cref="PatchReach" /> blocks of each other, so one odd place cannot make a row.</summary>
        private const int PerPatch = 3;

        private const float PatchReach = 512f;

        /// <summary>
        ///     Points from which a row's places are searched. The first ones lie within <see cref="NearHalf" /> blocks of the origin,
        ///     where the player starts; a place rarer than that is looked for as far as <see cref="FarHalf" />.
        /// </summary>
        private const int MaxPlaces = 48, NearPlaces = 24, NearHalf = 12000, FarHalf = 48000;

        /// <summary>Chunks generated at once, at most per row for its own content, and at most for the content it carries.</summary>
        private const int Batch = 32, MaxProbes = 4096, MaxCarriedProbes = 3072;

        /// <summary>The shares of its biome a biome row's chunks may have, tried in this order, and the chunks looked at before the next share.</summary>
        private static readonly float[] Shares ={ .9f, .75f, .6f };

        private const int BiomeProbes = 256;

        private readonly PerfWorld _world;
        private readonly Dictionary<int2, PerfFacts> _facts = new();

        public PerfSampler(PerfWorld world){
            _world = world;
        }

        private sealed class Candidate{
            public int2 Chunk;
            public Vector3Int? Place;
        }

        /// <summary>The sample of <paramref name="row" />; throws when the world has too few chunks with its content.</summary>
        public PerfSample Sample(PerfRow row){
            if (row.Area == PerfArea.Fixed) return Make(row, row.Fixed.Select(c => new Candidate{ Chunk = c }).ToList());
            HashSet<int2> met = new(); // the squares round two places can overlap
            using IEnumerator<Candidate> stream = Candidates(row).Where(c => met.Add(c.Chunk)).GetEnumerator();
            List<Candidate> chosen = new(), later = new(), seen = new();
            bool patches = row.Needs.Length > 0 || row.Area is PerfArea.Biome or PerfArea.BiomeWater;
            int probes = 0;
            List<Candidate> batch = new();
            while (chosen.Count < row.Chunks && probes < MaxProbes && Next(stream, batch, c => !patches || !PatchFull(chosen, c.Chunk), later)){
                probes += batch.Count;
                Probe(batch);
                seen.AddRange(batch);
                foreach (Candidate c in batch){
                    if (chosen.Count >= row.Chunks || !Holds(row, c, 0)) continue;
                    if (patches && PatchFull(chosen, c.Chunk)) later.Add(c);
                    else chosen.Add(c);
                }

                if (row.Area == PerfArea.Biome && probes >= BiomeProbes) break;
            }

            // A small or scattered biome: chunks with less of it. A rare place: more chunks of the same patch.
            for (int s = 1; row.Area == PerfArea.Biome && s < Shares.Length && chosen.Count < row.Chunks; s++) Fill(row, chosen, seen, s, true);
            Fill(row, chosen, seen, Shares.Length - 1, false);
            for (int i = 0; i < later.Count && chosen.Count < row.Chunks && probes < MaxProbes; i += Batch){
                batch = later.Skip(i).Take(Batch).Where(c => !chosen.Any(o => o.Chunk.Equals(c.Chunk))).ToList();
                probes += batch.Count;
                Probe(batch);
                Fill(row, chosen, batch, Shares.Length - 1, false);
            }

            if (chosen.Count < row.Chunks) throw new InvalidOperationException($"{row.Name}: only {chosen.Count} of {row.Chunks} chunks hold {string.Join(", ", row.Needs)} after {probes} looked at.");
            AddCarried(row, chosen, seen, later, stream);
            return Make(row, chosen);
        }

        private void Fill(PerfRow row, List<Candidate> chosen, List<Candidate> from, int share, bool patches){
            foreach (Candidate c in from){
                if (chosen.Count >= row.Chunks) return;
                if (!chosen.Any(o => o.Chunk.Equals(c.Chunk)) && Holds(row, c, share) && !(patches && PatchFull(chosen, c.Chunk))) chosen.Add(c);
            }
        }

        /// <summary>Changes the last chunks of a row for ones with the content it carries, where the first ones have none.</summary>
        private void AddCarried(PerfRow row, List<Candidate> chosen, List<Candidate> seen, List<Candidate> later, IEnumerator<Candidate> stream){
            PerfCarried[] carried = PerfSamples.CarriedBy(row).ToArray();
            long Total(PerfNeed need) => chosen.Sum(c => need.In(_facts[c.Chunk]));
            bool Lacks(PerfCarried c) => Total(c.Need) < c.Need.Least;
            int probes = 0;
            foreach (PerfCarried missing in carried){
                List<Candidate> batch = new();
                int looked = 0;
                while (Lacks(missing)){
                    Candidate found = seen.Skip(looked).FirstOrDefault(c => Holds(row, c, Shares.Length - 1) && missing.Need.In(_facts[c.Chunk]) > 0 && !chosen.Any(o => o.Chunk.Equals(c.Chunk)));
                    if (found != null){
                        // The last chunk that has less of it and that no other carried content depends on makes room.
                        long gain = missing.Need.In(_facts[found.Chunk]);
                        int drop = chosen.FindLastIndex(o => missing.Need.In(_facts[o.Chunk]) < gain && carried.All(c => c == missing || Lacks(c) || Total(c.Need) - c.Need.In(_facts[o.Chunk]) + c.Need.In(_facts[found.Chunk]) >= c.Need.Least));
                        if (drop < 0) throw new InvalidOperationException($"{row.Name}: no chunk can make room for {missing.Name}: give the row more chunks, or another row the content.");
                        chosen.RemoveAt(drop);
                        chosen.Add(found);
                        continue;
                    }

                    looked = seen.Count;
                    if (probes >= MaxCarriedProbes) break;
                    if (later.Count > 0){
                        batch = later.Take(Batch).ToList();
                        later.RemoveRange(0, batch.Count);
                    }
                    else if (!Next(stream, batch, _ => true, later)) break;

                    probes += batch.Count;
                    Probe(batch);
                    seen.AddRange(batch);
                }

                if (Lacks(missing)) throw new InvalidOperationException($"{row.Name}: no chunk with {missing.Name} ({missing.Need}) after {probes} looked at.");
            }
        }

        private static bool Next(IEnumerator<Candidate> stream, List<Candidate> batch, Func<Candidate, bool> now, List<Candidate> later){
            batch.Clear();
            while (batch.Count < Batch && stream.MoveNext())
                if (now(stream.Current)) batch.Add(stream.Current);
                else later.Add(stream.Current);
            return batch.Count > 0;
        }

        private void Probe(List<Candidate> batch){
            int2[] unknown = batch.Select(c => c.Chunk).Where(c => !_facts.ContainsKey(c)).Distinct().ToArray();
            if (unknown.Length == 0) return;
            foreach (PerfFacts facts in PerfFacts.Of(_world, unknown)) _facts[facts.Chunk] = facts;
        }

        private bool Holds(PerfRow row, Candidate c, int share){
            PerfFacts facts = _facts[c.Chunk];
            if (row.Area == PerfArea.Biome && facts["biome:" + row.Target] < Shares[share] * VoxelLimits.ChunkWidth * VoxelLimits.ChunkWidth) return false;
            return row.Needs.All(n => n.Met(facts));
        }

        private static bool PatchFull(List<Candidate> chosen, int2 chunk){
            return chosen.Count(c => math.distance(c.Chunk, chunk) * VoxelLimits.ChunkWidth < PatchReach) >= PerPatch;
        }

        /// <summary>Facts of fixed or pinned chunks, and how the row's content stands in them.</summary>
        public PerfSample Pinned(PerfRow row, PerfSample pin){
            PerfSample sample = Make(row, pin.chunks.Select(c => new Candidate{ Chunk = new int2(c.x, c.z), Place = pin.place }).ToList(), pin);
            sample.pinned = true;
            return sample;
        }

        private PerfSample Make(PerfRow row, List<Candidate> chosen, PerfSample pin = null){
            Probe(chosen);
            PerfFacts[] facts = chosen.Select(c => _facts[c.Chunk]).ToArray();
            List<string> lost = row.Needs.Where(n => !facts.All(n.Met)).Select(n => n.ToString()).ToList();
            lost.AddRange(PerfSamples.CarriedBy(row).Where(c => facts.Sum(c.Need.In) < c.Need.Least).Select(c => c.Name));
            Candidate first = chosen[0];
            int2 middle = first.Chunk * VoxelLimits.ChunkWidth + VoxelLimits.ChunkWidth / 2;
            int top = math.max(facts[0].Top, _world.Config.WorldGen.WaterLevel);
            Vector3 eye = default;
            if (row.Visible){
                // On open ground the chunk with the most of what the row wants seen comes first.
                IEnumerable<Candidate> order = row.Look == null || row.Underground ? chosen : chosen.OrderByDescending(c => row.Look.Split('|').Sum(v => _facts[c.Chunk][v]));
                Vector3? found = order.Select(c => PerfPlaces.Eye(_world, row, c.Chunk, c.Place)).FirstOrDefault(e => e != null);
                // Pinned chunks may have lost their hollows: their times still count, and the player goes where it stood before.
                if (found == null && pin?.eye.y > 0f) found = pin.eye;
                eye = found ?? throw new InvalidOperationException($"{row.Name}: no place to stand in any of its chunks");
            }

            return new PerfSample{
                row = row.Name,
                chunks = chosen.Select(c => new PerfChunk{ x = c.Chunk.x, z = c.Chunk.y }).ToArray(),
                content = facts.SelectMany(f => f.Counts.Keys).Distinct().Where(k => !k.StartsWith("Flora.", StringComparison.Ordinal) && !k.StartsWith("Surface.", StringComparison.Ordinal))
                    .OrderBy(k => k, StringComparer.Ordinal).Select(k => new PerfCount{ name = k, count = facts.Sum(f => f[k]) }).ToArray(),
                lost = lost.ToArray(),
                place = first.Place ?? new Vector3Int(middle.x, top + 1, middle.y),
                eye = eye,
                flight = row.Visible && row.Area == PerfArea.Biome && !row.Underground ? PerfPlaces.Flight(_world, row, chosen.Select(c => c.Chunk)) : default,
                underground = row.Underground,
                visible = row.Visible
            };
        }

        private static uint Order(string row, int2 chunk){
            uint h = 2166136261;
            foreach (char c in row) h = (h ^ c) * 16777619;
            return Mix(Mix(Mix(h) ^ (uint)chunk.x) ^ (uint)chunk.y);
        }

        /// <summary>
        ///     Every bit of the input moves every bit of the result (the last step of MurmurHash3). <c>math.hash</c> of two numbers
        ///     only adds multiples of them, so points a step apart come out a step apart.
        /// </summary>
        private static uint Mix(uint h){
            h = (h ^ (h >> 16)) * 0x85ebca6bu;
            h = (h ^ (h >> 13)) * 0xc2b2ae35u;
            return h ^ (h >> 16);
        }

        private IEnumerable<Candidate> Candidates(PerfRow row){
            switch (row.Area){
                case PerfArea.Anywhere:
                case PerfArea.Biome:
                case PerfArea.BiomeWater:{
                    int[] map = _world.Map(out bool[] wet);
                    int biome = row.Area == PerfArea.Anywhere ? -1 : Array.IndexOf(_world.BiomeNames, row.Target);
                    if (row.Area != PerfArea.Anywhere && biome < 0) throw new InvalidOperationException($"{row.Name}: the world has no biome {row.Target}.");
                    return Enumerable.Range(0, map.Length).Where(i => biome < 0 || map[i] == biome && (row.Area != PerfArea.BiomeWater || wet[i])).Select(PerfWorld.MapChunk)
                        .OrderBy(c => Order(row.Name, c)).ThenBy(c => c.x).ThenBy(c => c.y).Select(c => new Candidate{ Chunk = c });
                }
                case PerfArea.Place: return Places(row).SelectMany(p => Round(row, p));
                case PerfArea.Lava: return AlongLava(row);
                default: throw new ArgumentOutOfRangeException(nameof(row), row.Area, null);
            }
        }

        private static int2 ChunkOf(float2 column) => (int2)math.floor(column / VoxelLimits.ChunkWidth);

        /// <summary>The place's own chunk, then those round it.</summary>
        private static IEnumerable<Candidate> Round(PerfRow row, Vector3Int place){
            int2 middle = ChunkOf(new float2(place.x, place.z));
            int side = 2 * row.Reach + 1;
            return Enumerable.Range(0, side * side).Select(i => middle + new int2(i % side, i / side) - row.Reach).OrderBy(c => c.Equals(middle) ? 0 : 1).ThenBy(c => Order(row.Name, c))
                .Select(c => new Candidate{ Chunk = c, Place = place });
        }

        /// <summary>The places of the row's target nearest to points spread over the world, each once.</summary>
        private IEnumerable<Vector3Int> Places(PerfRow row){
            List<Vector3Int> found = new(), next = new();
            string error = null;
            for (int i = 0; i < MaxPlaces; i++){
                uint x = Order(row.Name, new int2(i, 1)), z = Order(row.Name, new int2(i, 2));
                int half = i < NearPlaces ? NearHalf : FarHalf;
                Vector3 from = new((int)(x % (uint)(2 * half)) - half, 0f, (int)(z % (uint)(2 * half)) - half);
                next.Clear();
                if (!WorldLocator.TryLocate(_world.Graph, _world.Config.WorldGen, _world.BiomeNames, row.Target, from, 1, next, out string why)){
                    error = why;
                    continue;
                }

                if (found.Any(p => math.distance(new float2(p.x, p.z), new float2(next[0].x, next[0].z)) < VoxelLimits.ChunkWidth)) continue;
                found.Add(next[0]);
                yield return next[0];
            }

            if (found.Count == 0) throw new InvalidOperationException($"{row.Name}: {error}");
        }

        /// <summary>The chunks along the lava channels of active volcanoes, or along the lava flows of shield islands, one volcano after the other.</summary>
        private IEnumerable<Candidate> AlongLava(PerfRow row){
            bool island = row.Target == WorldLocator.IslandAgeTargets[IslandShapes.Shield];
            int type = _world.Config.WorldGen.Features.TypeIndex(island ? "hotspot" : "volcano");
            const int half = 49152, tile = 24576;
            IEnumerable<int2> tiles = Enumerable.Range(0, 16).Select(i => new int2(i % 4, i / 4) * tile - half).OrderBy(t => math.lengthsq((float2)(t + tile / 2))).ThenBy(t => Order(row.Name, t));
            foreach (int2 lo in tiles)
            foreach (Feature f in FeatureList.Find(_world.Graph, _world.Config.WorldGen, lo, lo + tile - 1).Where(f => f.Type == type && f.ShapeRadius > 0 && math.all(f.Centre >= lo) && math.all(f.Centre < lo + tile))
                         .OrderBy(f => Order(row.Name, f.Centre))){
                if (island ? f.Fluid != (byte)LocalFluidKind.Lava || !IslandShapes.HasFlow(f) : f.IsMember || f.Activity != VolcanoShapes.Active) continue;
                float2 way = island ? IslandShapes.FlowDirection(f) : f.Dir, across = new(-way.y, way.x);
                float to = island ? f.Crater + IslandShapes.PitBand + IslandShapes.FlowLava(f) : f.Crater + VolcanoShapes.Band + VolcanoShapes.ChannelLength(f);
                HashSet<int2> near = new();
                for (float t = f.Crater; t <= to; t += 8f)
                for (int s = -48; s <= 48; s += 16)
                    near.Add(ChunkOf(f.Centre + way * t + across * s));
                float2 middle = f.Centre + way * ((f.Crater + to) / 2);
                Vector3Int place = new((int)middle.x, (int)math.ceil(math.isnan(f.Top) ? VoxelLimits.ChunkHeight / 2 : f.Top), (int)middle.y);
                foreach (int2 chunk in near.OrderBy(c => Order(row.Name, c))) yield return new Candidate{ Chunk = chunk, Place = place };
            }
        }
    }
}
