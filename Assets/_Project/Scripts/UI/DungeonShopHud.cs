using System.Collections.Generic;
using MergeBullet.Components;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UIElements;

namespace MergeBullet.UI
{
    /// <summary>
    /// 던전 지갑(코인·열쇠 수)과 상점 물건 아래 가격 라벨.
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

        public DungeonShopHud(VisualElement root)
        {
            _wallet = root.Q("wallet");
            _coinCount = root.Q<Label>("coin-count");
            _keyCount = root.Q<Label>("key-count");
            _priceLayer = root.Q("price-layer");
        }

        public void Hide()
        {
            if (_walletVisible)
            {
                _wallet.style.display = DisplayStyle.None;
                _walletVisible = false;
            }
            SetLabelCount(0);
        }

        public void Show(in DungeonState dungeon, EntityQuery pickups)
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
                if (items[i].Price <= 0) continue;
                if (shown >= _labels.Count) SetLabelCount(shown + 1);
                Label label = _labels[shown++];
                label.text = items[i].Price.ToString();
                label.EnableInClassList("price-label--short", dungeon.Coins < items[i].Price);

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
