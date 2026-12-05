using TMPro;
using UI.BuildMenu;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class BuildMenuTabSize : UIBehaviour, ILayoutElement
    {
        private TMP_Text _label = null!;
        private float _horizontalInsets;
        private string? _lastText;
        private TMP_FontAsset? _lastFont;
        private float _lastFontSize;

        public float minWidth => 0;
        public float preferredWidth { get; private set; } = -1;
        public float flexibleWidth => 0;
        public float minHeight => 0;
        public float preferredHeight { get; private set; } = -1;
        public float flexibleHeight => 0;
        public int layoutPriority => 1000;

        internal static void Attach(TabButton tab)
        {
            if (tab.GetComponent<BuildMenuTabSize>() != null || tab.transform is not RectTransform root)
            {
                return;
            }

            var button = tab.GetComponentInChildren<Button>(includeInactive: true);
            var label = button == null ? null : button.GetComponentInChildren<TMP_Text>(includeInactive: true);
            if (label == null)
            {
                return;
            }

            var text = label.rectTransform;
            StretchLabel(text, root);
            var right = text.offsetMax;
            text.offsetMax = new Vector2(Mathf.Min(-16, right.x), right.y);
            var leftEdge = root.InverseTransformPoint(text.TransformPoint(new Vector3(text.rect.xMin, 0, 0))).x;
            var rightEdge = root.InverseTransformPoint(text.TransformPoint(new Vector3(text.rect.xMax, 0, 0))).x;
            var height = Mathf.Max(root.rect.height, LayoutUtility.GetPreferredHeight(root));

            label.enableAutoSizing = false;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;

            var size = tab.gameObject.AddComponent<BuildMenuTabSize>();
            size._label = label;
            size._horizontalInsets = Mathf.Max(0, leftEdge - root.rect.xMin) + Mathf.Max(0, root.rect.xMax - rightEdge);
            size.preferredHeight = height;
            if (root.GetComponent<ContentSizeFitter>() is { } fitter)
            {
                fitter.enabled = false;
            }
        }

        private static void StretchLabel(RectTransform child, RectTransform root)
        {
            while (child != root && child.parent is RectTransform parent)
            {
                if (child.GetComponent<ContentSizeFitter>() is { } fitter)
                {
                    fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
                }

                var left = child.localPosition.x + child.rect.xMin - parent.rect.xMin;
                var right = parent.rect.xMax - child.localPosition.x - child.rect.xMax;
                var bottom = child.offsetMin.y;
                var top = child.offsetMax.y;
                child.anchorMin = new Vector2(0, child.anchorMin.y);
                child.anchorMax = new Vector2(1, child.anchorMax.y);
                child.offsetMin = new Vector2(left, bottom);
                child.offsetMax = new Vector2(-right, top);
                child = parent;
            }
        }

        public void CalculateLayoutInputHorizontal()
        {
            if (_label == null)
            {
                return;
            }

            _lastText = _label.text;
            _lastFont = _label.font;
            _lastFontSize = _label.fontSize;
            preferredWidth = Mathf.Ceil(_label.GetPreferredValues(
                _lastText, float.PositiveInfinity, float.PositiveInfinity).x + _horizontalInsets + 2);
        }

        public void CalculateLayoutInputVertical() { }

        protected override void OnEnable()
        {
            base.OnEnable();
            TMPro_EventManager.TEXT_CHANGED_EVENT.Add(LabelChanged);
        }

        protected override void OnDisable()
        {
            TMPro_EventManager.TEXT_CHANGED_EVENT.Remove(LabelChanged);
            base.OnDisable();
        }

        private void LabelChanged(Object changed)
        {
            if (changed == _label && _label != null &&
                (_lastText != _label.text || _lastFont != _label.font || !Mathf.Approximately(_lastFontSize, _label.fontSize)))
            {
                LayoutRebuilder.MarkLayoutForRebuild((RectTransform)transform);
            }
        }
    }
}
