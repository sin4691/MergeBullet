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
    /// - 안 깬 전투 방 안쪽까지 들어오면 문을 잠그고(문 상자를 WallBox에 추가) 적을 한 번에 낸다. 보스 방이면 보스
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
        const int MaxSpawnTries = 12;
        const float GemSpread = 3f;

        EntityQuery _enemyQuery;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            _enemyQuery = SystemAPI.QueryBuilder().WithAll<Enemy>().Build();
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

            // 보스를 잡고 다음 층을 기다리는 중
            if (dungeon.ValueRO.NextFloorTimer > 0f)
            {
                dungeon.ValueRW.NextFloorTimer -= deltaTime;
                if (dungeon.ValueRO.NextFloorTimer <= 0f)
                {
                    dungeon.ValueRW.Floor++;
                    dungeon.ValueRW.Regenerate = true;
                    dungeon.ValueRW.ResetActors = true;
                }
                return;
            }

            DynamicBuffer<DungeonRoom> rooms = SystemAPI.GetSingletonBuffer<DungeonRoom>();
            float2 player = SystemAPI.GetSingleton<PlayerPosition>().Value;
            int index = DungeonLayout.IndexOf(rooms, DungeonLayout.CellOf(player, settings.Pitch));
            if (index >= 0)
            {
                dungeon.ValueRW.CurrentRoom = index;
                dungeon.ValueRW.CurrentRoomCenter = rooms[index].Center;
            }

            EntityCommandBuffer ecb = SystemAPI.GetSingleton<BeginSimulationEntityCommandBufferSystem.Singleton>()
                .CreateCommandBuffer(state.WorldUnmanaged);

            // 전투 중: 적이 다 없어지면 방을 깬다 (보스가 부른 졸개도 Enemy라 함께 센다)
            int active = dungeon.ValueRO.ActiveRoom;
            if (active >= 0)
            {
                dungeon.ValueRW.ActiveTime += deltaTime;
                if (dungeon.ValueRO.ActiveTime >= ClearCheckDelay && _enemyQuery.IsEmptyIgnoreFilter)
                    ClearRoom(ref state, dungeon, rooms, active, settings, ecb);
                return;
            }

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
                settings, true, room);
            SetDoors(ref state, index, true, ecb);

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
                settings, false, default);
            SetDoors(ref state, index, false, ecb);
            SpawnGems(ref state, settings, room.Center, settings.RewardGems, ref dungeon.ValueRW.Random, ecb);

            if (room.Type != DungeonRoomType.Boss) return;
            if (dungeon.ValueRO.Floor >= settings.Floors)
            {
                // 마지막 층 보스: 판 클리어 (게임 오버와 같은 경로라 멈춤·보상·결과 화면을 그대로 쓴다)
                GameState game = SystemAPI.GetSingleton<GameState>();
                game.IsGameOver = true;
                game.Cleared = true;
                SystemAPI.SetSingleton(game);
            }
            else dungeon.ValueRW.NextFloorTimer = math.max(settings.NextFloorDelay, 0.01f);
        }

        // 잠긴 방의 문 그림을 켜고(닫힘) 끈다(열림)
        void SetDoors(ref SystemState state, int room, bool closed, EntityCommandBuffer ecb)
        {
            foreach (var (door, entity) in SystemAPI.Query<RefRO<DungeonDoor>>().WithEntityAccess())
            {
                if (door.ValueRO.RoomA != room && door.ValueRO.RoomB != room) continue;
                if (closed) ecb.RemoveComponent<DisableRendering>(entity);
                else ecb.AddComponent<DisableRendering>(entity);
            }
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
            for (int i = 0; i < count; i++)
            {
                Entity prefab = EnemySpawnUtility.PickPrefab(table, spawner.Progress, ref dungeon.ValueRW.Random);
                // Enemy는 어떤 잡도 쓰지 않는 읽기 전용 데이터라 기다리지 않는다
                Enemy stats = SystemAPI.GetComponent<Enemy>(prefab);
                stats.MaxHealth *= spawner.HealthMultiplier;
                stats.MoveSpeed *= spawner.SpeedMultiplier;
                float2 position = PickRoomPoint(ref dungeon.ValueRW.Random, settings, room.Center, player, safe, stats.Radius);
                EnemySpawnUtility.RecordSpawn(ecb, prefab, stats, position);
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
            float2 position = PickRoomPoint(ref dungeon.ValueRW.Random, settings, room.Center, player, MinSpawnDistance * 1.5f, stats.Radius);
            EnemySpawnUtility.RecordSpawn(ecb, bossSpawner.Prefab, stats, position);
        }

        // 방 안 임의의 자리 중 플레이어에서 safe 이상 떨어진 첫 자리. 못 찾으면 가장 먼 후보
        static float2 PickRoomPoint(ref Random random, in DungeonSettings settings, float2 center, float2 player, float safe, float radius)
        {
            float2 limit = math.max(settings.RoomSize * 0.5f - radius - 0.3f, 0f);
            float2 best = center;
            float bestDistanceSq = -1f;
            for (int i = 0; i < MaxSpawnTries; i++)
            {
                float2 candidate = center + random.NextFloat2(-limit, limit);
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
