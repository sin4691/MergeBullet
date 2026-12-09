using MergeBullet.Components;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.UIElements;

namespace MergeBullet.UI
{
    /// <summary>
    /// HUD 오른쪽 위 던전 미니맵. 들어간 방은 칠하고, 그 옆방은 흐리게 (있다는 것만 안다). 지금 방은 흰색.
    /// 보스·보물·상점 방은 보이는 순간 테두리 색으로 알려 준다. 방 상태가 바뀔 때만 칸을 다시 만든다.
    /// 방 정보(DungeonRoom)는 메인 스레드 시스템만 쓰므로 잡을 기다리지 않고 읽는다.
    /// </summary>
    public class DungeonMinimap
    {
        const float CellWidth = 22f;
        const float CellHeight = 13f;
        const float Gap = 3f;
        const float Padding = 6f;

        readonly VisualElement _root;
        int _shownSignature = int.MinValue;

        public DungeonMinimap(VisualElement root)
        {
            _root = root;
        }

        public void Invalidate() => _shownSignature = int.MinValue;

        public void Hide()
        {
            if (_shownSignature == -1) return;
            _shownSignature = -1;
            _root.style.display = DisplayStyle.None;
        }

        public void Show(DynamicBuffer<DungeonRoom> rooms, in DungeonState dungeon)
        {
            int signature = Signature(rooms, dungeon);
            if (signature == _shownSignature) return;
            _shownSignature = signature;

            _root.Clear();
            _root.style.display = DisplayStyle.Flex;

            // 보이는 칸(들어간 방 + 그 옆방)의 범위로 크기를 정한다
            int2 min = new int2(int.MaxValue), max = new int2(int.MinValue);
            for (int i = 0; i < rooms.Length; i++)
            {
                if (!IsShown(rooms, i)) continue;
                min = math.min(min, rooms[i].Cell);
                max = math.max(max, rooms[i].Cell);
            }
            if (min.x > max.x) return;

            int2 span = max - min + 1;
            _root.style.width = span.x * (CellWidth + Gap) - Gap + Padding * 2f;
            _root.style.height = span.y * (CellHeight + Gap) - Gap + Padding * 2f;

            for (int i = 0; i < rooms.Length; i++)
            {
                if (!IsShown(rooms, i)) continue;
                DungeonRoom room = rooms[i];
                var cell = new VisualElement { pickingMode = PickingMode.Ignore };
                cell.AddToClassList("minimap-cell");
                cell.AddToClassList(i == dungeon.CurrentRoom ? "minimap-cell--current"
                    : room.Visited ? "minimap-cell--visited" : "minimap-cell--seen");
                if (room.Type == DungeonRoomType.Boss) cell.AddToClassList("minimap-cell--boss");
                else if (room.Type == DungeonRoomType.Treasure) cell.AddToClassList("minimap-cell--treasure");
                else if (room.Type == DungeonRoomType.Shop) cell.AddToClassList("minimap-cell--shop");

                // 화면은 위가 +y가 아니라 아래로 늘어나므로 y를 뒤집는다
                cell.style.left = Padding + (room.Cell.x - min.x) * (CellWidth + Gap);
                cell.style.top = Padding + (max.y - room.Cell.y) * (CellHeight + Gap);
                cell.style.width = CellWidth;
                cell.style.height = CellHeight;
                _root.Add(cell);
            }
        }

        // 들어간 방, 또는 들어간 방과 문으로 이어진 방
        static bool IsShown(DynamicBuffer<DungeonRoom> rooms, int index)
        {
            if (rooms[index].Visited) return true;
            for (int i = 0; i < rooms.Length; i++)
            {
                if (!rooms[i].Visited) continue;
                int2 d = math.abs(rooms[i].Cell - rooms[index].Cell);
                if (d.x + d.y == 1) return true; // 나무 모양 배치라 맞붙은 방은 항상 문으로 이어져 있다
            }
            return false;
        }

        // 층·지금 방·들어간 방이 바뀌면 다시 그린다
        static int Signature(DynamicBuffer<DungeonRoom> rooms, in DungeonState dungeon)
        {
            int hash = dungeon.Floor * 7919 + dungeon.CurrentRoom * 104729 + rooms.Length;
            for (int i = 0; i < rooms.Length; i++)
                if (rooms[i].Visited) hash = unchecked(hash * 31 + i + 1);
            return hash;
        }
    }
}
