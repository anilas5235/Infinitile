
namespace Engine.Scripts.WorldGen.Noise{
    /// <summary>Defaults and bounds of the detail octaves in the settings: how many there are and their wavelengths.</summary>
    public static class DetailOctaves{
        /// <summary>Upper bound of K.</summary>
        public const int MaxOctaves = 15;

        /// <summary>Default K.</summary>
        public const int DefaultOctaveCount = 6;

        /// <summary>Default wavelength of octave <paramref name="i" /> in blocks: 512 / 2^i.</summary>
        public static float DefaultWavelength(int i){
            return 512f / (1 << i);
        }
    }
}
