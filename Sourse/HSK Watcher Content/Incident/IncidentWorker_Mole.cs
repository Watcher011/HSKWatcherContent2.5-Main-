using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace HSK.Watcher.Content
{
    [DefOf]
    public static class HSK_MoleDefOf
    {
        public static JobDef HSK_EatCrop;
        public static ThingDef HSK_MoleBurrow;
        public static PawnKindDef HSK_Mole;

        static HSK_MoleDefOf()
        {
            DefOfHelper.EnsureInitializedInCtor(typeof(HSK_MoleDefOf));
        }
    }

    // Посадка игрока: сеемое растение на грядке (зона выращивания) или в гидропонике/горшке.
    public static class MoleUtility
    {
        public static bool IsPlayerCrop(Plant p)
        {
            if (p == null || !p.Spawned || p.def.plant == null || !p.def.plant.Sowable)
            {
                return false;
            }

            Map map = p.Map;
            if (map.zoneManager.ZoneAt(p.Position) is Zone_Growing)
            {
                return true;
            }

            List<Thing> things = p.Position.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                if (things[i] is IPlantToGrowSettable)
                {
                    return true;
                }
            }

            return false;
        }
    }

    // ------------------------------------------------------------------
    // Нора: периодически выпускает кротов (не больше maxMoles живых одновременно).
    // ------------------------------------------------------------------
    public class CompProperties_MoleBurrow : CompProperties
    {
        public int spawnIntervalMin = 12000;
        public int spawnIntervalMax = 24000;
        public int maxMoles = 2;
        public PawnKindDef pawnKind;

        public CompProperties_MoleBurrow()
        {
            compClass = typeof(CompMoleBurrow);
        }
    }

    public class CompMoleBurrow : ThingComp
    {
        private List<Pawn> moles = new List<Pawn>();
        private int nextSpawnTick = -1;

        private CompProperties_MoleBurrow Props
        {
            get { return (CompProperties_MoleBurrow)props; }
        }

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            if (!respawningAfterLoad)
            {
                ScheduleNext();
            }
        }

        private void ScheduleNext()
        {
            nextSpawnTick = Find.TickManager.TicksGame + Rand.RangeInclusive(Props.spawnIntervalMin, Props.spawnIntervalMax);
        }

        public override void CompTickRare()
        {
            base.CompTickRare();
            if (!parent.Spawned || Find.TickManager.TicksGame < nextSpawnTick)
            {
                return;
            }

            ScheduleNext();
            TrySpawnMole();
        }

        public Pawn TrySpawnMole()
        {
            moles.RemoveAll(m => m == null || m.Dead || m.Destroyed);
            if (!parent.Spawned || moles.Count >= Props.maxMoles)
            {
                return null;
            }

            PawnKindDef kind = Props.pawnKind != null ? Props.pawnKind : HSK_MoleDefOf.HSK_Mole;
            if (kind == null)
            {
                return null;
            }

            Pawn mole = PawnGenerator.GeneratePawn(kind, null);
            GenSpawn.Spawn(mole, parent.Position, parent.Map);
            FleckMaker.ThrowDustPuff(parent.Position.ToVector3Shifted(), parent.Map, 1.2f);
            moles.Add(mole);
            return mole;
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Collections.Look(ref moles, "moles", LookMode.Reference);
            Scribe_Values.Look(ref nextSpawnTick, "nextSpawnTick", -1);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && moles == null)
            {
                moles = new List<Pawn>();
            }
        }
    }

    // ------------------------------------------------------------------
    // Поведение: кроты находят ближайшую посадку и грызут её.
    // ------------------------------------------------------------------
    public class JobGiver_EatCrops : ThinkNode_JobGiver
    {
        private const float SearchRadius = 45f;

        protected override Job TryGiveJob(Pawn pawn)
        {
            // Приручённые кроты посевы не трогают.
            if (pawn.Faction != null || !pawn.Spawned)
            {
                return null;
            }

            Thing plant = GenClosest.ClosestThingReachable(
                pawn.Position,
                pawn.Map,
                ThingRequest.ForGroup(ThingRequestGroup.Plant),
                PathEndMode.Touch,
                TraverseParms.For(pawn),
                SearchRadius,
                t =>
                {
                    Plant p = t as Plant;
                    return MoleUtility.IsPlayerCrop(p) && pawn.CanReserve(p);
                });

            if (plant == null)
            {
                if (Prefs.DevMode && Find.TickManager.TicksGame % 600 == 0)
                {
                    Log.Message("[HSK Mole] " + pawn + " не нашёл посадок в радиусе " + SearchRadius
                        + " (посадок на карте: " + pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.Plant).Count(t => MoleUtility.IsPlayerCrop(t as Plant)) + ")");
                }

                return null;
            }

            return JobMaker.MakeJob(HSK_MoleDefOf.HSK_EatCrop, plant);
        }
    }

    public class JobDriver_EatCrop : JobDriver
    {
        private const int GnawInterval = 120;
        private const float FoodPerBite = 0.12f;

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return pawn.Reserve(job.targetA, job, 1, -1, null, errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedOrNull(TargetIndex.A);
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);

            int ticks = 0;
            Toil gnaw = new Toil();
            gnaw.defaultCompleteMode = ToilCompleteMode.Never;
            gnaw.initAction = delegate
            {
                pawn.pather.StopDead();
            };
            gnaw.tickAction = delegate
            {
                Plant plant = job.targetA.Thing as Plant;
                if (plant == null || !plant.Spawned)
                {
                    ReadyForNextToil();
                    return;
                }

                pawn.rotationTracker.FaceTarget(plant);
                ticks++;
                if (ticks < GnawInterval)
                {
                    return;
                }

                ticks = 0;
                float damage = Mathf.Max(8f, plant.MaxHitPoints * 0.35f);
                plant.TakeDamage(new DamageInfo(DamageDefOf.Bite, damage, 0f, -1f, pawn));

                if (pawn.needs != null && pawn.needs.food != null)
                {
                    pawn.needs.food.CurLevel = Mathf.Min(1f, pawn.needs.food.CurLevel + FoodPerBite);
                }

                if (plant.Destroyed || !plant.Spawned)
                {
                    ReadyForNextToil();
                }
            };
            yield return gnaw;
        }
    }

    // ------------------------------------------------------------------
    // Инцидент: на посадках появляются кротовые норы.
    // ------------------------------------------------------------------
    public class IncidentWorker_MoleInfestation : IncidentWorker
    {
        private const int MinCrops = 6;
        private const int MinBurrows = 3;
        private const int MaxBurrows = 6;
        private const float MinBurrowSpacing = 4f;

        private static List<Plant> Crops(Map map)
        {
            List<Plant> result = new List<Plant>();
            List<Thing> plants = map.listerThings.ThingsInGroup(ThingRequestGroup.Plant);
            for (int i = 0; i < plants.Count; i++)
            {
                Plant p = plants[i] as Plant;
                if (MoleUtility.IsPlayerCrop(p))
                {
                    result.Add(p);
                }
            }

            return result;
        }

        protected override bool CanFireNowSub(IncidentParms parms)
        {
            if (!base.CanFireNowSub(parms))
            {
                return false;
            }

            Map map = parms.target as Map;
            return map != null && HSK_MoleDefOf.HSK_MoleBurrow != null && Crops(map).Count >= MinCrops;
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            Map map = parms.target as Map;
            if (map == null)
            {
                return false;
            }

            List<Plant> crops = Crops(map);
            if (crops.Count == 0)
            {
                return false;
            }

            int wanted = Rand.RangeInclusive(MinBurrows, MaxBurrows);
            List<Thing> burrows = new List<Thing>();

            foreach (Plant plant in crops.InRandomOrder())
            {
                if (burrows.Count >= wanted)
                {
                    break;
                }

                IntVec3 cell = plant.Position;
                if (cell.GetEdifice(map) != null || TooClose(cell, burrows))
                {
                    continue;
                }

                plant.Destroy();
                Thing burrow = ThingMaker.MakeThing(HSK_MoleDefOf.HSK_MoleBurrow);
                GenSpawn.Spawn(burrow, cell, map);
                burrows.Add(burrow);

                CompMoleBurrow comp = burrow.TryGetComp<CompMoleBurrow>();
                if (comp != null)
                {
                    comp.TrySpawnMole();
                }
            }

            if (burrows.Count == 0)
            {
                return false;
            }

            SendStandardLetter(def.letterLabel, def.letterText, def.letterDef, parms, new LookTargets(burrows[0]));
            return true;
        }

        private static bool TooClose(IntVec3 cell, List<Thing> burrows)
        {
            for (int i = 0; i < burrows.Count; i++)
            {
                if ((burrows[i].Position - cell).LengthHorizontal < MinBurrowSpacing)
                {
                    return true;
                }
            }

            return false;
        }
    }
}