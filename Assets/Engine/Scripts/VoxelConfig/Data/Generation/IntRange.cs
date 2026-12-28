using System;

namespace Engine.Scripts.VoxelConfig.Data.Generation{
    /// <summary>An inclusive integer range; a value is rolled uniformly from [Min, Max].</summary>
    [Serializable]
    public struct IntRange{
        public int Min;
        public int Max;

        public IntRange(int min, int max){
            Min = min;
            Max = max;
        }
    }
}
