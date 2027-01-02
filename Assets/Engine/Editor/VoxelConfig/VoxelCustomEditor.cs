using System;
using Engine.Scripts.VoxelConfig.Data.Mesh;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using UnityEditor;
using UnityEngine;

namespace Engine.Editor.VoxelConfig{
    /// <summary>
    ///     Custom inspector for <see cref="Voxel" /> that shows texture fields based on the selected texture mode.
    /// </summary>
    [CustomEditor(typeof(Voxel))]
    [CanEditMultipleObjects]
    public class VoxelCustomEditor : UnityEditor.Editor{
        /// <summary>
        ///     Draws the custom inspector UI for voxel definitions.
        /// </summary>
        public override void OnInspectorGUI(){
            Voxel voxelDef = (Voxel)target;

            serializedObject.Update();

            EditorGUI.BeginDisabledGroup(true);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("package"));
            EditorGUILayout.TextField("Full Name", voxelDef.GetFullName().ToString());
            EditorGUI.EndDisabledGroup();

            EditorGUILayout.PropertyField(serializedObject.FindProperty("meshLayer"));
            SerializedProperty collision = serializedObject.FindProperty("collision");
            EditorGUILayout.PropertyField(collision);
            if (collision.boolValue && voxelDef.meshLayer != MeshLayer.Solid)
                EditorGUILayout.PropertyField(serializedObject.FindProperty("collisionHeight"));
            if (!collision.boolValue){
                EditorGUILayout.PropertyField(serializedObject.FindProperty("bodyFrom"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("bodyTo"));
            }

            if (voxelDef.category == VoxelCategory.Liquids)
                EditorGUILayout.PropertyField(serializedObject.FindProperty("swimSpeed"));

            EditorGUILayout.PropertyField(serializedObject.FindProperty("unbreakable"));

            EditorGUILayout.PropertyField(serializedObject.FindProperty("alwaysRenderAllFaces"));

            SerializedProperty biomeTint = serializedObject.FindProperty("biomeTint");
            EditorGUILayout.PropertyField(biomeTint);
            if (biomeTint.enumValueIndex != 0)
                EditorGUILayout.PropertyField(serializedObject.FindProperty("biomeTintMask"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("glow"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("lightAttenuation"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("lightEmission"));

            if (voxelDef.meshLayer == MeshLayer.Transparent){
                EditorGUILayout.PropertyField(serializedObject.FindProperty("depthFadeDistance"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("surfaceAlpha"));
                if (voxelDef.category == VoxelCategory.Liquids && !voxelDef.alphaCutout)
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("liquidSurface"), true);
                SerializedProperty usePostProcess = serializedObject.FindProperty("usePostProcess");
                EditorGUILayout.PropertyField(usePostProcess);
                if (usePostProcess.boolValue)
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("postProcess"));
            }

            EditorGUILayout.PropertyField(serializedObject.FindProperty("model"));
            if (voxelDef.inLiquid) EditorGUILayout.PropertyField(serializedObject.FindProperty("inLiquidModel"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("facing"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("topBottom"));
            if (voxelDef.facing == VoxelFacing.Slab) EditorGUILayout.PropertyField(serializedObject.FindProperty("doubled"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("textureMode"));
            switch (voxelDef.TextureMode){
                case Voxel.VoxelTexMode.AllSame:
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("all"));
                    break;

                case Voxel.VoxelTexMode.TopBottomSides:
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("top"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("bottom"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("side"));
                    break;

                case Voxel.VoxelTexMode.SixSidesUnique:
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("top"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("bottom"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("front"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("back"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("left"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("right"));
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }

            EditorGUILayout.PropertyField(serializedObject.FindProperty("textureSlots"), true);

            serializedObject.ApplyModifiedProperties();
        }
    }
}
