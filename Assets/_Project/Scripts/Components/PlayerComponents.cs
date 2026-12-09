using Unity.Entities;
using Unity.Mathematics;

namespace MergeBullet.Components
{
    /// <summary>플레이어 태그 겸 이동 속도·몸통 반지름.</summary>
    public struct Player : IComponentData
    {
        public float MoveSpeed;
        public float Radius;
    }

    /// <summary>
    /// 플레이어 체력. 적에게 닿으면 한 번 피해를 받고, InvulnerableDuration 동안은 다시 맞지 않는다(무적 시간).
    /// </summary>
    public struct PlayerHealth : IComponentData
    {
        public float Value;
        public float Max;
        public float InvulnerableDuration;
        /// <summary>남은 무적 시간. 0보다 크면 피해를 받지 않는다.</summary>
        public float InvulnerableTimer;
    }

    /// <summary>이번 프레임 입력. PlayerInputSystem이 채우고 이동·발사 시스템이 읽는다.</summary>
    public struct PlayerMoveInput : IComponentData
    {
        /// <summary>길이 0~1의 이동 방향.</summary>
        public float2 Move;
        /// <summary>조준 방향(방향키·오른쪽 스틱). 0이면 조준 입력 없음 → 가장 가까운 적을 자동 조준.</summary>
        public float2 Aim;
        /// <summary>마우스 오른쪽 버튼을 누른 동안: 이 월드 좌표를 향해 쏜다 (Aim보다 우선).</summary>
        public float2 AimPoint;
        public bool HasAimPoint;
        /// <summary>이번 프레임에 회피 구르기 버튼을 눌렀다.</summary>
        public bool Dodge;
    }

    /// <summary>
    /// 회피 구르기. 누르면 Duration 동안 이동 방향(없으면 바라보는 방향)으로 빠르게 미끄러지고 그동안 피해를 받지 않는다.
    /// 끝난 뒤 Cooldown 동안은 다시 구를 수 없다.
    /// </summary>
    public struct PlayerDodge : IComponentData
    {
        public float Speed;
        public float Duration;
        public float Cooldown;
        /// <summary>남은 구르기 시간. 0보다 크면 구르는 중 (무적).</summary>
        public float Timer;
        /// <summary>다음 구르기까지 남은 시간.</summary>
        public float CooldownTimer;
        public float2 Direction;

        public bool IsRolling => Timer > 0f;
    }

    /// <summary>
    /// 플레이어 위치 사본. 적 추적·조준 잡이 LocalTransform 대신 이걸 읽으면, 같은 잡에서 적의 LocalTransform을
    /// 쓰면서도 읽기/쓰기 충돌 없이 플레이어 위치를 볼 수 있다.
    /// </summary>
    public struct PlayerPosition : IComponentData
    {
        public float2 Value;
    }

    /// <summary>마지막으로 움직인 방향. 조준할 적이 없을 때 발사 방향으로 쓴다.</summary>
    public struct FacingDirection : IComponentData
    {
        public float2 Value;
    }

    /// <summary>일정 간격으로 레벨 1 총알을 쏘는 무기.</summary>
    public struct AutoFire : IComponentData
    {
        public Entity BulletPrefab;
        public float Interval;
        public float BulletSpeed;
        /// <summary>다음 발사까지 남은 시간.</summary>
        public float Cooldown;
        /// <summary>한 번에 쏘는 총알 수 (쌍둥이 총구 증강). 0·1이면 1발.</summary>
        public int ShotsPerVolley;
        /// <summary>쏘는 총알의 처음 레벨 (대구경 증강). 0·1이면 레벨 1.</summary>
        public int StartLevel;
    }
}
