using StellarWorks.API;
using StellarWorks.Content;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal.UI
{
    internal readonly record struct ResearchLink(Vector2 From, Vector2 To, ContentId Parent, ContentId Child, bool Arrow);

    internal sealed class ResearchLinksGraphic : MaskableGraphic
    {
        internal IReadOnlyList<ResearchLink> Segments = Array.Empty<ResearchLink>();
        private Vector2 _center;
        private float _zoom = 1;
        private ContentId? _selection;
        private ResearchTreeStyle? _style;

        internal void Show(Vector2 center, float zoom, ContentId? selection, ResearchTreeStyle style)
        {
            (_center, _zoom, _selection, _style) = (center, zoom, selection, style);
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (_style is not { } style)
            {
                return;
            }
            var rect = rectTransform.rect;
            DrawLinks(highlight: false);
            if (_selection.HasValue)
            {
                DrawLinks(highlight: true);
            }

            void DrawLinks(bool highlight)
            {
                var thickness = highlight ? Mathf.Clamp(1.9f * _zoom, .9f, 2.1f) : Mathf.Clamp(1.3f * _zoom, .6f, 1.5f);
                var tint = ResearchTreeStyle.Opacity(style.Foreground, highlight ? .94f : _selection.HasValue ? .38f : .54f);
                if (_zoom < .4f && !highlight)
                {
                    tint.a *= .65f;
                }
                foreach (var segment in Segments)
                {
                    var related = segment.Parent == _selection || segment.Child == _selection;
                    if (related != highlight)
                    {
                        continue;
                    }
                    var start = Project(segment.From);
                    var end = Project(segment.To);
                    if (Mathf.Max(start.x, end.x) < rect.xMin - 10 || Mathf.Min(start.x, end.x) > rect.xMax + 10 ||
                        Mathf.Max(start.y, end.y) < rect.yMin - 10 || Mathf.Min(start.y, end.y) > rect.yMax + 10)
                    {
                        continue;
                    }
                    ResearchStrokes.Line(mesh, start, end, thickness, tint);
                    if (segment.Arrow && _zoom >= .4f)
                    {
                        var size = Mathf.Clamp(6 * _zoom, 3, 8);
                        ResearchStrokes.Triangle(mesh, end, end + new Vector2(-size, size * .5f),
                            end + new Vector2(-size, -size * .5f), tint);
                    }
                }
            }

            Vector2 Project(Vector2 point) => rect.center + new Vector2(point.x - _center.x, _center.y - point.y) * _zoom;
        }
    }

    internal sealed class ResearchGraphCard : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, ISelectHandler, IDeselectHandler
    {
        private Image _border = null!, _face = null!;
        private Image? _nativeContour;
        private Sprite? _nativeFill;
        private Button _button = null!;
        private RawImage _icon = null!;
        private AspectRatioFitter _iconAspect = null!;
        private ResearchMarkGraphic _fallback = null!, _status = null!;
        private TMP_Text _unknown = null!;
        private ResearchTreeStyle _style = null!;
        private ResearchNodeStyle? _nodeStyle;
        private Outline? _selectionOutline;
        private ContentId _id;
        private ResearchNodeState _state;
        private Action<ContentId> _enter = null!, _leave = null!;
        private bool _showDetails = true;
        private bool HasCustomBorder => _nodeStyle?.BorderWidth != null || _nodeStyle?.BorderColorRgb != null;

        internal void Initialize(ResearchTreeStyle style, Action<ContentId> select, Action<ContentId> enter, Action<ContentId> leave)
        {
            (_style, _enter, _leave) = (style, enter, leave);
            _border = gameObject.AddComponent<Image>();
            var face = OptionsLayout.Rect("Face", transform);
            (_face, _nativeContour) = style.ControlImage(face);
            _face.raycastTarget = false;
            _nativeFill = _face.sprite;
            _button = gameObject.AddComponent<Button>();
            _button.targetGraphic = _face;
            _button.colors = ResearchTreeStyle.ControlColors();
            _button.onClick.AddListener(() => select(_id));

            var iconFrame = OptionsLayout.Rect("Icon frame", face);
            iconFrame.sizeDelta = new Vector2(34, 34);
            var icon = OptionsLayout.Rect("Technology icon", iconFrame);
            _icon = icon.gameObject.AddComponent<RawImage>();
            _icon.raycastTarget = false;
            _iconAspect = icon.gameObject.AddComponent<AspectRatioFitter>();
            _iconAspect.aspectMode = AspectRatioFitter.AspectMode.FitInParent;

            var fallback = OptionsLayout.Rect("Research symbol", face);
            fallback.sizeDelta = new Vector2(28, 28);
            _fallback = fallback.gameObject.AddComponent<ResearchMarkGraphic>();
            _fallback.raycastTarget = false;

            _unknown = style.Label("Undiscovered", face, "?", 23, ResearchTreeStyle.Opacity(style.Foreground, .61f));
            ResearchTreeStyle.Fill(_unknown.rectTransform);
            _unknown.alignment = TextAlignmentOptions.Center;

            var badge = OptionsLayout.Rect("Research state", face);
            ResearchTreeStyle.Pin(badge, Vector2.one, new Vector2(16, 16), new Vector2(4, 4));
            badge.gameObject.AddComponent<Image>().color = style.Background;
            badge.GetComponent<Image>().raycastTarget = false;
            var status = OptionsLayout.Rect("State symbol", badge);
            ResearchTreeStyle.Fill(status, 3, 3, 3, 3);
            _status = status.gameObject.AddComponent<ResearchMarkGraphic>();
            _status.raycastTarget = false;
        }

        internal void Bind(ResearchTechnology technology, Texture2D? icon, bool selected)
        {
            _id = technology.Id;
            _state = technology.State;
            var revealed = _state != ResearchNodeState.Unknown;
            _nodeStyle = technology.NodeStyle;
            var nativeBorder = _nativeContour != null && !HasCustomBorder;
            var borderWidth = nativeBorder ? 0 : _nodeStyle?.BorderWidth ?? 2;
            ResearchTreeStyle.Fill(_face.rectTransform, borderWidth, borderWidth, borderWidth, borderWidth);
            _face.sprite = nativeBorder ? _nativeFill : null;
            _face.type = _face.sprite != null ? Image.Type.Sliced : Image.Type.Simple;
            if (_nativeContour != null)
            {
                _nativeContour.enabled = nativeBorder;
            }
            name = revealed ? technology.Name : "Undiscovered technology";
            _button.interactable = revealed;
            _icon.texture = icon;
            if (icon != null)
            {
                _iconAspect.aspectRatio = (float)icon.width / icon.height;
            }
            var (mark, color) = _state switch
            {
                ResearchNodeState.Researched => (ResearchMark.Check, _style.Completed),
                ResearchNodeState.Available => (ResearchMark.Ready, _style.Accent),
                _ => (ResearchMark.Lock, _style.Muted)
            };
            _status.Show(mark, color);
            UpdateArtwork();
            SetSelected(selected);
        }

        internal void ShowDetails(bool visible)
        {
            if (_showDetails == visible)
            {
                return;
            }
            _showDetails = visible;
            UpdateArtwork();
        }

        private void UpdateArtwork()
        {
            var revealed = _state != ResearchNodeState.Unknown;
            var hasIcon = _icon.texture != null;
            _unknown.gameObject.SetActive(!revealed);
            _fallback.gameObject.SetActive(_showDetails && revealed && !hasIcon);
            _icon.gameObject.SetActive(_showDetails && revealed && hasIcon);
            _status.transform.parent.gameObject.SetActive(_showDetails && revealed);
        }

        internal void SetSelected(bool selected)
        {
            _fallback.Show(ResearchMark.Technology, selected ? _style.Foreground : _style.Accent);
            var customBorder = HasCustomBorder;
            if (selected && customBorder && _selectionOutline == null)
            {
                _selectionOutline = gameObject.AddComponent<Outline>();
                _selectionOutline.effectColor = _style.Accent;
                _selectionOutline.effectDistance = new Vector2(2, 2);
            }
            if (_selectionOutline != null)
            {
                _selectionOutline.enabled = selected && customBorder;
            }

            if (_nativeContour is { enabled: true } contour)
            {
                ApplyNativeStyle(selected, contour);
                return;
            }

            ApplyBorderStyle(selected, customBorder);
        }

        private void ApplyNativeStyle(bool selected, Image contour)
        {
            var unknown = _state == ResearchNodeState.Unknown;
            var tint = _state switch
            {
                ResearchNodeState.Researched => _style.CompletedBackground,
                ResearchNodeState.Available => _style.Accent,
                ResearchNodeState.Locked => _style.UnavailableBackground,
                _ => _style.Foreground
            };
            _border.color = Color.clear;
            contour.color = unknown ? ResearchTreeStyle.Opacity(tint, .24f) : tint;

            var colors = ResearchTreeStyle.ControlColors();
            if (_nodeStyle?.BackgroundColorRgb is { } customFill)
            {
                _face.color = Rgb(customFill);
            }
            else
            {
                _face.color = unknown ? ResearchTreeStyle.Opacity(tint, .10f) : tint;
                colors.normalColor = ResearchTreeStyle.Opacity(Color.white, selected ? 1 : .25f);
                colors.highlightedColor = colors.selectedColor = ResearchTreeStyle.Opacity(Color.white, selected ? 1 : .50f);
                colors.pressedColor = Color.white;
            }
            _button.colors = colors;
        }

        private void ApplyBorderStyle(bool selected, bool customBorder)
        {
            _button.colors = ResearchTreeStyle.ControlColors();
            var stateBorder = _state == ResearchNodeState.Researched
                ? Color.Lerp(_style.Border, _style.Completed, .62f) : _style.Border;
            _border.color = _nodeStyle?.BorderColorRgb is { } border ? Rgb(border)
                : selected && !customBorder ? _style.Accent : stateBorder;
            _face.color = _nodeStyle?.BackgroundColorRgb is { } background ? Rgb(background)
                : selected ? Color.Lerp(_style.Surface, _style.Selected, .65f)
                : _state == ResearchNodeState.Unknown ? _style.Panel : _style.Surface;
        }

        private static Color Rgb(uint rgb) => new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);

        public void OnPointerEnter(PointerEventData data) => _enter(_id);
        public void OnPointerExit(PointerEventData data) => _leave(_id);
        public void OnSelect(BaseEventData data) => _enter(_id);
        public void OnDeselect(BaseEventData data) => _leave(_id);
    }

    internal enum ResearchMark { Technology, Ready, Check, Lock }

    internal sealed class ResearchMarkGraphic : MaskableGraphic
    {
        private ResearchMark _mark;

        internal void Show(ResearchMark mark, Color tint)
        {
            _mark = mark;
            color = tint;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            var rect = rectTransform.rect;
            switch (_mark)
            {
                case ResearchMark.Technology:
                    Stroke(.50f, .94f, .90f, .70f);
                    Stroke(.90f, .70f, .90f, .30f);
                    Stroke(.90f, .30f, .50f, .06f);
                    Stroke(.50f, .06f, .10f, .30f);
                    Stroke(.10f, .30f, .10f, .70f);
                    Stroke(.10f, .70f, .50f, .94f);
                    Stroke(.34f, .50f, .66f, .50f);
                    Stroke(.50f, .34f, .50f, .66f);
                    break;
                case ResearchMark.Ready:
                    Stroke(.18f, .50f, .82f, .50f);
                    Stroke(.50f, .18f, .50f, .82f);
                    break;
                case ResearchMark.Check:
                    Stroke(.12f, .50f, .38f, .23f);
                    Stroke(.38f, .23f, .88f, .79f);
                    break;
                case ResearchMark.Lock:
                    Stroke(.24f, .16f, .76f, .16f);
                    Stroke(.24f, .16f, .24f, .52f);
                    Stroke(.76f, .16f, .76f, .52f);
                    Stroke(.24f, .52f, .76f, .52f);
                    Stroke(.37f, .52f, .37f, .86f);
                    Stroke(.63f, .52f, .63f, .86f);
                    Stroke(.37f, .86f, .63f, .86f);
                    break;
            }

            void Stroke(float x0, float y0, float x1, float y1) => ResearchStrokes.Line(mesh,
                Rect.NormalizedToPoint(rect, new Vector2(x0, y0)), Rect.NormalizedToPoint(rect, new Vector2(x1, y1)),
                rect.width > 20 ? 1.8f : 1.25f, color);
        }
    }

    internal static class ResearchStrokes
    {
        internal static void Line(VertexHelper mesh, Vector2 from, Vector2 to, float width, Color32 color)
        {
            if (from == to)
            {
                return;
            }
            var direction = (to - from).normalized;
            var normal = new Vector2(-direction.y, direction.x) * (width * .5f);
            var index = mesh.currentVertCount;
            mesh.AddVert(from - normal, color, Vector2.zero);
            mesh.AddVert(from + normal, color, Vector2.zero);
            mesh.AddVert(to + normal, color, Vector2.zero);
            mesh.AddVert(to - normal, color, Vector2.zero);
            mesh.AddTriangle(index, index + 1, index + 2);
            mesh.AddTriangle(index + 2, index + 3, index);
        }

        internal static void Triangle(VertexHelper mesh, Vector2 tip, Vector2 top, Vector2 bottom, Color32 color)
        {
            var index = mesh.currentVertCount;
            mesh.AddVert(tip, color, Vector2.zero);
            mesh.AddVert(bottom, color, Vector2.zero);
            mesh.AddVert(top, color, Vector2.zero);
            mesh.AddTriangle(index, index + 1, index + 2);
        }
    }
}
