using System.Collections.Generic;
using Engine.Scripts.Render;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Unity.Mathematics;

namespace Engine.Scripts.VoxelConfig.Registry{
    /// <summary>
    ///     What holds every voxel id and which ids make one plant, resolved from the plant assets (<see cref="VoxelPlant" />)
    ///     when the registry is finalised. Read by player and console edits; the renderer gets which plants sway from it
    ///     (<see cref="WindKindOf" />, <see cref="SwayStackOf" />). The generator never reads it.
    /// </summary>
    public sealed class VoxelPlantTable{
        /// <summary>A plant asset with its voxels as base ids.</summary>
        private sealed class Plant{
            public VoxelPlantForm Form;
            public VoxelHolder HoldsOn;
            public VoxelSupport Support;
            public ushort FloatsOn;
            public int MaxDry;
            public VoxelPlantSway Sway;
            public PlantWindKind Wind;

            // The entry first: the only voxel, the sizes from the smallest, or middle, tip, neck and root (0 for none)
            public ushort[] Voxels;

            public ushort Entry => Voxels[0];
        }

        // Places in Voxels of a column
        private const int Tip = 1, Neck = 2, Root = 3;

        private readonly VoxelRegistry _registry;
        private readonly List<Plant> _plants = new(){ null };

        // Per id: its plant (0 for a block), the step to the cell that holds it, and what it is to the plants on it
        private readonly ushort[] _plantOf;
        private readonly int3[] _toHolder;
        private readonly VoxelHolder[] _holder;

        internal VoxelPlantTable(VoxelRegistry registry, int count, IEnumerable<VoxelPlant> plants){
            _registry = registry;
            _plantOf = new ushort[count];
            _toHolder = new int3[count];
            _holder = new VoxelHolder[count];

            foreach (VoxelPlant plant in plants)
                if (plant)
                    Add(plant);

            // The turned and in-liquid variants after the base voxels they belong to
            for (int i = 1; i < count; i++){
                ushort id = (ushort)i;
                _plantOf[i] = _plantOf[registry.BaseOf(id)];
                if (!registry.TryGet(id, out Voxel voxel)) continue;
                // What needs a hold itself (a cactus) holds nothing else
                if (_plantOf[i] == 0) _holder[i] = HolderOf(voxel, registry.GetVoxelGenData().VoxelRenderDefs[i]);
                else _toHolder[i] = ToHolder(_plants[_plantOf[i]].Support, voxel.facing, registry.OrientationOf(id));
            }
        }

        private void Add(VoxelPlant asset){
            Voxel[] voxels = asset.form switch{
                VoxelPlantForm.Sizes => Sizes(asset),
                VoxelPlantForm.Column => new[]{ asset.voxel, asset.tip, asset.neck, asset.root },
                _ => new[]{ asset.voxel }
            };
            ushort[] ids = new ushort[voxels.Length];
            string problem = Problem(asset);
            for (int i = 0; i < voxels.Length && problem == null; i++){
                Voxel voxel = voxels[i];
                if (!voxel){
                    // Only a column's neck and root may be missing
                    if (asset.form != VoxelPlantForm.Column || i < Neck) problem = "a voxel is missing";
                }
                else if (!_registry.TryGetIdOf(voxel, out ids[i])) problem = $"'{voxel.name}' is not registered";
                else if (_plantOf[ids[i]] != 0) problem = $"'{voxel.name}' belongs to another plant";
                else if (System.Array.IndexOf(ids, ids[i]) < i) problem = $"'{voxel.name}' is named twice";
                else if (voxel.facing != voxels[0].facing || voxel.topBottom != voxels[0].topBottom || voxel.inLiquid != voxels[0].inLiquid)
                    problem = $"'{voxel.name}' turns or stands in a liquid differently from '{voxels[0].name}'";
            }

            ushort liquid = 0;
            if (problem == null && asset.support == VoxelSupport.Liquid && !_registry.TryGetIdOf(asset.floatsOn, out liquid))
                problem = "the liquid it floats on is not registered";
            if (problem != null){
                VoxelEngineLogger.Warn<VoxelPlantTable>($"Plant '{asset.name}': {problem}; its voxels stay plain blocks.");
                return;
            }

            ushort index = (ushort)_plants.Count;
            _plants.Add(new Plant{
                Form = asset.form, Support = asset.support, HoldsOn = asset.support == VoxelSupport.Liquid ? VoxelHolder.None : asset.holdsOn,
                Sway = asset.sway, Wind = WindOf(asset), FloatsOn = liquid, MaxDry = asset.form == VoxelPlantForm.Column ? asset.maxDry : 0, Voxels = ids
            });
            foreach (ushort id in ids)
                if (id != 0)
                    _plantOf[id] = index;
        }

        private static Voxel[] Sizes(VoxelPlant asset){
            List<Voxel> sizes = new(){ asset.voxel };
            if (asset.larger != null) sizes.AddRange(asset.larger);
            return sizes.ToArray();
        }

        private static string Problem(VoxelPlant asset){
            if (asset.support == VoxelSupport.None) return "it has no support";
            if (asset.sway != VoxelPlantSway.None && asset.support is not (VoxelSupport.Ground or VoxelSupport.Ceiling))
                return "a plant that sways stands on the ground or hangs from the ceiling";
            return asset.form switch{
                VoxelPlantForm.Column when asset.support is VoxelSupport.Wall or VoxelSupport.Liquid => "a column stands on the ground or hangs from the ceiling",
                VoxelPlantForm.Connected when asset.support != VoxelSupport.Ground => "connected voxels stand on the ground",
                _ => null
            };
        }

        private static PlantWindKind WindOf(VoxelPlant asset){
            return asset.sway == VoxelPlantSway.None ? PlantWindKind.None :
                asset.support == VoxelSupport.Ceiling ? PlantWindKind.Hanging :
                asset.voxel.onlyInLiquid ? PlantWindKind.InWater : PlantWindKind.Standing;
        }

        /// <summary>What a voxel is to the plants on it: nothing unless it has collision and fills its cell.</summary>
        private static VoxelHolder HolderOf(Voxel voxel, in Voxel.VoxelDef def){
            if (!def.Collision || !def.HidesNeighbourFaces || def.Liquid) return VoxelHolder.None;
            if (voxel.category == VoxelCategory.Building) return VoxelHolder.Built;
            if (voxel.category == VoxelCategory.Wood) return VoxelHolder.Wood;
            if (voxel.meshLayer == MeshLayer.Transparent)
                return voxel.category == VoxelCategory.Plants ? VoxelHolder.Leaves : VoxelHolder.Built;
            return voxel.PlantGround switch{
                VoxelPlantGround.Soil => VoxelHolder.Soil,
                VoxelPlantGround.Sand => VoxelHolder.Sand,
                _ => VoxelHolder.Rock
            };
        }

        private static int3 ToHolder(VoxelSupport support, VoxelFacing facing, byte orientation){
            return support switch{
                VoxelSupport.Ceiling => new int3(0, 1, 0),
                VoxelSupport.GroundOrCeiling when (orientation & VoxelOrientation.UpsideDown) != 0 => new int3(0, 1, 0),
                VoxelSupport.Wall => math.mul(VoxelOrientation.Rotation(facing, orientation), new int3(0, 0, -1)),
                _ => new int3(0, -1, 0)
            };
        }

        private Plant PlantOf(ushort id){
            return id < _plantOf.Length ? _plants[_plantOf[id]] : null;
        }

        /// <summary>The side <paramref name="id" /> holds on to; <see cref="VoxelSupport.None" /> for a block.</summary>
        public VoxelSupport SupportOf(ushort id){
            return PlantOf(id)?.Support ?? VoxelSupport.None;
        }

        /// <summary>The step from a cell with <paramref name="id" /> to the cell that holds it.</summary>
        public int3 ToHolder(ushort id){
            return id < _toHolder.Length ? _toHolder[id] : int3.zero;
        }

        /// <summary>What <paramref name="id" /> is to the voxels that hold on to it.</summary>
        public VoxelHolder HolderOf(ushort id){
            return id < _holder.Length ? _holder[id] : VoxelHolder.None;
        }

        /// <summary>The full blocks that hold <paramref name="id" />.</summary>
        public VoxelHolder HoldsOn(ushort id){
            return PlantOf(id)?.HoldsOn ?? VoxelHolder.None;
        }

        /// <summary>The base id of the liquid it floats on; 0 for none.</summary>
        public ushort FloatsOn(ushort id){
            return PlantOf(id)?.FloatsOn ?? 0;
        }

        /// <summary>Whether the same voxel right above holds it as well (<see cref="VoxelPlantForm.Strand" />).</summary>
        public bool HangsOnItself(ushort id){
            return PlantOf(id)?.Form == VoxelPlantForm.Strand;
        }

        /// <summary>Whether a connected group of it is held as one (<see cref="VoxelPlantForm.Connected" />).</summary>
        public bool HoldsTogether(ushort id){
            return PlantOf(id)?.Form == VoxelPlantForm.Connected;
        }

        /// <summary>Whether <paramref name="id" /> is one of several sizes of a plant (<see cref="VoxelPlantForm.Sizes" />).</summary>
        public bool HasSizes(ushort id){
            return PlantOf(id)?.Form == VoxelPlantForm.Sizes;
        }

        /// <summary>The base id of the next larger size; 0 when it is fully grown or has no sizes.</summary>
        public ushort NextSize(ushort id){
            if (!HasSizes(id)) return 0;
            ushort[] sizes = PlantOf(id).Voxels;
            int next = System.Array.IndexOf(sizes, _registry.BaseOf(id)) + 1;
            return next < sizes.Length ? sizes[next] : (ushort)0;
        }

        /// <summary>Whether <paramref name="id" /> is a piece of a stacked plant (<see cref="VoxelPlantForm.Column" />).</summary>
        public bool IsStacked(ushort id){
            return PlantOf(id)?.Form == VoxelPlantForm.Column;
        }

        /// <summary>How <paramref name="id" /> moves in the wind; <see cref="PlantWindKind.None" /> for what stands still.</summary>
        public PlantWindKind WindKindOf(ushort id){
            return PlantOf(id)?.Wind ?? PlantWindKind.None;
        }

        /// <summary>How much of the wind <paramref name="id" /> takes.</summary>
        public VoxelPlantSway SwayOf(ushort id){
            return PlantOf(id)?.Sway ?? VoxelPlantSway.None;
        }

        /// <summary>
        ///     A number that the pieces of one swaying stacked plant share, 0 for everything else. How far a piece sways
        ///     follows from the pieces above and below it, so an edit changes the points of the pieces up to
        ///     <see cref="Utils.VoxelRenderConstants.WindPiecesMax" /> away.
        /// </summary>
        public int SwayStackOf(ushort id){
            return PlantOf(id) is{ Form: VoxelPlantForm.Column or VoxelPlantForm.Strand } plant && plant.Wind != PlantWindKind.None
                ? _plantOf[id] : 0;
        }

        /// <summary>The most pieces of a stacked plant outside a liquid (<see cref="VoxelPlant.maxDry" />); 0 for any number.</summary>
        public int MaxDry(ushort id){
            return PlantOf(id)?.MaxDry ?? 0;
        }

        /// <summary>Whether both are pieces of one stacked plant that grow the same way.</summary>
        public bool SameStack(ushort a, ushort b){
            return IsStacked(a) && b < _plantOf.Length && _plantOf[a] == _plantOf[b] && _toHolder[a].Equals(_toHolder[b]);
        }

        /// <summary>
        ///     The base voxel the player has in the inventory for <paramref name="id" />: one for all pieces or sizes of a
        ///     plant (<see cref="VoxelPlant.voxel" />), else the id's own base.
        /// </summary>
        public ushort EntryOf(ushort id){
            return PlantOf(id)?.Entry ?? _registry.BaseOf(id);
        }

        /// <summary>
        ///     The base id of the piece in cell <paramref name="index" /> (0 = the holding end) of a stacked plant
        ///     <paramref name="length" /> cells long: the tip at the free end, the neck behind it, the root at the holding end
        ///     once those two have their cells, the middle everywhere else.
        /// </summary>
        public ushort PieceAt(ushort id, int index, int length){
            if (!IsStacked(id)) return EntryOf(id);
            ushort[] pieces = PlantOf(id).Voxels;
            return index >= length - 1 ? pieces[Tip] :
                index == length - 2 && pieces[Neck] != 0 ? pieces[Neck] :
                index == 0 && pieces[Root] != 0 ? pieces[Root] : pieces[0];
        }
    }
}
