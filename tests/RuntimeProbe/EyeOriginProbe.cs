using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

public sealed partial class Probe
{
    private static readonly Vector3 probeCameraOrigin = new Vector3(31, 42, 53);
    private static readonly Vector3 probeLaterEye = new Vector3(-10, -20, -30);
    private static readonly Exception eyeFailure = new InvalidOperationException("Probe eye-origin failure");
    private static Vector3 eyeSeenInCall;
    private static bool failBeforePostfix;
    private static bool ProbeCameraOrigin(ref bool __result, ref Vector3 origin)
    {
        origin = probeCameraOrigin;
        __result = true;
        return false;
    }

    private static bool ProbeEyeCall(Player __instance)
    {
        eyeSeenInCall = __instance.m_eye.position;
        if (failBeforePostfix) throw eyeFailure;
        return false;
    }

    private static void ProbeLaterPostfix(Player __instance)
    {
        __instance.m_eye.position = probeLaterEye;
        throw eyeFailure;
    }

    private void CheckEyeOriginRecovery()
    {
        var injection = new Harmony("sighsorry.Homestead.CompatibilityProbe.EyeOrigin");
        var fixture = new GameObject("Eye origin fixture");
        fixture.SetActive(false);
        GameObject eye = new GameObject("Eye");
        try
        {
            Player player = fixture.AddComponent<Player>();
            player.m_eye = eye.transform;
            injection.Patch(mod.GetType("Homestead.ZoneBuildCamera", true).GetMethod("TryGetBuildCameraOrigin", Any),
                prefix: new HarmonyMethod(typeof(Probe), nameof(ProbeCameraOrigin)));
            foreach (string name in new[] { "PieceRayTest", "UpdateWearNTearHover", "CopyPiece", "RemovePiece" })
            {
                MethodInfo target = AccessTools.DeclaredMethod(typeof(Player), name);
                injection.Patch(target,
                    prefix: new HarmonyMethod(typeof(Probe), nameof(ProbeEyeCall)) { after = new[] { "sighsorry.Homestead" } },
                    postfix: new HarmonyMethod(typeof(Probe), nameof(ProbeLaterPostfix)) { after = new[] { "sighsorry.Homestead" } });
                foreach (bool early in new[] { true, false })
                {
                    failBeforePostfix = early;
                    Vector3 original = Vector3.forward * 9f;
                    eye.transform.position = original;
                    eyeSeenInCall = Vector3.zero;
                    Exception caught = null;
                    try { target.Invoke(player, new object[target.GetParameters().Length]); }
                    catch (TargetInvocationException ex) { caught = ex.InnerException; }
                    Check(eyeSeenInCall == probeCameraOrigin && ReferenceEquals(caught, eyeFailure) &&
                        eye.transform.position == (early ? original : probeLaterEye),
                        name + (early ? " restores eye and propagates original exception" : " preserves later postfix change and exception"));
                }
            }
        }
        finally
        {
            injection.UnpatchSelf();
            Destroy(eye);
            Destroy(fixture);
        }
    }
}
