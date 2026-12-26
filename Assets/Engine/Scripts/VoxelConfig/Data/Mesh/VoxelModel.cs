using System;
using System.Collections.Generic;
using System.Globalization;
using Engine.Scripts.WorldGen.Settings;
using Unity.Mathematics;

namespace Engine.Scripts.VoxelConfig.Data.Mesh{
    /// <summary>
    ///     The shape of a voxel as a list of boxes (elements), read from a JSON file in the style of Minecraft's block
    ///     models and baked into quads (<see cref="Bake" />) when the voxel registry loads. Coordinates are in texels,
    ///     1/16 of a block, from the voxel's corner; see Assets/Engine/Docs/MeshAndRenderPipeline.md, "Voxel Models",
    ///     for the format.
    /// </summary>
    public sealed class VoxelModel{
        /// <summary>Face names in the order a box's faces are baked.</summary>
        public static readonly string[] FaceNames = { "up", "down", "south", "north", "west", "east" };

        private const float Texel = 1f / 16f;
        private const float Epsilon = 1e-4f;

        public VoxelModel(string name, IReadOnlyList<ModelElement> elements, bool ambientOcclusion,
            bool randomRotation, bool cutAtWall = false, bool pickInBlock = false){
            Name = name;
            Elements = elements;
            AmbientOcclusion = ambientOcclusion;
            RandomRotation = randomRotation;
            CutAtWall = cutAtWall;
            PickInBlock = pickInBlock;
        }

        public string Name{ get; }

        public IReadOnlyList<ModelElement> Elements{ get; }

        /// <summary>
        ///     The highest point of the model's boxes before their rotation, in voxels: 1 for a full cube, 2 for a
        ///     two-voxel-tall plant.
        /// </summary>
        public float Top{
            get{
                float top = 0f;
                foreach (ModelElement element in Elements) top = math.max(top, math.max(element.From.y, element.To.y));
                return top * Texel;
            }
        }

        /// <summary>
        ///     Height in texels of a model that is one unturned box standing on the block's floor, filling its width and
        ///     depth, with all six faces (a snow layer, a slab, a cube); 0 for any other model (<c>VoxelDef.FloorHeight</c>).
        /// </summary>
        public int FloorHeight{
            get{
                if (Elements.Count != 1) return 0;
                ModelElement e = Elements[0];
                if (!e.IsPlainBox || math.any(math.abs(e.From) > Epsilon) || math.abs(e.To.x - 16f) > Epsilon ||
                    math.abs(e.To.z - 16f) > Epsilon || e.To.y < 1f - Epsilon || e.To.y > 16f + Epsilon ||
                    math.abs(e.To.y - math.round(e.To.y)) > Epsilon) return 0;
                foreach (ModelFace? face in e.Faces)
                    if (!face.HasValue) return 0;
                return (int)math.round(e.To.y);
            }
        }

        /// <summary>
        ///     Element <paramref name="index" /> is a box (at least a texel on every axis) turned by right angles only, so
        ///     its bounds are its own shape; a plane, a tilted box or one with a top of its own has bounds bigger than what
        ///     it draws.
        /// </summary>
        public bool IsAxisAlignedBox(int index){
            ModelElement e = Elements[index];
            if (e.Top.HasValue || math.any(math.abs(e.To - e.From) < 1f - Epsilon)) return false;
            foreach (ModelRotation r in e.Rotations)
                if (math.abs(math.fmod(r.Angle, 90f)) >= Epsilon) return false;
            return true;
        }

        /// <summary>
        ///     The bounds of element <paramref name="index" /> after its own rotation, in voxels; false for an element
        ///     without faces (it draws nothing). The pick shape of a voxel is built from these (<c>VoxelTargetShapes</c>).
        /// </summary>
        public bool TryGetElementBounds(int index, out float3 min, out float3 max){
            min = max = float3.zero;
            ModelElement e = Elements[index];
            bool drawn = false;
            foreach (ModelFace? face in e.Faces) drawn |= face.HasValue;
            if (!drawn) return false;

            min = new float3(float.MaxValue);
            max = new float3(float.MinValue);
            for (int c = 0; c < 8; c++){
                float3 corner = new((c & 1) != 0 ? e.To.x : e.From.x, (c & 2) != 0 ? e.To.y : e.From.y,
                    (c & 4) != 0 ? e.To.z : e.From.z);
                float3 p = Turn(e.Place(corner), e.Rotations) * Texel;
                min = math.min(min, p);
                max = math.max(max, p);
            }

            if (CutAtWall) min.z = math.max(min.z, 0f);
            return true;
        }

        /// <summary>
        ///     This model with every box (and box rotation origin) stretched <paramref name="factor" /> times upward from
        ///     the block's floor: the shape of a voxel <paramref name="factor" /> layers high. Faces keep their
        ///     settings, so a side without a UV shows the part of the tile at its new height.
        /// </summary>
        public VoxelModel Stretched(int factor){
            List<ModelElement> elements = new(Elements.Count);
            foreach (ModelElement e in Elements){
                float3 scale = new(1f, factor, 1f);
                ModelRotation[] rotations = new ModelRotation[e.Rotations.Count];
                for (int i = 0; i < rotations.Length; i++){
                    ModelRotation r = e.Rotations[i];
                    rotations[i] = new ModelRotation(r.Origin * scale, r.Axis, r.Angle, r.Rescale);
                }

                elements.Add(new ModelElement(e.From * scale, e.To * scale, rotations, e.Faces, e.Top));
            }

            return new VoxelModel($"{Name} x{factor}", elements, AmbientOcclusion, RandomRotation, CutAtWall, PickInBlock);
        }

        /// <summary>The default for faces without an <c>ao</c> of their own.</summary>
        public bool AmbientOcclusion{ get; }

        /// <summary>The always-drawn quads turn by a quarter turn about the vertical axis, picked per world column.</summary>
        public bool RandomRotation{ get; }

        /// <summary>
        ///     What the turned boxes put behind the back wall (z = 0) is cut off, so a crystal that leans can start inside
        ///     the wall, showing no gap there, and its quads still stay inside the block.
        /// </summary>
        public bool CutAtWall{ get; }

        /// <summary>
        ///     The player targets the voxel only up to its block's top, although it draws higher: for a part of a plant
        ///     whose leaves reach into the next part, so that part can still be aimed at.
        /// </summary>
        public bool PickInBlock{ get; }

        /// <summary>The draw condition of a face name: the side whose neighbour hides it.</summary>
        public static QuadDrawCondition FaceCondition(string face){
            return face switch{
                "up" => QuadDrawCondition.Up,
                "down" => QuadDrawCondition.Down,
                "south" => QuadDrawCondition.Forward,
                "north" => QuadDrawCondition.Backward,
                "west" => QuadDrawCondition.Left,
                "east" => QuadDrawCondition.Right,
                _ => throw new FormatException($"unknown face '{face}'")
            };
        }

        #region Parse

        /// <summary>Reads a model; throws <see cref="FormatException" /> naming the model and the bad value.</summary>
        public static VoxelModel Parse(string json, string name){
            try{
                if (JsonReader.Parse(json) is not Dictionary<string, object> root)
                    throw new FormatException("the model is not a JSON object");
                CheckKeys(root, "model", "elements", "ambientocclusion", "random_rotation", "cut_at_wall", "pick_in_block", "comment");
                bool ao = Bool(root, "ambientocclusion", true);
                bool randomRotation = Bool(root, "random_rotation", false);
                bool cutAtWall = Bool(root, "cut_at_wall", false);
                bool pickInBlock = Bool(root, "pick_in_block", false);
                if (!root.TryGetValue("elements", out object list) || list is not List<object> items)
                    throw new FormatException("'elements' must be a list");
                List<ModelElement> elements = new();
                for (int i = 0; i < items.Count; i++){
                    if (items[i] is not Dictionary<string, object> element)
                        throw new FormatException($"element {i} is not an object");
                    elements.Add(ParseElement(element, $"element {i}"));
                }

                return new VoxelModel(name, elements, ao, randomRotation, cutAtWall, pickInBlock);
            }
            catch (FormatException e){
                throw new FormatException($"Voxel model '{name}': {e.Message}", e);
            }
        }

        private static ModelElement ParseElement(Dictionary<string, object> element, string where){
            CheckKeys(element, where, "from", "to", "top", "rotation", "faces", "comment");
            float3 from = Vector(element, "from", where);
            float3 to = Vector(element, "to", where);
            if (math.any(from > to)) throw new FormatException($"{where}: 'from' must not exceed 'to'");
            if (math.any(from < -16f) || math.any(to > 32f))
                throw new FormatException($"{where}: coordinates must lie in -16 … 32");

            float4? top = null;
            if (element.TryGetValue("top", out object topValue)){
                if (topValue is not List<object> r || r.Count != 4) throw new FormatException($"{where}: 'top' needs 4 numbers");
                float4 rect = new(ToFloat(r[0], where), ToFloat(r[1], where), ToFloat(r[2], where), ToFloat(r[3], where));
                if (math.any(from >= to)) throw new FormatException($"{where}: 'top' needs a box, not a plane");
                if (math.any(rect.xy > rect.zw)) throw new FormatException($"{where}: 'top' must be [x1, z1, x2, z2] with x1 <= x2, z1 <= z2");
                if (math.any(rect < -16f) || math.any(rect > 32f))
                    throw new FormatException($"{where}: coordinates must lie in -16 … 32");
                // The box's own footprint: a plain box, which keeps its floor height, covered faces and pick box
                if (math.any(math.abs(rect - new float4(from.xz, to.xz)) > Epsilon)) top = rect;
            }

            List<ModelRotation> rotations = new();
            if (element.TryGetValue("rotation", out object rot)){
                if (rot is List<object> turns)
                    for (int i = 0; i < turns.Count; i++)
                        rotations.Add(ParseRotation(turns[i], $"{where} rotation {i}"));
                else rotations.Add(ParseRotation(rot, where + " rotation"));
            }

            if (!element.TryGetValue("faces", out object facesValue) || facesValue is not Dictionary<string, object> faces)
                throw new FormatException($"{where}: 'faces' must be an object");
            CheckKeys(faces, where + " faces", FaceNames);
            ModelFace?[] parsed = new ModelFace?[FaceNames.Length];
            for (int f = 0; f < FaceNames.Length; f++){
                if (!faces.TryGetValue(FaceNames[f], out object faceValue)) continue;
                if (faceValue is not Dictionary<string, object> face)
                    throw new FormatException($"{where} {FaceNames[f]}: not an object");
                parsed[f] = ParseFace(face, $"{where} {FaceNames[f]}");
            }

            return new ModelElement(from, to, rotations, parsed, top);
        }

        private static ModelRotation ParseRotation(object value, string where){
            if (value is not Dictionary<string, object> r) throw new FormatException($"{where}: not an object");
            CheckKeys(r, where, "origin", "axis", "angle", "rescale");
            string axis = r.TryGetValue("axis", out object a) ? a as string : null;
            int axisIndex = axis switch{ "x" => 0, "y" => 1, "z" => 2, _ => -1 };
            if (axisIndex < 0) throw new FormatException($"{where}: 'axis' must be x, y or z");
            float angle = Number(r, "angle", where, 0f);
            if (angle <= -90f || angle >= 90f) throw new FormatException($"{where}: 'angle' must lie between -90 and 90");
            return new ModelRotation(Vector(r, "origin", where), axisIndex, angle, Bool(r, "rescale", false));
        }

        private static ModelFace ParseFace(Dictionary<string, object> face, string where){
            CheckKeys(face, where, "uv", "rotation", "texture", "cullface", "glow", "light_emission", "ao");
            float4? uv = null;
            if (face.TryGetValue("uv", out object uvValue)){
                if (uvValue is not List<object> u || u.Count != 4) throw new FormatException($"{where}: 'uv' needs 4 numbers");
                uv = new float4(ToFloat(u[0], where), ToFloat(u[1], where), ToFloat(u[2], where), ToFloat(u[3], where));
            }

            int rotation = (int)Number(face, "rotation", where, 0f);
            if (rotation is not (0 or 90 or 180 or 270))
                throw new FormatException($"{where}: 'rotation' must be 0, 90, 180 or 270");

            string texture = null;
            if (face.TryGetValue("texture", out object tex)){
                if (tex is not string t || !t.StartsWith("#") || t.Length < 2)
                    throw new FormatException($"{where}: 'texture' must be a slot like \"#side\"");
                texture = t.Substring(1);
            }

            QuadDrawCondition cull = QuadDrawCondition.Always;
            if (face.TryGetValue("cullface", out object cullValue)){
                if (cullValue is not string c) throw new FormatException($"{where}: 'cullface' must be a face name");
                cull = FaceCondition(c);
            }

            int glow = (int)Number(face, "glow", where, 0f);
            if (glow is < 0 or > 255) throw new FormatException($"{where}: 'glow' must lie in 0 … 255");
            int emission = (int)Number(face, "light_emission", where, 0f);
            if (emission is < 0 or > 15) throw new FormatException($"{where}: 'light_emission' must lie in 0 … 15");
            bool? ao = face.TryGetValue("ao", out object aoValue)
                ? aoValue as bool? ?? throw new FormatException($"{where}: 'ao' must be true or false")
                : null;
            return new ModelFace(uv, rotation, texture, cull, glow, emission, ao);
        }

        private static void CheckKeys(Dictionary<string, object> obj, string where, params string[] allowed){
            foreach (string key in obj.Keys)
                if (Array.IndexOf(allowed, key) < 0)
                    throw new FormatException($"{where}: unknown key '{key}' (allowed: {string.Join(", ", allowed)})");
        }

        private static bool Bool(Dictionary<string, object> obj, string key, bool fallback){
            if (!obj.TryGetValue(key, out object value)) return fallback;
            return value as bool? ?? throw new FormatException($"'{key}' must be true or false");
        }

        private static float Number(Dictionary<string, object> obj, string key, string where, float fallback){
            return obj.TryGetValue(key, out object value) ? ToFloat(value, where + " " + key) : fallback;
        }

        private static float3 Vector(Dictionary<string, object> obj, string key, string where){
            if (!obj.TryGetValue(key, out object value) || value is not List<object> v || v.Count != 3)
                throw new FormatException($"{where}: '{key}' needs 3 numbers");
            return new float3(ToFloat(v[0], where), ToFloat(v[1], where), ToFloat(v[2], where));
        }

        private static float ToFloat(object value, string where){
            return value is double d
                ? (float)d
                : throw new FormatException($"{where}: '{Convert.ToString(value, CultureInfo.InvariantCulture)}' is not a number");
        }

        #endregion

        #region Bake

        /// <summary>
        ///     The model's quads: per element and face (in <see cref="FaceNames" /> order) the corners, UVs and flags.
        ///     Faces of zero area, faces flat against another unturned box that covers them and, with
        ///     <see cref="CutAtWall" />, faces the wall leaves no four corners of are left out.
        ///     <paramref name="warnings" /> gets one line per face that was not baked as written.
        /// </summary>
        public List<BakedQuad> Bake(List<string> warnings = null){
            List<BakedQuad> quads = new();
            for (int e = 0; e < Elements.Count; e++){
                ModelElement element = Elements[e];
                for (int f = 0; f < FaceNames.Length; f++){
                    if (element.Faces[f] is not { } face) continue;
                    string label = $"element {e} {FaceNames[f]}";
                    QuadDrawCondition direction = FaceCondition(FaceNames[f]);
                    if (IsCovered(e, direction)) continue;
                    if (!TryBakeFace(element, face, f, out QuadDef quad, out string problem)){
                        warnings?.Add($"{label}: {problem}, left out");
                        continue;
                    }

                    QuadDrawCondition condition = face.CullFace;
                    if (condition != QuadDrawCondition.Always &&
                        math.any(math.abs(quad.normal - (float3)Orientation(condition)) > Epsilon)){
                        warnings?.Add($"{label}: cullface {condition} but the face points {quad.normal}; drawn always");
                        condition = QuadDrawCondition.Always;
                    }

                    quads.Add(new BakedQuad(quad, condition, direction, face.Texture));
                }
            }

            return quads;
        }

        /// <summary>Unit direction of a draw condition (+z forward, as the voxel grid).</summary>
        private static int3 Orientation(QuadDrawCondition condition){
            return condition switch{
                QuadDrawCondition.Up => new int3(0, 1, 0),
                QuadDrawCondition.Down => new int3(0, -1, 0),
                QuadDrawCondition.Forward => new int3(0, 0, 1),
                QuadDrawCondition.Backward => new int3(0, 0, -1),
                QuadDrawCondition.Left => new int3(-1, 0, 0),
                QuadDrawCondition.Right => new int3(1, 0, 0),
                _ => int3.zero
            };
        }

        /// <summary>
        ///     The face of element <paramref name="index" /> towards <paramref name="direction" /> lies flat against
        ///     another box that covers it whole; both boxes unturned and without a top of their own.
        /// </summary>
        private bool IsCovered(int index, QuadDrawCondition direction){
            ModelElement a = Elements[index];
            if (!a.IsPlainBox) return false;
            int3 dir = Orientation(direction);
            int axis = dir.x != 0 ? 0 : dir.y != 0 ? 1 : 2;
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            float plane = dir[axis] > 0 ? a.To[axis] : a.From[axis];
            for (int i = 0; i < Elements.Count; i++){
                ModelElement b = Elements[i];
                if (i == index || !b.IsPlainBox || b.To[axis] - b.From[axis] < Epsilon) continue;
                float touch = dir[axis] > 0 ? b.From[axis] : b.To[axis];
                if (math.abs(touch - plane) > Epsilon) continue;
                if (b.From[u] <= a.From[u] + Epsilon && b.To[u] >= a.To[u] - Epsilon &&
                    b.From[v] <= a.From[v] + Epsilon && b.To[v] >= a.To[v] - Epsilon) return true;
            }

            return false;
        }

        private bool TryBakeFace(ModelElement element, ModelFace face, int faceIndex, out QuadDef quad,
            out string problem){
            quad = default;
            problem = "zero area";
            float3[] p = Corners(FaceNames[faceIndex], element.From, element.To);
            for (int i = 0; i < 4; i++) p[i] = element.Place(p[i]);
            float2[] auto = new float2[4];
            for (int i = 0; i < 4; i++) auto[i] = AutoUv(FaceNames[faceIndex], p[i]);
            float2 min = math.min(math.min(auto[0], auto[1]), math.min(auto[2], auto[3]));
            float2 max = math.max(math.max(auto[0], auto[1]), math.max(auto[2], auto[3]));
            if (math.any(max - min < Epsilon)) return false;

            float4 rect = face.Uv ?? new float4(min, max);
            float2[] uv = new float2[4];
            for (int i = 0; i < 4; i++){
                float2 st = (auto[i] - min) / (max - min);
                st = face.Rotation switch{
                    90 => new float2(1f - st.y, st.x),
                    180 => 1f - st,
                    270 => new float2(st.y, 1f - st.x),
                    _ => st
                };
                uv[i] = (rect.xy + st * (rect.zw - rect.xy)) * Texel;
            }

            for (int i = 0; i < 4; i++) p[i] = Turn(p[i], element.Rotations) * Texel;
            if (CutAtWall && !TryCutAtWall(p, uv)){
                problem = "behind the wall, or cut to other than four corners";
                return false;
            }

            uint flags = QuadFlags.Make(face.Glow, face.LightEmission, face.AmbientOcclusion ?? AmbientOcclusion);
            if (IsInset(p)) flags |= QuadFlags.Inset;
            quad = QuadDef.FromCorners(p[0], p[1], p[2], p[3], uv[0], uv[1], uv[2], uv[3], flags);
            if (StepsNowhere(quad)) quad.flags |= QuadFlags.NoAo;
            return true;
        }

        /// <summary>
        ///     A quad whose normal, up and right all cut to zero: every ambient occlusion lookup of the point builder stays in
        ///     the voxel's own cell and finds nothing, so the quad skips them (DEC-1123). That holds as long as the voxel is
        ///     no occluder itself, a solid one that closes all six faces; no model with such quads is one.
        /// </summary>
        private static bool StepsNowhere(in QuadDef quad){
            return math.all((int3)quad.normal == 0) && math.all((int3)quad.up == 0) && math.all((int3)quad.right == 0);
        }

        /// <summary>
        ///     Moves the corners behind the wall (z &lt; 0) along their quad's sides onto it, the UVs with them, so what is
        ///     left looks the same. That works for a quad whose one side lies behind the wall or on it; false for any other
        ///     quad that reaches behind it.
        /// </summary>
        private static bool TryCutAtWall(float3[] p, float2[] uv){
            bool4 front = default;
            int behind = 0;
            for (int i = 0; i < 4; i++){
                front[i] = p[i].z > Epsilon;
                if (p[i].z < 0f) behind++;
            }

            if (behind == 0) return true;
            for (int i = 0; i < 4; i++){
                if (front[i]) continue;
                // the two corners next to corner i: 00 lies between 01 and 02, and so on
                int a = i ^ 1, b = i ^ 2;
                if (front[a] == front[b]) return false;
                int far = front[a] ? a : b;
                float t = p[i].z / (p[i].z - p[far].z);
                p[i] = math.lerp(p[i], p[far], t);
                p[i].z = 0f;
                uv[i] = math.lerp(uv[i], uv[far], t);
            }

            return true;
        }

        /// <summary>
        ///     A horizontal quad (corners in voxels) across the whole block at a height strictly inside it: the top of a
        ///     snow layer or a slab (<see cref="QuadFlags.Inset" />). Faces on the block's boundary, upright faces and
        ///     small parts (a torch's tip) are not inset.
        /// </summary>
        private static bool IsInset(float3[] p){
            float y = p[0].y;
            for (int i = 1; i < 4; i++)
                if (math.abs(p[i].y - y) > Epsilon) return false;
            if (y < Epsilon || y > 1f - Epsilon) return false;
            float2 min = math.min(math.min(p[0].xz, p[1].xz), math.min(p[2].xz, p[3].xz));
            float2 max = math.max(math.max(p[0].xz, p[1].xz), math.max(p[2].xz, p[3].xz));
            return math.all(min <= Epsilon) && math.all(max >= 1f - Epsilon);
        }

        /// <summary>A face's corners in texels, in the order its triangles and UVs use.</summary>
        private static float3[] Corners(string face, float3 f, float3 t){
            return face switch{
                "up" => new[]{ new float3(f.x, t.y, f.z), new float3(f.x, t.y, t.z), new float3(t.x, t.y, f.z), new float3(t.x, t.y, t.z) },
                "down" => new[]{ new float3(f.x, f.y, f.z), new float3(t.x, f.y, f.z), new float3(f.x, f.y, t.z), new float3(t.x, f.y, t.z) },
                "south" => new[]{ new float3(f.x, f.y, t.z), new float3(t.x, f.y, t.z), new float3(f.x, t.y, t.z), new float3(t.x, t.y, t.z) },
                "north" => new[]{ new float3(f.x, f.y, f.z), new float3(f.x, t.y, f.z), new float3(t.x, f.y, f.z), new float3(t.x, t.y, f.z) },
                "west" => new[]{ new float3(f.x, f.y, f.z), new float3(f.x, f.y, t.z), new float3(f.x, t.y, f.z), new float3(f.x, t.y, t.z) },
                _ => new[]{ new float3(t.x, f.y, f.z), new float3(t.x, t.y, f.z), new float3(t.x, f.y, t.z), new float3(t.x, t.y, t.z) }
            };
        }

        /// <summary>
        ///     The UV of a corner when the face gives none, in texels: the corner's place on the face as seen from
        ///     outside, so the tile shows unmirrored (and a box's side shows the part of the tile at its height).
        /// </summary>
        private static float2 AutoUv(string face, float3 p){
            return face switch{
                "up" => new float2(p.x, p.z),
                "down" => new float2(16f - p.x, p.z),
                "south" => new float2(16f - p.x, p.y),
                "north" => new float2(p.x, p.y),
                "west" => new float2(16f - p.z, p.y),
                _ => new float2(p.z, p.y)
            };
        }

        /// <summary>A point in texels turned by every rotation of its element, in the order written.</summary>
        private static float3 Turn(float3 p, IReadOnlyList<ModelRotation> rotations){
            foreach (ModelRotation r in rotations) p = Turn(p, r);
            return p;
        }

        /// <summary>
        ///     A point in texels turned about the rotation's origin (left-handed, as Unity's Euler angles), its
        ///     two other axes stretched by 1 / cos(angle) with rescale.
        /// </summary>
        private static float3 Turn(float3 p, ModelRotation r){
            float a = math.radians(r.Angle);
            float c = math.cos(a), s = math.sin(a);
            float3 q = p - r.Origin;
            q = r.Axis switch{
                0 => new float3(q.x, q.y * c - q.z * s, q.y * s + q.z * c),
                1 => new float3(q.x * c + q.z * s, q.y, -q.x * s + q.z * c),
                _ => new float3(q.x * c - q.y * s, q.x * s + q.y * c, q.z)
            };
            if (r.Rescale){
                float k = 1f / math.abs(c);
                float3 scale = new(k);
                scale[r.Axis] = 1f;
                q *= scale;
            }

            return q + r.Origin;
        }

        #endregion
    }

    /// <summary>One box of a model, in texels; a box of zero thickness is a single plane.</summary>
    public readonly struct ModelElement{
        public ModelElement(float3 from, float3 to, IReadOnlyList<ModelRotation> rotations, ModelFace?[] faces,
            float4? top = null){
            From = from;
            To = to;
            Rotations = rotations;
            Faces = faces;
            Top = top;
        }

        public float3 From{ get; }
        public float3 To{ get; }

        /// <summary>The box's turns, applied in order; empty for an unturned box.</summary>
        public IReadOnlyList<ModelRotation> Rotations{ get; }

        public bool IsTurned => Rotations.Count > 0;

        /// <summary>
        ///     The rectangle (x1, z1, x2, z2) of the box's upper end where it differs from the lower one: four leaning sides
        ///     that meet in shared edges, like a loose stone's bevel. Null = an upright box.
        /// </summary>
        public float4? Top{ get; }

        /// <summary>An unturned, upright box.</summary>
        public bool IsPlainBox => !IsTurned && !Top.HasValue;

        /// <summary>A corner of the box <see cref="From" /> … <see cref="To" />, moved to <see cref="Top" /> if it is an upper one.</summary>
        public float3 Place(float3 corner){
            if (Top is not { } top || corner.y < To.y) return corner;
            return new float3(corner.x < To.x ? top.x : top.z, corner.y, corner.z < To.z ? top.y : top.w);
        }

        /// <summary>The faces by <see cref="VoxelModel.FaceNames" /> index; null where the box has none.</summary>
        public ModelFace?[] Faces{ get; }
    }

    /// <summary>A box's turn about one axis through <see cref="Origin" /> (texels), in degrees.</summary>
    public readonly struct ModelRotation{
        public ModelRotation(float3 origin, int axis, float angle, bool rescale){
            Origin = origin;
            Axis = axis;
            Angle = angle;
            Rescale = rescale;
        }

        public float3 Origin{ get; }

        /// <summary>0 x, 1 y, 2 z.</summary>
        public int Axis{ get; }

        public float Angle{ get; }
        public bool Rescale{ get; }
    }

    /// <summary>One face of a box as written in the model.</summary>
    public readonly struct ModelFace{
        public ModelFace(float4? uv, int rotation, string texture, QuadDrawCondition cullFace, int glow,
            int lightEmission, bool? ambientOcclusion){
            Uv = uv;
            Rotation = rotation;
            Texture = texture;
            CullFace = cullFace;
            Glow = glow;
            LightEmission = lightEmission;
            AmbientOcclusion = ambientOcclusion;
        }

        /// <summary>Tile rectangle (u1, v1, u2, v2) in texels from the tile's bottom-left; null = from the corners.</summary>
        public float4? Uv{ get; }

        /// <summary>Turns the tile on the face clockwise, 0/90/180/270.</summary>
        public int Rotation{ get; }

        /// <summary>The texture slot without '#'; null = the voxel's texture for the face's side.</summary>
        public string Texture{ get; }

        public QuadDrawCondition CullFace{ get; }
        public int Glow{ get; }
        public int LightEmission{ get; }

        /// <summary>null = the model's default.</summary>
        public bool? AmbientOcclusion{ get; }
    }

    /// <summary>A baked quad and what the registry needs to place it.</summary>
    public readonly struct BakedQuad{
        public BakedQuad(QuadDef quad, QuadDrawCondition condition, QuadDrawCondition face, string texture){
            Quad = quad;
            Condition = condition;
            Face = face;
            Texture = texture;
        }

        public QuadDef Quad{ get; }

        /// <summary>When the quad is drawn: always, or while the neighbour on that side leaves it open.</summary>
        public QuadDrawCondition Condition{ get; }

        /// <summary>The box side the quad came from (before any turn): picks the texture and the biome tint.</summary>
        public QuadDrawCondition Face{ get; }

        /// <summary>Texture slot named by the face, or null.</summary>
        public string Texture{ get; }
    }
}
