# Изменения (RimWorld 1.7 / Waylith)

## Баги
- Патчи Harmony применялись 2-4 раза: PatchAll() вызывался в ArtilleryModLoader и ExplosiveParasiteHarmony
  (оба на всю сборку), а BugProofFloor и CustomGas ещё и патчили те же методы вручную.
  Теперь один HSKHarmony.cs, патчи применяются по одному классу с try/catch.
- IncidentWorker_ArtilleryPreparation.cs: удалены 845 строк закомментированной старой копии файла.
- Rick/Morty: DefDatabase.GetNamed("Hair_Mess" и др.) падал, если дефа нет -> GetNamedSilentFail с запасным значением.
- CompSpotlight.cs и TradingSpotCaravanMod.cs не входили в старый csproj и дублировали типы -> перенесены в _NotCompiled.

## Движок
- csproj переписан в SDK-стиль: net48 (1.6) + net10.0 (1.7), RimRef вместо Unity-DLL,
  Lib.Harmony 2.x / 3.0, убраны PresentationCore, netstandard, UnityConnectModule и ошибочный <Analyzer>.
- Исходный код под Waylith менять не потребовалось: используются только Mathf, Matrix4x4, Graphics.DrawMesh,
  Quaternion, GUI.color, Random (всё это закрывает слой совместимости Waylith).
- Добавлен loadFolders.xml для 1.6 и 1.7.
