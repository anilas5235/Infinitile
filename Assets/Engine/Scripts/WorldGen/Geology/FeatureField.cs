using System.Runtime.CompilerServices;
using Engine.Scripts.WorldGen.Graph;
using Unity.Mathematics;

namespace Engine.Scripts.WorldGen.Geology{
    /// <summary>What a node row draws into the feature channels and the local fluid (§10.18).</summary>
    public enum FeatureShape : byte{
        /// <summary>No shape: a list-only row (strata bodies, locate); its features leave every channel neutral.</summary>
        None = 0,

        /// <summary>
        ///     A flat disc of the shape radius R: weight 1 − r / R and distance r / R inside it. With a fluid it holds a
        ///     flat lake at the row's fluid level over the disc. For tests and mods; the shipped rows draw none.
        /// </summary>
        Disc = 1,

        /// <summary>
        ///     A land volcano (§10.18, <see cref="VolcanoShapes" />): a stratovolcano with its crater, notch, lake and
        ///     cinder cones (members).
        /// </summary>
        Volcano = 2,

        /// <summary>A volcanic plug (§10.18, <see cref="RelativeShapes" />): a flat-topped basalt tower on a talus.</summary>
        Plug = 3,

        /// <summary>A maar: a round crater with a low ring and a lake below the old ground.</summary>
        Maar = 4,

        /// <summary>
        ///     A geothermal field: no height, only its kind and its field share; its members are its colour springs and
        ///     geysers (<see cref="ColourSprings" />), which P6e writes.
        /// </summary>
        Geothermal = 5,

        /// <summary>
        ///     A hot-spot chain (<see cref="IslandShapes" />): the chain's middle island, with the other islands of the line
        ///     as members; each draws its age (shield, forested, guyot).
        /// </summary>
        Hotspot = 6,

        /// <summary>
        ///     A vent field of the deep sea (<see cref="VentShapes" />): a low swell with a crack, as added height alone; every
        ///     other channel stays neutral.
        /// </summary>
        Vent = 7,

        /// <summary>A doline of the karst land (<see cref="DolineShapes" />): a bowl, as added height alone, over a shaft that <see cref="Density.DolineCarvePass" /> carves.</summary>
        Doline = 8,

        /// <summary>
        ///     A cave highlight (<see cref="HighlightShapes" />): a large room deep under the ground that <see cref="Density.HighlightPass" />
        ///     carves. It draws no channel and keeps nothing off the ground over it.
        /// </summary>
        Highlight = 9
    }

    /// <summary>
    ///     The feature field (AD-148): the values of the feature input channels (<see cref="GraphInputs" />) at a
    ///     column, from the chunk's (or a tool's) feature list. One function for every caller (the chunk's lattice and
    ///     column programs, the flora ring, the tools), so the interpreter and the generated code read the same rows.
    ///     Arithmetic, square roots and divisions only (W2-ID-02): the same bits on every machine.
    /// </summary>
    public static unsafe class FeatureField{
        private const int Lanes = GraphLimits.MaxLanes;

        /// <summary>Whether a row of <paramref name="shape" /> draws something at the surface: a channel, a fluid or its own outline.</summary>
        private static bool Draws(byte shape){
            return shape != (byte)FeatureShape.None && shape != (byte)FeatureShape.Highlight;
        }

        /// <summary>Whether any of the <paramref name="count" /> features draws a shape at the surface.</summary>
        public static bool AnyShape(Feature* list, int count, FeatureTypeDef* types){
            for (int i = 0; i < count; i++)
                if (Draws(types[list[i].Type].Shape))
                    return true;
            return false;
        }

        /// <summary>
        ///     The channels at column (x, z) into <paramref name="channels" /> (<see cref="GraphInputs.Count" /> floats). The
        ///     flow channels (<see cref="GraphInputs.Ribbon" />, <see cref="GraphInputs.Lava" />), the kind and the field share
        ///     (<see cref="GraphInputs.Kind" />, <see cref="GraphInputs.Field" />, AD-226) only when <paramref name="columns" />:
        ///     they are read by per-column outputs alone, and the lattice keeps them neutral.
        /// </summary>
        public static void Fill(Feature* list, int count, FeatureTypeDef* types, float x, float z, float* channels, bool columns = true){
            VolcanoShapes.LavaFlow flow = default;
            Fill(list, count, types, x, z, channels, columns, ref flow);
        }

        /// <summary><paramref name="flow" /> keeps the lava flow of the last volcano over the columns.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Fill(Feature* list, int count, FeatureTypeDef* types, float x, float z, float* channels, bool columns, ref VolcanoShapes.LavaFlow flow,
            VolcanoShapes.LavaFlow* flows = null, int flowCount = 0){
            for (int k = 0; k < GraphInputs.Count; k++) channels[k] = GraphInputs.Neutral(k);
            // AD-191: the activity of the volcano with the highest weight here, constant over its list radius.
            float best = -1f;
            // AD-226: the relative whose shape radius holds the column at the smallest r / R decides the kind, else a volcano.
            float relative = 2f, kind = GraphInputs.KindNone, field = 0f;
            bool volcano = false, island = false;
            for (int i = 0; i < count; i++){
                Feature f = list[i];
                FeatureShape shape = (FeatureShape)types[f.Type].Shape;
                if (!Draws((byte)shape) || f.ShapeRadius <= 0) continue;
                float dx = x - f.Centre.x, dz = z - f.Centre.y;
                float d2 = dx * dx + dz * dz;
                switch (shape){
                    case FeatureShape.Disc:{
                        float radius = f.ShapeRadius;
                        if (d2 >= radius * radius) continue;
                        float t = math.sqrt(d2) / radius;
                        // The strongest feature wins.
                        channels[GraphInputs.Weight] = math.max(channels[GraphInputs.Weight], 1f - t);
                        channels[GraphInputs.Distance] = math.min(channels[GraphInputs.Distance], t);
                        break;
                    }
                    case FeatureShape.Volcano:{
                        if (f.IsMember){
                            float radius = f.ShapeRadius;
                            if (d2 >= radius * radius) continue;
                            VolcanoShapes.CinderCone(f, math.sqrt(d2), channels);
                            break;
                        }

                        float reach = f.Radius;
                        if (d2 >= reach * reach) continue;
                        volcano = true;
                        float r = math.sqrt(d2);
                        float w = VolcanoShapes.Volcano(f, dx, dz, r, channels);
                        // No rule reads the flows since DEC-557: only the lava flow of an active volcano.
                        if (columns && f.Activity == VolcanoShapes.Active && r < f.ShapeRadius){
                            if (flowCount > 0 && !flow.IsOf(f)) flow = VolcanoShapes.LavaFlow.Find(flows, flowCount, f);
                            VolcanoShapes.Ribbons(f, dx, dz, r, ref flow, out float ribbon, out float lava, true);
                            channels[GraphInputs.Ribbon] = math.min(channels[GraphInputs.Ribbon], ribbon);
                            channels[GraphInputs.Lava] = math.min(channels[GraphInputs.Lava], lava);
                        }

                        if (w > best){
                            best = w;
                            channels[GraphInputs.Activity] = f.Activity + 1;
                        }

                        break;
                    }
                    case FeatureShape.Plug:
                    case FeatureShape.Maar:{
                        float reach = f.Radius;
                        if (d2 >= reach * reach) continue;
                        float r = math.sqrt(d2);
                        float t = shape == FeatureShape.Plug ? RelativeShapes.Plug(f, r, channels) : RelativeShapes.Maar(f, r, channels);
                        if (r < f.ShapeRadius && t < relative){
                            relative = t;
                            kind = shape == FeatureShape.Plug ? GraphInputs.KindPlug : GraphInputs.KindMaar;
                        }

                        break;
                    }
                    case FeatureShape.Hotspot:{
                        float reach = IslandShapes.Reach(f);
                        if (d2 >= reach * reach) continue;
                        island |= IslandShapes.Channels(f, shape, dx, dz, math.sqrt(d2), channels, columns);
                        break;
                    }
                    case FeatureShape.Vent:{
                        float reach = f.ShapeRadius;
                        if (d2 >= reach * reach) continue;
                        channels[GraphInputs.Add] += VentShapes.Height(f, dx, dz);
                        break;
                    }
                    case FeatureShape.Doline:{
                        float reach = f.ShapeRadius;
                        if (d2 >= reach * reach) continue;
                        channels[GraphInputs.Add] += DolineShapes.Height(f, dx, dz);
                        break;
                    }
                    case FeatureShape.Geothermal:{
                        // A field's springs and geysers draw no channel: P6e writes them.
                        if (ColourSprings.IsPart(f)) continue;
                        float radius = f.ShapeRadius;
                        if (d2 >= radius * radius) continue;
                        float r = math.sqrt(d2);
                        field = math.max(field, RelativeShapes.FieldShare(f, r));
                        if (r / radius < relative){
                            relative = r / radius;
                            kind = GraphInputs.KindGeothermal;
                        }

                        break;
                    }
                }
            }

            channels[GraphInputs.Add] = math.clamp(channels[GraphInputs.Add], -64f, 64f);
            if (columns){
                channels[GraphInputs.Kind] = kind != GraphInputs.KindNone ? kind :
                    volcano ? GraphInputs.KindVolcano :
                    island ? GraphInputs.KindIsland : GraphInputs.KindNone;
                channels[GraphInputs.Field] = field;
            }
        }

        /// <summary>
        ///     The share of plants the volcanoes keep at column (x, z) (DEC-534, <see cref="VolcanoShapes.FloraKeep" />): 1
        ///     off every volcano's shape radius. The active shield islands thin theirs too (<see cref="IslandShapes.FloraKeep" />);
        ///     an active volcano's lava flow (<see cref="VolcanoShapes.OnFlow" />), the bare scoria of the cinder cones
        ///     (<see cref="VolcanoDress.CinderBare" />), the islands' column fields (<see cref="VolcanoDress.FieldBare" />), the
        ///     deep sea's vent fields (<see cref="VentShapes.Bare" />) and the dolines' bare rock (<see cref="DolineShapes.Bare" />)
        ///     keep none; the geothermal fields' plants follow their fringe (<see cref="ColourSprings.Fringe" />).
        ///     <paramref name="cinder" /> and <paramref name="columns" /> say whether the dress has the scoria and the columns,
        ///     <paramref name="warm" /> is the column's <see cref="VolcanoDress.Warmth" />, <paramref name="flows" /> the chunk's
        ///     lava flows with their ends; <paramref name="tall" /> asks for a tree or another tall plant, of which a doline's
        ///     bowl keeps few (<see cref="DolineShapes.Trees" />).
        /// </summary>
        internal static float FloraKeep(Feature* list, int count, FeatureTypeDef* types, float x, float z, bool cinder = true, bool columns = true,
            float warm = VolcanoDress.ColdFade, VolcanoShapes.LavaFlow* flows = null, int flowCount = 0, bool tall = false){
            float keep = 1f;
            for (int i = 0; i < count; i++){
                Feature f = list[i];
                byte shape = types[f.Type].Shape;
                if (f.ShapeRadius <= 0) continue;
                if (shape == (byte)FeatureShape.Hotspot && f.Variant == IslandShapes.Shield){
                    float ex = x - f.Centre.x, ez = z - f.Centre.y;
                    float er = math.sqrt(ex * ex + ez * ez);
                    // Nothing grows on the fresh flow, nor right at its edge.
                    if (er <= IslandShapes.LiftEnd * f.ShapeRadius && IslandShapes.HasFlow(f) && IslandShapes.Flows(f, ex, ez, er, out _) < 1.25f) return 0f;
                    keep = math.min(keep, IslandShapes.FloraKeep(f, FeatureShape.Hotspot, er));
                }

                if (shape == (byte)FeatureShape.Vent && VentShapes.Bare(f, x - f.Centre.x, z - f.Centre.y)) return 0f;
                if (shape == (byte)FeatureShape.Doline){
                    if (DolineShapes.Bare(f, x - f.Centre.x, z - f.Centre.y)) return 0f;
                    if (tall) keep = math.min(keep, DolineShapes.Trees(f, x - f.Centre.x, z - f.Centre.y));
                }

                if (columns && shape == (byte)FeatureShape.Hotspot && VolcanoDress.FieldBare(f, (int)math.floor(x), (int)math.floor(z), warm)) return 0f;
                if (shape != (byte)FeatureShape.Volcano) continue;
                float dx = x - f.Centre.x, dz = z - f.Centre.y, d2 = dx * dx + dz * dz;
                if (d2 >= (float)f.ShapeRadius * f.ShapeRadius) continue;
                if (f.IsMember){
                    if (cinder && VolcanoDress.CinderBare(f, dx, dz)) return 0f;
                    continue;
                }

                float r = math.sqrt(d2);
                // Nothing grows on the lava's way, down to the cooled tongue's end in the ash or the woods.
                if (f.Activity == VolcanoShapes.Active && OnTongue(f, dx, dz, r, flows, flowCount)) return 0f;
                keep = math.min(keep, VolcanoShapes.FloraKeep(f, VolcanoShapes.Reach(f, dx, dz, r)));
            }

            return keep;
        }

        /// <summary>Whether the column lies on the flow's lava or its cooled tongue, before the end of its arm.</summary>
        private static bool OnTongue(in Feature f, float dx, float dz, float r, VolcanoShapes.LavaFlow* flows, int flowCount){
            VolcanoShapes.LavaFlow flow = default;
            for (int i = 0; i < flowCount; i++)
                if (flows[i].IsOf(f)) flow = flows[i];
            return VolcanoShapes.OnFlow(f, dx, dz, r, VolcanoDress.TongueReach, ref flow, out _, out float beside, out _, out _) && math.abs(beside) < VolcanoDress.TongueReach;
        }

        /// <summary>
        ///     The share of a sea island's trees at column (x, z) that are palms (<see cref="IslandShapes.PalmShare" />): the
        ///     largest over the islands over the sea that reach the column; 0 off every island.
        /// </summary>
        public static float PalmShare(Feature* list, int count, FeatureTypeDef* types, float x, float z){
            float share = 0f;
            for (int i = 0; i < count; i++){
                Feature f = list[i];
                if (f.ShapeRadius <= 0 || types[f.Type].Shape != (byte)FeatureShape.Hotspot || f.Variant == IslandShapes.Guyot) continue;
                float dx = x - f.Centre.x, dz = z - f.Centre.y;
                share = math.max(share, IslandShapes.PalmShare(f, math.sqrt(dx * dx + dz * dz)));
            }

            return share;
        }

        /// <summary>
        ///     Whether column (x, z) lies inside the outline of a volcano (<see cref="VolcanoShapes.Reach" />) or the shape
        ///     radius of one of its cinder cones, where the trees keep the mountain ceiling (<see cref="VolcanoShapes.TreeLineCeiling" />).
        /// </summary>
        public static bool OnVolcano(Feature* list, int count, FeatureTypeDef* types, float x, float z){
            for (int i = 0; i < count; i++){
                Feature f = list[i];
                if (types[f.Type].Shape != (byte)FeatureShape.Volcano || f.ShapeRadius <= 0) continue;
                float dx = x - f.Centre.x, dz = z - f.Centre.y, radius = f.ShapeRadius, d2 = dx * dx + dz * dz;
                if (d2 >= radius * radius) continue;
                if (f.IsMember || VolcanoShapes.Reach(f, dx, dz, math.sqrt(d2)) < radius) return true;
            }

            return false;
        }

        /// <summary>
        ///     Whether column (x, z) lies inside the shape radius of a feature that draws a shape (where its weight is above
        ///     0): no pond, log, canyon or sea cave there. A sea island over the sea counts to <see cref="IslandShapes.CoastEnd" />
        ///     of its radius, which no headland passes.
        /// </summary>
        public static bool InsideShape(Feature* list, int count, FeatureTypeDef* types, float x, float z){
            for (int i = 0; i < count; i++){
                Feature f = list[i];
                byte shape = types[f.Type].Shape;
                if (!Draws(shape) || f.ShapeRadius <= 0) continue;
                float dx = x - f.Centre.x, dz = z - f.Centre.y, radius = f.ShapeRadius;
                if (shape == (byte)FeatureShape.Hotspot && f.Variant != IslandShapes.Guyot) radius *= IslandShapes.CoastEnd;
                if (dx * dx + dz * dz < radius * radius) return true;
            }

            return false;
        }

        /// <summary>
        ///     The chunk's columns inside a feature shape (<see cref="InsideShape" />) into <paramref name="mask" /> (x · 32 + z,
        ///     1 inside); false, with the mask untouched, when the chunk lists no shape.
        /// </summary>
        public static bool ShapeColumns(ref Density.DensityChunkBuffers b, int2 origin, byte* mask){
            if (b.FeatureNodes == 0) return false;
            const int n = Density.DensityLayout.ChunkSize;
            bool any = false;
            for (int x = 0; x < n; x++)
            for (int z = 0; z < n; z++){
                bool inside = InsideShape(b.Features, b.FeatureCount, b.FeatureTypes, origin.x + x, origin.y + z);
                mask[x * n + z] = inside ? (byte)1 : (byte)0;
                any |= inside;
            }

            return any;
        }

        /// <summary>
        ///     The channels of the first <paramref name="padded" /> lanes of a register file into its input rows, at the
        ///     columns in rows 0 (x) and 2 (z); the flow channels only for per-column programs (<paramref name="columns" />,
        ///     <see cref="Fill" />), with the ends of the chunk's lava <paramref name="flows" />. Without a shape in the list the rows keep their neutral values.
        /// </summary>
        internal static void FillRows(Feature* list, int count, FeatureTypeDef* types, float* registers, int padded, bool columns, VolcanoShapes.LavaFlow* flows = null, int flowCount = 0){
            float* channels = stackalloc float[GraphInputs.Count];
            VolcanoShapes.LavaFlow flow = default;
            for (int i = 0; i < padded; i++){
                Fill(list, count, types, registers[i], registers[2 * Lanes + i], channels, columns, ref flow, flows, flowCount);
                for (int k = 0; k < GraphInputs.Count; k++) registers[(GraphLimits.InputRow0 + k) * Lanes + i] = channels[k];
            }
        }
    }
}
