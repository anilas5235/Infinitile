using Engine.Scripts.Commands;
using UnityEngine.UIElements;

namespace UI{
    /// <summary>
    ///     The HUD hidden for pictures (<c>hud off</c>, the shot runner): everything but the console turns invisible,
    ///     so the console still opens and its commands still run.
    /// </summary>
    public partial class HudController : ICommandHud{
        private bool _hudHidden;

        public bool Visible{
            get => !_hudHidden;
            set{
                if (Root == null) return;
                _hudHidden = !value;
                foreach (VisualElement child in Root.Children())
                    if (child != _con)
                        child.style.visibility = value
                            ? new StyleEnum<Visibility>(StyleKeyword.Null)
                            : new StyleEnum<Visibility>(Visibility.Hidden);
            }
        }

        public void CloseConsole(){
            SetConsole(false);
        }
    }
}
