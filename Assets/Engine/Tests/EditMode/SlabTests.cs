using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Inventory;
using NUnit.Framework;
using Unity.Mathematics;
using O = Engine.Scripts.VoxelConfig.Data.Voxel.VoxelOrientation;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Slabs: how they lie and stand, what a click makes of them, and two halves in one cell, with the shipped voxels in
    ///     real chunks.
    /// </summary>
    [Category(TestTiers.Smoke)]
    [Category(TestAreas.Engine)]
    public class SlabTests : PlantEditFixture{
        private static readonly int3 East = new(1, 0, 0), West = new(-1, 0, 0), North = new(0, 0, 1), South = new(0, 0, -1);
        private static readonly int3[] Sides = { East, West, North, South };
        private static readonly string[] Woods = { "Oak", "Birch", "Spruce", "Pine", "Acacia", "Cherry", "Jungle", "Palm", "BogOak" };
        private static readonly int3 Wall = new(8, Ground + 3, 8); // a block in the air

        /// <summary>A click on a face, at a height in the cell for a side face, and what then is in <paramref name="cell" />.</summary>
        private ushort Put(string name, int3 clicked, int3 normal, float height, int3 cell, bool held = false){
            _edit.Clear();
            float3 point = (float3)clicked + 0.5f + 0.5f * (float3)normal;
            if (normal.y == 0) point.y = clicked.y + height;
            if (_edit.Place(Id(name), _manager.GetVoxel(clicked), clicked, normal, point, Look, !held, out int3 _)) Commit();
            return _manager.GetVoxel(cell);
        }

        private ushort Turned(string name, byte orientation){
            return _registry.VariantOf(Id(name), orientation);
        }

        private static byte Standing(int3 open){
            for (byte o = O.SlabPosX; o <= O.SlabPosZ; o++)
                if (O.SlabOpen(o).Equals(open)) return o;
            throw new ArgumentException($"{open}");
        }

        [Test]
        public void EachWayASlabLies_HasItsOwnSideAndNumber(){
            foreach (bool upper in new[]{ false, true }){
                int count = O.Count(VoxelFacing.Slab, upper);
                byte[] all = Enumerable.Range(0, count).Select(i => O.AtIndex(VoxelFacing.Slab, upper, i)).ToArray();
                Assert.AreEqual(count, all.Select(O.SlabOpen).Distinct().Count());
                Assert.AreEqual(count, all.Select(o => O.Suffix(VoxelFacing.Slab, o)).Distinct().Count());
                for (int i = 0; i < count; i++) Assert.AreEqual(i, O.Index(VoxelFacing.Slab, upper, all[i]));
            }

            // Saved worlds hold these two numbers
            Assert.AreEqual(Up, O.SlabOpen(0));
            Assert.AreEqual(Down, O.SlabOpen(O.UpsideDown));
            Assert.AreEqual(-1, O.Index(VoxelFacing.Slab, true, O.Make(O.SlabPosX, true)), "an upright slab has no upper half");
        }

        [Test]
        public void ShippedSlabs_LieAndStandInTheirHalf_AndMakeTheirBlock(){
            int slabs = 0;
            for (ushort id = 1; id < _registry.BaseCount; id++){
                if (!_registry.TryGet(id, out Voxel voxel) || !voxel.name.EndsWith("Slab")) continue;
                slabs++;
                Assert.AreEqual(VoxelFacing.Slab, voxel.facing, voxel.name);
                Assert.IsTrue(voxel.topBottom, voxel.name);
                Assert.AreEqual(Id(voxel.name[..^4]), _registry.DoubledOf(id), voxel.name);
                for (int i = 0; i < 6; i++){
                    byte turn = O.AtIndex(VoxelFacing.Slab, true, i);
                    ushort variant = _registry.VariantOf(id, turn);
                    Assert.AreEqual(turn, _registry.OrientationOf(variant), $"{voxel.name} {turn}");
                    VoxelTarget drawn = _registry.TargetOf(variant);
                    float3 open = O.SlabOpen(turn);
                    Assert.IsTrue(math.all(math.abs(drawn.Min - math.max(-open, 0f) * 0.5f) < 1e-4f), $"{voxel.name} {turn}: from {drawn.Min}");
                    Assert.IsTrue(math.all(math.abs(drawn.Max - (1f - math.max(open, 0f) * 0.5f)) < 1e-4f), $"{voxel.name} {turn}: to {drawn.Max}");
                }
            }

            Assert.AreEqual(15, slabs, "nine woods, stone and the five of the springs");
        }

        [Test]
        public void TheMiddleOfASide_StandsASlabUpright_TheEdgesLayItDown(){
            Set(Wall, "Stone");
            foreach (int3 side in Sides){
                ushort lower = Id("PlanksOakSlab"), upper = Turned("PlanksOakSlab", O.UpsideDown), upright = Turned("PlanksOakSlab", Standing(side));
                foreach ((float height, ushort expected) in new[]{ (0.05f, lower), (0.24f, lower), (0.26f, upright), (0.5f, upright), (0.74f, upright), (0.76f, upper), (0.95f, upper) }){
                    Assert.AreEqual(expected, Put("PlanksOakSlab", Wall, side, height, Wall + side), $"{side} at {height}");
                    Set(Wall + side, null);
                }
            }

            Assert.AreEqual(Id("PlanksOakSlab"), Put("PlanksOakSlab", Wall, Up, 0f, Wall + Up), "on a block");
            Assert.AreEqual(Turned("PlanksOakSlab", O.UpsideDown), Put("PlanksOakSlab", Wall, Down, 0f, Wall + Down), "under a block");
        }

        /// <summary>A thin wall, a floor and a ceiling go on from any of their edges, also in another wood.</summary>
        [Test]
        public void AClickOnTheEdgeOfASlab_GoesOnTheSameWay(){
            int3 start = new(8, Ground + 8, 8);
            foreach (string name in new[]{ "PlanksOakSlab", "PlanksBirchSlab" })
                for (int i = 0; i < 6; i++){
                    byte turn = O.AtIndex(VoxelFacing.Slab, true, i);
                    int3 open = O.SlabOpen(turn);
                    _manager.SetVoxel(Turned("PlanksOakSlab", turn), start);
                    foreach (int3 side in Sides.Append(Up).Append(Down)){
                        if (math.abs(math.dot(side, open)) == 1) continue;
                        Assert.AreEqual(Turned(name, turn), Put(name, start, side, 0.5f, start + side), $"{name} {turn} on {side}");
                        Set(start + side, null);
                    }
                }
        }

        [Test]
        public void TwoHalvesOfOneSlab_BecomeItsBlock(){
            int3 start = new(8, Ground + 8, 8);
            for (int i = 0; i < 6; i++){
                byte turn = O.AtIndex(VoxelFacing.Slab, true, i);
                int3 open = O.SlabOpen(turn);
                ushort half = Turned("PlanksOakSlab", turn);
                _manager.SetVoxel(half, start);
                Assert.AreEqual(half, Put("PlanksOakSlab", start, open, 0.5f, start, true), "a held button leaves it");
                Assert.AreEqual(0, _manager.GetVoxel(start + open), "and sets none in front");
                Assert.AreEqual(half, Put("PlanksBirchSlab", start, open, 0.5f, start), "another wood goes in front");
                Assert.AreNotEqual(0, _manager.GetVoxel(start + open));
                Set(start + open, null);
                Assert.AreEqual(Id("PlanksOak"), Put("PlanksOakSlab", start, open, 0.5f, start), $"closed from {open}");
                Assert.AreEqual(0, _manager.GetVoxel(start + open));
            }

            // From the block behind it: the cell in front of the clicked face holds the half
            Set(start, "Stone");
            _manager.SetVoxel(Turned("StoneSlab", O.UpsideDown), start + East);
            Assert.AreEqual(Turned("StoneSlab", O.UpsideDown), Put("StoneSlab", start, East, 0.1f, start + East, true), "a held button leaves it");
            Assert.AreEqual(Id("Stone"), Put("StoneSlab", start, East, 0.1f, start + East));

            // Out of a gap half a block high: the slab above it shows its closed side
            _manager.SetVoxel(Id("PlanksOakSlab"), start);
            foreach ((byte turn, string left) in new[]{ ((byte)0, "StoneSlab"), (O.UpsideDown, "Stone") }){
                _manager.SetVoxel(Turned("StoneSlab", turn), start + Up);
                Assert.AreEqual(Id(left), _registry.BaseOf(Put("StoneSlab", start, Up, 0f, start + Up)), $"from below, {turn}");
            }
        }

        /// <summary>The smooth light beside a slab or stairs comes from the sides they leave open (bits +x, −x, +y, −y, +z, −z).</summary>
        [Test]
        public void OpenSides_AreWhereTheLightGetsIn(){
            uint Open(ushort id) => _registry.OpenSides(id);
            uint Bit(int3 side) => 1u << Array.IndexOf(new[]{ East, West, Up, Down, North, South }, side);
            for (int i = 0; i < 6; i++){
                byte turn = O.AtIndex(VoxelFacing.Slab, true, i);
                Assert.AreEqual(Bit(O.SlabOpen(turn)), Open(Turned("PlanksOakSlab", turn)), $"slab {turn}");
            }

            foreach (bool upper in new[]{ false, true }){
                uint open = 0u;
                for (byte o = 0; o < 4; o++){
                    uint sides = Open(Turned("PlanksOakStairs", O.Make(o, upper)));
                    Assert.AreEqual(Bit(upper ? Down : Up), sides & (Bit(Up) | Bit(Down)), $"stairs {o} {upper}");
                    Assert.AreEqual(2, math.countbits(sides), $"stairs {o} {upper}: and their front");
                    open |= sides;
                }

                Assert.AreEqual(5, math.countbits(open), "each way has its own front");
            }

            Assert.AreEqual(0u, Open(Id("PlanksOak")) | Open(Id("Glass")) | Open(Id("SnowLayer")));
        }

        [Test]
        public void IntoGrass_ASlabLies(){
            int3 cell = new(8, Ground + 1, 8);
            foreach ((float height, byte turn) in new[]{ (0.4f, (byte)0), (0.6f, O.UpsideDown) }){
                Set(cell, "GrassF");
                Assert.AreEqual(Turned("PlanksOakSlab", turn), Put("PlanksOakSlab", cell, East, height, cell), "nothing to stand against");
                Set(cell, null);
            }
        }

        /// <summary>What a player carried before the planks got the names of their woods stays in their hands.</summary>
        [Test]
        public void TheOldNamesOfThePlanks_StillFindThem(){
            Assert.AreEqual(Id("PlanksOak"), InventoryStore.IdOf(_registry, "std:Planks"));
            Assert.AreEqual(Id("PlanksAcacia"), InventoryStore.IdOf(_registry, "std:PlanksRed"));
            Assert.AreEqual(Id("PlanksOak"), InventoryStore.IdOf(_registry, "std:PlanksOak"));
            Assert.AreEqual(0, InventoryStore.IdOf(_registry, "std:NoSuchBlock"));
        }

        [Test]
        public void EveryWood_HasItsBlockSlabAndStairs_InItsOwnTile(){
            HashSet<string> tiles = new();
            foreach (string wood in Woods){
                string[] parts = { "Planks" + wood, $"Planks{wood}Slab", $"Planks{wood}Stairs" };
                string[] used = parts.Select(p => _registry.TryGet(Id(p), out Voxel v) ? v.all.name : null).Distinct().ToArray();
                Assert.AreEqual(1, used.Length, $"{wood}: {string.Join(", ", used)}");
                Assert.IsTrue(tiles.Add(used[0]), used[0]);
                // Every turned name fits; the longest would otherwise fall back to a number
                foreach (string part in parts)
                    for (byte o = 0; o < O.Slots; o++){
                        Assert.IsTrue(_registry.TryGetName(_registry.VariantOf(Id(part), o), out var name));
                        StringAssert.StartsWith("std:" + part, name.ToString());
                    }
            }
        }
    }
}
