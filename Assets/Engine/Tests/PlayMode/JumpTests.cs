using System.Collections;
using System.Collections.Generic;
using Engine.Scripts.Render;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What stays drawn when the focus moves on: after a jump nothing of the old place is left, a flight keeps the
    ///     chunks behind it, and a chunk the focus comes back to has its biome colours.
    /// </summary>
    public class JumpTests{
        private const float LoadTimeout = 60f;

        /// <summary>Chunks per step of a flight: fewer than a jump, more than the fastest flight between two focus checks.</summary>
        private const int FlightStep = 3;

        private readonly List<Behaviour> _paused = new();
        private VoxelWorld _world;
        private VoxelWorldRenderer _renderer;
        private Transform _focus;
        private Transform _player;
        private Vector3 _start;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
            _world = VoxelWorld.Instance;
            _renderer = VoxelWorldRenderer.Instance;
            _focus = PlayModeFixtures.GetPrivateField<Transform>(_world, "focus");
            _player = _focus.root;
            _start = _player.position;
            // The test moves the player: its own scripts would hold it, drop it or set it down
            foreach (MonoBehaviour behaviour in _player.GetComponentsInChildren<MonoBehaviour>()){
                if (!behaviour.enabled) continue;
                behaviour.enabled = false;
                _paused.Add(behaviour);
            }

            yield return WaitUntilBuilt();
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            // The next test finds the player where it stood, with the world around it
            if (_player && _player.position != _start){
                _player.position = _start;
                yield return WaitUntilBuilt();
            }

            foreach (Behaviour behaviour in _paused)
                if (behaviour)
                    behaviour.enabled = true;
            _paused.Clear();
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AfterAJump_NothingOfTheOldPlaceIsDrawn(){
            int reach = _world.Settings.Chunk.LoadDistance;
            // Far away, and close by, where the old place would still be in sight
            foreach (int2 jump in new[]{ new int2(100, 0), new int2(0, 2 * reach) }){
                HashSet<int2> before = new(ActiveChunks());
                Assert.Greater(before.Count, 0, "a built place to leave");
                yield return Move(jump);

                List<int2> left = Outside(reach);
                Assert.IsEmpty(left, $"{left.Count} chunks of the old place are still active after a jump by {jump}");
                foreach (int3 partition in PlayModeFixtures.GetPrivateField<HashSet<int3>>(_renderer, "_requestedPartitions"))
                    Assert.LessOrEqual(Ring(partition.xz), reach, $"the renderer still draws partition {partition}");
                AssertWindowIsActive();
            }
        }

        [UnityTest]
        [Timeout(300000)]
        public IEnumerator AFlight_KeepsTheChunksBehindIt_AndTheyHaveTheirColoursOnTheWayBack(){
            // Chunks behind the focus stay drawn while the ones in front take their place in the tint map
            BiomeTintMap tint = PlayModeFixtures.GetPrivateField<BiomeTintMap>(_renderer, "_biomeTint");
            for (int step = 0; step < 4; step++) yield return Move(new int2(FlightStep, 0));
            HashSet<int2> behind = new(Outside(_world.Settings.Chunk.ActiveDrawDistance));
            Assert.IsNotEmpty(behind, "chunks behind the flight stay until the pool needs their place");
            behind.RemoveWhere(tint.Owns);
            Assert.IsNotEmpty(behind, "some of them have lost their colours");

            for (int step = 0; step < 4; step++){
                yield return Move(new int2(-FlightStep, 0));
                AssertColours(tint, $"after {step + 1} steps back");
            }
        }

        private void AssertColours(BiomeTintMap tint, string when){
            int draw = _world.Settings.Chunk.ActiveDrawDistance;
            int wrong = 0, drawn = 0;
            foreach (int2 chunk in ActiveChunks()){
                if (Ring(chunk) > draw) continue;
                drawn++;
                if (!tint.Owns(chunk)) wrong++;
            }

            Assert.Greater(drawn, 0);
            Assert.AreEqual(0, wrong, $"{wrong} of {drawn} drawn chunks show the colours of another chunk {when}");
        }

        private void AssertWindowIsActive(){
            int draw = _world.Settings.Chunk.ActiveDrawDistance;
            int3 focus = _world.Focus.Pos;
            for (int x = -draw; x <= draw; x++)
            for (int z = -draw; z <= draw; z++)
                Assert.IsTrue(_world.Pool.IsPartitionActive(focus + new int3(x, 0, z)), $"the new place is built at {x}, {z}");
        }

        private IEnumerator Move(int2 chunks){
            _player.position += new Vector3(chunks.x * ChunkWidth, 0f, chunks.y * ChunkDepth);
            yield return WaitUntilBuilt();
        }

        private IEnumerator WaitUntilBuilt(){
            float deadline = Time.realtimeSinceStartup + LoadTimeout;
            int quiet = 0;
            while (quiet < 30){ // the colours of the chunks behind follow within some frames
                quiet = _world.PipelineIdle ? quiet + 1 : 0;
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the world around the player was not built in time");
                yield return null;
            }
        }

        /// <summary>The chunks with at least one partition that is drawn.</summary>
        private IEnumerable<int2> ActiveChunks(){
            foreach (KeyValuePair<int2, uint> chunk in
                     PlayModeFixtures.GetPrivateField<Dictionary<int2, uint>>(_world.Pool, "_activePartitions"))
                if (chunk.Value != 0)
                    yield return chunk.Key;
        }

        private List<int2> Outside(int reach){
            List<int2> outside = new();
            foreach (int2 chunk in ActiveChunks())
                if (Ring(chunk) > reach)
                    outside.Add(chunk);
            return outside;
        }

        private int Ring(int2 chunk){
            return math.cmax(math.abs(chunk - _world.Focus.Pos.xz));
        }
    }
}
