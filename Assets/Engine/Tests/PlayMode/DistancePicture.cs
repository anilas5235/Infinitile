using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Engine.Tests.PlayMode{
    /// <summary>Draws a camera's frame and reads back how far away it is at each pixel, in blocks.</summary>
    internal sealed class DistancePicture : IDisposable{
        private readonly RenderTexture _depth, _distance;
        private readonly Texture2D _picture;

        internal DistancePicture(int width, int height){
            _depth = new RenderTexture(width, height, 32, RenderTextureFormat.Depth);
            _distance = new RenderTexture(width, height, 0, RenderTextureFormat.RFloat);
            _picture = new Texture2D(width, height, TextureFormat.RFloat, false);
        }

        public void Dispose(){
            Object.Destroy(_depth);
            Object.Destroy(_distance);
            Object.Destroy(_picture);
        }

        /// <summary>The distances, row by row from the bottom. The order of the pages does not change them.</summary>
        internal float[] Of(Camera camera){
            RenderTexture active = RenderTexture.active;
            float[] distances;
            // the effects after the scene need a colour target
            ScriptableRendererFeature[] effects = Resources.FindObjectsOfTypeAll<ScriptableRendererFeature>().Where(f => f.isActive).ToArray();
            try{
                foreach (ScriptableRendererFeature effect in effects) effect.SetActive(false);
                camera.targetTexture = _depth;
                camera.Render();
                Graphics.Blit(_depth, _distance);
                RenderTexture.active = _distance;
                _picture.ReadPixels(new Rect(0, 0, _picture.width, _picture.height), 0, 0, false);
                distances = _picture.GetRawTextureData<float>().ToArray();
            }
            finally{
                foreach (ScriptableRendererFeature effect in effects) effect.SetActive(true);
                RenderTexture.active = active;
                camera.targetTexture = null;
            }

            float near = camera.nearClipPlane, far = camera.farClipPlane;
            for (int i = 0; i < distances.Length; i++) distances[i] = near * far / (near + distances[i] * (far - near)); // 1 is the near plane
            return distances;
        }
    }
}
