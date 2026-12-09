using MergeBullet.Components;
using Unity.Burst;
using Unity.Entities;
using Unity.Mathematics;

namespace MergeBullet.Systems
{
    /// <summary>
    /// 던전 바닥의 줍는 것. 플레이어가 닿으면:
    /// - 하트: 체력 회복 (가득이면 줍지 않고 남겨 둔다 → 나중에 돌아와서 먹을 수 있다)
    /// - 아이템: 증강 상자면 증강 선택 하나 (PlayerProgress.BonusAugments), 나머지는 PlayerItems에 표시해
    ///   ProgressionSystem이 다음 프레임에 능력치에 적용한다. 행운 동전의 코인은 여기서 바로 준다
    /// - 코인·열쇠: DungeonState의 지갑에 하나씩
    /// 상점 물건(Price > 0)은 코인이 모자라면 닿아도 줍지 않고, 사면 코인을 뺀다.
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

                // 코인·열쇠·가격은 던전 지갑(DungeonState, 메인 스레드 시스템만 쓴다)에서
                int price = pickup.ValueRO.Price;
                bool hasWallet = SystemAPI.HasSingleton<DungeonState>();
                if (price > 0 && (!hasWallet || SystemAPI.GetSingleton<DungeonState>().Coins < price)) continue;

                DungeonPickupType type = pickup.ValueRO.Type;
                if (type == DungeonPickupType.Heart)
                {
                    RefRW<PlayerHealth> health = SystemAPI.GetSingletonRW<PlayerHealth>();
                    if (health.ValueRO.Value >= health.ValueRO.Max) continue;
                    health.ValueRW.Value = math.min(health.ValueRO.Max, health.ValueRO.Value + heal);
                }
                else if (type == DungeonPickupType.Item)
                {
                    DungeonItemType item = pickup.ValueRO.Item;
                    if (item == DungeonItemType.AugmentBox)
                        SystemAPI.GetSingletonRW<PlayerProgress>().ValueRW.BonusAugments++;
                    else if (SystemAPI.HasSingleton<PlayerItems>())
                    {
                        RefRW<PlayerItems> items = SystemAPI.GetSingletonRW<PlayerItems>();
                        uint bit = 1u << (int)item;
                        items.ValueRW.Owned |= bit;
                        items.ValueRW.Pending |= bit;
                    }
                    if (item == DungeonItemType.LuckyCoin && hasWallet)
                        SystemAPI.GetSingletonRW<DungeonState>().ValueRW.Coins += ItemTuning.LuckyCoinCoins;
                }
                else if (!hasWallet) continue;

                if (hasWallet)
                {
                    RefRW<DungeonState> wallet = SystemAPI.GetSingletonRW<DungeonState>();
                    wallet.ValueRW.Coins -= price;
                    if (type == DungeonPickupType.Coin) wallet.ValueRW.Coins++;
                    else if (type == DungeonPickupType.Key) wallet.ValueRW.Keys++;
                }

                SystemAPI.GetSingletonBuffer<EffectEvent>().Add(new EffectEvent
                {
                    Type = EffectType.Merge,
                    Position = pickup.ValueRO.Position,
                    Size = 1f,
                    Color = type == DungeonPickupType.Item ? DungeonLayout.ItemColorOf(pickup.ValueRO.Item) : DungeonLayout.PickupColor(type),
                });
                ecb.DestroyEntity(entity);
            }
        }
    }
}
