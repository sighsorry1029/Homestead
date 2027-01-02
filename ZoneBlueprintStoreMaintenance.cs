using System;
using UnityEngine;

namespace Homestead;

internal static class ZoneBlueprintStoreMaintenance
{
    private const float OrphanDraftSweepInterval = 300f;
    private static readonly TimeSpan OrphanDraftGrace = TimeSpan.FromMinutes(30);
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
        ZoneBlueprintStoreDraftRepository.SweepOrphanDrafts(OrphanDraftGrace);
    }
}
