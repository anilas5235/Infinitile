using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using static UI.MenuParts;

namespace UI{
    /// <summary>
    ///     A field on the settings page that shows one value and opens the list of all, for rows with many or long values.
    ///     There is one list for all fields; it lies over the page inside its card, below the field or above it. A click
    ///     beside it, the menu key or a gamepad's cancel closes it and picks nothing.
    /// </summary>
    internal sealed partial class SettingsPages{
        private const float ChoiceRow = 46f, ChoiceFrame = 16f; // an entry; the list's own padding and border
        private const float ChoiceGap = 6f, ChoiceEdge = 14f; // to the field; to the card's edge
        private const string Now = "NOW", Native = "NATIVE";

        /// <summary>One entry: "NOW" marks what the game runs with, before another is applied.</summary>
        private readonly struct Choice{
            public readonly string Text;
            public readonly string[] Badges;
            public readonly bool On;
            public readonly Action Pick;

            public Choice(string text, bool on, Action pick, params string[] badges){
                Text = text;
                On = on;
                Pick = pick;
                Badges = badges;
            }
        }

        private sealed class ChoiceField{
            public readonly List<Choice> Choices = new();
            public Button Block;
            public VisualElement Badges;
        }

        private VisualElement _choiceLayer;
        private ScrollView _choiceList;
        private ChoiceField _openChoice;
        private Button _firstChoice; // waits for the focus
        private int _choiceCancelled = -1;

        private void BindChoices(){
            _choiceLayer = _root.Q("choice-layer");
            _choiceList = _root.Q<ScrollView>("choice-list");
            _choiceLayer.RegisterCallback<PointerDownEvent>(ClickBesideChoices);
            _choiceLayer.RegisterCallback<NavigationMoveEvent>(WalkChoices, TrickleDown.TrickleDown);
            _choiceLayer.RegisterCallback<NavigationCancelEvent>(CancelChoices, TrickleDown.TrickleDown);
        }

        private void UnbindChoices(){
            CloseChoices();
            _choiceLayer.UnregisterCallback<PointerDownEvent>(ClickBesideChoices);
            _choiceLayer.UnregisterCallback<NavigationMoveEvent>(WalkChoices, TrickleDown.TrickleDown);
            _choiceLayer.UnregisterCallback<NavigationCancelEvent>(CancelChoices, TrickleDown.TrickleDown);
        }

        private ChoiceField AddChoiceField(string place){
            ChoiceField field = new();
            field.Block = Tile("", () => OpenChoices(field));
            field.Block.AddToClassList("field");
            field.Badges = new VisualElement{ pickingMode = PickingMode.Ignore };
            field.Badges.AddToClassList("field__badges");
            field.Block.Add(field.Badges);
            VisualElement well = new(){ pickingMode = PickingMode.Ignore };
            well.AddToClassList("field__glyph");
            well.Add(new HudGlyph(GlyphKind.Open, Paper));
            field.Block.Add(well);
            VisualElement line = _root.Q(place);
            line.Clear();
            line.Add(field.Block);
            return field;
        }

        /// <summary>Shows the picked entry of the field's new list. "NOW" is for the open list, where it tells entries apart.</summary>
        private void RefreshChoice(ChoiceField field){
            if (_openChoice == field) CloseChoices();
            field.Block.text = "";
            field.Badges.Clear();
            foreach (Choice choice in field.Choices){
                if (!choice.On) continue;
                field.Block.text = choice.Text;
                foreach (string badge in choice.Badges)
                    if (badge != Now) field.Badges.Add(Text(badge, "badge field__badge"));
            }

            field.Block.EnableInClassList("field--badge", field.Badges.childCount > 0);
        }

        private void OpenChoices(ChoiceField field){
            CloseChoices();
            _openChoice = field;
            _choiceList.Clear();
            Button first = null;
            foreach (Choice choice in field.Choices){
                Choice picked = choice;
                Button entry = Tile(choice.Text, () => {
                    CloseChoices();
                    picked.Pick();
                });
                entry.AddToClassList("entry");
                entry.style.height = ChoiceRow;
                entry.EnableInClassList("t--on", choice.On);
                if (choice.Badges.Length > 0){
                    VisualElement badges = new(){ pickingMode = PickingMode.Ignore };
                    badges.AddToClassList("entry__badges");
                    foreach (string badge in choice.Badges) badges.Add(Text(badge, "badge field__badge"));
                    entry.Add(badges);
                    entry.AddToClassList(choice.Badges.Length > 1 ? "entry--badges" : "field--badge");
                }

                _choiceList.Add(entry);
                if (choice.On || first == null) first = entry;
            }

            Show(_choiceLayer, true);
            PlaceChoices(field.Block.worldBound, _menuSettings.worldBound, field.Choices.Count * ChoiceRow + ChoiceFrame);
            _firstChoice = first;
        }

        /// <summary>The list takes the focus once it is drawn: before that no entry can have it.</summary>
        private void UpdateChoices(){
            if (_openChoice == null || _firstChoice == null) return;
            _firstChoice.Focus();
            if (_choiceLayer.focusController?.focusedElement != _firstChoice) return;
            _choiceList.ScrollTo(_firstChoice);
            _firstChoice = null;
        }

        /// <summary>Below the field, or above it where more of the list fits; a list too long for both scrolls.</summary>
        private void PlaceChoices(Rect field, Rect card, float height){
            float below = card.yMax - ChoiceEdge - field.yMax - ChoiceGap, above = field.yMin - ChoiceGap - card.yMin - ChoiceEdge;
            bool down = height <= below || below >= above;
            height = Mathf.Min(height, down ? below : above);
            Vector2 at = _choiceLayer.WorldToLocal(new Vector2(field.xMin, down ? field.yMax + ChoiceGap : field.yMin - ChoiceGap - height));
            _choiceList.style.left = at.x;
            _choiceList.style.top = at.y;
            _choiceList.style.width = field.width;
            _choiceList.style.height = height;
        }

        private void CloseChoices(){
            if (_openChoice == null) return;
            ChoiceField field = _openChoice;
            _openChoice = null;
            _firstChoice = null;
            Show(_choiceLayer, false);
            _choiceList.Clear();
            field.Block.Focus(); // the way through the page goes on where it was
        }

        private void ClickBesideChoices(PointerDownEvent evt){
            if (evt.target == _choiceLayer) CloseChoices();
        }

        /// <summary>Esc can be the menu key as well: then it has done its work.</summary>
        private void CancelChoices(NavigationCancelEvent evt){
            _choiceCancelled = Time.frameCount;
            CloseChoices();
            evt.StopImmediatePropagation();
        }

        /// <summary>Up and down go through the list and stay in it.</summary>
        private void WalkChoices(NavigationMoveEvent evt){
            FocusController focus = _choiceLayer.focusController;
            int step = evt.direction switch{
                NavigationMoveEvent.Direction.Up or NavigationMoveEvent.Direction.Previous => -1,
                NavigationMoveEvent.Direction.Down or NavigationMoveEvent.Direction.Next => 1,
                _ => 0
            };
            int at = _choiceList.contentContainer.IndexOf(focus?.focusedElement as VisualElement) + step;
            if (step != 0 && at >= 0 && at < _choiceList.contentContainer.childCount){
                VisualElement entry = _choiceList.contentContainer[at];
                entry.Focus();
                _choiceList.ScrollTo(entry);
            }

            evt.StopImmediatePropagation();
            focus?.IgnoreEvent(evt);
        }

        /// <summary>
        ///     The line with the button that applies a pick is there only while there is something to apply. It comes into view
        ///     on a page that scrolls.
        /// </summary>
        private void ShowApplyLine(VisualElement line, bool show){
            bool shown = line.style.display == DisplayStyle.Flex;
            Show(line, show);
            if (show && !shown) _graphicsList.schedule.Execute(() => {
                if (line.style.display == DisplayStyle.Flex) _graphicsList.ScrollTo(line);
            });
        }
    }
}
