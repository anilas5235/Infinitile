using Engine.Scripts.Diagnostics;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UI{
    /// <summary>
    ///     TEMPORARY comparison of texture filtering and screen anti-aliasing for the owner's pick (2026-11-28). F6 cycles
    ///     the voxel texture lookup, F7 the camera's anti-aliasing; the choice shows for a few seconds at the top of the
    ///     screen. Leaving play mode puts the render pipeline asset's MSAA back. Removed once a pick is built.
    /// </summary>
    public class AntiAliasingCompare : MonoBehaviour{
        private static readonly (string Name, VoxelTextureFilter Filter)[] TexturePresets ={
            ("A  Point (today)", new VoxelTextureFilter(VoxelTextureFilterMode.Point, 0)),
            ("B  Trilinear + aniso 16x", new VoxelTextureFilter(VoxelTextureFilterMode.Trilinear, 16)),
            ("C  Sharp texels + trilinear + aniso 16x", new VoxelTextureFilter(VoxelTextureFilterMode.SharpTexels, 16)),
            ("D  Sharp texels + trilinear, aniso off", new VoxelTextureFilter(VoxelTextureFilterMode.SharpTexels, 0))
        };

        private static readonly (string Name, AntialiasingMode Mode, int Msaa)[] ScreenPresets ={
            ("1  FXAA (today)", AntialiasingMode.FastApproximateAntialiasing, 1),
            ("2  Off", AntialiasingMode.None, 1),
            ("3  SMAA high", AntialiasingMode.SubpixelMorphologicalAntiAliasing, 1),
            ("4  TAA high", AntialiasingMode.TemporalAntiAliasing, 1),
            ("5  MSAA 4x", AntialiasingMode.None, 4),
            ("6  MSAA 4x + SMAA high", AntialiasingMode.SubpixelMorphologicalAntiAliasing, 4)
        };

        private const float LabelSeconds = 4f;

        private int _texture, _screen;
        private int _savedMsaa = -1;
        private float _labelUntil;
        private bool _applied;
        private GUIStyle _style;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Create(){
            if (AutomatedRun.Active || FindAnyObjectByType<AntiAliasingCompare>()) return;
            GameObject go = new("AntiAliasingCompare"){ hideFlags = HideFlags.DontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<AntiAliasingCompare>();
        }

        private void Update(){
            if (AutomatedRun.Active) return;
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null) return;

            bool changed = false;
            if (keyboard.f6Key.wasPressedThisFrame){
                _texture = (_texture + 1) % TexturePresets.Length;
                changed = true;
            }

            if (keyboard.f7Key.wasPressedThisFrame){
                _screen = (_screen + 1) % ScreenPresets.Length;
                changed = true;
            }

            if (!changed && _applied) return;
            if (Apply() && changed){
                _labelUntil = Time.unscaledTime + LabelSeconds;
                Debug.Log($"[AA compare] Texture: {TexturePresets[_texture].Name} | Screen: {ScreenPresets[_screen].Name}");
            }
        }

        private bool Apply(){
            VoxelRegistry registry = DataImporter.Instance ? DataImporter.Instance.VoxelRegistry : null;
            Camera cam = Camera.main;
            if (registry == null || !registry.TintMaskArray || !cam) return false; // set once finalized

            registry.SetTextureFilter(TexturePresets[_texture].Filter);

            (string _, AntialiasingMode mode, int msaa) = ScreenPresets[_screen];
            if (cam.TryGetComponent(out UniversalAdditionalCameraData data)){
                data.antialiasing = mode;
                data.antialiasingQuality = AntialiasingQuality.High;
            }

            cam.allowMSAA = msaa > 1;
            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset asset){
                if (_savedMsaa < 0) _savedMsaa = asset.msaaSampleCount;
                asset.msaaSampleCount = msaa;
            }

            _applied = true;
            return true;
        }

        private void OnDestroy(){
            if (_savedMsaa > 0 && GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset asset)
                asset.msaaSampleCount = _savedMsaa;
        }

        private void OnGUI(){
            if (Time.unscaledTime > _labelUntil) return;
            _style ??= new GUIStyle(GUI.skin.box){ fontSize = 22, alignment = TextAnchor.MiddleCenter };
            string text = $"Texture: {TexturePresets[_texture].Name}\nScreen: {ScreenPresets[_screen].Name}";
            GUI.Box(new Rect(Screen.width * 0.5f - 320f, 16f, 640f, 72f), text, _style);
        }
    }
}
