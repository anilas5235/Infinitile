using System;
using Engine.Scripts.Settings;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.WorldGen.Settings;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace Engine.Editor.WorldGen{
    /// <summary>
    ///     World-generation preview: the tuning window of the density generator, with two tabs over one framed region.
    ///     Graph outputs shows every output of the noise graph and the density cross-section
    ///     (WorldGenerationPreviewWindow.Graph.cs, .Density.cs), Layout the biome boxes (WorldGenerationPreviewWindow.Layout.cs).
    ///     The left column has the seed, the inspectors of the <see cref="WorldGenSettings" /> and of the biomes, and the tree
    ///     species gallery.
    /// </summary>
    public partial class WorldGenerationPreviewWindow : EditorWindow{
        private const int ViewResolution = 512;
        private static readonly int[] ResolutionOptions ={ 128, 256, 512, 1024, 2048, 4096, 8192, 16384 };
        private static readonly string[] TabLabels ={ "Graph outputs", "Layout" };
        private static readonly string[] ResolutionLabels = Array.ConvertAll(ResolutionOptions, r => $"{r}x{r}");

        // --- Source -------------------------------------------------------------------------------------------------
        private VoxelEngineSettings _settings;

        // --- Framing ------------------------------------------------------------------------------------------------
        private Vector2Int _worldOffset;
        private int _resolutionIndex = 2;
        private bool _isDragging;
        private Vector2 _dragStartMouse;
        private Vector2Int _dragStartOffset;

        // --- Editors and foldouts -------------------------------------------------------------------------------------
        private UnityEditor.Editor _settingsEditor;
        private UnityEditor.Editor _biomeEditor;
        private int _selectedBiomeIndex;
        private bool _showSettingsEditor = true;
        private bool _showBiomeEditor = true;
        private Vector2 _leftScroll;

        [MenuItem("Infinitile/World Generation Preview")]
        private static void OpenWindow(){
            WorldGenerationPreviewWindow window = GetWindow<WorldGenerationPreviewWindow>();
            window.titleContent = new GUIContent("World Gen Preview");
            window.minSize = new Vector2(1400f, 620f);
            window.Show();
        }

        private void OnEnable(){
            Undo.undoRedoPerformed += Repaint;
            ReloadAssets();
        }

        private void OnDisable(){
            Undo.undoRedoPerformed -= Repaint;
            DestroyEditors();
            DisposeGallery();
            DisposeGraphView();
            DisposeLayout();
        }

        private void DestroyEditors(){
            if (_settingsEditor) DestroyImmediate(_settingsEditor);
            if (_biomeEditor) DestroyImmediate(_biomeEditor);
            _settingsEditor = null;
            _biomeEditor = null;
        }

        /// <summary>The settings asset this preview reads (null until one is assigned).</summary>
        internal WorldGenSettings WorldGenSettings => _settings ? _settings.WorldGen : null;

        /// <summary>World seed of the assigned settings, 0 without settings.</summary>
        internal int Seed => _settings ? _settings.Seed : 0;

        /// <summary>Framed region: origin (bottom-left, blocks) and the world extent per side, like the views.</summary>
        internal (int2 origin, int extent) FramedRegion(){
            int resolution = ResolutionOptions[Mathf.Clamp(_resolutionIndex, 0, ResolutionOptions.Length - 1)];
            int half = resolution / 2;
            return (new int2(_worldOffset.x - half, _worldOffset.y - half), resolution);
        }

        #region GUI

        private void OnGUI(){
            Vector2 windowSize = position.size;
            EditorGUILayout.BeginHorizontal();
            {
                EditorGUILayout.BeginVertical(GUILayout.Width(windowSize.x * .26f));
                {
                    _leftScroll = EditorGUILayout.BeginScrollView(_leftScroll);
                    DrawToolbar();
                    DrawSettingsPanel();
                    DrawBiomePanel();
                    DrawGalleryPanel();
                    EditorGUILayout.EndScrollView();
                }
                EditorGUILayout.EndVertical();

                DrawViews();
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawToolbar(){
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            {
                EditorGUILayout.LabelField("Data Source", EditorStyles.boldLabel);
                VoxelEngineSettings settings = (VoxelEngineSettings)EditorGUILayout.ObjectField("VoxelEngineSettings",
                    _settings, typeof(VoxelEngineSettings), false);
                if (settings != _settings){
                    _settings = settings;
                    DestroyEditors();
                }

                if (_settings){
                    EditorGUILayout.BeginHorizontal();
                    EditorGUI.BeginChangeCheck();
                    int seed = EditorGUILayout.IntField("Seed", _settings.Seed);
                    if (GUILayout.Button("Random", GUILayout.Width(60f))) seed = UnityEngine.Random.Range(int.MinValue, int.MaxValue);
                    if (EditorGUI.EndChangeCheck()){
                        Undo.RecordObject(_settings, "Change world seed");
                        _settings.Seed = seed;
                        EditorUtility.SetDirty(_settings);
                    }

                    EditorGUILayout.EndHorizontal();

                    EditorGUI.BeginChangeCheck();
                    WorldGenSettings worldGen = (WorldGenSettings)EditorGUILayout.ObjectField("WorldGenSettings",
                        _settings.WorldGen, typeof(WorldGenSettings), false);
                    if (EditorGUI.EndChangeCheck()){
                        Undo.RecordObject(_settings, "Assign WorldGenSettings");
                        _settings.WorldGen = worldGen;
                        EditorUtility.SetDirty(_settings);
                        DestroyEditors();
                    }
                }

                EditorGUILayout.BeginHorizontal();
                {
                    if (GUILayout.Button("Reload", GUILayout.Width(90f))) ReloadAssets();
                    if (GUILayout.Button("Rebuild", GUILayout.Width(90f))) RebuildViews();
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndVertical();
        }

        private void DrawSettingsPanel(){
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            {
                _showSettingsEditor = EditorGUILayout.Foldout(_showSettingsEditor, "WorldGenSettings", true, EditorStyles.foldoutHeader);
                if (_showSettingsEditor){
                    if (!WorldGenSettings){
                        EditorGUILayout.HelpBox("Assign a WorldGenSettings asset to the VoxelEngineSettings.", MessageType.Info);
                    }
                    else{
                        UnityEditor.Editor.CreateCachedEditor(WorldGenSettings, null, ref _settingsEditor);
                        if (_settingsEditor) _settingsEditor.OnInspectorGUI();
                    }
                }
            }
            EditorGUILayout.EndVertical();
        }

        private void DrawBiomePanel(){
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            {
                _showBiomeEditor = EditorGUILayout.Foldout(_showBiomeEditor, "Biomes", true, EditorStyles.foldoutHeader);
                if (!_showBiomeEditor){
                    EditorGUILayout.EndVertical();
                    return;
                }

                BiomeSet set = WorldGenSettings ? WorldGenSettings.Biomes : null;
                if (!set || set.Count == 0){
                    EditorGUILayout.HelpBox("The WorldGenSettings has no BiomeSet with biomes.", MessageType.Warning);
                    EditorGUILayout.EndVertical();
                    return;
                }

                // Legend: index, colour swatch and name, in classification order (ties go to the lower index).
                for (int i = 0; i < set.Count; i++){
                    Biome biome = set.Biomes[i];
                    EditorGUILayout.BeginHorizontal();
                    Rect swatch = GUILayoutUtility.GetRect(14f, 14f, GUILayout.Width(14f));
                    EditorGUI.DrawRect(swatch, biome ? biome.RepresentativeColor : Color.black);
                    if (GUILayout.Button($"{i}: {(biome ? biome.name : "<null>")}", EditorStyles.label))
                        _selectedBiomeIndex = i;
                    EditorGUILayout.EndHorizontal();
                }

                _selectedBiomeIndex = Mathf.Clamp(_selectedBiomeIndex, 0, set.Count - 1);
                Biome selected = set.Biomes[_selectedBiomeIndex];
                EditorGUILayout.Space(4f);
                EditorGUILayout.LabelField($"Editing: {(selected ? selected.name : "<null>")}", EditorStyles.boldLabel);
                if (selected){
                    UnityEditor.Editor.CreateCachedEditor(selected, null, ref _biomeEditor);
                    if (_biomeEditor) _biomeEditor.OnInspectorGUI();
                }
            }
            EditorGUILayout.EndVertical();
        }

        private void DrawViews(){
            if (!_settings){
                EditorGUILayout.HelpBox("Select a VoxelEngineSettings asset.", MessageType.Info);
                return;
            }

            if (!_settings.WorldGen){
                EditorGUILayout.HelpBox("Assign a WorldGenSettings asset to the VoxelEngineSettings to see the views.", MessageType.Info);
                return;
            }

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            {
                EditorGUILayout.BeginHorizontal();
                {
                    _worldOffset = EditorGUILayout.Vector2IntField("World offset (X/Z)", _worldOffset, GUILayout.Width(300f));
                    _resolutionIndex = EditorGUILayout.Popup("Extent", _resolutionIndex, ResolutionLabels, GUILayout.Width(220f));
                    GUILayout.FlexibleSpace();
                    DrawTabs();
                }
                EditorGUILayout.EndHorizontal();

                if (_layoutView) DrawLayoutView();
                else DrawGraphViews();
            }
            EditorGUILayout.EndVertical();
        }

        /// <summary>The two tabs of the window; one of them always shows.</summary>
        private void DrawTabs(){
            _layoutView = GUILayout.Toolbar(_layoutView ? 1 : 0, TabLabels, GUILayout.Width(240f)) == 1;
        }

        /// <summary>Draws a square top view; dragging it pans the framed region.</summary>
        private void DrawView(string title, Texture2D texture, float size){
            EditorGUILayout.BeginVertical();
            {
                EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
                Rect rect = GUILayoutUtility.GetRect(size, size, GUILayout.ExpandWidth(false));
                EditorGUI.DrawRect(rect, new Color(0.1f, 0.1f, 0.1f, 1f));
                if (texture) GUI.DrawTexture(rect, texture, ScaleMode.ScaleToFit, false);
                HandlePanInput(rect);
            }
            EditorGUILayout.EndVertical();
        }

        private void HandlePanInput(Rect viewRect){
            Event e = Event.current;
            if (e == null) return;

            switch (e.type){
                case EventType.MouseDown when e.button == 0 && viewRect.Contains(e.mousePosition):
                    _isDragging = true;
                    _dragStartMouse = e.mousePosition;
                    _dragStartOffset = _worldOffset;
                    e.Use();
                    return;
                case EventType.MouseDrag when _isDragging:{
                    Vector2 delta = e.mousePosition - _dragStartMouse;
                    // One view pixel is one sample; views are drawn at most ViewResolution wide.
                    delta *= ResolutionOptions[_resolutionIndex] / (float)ViewResolution;
                    _worldOffset = _dragStartOffset - new Vector2Int(Mathf.RoundToInt(delta.x), Mathf.RoundToInt(-delta.y));
                    Repaint();
                    e.Use();
                    return;
                }
                case EventType.MouseUp when _isDragging:
                    _isDragging = false;
                    e.Use();
                    break;
            }
        }

        private void ReloadAssets(){
            if (!_settings){
                string[] guids = AssetDatabase.FindAssets("t:VoxelEngineSettings");
                if (guids.Length > 0)
                    _settings = AssetDatabase.LoadAssetAtPath<VoxelEngineSettings>(AssetDatabase.GUIDToAssetPath(guids[0]));
            }

            DestroyEditors();
            RebuildViews();
        }

        #endregion
    }
}
