using MergeBullet.Components;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace MergeBullet.Systems
{
    /// <summary>
    /// 입력대로 플레이어를 움직이고 아레나 밖으로 나가지 않게 막는다. 움직였으면 바라보는 방향을 갱신한다.
    /// 회피 구르기 중에는 입력 대신 구르기 방향·속도로 움직인다 (벽·닫힌 문은 그대로 막는다).
    /// </summary>
    [UpdateAfter(typeof(PlayerInputSystem))]
    [BurstCompile]
    public partial struct PlayerMoveSystem : ISystem
    {
        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<ArenaBounds>();
            state.RequireForUpdate<WallBox>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            new PlayerMoveJob
            {
                DeltaTime = SystemAPI.Time.DeltaTime,
                Arena = SystemAPI.GetSingleton<ArenaBounds>(),
                Walls = SystemAPI.GetSingletonBuffer<WallBox>(true).AsNativeArray(),
            }.Schedule();
        }
    }

    [BurstCompile]
    partial struct PlayerMoveJob : IJobEntity
    {
        public float DeltaTime;
        public ArenaBounds Arena;
        [ReadOnly] public NativeArray<WallBox> Walls;

        void Execute(ref LocalTransform transform, ref PlayerPosition playerPosition, ref FacingDirection facing,
            ref PlayerDodge dodge, in Player player, in PlayerMoveInput input)
        {
            dodge.CooldownTimer = math.max(dodge.CooldownTimer - DeltaTime, 0f);
            if (!dodge.IsRolling && input.Dodge && dodge.CooldownTimer <= 0f)
            {
                // 이동 중이면 그 방향, 서 있으면 바라보는 방향으로 구른다
                dodge.Direction = math.lengthsq(input.Move) > 0.01f ? math.normalize(input.Move) : facing.Value;
                dodge.Timer = dodge.Duration;
                dodge.CooldownTimer = dodge.Duration + dodge.Cooldown;
            }

            float2 velocity = input.Move * player.MoveSpeed;
            if (dodge.IsRolling)
            {
                velocity = dodge.Direction * dodge.Speed;
                dodge.Timer = math.max(dodge.Timer - DeltaTime, 0f);
            }

            float2 limit = Arena.HalfSize - player.Radius;
            float2 position = math.clamp(transform.Position.xy + velocity * DeltaTime,
                Arena.Center - limit, Arena.Center + limit);
            // 벽 덩어리·닫힌 문은 지나가지 못한다 (밀려난다)
            WallCollision.PushOut(ref position, player.Radius, Walls);
            transform.Position = new float3(position, transform.Position.z);
            playerPosition.Value = position;

            if (math.lengthsq(input.Move) > 0.01f)
                facing.Value = math.normalize(input.Move);
        }
    }
}
