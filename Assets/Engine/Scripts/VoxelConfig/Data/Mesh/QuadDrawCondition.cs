namespace Engine.Scripts.VoxelConfig.Data.Mesh{
    /// <summary>
    ///     When a quad of a voxel model is drawn: always, or only when the neighbour on that side leaves the face open
    ///     (a model face's <c>cullface</c>). A culled quad takes the smooth light of the neighbour it faces, an
    ///     always-drawn quad the voxel's own light.
    /// </summary>
    public enum QuadDrawCondition{
        /// <summary>Draw the quad always.</summary>
        Always,

        /// <summary>Draw the quad when the face points up.</summary>
        Up,

        /// <summary>Draw the quad when the face points down.</summary>
        Down,

        /// <summary>Draw the quad when the face points forward.</summary>
        Forward,

        /// <summary>Draw the quad when the face points backward.</summary>
        Backward,

        /// <summary>Draw the quad when the face points left.</summary>
        Left,

        /// <summary>Draw the quad when the face points right.</summary>
        Right
    }
}
