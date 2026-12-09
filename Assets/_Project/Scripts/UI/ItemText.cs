using MergeBullet.Components;
using MergeBullet.Systems;

namespace MergeBullet.UI
{
    /// <summary>던전 아이템 이름·설명 문구 (문자열 표 "item.{종류}.name/desc"). 수치는 ItemTuning에서 넣어 표와 실제 효과가 어긋나지 않게 한다.</summary>
    public static class ItemText
    {
        public static string Name(DungeonItemType type) => L10n.Get($"item.{type}.name");

        public static string Description(DungeonItemType type)
        {
            string key = $"item.{type}.desc";
            switch (type)
            {
                case DungeonItemType.SpareHeart: return L10n.Get(key, (int)ItemTuning.SpareHeartHealth);
                case DungeonItemType.LightBoots:
                    return L10n.Get(key, L10n.Percent(ItemTuning.LightBootsSpeed), L10n.Percent(1f - ItemTuning.LightBootsCooldown));
                case DungeonItemType.TriggerSpring: return L10n.Get(key, L10n.Percent(1f - ItemTuning.TriggerSpringInterval));
                case DungeonItemType.Whetstone: return L10n.Get(key, L10n.Percent(ItemTuning.WhetstoneDamage));
                case DungeonItemType.SpeedCoil: return L10n.Get(key, L10n.Percent(ItemTuning.SpeedCoilSpeed));
                case DungeonItemType.MagnetRing: return L10n.Get(key, L10n.Percent(ItemTuning.MagnetRingRadius));
                case DungeonItemType.Hourglass: return L10n.Get(key, L10n.Percent(ItemTuning.HourglassLifetime));
                case DungeonItemType.ShockCore: return L10n.Get(key, ItemTuning.ShockCoreEffect.ToString("0.#"));
                case DungeonItemType.IronSkin:
                    return L10n.Get(key, L10n.Percent(ItemTuning.IronSkinInvulnerable - 1f), (int)ItemTuning.IronSkinHealth);
                case DungeonItemType.LuckyCoin:
                    return L10n.Get(key, ItemTuning.LuckyCoinCoins, L10n.Percent(ItemTuning.LuckyCoinChance));
                case DungeonItemType.ShadowStep: return L10n.Get(key, L10n.Percent(ItemTuning.ShadowStepDuration - 1f));
                default: return L10n.Get(key);
            }
        }
    }
}
