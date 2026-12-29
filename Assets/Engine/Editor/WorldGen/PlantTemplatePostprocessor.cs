using System;
using Engine.Scripts.WorldGen.Flora;
using UnityEditor;

namespace Engine.Editor.WorldGen{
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
