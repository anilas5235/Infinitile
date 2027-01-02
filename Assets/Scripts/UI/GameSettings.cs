using System.Collections.Generic;
using Engine.Scripts.Diagnostics;
using Engine.Scripts.Render;
using Engine.Scripts.Settings;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace UI{
    /// <summary>
    ///     The player's choices from the settings menu (draw distance, frame rate, VSync, textures, anti-aliasing, wind),
    ///     kept in PlayerPrefs between runs. The saved draw distance and texture mode are handed to the world before
    ///     the first scene builds it; the frame cap, the anti-aliasing and the wind are applied when the HUD or the title starts. A
    ///     measurement run or a test (<see cref="AutomatedRun" />) ignores them all, keeps the shipped values and saves nothing.
    ///     Nothing here changes a settings asset: the anisotropic level stays the settings asset's, and the
    ///     anti-aliasing is the camera's post-process mode only, without MSAA (DEC-370).
    /// </summary>
    public static class GameSettings{
        /// <summary>Draw distances the menu offers, in chunks.</summary>
        public static readonly int[] DrawDistances = { 4, 6, 8, 10, 12, 16 };

        /// <summary>Frame caps the menu offers, in frames per second; 0 is no cap.</summary>
        public static readonly int[] FrameRates = { 60, 90, 120, 300, 0 };

        /// <summary>No cap.</summary>
        public const int DefaultFrameRate = 0;

        /// <summary>
        ///     Texture modes the menu offers, as the player reads them. Trilinear without the sharp texel lookup stays
        ///     an engine mode for the settings asset, not a player choice.
        /// </summary>
        public static readonly (string Label, VoxelTextureFilterMode Mode)[] TextureModes ={
            ("Sharp", VoxelTextureFilterMode.SharpTexels),
            ("Pixel", VoxelTextureFilterMode.Point)
        };

        /// <summary>
        ///     Screen anti-aliasing modes the menu offers. They are saved as ints: 3 (TAA) and 4 (MSAA 4x), which
        ///     older builds offered, read as nothing saved.
        /// </summary>
        public enum AntiAliasing{
            Off = 0,
            Fxaa = 1,
            Smaa = 2
        }

        /// <summary>Anti-aliasing modes in menu order, with their labels.</summary>
        public static readonly (string Label, AntiAliasing Mode)[] AntiAliasingModes ={
            ("Off", AntiAliasing.Off),
            ("FXAA", AntiAliasing.Fxaa),
            ("SMAA", AntiAliasing.Smaa)
        };

        private const string DrawDistanceKey = "settings.drawDistance";
        private const string FrameRateKey = "settings.frameRate";
        private const string VSyncKey = "settings.vSync";
        private const string TextureModeKey = "settings.textureFilter";
        private const string AntiAliasingKey = "settings.antiAliasing";
        private const string WindKey = "settings.wind";

        /// <summary>The anisotropic level older builds saved; the level is the settings asset's now, so it is deleted.</summary>
        private const string ObsoleteAnisoLevelKey = "settings.anisoLevel";

        /// <summary>
        ///     The engine's settings as shipped, set by a menu that shows the settings while there is no world; what is picked
        ///     then counts for the next world.
        /// </summary>
        public static VoxelEngineSettings WithoutWorld{ get; set; }

        private static VoxelEngineSettings Shipped => VoxelWorld.Instance ? VoxelWorld.Instance.Settings : WithoutWorld;

        private static AntiAliasing? _sceneAntiAliasing; // null until a choice replaces it
        private static readonly Dictionary<string, int> _picked = new(); // since the start of the program

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ForgetLastSession(){
            _sceneAntiAliasing = null;
            WithoutWorld = null;
            ForgetPicks();
        }

        /// <summary>A run starts with the shipped values again.</summary>
        internal static void ForgetPicks() => _picked.Clear();

        /// <summary>What is saved; in a measurement run or a test only what was picked in it, so that nothing of the player counts.</summary>
        private static int Read(string key, int without) => AutomatedRun.Active ? _picked.GetValueOrDefault(key, without) : PlayerPrefs.GetInt(key, without);

        /// <summary>Saves a choice, null for none; a run keeps it to itself, as it may be ended before it could put the player's back.</summary>
        private static void Keep(string key, int? value){
            if (value is{ } kept) _picked[key] = kept;
            else _picked.Remove(key);
            if (AutomatedRun.Active) return;
            if (value is{ } saved) PlayerPrefs.SetInt(key, saved);
            else PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }

        /// <summary>The saved draw distance in chunks; 0 when none is saved (the settings asset's applies).</summary>
        public static int DrawDistance{
            get => Read(DrawDistanceKey, 0);
            set => Keep(DrawDistanceKey, value);
        }

        /// <summary>The draw distance of the running world, else the one the next world gets.</summary>
        public static int CurrentDrawDistance{
            get{
                if (VoxelWorld.Instance) return VoxelWorld.Instance.DrawDistance;
                int saved = DrawDistance;
                return saved >= VoxelWorld.MinDrawDistance && saved <= VoxelWorld.MaxDrawDistance ? VoxelWorld.LargestDrawDistance(saved) : DefaultDrawDistance;
            }
        }

        /// <summary>The settings asset's draw distance, as far as the graphics card holds it; 0 when there are no settings.</summary>
        public static int DefaultDrawDistance => Shipped ? VoxelWorld.LargestDrawDistance(Shipped.Chunk.DrawDistance) : 0;

        /// <summary>Saves the draw distance and gives it to the next world.</summary>
        public static void ChangeNextDrawDistance(int distance){
            DrawDistance = distance;
            VoxelWorld.RequestedDrawDistance = distance;
        }

        /// <summary>The saved frame cap in frames per second; 0 is no cap.</summary>
        public static int FrameRate{
            get => Mathf.Max(Read(FrameRateKey, DefaultFrameRate), 0);
            set => Keep(FrameRateKey, Mathf.Max(value, 0));
        }

        /// <summary>VSync on: the display's refresh rate caps the frames and the frame rate choice is not used.</summary>
        public static bool VSync{
            get => Read(VSyncKey, 0) != 0;
            set => Keep(VSyncKey, value ? 1 : 0);
        }

        /// <summary>
        ///     The saved texture mode; null when none is saved (the settings asset's applies) or when the saved value
        ///     is not one the menu offers (Smooth, which older builds offered, reads as nothing saved).
        /// </summary>
        public static VoxelTextureFilterMode? TextureMode{
            get{
                int saved = Read(TextureModeKey, -1);
                foreach ((string _, VoxelTextureFilterMode mode) in TextureModes)
                    if ((int)mode == saved) return mode;
                return null;
            }
            set => Keep(TextureModeKey, (int?)value);
        }

        /// <summary>
        ///     The saved anti-aliasing; null when none is saved (the camera's own applies) or when the saved value is
        ///     not one the menu offers.
        /// </summary>
        public static AntiAliasing? SavedAntiAliasing{
            get{
                int saved = Read(AntiAliasingKey, -1);
                foreach ((string _, AntiAliasing mode) in AntiAliasingModes)
                    if ((int)mode == saved) return mode;
                return null;
            }
            set => Keep(AntiAliasingKey, (int?)value);
        }

        /// <summary>Whether plants and leaves sway in the wind; on until the player switches it off.</summary>
        public static bool Wind{
            get => Read(WindKey, 1) != 0;
            private set => Keep(WindKey, value ? 1 : 0);
        }

        /// <summary>Saves the wind choice and switches the running world to it at once.</summary>
        public static void ChangeWind(bool on){
            Wind = on;
            VoxelWind.On = on;
        }

        /// <summary>The saved wind choice at start, unless a measurement run or a test runs.</summary>
        public static void ApplyWindAtStart(){
            if (!AutomatedRun.Active) VoxelWind.On = Wind;
        }

        /// <summary>The texture mode the running world uses, null before its registry is finalized; without a world that of the next one.</summary>
        public static VoxelTextureFilterMode? CurrentTextureMode{
            get{
                if (!VoxelWorld.Instance && WithoutWorld) return TextureMode ?? DefaultTextureMode;
                VoxelRegistry registry = DataImporter.Instance ? DataImporter.Instance.VoxelRegistry : null;
                return registry is{ IsFinalized: true } ? registry.TextureFilter.mode : null;
            }
        }

        /// <summary>The settings asset's texture mode.</summary>
        public static VoxelTextureFilterMode DefaultTextureMode => Shipped.Renderer.textureFilter.mode;

        /// <summary>Saves <paramref name="mode" /> and switches the running world to it at once.</summary>
        public static void ChangeTextureMode(VoxelTextureFilterMode mode){
            TextureMode = mode;
            if (DataImporter.Instance) DataImporter.Instance.ChangeTextureFilterMode(mode);
            else DataImporter.RequestedTextureFilterMode = mode;
        }

        /// <summary>The post-process anti-aliasing <paramref name="cam" /> draws with now; Off for any other mode.</summary>
        public static AntiAliasing CurrentAntiAliasing(Camera cam){
            if (!cam || !cam.TryGetComponent(out UniversalAdditionalCameraData data)) return AntiAliasing.Off;
            return data.antialiasing switch{
                AntialiasingMode.FastApproximateAntialiasing => AntiAliasing.Fxaa,
                AntialiasingMode.SubpixelMorphologicalAntiAliasing => AntiAliasing.Smaa,
                _ => AntiAliasing.Off
            };
        }

        /// <summary>The anti-aliasing the main camera has in the scene, before a choice of the player.</summary>
        public static AntiAliasing DefaultAntiAliasing => _sceneAntiAliasing ?? CurrentAntiAliasing(Camera.main);

        /// <summary>Saves <paramref name="mode" /> and applies it to <paramref name="cam" /> at once.</summary>
        public static void ChangeAntiAliasing(Camera cam, AntiAliasing mode){
            SavedAntiAliasing = mode;
            ApplyAntiAliasing(cam, mode);
        }

        /// <summary>
        ///     Sets the camera's post-process anti-aliasing (high quality). MSAA stays off for the camera; the render
        ///     pipeline asset keeps its own sample count.
        /// </summary>
        public static void ApplyAntiAliasing(Camera cam, AntiAliasing mode){
            if (!cam) return;
            cam.allowMSAA = false;
            if (!cam.TryGetComponent(out UniversalAdditionalCameraData data)) return;
            _sceneAntiAliasing ??= CurrentAntiAliasing(cam);
            data.antialiasing = mode switch{
                AntiAliasing.Fxaa => AntialiasingMode.FastApproximateAntialiasing,
                AntiAliasing.Smaa => AntialiasingMode.SubpixelMorphologicalAntiAliasing,
                _ => AntialiasingMode.None
            };
            data.antialiasingQuality = AntialiasingQuality.High;
        }

        /// <summary>The saved anti-aliasing on the main camera at start, unless a measurement run or a test runs.</summary>
        public static void ApplyAntiAliasingAtStart(){
            if (AutomatedRun.Active || SavedAntiAliasing is not{ } mode) return;
            ApplyAntiAliasing(Camera.main, mode);
        }

        /// <summary>Frames per second of a menu without a world behind it, at most.</summary>
        private const int MenuFrameRate = 60;

        /// <summary>Applies the saved frame cap and VSync. The engine's main-thread budget follows the cap by itself.</summary>
        public static void ApplyFrameCap(){
            QualitySettings.vSyncCount = VSync ? 1 : 0;
            int rate = VSync || FrameRate <= 0 ? -1 : FrameRate;
            Application.targetFrameRate = WithoutWorld && !VSync ? MenuFrameRate : rate;
        }

        /// <summary>What the player picked, when a scene with a menu starts; nothing in a measurement run or a test.</summary>
        public static void ApplyAtStart(){
            ApplyFrameCapAtStart();
            ApplyAntiAliasingAtStart();
            ApplyWindAtStart();
            ViewSettings.ApplyAtStart();
        }

        /// <summary>The frame cap at start, unless a measurement run or a test drives the engine.</summary>
        public static void ApplyFrameCapAtStart(){
            if (!AutomatedRun.Active) ApplyFrameCap();
        }

        /// <summary>
        ///     Before the first scene loads: drops the saved video values the menu no longer offers, then the world
        ///     builds itself with the saved draw distance and texture mode. The world and the importer skip them in a
        ///     measurement run or a test, which may only say so later.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void HandSavedSettingsToWorld(){
            DropObsoleteVideoValues();
            int drawDistance = DrawDistance;
            if (drawDistance >= VoxelWorld.MinDrawDistance && drawDistance <= VoxelWorld.MaxDrawDistance)
                VoxelWorld.RequestedDrawDistance = drawDistance;
            if (TextureMode is{ } mode) DataImporter.RequestedTextureFilterMode = mode; // the importer skips it in a run
        }

        /// <summary>
        ///     Deletes what older builds saved that the menu no longer offers: the anisotropic level, Smooth textures, TAA
        ///     and MSAA 4x. The shipped values then apply.
        /// </summary>
        private static void DropObsoleteVideoValues(){
            if (AutomatedRun.Active) return;
            bool changed = false;
            if (PlayerPrefs.HasKey(ObsoleteAnisoLevelKey)){
                PlayerPrefs.DeleteKey(ObsoleteAnisoLevelKey);
                changed = true;
            }

            if (PlayerPrefs.HasKey(TextureModeKey) && TextureMode == null){
                PlayerPrefs.DeleteKey(TextureModeKey);
                changed = true;
            }

            if (PlayerPrefs.HasKey(AntiAliasingKey) && SavedAntiAliasing == null){
                PlayerPrefs.DeleteKey(AntiAliasingKey);
                changed = true;
            }

            if (changed) PlayerPrefs.Save();
        }
    }
}
