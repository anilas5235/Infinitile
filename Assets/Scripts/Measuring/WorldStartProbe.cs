using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Utils.Extensions;
using Engine.Scripts.World;
using Player;
using UnityEngine;

namespace Measuring{
    /// <summary>
    ///     How long the start of a world takes, in its parts. A player started with <c>-startprobe &lt;file&gt;</c> times the
    ///     world it starts with and then a few more (<c>-startprobe-starts &lt;n&gt;</c>, default 5), each a fresh load of the
    ///     game scene at the shipped draw distance, writes a Markdown table and quits. The first one is slower: nothing is
    ///     in memory yet, and Unity reads its scene before any code can look at the clock. It also times how long the look at one column of the noise graph takes, which the search of a place to
    ///     start at does many times.
    /// </summary>
    public sealed class WorldStartProbe : MonoBehaviour{
        private const string Flag = "-startprobe", StartsFlag = "-startprobe-starts";
        private const float LongestStart = 180f; // seconds
        private const int SearchSteps = 200, SearchStride = 512;

        private readonly List<Row> _rows = new();
        private double _searchStep = -1d;

        /// <summary>One start of a world; all times in seconds since the scene was asked for.</summary>
        public sealed class Row{
            /// <summary>The scene is read, and the old one gone; no number for the first scene of the program, which Unity asks for unseen.</summary>
            public double Scene;

            public double Voxels, Textures, World;

            /// <summary>The first frame of the world is over: until here the picture stands still.</summary>
            public double FirstFrame;

            /// <summary>The chunk under the player is generated.</summary>
            public double Ground;

            /// <summary>The player can move.</summary>
            public double Free;

            /// <summary>Everything within the draw distance is built.</summary>
            public double Built;

            /// <summary>The longest frame after the first one until the player can move, in seconds.</summary>
            public double LongestFrame;

            /// <summary>What went wrong; null for a good start.</summary>
            public string Problem;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void MarkAutomatedIfRequested(){
            if (Value(Flag) != null) AutomatedRun.Active = true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void StartIfRequested(){
            if (Value(Flag) == null) return;
            GameObject host = new("WorldStartProbe");
            DontDestroyOnLoad(host);
            host.AddComponent<WorldStartProbe>();
        }

        private static string Value(string flag){
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, flag);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        private void Awake(){
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            Application.runInBackground = true;
        }

        private IEnumerator Start(){
            return AutomatedRun.Guarded(Measure(), e => Finish("stopped by an exception: " + e.Message));
        }

        private IEnumerator Measure(){
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(Value(Flag))) ?? "."); // a bad path shows before the starts, not after
            if (!int.TryParse(Value(StartsFlag), out int starts) || starts < 0) starts = 5;
            Row first = new();
            _rows.Add(first);
            if (VoxelWorld.Instance){
                yield return Watch(first, WorldStartTimes.Begun);
                first.Scene = double.NaN;
            }
            else{ // the game started in a menu
                double asked = Time.realtimeSinceStartupAsDouble;
                yield return GameScene.EnsureLoaded();
                yield return Watch(first, asked);
            }

            for (int i = 0; i < starts && _rows[^1].Problem == null; i++){
                _rows.Add(new Row());
                yield return Restart(_rows[^1]);
            }

            if (_rows[^1].Problem == null) _searchStep = SearchStep();
            Finish(_rows[^1].Problem);
        }

        /// <summary>Writes what there is and ends the player in every case.</summary>
        private void Finish(string problem){
            try{
                File.WriteAllText(Value(Flag), Table(_rows, _searchStep) + (problem == null ? "" : $"\nPROBLEM: {problem}\n"));
            }
            catch (Exception e){
                Debug.LogException(e);
                problem ??= "the result was not written";
            }

            Application.Quit(problem == null ? 0 : 1);
        }

        /// <summary>Loads the game scene again and times the start. The world that runs has to be at rest.</summary>
        internal static IEnumerator Restart(Row row){
            double asked = Time.realtimeSinceStartupAsDouble;
            AsyncOperation load = GameScene.Load();
            while (!load.isDone) yield return null;
            yield return Watch(row, asked);
        }

        /// <summary>Follows a world that has just woken up until all of it is built.</summary>
        private static IEnumerator Watch(Row row, double asked){
            row.Scene = WorldStartTimes.Begun - asked;
            row.Voxels = WorldStartTimes.VoxelsRead - asked;
            row.Textures = WorldStartTimes.TexturesMade - asked;
            row.World = WorldStartTimes.WorldMade - asked;
            yield return null;
            row.FirstFrame = Time.realtimeSinceStartupAsDouble - asked;
            VoxelWorld world = VoxelWorld.Instance;
            PlayerManager player = FindFirstObjectByType<PlayerManager>();
            if (WorldFailure.Happened || !world || !player){
                row.Problem = "no running world with a player";
                yield break;
            }

            double before = row.FirstFrame;
            while (row.Built == 0d){
                double now = Time.realtimeSinceStartupAsDouble - asked;
                if (row.Free == 0d) row.LongestFrame = Math.Max(row.LongestFrame, now - before);
                before = now;
                if (row.Ground == 0d && world.IsChunkLoaded(player.transform.position.Int3())) row.Ground = now;
                if (row.Free == 0d && player.PlayerEnabled) row.Free = now;
                if (row.Free > 0d && world.PipelineIdle) row.Built = now;
                if (now > LongestStart || WorldFailure.Happened){
                    row.Problem = $"the world was not built after {now:0} s";
                    yield break;
                }

                yield return null;
            }
        }

        /// <summary>Seconds one look at a column of the noise graph takes, on the average of many far apart.</summary>
        private static double SearchStep(){
            double start = Time.realtimeSinceStartupAsDouble;
            for (int i = 1; i <= SearchSteps; i++) VoxelWorld.Instance.TrySampleColumn(100_000 + i * SearchStride, 100_000, out ColumnInfo _);
            return (Time.realtimeSinceStartupAsDouble - start) / SearchSteps;
        }

        private static string Table(List<Row> rows, double searchStep){
            CultureInfo inv = CultureInfo.InvariantCulture;
            StringBuilder text = new();
            text.AppendLine(string.Format(inv, "World start, {0}, {1}, {2}, draw distance {3}, {4} x {5}", Application.version, SystemInfo.processorType,
                SystemInfo.graphicsDeviceName, VoxelWorld.Instance ? VoxelWorld.Instance.DrawDistance : 0, Screen.width, Screen.height));
            text.AppendLine();
            text.AppendLine("Seconds since the scene was asked for, in the first row since it woke up; the longest frame in ms, after the first one and until the player can move.");
            text.AppendLine();
            text.AppendLine("| start | scene read | voxels | textures | world stands | first frame over | ground there | player free | all built | longest frame |");
            text.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
            for (int i = 0; i < rows.Count; i++){
                Row r = rows[i];
                text.AppendLine(string.Format(inv, "| {0} | {1} | {2:0.000} | {3:0.000} | {4:0.000} | {5:0.000} | {6:0.000} | {7:0.000} | {8:0.000} | {9:0.0} |{10}",
                    i == 0 ? "with the program" : i.ToString(inv), double.IsNaN(r.Scene) ? "not measured" : r.Scene.ToString("0.000", inv), r.Voxels, r.Textures, r.World, r.FirstFrame, r.Ground, r.Free, r.Built,
                    r.LongestFrame * 1000d, r.Problem == null ? "" : " " + r.Problem));
            }

            if (searchStep < 0d) return text.ToString();
            text.AppendLine();
            text.AppendLine(string.Format(inv, "One look at a column of the noise graph: {0:0.000} ms (mean of {1}).", searchStep * 1000d, SearchSteps));
            return text.ToString();
        }
    }
}
