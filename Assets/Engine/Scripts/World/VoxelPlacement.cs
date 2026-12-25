using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Scripts.World{
    /// <summary>
    ///     Picks the orientation of a voxel the player places, like Minecraft: a log lies along the axis of the clicked
    ///     face, a facing voxel turns its front to the player, a top/bottom voxel goes to the half that was clicked.
    ///     Pure functions of the click and the cell; they read no world state.
    /// </summary>
    public static class VoxelPlacement{
        /// <summary>
        ///     The voxel id to place for a base voxel: its variant for the click. A variant passed in is placed as its
        ///     base would be; a voxel without facing or top/bottom stays as it is.
        /// </summary>
        /// <param name="registry">The finalised voxel registry.</param>
        /// <param name="baseId">The voxel to place.</param>
        /// <param name="hitNormal">Normal of the clicked face.</param>
        /// <param name="hitPoint">Clicked point in world space.</param>
        /// <param name="lookDir">The player's view direction.</param>
        public static ushort Resolve(VoxelRegistry registry, ushort baseId, float3 hitNormal, float3 hitPoint,
            float3 lookDir){
            baseId = registry.BaseOf(baseId);
            if (!registry.TryGet(baseId, out Voxel voxel)) return baseId;
            return registry.VariantOf(baseId,
                Orientation(voxel.facing, voxel.topBottom, hitNormal, hitPoint, lookDir));
        }

        /// <summary>
        ///     The id to write when <paramref name="id" /> (a dry id, as <see cref="Resolve" /> gives it) goes into a
        ///     cell that holds <paramref name="current" />: its in-liquid variant when the cell holds the liquid it can
        ///     stand in (the liquid or an in-liquid variant of it), else the id itself; 0 (place nothing) for a voxel
        ///     that exists only in a liquid outside that liquid. A layered voxel (a snow layer) placed into a cell that
        ///     holds the same voxel stacks onto it: the layers add up, and one past the highest height becomes its
        ///     full block (eight snow layers make Snow).
        /// </summary>
        public static ushort InCell(VoxelRegistry registry, ushort id, ushort current){
            ushort stacked = Stacked(registry, id, current);
            if (stacked != 0) return stacked;
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs;
            ushort inLiquid = registry.InLiquidOf(id);
            if (inLiquid != 0 && defs.IsCreated && inLiquid < defs.Length &&
                LiquidIn(registry, current) == registry.BaseOf(defs[inLiquid].InLiquid))
                return inLiquid;
            return registry.TryGet(id, out Voxel voxel) && voxel.onlyInLiquid ? (ushort)0 : id;
        }

        /// <summary>
        ///     <paramref name="id" /> stacked onto <paramref name="current" /> when both are heights of one layered voxel:
        ///     the sum of their layers, at most its full block (or its highest height when it has none); 0 otherwise.
        /// </summary>
        public static ushort Stacked(VoxelRegistry registry, ushort id, ushort current){
            int add = registry.LayersOf(id), have = registry.LayersOf(current);
            if (add == 0 || have == 0 || registry.BaseOf(id) != registry.BaseOf(current)) return 0;
            int count = registry.GetVariantTable().LayerCount(registry.BaseOf(id));
            ushort full = registry.WithLayers(id, math.min(add + have, count + 1));
            return full != 0 ? full : registry.WithLayers(id, count);
        }

        /// <summary>
        ///     The cell a click on voxel <paramref name="clicked" /> in <paramref name="cell" /> places into: the clicked
        ///     cell itself when the clicked voxel gives way (it has no collision: grass, a flower, a coral) or when
        ///     <paramref name="placed" /> stacks onto it through its top (a snow layer clicked from above with snow); else
        ///     the cell in front of the clicked face.
        /// </summary>
        public static int3 PlaceCell(VoxelRegistry registry, ushort placed, ushort clicked, int3 cell, int3 normal){
            VoxelTarget target = registry.TargetOf(clicked);
            if (target.Targetable && !target.Collision) return cell;
            if (normal.y > 0 && Stacked(registry, placed, clicked) != 0) return cell;
            return cell + normal;
        }

        /// <summary>
        ///     Whether <paramref name="placed" /> may go into a cell that holds <paramref name="current" />: air, a liquid or
        ///     a voxel that gives way (no collision), or a voxel <paramref name="placed" /> stacks onto. A click on a box
        ///     that does not fill its cell (the top of a snow layer seen at a slant) can name a cell the ray never
        ///     crossed, so a solid voxel there is kept.
        /// </summary>
        public static bool CanReplace(VoxelRegistry registry, ushort placed, ushort current){
            return !registry.TargetOf(current).Collision || Stacked(registry, placed, current) != 0;
        }

        /// <summary>What a broken voxel leaves: the liquid an in-liquid variant stands in, else air.</summary>
        public static ushort AfterBreak(VoxelRegistry registry, ushort id){
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs;
            return defs.IsCreated && id < defs.Length ? defs[id].InLiquid : (ushort)0;
        }

        /// <summary>The base id of the liquid that fills a cell holding <paramref name="current" />; 0 for none.</summary>
        internal static ushort LiquidIn(VoxelRegistry registry, ushort current){
            NativeArray<Voxel.VoxelDef> defs = registry.GetVoxelGenData().VoxelRenderDefs;
            if (!defs.IsCreated || current >= defs.Length) return 0;
            if (defs[current].InLiquid != 0) return registry.BaseOf(defs[current].InLiquid);
            return defs[current].Liquid ? registry.BaseOf(current) : (ushort)0;
        }

        /// <summary>
        ///     The orientation (see <see cref="VoxelOrientation" />) for a click. Axis: the axis of the clicked face's
        ///     normal. Horizontal: the front faces the player, from the larger horizontal component of −lookDir.
        ///     Full: the same with y included, so looking steeply down gives front +Y. Top/bottom: the top face of a
        ///     block gives the lower half, its bottom face the upper half, and a side face the half the hit point lies
        ///     in. Ties break horizontal before vertical, then X before Z.
        /// </summary>
        public static byte Orientation(VoxelFacing facing, bool topBottom, float3 hitNormal, float3 hitPoint,
            float3 lookDir){
            int facingIndex = facing switch{
                VoxelFacing.Axis => Dominant(math.abs(hitNormal), true) switch{
                    0 => VoxelOrientation.AxisX,
                    1 => VoxelOrientation.AxisY,
                    _ => VoxelOrientation.AxisZ
                },
                VoxelFacing.Horizontal => Front(-lookDir, false),
                VoxelFacing.Full => Front(-lookDir, true),
                _ => 0
            };

            bool upper = topBottom && (hitNormal.y < -0.5f ||
                                       (hitNormal.y <= 0.5f && hitPoint.y - math.floor(hitPoint.y) > 0.5f));
            return VoxelOrientation.Make(facingIndex, upper);
        }

        /// <summary>Front facing towards <paramref name="toPlayer" />, from its dominant component.</summary>
        private static byte Front(float3 toPlayer, bool withY){
            return Dominant(math.abs(toPlayer), withY) switch{
                0 => toPlayer.x >= 0f ? VoxelOrientation.FrontPosX : VoxelOrientation.FrontNegX,
                1 => toPlayer.y >= 0f ? VoxelOrientation.FrontPosY : VoxelOrientation.FrontNegY,
                _ => toPlayer.z >= 0f ? VoxelOrientation.FrontPosZ : VoxelOrientation.FrontNegZ
            };
        }

        /// <summary>Axis (0 x, 1 y, 2 z) of the largest component; ties go to x, then z, then y.</summary>
        private static int Dominant(float3 size, bool withY){
            float horizontal = math.max(size.x, size.z);
            if (withY && size.y > horizontal) return 1;
            return size.x >= size.z ? 0 : 2;
        }
    }
}
