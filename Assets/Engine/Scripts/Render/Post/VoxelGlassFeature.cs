using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Engine.Scripts.Render.Post{
    /// <summary>
    ///     Draws the voxel glass (the <see cref="LightMode" /> pass of TransparentVoxel.shader) after the skybox and
    ///     before the transparents, so a liquid surface in front blends over it and glass under water stays visible
    ///     from above; drawn after the skybox, the glass blends over the sky.
    ///     The glass writes no depth, so a liquid surface behind it is still drawn; after the transparents the
    ///     <see cref="OverLightMode" /> pass draws the glass again on the pixels a liquid covers (stencil) where the
    ///     glass lies in front of the liquid's surface (depth test), so the liquid does not hide it.
    ///     Before the transparents the <see cref="LiquidDepthLightMode" /> pass writes the liquids' depth, so the
    ///     liquid surface draws only its nearest face per pixel: the culling appends the visible pages in a different
    ///     order every frame, and two liquid faces behind each other would otherwise blend once or twice by that order
    ///     (flicker per partition).
    ///     First of all, right after the skybox, the <see cref="CloudsLightMode" /> pass draws the clouds
    ///     (VoxelClouds.shader). They write their depth where they are opaque enough, so every transparent drawn later
    ///     sorts against them: water under the clouds blends over them (as seen from inside it), water or glass behind
    ///     them is hidden.
    ///     Without this feature in the renderer, glass and clouds are not drawn and liquids seen through liquids
    ///     flicker.
    /// </summary>
    public class VoxelGlassFeature : ScriptableRendererFeature{
        /// <summary>The LightMode tag of the glass pass.</summary>
        public const string LightMode = "VoxelGlass";

        /// <summary>The LightMode tag of the glass pass drawn over the liquids.</summary>
        public const string OverLightMode = "VoxelGlassOver";

        /// <summary>The LightMode tag of the liquids' depth pass.</summary>
        public const string LiquidDepthLightMode = "VoxelLiquidDepth";

        /// <summary>The LightMode tag of the cloud pass.</summary>
        public const string CloudsLightMode = "VoxelClouds";

        private GlassPass _cloudPass;
        private GlassPass _pass;
        private GlassPass _liquidDepthPass;
        private GlassPass _overPass;

        public override void Create(){
            _cloudPass = new GlassPass(CloudsLightMode, "Voxel Clouds", RenderPassEvent.AfterRenderingSkybox, true);
            _pass = new GlassPass(LightMode, "Voxel Glass", RenderPassEvent.AfterRenderingSkybox);
            _liquidDepthPass = new GlassPass(LiquidDepthLightMode, "Voxel Liquid Depth",
                RenderPassEvent.BeforeRenderingTransparents);
            _overPass = new GlassPass(OverLightMode, "Voxel Glass Over Liquids",
                RenderPassEvent.AfterRenderingTransparents);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData){
            renderer.EnqueuePass(_cloudPass); // before the glass at the same event
            renderer.EnqueuePass(_pass);
            renderer.EnqueuePass(_liquidDepthPass);
            renderer.EnqueuePass(_overPass);
        }

        private class GlassPass : ScriptableRenderPass{
            private readonly ShaderTagId _tag;
            private readonly string _name;
            private readonly bool _readsSceneDepth;

            public GlassPass(string lightMode, string name, RenderPassEvent passEvent, bool readsSceneDepth = false){
                _tag = new ShaderTagId(lightMode);
                _name = name;
                _readsSceneDepth = readsSceneDepth;
                renderPassEvent = passEvent;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData){
                UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                UniversalLightData lightData = frameData.Get<UniversalLightData>();
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();

                DrawingSettings drawing = RenderingUtils.CreateDrawingSettings(_tag, renderingData, cameraData,
                    lightData, SortingCriteria.CommonTransparent);
                FilteringSettings filtering = new(RenderQueueRange.all);
                RendererListParams listParams = new(renderingData.cullResults, drawing, filtering);

                using IRasterRenderGraphBuilder builder =
                    renderGraph.AddRasterRenderPass(_name, out PassData data);
                data.List = renderGraph.CreateRendererList(listParams);
                builder.UseRendererList(data.List);
                // the clouds sample the opaque depth copy (_CameraDepthTexture) while writing the depth attachment
                if (_readsSceneDepth && resources.cameraDepthTexture.IsValid())
                    builder.UseTexture(resources.cameraDepthTexture);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture);
                builder.SetRenderFunc((PassData d, RasterGraphContext ctx) => ctx.cmd.DrawRendererList(d.List));
            }

            private class PassData{
                public RendererListHandle List;
            }
        }
    }
}
