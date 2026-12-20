using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Engine.Scripts.Render.Post{
    /// <summary>
    ///     Full-screen distance fog for liquids, drawn after transparents and before URP post-processing.
    ///     <see cref="VoxelPostProcessHandler" /> sets the static fog state per liquid.
    ///     The fog is lit by the sky like an open voxel, so it follows day and night.
    /// </summary>
    public class UnderwaterFogFeature : ScriptableRendererFeature{
        /// <summary>
        ///     Draws the fog while true.
        /// </summary>
        public static bool Enabled;

        /// <summary>
        ///     Fog color before the sky lighting, as authored (sRGB, like the asset's <c>fogColor</c>).
        /// </summary>
        public static Color FogColor;

        /// <summary>
        ///     <see cref="FogColor" /> in linear light, as the shaders take it: the fog pass's <c>_UnderwaterFogColor</c>
        ///     and the surface's <c>_VoxelLiquidFogColor</c> (the mirror and the window's glow) get the same colour.
        /// </summary>
        public static Vector4 FogColorLinear{
            get{
                Color linear = FogColor.linear;
                return new Vector4(linear.r, linear.g, linear.b, FogColor.a);
            }
        }

        /// <summary>
        ///     Exp² fog density per block.
        /// </summary>
        public static float FogDensity;

        /// <summary>
        ///     Minimum fog brightness (0-1) regardless of the sky, for liquids that emit light such as lava.
        /// </summary>
        public static float SelfIllumination;

        /// <summary>
        ///     Fraction of the fog's light lost per block below <see cref="SurfaceHeight" /> (exponential).
        /// </summary>
        public static float DepthDarkening;

        /// <summary>
        ///     World height of the liquid's surface above the camera, for the depth darkening.
        /// </summary>
        public static float SurfaceHeight;

        /// <summary>
        ///     How much the scene behind the fog takes on the fog colour's hue and the depth darkening (0-1).
        /// </summary>
        public static float SceneTint;

        /// <summary>
        ///     Light lost per block of path through the liquid: x = by every channel, y = extra by the channels the fog
        ///     colour lacks (<see cref="LossPerChannel" />). Zero = no loss.
        /// </summary>
        public static Vector2 LightLoss;

        /// <summary>Most a channel can lack, as −ln of its fraction of the colour's brightest channel.</summary>
        private const float MaxLack = 4f;

        /// <summary>
        ///     Light lost per block of path by each channel for a liquid of this colour (rgb); w = 1 when any is lost.
        ///     A channel at a fraction f of the brightest loses <c>base + strength × −ln f</c>.
        /// </summary>
        public static Vector4 LossPerChannel(Color color, Vector2 loss){
            if (loss.x <= 0f && loss.y <= 0f) return Vector4.zero;
            float max = Mathf.Max(color.r, Mathf.Max(color.g, Mathf.Max(color.b, 1e-4f)));
            return new Vector4(Channel(color.r), Channel(color.g), Channel(color.b), 1f);

            float Channel(float c){
                return loss.x + loss.y * Mathf.Min(-Mathf.Log(Mathf.Max(c / max, 1e-6f)), MaxLack);
            }
        }

        /// <summary>Sway of the picture in screen uv (0 = off).</summary>
        public static float Wobble;

        /// <summary>Darkening of the screen's corners (0 = off).</summary>
        public static float Vignette;

        /// <summary>Veil of the fog's colour over near blocks, 0 to 1, full from about 6 blocks (0 = off).</summary>
        public static float NearHaze;

        [SerializeField] private Shader shader;

        private Material _material;
        private FogPass _pass;

        public override void Create(){
            if (!shader) shader = Shader.Find("Hidden/Engine/UnderwaterFog");
            if (!shader) return;

            // URP calls Create again from OnEnable and OnValidate; reuse the material instead of leaking one per call
            if (!_material || _material.shader != shader){
                CoreUtils.Destroy(_material);
                _material = CoreUtils.CreateEngineMaterial(shader);
            }

            _pass = new FogPass(_material);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData){
            if (_pass == null || !Enabled) return;
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing){
            CoreUtils.Destroy(_material);
        }

        private class FogPass : ScriptableRenderPass{
            private static readonly int FogColorId = Shader.PropertyToID("_UnderwaterFogColor");
            private static readonly int FogDensityId = Shader.PropertyToID("_UnderwaterFogDensity");
            private static readonly int FogEmissionId = Shader.PropertyToID("_UnderwaterFogEmission");
            private static readonly int FogDepthId = Shader.PropertyToID("_UnderwaterFogDepth");
            private static readonly int FogSurfaceId = Shader.PropertyToID("_UnderwaterFogSurface");
            private static readonly int LightLossId = Shader.PropertyToID("_UnderwaterLightLoss");
            private static readonly int ExtrasId = Shader.PropertyToID("_UnderwaterExtras");

            private readonly Material _material;

            public FogPass(Material material){
                _material = material;
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                requiresIntermediateTexture = true;
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData){
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                // Only the player's view is inside the liquid; scene view and previews stay clear.
                // An overlay camera draws on top of the base camera's fogged image.
                if (cameraData.cameraType != CameraType.Game || cameraData.renderType == CameraRenderType.Overlay ||
                    resources.isActiveTargetBackBuffer) return;

                // A vector, not SetColor: the shader declares no colour property, so SetColor would pass the sRGB
                // numbers unconverted
                _material.SetVector(FogColorId, FogColorLinear);
                _material.SetFloat(FogDensityId, FogDensity);
                _material.SetFloat(FogEmissionId, SelfIllumination);
                _material.SetVector(FogSurfaceId, new Vector4(SurfaceHeight, DepthDarkening, SceneTint));
                _material.SetVector(LightLossId,
                    VoxelPostProcessHandler.PlainLook ? Vector4.zero : LossPerChannel(FogColor, LightLoss));
                _material.SetVector(ExtrasId, new Vector4(Wobble, Vignette, 0f,
                    VoxelPostProcessHandler.PlainLook ? 0f : NearHaze));

                TextureHandle source = resources.activeColorTexture;
                TextureDesc desc = renderGraph.GetTextureDesc(source);
                desc.name = "_UnderwaterFogTarget";
                desc.clearBuffer = false;
                TextureHandle destination = renderGraph.CreateTexture(desc);

                // The depth attachment also holds the liquid's faces (transparents write depth), so the fog covers
                // only the way through the liquid; the depth texture (opaques only) is the fallback under MSAA.
                TextureHandle depth = resources.activeDepthTexture;
                if (!depth.IsValid() || renderGraph.GetTextureDesc(depth).msaaSamples != MSAASamples.None)
                    depth = resources.cameraDepthTexture;

                using (IRasterRenderGraphBuilder builder =
                       renderGraph.AddRasterRenderPass("Underwater Fog", out PassData data)){
                    data.Source = source;
                    data.Depth = depth;
                    data.Material = _material;
                    builder.UseTexture(source);
                    builder.UseTexture(depth);
                    builder.SetRenderAttachment(destination, 0);
                    builder.SetRenderFunc((PassData d, RasterGraphContext ctx) => {
                        d.Material.SetTexture(FogDepthId, (RTHandle)d.Depth);
                        Blitter.BlitTexture(ctx.cmd, d.Source, new Vector4(1, 1, 0, 0), d.Material, 0);
                    });
                }

                resources.cameraColor = destination;
            }

            private class PassData{
                public TextureHandle Depth;
                public Material Material;
                public TextureHandle Source;
            }
        }
    }
}
