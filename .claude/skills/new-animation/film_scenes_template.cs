// Records frames of a movement in the running game, off the screen (skills new-animation and new-particles). Throwaway:
//   1. Copy it to Assets/Engine/Tests/PlayMode/FilmScenes.cs in your worktree. Never commit it, there or its .meta.
//   2. Edit Scenes, Stage and Variants.
//   3. With an Editor slot and no Editor open on the worktree:
//        FILM_OUT="<notes folder>/run1" FILM_ONLY="" python Docs/Tools/quiet_unity.py --minutes 25 -runTests \
//          -testPlatform PlayMode -testFilter "Engine.Tests.PlayMode.FilmScenes" \
//          -testResults "$(pwd -W)/Logs/film.xml" -logFile "$(pwd -W)/Logs/film.log"
//      FILM_ONLY names the scenes to take, with commas between them; empty takes all.
//   4. film.py beside this file makes films, strips and sheets out of the folders. Delete the copy.
// The frames lie in <FILM_OUT>/<scene>/<variant>/f000.jpg. run.txt says how long each scene took to load, and whether it was
// built at all: "idle False" means the pictures show a world with holes.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Scripts.Commands;
using Engine.Scripts.Render;
using Engine.Scripts.Shots;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace Engine.Tests.PlayMode{
    public class FilmScenes{
        private const int Width = 1280, Height = 720, FramesPerSecond = 15;

        private sealed class Scene{
            public string Name;
            public float3 Eye;
            public float Yaw, Pitch; // yaw 0 looks to +z, 90 to +x; a positive pitch looks down
            public int Seconds = 10;
            public float Hour = 11f; // the time of day, standing still
            public float3 Move; // blocks per second the eye goes, for a walk through the scene
            public float Turn; // degrees per second the view turns: does anything turn along?
            public bool Built; // Stage() builds it; Eye then counts from StageAt
        }

        // A bare place high enough to stand clear of the ground, in one chunk column that loads fast
        private static readonly int3 StageAt = new(303, 170, 1700);

        private static readonly Scene[] Scenes ={
            new(){ Name = "bed", Built = true, Eye = new(.5f, 3.5f, -6f), Pitch = 15 },
            new(){ Name = "meadow", Eye = new(303.5f, 131.6f, 1690.5f), Yaw = 60, Pitch = 18 }
        };

        // What is compared: the same scene, once per variant. The clock runs on between them, so they do not show the same gust.
        private static readonly (string name, Action set)[] Variants ={
            ("off", () => VoxelWind.On = false),
            ("on", () => VoxelWind.On = true)
        };

        // The voxels of a built scene, relative to StageAt; null is air.
        private static void Stage(Scene scene, Action<int3, string> set){
            for (int x = -8; x <= 8; x++)
            for (int z = -8; z <= 8; z++)
            for (int y = -2; y <= 10; y++) set(new int3(x, y, z), y < 0 ? "Dirt" : y == 0 ? "Grass" : null);
            string[] row ={ "GrassF", "Flowers", "Fern", "GrassFTall" };
            for (int x = -6; x <= 6; x++) set(new int3(x, 1, 3 + (x & 1)), row[(x + 8) % row.Length]);
        }

        // Runs in every frame before the picture, for what the scene itself has to do (break a block, open a menu).
        private static void Step(Scene scene, int frame){ }

        // ── From here on nothing to edit ─────────────────────────────────────

        private static readonly StringBuilder Log = new();
        private static string _out;

        private static void Say(string line){
            Log.AppendLine(line);
            File.WriteAllText(Path.Combine(_out, "run.txt"), Log.ToString());
        }

        private static IEnumerator Settle(ICommandView view, float3 eye, Scene scene){
            view.SetView(eye, scene.Yaw, scene.Pitch);
            float start = Time.realtimeSinceStartup;
            for (int quiet = 0; quiet < 12 && Time.realtimeSinceStartup - start < 120f;){
                quiet = view.Released && VoxelWorld.Instance.PipelineIdle ? quiet + 1 : 0;
                yield return null;
            }

            Say($"  loaded in {Time.realtimeSinceStartup - start:F1} s, idle {VoxelWorld.Instance.PipelineIdle}");
        }

        [UnityTest, Timeout(1800000)]
        public IEnumerator Film(){
            LogAssert.ignoreFailingMessages = true;
            _out = Environment.GetEnvironmentVariable("FILM_OUT");
            string only = Environment.GetEnvironmentVariable("FILM_ONLY");
            Assert.IsNotEmpty(_out, "FILM_OUT names the folder of the frames");
            Directory.CreateDirectory(_out);
            yield return PlayModeFixtures.LoadGameScene(120f, 6);
            float deadline = Time.realtimeSinceStartup + 180f;
            while (CommandConsole.Active == null || CommandConsole.Active.Context.Get<ICommandView>() is not { Released: true }){
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the player was not released");
                yield return null;
            }

            CommandContext context = CommandConsole.Active.Context;
            ICommandView view = context.Get<ICommandView>();
            context.Get<ICommandMovement>().TrySetMode("spectator");
            ICommandClock clock = context.Get<ICommandClock>();
            clock.Frozen = true; // the time of day; the movement runs on Time.time
            context.Get<ICommandHud>().Visible = false;

            RenderTexture target = new(Width, Height, 24);
            Texture2D picture = new(Width, Height, TextureFormat.RGB24, false);
            try{
                foreach (Scene scene in Scenes){
                    if (!string.IsNullOrEmpty(only) && !only.Split(',').Contains(scene.Name)) continue;
                    Say(scene.Name);
                    clock.TimeOfDay = scene.Hour;
                    float3 eye = scene.Built ? StageAt + scene.Eye : scene.Eye;
                    yield return Settle(view, eye, scene);
                    if (scene.Built){
                        Dictionary<int3, ushort> cells = new();
                        Stage(scene, (at, name) => cells[StageAt + at] = name == null ? (ushort)0 : DataImporter.Instance.VoxelRegistry.GetIdOrThrow("std:" + name));
                        VoxelWorld.Instance.SetVoxels(cells.Select(c => (c.Key, c.Value)).ToList());
                        for (int i = 0; i < 30; i++) yield return null;
                        yield return Settle(view, eye, scene);
                    }

                    foreach ((string name, Action set) in Variants){
                        set();
                        string folder = Path.Combine(_out, scene.Name, name);
                        Directory.CreateDirectory(folder);
                        // Every frame of the game is one of the film, however long the picture takes to write
                        Time.captureDeltaTime = 1f / FramesPerSecond;
                        yield return null;
                        for (int f = 0; f < scene.Seconds * FramesPerSecond; f++){
                            float seconds = f / (float)FramesPerSecond;
                            view.SetView(eye + scene.Move * seconds, scene.Yaw + scene.Turn * seconds, scene.Pitch);
                            Step(scene, f);
                            yield return null;
                            // Without a window no camera draws on its own
                            ShotRunner.Render(view.Camera, target, picture, view.Camera.fieldOfView);
                            File.WriteAllBytes(Path.Combine(folder, $"f{f:000}.jpg"), picture.EncodeToJPG(94));
                        }

                        Time.captureDeltaTime = 0f;
                    }

                    Say($"  filmed, {Time.realtimeSinceStartup:F0} s since the start");
                }
            }
            finally{
                Time.captureDeltaTime = 0f;
                Variants[^1].set();
                UnityEngine.Object.Destroy(target);
                UnityEngine.Object.Destroy(picture);
            }
        }
    }
}
