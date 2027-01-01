using UnityEngine;
using UnityEngine.UIElements;

namespace UI{
    /// <summary>
    ///     A white frame round what has the focus, for the keyboard and the gamepad. It lies over the page, so nothing moves
    ///     when it comes. The mouse takes it away.
    /// </summary>
    internal sealed class FocusRing : VisualElement{
        private const float Gap = 5f;

        private readonly VisualElement _root;
        private bool _keys; // the last thing that moved the focus was no mouse

        internal FocusRing(VisualElement root){
            _root = root;
            name = "focus-ring";
            pickingMode = PickingMode.Ignore;
            AddToClassList("focus-ring");
            style.display = DisplayStyle.None;
            root.Add(this);
            root.RegisterCallback<NavigationMoveEvent>(_ => _keys = true, TrickleDown.TrickleDown);
            root.RegisterCallback<PointerDownEvent>(_ => _keys = false, TrickleDown.TrickleDown);
        }

        /// <summary>Once a frame, as the page may scroll or change under it.</summary>
        internal void Tick(){
            VisualElement at = _keys ? _root.focusController?.focusedElement as VisualElement : null;
            bool show = at != null && at != _root && at.worldBound.width > 0f;
            if (show != (style.display == DisplayStyle.Flex)) style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            if (!show) return;
            Rect box = _root.WorldToLocal(at.worldBound);
            style.left = box.xMin - Gap;
            style.top = box.yMin - Gap;
            style.width = box.width + 2f * Gap;
            style.height = box.height + 2f * Gap;
        }
    }
}
