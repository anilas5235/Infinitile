#ifndef VOXEL_GPU_CONSTANTS_INCLUDED
#define VOXEL_GPU_CONSTANTS_INCLUDED

// ─────────────────────────────────────────────────────────────────────────────
// Compile-time constants shared with the C# side. Each define mirrors the constant of the same meaning in
// Engine.Scripts.Utils.VoxelRenderConstants (named in the comment); GpuConstantsTests parses this file and
// fails when a value drifts. Values only, no expressions: the test reads them literally.
// ─────────────────────────────────────────────────────────────────────────────

// Points per render page (PointsPerPage)
#define POINTS_PER_PAGE 256u

// A point's quad is drawn indexed: four corner vertices and two triangles of three indices each (VerticesPerQuad,
// IndicesPerQuad)
#define VERTICES_PER_QUAD 4u
#define INDICES_PER_QUAD 6u

// Flat chunk index x * 32 * 512 + z * 512 + y (ChunkIndexShiftX, ChunkIndexShiftZ)
#define CHUNK_INDEX_SHIFT_X 14
#define CHUNK_INDEX_SHIFT_Z 9

// Blocks along each axis of a partition, and partitions of a chunk (VoxelConstants.PartitionWidth, PartitionsPerChunk)
#define PARTITION_SIZE 32
#define PARTITIONS_PER_CHUNK 16

// Interval store pages of 512 elements (CompPageShift, CompPageMask)
#define COMP_PAGE_SHIFT 9
#define COMP_PAGE_MASK 511

// MeshLayer.Solid (MeshLayerSolid)
#define MESH_LAYER_SOLID 0

// MeshLayer.Transparent (MeshLayerTransparent)
#define MESH_LAYER_TRANSPARENT 1

// Volume fog slots fit in 6 bits of PointData.packed.z; the two bits above are point flags (VolumeFogSlotMask)
#define VOLUME_FOG_SLOT_MASK 63u

// Partition build: the chunks of a build in PartitionBuildRequest order (PrepChunks), and the decompressed box,
// the partition plus a 1-voxel border, BOX_SIZE voxels along each axis (PrepBoxSize)
#define PREP_CHUNKS 9
#define BOX_SIZE 34

// Thread group sizes; the C# side sizes its dispatches with them
#define PREP_BOX_THREADS 64 // BuildPrepBox, one box column per thread (PrepBoxThreads)
#define BUILD_POINTS_THREADS 4 // BuildPoints, per axis (BuildPointsThreads)
#define COPY_INTERVALS_THREADS 64 // CopyIntervals (CopyIntervalsThreads)
#define COPY_POINTS_THREADS 256 // CopyPoints, one point per thread, equals POINTS_PER_PAGE (CopyPointsThreads)
#define CULL_THREADS 128 // CullPages (CullThreads)

// Random rotation flag in VoxelDef.RandomOffset, above the two offset-mode bits (RandomRotationBit)
#define RANDOM_ROTATION_BIT 4

// Wind word of a voxel (VoxelDef.Wind): how the plant moves in the lowest two bits (WindStanding...), then the blocks to its
// free end that its shape adds (WindExtraShift, 3 bits), then the number the pieces of a stacked plant share
// (WindStackShift). A point carries the kind and up to WIND_PIECES_MAX pieces each way (WindPiecesMax).
#define WIND_NONE 0
#define WIND_STANDING 1
#define WIND_IN_WATER 2
#define WIND_HANGING 3
#define WIND_EXTRA_SHIFT 2
#define WIND_STACK_SHIFT 5
#define WIND_PIECES_MAX 7

// Flags word of a quad (QuadData.flags): glow, least block light, no ambient occlusion, inset (QuadGlowMask,
// QuadEmissionShift, QuadFlagNoAo, QuadFlagInset)
#define QUAD_GLOW_MASK 255
#define QUAD_EMISSION_SHIFT 8
#define QUAD_FLAG_NO_AO 4096
#define QUAD_FLAG_INSET 8192

// Render layers of a partition's points: solid, transparent, foliage, cut-out (RenderLayerCount)
#define RENDER_LAYER_COUNT 4

// Face directions of a solid point's quad, grouped in the render pages: 0 +x, 1 -x, 2 +y, 3 -y, 4 +z, 5 -z on an axis
// plane, 6 any other (FaceDirectionCount, FaceDirectionOther)
#define FACE_DIRECTION_COUNT 7
#define FACE_DIRECTION_OTHER 6

// Groups the points of a partition are sorted by in their render pages: the solid points by face direction (0 to 6), the
// cut-out points (leaves) by whether the face lies between two leaf blocks (get_leaf_inner), those last
// (PointGroupLeaf, PointGroupLeafInner, PointGroupCount)
#define POINT_GROUP_LEAF 7
#define POINT_GROUP_LEAF_INNER 8
#define POINT_GROUP_COUNT 9

// Cave biome cells of a chunk (WorldGen.Caves.CaveBiomes): blocks along a cell, cells along x and z with the shift from a
// cell to its chunk, cells upwards, words of a chunk with four cells each, and the cave biomes (Cell, CellsXZ, CellsY, Cells, Count)
#define CAVE_CELL_SIZE 8
#define CAVE_CELLS_XZ 4
#define CAVE_CELLS_XZ_SHIFT 2
#define CAVE_CELLS_Y 48
#define CAVE_CHUNK_WORDS 192u
#define CAVE_BIOME_COUNT 5

#endif
