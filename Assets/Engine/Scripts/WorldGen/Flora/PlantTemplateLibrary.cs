using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VoxelSo = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.WorldGen.Flora{
    /// <summary>
    ///     The template files of every voxel data package: the text assets under
    ///     <c>Resources/VoxelDataPackages/&lt;package&gt;/Templates</c>, by name (a set file <c>Oak.set.json</c> is named
    ///     <c>Oak.set</c>), and the voxels of every package by full name. Loaded on first use; <see cref="Clear" /> drops the
    ///     cache when the files change.
    /// </summary>
    public static class PlantTemplateLibrary{
        public const string PackagesFolder = "VoxelDataPackages";
        public const string TemplatesFolder = "Templates";
        public const string SetSuffix = ".set";

        /// <summary>Templates added in code (tests, the candidate tool): name → JSON. They win over the package files.</summary>
        public static readonly Dictionary<string, string> Extra = new();

        private static Dictionary<string, TextAsset> _files;
        private static Dictionary<TextAsset, string> _packageOf;
        private static Dictionary<string, VoxelSo> _voxels;

        public static void Clear(){
            _files = null;
            _packageOf = null;
            _voxels = null;
        }

        private static void Load(){
            if (_files != null) return;
            _files = new Dictionary<string, TextAsset>();
            _packageOf = new Dictionary<TextAsset, string>();
            _voxels = new Dictionary<string, VoxelSo>();
            foreach ((_, VoxelDataPackage package) in VoxelPackages.Find()){ // in the order of the ids, as the first with a template counts
                if (package.voxel != null)
                    foreach (VoxelSo v in package.voxel)
                        if (v)
                            _voxels[package.packagePrefix + ":" + v.name] = v;
                foreach (TextAsset file in Resources.LoadAll<TextAsset>($"{PackagesFolder}/{package.name}/{TemplatesFolder}")){
                    if (!file) continue;
                    string key = Key(package.name, file.name);
                    if (_files.TryGetValue(key, out TextAsset first) && first != file)
                        Debug.LogWarning($"Package {package.name} has two template files named {file.name}; only one of them is used. Give each template a name of its own.", file);
                    _files[key] = file;
                    _packageOf[file] = package.name;
                }
            }
        }

        private static string Key(string package, string name){
            return package + "/" + name;
        }

        /// <summary>The voxel with full name <paramref name="fullName" /> (<c>std:LogOak</c>), or null.</summary>
        public static VoxelSo Voxel(string fullName){
            Load();
            return _voxels.TryGetValue(fullName, out VoxelSo v) ? v : null;
        }

        /// <summary>Every template (not set) name of every package, and from <see cref="Extra" />, sorted.</summary>
        public static List<string> TemplateNames(){
            Load();
            SortedSet<string> names = new(Extra.Keys);
            foreach (TextAsset file in _files.Values)
                if (!file.name.EndsWith(SetSuffix, StringComparison.Ordinal))
                    names.Add(file.name);
            return new List<string>(names);
        }

        /// <summary>Every set file of every package, sorted by name.</summary>
        public static List<TextAsset> SetFiles(){
            Load();
            List<TextAsset> sets = new();
            foreach (TextAsset file in _files.Values)
                if (file.name.EndsWith(SetSuffix, StringComparison.Ordinal))
                    sets.Add(file);
            sets.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            return sets;
        }

        /// <summary>
        ///     The JSON of template <paramref name="name" />: from <see cref="Extra" />, else from the package of
        ///     <paramref name="near" /> (a set file), else from the first package that has it. Null when none has it.
        /// </summary>
        public static string TemplateJson(string name, TextAsset near = null){
            if (Extra.TryGetValue(name, out string json)) return json;
            Load();
            if (near && _packageOf.TryGetValue(near, out string package) && _files.TryGetValue(Key(package, name), out TextAsset own)) return own.text;
            foreach (KeyValuePair<string, TextAsset> entry in _files)
                if (entry.Value.name == name)
                    return entry.Value.text;
            return null;
        }

        /// <summary>The name of the package a set or template file lies in, or null.</summary>
        internal static string PackageOf(TextAsset file){
            Load();
            return _packageOf.TryGetValue(file, out string package) ? package : null;
        }

        /// <summary>The text of a set file followed by the texts of the templates it names: all that makes its plants.</summary>
        internal static string SetText(TextAsset file){
            System.Text.StringBuilder text = new(file.text);
            PlantTemplateSet set = PlantTemplateSet.Parse(file.text, file.name, new List<string>());
            if (set != null)
                foreach ((string name, float _) in set.Templates) text.Append('\n').Append(name).Append('\n').Append(TemplateJson(name, file));
            return text.ToString();
        }

        /// <summary>The package file of template <paramref name="name" />, or null.</summary>
        public static TextAsset TemplateAsset(string name){
            Load();
            foreach (KeyValuePair<string, TextAsset> entry in _files)
                if (entry.Value.name == name)
                    return entry.Value;
            return null;
        }

        /// <summary>Template <paramref name="name" /> parsed, or null with the reasons in <paramref name="errors" />.</summary>
        public static PlantTemplate Template(string name, List<string> errors, TextAsset near = null){
            string json = TemplateJson(name, near);
            if (json != null) return PlantTemplate.Parse(json, name, errors);
            errors.Add($"template \"{name}\" not found (Resources/{PackagesFolder}/<package>/{TemplatesFolder}).");
            return null;
        }

        /// <summary>A set file with its templates, or null with the reasons in <paramref name="errors" />.</summary>
        public static PlantTemplateSet Set(TextAsset file, List<PlantTemplate> templates, List<string> errors){
            if (!file){
                errors.Add("no set file.");
                return null;
            }

            PlantTemplateSet set = PlantTemplateSet.Parse(file.text, file.name, errors);
            if (set == null) return null;
            foreach ((string name, float _) in set.Templates){
                PlantTemplate t = Template(name, errors, file);
                if (t != null) templates.Add(t);
            }

            return templates.Count == set.Templates.Count ? set : null;
        }
    }

#if UNITY_EDITOR
    /// <summary>Writing template files in the Editor.</summary>
    public static class PlantTemplateFiles{
        /// <summary>Where a new template goes: the standard package, in a folder named after the part of its name before '_'.</summary>
        public const string Root = "Assets/Engine/Resources/" + PlantTemplateLibrary.PackagesFolder + "/Standard/" + PlantTemplateLibrary.TemplatesFolder;

        /// <summary>Writes a template over its package file, or as a new file under <see cref="Root" />; returns the path.</summary>
        public static string Write(string name, string json){
            TextAsset existing = PlantTemplateLibrary.TemplateAsset(name);
            string path = existing ? UnityEditor.AssetDatabase.GetAssetPath(existing) : null;
            if (string.IsNullOrEmpty(path)){
                int cut = name.IndexOf('_');
                string folder = Root + "/" + (cut > 0 ? name.Substring(0, cut) : name);
                System.IO.Directory.CreateDirectory(folder);
                path = folder + "/" + name + ".json";
            }

            System.IO.File.WriteAllText(path, json);
            UnityEditor.AssetDatabase.ImportAsset(path);
            PlantTemplateLibrary.Extra.Remove(name);
            PlantTemplateLibrary.Clear();
            return path;
        }
    }
#endif

    /// <summary>The checks a template set must pass before the generator uses it (§11.5).</summary>
    public static class PlantTemplateValidator{
        public const int MaxSpacing = 5;

        /// <summary>The most plants a set may list in its <c>topPlants</c>.</summary>
        public const int MaxTopPlants = 4;

        /// <summary>
        ///     Appends every problem of the set and its templates to <paramref name="errors" />: a voxel further than
        ///     <see cref="PlantTemplate.MaxExtent" /> from the anchor column (the same in every orientation), a plant
        ///     higher than <see cref="PlantTemplate.MaxHeight" /> with the band's growth, a voxel name that
        ///     <paramref name="resolve" /> does not know, an orientation suffix on a voxel that does not turn, spacing
        ///     outside 0…<see cref="MaxSpacing" />, chances outside 0…1, and an anchor or trunk outside the grid.
        /// </summary>
        public static void Validate(PlantTemplateSet set, IReadOnlyList<PlantTemplate> templates, Func<string, VoxelSo> resolve, List<string> errors){
            string file = set.Name;
            if (set.Spacing < 0 || set.Spacing > MaxSpacing) errors.Add($"{file}: spacing {set.Spacing} is outside 0…{MaxSpacing}.");
            Chance(set.HoleChance, "holeChance");
            Chance(set.BumpChance, "bumpChance");
            Chance(set.HangChance, "hangChance");
            Chance(set.AltLeafChance, "altLeafChance");
            float total = 0f;
            foreach ((string _, float w) in set.Templates){
                if (w < 0f) errors.Add($"{file}: a template weight is negative.");
                total += math.max(w, 0f);
            }

            if (total <= 0f) errors.Add($"{file}: the template weights sum to 0.");
            if (!string.IsNullOrEmpty(set.AltLeaf)) Entry(set.AltLeaf, file);
            Chance(set.TopPlantChance, "topPlantChance");
            if (set.TopPlants.Count > MaxTopPlants) errors.Add($"{file}: \"topPlants\" lists {set.TopPlants.Count} plants, at most {MaxTopPlants}.");
            foreach (string top in set.TopPlants) Entry(top, file);

            foreach (PlantTemplate t in templates){
                string name = t.Name;
                if (!t.InGrid(t.AnchorX, 0, t.AnchorZ)) errors.Add($"{name}: the anchor lies outside the grid.");
                if (t.Ground < 0 || t.Ground >= t.SizeY) errors.Add($"{name}: the ground layer lies outside the grid.");
                int extent = 0;
                for (int y = 0; y < t.SizeY; y++)
                for (int z = 0; z < t.SizeZ; z++)
                for (int x = 0; x < t.SizeX; x++)
                    if (t.Cells[t.Index(x, y, z)] != 0)
                        extent = math.max(extent, math.max(math.abs(x - t.AnchorX), math.abs(z - t.AnchorZ)));
                if (extent > PlantTemplate.MaxExtent)
                    errors.Add($"{name}: a voxel lies {extent} blocks from the anchor column; at most {PlantTemplate.MaxExtent}.");
                int height = t.SizeY + (t.HasBand ? math.max(set.BandMax, 0) : 0);
                if (height > PlantTemplate.MaxHeight) errors.Add($"{name}: {height} layers high with the band's growth; at most {PlantTemplate.MaxHeight}.");
                if (t.HasBand && t.BandTo > t.SizeY - 1 - t.Ground)
                    errors.Add($"{name}: the trunk band lies outside the grid.");
                foreach ((int x, int z) in t.Trunk)
                    if (math.max(math.abs(x), math.abs(z)) > PlantTemplate.MaxExtent || !t.InGrid(t.AnchorX + x, 0, t.AnchorZ + z))
                        errors.Add($"{name}: trunk column ({x}, {z}) lies outside the grid.");
                foreach (string entry in t.Palette) Entry(entry, name);
            }

            return;

            void Chance(float c, string key){
                if (c < 0f || c > 1f) errors.Add($"{file}: {key} {c} is outside 0…1.");
            }

            void Entry(string entry, string where){
                if (!PlantTemplatePalette.TrySplit(entry, out string fullName, out string suffix)){
                    errors.Add($"{where}: palette entry \"{entry}\" is no voxel name.");
                    return;
                }

                VoxelSo v = resolve(fullName);
                if (!v){
                    errors.Add($"{where}: voxel \"{fullName}\" is unknown.");
                    return;
                }

                if (!PlantTemplatePalette.TryOrientation(v.facing, suffix, out byte _))
                    errors.Add(v.facing == VoxelFacing.None
                        ? $"{where}: \"{entry}\" turns a voxel that has no orientations, so it cannot be turned or mirrored."
                        : $"{where}: \"{entry}\" has an orientation suffix the voxel does not have.");
            }
        }
    }

    /// <summary>Palette entries: a voxel full name with an optional orientation suffix, and how the 8 orientations turn it.</summary>
    public static class PlantTemplatePalette{
        /// <summary>The full name of a voxel asset: its package prefix (std without a package), a colon and its name.</summary>
        public static string FullName(VoxelSo voxel){
            return (voxel.package ? voxel.package.packagePrefix : "std") + ":" + voxel.name;
        }

        /// <summary>Splits <c>std:LogOak#x</c> into the full name and the suffix after '#' (empty without one).</summary>
        public static bool TrySplit(string entry, out string fullName, out string suffix){
            int hash = entry.IndexOf('#');
            fullName = hash < 0 ? entry : entry.Substring(0, hash);
            suffix = hash < 0 ? "" : entry.Substring(hash + 1);
            return fullName.IndexOf(':') > 0 && fullName.IndexOf(':') < fullName.Length - 1;
        }

        /// <summary>The orientation byte of a suffix as <see cref="VoxelOrientation.Suffix" /> writes it, without the '#'.</summary>
        public static bool TryOrientation(VoxelFacing facing, string suffix, out byte orientation){
            orientation = 0;
            if (string.IsNullOrEmpty(suffix)) return true;
            if (facing == VoxelFacing.None) return false;
            bool up = suffix.EndsWith("u", StringComparison.Ordinal);
            string f = up ? suffix.Substring(0, suffix.Length - 1) : suffix;
            int index;
            if (facing == VoxelFacing.Axis)
                index = f switch{ "" or "y" => VoxelOrientation.AxisY, "x" => VoxelOrientation.AxisX, "z" => VoxelOrientation.AxisZ, _ => -1 };
            else if (facing == VoxelFacing.Slab){
                index = f switch{
                    "" when up => VoxelOrientation.SlabLies,
                    "+x" => VoxelOrientation.SlabPosX,
                    "-z" => VoxelOrientation.SlabNegZ,
                    "-x" => VoxelOrientation.SlabNegX,
                    "+z" => VoxelOrientation.SlabPosZ,
                    _ => -1
                };
                if (up && index != VoxelOrientation.SlabLies) return false; // an upright slab has no upper half
            }
            else
                index = f switch{
                    "" or "+z" => VoxelOrientation.FrontPosZ,
                    "+x" => VoxelOrientation.FrontPosX,
                    "-z" => VoxelOrientation.FrontNegZ,
                    "-x" => VoxelOrientation.FrontNegX,
                    "+y" when facing == VoxelFacing.Full => VoxelOrientation.FrontPosY,
                    "-y" when facing == VoxelFacing.Full => VoxelOrientation.FrontNegY,
                    _ => -1
                };
            if (index < 0) return false;
            orientation = VoxelOrientation.Make(index, up);
            return true;
        }

        /// <summary>
        ///     The orientation of a voxel placed in a template turned to <paramref name="o" /> (see
        ///     <see cref="TemplateShape.Orient" />): a horizontal front turns with the template and mirrors across x, a
        ///     lying axis swaps x and z on odd quarter turns; up, down and the upper half stay.
        /// </summary>
        public static byte Turn(VoxelFacing facing, byte orientation, int o){
            int f = orientation & VoxelOrientation.FacingMask;
            bool up = (orientation & VoxelOrientation.UpsideDown) != 0;
            switch (facing){
                case VoxelFacing.Axis:
                    if ((o & 1) != 0 && f != VoxelOrientation.AxisY) f = f == VoxelOrientation.AxisX ? VoxelOrientation.AxisZ : VoxelOrientation.AxisX;
                    break;
                case VoxelFacing.Horizontal:
                case VoxelFacing.Full:
                    if (f < 4){
                        if ((o & 4) != 0 && (f == VoxelOrientation.FrontPosX || f == VoxelOrientation.FrontNegX)) f = 4 - f;
                        f = (f + (o & 3)) & 3;
                    }

                    break;
                case VoxelFacing.Slab:
                    if (f != VoxelOrientation.SlabLies){
                        if ((o & 4) != 0 && (f == VoxelOrientation.SlabPosX || f == VoxelOrientation.SlabNegX)) f = 4 - f;
                        f = (f + (o & 3)) & 3;
                        if (f == 0) f = VoxelOrientation.SlabPosZ;
                    }

                    break;
                default:
                    return orientation;
            }

            return VoxelOrientation.Make(f, up);
        }

        /// <summary>The template's inverse orientation: Orient(Orient(p, o), Inverse(o)) = p.</summary>
        public static int Inverse(int o){
            return (o & 4) != 0 ? o : (4 - (o & 3)) & 3;
        }
    }

    /// <summary>Flattens template sets into a <see cref="PlantTemplateConfig" /> (managed, once per settings change).</summary>
    internal sealed class PlantTemplateBuilder{
        private readonly List<TemplateSetDef> _sets = new();
        private readonly List<TemplateDef> _templates = new();
        private readonly List<TemplateVoxel> _voxels = new();
        private readonly List<TemplateNoiseCell> _noise = new();
        private readonly List<int2> _columns = new();
        private readonly List<ushort> _paletteIds = new();
        private readonly Dictionary<string, int> _palette = new();
        private readonly Dictionary<(TextAsset, string), int> _setIndex = new();
        private readonly Func<VoxelSo, ushort> _voxelId;
        private readonly Func<ushort, byte, ushort> _variantOf;
        private readonly Dictionary<ushort, byte> _classes;

        public PlantTemplateBuilder(Func<VoxelSo, ushort> voxelId, Func<ushort, byte, ushort> variantOf, Dictionary<ushort, byte> classes){
            _voxelId = voxelId;
            _variantOf = variantOf;
            _classes = classes;
        }

        public IReadOnlyList<TemplateSetDef> Sets => _sets;

        /// <summary>
        ///     The index of set <paramref name="file" /> with the palette swaps <paramref name="swaps" /> (full names, from →
        ///     to), added on first use; -1 with the reasons in <paramref name="errors" />. Each set and swap list is added once.
        /// </summary>
        public int Add(TextAsset file, List<string> errors, IReadOnlyList<(string from, string to)> swaps = null){
            string key = swaps == null ? "" : string.Join(";", swaps.Select(s => s.from + ">" + s.to));
            if (_setIndex.TryGetValue((file, key), out int index)) return index;
            List<PlantTemplate> templates = new();
            int before = errors.Count;
            PlantTemplateSet set = PlantTemplateLibrary.Set(file, templates, errors);
            if (set != null) PlantTemplateValidator.Validate(set, templates, PlantTemplateLibrary.Voxel, errors);
            if (set != null && swaps is{ Count: > 0 }) ValidateSwaps(templates, swaps, errors);
            index = set != null && errors.Count == before ? Add(set, templates, swaps) : -1;
            _setIndex[(file, key)] = index;
            return index;
        }

        /// <summary>A swap's target must resolve and take every orientation suffix the swapped voxel has in the set.</summary>
        private static void ValidateSwaps(IReadOnlyList<PlantTemplate> templates, IReadOnlyList<(string from, string to)> swaps, List<string> errors){
            foreach ((string from, string to) in swaps){
                VoxelSo target = PlantTemplateLibrary.Voxel(to);
                if (!target){
                    errors.Add($"swap {from} → {to}: unknown voxel {to}.");
                    continue;
                }

                foreach (PlantTemplate t in templates)
                foreach (string entry in t.Palette)
                    if (PlantTemplatePalette.TrySplit(entry, out string name, out string suffix) && name == from &&
                        !PlantTemplatePalette.TryOrientation(target.facing, suffix, out byte _))
                        errors.Add($"swap {from} → {to}: {t.Name} uses {entry}, which {to} cannot take.");
            }
        }

        /// <summary>A palette entry after the swaps: the voxel replaced, the orientation suffix kept.</summary>
        private static string Swapped(string entry, IReadOnlyList<(string from, string to)> swaps){
            if (swaps == null || !PlantTemplatePalette.TrySplit(entry, out string name, out string suffix)) return entry;
            foreach ((string from, string to) in swaps)
                if (name == from) return string.IsNullOrEmpty(suffix) ? to : to + "#" + suffix;
            return entry;
        }

        /// <summary>Adds a set whose voxel names resolve (validated by the caller), with optional palette swaps; returns its index.</summary>
        public int Add(PlantTemplateSet set, IReadOnlyList<PlantTemplate> templates, IReadOnlyList<(string from, string to)> swaps = null){
            TemplateSetDef def = new(){
                TemplateStart = _templates.Count, TemplateCount = templates.Count,
                Hole = math.saturate(set.HoleChance), Bump = math.saturate(set.BumpChance), Hang = math.saturate(set.HangChance),
                AltLeafChance = math.saturate(set.AltLeafChance),
                BandMin = set.BandMin, BandMax = set.BandMax, SinkMin = set.SinkMin, SinkMax = set.SinkMax,
                Level = set.Level ? (byte)1 : (byte)0, Water = set.Water ? (byte)1 : (byte)0, SinkToLowestGround = set.SinkToLowestGround ? (byte)1 : (byte)0,
                Spacing = math.clamp(set.Spacing, 0, PlantTemplateValidator.MaxSpacing)
            };
            if (!string.IsNullOrEmpty(set.AltLeaf)){
                int alt = Palette(Swapped(set.AltLeaf, swaps), out byte cls);
                def.AltLeaf = _paletteIds[alt * TemplateShape.Orientations];
                def.AltLeafClass = cls;
            }

            if (set.TopPlants.Count > 0 && set.TopPlantChance > 0f){
                def.TopPlantChance = math.saturate(set.TopPlantChance);
                def.TopPlantCount = math.min(set.TopPlants.Count, PlantTemplateValidator.MaxTopPlants);
                for (int i = 0; i < def.TopPlantCount; i++){
                    string entry = Swapped(set.TopPlants[i], swaps);
                    def.TopPlants[i] = Palette(entry, out byte cls);
                    // A water-only plant is written into water only, in its in-water form.
                    if (PlantTemplatePalette.TrySplit(entry, out string name, out _) && PlantTemplateLibrary.Voxel(name) is{ onlyInLiquid: true })
                        cls = FloraVoxelClass.InWater;
                    if (i == 0) def.TopPlantClass = cls;
                }
            }

            float total = 0f;
            foreach ((string _, float w) in set.Templates) total += math.max(w, 0f);
            float cumulative = 0f;
            for (int i = 0; i < templates.Count; i++){
                cumulative += total > 0f ? math.max(set.Templates[i].weight, 0f) / total : 1f / templates.Count;
                TemplateDef d = AddTemplate(templates[i], set, swaps, ref def.Reach);
                d.CumulativeEnd = i == templates.Count - 1 ? 1f : cumulative;
                _templates.Add(d);
            }

            _sets.Add(def);
            return _sets.Count - 1;
        }

        public PlantTemplateConfig ToConfig(Allocator allocator){
            return PlantTemplateConfig.Create(_sets, _templates, _voxels, _noise, _columns, _paletteIds, allocator);
        }

        /// <summary>Whether column (x, z) of <paramref name="t" /> holds a voxel in any layer.</summary>
        private static bool AnyCell(PlantTemplate t, int x, int z){
            for (int y = 0; y < t.SizeY; y++)
                if (t.CellAt(x, y, z) != 0) return true;
            return false;
        }

        private TemplateDef AddTemplate(PlantTemplate t, PlantTemplateSet set, IReadOnlyList<(string from, string to)> swaps, ref int reach){
            TemplateDef d = new(){ VoxelStart = _voxels.Count, NoiseStart = _noise.Count, BandFrom = 0, BandTo = -1, Top = 0 };
            if (t.HasBand){
                d.BandFrom = t.BandFrom;
                d.BandTo = t.BandTo;
            }

            int[] palette = new int[t.Palette.Count];
            byte[] classes = new byte[t.Palette.Count];
            for (int i = 0; i < palette.Length; i++){
                string entry = Swapped(t.Palette[i], swaps);
                palette[i] = Palette(entry, out classes[i]);
                // A water-only plant is written into water only, in its in-water form.
                if (PlantTemplatePalette.TrySplit(entry, out string name, out _) && PlantTemplateLibrary.Voxel(name) is{ onlyInLiquid: true })
                    classes[i] = FloraVoxelClass.InWater;
            }

            // The voxels; leaves with air on a side are outer leaves, but one that something rests on never becomes a hole.
            bool[] outerLeaves = OuterLeaves(t, classes);
            for (int y = 0; y < t.SizeY; y++)
            for (int z = 0; z < t.SizeZ; z++)
            for (int x = 0; x < t.SizeX; x++){
                int c = t.CellAt(x, y, z);
                if (c == 0) continue;
                byte cls = classes[c - 1];
                bool outer = outerLeaves[t.Index(x, y, z)];
                int3 offset = new(x - t.AnchorX, y - t.Ground, z - t.AnchorZ);
                _voxels.Add(new TemplateVoxel{ Offset = offset, Palette = palette[c - 1], Class = cls, Outer = outer ? (byte)1 : (byte)0 });
                reach = math.max(reach, math.max(math.abs(offset.x), math.abs(offset.z)));
                d.Top = math.max(d.Top, offset.y);
                d.Bottom = math.min(d.Bottom, offset.y);
            }

            d.VoxelCount = _voxels.Count - d.VoxelStart;

            // The noise cells: air under a leaf (hang), or beside or above one (bump), within the extent.
            bool noise = set.BumpChance > 0f || set.HangChance > 0f;
            for (int y = 0; y <= t.SizeY && noise; y++)
            for (int z = -1; z <= t.SizeZ; z++)
            for (int x = -1; x <= t.SizeX; x++){
                if (t.CellAt(x, y, z) != 0) continue;
                int3 offset = new(x - t.AnchorX, y - t.Ground, z - t.AnchorZ);
                if (math.max(math.abs(offset.x), math.abs(offset.z)) > PlantTemplate.MaxExtent) continue;
                int3 holder = new(0, 1, 0);
                int leaf = Leaf(t, classes, x, y + 1, z);
                byte kind = TemplateNoiseCell.Hang;
                if (leaf == 0 || set.HangChance <= 0f){
                    kind = TemplateNoiseCell.Bump;
                    leaf = 0;
                    for (int i = 0; i < BumpHolders.Length && leaf == 0 && set.BumpChance > 0f; i++){
                        holder = BumpHolders[i];
                        leaf = Leaf(t, classes, x + holder.x, y + holder.y, z + holder.z);
                    }
                }

                if (leaf == 0) continue;
                bool onLog = Solid(t, classes, x, y + 1, z) || BumpHolders.Any(h => Solid(t, classes, x + h.x, y + h.y, z + h.z));
                _noise.Add(new TemplateNoiseCell{
                    Offset = offset, Palette = palette[leaf - 1], Class = classes[leaf - 1], Kind = kind, Holder = holder,
                    HolderOuter = !onLog && outerLeaves[t.Index(x + holder.x, y + holder.y, z + holder.z)] ? (byte)1 : (byte)0
                });
                reach = math.max(reach, math.max(math.abs(offset.x), math.abs(offset.z)));
                d.Top = math.max(d.Top, offset.y);
            }

            // The free tops: the empty cell above a solid voxel may get one of the set's top plants. They do not
            // count for the plant's top, so a set's fit under the water stays that of its blocks.
            if (set.TopPlants.Count > 0 && set.TopPlantChance > 0f)
                for (int y = 0; y < t.SizeY; y++)
                for (int z = 0; z < t.SizeZ; z++)
                for (int x = 0; x < t.SizeX; x++){
                    int c = t.CellAt(x, y, z);
                    if (c == 0 || classes[c - 1] != FloraVoxelClass.Solid || t.CellAt(x, y + 1, z) != 0) continue;
                    _noise.Add(new TemplateNoiseCell{ Offset = new int3(x - t.AnchorX, y + 1 - t.Ground, z - t.AnchorZ), Kind = TemplateNoiseCell.Top });
                }

            d.NoiseCount = _noise.Count - d.NoiseStart;

            // The contact columns: every column with a voxel in the ground layer (a floating set: in any layer, so the
            // floor stays clear of the whole plant), else the anchor column.
            d.ContactStart = _columns.Count;
            for (int z = 0; z < t.SizeZ; z++)
            for (int x = 0; x < t.SizeX; x++)
                if (set.Water ? AnyCell(t, x, z) : t.CellAt(x, t.Ground, z) != 0)
                    _columns.Add(new int2(x - t.AnchorX, z - t.AnchorZ));
            if (_columns.Count == d.ContactStart) _columns.Add(int2.zero);
            d.ContactCount = _columns.Count - d.ContactStart;

            // The trunk columns, each with the palette entry of its ground-layer voxel (reached down over a pond).
            d.TrunkStart = _columns.Count;
            foreach ((int x, int z) in t.Trunk){
                int c = t.CellAt(t.AnchorX + x, t.Ground, t.AnchorZ + z);
                if (c == 0 || classes[c - 1] != FloraVoxelClass.Solid) continue;
                _columns.Add(new int2(x, z));
                _columns.Add(new int2(palette[c - 1], 0));
            }

            d.TrunkCount = (_columns.Count - d.TrunkStart) / 2;
            return d;
        }

        private static bool Air(PlantTemplate t, byte[] classes, int x, int y, int z){
            int c = t.CellAt(x, y, z);
            return c == 0 || classes[c - 1] == FloraVoxelClass.Air;
        }

        /// <summary>
        ///     The leaves that may become holes (DEC-1222): those with air on a side, without the ones the look of the crown
        ///     rests on. Kept are a leaf with a plant hanging under it, a leaf on top of a log, the leaf a tip sits on (a leaf
        ///     that touches nothing else), and as many more as it takes for every leaf to have a way over kept leaves to a
        ///     log, corners included: whatever else is left out, no part of the crown is loose.
        /// </summary>
        private static bool[] OuterLeaves(PlantTemplate t, byte[] classes){
            bool[] outer = new bool[t.Cells.Length];
            int[] steps = new int[t.Cells.Length]; // steps to the next log + 1; 0 for a cell no way leads to
            List<int3> way = new();
            int lowestLeaves = int.MaxValue;
            for (int y = 0; y < t.SizeY; y++)
            for (int z = 0; z < t.SizeZ; z++)
            for (int x = 0; x < t.SizeX; x++){
                int c = t.CellAt(x, y, z);
                byte cls = c == 0 ? FloraVoxelClass.Air : classes[c - 1];
                if (cls == FloraVoxelClass.Solid){
                    steps[t.Index(x, y, z)] = 1;
                    way.Add(new int3(x, y, z));
                }

                if (cls != FloraVoxelClass.Leaves) continue;
                lowestLeaves = math.min(lowestLeaves, y);
                bool open = false;
                for (int i = 0; i < FaceNeighbours; i++) open |= Air(t, classes, x + Around[i].x, y + Around[i].y, z + Around[i].z);
                outer[t.Index(x, y, z)] = open && !Plant(t, classes, x, y - 1, z) && !Solid(t, classes, x, y - 1, z);
            }

            // A bush without a log stands on its lowest leaves.
            if (way.Count == 0 && lowestLeaves != int.MaxValue)
                for (int z = 0; z < t.SizeZ; z++)
                for (int x = 0; x < t.SizeX; x++)
                    if (Leaf(t, classes, x, lowestLeaves, z) != 0){
                        steps[t.Index(x, lowestLeaves, z)] = 1;
                        way.Add(new int3(x, lowestLeaves, z));
                    }

            for (int i = 0; i < way.Count; i++){
                int next = steps[t.Index(way[i].x, way[i].y, way[i].z)] + 1;
                foreach (int3 d in Around){
                    int3 n = way[i] + d;
                    if (Leaf(t, classes, n.x, n.y, n.z) == 0 || steps[t.Index(n.x, n.y, n.z)] != 0) continue;
                    steps[t.Index(n.x, n.y, n.z)] = next;
                    way.Add(n);
                }
            }

            foreach (int3 p in way){
                if (Leaf(t, classes, p.x, p.y, p.z) == 0) continue;
                int touching = 0, held = -1;
                for (int i = 0; i < FaceNeighbours; i++){
                    int3 n = p + Around[i];
                    if (Air(t, classes, n.x, n.y, n.z) || Plant(t, classes, n.x, n.y, n.z)) continue;
                    touching++;
                    held = t.Index(n.x, n.y, n.z);
                }

                if (touching == 1) outer[held] = false;
            }

            foreach (int3 p in way){
                int step = steps[t.Index(p.x, p.y, p.z)];
                if (step == 1) continue;
                int first = -1;
                bool kept = false;
                foreach (int3 d in Around){
                    int3 n = p + d;
                    if (!t.InGrid(n.x, n.y, n.z)) continue;
                    int cell = t.Index(n.x, n.y, n.z);
                    if (steps[cell] != step - 1) continue;
                    if (first < 0) first = cell;
                    if (kept = !outer[cell]) break;
                }

                if (!kept) outer[first] = false;
            }

            return outer;
        }

        /// <summary>The 26 cells around one: the six at its faces first, then those at its edges, then at its corners.</summary>
        private static readonly int3[] Around = Enumerable.Range(0, 27).Select(i => new int3(i % 3 - 1, i / 9 - 1, i / 3 % 3 - 1))
            .Where(d => math.any(d != 0)).OrderBy(d => math.csum(math.abs(d))).ToArray();

        private const int FaceNeighbours = 6;

        /// <summary>Where a bump looks for the leaf it holds on to: below, then beside.</summary>
        private static readonly int3[] BumpHolders ={ new(0, -1, 0), new(-1, 0, 0), new(1, 0, 0), new(0, 0, -1), new(0, 0, 1) };

        private static bool Solid(PlantTemplate t, byte[] classes, int x, int y, int z){
            int c = t.CellAt(x, y, z);
            return c != 0 && classes[c - 1] == FloraVoxelClass.Solid;
        }

        /// <summary>Whether the cell holds a plant (hanging moss), not leaves or a solid block.</summary>
        private static bool Plant(PlantTemplate t, byte[] classes, int x, int y, int z){
            int c = t.CellAt(x, y, z);
            return c != 0 && classes[c - 1] == FloraVoxelClass.Foliage;
        }

        /// <summary>The cell's palette index + 1 when it holds leaves, else 0.</summary>
        private static int Leaf(PlantTemplate t, byte[] classes, int x, int y, int z){
            int c = t.CellAt(x, y, z);
            return c != 0 && classes[c - 1] == FloraVoxelClass.Leaves ? c : 0;
        }

        /// <summary>The global palette index of an entry, with its voxel ids in the 8 orientations; unknown voxels are air.</summary>
        private int Palette(string entry, out byte cls){
            PlantTemplatePalette.TrySplit(entry, out string fullName, out string suffix);
            VoxelSo voxel = PlantTemplateLibrary.Voxel(fullName);
            cls = voxel ? FloraVoxelClass.Of(voxel.meshLayer, voxel.collision) : FloraVoxelClass.Air;
            if (_palette.TryGetValue(entry, out int index)) return index;
            index = _palette.Count;
            _palette[entry] = index;
            ushort id = voxel ? _voxelId?.Invoke(voxel) ?? 0 : (ushort)0;
            byte orientation = 0;
            if (voxel) PlantTemplatePalette.TryOrientation(voxel.facing, suffix, out orientation);
            for (int o = 0; o < TemplateShape.Orientations; o++){
                byte turned = voxel ? PlantTemplatePalette.Turn(voxel.facing, orientation, o) : (byte)0;
                ushort oid = id != 0 && turned != 0 && _variantOf != null ? _variantOf(id, turned) : id;
                _paletteIds.Add(oid);
                if (oid != 0) _classes[oid] = cls;
            }

            return index;
        }
    }
}
