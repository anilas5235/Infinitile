using System;
using static Engine.Scripts.Utils.VoxelConstants;

namespace Engine.Scripts.Data{
    /// <summary>
    ///     When the links of a chunk's partitions count (AD-401): a partition opens in the moment one of its faces may
    ///     change and closes only once the mesh with that change is drawn. Until then one would look through a gap of the
    ///     old mesh at something that is left out. The same gap opens when the neighbour is the late one, so both have to be
    ///     there (<see cref="Settled" />). The versions are numbers that grow with every write to any chunk.
    /// </summary>
    internal sealed class ChunkViewLinks{
        private const int Never = -1;
        private readonly int[] _changed = new int[PartitionsPerChunk]; // the last write that may change a face of it
        private readonly int[] _own = new int[PartitionsPerChunk]; // the last write to its own voxels
        private readonly int[] _drawn = new int[PartitionsPerChunk]; // what the drawn mesh was built from
        private readonly int[] _linked = new int[PartitionsPerChunk]; // what the links were made from
        private bool _hasLinks;

        /// <summary>The last write to the chunk's voxels.</summary>
        internal int Written{ get; private set; }

        /// <summary>The write up to which the renderer has the chunk's voxels.</summary>
        internal int Uploaded{ get; private set; }

        /// <summary>A chunk came in.</summary>
        /// <param name="version">The write that brought it.</param>
        /// <param name="hasLinks">Whether links made from its voxels came with it.</param>
        /// <param name="occupied">The partitions that hold a voxel, a bit each; the others have nothing to draw.</param>
        internal void Load(int version, bool hasLinks, uint occupied){
            _hasLinks = hasLinks;
            Written = version;
            Uploaded = Never;
            Array.Fill(_changed, version);
            Array.Fill(_linked, version);
            Array.Fill(_drawn, Never);
            for (int y = 0; y < PartitionsPerChunk; y++) _own[y] = (occupied & (1u << y)) != 0 ? version : Never;
        }

        /// <summary>A voxel of partition <paramref name="y" /> was written.</summary>
        internal void Write(int y, int version){
            Written = version;
            _own[y] = version;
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
        /// <returns>True when the mesh shows the partition's voxels as they are and the links are older: they have to be made again.</returns>
        internal bool Draw(int y, int version){
            _drawn[y] = version;
            return _hasLinks && version >= _own[y] && _linked[y] < _own[y];
        }

        /// <summary>The mesh of partition <paramref name="y" /> is not drawn any more.</summary>
        internal void Release(int y){
            _drawn[y] = Never;
        }

        /// <summary>
        ///     The partitions whose links are older than their voxels, a bit each. One walk over the chunk's runs makes them
        ///     all, so the first of them that is drawn takes the others along: a big fill walks once instead of once per
        ///     partition. Links made before their mesh is drawn do not count yet (<see cref="Count" />).
        /// </summary>
        internal uint Stale(){
            uint stale = 0;
            for (int y = 0; y < PartitionsPerChunk; y++)
                if (_linked[y] < _own[y])
                    stale |= 1u << y;
            return stale;
        }

        /// <summary>The links of partition <paramref name="y" /> were made from the voxels as they are now.</summary>
        internal void Link(int y){
            _linked[y] = _own[y];
        }

        /// <summary>
        ///     Whether partition <paramref name="y" /> shows every write of its own that may have changed a face of a partition
        ///     beside it, or never had a voxel. The faces beside it are hidden by its voxels, not by what is drawn of it, so
        ///     before that a view may pass where they are missing.
        /// </summary>
        /// <param name="y">The partition.</param>
        /// <param name="besideChanged">The last write that may have changed a face of the partition beside it.</param>
        internal bool Settled(int y, int besideChanged){
            return _drawn[y] >= Math.Min(_own[y], besideChanged);
        }

        /// <summary>The last write that may have changed a face of partition <paramref name="y" />.</summary>
        internal int Changed(int y){
            return _changed[y];
        }

        /// <summary>
        ///     Whether partition <paramref name="y" /> never held a voxel since its chunk came in: it draws nothing and a view
        ///     passes it, whatever happens beside it.
        /// </summary>
        internal bool Empty(int y){
            return _own[y] == Never;
        }

        /// <summary>
        ///     Whether the links of partition <paramref name="y" /> count as far as it knows itself; its neighbours must be
        ///     <see cref="Settled" /> too. Otherwise it is open.
        /// </summary>
        internal bool Count(int y){
            return _hasLinks && _drawn[y] >= _changed[y] && _linked[y] >= _own[y];
        }
    }
}
