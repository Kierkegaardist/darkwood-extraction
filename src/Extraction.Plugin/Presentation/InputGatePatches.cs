using System;
using HarmonyLib;

namespace DarkwoodExtraction.Plugin.Presentation
{
    // InputScript.Update is empty in this build; the whole input pump lives in LateUpdate.
    [HarmonyPatch(typeof(InputScript), "LateUpdate", new Type[0])]
    internal static class InputScriptLateUpdatePatch
    {
        private static bool Prefix()
        {
            var gate = InputGate.Current;
            if (gate == null)
                return true;
            gate.Tick();
            return !gate.ShouldSuppressNativeInput();
        }
    }

    [HarmonyPatch(typeof(Controller), "Update", new Type[0])]
    internal static class ControllerUpdatePatch
    {
        private static void Prefix()
        {
            InputGate.Current?.AbsorbTimedUnlock();
        }
    }
}
