using System.Collections.Generic;
using System.Linq;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace HSK.Watcher.Content.Incident
{
    // ============================================================================
    //  «Ультиматум пиратов»
    //  Пираты выбирают самое дорогое имущество игрока и требуют выкуп. Письмо с вариантами:
    //    1) заплатить серебром (проверяется, что серебра хватает),
    //    2) отдать требуемое имущество,
    //    3) отказаться (или не ответить до конца срока).
    //  Исходы не детерминированы:
    //    - после оплаты: пираты уходят с добычей ИЛИ им "мало" - забирают взятое и всё равно нападают;
    //    - после отказа: пираты нападают ИЛИ отступают (это был блеф).
    // ============================================================================

    public class IncidentWorker_PirateUltimatum : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms)
        {
            if (!base.CanFireNowSub(parms)) return false;

            Map map = parms.target as Map;
            if (map == null || map.mapPawns.FreeColonistsSpawnedCount == 0) return false;
            if (PirateUltimatumUtil.HasPending()) return false;           // один ультиматум за раз
            if (PirateUltimatumUtil.PickFaction() == null) return false;

            return PirateUltimatumUtil.TryBuildDemand(map, out _, out _);
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            Map map = parms.target as Map;
            return map != null && PirateUltimatumUtil.SendUltimatum(map);
        }

        [DebugAction("Incidents", "Pirate Ultimatum (HSK)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void DebugStart()
        {
            Map map = Find.CurrentMap;
            if (map == null) return;
            if (!PirateUltimatumUtil.SendUltimatum(map))
                Messages.Message("Pirate ultimatum failed to start (no hostile faction or no valuable items).", MessageTypeDefOf.RejectInput, false);
        }
    }

    // ------------------------------------------------------------------------------------------
    //  Письмо с выбором
    // ------------------------------------------------------------------------------------------
    public class ChoiceLetter_PirateUltimatum : ChoiceLetter
    {
        public Map map;
        public Faction faction;
        public int silverAmount;
        public List<Thing> demanded = new List<Thing>();
        public int deadlineTick;
        public int variant = 1;                          // какое из мафиозных писем пришло (1..PirateUltimatumUtil.VariantCount)

        /// <summary>Ключ перевода для текущего варианта письма: HSKUlt_V{n}_{suffix}.</summary>
        public string Key(string suffix) => "HSKUlt_V" + variant + "_" + suffix;

        private DiaOption OptionSilver
        {
            get
            {
                // Подпись короткая — длинный текст вылезает за край диалога и налезает
                // на соседние варианты. Сумма и так указана в тексте письма.
                var option = new DiaOption(Key("Option_Silver").Translate(((float)silverAmount).ToStringMoney()).ToString())
                {
                    action = PaySilver,
                    resolveTree = true
                };
                int have = PirateUltimatumUtil.CountSilver(map);
                if (have < silverAmount)
                    option.Disable("HSKUlt_NoSilver".Translate(have).ToString());
                return option;
            }
        }

        private DiaOption OptionItems
        {
            get
            {
                // Список имущества НЕ в подписи — он в тексте письма и в "Подробностях",
                // иначе кнопка не помещается в окно.
                var option = new DiaOption(Key("Option_Items").Translate().ToString())
                {
                    action = PayItems,
                    resolveTree = true
                };
                if (!PirateUltimatumUtil.AllAvailable(demanded, map))
                    option.Disable("HSKUlt_NoItems".Translate().ToString());
                return option;
            }
        }

        private DiaOption OptionRefuse =>
            new DiaOption(Key("Option_Refuse").Translate().ToString())
            {
                action = Refuse,
                resolveTree = true
            };

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                if (ArchivedOnly)
                {
                    yield return Option_Close;
                    yield break;
                }
                yield return OptionSilver;
                yield return OptionItems;
                yield return OptionRefuse;
                yield return Option_Postpone;
            }
        }

        private void PaySilver()
        {
            if (!PirateUltimatumUtil.TakeSilver(map, silverAmount))
            {
                Messages.Message("HSKUlt_NoSilver".Translate(PirateUltimatumUtil.CountSilver(map)), MessageTypeDefOf.RejectInput, false);
                return;
            }
            Find.LetterStack.RemoveLetter(this);
            PirateUltimatumUtil.ResolvePaid(this, true);
        }

        private void PayItems()
        {
            if (!PirateUltimatumUtil.AllAvailable(demanded, map))
            {
                Messages.Message("HSKUlt_NoItems".Translate(), MessageTypeDefOf.RejectInput, false);
                return;
            }
            foreach (Thing t in demanded.ToList())
                if (!t.Destroyed) t.Destroy();

            Find.LetterStack.RemoveLetter(this);
            PirateUltimatumUtil.ResolvePaid(this, false);
        }

        private void Refuse()
        {
            Find.LetterStack.RemoveLetter(this);
            PirateUltimatumUtil.ResolveRefused(this, false);
        }

        /// <summary>Срок вышел - то же самое, что отказ.</summary>
        public void Expire()
        {
            Find.LetterStack.RemoveLetter(this);
            if (map != null && Find.Maps.Contains(map))
                PirateUltimatumUtil.ResolveRefused(this, true);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref map, "map");
            Scribe_References.Look(ref faction, "faction");
            Scribe_Values.Look(ref silverAmount, "silverAmount", 0);
            Scribe_Values.Look(ref deadlineTick, "deadlineTick", 0);
            Scribe_Values.Look(ref variant, "variant", 1);
            Scribe_Collections.Look(ref demanded, "demanded", LookMode.Reference);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (demanded == null) demanded = new List<Thing>();
                demanded.RemoveAll(t => t == null);
            }
        }
    }

    /// <summary>Следит за сроком: письмо без ответа считается отказом.</summary>
    public class GameComponent_PirateUltimatum : GameComponent
    {
        public GameComponent_PirateUltimatum(Game game) { }

        public override void GameComponentTick()
        {
            int now = Find.TickManager.TicksGame;
            if (now % 250 != 0) return;

            foreach (ChoiceLetter_PirateUltimatum letter in
                     Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_PirateUltimatum>().ToList())
            {
                if (now >= letter.deadlineTick) letter.Expire();
            }
        }
    }

    // ------------------------------------------------------------------------------------------
    //  Логика: требование, оплата, исходы
    // ------------------------------------------------------------------------------------------
    internal static class PirateUltimatumUtil
    {
        // ---- требование ----
        private const float DemandWealthFractionMin = 0.05f;   // доля стоимости имущества колонии
        private const float DemandWealthFractionMax = 0.10f;
        private const float MinDemand = 800f;
        private const float MaxDemand = 12000f;
        private const float MinItemValue = 150f;               // мелочь пираты не берут
        private const int MaxDemandedItems = 4;
        public const int VariantCount = 4;                 // мафиозных писем (HSKUlt_V1..V4_*)
        private const int DeadlineTicks = 30000;               // ~12 часов на раздумья

        // ---- вероятности исходов ----
        private const float ChanceNotEnoughSilver = 0.20f;     // заплатили, но "этого мало"
        private const float ChanceNotEnoughItems = 0.30f;      // имуществом чаще недовольны
        private const float ChanceBluff = 0.35f;               // отказ -> пираты отступили
        private const float RaidMultiplierNotEnough = 1.25f;   // разозлились
        private const float RaidMultiplierRefused = 1.0f;

        public static Faction PickFaction()
        {
            Faction pirates = Find.FactionManager.FirstFactionOfDef(FactionDefOf.Pirate);
            if (pirates != null && !pirates.defeated && pirates.HostileTo(Faction.OfPlayer))
                return pirates;
            return Find.FactionManager.RandomEnemyFaction(false, false, false, TechLevel.Undefined);
        }

        /// <summary>
        /// Проигрывает звук по имени SoundDef поверх камеры (слышно с любой карты).
        /// Нет такой дефы - ничего не происходит, так что звуки можно добавлять по мере появления файлов.
        /// </summary>
        public static void PlaySound(string defName)
        {
            SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail(defName);
            if (sound != null) sound.PlayOneShotOnCamera(null);
        }

        public static bool HasPending() =>
            Find.LetterStack.LettersListForReading.Any(l => l is ChoiceLetter_PirateUltimatum);

        private static float ThingValue(Thing t) => t.MarketValue * t.stackCount;

        public static bool TryBuildDemand(Map map, out List<Thing> items, out int silver)
        {
            items = new List<Thing>();
            silver = 0;

            List<Thing> pool = map.listerThings.AllThings
                .Where(t => t.def.category == ThingCategory.Item
                            && t.def != ThingDefOf.Silver
                            && !(t is Corpse)
                            && t.Spawned
                            && !t.def.destroyOnDrop
                            && t.def.tradeability != Tradeability.None
                            && !t.Position.Fogged(map)
                            && ThingValue(t) >= MinItemValue)
                .ToList();
            if (pool.Count == 0) return false;

            float target = Mathf.Clamp(
                map.wealthWatcher.WealthItems * Rand.Range(DemandWealthFractionMin, DemandWealthFractionMax),
                MinDemand, MaxDemand);

            float sum = 0f;
            while (items.Count < MaxDemandedItems && sum < target && pool.Count > 0)
            {
                // чем дороже вещь, тем охотнее её выбирают
                if (!pool.TryRandomElementByWeight(t => Mathf.Pow(ThingValue(t), 1.3f), out Thing chosen)) break;
                pool.Remove(chosen);
                items.Add(chosen);
                sum += ThingValue(chosen);
            }

            if (sum < MinDemand) return false;

            silver = Mathf.Max(100, Mathf.RoundToInt(sum / 10f) * 10);
            return true;
        }

        public static bool SendUltimatum(Map map)
        {
            Faction faction = PickFaction();
            if (faction == null || HasPending()) return false;
            if (!TryBuildDemand(map, out List<Thing> items, out int silver)) return false;

            int deadline = Find.TickManager.TicksGame + DeadlineTicks;

            int variant = Rand.RangeInclusive(1, VariantCount);
            string prefix = "HSKUlt_V" + variant + "_";

            // Текст письма должен быть КОРОТКИМ - диалог не скроллится.
            var letter = LetterMaker.MakeLetter(
                (prefix + "Label").Translate(),
                (prefix + "Text").Translate(DescribeItems(items), ((float)silver).ToStringMoney(), DeadlineTicks.ToStringTicksToPeriod()),
                DefDatabase<LetterDef>.GetNamed("HSK_PirateUltimatum"),
                faction) as ChoiceLetter_PirateUltimatum;
            if (letter == null) return false;

            letter.map = map;
            letter.faction = faction;
            letter.silverAmount = silver;
            letter.demanded = items;
            letter.deadlineTick = deadline;
            letter.variant = variant;

            Find.LetterStack.ReceiveLetter(letter);
            PlaySound("HSK_Ultimatum_Call");               // звонок/голос при получении ультиматума
            return true;
        }

        // ---- помощники ----
        public static string DescribeItems(List<Thing> items) =>
            GenText.ToCommaList(items.Where(t => t != null).Select(t => t.LabelCap.ToString()));

        public static bool AllAvailable(List<Thing> items, Map map) =>
            items.Count > 0 && items.All(t => t != null && !t.Destroyed && t.Spawned && t.Map == map);

        public static int CountSilver(Map map)
        {
            if (map == null) return 0;
            return map.listerThings.ThingsOfDef(ThingDefOf.Silver)
                .Where(t => !t.IsForbidden(Faction.OfPlayer))
                .Sum(t => t.stackCount);
        }

        public static bool TakeSilver(Map map, int amount)
        {
            if (map == null || CountSilver(map) < amount) return false;

            int left = amount;
            foreach (Thing stack in map.listerThings.ThingsOfDef(ThingDefOf.Silver)
                         .Where(t => !t.IsForbidden(Faction.OfPlayer))
                         .OrderByDescending(t => t.stackCount)
                         .ToList())
            {
                int n = Mathf.Min(left, stack.stackCount);
                stack.SplitOff(n).Destroy();
                left -= n;
                if (left <= 0) break;
            }
            return left <= 0;
        }

        // ---- исходы ----
        public static void ResolvePaid(ChoiceLetter_PirateUltimatum u, bool withSilver)
        {
            string kind = withSilver ? "Silver" : "Items";
            float chanceNotEnough = withSilver ? ChanceNotEnoughSilver : ChanceNotEnoughItems;

            if (Rand.Chance(chanceNotEnough))
            {
                // взяли, пересчитали, решили, что мало
                Find.LetterStack.ReceiveLetter(
                    u.Key("NotEnough_Label").Translate(),
                    u.Key("NotEnough_" + kind).Translate(),
                    LetterDefOf.ThreatBig);
                PlaySound("HSK_Ultimatum_Attack");
                LaunchRaid(u, RaidMultiplierNotEnough);
            }
            else
            {
                Find.LetterStack.ReceiveLetter(
                    u.Key("Satisfied_Label").Translate(),
                    u.Key("Satisfied_" + kind).Translate(),
                    LetterDefOf.NeutralEvent);
                PlaySound("HSK_Ultimatum_Deal");
            }
        }

        public static void ResolveRefused(ChoiceLetter_PirateUltimatum u, bool expired)
        {
            string kind = expired ? "Expired" : "Refused";

            if (Rand.Chance(ChanceBluff))
            {
                Find.LetterStack.ReceiveLetter(
                    u.Key("Bluff_Label").Translate(),
                    u.Key("Bluff_" + kind).Translate(),
                    LetterDefOf.PositiveEvent);
            }
            else
            {
                Find.LetterStack.ReceiveLetter(
                    u.Key("Attack_Label").Translate(),
                    u.Key("Attack_" + kind).Translate(),
                    LetterDefOf.ThreatBig);
                PlaySound("HSK_Ultimatum_Attack");
                LaunchRaid(u, RaidMultiplierRefused);
            }
        }

        private static void LaunchRaid(ChoiceLetter_PirateUltimatum u, float pointsMultiplier)
        {
            Map map = u.map;
            Faction faction = u.faction;
            if (map == null || !Find.Maps.Contains(map)) return;

            if (TryRaid(map, faction, pointsMultiplier)) return;
            if (faction != null && TryRaid(map, null, pointsMultiplier)) return;   // запасной вариант: игра подберёт фракцию сама

            Messages.Message(u.Key("RaidFailed").Translate(), MessageTypeDefOf.NeutralEvent, false);
        }

        private static bool TryRaid(Map map, Faction faction, float pointsMultiplier)
        {
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            parms.faction = faction;
            parms.forced = true;
            parms.points = Mathf.Clamp(parms.points * pointsMultiplier, 200f, 10000f);
            parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            parms.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
            return IncidentDefOf.RaidEnemy.Worker.TryExecute(parms);
        }
    }
}