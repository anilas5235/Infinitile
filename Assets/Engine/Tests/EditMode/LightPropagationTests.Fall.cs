using System.Collections.Generic;
using Engine.Scripts.Data;
using Engine.Scripts.Jobs.Light;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using static Engine.Scripts.Utils.VoxelConstants;
using static Engine.Tests.EditMode.LightTestWorld;

namespace Engine.Tests.EditMode{
    /// <summary>Sky fall rates: sky light falling straight down through water or leaves fades slower.</summary>
    public partial class LightPropagationTests{
        [TestCase(2)]
        [TestCase(3)]
        public void SkyUnderWater_WithFallRate_LosesOnePerRateVoxels(int rate){
            using LightTestWorld world = new(1, p => p.y <= 60 ? Stone : p.y <= 110 ? Water : Air);
            world.Table.SetSkyFallRate(1, rate);
            ChunkLightData light = world.LightChunk(Origin);
            int expected = MaxLightLevel;
            for (int y = 110; y > 60; y--){
                if (y % rate == 0) expected = math.max(0, expected - 1);
                Assert.AreEqual(expected, VoxelLight.GetSky(LightAt(light, new int3(16, y, 16))), $"y {y}");
            }

            light.Dispose();
        }

        [Test]
        public void SkyFallRate_LeavesSidewaysStepsAndBlockLightAlone(){
            // A lamp in deep water: its red light still loses one per voxel downward.
            int3 lamp = new(16, 100, 16);
            using LightTestWorld world = new(1, p => p.Equals(lamp) ? RedLamp : p.y <= 60 ? Stone : p.y <= 110 ? Water : Air);
            world.Table.SetSkyFallRate(1, 3);
            ChunkLightData light = world.LightChunk(Origin);
            Assert.AreEqual(14, VoxelLight.GetRed(LightAt(light, lamp + new int3(0, -1, 0))));
            Assert.AreEqual(10, VoxelLight.GetRed(LightAt(light, lamp + new int3(0, -5, 0))));
            Assert.AreEqual(10, VoxelLight.GetRed(LightAt(light, lamp + new int3(5, 0, 0))));
            light.Dispose();
        }

        [Test]
        public void SkyFallRate_InASideTunnel_LightLosesOnePerVoxel(){
            // A one-voxel water tunnel at y 100 under stone for x < 16, off an open lake: sky light goes in sideways only.
            using LightTestWorld world = new(1, p => p.y <= 60 ? Stone : p.y > 110 ? Air : p.x < 16 && p.y != 100 ? Stone : Water);
            world.Table.SetSkyFallRate(1, 3);
            ChunkLightData light = world.LightChunk(Origin);
            int open = VoxelLight.GetSky(LightAt(light, new int3(16, 100, 16)));
            Assert.AreEqual(open - 1, VoxelLight.GetSky(LightAt(light, new int3(15, 100, 16))));
            Assert.AreEqual(open - 4, VoxelLight.GetSky(LightAt(light, new int3(12, 100, 16))));
            light.Dispose();
        }

        /// <summary>Random edits in a lake under trees with fall rates on equal a full recomputation.</summary>
        [Category(TestTiers.Slow)]
        [Explicit(TestTiers.SlowReason)]
        [Test]
        public void FallRateEdits_Incremental_EqualsFullRecompute(){
            using LightTestWorld world = new(2, p => {
                if (p.y <= 90) return Stone;
                if (p.y <= 120) return Water;
                uint h = math.hash(new int3(p.x, 0, p.z));
                return p.y <= 128 && p.y >= 124 && h % 3 == 0 ? Leaves : Air;
            });
            world.Table.SetSkyFallRate(1, 3);
            world.Table.SetSkyFallRate(2, 2);
            List<int2> lit = new();
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
                lit.Add(new int2(x, z));
            NativeParallelHashMap<int2, ChunkLightData> lights = world.LightChunks(lit);

            System.Random random = new(23);
            for (int i = 1; i <= 60; i++){
                int3 p = new(random.Next(0, ChunkWidth), random.Next(85, 130), random.Next(0, ChunkDepth));
                ushort id = EditPalette[random.Next(0, EditPalette.Length)];
                world.EditAndRelight(p, id, lights).Dispose();

                if (i % 20 != 0) continue;
                NativeParallelHashMap<int2, ChunkLightData> full = world.LightChunks(lit);
                foreach (int2 c in lit) AssertEqual(full[c], lights[c], $"after {i} edits, chunk {c}");
                foreach (int2 c in lit) full[c].Dispose();
                full.Dispose();
            }

            foreach (int2 c in lit) lights[c].Dispose();
            lights.Dispose();
        }

        /// <summary>Covering a lake's surface and opening it again: the column below darkens and comes back like a full recomputation.</summary>
        [Test]
        public void FallRateEdit_CoverAndOpenLake_EqualsFullRecompute(){
            using LightTestWorld world = new(2, p => p.y <= 70 ? Stone : p.y <= 110 ? Water : Air);
            world.Table.SetSkyFallRate(1, 3);
            List<int2> lit = new();
            for (int x = -1; x <= 1; x++)
            for (int z = -1; z <= 1; z++)
                lit.Add(new int2(x, z));
            NativeParallelHashMap<int2, ChunkLightData> lights = world.LightChunks(lit);
            int3 surface = new(16, 110, 16);
            ushort[] steps ={ Stone, Water, Leaves, Air };
            foreach (ushort id in steps){
                world.EditAndRelight(surface, id, lights).Dispose();
                NativeParallelHashMap<int2, ChunkLightData> full = world.LightChunks(new List<int2>{ int2.zero });
                AssertEqual(full[int2.zero], lights[int2.zero], $"after setting {id}");
                full[int2.zero].Dispose();
                full.Dispose();
            }

            foreach (int2 c in lit) lights[c].Dispose();
            lights.Dispose();
        }

        [Test]
        public void Lanes_FallStep_EqualsScalarCombine(){
            VoxelLightTable table = new(1, Allocator.Temp);
            table.SetSkyFallRate(1, 3);
            table.SetSkyFallRate(2, 2);
            ulong rates = table.SkyFallRates;
            table.Dispose();
            var random = new Unity.Mathematics.Random(0x20_03u);
            for (int i = 0; i < 20_000; i++){
                ushort current = (ushort)random.NextUInt(0x10000);
                ushort from = (ushort)random.NextUInt(0x10000);
                for (int att = 0; att < LightRegion.Opaque; att++)
                for (int y = 0; y < 6; y++){
                    ushort expected = LightRegion.Combine(current, from, att, 1, rates, y);
                    ushort actual = FallStep(current, from, att, rates, y);
                    if (actual != expected)
                        Assert.Fail($"current {current:X4} from {from:X4} att {att} y {y}: expected {expected:X4} but was {actual:X4}");
                }
            }
        }

        /// <summary>The downward byte-lane step as <see cref="LightRegion.Propagate" /> composes it with fall rates.</summary>
        private static ushort FallStep(ushort current, ushort from, int att, ulong rates, int y){
            uint lanes = LightRegion.Spread(from);
            uint clear = LightRegion.SubtractSaturated(lanes, 1);
            const uint sky = 0x0Fu << 24;
            if ((lanes & sky) == sky) clear |= sky;
            uint candidate = att == 0 ? clear : LightRegion.SubtractSaturated(lanes, LightRegion.Loss(att));
            if (att != 0 && LightRegion.FallsFree(rates, att, y)) candidate = (candidate & ~sky) | (lanes & sky);
            uint now = LightRegion.Spread(current);
            uint higher = LightRegion.GreaterLanes(candidate, now);
            return LightRegion.Pack(now ^ ((candidate ^ now) & higher));
        }
    }
}
