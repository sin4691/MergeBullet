using MergeBullet.Components;
using Unity.Entities;
using Unity.Mathematics;

namespace MergeBullet.Systems
{
    /// <summary>
    /// 던전 격자 계산 모음. 방 번호 찾기, 문 상자 위치, 충돌용 벽 목록(WallBox) 만들기.
    /// 방 쪽 번호: 0 왼쪽, 1 오른쪽, 2 아래, 3 위 (DungeonRoom.Doors의 비트 1·2·4·8과 같은 순서).
    /// </summary>
    public static class DungeonLayout
    {
        // 문·구멍·줍는 것 색 (모두 같은 1x1 큐브 프리팹을 색만 바꿔 쓴다)
        public static readonly float4 DoorColor = new float4(0.6f, 0.45f, 0.3f, 1f);
        public static readonly float4 BossDoorColor = new float4(0.85f, 0.15f, 0.2f, 1f);
        public static readonly float4 TreasureDoorColor = new float4(1f, 0.8f, 0.2f, 1f);
        public static readonly float4 HatchColor = new float4(0.45f, 0.3f, 0.75f, 1f);
        public static readonly float4 HeartColor = new float4(1f, 0.25f, 0.35f, 1f);
        public static readonly float4 CoinColor = new float4(1f, 0.62f, 0.1f, 1f);
        public static readonly float4 KeyColor = new float4(0.7f, 0.85f, 1f, 1f);
        public static readonly float4 TelegraphColor = new float4(0.95f, 0.15f, 0.2f, 1f);
        public static readonly float4 ItemColor = new float4(1f, 0.85f, 0.3f, 1f);
        // 열린 문은 지나가는 방향으로 얇은 문턱만 그린다 (방 종류를 색으로 알려 주려고 열려 있어도 보인다)
        const float OpenDoorThickness = 0.15f;

        /// <summary>문 그림 크기. 닫힘 = 문 상자 전체, 열림 = 두 방 경계의 얇은 문턱.</summary>
        public static float4x4 DoorScale(float2 halfSize, bool closed)
        {
            float2 size = halfSize * 2f;
            if (!closed)
            {
                // 문 상자의 짧은 쪽이 지나가는 방향
                if (halfSize.x < halfSize.y) size.x = OpenDoorThickness;
                else size.y = OpenDoorThickness;
            }
            return float4x4.Scale(size.x, size.y, 1f);
        }

        public static float4 DoorColorFor(DungeonRoomType a, DungeonRoomType b)
        {
            if (a == DungeonRoomType.Boss || b == DungeonRoomType.Boss) return BossDoorColor;
            if (a == DungeonRoomType.Treasure || b == DungeonRoomType.Treasure) return TreasureDoorColor;
            if (a == DungeonRoomType.Shop || b == DungeonRoomType.Shop) return KeyColor;
            return DoorColor;
        }

        public static float PickupSize(DungeonPickupType type)
        {
            switch (type)
            {
                case DungeonPickupType.Item: return 1f;
                case DungeonPickupType.Coin: return 0.4f;
                default: return 0.6f;
            }
        }

        public static float4 PickupColor(DungeonPickupType type)
        {
            switch (type)
            {
                case DungeonPickupType.Item: return ItemColor;
                case DungeonPickupType.Coin: return CoinColor;
                case DungeonPickupType.Key: return KeyColor;
                default: return HeartColor;
            }
        }

        /// <summary>아이템마다 다른 색 (받침대 위 마름모). 증강 상자는 예전 아이템과 같은 금색.</summary>
        public static float4 ItemColorOf(DungeonItemType item)
        {
            switch (item)
            {
                case DungeonItemType.SpareHeart: return new float4(1f, 0.35f, 0.45f, 1f);
                case DungeonItemType.LightBoots: return new float4(0.45f, 0.95f, 0.6f, 1f);
                case DungeonItemType.TriggerSpring: return new float4(1f, 0.55f, 0.2f, 1f);
                case DungeonItemType.Whetstone: return new float4(0.75f, 0.75f, 0.8f, 1f);
                case DungeonItemType.SpeedCoil: return new float4(0.3f, 0.8f, 1f, 1f);
                case DungeonItemType.MagnetRing: return new float4(0.95f, 0.3f, 0.3f, 1f);
                case DungeonItemType.Hourglass: return new float4(0.95f, 0.85f, 0.55f, 1f);
                case DungeonItemType.ShockCore: return new float4(0.7f, 0.4f, 1f, 1f);
                case DungeonItemType.IronSkin: return new float4(0.5f, 0.55f, 0.65f, 1f);
                case DungeonItemType.LuckyCoin: return new float4(0.4f, 1f, 0.3f, 1f);
                case DungeonItemType.ShadowStep: return new float4(0.35f, 0.3f, 0.5f, 1f);
                default: return ItemColor;
            }
        }

        /// <summary>
        /// 받침대에 놓을 아이템 하나를 뽑는다. 이미 가진 것(owned)과 이번 층에 이미 놓은 것(placed)은 빼고,
        /// 증강 상자는 언제나 후보에 남는다 (아이템을 다 모아도 받침대가 비지 않게).
        /// </summary>
        public static DungeonItemType PickItem(ref Random random, uint owned, uint placed)
        {
            uint taken = owned | placed;
            int count = 0;
            for (int i = 1; i < (int)DungeonItemType.Count; i++)
                if ((taken & (1u << i)) == 0) count++;
            // 증강 상자는 남은 아이템 하나 몫의 확률 (아이템이 다 떨어지면 늘 상자)
            int roll = random.NextInt(count + 1);
            if (roll == count) return DungeonItemType.AugmentBox;
            for (int i = 1; i < (int)DungeonItemType.Count; i++)
            {
                if ((taken & (1u << i)) != 0) continue;
                if (roll-- == 0) return (DungeonItemType)i;
            }
            return DungeonItemType.AugmentBox;
        }

        /// <summary>방 안 장애물 배치 수. 0번은 빈 방.</summary>
        public const int ObstacleLayoutCount = 6;

        /// <summary>
        /// 장애물 배치 하나를 방 중심 기준 사분면 하나로 돌려준다 (네 사분면에 거울처럼 놓는다).
        /// 모든 배치는 문에서 가운데로 가는 십자 통로(|x| ≤ 1.6 또는 |y| ≤ 1.6)를 비워 둬서 어느 문으로든 지나갈 수 있다.
        /// </summary>
        public static bool ObstacleLayout(int layout, out float2 offset, out float2 halfSize)
        {
            switch (layout)
            {
                case 1: offset = new float2(6f, 3.5f); halfSize = new float2(1f, 1f); return true;       // 기둥 넷
                case 2: offset = new float2(6f, 3.5f); halfSize = new float2(2.5f, 0.5f); return true;   // 가로 막대
                case 3: offset = new float2(8.5f, 4.25f); halfSize = new float2(1.5f, 1f); return true;  // 구석 덩어리
                case 4: offset = new float2(5f, 3.5f); halfSize = new float2(0.5f, 1.5f); return true;   // 세로 막대
                case 5: offset = new float2(3.5f, 3f); halfSize = new float2(0.75f, 0.75f); return true; // 가운데를 두른 작은 돌
                default: offset = float2.zero; halfSize = float2.zero; return false;
            }
        }

        public static int2 Direction(int side)
        {
            switch (side)
            {
                case 0: return new int2(-1, 0);
                case 1: return new int2(1, 0);
                case 2: return new int2(0, -1);
                default: return new int2(0, 1);
            }
        }

        public static byte Bit(int side) => (byte)(1 << side);

        /// <summary>시작 방이 원점이라 위치를 방 간격으로 나눠 반올림하면 칸이 나온다.</summary>
        public static int2 CellOf(float2 position, float2 pitch) => (int2)math.round(position / pitch);

        /// <summary>방은 수십 개뿐이라 훑어서 찾는다. 없으면 -1.</summary>
        public static int IndexOf(DynamicBuffer<DungeonRoom> rooms, int2 cell)
        {
            for (int i = 0; i < rooms.Length; i++)
                if (math.all(rooms[i].Cell == cell)) return i;
            return -1;
        }

        /// <summary>
        /// 방 중심에서 side 쪽 문 상자. 옆방과 벽이 맞붙어 있으니 문은 두 방의 벽 두께(2 × WallThickness)를 한 번에 막는다.
        /// </summary>
        public static void DoorBox(in DungeonSettings settings, float2 roomCenter, int side, out float2 center, out float2 halfSize)
        {
            float2 half = settings.RoomSize * 0.5f;
            float t = settings.WallThickness;
            float door = settings.DoorWidth * 0.5f;
            int2 direction = Direction(side);
            center = roomCenter + (float2)direction * (half + t);
            halfSize = direction.x != 0 ? new float2(t, door) : new float2(door, t);
        }

        /// <summary>
        /// 충돌용 벽 목록 = 늘 서 있는 벽 + (전투 중이면) 그 방의 문들. 총알·플레이어·적은 이 목록 하나만 본다.
        /// </summary>
        /// <summary>
        /// 충돌용 벽 목록 = 늘 서 있는 벽 + 전투 중인 방(activeRoom, 없으면 -1)의 문 + 열쇠로 잠긴 방(상점)의 문.
        /// </summary>
        public static void RebuildWallBoxes(DynamicBuffer<WallBox> boxes, DynamicBuffer<DungeonWall> walls,
            in DungeonSettings settings, DynamicBuffer<DungeonRoom> rooms, int activeRoom)
        {
            boxes.Clear();
            for (int i = 0; i < walls.Length; i++)
                boxes.Add(new WallBox { Center = walls[i].Center, HalfSize = walls[i].HalfSize, Gate = -1 });
            for (int i = 0; i < rooms.Length; i++)
                if (i == activeRoom || rooms[i].KeyLocked) AddDoorBoxes(boxes, settings, rooms[i]);
        }

        static void AddDoorBoxes(DynamicBuffer<WallBox> boxes, in DungeonSettings settings, in DungeonRoom room)
        {
            for (int side = 0; side < 4; side++)
            {
                if ((room.Doors & Bit(side)) == 0) continue;
                DoorBox(settings, room.Center, side, out float2 center, out float2 halfSize);
                boxes.Add(new WallBox { Center = center, HalfSize = halfSize, Gate = -1 });
            }
        }
    }
}
