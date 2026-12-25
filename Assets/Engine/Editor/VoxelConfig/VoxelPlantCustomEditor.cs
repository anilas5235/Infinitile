using Engine.Scripts.VoxelConfig.Data.Voxel;
using UnityEditor;

namespace Engine.Editor.VoxelConfig{
    /// <summary>Inspector of <see cref="VoxelPlant" />: shows the fields its support and form use.</summary>
    [CustomEditor(typeof(VoxelPlant))]
    [CanEditMultipleObjects]
    public class VoxelPlantCustomEditor : UnityEditor.Editor{
        public override void OnInspectorGUI(){
            serializedObject.Update();
            Field("voxel");
            SerializedProperty support = Field("support"), form;
            Field(support.enumValueIndex == (int)VoxelSupport.Liquid ? "floatsOn" : "holdsOn");
            form = Field("form");
            if (form.enumValueIndex == (int)VoxelPlantForm.Sizes) Field("larger");
            if (form.enumValueIndex == (int)VoxelPlantForm.Column){
                Field("tip");
                Field("neck");
                Field("root");
                Field("maxDry");
            }

            serializedObject.ApplyModifiedProperties();
        }

        private SerializedProperty Field(string name){
            SerializedProperty property = serializedObject.FindProperty(name);
            EditorGUILayout.PropertyField(property, true);
            return property;
        }
    }
}
