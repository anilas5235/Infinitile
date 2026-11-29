using Engine.Scripts.Diagnostics;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UI{
    /// <summary>
    ///     The player's choices from the settings menu (draw distance, frame rate, VSync, texture filtering,
    ///     anisotropic filtering, anti-aliasing), kept in PlayerPrefs between runs. The saved draw distance and texture
    ///     filter are handed to the world before the first scene builds it; the frame cap and the anti-aliasing are
    ///     applied when the HUD starts. A measurement run or a test (<see cref="AutomatedRun" />) ignores them all and
    ///     keeps the shipped values. Nothing here changes a settings asset; MSAA, which only the render pipeline
    ///     asset holds, is put back when the game quits.
    /// </summary>
    public static class GameSettings{
        /// <summary>Draw distances the menu offers, in chunks.</summary>
        public static readonly int[] DrawDistances = { 4, 6, 8, 10, 12, 16 };

        /// <summary>Frame caps the menu offers, in frames per second; 0 is no cap.</summary>
        public static readonly int[] FrameRates = { 60, 90, 120, 300, 0 };

        /// <summary>Texture filters the menu offers, as the player reads them.</summary>
        public static readonly (string Label, VoxelTextureFilterMode Mode)[] TextureFilters ={
            ("Sharp", VoxelTextureFilterMode.SharpTexels),
            ("Smooth", VoxelTextureFilterMode.Trilinear),
            ("Pixel", VoxelTextureFilterMode.Point)
        };

        /// <summary>Anisotropic levels the menu offers; 0 is off. Pixel (point) filtering uses none.</summary>
        public static readonly int[] AnisoLevels = { 0, 4, 8, 16 };

        /// <summary>Screen anti-aliasing modes the menu offers.</summary>
        public enum AntiAliasing{
            Off,
            Fxaa,
            Smaa,
            Taa,
            Msaa4
        }

        /// <summary>Anti-aliasing modes in menu order, with their labels.</summary>
        public static readonly (string Label, AntiAliasing Mode)[] AntiAliasingModes ={
            ("Off", AntiAliasing.Off),
            ("FXAA", AntiAliasing.Fxaa),
            ("SMAA", AntiAliasing.Smaa),
            ("TAA", AntiAliasing.Taa),
            ("MSAA 4x", AntiAliasing.Msaa4)
        };

        private const string DrawDistanceKey = "settings.drawDistance";
        private const string TextureFilterKey = "settings.textureFilter";
        private const string AnisoLevelKey = "settings.anisoLevel";
        private const string AntiAliasingKey = "settings.antiAliasing";

        private static int _shippedMsaa = -1;
        private const string FrameRateKey = "settings.frameRate";
        private const string VSyncKey = "settings.vSync";

        /// <summary>The saved draw distance in chunks; 0 when none is saved (the settings asset's applies).</summary>
        public static int DrawDistance{
            get => PlayerPrefs.GetInt(DrawDistanceKey, 0);
            set{
                PlayerPrefs.SetInt(DrawDistanceKey, value);
                PlayerPrefs.Save();
            }
        }

        /// <summary>The saved frame cap in frames per second; 0 is no cap (the default).</summary>
        public static int FrameRate{
            get => Mathf.Max(PlayerPrefs.GetInt(FrameRateKey, 0), 0);
            set{
                PlayerPrefs.SetInt(FrameRateKey, Mathf.Max(value, 0));
                PlayerPrefs.Save();
            }
        }

        /// <summary>VSync on: the display's refresh rate caps the frames and the frame rate choice is not used.</summary>
        public static bool VSync{
            get => PlayerPrefs.GetInt(VSyncKey, 0) != 0;
            set{
                PlayerPrefs.SetInt(VSyncKey, value ? 1 : 0);
                PlayerPrefs.Save();
            }
        }

        /// <summary>
        ///     The saved texture filter (its mode and anisotropic level, saved together); null when none is saved
        ///     (the settings asset's applies).
        /// </summary>
        public static VoxelTextureFilter? TextureFilter{
            get{
                int mode = PlayerPrefs.GetInt(TextureFilterKey, -1);
                int aniso = PlayerPrefs.GetInt(AnisoLevelKey, -1);
                if (mode < 0 || mode > (int)VoxelTextureFilterMode.SharpTexels || aniso < 0) return null;
                return new VoxelTextureFilter((VoxelTextureFilterMode)mode, Mathf.Clamp(aniso, 0, 16));
            }
            set{
                if (value is{ } filter){
                    PlayerPrefs.SetInt(TextureFilterKey, (int)filter.mode);
                    PlayerPrefs.SetInt(AnisoLevelKey, filter.anisoLevel);
                }
                else{
                    PlayerPrefs.DeleteKey(TextureFilterKey);
                    PlayerPrefs.DeleteKey(AnisoLevelKey);
                }

                PlayerPrefs.Save();
            }
        }

        /// <summary>The saved anti-aliasing; null when none is saved (the camera's own applies).</summary>
        public static AntiAliasing? SavedAntiAliasing{
            get{
                int mode = PlayerPrefs.GetInt(AntiAliasingKey, -1);
                return mode >= 0 && mode <= (int)AntiAliasing.Msaa4 ? (AntiAliasing)mode : null;
            }
            set{
                if (value is{ } mode) PlayerPrefs.SetInt(AntiAliasingKey, (int)mode);
                else PlayerPrefs.DeleteKey(AntiAliasingKey);
                PlayerPrefs.Save();
            }
        }

        /// <summary>The texture filter the running world uses; null before its registry is finalized.</summary>
        public static VoxelTextureFilter? CurrentTextureFilter{
            get{
                VoxelRegistry registry = DataImporter.Instance ? DataImporter.Instance.VoxelRegistry : null;
                return registry is{ IsFinalized: true } ? registry.TextureFilter : null;
            }
        }

        /// <summary>Saves <paramref name="filter" /> and switches the running world to it at once.</summary>
        public static void ChangeTextureFilter(VoxelTextureFilter filter){
            TextureFilter = filter;
            if (DataImporter.Instance) DataImporter.Instance.ChangeTextureFilter(filter);
            else DataImporter.RequestedTextureFilter = filter;
        }

        /// <summary>The anti-aliasing <paramref name="cam" /> draws with now (MSAA from the render pipeline asset).</summary>
        public static AntiAliasing CurrentAntiAliasing(Camera cam){
            if (!cam) return AntiAliasing.Off;
            if (cam.allowMSAA && GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset asset &&
                asset.msaaSampleCount > 1) return AntiAliasing.Msaa4;
            if (!cam.TryGetComponent(out UniversalAdditionalCameraData data)) return AntiAliasing.Off;
            return data.antialiasing switch{
                AntialiasingMode.FastApproximateAntialiasing => AntiAliasing.Fxaa,
                AntialiasingMode.SubpixelMorphologicalAntiAliasing => AntiAliasing.Smaa,
                AntialiasingMode.TemporalAntiAliasing => AntiAliasing.Taa,
                _ => AntiAliasing.Off
            };
        }

        /// <summary>Saves <paramref name="mode" /> and applies it to <paramref name="cam" /> at once.</summary>
        public static void ChangeAntiAliasing(Camera cam, AntiAliasing mode){
            SavedAntiAliasing = mode;
            ApplyAntiAliasing(cam, mode);
        }

        /// <summary>
        ///     Sets the camera's post-process anti-aliasing (high quality) and MSAA. MSAA lives on the render pipeline
        ///     asset only: the shipped sample count is remembered and put back when the game quits (in the Editor:
        ///     when Play mode ends), so the asset is never saved with the player's choice.
        /// </summary>
        public static void ApplyAntiAliasing(Camera cam, AntiAliasing mode){
            if (!cam) return;
            if (cam.TryGetComponent(out UniversalAdditionalCameraData data)){
                data.antialiasing = mode switch{
                    AntiAliasing.Fxaa => AntialiasingMode.FastApproximateAntialiasing,
                    AntiAliasing.Smaa => AntialiasingMode.SubpixelMorphologicalAntiAliasing,
                    AntiAliasing.Taa => AntialiasingMode.TemporalAntiAliasing,
                    _ => AntialiasingMode.None
                };
                data.antialiasingQuality = AntialiasingQuality.High;
            }

            int samples = mode == AntiAliasing.Msaa4 ? 4 : 1;
            cam.allowMSAA = samples > 1;
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset asset ||
                asset.msaaSampleCount == samples) return;
            if (_shippedMsaa < 0){
                _shippedMsaa = asset.msaaSampleCount;
                Application.quitting += RestoreShippedMsaa;
            }

            asset.msaaSampleCount = samples;
        }

        private static void RestoreShippedMsaa(){
            Application.quitting -= RestoreShippedMsaa;
            if (_shippedMsaa > 0 && GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset asset)
                asset.msaaSampleCount = _shippedMsaa;
            _shippedMsaa = -1;
        }

        /// <summary>The saved anti-aliasing on the main camera at start, unless a measurement run or a test runs.</summary>
        public static void ApplyAntiAliasingAtStart(){
            if (AutomatedRun.Active || SavedAntiAliasing is not{ } mode) return;
            ApplyAntiAliasing(Camera.main, mode);
        }

        /// <summary>Applies the saved frame cap and VSync. The engine's main-thread budget follows the cap by itself.</summary>
        public static void ApplyFrameCap(){
            QualitySettings.vSyncCount = VSync ? 1 : 0;
            Application.targetFrameRate = VSync || FrameRate <= 0 ? -1 : FrameRate;
        }

        /// <summary>The frame cap at start, unless a measurement run or a test drives the engine.</summary>
        public static void ApplyFrameCapAtStart(){
            if (!AutomatedRun.Active) ApplyFrameCap();
        }

        /// <summary>
        ///     Before the first scene loads: the world builds itself with the saved draw distance and texture filter.
        ///     The world and the importer skip them in a measurement run or a test, which may only say so later.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void HandSavedDrawDistanceToWorld(){
            int drawDistance = DrawDistance;
            if (drawDistance >= VoxelWorld.MinDrawDistance && drawDistance <= VoxelWorld.MaxDrawDistance)
                VoxelWorld.RequestedDrawDistance = drawDistance;
            if (TextureFilter is{ } filter) DataImporter.RequestedTextureFilter = filter; // the importer skips it in a run
        }
    }
}
