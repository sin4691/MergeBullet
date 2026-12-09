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
        public static void RebuildWallBoxes(DynamicBuffer<WallBox> boxes, DynamicBuffer<DungeonWall> walls,
            in DungeonSettings settings, bool locked, in DungeonRoom lockedRoom)
        {
            boxes.Clear();
            for (int i = 0; i < walls.Length; i++)
                boxes.Add(new WallBox { Center = walls[i].Center, HalfSize = walls[i].HalfSize, Gate = -1 });
            if (!locked) return;

            for (int side = 0; side < 4; side++)
            {
                if ((lockedRoom.Doors & Bit(side)) == 0) continue;
                DoorBox(settings, lockedRoom.Center, side, out float2 center, out float2 halfSize);
                boxes.Add(new WallBox { Center = center, HalfSize = halfSize, Gate = -1 });
            }
        }
    }
}
