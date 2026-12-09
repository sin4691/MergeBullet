using MergeBullet.Components;
using Unity.Burst;
using Unity.Entities;
using Unity.Mathematics;

namespace MergeBullet.Systems
{
    /// <summary>
    /// 생존 시간(던전 모드에서는 층 진행)에 따라 적 스폰 조건(간격, 최대 수, 체력·속도 배율, 적 종류 비율)을 올린다.
    /// 스포너 값만 바꾸고 실제 적용은 EnemySpawnSystem이 하므로, 이미 나와 있는 적은 그대로고 새로 나오는 적부터 강해진다.
    /// </summary>
    [UpdateBefore(typeof(EnemySpawnSystem))]
    [BurstCompile]
    public partial struct DifficultySystem : ISystem
    {
        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<DifficultySettings>();
            state.RequireForUpdate<EnemySpawner>();
            state.RequireForUpdate<GameStats>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            // 벤치마크는 고정된 조건으로 재야 하므로 난이도를 올리지 않는다
            if (SystemAPI.HasSingleton<BenchmarkSettings>()) return;

            DifficultySettings difficulty = SystemAPI.GetSingleton<DifficultySettings>();
            float t = math.saturate(SystemAPI.GetSingleton<GameStats>().SurvivalTime / difficulty.RampSeconds);
            // 던전 모드: 시간 대신 몇 층의 몇 번째 방까지 왔는지로 오른다 (마지막 층 끝에서 1)
            if (SystemAPI.TryGetSingleton(out DungeonState dungeon) && SystemAPI.TryGetSingleton(out DungeonSettings dungeonSettings))
            {
                // 시작 방은 처음부터 깨진 상태라 세지 않는다 (그래야 마지막 층 마지막 방에서 1이 된다)
                float floorProgress = dungeon.ClearableRooms > 0 ? math.saturate((float)dungeon.RoomsCleared / dungeon.ClearableRooms) : 0f;
                t = math.saturate((dungeon.Floor - 1 + floorProgress) / math.max(dungeonSettings.Floors, 1));
            }

            RefRW<EnemySpawner> spawner = SystemAPI.GetSingletonRW<EnemySpawner>();
            spawner.ValueRW.Interval = math.lerp(difficulty.StartSpawnInterval, difficulty.EndSpawnInterval, t);
            spawner.ValueRW.MaxAlive = (int)math.round(math.lerp(difficulty.StartMaxEnemies, difficulty.EndMaxEnemies, t));
            spawner.ValueRW.HealthMultiplier = math.lerp(1f, difficulty.EndHealthMultiplier, t);
            spawner.ValueRW.SpeedMultiplier = math.lerp(1f, difficulty.EndSpeedMultiplier, t);
            spawner.ValueRW.Progress = t;
        }
    }
}
