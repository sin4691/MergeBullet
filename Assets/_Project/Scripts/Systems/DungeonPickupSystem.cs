using MergeBullet.Components;
using Unity.Burst;
using Unity.Entities;
using Unity.Mathematics;

namespace MergeBullet.Systems
{
    /// <summary>
    /// 던전 바닥의 줍는 것. 플레이어가 닿으면:
    /// - 하트: 체력 회복 (가득이면 줍지 않고 남겨 둔다 → 나중에 돌아와서 먹을 수 있다)
    /// - 아이템: 증강 선택 하나 (PlayerProgress.BonusAugments → ProgressionSystem이 선택지를 연다)
    /// 줍는 것은 한 층에 몇 개뿐이라 메인 스레드에서 훑는다. 위치는 DungeonPickup에 따로 두어 LocalTransform을 읽지 않으므로
    /// 이동 잡을 기다리지 않는다. 체력은 피해 잡이 쓰는 값이라 실제로 주울 때만 읽고 쓴다 (그때만 잠깐 기다림).
    /// </summary>
    [UpdateAfter(typeof(DungeonRoomSystem))]
    [UpdateBefore(typeof(PlayerMoveSystem))]
    [BurstCompile]
    public partial struct DungeonPickupSystem : ISystem
    {
        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<DungeonPickup>();
            state.RequireForUpdate<PlayerPosition>();
            state.RequireForUpdate<GameState>();
            state.RequireForUpdate<EffectQueue>();
            state.RequireForUpdate<BeginSimulationEntityCommandBufferSystem.Singleton>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            if (SystemAPI.GetSingleton<GameState>().IsGameOver) return;
            float2 player = SystemAPI.GetSingleton<PlayerPosition>().Value;
            float playerRadius = SystemAPI.TryGetSingleton(out Player body) ? body.Radius : 0.3f;
            float heal = SystemAPI.TryGetSingleton(out DungeonSettings settings) ? settings.HeartHeal : 20f;

            EntityCommandBuffer ecb = SystemAPI.GetSingleton<BeginSimulationEntityCommandBufferSystem.Singleton>()
                .CreateCommandBuffer(state.WorldUnmanaged);

            foreach (var (pickup, entity) in SystemAPI.Query<RefRO<DungeonPickup>>().WithEntityAccess())
            {
                float reach = pickup.ValueRO.Radius + playerRadius;
                if (math.distancesq(player, pickup.ValueRO.Position) > reach * reach) continue;

                if (pickup.ValueRO.Type == DungeonPickupType.Heart)
                {
                    RefRW<PlayerHealth> health = SystemAPI.GetSingletonRW<PlayerHealth>();
                    if (health.ValueRO.Value >= health.ValueRO.Max) continue;
                    health.ValueRW.Value = math.min(health.ValueRO.Max, health.ValueRO.Value + heal);
                }
                else
                {
                    RefRW<PlayerProgress> progress = SystemAPI.GetSingletonRW<PlayerProgress>();
                    progress.ValueRW.BonusAugments++;
                }

                SystemAPI.GetSingletonBuffer<EffectEvent>().Add(new EffectEvent
                {
                    Type = EffectType.Merge,
                    Position = pickup.ValueRO.Position,
                    Size = 1f,
                    Color = pickup.ValueRO.Type == DungeonPickupType.Heart ? DungeonLayout.HeartColor : DungeonLayout.ItemColor,
                });
                ecb.DestroyEntity(entity);
            }
        }
    }
}
