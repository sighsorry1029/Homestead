using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Price = Homestead.ZoneBlueprintStorePriceItem;

namespace Homestead;

internal static class ZoneBlueprintStoreTradeUi
{
    private const int Rows = 8;
    private static GameObject? _panel;
    private static Text _header = null!, _status = null!;
    private static Button _preview = null!, _action = null!, _previous = null!, _next = null!;
    private static readonly List<(Image Icon, Text Item, Button Collect)> Lines = [];
    private static bool _blocked;
    private static int _offset, _opened;
    private static string _listing = "", _offer = "", _name = "";
    private static List<Price> _items = [];
    private static bool Payout => _listing.Length == 0;
    private static string TextFor(string key) => HomesteadLocalization.Text(key);

    internal static void OpenPurchase(string id, string offer, string name, List<Price> items)
    {
        _listing = id;
        _offer = offer;
        _name = name;
        _items = items;
        _offset = 0;
        Show();
    }

    internal static void OpenWithdraw()
    {
        if (ZoneBlueprintStoreTrade.Busy) { Status(TextFor("hs_trade_pending")); return; }
        ZoneBlueprintStoreUi.Close();
        _listing = _offer = _name = "";
        _offset = 0;
        _items = [];
        Show();
        Status(TextFor("hs_store_loading"));
        ZoneBlueprintStoreTrade.RequestBalance();
    }

    internal static void ShowBalance(List<Price> balance)
    {
        if (!_blocked || !Payout) return;
        _items = balance;
        _offset = 0;
        ZoneBlueprintStoreUi.SetWithdrawableBalance(balance.Count != 0);
        Draw();
    }

    private static void Show()
    {
        if (!HomesteadUi.CustomGUIFront) return;
        if (!_panel) Create();
        _panel!.SetActive(true);
        _opened = Time.frameCount;
        ZoneBlueprintStorePanelRuntime.SetInputBlocked(ref _blocked, true);
        Draw();
    }

    private static void Create()
    {
        var gui = HomesteadUi.Instance;
        _panel = ZoneBlueprintStorePanelLayout.CreatePanel(gui, HomesteadUi.CustomGUIFront!.transform,
            ZoneBlueprintStorePanelKind.Form, "HomesteadStoreCheckout");
        var top = new Vector2(.5f, 1f);
        Text Label(float x, float y, float w, float h, int size, Color color)
        {
            var text = gui.CreateText("", _panel!.transform, top, top, new Vector2(x, -y),
                gui.AveriaSerifBold, size, color, true, Color.black, w, h, false).GetComponent<Text>();
            text.alignment = TextAnchor.MiddleCenter;
            text.supportRichText = false;
            return text;
        }
        Button ButtonAt(string caption, float x, float y, float width, UnityEngine.Events.UnityAction click)
        {
            var button = gui.CreateButton(caption, _panel!.transform, top, top, new Vector2(x, -y), width, 34f).GetComponent<Button>();
            button.onClick.AddListener(click);
            return button;
        }
        _header = Label(0, 36, 560, 42, 22, gui.ValheimOrange);
        _status = Label(0, 406, 550, 50, 16, gui.ValheimYellow);
        Lines.Clear();
        for (int i = 0; i < Rows; ++i)
        {
            int index = i;
            float y = 82 + i * 40;
            var icon = new GameObject("Item", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            icon.transform.SetParent(_panel!.transform, false);
            icon.rectTransform.anchorMin = icon.rectTransform.anchorMax = top;
            icon.rectTransform.anchoredPosition = new Vector2(-244f, -y);
            icon.rectTransform.sizeDelta = new Vector2(36, 36);
            icon.preserveAspect = true;
            icon.raycastTarget = false;
            var item = Label(-29, y, 370, 36, 17, Color.white);
            item.alignment = TextAnchor.MiddleLeft;
            Lines.Add((icon, item, ButtonAt(TextFor("hs_trade_collect"), 217, y, 110, () => Submit(index))));
        }
        ButtonAt(TextFor("hs_common_back"), -214, 459, 124, Back);
        _preview = ButtonAt(TextFor("hs_trade_preview"), -42, 459, 148, Preview);
        _previous = ButtonAt("<", -90, 459, 56, () => { _offset -= Rows; Draw(); });
        _next = ButtonAt(">", -16, 459, 56, () => { _offset += Rows; Draw(); });
        _action = ButtonAt("", 175, 459, 206, () => Submit(-1));
    }

    private static void Draw()
    {
        _header.text = Payout ? TextFor("hs_trade_proceeds") : HomesteadLocalization.Format("hs_trade_buy", _name);
        _action.GetComponentInChildren<Text>().text = TextFor(Payout ? "hs_trade_collect_all" : "hs_trade_confirm");
        _preview.gameObject.SetActive(!Payout);
        _previous.gameObject.SetActive(_offset > 0);
        _next.gameObject.SetActive(_offset + Rows < _items.Count);
        bool canSubmit = _items.Count > 0;
        for (int i = 0; i < Rows; i++)
        {
            var line = Lines[i];
            bool visible = _offset + i < _items.Count;
            line.Icon.gameObject.SetActive(visible);
            line.Item.gameObject.SetActive(visible);
            line.Collect.gameObject.SetActive(visible && Payout);
            if (!visible) continue;
            Price item = _items[_offset + i];
            line.Icon.sprite = ZoneBlueprintStorePriceIconStrip.GetItemIcon(item);
            string label = Localization.instance.Localize(item.DisplayName);
            int owned = Payout ? 0 : ZoneBlueprintStoreTrade.Available(Player.m_localPlayer.GetInventory(), item);
            line.Item.text = Payout ? $"{label}  × {item.Amount}" : $"{label}     {owned} / {item.Amount}";
            bool enough = Payout || owned >= item.Amount;
            line.Item.color = enough ? Color.white : new Color(1f, .48f, .38f);
            canSubmit &= enough;
        }
        _action.interactable = canSubmit;
        Status(TextFor(Payout ? (_items.Count == 0 ? "hs_store_no_balance_withdraw" : "hs_trade_remainder")
            : canSubmit ? "hs_trade_inventory" : "hs_trade_missing"));
    }

    private static void Submit(int index)
    {
        if (!_blocked || ZoneBlueprintStoreTrade.Busy || _items.Count == 0) return;
        Status(TextFor("hs_trade_pending"));
        ZoneBlueprintStoreTrade.Exchange(_listing, _offer, index < 0 ? _items : [_items[_offset + index]]);
    }

    private static void Preview()
    {
        if (ZoneBlueprintStoreTrade.Busy) return;
        Close();
        if (_offer.Length == 0) ZoneBlueprintStore.RequestPreview(_listing);
        else ZoneBlueprintStore.RequestPreviewOffer(_listing, _offer);
    }

    internal static void ReturnFromPreview()
    {
        if (_listing.Length != 0) Show();
        else ZoneBlueprintStore.Open();
    }

    internal static void Completed(string message)
    {
        if (message.Length == 0) return;
        ZoneBlueprintStoreVisuals.Message(message, MessageHud.MessageType.TopLeft);
        if (!_blocked) return;
        if (Payout) ZoneBlueprintStoreTrade.RequestBalance();
        else Back();
    }

    internal static void Status(string message)
    {
        if (_blocked && _status) _status.text = message;
        else ZoneBlueprintStoreVisuals.Message(message, MessageHud.MessageType.Center);
    }

    internal static void Update()
    {
        if (!ZoneBlueprintStorePanelRuntime.BeginUpdate(_panel, ZoneBlueprintStorePanelKind.Form, _blocked,
            blocked => ZoneBlueprintStorePanelRuntime.SetInputBlocked(ref _blocked, blocked))) return;
        if (!GeneralConfig.CanUseTab) { Close(); return; }
        if (_opened != Time.frameCount && (Input.GetKeyDown(KeyCode.Escape) || BlueprintConfig.IsStoreBackHotkeyDown())) Back();
    }

    private static void Back()
    {
        Close();
        if (_offer.Length > 0) ZoneBlueprintStoreOffersUi.Open(_listing, _name);
        else ZoneBlueprintStore.Open();
    }

    internal static void Close()
    {
        ZoneBlueprintStorePanelLayout.CaptureAndFlush(_panel, ZoneBlueprintStorePanelKind.Form);
        if (_panel) _panel!.SetActive(false);
        ZoneBlueprintStorePanelRuntime.SetInputBlocked(ref _blocked, false);
    }
}
