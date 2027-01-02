using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Engine.Scripts.Data;
using Engine.Scripts.Render;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig.Data.Internal;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.World;
using Engine.Scripts.World.Collision;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using static UnityEngine.GraphicsBuffer;
using static Engine.Scripts.Utils.VoxelRenderConstants;

namespace Engine.Scripts.VoxelConfig.Registry{
    /// <summary>
    ///     Registry that manages voxel render definitions, texture arrays and name-to-ID mappings.
    ///     Can be finalized to build a NativeArray for Burst-compatible meshing data.
    /// </summary>
    public class VoxelRegistry : TopLevelRegistry<Voxel>{
        internal const int TextureSize = 128; // Texture resolution (square)
        private readonly TexRegistry _foliageTexRegistry = new(50);
        private readonly QuadRegistry _quadRegistry = new(40);
        private readonly List<uint> _quadTexPairs = new();
        private readonly TexRegistry _solidTexRegistry = new(200);
        private readonly TexRegistry _transparentTexRegistry = new(100);

        // Side overlays of the biome-tinted voxels (Voxel.biomeTintMask); the shaders read their alpha (DEC-122)
        private readonly TexRegistry _tintMaskRegistry = new(8);

        private readonly Registry<Voxel.VoxelDef> _voxelRenderDefRegistry = new(100);
        private readonly List<VolumeFogDef> _volumeFogs = new();
        private readonly Dictionary<ushort, ushort> _liquidOf = new(); // base id → the liquid of its in-liquid variants

        // The baked model of every registered voxel asset, for its turned variants
        private readonly Dictionary<(Voxel so, TextAsset asset), VoxelModel> _models = new();
        private readonly Dictionary<(Voxel so, TextAsset asset), List<BakedQuad>> _bakedQuads = new();

        // What the player targets in each voxel id: the box around its drawn quads and its element boxes (VoxelTarget)
        private VoxelTargetShapes _targetShapes = VoxelTargetShapes.Empty;

        // The element boxes of each id's model, turned with the id (VoxelModel.TryGetElementBounds); PrepareTargets
        // keeps them when they make a real shape
        private readonly Dictionary<ushort, List<(float3 min, float3 max)>> _elementBoxes = new();
        private byte[] _openSides = Array.Empty<byte>();

        /// <summary>The box of its own that stops the player, turned like the id (<see cref="Voxel.bodyFrom" />).</summary>
        private readonly Dictionary<ushort, CollisionBox> _bodyBoxes = new();

        /// <summary>The ids whose model is targeted only up to its block's top (<see cref="VoxelModel.PickInBlock" />).</summary>
        private readonly HashSet<ushort> _pickInBlock = new();

        private VoxelEngineRenderGenData _voxelEngineRenderGenData;
        private VoxelLightTable _lightTable;
        private CollisionShapes _collisionShapes;
        private VoxelVariantTable _variantTable;

        public GraphicsBuffer VoxelRenderDefBuffer{ get; private set; }

        public GraphicsBuffer QuadBuffer{ get; private set; }

        public GraphicsBuffer QuadTexPairBuffer{ get; private set; }

        /// <summary>
        ///     Volume fog of the transparent voxels with post-process fog, by <see cref="Voxel.VoxelDef.VolumeFog" />
        ///     slot (slot 0 unused); the transparent shader reads it as <c>_VoxelVolumeFog</c>.
        /// </summary>
        public GraphicsBuffer VolumeFogBuffer{ get; private set; }

        /// <summary>Biome tint word per texture of the solid, transparent and foliage arrays (<c>_VoxelTexTint</c>).</summary>
        private readonly GraphicsBuffer[] _texTintBuffers = new GraphicsBuffer[3];

        private Texture2DArray _emptyTintMasks;

        /// <summary>
        ///     The tinted parts of the biome-tinted side faces, one slice per <see cref="Voxel.biomeTintMask" />, as the
        ///     global <c>_VoxelTintMasks</c> (the shaders read the alpha); one clear slice when no voxel has a mask.
        /// </summary>
        public Texture2DArray TintMaskArray{ get; private set; }

        /// <summary>Bytes of the voxel definition, quad, texture pair, volume fog and texture tint buffers.</summary>
        internal long GpuBytes => Render.GpuBytes.Of(VoxelRenderDefBuffer) + Render.GpuBytes.Of(QuadBuffer) +
                                  Render.GpuBytes.Of(QuadTexPairBuffer) + Render.GpuBytes.Of(VolumeFogBuffer) +
                                  Render.GpuBytes.Of(_texTintBuffers[0]) + Render.GpuBytes.Of(_texTintBuffers[1]) +
                                  Render.GpuBytes.Of(_texTintBuffers[2]);

        /// <summary>The biome tint words of <paramref name="layer" />'s textures by texture index (tests, tools).</summary>
        internal IReadOnlyList<uint> TexTintWords(MeshLayer layer){
            return GetTexRegistry(layer)?.TintWords ?? Array.Empty<uint>();
        }

        /// <summary>Texture index of <paramref name="tex" /> in <paramref name="layer" />'s array; false when unused.</summary>
        internal bool TryGetTextureIndex(Texture2D tex, MeshLayer layer, out ushort index){
            index = 0;
            TexRegistry registry = GetTexRegistry(layer);
            return registry != null && registry.TryGetId(tex, out index);
        }

        /// <summary>Slice of <paramref name="mask" /> in <see cref="TintMaskArray" />; false when no voxel uses it.</summary>
        internal bool TryGetTintMaskSlice(Texture2D mask, out ushort slice){
            return _tintMaskRegistry.TryGetId(mask, out slice);
        }
        public NativeHashMap<FixedString32Bytes, Voxel.VoxelDef> VoxelMap{ get; private set; }

        /// <summary>Number of base voxel ids (air included); the turned variants follow after them.</summary>
        public int BaseCount{ get; private set; }

        public void Initialize(Texture2D errorTexSolid, Texture2D errorTexTransparent, Texture2D errorTexFoliage){
            InternalInitialize();
            _volumeFogs.Clear();
            _volumeFogs.Add(default); // slot 0 = no volume fog

            RegisterAir();

            _errorTexture = RegisterTexture(errorTexSolid, MeshLayer.Solid);
            RegisterTexture(errorTexTransparent, MeshLayer.Transparent);
            RegisterTexture(errorTexFoliage, MeshLayer.Foliage);
        }

        /// <summary>
        ///     Packs one voxel's sky fall rate into the light table under its attenuation (clear and opaque voxels have
        ///     none). Voxels of one attenuation share the rate: when they disagree the higher one wins, with a warning.
        /// </summary>
        private void SetSkyFallRate(int rate, int attenuation, ushort id){
            if (attenuation <= 0 || attenuation >= VoxelLightLimits.MaxLevel) return;
            int current = VoxelLightTable.SkyFallRate(_lightTable.SkyFallRates, attenuation);
            int wanted = math.max(rate, 1);
            if (current != 0 && current != wanted)
                VoxelEngineLogger.Warn<VoxelRegistry>(
                    $"Voxel {id} has sky fall rate {wanted}, another voxel of attenuation {attenuation} has {current}; using {math.max(current, wanted)}.");
            _lightTable.SetSkyFallRate(attenuation, math.max(current, wanted));
        }

        private void RegisterAir(){
            FixedString32Bytes fullName = new("std:air");
            ushort id = NameRegistry.Register(fullName);
            if (id != 0) throw new Exception("RegisterAir: ID " + id + " already exists");
            _voxelRenderDefRegistry.Register(id, new Voxel.VoxelDef{
                Id = id,
                MeshLayer = MeshLayer.Air,
                Collision = false,
                LightAttenuation = 0 // air is clear
            });
            VoxelEngineLogger.Info<VoxelRegistry>($"Registered Voxel '{fullName}' with ID {id}");
        }

        protected override void SubRegister(ushort id, FixedString32Bytes fullName, Voxel so){
            List<BakedQuad> quads = BakeModel(so, so.model, out VoxelModel model);
            Voxel.VoxelDef type = new(){
                Id = id,
                MeshLayer = so.meshLayer,
                AlwaysRenderAllFaces = so.alwaysRenderAllFaces,
                VolumeFog = RegisterVolumeFog(so),
                SurfaceAlpha = (byte)math.round(math.saturate(so.surfaceAlpha) * 255f),
                Glow = (byte)so.glow,
                Collision = so.collision,
                LightAttenuation = (byte)math.clamp(so.lightAttenuation, 0, VoxelLightLimits.MaxLevel),
                SkyFallRate = (byte)math.clamp(so.skyFallRate, 1, VoxelLightLimits.MaxLevel),
                LightEmission = VoxelLight.PackRgb(
                    math.clamp(so.lightEmission.x, 0, VoxelLightLimits.MaxLevel),
                    math.clamp(so.lightEmission.y, 0, VoxelLightLimits.MaxLevel),
                    math.clamp(so.lightEmission.z, 0, VoxelLightLimits.MaxLevel)),
                HidesNeighbourFaces = IsFullCube(quads),
                FloorHeight = FloorHeightOf(so, model),
                AlphaCutout = so.alphaCutout && so.meshLayer == MeshLayer.Transparent,
                RandomOffset = so.randomOffset,
                RandomRotation = model is{ RandomRotation: true },
                Liquid = so.category == VoxelCategory.Liquids
            };

            _voxelRenderDefRegistry.Register(id, WithQuads(so, type, int3x3.identity));
        }

        /// <summary>
        ///     The baked quads of a voxel's model <paramref name="asset" /> (<see cref="Voxel.model" /> or
        ///     <see cref="Voxel.inLiquidModel" />), kept for its turned variants; none (and an error) for a voxel without a
        ///     model or with one that does not read. Faces the baker could not take as written log a warning.
        /// </summary>
        private List<BakedQuad> BakeModel(Voxel so, TextAsset asset, out VoxelModel model){
            model = null;
            if (_bakedQuads.TryGetValue((so, asset), out List<BakedQuad> cached)){
                model = _models[(so, asset)];
                return cached;
            }

            // A broken model of its own for the liquid leaves the dry voxel as it is
            string lost = asset == so.inLiquidModel && asset != so.model ? "its in-liquid form is not drawn" : "it is not drawn";
            List<BakedQuad> quads = new();
            if (!asset)
                VoxelEngineLogger.Error<VoxelRegistry>($"Voxel '{so.name}' has no model; it is not drawn.");
            else{
                try{
                    model = VoxelModel.Parse(asset.text, asset.name);
                    List<string> warnings = new();
                    quads = model.Bake(warnings);
                    foreach (string warning in warnings)
                        VoxelEngineLogger.Warn<VoxelRegistry>($"Voxel model '{asset.name}' ({so.name}): {warning}");
                }
                catch (FormatException e){
                    VoxelEngineLogger.Error<VoxelRegistry>($"{e.Message} (voxel '{so.name}'); {lost}.");
                    model = null;
                }
            }

            _models[(so, asset)] = model;
            _bakedQuads[(so, asset)] = quads;
            return quads;
        }

        /// <summary>
        ///     <paramref name="def" /> with the quad ranges of <paramref name="so" />'s model turned by
        ///     <paramref name="rotation" />: each quad moves to the draw condition its turned normal points to and keeps
        ///     the texture of the box side it came from. The pairs are added by draw condition in the order always,
        ///     right, left, up, down, front, back; with <see cref="Voxel.VoxelDef.RandomRotation" /> the always-drawn
        ///     quads are followed by their three quarter turns about the vertical axis.
        /// </summary>
        private Voxel.VoxelDef WithQuads(Voxel so, Voxel.VoxelDef def, int3x3 rotation, List<BakedQuad> quads = null,
            VoxelModel model = null){
            if (quads == null) quads = BakeModel(so, so.model, out model);
            if (model is{ PickInBlock: true }) _pickInBlock.Add(def.Id);
            RecordElementBoxes(def.Id, model, rotation);
            if (so.HasBodyBox) _bodyBoxes[def.Id] = Turned((float3)so.bodyFrom / 16f, (float3)so.bodyTo / 16f, rotation);
            List<(QuadDef quad, ushort tex)>[] pairs = new List<(QuadDef, ushort)>[(int)QuadDrawCondition.Right + 1];
            foreach (QuadDrawCondition condition in RegistrationOrder)
            foreach (BakedQuad baked in quads){
                if (baked.Condition != condition) continue;
                Texture2D tex = so.TextureFor(baked.Texture, baked.Face);
                if (!tex){
                    if (baked.Texture != null)
                        VoxelEngineLogger.Warn<VoxelRegistry>(
                            $"Voxel '{so.name}': no texture in slot '#{baked.Texture}'; the face is not drawn.");
                    continue;
                }

                ushort texId = RegisterTexture(tex, so.meshLayer, TintWord(so, baked.Face));
                QuadDef quad = rotation.Equals(int3x3.identity) ? baked.Quad : QuadRegistry.Rotate(baked.Quad, rotation);
                QuadDrawCondition turned = VoxelOrientation.Remap(condition, rotation);
                (pairs[(int)turned] ??= new List<(QuadDef, ushort)>()).Add((quad, texId));
            }

            def.Always = AddPairs(pairs[(int)QuadDrawCondition.Always], def.RandomRotation);
            def.Right = AddPairs(pairs[(int)QuadDrawCondition.Right], false);
            def.Left = AddPairs(pairs[(int)QuadDrawCondition.Left], false);
            def.Up = AddPairs(pairs[(int)QuadDrawCondition.Up], false);
            def.Down = AddPairs(pairs[(int)QuadDrawCondition.Down], false);
            def.Front = AddPairs(pairs[(int)QuadDrawCondition.Forward], false);
            def.Back = AddPairs(pairs[(int)QuadDrawCondition.Backward], false);
            return def;
        }

        /// <summary>
        ///     The bounds of every drawn element of <paramref name="model" /> turned by <paramref name="rotation" /> about
        ///     the voxel centre, kept for <paramref name="id" />'s pick shape. A model with a plane or a tilted element
        ///     (a coral fan) records none: its bounds would not be its shape.
        /// </summary>
        private void RecordElementBoxes(ushort id, VoxelModel model, int3x3 rotation){
            _elementBoxes.Remove(id);
            if (model == null) return;
            for (int e = 0; e < model.Elements.Count; e++)
                if (model.TryGetElementBounds(e, out _, out _) && !model.IsAxisAlignedBox(e)) return;
            List<(float3 min, float3 max)> boxes = new(model.Elements.Count);
            for (int e = 0; e < model.Elements.Count; e++){
                if (!model.TryGetElementBounds(e, out float3 min, out float3 max)) continue;
                CollisionBox turned = Turned(min, max, rotation);
                boxes.Add((turned.Min, turned.Max));
            }

            _elementBoxes[id] = boxes;
        }

        /// <summary>A box in blocks turned by right angles about the voxel centre.</summary>
        private static CollisionBox Turned(float3 min, float3 max, int3x3 rotation){
            float3x3 r = rotation;
            float3 centre = new(0.5f);
            float3 a = math.mul(r, min - centre) + centre, b = math.mul(r, max - centre) + centre;
            return new CollisionBox(math.min(a, b), math.max(a, b));
        }

        private static readonly QuadDrawCondition[] RegistrationOrder = {
            QuadDrawCondition.Always, QuadDrawCondition.Right, QuadDrawCondition.Left, QuadDrawCondition.Up,
            QuadDrawCondition.Down, QuadDrawCondition.Forward, QuadDrawCondition.Backward
        };

        /// <summary>
        ///     Appends quad/texture pairs and returns their range (start, count). With <paramref name="quarterTurns" />
        ///     the pairs follow again turned by one, two and three quarter turns about the vertical axis; the range
        ///     still counts one set, the point builder adds count × turn to its start.
        /// </summary>
        private uint2 AddPairs(List<(QuadDef quad, ushort tex)> pairs, bool quarterTurns){
            int baseIndex = _quadTexPairs.Count;
            if (pairs == null) return new uint2((uint)baseIndex, 0u);
            int3x3 turn = int3x3.identity;
            for (int k = 0; k < (quarterTurns ? 4 : 1); k++){
                foreach ((QuadDef quad, ushort tex) in pairs)
                    _quadTexPairs.Add(_quadRegistry.RegisterRotated(quad, turn) | ((uint)tex << 16));
                turn = math.mul(QuarterTurnY, turn);
            }

            return new uint2((uint)baseIndex, (uint)pairs.Count);
        }

        /// <summary>A quarter turn about the vertical axis, +z to +x (the random rotation's step).</summary>
        private static readonly int3x3 QuarterTurnY = new(0, 0, 1, 0, 1, 0, -1, 0, 0);

        /// <summary>
        ///     True when the model closes all six faces of the unit cube, each with a quad culled towards that face.
        ///     Only such a voxel hides the faces of its neighbours; a slab or a plant leaves them drawn, so no hole opens
        ///     next to its open part.
        /// </summary>
        private static bool IsFullCube(List<BakedQuad> quads){
            for (QuadDrawCondition condition = QuadDrawCondition.Up; condition <= QuadDrawCondition.Right; condition++){
                bool covered = false;
                foreach (BakedQuad quad in quads)
                    if (quad.Condition == condition && CoversFace(quad.Quad, VoxelOrientation.Direction(condition)))
                        covered = true;
                if (!covered) return false;
            }

            return true;
        }

        private static bool CoversFace(QuadDef quad, int3 direction){
            const float epsilon = 1e-4f;
            int axis = direction.x != 0 ? 0 : direction.y != 0 ? 1 : 2;
            float plane = direction[axis] > 0 ? 1f : 0f;
            float3 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (float3 p in new[]{ quad.position00, quad.position01, quad.position02, quad.position03 }){
                if (math.abs(p[axis] - plane) > epsilon) return false;
                min = math.min(min, p);
                max = math.max(max, p);
            }

            min[axis] = 0f;
            max[axis] = 1f;
            return math.all(min <= epsilon) && math.all(max >= 1f - epsilon);
        }

        /// <summary>
        ///     Appends the turned variants of every rotatable voxel after all base voxels: base order, then facing
        ///     index, then top/bottom, so base ids never change. A variant copies its base's values and gets the base
        ///     shape turned about the voxel centre; each quad keeps its texture and moves to the draw condition its
        ///     turned normal points to. Then the in-liquid variants of every base and turned id with a liquid, in id
        ///     order: a copy of the dry id's values that names the liquid and blocks light at least as the liquid does.
        ///     Last the height variants of the layered voxels (<see cref="RegisterLayerVariants" />).
        /// </summary>
        private void RegisterVariants(){
            BaseCount = NameRegistry.Count;
            List<(ushort id, ushort baseId, byte orientation)> variants = new();
            for (ushort baseId = 0; baseId < BaseCount; baseId++){
                if (!SoRegistry.TryGet(baseId, out Voxel so) ||
                    !_voxelRenderDefRegistry.TryGet(baseId, out Voxel.VoxelDef baseDef)) continue;
                int count = VoxelOrientation.Count(so.facing, so.topBottom);
                for (int index = 1; index < count; index++){
                    byte orientation = VoxelOrientation.AtIndex(so.facing, so.topBottom, index);
                    ushort id = NameRegistry.Register(VariantName(baseId, so.facing, orientation));
                    _voxelRenderDefRegistry.Register(id, BuildVariant(so, baseDef, id,
                        VoxelOrientation.Rotation(so.facing, orientation)));
                    variants.Add((id, baseId, orientation));
                }
            }

            int dryCount = NameRegistry.Count;
            Dictionary<ushort, (ushort baseId, byte orientation)> turned = new();
            foreach ((ushort id, ushort baseId, byte orientation) in variants) turned[id] = (baseId, orientation);
            List<(ushort id, ushort dry)> inLiquid = new();
            for (ushort dry = 0; dry < dryCount; dry++){
                (ushort baseId, byte orientation) = dry < BaseCount ? (dry, (byte)0) : turned[dry];
                if (!_liquidOf.TryGetValue(baseId, out ushort liquid) ||
                    !_voxelRenderDefRegistry.TryGet(dry, out Voxel.VoxelDef dryDef) ||
                    !_voxelRenderDefRegistry.TryGet(liquid, out Voxel.VoxelDef liquidDef)) continue;
                ushort id = NameRegistry.Register(InLiquidName(dry, liquid));
                Voxel.VoxelDef def = dryDef;
                def.Id = id;
                def.InLiquid = liquid;
                def.LightAttenuation = Math.Max(dryDef.LightAttenuation, liquidDef.LightAttenuation);
                def.SkyFallRate = liquidDef.LightAttenuation >= dryDef.LightAttenuation ? liquidDef.SkyFallRate : dryDef.SkyFallRate;
                if (SoRegistry.TryGet(baseId, out Voxel so) && so.inLiquidModel)
                    def = WithInLiquidModel(so, def, dry == baseId ? int3x3.identity : VoxelOrientation.Rotation(so.facing, orientation));
                else{
                    if (_elementBoxes.TryGetValue(dry, out List<(float3 min, float3 max)> dryBoxes)) _elementBoxes[id] = dryBoxes;
                    if (_pickInBlock.Contains(dry)) _pickInBlock.Add(id);
                    if (_bodyBoxes.TryGetValue(dry, out CollisionBox dryBody)) _bodyBoxes[id] = dryBody;
                }

                _voxelRenderDefRegistry.Register(id, def);
                inLiquid.Add((id, dry));
            }

            List<(ushort id, ushort baseId, byte layers)> layered = RegisterLayerVariants();

            _variantTable.Dispose();
            FirstUnknown = NameRegistry.Count;
            _variantTable = new VoxelVariantTable(FirstUnknown + UnknownIds, BaseCount, Allocator.Domain);
            foreach ((ushort id, ushort baseId, byte orientation) in variants)
                _variantTable.SetVariant(id, baseId, orientation);
            foreach ((ushort id, ushort dry) in inLiquid) _variantTable.SetInLiquid(id, dry);
            foreach ((ushort id, ushort baseId, byte layers) in layered) _variantTable.SetLayers(id, baseId, layers);
            RegisterUnknown();
        }

        /// <summary>Ids kept free behind all others for voxels a saved world has and this version does not (<c>ChunkNames.WithUnknown</c>).</summary>
        internal const int UnknownIds = 256;

        private const string UnknownActs = "std:CottonRed"; // what they are when broken or picked

        private const string UnknownShape = @"{""elements"": [{""from"": [0, 0, 0], ""to"": [16, 16, 16], ""faces"": {
            ""up"": {""cullface"": ""up""}, ""down"": {""cullface"": ""down""}, ""south"": {""cullface"": ""south""},
            ""north"": {""cullface"": ""north""}, ""west"": {""cullface"": ""west""}, ""east"": {""cullface"": ""east""}}}]}";

        private ushort _errorTexture; // in the solid array

        /// <summary>The first of the <see cref="UnknownIds" />; they have no name here.</summary>
        internal int FirstUnknown{ get; private set; }

        /// <summary>They are full solid blocks with the error texture, and have no asset.</summary>
        private void RegisterUnknown(){
            ushort acts = NameRegistry.TryGetId(UnknownActs, out ushort id) ? id : (ushort)(BaseCount > 1 ? 1 : 0);
            List<BakedQuad> quads = VoxelModel.Parse(UnknownShape, "unknown voxel").Bake(new List<string>());
            uint2 Face(QuadDrawCondition condition){
                return AddPairs(quads.Where(baked => baked.Condition == condition).Select(baked => (baked.Quad, _errorTexture)).ToList(), false);
            }

            Voxel.VoxelDef def = new(){
                MeshLayer = MeshLayer.Solid, Collision = true, LightAttenuation = VoxelLightLimits.MaxLevel, SkyFallRate = 1, SurfaceAlpha = 255,
                HidesNeighbourFaces = true, FloorHeight = 16, Always = Face(QuadDrawCondition.Always), Right = Face(QuadDrawCondition.Right),
                Left = Face(QuadDrawCondition.Left), Up = Face(QuadDrawCondition.Up), Down = Face(QuadDrawCondition.Down),
                Front = Face(QuadDrawCondition.Forward), Back = Face(QuadDrawCondition.Backward)
            };
            for (int n = FirstUnknown; n < FirstUnknown + UnknownIds; n++){
                def.Id = (ushort)n;
                _voxelRenderDefRegistry.Register((ushort)n, def);
                _variantTable.SetUnknown((ushort)n, acts);
            }
        }

        /// <summary>
        ///     The dry id's name plus <c>~</c> and the liquid's short name (<c>std:Kelp~Water</c>); an id-based name
        ///     if that does not fit or is taken.
        /// </summary>
        private FixedString32Bytes InLiquidName(ushort dry, ushort liquid){
            NameRegistry.TryGet(dry, out FixedString32Bytes dryName);
            NameRegistry.TryGet(liquid, out FixedString32Bytes liquidName);
            string liquidShort = liquidName.ToString();
            liquidShort = liquidShort.Substring(liquidShort.IndexOf(':') + 1);
            FixedString32Bytes name = dryName;
            if (name.Append("~" + liquidShort) == FormatError.None && !NameRegistry.TryGetId(name, out _)) return name;
            name = $"#{dry}~{liquid}";
            VoxelEngineLogger.Info<VoxelRegistry>($"In-liquid name '{dryName}~{liquidShort}' does not fit; using '{name}'.");
            return name;
        }

        /// <summary>Base name plus the orientation suffix; an id-based name if that does not fit or is taken.</summary>
        private FixedString32Bytes VariantName(ushort baseId, VoxelFacing facing, byte orientation){
            NameRegistry.TryGet(baseId, out FixedString32Bytes baseName);
            string suffix = VoxelOrientation.Suffix(facing, orientation);
            FixedString32Bytes name = baseName;
            if (name.Append(suffix) == FormatError.None && !NameRegistry.TryGetId(name, out _)) return name;
            name = $"#{baseId}.{orientation}";
            VoxelEngineLogger.Warn<VoxelRegistry>($"Variant name '{baseName}{suffix}' does not fit; using '{name}'.");
            return name;
        }

        private Voxel.VoxelDef BuildVariant(Voxel so, Voxel.VoxelDef baseDef, ushort id, int3x3 rotation){
            Voxel.VoxelDef def = baseDef;
            def.Id = id;
            // A turn that tips the block over (an upper slab) takes it off the floor
            if (!math.mul(rotation, new int3(0, 1, 0)).Equals(new int3(0, 1, 0))) def.FloorHeight = 0;
            return WithQuads(so, def, rotation);
        }

        /// <summary>
        ///     <paramref name="def" />, an in-liquid variant, with the shape of <see cref="Voxel.inLiquidModel" /> instead of
        ///     the dry voxel's.
        /// </summary>
        private Voxel.VoxelDef WithInLiquidModel(Voxel so, Voxel.VoxelDef def, int3x3 rotation){
            List<BakedQuad> quads = BakeModel(so, so.inLiquidModel, out VoxelModel model);
            def.RandomRotation = model is{ RandomRotation: true };
            def.HidesNeighbourFaces = IsFullCube(quads);
            def.FloorHeight = rotation.c1.y == 1 ? FloorHeightOf(so, model) : (byte)0;
            return WithQuads(so, def, rotation, quads, model);
        }

        /// <summary>
        ///     <see cref="Voxel.VoxelDef.FloorHeight" /> of a solid voxel's model (<see cref="VoxelModel.FloorHeight" />),
        ///     0 for a solid voxel without a model; for the other mesh layers the collision box
        ///     (<see cref="Voxel.collisionHeight" />, DEC-753), 0 without collision.
        /// </summary>
        private static byte FloorHeightOf(Voxel so, VoxelModel model){
            if (so.meshLayer != MeshLayer.Solid) return so.collision ? (byte)math.clamp(so.collisionHeight, 0, 16) : (byte)0;
            return model != null ? (byte)model.FloorHeight : (byte)0;
        }

        /// <summary>
        ///     Appends the height variants of every layered base voxel (<see cref="Voxel.layers" />) after
        ///     every other id, so no turned or in-liquid id moves: base order, then 2 … layers. A height variant
        ///     copies its base's values with the model stretched that many times upward, named
        ///     <c>&lt;base&gt;#&lt;layers&gt;</c> (<c>std:SnowLayer#4</c>).
        /// </summary>
        private List<(ushort id, ushort baseId, byte layers)> RegisterLayerVariants(){
            List<(ushort id, ushort baseId, byte layers)> layered = new();
            for (ushort baseId = 0; baseId < BaseCount; baseId++){
                if (!SoRegistry.TryGet(baseId, out Voxel so) || so.layers <= 1 ||
                    !_voxelRenderDefRegistry.TryGet(baseId, out Voxel.VoxelDef baseDef)) continue;
                if (so.facing != VoxelFacing.None || so.topBottom || so.inLiquid){
                    VoxelEngineLogger.Warn<VoxelRegistry>(
                        $"Voxel '{so.name}' has layers and turns or stands in a liquid; it gets no height variants.");
                    continue;
                }

                BakeModel(so, so.model, out VoxelModel model);
                if (model == null) continue;
                layered.Add((baseId, baseId, 1));
                int count = math.min(so.layers, Voxel.MaxLayers);
                for (int layers = 2; layers <= count; layers++){
                    VoxelModel stretched = model.Stretched(layers);
                    if (stretched.Top > 1f + 1e-4f){
                        VoxelEngineLogger.Warn<VoxelRegistry>(
                            $"Voxel '{so.name}': {layers} layers reach above the block; it stops at {layers - 1}.");
                        break;
                    }

                    NameRegistry.TryGet(baseId, out FixedString32Bytes baseName);
                    FixedString32Bytes name = baseName;
                    if (name.Append("#" + layers) != FormatError.None || NameRegistry.TryGetId(name, out _))
                        name = $"#{baseId}.L{layers}";
                    ushort id = NameRegistry.Register(name);
                    List<string> warnings = new();
                    List<BakedQuad> quads = stretched.Bake(warnings);
                    foreach (string warning in warnings)
                        VoxelEngineLogger.Warn<VoxelRegistry>($"Voxel model '{stretched.Name}' ({so.name}): {warning}");
                    Voxel.VoxelDef def = baseDef;
                    def.Id = id;
                    def.HidesNeighbourFaces = IsFullCube(quads);
                    def.FloorHeight = FloorHeightOf(so, stretched);
                    _voxelRenderDefRegistry.Register(id, WithQuads(so, def, int3x3.identity, quads, stretched));
                    layered.Add((id, baseId, (byte)layers));
                }
            }

            return layered;
        }

        private ushort RegisterTexture(Texture2D tex, MeshLayer meshLayer, uint tintWord = 0u){
            TexRegistry registry = GetTexRegistry(meshLayer);
            return registry?.Register(tex, tintWord) ?? 0;
        }

        private TexRegistry GetTexRegistry(MeshLayer meshLayer){
            return meshLayer switch{
                MeshLayer.Solid => _solidTexRegistry,
                MeshLayer.Transparent => _transparentTexRegistry,
                MeshLayer.Foliage => _foliageTexRegistry,
                _ => null
            };
        }

        /// <summary>
        ///     The biome tint word of <paramref name="so" />'s textures on the box side <paramref name="face" />
        ///     (see <see cref="TexRegistry.TintWords" />); registers the side mask on first use. Leaves are not tinted
        ///     (DEC-122), so a transparent voxel asking for a tint logs a warning and stays untinted.
        /// </summary>
        private uint TintWord(Voxel so, QuadDrawCondition face){
            (bool tinted, bool masked) = so.BiomeTintOf(face);
            if (!tinted) return 0u;
            if (so.meshLayer == MeshLayer.Transparent){
                VoxelEngineLogger.Warn<VoxelRegistry>(
                    $"Voxel '{so.name}' asks for a biome tint on the transparent layer, which has none; drawn untinted.");
                return 0u;
            }

            uint word = (uint)so.biomeTint & 3u;
            if (masked) word |= 4u | ((uint)_tintMaskRegistry.Register(so.biomeTintMask) << 16);
            return word;
        }

        /// <summary>
        ///     Finalizes the registry by preparing texture arrays and GPU buffers for rendering.
        /// </summary>
        public void FinalizeRegistry(){
            InternalFinalize();
            ResolveLiquids();
            RegisterVariants();
            PrepareArrays();
            PrepareRenderDefs();
            Plants = new VoxelPlantTable(this, _voxelRenderDefRegistry.Count, _plantAssets); // reads the definitions
            PrepareRenderData();
            PrepareTargets();
            PrepareCollision();
            _elementBoxes.Clear();
            _pickInBlock.Clear();
            _bodyBoxes.Clear();
            PrepareGeneratiionData();
        }

        /// <summary>Adds the plants of a package; before <see cref="FinalizeRegistry" />, their voxels registered in any order.</summary>
        public void RegisterPlants(IEnumerable<VoxelPlant> plants){
            if (plants != null) _plantAssets.AddRange(plants);
        }

        /// <summary>What holds each voxel and which voxels make one plant; null until the registry is finalised.</summary>
        public VoxelPlantTable Plants{ get; private set; }

        private readonly List<VoxelPlant> _plantAssets = new();

        /// <summary>The base id of a registered voxel asset.</summary>
        public bool TryGetIdOf(Voxel voxel, out ushort id){
            id = 0;
            return voxel && SoRegistry.TryGetId(voxel, out id);
        }

        /// <summary>
        ///     The base voxel the inventory shows for <paramref name="id" /> (<see cref="VoxelPlantTable.EntryOf" />): one for
        ///     all pieces or sizes of a plant.
        /// </summary>
        public ushort EntryOf(ushort id){
            return Plants != null ? Plants.EntryOf(id) : BaseOf(id);
        }

        /// <summary>
        ///     What the player can target in voxel <paramref name="id" />: the box around its drawn quads, none for air,
        ///     liquids and unknown ids (<see cref="VoxelTarget.Targetable" /> false).
        /// </summary>
        public VoxelTarget TargetOf(ushort id){
            return _targetShapes.TargetOf(id);
        }

        /// <summary>The pick shapes of every voxel id, for <see cref="VoxelRaycast" /> and the selection outline.</summary>
        public VoxelTargetShapes TargetShapes => _targetShapes;

        private VoxelViewTable _viewTable;

        /// <summary>
        ///     Which voxels block the view and which reach out of their cell. A liquid does neither, it stays inside its cell.
        /// </summary>
        internal VoxelViewTable ViewTable => _viewTable;

        /// <summary>
        ///     One <see cref="VoxelTarget" /> per voxel id: the bounds of every quad the voxel can draw, all quarter turns
        ///     of a randomly turned shape included, so the box does not depend on the column. An in-liquid variant gets the dry
        ///     box unless it has a model of its own; a model with <see cref="VoxelModel.PickInBlock" /> ends at the block's
        ///     top; a voxel without quads gets the unit cube. A model whose
        ///     elements make a real shape (<see cref="VoxelTargetShapes.KeepsElementBoxes" />: in the shipped set the stairs) is
        ///     picked at its element boxes instead.
        /// </summary>
        private void PrepareTargets(){
            QuadDef[] quads = _quadRegistry.QuadArray;
            int count = _voxelRenderDefRegistry.Count;
            VoxelTarget[] targets = new VoxelTarget[count];
            List<float3> boxes = new();
            _viewTable.Dispose();
            _viewTable = new VoxelViewTable(count, Allocator.Domain);
            for (int i = 0; i < count; i++){
                if (!_voxelRenderDefRegistry.TryGet((ushort)i, out Voxel.VoxelDef def) || def.IsAir) continue;
                if (def.Liquid){
                    _viewTable.Set((ushort)i, def, float3.zero, new float3(1f));
                    continue;
                }

                float3 min = new(float.MaxValue), max = new(float.MinValue);
                int sets = def.RandomRotation ? 4 : 1;
                AddBounds(def.Always, sets, quads, ref min, ref max);
                AddBounds(def.Right, 1, quads, ref min, ref max);
                AddBounds(def.Left, 1, quads, ref min, ref max);
                AddBounds(def.Up, 1, quads, ref min, ref max);
                AddBounds(def.Down, 1, quads, ref min, ref max);
                AddBounds(def.Front, 1, quads, ref min, ref max);
                AddBounds(def.Back, 1, quads, ref min, ref max);
                if (math.any(min > max)){
                    min = float3.zero;
                    max = new float3(1f);
                }

                float3 sway = Plants.WindKindOf((ushort)i) != PlantWindKind.None ? new float3(PlantSwayMax, 0f, PlantSwayMax) : float3.zero;
                _viewTable.Set((ushort)i, def, min - sway, max + sway);
                if (_pickInBlock.Contains((ushort)i)) max.y = math.min(max.y, 1f);
                if (_elementBoxes.TryGetValue((ushort)i, out List<(float3 min, float3 max)> parts) &&
                    VoxelTargetShapes.KeepsElementBoxes(parts, def.RandomRotation)){
                    targets[i] = new VoxelTarget(min, max, def.RandomOffset, def.Collision, boxes.Count / 2, parts.Count);
                    foreach ((float3 partMin, float3 partMax) in parts){
                        boxes.Add(partMin);
                        boxes.Add(partMax);
                    }
                }
                else
                    targets[i] = new VoxelTarget(min, max, def.RandomOffset, def.Collision);
            }

            _targetShapes = new VoxelTargetShapes(targets, boxes.ToArray());
        }

        /// <summary>What stops a body in every voxel id, see <see cref="VoxelBoxMover" />.</summary>
        public CollisionShapes CollisionShapes => _collisionShapes;

        private void PrepareCollision(){
            int count = _voxelRenderDefRegistry.Count;
            CollisionBox[] full = { CollisionBox.Full };
            List<IReadOnlyList<CollisionBox>> shapes = new(count);
            float[] liquids = new float[count];
            for (int i = 0; i < count; i++){
                bool known = _voxelRenderDefRegistry.TryGet((ushort)i, out Voxel.VoxelDef def);
                shapes.Add(known ? CollisionBoxesOf(def) : full);
                if (known) liquids[i] = SwimSpeedOf(def);
            }

            _collisionShapes.Dispose();
            _collisionShapes = new CollisionShapes(shapes, Allocator.Domain, liquids);
        }

        // How fast a body moves in the liquid of a voxel, its own or the one it stands in; 0 for none
        private float SwimSpeedOf(Voxel.VoxelDef def){
            ushort liquid = def.InLiquid != 0 ? def.InLiquid : def.Liquid ? def.Id : (ushort)0;
            return liquid != 0 && SoRegistry.TryGet(liquid, out Voxel so) ? so.swimSpeed : 0f;
        }

        /// <summary>
        ///     The boxes that stop a body in a voxel; null for none. A box of its own (<see cref="Voxel.bodyFrom" />) goes
        ///     first, then voxels without collision have none. A shape that stands on the floor is a box up to its height, stairs are
        ///     their two parts, a solid voxel that is one box elsewhere in the cell (an upper slab) is that box, and
        ///     everything else is a whole block.
        /// </summary>
        private IReadOnlyList<CollisionBox> CollisionBoxesOf(Voxel.VoxelDef def){
            if (def.IsAir || def.Liquid) return null;
            if (_bodyBoxes.TryGetValue(def.Id, out CollisionBox body)) return new[]{ body };
            if (!def.Collision) return null;
            if (def.FloorHeight is > 0 and < 16)
                return new[]{ new CollisionBox(float3.zero, new float3(1f, def.FloorHeight / 16f, 1f)) };
            int parts = _targetShapes.BoxCount(def.Id);
            if (parts > 1){
                CollisionBox[] boxes = new CollisionBox[parts];
                for (int b = 0; b < parts; b++){
                    _targetShapes.GetBox(def.Id, b, out float3 min, out float3 max);
                    boxes[b] = new CollisionBox(min, max);
                }

                return boxes;
            }

            if (def.MeshLayer == MeshLayer.Solid && !def.RandomRotation &&
                _elementBoxes.TryGetValue(def.Id, out List<(float3 min, float3 max)> element) && element.Count == 1)
                return new[]{ new CollisionBox(element[0].min, element[0].max) };
            return new[]{ CollisionBox.Full };
        }

        private void AddBounds(uint2 range, int sets, QuadDef[] quads, ref float3 min, ref float3 max){
            uint end = range.x + range.y * (uint)sets;
            for (uint p = range.x; p < end && p < _quadTexPairs.Count; p++){
                QuadDef q = quads[_quadTexPairs[(int)p] & 0xFFFFu];
                min = math.min(min, math.min(math.min(q.position00, q.position01), math.min(q.position02, q.position03)));
                max = math.max(max, math.max(math.max(q.position00, q.position01), math.max(q.position02, q.position03)));
            }
        }

        /// <summary>
        ///     The liquid id of every base voxel with in-liquid variants (<see cref="Voxel.inLiquid" />). A liquid
        ///     itself, or a liquid that is no registered transparent liquid, gets none and is logged.
        /// </summary>
        private void ResolveLiquids(){
            _liquidOf.Clear();
            for (ushort id = 0; id < NameRegistry.Count; id++){
                if (!SoRegistry.TryGet(id, out Voxel so)) continue;
                if (!so.inLiquid){
                    if (so.onlyInLiquid)
                        VoxelEngineLogger.Warn<VoxelRegistry>($"Voxel '{so.name}' is only in a liquid but names none.");
                    if (so.inLiquidModel)
                        VoxelEngineLogger.Warn<VoxelRegistry>($"Voxel '{so.name}' has a model for its liquid but names none; the model is not used.");
                    continue;
                }

                Voxel liquid = so.inLiquid;
                if (so.category == VoxelCategory.Liquids || !SoRegistry.TryGetId(liquid, out ushort liquidId) ||
                    liquid.category != VoxelCategory.Liquids || liquid.meshLayer != MeshLayer.Transparent){
                    VoxelEngineLogger.Warn<VoxelRegistry>(
                        $"Voxel '{so.name}' cannot stand in '{liquid.name}' (no registered transparent liquid, or a liquid itself); it gets no in-liquid variants.");
                    continue;
                }

                _liquidOf[id] = liquidId;
            }
        }

        private void PrepareArrays(){
            _solidTexRegistry.PrepareArray();
            _transparentTexRegistry.PrepareArray();
            _foliageTexRegistry.PrepareArray();
            _quadRegistry.PrepareArray();
            PrepareTintMasks();
        }

        private void PrepareTintMasks(){
            _tintMaskRegistry.PrepareArray();
            Texture2DArray masks = _tintMaskRegistry.TextureArray;
            if (!masks){
                // No masked voxel: one clear slice, so the global is never unbound
                if (!_emptyTintMasks){
                    _emptyTintMasks = new Texture2DArray(4, 4, 1, TextureFormat.RGBA32, false){
                        name = "VoxelTintMasks (empty)", filterMode = FilterMode.Point,
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    _emptyTintMasks.SetPixels32(new Color32[16], 0);
                    _emptyTintMasks.Apply(false, true);
                }

                masks = _emptyTintMasks;
            }

            TintMaskArray = masks;
            Shader.SetGlobalTexture(VoxelTintMasksNameID, masks);
        }

        private void PrepareGeneratiionData(){
            if (VoxelMap.IsCreated) VoxelMap.Clear();
            else{
                VoxelMap = new NativeHashMap<FixedString32Bytes, Voxel.VoxelDef>(_voxelRenderDefRegistry.Count,
                    Allocator.Domain);
            }

            // Base voxels only: a variant has no asset name of its own and resolves to its base
            for (ushort i = 0; i < BaseCount; i++){
                if (_voxelRenderDefRegistry.TryGet(i, out Voxel.VoxelDef def) &&
                    NameRegistry.TryGet(i, out FixedString32Bytes name)){
                    if (!VoxelMap.TryAdd(name, def))
                        VoxelEngineLogger.Warn<VoxelRegistry>($"Failed to add voxel ID {def.Id} to VoxelMap.");
                }
                else
                    VoxelEngineLogger.Warn<VoxelRegistry>($"Voxel ID {i} not found in _voxelRenderDefRegistry.");
            }
        }

        private void PrepareRenderDefs(){
            int voxelCount = _voxelRenderDefRegistry.Count;
            if (_voxelEngineRenderGenData.VoxelRenderDefs.IsCreated)
                _voxelEngineRenderGenData.VoxelRenderDefs.Dispose();
            _voxelEngineRenderGenData.VoxelRenderDefs =
                new NativeArray<Voxel.VoxelDef>(voxelCount, Allocator.Domain);
            for (int i = 0; i < voxelCount; i++){
                _voxelRenderDefRegistry.TryGet((ushort)i, out Voxel.VoxelDef def);
                _voxelEngineRenderGenData.VoxelRenderDefs[i] = def;
            }
        }

        /// <summary>
        ///     The wind word of a voxel's GPU definition: how it sways, the blocks its shape adds towards its free end and the
        ///     number of a stacked plant (WIND_* in VoxelGpuConstants.hlsl); 0 for everything that stands still.
        /// </summary>
        internal uint WindWord(ushort id, in Voxel.VoxelDef def){
            PlantWindKind kind = Plants.WindKindOf(id);
            if (kind == PlantWindKind.None) return 0u;
            int stack = Plants.SwayStackOf(id), extra = 0;
            if (stack == 0){
                // One voxel is the whole plant: its height is the shape's, in blocks begun
                float top = 0f;
                for (uint i = def.Always.x; i < def.Always.x + def.Always.y; i++){
                    QuadDef quad = _quadRegistry.QuadArray[_quadTexPairs[(int)i] & 0xFFFF];
                    top = math.max(top, math.max(math.max(quad.position00.y, quad.position01.y), math.max(quad.position02.y, quad.position03.y)));
                }

                int blocks = math.max((int)math.ceil(top - 1e-3f), 1);
                extra = (Plants.SwayOf(id) == VoxelPlantSway.Stiff ? 2 * blocks : blocks) - 1;
            }

            return (uint)kind | (uint)math.min(extra, WindPiecesMax) << WindExtraShift | (uint)stack << WindStackShift;
        }

        /// <summary>The sides a slab or stairs leave open to the light, bit 0 … 5 for +x, −x, +y, −y, +z, −z; 0 for every other voxel.</summary>
        internal uint OpenSides(ushort id){
            return id < _openSides.Length ? _openSides[id] : 0u;
        }

        /// <summary>
        ///     The sides an opaque solid shape of one or two boxes leaves open, where the smooth light of the faces next to it
        ///     comes from: those the shape covers least (the top over a slab, the top and the front of stairs), bit 0 … 5 for
        ///     +x, −x, +y, −y, +z, −z; 0 for a full block and every other voxel.
        /// </summary>
        private uint FindOpenSides(ushort id, Voxel.VoxelDef def){
            if (def.MeshLayer != MeshLayer.Solid || def.LightAttenuation < VoxelLightLimits.MaxLevel || def.HidesNeighbourFaces ||
                !_elementBoxes.TryGetValue(id, out List<(float3 min, float3 max)> boxes) || boxes.Count is 0 or > 2) return 0u;
            const float eps = 1e-3f;
            Span<float> covered = stackalloc float[6];
            covered.Clear();
            foreach ((float3 min, float3 max) in boxes)
                for (int axis = 0; axis < 3; axis++){
                    float3 size = max - min;
                    float area = size[(axis + 1) % 3] * size[(axis + 2) % 3];
                    if (max[axis] > 1f - eps) covered[2 * axis] += area;
                    if (min[axis] < eps) covered[2 * axis + 1] += area;
                }

            float least = 1f;
            foreach (float c in covered) least = math.min(least, c);
            uint sides = 0u;
            if (least < 1f - eps)
                for (int dir = 0; dir < 6; dir++)
                    if (covered[dir] < least + eps) sides |= 1u << dir;
            return sides;
        }

        private void PrepareRenderData(){
            int voxelCount = _voxelRenderDefRegistry.Count;
            VoxelRenderDefBuffer?.Dispose();
            VoxelRenderDefBuffer =
                new GraphicsBuffer(Target.Structured, voxelCount, Marshal.SizeOf<GPUVoxelDef>());
            GPUVoxelDef[] gpuVoxelDefData = new GPUVoxelDef[voxelCount];

            _lightTable.Dispose();
            _lightTable = new VoxelLightTable(voxelCount, Allocator.Domain);

            _openSides = new byte[voxelCount];
            for (int i = 0; i < voxelCount; i++){
                bool registered = _voxelRenderDefRegistry.TryGet((ushort)i, out Voxel.VoxelDef def);
                if (registered) _openSides[i] = (byte)FindOpenSides((ushort)i, def);
                // An unregistered id blocks light like a solid block
                byte attenuation = registered ? def.LightAttenuation : (byte)VoxelLightLimits.MaxLevel;
                gpuVoxelDefData[i] = new GPUVoxelDef(def, attenuation, BaseOf((ushort)i), WindWord((ushort)i, def), _openSides[i]);
                _lightTable.Set(i, attenuation, registered ? def.LightEmission : (ushort)0);
                SetSkyFallRate(registered ? def.SkyFallRate : 1, attenuation, (ushort)i);
            }

            VoxelRenderDefBuffer.SetData(gpuVoxelDefData);

            QuadBuffer?.Dispose();
            QuadBuffer = new GraphicsBuffer(Target.Structured, Math.Max(_quadRegistry.QuadArray.Length, 1),
                Marshal.SizeOf<QuadDef>());
            QuadBuffer.SetData(_quadRegistry.QuadArray);

            QuadTexPairBuffer?.Dispose();
            QuadTexPairBuffer = new GraphicsBuffer(Target.Structured, Math.Max(_quadTexPairs.Count, 1), sizeof(uint));
            QuadTexPairBuffer.SetData(_quadTexPairs.ToArray());

            VolumeFogBuffer?.Dispose();
            VolumeFogBuffer =
                new GraphicsBuffer(Target.Structured, _volumeFogs.Count, Marshal.SizeOf<VolumeFogDef>());
            VolumeFogBuffer.SetData(_volumeFogs);
            Shader.SetGlobalBuffer(VoxelVolumeFogNameID, VolumeFogBuffer);

            for (int layer = 0; layer < _texTintBuffers.Length; layer++){
                IReadOnlyList<uint> words = TexTintWords((MeshLayer)layer);
                uint[] data = new uint[Math.Max(words.Count, 1)];
                for (int i = 0; i < words.Count; i++) data[i] = words[i];
                _texTintBuffers[layer]?.Dispose();
                _texTintBuffers[layer] = new GraphicsBuffer(Target.Structured, data.Length, sizeof(uint));
                _texTintBuffers[layer].SetData(data);
            }
        }

        /// <summary>
        ///     Gives a transparent, blended (not cut-out) voxel that is a liquid, has a depth fade or underwater fog
        ///     a volume slot: the liquid surface look of TransparentVoxel.shader. 0 for every other voxel.
        /// </summary>
        private byte RegisterVolumeFog(Voxel so){
            if (so.meshLayer != MeshLayer.Transparent || so.alphaCutout) return 0;
            bool liquid = so.category == VoxelCategory.Liquids;
            bool fogged = so.usePostProcess && so.postProcess.enableFog;
            if (!liquid && !fogged && so.depthFadeDistance <= 0f) return 0;
            if (_volumeFogs.Count > VolumeFogSlotMask){ // slot 0 is "none"; points hold 6 bits
                VoxelEngineLogger.Warn<VoxelRegistry>($"No volume fog slot left for '{so.name}'");
                return 0;
            }

            _volumeFogs.Add(CreateVolumeFogDef(so));
            return (byte)(_volumeFogs.Count - 1);
        }

        /// <summary>The liquid surface entry of one voxel, as the shader reads it.</summary>
        internal static VolumeFogDef CreateVolumeFogDef(Voxel so){
            VoxelLiquidSurface surface = so.liquidSurface ?? new VoxelLiquidSurface();
            Color tint = surface.tint;
            float surfaceAlpha = math.saturate(so.surfaceAlpha);
            return new VolumeFogDef{
                Tint = new float3(tint.r, tint.g, tint.b),
                BiomeTint = surface.biomeTint ? 1f : 0f,
                DepthFade = math.max(so.depthFadeDistance, 0f),
                DepthAlpha = math.max(math.saturate(surface.depthAlpha), surfaceAlpha),
                FlowSpeed = math.max(surface.flowSpeed, 0f),
                PatternStrength = math.saturate(surface.patternStrength),
                Sight = so.usePostProcess && so.postProcess.enableFog && so.postProcess.fogDensity > 0f
                    ? 1f / so.postProcess.fogDensity
                    : 0f
            };
        }

        /// <summary>
        ///     Retrieves the data package used for meshing and rendering.
        /// </summary>
        /// <returns>Voxel engine render generation data structure.</returns>
        public VoxelEngineRenderGenData GetVoxelGenData(){
            return _voxelEngineRenderGenData;
        }

        /// <summary>The runtime quad array: the registered quads, then their turned copies.</summary>
        internal QuadDef[] QuadArray => _quadRegistry.QuadArray;

        /// <summary>The pairs the face ranges of the render definitions point into: quad id | texture id &lt;&lt; 16.</summary>
        internal IReadOnlyList<uint> QuadTexPairs => _quadTexPairs;

        /// <summary>Base voxel and orientation of every id and the variant ids, for Burst code.</summary>
        public VoxelVariantTable GetVariantTable(){
            return _variantTable;
        }

        /// <summary>The base voxel of an id; a base is its own base.</summary>
        public ushort BaseOf(ushort id){
            return _variantTable.IsCreated ? _variantTable.BaseOf(id) : id;
        }

        /// <summary>The orientation of an id (see <see cref="VoxelOrientation" />); 0 for a base.</summary>
        public byte OrientationOf(ushort id){
            return _variantTable.IsCreated ? _variantTable.OrientationOf(id) : (byte)0;
        }

        /// <summary>The id of a base voxel in an orientation; the base id when it has no such orientation.</summary>
        public ushort VariantOf(ushort baseId, byte orientation){
            return _variantTable.IsCreated ? _variantTable.VariantOf(baseId, orientation) : baseId;
        }

        /// <summary>The layers of an id of a layered voxel (<see cref="Voxel.layers" />), 1 … its count; 0 for any other id.</summary>
        public int LayersOf(ushort id){
            return _variantTable.IsCreated ? _variantTable.LayersOf(id) : 0;
        }

        /// <summary>
        ///     The id of <paramref name="id" />'s layered voxel with <paramref name="layers" /> layers: its base
        ///     or height variant for 1 … its count, <see cref="Voxel.layersFull" /> for one more, else 0 (none, or not a
        ///     layered voxel).
        /// </summary>
        public ushort WithLayers(ushort id, int layers){
            if (!_variantTable.IsCreated || _variantTable.LayersOf(id) == 0) return 0;
            ushort baseId = _variantTable.BaseOf(id);
            ushort variant = _variantTable.WithLayers(baseId, layers);
            if (variant != 0) return variant;
            if (!TryGet(baseId, out Voxel so) || !so.layersFull || layers != _variantTable.LayerCount(baseId) + 1) return 0;
            return SoRegistry.TryGetId(so.layersFull, out ushort full) ? full : (ushort)0;
        }

        /// <summary>The block two halves of <paramref name="id" />'s slab make (<see cref="Voxel.doubled" />); 0 for none.</summary>
        public ushort DoubledOf(ushort id){
            return TryGet(BaseOf(id), out Voxel so) && so.facing == VoxelFacing.Slab && so.doubled && SoRegistry.TryGetId(so.doubled, out ushort full)
                ? full
                : (ushort)0;
        }

        /// <summary>Whether an id is a leaf block (<see cref="Voxel.alphaCutout" />), which moves in the wind.</summary>
        internal bool IsLeaves(ushort id){
            return _voxelRenderDefRegistry.TryGet(id, out Voxel.VoxelDef def) && def.AlphaCutout;
        }

        /// <summary>The dry form of an id: the id itself unless it is an in-liquid variant.</summary>
        public ushort DryOf(ushort id){
            return _variantTable.IsCreated ? _variantTable.DryOf(id) : id;
        }

        /// <summary>The in-liquid form of an id (itself for an in-liquid variant); 0 when it has none.</summary>
        public ushort InLiquidOf(ushort id){
            return _variantTable.IsCreated ? _variantTable.InLiquidOf(id) : (ushort)0;
        }

        /// <summary>
        ///     The id the world holds for <paramref name="id" /> when it is generated or placed on its own: the
        ///     in-liquid variant of a voxel that exists only in a liquid (<see cref="Voxel.onlyInLiquid" />), else
        ///     the id itself.
        /// </summary>
        public ushort PlacedForm(ushort id){
            ushort inLiquid = InLiquidOf(id);
            return inLiquid != 0 && TryGet(id, out Voxel so) && so.onlyInLiquid ? inLiquid : id;
        }

        /// <summary>The voxel asset of an id; a variant resolves to its base's asset.</summary>
        public override bool TryGet(ushort id, out Voxel so){
            return base.TryGet(BaseOf(id), out so);
        }

        /// <summary>
        ///     Light attenuation and emission per voxel id, read by the light jobs.
        /// </summary>
        public VoxelLightTable GetLightTable(){
            return _lightTable;
        }

        /// <summary>
        ///     Sets how the voxel shaders look up the voxel textures and the tint masks: the arrays' sampler (point, or
        ///     trilinear with <see cref="VoxelTextureFilter.anisoLevel" />) and the sharp texel lookup
        ///     (<c>_VoxelTexFilter</c>). Takes effect at once; call after the registry is finalized.
        /// </summary>
        public void SetTextureFilter(VoxelTextureFilter filter){
            bool filtered = filter.mode != VoxelTextureFilterMode.Point;
            foreach (Texture2DArray array in new[]{
                         _solidTexRegistry.TextureArray, _transparentTexRegistry.TextureArray,
                         _foliageTexRegistry.TextureArray, _tintMaskRegistry.TextureArray
                     }){
                if (!array) continue;
                array.filterMode = filtered ? FilterMode.Trilinear : FilterMode.Point;
                array.anisoLevel = filtered ? Mathf.Clamp(filter.anisoLevel, 0, 16) : 0;
            }

            bool sharp = filter.mode == VoxelTextureFilterMode.SharpTexels;
            Shader.SetGlobalVector(VoxelTexFilterNameID,
                new Vector4(sharp ? 1f : 0f, TextureSize, 1f / TextureSize, 0f));
            TextureFilter = filter;
        }

        /// <summary>The registry is finalized: its texture arrays and buffers exist.</summary>
        public bool IsFinalized => Finalized;

        /// <summary>The filter last set with <see cref="SetTextureFilter" /> (point until then).</summary>
        public VoxelTextureFilter TextureFilter{ get; private set; }

        /// <summary>The texture array of <paramref name="layer" /> (tests, tools); null before the registry is finalized.</summary>
        internal Texture2DArray TextureArrayOf(MeshLayer layer){
            return GetTextureArray(layer);
        }

        private Texture2DArray GetTextureArray(MeshLayer meshLayer){
            return meshLayer switch{
                MeshLayer.Solid => _solidTexRegistry.TextureArray,
                MeshLayer.Transparent => _transparentTexRegistry.TextureArray,
                MeshLayer.Foliage => _foliageTexRegistry.TextureArray,
                _ => null
            };
        }

        /// <summary>
        ///     Applies the texture array for a given mesh layer to the specified material (shader property "_Textures").
        /// </summary>
        /// <param name="material">Material to assign the texture array to.</param>
        /// <param name="solid">Mesh layer whose texture array should be used.</param>
        public void ApplyToMaterial(Material material, MeshLayer solid){
            if (!Finalized)
                throw new InvalidOperationException("VoxelRegistry must be finalized before applying to materials.");

            if (material){
                Texture2DArray texArray = GetTextureArray(solid);
                if (texArray)
                    material.SetTexture(TexturesNameID, texArray);
                else
                    VoxelEngineLogger.Error<VoxelRegistry>("Texture array is null, cannot assign to material.");

                material.SetBuffer(QuadBufferNameID, QuadBuffer);
                GraphicsBuffer tint = (int)solid < _texTintBuffers.Length ? _texTintBuffers[(int)solid] : null;
                if (tint != null) material.SetBuffer(VoxelTexTintNameID, tint);
            }
            else
                VoxelEngineLogger.Error<VoxelRegistry>("Voxel material is null, cannot assign texture array.");
        }

        /// <summary>
        ///     Gives a compute kernel what the voxel materials of a layer have: its texture array, the quads, and the biome
        ///     tint of its textures with the tint's map and masks.
        /// </summary>
        internal void ApplyToCompute(ComputeShader shader, int kernel, MeshLayer layer){
            shader.SetTexture(kernel, TexturesNameID, GetTextureArray(layer));
            shader.SetBuffer(kernel, QuadBufferNameID, QuadBuffer);
            shader.SetBuffer(kernel, VoxelTexTintNameID, _texTintBuffers[(int)layer]);
            shader.SetTexture(kernel, VoxelTintMasksNameID, TintMaskArray);
            shader.SetTextureFromGlobal(kernel, VoxelBiomeTintNameID, VoxelBiomeTintNameID);
            shader.SetVector(VoxelBiomeTintParamsNameID, Shader.GetGlobalVector(VoxelBiomeTintParamsNameID));
        }

        /// <summary>
        ///     Returns a list of all registered IDs and their corresponding names.
        /// </summary>
        /// <returns>List of ID/name pairs.</returns>
        public List<KeyValuePair<ushort, FixedString32Bytes>> GetAllEntries(){
            return NameRegistry.GetAllEntries();
        }

        /// <summary>
        ///     Releases what was created; an import that threw part way leaves the rest unset.
        /// </summary>
        public override void Dispose(){
            if (_voxelEngineRenderGenData.VoxelRenderDefs.IsCreated)
                _voxelEngineRenderGenData.VoxelRenderDefs.Dispose();
            _lightTable.Dispose();
            _collisionShapes.Dispose();
            _variantTable.Dispose();
            _viewTable.Dispose();
            VoxelRenderDefBuffer?.Dispose();
            QuadBuffer?.Dispose();
            QuadTexPairBuffer?.Dispose();
            VolumeFogBuffer?.Dispose();
            for (int layer = 0; layer < _texTintBuffers.Length; layer++){
                _texTintBuffers[layer]?.Dispose();
                _texTintBuffers[layer] = null;
            }

            _tintMaskRegistry.DestroyArray();
            if (_emptyTintMasks) CoreUtils.Destroy(_emptyTintMasks);
            _emptyTintMasks = null;
            TintMaskArray = null;
            if (VoxelMap.IsCreated) VoxelMap.Dispose();
            _solidTexRegistry.DestroyArray();
            _transparentTexRegistry.DestroyArray();
            _foliageTexRegistry.DestroyArray();
        }

        /// <summary>
        ///     One <c>_VoxelVolumeFog</c> entry, as <c>VolumeFog</c> in TransparentVoxel.shader: the look of a liquid
        ///     (or depth-faded) surface. 36 bytes.
        /// </summary>
        internal struct VolumeFogDef{
            public float3 Tint; // multiplied onto the texture, or onto the biome water colour
            public float BiomeTint; // 1 = colour by the water layer of _VoxelBiomeTint (BiomeTintMap), 0 = texture colour
            public float DepthFade; // blocks of scene behind the surface over which alpha rises to DepthAlpha, 0 = off
            public float DepthAlpha; // alpha reached over DepthFade blocks, never below the surface alpha
            public float FlowSpeed; // pattern scroll in blocks per second
            public float PatternStrength; // 0 = flat colour, 1 = full light/dark texture pattern
            public float Sight; // the liquid's fog length (1 / its underwater fog density) in blocks, 0 = none
        }

        //TODO: Compacting?
        private struct GPUVoxelDef{
            private uint MeshLayer;
            private uint AlwaysRenderAllFaces;
            private uint VolumeFog; // slot in _VoxelVolumeFog, 0 = none
            private uint Glow;
            private uint Collision;
            private uint2 shape_quad_indices_alwaysRender;
            private uint2 shape_quad_indices_right;
            private uint2 shape_quad_indices_left;
            private uint2 shape_quad_indices_up;
            private uint2 shape_quad_indices_down;
            private uint2 shape_quad_indices_front;
            private uint2 shape_quad_indices_back;
            private uint LightAttenuation; // the smooth light skips opaque (15) voxels
            private uint SurfaceAlpha; // unorm8
            private uint HidesNeighbourFaces; // full cube: a neighbour of the same or a lower layer skips its face
            private uint FloorHeight; // texels of a box on the block's floor across the block (snow layer, slab, cube); 0 = other shape
            private uint AlphaCutout; // hard alpha edge, cut-out pass
            private uint Liquid; // the top layer's surface sits lower
            private uint BaseId; // the base voxel: turned variants of one block count as the same block
            private uint RandomOffset; // VoxelRandomOffset (bits 0-1), RandomRotationBit: the always-drawn quads shift and turn by a hash of the column
            private uint InLiquid; // an in-liquid variant's liquid, drawn around it and counted for faces and the surface; 0 = none
            private uint Wind; // how a plant sways (WindWord), 0 = it stands still
            private uint OpenSides; // the sides a slab or stairs leave open, one bit each

            public GPUVoxelDef(Voxel.VoxelDef def, byte lightAttenuation, ushort baseId, uint wind, uint openSides){
                MeshLayer = (uint)def.MeshLayer;
                AlwaysRenderAllFaces = def.AlwaysRenderAllFaces ? 1u : 0u;
                VolumeFog = def.VolumeFog;
                Glow = def.Glow;
                Collision = def.Collision ? 1u : 0u;
                shape_quad_indices_alwaysRender = def.Always;
                shape_quad_indices_right = def.Right;
                shape_quad_indices_left = def.Left;
                shape_quad_indices_up = def.Up;
                shape_quad_indices_down = def.Down;
                shape_quad_indices_front = def.Front;
                shape_quad_indices_back = def.Back;
                LightAttenuation = lightAttenuation;
                SurfaceAlpha = def.SurfaceAlpha;
                HidesNeighbourFaces = def.HidesNeighbourFaces ? 1u : 0u;
                FloorHeight = def.FloorHeight;
                AlphaCutout = def.AlphaCutout ? 1u : 0u;
                Liquid = def.Liquid ? 1u : 0u;
                BaseId = baseId;
                RandomOffset = (uint)def.RandomOffset | (def.RandomRotation ? (uint)RandomRotationBit : 0u);
                InLiquid = def.InLiquid;
                Wind = wind;
                OpenSides = openSides;
            }
        }
    }
}
