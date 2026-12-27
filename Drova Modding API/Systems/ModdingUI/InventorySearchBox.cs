using Drova_Modding_API.Access;
using Drova_Modding_API.Register;
using Il2CppDrova.GUI;
using Il2CppDrova.Items;
using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace Drova_Modding_API.Systems.ModdingUI
{
    /// <summary>A text field next to the money in the inventory. It hides every item whose name does not contain the text.</summary>
    internal static class InventorySearchBox
    {
        private const string FilterOwner = "Drova Modding API";

        private static string _text = string.Empty;
        private static TMP_InputField? _field;

        internal static void Initialize()
        {
            InventoryAccess.OnShown += OnShown;
        }

        private static void OnShown(GUI_MainInventory inventory)
        {
            if (_field == null)
            {
                if (!InventoryAccess.IsSearchBoxShown) return;
                _field = Create(inventory);
                if (_field == null) return;
            }

            _field.gameObject.SetActive(InventoryAccess.IsSearchBoxShown);
            _field.SetTextWithoutNotify(string.Empty);
            InventoryAccess.SetFilter(FilterOwner, null);
        }

        private static void OnTyped(string text)
        {
            _text = text.Trim();
            InventoryAccess.SetFilter(FilterOwner, _text.Length == 0 ? null : IsMatch);
        }

        private static bool IsMatch(Item item)
        {
            return InventoryAccess.NameContains(item, _text);
        }

        /// <summary>
        /// The game ignores its own keys while a text field is selected, the keys of mods need this.
        /// </summary>
        private static void OnSelected(string text)
        {
            InputActionRegister.Instance.DisableGameplayActions();
        }

        private static void OnLeft(string text)
        {
            InputActionRegister.Instance.EnableGameplayActions();
        }

        private static TMP_InputField? Create(GUI_MainInventory inventory)
        {
            GUI_Inventory_CurrencyPurse purse = inventory._currencyPurse;
            TextMeshProUGUI? money = purse != null ? purse._currencyText : null;
            if (money == null)
            {
                MelonLogger.Warning("[InventorySearchBox] the inventory shows no money, so there is no place for the search box.");
                return null;
            }

            GameObject box = new("DrovaModdingApi_Search");
            box.SetActive(false);
            RectTransform rect = box.AddComponent<RectTransform>();
            rect.SetParent(purse!.transform.parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
            rect.anchoredPosition = new Vector2(8f, 7f);
            rect.sizeDelta = new Vector2(88f, 11f);
            Image background = box.AddComponent<Image>();
            background.color = new Color(0f, 0f, 0f, 0.6f);

            RectTransform area = Fill(new GameObject("Text Area"), rect, 3f);
            area.gameObject.AddComponent<RectMask2D>();

            TMP_InputField field = box.AddComponent<TMP_InputField>();
            field.targetGraphic = background;
            field.textViewport = area;
            field.textComponent = CreateText(area, money, 1f);
            TextMeshProUGUI hint = CreateText(area, money, 0.5f);
            hint.text = LocalizationAccess.GetLocalizedString("ModdingUI", "InventorySearchHint").GetLocalizedString(box);
            field.placeholder = hint;
            field.characterLimit = 40;
            field.navigation = new Navigation { mode = Navigation.Mode.None };
            field.onValueChanged.AddListener(new Action<string>(OnTyped));
            field.onSelect.AddListener(new Action<string>(OnSelected));
            field.onEndEdit.AddListener(new Action<string>(OnLeft));
            return field;
        }

        private static TextMeshProUGUI CreateText(RectTransform area, TextMeshProUGUI model, float alpha)
        {
            TextMeshProUGUI text = Fill(new GameObject("Text"), area, 0f).gameObject.AddComponent<TextMeshProUGUI>();
            text.font = model.font;
            text.fontSize = model.fontSize;
            text.color = new Color(model.color.r, model.color.g, model.color.b, alpha);
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.enableWordWrapping = false;
            text.raycastTarget = false;
            return text;
        }

        private static RectTransform Fill(GameObject child, RectTransform parent, float margin)
        {
            RectTransform rect = child.AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(margin, 0f);
            rect.offsetMax = new Vector2(-margin, 0f);
            return rect;
        }
    }
}
