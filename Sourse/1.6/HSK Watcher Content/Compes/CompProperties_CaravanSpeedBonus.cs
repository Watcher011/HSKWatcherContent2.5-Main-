using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace HSK.Watcher.Content
{
    // Параметры, задаваемые в XML
    public class CompProperties_CaravanSpeedBonus : CompProperties
    {
        // 1.15 = караван движется на 15% быстрее
        public float speedMultiplier = 1f;

        public CompProperties_CaravanSpeedBonus()
        {
            compClass = typeof(CompCaravanSpeedBonus);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string error in base.ConfigErrors(parentDef))
            {
                yield return error;
            }

            if (speedMultiplier < 1f)
            {
                yield return "CompProperties_CaravanSpeedBonus: speedMultiplier must be >= 1";
            }
        }

        // Строка в окне информации о предмете
        public override IEnumerable<StatDrawEntry> SpecialDisplayStats(StatRequest req)
        {
            foreach (StatDrawEntry entry in base.SpecialDisplayStats(req))
            {
                yield return entry;
            }

            yield return new StatDrawEntry(
                StatCategoryDefOf.BasicsNonPawn,
                "Caravan speed bonus",
                "+" + (speedMultiplier - 1f).ToStringPercent(),
                "A caravan carrying this item travels faster on the world map. Only the strongest bonus applies.",
                1000);
        }
    }

    public class CompCaravanSpeedBonus : ThingComp
    {
        public CompProperties_CaravanSpeedBonus Props
        {
            get { return (CompProperties_CaravanSpeedBonus)props; }
        }
    }

    public static class CaravanSpeedBonusUtility
    {
        // Ищет в инвентарях каравана предмет с самым большим бонусом (бонусы не складываются)
        public static Thing FindBestItem(Caravan caravan, out float multiplier)
        {
            Thing bestItem = null;
            multiplier = 1f;

            List<Pawn> pawns = caravan.PawnsListForReading;
            for (int i = 0; i < pawns.Count; i++)
            {
                if (pawns[i].inventory == null)
                {
                    continue;
                }

                ThingOwner<Thing> items = pawns[i].inventory.innerContainer;
                for (int j = 0; j < items.Count; j++)
                {
                    CompCaravanSpeedBonus comp = items[j].TryGetComp<CompCaravanSpeedBonus>();
                    if (comp != null && comp.Props.speedMultiplier > multiplier)
                    {
                        multiplier = comp.Props.speedMultiplier;
                        bestItem = items[j];
                    }
                }
            }

            return bestItem;
        }
    }

    // Меньше тиков на перемещение = быстрее караван.
    // Патчится вручную только один метод, без PatchAll и атрибутов [HarmonyPatch]
    [StaticConstructorOnStartup]
    public static class Patch_CaravanTicksPerMove_ItemBonus
    {
        static Patch_CaravanTicksPerMove_ItemBonus()
        {
            MethodInfo original = AccessTools.Method(typeof(CaravanTicksPerMoveUtility),
                nameof(CaravanTicksPerMoveUtility.GetTicksPerMove),
                new[] { typeof(Caravan), typeof(StringBuilder) });

            if (original == null)
            {
                Log.Error("[Watcher] CaravanTicksPerMoveUtility.GetTicksPerMove not found, caravan speed bonus disabled.");
                return;
            }

            Harmony harmony = new Harmony("HSK.Watcher.Content.CaravanSpeedBonus");
            harmony.Patch(original, postfix: new HarmonyMethod(
                typeof(Patch_CaravanTicksPerMove_ItemBonus), nameof(Postfix)));
        }

        public static void Postfix(Caravan caravan, StringBuilder explanation, ref int __result)
        {
            if (caravan == null)
            {
                return;
            }

            float multiplier;
            Thing item = CaravanSpeedBonusUtility.FindBestItem(caravan, out multiplier);
            if (item == null)
            {
                return;
            }

            __result = Mathf.Max(1, Mathf.RoundToInt(__result / multiplier));

            // Подсказка скорости каравана
            if (explanation != null)
            {
                float tilesPerDay = (float)GenDate.TicksPerDay / __result;
                explanation.AppendLine();
                explanation.AppendLine();
                explanation.Append(item.LabelCapNoCount + ": x" + multiplier.ToString("0.##")
                    + " = " + tilesPerDay.ToString("0.#") + " " + "TilesPerDay".Translate());
            }
        }
    }

    // Автовыбор предмета вместе с припасами в окне сбора каравана.
    // Метод приватный, поэтому указан строкой
    [StaticConstructorOnStartup]
    public static class Patch_FormCaravan_AutoSelectSpeedItem
    {
        static Patch_FormCaravan_AutoSelectSpeedItem()
        {
            MethodInfo original = AccessTools.Method(typeof(Dialog_FormCaravan),
                "SelectApproximateBestTravelSupplies");

            if (original == null)
            {
                Log.Error("[Watcher] Dialog_FormCaravan.SelectApproximateBestTravelSupplies not found, speed item auto-select disabled.");
                return;
            }

            Harmony harmony = new Harmony("HSK.Watcher.Content.CaravanSpeedBonus");
            harmony.Patch(original, postfix: new HarmonyMethod(
                typeof(Patch_FormCaravan_AutoSelectSpeedItem), nameof(Postfix)));
        }

        // ___transferables - поле transferables самого окна
        public static void Postfix(List<TransferableOneWay> ___transferables)
        {
            if (___transferables == null)
            {
                return;
            }

            TransferableOneWay best = null;
            float bestMultiplier = 1f;

            for (int i = 0; i < ___transferables.Count; i++)
            {
                TransferableOneWay transferable = ___transferables[i];
                if (!transferable.HasAnyThing)
                {
                    continue;
                }

                CompProperties_CaravanSpeedBonus props =
                    transferable.ThingDef.GetCompProperties<CompProperties_CaravanSpeedBonus>();
                if (props != null && props.speedMultiplier > bestMultiplier)
                {
                    bestMultiplier = props.speedMultiplier;
                    best = transferable;
                }
            }

            // Достаточно одной штуки: бонусы не складываются
            if (best != null && best.CountToTransfer < 1)
            {
                best.AdjustTo(1);
            }
        }
    }
}