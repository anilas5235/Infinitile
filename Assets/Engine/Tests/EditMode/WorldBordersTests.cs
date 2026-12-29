using System.Collections.Generic;
using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using static Engine.Scripts.Utils.VoxelConstants;
using UnityEngine.TestTools.Constraints;
using Is = NUnit.Framework.Is;
using UnityIs = UnityEngine.TestTools.Constraints.Is;

namespace Engine.Tests.EditMode{
    /// <summary>Which lines the borders of chunks and partitions are made of, and the console command that turns them on.</summary>
    [Category(TestAreas.Engine)]
    public class WorldBordersTests{
        [TearDown]
        public void TearDown() => WorldBorders.Show(BorderMode.Off, 0);

        private static List<WorldBorders.Line> Fill(BorderMode mode, int3 partition, int rings = 1){
            List<WorldBorders.Line> lines = new();
            WorldBorders.Fill(lines, mode, rings, partition);
            return lines;
        }

        [Test]
        public void Off_HasNoLines() => Assert.AreEqual(0, Fill(BorderMode.Off, new int3(3, 4, 5)).Count);

        [Test]
        public void Lines_LieOnBorders_InsideTheWorld(
            [Values(BorderMode.Chunks, BorderMode.Partitions)] BorderMode mode, [Values(-2, 0, 7, 15, 20)] int y,
            [Values(0, 1, 4)] int rings){
            int3 partition = new(-3, y, 5);
            foreach (WorldBorders.Line line in Fill(mode, partition, rings)){
                WorldBorders.LineKind kind = (WorldBorders.LineKind)line.From.w;
                int step = kind == WorldBorders.LineKind.Grid ? WorldBorders.GridStep : ChunkWidth;
                foreach (float3 end in new[]{ line.From.xyz, line.To.xyz }){
                    Assert.IsTrue(math.all(math.fmod(end, step) == 0f), $"{kind} at {end}");
                    Assert.That(end.y, Is.InRange(0f, (float)ChunkHeight));
                    int2 chunk = (int2)(end.xz / ChunkWidth) - partition.xz;
                    Assert.That(math.cmin(chunk), Is.GreaterThanOrEqualTo(-rings));
                    Assert.That(math.cmax(chunk), Is.LessThanOrEqualTo(rings + 1));
                }

                Assert.AreEqual(1, math.csum((int3)(line.From.xyz != line.To.xyz)), "along one axis");
            }
        }

        [Test]
        public void Chunks_StandOnSixteenCorners_FourOfThemTheOwn_JoinedByTwoNets(){
            List<WorldBorders.Line> lines = Fill(BorderMode.Chunks, new int3(2, 4, 1));
            List<WorldBorders.Line> own = lines.FindAll(l => l.From.w == (float)WorldBorders.LineKind.Own);
            Assert.AreEqual(4, own.Count);
            List<WorldBorders.Line> round = lines.FindAll(l => l.From.w == (float)WorldBorders.LineKind.Neighbour);
            Assert.AreEqual(12, round.FindAll(l => l.From.y != l.To.y).Count, "corners");
            foreach (float y in new[]{ 128f, 160f })
                Assert.AreEqual(8, round.FindAll(l => l.From.y == y && l.To.y == y).Count, $"the net at {y}: four lines each way");
            foreach (WorldBorders.Line line in own){
                Assert.That(line.From.x, Is.EqualTo(64f).Or.EqualTo(96f));
                Assert.That(line.From.z, Is.EqualTo(32f).Or.EqualTo(64f));
                Assert.AreEqual(0f, line.From.y);
                Assert.AreEqual((float)ChunkHeight, line.To.y);
            }
        }

        [Test]
        public void Partitions_FrameTheOwnOne(){
            List<WorldBorders.Line> own = Fill(BorderMode.Partitions, new int3(0, 4, 0))
                .FindAll(l => l.From.w == (float)WorldBorders.LineKind.OwnPartition);
            Assert.AreEqual(12, own.Count, "the edges of a box");
            float3 low = 1e6f, high = -1e6f;
            foreach (WorldBorders.Line line in own){
                low = math.min(low, math.min(line.From.xyz, line.To.xyz));
                high = math.max(high, math.max(line.From.xyz, line.To.xyz));
            }

            Assert.AreEqual(new float3(0, 128, 0), low);
            Assert.AreEqual(new float3(32, 160, 32), high);
        }

        [Test]
        public void Draw_HoldsNothingWhileOff_AndAllocatesNothingWhileOn(){
            GameObject eye = new("eye", typeof(Camera)){ tag = "MainCamera", hideFlags = HideFlags.HideAndDontSave };
            using WorldBorders borders = new(Shader.Find("Hidden/Engine/WorldBorders"));
            try{
                Camera camera = eye.GetComponent<Camera>();
                borders.Draw(camera); // the first call of all loads what it needs
                Assert.That(() => borders.Draw(camera), UnityIs.Not.AllocatingGCMemory(), "off");
                Assert.AreEqual(0, borders.Lines);
                WorldBorders.Show(BorderMode.Partitions, 2);
                borders.Draw(camera);
                Assert.Greater(borders.Lines, 0);
                Assert.That(() => {
                    eye.transform.position += new Vector3(ChunkWidth, 0f, 0f);
                    borders.Draw(camera);
                }, UnityIs.Not.AllocatingGCMemory(), "in another partition");
                WorldBorders.Show(BorderMode.Off, 0);
                borders.Draw(camera);
                Assert.AreEqual(0, borders.Lines, "let go again");
            }
            finally{
                Object.DestroyImmediate(eye);
            }
        }

        [Test]
        public void Command_SetsAndShows(){
            CommandConsole console = new(CommandRegistry.CreateWithBuiltins());
            Assert.IsTrue(console.Submit("borders"));
            Assert.AreEqual("Borders: off.", console.Lines[^1].Text);
            Assert.IsTrue(console.Submit("borders chunks"));
            Assert.AreEqual(BorderMode.Chunks, WorldBorders.Mode);
            Assert.AreEqual("Borders: chunks, 4 round the camera.", console.Lines[^1].Text);
            Assert.IsTrue(console.Submit("borders chunks 8"));
            Assert.AreEqual(8, WorldBorders.Rings);
            Assert.IsTrue(console.Submit("borders partitions"));
            Assert.AreEqual(BorderMode.Partitions, WorldBorders.Mode);
            Assert.AreEqual("Borders: partitions, 2 round the camera.", console.Lines[^1].Text);
            Assert.IsFalse(console.Submit("borders regions"));
            Assert.IsFalse(console.Submit("borders off 3"));
            Assert.IsFalse(console.Submit("borders chunks 1000"));
            Assert.IsTrue(console.Submit("borders off"));
            Assert.AreEqual(BorderMode.Off, WorldBorders.Mode);
        }
    }
}
