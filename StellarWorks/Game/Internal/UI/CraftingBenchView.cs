using Core.Services;
using Items.Interface.Service;
using StellarWorks.API;
using StellarWorks.Content;
using StellarWorks.Industry;
using StellarWorks.Parts;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using ItemSettings = Items.Model.ItemSettings;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class CraftingBenchView : IDisposable
    {
        private readonly GameObject _root;
        private readonly NativeContent _content;
        private readonly IItemThumbnailProvider? _thumbnails;
        private readonly IInventory _inventory;
        private readonly CraftingBenchStyle _style;
        private TMP_InputField _search = null!;
        private ScrollRect _recipeScroll = null!;
        private TMP_Text _empty = null!;
        private TMP_Text _prompt = null!;
        private RectTransform _details = null!;
        private TMP_Text _output = null!;
        private RawImage _outputIcon = null!;
        private RectTransform _ingredients = null!;
        private ScrollRect _ingredientScroll = null!;
        private TMP_Text _status = null!;
        private Button _craft = null!;
        private TMP_Text _craftLabel = null!;
        private readonly List<RecipeRow> _recipes = new();
        private readonly List<IngredientRow> _costs = new();
        private readonly Dictionary<ContentId, int> _counts = new();
        private IReadOnlyList<InventorySlot> _slots = Array.Empty<InventorySlot>();
        private RecipeRow? _selected;
        private string? _feedback;
        private bool _pending;
        private bool _freeBuild;

        internal CraftingBenchMenu Menu { get; }

        internal CraftingBenchView(NativeContent content, IInventory inventory, Action close, Action<RecipeDefinition> craft)
        {
            (_content, _inventory) = (content, inventory);
            _thumbnails = ServiceLocator.GetService<IItemThumbnailProvider>();
            _style = new CraftingBenchStyle();
            _root = new GameObject("StellarWorks Crafting Bench", typeof(RectTransform));
            _root.SetActive(false);
            try
            {
                Menu = _root.AddComponent<CraftingBenchMenu>();
                Menu.CloseBench = close;
                var workspace = BuildWindow();
                BuildHeader(close, workspace);
                BuildRecipeList(workspace);
                BuildRecipeDetails(craft, workspace);
                ApplyFilters();
                UpdateAvailability();
            }
            catch
            {
                OptionsLayout.Destroy(_root);
                throw;
            }
        }

        private RectTransform BuildWindow()
        {
            var canvas = _root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 900;
            var scaler = _root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
            scaler.matchWidthOrHeight = .5f;
            _root.AddComponent<GraphicRaycaster>();
            _root.AddComponent<Image>().color = Opacity(_style.Background, .22f);
            var panel = Area(_root.transform, "Bench panel", .105f, .125f, .895f, .875f);
            SlicedImage(Area(panel, "Window background", 0, 0, 1, 1, left: 5, bottom: 5, right: -5, top: -5),
                _style.Tile, _style.Background);
            if (_style.Frame != null)
            {
                SlicedImage(Area(panel, "Window border", 0, 0, 1, 1), _style.Frame, Color.white).fillCenter = false;
            }

            return Area(panel, "Window contents", 0, 0, 1, 1, left: 22, bottom: 20, right: -22, top: -19);
        }

        private void BuildHeader(Action close, RectTransform workspace)
        {
            var header = Area(workspace, "Header", 0, 1, 1, 1, bottom: -44);
            Label(Area(header, "Title", 0, 0, 1, 1, left: 2, bottom: 6, right: -85), "Crafting Bench", 24, _style.Text, heading: true);
            LabeledButton(Area(header, "Close", 1, 0, 1, 1, left: -70, bottom: 8, top: -2), "Close", 15,
                Opacity(_style.Line, .2f), close);
            SlicedImage(Area(header, "Title rule", 0, 0, 1, 0, top: 4), _style.HeaderLine, _style.Line);
        }

        private void BuildRecipeList(RectTransform workspace)
        {
            var catalog = Area(workspace, "Recipes", 0, 0, .34f, 1, right: -12, top: -54);
            _search = SearchField(Area(catalog, "Search recipes", 0, 1, 1, 1, bottom: -36));
            var recipes = Area(catalog, "Recipe list", 0, 0, 1, 1, top: -44);
            var recipeRows = Scroll(recipes, out _recipeScroll);
            _empty = Label(recipes, "No matching recipes", 15, _style.Muted, alignment: TextAlignmentOptions.Center);
            var sortedRecipes = _content.Recipes.Values
                .Select(recipe => (Recipe: recipe, Name: _content.RecipeTitle(recipe)))
                .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(entry => entry.Recipe.Id);
            foreach (var (recipe, name) in sortedRecipes)
            {
                AddRecipeRow(recipeRows, recipe, name);
            }
            _search.onValueChanged.AddListener(_ => FilterFromTop());
        }

        private void BuildRecipeDetails(Action<RecipeDefinition> craft, RectTransform workspace)
        {
            var inspector = Area(workspace, "Recipe details", .34f, 0, 1, 1, left: 2, top: -54);
            SlicedImage(inspector, _style.Tile, Opacity(_style.Background, .55f));
            _details = Area(inspector, "Selection", 0, 0, 1, 1, left: 14, right: -14, top: -10);
            var output = Area(_details, "Output", 0, 1, 1, 1, bottom: -70);
            SlicedImage(output, _style.Tile, Opacity(_style.Line, .17f));
            _outputIcon = Icon(Area(output, "Output icon", 0, .5f, 0, .5f, left: 13, bottom: -27, right: 67, top: 27), null);
            _output = Label(Area(output, "Crafted item", 0, 0, 1, 1, left: 80, right: -12), "", 23, _style.Text, heading: true);
            Label(Area(_details, "Ingredients", 0, 1, 1, 1, bottom: -108, top: -82), "Ingredients", 18, _style.Text, heading: true);
            var headings = Area(_details, "Ingredient columns", 0, 1, 1, 1, bottom: -132, top: -108, right: -10);
            Label(Area(headings, "Item heading", 0, 0, .59f, 1, left: 8), "Item", 14, _style.Muted);
            Label(Area(headings, "Owned heading", .59f, 0, .79f, 1), "Owned", 14, _style.Muted, alignment: TextAlignmentOptions.Center);
            Label(Area(headings, "Needed heading", .79f, 0, 1, 1), "Needed", 14, _style.Muted, alignment: TextAlignmentOptions.Center);
            _ingredients = Scroll(Area(_details, "Ingredients list", 0, 0, 1, 1, bottom: 82, top: -134), out _ingredientScroll);
            _prompt = Label(inspector, "Select a recipe", 18, _style.Muted, alignment: TextAlignmentOptions.Center);
            _status = Label(Area(inspector, "Crafting status", 0, 0, 1, 0, left: 15, bottom: 53, right: -15, top: 77),
                "", 15, _style.Muted, alignment: TextAlignmentOptions.Center);
            (_craft, _craftLabel) = LabeledButton(Area(inspector, "Craft", .22f, 0, .78f, 0, bottom: 10, top: 50),
                "Craft", 18, Opacity(_style.Line, .55f), () =>
                {
                    if (_selected is { } row && !_pending)
                    {
                        craft(row.Recipe);
                    }
                });
            _details.gameObject.SetActive(false);
        }

        private void AddRecipeRow(RectTransform recipeRows, RecipeDefinition recipe, string name)
        {
            var root = OptionsLayout.Rect("Recipe " + recipe.Id, recipeRows);
            var control = CreateButton(root, Opacity(_style.Line, .2f));
            OptionsLayout.Size(control, height: 48);
            OptionsLayout.Reveal(control, _recipeScroll);
            Icon(Area(root, "Item icon", 0, .5f, 0, .5f, left: 8, bottom: -17, right: 42, top: 17),
                ItemThumbnail(_content.Item(recipe.OutputItem)));
            Label(Area(root, "Name", 0, 0, 1, 1, left: 51, right: -8), name, 16, _style.Text, heading: true);
            var row = new RecipeRow(recipe, name, control);
            control.onClick.AddListener(() => Select(row));
            _recipes.Add(row);
        }

        internal void Show() => _root.SetActive(true);

        internal void RefreshInventory(IReadOnlyList<InventorySlot> slots)
        {
            var freeBuild = NativeInventory.UsesFreeBuild(_inventory);
            var slotsChanged = !_slots.SequenceEqual(slots);
            if (!slotsChanged && _freeBuild == freeBuild)
            {
                return;
            }
            if (_freeBuild != freeBuild)
            {
                _freeBuild = freeBuild;
                _craftLabel.text = freeBuild ? "Craft for free" : "Craft";
                _feedback = null;
            }
            if (slotsChanged)
            {
                _slots = slots;
                _counts.Clear();
                foreach (var slot in slots)
                {
                    if (slot.Item is { } item)
                    {
                        _counts[item] = _counts.GetValueOrDefault(item) + slot.Quantity;
                    }
                }
            }
            UpdateAvailability();
        }

        internal void SetFeedback(string? message, bool pending = false)
        {
            (_feedback, _pending) = (message, pending);
            UpdateAvailability();
        }

        internal void ShowResult(RecipeDefinition recipe, InventoryFailure result) => SetFeedback(result == InventoryFailure.None
            ? $"Crafted {OutputLabel(recipe)}." : FailureText(result));

        private string OutputLabel(RecipeDefinition recipe) => $"{_content.Item(recipe.OutputItem).itemName} ×{recipe.OutputQuantity}";

        private void FilterFromTop()
        {
            ApplyFilters();
            _recipeScroll.verticalNormalizedPosition = 1;
        }

        internal void ApplyFilters()
        {
            var query = _search.text.Trim();
            var any = false;
            foreach (var row in _recipes)
            {
                var visible = _content.IsRecipeUnlocked(row.Recipe.Id) &&
                    row.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
                if (visible != row.Control.gameObject.activeSelf)
                {
                    row.Control.gameObject.SetActive(visible);
                }
                any |= visible;
            }
            if (!any)
            {
                _empty.text = query.Length == 0 ? "No recipes unlocked" : "No matching recipes";
            }
            _empty.gameObject.SetActive(!any);
            if (_selected is { Control.gameObject.activeSelf: false })
            {
                Select(null);
            }
        }

        private void Select(RecipeRow? row)
        {
            if (_selected == row)
            {
                return;
            }
            if (_selected != null)
            {
                _selected.Control.colors = Colors(Opacity(_style.Line, .2f));
            }
            _selected = row;
            _details.gameObject.SetActive(row != null);
            _prompt.gameObject.SetActive(row == null);
            foreach (var cost in _costs)
            {
                OptionsLayout.Destroy(cost.Root.gameObject);
            }
            _costs.Clear();
            if (row != null)
            {
                _feedback = null;
                row.Control.colors = Colors(_style.Selected);
                _output.text = OutputLabel(row.Recipe);
                SetIcon(_outputIcon, ItemThumbnail(_content.Item(row.Recipe.OutputItem)));
                foreach (var ingredient in row.Recipe.Ingredients)
                {
                    AddIngredientRow(ingredient);
                }
                _ingredientScroll.verticalNormalizedPosition = 1;
            }
            UpdateAvailability();
        }

        private void AddIngredientRow(ItemCost ingredient)
        {
            var item = _content.Item(ingredient.Item);
            var root = OptionsLayout.Rect("Ingredient " + ingredient.Item, _ingredients);
            OptionsLayout.Size(root, height: 42);
            var line = SlicedImage(Area(root, "Cost line", 0, 0, 1, 0, left: 9, right: -3, top: 4),
                _style.CostLine, _style.Line);
            Icon(Area(root, "Ingredient icon", 0, .5f, 0, .5f, left: 8, bottom: -13, right: 34, top: 13), ItemThumbnail(item));
            Label(Area(root, "Item name", 0, 0, .59f, 1, left: 42), item.itemName, 16, _style.Text);
            var owned = Label(Area(root, "Owned quantity", .59f, 0, .79f, 1), "", 16, _style.Text,
                alignment: TextAlignmentOptions.Center);
            Label(Area(root, "Needed quantity", .79f, 0, 1, 1), ingredient.Quantity.ToString(), 16, _style.Text,
                alignment: TextAlignmentOptions.Center);
            _costs.Add(new IngredientRow(ingredient, root, owned, line));
        }

        private int Owned(ContentId item) => _counts.GetValueOrDefault(item);

        private void UpdateAvailability()
        {
            foreach (var row in _costs)
            {
                var owned = Owned(row.Cost.Item);
                row.Owned.text = owned.ToString();
                var missing = !_freeBuild && owned < row.Cost.Quantity;
                row.Owned.color = missing ? _style.Missing : _style.Text;
                row.Line.color = missing ? _style.Missing : _style.Line;
            }
            var failure = _selected is { } selected ? NativeInventory.CheckCraft(_inventory, selected.Recipe, _slots) : InventoryFailure.Unavailable;
            _craft.interactable = !_pending && failure == InventoryFailure.None;
            _craftLabel.color = _craft.interactable ? _style.Text : _style.Muted;
            _status.text = _pending ? "Crafting…" : _feedback ?? (_selected == null ? "" : FailureText(failure));
        }

        private static string FailureText(InventoryFailure failure) => failure switch
        {
            InventoryFailure.None => "",
            InventoryFailure.InsufficientItems => "Missing ingredients.",
            InventoryFailure.InsufficientSpace => "Inventory is full.",
            InventoryFailure.UnknownItem => "Recipe items are unavailable.",
            InventoryFailure.MutationFailed => "Crafting failed. Your materials were restored.",
            _ => "Crafting is currently unavailable."
        };

        private TMP_InputField SearchField(RectTransform root)
        {
            var background = SlicedImage(root, _style.Tile, Opacity(_style.Line, .15f));
            background.raycastTarget = true;
            AddContour(root);
            var viewport = Area(root, "Search text", 0, 0, 1, 1, left: 10, right: -10);
            viewport.gameObject.AddComponent<RectMask2D>();
            var field = root.gameObject.AddComponent<TMP_InputField>();
            field.targetGraphic = background;
            field.textViewport = viewport;
            field.textComponent = Label(viewport, "", 15, _style.Text);
            field.textComponent.overflowMode = TextOverflowModes.Overflow;
            field.placeholder = Label(viewport, "Search recipes", 15, _style.Muted);
            field.customCaretColor = true;
            field.caretColor = _style.Text;
            field.selectionColor = Opacity(_style.Line, .5f);
            field.lineType = TMP_InputField.LineType.SingleLine;
            field.richText = false;
            return field;
        }

        private RectTransform Scroll(RectTransform parent, out ScrollRect scroll)
        {
            var viewport = OptionsLayout.Rect("Viewport", parent);
            var rows = OptionsLayout.Scroll(viewport, out scroll);
            viewport.offsetMax = new Vector2(-10, 0);
            OptionsLayout.Column(rows, 4);
            var track = Area(parent, "Scrollbar", 1, 0, 1, 1, left: -6);
            SlicedImage(track, _style.Tile, Opacity(_style.Line, .15f));
            var slidingArea = Area(track, "Sliding area", 0, 0, 1, 1);
            var handle = Area(slidingArea, "Handle", 0, 0, 1, 1);
            var graphic = SlicedImage(handle, _style.Tile, _style.Line);
            graphic.raycastTarget = true;
            var bar = track.gameObject.AddComponent<Scrollbar>();
            bar.direction = Scrollbar.Direction.BottomToTop;
            bar.handleRect = handle;
            bar.targetGraphic = graphic;
            bar.navigation = new Navigation { mode = Navigation.Mode.None };
            scroll.verticalScrollbar = bar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            return rows;
        }

        private (Button Control, TMP_Text Label) LabeledButton(RectTransform root, string caption, float size, Color background, Action click)
        {
            var button = CreateButton(root, background);
            var label = Label(root, caption, size, _style.Text, heading: true, alignment: TextAlignmentOptions.Center);
            button.onClick.AddListener(() => click());
            return (button, label);
        }

        private Button CreateButton(RectTransform root, Color background)
        {
            var image = SlicedImage(root, _style.Tile, Color.white);
            image.raycastTarget = true;
            AddContour(root);
            var button = root.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.colors = Colors(background);
            return button;
        }

        private ColorBlock Colors(Color background)
        {
            var colors = ColorBlock.defaultColorBlock;
            colors.normalColor = background;
            colors.highlightedColor = Color.Lerp(background, _style.Line, .32f);
            colors.pressedColor = Color.Lerp(background, _style.Selected, .65f);
            colors.selectedColor = colors.highlightedColor;
            colors.disabledColor = Opacity(_style.Disabled, .38f);
            colors.fadeDuration = .08f;
            return colors;
        }

        private TMP_Text Label(Transform parent, string text, float size, Color color, bool heading = false,
            TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft)
        {
            var rect = Area(parent, "Label", 0, 0, 1, 1);
            var label = rect.gameObject.AddComponent<TextMeshProUGUI>();
            label.font = heading ? _style.HeadingFont : _style.BodyFont;
            label.fontSize = size;
            label.alignment = alignment;
            label.color = color;
            label.richText = false;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
            label.text = text;
            return label;
        }

        private Texture2D? ItemThumbnail(ItemSettings item) => _thumbnails?.GetThumbnail(item.id) ?? item.icon;

        private RawImage Icon(RectTransform rect, Texture? texture)
        {
            SlicedImage(rect, _style.Tile, CraftingBenchStyle.InventoryTile, pixelsPerUnit: 3);
            var image = Area(rect, "Thumbnail", 0, 0, 1, 1, left: 2, bottom: 2, right: -2, top: -2).gameObject.AddComponent<RawImage>();
            image.raycastTarget = false;
            SetIcon(image, texture);
            return image;
        }

        private static void SetIcon(RawImage image, Texture? texture)
        {
            image.texture = texture;
            image.enabled = texture != null;
        }

        private void AddContour(RectTransform rect)
        {
            if (_style.Contour != null)
            {
                SlicedImage(Area(rect, "Contour", 0, 0, 1, 1), _style.Contour, _style.ControlBorder);
            }
        }

        private static Image SlicedImage(RectTransform rect, Sprite? sprite, Color color, float pixelsPerUnit = 6)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.sprite = sprite;
            image.type = sprite != null ? Image.Type.Sliced : Image.Type.Simple;
            image.pixelsPerUnitMultiplier = pixelsPerUnit;
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        private static Color Opacity(Color color, float alpha) => new(color.r, color.g, color.b, alpha);

        private static RectTransform Area(Transform parent, string name, float xMin, float yMin, float xMax, float yMax,
            float left = 0, float bottom = 0, float right = 0, float top = 0)
        {
            var rect = OptionsLayout.Rect(name, parent);
            rect.anchorMin = new Vector2(xMin, yMin);
            rect.anchorMax = new Vector2(xMax, yMax);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(right, top);
            return rect;
        }

        public void Dispose() => OptionsLayout.Destroy(_root);

        private sealed record RecipeRow(RecipeDefinition Recipe, string Name, Button Control);
        private sealed record IngredientRow(ItemCost Cost, RectTransform Root, TMP_Text Owned, Image Line);
    }
}
