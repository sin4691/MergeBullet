using MergeBullet.Components;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using UnityEngine;

namespace MergeBullet.Authoring
{
    /// <summary>SubScene 안의 Player 오브젝트에 붙인다. 이동·무기 설정을 플레이어 엔티티로 베이킹한다.</summary>
    public class PlayerAuthoring : MonoBehaviour
    {
        [Min(0f)] public float MoveSpeed = 6f;
        [Min(0.01f)] public float Radius = 0.3f;
        [Min(1f)] public float MaxHealth = 100f; // 사람들에게 익숙한 100 단위 (적 접촉 피해도 같은 비율)
        [Min(0f)] public float InvulnerableDuration = 0.8f;

        [Header("Dodge Roll")]
        // 0.22초 동안 초당 15칸 → 약 3.3칸을 무적으로 지나간다
        [Min(0f)] public float DodgeSpeed = 15f;
        [Min(0.01f)] public float DodgeDuration = 0.22f;
        [Min(0f)] public float DodgeCooldown = 0.6f;

        [Header("Gem Pickup")]
        [Min(0f)] public float MagnetRadius = 2.5f;
        [Min(0.01f)] public float PickupRadius = 0.5f;
        [Min(0f)] public float GemPullSpeed = 12f;

        [Header("Auto Fire")]
        public GameObject BulletPrefab;
        // 0.25초(초당 4발)는 합성 재료가 너무 빨리 쌓여 초반부터 레벨 4가 나왔다
        [Min(0.01f)] public float FireInterval = 0.5f;
        [Min(0f)] public float BulletSpeed = 7f;

        class Baker : Baker<PlayerAuthoring>
        {
            public override void Bake(PlayerAuthoring authoring)
            {
                Entity entity = GetEntity(TransformUsageFlags.Dynamic);
                AddComponent(entity, new Player { MoveSpeed = authoring.MoveSpeed, Radius = authoring.Radius });
                AddComponent(entity, new PlayerHealth
                {
                    Value = authoring.MaxHealth,
                    Max = authoring.MaxHealth,
                    InvulnerableDuration = authoring.InvulnerableDuration,
                });
                AddComponent(entity, new PlayerMoveInput());
                AddComponent(entity, new PlayerDodge
                {
                    Speed = authoring.DodgeSpeed,
                    Duration = authoring.DodgeDuration,
                    Cooldown = authoring.DodgeCooldown,
                });
                AddComponent(entity, new PlayerPosition { Value = ((float3)authoring.transform.position).xy });
                AddComponent(entity, new FacingDirection { Value = new float2(1f, 0f) });
                AddComponent(entity, new GemCollector
                {
                    MagnetRadius = authoring.MagnetRadius,
                    PickupRadius = authoring.PickupRadius,
                    PullSpeed = authoring.GemPullSpeed,
                });

                // 무적 시간 깜빡임: 원래 색을 기억해 두고 엔티티별 색 오버라이드로 하얀색과 번갈아 칠한다
                var renderer = GetComponent<MeshRenderer>();
                Material material = renderer != null ? renderer.sharedMaterial : null;
                DependsOn(material);
                float4 baseColor = AuthoringColor.LinearBaseColor(material);
                AddComponent(entity, new BaseColor { Value = baseColor });
                AddComponent(entity, new URPMaterialPropertyBaseColor { Value = baseColor });

                if (authoring.BulletPrefab == null) return;
                AddComponent(entity, new AutoFire
                {
                    BulletPrefab = GetEntity(authoring.BulletPrefab, TransformUsageFlags.Dynamic),
                    Interval = authoring.FireInterval,
                    BulletSpeed = authoring.BulletSpeed,
                });
            }
        }
    }
}
