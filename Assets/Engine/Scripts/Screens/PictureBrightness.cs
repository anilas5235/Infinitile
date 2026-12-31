using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Engine.Scripts.Screens{
    /// <summary>
    ///     How bright the picture of the world is: a gamma curve in the colour table that the post-processing builds and
    ///     reads every frame anyway, so it costs no pass. Black stays black and white stays white; between them dark places
    ///     change most. It acts on everything the camera draws and not on the HUD. At the default there is no curve at all
    ///     and the picture is the same bit for bit.
    /// </summary>
    public static class PictureBrightness{
        /// <summary>In percent, and the step of the slider.</summary>
        public const int Min = 50, Max = 150, Default = 100, Step = 5;

        private const float Reach = 1.6f; // the curve's exponent at the ends: 1 / Reach at Max, Reach at Min

        private static Volume s_volume;
        private static VolumeProfile s_profile;
        private static LiftGammaGain s_curve;

        /// <summary>The brightness in force, in percent.</summary>
        public static int Percent{ get; private set; } = Default;

        /// <summary>The offset of Unity's gamma wheel; the picture is raised to 1 / (1 + offset).</summary>
        public static float GammaOffset(int percent){
            return Mathf.Pow(Reach, (Mathf.Clamp(percent, Min, Max) - Default) / (float)(Max - Default)) - 1f;
        }

        public static void Set(int percent){
            Percent = Mathf.Clamp(percent, Min, Max);
            if (Percent == Default){
                if (s_volume) s_volume.enabled = false;
                return;
            }

            if (!s_volume) Create();
            s_volume.enabled = true;
            s_curve.gamma.Override(new Vector4(1f, 1f, 1f, GammaOffset(Percent)));
        }

        private static void Create(){
            GameObject host = new("PictureBrightness"){ hideFlags = HideFlags.HideInHierarchy };
            Object.DontDestroyOnLoad(host);
            if (!s_profile){
                s_profile = ScriptableObject.CreateInstance<VolumeProfile>();
                s_profile.hideFlags = HideFlags.HideAndDontSave;
                s_curve = s_profile.Add<LiftGammaGain>();
            }

            s_volume = host.AddComponent<Volume>();
            s_volume.isGlobal = true;
            s_volume.priority = 100f; // over the volumes of the scene
            s_volume.sharedProfile = s_profile;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ForgetLastSession(){
            Percent = Default;
        }
    }
}
