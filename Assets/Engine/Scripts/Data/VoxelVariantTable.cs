using System;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Unity.Collections;

namespace Engine.Scripts.Data{
    /// <summary>
    ///     Base voxel and orientation of every voxel id, the variant id of every base and orientation, and the
    ///     dry and in-liquid form of every id, for Burst code. Built by the voxel registry: base voxels keep their ids,
    ///     their turned variants follow after all bases (see <see cref="VoxelOrientation" />), and the in-liquid
    ///     variants of every base and turned id after those, and last the height variants of the layered voxels
    ///    . Variant ids depend on the package, so callers resolve them here at bake or test time and never
    ///     store them.
    /// </summary>
    public struct VoxelVariantTable : IDisposable{
        [ReadOnly] private NativeArray<ushort> _baseOf;
        [ReadOnly] private NativeArray<byte> _orientationOf;

        // VoxelOrientation.Slots entries per base id; an orientation the base does not have holds the base id
        [ReadOnly] private NativeArray<ushort> _variants;

        // The dry id of every id (itself for a dry one), and the in-liquid id of every id (0 for a dry id without one)
        [ReadOnly] private NativeArray<ushort> _dryOf;
        [ReadOnly] private NativeArray<ushort> _inLiquidOf;

        // The layers of every id (0 = not layered), and per base its count and the id of its two-layer variant;
        // the height variants of one base have consecutive ids
        [ReadOnly] private NativeArray<byte> _layersOf;
        [ReadOnly] private NativeArray<byte> _layerCount;
        [ReadOnly] private NativeArray<ushort> _twoLayers;

        public VoxelVariantTable(int voxelCount, int baseCount, Allocator allocator){
            _baseOf = new NativeArray<ushort>(voxelCount, allocator);
            _orientationOf = new NativeArray<byte>(voxelCount, allocator);
            _variants = new NativeArray<ushort>(baseCount * VoxelOrientation.Slots, allocator);
            _dryOf = new NativeArray<ushort>(voxelCount, allocator);
            _inLiquidOf = new NativeArray<ushort>(voxelCount, allocator);
            _layersOf = new NativeArray<byte>(voxelCount, allocator);
            _layerCount = new NativeArray<byte>(baseCount, allocator);
            _twoLayers = new NativeArray<ushort>(baseCount, allocator);
            for (int id = 0; id < voxelCount; id++) _baseOf[id] = _dryOf[id] = (ushort)id;
            for (int i = 0; i < _variants.Length; i++) _variants[i] = (ushort)(i / VoxelOrientation.Slots);
        }

        public bool IsCreated => _baseOf.IsCreated;

        /// <summary>Number of voxel ids, variants included.</summary>
        public int Count => _baseOf.Length;

        /// <summary>Number of base voxel ids; every id below it is a base.</summary>
        public int BaseCount => _variants.Length / VoxelOrientation.Slots;

        /// <summary>Records a variant; the registry calls it once per variant id.</summary>
        public void SetVariant(ushort id, ushort baseId, byte orientation){
            _baseOf[id] = baseId;
            _orientationOf[id] = orientation;
            _variants[baseId * VoxelOrientation.Slots + orientation] = id;
        }

        /// <summary>
        ///     Records an in-liquid variant of the dry id <paramref name="dryId" />, after that id's own
        ///     <see cref="SetVariant" />; it shares the dry id's base and orientation.
        /// </summary>
        public void SetInLiquid(ushort id, ushort dryId){
            _baseOf[id] = _baseOf[dryId];
            _orientationOf[id] = _orientationOf[dryId];
            _dryOf[id] = dryId;
            _inLiquidOf[dryId] = id;
            _inLiquidOf[id] = id;
        }

        /// <summary>
        ///     Records a layered voxel's id with <paramref name="layers" /> layers: once for the base (1), then its
        ///     height variants in order, with consecutive ids.
        /// </summary>
        public void SetLayers(ushort id, ushort baseId, byte layers){
            _baseOf[id] = baseId;
            _layersOf[id] = layers;
            if (layers == 2) _twoLayers[baseId] = id;
            if (layers > _layerCount[baseId]) _layerCount[baseId] = layers;
        }

        /// <summary>Records an id that stands for a voxel nobody knows and looks and acts like <paramref name="baseId" />.</summary>
        public void SetUnknown(ushort id, ushort baseId){
            _baseOf[id] = baseId;
        }

        /// <summary>The layers of an id of a layered voxel, 1 … its count; 0 for any other id.</summary>
        public readonly int LayersOf(ushort id){
            return id < _layersOf.Length ? _layersOf[id] : 0;
        }

        /// <summary>The number of heights of a layered base voxel; 0 for any other id.</summary>
        public readonly int LayerCount(ushort baseId){
            return baseId < _layerCount.Length ? _layerCount[baseId] : 0;
        }

        /// <summary>The id of a layered base voxel with <paramref name="layers" /> layers; 0 outside 1 … its count.</summary>
        public readonly ushort WithLayers(ushort baseId, int layers){
            int count = LayerCount(baseId);
            if (layers < 1 || layers > count) return 0;
            return layers == 1 ? baseId : (ushort)(_twoLayers[baseId] + layers - 2);
        }

        /// <summary>The dry form of an id: the id itself unless it is an in-liquid variant.</summary>
        public readonly ushort DryOf(ushort id){
            return id < _dryOf.Length ? _dryOf[id] : id;
        }

        /// <summary>The in-liquid form of an id (itself for an in-liquid variant); 0 when it has none.</summary>
        public readonly ushort InLiquidOf(ushort id){
            return id < _inLiquidOf.Length ? _inLiquidOf[id] : (ushort)0;
        }

        /// <summary>The base voxel of an id; a base (or an unknown id) is its own base.</summary>
        public readonly ushort BaseOf(ushort id){
            return id < _baseOf.Length ? _baseOf[id] : id;
        }

        /// <summary>The orientation of an id; 0 for a base.</summary>
        public readonly byte OrientationOf(ushort id){
            return id < _orientationOf.Length ? _orientationOf[id] : (byte)0;
        }

        /// <summary>
        ///     The id of a base voxel in an orientation; the base id itself when the base has no such orientation (a
        ///     trunk voxel without an axis mode stays upright).
        /// </summary>
        public readonly ushort VariantOf(ushort baseId, byte orientation){
            int slot = baseId * VoxelOrientation.Slots + orientation;
            return orientation < VoxelOrientation.Slots && slot < _variants.Length ? _variants[slot] : baseId;
        }

        public void Dispose(){
            if (_baseOf.IsCreated) _baseOf.Dispose();
            if (_orientationOf.IsCreated) _orientationOf.Dispose();
            if (_variants.IsCreated) _variants.Dispose();
            if (_dryOf.IsCreated) _dryOf.Dispose();
            if (_inLiquidOf.IsCreated) _inLiquidOf.Dispose();
            if (_layersOf.IsCreated) _layersOf.Dispose();
            if (_layerCount.IsCreated) _layerCount.Dispose();
            if (_twoLayers.IsCreated) _twoLayers.Dispose();
        }
    }
}
