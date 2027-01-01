using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Engine.Scripts.Commands;
using Engine.Scripts.Utils;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     The play-test, building, player and comfort commands without the game: chains with ";", the saved history, back, marks,
    ///     where, fill / replace / clone / undo, locate with a count, regen and draw, time, mode, speed and give, on
    ///     fake worlds, players and services.
    /// </summary>
    [Category(TestAreas.Engine)]
    public class ConsoleMoreCommandsTests{
        private static readonly (ushort, string)[] Voxels = {
            (0, "std:air"), (1, "std:Stone"), (2, "std:Sand"), (3, "std:Grass"), (4, "mod:Stone")
        };

        private static readonly Vector3 Start = new(10.25f, 64f, -3.5f);

        private FakeMover _player;
        private FakeStorage _storage;
        private FakeWorld _world;

        [SetUp]
        public void SetUp(){
            _world = new FakeWorld();
            _player = new FakeMover{ Position = Start };
            _storage = new FakeStorage();
        }

        private CommandConsole NewConsole(ICommandStorage storage = null){
            return new CommandConsole(CommandRegistry.CreateWithBuiltins()){
                World = _world, Player = _player, Storage = storage
            };
        }

        private static string LastLine(CommandConsole console){
            return console.Lines.Count > 0 ? console.Lines[^1].Text : null;
        }

        /// <summary>The output lines after the echo of the last entered line.</summary>
        private static string[] Output(CommandConsole console){
            int echo = console.Lines.Count - 1;
            while (echo >= 0 && console.Lines[echo].Kind != ConsoleLineKind.Input) echo--;
            return console.Lines.Skip(echo + 1).Select(l => l.Text).ToArray();
        }

        private static string[] Items(CommandConsole console, string text){
            return console.Suggest(text).Items.ToArray();
        }

        /// <summary>Ticks the running edit to its end, one batch per tick; returns the number of ticks.</summary>
        private static int RunEdit(CommandConsole console){
            int ticks = 0;
            while (console.Tick(0)){
                ticks++;
                Assert.Less(ticks, 100_000, "the edit does not end");
            }

            return ticks;
        }

        // ── Chains ───────────────────────────────────────────────────────────

        [Test]
        public void Chain_RunsInOrder_StopsAtTheFirstFailure(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("tp 1 70 1; tp 2 70 2"), LastLine(console));
            Assert.AreEqual(new Vector3(2.5f, 70f, 2.5f), _player.Position);
            CollectionAssert.AreEqual(new[]{ "tp 1 70 1; tp 2 70 2" }, console.History.ToArray(), "one history entry");

            Assert.IsFalse(console.Submit("tp 1 70 1;fly; tp 3 70 3"));
            Assert.AreEqual(new Vector3(1.5f, 70f, 1.5f), _player.Position, "the third command did not run");
            Assert.AreEqual("(2/3) Unknown command 'fly'. Type help for the list of commands.", LastLine(console));
            Assert.AreEqual("fly; tp 3 70 3", console.Unrun, "the part that ran is not run again");
            Assert.IsTrue(console.Submit("tp 4 70 4;;"), "empty parts do nothing");
            Assert.IsNull(console.Unrun);

            Assert.IsFalse(console.Submit("tp 1 70 1; tp 2 70 2; nope 3"));
            Assert.AreEqual("nope 3", console.Unrun);
            Assert.AreEqual("(3/3) Unknown command 'nope'. Type help for the list of commands.", LastLine(console));
            Assert.IsFalse(console.Submit("  fly  "));
            Assert.AreEqual("fly", console.Unrun, "a single command stays as it is");
            Assert.AreEqual("Unknown command 'fly'. Type help for the list of commands.", LastLine(console), "no part number");
        }

        [Test]
        public void BrokenParameter_GivesAnErrorLine_AndNoCompletion(){
            CommandRegistry registry = CommandRegistry.CreateWithBuiltins();
            registry.Register(new BrokenCommand());
            CommandConsole console = new(registry){ World = _world, Player = _player };
            LogAssert.Expect(LogType.Exception, new Regex("broken parameter"));
            Assert.IsFalse(console.Submit("broken 1"));
            Assert.AreEqual("broken failed: broken parameter", LastLine(console));
            Assert.AreEqual(ConsoleLineKind.Error, console.Lines[^1].Kind);

            LogAssert.Expect(LogType.Exception, new Regex("broken parameter"));
            Assert.AreEqual(0, console.Suggest("broken ").Items.Count, "completion fails quietly");
            Assert.AreEqual(0, console.Suggest("broken 2").Items.Count, "and is reported only once");
            Assert.AreEqual("broken 2", console.Tab("broken 2"));
        }

        [Test]
        public void Chain_CompletesTheLastCommand(){
            CommandConsole console = NewConsole();
            CollectionAssert.AreEqual(new[]{ "teleport", "template", "time", "tp" }, Items(console, "help; t"));
            Assert.AreEqual("help; tp ~ ~ ~ ", console.Tab("help; tp "));
            Completion completion = console.Suggest("tp 1 2 3;setvoxel 0 0 0 std:s");
            Assert.AreEqual("tp 1 2 3;setvoxel 0 0 0 ".Length, completion.ReplaceStart);
            Assert.AreEqual("tp 1 2 3;setvoxel 0 0 0 std:Sand", console.Tab("tp 1 2 3;setvoxel 0 0 0 std:s"));
        }

        // ── History ──────────────────────────────────────────────────────────

        [Test]
        public void History_IsSavedAndLoadedAgain(){
            CommandConsole console = NewConsole(_storage);
            console.Submit("help");
            console.Submit("where");
            Assert.AreEqual("help\nwhere", _storage.Values[CommandConsole.HistoryKey]);

            CommandConsole next = NewConsole(_storage);
            CollectionAssert.AreEqual(new[]{ "help", "where" }, next.History.ToArray());
            Assert.AreEqual("where", next.HistoryPrevious(""));
            Assert.AreEqual(0, NewConsole().History.Count, "no storage, no history");
        }

        // ── back ─────────────────────────────────────────────────────────────

        [Test]
        public void Back_ReturnsToBeforeTheLastTeleport(){
            CommandConsole console = NewConsole();
            Assert.IsFalse(console.Submit("back"));
            Assert.AreEqual("No teleport to go back from.", LastLine(console));
            console.Submit("tp 5 70 5");
            Assert.IsTrue(console.Submit("back"), LastLine(console));
            Assert.AreEqual(Start, _player.Position);
            Assert.AreEqual("Back at 10.25 64 -3.5.", LastLine(console));
            Assert.IsTrue(console.Submit("back"), "twice goes there again");
            Assert.AreEqual(new Vector3(5.5f, 70f, 5.5f), _player.Position);
        }

        // ── Marks ────────────────────────────────────────────────────────────

        [Test]
        public void Mark_GotoAndUnmark(){
            CommandConsole console = NewConsole(_storage);
            Assert.IsTrue(console.Submit("mark home"), LastLine(console));
            Assert.AreEqual("Marked home at 10.25 64 -3.5.", LastLine(console));
            console.Submit("tp 300 80 300");
            Assert.IsTrue(console.Submit("goto HOME"), LastLine(console));
            Assert.AreEqual(Start, _player.Position);
            StringAssert.StartsWith("Teleported to mark home at 10.25 64 -3.5 (", LastLine(console));
            Assert.IsTrue(console.Submit("back"), "goto keeps the place for back");
            Assert.AreEqual(new Vector3(300.5f, 80f, 300.5f), _player.Position);

            Assert.IsTrue(console.Submit("mark home"), LastLine(console));
            Assert.AreEqual("Moved mark home to 300.5 80 300.5.", LastLine(console));
            CollectionAssert.AreEqual(new[]{ "Desert", "peak", "home" }, Items(console, "goto "), "targets, then marks");
            CollectionAssert.AreEqual(new[]{ "home" }, Items(console, "unmark h"));

            Assert.IsTrue(console.Submit("unmark home"), LastLine(console));
            Assert.AreEqual("Deleted mark home.", LastLine(console));
            Assert.IsFalse(console.Submit("unmark home"));
            Assert.AreEqual("There is no mark 'home'.", LastLine(console));
            Assert.IsFalse(console.Submit("goto home"));
            Assert.AreEqual("Unknown target or mark 'home'. Known: Desert, peak.", LastLine(console));
        }

        [Test]
        public void Mark_RefusesTargetNamesAndBadNames(){
            CommandConsole console = NewConsole();
            Assert.IsFalse(console.Submit("mark desert"));
            Assert.AreEqual("'Desert' is a locate target; pick another name.", LastLine(console));
            Assert.IsFalse(console.Submit("mark a.b"));
            Assert.AreEqual("<name> may only have letters, digits, - and _, not 'a.b'.", LastLine(console));
            Assert.IsTrue(console.Submit("mark camp_2-b"), LastLine(console));
        }

        [Test]
        public void Marks_ArePerSeedAndSurviveANewConsole(){
            CommandConsole console = NewConsole(_storage);
            Assert.IsTrue(console.Submit("marks"), LastLine(console));
            Assert.AreEqual("No marks in this world.", LastLine(console));
            console.Submit("mark b");
            console.Submit("tp 10 64 297");
            console.Submit("mark a");
            console.Submit("marks");
            CollectionAssert.AreEqual(new[]{ "a at 10.5 64 297.5 (0 blocks away)", "b at 10.25 64 -3.5 (301 blocks away)" },
                Output(console));
            Assert.AreEqual("a 10.5 64 297.5\nb 10.25 64 -3.5", _storage.Values[CommandMarks.KeyPrefix + "42"]);

            _world.Seed = 7;
            console.Submit("marks");
            Assert.AreEqual("No marks in this world.", LastLine(console), "another seed, other marks");
            _world.Seed = 42;

            CommandConsole next = NewConsole(_storage);
            Assert.IsTrue(next.Submit("goto b"));
            Assert.AreEqual(Start, _player.Position);
        }

        // ── where ────────────────────────────────────────────────────────────

        [Test]
        public void Where_ShowsPositionColumnClimateAndSeed(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("where"), LastLine(console));
            CollectionAssert.AreEqual(new[]{
                "Feet 10.25 64 -3.5 · block 10 64 -4 · chunk 0 -1",
                "Biome Plains · ground top 70 · province craton",
                "Climate T 0.10 F -0.25 C 0.50 E 0.00 W 1.00 · seed 42"
            }, Output(console));

            console.World = new BareWorld();
            console.Submit("where");
            CollectionAssert.AreEqual(new[]{ "Feet 10.25 64 -3.5 · block 10 64 -4 · chunk 0 -1" }, Output(console),
                "a world that cannot say more");
        }

        // ── fill, replace, clone, undo ───────────────────────────────────────

        [Test]
        public void Fill_SetsTheBox_UndoTakesItBack(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("fill 1 1 0 0 0 1 std:sand"), LastLine(console));
            Assert.AreEqual("Filled 8 blocks with std:Sand (0 0 0 to 1 1 1).", LastLine(console));
            Assert.AreEqual(2, _world.Get(new Vector3Int(1, 1, 1)));
            Assert.AreEqual(1, _world.BulkCalls, "one bulk write");

            Assert.IsTrue(console.Submit("fill 0 0 0 1 1 1 std:sand"), LastLine(console));
            Assert.AreEqual("Filled 0 blocks with std:Sand (0 0 0 to 1 1 1).", LastLine(console));
            Assert.AreEqual(1, console.Undo.Count, "a fill that changes nothing is no undo step");

            Assert.IsTrue(console.Submit("undo"), LastLine(console));
            Assert.AreEqual("Undid fill (8 blocks; nothing more to undo).", LastLine(console));
            Assert.AreEqual(1, _world.Get(new Vector3Int(1, 1, 1)), "the stone is back");
            Assert.IsFalse(console.Submit("undo"));
            Assert.AreEqual("Nothing to undo.", LastLine(console));
        }

        [Test]
        public void Fill_RefusesBigOutsideAndUnloadedBoxes(){
            CommandConsole console = NewConsole();
            Assert.IsFalse(console.Submit("fill 0 0 0 100 100 100 std:sand"));
            Assert.AreEqual("The box has 1030301 blocks; at most 524288 at once.", LastLine(console));
            Assert.IsFalse(console.Submit("fill 0 510 0 1 512 1 std:sand"));
            Assert.AreEqual("The box reaches outside the world (y 0 to 511).", LastLine(console));
            Assert.IsFalse(console.Submit("fill -1 0 0 1 0 0 std:sand"));
            Assert.AreEqual("The chunk at -1 0 0 is not loaded.", LastLine(console));
            Assert.AreEqual(0, _world.BulkCalls);
            Assert.IsFalse(console.Submit("fill 0 0 0 1 1 x std:sand"));
            Assert.AreEqual("<z2> must be a number or ~, not 'x'.", LastLine(console));
        }

        [Test]
        public void Fill_Shapes_CountTheirCells(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("fill sphere 10 20 10 2 std:sand"), LastLine(console));
            Assert.AreEqual("Filled 81 blocks with std:Sand (sphere at 10 20 10, radius 2).", LastLine(console));
            Assert.AreEqual(2, _world.Get(new Vector3Int(12, 20, 10)), "the radius reaches the axis cell");
            Assert.AreEqual(0, _world.Get(new Vector3Int(12, 22, 10)), "not the corner");

            Assert.IsTrue(console.Submit("fill Dome 30 20 10 2 std:sand"), LastLine(console));
            Assert.AreEqual("Filled 51 blocks with std:Sand (dome at 30 20 10, radius 2).", LastLine(console));
            Assert.AreEqual(0, _world.Get(new Vector3Int(30, 19, 10)), "nothing under the centre");

            Assert.IsTrue(console.Submit("fill cylinder 50 20 10 2 4 std:sand"), LastLine(console));
            Assert.AreEqual("Filled 84 blocks with std:Sand (cylinder at 50 20 10, radius 2, height 4).", LastLine(console));
            Assert.IsTrue(console.Submit("fill cone 70 30 10 2 -3 std:sand"), LastLine(console));
            Assert.AreEqual("Filled 35 blocks with std:Sand (cone at 70 30 10, radius 2, height -3).", LastLine(console));
            Assert.AreEqual(2, _world.Get(new Vector3Int(70, 28, 10)), "a negative height goes down");
            Assert.AreEqual(0, _world.Get(new Vector3Int(70, 31, 10)));
            Assert.IsTrue(console.Submit("fill pyramid 90 20 10 2 3 std:sand"), LastLine(console));
            Assert.AreEqual("Filled 35 blocks with std:Sand (pyramid at 90 20 10, radius 2, height 3).", LastLine(console));
            Assert.AreEqual(2, _world.Get(new Vector3Int(90, 22, 10)), "the tip");

            console.Submit("undo");
            Assert.AreEqual(0, _world.Get(new Vector3Int(90, 22, 10)), "undo takes a shape back");
        }

        [Test]
        public void Fill_Hollow_KeepsTheShell(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("fill sphere 10 20 10 3 std:sand hollow"), LastLine(console));
            Assert.AreEqual("Filled 98 blocks with std:Sand (hollow, sphere at 10 20 10, radius 3).", LastLine(console));
            Assert.AreEqual(0, _world.Get(new Vector3Int(10, 20, 10)), "the inside stays empty");
            Assert.IsTrue(console.Submit("fill cylinder 30 20 10 2 4 std:sand hollow"), LastLine(console));
            Assert.AreEqual("Filled 66 blocks with std:Sand (hollow, cylinder at 30 20 10, radius 2, height 4).", LastLine(console));
            Assert.IsTrue(console.Submit("fill box 50 10 0 52 12 2 std:sand hollow"), LastLine(console));
            Assert.AreEqual("Filled 26 blocks with std:Sand (hollow, 50 10 0 to 52 12 2).", LastLine(console));
            Assert.AreEqual(0, _world.Get(new Vector3Int(51, 11, 1)));
            Assert.IsTrue(console.Submit("fill 60 10 0 62 12 2 std:sand hollow"), LastLine(console));
            Assert.AreEqual("Filled 26 blocks with std:Sand (hollow, 60 10 0 to 62 12 2).", LastLine(console));
        }

        [Test]
        public void Fill_ShapeRuns_MatchTheCellsInside(){
            Vector3Int c = new(40, 100, -20);
            VoxelShape[] shapes = {
                VoxelShape.Box(new CellBox(c, c + new Vector3Int(4, 6, 3))), VoxelShape.Box(new CellBox(c, c + new Vector3Int(4, 1, 3))),
                VoxelShape.Sphere(c, 1), VoxelShape.Sphere(c, 7), VoxelShape.Dome(c, 6), VoxelShape.Cylinder(c, 5, 9),
                VoxelShape.Cylinder(c, 3, -2), VoxelShape.Cone(c, 7, 11), VoxelShape.Cone(c, 4, -6), VoxelShape.Pyramid(c, 6, 8),
                VoxelShape.Pyramid(c, 5, -13), VoxelShape.Pyramid(c, 1, 1)
            };
            foreach (VoxelShape shape in shapes)
            foreach (bool hollow in new[]{ false, true }){
                HashSet<Vector3Int> expected = new();
                for (int x = shape.Bounds.Min.x; x <= shape.Bounds.Max.x; x++)
                for (int y = shape.Bounds.Min.y; y <= shape.Bounds.Max.y; y++)
                for (int z = shape.Bounds.Min.z; z <= shape.Bounds.Max.z; z++){
                    Vector3Int p = new(x, y, z);
                    if (!shape.Contains(p)) continue;
                    if (hollow && shape.Contains(p + Vector3Int.left) && shape.Contains(p + Vector3Int.right) &&
                        shape.Contains(p + Vector3Int.down) && shape.Contains(p + Vector3Int.up) &&
                        shape.Contains(p + Vector3Int.forward) && shape.Contains(p + Vector3Int.back))
                        continue;
                    expected.Add(p);
                }

                HashSet<Vector3Int> got = new();
                int columns = 0;
                foreach (VoxelRun? step in shape.Runs(hollow, 7)){
                    if (step is not{ } run){
                        columns++;
                        continue;
                    }

                    Assert.AreEqual(7, run.Id);
                    for (int y = run.Bottom.y; y <= run.Top; y++)
                        Assert.IsTrue(got.Add(new Vector3Int(run.Bottom.x, y, run.Bottom.z)), "no cell twice");
                }

                string name = shape.Describe(hollow);
                Assert.AreEqual(shape.Bounds.Columns, columns, name);
                Assert.AreEqual(expected.Count, shape.Count(hollow), name);
                Assert.IsTrue(expected.SetEquals(got), name);
            }
        }

        [Test]
        public void Fill_Shapes_Refuse(){
            CommandConsole console = NewConsole();
            Assert.IsFalse(console.Submit("fill ball 1 2 3 std:sand"));
            Assert.AreEqual("<shape> must be one of box, sphere, dome, cylinder, cone, pyramid, chunk, not 'ball'.", LastLine(console));
            Assert.IsFalse(console.Submit("fill sphere 1 20 3"));
            Assert.AreEqual("Missing <radius>. Usage: fill <shape> <x> <y> <z> <radius> <voxel> [hollow]", LastLine(console));
            Assert.IsFalse(console.Submit("fill cone 30 20 30 2 0 std:sand"));
            Assert.AreEqual("<height> must not be 0.", LastLine(console));
            Assert.IsFalse(console.Submit("fill sphere 60 100 60 51 std:sand"));
            Assert.AreEqual("The sphere has 572363 blocks; at most 524288 at once.", LastLine(console));
            Assert.IsTrue(console.Submit("fill sphere 60 100 60 51 std:sand hollow"), "a hollow one fits");
            RunEdit(console);
            Assert.IsFalse(console.Submit("fill sphere 1 20 1 2 std:sand"));
            Assert.AreEqual("The chunk at -1 18 -1 is not loaded.", LastLine(console));
            Assert.IsFalse(console.Submit("fill dome 30 510 30 3 std:sand"));
            Assert.AreEqual("The dome reaches outside the world (y 0 to 511).", LastLine(console));
            Assert.IsFalse(console.Submit("fill sphere 30 20 30 65 std:sand"));
            Assert.AreEqual("<radius> must be 1 to 64, not 65.", LastLine(console));
        }

        [Test]
        public void Fill_CompletesAndHelpsPerShape(){
            CommandConsole console = NewConsole();
            Assert.IsFalse(console.Submit("fill"));
            Assert.AreEqual("Missing <shape>. Usage: fill <shape> ... <voxel> [hollow]", LastLine(console), "every form, not only the shape");
            CollectionAssert.AreEqual(FillCommand.Shapes, Items(console, "fill "));
            CollectionAssert.AreEqual(new[]{ "sphere" }, Items(console, "fill sp"));
            CollectionAssert.AreEqual(new[]{ "hollow" }, Items(console, "fill cone 1 2 3 4 5 std:sand "));
            Completion c = console.Suggest("fill cylinder 1 2 3 4 ");
            Assert.AreEqual("height", c.Command.ParametersFor(new[]{ "cylinder", "1", "2", "3", "4" })[c.ParameterIndex].Name);

            console.Submit("help fill");
            CollectionAssert.AreEqual(new[]{
                "fill <x1> <y1> <z1> <x2> <y2> <z2> <voxel> [hollow]",
                "fill box <x1> <y1> <z1> <x2> <y2> <z2> <voxel> [hollow]",
                "fill sphere|dome <x> <y> <z> <radius> <voxel> [hollow]",
                "fill cylinder|cone|pyramid <x> <y> <z> <radius> <height> <voxel> [hollow]",
                "fill chunk [<x> <z>] <voxel>",
                "Fills a box, sphere, dome, cylinder, cone, pyramid or whole chunk with a voxel; hollow leaves a shell."
            }, Output(console));
        }

        [Test]
        public void Replace_SwapsOnlyTheOneVoxel(){
            CommandConsole console = NewConsole();
            _world.Put(new Vector3Int(0, 2, 0), 2);
            Assert.IsTrue(console.Submit("replace 0 0 0 1 9 0 std:stone std:grass"), LastLine(console));
            Assert.AreEqual("Replaced 9 blocks of std:Stone with std:Grass (0 0 0 to 1 9 0).", LastLine(console));
            Assert.AreEqual(2, _world.Get(new Vector3Int(0, 2, 0)), "the sand stays");
            Assert.AreEqual(3, _world.Get(new Vector3Int(1, 4, 0)));
            Assert.AreEqual(0, _world.Get(new Vector3Int(1, 5, 0)), "the air stays");
            console.Submit("undo");
            Assert.AreEqual(1, _world.Get(new Vector3Int(1, 4, 0)));
        }

        [Test]
        public void Clone_CopiesOverlappingBoxes(){
            CommandConsole console = NewConsole();
            for (int x = 0; x < 4; x++) _world.Put(new Vector3Int(x, 10, 0), (ushort)(x + 1));
            Assert.IsTrue(console.Submit("clone 0 10 0 3 10 0 1 10 0"), LastLine(console));
            Assert.AreEqual("Cloned 0 10 0 to 3 10 0 to 1 10 0 (4 blocks changed).", LastLine(console));
            CollectionAssert.AreEqual(new ushort[]{ 1, 1, 2, 3, 4 },
                Enumerable.Range(0, 5).Select(x => _world.Get(new Vector3Int(x, 10, 0))).ToArray());
            console.Submit("undo");
            CollectionAssert.AreEqual(new ushort[]{ 1, 2, 3, 4, 0 },
                Enumerable.Range(0, 5).Select(x => _world.Get(new Vector3Int(x, 10, 0))).ToArray());

            Assert.IsFalse(console.Submit("clone 0 10 0 3 10 0 -2 10 0"));
            Assert.AreEqual("The chunk at -2 10 0 is not loaded.", LastLine(console), "the target is checked too");
        }

        [Test]
        public void Fill_Chunk_DigsTheWholeColumnOverSeveralFrames(){
            CommandConsole console = NewConsole(); // the player stands in chunk 0 -1
            Assert.IsTrue(console.Submit("fill chunk std:air"), LastLine(console));
            Assert.AreEqual("Filling 524288 blocks with std:air (chunk 0 -1, 0 0 -32 to 31 511 -1) over the next frames …",
                LastLine(console));
            Assert.IsNotNull(console.RunningEdit);
            Assert.AreEqual(1, _world.Get(new Vector3Int(5, 2, -5)), "not yet");
            Assert.AreEqual(0, _world.WriteCalls, "nothing is read or written in the frame it is entered");

            Assert.Greater(RunEdit(console), 10, "over many frames");
            Assert.AreEqual(0, _world.BulkCalls, "no remeshing write on the way");
            Assert.IsNull(console.RunningEdit);
            Assert.AreEqual("Filled 5120 blocks with std:air (chunk 0 -1, 0 0 -32 to 31 511 -1).", LastLine(console));
            Assert.AreEqual(0, _world.Get(new Vector3Int(5, 2, -5)));
            Assert.AreEqual(0, _world.Get(new Vector3Int(0, 0, -32)), "the lowest corner");
            Assert.AreEqual(0, _world.Get(new Vector3Int(31, 0, -1)), "the other corner");
            Assert.AreEqual(1, _world.Get(new Vector3Int(32, 0, -1)), "the next chunk stays");
            Assert.AreEqual(1, _world.Get(new Vector3Int(31, 0, 0)), "the next chunk stays");
            Assert.AreEqual(0, _world.BulkCalls);
            CollectionAssert.AreEqual(new[]{ (new Vector3Int(0, 0, -32), new Vector3Int(31, 4, -1)) }, _world.Refreshed,
                "one refresh, of the cells that changed");

            Assert.IsTrue(console.Submit("undo"), LastLine(console));
            Assert.AreEqual("Undid fill (5120 blocks; nothing more to undo).", LastLine(console));
            Assert.AreEqual(1, _world.Get(new Vector3Int(5, 2, -5)), "the stone is back");
        }

        [Test]
        public void Fill_ChunkAt_TakesTheChunkOfABlock(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("fill chunk 40 ~ std:sand"), LastLine(console));
            StringAssert.Contains("(chunk 1 -1, 32 0 -32 to 63 511 -1)", LastLine(console));
            RunEdit(console);
            Assert.AreEqual("Filled 524288 blocks with std:Sand (chunk 1 -1, 32 0 -32 to 63 511 -1).", LastLine(console));
            Assert.AreEqual(2, _world.Get(new Vector3Int(63, 511, -32)));
            Assert.AreEqual(0, _world.Get(new Vector3Int(31, 100, -32)), "the chunk west of it stays");

            Assert.IsFalse(console.Submit("fill chunk -40 0 std:air"));
            Assert.AreEqual("The chunk at -64 0 0 is not loaded.", LastLine(console));
            Assert.IsFalse(console.Submit("fill chunk std:air hollow"));
            StringAssert.StartsWith("Too many arguments.", LastLine(console));
            CollectionAssert.Contains(Items(console, "fill chunk "), "std:air", "a voxel or x");
        }

        [Test]
        public void BigEdit_WhileItRuns_OtherEditsWait(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("fill chunk std:air"), LastLine(console));
            Assert.IsFalse(console.Submit("fill 0 10 0 1 10 1 std:sand"));
            Assert.AreEqual("The fill is still running (0 %); wait until it is done.", LastLine(console));
            console.Tick(0);
            Assert.IsFalse(console.Submit("fill 0 10 0 1 10 1 std:sand"));
            Assert.AreEqual("The fill is still running (1 %); wait until it is done.", LastLine(console));
            Assert.IsFalse(console.Submit("undo"));
            Assert.IsFalse(console.Submit("setvoxel 0 20 0 std:stone"));
            Assert.IsTrue(console.Submit("tp 1 70 1"), "other commands run");

            Assert.IsTrue(console.Submit("regen"), LastLine(console));
            Assert.IsNull(console.RunningEdit, "a world built again ends the edit");
            Assert.IsTrue(console.Submit("fill 0 10 0 1 10 1 std:sand"), LastLine(console));
        }

        [Test]
        public void BigEdit_StoppedByARebuild_CanBeUndone([Values("regen", "draw 12")] string rebuild){
            CommandConsole console = NewConsole();
            console.Submit("setvoxel 40 20 0 std:stone");
            console.Submit("fill chunk std:air");
            Assert.IsTrue(console.Submit(rebuild), LastLine(console));
            Assert.AreEqual("The fill was stopped at 0 %; it had changed nothing yet.", Output(console)[0]);
            Assert.AreEqual(1, console.Undo.Count);

            console.Submit("draw 8; fill chunk std:air");
            console.Tick(0);
            int taken = Stone();
            Assert.Greater(taken, 0);
            Assert.Less(taken, 5120, "half written");
            Assert.IsTrue(console.Submit(rebuild), LastLine(console));
            Assert.AreEqual("The fill was stopped at 1 %; undo takes back what it changed.", Output(console)[0]);
            Assert.AreEqual(2, console.Undo.Count);
            Assert.IsTrue(console.Submit("undo"), LastLine(console));
            Assert.AreEqual($"Undid fill ({taken} blocks; 1 more).", LastLine(console));
            Assert.AreEqual(0, Stone());

            // Blocks of the chunk's stone that are gone
            int Stone(){
                int gone = 0;
                for (int x = 0; x < 32; x++)
                for (int y = 0; y < 5; y++)
                for (int z = -32; z < 0; z++)
                    if (_world.Get(new Vector3Int(x, y, z)) != 1) gone++;
                return gone;
            }
        }

        [Test]
        public void BigUndo_StoppedByARebuild_GoesOnWithTheNext([Values(0, 1)] int ticks){
            CommandConsole console = NewConsole();
            console.Submit("fill 0 0 0 63 9 63 std:sand");
            RunEdit(console);
            console.Submit("undo");
            for (int i = 0; i < ticks; i++) console.Tick(0);
            Assert.IsNotNull(console.RunningEdit);
            Assert.IsTrue(console.Submit("regen"), LastLine(console));
            Assert.AreEqual("The undo was stopped at 0 %; undo again takes back the rest.", Output(console)[0]);
            Assert.AreEqual(1, console.Undo.Count);
            console.Submit("undo");
            RunEdit(console);
            StringAssert.EndsWith("; nothing more to undo).", LastLine(console));
            for (int x = 0; x < 64; x++)
            for (int y = 0; y < 10; y++)
            for (int z = 0; z < 64; z++)
                if (_world.Get(new Vector3Int(x, y, z)) != (y < 5 ? 1 : 0)) Assert.Fail($"{x} {y} {z} was not taken back");
        }

        [Test]
        public void Replace_BigBox_RunsOverSeveralFrames_UndoPutsItBack(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("replace 0 0 0 63 9 63 std:stone std:grass"), LastLine(console));
            Assert.AreEqual("Replacing std:Stone with std:Grass in 40960 blocks (0 0 0 to 63 9 63) over the next frames …",
                LastLine(console));
            Assert.Greater(RunEdit(console), 1);
            Assert.AreEqual("Replaced 20480 blocks of std:Stone with std:Grass (0 0 0 to 63 9 63).", LastLine(console));
            Assert.AreEqual(3, _world.Get(new Vector3Int(63, 4, 63)));
            Assert.AreEqual(0, _world.Get(new Vector3Int(63, 5, 63)), "the air stays");

            Assert.IsTrue(console.Submit("undo"), LastLine(console));
            Assert.AreEqual("Undid replace (20480 blocks; nothing more to undo).", LastLine(console));
            Assert.AreEqual(1, _world.Get(new Vector3Int(63, 4, 63)));
        }

        [Test]
        public void Undo_BigStep_RunsOverSeveralFrames_SaysWhatWasNotLoaded(){
            CommandConsole console = NewConsole();
            console.Submit("fill 0 0 0 63 9 63 std:sand");
            RunEdit(console);
            Assert.AreEqual("Filled 40960 blocks with std:Sand (0 0 0 to 63 9 63).", LastLine(console));
            _world.LoadedFromX = 32; // the chunks west of x 32 are unloaded since
            Assert.IsTrue(console.Submit("undo"), LastLine(console));
            StringAssert.StartsWith("Undoing fill (40960 blocks) over the next frames", LastLine(console));
            RunEdit(console);
            Assert.AreEqual("Undid fill (20480 blocks). Not loaded: 20480 blocks; undo again near them takes them back.", LastLine(console));
            Assert.AreEqual(1, _world.Get(new Vector3Int(40, 2, 0)), "stone again");
            Assert.AreEqual(0, _world.Get(new Vector3Int(40, 7, 0)), "air again");
            Assert.AreEqual(2, _world.Get(new Vector3Int(10, 7, 0)), "the unloaded part keeps the sand");
            Assert.AreEqual(1, console.Undo.Count, "and stays the newest step");
        }

        [Test]
        public void Undo_FarAway_LeavesTheStep_AndTakesItBackNearby([Values("fill 0 0 0 63 9 63", "fill 0 0 0 3 9 3")] string fill){
            CommandConsole console = NewConsole();
            console.Submit("setvoxel 0 20 0 std:stone");
            console.Submit(fill + " std:sand");
            RunEdit(console);
            _world.LoadedFromX = 320;
            for (int i = 0; i < 2; i++){
                console.Submit("undo");
                RunEdit(console);
                StringAssert.StartsWith("Undid fill (0 blocks). Not loaded: ", LastLine(console));
                Assert.AreEqual(2, console.Undo.Count);
            }

            _world.LoadedFromX = 0;
            console.Submit("undo");
            RunEdit(console);
            StringAssert.EndsWith(" blocks; 1 more).", LastLine(console));
            for (int x = 0; x < 64; x++)
            for (int y = 0; y < 10; y++)
            for (int z = 0; z < 64; z++)
                if (_world.Get(new Vector3Int(x, y, z)) != (y < 5 ? 1 : 0)) Assert.Fail($"{x} {y} {z} was not taken back");
            console.Submit("undo");
            Assert.AreEqual(0, _world.Get(new Vector3Int(0, 20, 0)), "the step before it");
        }

        [Test]
        public void Undo_AChunkThatLoadsOnTheWay_KeepsTheOrderOfItsCells(){
            CommandConsole console = NewConsole();
            Vector3Int twice = new(0, 10, 0); // written by the fill, then by the plants after it: it held stone first
            List<VoxelRun> before = new(){ new VoxelRun(twice, 1, 1) };
            for (int i = 0; i < 100; i++) before.Add(new VoxelRun(new Vector3Int(32 + i % 32, 50, i / 32), 400, 0));
            before.Add(new VoxelRun(twice, 1, 2));
            console.Undo.Record("fill", before);
            _world.LoadedFromX = 32;
            console.Submit("undo");
            console.Tick(0);
            _world.LoadedFromX = 0;
            RunEdit(console);
            Assert.AreEqual(0, _world.Get(twice), "left for the next undo as a whole");
            Assert.AreEqual(1, console.Undo.Count);
            console.Submit("undo");
            Assert.AreEqual(1, _world.Get(twice));
        }

        [Test]
        public void Undo_KeepsAtMostMaxRuns(){
            VoxelUndo undo = new();
            undo.Record("a", new VoxelRun[VoxelUndo.MaxRuns / 2]);
            undo.Record("b", new VoxelRun[VoxelUndo.MaxRuns / 2]);
            Assert.AreEqual(2, undo.Count);
            undo.Record("c", new VoxelRun[1]);
            Assert.AreEqual(2, undo.Count, "the oldest step is dropped");
            Assert.IsTrue(undo.TryTake(out string label, out _));
            Assert.AreEqual("c", label);
            Assert.IsTrue(undo.TryTake(out label, out _));
            Assert.AreEqual("b", label);
        }

        [Test]
        public void Undo_TakesSetVoxelBack_KeepsTheNewestSteps(){
            CommandConsole console = NewConsole();
            console.Submit("setvoxel 0 20 0 std:stone");
            Assert.IsTrue(console.Submit("undo"), LastLine(console));
            Assert.AreEqual("Undid setvoxel (1 block; nothing more to undo).", LastLine(console));
            Assert.AreEqual(0, _world.Get(new Vector3Int(0, 20, 0)));

            for (int i = 0; i < VoxelUndo.MaxSteps + 4; i++) console.Submit($"setvoxel {i} 20 0 std:stone");
            Assert.AreEqual(VoxelUndo.MaxSteps, console.Undo.Count);
            console.Submit("undo");
            Assert.AreEqual($"Undid setvoxel (1 block; {VoxelUndo.MaxSteps - 1} more).", LastLine(console));
        }

        [Test]
        public void SetVoxel_TheVoxelThatIsThere_IsNoFailure(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("setvoxel 0 2 0 std:stone; tp 1 70 1"), LastLine(console));
            Assert.AreEqual(new Vector3(1.5f, 70f, 1.5f), _player.Position, "the chain goes on");
            Assert.Contains("std:Stone is already at 0 2 0.", console.Lines.Select(l => l.Text).ToArray());
            Assert.AreEqual(0, console.Undo.Count, "nothing to undo");
        }

        [Test]
        public void Undo_CountsCellsAlreadyAsBefore(){
            CommandConsole console = NewConsole();
            console.Submit("fill 0 10 0 1 10 1 std:sand");
            _world.Put(new Vector3Int(0, 10, 0), 0); // mined by hand since
            Assert.IsTrue(console.Submit("undo"), LastLine(console));
            Assert.AreEqual("Undid fill (3 blocks; 1 already as before; nothing more to undo).", LastLine(console));

            console.Submit("setvoxel 5 20 0 std:stone");
            _world.Put(new Vector3Int(5, 20, 0), 0);
            Assert.IsTrue(console.Submit("undo"), LastLine(console));
            Assert.AreEqual("Undid setvoxel (0 blocks; 1 already as before; nothing more to undo).", LastLine(console));
        }

        [Test]
        public void Undo_SaysWhatWasNotLoaded(){
            CommandConsole console = NewConsole();
            console.Submit("fill 31 0 0 32 1 1 std:sand");
            _world.LoadedFromX = 32;
            Assert.IsTrue(console.Submit("undo"), LastLine(console));
            Assert.AreEqual("Undid fill (4 blocks). Not loaded: 4 blocks; undo again near them takes them back.", LastLine(console));
        }

        // ── locate with a count ──────────────────────────────────────────────

        [Test]
        public void Locate_Count_ListsPlacesNearestFirst(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("locate desert 3"), LastLine(console));
            CollectionAssert.AreEqual(new[]{
                "3 Desert places, nearest first:",
                "1. 310 71 -4 (300 blocks away)",
                "2. 610 71 -4 (600 blocks away)",
                "3. 910 71 -4 (900 blocks away)"
            }, Output(console));
            Assert.IsTrue(console.Submit("locate Desert 1"), LastLine(console));
            Assert.AreEqual("Desert at 310 71 -4 (300 blocks away).", LastLine(console));
            Assert.IsFalse(console.Submit("locate Desert 11"));
            Assert.AreEqual("<count> must be 1 to 10, not 11.", LastLine(console));
            Assert.IsFalse(console.Submit("locate peak 2"));
            Assert.AreEqual("No peak within 20000 blocks.", LastLine(console));
        }

        // ── regen, draw ──────────────────────────────────────────────────────

        [Test]
        public void Regen_RebuildsKeepsUndoAndHoldsThePlayer(){
            CommandConsole console = NewConsole();
            console.Submit("setvoxel 0 20 0 std:stone");
            _player.Teleports = 0;
            Assert.IsTrue(console.Submit("regen"), LastLine(console));
            Assert.AreEqual("Building the world again from the generator.", LastLine(console));
            Assert.AreEqual(1, _world.Regenerated);
            Assert.AreEqual(1, console.Undo.Count, "the edits stay, so undo still works on them");
            Assert.AreEqual(1, _player.Teleports, "a teleport on the spot holds a walking player");
            Assert.AreEqual(Start, _player.Position);

            console.World = new BareWorld();
            Assert.IsFalse(console.Submit("regen"));
            Assert.AreEqual("This world cannot be built again.", LastLine(console));
        }

        [Test]
        public void Draw_ShowsAndSetsTheDistance(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("draw"), LastLine(console));
            Assert.AreEqual("Draw distance 8 chunks (2 to 32).", LastLine(console));
            console.Submit("setvoxel 0 20 0 std:stone");
            Assert.IsTrue(console.Submit("draw 12"), LastLine(console));
            Assert.AreEqual("Draw distance 12 chunks.", LastLine(console));
            Assert.AreEqual(12, _world.DrawDistance);
            Assert.AreEqual(1, console.Undo.Count);
            Assert.IsTrue(console.Submit("draw 12"), LastLine(console));
            Assert.AreEqual("Draw distance is 12 chunks already.", LastLine(console));
            Assert.IsFalse(console.Submit("draw 40"));
            Assert.AreEqual("<chunks> must be 1 to 32, not 40.", LastLine(console));
            Assert.IsFalse(console.Submit("draw 1"));
            Assert.AreEqual("<chunks> must be 2 to 32, not 1.", LastLine(console));
            Assert.IsFalse(console.Submit("draw 2.5"));
            Assert.AreEqual("<chunks> must be a whole number, not '2.5'.", LastLine(console));

            _world.LargestDrawDistance = 16;
            console.Submit("setvoxel 1 20 0 std:stone");
            Assert.IsFalse(console.Submit("draw 17"));
            Assert.AreEqual("The graphics card cannot hold draw distance 17.", LastLine(console));
            Assert.AreEqual(12, _world.DrawDistance);
            Assert.AreEqual(2, console.Undo.Count);

            _world.RebuildFails = true;
            Assert.IsFalse(console.Submit("draw 10"));
            Assert.AreEqual("Draw distance 10 did not work. It is 12 again.", LastLine(console));
            Assert.AreEqual(2, console.Undo.Count, "the world was built again, with its edits");
            console.ForgetEdits();
            Assert.AreEqual(0, console.Undo.Count);

            console.World = new BareWorld();
            Assert.IsFalse(console.Submit("draw"));
            Assert.AreEqual("This world has no draw distance.", LastLine(console));
        }

        // ── time ─────────────────────────────────────────────────────────────

        [Test]
        public void Time_ShowsSetsFreezesAndRuns(){
            CommandConsole console = NewConsole();
            Assert.IsFalse(console.Submit("time"));
            Assert.AreEqual("There is no day-night clock.", LastLine(console));

            FakeClock clock = new(){ TimeOfDay = 6f };
            console.SetService<ICommandClock>(clock);
            Assert.IsTrue(console.Submit("time"), LastLine(console));
            Assert.AreEqual("Time 6:00 (running).", LastLine(console));
            Assert.IsTrue(console.Submit("time 12"), LastLine(console));
            Assert.AreEqual(12f, clock.TimeOfDay);
            Assert.AreEqual("Time set to 12:00.", LastLine(console));
            Assert.IsTrue(console.Submit("time 6:30"), LastLine(console));
            Assert.AreEqual(6.5f, clock.TimeOfDay);
            Assert.IsTrue(console.Submit("time Freeze"), LastLine(console));
            Assert.IsTrue(clock.Frozen);
            Assert.AreEqual("Time frozen at 6:30.", LastLine(console));
            Assert.IsTrue(console.Submit("time 18.25"), LastLine(console));
            Assert.AreEqual("Time set to 18:15 (frozen).", LastLine(console));
            Assert.IsTrue(console.Submit("time run"), LastLine(console));
            Assert.IsFalse(clock.Frozen);
            Assert.AreEqual("Time runs from 18:15.", LastLine(console));

            Assert.IsTrue(console.Submit("time 24"), LastLine(console));
            Assert.AreEqual("Time set to 0:00.", LastLine(console));
            Assert.IsTrue(console.Submit("time 0:05"), LastLine(console));
            Assert.AreEqual("Time set to 0:05.", LastLine(console));
            foreach (string bad in new[]{ "25", "-1", "6:7", "6:5", "6:60", "24:30", "24.5", "abc", "NaN" }){
                Assert.IsFalse(console.Submit($"time {bad}"), bad);
                Assert.AreEqual($"The time must be an hour from 0 to 24 (e.g. 12 or 6:30), freeze or run, not '{bad}'.",
                    LastLine(console));
            }

            CollectionAssert.AreEqual(new[]{ "freeze" }, Items(console, "time f"));
            console.SetService<ICommandClock>(null);
            Assert.IsFalse(console.Submit("time"), "the service is gone");
        }

        // ── mode, speed ──────────────────────────────────────────────────────

        [Test]
        public void Mode_ShowsAndSwitches(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("mode"), LastLine(console));
            Assert.AreEqual("Mode walk.", LastLine(console));
            Assert.IsTrue(console.Submit("mode FLY"), LastLine(console));
            Assert.AreEqual("fly", _player.Mode);
            Assert.AreEqual("Mode fly.", LastLine(console));
            Assert.IsFalse(console.Submit("mode swim"));
            Assert.AreEqual("<mode> must be one of walk, fly, spectator, not 'swim'.", LastLine(console));
            CollectionAssert.AreEqual(new[]{ "spectator" }, Items(console, "mode s"));
            _player.Held = true;
            Assert.IsFalse(console.Submit("mode walk"));
            Assert.AreEqual("Could not switch to walk.", LastLine(console));

            console.Player = new PlainPlayer();
            Assert.IsFalse(console.Submit("mode"));
            Assert.AreEqual("There is no player to move.", LastLine(console));
            Assert.IsFalse(console.Submit("mode fly"));
            Assert.AreEqual("<mode> is not available now.", LastLine(console));
        }

        [Test]
        public void Speed_SetsAndResets(){
            CommandConsole console = NewConsole();
            Assert.IsTrue(console.Submit("speed 40"), LastLine(console));
            Assert.AreEqual(40f, _player.FlySpeed);
            Assert.AreEqual(40f, _player.SpectatorSpeed);
            Assert.AreEqual("Fly and spectator speed 40 blocks/s.", LastLine(console));
            Assert.IsTrue(console.Submit("speed 12.5"), LastLine(console));
            Assert.AreEqual(12.5f, _player.FlySpeed);
            Assert.IsTrue(console.Submit("speed"), LastLine(console));
            Assert.AreEqual("Speed reset: fly 10, spectator 20 blocks/s.", LastLine(console));
            Assert.IsFalse(console.Submit("speed 0"));
            Assert.AreEqual("<blocks> must be 1 to 500, not 0.", LastLine(console));
            Assert.IsFalse(console.Submit("speed fast"));
            Assert.AreEqual("<blocks> must be a number, not 'fast'.", LastLine(console));
        }

        // ── give ─────────────────────────────────────────────────────────────

        [Test]
        public void Give_PutsTheVoxelIntoTheHotbar(){
            CommandConsole console = NewConsole();
            Assert.IsFalse(console.Submit("give std:stone"));
            Assert.AreEqual("There is no inventory.", LastLine(console));

            FakeInventory inventory = new();
            console.SetService<ICommandInventory>(inventory);
            Assert.IsTrue(console.Submit("give std:stone"), LastLine(console));
            Assert.AreEqual((ushort)1, inventory.Given);
            Assert.AreEqual("std:Stone in hotbar slot 3.", LastLine(console));
            Assert.IsFalse(console.Submit("give std:air"));
            Assert.AreEqual("Air cannot go into the hotbar.", LastLine(console));
            Assert.IsFalse(console.Submit("give stone"));
            StringAssert.StartsWith("Unknown voxel 'stone'.", LastLine(console));
        }

        // ── Fakes ────────────────────────────────────────────────────────────

        /// <summary>
        ///     A world loaded from <see cref="LoadedFromX" /> on, stone below y 5 and air above unless put; Desert every
        ///     300 blocks east of the asking place, no peak; seed 42, a Plains column, draw distance 8 (2 to 32).
        /// </summary>
        private sealed class FakeWorld : ICommandWorld, ICommandLocator, ICommandWorldInfo, ICommandWorldControl{
            private readonly Dictionary<Vector3Int, ushort> _cells = new();
            public int BulkCalls, WriteCalls, Regenerated;

            /// <summary>The boxes <see cref="RefreshVoxels" /> was given.</summary>
            public readonly List<(Vector3Int min, Vector3Int max)> Refreshed = new();
            public int LoadedFromX;
            public VoxelNameIndex Voxels{ get; } = new(ConsoleMoreCommandsTests.Voxels);
            public int Height => VoxelConstants.ChunkHeight;

            public bool IsLoaded(Vector3Int position){
                return position.x >= LoadedFromX;
            }

            /// <summary>False when not loaded or when the cell holds the voxel already, as in the engine.</summary>
            public bool SetVoxel(ushort id, Vector3Int position){
                if (!IsLoaded(position) || Get(position) == id) return false;
                _cells[position] = id;
                return true;
            }

            public bool TryGetVoxel(Vector3Int position, out ushort id){
                id = 0;
                if (!IsLoaded(position) || position.y < 0 || position.y >= Height) return false;
                id = Get(position);
                return true;
            }

            public int SetVoxels(IReadOnlyList<VoxelWrite> writes){
                BulkCalls++;
                return Write(writes);
            }

            public bool ReadColumn(Vector3Int bottom, int height, List<VoxelRun> into){
                return VoxelRuns.ReadCells(this, bottom, height, into);
            }

            public int WriteColumns(IReadOnlyList<VoxelRun> runs, List<VoxelRun> changed, out int missed){
                WriteCalls++;
                return VoxelRuns.WriteCells(this, runs, changed, out missed, (cell, id) => _cells[cell] = id);
            }

            public void RefreshVoxels(Vector3Int min, Vector3Int max){
                Refreshed.Add((min, max));
            }

            private int Write(IReadOnlyList<VoxelWrite> writes){
                int set = 0;
                foreach (VoxelWrite write in writes)
                    if (SetVoxel(write.Id, write.Position))
                        set++;
                return set;
            }

            public ushort Get(Vector3Int position){
                return _cells.TryGetValue(position, out ushort id) ? id : position.y < 5 ? (ushort)1 : (ushort)0;
            }

            public void Put(Vector3Int position, ushort id){
                _cells[position] = id;
            }

            // locate

            public IReadOnlyList<string> LocateTargets{ get; } = new[]{ "Desert", "peak" };

            public bool Locate(string target, Vector3 from, out Vector3Int position, out string error){
                List<Vector3Int> places = new();
                bool found = Locate(target, from, 1, places, out error);
                position = found ? places[0] : default;
                return found;
            }

            public bool Locate(string target, Vector3 from, int count, List<Vector3Int> into, out string error){
                if (target != "Desert"){
                    error = $"No {target} within 20000 blocks.";
                    return false;
                }

                for (int i = 1; i <= count; i++)
                    into.Add(new Vector3Int(Mathf.RoundToInt(from.x) + 300 * i, 71, Mathf.RoundToInt(from.z)));
                error = null;
                return true;
            }

            // info

            public int Seed{ get; set; } = 42;

            public bool TryGetColumn(int x, int z, out CommandColumnInfo info){
                info = new CommandColumnInfo{
                    Biome = "Plains", Top = 70, Province = "craton", Climate = new[]{ 0.1f, -0.25f, 0.5f, 0f, 1f }
                };
                return true;
            }

            // control

            public int DrawDistance{ get; private set; } = 8;
            public int MinDrawDistance => 2;
            public int MaxDrawDistance => 32;

            public int LargestDrawDistance{ get; set; } = 32;

            public bool CanDrawAt(int chunks){
                return chunks <= LargestDrawDistance;
            }

            public bool RebuildFails{ get; set; }

            public bool SetDrawDistance(int chunks){
                if (RebuildFails) return false;
                DrawDistance = chunks;
                return true;
            }

            public bool Regenerate(){
                Regenerated++;
                return true;
            }
        }

        /// <summary>A command whose parameter throws, when parsing and when completing.</summary>
        private sealed class BrokenCommand : ConsoleCommand{
            public BrokenCommand() : base("broken", "Throws.", null, new BrokenParameter()){ }

            public override CommandResult Execute(CommandContext context, CommandArguments arguments){
                return CommandResult.Ok("ran");
            }
        }

        private sealed class BrokenParameter : CommandParameter{
            public BrokenParameter() : base("thing"){ }

            public override bool TryParse(string word, CommandContext context, out object value, out string error){
                throw new InvalidOperationException("broken parameter");
            }

            public override void Suggest(string prefix, CommandContext context, List<string> into){
                throw new InvalidOperationException("broken parameter");
            }
        }

        /// <summary>A world with voxels only: no locate, info or control.</summary>
        private sealed class BareWorld : ICommandWorld{
            public VoxelNameIndex Voxels{ get; } = new(ConsoleMoreCommandsTests.Voxels);
            public int Height => VoxelConstants.ChunkHeight;

            public bool IsLoaded(Vector3Int position){
                return true;
            }

            public bool SetVoxel(ushort id, Vector3Int position){
                return true;
            }

            public bool TryGetVoxel(Vector3Int position, out ushort id){
                id = 0;
                return true;
            }

            public int SetVoxels(IReadOnlyList<VoxelWrite> writes){
                return writes.Count;
            }

            public bool ReadColumn(Vector3Int bottom, int height, List<VoxelRun> into){
                return VoxelRuns.ReadCells(this, bottom, height, into);
            }

            public int WriteColumns(IReadOnlyList<VoxelRun> runs, List<VoxelRun> changed, out int missed){
                missed = 0;
                int count = 0;
                foreach (VoxelRun run in runs) count += run.Height;
                return count;
            }

            public void RefreshVoxels(Vector3Int min, Vector3Int max){ }
        }

        /// <summary>A player that walks, flies (10 blocks/s) and spectates (20); a held player cannot switch.</summary>
        private sealed class FakeMover : ICommandPlayer, ICommandMovement{
            public bool Held;
            public int Teleports;
            public Vector3 Position{ get; set; }

            public void Teleport(Vector3 feet){
                Teleports++;
                Position = feet;
            }

            public IReadOnlyList<string> Modes{ get; } = new[]{ "walk", "fly", "spectator" };
            public string Mode{ get; private set; } = "walk";

            public bool TrySetMode(string mode){
                if (Held) return false;
                Mode = mode;
                return true;
            }

            public float FlySpeed{ get; private set; } = 10f;
            public float SpectatorSpeed{ get; private set; } = 20f;

            public void SetSpeed(float blocksPerSecond){
                FlySpeed = SpectatorSpeed = blocksPerSecond;
            }

            public void ResetSpeed(){
                FlySpeed = 10f;
                SpectatorSpeed = 20f;
            }
        }

        private sealed class PlainPlayer : ICommandPlayer{
            public Vector3 Position => Start;

            public void Teleport(Vector3 feet){ }
        }

        private sealed class FakeClock : ICommandClock{
            public float TimeOfDay{ get; set; }
            public bool Frozen{ get; set; }
        }

        /// <summary>Gives into slot 3; air is refused.</summary>
        private sealed class FakeInventory : ICommandInventory{
            public ushort? Given;

            public int Give(ushort id, out string error){
                if (id == 0){
                    error = "Air cannot go into the hotbar.";
                    return -1;
                }

                Given = id;
                error = null;
                return 3;
            }
        }

        private sealed class FakeStorage : ICommandStorage{
            public readonly Dictionary<string, string> Values = new();

            public string Load(string key){
                return Values.TryGetValue(key, out string value) ? value : null;
            }

            public void Save(string key, string value){
                Values[key] = value;
            }
        }
    }
}
