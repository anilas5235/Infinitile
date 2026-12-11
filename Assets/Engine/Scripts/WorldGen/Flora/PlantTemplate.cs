using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Engine.Scripts.WorldGen.Settings;

namespace Engine.Scripts.WorldGen.Flora{
    /// <summary>
    ///     A template plant: a small voxel grid read from a JSON text file. The anchor column and the ground layer
    ///     place it: offset (0, 0, 0) is the first voxel above the anchor column's top block, layers below the ground
    ///     layer are sunk into the ground. The palette holds voxel full names (<c>std:LogOak</c>), optionally with an
    ///     orientation suffix (<c>std:LogOak#x</c>, see <see cref="VoxelConfig.Data.Voxel.VoxelOrientation.Suffix" />).
    /// </summary>
    public sealed class PlantTemplate{
        public const int FormatVersion = 1;

        /// <summary>Largest |x| or |z| of a voxel from the anchor column, bumps included.</summary>
        public const int MaxExtent = 8;

        /// <summary>Largest height in layers, the trunk band's growth included.</summary>
        public const int MaxHeight = 40;

        /// <summary>Characters of the grid rows: '.' is air, the others index the palette in this order.</summary>
        public const string Digits = "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";

        public const char Air = '.';

        public string Name = "";
        public int SizeX, SizeY, SizeZ;

        /// <summary>Grid column of the anchor.</summary>
        public int AnchorX, AnchorZ;

        /// <summary>Grid layer of y 0; the layers below it are sunk into the ground.</summary>
        public int Ground;

        /// <summary>The trunk band in y (relative to the ground layer), inclusive; <see cref="HasBand" /> false without one.</summary>
        public int BandFrom = -1, BandTo = -1;

        /// <summary>Trunk columns relative to the anchor; a trunk over a pond reaches down under them.</summary>
        public readonly List<(int x, int z)> Trunk = new();

        public readonly List<string> Palette = new();

        /// <summary>[(y · SizeZ + z) · SizeX + x]: 0 air, otherwise the palette index + 1.</summary>
        public byte[] Cells = Array.Empty<byte>();

        public bool HasBand => BandFrom >= 0 && BandTo >= BandFrom;

        public int Index(int x, int y, int z){
            return (y * SizeZ + z) * SizeX + x;
        }

        public bool InGrid(int x, int y, int z){
            return (uint)x < (uint)SizeX && (uint)y < (uint)SizeY && (uint)z < (uint)SizeZ;
        }

        /// <summary>The palette index + 1 at grid cell (x, y, z), 0 for air and outside the grid.</summary>
        public int CellAt(int x, int y, int z){
            return InGrid(x, y, z) ? Cells[Index(x, y, z)] : 0;
        }

        /// <summary>An empty grid of the given size.</summary>
        public static PlantTemplate Create(string name, int sizeX, int sizeY, int sizeZ, int anchorX, int anchorZ, int ground){
            return new PlantTemplate{
                Name = name, SizeX = sizeX, SizeY = sizeY, SizeZ = sizeZ, AnchorX = anchorX, AnchorZ = anchorZ, Ground = ground,
                Cells = new byte[sizeX * sizeY * sizeZ]
            };
        }

        /// <summary>The palette index of <paramref name="entry" />, added when missing.</summary>
        public int PaletteIndex(string entry){
            int i = Palette.IndexOf(entry);
            if (i >= 0) return i;
            Palette.Add(entry);
            return Palette.Count - 1;
        }

        // --- JSON ----------------------------------------------------------------------------------------------------

        /// <summary>Reads a template file; problems go to <paramref name="errors" /> and give null.</summary>
        public static PlantTemplate Parse(string json, string file, List<string> errors){
            Dictionary<string, object> root;
            try{
                root = JsonReader.Parse(json) as Dictionary<string, object>;
            }
            catch (FormatException e){
                errors.Add($"{file}: {e.Message}");
                return null;
            }

            if (root == null){
                errors.Add($"{file}: the file must hold one JSON object.");
                return null;
            }

            int before = errors.Count;
            PlantTemplate t = new(){ Name = Str(root, "name", file, errors) };
            if (Int(root, "formatVersion", file, errors) != FormatVersion) errors.Add($"{file}: formatVersion must be {FormatVersion}.");
            if (Str(root, "kind", file, errors) != "template") errors.Add($"{file}: kind must be \"template\".");
            int[] size = Ints(root, "size", 3, file, errors);
            int[] anchor = Ints(root, "anchor", 2, file, errors);
            t.Ground = root.ContainsKey("ground") ? Int(root, "ground", file, errors) : 0;
            if (root.TryGetValue("band", out object band) && band != null){
                int[] b = Ints(root, "band", 2, file, errors);
                if (b != null){
                    t.BandFrom = b[0];
                    t.BandTo = b[1];
                }
            }

            if (root.TryGetValue("trunk", out object trunk) && trunk is List<object> columns)
                foreach (object c in columns)
                    if (c is List<object>{ Count: 2 } xz && xz[0] is double x && xz[1] is double z) t.Trunk.Add(((int)x, (int)z));
                    else errors.Add($"{file}: every trunk column must be [x, z].");

            if (root.TryGetValue("palette", out object palette) && palette is List<object> entries)
                foreach (object e in entries)
                    if (e is string s && s.Length > 0) t.Palette.Add(s);
                    else errors.Add($"{file}: every palette entry must be a voxel name.");
            else errors.Add($"{file}: \"palette\" must be a list of voxel names.");

            if (t.Palette.Count > Digits.Length) errors.Add($"{file}: at most {Digits.Length} palette entries.");
            if (size == null || anchor == null || errors.Count > before) return null;

            t.SizeX = size[0];
            t.SizeY = size[1];
            t.SizeZ = size[2];
            t.AnchorX = anchor[0];
            t.AnchorZ = anchor[1];
            if (t.SizeX < 1 || t.SizeY < 1 || t.SizeZ < 1){
                errors.Add($"{file}: every size must be at least 1.");
                return null;
            }

            t.Cells = new byte[t.SizeX * t.SizeY * t.SizeZ];
            if (!(root.TryGetValue("layers", out object layers) && layers is List<object> layerList && layerList.Count == t.SizeY)){
                errors.Add($"{file}: \"layers\" must hold {t.SizeY} layers (size y), bottom first.");
                return null;
            }

            for (int y = 0; y < t.SizeY; y++){
                if (!(layerList[y] is List<object> rows && rows.Count == t.SizeZ)){
                    errors.Add($"{file}: layer {y} must hold {t.SizeZ} rows (size z).");
                    return null;
                }

                for (int z = 0; z < t.SizeZ; z++){
                    if (!(rows[z] is string row && row.Length == t.SizeX)){
                        errors.Add($"{file}: layer {y} row {z} must be a string of {t.SizeX} characters (size x).");
                        return null;
                    }

                    for (int x = 0; x < t.SizeX; x++){
                        char ch = row[x];
                        if (ch == Air) continue;
                        int k = Digits.IndexOf(ch);
                        if (k < 0 || k >= t.Palette.Count){
                            errors.Add($"{file}: layer {y} row {z} column {x}: '{ch}' is not a palette index.");
                            return null;
                        }

                        t.Cells[t.Index(x, y, z)] = (byte)(k + 1);
                    }
                }
            }

            return t;
        }

        /// <summary>The template as a JSON file: one row per line, layers bottom first.</summary>
        public string ToJson(){
            StringBuilder sb = new();
            sb.Append("{\n");
            sb.Append("  \"formatVersion\": ").Append(FormatVersion).Append(",\n");
            sb.Append("  \"kind\": \"template\",\n");
            sb.Append("  \"name\": ").Append(Quote(Name)).Append(",\n");
            sb.Append("  \"size\": [").Append(SizeX).Append(", ").Append(SizeY).Append(", ").Append(SizeZ).Append("],\n");
            sb.Append("  \"anchor\": [").Append(AnchorX).Append(", ").Append(AnchorZ).Append("],\n");
            sb.Append("  \"ground\": ").Append(Ground).Append(",\n");
            if (HasBand) sb.Append("  \"band\": [").Append(BandFrom).Append(", ").Append(BandTo).Append("],\n");
            sb.Append("  \"trunk\": [");
            for (int i = 0; i < Trunk.Count; i++) sb.Append(i > 0 ? ", " : "").Append('[').Append(Trunk[i].x).Append(", ").Append(Trunk[i].z).Append(']');
            sb.Append("],\n");
            sb.Append("  \"palette\": [");
            for (int i = 0; i < Palette.Count; i++) sb.Append(i > 0 ? ", " : "").Append(Quote(Palette[i]));
            sb.Append("],\n");
            sb.Append("  \"layers\": [\n");
            char[] row = new char[SizeX];
            for (int y = 0; y < SizeY; y++){
                sb.Append("    [\n");
                for (int z = 0; z < SizeZ; z++){
                    for (int x = 0; x < SizeX; x++){
                        int c = Cells[Index(x, y, z)];
                        row[x] = c == 0 ? Air : Digits[c - 1];
                    }

                    sb.Append("      \"").Append(row).Append('"').Append(z < SizeZ - 1 ? ",\n" : "\n");
                }

                sb.Append(y < SizeY - 1 ? "    ],\n" : "    ]\n");
            }

            sb.Append("  ]\n}\n");
            return sb.ToString();
        }

        internal static string Quote(string s){
            StringBuilder sb = new("\"");
            foreach (char c in s ?? "")
                switch (c){
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }

            return sb.Append('"').ToString();
        }

        internal static string Str(Dictionary<string, object> root, string key, string file, List<string> errors){
            if (root.TryGetValue(key, out object v) && v is string s) return s;
            errors.Add($"{file}: \"{key}\" must be a string.");
            return "";
        }

        internal static int Int(Dictionary<string, object> root, string key, string file, List<string> errors){
            if (root.TryGetValue(key, out object v) && v is double d && Math.Abs(d - Math.Round(d)) < 1e-9) return (int)Math.Round(d);
            errors.Add($"{file}: \"{key}\" must be a whole number.");
            return 0;
        }

        internal static float Float(Dictionary<string, object> root, string key, float fallback, string file, List<string> errors){
            if (!root.TryGetValue(key, out object v)) return fallback;
            if (v is double d) return (float)d;
            errors.Add($"{file}: \"{key}\" must be a number.");
            return fallback;
        }

        internal static int[] Ints(Dictionary<string, object> root, string key, int count, string file, List<string> errors){
            if (root.TryGetValue(key, out object v) && v is List<object> list && list.Count == count){
                int[] r = new int[count];
                for (int i = 0; i < count; i++){
                    if (!(list[i] is double d) || Math.Abs(d - Math.Round(d)) > 1e-9){
                        errors.Add($"{file}: \"{key}\" must be {count} whole numbers.");
                        return null;
                    }

                    r[i] = (int)Math.Round(d);
                }

                return r;
            }

            errors.Add($"{file}: \"{key}\" must be {count} whole numbers.");
            return null;
        }
    }

    /// <summary>
    ///     A template set: the weighted templates of one plant kind and how they vary when placed (§11.5). Read from a
    ///     <c>&lt;name&gt;.set.json</c> file; a flora rule references the file.
    /// </summary>
    public sealed class PlantTemplateSet{
        public string Name = "";

        /// <summary>Template names (files in the same package) and weights.</summary>
        public readonly List<(string file, float weight)> Templates = new();

        public float HoleChance = .2f, BumpChance = .1f, HangChance = .05f, AltLeafChance;

        /// <summary>Alternative leaf voxel (full name), or empty.</summary>
        public string AltLeaf = "";

        /// <summary>
        ///     Plants (full names, at most <see cref="PlantTemplateValidator.MaxTopPlants" />) that may stand on the free top of
        ///     a solid template voxel, one picked per cell; empty: none.
        /// </summary>
        public readonly List<string> TopPlants = new();

        /// <summary>Chance per free solid top that one of <see cref="TopPlants" /> stands on it.</summary>
        public float TopPlantChance;

        /// <summary>Layers the trunk band may drop (negative) or add.</summary>
        public int BandMin, BandMax;

        /// <summary>True: the ground under every contact column must be level; false: within one block.</summary>
        public bool Level;

        /// <summary>
        ///     True: the plant floats; its ground layer lies at the water level (the first air voxel above the sea), the
        ///     layers below it in the water, and it stands only where the floor lies below its lowest voxel.
        /// </summary>
        public bool Water;

        public int SinkMin, SinkMax;

        /// <summary>A sunk plant on a slope sinks further, to the lowest ground under its contact columns.</summary>
        public bool SinkToLowestGround;

        /// <summary>No other multi-block anchor within this many blocks (at most 5).</summary>
        public int Spacing = 3;

        public static PlantTemplateSet Parse(string json, string file, List<string> errors){
            Dictionary<string, object> root;
            try{
                root = JsonReader.Parse(json) as Dictionary<string, object>;
            }
            catch (FormatException e){
                errors.Add($"{file}: {e.Message}");
                return null;
            }

            if (root == null){
                errors.Add($"{file}: the file must hold one JSON object.");
                return null;
            }

            int before = errors.Count;
            PlantTemplateSet s = new(){ Name = PlantTemplate.Str(root, "name", file, errors) };
            if (PlantTemplate.Int(root, "formatVersion", file, errors) != PlantTemplate.FormatVersion)
                errors.Add($"{file}: formatVersion must be {PlantTemplate.FormatVersion}.");
            if (PlantTemplate.Str(root, "kind", file, errors) != "set") errors.Add($"{file}: kind must be \"set\".");
            if (root.TryGetValue("templates", out object list) && list is List<object> templates && templates.Count > 0){
                foreach (object o in templates)
                    if (o is Dictionary<string, object> e && e.TryGetValue("file", out object f) && f is string name){
                        float w = PlantTemplate.Float(e, "weight", 1f, file, errors);
                        s.Templates.Add((name, w));
                    }
                    else errors.Add($"{file}: every template entry needs \"file\" (and an optional \"weight\").");
            }
            else errors.Add($"{file}: \"templates\" must list at least one template.");

            s.HoleChance = PlantTemplate.Float(root, "holeChance", s.HoleChance, file, errors);
            s.BumpChance = PlantTemplate.Float(root, "bumpChance", s.BumpChance, file, errors);
            s.HangChance = PlantTemplate.Float(root, "hangChance", s.HangChance, file, errors);
            s.AltLeafChance = PlantTemplate.Float(root, "altLeafChance", 0f, file, errors);
            if (root.TryGetValue("altLeaf", out object alt) && alt != null)
                s.AltLeaf = alt as string ?? "";
            if (root.TryGetValue("topPlants", out object tops) && tops != null){
                if (tops is List<object> names)
                    foreach (object o in names)
                        if (o is string top) s.TopPlants.Add(top);
                        else errors.Add($"{file}: \"topPlants\" must list voxel names.");
                else errors.Add($"{file}: \"topPlants\" must be a list of voxel names.");
            }

            s.TopPlantChance = PlantTemplate.Float(root, "topPlantChance", 0f, file, errors);
            if (root.ContainsKey("band")){
                int[] b = PlantTemplate.Ints(root, "band", 2, file, errors);
                if (b != null){
                    s.BandMin = Math.Min(b[0], b[1]);
                    s.BandMax = Math.Max(b[0], b[1]);
                }
            }

            if (root.TryGetValue("ground", out object ground)){
                if (ground is "level") s.Level = true;
                else if (ground is "water") s.Water = true;
                else if (!(ground is "near")) errors.Add($"{file}: \"ground\" must be \"near\", \"level\" or \"water\".");
            }

            if (root.ContainsKey("sink")){
                int[] k = PlantTemplate.Ints(root, "sink", 2, file, errors);
                if (k != null){
                    s.SinkMin = Math.Max(0, Math.Min(k[0], k[1]));
                    s.SinkMax = Math.Max(s.SinkMin, Math.Max(k[0], k[1]));
                }
            }

            if (root.TryGetValue("sinkToLowestGround", out object lowest)) s.SinkToLowestGround = lowest is true;
            if (root.ContainsKey("spacing")) s.Spacing = PlantTemplate.Int(root, "spacing", file, errors);
            return errors.Count > before ? null : s;
        }

        public string ToJson(){
            StringBuilder sb = new();
            CultureInfo inv = CultureInfo.InvariantCulture;
            sb.Append("{\n");
            sb.Append("  \"formatVersion\": ").Append(PlantTemplate.FormatVersion).Append(",\n");
            sb.Append("  \"kind\": \"set\",\n");
            sb.Append("  \"name\": ").Append(PlantTemplate.Quote(Name)).Append(",\n");
            sb.Append("  \"templates\": [\n");
            for (int i = 0; i < Templates.Count; i++)
                sb.Append("    {\"file\": ").Append(PlantTemplate.Quote(Templates[i].file)).Append(", \"weight\": ")
                    .Append(Templates[i].weight.ToString("R", inv)).Append(i < Templates.Count - 1 ? "},\n" : "}\n");
            sb.Append("  ],\n");
            sb.Append("  \"holeChance\": ").Append(HoleChance.ToString("R", inv)).Append(",\n");
            sb.Append("  \"bumpChance\": ").Append(BumpChance.ToString("R", inv)).Append(",\n");
            sb.Append("  \"hangChance\": ").Append(HangChance.ToString("R", inv)).Append(",\n");
            sb.Append("  \"altLeaf\": ").Append(PlantTemplate.Quote(AltLeaf)).Append(",\n");
            sb.Append("  \"altLeafChance\": ").Append(AltLeafChance.ToString("R", inv)).Append(",\n");
            if (TopPlants.Count > 0 || TopPlantChance != 0f){
                sb.Append("  \"topPlants\": [");
                for (int i = 0; i < TopPlants.Count; i++) sb.Append(i > 0 ? ", " : "").Append(PlantTemplate.Quote(TopPlants[i]));
                sb.Append("],\n");
                sb.Append("  \"topPlantChance\": ").Append(TopPlantChance.ToString("R", inv)).Append(",\n");
            }

            sb.Append("  \"band\": [").Append(BandMin).Append(", ").Append(BandMax).Append("],\n");
            sb.Append("  \"ground\": ").Append(Water ? "\"water\"" : Level ? "\"level\"" : "\"near\"").Append(",\n");
            sb.Append("  \"sink\": [").Append(SinkMin).Append(", ").Append(SinkMax).Append("],\n");
            sb.Append("  \"sinkToLowestGround\": ").Append(SinkToLowestGround ? "true" : "false").Append(",\n");
            sb.Append("  \"spacing\": ").Append(Spacing).Append('\n');
            sb.Append("}\n");
            return sb.ToString();
        }
    }
}
