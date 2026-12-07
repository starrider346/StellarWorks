using Core.Services;
using Research.Interface.Services;
using Research.Interface.Values;
using Ships.Interface.Services;
using StellarWorks.API;
using StellarWorks.Content;
using TMPro;
using UI.Research;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.UI;
using NumericsVector2 = System.Numerics.Vector2;

namespace StellarWorks.Game.Internal.UI
{
    internal enum ResearchNodeState { Unknown, Locked, Available, Researched }

    internal sealed record ResearchTechnology(ResearchGraphNode Node, ResearchSettings Settings, ResearchNodeState State,
        string Name, string Description, string? ModDisplayName, ResearchDefinition? Definition)
    {
        private static readonly ContentId DemoComplete = new("native", "22");
        private static readonly ResearchNodeStyle DemoCompleteStyle = new() { BorderColorRgb = 0xE6B84A, BorderWidth = 3 };

        internal ContentId Id => Node.Id;
        internal ResearchNodeStyle? NodeStyle => State == ResearchNodeState.Unknown ? null
            : Id == DemoComplete ? DemoCompleteStyle : Definition?.NodeStyle;
        internal string StateLabel => State switch
        {
            ResearchNodeState.Researched => "Researched",
            ResearchNodeState.Available => "Prerequisites met",
            ResearchNodeState.Locked => "Locked",
            _ => "Undiscovered"
        };
    }

    [DefaultExecutionOrder(-100)]
    internal sealed partial class ResearchTreeView : MonoBehaviour
    {
        private readonly Dictionary<ContentId, Texture2D?> _icons = new();
        private Dictionary<ContentId, ResearchTechnology> _technologies = new();
        private ResearchGraphLayout? _layout;
        private ResearchCanvas _canvas = null!;
        private NativeContent _content = null!;
        private IResearchProvider _provider = null!;
        private ResearchTreeSession _session = null!;
        private ResearchTreeStyle _style = null!;
        private ResearchGraphViewport _view = null!;
        private ResearchInspector _inspector = null!;
        private RectTransform _root = null!;
        private RectTransform _aside = null!;
        private RectTransform _graph = null!;
        private TMP_Text _message = null!;
        private InputAction? _researchShortcut;
        private ContentId? _selected;
        private ContentId? _pendingPurchase;
        private Vector2 _canvasSize;
        private float _nextPurchaseCheck;
        private bool _opened, _researchPressed;

        internal ResearchCanvas Canvas => _canvas;
        internal ResearchInfo NativeInfo => _inspector.Native;

        internal void Initialize(ResearchCanvas canvas, NativeContent content, IResearchProvider provider,
            ResearchInfo template, ResearchTreeStyle style, ResearchTreeSession session)
        {
            (_canvas, _content, _provider, _session) = (canvas, content, provider, session);
            _style = style;
            _root = (RectTransform)transform;
            _root.anchorMin = _root.anchorMax = _root.pivot = new Vector2(.5f, .5f);
            _root.gameObject.AddComponent<Image>().color = Color.clear;

            var body = OptionsLayout.Rect("Research workspace", _root);
            ResearchTreeStyle.Fill(body, 16, 30, 16, 66);
            _graph = OptionsLayout.Rect("Graph area", body);
            var graphBackground = _graph.gameObject.AddComponent<Image>();
            graphBackground.color = _style.Background;
            graphBackground.raycastTarget = false;
            _aside = OptionsLayout.Rect("Technology inspector", body);
            _aside.anchorMin = new Vector2(1, 0);
            _aside.anchorMax = Vector2.one;
            _aside.pivot = new Vector2(1, .5f);
            _aside.anchoredPosition = Vector2.zero;
            var viewport = OptionsLayout.Rect("Research graph viewport", _graph);
            ResearchTreeStyle.Fill(viewport, 8, 8, 8, 8);
            _view = viewport.gameObject.AddComponent<ResearchGraphViewport>();
            _view.Initialize(_style, id => Select(id, center: false), GraphIcon);
            _style.AddFrame(_graph);
            _message = _style.Label("Empty graph", _graph, "No visible technologies", 18, _style.Muted);
            _message.alignment = TextAlignmentOptions.Center;
            ResearchTreeStyle.Fill(_message.rectTransform);

            _inspector = new ResearchInspector(_aside, template, _style, id => Select(id, center: true), PurchaseSelected);
            CreateHeader();
            _researchShortcut = new InputAction("Research selected technology", InputActionType.Button, "<Keyboard>/enter");
            _researchShortcut.AddBinding("<Keyboard>/numpadEnter");
            _researchShortcut.performed += _ => _researchPressed = true;
            Resize();
        }

        internal void Refresh()
        {
            var next = new Dictionary<ContentId, ResearchTechnology>();
            foreach (var settings in _provider.Researches)
            {
                if (settings == null || ResearchTreePatches.Reveal(_canvas, settings, _provider) is not { } state)
                {
                    continue;
                }
                var id = _content.ResearchIdentity(settings.id);
                _content.TryResearchDefinition(settings.id, out var definition);
                var category = _content.ResearchCategory(definition?.Category);
                var parents = settings.requirements.Where(parent => parent != null).Select(parent => _content.ResearchIdentity(parent.id))
                    .Distinct().OrderBy(parent => parent).ToArray();
                var node = new ResearchGraphNode(id, category?.Order ?? 0, parents);
                var revealed = state != ResearchNodeState.Unknown;
                var name = revealed ? (definition == null ? settings.techName : Text(definition.NameKey, definition.Name, id)) : "";
                var description = revealed && definition != null ? Text(definition.DescriptionKey, definition.Description, id) : "";
                var modName = revealed ? _content.ResearchSourceName(id.Owner) : null;
                next.TryAdd(id, new ResearchTechnology(node, settings, state, name, description, modName, revealed ? definition : null));
            }

            if (_layout == null || next.Count != _technologies.Count || next.Values.Any(technology =>
                    !_technologies.TryGetValue(technology.Id, out var previous) ||
                    previous.Node.CategoryOrder != technology.Node.CategoryOrder ||
                    !previous.Node.Prerequisites.SequenceEqual(technology.Node.Prerequisites)))
            {
                _layout = ResearchGraphLayout.Arrange(next.Values.Select(technology => technology.Node));
            }
            _technologies = next;
            if (_selected is { } idToKeep && !TryRevealed(idToKeep, out _))
            {
                _selected = null;
                _canvas.SelectResearch(null!);
                _inspector.Clear();
            }
            _view.Show(_layout, _technologies, _selected);
            _message.gameObject.SetActive(next.Count == 0);
            if (_search.isFocused)
            {
                UpdateSearch(_search.text);
            }
        }

        internal void Open()
        {
            if (_opened)
            {
                return;
            }
            _opened = true;
            Resize();
            var camera = _session.Camera;
            if (camera is { } previous && _session.SelectedPosition is { } oldPosition && _session.Selected is { } selected &&
                _layout!.Positions.TryGetValue(selected, out var position))
            {
                var shift = position - oldPosition;
                camera = previous with { Center = previous.Center + new Vector2(shift.X, shift.Y) };
            }
            var first = FirstRevealed();
            _view.Open(camera, first);
            if (_session.Selected is { } id && TryRevealed(id, out _))
            {
                Select(id, center: false);
            }
            else if (first is { } initial)
            {
                Select(initial, center: false);
                _view.KeepInView(initial);
            }
            EventSystem.current?.SetSelectedGameObject(gameObject);
        }

        internal void ShowDetails(ResearchSettings settings)
        {
            var id = _content.ResearchIdentity(settings.id);
            if (!TryRevealed(id, out var technology))
            {
                _selected = null;
                _view.MarkSelection(null);
                _inspector.Clear();
                return;
            }
            _selected = id;
            _view.MarkSelection(id);
            _inspector.Show(technology, GraphIcon(technology), _technologies, _provider.IsResearched, _content.ResearchIdentity,
                _content.RecipeUnlockNames(technology.Definition));
        }

        private void Select(ContentId id, bool center)
        {
            if (!TryRevealed(id, out var technology))
            {
                return;
            }
            _canvas.SelectResearch(technology.Settings);
            if (center)
            {
                _view.CenterOn(id);
            }
        }

        private ContentId? FirstRevealed() => _layout!.Positions.Where(pair => TryRevealed(pair.Key, out _))
            .OrderBy(pair => pair.Value.X).ThenBy(pair => pair.Key.Owner != "native").ThenBy(pair => pair.Value.Y)
            .ThenBy(pair => pair.Key).Select(pair => (ContentId?)pair.Key).FirstOrDefault();

        private void MoveSelection(NumericsVector2 direction)
        {
            var positions = _layout!.Positions;
            ContentId? next;
            if (_selected is { } id && positions.TryGetValue(id, out var origin))
            {
                var weights = direction.X != 0 ? new NumericsVector2(1, 2) : new NumericsVector2(2, 1);
                next = positions.Where(pair => TryRevealed(pair.Key, out _))
                    .Select(pair => (Id: pair.Key, Offset: pair.Value - origin))
                    .Where(node => NumericsVector2.Dot(node.Offset, direction) > 0)
                    .OrderBy(node => (node.Offset * weights).LengthSquared()).ThenBy(node => node.Id)
                    .Select(node => (ContentId?)node.Id).FirstOrDefault();
            }
            else
            {
                next = FirstRevealed();
            }

            if (next is { } target)
            {
                Select(target, center: false);
                _view.KeepInView(target);
            }
        }

        private void PurchaseSelected()
        {
            if (_selected is not { } id || !TryRevealed(id, out var technology) || !_provider.CanResearch(technology.Settings))
            {
                return;
            }
            _pendingPurchase = id;
            _canvas.UnlockSelectedResearch();
        }

        private void AdvanceAfterPurchase()
        {
            if (_pendingPurchase is not { } completed || !_technologies.TryGetValue(completed, out var technology) ||
                technology.State != ResearchNodeState.Researched)
            {
                return;
            }
            _pendingPurchase = null;
            if (_selected != completed)
            {
                return;
            }

            var positions = _layout!.Positions;
            var origin = positions[completed];
            var next = _layout.Routes.Where(route => route.From == completed).Select(route => _technologies[route.To])
                .Where(child => child.State is ResearchNodeState.Available or ResearchNodeState.Locked)
                .OrderBy(child => child.State != ResearchNodeState.Available)
                .ThenBy(child => Mathf.Abs(positions[child.Id].Y - origin.Y))
                .ThenBy(child => positions[child.Id].X).ThenBy(child => child.Id).FirstOrDefault();
            if (next == null)
            {
                return;
            }
            Select(next.Id, center: false);
            _view.KeepInView(next.Id);
        }

        private bool TryRevealed(ContentId id, out ResearchTechnology technology) =>
            _technologies.TryGetValue(id, out technology!) && technology.State != ResearchNodeState.Unknown;

        private string Text(string? key, string fallback, ContentId id) => _content.Localized(id.Owner, key, fallback);

        private Texture2D? GraphIcon(ResearchTechnology technology)
        {
            var style = technology.NodeStyle;
            if (style?.Icon is { } icon)
            {
                return _content.Texture(icon);
            }
            if (style?.IconPart is { } part && _content.TryPartNumber(part, out var number))
            {
                var thumbnail = ServiceLocator.GetService<IPartThumbnailProvider>()?.GetSmallThumbnail(number);
                if (thumbnail != null)
                {
                    return thumbnail;
                }
            }
            return Icon(technology);
        }

        private Texture2D? Icon(ResearchTechnology technology)
        {
            if (_icons.TryGetValue(technology.Id, out var icon))
            {
                return icon;
            }
            if (technology.Definition is { } definition)
            {
                icon = _content.ResearchIcon(definition);
            }
            if (icon == null)
            {
                var parts = ServiceLocator.GetService<IPartThumbnailProvider>();
                foreach (var part in technology.Settings.unlockedParts)
                {
                    if (part != null)
                    {
                        icon = parts?.GetSmallThumbnail(part.id);
                    }
                    if (icon != null)
                    {
                        break;
                    }
                }
            }
            _icons[technology.Id] = icon;
            return icon;
        }

        private void CreateHeader()
        {
            var header = OptionsLayout.Rect("Research toolbar", _root);
            header.anchorMin = new Vector2(0, 1);
            header.anchorMax = header.pivot = Vector2.one;
            header.offsetMin = new Vector2(16, -57);
            header.offsetMax = new Vector2(-16, -12);
            header.gameObject.AddComponent<Image>().color = _style.Panel;
            var divider = OptionsLayout.Rect("Toolbar divider", header);
            divider.anchorMin = Vector2.zero;
            divider.anchorMax = new Vector2(1, 0);
            divider.offsetMin = Vector2.zero;
            divider.offsetMax = new Vector2(0, 1.5f);
            var rule = divider.gameObject.AddComponent<Image>();
            rule.color = _style.Accent;
            rule.raycastTarget = false;
            var title = _style.Label("Research", header, "Research", 24, _style.Foreground, bold: true);
            ResearchTreeStyle.Pin(title.rectTransform, new Vector2(0, .5f), new Vector2(195, 36), new Vector2(8, 0));

            var activator = _canvas.GetComponentInParent<GenericPartOpenableMenuActivator>();
            if (activator != null)
            {
                var close = _style.Button("Close research", header, "Close", activator.Close);
                ResearchTreeStyle.Pin((RectTransform)close.transform, new Vector2(1, .5f), new Vector2(63, 32), new Vector2(-7, 0));
            }
            CreateSearchControls(header, activator);
        }

        private void Resize()
        {
            var canvasSize = ((RectTransform)_canvas.transform).rect.size;
            if (canvasSize == _canvasSize || canvasSize.y <= 0)
            {
                return;
            }
            _canvasSize = canvasSize;
            var scale = canvasSize.y / 720;
            var size = canvasSize / scale;
            _root.sizeDelta = size;
            _root.localScale = new Vector3(scale, scale, 1);
            var asideWidth = Mathf.Clamp(size.x * .25f, 228, 356);
            _aside.sizeDelta = new Vector2(asideWidth, 0);
            ResearchTreeStyle.Fill(_graph, right: asideWidth + 16);
            _view.Resize();
        }

        private void OnEnable()
        {
            LocalizationSettings.SelectedLocaleChanged += LocaleChanged;
            _researchShortcut?.Enable();
        }

        private void OnDisable()
        {
            LocalizationSettings.SelectedLocaleChanged -= LocaleChanged;
            _researchShortcut?.Disable();
            _researchPressed = false;
            _pendingPurchase = null;
            if (!_opened || _view == null)
            {
                return;
            }
            _session.Selected = _selected;
            _session.Camera = _view.Camera;
            _session.SelectedPosition = _selected is { } id && _layout!.Positions.TryGetValue(id, out var position) ? position : null;
        }

        private void OnDestroy() => _researchShortcut?.Dispose();

        private void LocaleChanged(Locale locale)
        {
            try
            {
                Refresh();
                if (_selected is { } id)
                {
                    Select(id, center: false);
                }
            }
            catch (Exception error)
            {
                ResearchTreePatches.FallBack(_canvas, error);
            }
        }

        private void Update()
        {
            var submit = _researchPressed;
            _researchPressed = false;
            if (!_opened || Keyboard.current is not { } keyboard)
            {
                return;
            }
            var direction = keyboard.leftArrowKey.wasPressedThisFrame ? -NumericsVector2.UnitX
                : keyboard.rightArrowKey.wasPressedThisFrame ? NumericsVector2.UnitX
                : keyboard.upArrowKey.wasPressedThisFrame ? -NumericsVector2.UnitY
                : keyboard.downArrowKey.wasPressedThisFrame ? NumericsVector2.UnitY : NumericsVector2.Zero;
            if (direction == NumericsVector2.Zero && !submit)
            {
                return;
            }

            var events = EventSystem.current;
            var focus = events?.currentSelectedGameObject;
            if (_search.isFocused || focus == _search.gameObject ||
                (focus != null && focus.activeInHierarchy && !focus.transform.IsChildOf(transform)))
            {
                return;
            }
            try
            {
                if (focus != gameObject)
                {
                    events?.SetSelectedGameObject(gameObject);
                }
                if (direction != NumericsVector2.Zero)
                {
                    MoveSelection(direction);
                }
                else
                {
                    AdvanceAfterPurchase();
                    PurchaseSelected();
                }
            }
            catch (Exception error)
            {
                ResearchTreePatches.FallBack(_canvas, error);
            }
        }

        private void LateUpdate()
        {
            if (!_opened)
            {
                return;
            }
            try
            {
                Resize();
                AdvanceAfterPurchase();
                _inspector.UpdateLayout();
                if (_selected is { } id && TryRevealed(id, out var technology) && Time.unscaledTime >= _nextPurchaseCheck)
                {
                    _nextPurchaseCheck = Time.unscaledTime + .25f;
                    _inspector.RefreshPurchase(_provider.CanResearch(technology.Settings));
                }
                if (_results.gameObject.activeSelf && !_search.isFocused)
                {
                    var focus = EventSystem.current?.currentSelectedGameObject;
                    if (focus == null || !focus.transform.IsChildOf(_results))
                    {
                        _results.gameObject.SetActive(false);
                    }
                }
            }
            catch (Exception error)
            {
                ResearchTreePatches.FallBack(_canvas, error);
            }
        }
    }
}
