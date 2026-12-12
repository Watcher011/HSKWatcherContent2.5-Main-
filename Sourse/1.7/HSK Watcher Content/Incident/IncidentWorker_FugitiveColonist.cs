using RimWorld;
using RimWorld.Planet;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Verse;

namespace HSK.Watcher.Content.Incident
{
    /// <summary>
    /// Один из колонистов оказывается беглым преступником.
    /// Выбор: выдать за часть награды или отказаться (репутация вниз + рейд стражей).
    /// </summary>
    public class IncidentWorker_FugitiveColonist : IncidentWorker
    {
        // ---- Настройки баланса ----
        private const int CrimeCount = 14;              // число ключей HSK_Fugitive_Crime_N
        private const float RewardShare = 0.4f;         // доля награды, которую платят колонии
        private const int HandOverGoodwillBonus = 8;    // репутация за выдачу
        private const int RefuseGoodwillPenalty = 35;   // репутация за отказ
        private const bool MakeHostileOnRefuse = true;  // стражи должны быть враждебны, иначе не атакуют
        private const float RaidPointsFactor = 0.8f;    // сила отряда относительно обычного большого рейда
        private const int MinColonists = 3;

        // Метка на параметрах рейда. Её читает патч писем о рейдах, чтобы не дописывать к рейду стражей мотив.
        private const string NoMotiveTag = "HSK_NoRaidMotive";

        protected override bool CanFireNowSub(IncidentParms parms)
        {
            if (!base.CanFireNowSub(parms)) return false;

            Map map = parms.target as Map;
            if (map == null) return false;
            if (map.mapPawns.FreeColonistsCount < MinColonists) return false;

            return Candidates(map).Any() && LawFactions().Any();
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            Map map = parms.target as Map;
            if (map == null) return false;

            Pawn pawn = Candidates(map).RandomElementWithFallback();
            Faction law = LawFactions().RandomElementWithFallback();
            if (pawn == null || law == null) return false;

            int bounty = RollBounty(map);
            int reward = Mathf.Max(10, Mathf.RoundToInt(bounty * RewardShare / 10f) * 10);

            string crime = ("HSK_Fugitive_Crime_" + Rand.RangeInclusive(0, CrimeCount - 1)).Translate().Resolve();
            string pawnName = pawn.LabelShortCap;
            string factionName = law.Name;

            string title = "HSK_Fugitive_Title".Translate().Resolve();
            string text = "HSK_Fugitive_Text".Translate(
                pawnName, factionName, crime, bounty.ToString(), reward.ToString()).Resolve();

            var node = new DiaNode(text);

            node.options.Add(new DiaOption("HSK_Fugitive_OptGive".Translate(pawnName, reward.ToString()).Resolve())
            {
                action = delegate { HandOver(pawn, law, map, reward); },
                resolveTree = true
            });

            node.options.Add(new DiaOption("HSK_Fugitive_OptRefuse".Translate(factionName).Resolve())
            {
                action = delegate { Refuse(pawn, law, map); },
                resolveTree = true
            });

            var dialog = new Dialog_NodeTreeWithFactionInfo(node, law, false, false, title);
            dialog.forcePause = true;
            dialog.closeOnCancel = false;
            dialog.closeOnAccept = false;
            Find.WindowStack.Add(dialog);

            Find.Archive.Add(new ArchivedDialog(text, title, law));
            return true;
        }

        // ---------------------------------------------------------------- выбор игрока

        private static void HandOver(Pawn pawn, Faction law, Map map, int reward)
        {
            string name = pawn.LabelShortCap;

            try
            {
                if (pawn.Spawned) pawn.DeSpawn();
                pawn.SetFaction(law);
                Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.Decide);
            }
            catch (Exception e)
            {
                Log.Error("[HSK.Watcher] Не удалось передать беглеца " + name + ": " + e);
            }

            try
            {
                Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                silver.stackCount = reward;
                IntVec3 spot = DropCellFinder.TradeDropSpot(map);
                DropPodUtility.DropThingsNear(spot, map, new List<Thing> { silver });
            }
            catch (Exception e)
            {
                Log.Error("[HSK.Watcher] Не удалось выплатить награду: " + e);
            }

            law.TryAffectGoodwillWith(Faction.OfPlayer, HandOverGoodwillBonus,
                canSendMessage: true, canSendHostilityLetter: false);

            Messages.Message(
                "HSK_Fugitive_GaveMsg".Translate(name, law.Name, reward.ToString()).Resolve(),
                MessageTypeDefOf.PositiveEvent, false);
        }

        private static void Refuse(Pawn pawn, Faction law, Map map)
        {
            string name = pawn.LabelShortCap;

            law.TryAffectGoodwillWith(Faction.OfPlayer, -RefuseGoodwillPenalty,
                canSendMessage: true, canSendHostilityLetter: false);

            if (MakeHostileOnRefuse && !law.HostileTo(Faction.OfPlayer))
                MakeHostile(law);

            bool raided = LaunchLawRaid(law, map);

            string key = raided ? "HSK_Fugitive_RefuseMsg" : "HSK_Fugitive_RaidFailedMsg";
            Messages.Message(
                key.Translate(name, law.Name).Resolve(),
                MessageTypeDefOf.NegativeEvent, false);
        }

        /// <summary>
        /// Делает фракцию враждебной игроку. Имя метода смены отношений различается между версиями игры,
        /// поэтому ищем TrySetRelationKind или SetRelationDirect через рефлексию.
        /// </summary>
        private static void MakeHostile(Faction law)
        {
            Faction player = Faction.OfPlayer;

            try
            {
                foreach (string name in new[] { "TrySetRelationKind", "SetRelationDirect" })
                {
                    MethodInfo method = typeof(Faction)
                        .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        .FirstOrDefault(m =>
                        {
                            if (m.Name != name) return false;
                            ParameterInfo[] ps = m.GetParameters();
                            return ps.Length >= 2
                                && ps[0].ParameterType == typeof(Faction)
                                && ps[1].ParameterType == typeof(FactionRelationKind);
                        });
                    if (method == null) continue;

                    ParameterInfo[] parameters = method.GetParameters();
                    object[] args = new object[parameters.Length];
                    args[0] = player;
                    args[1] = FactionRelationKind.Hostile;
                    for (int i = 2; i < parameters.Length; i++)
                    {
                        args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : null;
                        // не слать отдельное письмо о вражде
                        if (parameters[i].ParameterType == typeof(bool)
                            && parameters[i].Name.IndexOf("letter", StringComparison.OrdinalIgnoreCase) >= 0)
                            args[i] = false;
                    }

                    method.Invoke(law, args);
                    if (law.HostileTo(player)) return;
                }
            }
            catch (Exception e)
            {
                Log.Error("[HSK.Watcher] Не удалось сменить отношения напрямую: " + e);
            }

            // Запасной путь: репутация ниже порога делает фракцию враждебной сама.
            law.TryAffectGoodwillWith(player, -200, canSendMessage: false, canSendHostilityLetter: false);
        }

        private static bool LaunchLawRaid(Faction law, Map map)
        {
            try
            {
                IncidentDef raidDef = DefDatabase<IncidentDef>.GetNamedSilentFail("RaidEnemy");
                if (raidDef == null) return false;

                IncidentParms p = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
                p.faction = law;
                p.forced = true;
                p.points = Mathf.Max(p.points * RaidPointsFactor, 200f);

                RaidStrategyDef strategy = DefDatabase<RaidStrategyDef>.GetNamedSilentFail("ImmediateAttack");
                if (strategy != null) p.raidStrategy = strategy;

                PawnsArrivalModeDef arrival = DefDatabase<PawnsArrivalModeDef>.GetNamedSilentFail("EdgeWalkIn");
                if (arrival != null) p.raidArrivalMode = arrival;

                p.questTag = NoMotiveTag;
                return raidDef.Worker.TryExecute(p);
            }
            catch (Exception e)
            {
                Log.Error("[HSK.Watcher] Не удалось запустить рейд стражей: " + e);
                return false;
            }
        }

        // ---------------------------------------------------------------- вспомогательное

        private static IEnumerable<Pawn> Candidates(Map map)
        {
            return map.mapPawns.FreeColonistsSpawned.Where(p => !p.Dead && !p.Downed);
        }

        /// <summary>Фракции, которые могут «объявить в розыск»: не враждебные людские фракции.</summary>
        public static IEnumerable<Faction> LawFactions()
        {
            return Find.FactionManager.AllFactionsVisible.Where(f =>
                f != Faction.OfPlayer
                && !f.defeated
                && RaidCompat.IsHumanlike(f)
                && !f.def.permanentEnemy
                && !f.HostileTo(Faction.OfPlayer)
                && f.def.techLevel >= TechLevel.Medieval);
        }

        private static int RollBounty(Map map)
        {
            float wealthBonus = Mathf.Clamp(map.wealthWatcher.WealthTotal * 0.01f, 0f, 1500f);
            float value = Rand.Range(800f, 1800f) + wealthBonus;
            return Mathf.RoundToInt(value / 10f) * 10;
        }
    }
}