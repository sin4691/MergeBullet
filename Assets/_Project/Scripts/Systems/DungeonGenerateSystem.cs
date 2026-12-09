using MergeBullet.Components;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;

namespace MergeBullet.Systems
{
    /// <summary>
    /// 층 하나를 만든다 (처음·재시작·다음 층일 때만, 프레임 맨 앞에서).
    /// 1) 격자 위에 방을 퍼뜨린다: 시작 방(원점)에서 너비 우선으로 옆 칸을 붙이되, 이미 다른 방과 닿는 칸은 건너뛰어
    ///    방들이 나무 모양(고리 없음)으로 갈라지게 한다 → 막다른 방이 생기고, 시작에서 가장 먼 막다른 방이 보스 방,
    ///    나머지 막다른 방 중 하나가 보물 방, 또 하나가 상점(열쇠로 연다)
    /// 2) 방마다 바닥과 네 벽을 깐다. 옆방이 있는 쪽 벽은 가운데를 비워 문 자리를 둔다
    /// 3) 늘 서 있는 벽 목록(DungeonWall)과 바깥 경계(ArenaBounds)를 정하고, 충돌용 WallBox를 다시 만든다
    /// 구조 변경(엔티티 수백 개 생성·삭제)이 몰려 있지만 층마다 한 번이라 메인 스레드에서 바로 한다.
    /// 판마다 다른 배치를 위해 시계(Environment.TickCount)를 읽어서 Burst를 쓰지 않는다.
    /// </summary>
    [UpdateInGroup(typeof(SimulationSystemGroup), OrderFirst = true)]
    [UpdateAfter(typeof(GameFlowSystem))]
    public partial struct DungeonGenerateSystem : ISystem
    {
        // 레이아웃이 조건(방 수·막다른 방 3개)을 못 채우면 다시 뽑는 최대 횟수
        const int MaxAttempts = 200;
        // 이웃 칸을 붙일 확률. 낮을수록 길쭉하게 뻗는다
        const float GrowChance = 0.5f;
        const float FloorDepth = 0.5f; // 총알·적(z = 0) 뒤

        EntityQuery _pieceQuery;
        EntityQuery _bulletQuery;
        EntityQuery _enemyQuery;
        EntityQuery _explosionQuery;
        EntityQuery _gemQuery;
        EntityQuery _shockwaveQuery;

        public void OnCreate(ref SystemState state)
        {
            _pieceQuery = SystemAPI.QueryBuilder().WithAll<DungeonPiece>().WithOptions(EntityQueryOptions.IncludeDisabledEntities).Build();
            _bulletQuery = SystemAPI.QueryBuilder().WithAll<Bullet>().Build();
            _enemyQuery = SystemAPI.QueryBuilder().WithAll<Enemy>().Build();
            _explosionQuery = SystemAPI.QueryBuilder().WithAll<Explosion>().Build();
            _gemQuery = SystemAPI.QueryBuilder().WithAll<XpGem>().Build();
            _shockwaveQuery = SystemAPI.QueryBuilder().WithAll<Shockwave>().Build();
            state.RequireForUpdate<DungeonSettings>();
            state.RequireForUpdate<DungeonState>();
            state.RequireForUpdate<ArenaBounds>();
            state.RequireForUpdate<WallBox>();
        }

        public void OnUpdate(ref SystemState state)
        {
            DungeonState dungeon = SystemAPI.GetSingleton<DungeonState>();
            if (!dungeon.Regenerate) return;

            DungeonSettings settings = SystemAPI.GetSingleton<DungeonSettings>();
            if (dungeon.ResetActors) ResetActors(ref state);

            uint seed = settings.Seed != 0
                ? settings.Seed + (uint)dungeon.Floor * 7919u
                : (uint)System.Environment.TickCount ^ ((uint)dungeon.Floor * 2654435761u);
            var random = Random.CreateFromIndex(seed);

            state.EntityManager.DestroyEntity(_pieceQuery);

            int target = random.NextInt(settings.MinRooms, settings.MaxRooms + 1) + settings.RoomsPerFloor * (dungeon.Floor - 1);
            var cells = new NativeList<int2>(Allocator.Temp);
            var depths = new NativeList<int>(Allocator.Temp);
            BuildLayout(ref random, target, cells, depths);

            // 방 버퍼 채우기 (시작 방이 0번)
            Entity dungeonEntity = SystemAPI.GetSingletonEntity<DungeonState>();
            DynamicBuffer<DungeonRoom> rooms = state.EntityManager.GetBuffer<DungeonRoom>(dungeonEntity);
            rooms.Clear();
            float2 pitch = settings.Pitch;
            for (int i = 0; i < cells.Length; i++)
            {
                byte doors = 0;
                for (int side = 0; side < 4; side++)
                    if (Contains(cells, cells[i] + DungeonLayout.Direction(side))) doors |= DungeonLayout.Bit(side);
                rooms.Add(new DungeonRoom
                {
                    Cell = cells[i],
                    Center = (float2)cells[i] * pitch,
                    Type = i == 0 ? DungeonRoomType.Start : DungeonRoomType.Normal,
                    Doors = doors,
                    Cleared = i == 0,
                    Visited = i == 0,
                });
            }
            AssignSpecialRooms(rooms, depths, ref random);

            // 그림과 늘 서 있는 벽. 엔티티 생성이 버퍼 포인터를 무효로 만들 수 있어서 방 정보는 복사해 두고 쓴다
            NativeArray<DungeonRoom> roomCopy = rooms.ToNativeArray(Allocator.Temp);
            var walls = new NativeList<DungeonWall>(Allocator.Temp);
            // 받침대 아이템: 이미 가진 것과 이번 층에 이미 놓은 것은 다시 나오지 않는다
            uint ownedItems = SystemAPI.TryGetSingleton(out PlayerItems playerItems) ? playerItems.Owned : 0u;
            uint placedItems = 0u;
            for (int i = 0; i < roomCopy.Length; i++)
                BuildRoom(ref state, settings, roomCopy, i, walls, ref random, ownedItems, ref placedItems);

            DynamicBuffer<DungeonWall> wallBuffer = state.EntityManager.GetBuffer<DungeonWall>(dungeonEntity);
            wallBuffer.Clear();
            wallBuffer.AddRange(walls.AsArray());

            // 바깥 경계 = 모든 방을 감싸는 사각형 (플레이어·적·총알이 이 밖으로는 절대 못 나간다)
            float2 min = float2.zero, max = float2.zero;
            for (int i = 0; i < roomCopy.Length; i++)
            {
                min = math.min(min, roomCopy[i].Center - pitch * 0.5f);
                max = math.max(max, roomCopy[i].Center + pitch * 0.5f);
            }
            SystemAPI.SetSingleton(new ArenaBounds { Center = (min + max) * 0.5f, HalfSize = (max - min) * 0.5f });

            rooms = state.EntityManager.GetBuffer<DungeonRoom>(dungeonEntity); // 엔티티를 만든 뒤라 다시 얻는다
            wallBuffer = state.EntityManager.GetBuffer<DungeonWall>(dungeonEntity);
            DungeonLayout.RebuildWallBoxes(SystemAPI.GetSingletonBuffer<WallBox>(), wallBuffer, settings, rooms, -1);

            int clearable = 0;
            for (int i = 0; i < roomCopy.Length; i++)
                if (roomCopy[i].Type != DungeonRoomType.Start && roomCopy[i].Type != DungeonRoomType.Shop) clearable++;

            SystemAPI.SetSingleton(new DungeonState
            {
                // 코인·열쇠는 층을 넘어 이어진다 (판을 다시 시작하면 GameFlowSystem이 DungeonState를 통째로 새로 만든다)
                Coins = dungeon.Coins,
                Keys = dungeon.Keys,
                ClearableRooms = clearable,
                Floor = dungeon.Floor,
                CurrentRoom = 0,
                CurrentRoomCenter = float2.zero,
                ActiveRoom = -1,
                RoomCount = roomCopy.Length,
                Random = random,
            });
        }

        /// <summary>
        /// 시작 칸에서 너비 우선으로 퍼진다. 새 칸은 부모 하나와만 닿아야 해서(이웃이 둘 이상이면 건너뜀) 고리가 생기지 않고,
        /// 그래서 depth(시작에서 문 몇 개 거리)가 곧 최단 거리다. 막다른 방이 3개 이상 나올 때까지 다시 뽑는다.
        /// </summary>
        static void BuildLayout(ref Random random, int target, NativeList<int2> cells, NativeList<int> depths)
        {
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                cells.Clear();
                depths.Clear();
                cells.Add(int2.zero);
                depths.Add(0);
                for (int i = 0; i < cells.Length && cells.Length < target; i++)
                {
                    int offset = random.NextInt(4);
                    for (int k = 0; k < 4 && cells.Length < target; k++)
                    {
                        int2 next = cells[i] + DungeonLayout.Direction((k + offset) & 3);
                        if (Contains(cells, next) || NeighborCount(cells, next) > 1) continue;
                        if (random.NextFloat() > GrowChance) continue;
                        cells.Add(next);
                        depths.Add(depths[i] + 1);
                    }
                }
                // 보스·보물·상점 = 막다른 방 3개
                if (cells.Length >= target && CountDeadEnds(cells) >= 3) return;
            }
            // 여기까지 오는 일은 거의 없지만, 와도 마지막 배치(방 1개 이상)로 진행한다
        }

        // 보스 방: 시작에서 가장 먼 막다른 방. 보물 방·상점: 남은 막다른 방 중 하나씩
        static void AssignSpecialRooms(DynamicBuffer<DungeonRoom> rooms, NativeList<int> depths, ref Random random)
        {
            int boss = -1;
            var deadEnds = new NativeList<int>(Allocator.Temp);
            for (int i = 1; i < rooms.Length; i++)
            {
                if (math.countbits((int)rooms[i].Doors) != 1) continue;
                deadEnds.Add(i);
                if (boss < 0 || depths[i] > depths[boss]) boss = i;
            }
            if (boss < 0 && rooms.Length > 1) boss = rooms.Length - 1;
            if (boss > 0)
            {
                DungeonRoom room = rooms[boss];
                room.Type = DungeonRoomType.Boss;
                rooms[boss] = room;
            }

            for (int i = deadEnds.Length - 1; i >= 0; i--)
                if (deadEnds[i] == boss) deadEnds.RemoveAtSwapBack(i);
            if (deadEnds.Length == 0) return;
            int pick = random.NextInt(deadEnds.Length);
            int treasure = deadEnds[pick];
            deadEnds.RemoveAtSwapBack(pick);
            DungeonRoom treasureRoom = rooms[treasure];
            treasureRoom.Type = DungeonRoomType.Treasure;
            rooms[treasure] = treasureRoom;

            if (deadEnds.Length == 0) return;
            int shop = deadEnds[random.NextInt(deadEnds.Length)];
            DungeonRoom shopRoom = rooms[shop];
            shopRoom.Type = DungeonRoomType.Shop;
            shopRoom.KeyLocked = true;
            shopRoom.Cleared = true; // 싸움이 없는 방
            rooms[shop] = shopRoom;
        }

        /// <summary>
        /// 방 하나의 바닥·벽·문. 왼쪽·오른쪽 벽은 모서리까지 길게, 아래·위 벽은 그 사이만. 옆방이 있는 쪽은 가운데 DoorWidth를 비운다.
        /// 문 그림은 두 방이 같이 쓰므로 오른쪽·위쪽 이웃과의 문만 만든다 (중복 방지). 처음엔 열려 있어서 얇은 문턱으로만 그린다.
        /// </summary>
        void BuildRoom(ref SystemState state, in DungeonSettings settings, NativeArray<DungeonRoom> rooms, int index,
            NativeList<DungeonWall> walls, ref Random random, uint ownedItems, ref uint placedItems)
        {
            DungeonRoom room = rooms[index];
            float2 c = room.Center;
            float2 h = settings.RoomSize * 0.5f;
            float t = settings.WallThickness;
            float door = settings.DoorWidth * 0.5f;

            SpawnPiece(ref state, settings.FloorPrefab, c, settings.Pitch, FloorDepth);

            for (int side = 0; side < 2; side++)
            {
                float s = side == 0 ? -1f : 1f;
                bool hasDoor = (room.Doors & DungeonLayout.Bit(side)) != 0;
                float x0 = c.x + s * h.x, x1 = c.x + s * (h.x + t);
                float y0 = c.y - h.y - t, y1 = c.y + h.y + t;
                if (hasDoor)
                {
                    Wall(ref state, settings, walls, x0, x1, y0, c.y - door);
                    Wall(ref state, settings, walls, x0, x1, c.y + door, y1);
                }
                else Wall(ref state, settings, walls, x0, x1, y0, y1);
            }
            for (int side = 2; side < 4; side++)
            {
                float s = side == 2 ? -1f : 1f;
                bool hasDoor = (room.Doors & DungeonLayout.Bit(side)) != 0;
                float y0 = c.y + s * h.y, y1 = c.y + s * (h.y + t);
                float x0 = c.x - h.x, x1 = c.x + h.x;
                if (hasDoor)
                {
                    Wall(ref state, settings, walls, x0, c.x - door, y0, y1);
                    Wall(ref state, settings, walls, c.x + door, x1, y0, y1);
                }
                else Wall(ref state, settings, walls, x0, x1, y0, y1);
            }

            // 오른쪽(1)·위(3) 이웃과의 문
            for (int side = 1; side < 4; side += 2)
            {
                if ((room.Doors & DungeonLayout.Bit(side)) == 0) continue;
                int other = IndexOf(rooms, room.Cell + DungeonLayout.Direction(side));
                DungeonLayout.DoorBox(settings, c, side, out float2 center, out float2 halfSize);
                // 처음엔 열려 있다: 두 방 경계에 얇은 문턱만. 보스·보물 방 문은 색으로 미리 알려 준다
                Entity doorEntity = SpawnPiece(ref state, settings.DoorPrefab, center, float2.zero, 0f);
                if (doorEntity == Entity.Null) continue;
                state.EntityManager.SetComponentData(doorEntity, new PostTransformMatrix { Value = DungeonLayout.DoorScale(halfSize, false) });
                state.EntityManager.AddComponentData(doorEntity, new DungeonDoor
                {
                    RoomA = index,
                    RoomB = other,
                    Center = center,
                    HalfSize = halfSize,
                });
                // 상점 문은 열쇠로 열 때까지 닫혀 있다
                if (room.KeyLocked || (other >= 0 && rooms[other].KeyLocked))
                    state.EntityManager.SetComponentData(doorEntity, new PostTransformMatrix { Value = DungeonLayout.DoorScale(halfSize, true) });
                float4 color = DungeonLayout.DoorColorFor(room.Type, other >= 0 ? rooms[other].Type : DungeonRoomType.Normal);
                state.EntityManager.AddComponentData(doorEntity, new URPMaterialPropertyBaseColor { Value = color });
            }

            // 방 안 장애물: 일반 방은 배치 중 하나, 보스 방은 비었거나 기둥 넷. 시작·보물 방은 비운다.
            // 장애물도 벽 목록에 들어가므로 총알이 튕기고 플레이어·적이 돌아간다 (합성이 일어날 면이 늘어난다)
            int layout = room.Type == DungeonRoomType.Normal ? random.NextInt(DungeonLayout.ObstacleLayoutCount)
                : room.Type == DungeonRoomType.Boss ? random.NextInt(2)
                : 0;
            if (DungeonLayout.ObstacleLayout(layout, out float2 offset, out float2 rockHalf))
            {
                // 배치는 기본 방 크기(22x12.5) 기준이라 방 크기에 맞춰 늘리고 줄인다
                float2 scale = settings.RoomSize / new float2(22f, 12.5f);
                offset *= scale;
                rockHalf *= scale;
                Entity rockPrefab = settings.RockPrefab != Entity.Null ? settings.RockPrefab : settings.WallPrefab;
                for (int q = 0; q < 4; q++)
                {
                    float2 mirror = new float2((q & 1) == 0 ? -1f : 1f, (q & 2) == 0 ? -1f : 1f);
                    float2 center = c + offset * mirror;
                    walls.Add(new DungeonWall { Center = center, HalfSize = rockHalf });
                    SpawnPiece(ref state, rockPrefab, center, rockHalf * 2f, 0f);
                }
            }

            // 보물 방: 가운데에 아이템 하나 (밟으면 증강 하나를 고른다)와 열쇠 하나 (층마다 상점을 열 수 있게)
            if (room.Type == DungeonRoomType.Treasure)
            {
                SpawnItem(ref state, settings, c, 0, ref random, ownedItems, ref placedItems);
                SpawnPickup(ref state, settings, DungeonPickupType.Key, c + new float2(2.5f, 0f), 0);
            }

            // 상점: 아이템·하트·열쇠를 나란히 (가격은 HUD가 물건 아래에 띄운다)
            if (room.Type == DungeonRoomType.Shop)
            {
                SpawnPickup(ref state, settings, DungeonPickupType.Heart, c + new float2(-4f, 0f), settings.ShopHeartPrice);
                SpawnItem(ref state, settings, c, settings.ShopItemPrice, ref random, ownedItems, ref placedItems);
                SpawnPickup(ref state, settings, DungeonPickupType.Key, c + new float2(4f, 0f), settings.ShopKeyPrice);
            }
        }

        /// <summary>줍는 것 하나를 놓는다. 1x1 큐브를 45도 돌린 마름모로 색만 바꿔 그린다.</summary>
        void SpawnItem(ref SystemState state, in DungeonSettings settings, float2 position, int price, ref Random random,
            uint ownedItems, ref uint placedItems)
        {
            DungeonItemType item = DungeonLayout.PickItem(ref random, ownedItems, placedItems);
            if (item != DungeonItemType.AugmentBox) placedItems |= 1u << (int)item;
            SpawnPickup(ref state, settings, DungeonPickupType.Item, position, price, item);
        }

        void SpawnPickup(ref SystemState state, in DungeonSettings settings, DungeonPickupType type, float2 position, int price,
            DungeonItemType item = DungeonItemType.AugmentBox)
        {
            float size = DungeonLayout.PickupSize(type);
            Entity entity = SpawnPiece(ref state, settings.DoorPrefab, position, new float2(size), 0f);
            if (entity == Entity.Null) return;
            state.EntityManager.SetComponentData(entity, LocalTransform.FromPositionRotation(
                new float3(position, 0.1f), quaternion.RotateZ(math.PI * 0.25f))); // 총알·적(z 0) 뒤
            state.EntityManager.AddComponentData(entity, new URPMaterialPropertyBaseColor
            {
                Value = type == DungeonPickupType.Item ? DungeonLayout.ItemColorOf(item) : DungeonLayout.PickupColor(type),
            });
            state.EntityManager.AddComponentData(entity, new DungeonPickup
            {
                Type = type,
                Position = position,
                Radius = size * 0.7f,
                Price = price,
                Item = item,
            });
        }

        // x0~x1, y0~y1 사각형 벽: 충돌 목록에 넣고 그림을 깐다 (좌표 순서는 상관없다)
        void Wall(ref SystemState state, in DungeonSettings settings, NativeList<DungeonWall> walls, float x0, float x1, float y0, float y1)
        {
            float2 min = new float2(math.min(x0, x1), math.min(y0, y1));
            float2 max = new float2(math.max(x0, x1), math.max(y0, y1));
            if (math.any(max - min <= 1e-4f)) return;
            walls.Add(new DungeonWall { Center = (min + max) * 0.5f, HalfSize = (max - min) * 0.5f });
            SpawnPiece(ref state, settings.WallPrefab, (min + max) * 0.5f, max - min, 0f);
        }

        // 1x1 프리팹(큐브·쿼드)을 size만큼 늘려 놓는다
        Entity SpawnPiece(ref SystemState state, Entity prefab, float2 center, float2 size, float z)
        {
            if (prefab == Entity.Null) return Entity.Null;
            Entity entity = state.EntityManager.Instantiate(prefab);
            state.EntityManager.SetComponentData(entity, LocalTransform.FromPosition(new float3(center, z)));
            var scale = new PostTransformMatrix { Value = float4x4.Scale(size.x, size.y, 1f) };
            if (state.EntityManager.HasComponent<PostTransformMatrix>(entity)) state.EntityManager.SetComponentData(entity, scale);
            else state.EntityManager.AddComponentData(entity, scale);
            return entity;
        }

        // 층을 넘어갈 때: 지난 층의 총알·적·젬·연출을 지우고 플레이어를 새 시작 방(원점)으로
        void ResetActors(ref SystemState state)
        {
            state.EntityManager.DestroyEntity(_bulletQuery);
            state.EntityManager.DestroyEntity(_enemyQuery);
            state.EntityManager.DestroyEntity(_explosionQuery);
            state.EntityManager.DestroyEntity(_gemQuery);
            state.EntityManager.DestroyEntity(_shockwaveQuery);
            foreach (var (transform, position) in SystemAPI.Query<RefRW<LocalTransform>, RefRW<PlayerPosition>>())
            {
                transform.ValueRW.Position = new float3(0f, 0f, transform.ValueRO.Position.z);
                position.ValueRW.Value = float2.zero;
            }
            foreach (RefRW<CameraView> view in SystemAPI.Query<RefRW<CameraView>>())
                view.ValueRW.Snapped = false;
        }

        static bool Contains(NativeList<int2> cells, int2 cell) => IndexOf(cells.AsArray(), cell) >= 0;

        static int IndexOf(NativeArray<int2> cells, int2 cell)
        {
            for (int i = 0; i < cells.Length; i++)
                if (math.all(cells[i] == cell)) return i;
            return -1;
        }

        static int IndexOf(NativeArray<DungeonRoom> rooms, int2 cell)
        {
            for (int i = 0; i < rooms.Length; i++)
                if (math.all(rooms[i].Cell == cell)) return i;
            return -1;
        }

        static int NeighborCount(NativeList<int2> cells, int2 cell)
        {
            int count = 0;
            for (int side = 0; side < 4; side++)
                if (Contains(cells, cell + DungeonLayout.Direction(side))) count++;
            return count;
        }

        static int CountDeadEnds(NativeList<int2> cells)
        {
            int count = 0;
            for (int i = 1; i < cells.Length; i++)
                if (NeighborCount(cells, cells[i]) == 1) count++;
            return count;
        }
    }
}
