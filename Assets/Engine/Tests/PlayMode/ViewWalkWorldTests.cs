using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Engine.Scripts.Commands;
using Engine.Scripts.Data;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Render;
using Engine.Scripts.Shots;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.World;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using static Engine.Scripts.Utils.VoxelConstants;
using FrustumPlanes = Engine.Scripts.Render.FrustumPlanes;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     What the walk of the view leaves out (AD-402) must not show: the same frame is drawn with and without it and
    ///     compared pixel by pixel, while the world loads, along flights, and while blocks are broken and placed.
    /// </summary>
    public class ViewWalkWorldTests{
        private const int PictureWidth = 640, PictureHeight = 360;
        private const int TransparentLayer = 1; // of the renderer's layers: glass and liquids

        /// <summary>
        ///     Draws the frame without the walk and with it. The distances must be equal in every pixel. Where two faces at the same
        ///     distance meet, the order of the pages decides on the colour, and that is never fixed: a few pixels change from one
        ///     drawing to the next by themselves. So a frame whose colours differ is drawn more often both ways, and a pixel
        ///     counts when no drawing with the walk shows what one without it does; a few of them are still such faces.
        /// </summary>
        private sealed class Comparison : IDisposable{
            private const int Draws = 8;

            /// <summary>
            ///     One such face changes about ten pixels, for the smoothing of the edges spreads it. What is solid or liquid is
            ///     proven by the distances; the colours alone see glass, which writes none.
            /// </summary>
            private const int FewPixels = 40;

            private readonly RenderTexture _target = new(PictureWidth, PictureHeight, 24);
            private readonly Texture2D _picture = new(PictureWidth, PictureHeight, TextureFormat.RGB24, false);
            private readonly RenderTexture _depth = new(PictureWidth, PictureHeight, 32, RenderTextureFormat.Depth),
                _distance = new(PictureWidth, PictureHeight, 0, RenderTextureFormat.RFloat);
            private readonly Texture2D _distancePicture = new(PictureWidth, PictureHeight, TextureFormat.RFloat, false);
            private readonly byte[][] _off = new byte[Draws][], _on = new byte[Draws][];
            private readonly string _name;
            internal readonly List<string> Wrong = new();
            internal int Frames, Pending, Walked, Redrawn, MostRestless, Loose, LeftOutDrawn, Outside;
            internal long LeftOutPixels;
            internal double Reached;
            private double _sky;

            internal Comparison(string name){
                _name = name;
            }

            public void Dispose(){
                VoxelWorldRenderer.Instance.CullUnreachable = false;
                Object.Destroy(_target);
                Object.Destroy(_picture);
                Object.Destroy(_depth);
                Object.Destroy(_distance);
                Object.Destroy(_distancePicture);
            }

            private byte[] Draw(Camera camera, bool walk){
                VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
                renderer.CullUnreachable = walk;
                ShotRunner.Render(camera, _target, _picture, camera.fieldOfView);
                return _picture.GetRawTextureData();
            }

            /// <summary>How far away the frame is at each pixel, in blocks. The pages' order does not change it.</summary>
            internal float[] Distances(Camera camera, bool walk){
                VoxelWorldRenderer.Instance.CullUnreachable = walk;
                RenderTexture active = RenderTexture.active;
                float[] distances;
                // the effects after the scene need a colour target
                ScriptableRendererFeature[] effects = Resources.FindObjectsOfTypeAll<ScriptableRendererFeature>().Where(f => f.isActive).ToArray();
                try{
                    foreach (ScriptableRendererFeature effect in effects) effect.SetActive(false);
                    camera.targetTexture = _depth;
                    camera.Render();
                    Graphics.Blit(_depth, _distance);
                    RenderTexture.active = _distance;
                    _distancePicture.ReadPixels(new Rect(0, 0, PictureWidth, PictureHeight), 0, 0, false);
                    distances = _distancePicture.GetRawTextureData<float>().ToArray();
                }
                finally{
                    foreach (ScriptableRendererFeature effect in effects) effect.SetActive(true);
                    RenderTexture.active = active;
                    camera.targetTexture = null;
                }

                float near = camera.nearClipPlane, far = camera.farClipPlane;
                for (int i = 0; i < distances.Length; i++) distances[i] = near * far / (near + distances[i] * (far - near)); // 1 is the near plane
                return distances;
            }

            private static int At(byte[] picture, int pixel) => picture[3 * pixel] | picture[3 * pixel + 1] << 8 | picture[3 * pixel + 2] << 16;

            internal void Compare(Camera camera, string what){
                VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
                bool pending = PlayModeFixtures.GetPrivateField<bool>(renderer, "_buffersRebuildPending");
                _off[0] = Draw(camera, false);
                _on[0] = Draw(camera, true);
                if (renderer.GetReachedPartitions(out int reached, out int all)){
                    Walked++;
                    Reached += reached / (double)all;
                }

                Frames++;
                CompareDistances(camera, what);
                if (pending) Pending++;
                if (!_off[0].AsSpan().SequenceEqual(_on[0])){
                    Redrawn++;
                    bool backFaces = renderer.CullBackFacePages;
                    for (int i = 1; i < Draws; i++){ // in changing order, for pixels that come out differently every other time
                        renderer.CullBackFacePages = backFaces ^ i % 4 >= 2; // the same picture, its pages in another order
                        if (i % 2 != 0) _on[i] = Draw(camera, true);
                        _off[i] = Draw(camera, false);
                        if (i % 2 == 0) _on[i] = Draw(camera, true);
                    }

                    renderer.CullBackFacePages = backFaces;
                    CompareColours(camera, what);
                }

                renderer.CullUnreachable = false;
            }

            private void CompareDistances(Camera camera, string what){
                float[] off = Distances(camera, false), on = Distances(camera, true);
                int uneven = 0, first = -1, sky = 0;
                for (int p = 0; p < off.Length; p++){
                    if (off[p] >= 0.99f * camera.farClipPlane) sky++;
                    if (on[p].Equals(off[p])) continue;
                    uneven++;
                    if (first < 0) first = p;
                }

                _sky += sky / (double)off.Length;
                CompareWithTheLeftOut(camera, what, off);
                if (uneven > 0) Add(camera, $"{what}: {uneven} distances differ, the first {off[first]:F3} without, {on[first]:F3} with the walk", first);
            }

            /// <summary>
            ///     Draws only what the walk leaves out: at every pixel it must lie behind the picture. Where the distances of the
            ///     pictures are equal, this is the rest of the proof: a face left out never was one of two at the front.
            /// </summary>
            private void CompareWithTheLeftOut(Camera camera, string what, float[] whole){
                // the last picture was drawn with the walk of this view
                ReachedPartitions reached = PlayModeFixtures.GetPrivateField<ReachedPartitions>(VoxelWorldRenderer.Instance, "_reached");
                if (reached.Bits == null) return;
                uint[] kept = new uint[reached.Bits.count];
                reached.Bits.GetData(kept);
                float[] leftOut = DistancesOf(camera, reached, kept, kept.Select(k => ~k & 0xFFFF).ToArray());
                float[] outside = null;
                int seen = 0, first = -1;
                for (int p = 0; p < whole.Length; p++){
                    if (leftOut[p] >= 0.99f * camera.farClipPlane) continue;
                    LeftOutPixels++;
                    if (leftOut[p] > whole[p]) continue;
                    // chunks outside the square of the walk, such as those of the place before, are always drawn
                    outside ??= DistancesOf(camera, reached, kept, new uint[kept.Length]);
                    if (outside[p].Equals(leftOut[p])){
                        Outside++;
                        continue;
                    }

                    seen++;
                    if (first < 0) first = p;
                }

                LeftOutDrawn++;
                if (seen > 0) Add(camera, $"{what}: {seen} pixels show what is left out, the first at {leftOut[first]:F3}, the picture at {whole[first]:F3}", first);
            }

            /// <summary>The distances of a frame that keeps other partitions than the walk found.</summary>
            private float[] DistancesOf(Camera camera, ReachedPartitions reached, uint[] kept, uint[] others){
                VoxelWorldRenderer renderer = VoxelWorldRenderer.Instance;
                renderer.FreezeCulling = true; // no walk writes over them
                reached.Bits.SetData(others);
                try{
                    return Distances(camera, true);
                }
                finally{
                    reached.Bits.SetData(kept);
                    renderer.FreezeCulling = false;
                }
            }

            private void CompareColours(Camera camera, string what){
                int wrong = 0, restless = 0, first = -1;
                for (int p = 0; p < PictureWidth * PictureHeight; p++){
                    bool same = true, met = false;
                    for (int i = 1; i < Draws; i++) same &= At(_off[i], p) == At(_off[0], p);
                    if (!same) restless++;
                    for (int i = 0; i < Draws && !met; i++)
                    for (int k = 0; k < Draws && !met; k++)
                        met = At(_off[i], p) == At(_on[k], p);
                    if (met) continue;
                    wrong++;
                    if (first < 0) first = p;
                }

                MostRestless = math.max(MostRestless, restless);
                if (wrong > FewPixels) Add(camera, $"{what}: {wrong} colours differ", first);
                else Loose += wrong;
            }

            private void Add(Camera camera, string what, int pixel){
                Transform view = camera.transform;
                Wrong.Add($"{what}, at {pixel % PictureWidth}, {pixel / PictureWidth} from below; eye {view.position:F2}, {view.eulerAngles:F1}");
                if (Wrong.Count > 6) return;
                Directory.CreateDirectory("Logs/view-walk");
                Save(Draw(camera, false), "off");
                Save(Draw(camera, true), "on");
            }

            private void Save(byte[] picture, string which){
                _picture.LoadRawTextureData(picture);
                File.WriteAllBytes($"Logs/view-walk/{_name}-{Wrong.Count}-{which}.png", _picture.EncodeToPNG());
            }

            /// <summary>Nothing differs, and so few pixels change by themselves that they cannot hide a hole.</summary>
            internal void Check(){
                Debug.Log(ToString());
                Assert.IsEmpty(Wrong, ToString());
                Assert.Less(MostRestless, PictureWidth * PictureHeight / 1000, ToString());
            }

            public override string ToString() =>
                $"{_name}: {Frames} frames compared ({Pending} with pages to upload), {_sky / Frames:P0} of them sky; {Walked} with the walk, it reaches " +
                $"{(Walked > 0 ? Reached / Walked : 1):P1} of the partitions; {Redrawn} frames drawn again, at most {MostRestless} pixels of one change by " +
                $"themselves, {Loose} more at equal distances; what is left out drawn alone in {LeftOutDrawn}, {(LeftOutDrawn > 0 ? LeftOutPixels / LeftOutDrawn : 0)} pixels each, {Outside} of all from outside the walk; {Wrong.Count} differ" + string.Concat(Wrong.Take(20).Select(w => "\n  " + w));
        }

        [UnityTearDown]
        public IEnumerator TearDown(){
            if (VoxelWorldRenderer.Instance != null) VoxelWorldRenderer.Instance.CullUnreachable = VoxelWorld.Instance.Settings.Renderer.cullUnreachable;
            yield return PipelineThroughputTests.FreshSceneAfterFlight();
        }

        private static ICommandView _view;

        private static IEnumerator Spectate(){
            _view = null;
            float deadline = Time.realtimeSinceStartup + 120f;
            while (_view is not{ Released: true } && Time.realtimeSinceStartup < deadline){
                yield return null;
                _view = CommandConsole.Active?.Context.Get<ICommandView>();
            }

            Assert.IsNotNull(_view);
            Assert.IsTrue(CommandConsole.Active.Context.Get<ICommandMovement>().TrySetMode("spectator"));
        }

        private static IEnumerator WaitUntilBuilt(int3 column){
            float deadline = Time.realtimeSinceStartup + 120f;
            int quiet = 0;
            while (quiet < 20 && Time.realtimeSinceStartup < deadline){
                yield return null;
                quiet = VoxelWorld.Instance.PipelineIdle && VoxelWorld.Instance.IsChunkLoaded(column) ? quiet + 1 : 0;
            }

            Assert.AreEqual(20, quiet, "the world is built");
        }

        /// <summary>Arrives at a pose and compares while the world around it loads.</summary>
        private static IEnumerator Arrive(ProbePose pose, int every, Comparison comparison){
            _view.SetView(pose.Eye, pose.Yaw, pose.Pitch);
            int3 column = new((int)math.floor(pose.Eye.x), 0, (int)math.floor(pose.Eye.z));
            float deadline = Time.realtimeSinceStartup + 120f;
            int quiet = 0;
            for (int frame = 0; quiet < 20 && Time.realtimeSinceStartup < deadline; frame++){
                yield return null;
                if (frame % every == 0 && quiet == 0){
                    _view.SetView(pose.Eye, pose.Yaw + frame * 7f, pose.Pitch);
                    comparison.Compare(_view.Camera, $"{pose.Name}, loading, frame {frame}");
                }

                quiet = VoxelWorld.Instance.PipelineIdle && VoxelWorld.Instance.IsChunkLoaded(column) ? quiet + 1 : 0;
            }

            Assert.AreEqual(20, quiet, $"{pose.Name} is built");
        }

        /// <summary>
        ///     The distances see the water: without it the sea is as far away as its floor. So a hole in it is found by them, not
        ///     only by the colours. The glass passes write no depth; only the colours see them.
        /// </summary>
        private static void CheckThatTheDistancesSeeWater(Comparison comparison){
            int[] skip = VoxelWorldRenderer.Instance.DiagnosticSkipMaterials;
            float[] with = comparison.Distances(_view.Camera, false), without;
            skip[TransparentLayer] = 1;
            try{
                without = comparison.Distances(_view.Camera, false);
            }
            finally{
                skip[TransparentLayer] = 0;
            }

            int nearer = with.Where((d, i) => d < without[i] - 0.01f).Count();
            Assert.Greater(nearer, with.Length / 10, "pixels whose distance is the water's");
        }

        /// <summary>Looks round from the pose, then flies through rock and air and turns on the way.</summary>
        private static IEnumerator Fly(ProbePose pose, Vector3 way, int frames, Comparison comparison){
            for (int i = 0; i < 24; i++){
                _view.SetView(pose.Eye, pose.Yaw + i * 45f, i < 8 ? pose.Pitch : i < 16 ? 50f : -50f);
                comparison.Compare(_view.Camera, $"{pose.Name}, look {i}");
            }

            for (int i = 0; i < frames; i++){
                _view.SetView(pose.Eye + way * i, pose.Yaw + 40f * math.sin(i * 0.21f), pose.Pitch + 25f * math.sin(i * 0.13f));
                yield return null;
                comparison.Compare(_view.Camera, $"{pose.Name}, flight {i}");
            }
        }

        /// <summary>
        ///     Digs a tunnel from the eye through the rock, and closes it again, with a picture in the frame of every edit and in
        ///     those after it.
        /// </summary>
        private static IEnumerator Dig(ProbePose pose, float pitch, int blocks, Comparison comparison){
            _view.SetView(pose.Eye, pose.Yaw, pitch);
            yield return null;
            VoxelWorld world = VoxelWorld.Instance;
            Vector3 ahead = Quaternion.Euler(pitch, pose.Yaw, 0f) * Vector3.forward;
            List<(Vector3Int cell, ushort id)> dug = new();
            HashSet<Vector3Int> seen = new();
            for (int i = 0; i <= 150 && dug.Count < blocks; i++){
                Vector3 at = pose.Eye + ahead * i;
                int before = dug.Count;
                for (int up = 0; up < 2; up++){
                    Vector3Int cell = Vector3Int.FloorToInt(at) + new Vector3Int(0, up, 0);
                    if (!seen.Add(cell)) continue;
                    ushort old = world.GetVoxel(new int3(cell.x, cell.y, cell.z));
                    if (old == 0) continue;
                    dug.Add((cell, old));
                    world.SetVoxel(0, cell);
                }

                if (dug.Count > before) yield return CompareUntilDrawn(dug[^1].cell, $"{pose.Name}, dig {i}", comparison);
            }

            Assert.GreaterOrEqual(dug.Count, blocks, "rock was dug");
            for (int i = dug.Count - 1; i >= 0; i--){
                world.SetVoxel(dug[i].id, dug[i].cell);
                if (i % 4 == 0) yield return CompareUntilDrawn(dug[i].cell, $"{pose.Name}, fill {i}", comparison);
            }
        }

        /// <summary>Compares in the frame of an edit and in each one after it, until the new mesh is drawn and the links count again.</summary>
        private static IEnumerator CompareUntilDrawn(Vector3Int cell, string what, Comparison comparison){
            int2 chunk = WorldToChunkPos(new int3(cell.x, cell.y, cell.z));
            int3 partition = new(chunk.x, cell.y / PartitionHeight, chunk.y);
            for (int f = 0, known = 0; f < 30 && known < 2; f++){
                if (VoxelWorld.Instance.ChunkManager.ViewLinksOf(partition) != PartitionLinks.Unknown) known++;
                comparison.Compare(_view.Camera, $"{what}, {f} frames later");
                yield return null;
            }
        }

        private static ProbePose Pose(string name){
            List<ProbePose> poses = new();
            Assert.IsTrue(ProbePose.TryReadList("Docs/Tools/shots/render-poses.json", poses, out _, out string problem), problem);
            return poses.Single(p => p.Name.Contains(name));
        }

        /// <summary>A cave while it loads, looked at all round, dug into and flown out of.</summary>
        [UnityTest]
        [Timeout(300000)]
        public IEnumerator InACave_ThePictureIsTheSame(){
            yield return PlayModeFixtures.LoadGameScene();
            yield return Spectate();
            ProbePose cave = Pose("cave");
            using Comparison comparison = new("cave");
            yield return Arrive(cave, 24, comparison);
            CheckThatTheBuiltAreKnown();
            yield return Dig(cave, -35f, 16, comparison);
            yield return Fly(cave, new Vector3(1.8f, 2.7f, 1.2f), 40, comparison);
            comparison.Check();
            Assert.Greater(comparison.Walked, comparison.Frames / 2, comparison.ToString());
            Assert.Less(comparison.Reached / comparison.Walked, 0.5, comparison.ToString());
        }

        /// <summary>
        ///     In a world at rest the partitions that are built count, or the walk would leave out less than it could. Far
        ///     above or below the eye none are built, and those beside them do not count; nor do the few at the rim whose
        ///     neighbour went and came back.
        /// </summary>
        private static void CheckThatTheBuiltAreKnown(){
            VoxelWorld world = VoxelWorld.Instance;
            int2 centre = WorldToChunkPos((int3)math.floor((float3)world.FocusTransform.position));
            int radius = world.DrawDistance - 1, unknown = 0, built = 0;
            for (int x = -radius; x <= radius; x++)
            for (int z = -radius; z <= radius; z++)
            for (int y = 0; y < PartitionsPerChunk; y++){
                int3 at = new(centre.x + x, y, centre.y + z);
                if (!Built(at) || !Built(at + new int3(1, 0, 0)) || !Built(at - new int3(1, 0, 0)) || !Built(at + new int3(0, 1, 0)) ||
                    !Built(at - new int3(0, 1, 0)) || !Built(at + new int3(0, 0, 1)) || !Built(at - new int3(0, 0, 1))) continue;
                built++;
                if (world.ChunkManager.ViewLinksOf(at) == PartitionLinks.Unknown) unknown++;
            }

            Assert.Greater(built, 0);
            Assert.LessOrEqual(unknown, built / 100, $"partitions not known around the focus, of {built} built");

            bool Built(int3 at) => at.y is < 0 or >= PartitionsPerChunk || world.IsBuilt(at);
        }

        [UnityTest]
        public IEnumerator TheWalk_DoesNotAllocate(){
            yield return PlayModeFixtures.LoadGameScene();
            yield return Spectate();
            yield return WaitUntilBuilt((int3)math.floor((float3)_view.Eye));
            VoxelViewTable table = DataImporter.Instance.VoxelRegistry.ViewTable;
            Camera camera = _view.Camera;
            using ViewWalk walk = new(VoxelWorld.Instance.Settings.Chunk.LoadDistance);
            FrustumPlanes one = FrustumPlanes.FromCamera(camera, new Plane[FrustumPlanes.Count]), two = one;
            two.P0.w += 1f;
            ChunkManager manager = VoxelWorld.Instance.ChunkManager;
            walk.Update(camera, one, manager, table);
            walk.Update(camera, two, manager, table);
            int before = walk.Walks;
            Assert.That(() => {
                manager.ViewLinksChanged(WorldToChunkPos((int3)math.floor((float3)camera.transform.position)));
                walk.Update(camera, one, manager, table);
            }, Is.Not.AllocatingGCMemory());
            Assert.Greater(walk.Walks, before);
        }

        /// <summary>A tower with a roof ahead of the eye, taken down again: air that never held a voxel gets some.</summary>
        private static IEnumerator Build(ProbePose pose, int height, Comparison comparison){
            _view.SetView(pose.Eye, pose.Yaw, pose.Pitch);
            VoxelWorld world = VoxelWorld.Instance;
            Vector3Int foot = Vector3Int.FloorToInt(pose.Eye + Quaternion.Euler(0f, pose.Yaw, 0f) * new Vector3(0f, -4f, 12f));
            ushort rock = world.GetVoxel(new int3(foot.x, 1, foot.z));
            Assert.AreNotEqual(0, rock);
            for (int pass = 0; pass < 2; pass++){
                ushort id = pass == 0 ? rock : (ushort)0;
                for (int up = 0; up < height && foot.y + up < ChunkHeight; up++){
                    Vector3Int cell = foot + new Vector3Int(0, up, 0);
                    world.SetVoxel(id, cell);
                    yield return CompareUntilDrawn(cell, $"{pose.Name}, build {pass} {up}", comparison);
                }

                for (int x = -3; x <= 3; x++)
                for (int z = -3; z <= 3; z++)
                    world.SetVoxel(id, foot + new Vector3Int(x, math.min(height, ChunkHeight - foot.y) - 1, z));
                yield return CompareUntilDrawn(foot, $"{pose.Name}, roof {pass}", comparison);
            }
        }

        /// <summary>
        ///     The six places of render-poses.json, the way down through the surface of the sea, and the top and the bottom of the
        ///     world, at draw distance 12: while they load, looked at all round, on a flight, and while digging or building.
        ///     Writes Logs/world-report/view-walk.txt.
        /// </summary>
        [UnityTest]
        [Explicit(PlayModeTestTiers.SlowReason)]
        [Category(PlayModeTestTiers.Slow)]
        [Timeout(3600000)]
        public IEnumerator AtManyPlaces_ThePictureIsTheSame(){
            yield return PlayModeFixtures.LoadGameScene(180f, 12);
            yield return Spectate();
            List<ProbePose> poses = new();
            Assert.IsTrue(ProbePose.TryReadList("Docs/Tools/shots/render-poses.json", poses, out int? seed, out string problem), problem);
            Assert.AreEqual(seed ?? 0, VoxelWorld.Instance.Settings.Seed);
            StringBuilder text = new();
            int wrong = 0, restless = 0;

            IEnumerator Go(ProbePose pose, Vector3 way, Func<Comparison, IEnumerator> edit){
                using Comparison comparison = new(pose.Name.Replace('/', '-').Replace(' ', '-'));
                yield return Arrive(pose, 4, comparison);
                CheckThatTheBuiltAreKnown();
                if (edit != null) yield return edit(comparison);
                yield return Fly(pose, Quaternion.Euler(0f, pose.Yaw, 0f) * way, 200, comparison);
                text.AppendLine(comparison.ToString());
                wrong += comparison.Wrong.Count;
                restless = math.max(restless, comparison.MostRestless);
            }

            static IEnumerator SeesWater(Comparison comparison){
                CheckThatTheDistancesSeeWater(comparison);
                yield break;
            }

            foreach (ProbePose pose in poses){
                bool cave = pose.Name.Contains("cave");
                yield return Go(pose, cave ? new Vector3(0.3f, 0.5f, 1.2f) : new Vector3(0.3f, 0.02f, 1.6f), cave ? c => Dig(pose, -35f, 80, c) : null);
            }

            ProbePose reef = Pose("reef"), caveAgain = Pose("cave"), sky = Pose("sky");
            ProbePose dive = new("dive", reef.Eye + new Vector3(0f, 6f, 0f), reef.Yaw, 30f);
            yield return Go(dive, new Vector3(0.1f, -0.1f, 0.4f), SeesWater);
            ProbePose top = new("top", new Vector3(sky.Eye.x, ChunkHeight - 6.5f, sky.Eye.z), sky.Yaw, 10f);
            yield return Go(top, new Vector3(0.2f, 0.08f, 0.6f), c => Build(top, 12, c));
            ProbePose bottom = new("bottom", new Vector3(caveAgain.Eye.x, 3.5f, caveAgain.Eye.z), caveAgain.Yaw, 0f);
            yield return Go(bottom, new Vector3(0.1f, -0.05f, 0.4f), c => Dig(bottom, 3f, 60, c));

            Directory.CreateDirectory("Logs/world-report");
            File.WriteAllText("Logs/world-report/view-walk.txt", text.ToString());
            Debug.Log(text.ToString());
            Assert.AreEqual(0, wrong, text.ToString());
            Assert.Less(restless, PictureWidth * PictureHeight / 1000, text.ToString());
        }
    }
}
