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
    //  «Галактические космические учения»
    //  1) уведомление об учениях
    //  2) обстрел по площади: снаряды планируются в ArtilleryScheduler (тот же механизм, что в
    //     IncidentWorker_ArtilleryPreparation) и вылетают как настоящие снаряды (CE-снаряды с края карты
    //     или ваниль-снаряд с небесной точки), так что траектория и взрыв отрисовываются как в артобстреле
    //  3) акт о нештатной ситуации + дроп-под с компенсацией (оружие и броня по тегам)
    // ============================================================================

    public class IncidentWorker_SpaceExercises : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms)
        {
            if (!base.CanFireNowSub(parms)) return false;

            Map map = parms.target as Map;
            if (map == null || map.mapPawns.FreeColonistsSpawnedCount == 0) return false;
            if (map.GetComponent<ArtilleryScheduler>() == null) return false;

            var comp = map.GetComponent<MapComponent_SpaceExercises>();
            return comp != null && comp.CanStartNow && MapComponent_SpaceExercises.GetShellDefs().Count > 0;
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            Map map = parms.target as Map;
            if (map == null) return false;

            var comp = map.GetComponent<MapComponent_SpaceExercises>();
            return comp != null && comp.CanStartNow && comp.Begin();
        }

        [DebugAction("Incidents", "Space Exercises (HSK)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void DebugStart()
        {
            Map map = Find.CurrentMap;
            var comp = map?.GetComponent<MapComponent_SpaceExercises>();
            if (comp == null) return;
            if (comp.IsActive)
            {
                Messages.Message("Space exercises are already in progress.", MessageTypeDefOf.RejectInput, false);
                return;
            }
            if (!comp.Begin())
                Messages.Message("Space exercises failed to start (no ArtilleryScheduler or no shell def).", MessageTypeDefOf.RejectInput, false);
        }
    }

    public class MapComponent_SpaceExercises : MapComponent
    {
        // ---- обстрел ----
        private const int WarningTicksMin = 1500;       // время, чтобы укрыться (~25-40 с при 1x)
        private const int WarningTicksMax = 2400;
        private const int ShellsMin = 14;
        private const int ShellsMax = 22;
        private const int ShellIntervalMin = 40;        // пауза между снарядами
        private const int ShellIntervalMax = 110;
        private const int FlightAllowanceTicks = 600;   // запас на полёт последнего снаряда
        private const int ApologyDelayTicks = 420;
        private const int CooldownDays = 25;

        // Площадь обстрела: случайная клетка в зоне базы (Home) + разброс. Если зона базы не задана -
        // круг вокруг центра колонистов. Точка выбирается равномерно по площади круга.
        private const int MinHomeCellsForArea = 50;
        private const float ScatterRadius = 7f;
        private const float FallbackRadius = 25f;

        // Снаряды как в примере (ArtilleryPreparation), но только фугасные: без зажигательных,
        // иначе "учения" выжигают базу. Без CombatExtended - ванильный Shell_HighExplosive.
        private static readonly string[] CEShellNames =
        {
            "Bullet_155mmHowitzerShell_HE",
            "Bullet_81mmMortarShell_HE",
        };

        // ---- награда ----
        private const int WeaponCountMin = 2;
        private const int WeaponCountMax = 3;
        private const int ApparelCountMin = 2;
        private const int ApparelCountMax = 3;
        // Нижний порог цены (если подходящих нет - порог отбрасывается) и степень, в которую
        // возводится цена при случайном выборе: чем выше степень, тем чаще выпадает дорогое.
        private const float MinWeaponValue = 300f;
        private const float MinApparelValue = 300f;
        private const float ValueWeightPower = 1.5f;
        private const int FallbackSilver = 1000;

        private static readonly HashSet<string> RewardWeaponTags = new HashSet<string>
        {
            "MG2", "GunHeavy", "MachineGun", "BrotherhoodHeavy", "SectarianHeavy",
            "SyndicateMachineGun", "OrionHeavy", "CE_MachineGun", "CE_AI_Suppressive"
        };

        private static readonly HashSet<string> RewardApparelTags = new HashSet<string>
        {
            "SyndicateMedium", "OrionMedium", "SyndicateMelee", "OrionMelee"
        };

        private static List<ThingDef> weaponPool;
        private static List<ThingDef> apparelPool;
        private static bool warnedEmptyPools;

        // ---- состояние (сохраняется; сами снаряды хранит ArtilleryScheduler) ----
        private bool active;
        private int barrageStartTick;
        private int reportTick;
        private int colonistsAtStart;
        private int lastStartTick = -999999;
        private bool preSoundPlayed;
        private bool barrageMessageSent;

        public MapComponent_SpaceExercises(Map map) : base(map) { }

        public bool IsActive => active;

        public bool CanStartNow =>
            !active &&
            (lastStartTick < 0 || Find.TickManager.TicksGame - lastStartTick >= CooldownDays * GenDate.TicksPerDay);

        public bool Begin()
        {
            ArtilleryScheduler scheduler = map.GetComponent<ArtilleryScheduler>();
            List<ThingDef> shellDefs = GetShellDefs();
            if (scheduler == null || shellDefs.Count == 0) return false;

            int now = Find.TickManager.TicksGame;
            barrageStartTick = now + Rand.RangeInclusive(WarningTicksMin, WarningTicksMax);

            // Все снаряды планируются сразу (цели и тики сохраняются в ArtilleryScheduler),
            // поэтому обстрел переживает сохранение/загрузку.
            List<IntVec3> homeCells = BuildHomeCells();
            int shells = Rand.RangeInclusive(ShellsMin, ShellsMax);
            int tick = barrageStartTick;
            for (int i = 0; i < shells; i++)
            {
                scheduler.RegisterShell(map, null, PickImpactCell(homeCells), shellDefs.RandomElement(), tick);
                tick += Rand.RangeInclusive(ShellIntervalMin, ShellIntervalMax);
            }

            reportTick = tick + FlightAllowanceTicks + ApologyDelayTicks;
            colonistsAtStart = map.mapPawns.FreeColonistsSpawnedCount;
            lastStartTick = now;
            preSoundPlayed = false;
            barrageMessageSent = false;
            active = true;

            Find.LetterStack.ReceiveLetter(
                "HSKSpaceEx_Intro_Label".Translate(),
                "HSKSpaceEx_Intro_Text".Translate(),
                LetterDefOf.NeutralEvent);
            return true;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref active, "active", false);
            Scribe_Values.Look(ref barrageStartTick, "barrageStartTick", 0);
            Scribe_Values.Look(ref reportTick, "reportTick", 0);
            Scribe_Values.Look(ref colonistsAtStart, "colonistsAtStart", 0);
            Scribe_Values.Look(ref lastStartTick, "lastStartTick", -999999);
            Scribe_Values.Look(ref preSoundPlayed, "preSoundPlayed", false);
            Scribe_Values.Look(ref barrageMessageSent, "barrageMessageSent", false);
        }

        public override void MapComponentTick()
        {
            base.MapComponentTick();
            if (!active) return;

            int now = Find.TickManager.TicksGame;

            // свист за секунду до первого снаряда (как в ArtilleryPreparation)
            if (!preSoundPlayed && now >= barrageStartTick - 60)
            {
                preSoundPlayed = true;
                SoundDef sound = DefDatabase<SoundDef>.GetNamedSilentFail("MortarRound_PreImpact");
                if (sound != null)
                    SoundStarter.PlayOneShot(sound, new TargetInfo(ColonyCentroid(), map));
            }

            if (!barrageMessageSent && now >= barrageStartTick)
            {
                barrageMessageSent = true;
                Messages.Message("HSKSpaceEx_Barrage_Message".Translate(), MessageTypeDefOf.ThreatBig, false);
            }

            if (now >= reportTick)
                SendReport();
        }

        // ------------------------------------------------------------------ выбор снарядов и клеток

        private static bool? ceLoaded;
        private static bool CELoaded
        {
            get
            {
                if (!ceLoaded.HasValue)
                    ceLoaded = ModsConfig.IsActive("CETeam.CombatExtended") || ModsConfig.IsActive("CombatExtended.Continued");
                return ceLoaded.Value;
            }
        }

        public static List<ThingDef> GetShellDefs()
        {
            var list = new List<ThingDef>();
            if (CELoaded)
            {
                foreach (string name in CEShellNames)
                {
                    ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(name);
                    if (def != null) list.Add(def);
                }
            }
            if (list.Count == 0 && ThingDefOf.Shell_HighExplosive != null)
                list.Add(ThingDefOf.Shell_HighExplosive);
            return list;
        }

        private List<IntVec3> BuildHomeCells()
        {
            Area home = map.areaManager.Home;
            return home != null ? home.ActiveCells.ToList() : new List<IntVec3>();
        }

        private IntVec3 ColonyCentroid()
        {
            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned;
            if (colonists.Count == 0) return map.Center;

            float x = 0f, z = 0f;
            foreach (Pawn p in colonists) { x += p.Position.x; z += p.Position.z; }
            return new IntVec3(Mathf.RoundToInt(x / colonists.Count), 0, Mathf.RoundToInt(z / colonists.Count));
        }

        private IntVec3 PickImpactCell(List<IntVec3> homeCells)
        {
            bool haveArea = homeCells.Count >= MinHomeCellsForArea;
            IntVec3 anchor = haveArea ? homeCells.RandomElement() : ColonyCentroid();
            float maxRadius = haveArea ? ScatterRadius : FallbackRadius;

            // sqrt - равномерное распределение по площади круга, а не по радиусу
            float radius = maxRadius * Mathf.Sqrt(Rand.Value);
            float angle = Rand.Range(0f, 360f) * Mathf.Deg2Rad;

            var cell = new IntVec3(
                Mathf.RoundToInt(anchor.x + Mathf.Cos(angle) * radius),
                0,
                Mathf.RoundToInt(anchor.z + Mathf.Sin(angle) * radius));
            return cell.ClampInsideMap(map);
        }

        // ------------------------------------------------------------------ акт и компенсация

        private void SendReport()
        {
            active = false;

            IntVec3 podCell = FindPodCell();
            List<Thing> loot = MakeLoot();
            if (loot.Count > 0)
                DropPodUtility.DropThingsNear(podCell, map, loot, forbid: false);

            int lost = Mathf.Max(0, colonistsAtStart - map.mapPawns.FreeColonistsSpawnedCount);
            string losses = lost > 0
                ? "HSKSpaceEx_Losses_Some".Translate(lost).ToString()
                : "HSKSpaceEx_Losses_None".Translate().ToString();
            string cause = ("HSKSpaceEx_Cause_" + Rand.RangeInclusive(1, 4)).Translate().ToString();

            string contents = GenText.ToCommaList(loot.Select(t => t.LabelCap.ToString()));
            float value = loot.Sum(t => t.MarketValue * t.stackCount);

            Find.LetterStack.ReceiveLetter(
                "HSKSpaceEx_Apology_Label".Translate(),
                "HSKSpaceEx_Apology_Text".Translate(cause, losses, contents, value.ToStringMoney()),
                lost > 0 ? LetterDefOf.NegativeEvent : LetterDefOf.PositiveEvent,
                new LookTargets(new TargetInfo(podCell, map)));
        }

        private IntVec3 FindPodCell()
        {
            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned;
            IntVec3 center = colonists.Count > 0 ? colonists.RandomElement().Position : map.Center;

            if (CellFinder.TryFindRandomCellNear(center, map, 12,
                    c => c.Standable(map) && !c.Roofed(map) && !c.Fogged(map) && c.GetEdifice(map) == null,
                    out IntVec3 cell))
                return cell;

            return DropCellFinder.RandomDropSpot(map);
        }

        // ------------------------------------------------------------------ случайные награды по тегам

        private static List<Thing> MakeLoot()
        {
            var loot = new List<Thing>();

            AddRandomItems(loot, GetWeaponPool(), Rand.RangeInclusive(WeaponCountMin, WeaponCountMax));
            AddRandomItems(loot, GetApparelPool(), Rand.RangeInclusive(ApparelCountMin, ApparelCountMax));

            if (loot.Count == 0)
            {
                if (!warnedEmptyPools)
                {
                    warnedEmptyPools = true;
                    Log.Warning("[HSK.Watcher] SpaceExercises: no weapons/apparel found for the reward tags, giving silver instead.");
                }
                AddStacks(loot, ThingDefOf.Silver, FallbackSilver);
            }
            return loot;
        }

        private static List<ThingDef> GetWeaponPool()
        {
            if (weaponPool == null)
            {
                var all = DefDatabase<ThingDef>.AllDefsListForReading
                    .Where(d => d.IsWeapon && d.category == ThingCategory.Item && !d.destroyOnDrop &&
                                d.weaponTags != null && d.weaponTags.Any(RewardWeaponTags.Contains) &&
                                d.BaseMarketValue > 0f)
                    .ToList();
                var expensive = all.Where(d => d.BaseMarketValue >= MinWeaponValue).ToList();
                weaponPool = expensive.Count > 0 ? expensive : all;
            }
            return weaponPool;
        }

        private static List<ThingDef> GetApparelPool()
        {
            if (apparelPool == null)
            {
                var all = DefDatabase<ThingDef>.AllDefsListForReading
                    .Where(d => d.IsApparel && d.category == ThingCategory.Item && !d.destroyOnDrop &&
                                d.apparel != null && d.apparel.tags != null && d.apparel.tags.Any(RewardApparelTags.Contains) &&
                                d.BaseMarketValue > 0f)
                    .ToList();
                var expensive = all.Where(d => d.BaseMarketValue >= MinApparelValue).ToList();
                apparelPool = expensive.Count > 0 ? expensive : all;
            }
            return apparelPool;
        }

        private static void AddRandomItems(List<Thing> loot, List<ThingDef> pool, int count)
        {
            var chosen = new HashSet<ThingDef>();
            for (int i = 0; i < count; i++)
            {
                // вес = цена^степень: дорогое выпадает чаще, но дешёвое тоже может
                if (!pool.Where(d => !chosen.Contains(d))
                         .TryRandomElementByWeight(d => Mathf.Pow(d.BaseMarketValue, ValueWeightPower), out ThingDef def))
                    break;

                chosen.Add(def);
                loot.Add(MakeItem(def));
            }
        }

        private static Thing MakeItem(ThingDef def)
        {
            ThingDef stuff = def.MadeFromStuff ? GenStuff.RandomStuffFor(def) : null;
            Thing thing = ThingMaker.MakeThing(def, stuff);

            CompQuality quality = thing.TryGetComp<CompQuality>();
            if (quality != null)
                quality.SetQuality(QualityUtility.GenerateQualityTraderItem(), ArtGenerationContext.Outsider);

            return thing;
        }

        private static void AddStacks(List<Thing> list, ThingDef def, int count)
        {
            if (def == null) return;
            while (count > 0)
            {
                int n = Mathf.Min(count, def.stackLimit);
                Thing t = ThingMaker.MakeThing(def);
                t.stackCount = n;
                list.Add(t);
                count -= n;
            }
        }
    }
}