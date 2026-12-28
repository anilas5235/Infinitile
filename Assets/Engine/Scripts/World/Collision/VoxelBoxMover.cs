using System.Collections.Generic;
using Engine.Scripts.Utils;
using Unity.Mathematics;

namespace Engine.Scripts.World.Collision{
    /// <summary>The size of a body: an upright box that never turns, standing on its <c>feet</c> (the middle of its bottom).</summary>
    public struct BodyBox{
        /// <summary>Half the width, the same along x and z, in blocks.</summary>
        public float HalfWidth;

        public float Height;

        /// <summary>The highest edge the body walks up without a jump; it follows the ground down as far. 0: no steps.</summary>
        public float StepHeight;

        public BodyBox(float halfWidth, float height, float stepHeight){
            HalfWidth = halfWidth;
            Height = height;
            StepHeight = stepHeight;
        }
    }

    /// <summary>The liquid a body is in, in the column under its middle (<see cref="VoxelBoxMover.LiquidAt{T}" />).</summary>
    public struct BodyLiquid{
        /// <summary>How much of the body's height is in the liquid, in blocks; 0 when it is in none.</summary>
        public float Depth;

        /// <summary>How far above the feet the liquid's surface lies; infinite when it is further up than was looked for.</summary>
        public float Surface;

        /// <summary>How fast the body moves in it, see <see cref="CollisionShapes.LiquidOf" />.</summary>
        public float Speed;
    }

    /// <summary>What came of a <see cref="VoxelBoxMover.Move{T}" />.</summary>
    public struct BodyMoveResult{
        /// <summary>The feet after the move.</summary>
        public float3 Feet;

        /// <summary>The body stands on something.</summary>
        public bool Grounded;

        /// <summary>Something beside the body stopped part of the way.</summary>
        public bool HitWall;

        /// <summary>Something above the body stopped the way up.</summary>
        public bool HitCeiling;

        /// <summary>
        ///     The height the body gained or lost at once by steps, up positive: a picture that follows the body can ease
        ///     it in.
        /// </summary>
        public float Stepped;

        /// <summary>The voxels around the body are not loaded: it did not move.</summary>
        public bool Waiting;
    }

    /// <summary>
    ///     Moves a box through the voxels: one axis after the other, each cut at the first box in the way, long ways in
    ///     parts no longer than half the body's width, so nothing is passed through at any speed. Cells that are not
    ///     loaded and everything below the world are solid, everything above it is air. It knows no Transform and
    ///     allocates nothing; players, items and creatures share it.
    /// </summary>
    public static class VoxelBoxMover{
        /// <summary>Boxes that overlap by no more than this only touch, in blocks.</summary>
        public const float Tolerance = 0.01f;

        /// <summary>
        ///     How deep the feet may stand in a voxel that is being placed: the body is lifted onto it. Lets one build
        ///     under oneself in a jump without hitting the exact moment.
        /// </summary>
        public const float PlaceAllowance = 0.15f;

        /// <summary>
        ///     Moves a body by <paramref name="way" />. A body that is in the ground (a fill, a world built anew) is first
        ///     set into free room, see <see cref="TryFree{T}" />.
        /// </summary>
        /// <param name="grounded">The body stood on something before; only then it takes steps.</param>
        /// <param name="follow">A body on the ground goes down steps with it instead of falling off each edge.</param>
        /// <param name="holdEdges">
        ///     A body on the ground goes no further over an edge than it still stands, see <see cref="ToEdge{T}" />. What it
        ///     can step down is no edge; the way along the edge stays free.
        /// </param>
        /// <param name="swims">The body takes steps up without standing on anything, as at a shelf under water.</param>
        public static BodyMoveResult Move<T>(ref T world, in CollisionShapes shapes, float3 feet, float3 way,
            in BodyBox body, bool grounded, bool follow, bool holdEdges = false, bool swims = false) where T : struct, IVoxelSource{
            BodyMoveResult result = new(){ Feet = feet, Grounded = grounded };
            if (!math.all(math.isfinite(feet)) || !math.all(math.isfinite(way))) return result;

            // All the arithmetic is relative to the block of the feet, where floats are exact enough
            feet.y = math.max(feet.y, -body.Height); // deeper below the world is all the same
            int3 origin = (int3)math.floor(feet);
            float3 p = feet - origin, eps = ToleranceAt(feet, body);
            float before = p.y;
            if (!TryFree(ref world, shapes, origin, ref p, body, eps)){
                result.Waiting = true;
                return result;
            }

            if (p.y > before){
                result.Stepped = p.y - before;
                grounded = true;
            }

            // A jump leaves the ground at once: no step up on top of it
            if (way.y > 0f) grounded = false;
            int parts = math.max(1, (int)math.ceil(math.cmax(math.abs(way)) / body.HalfWidth));
            float3 part = way / parts;
            for (int i = 0; i < parts; i++){
                float3 next = p;
                bool hold = holdEdges && grounded;
                bool3 blocked = Slide(ref world, shapes, origin, ref next, part, body, eps, hold);
                if (math.any(blocked) && (grounded || swims) && body.StepHeight > 0f &&
                    TryStepUp(ref world, shapes, origin, p, ref next, part, body, eps, hold, ref blocked))
                    result.Stepped += next.y - p.y;
                result.HitWall |= math.any(blocked);
                p = next;

                if (part.y > 0f){
                    float up = Clip(ref world, shapes, origin, p, body, 1, part.y, eps);
                    p.y += up;
                    if (up < part.y){
                        result.HitCeiling = true;
                        part.y = 0f;
                    }

                    continue;
                }

                // Down: as far as the way goes, on the ground as far as a step; and always a little, to feel the ground
                float reach = grounded && follow ? math.max(-part.y, body.StepHeight) : -part.y;
                float probe = reach + 2f * eps.y;
                float down = Clip(ref world, shapes, origin, p, body, 1, -probe, eps);
                grounded = down > -probe && -down <= reach + eps.y;
                if (!grounded){
                    p.y += part.y;
                    continue;
                }

                if (down < part.y - eps.y) result.Stepped += down;
                p.y += down;
            }

            result.Feet = origin + p;
            result.Grounded = grounded;
            return result;
        }

        /// <summary>
        ///     Where a body stands that is set down at <paramref name="feet" />: on the highest box below it, or, when it is
        ///     in something, in the nearest free room (<see cref="TryFree{T}" />). False while the voxels there are not
        ///     loaded.
        /// </summary>
        public static bool TryFindGround<T>(ref T world, in CollisionShapes shapes, float3 feet, in BodyBox body,
            out float3 ground) where T : struct, IVoxelSource{
            ground = feet;
            if (!math.all(math.isfinite(feet))) return false;
            // Inside the world, so that its cells tell whether they are loaded, or not far below it
            feet.y = math.clamp(feet.y, -body.Height, VoxelConstants.ChunkHeight - 0.5f);
            int3 origin = (int3)math.floor(feet);
            float3 p = feet - origin, eps = ToleranceAt(feet, body);
            float before = p.y;
            if (!TryFree(ref world, shapes, origin, ref p, body, eps)) return false;
            if (p.y <= before){
                float down;
                do{
                    down = Clip(ref world, shapes, origin, p, body, 1, -1f, eps);
                    p.y += down;
                } while (down <= -1f && origin.y + p.y > 0f); // the world's bottom ends every search

                p.y = math.max(p.y, -origin.y);
            }

            ground = origin + p;
            return true;
        }

        /// <summary>Whether a body has room at <paramref name="feet" />; cells that are not loaded are no room.</summary>
        public static bool IsFree<T>(ref T world, in CollisionShapes shapes, float3 feet, in BodyBox body)
            where T : struct, IVoxelSource{
            int3 origin = (int3)math.floor(feet);
            return !Overlap(ref world, shapes, origin, feet - origin, body, ToleranceAt(feet, body), out _, out _);
        }

        /// <summary>
        ///     The liquid a body is in: how much of it, and where the surface is. Only the column under the body's middle
        ///     counts, so at a bank and in a column of water one block wide the answer does not flicker.
        /// </summary>
        /// <param name="reach">How far above the feet the surface is looked for; at least the height of the body.</param>
        public static BodyLiquid LiquidAt<T>(ref T world, in CollisionShapes shapes, float3 feet, float height, float reach)
            where T : struct, IVoxelSource{
            BodyLiquid result = default;
            if (!math.all(math.isfinite(feet)) || feet.y >= VoxelConstants.ChunkHeight || feet.y <= -height) return result;
            int3 cell = (int3)math.floor(feet);
            float bottom = feet.y - cell.y, head = bottom + height, last = math.max(head, bottom + reach);
            float here = LiquidIn(ref world, shapes, cell, out _);
            for (int y = 0;; y++){
                float above = LiquidIn(ref world, shapes, cell + new int3(0, y + 1, 0), out bool closed);
                if (here > 0f){
                    // Drawn a little below the top of its last cell, unless a whole block lies on it
                    float end = above > 0f || closed ? y + 1f : y + 1f - VoxelRenderConstants.LiquidSurfaceDrop;
                    float inside = math.min(end, head) - math.max(y, bottom);
                    if (inside > 0f){
                        result.Depth += inside;
                        result.Speed = result.Speed == 0f ? here : math.min(result.Speed, here);
                    }

                    result.Surface = end - bottom;
                    if (above == 0f) return result.Depth > 0f ? result : default;
                    if (y + 1 >= last){
                        result.Surface = float.PositiveInfinity;
                        return result;
                    }
                }
                else if (y + 1 >= head) return result;

                here = above;
            }
        }

        private static float LiquidIn<T>(ref T world, in CollisionShapes shapes, int3 cell, out bool closed) where T : struct, IVoxelSource{
            closed = cell.y < 0;
            if (cell.y < 0 || cell.y >= VoxelConstants.ChunkHeight) return 0f;
            closed = !world.TryGetVoxel(cell, out ushort id) || math.all(shapes.RangeOf(id) == shapes.SolidRange);
            return closed ? 0f : shapes.LiquidOf(id);
        }

        /// <summary>
        ///     Whether something beside the body, on its <paramref name="way" />, has a place on top that it can climb to: no
        ///     higher than <paramref name="reach" />, with room for the body there and on the way up.
        /// </summary>
        /// <param name="rise">How far above the feet the lowest such place is.</param>
        public static bool TryFindBank<T>(ref T world, in CollisionShapes shapes, float3 feet, float2 way, float reach,
            in BodyBox body, out float rise) where T : struct, IVoxelSource{
            rise = float.MaxValue;
            if (!math.all(math.isfinite(feet)) || !math.all(math.isfinite(way))) return false;
            int3 origin = (int3)math.floor(feet);
            float3 p = feet - origin, eps = ToleranceAt(feet, body);
            for (int axis = 0; axis <= 2; axis += 2){
                float along = axis == 0 ? way.x : way.y;
                // Along a wall is not against it
                if (along == 0f || math.abs(along) < 0.3f * math.cmax(math.abs(way))) continue;
                float into = math.sign(along) * 4f * eps[axis];
                if (Clip(ref world, shapes, origin, p, body, axis, into, eps) == into) continue;
                float3 q = p;
                q[axis] += into;
                bool found = true;
                // Each round ends above a box that was in the body
                while (found && Overlap(ref world, shapes, origin, q, body, eps, out float top, out bool loaded)){
                    found = loaded && top - p.y <= reach;
                    q.y = top;
                }

                float up = q.y - p.y;
                if (!found || up <= eps.y || up >= rise) continue;
                if (Clip(ref world, shapes, origin, p, body, 1, up, eps) >= up - eps.y) rise = up;
            }

            return rise < float.MaxValue;
        }

        /// <summary>
        ///     Whether voxels may be put into the world with a body at <paramref name="feet" />: none of their boxes is in
        ///     it, or they only reach a little into its feet (<see cref="PlaceAllowance" />) and it has room on top of them.
        /// </summary>
        public static bool CanPlace<T>(ref T world, in CollisionShapes shapes, IReadOnlyList<(int3 position, ushort id)> writes,
            float3 feet, in BodyBox body) where T : struct, IVoxelSource{
            float lift = 0f;
            for (int i = 0; i < writes.Count; i++)
                if (Reaches(shapes, writes[i].id, writes[i].position, feet, body, out float top))
                    lift = math.max(lift, top);
            if (lift == 0f) return true;
            if (lift > PlaceAllowance) return false;
            float3 raised = feet + new float3(0f, lift, 0f);
            for (int i = 0; i < writes.Count; i++)
                if (Reaches(shapes, writes[i].id, writes[i].position, raised, body, out _))
                    return false;
            return IsFree(ref world, shapes, raised, body);
        }

        // Whether a voxel's boxes are in the body, and how far above the feet the highest of them ends
        private static bool Reaches(in CollisionShapes shapes, ushort id, int3 cell, float3 feet, in BodyBox body, out float top){
            top = 0f;
            bool reaches = false;
            float3 eps = ToleranceAt(feet, body), p = feet - cell, half = new(body.HalfWidth, 0f, body.HalfWidth);
            float3 min = p - half, max = p + half + new float3(0f, body.Height, 0f);
            int2 range = shapes.RangeOf(id);
            for (int b = range.x; b < range.x + range.y; b++){
                CollisionBox box = shapes.Box(b);
                if (!math.all(math.min(max, box.Max) - math.max(min, box.Min) > eps)) continue;
                reaches = true;
                top = math.max(top, box.Max.y - p.y);
            }

            return reaches;
        }

        // Per axis. All moves are exact; only the feet that come out are rounded, by up to half a float's step. So the
        // tolerance is that step where it is larger than the usual one (from 131,072 on). It stays the same up to the next
        // power of two: were it to shrink on the way, a body that touched a box would be in it all at once. Never near half
        // the body's width, or the ground at the edge of a block would not hold it.
        private static float3 ToleranceAt(float3 feet, in BodyBox body){
            float3 far = math.abs(feet), step = math.asfloat(math.asuint(far) + 1u) - far;
            return math.min(math.max(Tolerance, step), 0.4f * body.HalfWidth);
        }

        /// <summary>
        ///     Moves sideways, the longer axis first; true for an axis on which something was in the way. With
        ///     <paramref name="holdEdges" /> each axis also ends where nothing would hold the body any more; that is no wall.
        /// </summary>
        private static bool3 Slide<T>(ref T world, in CollisionShapes shapes, int3 origin, ref float3 p, float3 way,
            in BodyBox body, float3 eps, bool holdEdges = false) where T : struct, IVoxelSource{
            int first = math.abs(way.x) >= math.abs(way.z) ? 0 : 2;
            bool3 blocked = false;
            for (int k = 0; k < 2; k++){
                int axis = k == 0 ? first : 2 - first;
                if (way[axis] == 0f) continue;
                float free = Clip(ref world, shapes, origin, p, body, axis, way[axis], eps);
                blocked[axis] = free != way[axis];
                if (holdEdges) free = ToEdge(ref world, shapes, origin, p, body, axis, free, eps);
                p[axis] += free;
            }

            return blocked;
        }

        /// <summary>
        ///     How much of a free <paramref name="way" /> along a sideways axis a standing body goes until it only just stands:
        ///     two tolerances of it stay over the last box it could stand on, up to a step below its feet. The whole way when
        ///     there is something to stand on at its end, and when nothing holds the body where it is.
        /// </summary>
        private static float ToEdge<T>(ref T world, in CollisionShapes shapes, int3 origin, float3 p, in BodyBox body, int axis,
            float way, float3 eps) where T : struct, IVoxelSource{
            if (way == 0f) return 0f;
            Bounds(p, body, out float3 min, out float3 max);
            float lowest = p.y - body.StepHeight - eps.y, highest = p.y + eps.y;
            int3 from = (int3)math.floor(min + eps), to = (int3)math.floor(max - eps);
            from[axis] = (int)math.floor(min[axis] + math.min(way, 0f));
            to[axis] = (int)math.floor(max[axis] + math.max(way, 0f));
            // The cells whose boxes end between the two heights: a box's top belongs to the cell below it
            from.y = (int)math.ceil(lowest) - 1;
            to.y = (int)math.ceil(highest) - 1;

            int other = 2 - axis;
            float length = math.abs(way), far = 0f;
            bool stands = false;
            for (int y = from.y; y <= to.y; y++)
            for (int z = from.z; z <= to.z; z++)
            for (int x = from.x; x <= to.x; x++){
                int3 cell = new(x, y, z);
                int2 range = BoxesAt(ref world, shapes, origin + cell, out _);
                for (int b = range.x; b < range.x + range.y; b++){
                    CollisionBox box = shapes.Box(b);
                    float3 lo = cell + box.Min, hi = cell + box.Max;
                    if (hi.y < lowest || hi.y > highest) continue;
                    if (math.min(max[other], hi[other]) - math.max(min[other], lo[other]) <= eps[other]) continue;
                    // Along the way, where the body begins to reach over the box and where it ends to
                    float enters = way > 0f ? lo[axis] - max[axis] : min[axis] - hi[axis];
                    float leaves = way > 0f ? hi[axis] - min[axis] : max[axis] - lo[axis];
                    if (length >= enters + 2f * eps[axis] && length <= leaves - 2f * eps[axis]) return way;
                    if (enters >= -eps[axis] || leaves <= eps[axis]) continue; // not under the body where it is
                    stands = true;
                    far = math.max(far, leaves - 2f * eps[axis]);
                }
            }

            return stands ? math.sign(way) * math.min(far, length) : way;
        }

        /// <summary>
        ///     The sideways way once more from a step higher, then down onto what is there; taken when it leads further than
        ///     <paramref name="next" />. Where something hangs too low for a whole step, only as high as what is in the way.
        ///     The way over the edge is at least so long that the body stands on the step afterwards: at a high frame rate a
        ///     single way is shorter than the tolerance, and no step would ever hold it. With <paramref name="holdEdges" /> the
        ///     other axis goes no further than it went below, or a body at an edge would lose the step it is about to take.
        /// </summary>
        private static bool TryStepUp<T>(ref T world, in CollisionShapes shapes, int3 origin, float3 p, ref float3 next,
            float3 way, in BodyBox body, float3 eps, bool holdEdges, ref bool3 blocked) where T : struct, IVoxelSource{
            float up = Clip(ref world, shapes, origin, p, body, 1, body.StepHeight, eps);
            if (up <= eps.y) return false;
            float3 over = way;
            for (int axis = 0; axis <= 2; axis += 2){
                if (holdEdges && !blocked[axis]) over[axis] = next[axis] - p[axis];
                // A way along the wall whose rounding points into it does not climb it
                if (!blocked[axis] || math.abs(way[axis]) < 0.01f * math.cmax(math.abs(way.xz))) continue;
                over[axis] = math.sign(way[axis]) * math.max(math.abs(way[axis]), math.abs(next[axis] - p[axis]) + 2f * eps[axis]);
            }

            if (TryStepOver(ref world, shapes, origin, p, ref next, way, over, up, body, eps, ref blocked)) return true;
            float least = up;
            for (int axis = 0; axis <= 2; axis += 2){
                if (!blocked[axis]) continue;
                float3 q = next;
                q[axis] = p[axis] + over[axis];
                if (Overlap(ref world, shapes, origin, q, body, eps, out float top, out _)) least = math.min(least, top - p.y);
            }

            return least < up && TryStepOver(ref world, shapes, origin, p, ref next, way, over, least, body, eps, ref blocked);
        }

        private static bool TryStepOver<T>(ref T world, in CollisionShapes shapes, int3 origin, float3 p, ref float3 next,
            float3 way, float3 over, float up, in BodyBox body, float3 eps, ref bool3 blocked) where T : struct, IVoxelSource{
            float3 q = p;
            q.y += up;
            bool3 stillBlocked = Slide(ref world, shapes, origin, ref q, over, body, eps);
            if (math.dot(way.xz, q.xz - p.xz) <= math.dot(way.xz, next.xz - p.xz) + 1e-9f) return false;
            q.y += Clip(ref world, shapes, origin, q, body, 1, -up, eps);
            if (q.y <= p.y + eps.y) return false; // nothing to stand on up there
            next = q;
            blocked = stillBlocked;
            return true;
        }

        /// <summary>
        ///     How much of <paramref name="way" /> along <paramref name="axis" /> is free. Contact is exact: the body stops
        ///     at the face of the box, and one that touches it a hair too deep is set back onto the face.
        /// </summary>
        private static float Clip<T>(ref T world, in CollisionShapes shapes, int3 origin, float3 p, in BodyBox body, int axis,
            float way, float3 eps) where T : struct, IVoxelSource{
            if (way == 0f) return 0f;
            Bounds(p, body, out float3 min, out float3 max);
            int3 from = (int3)math.floor(min + eps), to = (int3)math.floor(max - eps);
            if (way > 0f){
                from[axis] = (int)math.floor(max[axis] - eps[axis]);
                to[axis] = (int)math.floor(max[axis] + way);
            }
            else{
                from[axis] = (int)math.floor(min[axis] + way);
                to[axis] = (int)math.floor(min[axis] + eps[axis]);
            }

            float free = way;
            for (int y = from.y; y <= to.y; y++)
            for (int z = from.z; z <= to.z; z++)
            for (int x = from.x; x <= to.x; x++){
                int3 cell = new(x, y, z);
                int2 range = BoxesAt(ref world, shapes, origin + cell, out _);
                for (int b = range.x; b < range.x + range.y; b++){
                    CollisionBox box = shapes.Box(b);
                    float3 lo = cell + box.Min, hi = cell + box.Max;
                    bool3 beside = math.min(max, hi) - math.max(min, lo) > eps;
                    beside[axis] = true;
                    if (!math.all(beside)) continue;
                    if (way > 0f){
                        float distance = lo[axis] - max[axis];
                        if (distance >= -eps[axis] && distance < free) free = distance;
                    }
                    else{
                        float distance = hi[axis] - min[axis];
                        if (distance <= eps[axis] && distance > free) free = distance;
                    }
                }
            }

            return free;
        }

        /// <summary>
        ///     Sets a body that is in something into free room near it: where it is or up by no more than a step (a voxel
        ///     placed under its feet), else the same away from the walls of its own cell, else in the nearest of the four
        ///     cells beside it (a body in a rock column), else up from its own cell. False when it would need voxels that are
        ///     not loaded.
        /// </summary>
        private static bool TryFree<T>(ref T world, in CollisionShapes shapes, int3 origin, ref float3 p, in BodyBox body,
            float3 eps) where T : struct, IVoxelSource{
            if (HasRoom(ref world, shapes, origin, ref p, body, eps, out bool loaded)) return true;
            if (!loaded) return false;
            if (body.HalfWidth < 0.5f){
                float3 start = p;
                float2 cell = math.floor(p.xz);
                p.xz = InCell(start.xz, cell, body);
                if (HasRoom(ref world, shapes, origin, ref p, body, eps, out _)) return true;
                float nearest = float.MaxValue;
                float3 beside = p;
                for (int side = 0; side < 4; side++){
                    float2 step = float2.zero;
                    step[side >> 1] = (side & 1) * 2 - 1;
                    float3 q = new(0f, start.y, 0f){ xz = InCell(start.xz, cell + step, body) };
                    float distance = math.distancesq(q.xz, start.xz);
                    if (distance >= nearest || !HasRoom(ref world, shapes, origin, ref q, body, eps, out _)) continue;
                    nearest = distance;
                    beside = q;
                }

                if (nearest < float.MaxValue){
                    p = beside;
                    return true;
                }
            }

            // Each round ends above a box that was in the body, so the feet rise until nothing is
            while (Overlap(ref world, shapes, origin, p, body, eps, out float top, out loaded)){
                if (!loaded) return false;
                p.y = top;
            }

            return true;
        }

        // The place in a cell nearest to p where the body keeps off the cells beside it
        private static float2 InCell(float2 p, float2 cell, in BodyBox body){
            return cell + math.clamp(p - cell, body.HalfWidth, 1f - body.HalfWidth);
        }

        // Whether the body has room at p or up to a step above it; p is then that place
        private static bool HasRoom<T>(ref T world, in CollisionShapes shapes, int3 origin, ref float3 p, in BodyBox body,
            float3 eps, out bool loaded) where T : struct, IVoxelSource{
            if (!Overlap(ref world, shapes, origin, p, body, eps, out float top, out loaded)) return true;
            if (!loaded || top - p.y > body.StepHeight) return false;
            float3 raised = new(p.x, top, p.z);
            if (Overlap(ref world, shapes, origin, raised, body, eps, out _, out _)) return false;
            p = raised;
            return true;
        }

        private static bool Overlap<T>(ref T world, in CollisionShapes shapes, int3 origin, float3 p, in BodyBox body, float3 eps,
            out float top, out bool loaded) where T : struct, IVoxelSource{
            top = float.MinValue;
            loaded = true;
            Bounds(p, body, out float3 min, out float3 max);
            int3 from = (int3)math.floor(min + eps), to = (int3)math.floor(max - eps);
            bool overlaps = false;
            for (int y = from.y; y <= to.y; y++)
            for (int z = from.z; z <= to.z; z++)
            for (int x = from.x; x <= to.x; x++){
                int3 cell = new(x, y, z);
                int2 range = BoxesAt(ref world, shapes, origin + cell, out bool known);
                for (int b = range.x; b < range.x + range.y; b++){
                    CollisionBox box = shapes.Box(b);
                    float3 hi = cell + box.Max;
                    if (!math.all(math.min(max, hi) - math.max(min, cell + box.Min) > eps)) continue;
                    overlaps = true;
                    loaded &= known;
                    top = math.max(top, hi.y);
                }
            }

            return overlaps;
        }

        private static int2 BoxesAt<T>(ref T world, in CollisionShapes shapes, int3 cell, out bool known) where T : struct, IVoxelSource{
            known = true;
            if (cell.y >= VoxelConstants.ChunkHeight) return int2.zero;
            if (cell.y < 0) return shapes.SolidRange;
            known = world.TryGetVoxel(cell, out ushort id);
            return known ? shapes.RangeOf(id) : shapes.SolidRange;
        }

        private static void Bounds(float3 p, in BodyBox body, out float3 min, out float3 max){
            min = new float3(p.x - body.HalfWidth, p.y, p.z - body.HalfWidth);
            max = new float3(p.x + body.HalfWidth, p.y + body.Height, p.z + body.HalfWidth);
        }
    }
}
