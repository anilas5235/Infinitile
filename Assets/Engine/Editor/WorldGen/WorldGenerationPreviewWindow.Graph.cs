using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Engine.Scripts.WorldGen.Geology;
using Engine.Scripts.WorldGen.Graph;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Engine.Editor.WorldGen{
    /// <summary>
    ///     The Graph outputs tab of the preview: compiles the noise graph (the shipped one or a chosen JSON file), lists the
    ///     validator messages, the program sizes and the work counters, and draws every output. 2D outputs are top
    ///     views of the framed region (exact values at every sample); 3D outputs are a vertical x–y slice through the
    ///     centre of the view at one sample per block. Colours run from blue (negative) through grey to red
    ///     (positive), scaled by the output's bound; magenta marks a value outside its bound. A graph with the terrain
    ///     outputs also gets the density cross-section (WorldGenerationPreviewWindow.Density.cs).
    /// </summary>
    public partial class WorldGenerationPreviewWindow{
        private const double GraphRebuildDelaySeconds = 0.15;

        [SerializeField] private TextAsset _graphFile;

        private GraphCompileResult _graphCompile;
        private string _graphSource;
        private Object _graphSourceAsset;
        private readonly List<GraphOutputView> _graphViews = new();
        private GraphViewKey _graphBuiltKey, _graphPendingKey;
        private double _graphPendingSince;
        private GraphWorkCounters _graphCounters;
        private double _graphMilliseconds;
        private Vector2 _graphScroll;

        private sealed class GraphOutputView{
            public GraphOutputInfo Output;
            public Texture2D Texture;
            public float2 Observed;
            public int OutsideBound;

            /// <summary>Set for a derived view (the geology classes): replaces the output's title.</summary>
            public string Title;
        }

        private struct GraphViewKey{
            public int2 Origin;
            public int Extent, Seed, Compile;

            /// <summary>The settings asset with its dirty count, which every edit and undo changes, and the asked rebuilds.</summary>
            public int Settings, Asked;

            public bool Equals(GraphViewKey o){
                return Origin.Equals(o.Origin) && Extent == o.Extent && Seed == o.Seed && Compile == o.Compile &&
                       Settings == o.Settings && Asked == o.Asked;
            }
        }

        private int _graphCompileVersion, _askedRebuilds;

        /// <summary>Draws the views anew, also when nothing they are built from has changed.</summary>
        private void RebuildViews(){
            _askedRebuilds++;
            Repaint();
        }

        private void DrawGraphViews(){
            EditorGUILayout.BeginHorizontal();
            {
                EditorGUIUtility.labelWidth = 70f;
                _graphFile = (TextAsset)EditorGUILayout.ObjectField("Graph file", _graphFile, typeof(TextAsset), false, GUILayout.Width(330f));
                EditorGUIUtility.labelWidth = 0f;
                EditorGUILayout.LabelField(_graphFile ? "" : "(none: the shipped graph)", EditorStyles.miniLabel, GUILayout.Width(170f));
                if (GUILayout.Button("Recompile", GUILayout.Width(90f))) _graphSource = null;
                GUILayout.FlexibleSpace();
            }
            EditorGUILayout.EndHorizontal();

            if (Event.current.type == EventType.Layout) CompileGraphIfChanged();
            if (_graphCompile == null) return;

            foreach (GraphMessage message in _graphCompile.Messages)
                EditorGUILayout.HelpBox(message.ToString(),
                    message.Severity == GraphMessageSeverity.Error ? MessageType.Error : MessageType.Warning);
            CompiledNoiseGraph graph = _graphCompile.Graph;
            if (graph == null) return;

            if (Event.current.type == EventType.Layout) RebuildGraphViewsIfDue(graph);

            EditorGUILayout.LabelField(
                $"{graph.Outputs.Count} outputs · {graph.NoiseCount} noises · {graph.InstructionCount} of {GraphLimits.MaxInstructions} instructions · " +
                (GraphEvaluator.HasGeneratedCode(graph) ? "generated code · " : "interpreter · ") +
                string.Join(" · ", graph.Programs.Select(p => p.ToString())), EditorStyles.miniLabel);
            EditorGUILayout.LabelField($"Last evaluation {_graphMilliseconds:0.0} ms · {_graphCounters}", EditorStyles.miniLabel);

            _graphScroll = EditorGUILayout.BeginScrollView(_graphScroll);
            {
                const int columns = 4;
                List<GraphOutputView> flat = _graphViews.Where(v => !v.Output.Is3D && !v.Output.BoundOnly).ToList();
                for (int row = 0; row * columns < flat.Count; row++){
                    EditorGUILayout.BeginHorizontal();
                    for (int col = 0; col < columns; col++){
                        int i = row * columns + col;
                        if (i < flat.Count) DrawView(GraphViewTitle(flat[i]), flat[i].Texture, 300f);
                        else GUILayout.Space(304f);
                    }

                    GUILayout.FlexibleSpace();
                    EditorGUILayout.EndHorizontal();
                }

                foreach (GraphOutputView view in _graphViews.Where(v => v.Output.Is3D && !v.Output.BoundOnly)){
                    EditorGUILayout.LabelField(GraphViewTitle(view) + $" · x–y slice at z {_worldOffset.y}", EditorStyles.boldLabel);
                    if (!view.Texture) continue;
                    float width = Mathf.Min(position.width - 40f, view.Texture.width * 2f);
                    Rect rect = GUILayoutUtility.GetRect(width, width * view.Texture.height / view.Texture.width, GUILayout.ExpandWidth(false));
                    EditorGUI.DrawRect(rect, new Color(0.1f, 0.1f, 0.1f, 1f));
                    GUI.DrawTexture(rect, view.Texture, ScaleMode.StretchToFill, false);
                }

                DrawDensityView();
            }
            EditorGUILayout.EndScrollView();
        }

        private static string GraphViewTitle(GraphOutputView view){
            if (view.Title != null) return view.Title;
            GraphOutputInfo o = view.Output;
            string outside = view.OutsideBound > 0 ? $" · {view.OutsideBound} outside the bound!" : "";
            return $"{o.Name}{(o.PerColumn ? " (per column)" : "")} · bound {o.Bounds.Min:0.###}..{o.Bounds.Max:0.###} · " +
                   $"seen {view.Observed.x:0.###}..{view.Observed.y:0.###}{outside}";
        }

        private void CompileGraphIfChanged(){
            Object asset = _graphFile;
            string source = _graphFile ? _graphFile.text : ShippedNoiseGraph.LoadJson();
            if (_graphCompile != null && asset == _graphSourceAsset && source == _graphSource) return;

            DisposeGraphCompile();
            _graphSourceAsset = asset;
            _graphSource = source;
            if (source == null){
                _graphCompile = ShippedNoiseGraph.Compile(); // reports the missing asset
            }
            else{
                string file = _graphFile ? AssetDatabase.GetAssetPath(_graphFile) : ShippedNoiseGraph.FileName;
                _graphCompile = GraphCompiler.Compile(source, file);
            }

            _graphCompileVersion++;
        }

        /// <summary>Rebuilds the textures once the framed region and the settings have stayed put for a moment (panning is a drag, so is a slider).</summary>
        private void RebuildGraphViewsIfDue(CompiledNoiseGraph graph){
            (int2 origin, int extent) = FramedRegion();
            WorldGenSettings settings = WorldGenSettings;
            GraphViewKey key = new(){
                Origin = origin, Extent = extent, Seed = Seed, Compile = _graphCompileVersion,
                Settings = settings ? settings.GetInstanceID() * 31 + EditorUtility.GetDirtyCount(settings) : 0, Asked = _askedRebuilds
            };
            if (_graphViews.Count > 0 && key.Equals(_graphBuiltKey)) return;

            double now = EditorApplication.timeSinceStartup;
            if (!key.Equals(_graphPendingKey)){
                _graphPendingKey = key;
                _graphPendingSince = now;
            }

            if (_graphViews.Count > 0 && now - _graphPendingSince < GraphRebuildDelaySeconds){
                Repaint();
                return;
            }

            BuildGraphViews(graph, origin, extent);
            _graphBuiltKey = key;
        }

        private void BuildGraphViews(CompiledNoiseGraph graph, int2 origin, int extent){
            DestroyGraphTextures();
            uint seed = unchecked((uint)Seed);
            Stopwatch watch = Stopwatch.StartNew();
            _graphCounters = default;

            // 2D outputs: exact values at the view's samples.
            int size = Mathf.Min(extent, ViewResolution);
            int stride = Mathf.Max(1, extent / ViewResolution);
            float2[] points = new float2[size * size];
            for (int j = 0; j < size; j++)
            for (int i = 0; i < size; i++)
                points[j * size + i] = new float2(origin.x + i * stride, origin.y + j * stride);
            float[] lattice = null;
            if (graph.Tables.LatticeValueCount > 0){
                lattice = GraphEvaluator.SampleLattice(graph, seed, points, out GraphWorkCounters latticeCounters);
                _graphCounters.Add(latticeCounters);
            }

            foreach (GraphOutputInfo output in graph.Outputs.Where(o => !o.Is3D && !o.BoundOnly)){
                GraphOutputView view = new(){ Output = output };
                view.Texture = Paint(size, size, output.Bounds, k => lattice[output.LatticeValue * points.Length + k], view);
                _graphViews.Add(view);
            }

            AddGeologyViews(graph, size, points.Length, lattice);
            AddFeatureView(graph, seed, origin, size, stride, points.Length, lattice);

            // 3D outputs: an x–y slice through the centre of the view, one sample per block.
            if (graph.Outputs.Any(o => o.Is3D && !o.BoundOnly)){
                int width = Mathf.Min(extent, ViewResolution) & ~3;
                int startX = (origin.x + (extent - width) / 2) & ~3;
                int z = _worldOffset.y;
                int regionZ = z & ~3;
                using GraphRegionResult region = GraphEvaluator.EvaluateRegion(graph, seed, new int2(startX, regionZ), new int2(width, 4), true);
                _graphCounters.Add(region.Counters);
                foreach (GraphOutputInfo output in graph.Outputs.Where(o => o.Is3D && !o.BoundOnly)){
                    GraphOutputView view = new(){ Output = output };
                    view.Texture = Paint(width, GraphLimits.WorldHeight, output.Bounds,
                        k => region.Voxel(output.VoxelOutput, k % width, k / width, z - regionZ), view);
                    _graphViews.Add(view);
                }
            }

            BuildDensityView(graph, seed, origin, extent);
            _graphMilliseconds = watch.Elapsed.TotalMilliseconds;
        }

        /// <summary>
        ///     The geology classes (§10.10) from the lattice values, as the chunk derives them
        ///     (<see cref="GeologyLayer" />): the provinces in the report sheet's colours with their borders in white, and the
        ///     fault region (dark red) with the fault traces inside it in black.
        /// </summary>
        private void AddGeologyViews(CompiledNoiseGraph graph, int size, int count, float[] lattice){
            GeologySlots slots = GeologySlots.Of(graph);
            if (!slots.IsCreated || lattice == null) return;
            float Value(int slot, int k) => lattice[slot * count + k];
            int ProvinceAt(int k) => (int)GeologyLayer.ProvinceOf(Value(slots.ProvinceA, k), Value(slots.ProvinceB, k));
            bool Inside(int k) => GeologyLayer.InFaultRegion(Value(slots.FaultRegion, k));
            int Side(int k) => GeologyLayer.FaultSide(Value(slots.FaultField, k));
            bool Border(int k, System.Func<int, int> value){
                int x = k % size, z = k / size;
                return (x + 1 < size && value(k + 1) != value(k)) || (z + 1 < size && value(k + size) != value(k));
            }

            Color32[] provinces = new Color32[count], faults = new Color32[count];
            int[] seen = new int[GeologyLayer.ProvinceCount];
            int inside = 0;
            Color32 white = new(255, 255, 255, 255), black = new(0, 0, 0, 255), grey = new(225, 225, 225, 255), red = new(150, 40, 40, 255);
            for (int k = 0; k < count; k++){
                int p = ProvinceAt(k);
                seen[p]++;
                provinces[k] = Border(k, ProvinceAt) ? white : GeologyReport.ProvinceColors[p];
                bool region = Inside(k);
                if (region) inside++;
                faults[k] = region ? Border(k, Side) ? black : red : grey;
            }

            GraphOutputInfo output = graph.Output(GraphOutputs.ProvinceA);
            string shares = string.Join(" · ", Enumerable.Range(0, GeologyLayer.ProvinceCount).Select(p => $"{GeologyNames.Provinces[p]} {100.0 * seen[p] / count:0}%"));
            _graphViews.Add(new GraphOutputView{ Output = output, Texture = Texture(size, provinces), Title = "geology provinces · " + shares });
            _graphViews.Add(new GraphOutputView{
                Output = output, Texture = Texture(size, faults), Title = $"geology fault region {100.0 * inside / count:0.0}% (red) · traces (black)"
            });
        }

        /// <summary>
        ///     The feature overlay (§10.11): the provinces faded, every feature of the WorldGenSettings' rows as a
        ///     ring of its radius in its type's colour (<see cref="GeologyReport.FeatureColors" />) with a black centre, from
        ///     <see cref="FeatureList.Find" />, the chunk's own rule.
        /// </summary>
        private void AddFeatureView(CompiledNoiseGraph graph, uint seed, int2 origin, int size, int stride, int count, float[] lattice){
            GeologySlots slots = GeologySlots.Of(graph);
            WorldGenSettings settings = WorldGenSettings;
            if (!slots.IsCreated || lattice == null || !settings || settings.Features == null || settings.Features.Count == 0) return;
            Feature[] features;
            string[] names;
            WorldGenConfig config = default;
            try{
                config = settings.ToConfig(Seed, null, Allocator.TempJob);
                config.Seed = seed;
                features = FeatureList.Find(graph, config, origin, origin + (size - 1) * stride);
                names = new string[config.Features.Count];
                for (int i = 0; i < names.Length; i++) names[i] = config.Features.Types[i].Name.ToString();
            }
            catch (System.Exception e){
                UnityEngine.Debug.LogWarning("Feature overlay: " + e.Message);
                return;
            }
            finally{
                if (config.IsCreated) config.Dispose();
            }

            Color32[] pixels = new Color32[count];
            for (int k = 0; k < count; k++){
                Color32 c = GeologyReport.ProvinceColors[(int)GeologyLayer.ProvinceOf(lattice[slots.ProvinceA * count + k], lattice[slots.ProvinceB * count + k])];
                pixels[k] = new Color32((byte)((c.r + 3 * 235) / 4), (byte)((c.g + 3 * 235) / 4), (byte)((c.b + 3 * 235) / 4), 255);
            }

            int[] perType = new int[names.Length];
            int members = 0;
            foreach (Feature f in features){
                if (f.IsMember) members++;
                else perType[f.Type]++;
                Color32 colour = GeologyReport.FeatureColors[f.Type % GeologyReport.FeatureColors.Length];
                float cx = (f.Centre.x - origin.x) / (float)stride, cz = (f.Centre.y - origin.y) / (float)stride;
                // The list radius as a dotted disc; a shaped feature's radius R as a ring, a volcano's crater as a dark ring.
                Ring(pixels, size, cx, cz, f.Radius / (float)stride, colour, !f.IsMember && f.ShapeRadius > 0 ? 9 : 3, f.IsMember ? 0f : 1.5f);
                if (f.ShapeRadius > 0 && !f.IsMember) Ring(pixels, size, cx, cz, f.ShapeRadius / (float)stride, colour, 0, 0f);
                if (f.Crater > 0f && !f.IsMember) Ring(pixels, size, cx, cz, math.max(1f, f.Crater / stride), new Color32(40, 40, 40, 255), 0, 0f);
            }

            string counts = string.Join(" · ", Enumerable.Range(0, names.Length).Select(i => $"{names[i]} {perType[i]}")) + (members > 0 ? $" · members {members}" : "");
            _graphViews.Add(new GraphOutputView{ Output = graph.Output(GraphOutputs.ProvinceA), Texture = Texture(size, pixels), Title = "geology features · " + counts });
        }

        /// <summary>
        ///     A ring of radius <paramref name="r" /> (pixels) round (cx, cz): its outline, every <paramref name="dots" />-th
        ///     pixel inside (0: none) and a black centre of <paramref name="centre" /> pixels.
        /// </summary>
        private static void Ring(Color32[] pixels, int size, float cx, float cz, float r, Color32 colour, int dots, float centre){
            int reach = Mathf.CeilToInt(r) + 1;
            for (int z = Mathf.FloorToInt(cz) - reach; z <= Mathf.CeilToInt(cz) + reach; z++)
            for (int x = Mathf.FloorToInt(cx) - reach; x <= Mathf.CeilToInt(cx) + reach; x++){
                if (x < 0 || z < 0 || x >= size || z >= size) continue;
                float d = Mathf.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz));
                if (d <= centre) pixels[z * size + x] = new Color32(0, 0, 0, 255);
                else if (Mathf.Abs(d - r) <= 0.75f || dots > 0 && d < r && (x + z) % dots == 0) pixels[z * size + x] = colour;
            }
        }

        private static Texture2D Texture(int size, Color32[] pixels){
            Texture2D texture = new(size, size, TextureFormat.RGBA32, false){
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.SetPixels32(pixels);
            texture.Apply(false);
            return texture;
        }

        /// <summary>Paints a diverging ramp: row 0 is the bottom (smallest z or y).</summary>
        private static Texture2D Paint(int width, int height, GraphBounds bounds, System.Func<int, float> value, GraphOutputView view){
            float scale = math.max(math.max(math.abs(bounds.Min), math.abs(bounds.Max)), 1e-6f);
            Color32[] pixels = new Color32[width * height];
            Color32 negative = new(40, 100, 215, 255), middle = new(235, 235, 235, 255), positive = new(215, 70, 40, 255);
            Color32 outside = new(255, 0, 255, 255);
            float2 observed = new(float.MaxValue, float.MinValue);
            int outsideCount = 0;
            for (int k = 0; k < pixels.Length; k++){
                float v = value(k);
                observed = new float2(math.min(observed.x, v), math.max(observed.y, v));
                if (!bounds.Contains(v)){
                    outsideCount++;
                    pixels[k] = outside;
                    continue;
                }

                float t = math.clamp(v / scale, -1f, 1f);
                pixels[k] = t < 0f ? Color32.Lerp(middle, negative, -t) : Color32.Lerp(middle, positive, t);
            }

            view.Observed = observed;
            view.OutsideBound = outsideCount;
            Texture2D texture = new(width, height, TextureFormat.RGBA32, false){
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.SetPixels32(pixels);
            texture.Apply(false);
            return texture;
        }

        private void DestroyGraphTextures(){
            foreach (GraphOutputView view in _graphViews)
                if (view.Texture)
                    DestroyImmediate(view.Texture);
            _graphViews.Clear();
            DestroyDensityTexture();
        }

        private void DisposeGraphCompile(){
            _graphCompile?.Graph?.Dispose();
            _graphCompile = null;
            DestroyGraphTextures();
        }

        private void DisposeGraphView(){
            DisposeGraphCompile();
            _graphSource = null;
            _graphSourceAsset = null;
        }
    }
}
