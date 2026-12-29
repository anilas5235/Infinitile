using System.Collections.Generic;
using Engine.Scripts.WorldGen.Core;
using Engine.Scripts.WorldGen.Settings;
using Unity.Collections;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Flora{
    /// <summary>Burst form of a <see cref="PlantTemplateSet" />, indexed by <see cref="FloraRuleDef.TemplateSet" />.</summary>
    public struct TemplateSetDef{
        /// <summary>The set's templates: a range of <see cref="PlantTemplateConfig.Templates" />.</summary>
        public int TemplateStart, TemplateCount;

        public float Hole, Bump, Hang, AltLeafChance;

        /// <summary>The alternative leaf (0 none) and its replace class.</summary>
        public ushort AltLeaf;

        public byte AltLeafClass;

        /// <summary>Chance per free solid top for a top plant; the palette entries of up to four plants and their replace class.</summary>
        public float TopPlantChance;

        public int4 TopPlants;
        public int TopPlantCount;
        public byte TopPlantClass;

        public int BandMin, BandMax, SinkMin, SinkMax;

        /// <summary>1: every contact column must lie at the anchor's height; 0: within one block.</summary>
        public byte Level;

        /// <summary>1: the ground layer lies at the water level and the plant needs water under its lowest voxel.</summary>
        public byte Water;

        public byte SinkToLowestGround;

        public int Spacing;

        /// <summary>Largest |x| or |z| of any voxel of the set's templates, kept noise cells included.</summary>
        public int Reach;
    }

    /// <summary>Burst form of a <see cref="PlantTemplate" />; offsets are relative to the anchor column and the ground layer.</summary>
    public struct TemplateDef{
        /// <summary>The weighted pick: the template with the first <see cref="CumulativeEnd" /> above u.</summary>
        public float CumulativeEnd;

        public int VoxelStart, VoxelCount, NoiseStart, NoiseCount, ContactStart, ContactCount;

        /// <summary>The trunk columns: <see cref="TrunkCount" /> pairs of <see cref="PlantTemplateConfig.Columns" /> from <see cref="TrunkStart" />.</summary>
        public int TrunkStart, TrunkCount;

        /// <summary>The trunk band in y, inclusive; <see cref="BandTo" /> &lt; <see cref="BandFrom" /> without one.</summary>
        public int BandFrom, BandTo;

        /// <summary>Highest y of any voxel or noise cell before the band grows.</summary>
        public int Top;

        /// <summary>Lowest y of any voxel, at most 0 (the ground layer).</summary>
        public int Bottom;
    }

    /// <summary>One voxel of a template: its offset, its palette entry and replace class, and whether it is an outer leaf.</summary>
    public struct TemplateVoxel{
        public int3 Offset;
        public int Palette;
        public byte Class;

        /// <summary>
        ///     1 for a leaf with air on at least one of its six sides that nothing rests on: no log under it, no plant
        ///     hanging from it, no part of the crown held by it alone. The hole chance applies.
        /// </summary>
        public byte Outer;
    }

    /// <summary>
    ///     An air cell of a template that may get a leaf: beside or above a leaf (bump), or under one (hang); or the free
    ///     top of a solid voxel that may get one of its set's top plants (top).
    /// </summary>
    public struct TemplateNoiseCell{
        public int3 Offset;
        public int Palette;
        public byte Class;
        public byte Kind;

        /// <summary>From the cell to the leaf its own leaf holds on to, and 1 when that leaf may be a hole and no log is beside the cell: then no leaf comes here.</summary>
        public int3 Holder;

        public byte HolderOuter;

        public const byte Bump = 1, Hang = 2, Top = 3;
    }

    /// <summary>A template plant's rolls at one anchor: its template, orientation, band growth and sink.</summary>
    public struct TemplatePick{
        public int Template;

        /// <summary>0…7: bit 2 mirrors x, bits 0–1 count quarter turns that take +z to +x.</summary>
        public int Orientation;

        public int Band, Sink;
    }

    /// <summary>
    ///     The template plants of a density config (§11.5): the sets, their templates, voxels, noise cells, contact and
    ///     trunk columns, and the palette's voxel ids per orientation. Every array is created, empty without templates.
    /// </summary>
    public struct PlantTemplateConfig{
        [ReadOnly] public NativeArray<TemplateSetDef> Sets;
        [ReadOnly] public NativeArray<TemplateDef> Templates;
        [ReadOnly] public NativeArray<TemplateVoxel> Voxels;
        [ReadOnly] public NativeArray<TemplateNoiseCell> Noise;

        /// <summary>
        ///     Contact columns of every template, relative to the anchor; then its trunk columns as pairs: the column, then
        ///     (palette entry of its ground-layer voxel, 0).
        /// </summary>
        [ReadOnly] public NativeArray<int2> Columns;

        /// <summary>[palette · 8 + orientation]: the voxel id of a palette entry in each orientation.</summary>
        [ReadOnly] public NativeArray<ushort> PaletteIds;

        public bool HasSets => Sets.IsCreated && Sets.Length > 0;

        public static PlantTemplateConfig Empty(Allocator allocator){
            return new PlantTemplateConfig{
                Sets = new NativeArray<TemplateSetDef>(0, allocator),
                Templates = new NativeArray<TemplateDef>(0, allocator),
                Voxels = new NativeArray<TemplateVoxel>(0, allocator),
                Noise = new NativeArray<TemplateNoiseCell>(0, allocator),
                Columns = new NativeArray<int2>(0, allocator),
                PaletteIds = new NativeArray<ushort>(0, allocator)
            };
        }

        internal static PlantTemplateConfig Create(List<TemplateSetDef> sets, List<TemplateDef> templates, List<TemplateVoxel> voxels,
            List<TemplateNoiseCell> noise, List<int2> columns, List<ushort> paletteIds, Allocator allocator){
            return new PlantTemplateConfig{
                Sets = ToNative(sets, allocator),
                Templates = ToNative(templates, allocator),
                Voxels = ToNative(voxels, allocator),
                Noise = ToNative(noise, allocator),
                Columns = ToNative(columns, allocator),
                PaletteIds = ToNative(paletteIds, allocator)
            };
        }

        private static NativeArray<T> ToNative<T>(List<T> list, Allocator allocator) where T : unmanaged{
            NativeArray<T> array = new(list.Count, allocator);
            for (int i = 0; i < list.Count; i++) array[i] = list[i];
            return array;
        }

        public void Dispose(){
            if (Sets.IsCreated) Sets.Dispose();
            if (Templates.IsCreated) Templates.Dispose();
            if (Voxels.IsCreated) Voxels.Dispose();
            if (Noise.IsCreated) Noise.Dispose();
            if (Columns.IsCreated) Columns.Dispose();
            if (PaletteIds.IsCreated) PaletteIds.Dispose();
        }
    }

    /// <summary>
    ///     Places a template plant: the rolls (<see cref="Pick" />), the orientation of an offset (<see cref="Orient" />)
    ///     and the voxels with the outer-leaf noise and the trunk band (<see cref="Build" />). Every roll reads the anchor's
    ///     world column and the template's own grid, so every chunk builds the same plant.
    /// </summary>
    public static class TemplateShape{
        public const int Orientations = 8;

        /// <summary>
        ///     The rolls of the set's plant anchored at world column (wx, wz). When the rolled plant's
        ///     <see cref="TopOffset" /> exceeds <paramref name="maxTop" />, the template is rolled again with the same draw
        ///     among the set's templates that stay at or below it, by their weights; when none does, the first roll stays and
        ///     the caller leaves the anchor empty.
        /// </summary>
        public static TemplatePick Pick(int wx, int wz, uint seed, in TemplateSetDef set, in PlantTemplateConfig t, int maxTop = int.MaxValue){
            TemplatePick pick = new(){ Template = set.TemplateStart + set.TemplateCount - 1 };
            float u = Hash.Hash01(wx, wz, seed, HashSalts.TemplatePick);
            for (int i = set.TemplateStart; i < set.TemplateStart + set.TemplateCount; i++){
                if (u >= t.Templates[i].CumulativeEnd) continue;
                pick.Template = i;
                break;
            }

            pick.Orientation = (int)(Hash.Hash32(wx, wz, seed, HashSalts.TemplateOrientation) & 7u);
            pick.Band = Band(wx, wz, seed, set, t.Templates[pick.Template]);
            pick.Sink = set.SinkMax > set.SinkMin
                ? set.SinkMin + (int)(Hash.Hash32(wx, wz, seed, HashSalts.TemplateSink) % (uint)(set.SinkMax - set.SinkMin + 1))
                : set.SinkMin;
            if (maxTop != int.MaxValue && TopOffset(pick, t) > maxTop) PickLower(wx, wz, seed, u, set, t, maxTop, ref pick);
            return pick;
        }

        /// <summary>The band growth of template <paramref name="d" /> at (wx, wz); 0 without a band.</summary>
        private static int Band(int wx, int wz, uint seed, in TemplateSetDef set, in TemplateDef d){
            if (d.BandTo < d.BandFrom) return 0;
            int band = set.BandMax > set.BandMin
                ? set.BandMin + (int)(Hash.Hash32(wx, wz, seed, HashSalts.TemplateBand) % (uint)(set.BandMax - set.BandMin + 1))
                : set.BandMin;
            // The band keeps at least one layer.
            return math.max(band, d.BandFrom - d.BandTo);
        }

        /// <summary>The roll of <see cref="Pick" /> again, over the templates whose top stays at or below <paramref name="maxTop" />.</summary>
        private static void PickLower(int wx, int wz, uint seed, float u, in TemplateSetDef set, in PlantTemplateConfig t, int maxTop, ref TemplatePick pick){
            int end = set.TemplateStart + set.TemplateCount;
            float total = 0f, previous = 0f;
            for (int i = set.TemplateStart; i < end; i++){
                TemplateDef d = t.Templates[i];
                if (d.Top + Band(wx, wz, seed, set, d) - pick.Sink <= maxTop) total += d.CumulativeEnd - previous;
                previous = d.CumulativeEnd;
            }

            if (total <= 0f) return;
            float target = u * total, sum = 0f;
            previous = 0f;
            for (int i = set.TemplateStart; i < end; i++){
                TemplateDef d = t.Templates[i];
                float weight = d.CumulativeEnd - previous;
                previous = d.CumulativeEnd;
                int band = Band(wx, wz, seed, set, d);
                if (d.Top + band - pick.Sink > maxTop) continue;
                // The last fitting template takes the rest, so rounding never leaves the roll without one.
                pick.Template = i;
                pick.Band = band;
                sum += weight;
                if (target < sum) return;
            }
        }

        /// <summary>Offset (x, z) in orientation <paramref name="o" />: mirrored in x first, then quarter turns (x, z) → (z, −x).</summary>
        public static int2 Orient(int2 xz, int o){
            if ((o & 4) != 0) xz.x = -xz.x;
            for (int r = o & 3; r > 0; r--) xz = new int2(xz.y, -xz.x);
            return xz;
        }

        /// <summary>The highest voxel above the anchor's base voxel: the template's top, the band's growth, minus the sink.</summary>
        public static int TopOffset(in TemplatePick pick, in PlantTemplateConfig t){
            return t.Templates[pick.Template].Top + pick.Band - pick.Sink;
        }

        /// <summary>
        ///     The voxels of the picked plant into <paramref name="voxels" />, offsets relative to the anchor's base voxel
        ///     (y 0 = the template's ground layer) before the sink. Holes, bumps, hangs and the alternative leaf are hashed
        ///     from the anchor's world column and each cell's oriented offset.
        /// </summary>
        public static void Build(int wx, int wz, uint seed, in TemplatePick pick, in TemplateSetDef set, in PlantTemplateConfig t,
            ref NativeList<FloraVoxel> voxels){
            TemplateDef d = t.Templates[pick.Template];
            int o = pick.Orientation;
            for (int i = d.VoxelStart; i < d.VoxelStart + d.VoxelCount; i++){
                TemplateVoxel v = t.Voxels[i];
                Emit(wx, wz, seed, v.Offset, v.Palette, v.Class, v.Outer != 0 ? set.Hole : 0f, HashSalts.TemplateHole, false, pick, set, d, t, ref voxels);
            }

            for (int i = d.NoiseStart; i < d.NoiseStart + d.NoiseCount; i++){
                TemplateNoiseCell n = t.Noise[i];
                if (n.Kind == TemplateNoiseCell.Top){
                    if (set.TopPlantChance <= 0f || set.TopPlantCount <= 0) continue;
                    int2 at = Orient(n.Offset.xz, pick.Orientation);
                    float roll = Hash.Hash01(wx + at.x, n.Offset.y, wz + at.y, seed, HashSalts.TemplateTopPick);
                    int k = math.min((int)(roll * set.TopPlantCount), set.TopPlantCount - 1);
                    Emit(wx, wz, seed, n.Offset, set.TopPlants[k], set.TopPlantClass, set.TopPlantChance, HashSalts.TemplateTopPlant, true, pick, set, d, t,
                        ref voxels);
                    continue;
                }

                float chance = n.Kind == TemplateNoiseCell.Hang ? set.Hang : set.Bump;
                if (chance <= 0f) continue;
                int2 held = Orient(n.Holder.xz, pick.Orientation);
                Emit(wx, wz, seed, n.Offset, n.Palette, n.Class, chance, HashSalts.TemplateExtra, true, pick, set, d, t, ref voxels,
                    n.HolderOuter != 0 ? new int3(held.x, n.Holder.y, held.y) : int3.zero);
            }
        }

        /// <summary>
        ///     One template cell at each output layer the band maps it to. A kept voxel (<paramref name="extra" /> false) is
        ///     left out with chance <paramref name="chance" />; an extra one is put with that chance, unless the leaf at
        ///     <paramref name="holder" /> from it (oriented; zero for none) is a hole.
        /// </summary>
        private static void Emit(int wx, int wz, uint seed, int3 offset, int palette, byte cls, float chance, uint salt, bool extra,
            in TemplatePick pick, in TemplateSetDef set, in TemplateDef d, in PlantTemplateConfig t, ref NativeList<FloraVoxel> voxels,
            int3 holder = default){
            int2 xz = Orient(offset.xz, pick.Orientation);
            int y = offset.y;
            bool hasBand = d.BandTo >= d.BandFrom;
            int first, last, step;
            if (!hasBand || y < d.BandFrom){
                first = last = y;
                step = 1;
            }
            else if (y > d.BandTo){
                first = last = y + pick.Band;
                step = 1;
            }
            else if (pick.Band < 0){
                if (y > d.BandTo + pick.Band) return;
                first = last = y;
                step = 1;
            }
            else{
                // The band's layers repeat upwards: output layer u takes source layer from + (u − from) mod length.
                step = d.BandTo - d.BandFrom + 1;
                first = y;
                last = d.BandTo + pick.Band;
            }

            ushort id = t.PaletteIds[palette * Orientations + pick.Orientation];
            for (int u = first; u <= last; u += step){
                int ax = wx + xz.x, az = wz + xz.y;
                if (chance > 0f){
                    float h = Hash.Hash01(ax, u, az, seed, salt);
                    if (extra ? h >= chance : h < chance) continue;
                    if (math.any(holder != 0) && Hash.Hash01(ax + holder.x, u + holder.y, az + holder.z, seed, HashSalts.TemplateHole) < set.Hole) continue;
                }
                else if (extra) continue;

                ushort voxel = id;
                byte c = cls;
                if (cls == FloraVoxelClass.Leaves && set.AltLeaf != 0 && set.AltLeafChance > 0f &&
                    Hash.Hash01(ax, u, az, seed, HashSalts.TemplateAltLeaf) < set.AltLeafChance){
                    voxel = set.AltLeaf;
                    c = set.AltLeafClass;
                }

                voxels.Add(new FloraVoxel{ Offset = new int3(xz.x, u, xz.y), Voxel = voxel, Class = c });
            }
        }
    }
}
