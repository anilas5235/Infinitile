using System.Text;
using Unity.Collections;

namespace Engine.Scripts.VoxelConfig.Registry{
    /// <summary>
    ///     Makes the fixed names of the registries. A <see cref="FixedString32Bytes" /> throws for a text that is too long only
    ///     while Unity's collection checks are on; a player build cuts it instead, so two long names could become one
    ///     (DEC-1238). The length is therefore checked here, in bytes.
    /// </summary>
    public static class VoxelNames{
        /// <summary>The most bytes of a full name, with its package prefix and the colon.</summary>
        public static int MaxBytes => FixedString32Bytes.UTF8MaxLengthInBytes;

        /// <summary>The name of <paramref name="text" /> (null: the empty name); false and the empty name when it is longer than <see cref="MaxBytes" />.</summary>
        public static bool TryMake(string text, out FixedString32Bytes name){
            name = default;
            if (string.IsNullOrEmpty(text)) return true;
            if (Encoding.UTF8.GetByteCount(text) > MaxBytes) return false;
            name = new FixedString32Bytes(text);
            return true;
        }
    }
}
