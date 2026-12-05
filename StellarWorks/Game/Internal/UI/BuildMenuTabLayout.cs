using UI.BuildMenu;
using UnityEngine;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class BuildMenuTabLayout : LayoutGroup
    {
        private readonly List<Rect> _bounds = new();
        private RectTransform _header = null!;
        private RectTransform _panel = null!;
        private float _nativeHeaderHeight;
        private float _nativeTabsHeight;
        private float _nativePanelTop;
        private float _spacing;
        private float _rowSpacing;
        private float _height;

        internal static void Attach(RectTransform tabs, RectTransform panel)
        {
            if (tabs.parent is not RectTransform header || header.parent != panel.parent ||
                tabs.GetComponent<BuildMenuTabLayout>() != null ||
                tabs.GetComponent<HorizontalLayoutGroup>() is not { } original)
            {
                return;
            }

            Canvas.ForceUpdateCanvases();
            var spacing = Mathf.Max(16, original.spacing);
            var insets = new RectOffset(Mathf.Max(8, original.padding.left), Mathf.Max(8, original.padding.right),
                Mathf.Max(8, original.padding.top), Mathf.Max(16, original.padding.bottom));
            UnityEngine.Object.DestroyImmediate(original);
            var layout = tabs.gameObject.AddComponent<BuildMenuTabLayout>();
            layout._header = header;
            layout._panel = panel;
            layout._nativeHeaderHeight = header.rect.height;
            layout._nativeTabsHeight = tabs.rect.height;
            layout._nativePanelTop = panel.offsetMax.y;
            layout._spacing = spacing;
            layout._rowSpacing = Mathf.Max(24, spacing);
            layout.padding = insets;

            foreach (RectTransform child in tabs)
            {
                if (child.TryGetComponent<TabButton>(out var tab))
                {
                    BuildMenuTabSize.Attach(tab);
                }
                else
                {
                    OptionsLayout.Size(child, child.rect.width, child.rect.height);
                }
            }

            if (tabs.GetComponent<RectMask2D>() == null)
            {
                tabs.gameObject.AddComponent<RectMask2D>();
            }
            LayoutRebuilder.ForceRebuildLayoutImmediate(tabs);
        }

        public override void CalculateLayoutInputHorizontal()
        {
            base.CalculateLayoutInputHorizontal();
            SetLayoutInputForAxis(padding.horizontal, rectTransform.rect.width, 0, 0);
        }

        public override void SetLayoutHorizontal()
        {
            _bounds.Clear();
            var availableWidth = Mathf.Max(0, rectTransform.rect.width - padding.horizontal);
            var x = 0f;
            var y = 0f;
            var rowHeight = 0f;
            var rowStart = 0;
            for (var index = 0; index < rectChildren.Count; index++)
            {
                var child = rectChildren[index];
                var width = LayoutUtility.GetPreferredWidth(child);
                var height = LayoutUtility.GetPreferredHeight(child);
                width = Mathf.Min(availableWidth, width > 0 ? width : child.rect.width);
                height = height > 0 ? height : child.rect.height;
                if (index > rowStart && x + width > availableWidth)
                {
                    CenterRow(rowStart, rowHeight);
                    x = 0;
                    y += rowHeight + _rowSpacing;
                    rowHeight = 0;
                    rowStart = index;
                }

                _bounds.Add(new Rect(padding.left + x, padding.top + y, width, height));
                SetChildAlongAxis(child, 0, padding.left + x, width);
                x += width + _spacing;
                rowHeight = Mathf.Max(rowHeight, height);
            }

            CenterRow(rowStart, rowHeight);
            _height = Mathf.Max(_nativeTabsHeight, y + rowHeight + padding.vertical);
        }

        private void CenterRow(int start, float rowHeight)
        {
            for (var index = start; index < _bounds.Count; index++)
            {
                var bounds = _bounds[index];
                bounds.y += (rowHeight - bounds.height) / 2;
                _bounds[index] = bounds;
            }
        }

        public override void CalculateLayoutInputVertical() => SetLayoutInputForAxis(_height, _height, 0, 1);

        public override void SetLayoutVertical()
        {
            for (var index = 0; index < _bounds.Count; index++)
            {
                var bounds = _bounds[index];
                SetChildAlongAxis(rectChildren[index], 1, bounds.y, bounds.height);
            }

            if (!Mathf.Approximately(rectTransform.rect.height, _height))
            {
                var extraHeight = _height - _nativeTabsHeight;
                _header.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, _nativeHeaderHeight + extraHeight);
                rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, _height);
                _panel.offsetMax = new Vector2(_panel.offsetMax.x, _nativePanelTop - extraHeight);
            }
        }
    }
}
