using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Engine.Scripts.VoxelConfig.Data.Voxel{
    /// <summary>
    ///     ScriptableObject that describes a single voxel type, including textures, mesh layer, collision, and optional
    ///     post-processing data.
    /// </summary>
    [CreateAssetMenu(fileName = "Voxel", menuName = "Infinitile/Voxel/VoxelDefinition")]
    public class Voxel : ScriptableObject{
        /// <summary>
        ///     Defines how textures are assigned to voxel faces.
        /// </summary>
        public enum VoxelTexMode{
            /// <summary>
            ///     One texture is used for all faces.
            /// </summary>
            AllSame,

            /// <summary>
            ///     Separate textures for top and bottom, and one shared texture for all side faces.
            /// </summary>
            TopBottomSides,

            /// <summary>
            ///     All six directions can have unique textures.
            /// </summary>
            SixSidesUnique
        }

        public VoxelDataPackage package;

        [SerializeField] private VoxelTexMode textureMode = VoxelTexMode.AllSame;

        /// <summary>
        ///     Mesh layer used when rendering this voxel instance.
        /// </summary>
        public MeshLayer meshLayer;

        /// <summary>The kind of block, for the inventory's category chips and its sort (set on every voxel).</summary>
        [Tooltip("The kind of block: the inventory's category chips and its sort by kind")]
        public VoxelCategory category;

        /// <summary>What the voxel is to the plants on top of it (soil, sand, rock); <see cref="PlantGround" /> resolves Auto.</summary>
        [Tooltip("Ground for plants: soil carries trees and plants, sand desert plants, rock only rocks; Auto = rock if solid")]
        public VoxelPlantGround plantGround;

        /// <summary>The plant ground with <see cref="VoxelPlantGround.Auto" /> resolved: rock for a solid voxel with collision.</summary>
        public VoxelPlantGround PlantGround => plantGround != VoxelPlantGround.Auto ? plantGround :
            collision && WorldGen.Flora.FloraVoxelClass.Of(meshLayer, collision) == WorldGen.Flora.FloraVoxelClass.Solid ? VoxelPlantGround.Rock : VoxelPlantGround.None;

        /// <summary>
        ///     If true, all faces are always rendered even when hidden by neighbors.
        /// </summary>
        public bool alwaysRenderAllFaces;

        /// <summary>
        ///     Draws the voxel with a hard alpha edge (each pixel either drawn or not) in the cut-out pass with the
        ///     opaque blocks, instead of blending it. Only for the transparent layer; two such full cubes share one face.
        /// </summary>
        [Tooltip("Hard alpha edge, drawn with the opaque blocks (leaves); transparent layer only")]
        public bool alphaCutout;

        /// <summary>
        ///     Shifts the voxel's always-drawn quads inside the block by a hash of the block's column (see
        ///     <see cref="VoxelRandomOffset" />). The shift is stable across reloads and rebuilds, and the blocks of one
        ///     column share it. For small plants, so a field of them does not stand on the block grid.
        /// </summary>
        [Tooltip("Shift the plant inside its block by a fixed random amount per column (small plants)")]
        public VoxelRandomOffset randomOffset;

        /// <summary>
        ///     Depth (blocks of scene behind the surface) over which a liquid's alpha rises from the surface alpha to
        ///     <see cref="VoxelLiquidSurface.depthAlpha" />, so deep liquid reads darker; zero or negative disables it.
        /// </summary>
        [Tooltip("Blocks behind the surface over which the alpha rises to the liquid's depth alpha; <= 0 disables it")]
        public float depthFadeDistance = -1f;

        /// <summary>Scale of the texture alpha (see-through water); 1 keeps the texture alpha.</summary>
        [Tooltip("Scale of the texture alpha at the surface")]
        [Range(0f, 1f)] public float surfaceAlpha = 1f;

        /// <summary>
        ///     Look of a liquid surface (tint, biome tint, scrolling pattern, depth alpha); only read for liquids of
        ///     the transparent layer.
        /// </summary>
        public VoxelLiquidSurface liquidSurface = new();

        /// <summary>
        ///     Colours the voxel by the biome's grass or plant colour (DEC-122): its textures are grey and the shader
        ///     multiplies the blended biome colour onto them. The top face is tinted whole, the bottom face of a
        ///     top/bottom/sides or six-sided voxel not at all, and every other face through <see cref="biomeTintMask" />
        ///     when set, else whole.
        /// </summary>
        [Tooltip("Colour by the biome's grass or plant colour; the textures are grey")]
        public VoxelBiomeTint biomeTint;

        /// <summary>
        ///     The tinted part of the side faces (grass band over dirt): the alpha says where the side is tinted, the
        ///     colour is the side's grey there, so a block icon draws it tinted over the side. Null tints the side
        ///     whole.
        /// </summary>
        [Tooltip("Side overlay: alpha = tinted part of the side faces (the grass band); empty tints the whole side")]
        public Texture2D biomeTintMask;

        [Range(0, 255)] public int glow;

        /// <summary>
        ///     Light lost per step into this voxel, 0–15 (air and glass 0: clear, a step costs 1 and sky light falls
        ///     through whole; water 1; leaves 2; 15 = opaque, the default for solid blocks). Opaque voxels hold no light
        ///     unless they emit.
        /// </summary>
        [Tooltip("Light lost per step into it (at least 1), 0 = clear (sky light falls through whole), 15 = opaque")]
        [Range(0, VoxelLightLimits.MaxLevel)] public int lightAttenuation = VoxelLightLimits.MaxLevel;

        /// <summary>
        ///     Sky light falling straight down through this voxel loses its attenuation only every this many voxels, so
        ///     it fades that many times slower downward (water, leaves); 1 = every voxel. Light going sideways or up, and
        ///     block light, keep the full loss. Voxels with the same attenuation must share the rate.
        /// </summary>
        [Tooltip("Sky light falling straight down loses the attenuation only every N voxels (1 = every voxel)")]
        [Range(1, VoxelLightLimits.MaxLevel)] public int skyFallRate = 1;

        /// <summary>
        ///     Emitted block light per channel (R, G, B), 0–15 each, e.g. lava (15, 9, 3). Independent of
        ///     <see cref="glow" />, which stays a render effect.
        /// </summary>
        [Tooltip("Emitted block light (R, G, B), 0-15 per channel")]
        public Vector3Int lightEmission;

        /// <summary>
        ///     The liquid this voxel can stand in (water): it gets in-liquid variants, ids appended after the turned
        ///     variants, one per orientation. An in-liquid variant is drawn inside the liquid and counts as it for the
        ///     liquid's faces and surface, the light and the underwater fog; breaking it leaves the liquid. Empty for a
        ///     voxel that never stands in a liquid.
        /// </summary>
        [Tooltip("The liquid it can stand in (water): adds in-liquid variants; empty for none")]
        public Voxel inLiquid;

        /// <summary>
        ///     Exists only inside <see cref="inLiquid" /> (water plants): the player places it only into that liquid,
        ///     and the generator writes its in-liquid variant.
        /// </summary>
        [Tooltip("Only inside its liquid (water plants): never placed or generated in its dry form")]
        public bool onlyInLiquid;

        public bool usePostProcess;

        /// <summary>
        ///     Optional post processing data applied when rendering this voxel.
        /// </summary>
        public VoxelPostProcessData postProcess = new();

        /// <summary>
        ///     The voxel's shape: a JSON model of boxes (<see cref="VoxelModel" />), baked into quads when the registry
        ///     loads.
        /// </summary>
        [Tooltip("JSON model of boxes (Models/*.json); baked into quads at load")]
        public TextAsset model;

        /// <summary>
        ///     Extra textures a model's faces can name (<c>"texture": "#tip"</c>), next to the fixed slots all, top,
        ///     bottom, side, front, back, left and right.
        /// </summary>
        [Tooltip("Textures the model's faces name with \"#name\", next to all/top/bottom/side/front/back/left/right")]
        public VoxelTextureSlot[] textureSlots = Array.Empty<VoxelTextureSlot>();

        /// <summary>
        ///     How the voxel may be turned when placed. The asset is authored as the unturned orientation: axis Y,
        ///     front +Z (the <see cref="front" /> texture), lower half. Each other orientation is its own voxel id.
        /// </summary>
        [Tooltip("How the voxel may be turned when placed; the asset is authored with axis Y and front +Z")]
        public VoxelFacing facing;

        /// <summary>Adds an upper (upside-down) orientation to every facing, like a slab in the upper half.</summary>
        [Tooltip("Adds an upper (upside-down) orientation to every facing, like a slab in the upper half")]
        public bool topBottom;

        /// <summary>
        ///     The heights the voxel comes in, stacked like snow: 1 = one height only. The asset is authored as
        ///     one layer; the registry adds a height variant for each of 2 … this many layers (<c>std:SnowLayer#2</c> …),
        ///     its model's boxes stretched that many times upward. Not with <see cref="facing" />, <see cref="topBottom" />
        ///     or <see cref="inLiquid" />.
        /// </summary>
        [Tooltip("Heights it comes in (snow layers): 1 = one; height n stretches the model n times upward")]
        [Range(1, MaxLayers)] public int layers = 1;

        /// <summary>
        ///     What one more layer on the highest height becomes (snow: the full Snow block); empty: the
        ///     highest height takes no more.
        /// </summary>
        [Tooltip("What one more layer on the highest height turns into (snow layers: Snow); empty for none")]
        public Voxel layersFull;

        /// <summary>
        ///     The side it holds on to. When the player or a console command takes that block away, the voxel goes too,
        ///     and it is only placed where something holds it. <see cref="VoxelSupport.None" /> for every block. The
        ///     generator does not read it.
        /// </summary>
        [Tooltip("Which side it holds on to; without that block it breaks off and cannot be placed")]
        public VoxelSupport support;

        /// <summary>The full blocks that hold it (see <see cref="VoxelHolder" />); not read for <see cref="VoxelSupport.Liquid" />.</summary>
        [Tooltip("The full blocks that hold it")]
        public VoxelHolder holdsOn;

        /// <summary>The liquid it floats on, for <see cref="VoxelSupport.Liquid" /> (lily pads: Water).</summary>
        [Tooltip("The liquid it floats on (support Liquid)")]
        public Voxel floatsOn;

        /// <summary>
        ///     The same voxel turned the same way, right above, holds it as well (vines hanging free under a vine). A click on
        ///     it with the same voxel adds one at the lower end.
        /// </summary>
        [Tooltip("Also held by the same voxel right above it (vines)")]
        public bool hangsOnItself;

        /// <summary>
        ///     Every connected group of this voxel is held as one when a block of <see cref="holdsOn" /> lies under any of
        ///     them (a cactus with its arms).
        /// </summary>
        [Tooltip("Also held by the same voxel next to it, as long as one of the connected ones stands on its ground (cactus)")]
        public bool holdsTogether;

        /// <summary>
        ///     The next larger stage of a plant that grows within its cell (seagrass, sea pickles, wheat): a click on it with
        ///     the same plant turns it into this. All stages are one inventory entry under the first one's name.
        /// </summary>
        [Tooltip("The next larger stage: a click with the same plant turns this one into it. Empty = fully grown")]
        public Voxel nextStage;

        /// <summary>
        ///     Makes this voxel the repeating middle of a stacked plant: the piece at the free end. The plant is one
        ///     inventory entry under this voxel's name, and the game picks the piece for each cell from the plant's length
        ///     (<see cref="Registry.VoxelPlantTable.PieceAt" />). The pieces take <see cref="support" /> and
        ///     <see cref="holdsOn" /> from this voxel; they need the same facing, top/bottom toggle and liquid.
        /// </summary>
        [Tooltip("Stacked plant: the piece at the free end; this voxel is the repeating middle. Empty = not stacked")]
        public Voxel stackTip;

        /// <summary>The piece right behind the tip of a stacked plant, from a length of two; empty for none.</summary>
        [Tooltip("Stacked plant: the piece right behind the tip (from length 2); empty for none")]
        public Voxel stackNeck;

        /// <summary>
        ///     The piece at the holding end of a stacked plant, once tip and neck have their cells (a length of three with a
        ///     neck, two without); empty for none.
        /// </summary>
        [Tooltip("Stacked plant: the piece at the holding end, once tip and neck are there; empty for none")]
        public Voxel stackRoot;

        /// <summary>The most heights a layered voxel can have (eight layers of 2/16 fill a block).</summary>
        public const int MaxLayers = 8;

        /// <summary>Texture used for the top face.</summary>
        public Texture2D top;

        /// <summary>Texture used for the bottom face.</summary>
        public Texture2D bottom;

        /// <summary>Texture used for the forward (+Z) face.</summary>
        public Texture2D front;

        /// <summary>Texture used for the backward (-Z) face.</summary>
        public Texture2D back;

        /// <summary>Texture used for the right (+X) face.</summary>
        public Texture2D right;

        /// <summary>Texture used for the left (-X) face.</summary>
        public Texture2D left;

        /// <summary>Texture used for side faces when using <see cref="VoxelTexMode.TopBottomSides" />.</summary>
        public Texture2D side;

        /// <summary>Single texture used for all faces when using <see cref="VoxelTexMode.AllSame" />.</summary>
        public Texture2D all;

        /// <summary>
        ///     If true, this voxel participates in physics collisions.
        /// </summary>
        public bool collision = true;

        /// <summary>
        ///     Height in texels (1/16 block) of the collision box on the floor of a voxel that is not solid (a lily pad: 1);
        ///     0 = a full block. Solid voxels take theirs from the model's shape. Needs <see cref="collision" />.
        /// </summary>
        [Tooltip("Collision box on the block's floor in texels for a voxel that is not solid (a lily pad: 1); 0 = a full block")]
        [Range(0, 16)]
        public int collisionHeight;

        /// <summary>
        ///     If true, the player cannot break this voxel. Generation and <c>VoxelWorld.SetVoxel</c> still replace it.
        /// </summary>
        [Tooltip("The player cannot break it; generation and scripts still can")]
        public bool unbreakable;

        /// <summary>
        ///     Gets or sets the texture mapping mode for this voxel.
        /// </summary>
        public VoxelTexMode TextureMode{
            get => textureMode;
            set => textureMode = value;
        }

        /// <summary>
        ///     Gets a representative texture for display purposes based on the current texture mode.
        /// </summary>
        /// <param name="condition">The draw condition used to select a texture.</param>
        /// <returns>The texture used for display, or null if no texture is available.</returns>
        public Texture2D GetDisplayTexture(QuadDrawCondition condition){
            return TextureFor(null, condition);
        }

        /// <summary>
        ///     Colour an icon multiplies onto the display textures: for a liquid its surface tint, with biome tint onto
        ///     the default water colour (the texture is only a grey pattern); white for every other voxel.
        /// </summary>
        public Color DisplayTint{
            get{
                if (biomeTint != VoxelBiomeTint.None) return BiomeTintFactor(biomeTint);
                if (category != VoxelCategory.Liquids) return Color.white;
                VoxelLiquidSurface surface = liquidSurface ?? new VoxelLiquidSurface();
                Color tint = surface.biomeTint ? Generation.Biome.DefaultWaterColor * surface.tint : surface.tint;
                tint.a = 1f;
                return tint;
            }
        }

        /// <summary>
        ///     Colour an icon multiplies onto the side texture: white when <see cref="biomeTintMask" /> carries the
        ///     tinted part (drawn over the side with <see cref="DisplayTint" />), else <see cref="DisplayTint" />.
        /// </summary>
        public Color DisplaySideTint => biomeTint != VoxelBiomeTint.None && biomeTintMask ? Color.white : DisplayTint;

        /// <summary>
        ///     The factor a grey tint tile is multiplied by to show the default biome colour of <paramref name="tint" />
        ///     (as the shader does: linear colour / <see cref="BiomeTintGreyMean" />), gamma-encoded for UI tints.
        /// </summary>
        public static Color BiomeTintFactor(VoxelBiomeTint tint){
            Color color = tint switch{
                VoxelBiomeTint.Foliage => Generation.Biome.DefaultFoliageColor,
                VoxelBiomeTint.Litter => Generation.Biome.DefaultLitterColor,
                _ => Generation.Biome.DefaultGrassColor
            };
            Color linear = color.linear / BiomeTintGreyMean;
            linear.a = 1f;
            return linear.gamma;
        }

        /// <summary>
        ///     Linear-light mean of the tinted pixels of every grey tint tile (Docs/Tools/make_tint_tiles.py), so the
        ///     biome colour is the mean colour the tinted part shows; TINT_GREY_MEAN in VoxelShaderCommon.hlsl.
        /// </summary>
        public const float BiomeTintGreyMean = 0.70f;

        /// <summary>
        ///     Whether the faces of <paramref name="condition" /> take the biome tint, and whether through
        ///     <see cref="biomeTintMask" /> (see <see cref="biomeTint" />).
        /// </summary>
        public (bool tinted, bool masked) BiomeTintOf(QuadDrawCondition condition){
            if (biomeTint == VoxelBiomeTint.None) return (false, false);
            bool perFace = textureMode is VoxelTexMode.TopBottomSides or VoxelTexMode.SixSidesUnique;
            if (perFace && condition == QuadDrawCondition.Up) return (true, false);
            if (perFace && condition == QuadDrawCondition.Down) return (false, false);
            return (true, biomeTintMask);
        }

        private void OnValidate(){
            lightEmission = Vector3Int.Max(Vector3Int.zero,
                Vector3Int.Min(lightEmission, Vector3Int.one * VoxelLightLimits.MaxLevel));
        }

        public FixedString32Bytes GetFullName(){
            FixedString32Bytes fullName;
            try{
                fullName = new FixedString32Bytes(package.packagePrefix + ":" + name);
            }
            catch (ArgumentException e){
                VoxelEngineLogger.Error<Voxel>(
                    $"Name '{name}' exceeds the maximum length of {FixedString32Bytes.UTF8MaxLengthInBytes} bytes. Registration skipped.({e.Message})");
                return "Error";
            }

            return fullName;
        }

        /// <summary>
        ///     The texture of a model face: the slot it names, else the voxel's texture for the box side
        ///     <paramref name="face" /> by <see cref="TextureMode" />. Null when that slot is empty.
        /// </summary>
        /// <param name="slot">The face's texture slot without '#', or null.</param>
        /// <param name="face">The box side the face belongs to.</param>
        public Texture2D TextureFor(string slot, QuadDrawCondition face){
            if (slot != null) return SlotTexture(slot);
            return textureMode switch{
                VoxelTexMode.AllSame => all,
                VoxelTexMode.TopBottomSides => face switch{
                    QuadDrawCondition.Up => top,
                    QuadDrawCondition.Down => bottom,
                    _ => side
                },
                VoxelTexMode.SixSidesUnique => face switch{
                    QuadDrawCondition.Up => top,
                    QuadDrawCondition.Down => bottom,
                    QuadDrawCondition.Forward => front,
                    QuadDrawCondition.Backward => back,
                    QuadDrawCondition.Left => left,
                    QuadDrawCondition.Right => right,
                    _ => null
                },
                _ => null
            };
        }

        /// <summary>The texture of a named slot: a fixed field (all, top, …) or one of <see cref="textureSlots" />.</summary>
        public Texture2D SlotTexture(string slot){
            switch (slot){
                case "all": return all;
                case "top": return top;
                case "bottom": return bottom;
                case "side": return side;
                case "front": return front;
                case "back": return back;
                case "left": return left;
                case "right": return right;
            }

            if (textureSlots == null) return null;
            foreach (VoxelTextureSlot entry in textureSlots)
                if (entry.name == slot)
                    return entry.texture;
            return null;
        }

        /// <summary>
        ///     Render definition for a voxel, including texture slots for all faces, mesh layer,
        ///     collision flag and additional rendering information.
        /// </summary>
        [BurstCompile]
        public struct VoxelDef{
            public ushort Id;

            /// <summary>Mesh layer (solid, transparent or air).</summary>
            public MeshLayer MeshLayer;

            /// <summary>Whether all faces should always be rendered, even when hidden by neighbors.</summary>
            public bool AlwaysRenderAllFaces;

            /// <summary>Slot of the voxel's volume fog in the registry's fog buffer; 0 = none (plain alpha blend).</summary>
            public byte VolumeFog;

            /// <summary>Scale of the texture alpha, 0-255 for 0-1.</summary>
            public byte SurfaceAlpha;

            /// <summary> Emissive glow level for the voxel (0-255, where 255 is full brightness).</summary>
            public byte Glow;

            /// <summary>Whether this voxel participates in physics collision.</summary>
            public bool Collision;

            /// <summary>Light lost per step into this voxel (at least 1; 0 = clear, 15 = opaque).</summary>
            public byte LightAttenuation;

            /// <summary>Emitted block light, packed like the voxel light with sky 0 (see VoxelLight).</summary>
            public ushort LightEmission;

            /// <summary>Sky light falling straight down loses <see cref="LightAttenuation" /> only every this many voxels (1 = every voxel).</summary>
            public byte SkyFallRate;

            /// <summary>
            ///     The shape closes all six faces of the cube, so a neighbour of the same or a lower mesh layer skips its
            ///     face towards it. Off for partial shapes such as slabs and plants.
            /// </summary>
            public bool HidesNeighbourFaces;

            /// <summary>
            ///     Height in texels (1/16) of a shape that is one box standing on the block's floor and filling its
            ///     width and depth (a snow layer 2 … 14, a slab 8, a full cube 16); 0 for every other shape. A face of
            ///     such a shape against a neighbour of this kind at least as high is hidden, and a face above it is
            ///     hidden by its closed bottom. For a voxel that is not solid, the height of its collision box
            ///     (<see cref="Voxel.collisionHeight" />), which only the collider reads.
            /// </summary>
            public byte FloorHeight;

            /// <summary>Drawn with a hard alpha edge in the cut-out pass (leaves); transparent layer only.</summary>
            public bool AlphaCutout;

            /// <summary>How the always-drawn quads shift by a hash of the block's column (small plants).</summary>
            public VoxelRandomOffset RandomOffset;

            /// <summary>
            ///     The always-drawn quads turn by a quarter turn about the vertical axis, picked by a hash of the block's
            ///     column; <see cref="Always" /> then names the unturned quads, followed by the three turned copies.
            /// </summary>
            public bool RandomRotation;

            /// <summary>A liquid (category Liquids): the surface of its top layer sits a little below the block's top.</summary>
            public bool Liquid;

            /// <summary>
            ///     An in-liquid variant: the liquid it stands in, drawn around it and counted for faces, the surface,
            ///     light and fog; 0 for every other voxel.
            /// </summary>
            public ushort InLiquid;

            public uint2 Always;
            public uint2 Right;
            public uint2 Left;
            public uint2 Up;
            public uint2 Down;
            public uint2 Front;
            public uint2 Back;

            public bool IsAir => MeshLayer == MeshLayer.Air;
            public bool IsTransparent => MeshLayer == MeshLayer.Transparent;
            public bool IsSolid => MeshLayer == MeshLayer.Solid;
            public bool IsFoliage => MeshLayer == MeshLayer.Foliage;
        }
    }

    /// <summary>A named texture a voxel model's faces can use (<see cref="Voxel.textureSlots" />).</summary>
    [Serializable]
    public struct VoxelTextureSlot{
        /// <summary>The name the model gives after '#'.</summary>
        public string name;

        public Texture2D texture;
    }

    /// <summary>
    ///     Which biome colour a voxel takes (DEC-122); the value is the layer of the biome tint map
    ///     (<c>BiomeTintMap</c>, layer 0 is the water colour).
    /// </summary>
    public enum VoxelBiomeTint : byte{
        /// <summary>The texture's own colour.</summary>
        None = 0,

        /// <summary>The biome's grass colour (grass block tops and side bands).</summary>
        Grass = 1,

        /// <summary>The biome's plant colour (grass tufts, tall grass, ferns, reeds).</summary>
        Foliage = 2,

        /// <summary>The biome's leaf litter colour (DEC-206).</summary>
        Litter = 3
    }

    /// <summary>
    ///     How a voxel's always-drawn quads shift inside the block by a hash of its column (<see cref="Voxel.randomOffset" />).
    ///     The value is the <c>RandomOffset</c> word of the GPU voxel definition (PointBuilder.compute).
    /// </summary>
    public enum VoxelRandomOffset : byte{
        /// <summary>The quads stay where the shape puts them.</summary>
        None = 0,

        /// <summary>
        ///     Up to <see cref="Utils.VoxelRenderConstants.PlantOffsetMax" /> along x and along z (flowers, mushrooms).
        /// </summary>
        Sideways = 1,

        /// <summary>
        ///     Sideways, and also down by up to <see cref="Utils.VoxelRenderConstants.PlantOffsetDownMax" /> (short grass,
        ///     ferns).
        /// </summary>
        SidewaysAndDown = 2
    }

    /// <summary>Value range of the voxel light properties.</summary>
    public static class VoxelLightLimits{
        public const int MaxLevel = 15;
    }

    /// <summary>
    ///     Optional per-voxel underwater view: the coloured fog drawn while the camera is inside the voxel.
    /// </summary>
    [Serializable]
    public class VoxelPostProcessData{
        /// <summary>
        ///     Enables the underwater fog for this voxel type.
        /// </summary>
        public bool enableFog;

        /// <summary>
        ///     Fog color when <see cref="enableFog" /> is true; lit by the sky unless the voxel emits light. A
        ///     biome-tinted liquid (<see cref="VoxelLiquidSurface.biomeTint" />) takes the biome's water fog colour instead.
        /// </summary>
        public Color fogColor = Color.gray;

        /// <summary>
        ///     Fog density value used when <see cref="enableFog" /> is true.
        /// </summary>
        public float fogDensity = .01f;

        /// <summary>
        ///     Fraction of the fog's light lost per block of depth below the liquid's surface (exponential), so deep
        ///     water gets darker; 0 keeps the fog equally bright at every depth.
        /// </summary>
        [Min(0f)] public float depthDarkening;

        /// <summary>
        ///     How much the scene seen through the fog takes on the fog's hue and depth darkening (0 = untouched, 1 =
        ///     fully), so near blocks look blue under water as well, not only the far ones.
        /// </summary>
        [Range(0f, 1f)] public float sceneTint;

        /// <summary>
        ///     Light lost per block of path through the liquid by every channel, from the surface down to what is seen
        ///     and on to the eye (exponential). Zero with <see cref="lightLossStrength" /> = no loss.
        /// </summary>
        [Min(0f)] public float lightLossBase;

        /// <summary>
        ///     Extra light lost per block by the channels the liquid's colour lacks: a channel at a fraction f of the
        ///     colour's brightest loses <c>strength × −ln f</c> more, so blue water takes red first, then green, and
        ///     a green swamp keeps its green.
        /// </summary>
        [Min(0f)] public float lightLossStrength;

        /// <summary>
        ///     Seen from inside, the surface shows Snell's window and the mirror around it, as a clear liquid like
        ///     water does. Off for a liquid nobody sees through, like lava: its surface keeps its own look from below,
        ///     as from above.
        /// </summary>
        public bool surfaceWindow = true;
    }

    /// <summary>
    ///     Surface look of a liquid: a tinted, alpha-blended surface with a world-space pattern that scrolls in two
    ///     directions (fragment shader only), optionally tinted by the biome's water colour.
    /// </summary>
    [Serializable]
    public class VoxelLiquidSurface{
        /// <summary>Colour multiplied onto the texture; with <see cref="biomeTint" /> it multiplies the biome colour.</summary>
        [Tooltip("Colour multiplied onto the surface (and onto the biome colour with biome tint)")]
        public Color tint = Color.white;

        /// <summary>Colours the surface by the biome's water colour (soft ~4-block border between biomes).</summary>
        [Tooltip("Colour by the biome's water colour; the underwater fog takes the biome's water fog colour")]
        public bool biomeTint;

        /// <summary>Scroll speed of the surface pattern in blocks per second; 0 = still.</summary>
        [Tooltip("Pattern scroll speed in blocks per second, 0 = still")]
        [Min(0f)] public float flowSpeed = 0.25f;

        /// <summary>How much of the texture's light/dark pattern shows, 0 = flat colour, 1 = full pattern.</summary>
        [Tooltip("Strength of the texture's light/dark pattern, 0 = flat colour")]
        [Range(0f, 1f)] public float patternStrength = 1f;

        /// <summary>
        ///     Alpha the surface reaches over <see cref="Voxel.depthFadeDistance" /> blocks of scene behind it
        ///     (deep water reads darker); never below the surface alpha.
        /// </summary>
        [Tooltip("Alpha reached over depthFadeDistance blocks of scene behind the surface")]
        [Range(0f, 1f)] public float depthAlpha = 0.9f;
    }
}
