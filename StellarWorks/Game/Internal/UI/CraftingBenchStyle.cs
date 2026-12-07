using global::Core.Values;
using TMPro;
using UnityEngine;
using UnityResources = UnityEngine.Resources;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class CraftingBenchStyle
    {
        internal CraftingBenchStyle()
        {
            var palette = UnityResources.FindObjectsOfTypeAll<GameColorPalette>().FirstOrDefault();
            Background = palette?.uiBackgroundColor ?? new Color32(8, 26, 38, 217);
            Line = palette?.uiLineColor ?? new Color32(50, 135, 190, 255);
            Text = palette?.uiTextColor ?? new Color32(242, 242, 242, 255);
            Muted = palette?.uiTextColorUnavailable ?? new Color32(179, 179, 179, 255);
            Missing = palette?.uiTextColorInvalid ?? new Color32(243, 125, 123, 255);
            Selected = palette?.uiSelectedButtonColor ?? new Color32(42, 111, 157, 255);
            Disabled = palette?.uiUnavailableButtonBackgroundColor ?? new Color32(126, 126, 126, 255);

            var sprites = UnityResources.FindObjectsOfTypeAll<Sprite>();
            Frame = sprites.FirstOrDefault(sprite => sprite.name == "menu_parts_border");
            Tile = sprites.FirstOrDefault(sprite => sprite.name == "unit_bg");
            Contour = sprites.FirstOrDefault(sprite => sprite.name == "unit_borders");
            HeaderLine = sprites.FirstOrDefault(sprite => sprite.name == "menu_parts_line");
            CostLine = sprites.FirstOrDefault(sprite => sprite.name == "materials_line");

            var fonts = UnityResources.FindObjectsOfTypeAll<TMP_FontAsset>();
            HeadingFont = fonts.FirstOrDefault(font => font.name == "TitlesTabsLabels_Anta-Regular SDF") ??
                TMP_Settings.defaultFontAsset ?? UnityEngine.Object.FindFirstObjectByType<TMP_Text>()?.font ??
                throw new InvalidOperationException("The crafting bench requires a TextMeshPro font.");
            BodyFont = fonts.FirstOrDefault(font => font.name == "Paragraphs_Mulish-VariableFont_wght") ?? HeadingFont;
        }

        internal Color Background { get; }
        internal Color Line { get; }
        internal Color Text { get; }
        internal Color Muted { get; }
        internal Color Missing { get; }
        internal Color Selected { get; }
        internal Color Disabled { get; }
        internal Color ControlBorder => new(Line.r * .7f, Line.g * .7f, Line.b * .7f, Line.a);
        internal static readonly Color InventoryTile = new Color32(39, 71, 92, 255);
        internal Sprite? Frame { get; }
        internal Sprite? Tile { get; }
        internal Sprite? Contour { get; }
        internal Sprite? HeaderLine { get; }
        internal Sprite? CostLine { get; }
        internal TMP_FontAsset HeadingFont { get; }
        internal TMP_FontAsset BodyFont { get; }
    }
}
