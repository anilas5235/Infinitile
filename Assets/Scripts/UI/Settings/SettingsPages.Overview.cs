using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using static UI.MenuParts;

namespace UI{
    /// <summary>
    ///     The controls overview: a drawn keyboard and mouse with the action on each key, coloured by group, for looking
    ///     only. It shows the player's own keys, and each key's name from the player's keyboard layout. Keys the picture does
    ///     not have (number pad and the like) stand in a line below it. Back leads to the Controls page where it was left.
    /// </summary>
    internal sealed partial class SettingsPages{
        // The picture is laid out in key widths: the main block is 15 wide, the arrows end at 18.45
        private const float BoardWidth = 18.45f, BoardHeight = 6.15f, NavColumn = 15.45f, KeyGap = 5f, FullKey = 79f;

        /// <summary>What the card needs beside the keyboard: its head, the mouse below and the margins.</summary>
        private const float BesideBoard = 580f;

        /// <summary>So much closer to the top edge the card sits in the large HUD.</summary>
        private const float LargeCloser = 90f;

        /// <summary>The rows of the picture: key names, "name:width" for a wide one, ":width" for a gap.</summary>
        private static readonly (float Top, float Left, string Keys)[] KeyRows ={
            (0f, 0f, "escape :1 f1 f2 f3 f4 :0.5 f5 f6 f7 f8 :0.5 f9 f10 f11 f12"),
            (1.15f, 0f, "backquote 1 2 3 4 5 6 7 8 9 0 minus equals backspace:2"),
            (2.15f, 0f, "tab:1.5 q w e r t y u i o p leftBracket rightBracket"),
            (3.15f, 0f, "capsLock:1.75 a s d f g h j k l semicolon quote"),
            (4.15f, 0f, "leftShift:2.25 z x c v b n m comma period slash rightShift:2.75"),
            (5.15f, 0f, "leftCtrl:1.5 leftMeta:1.25 leftAlt:1.25 space:6.25 rightAlt:1.25 rightMeta:1.25 contextMenu rightCtrl:1.25"),
            (1.15f, NavColumn, "insert home pageUp"),
            (2.15f, NavColumn, "delete end pageDown"),
            (4.15f, NavColumn + 1f, "upArrow"),
            (5.15f, NavColumn, "leftArrow downArrow rightArrow")
        };

        private static readonly Color DarkInk = new Color32(20, 26, 34, 255);

        private VisualElement _overviewPage, _overviewBoard, _overviewLegend, _overviewMouse, _overviewOther, _overviewOtherKeys;
        private Button _overviewBack;
        private readonly Dictionary<string, KeyEntry> _keyUse = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _drawnKeys = new(StringComparer.OrdinalIgnoreCase);
        private Vector2 _boardSize, _listOffset;
        private bool _overviewOpen;

        private void BindOverview(){
            _overviewPage = _root.Q("menu-overview-page");
            _overviewBoard = _root.Q("overview-board");
            _overviewLegend = _root.Q("overview-legend");
            _overviewMouse = _root.Q("overview-mouse");
            _overviewOther = _root.Q("overview-other");
            _overviewOtherKeys = _root.Q("overview-other-keys");
            _overviewBack = _root.Q<Button>("overview-back");
            AddGlyph(_root, "overview-back-icon", GlyphKind.Back, Paper);
            _overviewBack.clicked += CloseOverview;
            _overviewPage.RegisterCallback<GeometryChangedEvent>(OnOverviewResized);
        }

        private void UnbindOverview(){
            _overviewBack.clicked -= CloseOverview;
            _overviewPage.UnregisterCallback<GeometryChangedEvent>(OnOverviewResized);
        }

        private void OpenOverview(){
            StopPicking();
            _listOffset = _controlsList.scrollOffset;
            _overviewOpen = true;
            _boardSize = Vector2.zero;
            Show(_menuSettings, false);
            Show(_overviewPage, true);
            _host.Focus.Want(_overviewBack);
            _overviewPage.schedule.Execute(DrawIfNew);
        }

        /// <summary>Back to the list, scrolled as it was.</summary>
        private void CloseOverview(){
            HideOverview();
            Show(_menuSettings, true);
            _controlsList.schedule.Execute(() => _controlsList.scrollOffset = _listOffset);
            _host.Focus.Want(_controlsOverview);
        }

        private void HideOverview(){
            _overviewOpen = false;
            Show(_overviewPage, false);
        }

        /// <summary>Draws the page once its width is known, and again when the window changes.</summary>
        private void OnOverviewResized(GeometryChangedEvent evt){
            DrawIfNew();
        }

        private void DrawIfNew(){
            Vector2 size = new(_overviewBoard.contentRect.width, _menu.layout.height);
            if (!_overviewOpen || size.x <= 0f || size == _boardSize) return;
            _boardSize = size;
            DrawOverview();
        }

        private void DrawOverview(){
            float unit = _boardSize.x / BoardWidth;
            float beside = BesideBoard - (_root.ClassListContains(LargeClass) ? LargeCloser : 0f);
            float height = Mathf.Clamp((_boardSize.y - beside) / BoardHeight, 48f, unit);
            float font = Mathf.Clamp(Mathf.Min(unit, height) / FullKey, 0.8f, 1f);
            _keyUse.Clear();
            _drawnKeys.Clear();
            foreach (KeyEntry entry in KeyBindings.Entries)
                for (int slot = 0; slot < entry.Row.Slots; slot++)
                    if (entry.Row[slot].Length > 0) _keyUse[entry.Row[slot]] = entry;

            _overviewBoard.Clear();
            _overviewBoard.style.height = BoardHeight * height;
            string iso = KeyNames.IsoKey();
            foreach ((float top, float left, string keys) in KeyRows){
                float x = left;
                foreach (string item in keys.Split(' ')){
                    int split = item.IndexOf(':');
                    string name = split < 0 ? item : item[..split];
                    float width = split < 0 ? 1f : float.Parse(item[(split + 1)..], System.Globalization.CultureInfo.InvariantCulture);
                    if (iso != null && name == "leftShift") width -= 1f; // room for the extra key beside it
                    if (name.Length > 0) Draw(KeyNames.Key(name), x, top, width, 1f);
                    x += width;
                    if (iso == null || name != "leftShift") continue;
                    Draw(iso, x, top, 1f, 1f);
                    x += 1f;
                }
            }

            string backslash = KeyNames.Key("backslash"), enter = KeyNames.Key("enter");
            if (iso == null){
                Draw(backslash, 13.5f, 2.15f, 1.5f, 1f);
                Draw(enter, 12.75f, 3.15f, 2.25f, 1f);
            }
            else{
                Draw(backslash, 12.75f, 3.15f, 1f, 1f);
                Draw(enter, 13.75f, 2.15f, 1.25f, 2f);
            }

            DrawMouse();
            DrawLegend();
            DrawOtherKeys();
            return;

            void Draw(string path, float x, float y, float width, float rows){
                VisualElement key = DrawKey(_overviewBoard, path, KeyNames.Of(path), font, width < 1.4f);
                key.style.left = x * unit;
                key.style.top = y * height;
                key.style.width = width * unit - KeyGap;
                key.style.height = rows * height - KeyGap;
            }
        }

        /// <summary>One key: its name in the corner and what it does. Starting to fly stands on a wide jump key only.</summary>
        private VisualElement DrawKey(VisualElement parent, string path, string name, float font, bool narrow){
            VisualElement key = Box("ok", parent);
            _drawnKeys.Add(path);
            _keyUse.TryGetValue(path, out KeyEntry use);
            bool menu = path == KeyNames.Key("escape");
            if (use != null || menu) key.AddToClassList(ColourClass(menu ? KeyGroup.Windows : use.Group));
            if (ArrowTurn(path) is{ } degrees){
                HudGlyph arrow = new(GlyphKind.Arrow, use != null ? DarkInk : CapGrey){
                    style ={ rotate = new Rotate(new Angle(degrees, AngleUnit.Degree)) }
                };
                Box("ok__arrow", key).Add(arrow);
            }
            else if (name.Length > 0) Sized(Text(name, "ok__name"), 15f, key);

            if (use == null && !menu) return key;
            Sized(Text(menu ? "Menu, back" : use.Label, "ok__action"), narrow ? 14f : 16f, key);
            if (!menu && !narrow && StartsFlyingOn(path)) Sized(Text("2 x: Start flying", "ok__twice"), 15f, key);
            return key;

            void Sized(Label label, float size, VisualElement on){
                label.style.fontSize = size * font;
                on.Add(label);
            }
        }

        /// <summary>The first jump key, where it is the space bar; no other key has room for a second line about it.</summary>
        private static bool StartsFlyingOn(string path){
            return path == KeyNames.Key("space") && KeyBindings.Jump?.Row[0] == path;
        }

        private static string ColourClass(KeyGroup group){
            return "kg--" + group.ToString().ToLowerInvariant();
        }

        private void DrawMouse(){
            _overviewMouse.Clear();
            Side(KeyNames.ForwardButton, 92f);
            Side(KeyNames.BackButton, 153f);
            Box("om__body", _overviewMouse);
            Button(KeyNames.LeftButton, "om__left");
            Button(KeyNames.RightButton, "om__right");
            Button(KeyNames.MiddleButton, "om__wheel");
            Box("om__turn", _overviewMouse).Add(new HudGlyph(GlyphKind.Swap, new Color32(226, 210, 156, 255)));
            _overviewMouse.Add(Text("Next, previous slot", "om__slots"));
            return;

            void Side(string path, float top){
                VisualElement key = DrawKey(_overviewMouse, path, KeyNames.Of(path), 1f, true);
                key.AddToClassList("ok--button");
                key.AddToClassList("om__side");
                key.style.top = top;
            }

            void Button(string path, string place){
                VisualElement key = DrawKey(_overviewMouse, path, "", 1f, true);
                key.AddToClassList("ok--button");
                key.AddToClassList(place);
            }
        }

        private void DrawLegend(){
            _overviewLegend.Clear();
            foreach (KeyGroup group in (KeyGroup[])Enum.GetValues(typeof(KeyGroup))){
                bool used = false;
                foreach (KeyEntry entry in KeyBindings.Entries) used |= entry.Group == group;
                if (!used) continue;
                Box("legend__swatch " + ColourClass(group), _overviewLegend);
                _overviewLegend.Add(Text(group.ToString(), "legend__name"));
            }
        }

        /// <summary>The keys the picture does not have, start flying when its key is too small, and actions without a key.</summary>
        private void DrawOtherKeys(){
            _overviewOtherKeys.Clear();
            foreach (KeyEntry entry in KeyBindings.Entries){
                for (int slot = 0; slot < entry.Row.Slots; slot++)
                    if (entry.Row[slot].Length > 0 && !_drawnKeys.Contains(entry.Row[slot]))
                        Chip(KeyNames.Of(entry.Row[slot]), entry.Label, ColourClass(entry.Group));
                if (entry == KeyBindings.Jump && entry.Row.HasKey && !StartsFlyingOn(entry.Row[0]))
                    Chip("2 x " + KeyNames.Of(entry.Row[0]), "Start flying", ColourClass(entry.Group));
            }

            foreach (KeyEntry entry in KeyBindings.Entries)
                if (!entry.Row.HasKey) Chip("No key", entry.Label, "ok--none");
            Show(_overviewOther, _overviewOtherKeys.childCount > 0);
            return;

            void Chip(string key, string action, string colour){
                VisualElement chip = Box("chip", _overviewOtherKeys);
                Box("chip__key " + colour, chip).Add(Text(key, "chip__name"));
                chip.Add(Text(action, "chip__action"));
            }
        }
    }
}
