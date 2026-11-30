using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using LevelUpChoices.UI.Builders;
using LevelUpChoices.UI.Constants;
using RoR2;
using RoR2.UI;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.Networking;

namespace LevelUpChoices.UI
{
    internal sealed class ItemBlacklistEditor
    {
        private const int MaxSuggestions = 6;
        private const float RowHeight = 36f;
        private const float RowSpacing = 4f;
        private static SimpleDialogBox _dialog;

        private readonly UIElementBuilder _ui = new();
        private readonly HashSet<string> _blocked = new(ModConfig.ParseItemBlacklist(ModConfig.ItemBlacklist.Value), StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _items = [with(StringComparer.OrdinalIgnoreCase)];
        private readonly SearchInputField _search;
        private readonly Transform _suggestions;
        private readonly RectTransform _blockedRows;
        private readonly HGTextMeshProUGUI _blockedHeading;

        public static void Open()
        {
            if (_dialog)
                return;

            var eventSystem = ResolveEventSystem();
            _dialog = SimpleDialogBox.Create(eventSystem);
            _dialog.headerLabel.text = "Item Blacklist";
            if (NetworkClient.active && !NetworkServer.active)
            {
                _dialog.descriptionLabel.text = "Only the host can edit the blacklist during multiplayer.";
                _dialog.AddCancelButton("CANCEL");
                return;
            }

            _ = new ItemBlacklistEditor(_dialog, eventSystem);
        }

        private static MPEventSystem ResolveEventSystem(MPEventSystem preferred = null) =>
            preferred
                ? preferred
                : EventSystem.current as MPEventSystem
                    ?? MPEventSystemManager.primaryEventSystem
                    ?? MPEventSystemManager.combinedEventSystem;

        private ItemBlacklistEditor(SimpleDialogBox dialog, MPEventSystem eventSystem)
        {
            foreach (var item in ItemCatalog.allItemDefs)
            {
                if (!item || item.hidden || string.IsNullOrEmpty(item.name) || item.ContainsTag(ItemTag.IgnoreForDropList))
                    continue;

                string label = Language.GetString(item.nameToken);
                _items.TryAdd(item.name, string.IsNullOrEmpty(label) ? item.name : label);
            }

            // The native dialog resizes to fit its description, which holds the editor.
            var body = dialog.descriptionLabel.gameObject;
            var dialogRect = (RectTransform)dialog.transform;
            float width = dialogRect.rect.width + 60f;
            dialogRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            body.transform.parent.gameObject.AddComponent<UnityEngine.UI.LayoutElement>().preferredWidth = width;
            dialog.descriptionLabel.text = string.Empty;
            dialog.descriptionLabel.raycastTarget = false;
            UIElementBuilder.AddVerticalLayout(body, new RectOffset(16, 16, 8, 8), spacing: 8f, childControlHeight: true);

            _search = CreateSearch(body.transform, eventSystem);
            var columns = CreateObject("Lists", body.transform);
            SetHeight(columns, 24f + MaxSuggestions * (RowHeight + RowSpacing));

            var available = CreateColumn("AvailableItems", columns.transform, left: true);
            AddLabel(available, "Suggestions", 17f);
            _suggestions = available;

            var blocked = CreateColumn("BlockedItems", columns.transform, left: false);
            _blockedHeading = AddLabel(blocked, "Blocked items", 17f);
            _blockedRows = CreateBlockedList(blocked);
            var notice = AddLabel(body.transform, "These will take effect on the next run.", 17f);
            notice.color = new Color(1f, 0.68f, 0.68f);

            dialog.AddActionButton(() =>
            {
                ModConfig.ItemBlacklist.Value = string.Join(", ", _blocked.OrderBy(name => name, StringComparer.OrdinalIgnoreCase));
            }, "SAVE");
            dialog.AddCancelButton("CANCEL");

            _search.onValueChanged.AddListener(RefreshSuggestions);
            RefreshLists();
        }

        private static SearchInputField CreateSearch(Transform parent, MPEventSystem eventSystem)
        {
            var field = CreateObject("ItemSearch", parent);
            SetHeight(field, 40f);
            field.AddComponent<MPEventSystemLocator>();
            var background = UIElementBuilder.AddPanel(field, UIColors.TitleBarBg);

            var viewport = CreateObject("TextViewport", field.transform);
            Stretch((RectTransform)viewport.transform, new Vector2(10f, 3f), new Vector2(-10f, -3f));
            viewport.AddComponent<UnityEngine.UI.RectMask2D>();
            var text = AddLabel(viewport.transform, string.Empty, 20f);
            text.overflowMode = TextOverflowModes.Overflow;
            var placeholder = AddLabel(viewport.transform, "Search by item name…", 20f);
            placeholder.color = UIColors.DescriptionText;
            Stretch(text.rectTransform, Vector2.zero, Vector2.zero);
            Stretch(placeholder.rectTransform, Vector2.zero, Vector2.zero);

            // Keep inactive until TMP_InputField references are wired so OnEnable initializes cleanly.
            field.SetActive(false);
            var input = field.AddComponent<SearchInputField>();
            input.TargetEventSystem = eventSystem;
            input.textViewport = (RectTransform)viewport.transform;
            input.textComponent = text;
            input.placeholder = placeholder;
            input.targetGraphic = background;
            input.fontAsset = text.font;
            input.pointSize = text.fontSize;
            input.lineType = TMP_InputField.LineType.SingleLine;
            input.richText = false;
            field.SetActive(true);
            return input;
        }

        private sealed class SearchInputField : TMP_InputField
        {
            public MPEventSystem TargetEventSystem;
            private BaseEventData _fallbackEventData;
            private bool _updatedSelectedThisFrame;

            public override void Start()
            {
                base.Start();
                StartCoroutine(FocusNextFrame());
            }

            public override void Select() => WithEventSystem(base.Select);

            public override void OnPointerDown(PointerEventData eventData) =>
                WithEventSystem(() => base.OnPointerDown(eventData));

            public override void OnPointerClick(PointerEventData eventData) =>
                WithEventSystem(() =>
                {
                    base.OnPointerClick(eventData);
                    if (!isFocused)
                        ActivateInputField();
                });

            public override void OnSelect(BaseEventData eventData) =>
                WithEventSystem(() => base.OnSelect(eventData));

            public override void OnDeselect(BaseEventData eventData) =>
                WithEventSystem(() => base.OnDeselect(eventData));

            public override void OnUpdateSelected(BaseEventData eventData)
            {
                _updatedSelectedThisFrame = true;
                WithEventSystem(() => base.OnUpdateSelected(eventData));
            }

            public override void LateUpdate()
            {
                var target = ResolveEventSystem(TargetEventSystem);
                var previous = EventSystem.current;
                if (target)
                    EventSystem.current = target;

                try
                {
                    if (isFocused && !_updatedSelectedThisFrame && target && !IsAnotherInputSelected(previous, target))
                    {
                        _fallbackEventData ??= new BaseEventData(target);
                        base.OnUpdateSelected(_fallbackEventData);
                    }

                    _updatedSelectedThisFrame = false;
                    base.LateUpdate();
                }
                finally
                {
                    if (target)
                        EventSystem.current = previous;
                }
            }

            private IEnumerator FocusNextFrame()
            {
                yield return null;
                WithEventSystem(() =>
                {
                    base.Select();
                    ActivateInputField();
                });
            }

            private bool IsAnotherInputSelected(EventSystem active, MPEventSystem target)
            {
                if (!active || active == target)
                    return false;

                var selected = active.currentSelectedGameObject;
                return selected
                    && selected != gameObject
                    && (selected.GetComponent<TMP_InputField>() || selected.GetComponent<UnityEngine.UI.InputField>());
            }

            private void WithEventSystem(Action action)
            {
                var target = ResolveEventSystem(TargetEventSystem);
                if (!target)
                {
                    action();
                    return;
                }

                var previous = EventSystem.current;
                EventSystem.current = target;
                try
                {
                    action();
                }
                finally
                {
                    EventSystem.current = previous;
                }
            }
        }

        private static RectTransform CreateColumn(string name, Transform parent, bool left)
        {
            var column = CreateObject(name, parent);
            // Each column gets half the available width, regardless of its contents.
            var rect = (RectTransform)column.transform;
            rect.anchorMin = new Vector2(left ? 0f : 0.5f, 0f);
            rect.anchorMax = new Vector2(left ? 0.5f : 1f, 1f);
            rect.offsetMin = new Vector2(left ? 0f : 6f, 0f);
            rect.offsetMax = new Vector2(left ? -6f : 0f, 0f);
            UIElementBuilder.AddVerticalLayout(column, new RectOffset(), spacing: RowSpacing, childControlHeight: true);
            return rect;
        }

        private static RectTransform CreateBlockedList(Transform parent)
        {
            var list = CreateObject("BlockedList", parent);
            list.AddComponent<UnityEngine.UI.LayoutElement>().flexibleHeight = 1f;
            UIElementBuilder.AddPanel(list, UIColors.HeaderBg);
            var viewport = CreateObject("Viewport", list.transform);
            var viewportRect = (RectTransform)viewport.transform;
            Stretch(viewportRect, Vector2.zero, Vector2.zero);
            viewport.AddComponent<UnityEngine.UI.RectMask2D>();

            var rows = CreateObject("Rows", viewport.transform);
            var rowsRect = (RectTransform)rows.transform;
            rowsRect.anchorMin = new Vector2(0f, 1f);
            rowsRect.anchorMax = Vector2.one;
            rowsRect.pivot = new Vector2(0.5f, 1f);
            rowsRect.sizeDelta = Vector2.zero;
            rowsRect.anchoredPosition = Vector2.zero;
            UIElementBuilder.AddVerticalLayout(rows, new RectOffset(), spacing: RowSpacing, childControlHeight: true);
            rows.AddComponent<UnityEngine.UI.ContentSizeFitter>().verticalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;

            var scroll = list.AddComponent<UnityEngine.UI.ScrollRect>();
            scroll.viewport = viewportRect;
            scroll.content = rowsRect;
            scroll.horizontal = false;
            scroll.movementType = UnityEngine.UI.ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = RowHeight;
            return rowsRect;
        }

        private void RefreshSuggestions(string query)
        {
            // The section heading is the first child and stays visible as results change.
            ClearRows(_suggestions, firstRow: 1);
            query = query.Trim();
            if (query.Length == 0)
            {
                AddLabel(_suggestions, "Type to find an item.", 17f);
                return;
            }

            var matches = _items
                .Where(item => !_blocked.Contains(item.Key) && !PlayerDropTable.BannedItemNames.Contains(item.Key))
                .Select(item => (Name: item.Key, Label: item.Value, Rank: MatchRank(item.Key, item.Value, query)))
                .Where(item => item.Rank < 3)
                .OrderBy(item => item.Rank)
                .ThenBy(item => item.Label, StringComparer.CurrentCultureIgnoreCase)
                .Take(MaxSuggestions)
                .Select(item => item.Name)
                .ToList();

            if (matches.Count == 0)
                AddLabel(_suggestions, "No matching unblocked items.", 17f);

            foreach (string name in matches)
            {
                AddRow(_suggestions, "+", FormatName(name), () =>
                {
                    _blocked.Add(name);
                    RefreshLists();
                });
            }
        }

        private static int MatchRank(string name, string label, string query)
        {
            if (name.Equals(query, StringComparison.OrdinalIgnoreCase) || label.Equals(query, StringComparison.CurrentCultureIgnoreCase))
                return 0;
            if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase) || label.StartsWith(query, StringComparison.CurrentCultureIgnoreCase))
                return 1;
            if (name.Contains(query, StringComparison.OrdinalIgnoreCase) || label.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                return 2;
            return 3;
        }

        private void RefreshBlockedList()
        {
            ClearRows(_blockedRows, firstRow: 0);
            _blockedHeading.text = $"Blocked items ({_blocked.Count})";
            if (_blocked.Count == 0)
                AddLabel(_blockedRows, "No items blocked.", 17f);

            foreach (string name in _blocked.OrderBy(FormatName, StringComparer.CurrentCultureIgnoreCase))
            {
                AddRow(_blockedRows, "−", FormatName(name), () =>
                {
                    _blocked.Remove(name);
                    RefreshLists();
                });
            }
        }

        private void RefreshLists()
        {
            RefreshBlockedList();
            RefreshSuggestions(_search.text);
        }

        private string FormatName(string name)
        {
            return _items.TryGetValue(name, out string label) && label != name ? $"{label} ({name})" : name;
        }

        private static HGTextMeshProUGUI AddLabel(Transform parent, string text, float fontSize)
        {
            var label = UIElementBuilder.MakeLabel(parent, text, fontSize, Color.white, TextAlignmentOptions.MidlineLeft, false);
            label.raycastTarget = false;
            label.richText = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            return label;
        }

        private static void AddRow(Transform parent, string action, string text, UnityAction click)
        {
            var row = CreateObject("ItemRow", parent);
            SetHeight(row, RowHeight);
            var button = row.AddComponent<MPButton>();
            button.targetGraphic = UIElementBuilder.AddPanel(row, Color.white);
            var colors = button.colors;
            colors.normalColor = new Color(0.16f, 0.18f, 0.24f);
            colors.highlightedColor = colors.selectedColor = new Color(0.32f, 0.37f, 0.46f);
            colors.pressedColor = new Color(0.23f, 0.26f, 0.34f);
            button.colors = colors;
            button.onClick.AddListener(click);
            var label = AddLabel(row.transform, $"{action}  {text}", 18f);
            Stretch(label.rectTransform, new Vector2(8f, 0f), new Vector2(-8f, 0f));
        }

        private static void ClearRows(Transform parent, int firstRow)
        {
            for (int i = parent.childCount - 1; i >= firstRow; i--)
            {
                var row = parent.GetChild(i).gameObject;
                row.SetActive(false);
                UnityEngine.Object.Destroy(row);
            }
        }

        private static GameObject CreateObject(string name, Transform parent)
        {
            var obj = new GameObject(name, typeof(RectTransform));
            obj.transform.SetParent(parent, false);
            return obj;
        }

        private static void SetHeight(GameObject obj, float height)
        {
            obj.AddComponent<UnityEngine.UI.LayoutElement>().preferredHeight = height;
        }

        private static void Stretch(RectTransform rect, Vector2 offsetMin, Vector2 offsetMax)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
        }
    }
}
