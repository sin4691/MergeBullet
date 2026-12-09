using System.Collections.Generic;
using MergeBullet.Components;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UIElements;

namespace MergeBullet.UI
{
    /// <summary>
    /// 던전 지갑(코인·열쇠 수)과 받침대 물건 아래 라벨 (아이템 이름, 상점 물건이면 가격).
    /// 가격 라벨은 물건 수만큼 만들어 두고 매 프레임 물건의 화면 위치로 옮긴다 (카메라가 방 사이를 미끄러질 때도 붙어 다니게).
    /// DungeonState·DungeonPickup은 메인 스레드 시스템만 쓰므로 잡을 기다리지 않고 읽는다.
    /// </summary>
    public class DungeonShopHud
    {
        // 물건 중심에서 이만큼 아래(월드 단위)에 가격
        const float LabelOffset = 0.9f;

        readonly VisualElement _wallet;
        readonly Label _coinCount;
        readonly Label _keyCount;
        readonly VisualElement _priceLayer;
        readonly List<Label> _labels = new List<Label>();
        int _shownCoins = -1, _shownKeys = -1;
        bool _walletVisible;
        // 아이템을 주우면 화면 가운데 아래에 이름·효과를 잠깐 띄운다
        const float ToastSeconds = 3f;
        readonly Label _toast;
        uint _shownItems;
        float _toastUntil;

        public DungeonShopHud(VisualElement root)
        {
            _wallet = root.Q("wallet");
            _coinCount = root.Q<Label>("coin-count");
            _keyCount = root.Q<Label>("key-count");
            _priceLayer = root.Q("price-layer");
            _toast = root.Q<Label>("item-toast");
            _toast.style.display = DisplayStyle.None;
        }

        // 새로 생긴 아이템 비트가 있으면 알림. 판을 다시 시작해 비트가 줄면 조용히 따라간다
        void ShowNewItems(uint owned)
        {
            uint added = owned & ~_shownItems;
            _shownItems = owned;
            if (added != 0)
            {
                int index = 0;
                while ((added & (1u << index)) == 0) index++;
                var type = (DungeonItemType)index;
                _toast.text = $"{ItemText.Name(type)}\n<size=22>{ItemText.Description(type)}</size>";
                _toast.style.display = DisplayStyle.Flex;
                _toastUntil = Time.unscaledTime + ToastSeconds;
            }
            else if (_toastUntil > 0f && Time.unscaledTime > _toastUntil)
            {
                _toast.style.display = DisplayStyle.None;
                _toastUntil = 0f;
            }
        }

        public void Hide()
        {
            if (_walletVisible)
            {
                _wallet.style.display = DisplayStyle.None;
                _walletVisible = false;
            }
            SetLabelCount(0);
            _toast.style.display = DisplayStyle.None;
        }

        public void Show(in DungeonState dungeon, EntityQuery pickups, uint ownedItems)
        {
            if (!_walletVisible)
            {
                _wallet.style.display = DisplayStyle.Flex;
                _walletVisible = true;
            }
            if (dungeon.Coins != _shownCoins)
            {
                _shownCoins = dungeon.Coins;
                _coinCount.text = dungeon.Coins.ToString();
            }
            if (dungeon.Keys != _shownKeys)
            {
                _shownKeys = dungeon.Keys;
                _keyCount.text = dungeon.Keys.ToString();
            }

            ShowNewItems(ownedItems);

            Camera cam = Camera.main;
            if (cam == null || _priceLayer.panel == null)
            {
                SetLabelCount(0);
                return;
            }

            using NativeArray<DungeonPickup> items = pickups.ToComponentDataArray<DungeonPickup>(Allocator.Temp);
            int shown = 0;
            for (int i = 0; i < items.Length; i++)
            {
                bool isItem = items[i].Type == DungeonPickupType.Item;
                if (items[i].Price <= 0 && !isItem) continue;
                if (shown >= _labels.Count) SetLabelCount(shown + 1);
                Label label = _labels[shown++];
                // 아이템은 이름(작게) 아래에 가격. 이름은 줍기 전에 무엇인지 보고 고를 수 있게
                string price = items[i].Price > 0 ? items[i].Price.ToString() : "";
                label.text = isItem
                    ? $"<size=18><color=#E8E8F0>{ItemText.Name(items[i].Item)}</color></size>" + (price.Length > 0 ? "\n" + price : "")
                    : price;
                label.EnableInClassList("price-label--short", items[i].Price > 0 && dungeon.Coins < items[i].Price);

                var world = new Vector3(items[i].Position.x, items[i].Position.y - LabelOffset, 0f);
                Vector2 onPanel = RuntimePanelUtils.CameraTransformWorldToPanel(_priceLayer.panel, world, cam);
                Vector2 local = onPanel - _priceLayer.worldBound.position;
                label.style.left = local.x;
                label.style.top = local.y;
            }
            SetLabelCount(shown);
        }

        void SetLabelCount(int count)
        {
            while (_labels.Count < count)
            {
                var label = new Label { pickingMode = PickingMode.Ignore };
                label.AddToClassList("price-label");
                _priceLayer.Add(label);
                _labels.Add(label);
            }
            while (_labels.Count > count)
            {
                _labels[_labels.Count - 1].RemoveFromHierarchy();
                _labels.RemoveAt(_labels.Count - 1);
            }
        }
    }
}
