namespace Engine.Scripts.World.Saves{
    /// <summary>The checksum of the region files: CRC-32 as in zip and png.</summary>
    internal static class Crc32{
        private static readonly uint[] Table = MakeTable();

        private static uint[] MakeTable(){
            uint[] table = new uint[256];
            for (uint i = 0; i < table.Length; i++){
                uint rest = i;
                for (int bit = 0; bit < 8; bit++) rest = (rest & 1) != 0 ? rest >> 1 ^ 0xEDB88320u : rest >> 1;
                table[i] = rest;
            }

            return table;
        }

        internal static uint Of(byte[] bytes, int start, int length){
            uint crc = uint.MaxValue;
            for (int i = start; i < start + length; i++) crc = crc >> 8 ^ Table[(byte)(crc ^ bytes[i])];
            return ~crc;
        }
    }
}
