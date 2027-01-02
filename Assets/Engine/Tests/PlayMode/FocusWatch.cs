using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     Looks at every frame as it was drawn, before the next key is read: the frame round the focus stands evenly round its
    ///     element and in the list it belongs to, and so does what has the focus.
    /// </summary>
    [DefaultExecutionOrder(-30000)]
    internal sealed class FocusWatch : MonoBehaviour{
        private const float Gap = 5.5f; // the frame stands this far round its element

        private VisualElement _root;

        /// <summary>Everything that had the focus, in order.</summary>
        public readonly List<VisualElement> Way = new();

        public readonly List<string> Faults = new();

        /// <summary>Frames with the frame round something in a list.</summary>
        public int Framed{ get; private set; }

        public static FocusWatch On(VisualElement root){
            FocusWatch watch = new GameObject(nameof(FocusWatch)).AddComponent<FocusWatch>();
            watch._root = root;
            return watch;
        }

        private void Update(){
            if (_root.focusController?.focusedElement is not VisualElement at) return;
            if (Way.Count == 0 || Way[^1] != at) Way.Add(at);
            VisualElement area = _root.Q("focus-area"), view = at.GetFirstAncestorOfType<ScrollView>()?.contentViewport;
            if (area.resolvedStyle.display == DisplayStyle.None) return;
            Rect element = at.worldBound, ring = _root.Q("focus-ring").worldBound;
            foreach (float side in new[]{ element.xMin - ring.xMin, element.yMin - ring.yMin, ring.xMax - element.xMax, ring.yMax - element.yMax })
                if (Mathf.Abs(side - 5f) > 1.6f) Faults.Add($"frame {Time.frameCount}: the frame at {ring} is not evenly round {at.name} at {element}");
            if (view == null) return;
            Framed++;
            Rect list = view.worldBound, frame = area.worldBound;
            if (frame.yMin < list.yMin - Gap || frame.yMax > list.yMax + Gap || frame.xMin < list.xMin - Gap || frame.xMax > list.xMax + Gap)
                Faults.Add($"frame {Time.frameCount}: the frame at {frame} leaves the list at {list}");
            if (element.yMin < list.yMin - 0.5f || element.yMax > list.yMax + 0.5f)
                Faults.Add($"frame {Time.frameCount}: {at.name} at {element} is outside of the list at {list}");
        }
    }
}
