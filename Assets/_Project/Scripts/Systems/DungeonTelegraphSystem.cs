using MergeBullet.Components;
using Unity.Burst;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;

namespace MergeBullet.Systems
{
    /// <summary>
    /// 적 스폰 예고. 붉은 마름모가 0에서 적 크기로 차오르며 깜빡이고, 시간이 다 되면 그 자리에 적이 나온다.
    /// 예고는 방 하나에 십여 개뿐이라 메인 스레드에서 훑는다. 크기·색은 이 엔티티만의 값이라 다른 잡과 겹치지 않는다.
    /// 일시정지(timeScale 0)면 DeltaTime이 0이라 예고도 멈춘다.
    /// </summary>
    [UpdateAfter(typeof(DungeonRoomSystem))]
    [UpdateBefore(typeof(PlayerMoveSystem))]
    [BurstCompile]
    public partial struct DungeonTelegraphSystem : ISystem
    {
        // 초당 깜빡임 횟수 (끝에 가까울수록 빨라진다)
        const float BlinkRate = 4f;
        const float LateBlinkRate = 12f;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<SpawnTelegraph>();
            state.RequireForUpdate<GameState>();
            state.RequireForUpdate<BeginSimulationEntityCommandBufferSystem.Singleton>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            if (SystemAPI.GetSingleton<GameState>().IsGameOver) return;
            float deltaTime = SystemAPI.Time.DeltaTime;
            EntityCommandBuffer ecb = SystemAPI.GetSingleton<BeginSimulationEntityCommandBufferSystem.Singleton>()
                .CreateCommandBuffer(state.WorldUnmanaged);

            foreach (var (telegraph, scale, color, entity) in SystemAPI
                         .Query<RefRW<SpawnTelegraph>, RefRW<PostTransformMatrix>, RefRW<URPMaterialPropertyBaseColor>>()
                         .WithEntityAccess())
            {
                telegraph.ValueRW.Timer -= deltaTime;
                SpawnTelegraph t = telegraph.ValueRO;
                if (t.Timer <= 0f)
                {
                    EnemySpawnUtility.RecordSpawn(ecb, t.Prefab, t.Stats, t.Position, t.FaceToward);
                    ecb.DestroyEntity(entity);
                    continue;
                }

                // 0 → 1: 처음 40% 동안 커지고, 이후 그 크기로 깜빡인다
                float progress = 1f - t.Timer / math.max(t.Duration, 0.0001f);
                float size = t.Size * math.saturate(progress / 0.4f);
                scale.ValueRW.Value = float4x4.Scale(size, size, 1f);

                float rate = math.lerp(BlinkRate, LateBlinkRate, progress);
                float pulse = 0.5f + 0.5f * math.sin(progress * t.Duration * rate * math.PI * 2f);
                float4 baseColor = DungeonLayout.TelegraphColor;
                color.ValueRW.Value = new float4(math.lerp(baseColor.xyz * 0.45f, baseColor.xyz, pulse), 1f);
            }
        }
    }
}
