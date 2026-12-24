using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Caves{
    /// <summary>
    ///     The forms of a crystal cluster in <see cref="CaveConfig.Clusters" />: the direction it grows in, away from the face it
    ///     sits on, times two, plus one for its second look (half a turn about that direction).
    /// </summary>
    public static class ClusterForms{
        /// <summary>The forms of a kind, the kinds, and the crystal caves' kind after the four of the geodes.</summary>
        public const int Count = 12, Kinds = 5, Gypsum = 4;

        /// <summary>
        ///     One of the faces a cluster can sit on, by <paramref name="roll" />: bit k of <paramref name="faces" /> set, the rock lies
        ///     at −z, −x, +z, +x, below, above, in the order of the voxel orientations' fronts.
        /// </summary>
        public static int Pick(int faces, uint roll){
            int nth = (int)((roll >> 1) % (uint)math.countbits(faces));
            for (; nth > 0; nth--) faces &= faces - 1;
            return 2 * math.tzcnt(faces) + (int)(roll & 1u);
        }
    }
}
