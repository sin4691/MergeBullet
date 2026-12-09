using Unity.Entities;
using Unity.Mathematics;

namespace MergeBullet.Components
{
    /// <summary>
    /// 방 단위 던전 규칙 싱글톤 (Arena에서 베이킹). 이게 있으면 시간제 스폰·보스·30분 클리어 대신
    /// "방에 들어가면 문이 잠기고, 적을 다 잡으면 열린다 → 보스 방을 깨면 다음 층" 흐름으로 바뀐다.
    /// 방은 격자 칸 하나에 하나씩 놓이고, 시작 방이 원점(칸 0,0)이다.
    /// </summary>
    public struct DungeonSettings : IComponentData
    {
        /// <summary>방 안쪽(바닥) 크기. 벽은 이 바깥에 WallThickness만큼 붙는다.</summary>
        public float2 RoomSize;
        public float WallThickness;
        public float DoorWidth;
        public int MinRooms;
        public int MaxRooms;
        /// <summary>층이 하나 오를 때마다 방이 이만큼 늘어난다.</summary>
        public int RoomsPerFloor;
        /// <summary>마지막 층 보스를 잡으면 클리어.</summary>
        public int Floors;
        public int BaseEnemies;
        public int EnemiesPerFloor;
        /// <summary>방 하나를 깨면 떨어뜨리는 경험치 젬 수·값. 보물 방은 TreasureGems개.</summary>
        public int RewardGems;
        public int TreasureGems;
        public int GemValue;
        /// <summary>방을 깰 때 회복 하트가 떨어질 확률(0~1)과 하트 하나의 회복량.</summary>
        public float HeartChance;
        /// <summary>방을 깰 때 떨어지는 코인 수 범위와 열쇠가 떨어질 확률.</summary>
        public int MinRoomCoins;
        public int MaxRoomCoins;
        public float KeyChance;
        /// <summary>상점 가격 (코인).</summary>
        public int ShopItemPrice;
        public int ShopHeartPrice;
        public int ShopKeyPrice;
        /// <summary>적이 나오기 전 예고 시간. 보스는 1.5배.</summary>
        public float SpawnWarningTime;
        public float HeartHeal;
        /// <summary>0이면 판마다 다른 배치.</summary>
        public uint Seed;

        public Entity WallPrefab;
        /// <summary>방 안 장애물(돌). 없으면 벽 프리팹으로 그린다.</summary>
        public Entity RockPrefab;
        /// <summary>문·바닥 구멍·줍는 것(하트·아이템)도 이 1x1 큐브를 늘리고 색을 바꿔 그린다.</summary>
        public Entity DoorPrefab;
        public Entity FloorPrefab;
        public Entity GemPrefab;

        /// <summary>방 중심 사이 거리 (방 + 양쪽 벽). 옆방과 벽이 맞붙는다.</summary>
        public float2 Pitch => RoomSize + 2f * WallThickness;
    }

    /// <summary>던전 진행 상태 싱글톤. 재시작하면 1층부터 다시 만든다.</summary>
    public struct DungeonState : IComponentData
    {
        /// <summary>1부터.</summary>
        public int Floor;
        /// <summary>다음 프레임 처음에 이 층을 새로 만든다 (처음·재시작·다음 층).</summary>
        public bool Regenerate;
        /// <summary>층을 넘어갈 때: 남은 총알·적·젬을 지우고 플레이어를 시작 방으로.</summary>
        public bool ResetActors;
        /// <summary>플레이어가 서 있는 방 번호 (DungeonRoom 버퍼 위치). 카메라가 이 방 안에서만 움직인다.</summary>
        public int CurrentRoom;
        public float2 CurrentRoomCenter;
        /// <summary>문이 잠긴 전투 방 번호, 없으면 -1.</summary>
        public int ActiveRoom;
        /// <summary>문이 잠긴 뒤 지난 시간. 적 생성이 다음 프레임에 반영되므로 잠깐 뒤부터 "다 잡았나"를 본다.</summary>
        public float ActiveTime;
        /// <summary>보스를 잡으면 보스 방 가운데에 다음 층으로 내려가는 구멍이 열린다. 플레이어가 밟으면 다음 층.</summary>
        public bool HatchOpen;
        public float2 HatchPosition;
        public int RoomsCleared;
        public int RoomCount;
        /// <summary>깨야 하는 방 수 (시작·상점 방 제외). 난이도 진행도의 분모.</summary>
        public int ClearableRooms;
        /// <summary>이번 판 코인 (상점에서 쓴다). 층이 바뀌어도 남고, 판을 다시 시작하면 0.</summary>
        public int Coins;
        /// <summary>이번 판 열쇠 (상점 문을 연다).</summary>
        public int Keys;
        public Random Random;
    }

    public enum DungeonRoomType : byte
    {
        Normal,
        Start,
        Boss,
        Treasure,
        /// <summary>열쇠로 여는 방. 코인으로 물건을 산다.</summary>
        Shop,
    }

    /// <summary>방 하나 (DungeonState와 같은 엔티티의 버퍼). Doors는 옆방이 있는 쪽: 1 왼쪽, 2 오른쪽, 4 아래, 8 위.</summary>
    public struct DungeonRoom : IBufferElementData
    {
        public int2 Cell;
        public float2 Center;
        public DungeonRoomType Type;
        public byte Doors;
        public bool Cleared;
        /// <summary>한 번이라도 들어간 방. 미니맵은 들어간 방과 그 옆방만 보여 준다.</summary>
        public bool Visited;
        /// <summary>열쇠가 있어야 열리는 방(상점). 문이 늘 닫혀 있고, 열쇠를 가진 채 문에 닿으면 열린다.</summary>
        public bool KeyLocked;
    }

    /// <summary>항상 서 있는 벽 상자 (문 자리는 비어 있음). 전투 중이면 그 방의 문 상자를 더해 WallBox를 만든다.</summary>
    public struct DungeonWall : IBufferElementData
    {
        public float2 Center;
        public float2 HalfSize;
    }

    /// <summary>두 방 사이 문 (그림 엔티티). 둘 중 한 방이 전투 중이면 닫혀서 보이고 막는다.</summary>
    public struct DungeonDoor : IComponentData
    {
        public int RoomA;
        public int RoomB;
        public float2 Center;
        public float2 HalfSize;
    }

    /// <summary>
    /// 적이 나올 자리 예고. 방이 잠기면 적 대신 이 표시가 먼저 깔리고, Timer가 다 되면 그 자리에 적이 나온다.
    /// 플레이어가 어디서 나올지 보고 피하거나 미리 총알을 보낼 수 있게 한다.
    /// </summary>
    public struct SpawnTelegraph : IComponentData
    {
        public Entity Prefab;
        /// <summary>배율까지 곱한 최종 능력치 (예고를 만들 때 정해 둔다).</summary>
        public Enemy Stats;
        public float2 Position;
        /// <summary>나올 때 바라볼 곳 (예고를 깔 때의 플레이어 위치).</summary>
        public float2 FaceToward;
        public float Duration;
        /// <summary>남은 시간. 0이 되면 적이 나온다.</summary>
        public float Timer;
        /// <summary>표시 한 변 길이 (다 차올랐을 때).</summary>
        public float Size;
    }

    /// <summary>
    /// 던전 아이템 (보물 방·상점의 받침대에 놓인다). 줍는 순간 효과가 붙는 패시브. 수치는 Systems/ItemTuning.
    /// 증강 상자만 여러 번 나올 수 있고, 나머지는 판마다 한 번씩. PlayerItems의 비트 위치라 순서를 바꾸지 않는다.
    /// </summary>
    public enum DungeonItemType : byte
    {
        /// <summary>증강 하나를 고른다 (예전 보물 방 아이템).</summary>
        AugmentBox,
        SpareHeart,
        LightBoots,
        TriggerSpring,
        Whetstone,
        SpeedCoil,
        MagnetRing,
        Hourglass,
        ShockCore,
        IronSkin,
        LuckyCoin,
        ShadowStep,
        Count,
    }

    /// <summary>
    /// 이번 판에 주운 아이템 (1 &lt;&lt; DungeonItemType). 줍기(DungeonPickupSystem)가 Owned·Pending을 켜고,
    /// 능력치를 아는 ProgressionSystem이 Pending을 적용하고 끈다. 판을 다시 시작하면 0.
    /// </summary>
    public struct PlayerItems : IComponentData
    {
        public uint Owned;
        public uint Pending;

        public bool Has(DungeonItemType type) => (Owned & (1u << (int)type)) != 0;
    }

    public enum DungeonPickupType : byte
    {
        /// <summary>체력 회복. 체력이 가득이면 줍지 않는다.</summary>
        Heart,
        /// <summary>아이템 (DungeonPickup.Item 종류).</summary>
        Item,
        /// <summary>코인 1개.</summary>
        Coin,
        /// <summary>열쇠 1개.</summary>
        Key,
    }

    /// <summary>
    /// 바닥에 놓인 줍는 것. 위치를 여기 따로 두어, 줍기 검사가 LocalTransform(이동 잡들이 쓰는 타입)을 읽느라 잡을 기다리지 않게 한다.
    /// </summary>
    public struct DungeonPickup : IComponentData
    {
        public DungeonPickupType Type;
        public float2 Position;
        public float Radius;
        /// <summary>상점 물건이면 코인 가격, 아니면 0. 코인이 모자라면 닿아도 줍지 않는다.</summary>
        public int Price;
        /// <summary>Type이 Item일 때 어떤 아이템인지.</summary>
        public DungeonItemType Item;
    }

    /// <summary>던전이 만든 그림 조각(벽·문·바닥). 층을 다시 만들 때 모두 지운다.</summary>
    public struct DungeonPiece : IComponentData
    {
    }
}
