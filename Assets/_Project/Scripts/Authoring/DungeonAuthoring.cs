using MergeBullet.Components;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace MergeBullet.Authoring
{
    /// <summary>
    /// 방 단위 던전 규칙. Arena에 붙이면 시간제 생존 대신 방을 하나씩 깨며 내려가는 판이 된다.
    /// 벽·문·바닥 그림은 프리팹으로 받아 런타임에 층마다 새로 깐다 (MergeBullet/Setup/Dungeon 메뉴가 만든다).
    /// </summary>
    [DisallowMultipleComponent]
    public class DungeonAuthoring : MonoBehaviour
    {
        [Header("Room")]
        // 카메라 끝 시야(21x11.8)보다 조금 크게: 처음엔 방 안에서 카메라가 따라가고, 시야가 넓어지면 방 전체가 보인다
        public Vector2 RoomSize = new Vector2(22f, 12.5f);
        [Min(0.1f)] public float WallThickness = 0.5f;
        [Min(1f)] public float DoorWidth = 3f;

        [Header("Floor")]
        [Min(2)] public int MinRooms = 7;
        [Min(2)] public int MaxRooms = 9;
        [Min(0)] public int RoomsPerFloor = 2;
        [Min(1)] public int Floors = 3;
        // 0이면 판마다 다른 배치
        public uint Seed;

        [Header("Combat")]
        [Min(1)] public int BaseEnemies = 6;
        [Min(0)] public int EnemiesPerFloor = 3;
        // 방이 잠기고 적이 실제로 나오기까지 (그동안 나올 자리에 붉은 표시)
        [Min(0f)] public float SpawnWarningTime = 0.9f;

        [Header("Rewards")]
        [Min(0)] public int RewardGems = 6;
        [Min(0)] public int TreasureGems = 30;
        [Min(1)] public int GemValue = 2;
        // 방을 깰 때 회복 하트가 떨어질 확률과 하트 하나의 회복량 (최대 체력 100 기준)
        [Range(0f, 1f)] public float HeartChance = 0.35f;
        [Min(0f)] public float HeartHeal = 20f;
        // 방을 깰 때 코인 개수(최소~최대)와 열쇠 확률. 보물 방에는 열쇠가 하나 늘 있다
        [Min(0)] public int MinRoomCoins = 1;
        [Min(0)] public int MaxRoomCoins = 3;
        [Range(0f, 1f)] public float KeyChance = 0.15f;

        [Header("Shop")]
        [Min(0)] public int ShopItemPrice = 7;
        [Min(0)] public int ShopHeartPrice = 3;
        [Min(0)] public int ShopKeyPrice = 5;

        [Header("Prefabs")]
        public GameObject WallPrefab;
        public GameObject RockPrefab;
        public GameObject DoorPrefab;
        public GameObject FloorPrefab;
        public GameObject GemPrefab;

        class Baker : Baker<DungeonAuthoring>
        {
            public override void Bake(DungeonAuthoring authoring)
            {
                Entity entity = GetEntity(TransformUsageFlags.None);
                AddComponent(entity, new DungeonSettings
                {
                    RoomSize = authoring.RoomSize,
                    WallThickness = authoring.WallThickness,
                    DoorWidth = authoring.DoorWidth,
                    MinRooms = authoring.MinRooms,
                    MaxRooms = math.max(authoring.MinRooms, authoring.MaxRooms),
                    RoomsPerFloor = authoring.RoomsPerFloor,
                    Floors = authoring.Floors,
                    BaseEnemies = authoring.BaseEnemies,
                    EnemiesPerFloor = authoring.EnemiesPerFloor,
                    RewardGems = authoring.RewardGems,
                    TreasureGems = authoring.TreasureGems,
                    GemValue = authoring.GemValue,
                    HeartChance = authoring.HeartChance,
                    SpawnWarningTime = authoring.SpawnWarningTime,
                    MinRoomCoins = authoring.MinRoomCoins,
                    MaxRoomCoins = math.max(authoring.MinRoomCoins, authoring.MaxRoomCoins),
                    KeyChance = authoring.KeyChance,
                    ShopItemPrice = authoring.ShopItemPrice,
                    ShopHeartPrice = authoring.ShopHeartPrice,
                    ShopKeyPrice = authoring.ShopKeyPrice,
                    HeartHeal = authoring.HeartHeal,
                    Seed = authoring.Seed,
                    WallPrefab = Prefab(authoring.WallPrefab),
                    RockPrefab = Prefab(authoring.RockPrefab),
                    DoorPrefab = Prefab(authoring.DoorPrefab),
                    FloorPrefab = Prefab(authoring.FloorPrefab),
                    GemPrefab = Prefab(authoring.GemPrefab),
                });
                AddComponent(entity, new DungeonState { Floor = 1, Regenerate = true, CurrentRoom = -1, ActiveRoom = -1 });
                AddComponent(entity, new PlayerItems());
                AddBuffer<DungeonRoom>(entity);
                AddBuffer<DungeonWall>(entity);
            }

            Entity Prefab(GameObject prefab)
                => prefab != null ? GetEntity(prefab, TransformUsageFlags.Dynamic) : Entity.Null;
        }
    }
}
