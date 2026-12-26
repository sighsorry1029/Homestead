using System;
using UnityEngine;

namespace Homestead;

internal static class ZoneBlueprintStoreMaintenance
{
    private const float OrphanDraftSweepInterval = 300f;
    private static float _nextOrphanDraftSweep;

    public static void ResetForWorldSession()
    {
        _nextOrphanDraftSweep = 0f;
    }

    public static void RunOrphanDraftSweepIfDue()
    {
        if (ZNet.instance == null || !ZNet.instance.IsServer() || ZDOMan.instance == null)
        {
            return;
        }

        if (Time.time < _nextOrphanDraftSweep)
        {
            return;
        }

        _nextOrphanDraftSweep = Time.time + OrphanDraftSweepInterval;
        TimeSpan grace = GetOrphanDraftGraceTime();
        if (grace <= TimeSpan.Zero)
        {
            return;
        }

        ZoneBlueprintStoreDraftRepository.SweepOrphanDrafts(grace);
    }

    private static TimeSpan GetOrphanDraftGraceTime()
    {
        int timeout = BlueprintConfig.ChestTimeoutMinutes;
        return timeout <= 0 ? TimeSpan.Zero : TimeSpan.FromMinutes(timeout);
    }
}
