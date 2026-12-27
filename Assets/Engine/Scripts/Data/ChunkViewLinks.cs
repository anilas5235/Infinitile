using System;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Data{
    /// <summary>
    ///     When the links of a chunk's partitions count (AD-401): a partition opens in the moment one of its faces may
    ///     change and closes only once the mesh with that change is drawn. Until then one would look through a gap of the
    ///     old mesh at something that is left out. The versions are numbers that grow with every write to any chunk.
    /// </summary>
    internal sealed class ChunkViewLinks{
        private const int Never = -1;
        private readonly int[] _changed = new int[PartitionsPerChunk]; // the last write that may change a face of it
        private readonly int[] _drawn = new int[PartitionsPerChunk]; // what the drawn mesh was built from
        private readonly int[] _linked = new int[PartitionsPerChunk]; // what the links were made from
        private bool _hasLinks;

        /// <summary>The last write to the chunk's voxels.</summary>
        internal int Written{ get; private set; }

        /// <summary>The write up to which the renderer has the chunk's voxels.</summary>
        internal int Uploaded{ get; private set; }

        /// <summary>A chunk came in with these voxels and, if it has any, links made from them.</summary>
        internal void Load(int version, bool hasLinks){
            _hasLinks = hasLinks;
            Written = version;
            Uploaded = Never;
            Array.Fill(_changed, version);
            Array.Fill(_linked, version);
            Array.Fill(_drawn, Never);
        }

        /// <summary>A voxel of partition <paramref name="y" /> was written.</summary>
        internal void Write(int y, int version){
            Written = version;
            _changed[y] = version;
        }

        /// <summary>A voxel next to partition <paramref name="y" /> was written, so its faces may change.</summary>
        internal void WriteNextTo(int y, int version){
            _changed[y] = version;
        }

        internal void Upload(){
            Uploaded = Written;
        }

        /// <summary>
        ///     The mesh of partition <paramref name="y" /> is drawn from now on.
        /// </summary>
        /// <param name="y">The partition.</param>
        /// <param name="version">The last write its build has seen, −1 when that is not known.</param>
        /// <returns>True when the mesh is up to date and the links are older: they have to be made again.</returns>
        internal bool Draw(int y, int version){
            _drawn[y] = version;
            return _hasLinks && version >= _changed[y] && _linked[y] < _changed[y];
        }

        /// <summary>The mesh of partition <paramref name="y" /> is not drawn any more.</summary>
        internal void Release(int y){
            _drawn[y] = Never;
        }

        /// <summary>The links of partition <paramref name="y" /> were made from the voxels as they are now.</summary>
        internal void Link(int y){
            _linked[y] = _changed[y];
        }

        /// <summary>Whether the links of partition <paramref name="y" /> count; otherwise it is open.</summary>
        internal bool Count(int y){
            return _hasLinks && _drawn[y] >= _changed[y] && _linked[y] >= _changed[y];
        }
    }
}
