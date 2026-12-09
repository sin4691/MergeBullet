using MergeBullet.Components;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;

namespace MergeBullet.Systems
{
    /// <summary>
    /// 방 진행. 매 프레임 플레이어가 어느 방에 있는지 보고:
    /// - 안 깬 전투 방 안쪽까지 들어오면 문을 잠그고(문 상자를 WallBox에 추가) 나올 자리에 예고를 깐다 (보스 방이면 보스).
    ///   예고가 끝나면 DungeonTelegraphSystem이 그 자리에 적을 낸다
    /// - 잠긴 방의 적이 모두 죽으면 문을 열고 보상 젬을 떨어뜨린다. 보스 방이면 잠시 뒤 다음 층, 마지막 층이면 클리어
    /// - 보물 방은 들어오기만 하면 젬 더미
    /// 잠긴 방에서는 총알도 벽과 문에 갇혀 계속 튕기니, 합성이 방 안에서 이어진다.
    /// 플레이어 위치를 읽으므로 일반 적 스폰처럼 플레이어 이동 잡보다 먼저 돈다 (지난 프레임 잡은 끝난 상태).
    /// 생성·문 그림 켜고 끄기는 다음 프레임 시작 ECB로 미룬다 (원점에 한 프레임 그려지지 않게, 구조 변경 sync 없이).
    /// </summary>
    [UpdateAfter(typeof(DifficultySystem))]
    [UpdateBefore(typeof(PlayerMoveSystem))]
    [BurstCompile]
    public partial struct DungeonRoomSystem : ISystem
    {
        // 문턱에서 바로 잠기면 문에 끼므로, 벽에서 이만큼 안쪽까지 들어와야 잠근다
        const float EnterMargin = 1.2f;
        // 적 생성은 다음 프레임에 반영되므로 이 시간이 지난 뒤부터 "다 잡았나"를 본다
        const float ClearCheckDelay = 0.5f;
        // 방에 들어온 플레이어와 적 사이 최소 거리 (바로 옆에 나와 피할 수 없는 피격 방지)
        const float MinSpawnDistance = 5f;
        const int MaxSpawnTries = 16;
        const float GemSpread = 3f;
        // 다음 층 구멍 반지름 (플레이어 중심이 이 안에 들어오면 내려간다)
        const float HatchRadius = 1f;
        // 그리는 깊이: 바닥(0.5)보다 앞, 총알·적(0)보다 뒤
        const float HatchDepth = 0.45f;
        const float PickupDepth = 0.1f;
        // 잠긴 상점 문에 이만큼(몸 반지름 밖으로) 가까우면 열쇠로 연다
        const float UnlockTolerance = 0.25f;
        // 예고 표시: 바닥 바로 위(구멍과 같은 층), 적 몸보다 조금 크게. 보스는 더 오래 예고한다
        const float TelegraphDepth = 0.45f;
        const float TelegraphScale = 1.4f;
        const float BossWarningScale = 1.5f;

        EntityQuery _enemyQuery;
        EntityQuery _telegraphQuery;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            _enemyQuery = SystemAPI.QueryBuilder().WithAll<Enemy>().Build();
            _telegraphQuery = SystemAPI.QueryBuilder().WithAll<SpawnTelegraph>().Build();
            state.RequireForUpdate<DungeonSettings>();
            state.RequireForUpdate<DungeonState>();
            state.RequireForUpdate<DungeonRoom>();
            state.RequireForUpdate<PlayerPosition>();
            state.RequireForUpdate<GameState>();
            state.RequireForUpdate<WallBox>();
            state.RequireForUpdate<BeginSimulationEntityCommandBufferSystem.Singleton>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            if (SystemAPI.HasSingleton<BenchmarkSettings>()) return;
            if (SystemAPI.GetSingleton<GameState>().IsGameOver) return;

            RefRW<DungeonState> dungeon = SystemAPI.GetSingletonRW<DungeonState>();
            if (dungeon.ValueRO.Regenerate) return;
            DungeonSettings settings = SystemAPI.GetSingleton<DungeonSettings>();
            float deltaTime = SystemAPI.Time.DeltaTime;

            DynamicBuffer<DungeonRoom> rooms = SystemAPI.GetSingletonBuffer<DungeonRoom>();
            float2 player = SystemAPI.GetSingleton<PlayerPosition>().Value;

            // 보스를 잡으면 열리는 구멍을 밟으면 다음 층
            if (dungeon.ValueRO.HatchOpen && math.distancesq(player, dungeon.ValueRO.HatchPosition) < HatchRadius * HatchRadius)
            {
                dungeon.ValueRW.HatchOpen = false;
                dungeon.ValueRW.Floor++;
                dungeon.ValueRW.Regenerate = true;
                dungeon.ValueRW.ResetActors = true;
                return;
            }

            int index = DungeonLayout.IndexOf(rooms, DungeonLayout.CellOf(player, settings.Pitch));
            if (index >= 0)
            {
                dungeon.ValueRW.CurrentRoom = index;
                dungeon.ValueRW.CurrentRoomCenter = rooms[index].Center;
                if (!rooms[index].Visited)
                {
                    DungeonRoom visited = rooms[index];
                    visited.Visited = true;
                    rooms[index] = visited;
                }
            }

            EntityCommandBuffer ecb = SystemAPI.GetSingleton<BeginSimulationEntityCommandBufferSystem.Singleton>()
                .CreateCommandBuffer(state.WorldUnmanaged);

            // 전투 중: 적이 다 없어지면 방을 깬다 (보스가 부른 졸개도 Enemy라 함께 센다. 아직 예고 중인 적도 남은 적)
            int active = dungeon.ValueRO.ActiveRoom;
            if (active >= 0)
            {
                dungeon.ValueRW.ActiveTime += deltaTime;
                if (dungeon.ValueRO.ActiveTime >= ClearCheckDelay && _enemyQuery.IsEmptyIgnoreFilter && _telegraphQuery.IsEmptyIgnoreFilter)
                    ClearRoom(ref state, dungeon, rooms, active, settings, ecb);
                return;
            }

            TryUnlockWithKey(ref state, dungeon, rooms, settings, player, ecb);

            if (index < 0) return;
            DungeonRoom room = rooms[index];
            if (room.Cleared) return;
            float2 inner = settings.RoomSize * 0.5f - EnterMargin;
            if (math.any(math.abs(player - room.Center) > inner)) return;

            if (room.Type == DungeonRoomType.Treasure)
            {
                room.Cleared = true;
                rooms[index] = room;
                dungeon.ValueRW.RoomsCleared++;
                SpawnGems(ref state, settings, room.Center, settings.TreasureGems, ref dungeon.ValueRW.Random, ecb);
                return;
            }

            // 잠그기: 이 방의 문을 충돌 목록에 넣고 그림을 켠다
            dungeon.ValueRW.ActiveRoom = index;
            dungeon.ValueRW.ActiveTime = 0f;
            DungeonLayout.RebuildWallBoxes(SystemAPI.GetSingletonBuffer<WallBox>(), SystemAPI.GetSingletonBuffer<DungeonWall>(true),
                settings, rooms, index);
            SetDoors(ref state, rooms, index, true, ecb);

            if (room.Type == DungeonRoomType.Boss) SpawnBoss(ref state, dungeon, room, player, ecb);
            else SpawnWave(ref state, dungeon, settings, room, player, ecb);
        }

        void ClearRoom(ref SystemState state, RefRW<DungeonState> dungeon, DynamicBuffer<DungeonRoom> rooms, int index,
            in DungeonSettings settings, EntityCommandBuffer ecb)
        {
            DungeonRoom room = rooms[index];
            room.Cleared = true;
            rooms[index] = room;
            dungeon.ValueRW.ActiveRoom = -1;
            dungeon.ValueRW.RoomsCleared++;

            DungeonLayout.RebuildWallBoxes(SystemAPI.GetSingletonBuffer<WallBox>(), SystemAPI.GetSingletonBuffer<DungeonWall>(true),
                settings, rooms, -1);
            SetDoors(ref state, rooms, index, false, ecb);
            SpawnGems(ref state, settings, room.Center, settings.RewardGems, ref dungeon.ValueRW.Random, ecb);
            // 보상은 가운데 십자 통로에 놓는다 (장애물이 비워 두는 자리라 막히지 않는다)
            ref Random random = ref dungeon.ValueRW.Random;
            float luck = SystemAPI.TryGetSingleton(out PlayerItems owned) && owned.Has(DungeonItemType.LuckyCoin) ? ItemTuning.LuckyCoinChance : 0f;
            if (room.Type != DungeonRoomType.Boss && random.NextFloat() < settings.HeartChance + luck)
                SpawnPickup(ref state, settings, DungeonPickupType.Heart, room.Center + new float2(0f, -1f), 0, ecb);
            int coins = random.NextInt(settings.MinRoomCoins, settings.MaxRoomCoins + 1);
            for (int i = 0; i < coins; i++)
                SpawnPickup(ref state, settings, DungeonPickupType.Coin, room.Center + new float2((i - (coins - 1) * 0.5f) * 0.9f, 1f), 0, ecb);
            if (random.NextFloat() < settings.KeyChance + luck)
                SpawnPickup(ref state, settings, DungeonPickupType.Key, room.Center + new float2(1.5f, -1f), 0, ecb);

            if (room.Type != DungeonRoomType.Boss) return;
            if (dungeon.ValueRO.Floor >= settings.Floors)
            {
                // 마지막 층 보스: 판 클리어 (게임 오버와 같은 경로라 멈춤·보상·결과 화면을 그대로 쓴다)
                GameState game = SystemAPI.GetSingleton<GameState>();
                game.IsGameOver = true;
                game.Cleared = true;
                SystemAPI.SetSingleton(game);
            }
            else
            {
                // 다음 층으로 내려가는 구멍: 보스 방 가운데. 보상 젬을 다 주운 뒤 원할 때 밟는다
                dungeon.ValueRW.HatchOpen = true;
                dungeon.ValueRW.HatchPosition = room.Center;
                RecordPiece(ref state, ecb, settings.DoorPrefab, room.Center, new float2(HatchRadius * 2f), 0f, HatchDepth,
                    DungeonLayout.HatchColor);
            }
        }

        // 방의 문을 닫거나(문 상자 전체) 연다(얇은 문턱). 크기만 바꾸므로 구조 변경이 없다.
        // 열 때도 건너편이 아직 열쇠로 잠긴 방(상점)이면 그 문은 닫힌 채로 둔다
        void SetDoors(ref SystemState state, DynamicBuffer<DungeonRoom> rooms, int room, bool closed, EntityCommandBuffer ecb)
        {
            foreach (var (door, entity) in SystemAPI.Query<RefRO<DungeonDoor>>().WithEntityAccess())
            {
                int a = door.ValueRO.RoomA, b = door.ValueRO.RoomB;
                if (a != room && b != room) continue;
                bool keyLocked = (a >= 0 && rooms[a].KeyLocked) || (b >= 0 && rooms[b].KeyLocked);
                ecb.SetComponent(entity, new PostTransformMatrix { Value = DungeonLayout.DoorScale(door.ValueRO.HalfSize, closed || keyLocked) });
            }
        }

        // 열쇠로 잠긴 방(상점)의 문에 열쇠를 가진 플레이어가 닿으면 열쇠 하나를 쓰고 연다.
        // 닫힌 문은 벽이라 플레이어가 밀려나므로, 문 상자에서 몸 반지름 + 여유 안이면 닿은 것으로 본다
        void TryUnlockWithKey(ref SystemState state, RefRW<DungeonState> dungeon, DynamicBuffer<DungeonRoom> rooms,
            in DungeonSettings settings, float2 player, EntityCommandBuffer ecb)
        {
            if (dungeon.ValueRO.Keys <= 0) return;
            float reach = (SystemAPI.TryGetSingleton(out Player body) ? body.Radius : 0.3f) + UnlockTolerance;
            for (int i = 0; i < rooms.Length; i++)
            {
                DungeonRoom room = rooms[i];
                if (!room.KeyLocked) continue;
                for (int side = 0; side < 4; side++)
                {
                    if ((room.Doors & DungeonLayout.Bit(side)) == 0) continue;
                    DungeonLayout.DoorBox(settings, room.Center, side, out float2 center, out float2 halfSize);
                    float2 relative = player - center;
                    float2 nearest = math.clamp(relative, -halfSize, halfSize);
                    if (math.lengthsq(relative - nearest) > reach * reach) continue;

                    dungeon.ValueRW.Keys--;
                    room.KeyLocked = false;
                    rooms[i] = room;
                    DungeonLayout.RebuildWallBoxes(SystemAPI.GetSingletonBuffer<WallBox>(), SystemAPI.GetSingletonBuffer<DungeonWall>(true),
                        settings, rooms, -1);
                    SetDoors(ref state, rooms, i, false, ecb);
                    if (SystemAPI.TryGetSingletonBuffer(out DynamicBuffer<EffectEvent> effects))
                        effects.Add(new EffectEvent { Type = EffectType.Merge, Position = center, Size = 1f, Color = DungeonLayout.KeyColor });
                    return;
                }
            }
        }

        void SpawnPickup(ref SystemState state, in DungeonSettings settings, DungeonPickupType type, float2 position, int price,
            EntityCommandBuffer ecb)
        {
            float size = DungeonLayout.PickupSize(type);
            Entity entity = RecordPiece(ref state, ecb, settings.DoorPrefab, position, new float2(size), math.PI * 0.25f, PickupDepth,
                DungeonLayout.PickupColor(type));
            if (entity == Entity.Null) return;
            ecb.AddComponent(entity, new DungeonPickup { Type = type, Position = position, Radius = size * 0.7f, Price = price });
        }

        // 1x1 조각 프리팹을 늘리고 돌리고 색을 입혀 다음 프레임 시작에 놓는다
        Entity RecordPiece(ref SystemState state, EntityCommandBuffer ecb, Entity prefab, float2 position, float2 size,
            float rotation, float z, float4 color)
        {
            if (prefab == Entity.Null) return Entity.Null;
            Entity entity = ecb.Instantiate(prefab);
            ecb.SetComponent(entity, LocalTransform.FromPositionRotation(new float3(position, z), quaternion.RotateZ(rotation)));
            var scale = new PostTransformMatrix { Value = float4x4.Scale(size.x, size.y, 1f) };
            if (SystemAPI.HasComponent<PostTransformMatrix>(prefab)) ecb.SetComponent(entity, scale);
            else ecb.AddComponent(entity, scale);
            ecb.AddComponent(entity, new URPMaterialPropertyBaseColor { Value = color });
            return entity;
        }

        // 층이 깊을수록 수가 늘고, 종류·체력·속도는 난이도 진행도(DifficultySystem이 층으로 계산)를 따른다
        void SpawnWave(ref SystemState state, RefRW<DungeonState> dungeon, in DungeonSettings settings, in DungeonRoom room,
            float2 player, EntityCommandBuffer ecb)
        {
            if (!SystemAPI.TryGetSingleton(out EnemySpawner spawner)) return;
            DynamicBuffer<EnemySpawnEntry> table = SystemAPI.GetSingletonBuffer<EnemySpawnEntry>(true);
            if (table.Length == 0) return;

            int count = settings.BaseEnemies + settings.EnemiesPerFloor * (dungeon.ValueRO.Floor - 1)
                        + dungeon.ValueRW.Random.NextInt(0, 3);
            float safe = math.max(spawner.SafeDistance, MinSpawnDistance);
            NativeArray<DungeonWall> walls = SystemAPI.GetSingletonBuffer<DungeonWall>(true).AsNativeArray();
            for (int i = 0; i < count; i++)
            {
                Entity prefab = EnemySpawnUtility.PickPrefab(table, spawner.Progress, ref dungeon.ValueRW.Random);
                // Enemy는 어떤 잡도 쓰지 않는 읽기 전용 데이터라 기다리지 않는다
                Enemy stats = SystemAPI.GetComponent<Enemy>(prefab);
                stats.MaxHealth *= spawner.HealthMultiplier;
                stats.MoveSpeed *= spawner.SpeedMultiplier;
                float2 position = PickRoomPoint(ref dungeon.ValueRW.Random, settings, room.Center, player, safe, stats.Radius, walls);
                RecordTelegraph(ref state, ecb, settings, prefab, stats, position, player, settings.SpawnWarningTime);
            }
        }

        // 층마다 보스 체력이 HealthGrowthPerBoss만큼 오른다 (예전 3분마다 보스와 같은 규칙)
        void SpawnBoss(ref SystemState state, RefRW<DungeonState> dungeon, in DungeonRoom room, float2 player, EntityCommandBuffer ecb)
        {
            if (!SystemAPI.TryGetSingleton(out BossSpawner bossSpawner) || bossSpawner.Prefab == Entity.Null) return;
            float healthMultiplier = 1f, speedMultiplier = 1f;
            if (SystemAPI.TryGetSingleton(out EnemySpawner spawner))
            {
                healthMultiplier = spawner.HealthMultiplier;
                speedMultiplier = spawner.SpeedMultiplier;
            }

            Enemy stats = SystemAPI.GetComponent<Enemy>(bossSpawner.Prefab);
            stats.MaxHealth *= (1f + bossSpawner.HealthGrowthPerBoss * (dungeon.ValueRO.Floor - 1)) * healthMultiplier;
            stats.MoveSpeed *= speedMultiplier;
            DungeonSettings settings = SystemAPI.GetSingleton<DungeonSettings>();
            float2 position = PickRoomPoint(ref dungeon.ValueRW.Random, settings, room.Center, player, MinSpawnDistance * 1.5f, stats.Radius,
                SystemAPI.GetSingletonBuffer<DungeonWall>(true).AsNativeArray());
            RecordTelegraph(ref state, ecb, settings, bossSpawner.Prefab, stats, position, player, settings.SpawnWarningTime * BossWarningScale);
        }

        // 적을 바로 내지 않고 나올 자리에 예고를 깐다. 시간이 다 되면 DungeonTelegraphSystem이 적으로 바꾼다.
        // 예고 시간이 0이면 예전처럼 바로 낸다
        void RecordTelegraph(ref SystemState state, EntityCommandBuffer ecb, in DungeonSettings settings, Entity prefab, Enemy stats,
            float2 position, float2 player, float duration)
        {
            if (duration <= 0f || settings.DoorPrefab == Entity.Null)
            {
                EnemySpawnUtility.RecordSpawn(ecb, prefab, stats, position, player);
                return;
            }
            float size = stats.Radius * 2f * TelegraphScale;
            Entity entity = RecordPiece(ref state, ecb, settings.DoorPrefab, position, new float2(0.01f), math.PI * 0.25f, TelegraphDepth,
                DungeonLayout.TelegraphColor);
            ecb.AddComponent(entity, new SpawnTelegraph
            {
                Prefab = prefab,
                Stats = stats,
                Position = position,
                FaceToward = player,
                Duration = duration,
                Timer = duration,
                Size = size,
            });
        }

        // 방 안 임의의 자리 중 장애물과 겹치지 않고 플레이어에서 safe 이상 떨어진 첫 자리. 못 찾으면 가장 먼 빈 후보
        static float2 PickRoomPoint(ref Random random, in DungeonSettings settings, float2 center, float2 player, float safe, float radius,
            NativeArray<DungeonWall> walls)
        {
            float2 limit = math.max(settings.RoomSize * 0.5f - radius - 0.3f, 0f);
            float2 best = center;
            float bestDistanceSq = -1f;
            for (int i = 0; i < MaxSpawnTries; i++)
            {
                float2 candidate = center + random.NextFloat2(-limit, limit);
                if (Overlaps(candidate, radius, walls)) continue;
                float distanceSq = math.distancesq(candidate, player);
                if (distanceSq >= safe * safe) return candidate;
                if (distanceSq > bestDistanceSq)
                {
                    bestDistanceSq = distanceSq;
                    best = candidate;
                }
            }
            return best;
        }

        static bool Overlaps(float2 position, float radius, NativeArray<DungeonWall> walls)
        {
            for (int i = 0; i < walls.Length; i++)
            {
                float2 relative = position - walls[i].Center;
                float2 nearest = math.clamp(relative, -walls[i].HalfSize, walls[i].HalfSize);
                if (math.lengthsq(relative - nearest) < radius * radius) return true;
            }
            return false;
        }

        void SpawnGems(ref SystemState state, in DungeonSettings settings, float2 center, int count, ref Random random, EntityCommandBuffer ecb)
        {
            if (count <= 0 || settings.GemPrefab == Entity.Null) return;
            LocalTransform prefabTransform = SystemAPI.GetComponent<LocalTransform>(settings.GemPrefab);
            float2 spread = math.min(settings.RoomSize * 0.5f - 1f, new float2(GemSpread));
            for (int i = 0; i < count; i++)
            {
                Entity gem = ecb.Instantiate(settings.GemPrefab);
                LocalTransform transform = prefabTransform;
                transform.Position = new float3(center + random.NextFloat2(-spread, spread), prefabTransform.Position.z);
                transform.Rotation = quaternion.RotateZ(math.PI * 0.25f); // 적이 떨어뜨리는 젬과 같은 마름모
                ecb.SetComponent(gem, transform);
                ecb.SetComponent(gem, new XpGem { Value = settings.GemValue });
            }
        }
    }
}
