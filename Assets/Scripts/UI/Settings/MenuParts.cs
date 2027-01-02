using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace UI{
    /// <summary>What the menus are made of: their colours, the name of the game, blocks that are buttons, labels and boxes.</summary>
    internal static class MenuParts{
        public static readonly Color Ink = new Color32(42, 26, 0, 255);
        public static readonly Color Paper = new Color32(244, 241, 234, 255);
        public static readonly Color ExitRed = new Color32(255, 138, 122, 255);
        public static readonly Color ApplyInk = new Color32(23, 58, 16, 255);
        public static readonly Color Accent = new Color32(242, 179, 61, 255);

        /// <summary>The name on tilted tiles in the world's colours: letter, face, bottom edge, text, tilt, lift.</summary>
        public static readonly (char Letter, Color32 Face, Color32 Edge, Color32 Text, float Tilt, float Lift)[] Logo = {
            ('I', new Color32(108, 195, 90, 255), new Color32(62, 127, 51, 255), new Color32(23, 58, 16, 255), -4f, 0f),
            ('N', new Color32(226, 210, 156, 255), new Color32(168, 149, 94, 255), new Color32(74, 61, 23, 255), 3f, -6f),
            ('F', new Color32(158, 162, 168, 255), new Color32(95, 98, 104, 255), new Color32(36, 39, 44, 255), -2f, 0f),
            ('I', new Color32(93, 147, 208, 255), new Color32(35, 74, 120, 255), new Color32(14, 36, 64, 255), 5f, -10f),
            ('N', new Color32(238, 242, 245, 255), new Color32(174, 184, 194, 255), new Color32(58, 69, 82, 255), -3f, 0f),
            ('I', new Color32(160, 124, 78, 255), new Color32(94, 68, 41, 255), new Color32(42, 28, 12, 255), 2f, -4f),
            ('T', new Color32(242, 179, 61, 255), new Color32(185, 127, 22, 255), new Color32(42, 26, 0, 255), -5f, -12f),
            ('I', new Color32(108, 195, 90, 255), new Color32(62, 127, 51, 255), new Color32(23, 58, 16, 255), 4f, 0f),
            ('L', new Color32(158, 162, 168, 255), new Color32(95, 98, 104, 255), new Color32(36, 39, 44, 255), -2f, -6f),
            ('E', new Color32(226, 210, 156, 255), new Color32(168, 149, 94, 255), new Color32(74, 61, 23, 255), 3f, 0f)
        };

        public static readonly Color CapGrey = new Color32(150, 160, 178, 255);

        /// <summary>On a block that cannot be pressed now.</summary>
        public static readonly Color OffGrey = new Color32(120, 130, 148, 255);

        public static void BuildLogo(VisualElement logo){
            logo.Clear();
            foreach (var tile in Logo){
                VisualElement face = new(){ pickingMode = PickingMode.Ignore };
                face.AddToClassList("logo__tile");
                face.style.backgroundColor = (Color)tile.Face;
                face.style.borderBottomColor = (Color)tile.Edge;
                face.style.rotate = new Rotate(new Angle(tile.Tilt, AngleUnit.Degree));
                face.style.translate = new Translate(0, tile.Lift);
                Label letter = new(tile.Letter.ToString()){ pickingMode = PickingMode.Ignore };
                letter.AddToClassList("logo__letter");
                letter.style.color = (Color)tile.Text;
                face.Add(letter);
                logo.Add(face);
            }
        }

        /// <summary>Dark on the left, where the menu sits, fading towards the right of the screen.</summary>
        public static Texture2D DimGradient(){
            const int width = 64;
            Texture2D texture = new(width, 1, TextureFormat.RGBA32, false){
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave
            };
            Color32[] pixels = new Color32[width];
            for (int x = 0; x < width; x++){
                float t = x / (width - 1f);
                pixels[x] = new Color32(8, 10, 14, (byte)(255 * Mathf.Lerp(0.78f, 0.22f, t)));
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        /// <summary>Puts a picture into the element of this name.</summary>
        public static void AddGlyph(VisualElement root, string well, GlyphKind kind, Color color){
            VisualElement element = root.Q(well);
            element.Clear();
            element.Add(new HudGlyph(kind, color));
        }

        /// <summary>
        ///     A button without Unity's button look (the block styles itself, hover and press included); the shared
        ///     <c>hud-btn</c> class centres its text, which Unity's <c>unity-button</c> class did before. It stays
        ///     focusable, so the menu can be walked with keys and the gamepad; the inventory's buttons turn that off (the
        ///     inventory has its own pad cursor).
        /// </summary>
        public static T PlainButton<T>(T button) where T : Button{
            button.RemoveFromClassList(Button.ussClassName);
            button.AddToClassList("hud-btn");
            return button;
        }

        public static Button Tile(string text, Action clicked){
            Button tile = PlainButton(new Button(clicked){ text = text });
            tile.AddToClassList("t");
            return tile;
        }

        public static Button SmallTile(string text, Action clicked){
            Button tile = Tile(text, clicked);
            tile.AddToClassList("t--small");
            return tile;
        }

        public static Label Text(string text, string classes){
            Label label = new(text){ pickingMode = PickingMode.Ignore, enableRichText = false };
            foreach (string name in classes.Split(' ')) label.AddToClassList(name);
            return label;
        }

        public static VisualElement Box(string classes, VisualElement parent){
            VisualElement box = new(){ pickingMode = PickingMode.Ignore };
            foreach (string name in classes.Split(' ')) box.AddToClassList(name);
            parent.Add(box);
            return box;
        }

        /// <summary>
        ///     Every text below this element is shown letter by letter. Unity takes signs like <c>&lt;size=0&gt;</c> for a style, and a
        ///     world with that in its name would have one that nobody can read.
        /// </summary>
        public static void ShowAsTyped(VisualElement root){
            root.Query<TextElement>().ForEach(text => text.enableRichText = false);
        }

        public static void Show(VisualElement element, bool show){
            if (element != null) element.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>
        ///     The display font on everything of the class <c>lil</c>; the children inherit it. Its glyphs cover Latin text,
        ///     digits and common punctuation, but no arrows.
        /// </summary>
        public static void UseFont(VisualElement root, Font display){
            KeyNames.Font = display; // before any key gets its name
            if (!display) return;
            StyleFontDefinition font = new(FontDefinition.FromFont(display));
            root.Query(className: "lil").ForEach(element => element.style.unityFontDefinition = font);
        }
    }
}
