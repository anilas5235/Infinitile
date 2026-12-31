using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using Engine.Scripts.Settings;
using Engine.Scripts.Shots;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Burst;
using Unity.Jobs.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     The crumbs of broken blocks in the running game, from the real break button (<see cref="PlayerButtonRig" />) on a
    ///     small stage high over the ground: how many fly, where they come down, that they fall on when their ground goes,
    ///     and that nothing is drawn or allocated without need. Every frame has a fixed length. How they look is judged
    ///     from pictures.
    /// </summary>
    public class BreakCrumbsTests{
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const int FramesPerSecond = 60, Size = 3;

        private PlayerButtonRig _rig;
        private MonoBehaviour _editor;
        private PlayerInput _gameInput;
        private VoxelWorld _world;
        private int3 _stage;
        private Vector3 _start;

        private static BreakCrumbs Crumbs => VoxelWorldRenderer.Instance.Crumbs;

        [UnitySetUp]
        public IEnumerator SetUp(){
            yield return PlayModeFixtures.LoadGameScene();
            MonoBehaviour game = null;
            foreach (MonoBehaviour behaviour in Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                if (behaviour.GetType().Name == "VoxelEditor") game = behaviour;
            Assert.IsNotNull(game, "VoxelEditor in the scene");
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!game.isActiveAndEnabled && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(game.isActiveAndEnabled, "the player did not spawn");
            Assert.IsNotNull(Crumbs, "the settings hold the crumbs' shaders");

            _gameInput = game.GetComponent<PlayerInput>();
            _gameInput.DeactivateInput();
            _world = VoxelWorld.Instance;
            _start = Camera.main!.transform.position;
            _stage = new int3((int)math.floor(_start.x), 400, (int)math.floor(_start.z));
            Assert.IsTrue(CommandConsole.Active.Submit("mode spectator"));
            yield return StageThere();
            _rig = new PlayerButtonRig(rig => _editor = rig.AddGameComponent<Player.VoxelEditor>());
            Fill(null);
            // In front of the middle and above it
            Look(new float3(0.5f, 2.2f, -1.6f), new float3(0.5f, 0.4f, 0.5f));
            yield return Gone();
        }

        [TearDown]
        public void TearDown(){
            Time.captureDeltaTime = 0f;
            _rig?.Dispose();
            _rig = null;
            if (_gameInput) _gameInput.ActivateInput();
            if (!_world) return;
            Fill(null);
            CommandConsole.Active.Submit(string.Format(CultureInfo.InvariantCulture, "pose {0:F3} {1:F3} {2:F3}", _start.x, _start.y, _start.z));
            CommandConsole.Active.Submit("mode walk");
        }

        private IEnumerator StageThere(){
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!_world.TryGetLight(_stage, out _) && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(_world.TryGetLight(_stage, out _), "the stage's chunk is there and lit");
        }

        private static ushort Id(string name){
            return name == null ? (ushort)0 : DataImporter.Instance.VoxelRegistry.GetIdOrThrow("std:" + name);
        }

        private void Set(int x, int y, int z, string name){
            _world.SetVoxel(Id(name), new Vector3Int(_stage.x + x, _stage.y + y, _stage.z + z));
        }

        /// <summary>The stage and what is over and under it out of one voxel, null for air.</summary>
        private void Fill(string name){
            for (int x = -Size; x <= Size; x++)
            for (int z = -Size; z <= Size; z++)
            for (int y = -4; y <= 2; y++)
                Set(x, y, z, name);
        }

        /// <summary>A floor whose top is at a height, seen from the middle block.</summary>
        private void Floor(int top, string name = "Stone"){
            for (int x = -Size; x <= Size; x++)
            for (int z = -Size; z <= Size; z++)
                Set(x, top - 1, z, name);
        }

        private void Look(float3 eye, float3 at){
            float3 d = math.normalize(at - eye), from = _stage + eye;
            string line = string.Format(CultureInfo.InvariantCulture, "pose {0:F3} {1:F3} {2:F3} {3:F3} {4:F3}", from.x, from.y, from.z,
                math.degrees(math.atan2(d.x, d.z)), -math.degrees(math.asin(d.y)));
            Assert.IsTrue(CommandConsole.Active.Submit(line), CommandConsole.Active.Lines[^1].Text);
        }

        private static IEnumerator Frames(float seconds){
            Time.captureDeltaTime = 1f / FramesPerSecond;
            for (int i = 0; i < Mathf.RoundToInt(seconds * FramesPerSecond); i++) yield return null;
        }

        private static IEnumerator Gone(){
            Time.captureDeltaTime = 1f / FramesPerSecond;
            for (int i = 0; i < 4 * FramesPerSecond && Crumbs.Flying > 0; i++) yield return null;
            Assert.AreEqual(0, Crumbs.Flying, "crumbs left");
        }

        /// <summary>A click of the break button; ends once the block is gone and its crumbs fly.</summary>
        private IEnumerator Click(){
            Time.captureDeltaTime = 1f / FramesPerSecond;
            yield return null;
            _rig.Press(PlayerButtonTestState.Attack);
            yield return null;
            yield return null;
            _rig.Release(PlayerButtonTestState.Attack);
            yield return null;
        }

        private static float3[] Colours(){
            Vector4[] all = new Vector4[BreakCrumbs.Capacity];
            Crumbs.Colours.GetData(all);
            float3[] flying = new float3[Crumbs.Flying];
            for (int i = 0; i < flying.Length; i++){
                Crumbs.At(i, out int slot);
                flying[i] = ((float4)all[slot]).xyz;
            }

            return flying;
        }

        private static float3 Mean(float3[] colours){
            float3 sum = 0f;
            foreach (float3 colour in colours) sum += colour;
            return sum / colours.Length;
        }

        private float3 LandsAt(in BreakCrumbs.Crumb crumb){
            float2 at = crumb.LandsAt;
            return new float3(at.x, crumb.Floor, at.y) - _stage;
        }

        [UnityTest]
        public IEnumerator Block_ThrowsItsCrumbs_ThatComeToLieOnTheGroundAndGo(){
            Floor(0);
            Set(0, 0, 0, "CoralBlockPink");
            yield return Click();
            Assert.AreEqual(0, _world.GetVoxel(_stage), "the block is broken");
            Assert.AreEqual(BreakCrumbs.PerBlock, Crumbs.Flying);
            for (int i = 0; i < Crumbs.Flying; i++){
                float3 at = LandsAt(Crumbs.At(i, out _));
                Assert.AreEqual(0f, at.y, 1e-3f, $"crumb {i} comes down on the floor, at {at}");
            }

            float3 mean = Mean(Colours());
            Assert.Greater(mean.x, 1.3f * mean.y, $"the crumbs of a pink block are pink: {mean}");
            foreach (float3 colour in Colours()) Assert.Greater(math.cmax(colour), 0.01f, "every crumb has a colour");
            yield return Frames(BreakCrumbs.LongestLife);
            Assert.AreEqual(0, Crumbs.Flying, "the crumbs are gone");
        }

        [UnityTest]
        public IEnumerator FirstBreak_FindsEverythingReady(){
            Assert.AreEqual(0, Crumbs.Flying, "nothing is left of the throw while the world loaded");
            Assert.AreEqual(0, DrawsOfAPicture(), "the first picture shows no crumbs");
            Assert.IsTrue(Crumbs.IsWarm, "but has made the shader ready");
            Floor(0);
            yield return Click();
            Assert.AreEqual(BreakCrumbs.PerBlock, Crumbs.Flying);
            yield return Gone();
        }

        [UnityTest]
        public IEnumerator Plant_ThrowsFewer_AlsoWhenItLosesItsGround(){
            Floor(0, "Grass");
            Set(0, 0, 0, "FlowersRed");
            yield return Click();
            Assert.AreEqual(0, _world.GetVoxel(_stage), "the plant is broken");
            Assert.That(Crumbs.Flying, NUnit.Framework.Is.InRange(4, BreakCrumbs.PerBlock / 2), "crumbs of a flower");
            int flower = Crumbs.Flying;
            bool green = false;
            foreach (float3 colour in Colours()){
                Assert.Greater(math.cmax(colour), 0.01f, "every crumb has a colour");
                green |= colour.y > colour.x;
            }

            Assert.IsTrue(green, "the thin stem and the leaves give crumbs too");
            yield return Gone();

            // From the side at the block under it
            Set(0, 0, 0, "FlowersRed");
            for (int z = -Size; z < 0; z++)
            for (int x = -Size; x <= Size; x++)
                Set(x, -1, z, null);
            Look(new float3(0.5f, -0.5f, -2f), new float3(0.5f, -0.5f, 0.5f));
            yield return Click();
            Assert.AreEqual(0, _world.GetVoxel(_stage), "the plant lost its hold");
            Assert.AreEqual(BreakCrumbs.PerBlock + flower, Crumbs.Flying, "crumbs of the block and of the plant on it");

            Crumbs.Clear();
            Set(0, 0, 0, "FlowersRed");
            Crumbs.Note(new List<(int3, ushort)>{ (_stage, 0) }, _stage);
            Crumbs.Throw(true);
            Assert.That(Crumbs.Flying, NUnit.Framework.Is.InRange(4, flower - 1), "fewer of a plant too while the button is held on");
        }

        [UnityTest]
        public IEnumerator HeldButton_ThrowsFewerFromTheSecondBlockOn_AndStopsWithIt(){
            Floor(0);
            for (int z = 0; z <= Size; z++) Set(0, 0, z, "Stone");
            Look(new float3(0.5f, 0.5f, -0.8f), new float3(0.5f, 0.5f, 0.5f));
            yield return Frames(0.1f);
            _rig.Press(PlayerButtonTestState.Attack);
            int most = 0;
            for (int i = 0; i < FramesPerSecond; i++){
                yield return null;
                most = math.max(most, Crumbs.Flying);
            }

            _rig.Release(PlayerButtonTestState.Attack);
            Assert.AreEqual(0, _world.GetVoxel(_stage + new int3(0, 0, Size)), "all the blocks are broken");
            Assert.AreEqual(BreakCrumbs.PerBlock + Size * BreakCrumbs.PerHeldBlock, most, "the first block in full, the others with fewer");
            yield return Gone();

            Set(0, 0, 0, "Stone");
            yield return Click();
            Assert.AreEqual(BreakCrumbs.PerBlock, Crumbs.Flying, "the next click is in full again");
            yield return Gone();
        }

        [UnityTest]
        public IEnumerator UnderWater_CrumbsSinkToTheGround_AndLastLonger(){
            Fill("Water");
            Floor(0, "Sand");
            Set(0, 0, 0, "Stone");
            yield return Click();
            Assert.AreEqual(BreakCrumbs.PerBlock, Crumbs.Flying);
            for (int i = 0; i < Crumbs.Flying; i++){
                BreakCrumbs.Crumb crumb = Crumbs.At(i, out _);
                Assert.AreEqual(1f, crumb.InLiquid, "it knows that it is under water");
                Assert.AreEqual(0f, LandsAt(crumb).y, 1e-3f, "it sinks to the sand");
            }

            yield return Frames(1.8f);
            Assert.AreEqual(BreakCrumbs.PerBlock, Crumbs.Flying, "all are still there when the first in the air would be gone");
            yield return Gone();
        }

        [UnityTest]
        public IEnumerator BrokenGround_LetsTheCrumbsOnItFallOn(){
            Floor(-2);
            Floor(0);
            Set(0, 0, 0, "Dirt");
            yield return Click();
            yield return Frames(0.55f); // the most have come down
            int before = Crumbs.Flying, over = 0;
            for (int i = 0; i < before; i++)
                if (math.all(math.floor(LandsAt(Crumbs.At(i, out _)).xz) == 0f)) over++;
            Assert.Greater(over, 0, "some lie where the block was");

            yield return Click(); // now at the floor under it
            Assert.AreEqual(0, _world.GetVoxel(_stage - new int3(0, 1, 0)), "the floor is broken");
            int lower = 0, asBefore = 0, dead = before + BreakCrumbs.PerBlock - Crumbs.Flying;
            for (int i = 0; i < before - dead; i++){
                BreakCrumbs.Crumb crumb = Crumbs.At(i, out _);
                float3 at = LandsAt(crumb);
                bool hole = math.all(math.floor(at.xz) == 0f);
                Assert.AreEqual(hole ? -2f : 0f, at.y, 1e-3f, $"crumb {i} at {at}");
                if (hole) lower++;
                else asBefore++;
            }

            Assert.Greater(lower, 0, "crumbs fall into the hole");
            Assert.Greater(asBefore, 0, "crumbs beside it stay");
            yield return Gone();
        }

        [UnityTest]
        public IEnumerator MiningDownWithTheButtonHeld_KeepsTheCrumbsOutOfTheWalls(){
            // Every 0.15 s the ground goes from under crumbs that are still in the air
            for (int top = -3; top <= 1; top++) Floor(top);
            Look(new float3(0.5f, 1.2f, 0.1f), new float3(0.5f, 0.2f, 0.277f)); // as steep as the player can look, 80 degrees
            yield return Frames(0.1f);
            _rig.Press(PlayerButtonTestState.Attack);
            int before = 0, falling = 0;
            for (int i = 0; i < 0.7f * FramesPerSecond; i++){
                yield return null;
                if (Crumbs.Flying > before)
                    for (int c = 0; c < before; c++)
                        if (LandsAt(Crumbs.At(c, out _)).y < -0.5f) falling++;
                before = Crumbs.Flying;
                for (int c = 0; c < before; c++) AssertStaysOutOfBlocks(c);
            }

            _rig.Release(PlayerButtonTestState.Attack);
            Assert.AreEqual(0, _world.GetVoxel(_stage - new int3(0, 2, 0)), "it is three blocks deep");
            Assert.Greater(falling, 10, "crumbs fall on");
            yield return Gone();
        }

        /// <summary>The rest of a crumb's way through the air leads through no block, and ends on one.</summary>
        private void AssertStaysOutOfBlocks(int index){
            BreakCrumbs.Crumb crumb = Crumbs.At(index, out _);
            float now = Crumbs.Now - crumb.Start, end = math.min(crumb.Land, crumb.Life + crumb.Birth - crumb.Start);
            for (float t = now; t < end; t += 0.02f){
                float3 at = crumb.Position + crumb.Velocity * t;
                at.y -= 0.5f * BreakCrumbs.Gravity * t * t;
                Assert.AreEqual(0, _world.GetVoxel((int3)math.floor(at)), $"crumb {index} is in a block after {t} s, at {at - _stage}, thrown {crumb.Velocity}");
            }

            float2 lands = crumb.LandsAt;
            Assert.AreEqual(0, _world.GetVoxel((int3)math.floor(new float3(lands.x, crumb.Floor + 0.01f, lands.y))), $"crumb {index} ends in a block");
        }

        [UnityTest]
        public IEnumerator BlockOnTheShore_ThrowsItsCrumbsThroughTheAir(){
            Floor(0, "Sand");
            Set(0, -1, 0, "Water");
            Set(1, 0, 0, "Water");
            Set(-1, 0, 0, "Stone");
            Set(0, 0, 1, "Stone");
            Set(0, 0, 0, "Stone");
            yield return Click();
            Assert.AreEqual(0, _world.GetVoxel(_stage), "the block is broken");
            Assert.AreEqual(BreakCrumbs.PerBlock, Crumbs.Flying);
            for (int i = 0; i < Crumbs.Flying; i++) Assert.AreEqual(0f, Crumbs.At(i, out _).InLiquid, "it falls, the air is open above it");
            yield return Gone();
        }

        [UnityTest]
        public IEnumerator WallOfADryTunnel_ThrowsItsCrumbsThroughTheAir_WhateverLiesBehind(){
            (string liquid, int3 at, int3 broken)[] cases = {
                ("Water", new int3(0, 0, 1), int3.zero), ("Water", new int3(1, 0, 0), int3.zero), ("Water", new int3(0, -1, 0), int3.zero),
                ("Lava", new int3(0, 0, 1), int3.zero), ("Water", new int3(0, 2, -1), new int3(0, 1, -1)) // the last in its ceiling
            };
            foreach ((string liquid, int3 at, int3 broken) in cases){
                Crumbs.Clear();
                Fill("Stone");
                for (int z = -Size; z < 0; z++) Set(0, 0, z, null);
                Set(at.x, at.y, at.z, liquid);
                if (broken.y > 0) Look(new float3(0.5f, 0.4f, -2.4f), new float3(0.5f, 1.1f, -0.5f));
                else Look(new float3(0.5f, 0.5f, -2f), new float3(0.5f, 0.5f, 0.5f));
                yield return Click();
                Assert.AreEqual(0, _world.GetVoxel(_stage + broken), "the block is broken");
                Assert.AreEqual(BreakCrumbs.PerBlock, Crumbs.Flying);
                for (int i = 0; i < Crumbs.Flying; i++) Assert.AreEqual(0f, Crumbs.At(i, out _).InLiquid, $"{liquid} at {at}: it falls into the tunnel");
            }

            yield return Gone();
        }

        [UnityTest]
        public IEnumerator BlockUnderWater_BesideAHoleDugBefore_StillSinks(){
            Fill("Water");
            Floor(0, "Sand");
            Set(0, 0, 0, "Stone");
            Set(1, 0, 0, null);
            yield return Click();
            Assert.AreEqual(BreakCrumbs.PerBlock, Crumbs.Flying);
            for (int i = 0; i < Crumbs.Flying; i++) Assert.AreEqual(1f, Crumbs.At(i, out _).InLiquid, "it knows that it is under water");
            yield return Gone();
        }

        [UnityTest]
        public IEnumerator FailedStart_LeavesNothingBehind(){
            RendererSettings settings = new(){ crumbShader = Shader.Find("Hidden/Engine/BreakCrumbs") };
            Assert.IsNotNull(settings.crumbShader);
            int before = CrumbMaterials();
            Assert.Catch(() => _ = new BreakCrumbs(settings, _world), "there is nothing to give the colours");
            yield return null; // Unity destroys at the end of a frame
            Assert.AreEqual(before, CrumbMaterials(), "its material is gone again, and with it the buffers");

            yield break;

            int CrumbMaterials(){
                int count = 0;
                foreach (Material material in Resources.FindObjectsOfTypeAll<Material>())
                    if (material.shader == settings.crumbShader) count++;
                return count;
            }
        }

        [UnityTest]
        public IEnumerator WithoutGroundInReach_TheyAreGoneBeforeTheyFallThroughAny(){
            Set(0, 0, 0, "Stone");
            yield return Click();
            Assert.AreEqual(BreakCrumbs.PerBlock, Crumbs.Flying);
            for (int i = 0; i < Crumbs.Flying; i++){
                BreakCrumbs.Crumb crumb = Crumbs.At(i, out _);
                float y = crumb.Position.y + crumb.Velocity.y * crumb.Life - 0.5f * BreakCrumbs.Gravity * crumb.Life * crumb.Life;
                Assert.GreaterOrEqual(y, _stage.y - 12.01f, $"crumb {i} falls deeper than ground was looked for");
            }

            yield return Gone();
        }

        [UnityTest]
        public IEnumerator GlowingBlock_ThrowsCrumbsThatShine(){
            Floor(0);
            Set(0, 0, 0, "Magma");
            yield return Click();
            Vector4[] all = new Vector4[BreakCrumbs.Capacity];
            Crumbs.Colours.GetData(all);
            float brightest = 0f;
            bool orange = false;
            for (int i = 0; i < Crumbs.Flying; i++){
                Crumbs.At(i, out int slot);
                brightest = math.max(brightest, all[slot].w);
                orange |= all[slot].y > 0.17f * all[slot].x; // linear: 0.22 in the veins, 0.12 in the plates
            }

            Assert.Greater(brightest, 0f, "the crumbs have the light of the faces they come from");
            Assert.IsTrue(orange, "the thin veins give crumbs too");
            yield return Gone();
        }

        [UnityTest]
        public IEnumerator TallPlant_ThrowsALimitedNumber_SpreadOverIt(){
            Floor(-3, "Sand");
            const int height = 24;
            for (int y = -3; y < height - 3; y++) Set(0, y, 0, "Cactus");
            Look(new float3(0.5f, -2.5f, -1.8f), new float3(0.5f, -2.5f, 0.5f));
            yield return Click();
            Assert.AreEqual(0, _world.GetVoxel(_stage + new int3(0, height - 4, 0)), "the whole plant is gone");
            Assert.That(Crumbs.Flying, NUnit.Framework.Is.InRange(BreakCrumbs.PerRest / 2, BreakCrumbs.PerRest + BreakCrumbs.PerBlock));
            float lowest = float.MaxValue, highest = float.MinValue;
            for (int i = 0; i < Crumbs.Flying; i++){
                float y = Crumbs.At(i, out _).Position.y - _stage.y;
                lowest = math.min(lowest, y);
                highest = math.max(highest, y);
            }

            Assert.Less(lowest, -2f, "crumbs at the foot");
            Assert.Greater(highest, height - 6f, "crumbs at the top");
            yield return Gone();
        }

        [UnityTest]
        public IEnumerator BigEdits_FarOnes_AndFullRings_StayInTheirLimits(){
            // What breaks several blocks at once, straight at the one way in
            List<(int3, ushort)> writes = new();
            for (int x = -Size; x <= Size; x++)
            for (int z = -Size; z <= Size; z++)
            for (int y = -4; y < 0; y++){
                Set(x, y, z, "Dirt");
                writes.Add((_stage + new int3(x, y, z), 0));
            }

            yield return null;
            Assert.Greater(writes.Count, BreakCrumbs.MostCells);
            float3 eye = _stage;
            Throw(writes, eye);
            Assert.AreEqual(0, Crumbs.Flying, "a big edit throws none");
            writes.RemoveRange(BreakCrumbs.MostCells, writes.Count - BreakCrumbs.MostCells);
            Throw(writes, eye + new float3(0f, BreakCrumbs.Farthest + 8f, 0f));
            Assert.AreEqual(0, Crumbs.Flying, "a far one throws none");
            Throw(writes, eye);
            Assert.That(Crumbs.Flying, NUnit.Framework.Is.InRange(BreakCrumbs.PerBlock, BreakCrumbs.PerBlock + BreakCrumbs.PerRest), "one at the limit");
            for (int i = 0; i < 12; i++) Throw(writes, eye);
            Assert.AreEqual(BreakCrumbs.Capacity, Crumbs.Flying, "the ring is full, the oldest are gone");
            yield return Gone();

            // As fast as the button breaks, each time as many as one break gives: the oldest shrink away before their places
            // are needed, none is thrown out while it is to be seen
            Throw(writes, eye);
            int each = Crumbs.Flying, most = 0;
            for (int i = 0; i < 16; i++){
                yield return Frames(0.15f);
                int before = Crumbs.Flying;
                Throw(writes, eye);
                Assert.AreEqual(before + each, Crumbs.Flying, $"break {i} throws out crumbs");
                most = math.max(most, Crumbs.Flying);
            }

            Assert.Greater(most, BreakCrumbs.Capacity - BreakCrumbs.Reserve, "it came to the limit");
            yield return Gone();

            static void Throw(List<(int3, ushort)> writes, float3 eye){
                Crumbs.Note(writes, eye);
                Crumbs.Throw();
            }
        }

        [UnityTest]
        public IEnumerator ConsoleEdits_ThrowNothing(){
            Floor(0, "Grass");
            Set(0, 0, 0, "FlowersRed");
            int3 a = _stage + new int3(-1, -1, -1), b = _stage + new int3(1, 0, 1);
            foreach (string line in new[]{
                         $"setvoxel {_stage.x} {_stage.y - 1} {_stage.z} std:air", "undo",
                         $"fill {a.x} {a.y} {a.z} {b.x} {b.y} {b.z} std:Stone", "undo",
                         $"fill {a.x} {a.y} {a.z} {b.x} {b.y} {b.z} std:air", "undo"
                     }){
                Assert.IsTrue(CommandConsole.Active.Submit(line), $"{line}: {CommandConsole.Active.Lines[^1].Text}");
                for (int i = 0; i < 5; i++){
                    yield return null;
                    Assert.AreEqual(0, Crumbs.Flying, line);
                }
            }

            Assert.AreEqual(Id("Grass"), _world.GetVoxel(_stage - new int3(0, 1, 0)), "the last undo is done");
        }

        [UnityTest]
        public IEnumerator Crumbs_StandStillWhileTheTimeDoes(){
            Floor(0);
            Set(0, 0, 0, "Stone");
            yield return Click();
            float now = Crumbs.Now;
            Time.captureDeltaTime = 0f;
            Time.timeScale = 0f;
            try{
                float until = Time.realtimeSinceStartup + 1f;
                yield return null;
                now = Crumbs.Now;
                while (Time.realtimeSinceStartup < until) yield return null;
                Assert.AreEqual(now, Crumbs.Now, 1e-4f, "their time stands still");
                Assert.AreEqual(BreakCrumbs.PerBlock, Crumbs.Flying, "none is gone");
            }
            finally{
                Time.timeScale = 1f;
            }

            yield return Gone();
        }

        [UnityTest]
        public IEnumerator Teleport_ClearsTheCrumbs_ATurnOfTheViewDoesNot(){
            Floor(0);
            Set(0, 0, 0, "Stone");
            yield return Click();
            Assert.Greater(Crumbs.Flying, 0);
            Vector3 eye = Camera.main!.transform.position;
            Assert.IsTrue(CommandConsole.Active.Submit("look 10 20"));
            Assert.Greater(Crumbs.Flying, 0, "turning the view leaves them");
            Assert.IsTrue(CommandConsole.Active.Submit(string.Format(CultureInfo.InvariantCulture, "pose {0:F2} {1:F2} {2:F2}", eye.x + 2f, eye.y, eye.z)));
            Assert.AreEqual(0, Crumbs.Flying, "none after a teleport");
        }

        [UnityTest, Timeout(300000)]
        [Explicit(PlayModeTestTiers.SlowReason), Category(PlayModeTestTiers.Slow)]
        public IEnumerator Crumbs_DoNotOutliveTheirWorld(){
            Throw();
            _world.Regenerate();
            Assert.AreEqual(0, Crumbs.Flying, "none in the regenerated world");
            yield return StageThere();

            Throw();
            int distance = _world.DrawDistance;
            try{
                Assert.IsTrue(_world.ChangeDrawDistance(distance - 1));
                Assert.AreEqual(0, Crumbs.Flying, "none after another draw distance");
            }
            finally{
                if (_world.DrawDistance != distance) _world.ChangeDrawDistance(distance);
            }

            yield return StageThere();

            void Throw(){
                Set(0, 0, 0, "Stone");
                Crumbs.Note(new[]{ (_stage, (ushort)0) }, _stage);
                Crumbs.Throw();
                Assert.Greater(Crumbs.Flying, 0);
            }
        }

        [UnityTest]
        public IEnumerator Crumbs_ComeDownOnHalfBlocks_AndStayOutOfWalls(){
            // A niche: a wall behind and on both sides, a half block in front
            Floor(0);
            for (int x = -1; x <= 1; x++)
            for (int y = 0; y <= 1; y++)
            for (int z = 0; z <= 1; z++)
                Set(x, y, z, "Stone");
            for (int x = -Size; x <= Size; x++) Set(x, 0, -1, "StoneSlab");
            Look(new float3(0.5f, 1f, -1.8f), new float3(0.5f, 0.75f, 0.5f));
            // Only a few of a block's crumbs start high and far enough in front, so several blocks
            int onSlab = 0, inside = 0, along = 0;
            string each = "";
            for (int block = 0; block < 6; block++){
                Crumbs.Clear();
                Set(0, 0, 0, "Stone");
                yield return Frames(0.05f);
                yield return Click();
                Assert.AreEqual(0, _world.GetVoxel(_stage), "the block in the wall is broken");
                Assert.Greater(Crumbs.Flying, 0);
                for (int i = 0; i < Crumbs.Flying; i++){
                    float3 at = LandsAt(Crumbs.At(i, out _));
                    Assert.Less(at.z, 1f, $"crumb {i} is not in the wall behind: {at}");
                    if (at.z >= 0f) Assert.That(at.x, NUnit.Framework.Is.InRange(0f, 1f), $"crumb {i} is not in the wall beside: {at}");
                    bool slab = at.z < 0f && at.z >= -1f;
                    Assert.AreEqual(slab ? 0.5f : 0f, at.y, 1e-3f, $"crumb {i} at {at}");
                    if (slab) onSlab++;
                    if (at.z < 0f) continue;
                    inside++;
                    if (math.cmin(new float3(at.x, 1f - at.x, 1f - at.z)) < 0.07f) along++;
                }

                each += $" {onSlab}";
            }

            TestContext.WriteLine($"on the half blocks, added up:{each}; along the walls {along} of {inside}");
            Assert.Less(along, inside / 2, "they do not lie in a row along the walls");
            Assert.Greater(onSlab, 0, "some fly out onto the half blocks");
            yield return Gone();
        }

        [UnityTest]
        public IEnumerator CrumbsFromAHole_ClearItsEdge_OrStayInIt(){
            // A block in the face of a wall, three blocks over the ground
            Floor(-3);
            for (int x = -1; x <= 1; x++)
            for (int y = -3; y <= 1; y++)
            for (int z = 0; z <= 1; z++)
                Set(x, y, z, "Stone");
            Look(new float3(0.5f, 0.5f, -1.8f), new float3(0.5f, 0.5f, 0.5f));
            yield return Click();
            Assert.AreEqual(0, _world.GetVoxel(_stage), "the block in the wall is broken");
            int below = 0;
            for (int i = 0; i < Crumbs.Flying; i++){
                BreakCrumbs.Crumb crumb = Crumbs.At(i, out _);
                float3 at = LandsAt(crumb);
                if (at.y > -0.5f){
                    Assert.That(at.z, NUnit.Framework.Is.InRange(0f, 1f), $"crumb {i} stays in the hole: {at}");
                    continue;
                }

                // Its lower side at the hole's floor: by then it is out of the wall
                float half = 0.5f * crumb.Size, time = BreakCrumbs.Fall(crumb.Position.y - _stage.y - half, crumb.Velocity.y);
                Assert.Less(crumb.Position.z + crumb.Velocity.z * time - _stage.z, -half, $"crumb {i} does not go through the wall");
                Assert.AreEqual(-3f, at.y, 1e-3f, $"crumb {i} comes down on the ground: {at}");
                below++;
            }

            Assert.Greater(below, 0, "some fall out");
            yield return Gone();
        }

        [UnityTest]
        public IEnumerator NothingFlying_DrawsNothing_AndPlacingThrowsNothing(){
            Floor(0);
            yield return Frames(0.1f);
            Assert.AreEqual(0, DrawsOfAPicture(), "no draw before a break");
            _editor.GetType().GetField("voxelId", Fields)!.SetValue(_editor, Id("Stone"));
            _rig.Press(PlayerButtonTestState.Place);
            yield return Frames(0.1f);
            _rig.Release(PlayerButtonTestState.Place);
            yield return Frames(0.1f);
            Assert.AreEqual(Id("Stone"), _world.GetVoxel(_stage), "a block is placed");
            Assert.AreEqual(0, DrawsOfAPicture(), "no draw after placing");

            yield return Click();
            Assert.AreEqual(1, DrawsOfAPicture(), "one draw while crumbs fly");
            yield return Gone();
            Assert.AreEqual(0, DrawsOfAPicture(), "no draw once they are gone");
        }

        /// <summary>Renders the player's camera once, as a frame does; without a window no camera renders on its own.</summary>
        private static int DrawsOfAPicture(){
            RenderTexture target = RenderTexture.GetTemporary(64, 36, 24);
            Texture2D picture = new(64, 36, TextureFormat.RGB24, false);
            int before = Crumbs.Draws;
            try{
                ShotRunner.Render(Camera.main, target, picture, 60f);
                return Crumbs.Draws - before;
            }
            finally{
                Object.DestroyImmediate(picture);
                RenderTexture.ReleaseTemporary(target);
            }
        }

        [UnityTest]
        public IEnumerator FlyingCrumbs_AllocateNothing(){
            Floor(0);
            Set(0, 0, 0, "Stone");
            Set(1, 0, 0, "Stone");
            yield return Click();
            Camera cam = Camera.main;
            Crumbs.Draw(cam);
            Assert.That(() => Crumbs.Draw(cam), Is.Not.AllocatingGCMemory(), "a frame's draw");

            (int3, ushort)[] writes = { (_stage + new int3(1, 0, 0), 0) };
            float3 eye = cam!.transform.position;
            Crumbs.Note(writes, eye);
            Crumbs.Throw();
            Assert.That(() => {
                Crumbs.Note(writes, eye);
                Crumbs.Throw();
            }, Is.Not.AllocatingGCMemory(), "a break");
            yield return Gone();
        }

        [UnityTest, Explicit(PlayModeTestTiers.ReportReason), Category(PlayModeTestTiers.Report)]
        public IEnumerator CostOfABreak_Report(){
            Floor(-3, "Sand");
            // At the pace of the held button, so as many crumbs lie around as in the game
            const float pace = 0.15f;
            const int rounds = 60;
            string[] cactus = new string[24];
            Array.Fill(cactus, "Cactus");
            TestContext.WriteLine($"Burst {(BurstCompiler.IsEnabled ? "on" : "off")}, its safety checks {(BurstCompiler.Options.EnableBurstSafetyChecks ? "on" : "off")}, job debugger {(JobsUtility.JobDebuggerEnabled ? "on" : "off")}");
            TestContext.WriteLine("Medians add up with EditCostReport's; the sum of two p95 is an upper bound.");
            foreach (string[] stack in new[]{ new[]{ "Stone" }, new[]{ "Grass", "FlowersRed" }, new[]{ "Grass", "ReedsTall", "ReedsTallTop" }, cactus }){
                int cells = stack.Length;
                string name = cells < 4 ? string.Join(" + ", stack) : stack[0];
                List<(int3, ushort)> writes = new();
                for (int y = 0; y < cells; y++) writes.Add((_stage + new int3(0, y - 3, 0), 0));
                float[] note = new float[rounds], thrown = new float[rounds];
                int most = 0;
                for (int i = 0; i < rounds; i++){
                    for (int y = 0; y < cells; y++) Set(0, y - 3, 0, stack[y]);
                    yield return Frames(pace);
                    long start = Stopwatch.GetTimestamp();
                    Crumbs.Note(writes, (float3)_stage);
                    note[i] = Milliseconds(start);
                    _world.SetVoxels(writes);
                    start = Stopwatch.GetTimestamp();
                    Crumbs.Throw();
                    thrown[i] = Milliseconds(start);
                    yield return null;
                    most = math.max(most, Crumbs.Flying);
                }

                TestContext.WriteLine(FormattableString.Invariant($"{name}, the first of all: note {note[0]:F3} ms, throw {thrown[0]:F3} ms"));
                Array.Sort(note);
                Array.Sort(thrown);
                TestContext.WriteLine(FormattableString.Invariant($"{name}, {cells} cells: note median {note[rounds / 2]:F3} ms, p95 {note[rounds * 95 / 100]:F3} ms, max {note[^1]:F3} ms; throw median {thrown[rounds / 2]:F3} ms, p95 {thrown[rounds * 95 / 100]:F3} ms, max {thrown[^1]:F3} ms; at most {most} crumbs"));
            }

            yield return Gone();

            static float Milliseconds(long start) => (Stopwatch.GetTimestamp() - start) * 1000f / Stopwatch.Frequency;
        }
    }
}
