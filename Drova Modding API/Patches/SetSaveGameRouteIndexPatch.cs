using Drova_Modding_API.Systems.SaveGame;
using HarmonyLib;
using Il2CppDrova.AI.Graphs;

namespace Drova_Modding_API.Patches
{
    [HarmonyPatch(typeof(SetSavegameRoutineIndex),  nameof(SetSavegameRoutineIndex.OnExecute))]
    internal static class SetSaveGameRouteIndexPatch
    {
        static bool Prefix(SetSavegameRoutineIndex __instance)
        {
            if (!NoSaveGuidRegistry.IsExcluded(__instance._actor)) return true;

            __instance.EndAction(true);
            return false;
        }
    }
}