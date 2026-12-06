using System;
using System.Collections.Generic;
using System.IO;
using Engine.Scripts.VoxelConfig.Data.Generation;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.WorldGen.Flora;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using VoxelSo = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Editor.WorldGen{
    /// <summary>
    ///     Template candidates from today's parametric trees: each variant of a <see cref="TreeSpecies" /> built for a few
    ///     seeds with <see cref="TreeShape" />, without its leaf noise (the template set adds that; a crown of other voxels
    ///     keeps it), bare wood trimmed, identical shapes skipped, and written as template files for the owner to pick
    ///     from (§11.5).
    /// </summary>
    public static class TemplateCandidates{
        public const string Folder = PlantTemplateFiles.Root + "/_Candidates";
        /// <summary>Distinct candidates per variant at least; a kind with few variants gets more, so it has <see cref="MinPerKind" />.</summary>
        public const int SeedsPerVariant = 4;

        public const int MinPerKind = 12;

        /// <summary>Seeds tried per wanted candidate before a variant gives up (identical shapes are skipped).</summary>
        public const int TriesPerCandidate = 6;

        [MenuItem("Infinitile/Flora/Generate Template Candidates")]
        public static void GenerateAll(){
            int written = 0, skipped = 0;
            foreach (string guid in AssetDatabase.FindAssets("t:TreeSpecies")){
                TreeSpecies species = AssetDatabase.LoadAssetAtPath<TreeSpecies>(AssetDatabase.GUIDToAssetPath(guid));
                if (!species || species.Variants == null) continue;
                List<(string, float)> entries = new();
                string folder = $"{Folder}/{species.name}";
                int seeds = math.max(SeedsPerVariant, (MinPerKind + species.Variants.Count - 1) / math.max(1, species.Variants.Count));
                HashSet<string> shapes = new();
                for (int v = 0; v < species.Variants.Count; v++)
                for (int k = 0, kept = 0; k < seeds * TriesPerCandidate && kept < seeds; k++){
                    string name = $"{species.name}_v{v}c{kept}";
                    PlantTemplate t = FromTree(species, v, (uint)(1 + k * 7919), name, out string why);
                    if (t == null){
                        Debug.LogWarning($"{name}: {why}");
                        skipped++;
                        break;
                    }

                    if (!shapes.Add(Shape(t))) continue;
                    kept++;
                    Directory.CreateDirectory(folder);
                    File.WriteAllText($"{folder}/{name}.json", t.ToJson());
                    entries.Add((name, 1f));
                    written++;
                }

                if (entries.Count == 0) continue;
                PlantTemplateSet set = SetFrom(species, species.name + "Candidates");
                set.Templates.AddRange(entries);
                File.WriteAllText($"{folder}/{set.Name}{PlantTemplateLibrary.SetSuffix}.json", set.ToJson());
            }

            AssetDatabase.Refresh();
            PlantTemplateLibrary.Clear();
            Debug.Log($"Template candidates: {written} written to {Folder}, {skipped} skipped.");
        }

        /// <summary>A template's grid and palette, without its name: equal for identical shapes.</summary>
        private static string Shape(PlantTemplate t){
            return $"{t.SizeX},{t.SizeY},{t.SizeZ},{t.AnchorX},{t.AnchorZ}|{string.Join(";", t.Palette)}|{Convert.ToBase64String(t.Cells)}";
        }

        /// <summary>The set values a species' first variant suggests: its noise chances, sink, spacing and alternative leaf.</summary>
        public static PlantTemplateSet SetFrom(TreeSpecies species, string name){
            TreeVariant v = species.Variants.Find(x => x != null) ?? new TreeVariant();
            PlantTemplateSet set = new(){
                Name = name,
                HoleChance = math.saturate(v.HoleChance), BumpChance = math.saturate(v.BumpChance), HangChance = math.saturate(v.HangChance),
                AltLeafChance = v.AltLeafVoxel ? math.saturate(v.AltLeafChance) : 0f, AltLeaf = v.AltLeafVoxel ? FullName(v.AltLeafVoxel) : "",
                Level = v.Lying, SinkMin = math.max(0, math.min(v.Sink.Min, v.Sink.Max)), SinkMax = math.max(0, math.max(v.Sink.Min, v.Sink.Max)),
                Spacing = math.clamp(v.SpacingRadius, 0, PlantTemplateValidator.MaxSpacing)
            };
            return set;
        }

        /// <summary>
        ///     Variant <paramref name="variant" /> of a species built for one seed as a template, or null (with the reason)
        ///     when it is empty, reaches beyond <see cref="PlantTemplate.MaxExtent" /> or is higher than
        ///     <see cref="PlantTemplate.MaxHeight" />.
        /// </summary>
        public static PlantTemplate FromTree(TreeSpecies species, int variant, uint seed, string name, out string why){
            why = null;
            Dictionary<VoxelSo, ushort> ids = new();
            Dictionary<ushort, (VoxelSo voxel, byte orientation)> back = new();
            ushort next = 0;

            ushort Id(VoxelSo voxel){
                if (ids.TryGetValue(voxel, out ushort id)) return id;
                id = ++next;
                ids[voxel] = id;
                back[id] = (voxel, 0);
                return id;
            }

            Dictionary<(ushort, byte), ushort> variants = new();

            ushort VariantOf(ushort id, byte orientation){
                if (variants.TryGetValue((id, orientation), out ushort v)) return v;
                v = ++next;
                variants[(id, orientation)] = v;
                back[v] = (back[id].voxel, orientation);
                return v;
            }

            List<TreeVariantDef> defs = new();
            Dictionary<ushort, byte> classes = new();
            FloraConfigBuilder.AddTree(species, Id, VariantOf, defs, classes, species, false);
            if (variant < 0 || variant >= defs.Count){
                why = "no such variant.";
                return null;
            }

            TreeVariantDef def = defs[variant];
            // The template set adds the leaf noise and the alternative leaf, but only to leaves: a crown of other voxels
            // (a boulder's stone) keeps the variant's own noise, so its candidates differ.
            bool leafy = def.LeafVoxel != 0 && classes.TryGetValue(def.LeafVoxel, out byte crown) && crown == FloraVoxelClass.Leaves;
            if (leafy || def.LeafVoxel == 0)
                def.HoleChance = def.BumpChance = def.HangChance = def.AltLeafChance = 0f;
            TreeRoll roll = TreeShape.Roll(0, 0, seed, variant, def);
            NativeList<FloraVoxel> list = new(512, Allocator.Temp);
            Dictionary<int3, FloraVoxel> voxels = new();
            try{
                TreeShape.Build(int3.zero, roll, def, seed, ref list);
                foreach (FloraVoxel fv in list){
                    if (fv.Voxel == 0 || fv.Offset.y < 0) continue;
                    if (!voxels.TryGetValue(fv.Offset, out FloraVoxel old) || old.Class < fv.Class) voxels[fv.Offset] = fv;
                }
            }
            finally{
                list.Dispose();
            }

            HashSet<int2> trunk = new();
            if (!roll.Lying)
                for (int x = 0; x < roll.Width; x++)
                for (int z = 0; z < roll.Width; z++)
                    trunk.Add(new int2(x, z));
            if (leafy && !roll.Lying) TrimBareBranches(voxels, trunk);
            if (voxels.Count == 0){
                why = "the variant builds no voxels.";
                return null;
            }

            int3 min = int3.zero, max = int3.zero;
            foreach (int3 p in voxels.Keys){
                min = math.min(min, p);
                max = math.max(max, p);
            }

            int extent = math.max(math.cmax(math.abs(min.xz)), math.cmax(math.abs(max.xz)));
            if (extent > PlantTemplate.MaxExtent){
                why = $"reaches {extent} blocks from its trunk; at most {PlantTemplate.MaxExtent}.";
                return null;
            }

            int3 size = max - min + 1;
            if (size.y > PlantTemplate.MaxHeight){
                why = $"{size.y} high; at most {PlantTemplate.MaxHeight}.";
                return null;
            }

            PlantTemplate t = PlantTemplate.Create(name, size.x, size.y, size.z, -min.x, -min.z, 0);
            foreach (KeyValuePair<int3, FloraVoxel> e in voxels){
                (VoxelSo so, byte orientation) = back[e.Value.Voxel];
                int3 g = e.Key - min;
                t.Cells[t.Index(g.x, g.y, g.z)] = (byte)(t.PaletteIndex(FullName(so) + VoxelOrientation.Suffix(so.facing, orientation)) + 1);
            }

            foreach (int2 c in trunk)
                if (voxels.ContainsKey(new int3(c.x, 0, c.y)))
                    t.Trunk.Add((c.x, c.y));
            t.Trunk.Sort();
            return t;
        }

        /// <summary>
        ///     Trims bare wood until none is left: a branch log (above the ground layer, outside the trunk columns) with no
        ///     leaf and at most one other log among its 26 neighbours, and a bare trunk tip (a
        ///     trunk-column log with nothing in the nine cells above it and no leaf in the eight beside it). Trunks (leaning ones too) keep a log above and below.
        /// </summary>
        public static void TrimBareBranches(Dictionary<int3, FloraVoxel> voxels, HashSet<int2> trunk){
            List<int3> remove = new();
            do{
                remove.Clear();
                foreach (KeyValuePair<int3, FloraVoxel> e in voxels){
                    if (e.Value.Class != FloraVoxelClass.Solid || e.Key.y <= 0) continue;
                    if (trunk.Contains(e.Key.xz)){
                        if (BareTip(voxels, e.Key)) remove.Add(e.Key);
                        continue;
                    }

                    bool leaf = false;
                    int logs = 0;
                    for (int dx = -1; dx <= 1 && !leaf; dx++)
                    for (int dy = -1; dy <= 1 && !leaf; dy++)
                    for (int dz = -1; dz <= 1 && !leaf; dz++){
                        if (dx == 0 && dy == 0 && dz == 0 || !voxels.TryGetValue(e.Key + new int3(dx, dy, dz), out FloraVoxel n)) continue;
                        leaf = n.Class == FloraVoxelClass.Leaves;
                        if (n.Class == FloraVoxelClass.Solid) logs++;
                    }

                    if (!leaf && logs <= 1) remove.Add(e.Key);
                }

                foreach (int3 p in remove) voxels.Remove(p);
            } while (remove.Count > 0);
        }

        /// <summary>Nothing in the nine cells above <paramref name="p" /> and no leaf in the eight cells around it.</summary>
        private static bool BareTip(Dictionary<int3, FloraVoxel> voxels, int3 p){
            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++){
                if (voxels.ContainsKey(p + new int3(dx, 1, dz))) return false;
                if ((dx != 0 || dz != 0) && voxels.TryGetValue(p + new int3(dx, 0, dz), out FloraVoxel n) && n.Class == FloraVoxelClass.Leaves) return false;
            }

            return true;
        }

        private static string FullName(VoxelSo voxel){
            return PlantTemplatePalette.FullName(voxel);
        }
    }

    /// <summary>Drops the template cache when a template file changes.</summary>
    public sealed class PlantTemplatePostprocessor : AssetPostprocessor{
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom){
            if (Touches(imported) || Touches(deleted) || Touches(moved) || Touches(movedFrom)) PlantTemplateLibrary.Clear();
        }

        private static bool Touches(string[] paths){
            foreach (string p in paths)
                if (p.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && p.Contains("/" + PlantTemplateLibrary.TemplatesFolder + "/"))
                    return true;
            return false;
        }
    }
}
