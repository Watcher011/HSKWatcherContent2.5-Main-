using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace HSK.Watcher.Content
{
    /// <summary>
    /// ЕДИНСТВЕННОЕ место, где применяются патчи с атрибутами [HarmonyPatch].
    /// Раньше PatchAll() вызывался в двух разных классах (Artillery и ExplosiveParasite),
    /// а BugProofFloor и CustomGas ещё и патчили те же методы вручную, поэтому патчи
    /// срабатывали 2-4 раза (например, текст в GetInspectString дублировался).
    /// Патчи с ручным harmony.Patch(...) в других классах остаются как есть.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class HSKHarmony
    {
        public const string Id = "HSK.Watcher.Content.Attributes";

        static HSKHarmony()
        {
            var harmony = new Harmony(Id);
            int ok = 0, failed = 0;

            // Патчим класс за классом: один сломанный патч (например, после обновления игры
            // или отсутствия CombatExtended) больше не отменяет все остальные.
            foreach (Type type in AccessTools.GetTypesFromAssembly(Assembly.GetExecutingAssembly()))
            {
                if (!HasHarmonyAttributes(type)) continue;
                try
                {
                    harmony.CreateClassProcessor(type).Patch();
                    ok++;
                }
                catch (Exception ex)
                {
                    failed++;
                    Log.Error($"[HSK.Watcher] Harmony patch failed for {type.FullName}: {ex}");
                }
            }
        }

        static bool HasHarmonyAttributes(Type type)
        {
            if (type.IsDefined(typeof(HarmonyPatch), true)) return true;
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic |
                                   BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            return type.GetMethods(f).Any(m => m.IsDefined(typeof(HarmonyPatch), true));
        }
    }
}
