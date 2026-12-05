using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class BuildMenuPartScroll : ScrollRect
    {
        private static readonly Func<float> WheelDeltaPerTick = (Func<float>)PatchTargets.Getter(
            typeof(InputSystem), "scrollWheelDeltaPerTick", typeof(float)).CreateDelegate(typeof(Func<float>));

        private readonly List<RaycastResult> _hits = new();
        private Canvas? _canvas;
        private EventSystem? _eventSystem;
        private PointerEventData? _pointer;
        private int _lastScrollFrame = -1;

        internal static void Attach(RectTransform panel, Color color)
        {
            if (panel.childCount == 0 || panel.GetChild(panel.childCount - 1) is not RectTransform rows ||
                rows.GetComponent<VerticalLayoutGroup>() == null)
            {
                return;
            }

            var root = OptionsLayout.Rect("Parts scroll view", panel);
            root.gameObject.layer = panel.gameObject.layer;
            OptionsLayout.Stretch(root);

            var viewport = OptionsLayout.Rect("Parts viewport", root);
            viewport.gameObject.layer = root.gameObject.layer;
            OptionsLayout.Stretch(viewport);
            viewport.gameObject.AddComponent<Image>().color = Color.clear;
            viewport.gameObject.AddComponent<RectMask2D>();

            rows.SetParent(viewport, false);
            rows.anchorMin = new Vector2(0, 1);
            rows.anchorMax = Vector2.one;
            rows.pivot = new Vector2(0, 1);
            rows.anchoredPosition = Vector2.zero;
            rows.sizeDelta = Vector2.zero;
            var fitter = rows.GetComponent<ContentSizeFitter>() ?? rows.gameObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.enabled = true;

            foreach (var graphic in rows.GetComponentsInChildren<MaskableGraphic>(includeInactive: true))
            {
                graphic.maskable = true;
                graphic.RecalculateClipping();
            }

            var scroll = root.gameObject.AddComponent<BuildMenuPartScroll>();
            scroll._canvas = panel.GetComponentInParent<Canvas>();
            scroll.viewport = viewport;
            scroll.content = rows;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = MovementType.Clamped;
            scroll.scrollSensitivity = 60;
            scroll.verticalScrollbar = CreateScrollbar(root, color);
            scroll.verticalScrollbarVisibility = ScrollbarVisibility.AutoHide;
        }

        private static Scrollbar CreateScrollbar(RectTransform root, Color color)
        {
            var track = OptionsLayout.Rect("Parts scrollbar", root);
            track.gameObject.layer = root.gameObject.layer;
            track.anchorMin = new Vector2(1, 0);
            track.anchorMax = Vector2.one;
            track.pivot = new Vector2(0, .5f);
            track.sizeDelta = new Vector2(12, -8);
            track.anchoredPosition = new Vector2(6, 0);
            track.gameObject.AddComponent<Image>().color = new Color(color.r, color.g, color.b, .15f);

            var handle = OptionsLayout.Rect("Handle", track);
            handle.gameObject.layer = track.gameObject.layer;
            OptionsLayout.Stretch(handle);
            var handleImage = handle.gameObject.AddComponent<Image>();
            handleImage.color = color;

            var scrollbar = track.gameObject.AddComponent<Scrollbar>();
            scrollbar.handleRect = handle;
            scrollbar.targetGraphic = handleImage;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.navigation = new Navigation { mode = Navigation.Mode.None };
            return scrollbar;
        }

        public override void OnScroll(PointerEventData eventData)
        {
            _lastScrollFrame = Time.frameCount;
            base.OnScroll(eventData);
        }

        protected override void LateUpdate()
        {
            ScrollFromMouse();
            base.LateUpdate();
        }

        private void ScrollFromMouse()
        {
            var mouse = Mouse.current;
            var events = EventSystem.current;
            if (_lastScrollFrame == Time.frameCount || mouse == null || events == null || !IsActive() ||
                !Application.isFocused || Cursor.lockState == CursorLockMode.Locked ||
                content.rect.height <= viewport.rect.height)
            {
                return;
            }

            var delta = mouse.scroll.ReadValue();
            var position = mouse.position.ReadValue();
            var camera = _canvas != null && _canvas.renderMode != RenderMode.ScreenSpaceOverlay ? _canvas.worldCamera : null;
            if (delta.sqrMagnitude == 0 || !RectTransformUtility.RectangleContainsScreenPoint(viewport, position, camera))
            {
                return;
            }

            if (_pointer == null || _eventSystem != events)
            {
                _eventSystem = events;
                _pointer = new PointerEventData(events);
            }

            _pointer.Reset();
            _pointer.position = position;
            _hits.Clear();
            events.RaycastAll(_pointer, _hits);
            if (_hits.Count == 0 || !_hits[0].gameObject.transform.IsChildOf(viewport))
            {
                return;
            }

            var module = events.currentInputModule as InputSystemUIInputModule;
            _pointer.scrollDelta = delta / WheelDeltaPerTick() * (module?.scrollDeltaPerTick ?? 1);
            OnScroll(_pointer);
        }
    }
}
