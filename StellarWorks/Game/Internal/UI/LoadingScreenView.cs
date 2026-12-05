using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using UnityResources = UnityEngine.Resources;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class LoadingScreenView : IDisposable
    {
        private readonly GameObject _root;
        private readonly CanvasGroup _group;
        private readonly Image _background;
        private readonly RawImage _wallpaper;
        private readonly RawImage _incomingWallpaper;
        private readonly RectTransform _fill;
        private readonly TMP_Text _status;
        private readonly TMP_Text _percent;
        private Texture2D? _texture;
        private Texture2D? _incomingTexture;
        private Vector2Int _viewport;
        private int _displayedPercent = -1;

        internal LoadingScreenView(Texture2D? wallpaper, string? worldName, string status, float opacity)
        {
            _texture = wallpaper;
            try
            {
                _root = new GameObject("StellarWorks Loading Screen", typeof(RectTransform));
                _root.SetActive(false);
                Object.DontDestroyOnLoad(_root);
                _group = _root.AddComponent<CanvasGroup>();
                _group.interactable = false;
                var canvas = _root.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 30000;
                var scaler = _root.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920, 1080);
                scaler.matchWidthOrHeight = .5f;
                _root.AddComponent<GraphicRaycaster>();
                _background = _root.AddComponent<Image>();
                _background.color = new Color(.02f, .027f, .04f);

                _wallpaper = WallpaperLayer("Wallpaper", _root.transform);
                _wallpaper.texture = wallpaper;
                _wallpaper.enabled = wallpaper != null;
                _incomingWallpaper = WallpaperLayer("Incoming Wallpaper", _root.transform);
                _incomingWallpaper.enabled = false;

                var sidebar = OptionsLayout.Rect("Loading Sidebar", _root.transform);
                sidebar.anchorMin = Vector2.zero;
                sidebar.anchorMax = new Vector2(0, 1);
                sidebar.pivot = new Vector2(0, .5f);
                sidebar.sizeDelta = new Vector2(415, 0);
                sidebar.anchoredPosition = Vector2.zero;
                var tint = sidebar.gameObject.AddComponent<Image>();
                tint.color = new Color(.012f, .02f, .031f, .65f);
                tint.raycastTarget = false;

                var font = TMP_Settings.defaultFontAsset;
                if (font == null)
                {
                    font = Object.FindFirstObjectByType<TMP_Text>()?.font;
                }
                if (font == null)
                {
                    throw new InvalidOperationException("The loading screen font is unavailable.");
                }
                AddTitle(sidebar, font);
                if (!string.IsNullOrWhiteSpace(worldName))
                {
                    var world = Label(Row(sidebar, "World Name", 1, -275, -191), font, 32, TextAlignmentOptions.TopLeft);
                    world.text = worldName;
                }

                var track = Row(sidebar, "Progress Track", 0, 32, 44);
                var trackImage = track.gameObject.AddComponent<Image>();
                trackImage.color = new Color(1, 1, 1, .2f);
                trackImage.raycastTarget = false;
                _fill = OptionsLayout.Rect("Progress Fill", track);
                OptionsLayout.Stretch(_fill);
                var fillImage = _fill.gameObject.AddComponent<Image>();
                fillImage.color = new Color(.3f, .8f, 1);
                fillImage.raycastTarget = false;
                _percent = Label(Row(sidebar, "Percentage", 0, 58, 112), font, 28, TextAlignmentOptions.BottomLeft);
                _status = Label(Row(sidebar, "Loading Status", 0, 120, 192), font, 24, TextAlignmentOptions.BottomLeft);

                Render(opacity, 0, status);
                _root.SetActive(true);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal bool HasModWallpaper => _texture != null;

        internal void BeginWallpaperFade(Texture2D wallpaper)
        {
            _incomingTexture = wallpaper;
            _incomingWallpaper.texture = wallpaper;
            _incomingWallpaper.uvRect = WallpaperCrop(wallpaper, _viewport);
            _incomingWallpaper.color = new Color(1, 1, 1, 0);
            _incomingWallpaper.enabled = true;
        }

        internal void SetWallpaperBlend(float blend)
        {
            _wallpaper.color = new Color(1, 1, 1, 1 - blend);
            _incomingWallpaper.color = new Color(1, 1, 1, blend);
            if (blend < 1)
            {
                return;
            }

            var outgoing = _texture;
            _texture = _incomingTexture;
            _incomingTexture = null;
            _wallpaper.texture = _texture;
            _wallpaper.uvRect = _incomingWallpaper.uvRect;
            _wallpaper.color = Color.white;
            _incomingWallpaper.enabled = false;
            _incomingWallpaper.texture = null;
            Object.Destroy(outgoing);
        }

        internal void UseNativeBackground(Graphic graphic)
        {
            if (graphic is Image image)
            {
                _background.color = image.color;
                _background.sprite = image.overrideSprite;
                _background.type = image.type;
                _background.preserveAspect = image.preserveAspect;
            }
            else if (graphic is RawImage raw && raw.texture != null)
            {
                _wallpaper.texture = raw.texture;
                _wallpaper.uvRect = raw.uvRect;
                _wallpaper.color = raw.color;
                _wallpaper.enabled = true;
            }
        }

        internal void Render(float opacity, float progress, string status)
        {
            _group.alpha = opacity;
            _status.text = status;
            _fill.anchorMax = new Vector2(progress, 1);
            var percent = (int)(progress * 100);
            if (percent != _displayedPercent)
            {
                _percent.text = $"{percent}%";
                _displayedPercent = percent;
            }
            ResizeWallpaper();
        }

        private void ResizeWallpaper()
        {
            var viewport = new Vector2Int(Screen.width, Screen.height);
            if (_texture == null || viewport.x <= 0 || viewport.y <= 0 || viewport == _viewport)
            {
                return;
            }

            _viewport = viewport;
            _wallpaper.uvRect = WallpaperCrop(_texture, viewport);
            if (_incomingTexture != null)
            {
                _incomingWallpaper.uvRect = WallpaperCrop(_incomingTexture, viewport);
            }
        }

        private static Rect WallpaperCrop(Texture2D texture, Vector2Int viewport)
        {
            if (viewport.x <= 0 || viewport.y <= 0)
            {
                return new Rect(0, 0, 1, 1);
            }

            var imageAspect = (float)texture.width / texture.height;
            var screenAspect = (float)viewport.x / viewport.y;
            var width = Mathf.Min(1, screenAspect / imageAspect);
            var height = Mathf.Min(1, imageAspect / screenAspect);
            return new Rect((1 - width) / 2, (1 - height) / 2, width, height);
        }

        private static RawImage WallpaperLayer(string name, Transform parent)
        {
            var rect = OptionsLayout.Rect(name, parent);
            OptionsLayout.Stretch(rect);
            var image = rect.gameObject.AddComponent<RawImage>();
            image.raycastTarget = false;
            return image;
        }

        private static void AddTitle(RectTransform sidebar, TMP_FontAsset font)
        {
            var title = Row(sidebar, "StellarDrive Title", 1, -171, -40);
            var texture = UnityResources.FindObjectsOfTypeAll<Texture2D>().FirstOrDefault(asset => asset.name == "sd_white_small");
            if (texture == null)
            {
                var label = Label(title, font, 44, TextAlignmentOptions.MidlineLeft);
                label.text = "StellarDrive";
                return;
            }

            var logo = OptionsLayout.Rect("Logo", title);
            OptionsLayout.Stretch(logo);
            var image = logo.gameObject.AddComponent<RawImage>();
            image.texture = texture;
            image.raycastTarget = false;
            var aspect = logo.gameObject.AddComponent<AspectRatioFitter>();
            aspect.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            aspect.aspectRatio = (float)texture.width / texture.height;
        }

        private static RectTransform Row(RectTransform parent, string name, float y, float bottom, float top)
        {
            var row = OptionsLayout.Rect(name, parent);
            row.anchorMin = new Vector2(0, y);
            row.anchorMax = new Vector2(1, y);
            row.offsetMin = new Vector2(40, bottom);
            row.offsetMax = new Vector2(-40, top);
            return row;
        }

        private static TMP_Text Label(RectTransform rect, TMP_FontAsset font, int size, TextAlignmentOptions alignment)
        {
            var label = rect.gameObject.AddComponent<TextMeshProUGUI>();
            label.font = font;
            label.fontSize = size;
            label.alignment = alignment;
            label.textWrappingMode = TextWrappingModes.Normal;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.color = Color.white;
            label.raycastTarget = false;
            label.richText = false;
            return label;
        }

        public void Dispose()
        {
            try
            {
                if (_root != null)
                {
                    _root.SetActive(false);
                    Object.Destroy(_root);
                }
            }
            finally
            {
                if (_texture != null)
                {
                    Object.Destroy(_texture);
                }
                if (_incomingTexture != null)
                {
                    Object.Destroy(_incomingTexture);
                }
            }
        }
    }
}
