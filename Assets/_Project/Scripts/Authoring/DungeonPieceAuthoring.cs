using MergeBullet.Components;
using Unity.Entities;
using UnityEngine;

namespace MergeBullet.Authoring
{
    /// <summary>
    /// 던전 벽·문·바닥 프리팹에 붙인다. 크기가 제각각이라 늘려 그릴 수 있게(PostTransformMatrix) 굽고, 층을 다시 만들 때 지울 수 있게 표시한다.
    /// </summary>
    public class DungeonPieceAuthoring : MonoBehaviour
    {
        class Baker : Baker<DungeonPieceAuthoring>
        {
            public override void Bake(DungeonPieceAuthoring authoring)
            {
                Entity entity = GetEntity(TransformUsageFlags.Dynamic | TransformUsageFlags.NonUniformScale);
                AddComponent<DungeonPiece>(entity);
            }
        }
    }
}
