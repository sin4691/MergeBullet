using MergeBullet.Components;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MergeBullet.Systems
{
    /// <summary>
    /// 휴대폰 가상 조이스틱(TouchJoystick, UI)이 쓰는 이동 값. UI는 ECS를 직접 건드리지 않고 여기에만 쓰고,
    /// PlayerInputSystem이 키보드·게임패드와 똑같이 읽어 간다. 메인 스레드에서만 쓰고 읽는다.
    /// </summary>
    public static class VirtualStickInput
    {
        public static float2 Move;
        /// <summary>화면의 구르기 버튼을 눌렀다. PlayerInputSystem이 읽고 바로 지운다.</summary>
        public static bool Dodge;
    }

    /// <summary>
    /// 키보드·마우스·게임패드·가상 조이스틱 입력을 PlayerMoveInput 컴포넌트로 옮긴다.
    /// - 이동: WASD, 왼쪽 스틱, 가상 조이스틱
    /// - 조준: 방향키, 오른쪽 스틱, 마우스 오른쪽 버튼을 누른 채 커서 (없으면 자동 조준). 발사는 항상 자동
    /// - 구르기: Space·Shift, 패드 A·RB, 화면 구르기 버튼
    /// 에디터에서는 마우스 왼쪽 드래그가 가상 조이스틱이라 조준은 오른쪽 버튼에 둔다.
    /// Input System은 관리 코드(managed)라 Burst를 쓸 수 없어서, 입력 읽기만 이 시스템에 모으고
    /// 나머지 로직(이동·발사)은 Burst 시스템이 PlayerMoveInput 데이터만 보고 처리한다.
    /// </summary>
    [UpdateInGroup(typeof(SimulationSystemGroup), OrderFirst = true)]
    public partial struct PlayerInputSystem : ISystem
    {
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<PlayerMoveInput>();
        }

        public void OnUpdate(ref SystemState state)
        {
            var input = new PlayerMoveInput();
            float2 move = float2.zero;
            float2 aim = float2.zero;
            bool dodge = VirtualStickInput.Dodge;
            VirtualStickInput.Dodge = false;

            Keyboard keyboard = Keyboard.current;
            if (keyboard != null)
            {
                if (keyboard.wKey.isPressed) move.y += 1f;
                if (keyboard.sKey.isPressed) move.y -= 1f;
                if (keyboard.dKey.isPressed) move.x += 1f;
                if (keyboard.aKey.isPressed) move.x -= 1f;
                if (keyboard.upArrowKey.isPressed) aim.y += 1f;
                if (keyboard.downArrowKey.isPressed) aim.y -= 1f;
                if (keyboard.rightArrowKey.isPressed) aim.x += 1f;
                if (keyboard.leftArrowKey.isPressed) aim.x -= 1f;
                dodge |= keyboard.spaceKey.wasPressedThisFrame || keyboard.leftShiftKey.wasPressedThisFrame;
            }

            Gamepad gamepad = Gamepad.current;
            if (gamepad != null)
            {
                move += (float2)gamepad.leftStick.ReadValue();
                aim += (float2)gamepad.rightStick.ReadValue();
                dodge |= gamepad.buttonSouth.wasPressedThisFrame || gamepad.rightShoulder.wasPressedThisFrame;
            }

            Mouse mouse = Mouse.current;
            Camera camera = Camera.main;
            if (mouse != null && camera != null && mouse.rightButton.isPressed)
            {
                Vector3 world = camera.ScreenToWorldPoint(mouse.position.ReadValue());
                input.AimPoint = new float2(world.x, world.y);
                input.HasAimPoint = true;
            }

            move += VirtualStickInput.Move;

            // 대각선이 더 빠르지 않도록 길이를 1로 제한 (스틱의 살짝 기울임은 유지)
            float length = math.length(move);
            if (length > 1f) move /= length;

            input.Move = move;
            input.Aim = aim;
            input.Dodge = dodge;
            SystemAPI.SetSingleton(input);
        }
    }
}
