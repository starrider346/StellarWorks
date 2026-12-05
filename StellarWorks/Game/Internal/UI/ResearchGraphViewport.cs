using StellarWorks.API;
using StellarWorks.Content;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal.UI
{
    internal readonly record struct ResearchCamera(Vector2 Center, float Zoom);

    internal sealed class ResearchGraphViewport : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler, IScrollHandler
    {
        private static readonly Vector2 CenterAnchor = new(.5f, .5f);
        private static readonly Vector2 TopLeft = new(0, 1);
        private const float MaximumZoom = 2;
        private const float ReadingZoom = .85f;

        private readonly Dictionary<ContentId, ResearchGraphCard> _visible = new();
        private readonly Stack<ResearchGraphCard> _spares = new();
        private readonly List<ContentId> _offscreen = new();
        private readonly List<ResearchLinksGraphic> _links = new();
        private RectTransform _rect = null!, _map = null!, _lines = null!, _tip = null!;
        private TMP_Text _tipText = null!;
        private ResearchTreeStyle _style = null!;
        private IReadOnlyDictionary<ContentId, ResearchTechnology> _technologies = null!;
        private Action<ContentId> _select = null!;
        private Func<ResearchTechnology, Texture2D?> _icon = null!;
        private ResearchGraphLayout? _layout;
        private ContentId? _selected, _hover;
        private Vector2 _center, _dragStart, _dragCenter;
        private float _zoom = 1;
        private bool _started, _dragging;

        internal ResearchCamera? Camera => _started ? new ResearchCamera(_center, _zoom) : null;

        internal void Initialize(ResearchTreeStyle style, Action<ContentId> select,
            Func<ResearchTechnology, Texture2D?> icon)
        {
            _style = style;
            _select = select;
            _icon = icon;
            _rect = (RectTransform)transform;
            gameObject.AddComponent<Image>().color = ResearchTreeStyle.Background;
            gameObject.AddComponent<RectMask2D>();

            _lines = OptionsLayout.Rect("Prerequisite connections", transform);
            ResearchTreeStyle.Fill(_lines);
            _map = OptionsLayout.Rect("Technology nodes", transform);
            _map.anchorMin = _map.anchorMax = CenterAnchor;
            _map.pivot = TopLeft;
            _map.sizeDelta = Vector2.zero;

            _tip = OptionsLayout.Rect("Technology label", transform, active: false);
            _tip.gameObject.AddComponent<Image>().color = ResearchTreeStyle.Panel;
            _tip.GetComponent<Image>().raycastTarget = false;
            _tip.anchorMin = _tip.anchorMax = CenterAnchor;
            _tipText = style.Label("Hover name", _tip, "", 14, ResearchTreeStyle.Foreground);
            ResearchTreeStyle.Fill(_tipText.rectTransform, left: 9, right: 9);
        }

        internal void Show(ResearchGraphLayout layout, IReadOnlyDictionary<ContentId, ResearchTechnology> technologies, ContentId? selected)
        {
            if (!ReferenceEquals(layout, _layout))
            {
                if (selected is { } id && _layout?.Positions.TryGetValue(id, out var old) == true &&
                    layout.Positions.TryGetValue(id, out var current))
                {
                    _center += Point(current) - Point(old);
                }
                _layout = layout;
                BindLinks(layout);
            }
            _technologies = technologies;
            _selected = selected;
            foreach (var (id, card) in _visible)
            {
                if (technologies.TryGetValue(id, out var technology))
                {
                    Bind(card, technology);
                }
            }
            if (_started)
            {
                Render();
            }
        }

        internal void Open(ResearchCamera? saved, ContentId? firstRoot)
        {
            _started = true;
            if (saved is { } view)
            {
                _center = view.Center;
                _zoom = view.Zoom;
            }
            else
            {
                var fit = FitScale();
                _center = Size / 2;
                _zoom = Mathf.Min(1, fit);
                if (fit < ReadingZoom && firstRoot is { } id && _layout!.Positions.TryGetValue(id, out var root))
                {
                    _zoom = ReadingZoom;
                    _center = new Vector2(_rect.rect.width / (2 * _zoom), root.Y);
                }
            }
            Render();
        }

        internal void Resize()
        {
            if (_started)
            {
                Render();
            }
        }

        internal void MarkSelection(ContentId? selected)
        {
            if (_selected == selected)
            {
                return;
            }
            _selected = selected;
            foreach (var (id, card) in _visible)
            {
                card.SetSelected(id == _selected);
            }
            UpdateLinks();
        }

        internal void CenterOn(ContentId id)
        {
            if (_layout?.Positions.TryGetValue(id, out var point) != true)
            {
                return;
            }
            _zoom = Mathf.Max(ReadingZoom, _zoom);
            _center = Point(point);
            Render();
        }

        internal void KeepInView(ContentId id)
        {
            if (_layout?.Positions.TryGetValue(id, out var point) != true)
            {
                return;
            }
            var halfView = _rect.rect.size / (2 * _zoom);
            var inset = ResearchGraphLayout.NodeSize / 2 + 8 / _zoom;
            var reach = Vector2.Max(Vector2.zero, halfView - Vector2.one * inset);
            var offset = Point(point) - _center;
            var shift = offset - new Vector2(Mathf.Clamp(offset.x, -reach.x, reach.x), Mathf.Clamp(offset.y, -reach.y, reach.y));
            if (shift == Vector2.zero)
            {
                return;
            }
            _center += shift;
            Render();
        }

        public void OnScroll(PointerEventData eventData)
        {
            if (!_started || !TryPoint(eventData.position, eventData.enterEventCamera, out var point))
            {
                return;
            }
            ZoomAt(Mathf.Clamp(eventData.scrollDelta.y, -1, 1), point);
            eventData.Use();
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            if (!_started || eventData.button == PointerEventData.InputButton.Right ||
                !TryPoint(eventData.pressPosition, eventData.pressEventCamera, out _dragStart))
            {
                return;
            }
            _dragging = true;
            _dragCenter = _center;
            HideLabel();
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (!_dragging || !TryPoint(eventData.position, eventData.pressEventCamera, out var point))
            {
                return;
            }
            _center = _dragCenter - (point - _dragStart) / _zoom;
            Render();
        }

        public void OnEndDrag(PointerEventData eventData) => _dragging = false;

        private void OnDisable()
        {
            _dragging = false;
            if (_tip != null)
            {
                HideLabel();
            }
        }

        private void ZoomAt(float steps, Vector2 offset)
        {
            if (!_started || steps == 0)
            {
                return;
            }
            var next = Mathf.Clamp(_zoom * Mathf.Pow(1.2f, steps), MinimumZoom, MaximumZoom);
            _center += offset * (1 / _zoom - 1 / next);
            _zoom = next;
            Render();
        }

        private bool TryPoint(Vector2 screen, Camera? camera, out Vector2 point)
        {
            var hit = RectTransformUtility.ScreenPointToLocalPointInRectangle(_rect, screen, camera, out var local);
            local -= _rect.rect.center;
            point = new Vector2(local.x, -local.y);
            return hit;
        }

        private Vector2 Size => _layout == null ? Vector2.zero : Point(_layout.Size);
        private float MinimumZoom => Mathf.Min(.25f, FitScale());

        private float FitScale()
        {
            var size = Size;
            if (size.x == 0 || size.y == 0)
            {
                return 1;
            }
            var viewport = _rect.rect.size - new Vector2(24, 24);
            return Mathf.Clamp(Mathf.Min(viewport.x / size.x, viewport.y / size.y), .001f, MaximumZoom);
        }

        private void Render()
        {
            if (_layout == null || _rect.rect.width < 1 || _rect.rect.height < 1)
            {
                return;
            }
            _zoom = Mathf.Clamp(_zoom, MinimumZoom, MaximumZoom);
            var halfView = _rect.rect.size / (2 * _zoom);
            var size = Size;
            _center.x = ClampCenter(_center.x, size.x, halfView.x);
            _center.y = ClampCenter(_center.y, size.y, halfView.y);

            _map.anchoredPosition = new Vector2(-_center.x, _center.y) * _zoom;
            _map.localScale = new Vector3(_zoom, _zoom, 1);
            UpdateLinks();

            var visible = new Rect(_center - halfView, 2 * halfView);
            var overscan = ResearchGraphLayout.NodeSize / 2 + 12 / _zoom;
            visible.xMin -= overscan;
            visible.xMax += overscan;
            visible.yMin -= overscan;
            visible.yMax += overscan;
            _offscreen.Clear();
            foreach (var id in _visible.Keys)
            {
                if (!_layout.Positions.TryGetValue(id, out var position) || !visible.Contains(Point(position)))
                {
                    _offscreen.Add(id);
                }
            }
            foreach (var id in _offscreen)
            {
                var card = _visible[id];
                if (_hover == id)
                {
                    HideLabel();
                }
                card.gameObject.SetActive(false);
                _visible.Remove(id);
                _spares.Push(card);
            }
            foreach (var (id, position) in _layout.Positions)
            {
                if (!visible.Contains(Point(position)))
                {
                    continue;
                }
                if (!_visible.TryGetValue(id, out var card))
                {
                    card = _spares.Count == 0 ? CreateCard() : _spares.Pop();
                    Bind(card, _technologies[id]);
                    card.gameObject.SetActive(true);
                    _visible.Add(id, card);
                }
                ((RectTransform)card.transform).anchoredPosition = new Vector2(position.X, -position.Y);
                card.ShowDetails(_zoom >= .32f);
            }
            UpdateLabel();
        }

        private static float ClampCenter(float center, float size, float halfView) =>
            size <= halfView * 2 ? size / 2 : Mathf.Clamp(center, halfView, size - halfView);

        private ResearchGraphCard CreateCard()
        {
            var root = OptionsLayout.Rect("Technology", _map, active: false);
            root.anchorMin = root.anchorMax = TopLeft;
            root.pivot = CenterAnchor;
            root.sizeDelta = Vector2.one * ResearchGraphLayout.NodeSize;
            var card = root.gameObject.AddComponent<ResearchGraphCard>();
            card.Initialize(_style, _select, ShowLabel, LeaveLabel);
            return card;
        }

        private void Bind(ResearchGraphCard card, ResearchTechnology tech) =>
            card.Bind(tech, tech.State == ResearchNodeState.Unknown ? null : _icon(tech), tech.Id == _selected);

        private void ShowLabel(ContentId id)
        {
            if (_dragging)
            {
                return;
            }
            _hover = id;
            UpdateLabel();
        }

        private void LeaveLabel(ContentId id)
        {
            if (_hover == id)
            {
                HideLabel();
            }
        }

        private void HideLabel()
        {
            _hover = null;
            _tip.gameObject.SetActive(false);
        }

        private void UpdateLabel()
        {
            if (_hover is not { } id || _layout?.Positions.TryGetValue(id, out var point) != true ||
                !_technologies.TryGetValue(id, out var tech))
            {
                return;
            }
            _tipText.text = tech.State == ResearchNodeState.Unknown ? "Undiscovered technology" : tech.Name;
            var bounds = _rect.rect;
            var width = Mathf.Min(360, bounds.width, _tipText.GetPreferredValues(_tipText.text).x + 18);
            _tip.sizeDelta = new Vector2(width, 29);
            var position = (Point(point) - _center) * _zoom;
            _tip.anchoredPosition = new Vector2(
                Mathf.Clamp(position.x, bounds.xMin + width / 2, bounds.xMax - width / 2),
                Mathf.Clamp(-position.y + ResearchGraphLayout.NodeSize * _zoom / 2 + 20, bounds.yMin + 15, bounds.yMax - 15));
            _tip.gameObject.SetActive(true);
        }

        private void BindLinks(ResearchGraphLayout layout)
        {
            const int segmentsPerGraphic = 2048;
            var segments = new List<ResearchLink>();
            foreach (var route in layout.Routes)
            {
                for (var index = 1; index < route.Points.Count; index++)
                {
                    segments.Add(new ResearchLink(Point(route.Points[index - 1]), Point(route.Points[index]), route.From,
                        route.To, index == route.Points.Count - 1));
                }
            }

            var batch = 0;
            for (var index = 0; index < segments.Count; index += segmentsPerGraphic, batch++)
            {
                if (batch == _links.Count)
                {
                    var root = OptionsLayout.Rect("Connections", _lines);
                    ResearchTreeStyle.Fill(root);
                    var graphic = root.gameObject.AddComponent<ResearchLinksGraphic>();
                    graphic.raycastTarget = false;
                    _links.Add(graphic);
                }
                _links[batch].Segments = segments.GetRange(index, Math.Min(segmentsPerGraphic, segments.Count - index));
                _links[batch].gameObject.SetActive(true);
            }
            for (; batch < _links.Count; batch++)
            {
                _links[batch].Segments = Array.Empty<ResearchLink>();
                _links[batch].gameObject.SetActive(false);
            }
        }

        private void UpdateLinks()
        {
            foreach (var links in _links)
            {
                if (links.gameObject.activeSelf)
                {
                    links.Show(_center, _zoom, _selected, _style.Accent);
                }
            }
        }

        private static Vector2 Point(System.Numerics.Vector2 value) => new(value.X, value.Y);
    }
}
