using System.Linq;

namespace Homestead;

internal static class ZoneBlueprintStorePreviewPayload
{
    public static ZoneBlueprintFile CreatePreviewBlueprint(ZoneBlueprintFile source)
    {
        ZoneBlueprintFile preview = new()
        {
            Version = source.Version,
            Name = source.Name,
            Creator = source.Creator,
            World = source.World,
            SavedAt = source.SavedAt,
            Radius = source.Radius,
            SnapPoints = source.SnapPoints
                .Select(snapPoint => new ZoneBlueprintSnapPoint
                {
                    LocalX = snapPoint.LocalX,
                    LocalY = snapPoint.LocalY,
                    LocalZ = snapPoint.LocalZ
                })
                .ToList(),
            TerrainContacts = []
        };

        foreach (ZoneBlueprintEntry entry in source.Entries)
        {
            preview.Entries.Add(new ZoneBlueprintEntry
            {
                Prefab = entry.Prefab,
                LocalPos = entry.LocalPos.ToArray(),
                LocalRot = entry.LocalRot.ToArray(),
                Scale = entry.Scale.ToArray(),
                Text = ""
            });
        }

        return preview;
    }
}
