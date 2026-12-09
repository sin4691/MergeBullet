using MergeBullet.Components;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;

namespace MergeBullet.Systems
{
    /// <summary>BulletSpawner가 있으면 레벨 1 총알을 한 번에 생성하고, 다시 돌지 않도록 스포너를 제거한다.</summary>
    [BurstCompile]
    public partial struct BulletSpawnSystem : ISystem
    {
        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<BulletSpawner>();
            state.RequireForUpdate<ArenaBounds>();
            state.RequireForUpdate<BulletLevelSettings>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            // 시작 시 한 번만 돈다. 순서가 정해져 있지 않아 카메라 잡(CameraFollowJob)이 CameraView를 쓰는 중일 수 있으므로
            // 먼저 끝낸다 (어차피 아래 Instantiate가 구조 변경이라 모든 잡을 기다린다)
            state.CompleteDependency();
            Entity spawnerEntity = SystemAPI.GetSingletonEntity<BulletSpawner>();
            BulletSpawner spawner = SystemAPI.GetSingleton<BulletSpawner>();
            BulletLevelSettings levels = SystemAPI.GetSingleton<BulletLevelSettings>();

            const int level = 1;
            float radius = BulletLevelUtility.RadiusOf(level, levels);
            float4 color = BulletLevelUtility.ColorOf(level, levels);
            bool hasView = SystemAPI.TryGetSingleton(out CameraView view);
            BulletArea.Get(SystemAPI.GetSingleton<ArenaBounds>(), hasView, view, out float2 areaCenter, out float2 areaHalf);
            // 던전이면 시작 방(원점) 안에만 뿌린다 (전체 경계에 뿌리면 다른 방·벽 속에 흩어진다)
            if (SystemAPI.TryGetSingleton(out DungeonSettings dungeon))
            {
                areaCenter = float2.zero;
                areaHalf = dungeon.RoomSize * 0.5f;
            }
            float2 spawnHalf = areaHalf - radius;

            // 프리팹 복제는 구조 변경이라 메인 스레드에서 한 번에 처리한다 (시작 시 1회뿐이라 비용 무시 가능)
            NativeArray<Entity> bullets = state.EntityManager.Instantiate(spawner.Prefab, spawner.Count, Allocator.Temp);
            var random = Random.CreateFromIndex(spawner.Seed);

            foreach (Entity bullet in bullets)
            {
                float2 position = areaCenter + random.NextFloat2(-spawnHalf, spawnHalf);
                math.sincos(random.NextFloat(0f, 2f * math.PI), out float sin, out float cos);

                SystemAPI.SetComponent(bullet, LocalTransform.FromPositionRotationScale(
                    new float3(position, 0f), quaternion.identity, radius * 2f));
                SystemAPI.SetComponent(bullet, new Bullet { Level = level, Radius = radius });
                SystemAPI.SetComponent(bullet, new BulletVelocity { Value = new float2(cos, sin) * spawner.Speed });
                SystemAPI.SetComponent(bullet, new URPMaterialPropertyBaseColor { Value = color });
            }

            state.EntityManager.RemoveComponent<BulletSpawner>(spawnerEntity);
        }
    }
}
