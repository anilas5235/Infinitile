using System;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Unity.Mathematics;

namespace Engine.Scripts.VoxelConfig.Registry{
    /// <summary>
    ///     What holds every voxel id and which ids make one stacked plant, resolved from the voxel assets
    ///     (<see cref="Voxel.support" />, <see cref="Voxel.holdsOn" />, <see cref="Voxel.stackTip" />) when the registry is
    ///     finalised. Read by player and console edits only, never by the generator or the mesher.
    /// </summary>
    public sealed class VoxelPlantTable{
        private readonly VoxelRegistry _registry;

        // Per id
        private readonly VoxelSupport[] _support;
        private readonly VoxelHolder[] _holdsOn, _holder;
        private readonly int3[] _toHolder;
        private readonly bool[] _hangsOnItself, _holdsTogether;
        private readonly ushort[] _floatsOn;

        // Per id: the base id of the stacked plant's middle; 0 for a voxel that is no piece of one
        private readonly ushort[] _stack;

        // Per base id: the next larger stage and the smallest one; 0 for none
        private readonly ushort[] _nextStage, _firstStage;

        internal VoxelPlantTable(VoxelRegistry registry, int count){
            _registry = registry;
            _support = new VoxelSupport[count];
            _holdsOn = new VoxelHolder[count];
            _holder = new VoxelHolder[count];
            _toHolder = new int3[count];
            _hangsOnItself = new bool[count];
            _holdsTogether = new bool[count];
            _floatsOn = new ushort[count];
            _stack = new ushort[count];

            // The plant each base voxel is a piece of, by its middle
            ushort[] middleOf = new ushort[registry.BaseCount];
            for (ushort id = 1; id < registry.BaseCount; id++)
                if (registry.TryGet(id, out Voxel middle) && middle.stackTip)
                    AddStack(id, middle, middleOf);

            _nextStage = new ushort[registry.BaseCount];
            _firstStage = new ushort[registry.BaseCount];
            AddStages(middleOf);

            for (int i = 1; i < count; i++){
                ushort id = (ushort)i, baseId = registry.BaseOf(id);
                if (!registry.TryGet(id, out Voxel voxel)) continue;
                // What needs a hold itself (a cactus) holds nothing else
                if (voxel.support == VoxelSupport.None) _holder[i] = HolderOf(voxel, registry.GetVoxelGenData().VoxelRenderDefs[i]);
                ushort stack = middleOf[baseId];
                // A piece holds on as its plant says
                if (stack != 0 && registry.TryGet(stack, out Voxel plant)) voxel = plant;
                if (voxel.support == VoxelSupport.None) continue;
                _stack[i] = stack;
                _support[i] = voxel.support;
                _holdsOn[i] = voxel.holdsOn;
                _hangsOnItself[i] = voxel.hangsOnItself && stack == 0;
                _holdsTogether[i] = voxel.holdsTogether && stack == 0 && voxel.support == VoxelSupport.Ground;
                _toHolder[i] = ToHolder(voxel, registry.OrientationOf(id));
                if (voxel.support == VoxelSupport.Liquid && voxel.floatsOn &&
                    registry.TryGetIdOf(voxel.floatsOn, out ushort liquid)) _floatsOn[i] = liquid;
            }
        }

        private void AddStack(ushort id, Voxel middle, ushort[] middleOf){
            if (middle.support is not (VoxelSupport.Ground or VoxelSupport.Ceiling or VoxelSupport.GroundOrCeiling)){
                VoxelEngineLogger.Warn<VoxelPlantTable>(
                    $"Stacked plant '{middle.name}' must hold on to the ground or the ceiling; its pieces stay single voxels.");
                return;
            }

            Voxel[] pieces = { middle, middle.stackTip, middle.stackNeck, middle.stackRoot };
            ushort[] ids = new ushort[pieces.Length];
            for (int i = 0; i < pieces.Length; i++){
                Voxel piece = pieces[i];
                if (!piece) continue;
                if (!_registry.TryGetIdOf(piece, out ids[i]) || middleOf[ids[i]] != 0 && middleOf[ids[i]] != id ||
                    piece.facing != middle.facing || piece.topBottom != middle.topBottom || piece.inLiquid != middle.inLiquid){
                    VoxelEngineLogger.Warn<VoxelPlantTable>(
                        $"Stacked plant '{middle.name}': the piece '{piece.name}' is not registered, belongs to another plant, or turns or stands in a liquid differently; the pieces stay single voxels.");
                    return;
                }
            }

            foreach (ushort piece in ids)
                if (piece != 0)
                    middleOf[piece] = id;
        }

        private void AddStages(ushort[] middleOf){
            for (ushort id = 1; id < _registry.BaseCount; id++){
                if (!_registry.TryGet(id, out Voxel stage) || !stage.nextStage) continue;
                Voxel larger = stage.nextStage;
                if (!_registry.TryGetIdOf(larger, out ushort next) || next == id || _firstStage[next] != 0 || middleOf[id] != 0 || middleOf[next] != 0 ||
                    larger.facing != stage.facing || larger.topBottom != stage.topBottom || larger.inLiquid != stage.inLiquid ||
                    larger.support != stage.support){
                    VoxelEngineLogger.Warn<VoxelPlantTable>(
                        $"'{stage.name}': its next stage '{larger.name}' is not registered, has a stage before it already, is a piece of a stacked plant, or turns, holds or stands in a liquid differently; it does not grow.");
                    continue;
                }

                _nextStage[id] = next;
                _firstStage[next] = id;
            }

            // From the stage before each to the smallest one; stages in a ring have no smallest and do not grow
            ushort[] before = (ushort[])_firstStage.Clone();
            for (ushort id = 1; id < _registry.BaseCount; id++){
                if (before[id] == 0 && _nextStage[id] == 0) continue;
                ushort first = id;
                int steps = 0;
                while (before[first] != 0 && steps++ < before.Length) first = before[first];
                bool ring = before[first] != 0;
                _firstStage[id] = ring ? (ushort)0 : first;
                if (ring) _nextStage[id] = 0;
            }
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

        private static int3 ToHolder(Voxel voxel, byte orientation){
            return voxel.support switch{
                VoxelSupport.Ceiling => new int3(0, 1, 0),
                VoxelSupport.GroundOrCeiling when (orientation & VoxelOrientation.UpsideDown) != 0 => new int3(0, 1, 0),
                VoxelSupport.Wall => math.mul(VoxelOrientation.Rotation(voxel.facing, orientation), new int3(0, 0, -1)),
                _ => new int3(0, -1, 0)
            };
        }

        /// <summary>The side <paramref name="id" /> holds on to; <see cref="VoxelSupport.None" /> for a block.</summary>
        public VoxelSupport SupportOf(ushort id){
            return id < _support.Length ? _support[id] : VoxelSupport.None;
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
            return id < _holdsOn.Length ? _holdsOn[id] : VoxelHolder.None;
        }

        /// <summary>Whether the same voxel right above holds it as well (<see cref="Voxel.hangsOnItself" />).</summary>
        public bool HangsOnItself(ushort id){
            return id < _hangsOnItself.Length && _hangsOnItself[id];
        }

        /// <summary>Whether a connected group of it is held as one (<see cref="Voxel.holdsTogether" />).</summary>
        public bool HoldsTogether(ushort id){
            return id < _holdsTogether.Length && _holdsTogether[id];
        }

        /// <summary>The base id of the next larger stage (<see cref="Voxel.nextStage" />); 0 when it is fully grown or has no stages.</summary>
        public ushort NextStage(ushort id){
            ushort baseId = _registry.BaseOf(id);
            return baseId < _nextStage.Length ? _nextStage[baseId] : (ushort)0;
        }

        /// <summary>Whether <paramref name="id" /> is one of several stages of a plant.</summary>
        public bool HasStages(ushort id){
            ushort baseId = _registry.BaseOf(id);
            return baseId < _firstStage.Length && _firstStage[baseId] != 0;
        }

        /// <summary>The base id of the liquid it floats on; 0 for none.</summary>
        public ushort FloatsOn(ushort id){
            return id < _floatsOn.Length ? _floatsOn[id] : (ushort)0;
        }

        /// <summary>Whether <paramref name="id" /> is a piece of a stacked plant.</summary>
        public bool IsStacked(ushort id){
            return id < _stack.Length && _stack[id] != 0;
        }

        /// <summary>Whether both are pieces of one stacked plant that grow the same way.</summary>
        public bool SameStack(ushort a, ushort b){
            return IsStacked(a) && IsStacked(b) && _stack[a] == _stack[b] && _toHolder[a].Equals(_toHolder[b]);
        }

        /// <summary>
        ///     The base voxel the player has in the inventory for <paramref name="id" />: a stacked plant's middle for each
        ///     of its pieces, the smallest stage for each stage of a plant, else the id's own base.
        /// </summary>
        public ushort EntryOf(ushort id){
            if (IsStacked(id)) return _stack[id];
            ushort baseId = _registry.BaseOf(id);
            return HasStages(baseId) ? _firstStage[baseId] : baseId;
        }

        /// <summary>
        ///     The base id of the piece in cell <paramref name="index" /> (0 = the holding end) of a stacked plant
        ///     <paramref name="length" /> cells long: the tip at the free end, the neck behind it, the root at the holding end
        ///     once those two have their cells, the middle everywhere else.
        /// </summary>
        public ushort PieceAt(ushort id, int index, int length){
            ushort middleId = EntryOf(id);
            if (!IsStacked(id) || !_registry.TryGet(middleId, out Voxel middle)) return middleId;
            Voxel piece = index >= length - 1 ? middle.stackTip :
                index == length - 2 && middle.stackNeck ? middle.stackNeck :
                index == 0 && middle.stackRoot ? middle.stackRoot : middle;
            return _registry.TryGetIdOf(piece, out ushort pieceId) ? pieceId : middleId;
        }
    }
}
