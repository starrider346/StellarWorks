using StellarWorks.API;
using TMPro;
using UI.Research;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed record ResearchInspectorControls(GameObject Wrapper, RectTransform Rows, TMP_Text Name, Button Purchase);

    internal sealed class ResearchInspector
    {
        internal const string RecipeUnlockHeading = "Unlocks crafting recipes";
        private const float NativeScale = 1f / 3f;
        private readonly ResearchTreeStyle _style;
        private readonly Action<ContentId> _navigate;
        private readonly TMP_Text _empty, _name, _source, _description, _status, _recipeNames;
        private readonly RawImage _icon;
        private readonly ResearchMarkGraphic _symbol;
        private readonly RectTransform _requirements, _recipeUnlocks, _nativeRows, _viewport;
        private readonly LayoutElement _nativeRowSize;
        private readonly ScrollRect _scroll;
        private readonly ResearchInspectorControls _controls;
        private readonly List<Button> _links = new();
        private ContentId? _selected;
        private float _rowWidth;
        private bool _measureRows, _resetScroll;

        internal ResearchInspector(RectTransform panel, ResearchInfo template, ResearchTreeStyle style,
            Action<ContentId> navigate, UnityAction purchase)
        {
            (_style, _navigate) = (style, navigate);
            panel.gameObject.AddComponent<Image>().color = style.Background;
            _empty = style.Label("Inspector prompt", panel, "Select a technology", 18, style.Muted);
            _empty.alignment = TextAlignmentOptions.Center;
            ResearchTreeStyle.Fill(_empty.rectTransform, 16, 16, 16, 16);

            Native = Object.Instantiate(template, panel, false);
            Native.name = "Research details";
            Native.gameObject.SetActive(true);
            ResearchTreeStyle.Fill((RectTransform)Native.transform);
            _controls = ResearchTreePatches.InspectorControls(Native);
            var wrapper = (RectTransform)_controls.Wrapper.transform;
            ResearchTreeStyle.Fill(wrapper);
            wrapper.GetComponent<Image>().enabled = false;
            foreach (Transform child in wrapper)
            {
                if (child is RectTransform corner && child.name is "BorderUpperLeft" or "BorderLowerRight" &&
                    child.TryGetComponent<Image>(out var trim))
                {
                    corner.sizeDelta *= NativeScale;
                    corner.anchoredPosition *= NativeScale;
                    trim.raycastTarget = false;
                }
                else if (child != _controls.Rows && child != _controls.Purchase.transform)
                {
                    child.gameObject.SetActive(false);
                }
            }

            _viewport = OptionsLayout.Rect("Inspector viewport", wrapper);
            var content = OptionsLayout.Scroll(_viewport, out _scroll);
            ResearchTreeStyle.Fill(_viewport, 4, 58, 12, 7);
            OptionsLayout.Column(content, 12, new RectOffset(14, 12, 16, 18));
            _scroll.verticalScrollbar = CreateScrollbar(wrapper);
            _scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            _scroll.inertia = false;

            var header = OptionsLayout.Row("Technology summary", content, 12);
            header.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.UpperLeft;
            var tile = OptionsLayout.Rect("Technology illustration", header);
            tile.gameObject.AddComponent<Image>().color = style.Surface;
            OptionsLayout.Size(tile, 53, 53).minWidth = 53;
            var pictureFrame = OptionsLayout.Rect("Icon frame", tile);
            ResearchTreeStyle.Fill(pictureFrame, 5, 5, 5, 5);
            var picture = OptionsLayout.Rect("Icon", pictureFrame);
            _icon = picture.gameObject.AddComponent<RawImage>();
            _icon.raycastTarget = false;
            picture.gameObject.AddComponent<AspectRatioFitter>().aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            var symbol = OptionsLayout.Rect("Research symbol", tile);
            ResearchTreeStyle.Fill(symbol, 12, 12, 12, 12);
            _symbol = symbol.gameObject.AddComponent<ResearchMarkGraphic>();
            _symbol.raycastTarget = false;
            _symbol.Show(ResearchMark.Technology, style.Accent);

            var labels = OptionsLayout.Rect("Technology identity", header);
            OptionsLayout.Column(labels, 3);
            var labelSize = OptionsLayout.Size(labels);
            labelSize.minWidth = 0;
            labelSize.flexibleWidth = 1;
            _name = style.Label("Technology name", labels, "", 21, style.Accent, bold: true);
            ResearchTreeStyle.Wrap(_name);
            _source = style.Label("Mod display name", labels, "", 13, style.Muted);
            ResearchTreeStyle.Wrap(_source);
            _status = style.Label("Research status", labels, "", 13, style.Accent, bold: true);
            _description = style.Label("Description", content, "", 15, style.Foreground);
            ResearchTreeStyle.Wrap(_description);
            _requirements = OptionsLayout.Rect("Prerequisites", content);
            OptionsLayout.Column(_requirements, 5);
            style.Label("Prerequisite heading", _requirements, "Requires", 15, style.Foreground, bold: true);

            _recipeUnlocks = OptionsLayout.Rect("Recipe unlocks", content);
            OptionsLayout.Column(_recipeUnlocks, 4);
            style.Label("Recipe unlock heading", _recipeUnlocks, RecipeUnlockHeading, 15, style.Foreground, bold: true);
            _recipeNames = style.Label("Recipe names", _recipeUnlocks, "", 15, style.Foreground);
            ResearchTreeStyle.Wrap(_recipeNames);

            _nativeRows = OptionsLayout.Rect("Native unlocks and costs", content);
            _nativeRowSize = OptionsLayout.Size(_nativeRows, height: 0);
            var rows = _controls.Rows;
            rows.SetParent(_nativeRows, false);
            rows.anchorMin = rows.anchorMax = rows.pivot = new Vector2(0, 1);
            rows.anchoredPosition = Vector2.zero;
            rows.localScale = new Vector3(NativeScale, NativeScale, 1);
            var nativeLayout = rows.GetComponent<VerticalLayoutGroup>();
            nativeLayout.padding = new RectOffset();
            nativeLayout.childAlignment = TextAnchor.UpperLeft;
            nativeLayout.childControlWidth = nativeLayout.childForceExpandWidth = true;
            _controls.Name.gameObject.SetActive(false);

            var action = _controls.Purchase;
            ResearchTreeStyle.Pin((RectTransform)action.transform, new Vector2(.5f, 0), new Vector2(600, 108), new Vector2(0, 13));
            ((RectTransform)action.transform).localScale = new Vector3(NativeScale, NativeScale, 1);
            action.onClick = new Button.ButtonClickedEvent();
            action.onClick.AddListener(purchase);
            Native.Hide();
        }

        internal ResearchInfo Native { get; }

        internal void Clear()
        {
            _selected = null;
            Native.Hide();
            _empty.gameObject.SetActive(true);
        }

        internal void Show(ResearchTechnology technology, Texture2D? icon,
            IReadOnlyDictionary<ContentId, ResearchTechnology> technologies,
            Func<ushort, bool> isResearched, Func<ushort, ContentId> identity, IReadOnlyList<string> recipeUnlocks)
        {
            _resetScroll |= _selected != technology.Id;
            _selected = technology.Id;
            _empty.gameObject.SetActive(false);
            _name.text = technology.Name;
            _source.text = technology.ModDisplayName ?? "";
            _source.gameObject.SetActive(!string.IsNullOrWhiteSpace(technology.ModDisplayName));
            _status.text = technology.StateLabel;
            _status.color = technology.State switch
            {
                ResearchNodeState.Researched => _style.Completed,
                ResearchNodeState.Locked => _style.Muted,
                _ => Color.Lerp(_style.Accent, _style.Foreground, .25f)
            };
            _description.text = technology.Description;
            _description.gameObject.SetActive(technology.Description.Length != 0);
            _recipeNames.text = string.Join("\n", recipeUnlocks);
            _recipeUnlocks.gameObject.SetActive(recipeUnlocks.Count != 0);
            _icon.texture = icon;
            _icon.gameObject.SetActive(icon != null);
            if (icon != null)
            {
                _icon.GetComponent<AspectRatioFitter>().aspectRatio = (float)icon.width / icon.height;
            }
            _symbol.gameObject.SetActive(icon == null);

            foreach (var link in _links)
            {
                OptionsLayout.Destroy(link.gameObject);
            }
            _links.Clear();
            foreach (var requirement in technology.Settings.requirements)
            {
                if (requirement == null)
                {
                    continue;
                }
                var id = identity(requirement.id);
                var revealed = technologies.TryGetValue(id, out var node) && node.State != ResearchNodeState.Unknown;
                var name = revealed ? node!.Name : "Undiscovered technology";
                var completed = isResearched(requirement.id);
                var button = _style.Button("Prerequisite", _requirements, completed ? name : name + "  ·  Required", () => _navigate(id));
                button.interactable = revealed;
                var label = button.GetComponentInChildren<TMP_Text>();
                label.alignment = TextAlignmentOptions.MidlineLeft;
                if (completed)
                {
                    var outline = button.gameObject.AddComponent<Outline>();
                    outline.effectColor = _style.Completed;
                    outline.effectDistance = Vector2.one;

                    var checkmark = OptionsLayout.Rect("Researched checkmark", button.transform);
                    ResearchTreeStyle.Pin(checkmark, new Vector2(1, .5f), new Vector2(13, 13), new Vector2(-9, 0));
                    var mark = checkmark.gameObject.AddComponent<ResearchMarkGraphic>();
                    mark.raycastTarget = false;
                    mark.Show(ResearchMark.Check, _style.Completed);
                    ResearchTreeStyle.Fill(label.rectTransform, left: 7, right: 29);
                }
                OptionsLayout.Size(button, height: 32);
                OptionsLayout.Reveal(button, _scroll);
                _links.Add(button);
            }
            _requirements.gameObject.SetActive(_links.Count != 0);
            var canPurchase = technology.State != ResearchNodeState.Researched;
            _controls.Purchase.gameObject.SetActive(canPurchase);
            _viewport.offsetMin = new Vector2(_viewport.offsetMin.x, canPurchase ? 58 : 8);
            _measureRows = true;
        }

        internal void RefreshPurchase(bool canResearch)
        {
            if (_controls.Purchase.interactable != canResearch)
            {
                _controls.Purchase.interactable = canResearch;
            }
        }

        internal void UpdateLayout()
        {
            if (!_selected.HasValue)
            {
                return;
            }
            var width = _nativeRows.rect.width;
            if (width <= 1 || (!_measureRows && Mathf.Approximately(width, _rowWidth)))
            {
                return;
            }
            _measureRows = false;
            _rowWidth = width;
            var rows = _controls.Rows;
            rows.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width / NativeScale);
            LayoutRebuilder.ForceRebuildLayoutImmediate(rows);
            var height = LayoutUtility.GetPreferredHeight(rows);
            rows.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            _nativeRowSize.preferredHeight = height * NativeScale;
            if (_resetScroll)
            {
                _resetScroll = false;
                LayoutRebuilder.ForceRebuildLayoutImmediate(_scroll.content);
                _scroll.StopMovement();
                _scroll.verticalNormalizedPosition = 1;
            }
        }

        private Scrollbar CreateScrollbar(RectTransform wrapper)
        {
            var track = OptionsLayout.Rect("Inspector scrollbar", wrapper);
            track.anchorMin = new Vector2(1, 0);
            track.anchorMax = Vector2.one;
            track.offsetMin = new Vector2(-10, 62);
            track.offsetMax = new Vector2(-4, -15);
            track.gameObject.AddComponent<Image>().color = _style.Background;
            var area = OptionsLayout.Rect("Sliding area", track);
            ResearchTreeStyle.Fill(area);
            var thumb = OptionsLayout.Rect("Handle", area);
            ResearchTreeStyle.Fill(thumb);
            var image = thumb.gameObject.AddComponent<Image>();
            image.color = _style.Accent;
            var scrollbar = track.gameObject.AddComponent<Scrollbar>();
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.targetGraphic = image;
            scrollbar.handleRect = thumb;
            return scrollbar;
        }
    }
}
