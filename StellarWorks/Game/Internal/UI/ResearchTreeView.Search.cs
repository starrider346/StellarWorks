using StellarWorks.API;
using TMPro;
using UI.Research;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed partial class ResearchTreeView
    {
        private const int SearchLimit = 8;
        private readonly List<(Button Button, TMP_Text Label)> _searchRows = new();
        private readonly List<ContentId> _matches = new();
        private RectTransform _results = null!;
        private TMP_InputField _search = null!;
        private TMP_Text _searchMessage = null!;

        private void CreateSearchControls(RectTransform header, GenericPartOpenableMenuActivator? activator)
        {
            var search = OptionsLayout.Rect("Find research", header);
            ResearchTreeStyle.Pin(search, new Vector2(1, .5f), new Vector2(310, 32), new Vector2(activator == null ? -12 : -83, 0));
            var plate = search.gameObject.AddComponent<Image>();
            plate.color = ResearchTreeStyle.Surface;
            var textViewport = OptionsLayout.Rect("Search input viewport", search);
            ResearchTreeStyle.Fill(textViewport, 11, 0, 11, 0);
            textViewport.gameObject.AddComponent<RectMask2D>();
            var text = _style.Label("Query", textViewport, "", 15, ResearchTreeStyle.Foreground);
            text.overflowMode = TextOverflowModes.Overflow;
            var placeholder = _style.Label("Hint", textViewport, "Find technology or mod", 15, ResearchTreeStyle.Muted);
            ResearchTreeStyle.Fill(text.rectTransform);
            ResearchTreeStyle.Fill(placeholder.rectTransform);
            _search = search.gameObject.AddComponent<TMP_InputField>();
            _search.targetGraphic = plate;
            _search.textViewport = textViewport;
            _search.textComponent = text;
            _search.placeholder = placeholder;
            _search.characterLimit = 128;
            _search.richText = false;
            _search.lineType = TMP_InputField.LineType.SingleLine;
            _search.onValueChanged.AddListener(UpdateSearch);
            _search.onSelect.AddListener(UpdateSearch);
            _search.onSubmit.AddListener(_ => ChooseMatch(0));

            _results = OptionsLayout.Rect("Research matches", search, active: false);
            _results.anchorMin = Vector2.zero;
            _results.anchorMax = new Vector2(1, 0);
            _results.pivot = new Vector2(.5f, 1);
            _results.anchoredPosition = new Vector2(0, -5);
            _results.sizeDelta = Vector2.zero;
            _results.gameObject.AddComponent<Image>().color = ResearchTreeStyle.Panel;
            _results.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            OptionsLayout.Column(_results, 3, new RectOffset(5, 5, 5, 5));
            for (var index = 0; index < SearchLimit; index++)
            {
                var match = index;
                var result = _style.Button("Research result", _results, "", () => ChooseMatch(match));
                OptionsLayout.Size(result, height: 32);
                var label = result.GetComponentInChildren<TMP_Text>();
                label.alignment = TextAlignmentOptions.MidlineLeft;
                _searchRows.Add((result, label));
            }
            _searchMessage = _style.Label("Search status", _results, "", 13, ResearchTreeStyle.Muted);
        }

        private void UpdateSearch(string text)
        {
            var query = text.Trim();
            _matches.Clear();
            if (query.Length == 0)
            {
                _results.gameObject.SetActive(false);
                return;
            }

            const StringComparison comparison = StringComparison.CurrentCultureIgnoreCase;
            var matches = _technologies.Values.Where(technology => technology.State != ResearchNodeState.Unknown &&
                    (technology.Name.IndexOf(query, comparison) >= 0 || technology.Id.Owner.IndexOf(query, comparison) >= 0 ||
                        technology.ModDisplayName?.IndexOf(query, comparison) >= 0))
                .OrderBy(technology => !technology.Name.Equals(query, comparison))
                .ThenBy(technology => !technology.Name.StartsWith(query, comparison))
                .ThenBy(technology => technology.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(technology => technology.Id)
                .Take(SearchLimit + 1).ToArray();
            _matches.AddRange(matches.Take(SearchLimit).Select(technology => technology.Id));
            for (var index = 0; index < _searchRows.Count; index++)
            {
                var (button, label) = _searchRows[index];
                var visible = index < _matches.Count;
                if (visible)
                {
                    var match = matches[index];
                    label.text = string.IsNullOrWhiteSpace(match.ModDisplayName) ? match.Name : match.Name + "  ·  " + match.ModDisplayName;
                }
                button.gameObject.SetActive(visible);
            }
            _searchMessage.text = _matches.Count == 0 ? "No matching technologies" : "Keep typing to narrow the results";
            _searchMessage.gameObject.SetActive(_matches.Count == 0 || matches.Length > SearchLimit);
            _results.gameObject.SetActive(true);
        }

        private void ChooseMatch(int index)
        {
            if (index >= _matches.Count)
            {
                return;
            }
            var id = _matches[index];
            _search.DeactivateInputField();
            var events = EventSystem.current;
            var focus = events?.currentSelectedGameObject;
            if (focus != null && focus.transform.IsChildOf(_search.transform))
            {
                events!.SetSelectedGameObject(gameObject);
            }
            _search.SetTextWithoutNotify("");
            _results.gameObject.SetActive(false);
            _matches.Clear();
            Select(id, center: true);
        }
    }
}
