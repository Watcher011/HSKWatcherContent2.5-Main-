using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace HSK.Watcher.Content.Incident
{
    /// <summary>Контекст, по которому выбираются мотивы нападения.</summary>
    public class RaidContext
    {
        public Faction Faction;
        public Map Map;
        public bool IsSiege;
        public TechLevel Tech;
        public bool IsTribal => Tech <= TechLevel.Neolithic;
        public bool IsIndustrial => Tech >= TechLevel.Industrial;
        public bool IsPirate => Faction.def.permanentEnemy
                                || Faction.def.defName.IndexOf("Pirate", StringComparison.OrdinalIgnoreCase) >= 0;
        public float Wealth;
        public int Colonists;
        public int Animals;
        public int Days;
    }

    /// <summary>Проверки, не зависящие от точного набора полей в конкретной версии игры.</summary>
    public static class RaidCompat
    {
        private static readonly FieldInfo HumanlikeField =
            AccessTools.Field(typeof(FactionDef), "humanlikeFaction");

        public static bool IsHumanlike(Faction faction)
        {
            if (faction?.def == null) return false;

            if (HumanlikeField != null && HumanlikeField.FieldType == typeof(bool))
                return (bool)HumanlikeField.GetValue(faction.def);

            string n = faction.def.defName;
            return n.IndexOf("Mechanoid", StringComparison.OrdinalIgnoreCase) < 0
                && n.IndexOf("Insect", StringComparison.OrdinalIgnoreCase) < 0;
        }

        public static bool IsSiege(IncidentParms parms)
        {
            return parms?.raidStrategy != null
                && string.Equals(parms.raidStrategy.defName, "Siege", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Мотив нападения. Текст берётся из Keyed-ключа HSK_RaidMotive_{Id}.
    /// {0} = название фракции, {1} = название колонии.
    /// </summary>
    public class RaidMotive
    {
        public string Id;
        public float Weight = 1f;
        public Func<RaidContext, bool> Condition;

        public string Key => "HSK_RaidMotive_" + Id;

        public bool HasText => Key.CanTranslate();

        public string Format(RaidContext c)
        {
            return Key.Translate(c.Faction.Name, Faction.OfPlayer.Name).Resolve();
        }
    }

    public static class RaidMotiveDatabase
    {
        private static RaidMotive M(string id, float weight = 1f, Func<RaidContext, bool> cond = null)
        {
            return new RaidMotive { Id = id, Weight = weight, Condition = cond };
        }

        private static bool Tribal(RaidContext c) { return c.IsTribal; }
        private static bool Industrial(RaidContext c) { return c.IsIndustrial; }
        private static bool Pirate(RaidContext c) { return c.IsPirate; }
        private static bool NotPirate(RaidContext c) { return !c.IsPirate; }
        private static bool Siege(RaidContext c) { return c.IsSiege; }
        private static bool PirateOrIndustrial(RaidContext c) { return c.IsPirate || c.IsIndustrial; }

        public static readonly List<RaidMotive> All = new List<RaidMotive>
        {
            // ===== Земля и территория (14) =====
            M("NewBase", 1.5f),
            M("TradeRoute", 1.2f, Industrial),
            M("Outpost", 1.5f, Siege),
            M("Resources", 1.2f),
            M("FertileSoil", 1.2f, Tribal),
            M("HuntingGround", 1f, Tribal),
            M("Wreckage", 0.8f),
            M("WaterSource", 1f),
            M("AncestralGraves", 0.8f, Tribal),
            M("MountainPass", 1f, Industrial),
            M("Fortress", 0.9f, Siege),
            M("GeothermalVent", 0.7f, Industrial),
            M("Border", 0.8f, NotPirate),
            M("LandingSite", 0.7f, Industrial),

            // ===== Жадность (16) =====
            M("RumoredWealth", 1.8f, c => c.Wealth > 40000f),
            M("Slavers", 1.5f, c => c.IsPirate && c.Colonists >= 4),
            M("Livestock", 1.3f, c => c.Animals >= 6),
            M("Famine", 1.2f, NotPirate),
            M("TechRumor", 1.2f, c => c.IsIndustrial && c.Wealth > 25000f),
            M("MedicineStock", 1f, Industrial),
            M("Silver", 1f),
            M("Components", 0.9f, Industrial),
            M("Artifacts", 0.8f, c => c.Wealth > 30000f),
            M("Organs", 1f, Pirate),
            M("FoodStock", 1f, c => c.Colonists >= 8),
            M("Hides", 0.8f, Tribal),
            M("Weapons", 1f, PirateOrIndustrial),
            M("Gold", 0.7f, c => c.Wealth > 60000f),
            M("Ransom", 1f, c => c.IsPirate && c.Colonists >= 3),
            M("Harvest", 1f),

            // ===== Месть и честь (14) =====
            M("Vengeance", 1.8f),
            M("Bounty", 1.2f, Industrial),
            M("Contract", 1f, Industrial),
            M("Insult", 0.9f),
            M("RefusedTrade", 0.9f, NotPirate),
            M("Fugitive", 0.8f),
            M("StolenGoods", 0.9f),
            M("BrokenOath", 0.8f),
            M("DuelChallenge", 0.7f, Tribal),
            M("BloodFeud", 0.8f, Tribal),
            M("CaravanClash", 0.9f),
            M("Defector", 0.8f),
            M("PrisonerKin", 0.9f),
            M("Debt", 0.8f, Industrial),

            // ===== Вера и суеверия (12) =====
            M("Prophecy", 1.2f, Tribal),
            M("Plague", 0.9f, Tribal),
            M("RiteOfPassage", 1f, Tribal),
            M("Eclipse", 0.8f, Tribal),
            M("Sacrifice", 0.7f, Tribal),
            M("HolyGround", 0.8f, Tribal),
            M("Heresy", 0.8f, Industrial),
            M("Cult", 0.7f, Industrial),
            M("WorldEnd", 0.6f, Industrial),
            M("Totem", 0.8f, Tribal),
            M("SacredBeast", 0.7f, Tribal),
            M("AncientWrath", 0.7f, Tribal),

            // ===== Слабость и случай (12) =====
            M("WeakColony", 1.6f, c => c.Colonists <= 4),
            M("PowerVacuum", 0.8f),
            M("NoWalls", 0.6f),
            M("FreshColony", 1f, c => c.Days < 30),
            M("SickRumor", 0.7f),
            M("DeadLeader", 0.6f),
            M("FewGuards", 0.9f, c => c.Colonists <= 6),
            M("RichAndWeak", 1f, c => c.Wealth > 20000f && c.Colonists <= 6),
            M("TooQuiet", 0.8f, c => c.Days >= 300),
            M("BattleRumor", 0.8f),
            M("Distracted", 0.6f),
            M("Isolated", 0.7f),

            // ===== Политика и приказы (12) =====
            M("Warlord", 1f, Pirate),
            M("Tribute", 1f, NotPirate),
            M("Conscription", 0.8f, Industrial),
            M("CivilWar", 0.7f, Industrial),
            M("ProxyWar", 0.8f, Industrial),
            M("Rivalry", 0.8f, NotPirate),
            M("Propaganda", 0.7f, Industrial),
            M("NewChief", 0.9f, Tribal),
            M("Mercenaries", 0.8f, Pirate),
            M("OldMap", 0.7f, Industrial),
            M("Registry", 0.7f, Industrial),
            M("Embargo", 0.7f, Industrial),

            // ===== Бедствия и выживание (10) =====
            M("Drought", 1f),
            M("Flood", 0.8f),
            M("HarshWinter", 0.8f),
            M("Wildfire", 0.8f),
            M("Fallout", 0.7f, Industrial),
            M("Swarm", 0.8f),
            M("MechRaid", 0.8f),
            M("Shipwreck", 0.7f, Industrial),
            M("Exiled", 0.8f),
            M("PoisonedWells", 0.8f),

            // ===== Странное и личное (10) =====
            M("Mistake", 0.5f),
            M("Bet", 0.5f),
            M("Boredom", 0.6f, Pirate),
            M("Fame", 0.7f),
            M("Madness", 0.5f),
            M("WeddingFeast", 0.5f, Tribal),
            M("TreasureMap", 0.6f),
            M("Psychoid", 0.8f, Pirate),
            M("Trophy", 0.6f, Pirate),
            M("Training", 0.6f, Industrial),
        };

        public static string PickText(IncidentParms parms)
        {
            Faction faction = parms?.faction;
            if (faction == null || !RaidCompat.IsHumanlike(faction) || !faction.HostileTo(Faction.OfPlayer))
                return null; // механоиды, насекомые и союзники — без мотива

            Map map = parms.target as Map;
            var ctx = new RaidContext
            {
                Faction = faction,
                Map = map,
                IsSiege = RaidCompat.IsSiege(parms),
                Tech = faction.def.techLevel,
                Wealth = map != null ? map.wealthWatcher.WealthTotal : 0f,
                Colonists = map != null ? map.mapPawns.FreeColonistsCount : 0,
                Animals = map != null ? map.mapPawns.SpawnedColonyAnimals.Count : 0,
                Days = GenDate.DaysPassed
            };

            RaidMotive motive;
            if (!All.Where(m => m.HasText && (m.Condition == null || m.Condition(ctx)))
                    .TryRandomElementByWeight(m => m.Weight, out motive))
                return null;

            return motive.Format(ctx);
        }
    }

    public static class Patch_Raid_GetLetterText
    {
        // Цвет текста мотива в письме. Формат #RRGGBB.
        private const string MotiveColor = "#E0B060";

        private static IncidentParms lastProcessed;

        // __0 = первый аргумент оригинала (IncidentParms), не зависит от его имени.
        public static void Postfix(ref string __result, IncidentParms __0)
        {
            IncidentParms parms = __0;
            if (parms == null) return;

            // Если override вызывает base, postfix сработает дважды. Второй раз пропускаем.
            if (ReferenceEquals(lastProcessed, parms)) return;
            lastProcessed = parms;

            string motive = RaidMotiveDatabase.PickText(parms);
            if (!motive.NullOrEmpty())
                __result = __result + "\n\n<color=" + MotiveColor + ">" + motive + "</color>";
        }
    }

    [StaticConstructorOnStartup]
    public static class RaidMotivePatcher
    {
        private const string HarmonyId = "hsk.watcher.content.incident.motives";

        static RaidMotivePatcher()
        {
            try
            {
                var harmony = new Harmony(HarmonyId);
                var postfix = new HarmonyMethod(
                    typeof(Patch_Raid_GetLetterText).GetMethod(
                        nameof(Patch_Raid_GetLetterText.Postfix),
                        BindingFlags.Static | BindingFlags.Public));

                var types = new List<Type> { typeof(IncidentWorker_Raid) };
                types.AddRange(typeof(IncidentWorker_Raid).AllSubclassesNonAbstract());

                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public
                                         | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                int patched = 0;

                foreach (Type type in types)
                {
                    foreach (MethodInfo original in type.GetMethods(flags))
                    {
                        if (original.Name != "GetLetterText") continue;
                        if (original.ReturnType != typeof(string)) continue;
                        if (original.IsAbstract) continue; // у абстрактного метода нет тела, патчить нечего
                        ParameterInfo[] ps = original.GetParameters();
                        if (ps.Length == 0 || ps[0].ParameterType != typeof(IncidentParms)) continue;

                        try
                        {
                            harmony.Patch(original, postfix: postfix);
                            patched++;
                        }
                        catch (Exception pe)
                        {
                            Log.Error("[HSK.Watcher] Не удалось запатчить " + type.FullName + "." + original.Name + ": " + pe);
                        }
                    }
                }

                int texts = RaidMotiveDatabase.All.Count(m => m.HasText);
                if (patched == 0)
                    Log.Error("[HSK.Watcher] GetLetterText не найден ни в одном IncidentWorker_Raid, мотивы рейдов отключены.");
                else
                    Log.Message("[HSK.Watcher] Мотивы рейдов: запатчено методов — " + patched
                        + ", мотивов с текстом — " + texts + " из " + RaidMotiveDatabase.All.Count + ".");
            }
            catch (Exception e)
            {
                Log.Error("[HSK.Watcher] Ошибка патча мотивов рейдов: " + e);
            }
        }
    }
}