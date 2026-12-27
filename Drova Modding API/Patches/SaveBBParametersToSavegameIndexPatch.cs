using Drova_Modding_API.Systems.SaveGame;
using HarmonyLib;
using Il2CppDrova.AI.Graphs;

namespace Drova_Modding_API.Patches
{
    [HarmonyPatch(typeof(SaveBBParameterToSavegameIndex), nameof(SaveBBParameterToSavegameIndex.UpdateSaveData))]
    internal static class SaveBBParametersToSavegameIndexPatch
    {
        static bool Prefix(SaveBBParameterToSavegameIndex __instance)
        {
            return !NoSaveGuidRegistry.IsExcluded(__instance._actor);
        }
    }
}