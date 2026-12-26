using System;
using System.IO;
using System.Linq;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;

public sealed partial class Probe
{
    private void CheckConfigLocalization()
    {
        var owner = Chainloader.PluginInfos["sighsorry.Homestead"].Instance;
        var manager = Chainloader.PluginInfos["sighsorry.ConfigManager"];
        var assembly = manager.Instance.GetType().Assembly;
        var rowType = assembly.GetType("ConfigurationManager.ConfigSettingEntry", true);
        var draw = AccessTools.Method(assembly.GetType("ConfigurationManager.SettingFieldDrawer", true), "ObjectToGuiContent");
        object Row(ConfigEntryBase entry) => Activator.CreateInstance(rowType, entry, owner);
        object Read(object row, string property) => AccessTools.Property(row.GetType(), property).GetValue(row);
        string Label(object value) => (string)Read(draw.Invoke(null, new[] { value }), "text");
        var entries = owner.Config.Select(pair => pair.Value).ToArray();
        var original = entries.ToDictionary(e => e.Definition, e => e.GetSerializedValue());
        var grid = entries.Single(e => e.Definition.Key == "Grid Size");
        var toggle = entries.Single(e => e.Definition.Key == "Position Adjust");
        var language = Localization.instance.GetSelectedLanguage();
        void Switch(string name)
        {
            AccessTools.Method(typeof(Localization), "Clear").Invoke(Localization.instance, null);
            Localization.instance.SetupLanguage(name);
        }

        ConfigDefinition[] VisibleOrder(string interfaceTitle)
        {
            // Use the manager's own grouping and filtering, including its deferred list rebuild.
            var cm = manager.Instance;
            AccessTools.Method(cm.GetType(), "BuildSettingList").Invoke(cm, null);
            AccessTools.Method(cm.GetType(), "RebuildFilteredSettingList").Invoke(cm, null);
            object Field(object source, string name) => AccessTools.Field(source.GetType(), name).GetValue(source);
            object[] Items(object source, string name) => ((System.Collections.IEnumerable)Field(source, name)).Cast<object>().ToArray();
            var plugin = Items(cm, "_filteredSetings").Single(p => ((BepInEx.BepInPlugin)Field(p, "Info")).GUID == owner.Info.Metadata.GUID);
            var groups = Items(plugin, "Categories");
            var titles = groups.Select(g => (string)Field(g, "Name")).ToArray();
            var rows = groups.Select(g => Items(g, "Settings")).ToArray();
            Check(titles.Select(t => t.Split(' ')[0]).SequenceEqual(new[] { "01", "02", "03", "04", "05", "06", "07", "08", "99" }) &&
                  titles[1] == interfaceTitle && rows.Select(r => r.Length).SequenceEqual(new[] { 2, 5, 8, 15, 15, 13, 12, 5, 2 }),
                $"ConfigManager section order and visible counts for {interfaceTitle}");
            for (int i = 0; i < rows.Length; i++)
            {
                var order = rows[i].Select(r => (int)Read(r, "Order")).ToArray();
                if (order.Contains(0) || order.Distinct().Count() != order.Length)
                    throw new Exception("Missing or duplicate order in " + titles[i]);
                File.AppendAllText(report, titles[i] + " | " + string.Join(" | ", rows[i].Select(r => (string)Read(r, "DispName"))) + "\n");
            }
            ConfigDefinition Definition(object row) => ((ConfigEntryBase)Read(row, "Entry")).Definition;
            Check(rows[4].Skip(13).All(r => Definition(r).Section == "02 - Client") &&
                  rows[5].Skip(11).All(r => Definition(r).Section == "01 - General"),
                "camera light and area repair settings retain their original config sections");
            return rows.SelectMany(group => group).Select(Definition).ToArray();
        }

        try
        {
            Switch("English");
            var englishOrder = VisibleOrder("02 - Interface");
            var english = entries.ToDictionary(e => e, Row);
            string gridLabel = (string)Read(english[grid], "DispName");
            Check(gridLabel == "Hammer Grid Size" && grid.Definition.Section == "04 - Placement Controls",
                $"ConfigManager {manager.Metadata.Version} reads English grid label '{gridLabel}' in '{grid.Definition.Section}'");
            Switch("Korean");
            Check(englishOrder.SequenceEqual(VisibleOrder("02 - 인터페이스")), "identical visible setting order in English and Korean");
            var korean = entries.ToDictionary(e => e, Row);
            foreach (var entry in entries)
            {
                var row = korean[entry];
                string description = (string)Read(row, "Description");
                bool synced = entry.Description.Description.EndsWith("[Synced with Server]");
                if (description == (string)Read(english[entry], "Description") ||
                    !description.EndsWith(synced ? "[서버 동기화]" : "[클라이언트 전용]") ||
                    Equals(Read(row, "DispName"), Read(english[entry], "DispName")) ||
                    Equals(Read(row, "Category"), Read(english[entry], "Category")) ||
                    !Equals(Read(row, "Order"), Read(english[entry], "Order")))
                    throw new Exception($"Localization or order mismatch for {entry.Definition}: {Read(row, "Category")} / {Read(row, "DispName")} / {description}");
            }
            Check(korean.Values.Count(row => Equals(Read(row, "Browsable"), false)) == 6 &&
                  korean.Values.Select(row => Read(row, "Category")).Distinct().Count() == 9,
                $"Korean labels, tooltips, scopes and order for {entries.Length} settings, 9 sections, 6 hidden");
            Check((string)Read(korean[grid], "DispName") == "망치 격자 간격" &&
                  (string)Read(korean[grid], "Category") == "04 - 배치 조작" && (int)Read(korean[grid], "Order") == 990 &&
                  ((string)Read(korean[entries.Single(e => e.Definition.Key == "Repair Station")], "Description")).Contains("$piece_forge"),
                "hammer grid retains priority and station tooltip preserves literal prefab token");
            var modes = entries.Where(e => e.SettingType.IsEnum && e.SettingType.Assembly == mod)
                .Select(e => e.SettingType).Distinct().SelectMany(t => Enum.GetValues(t).Cast<object>()).ToArray();
            Check(modes.Length > 0 && modes.All(v => v.ToString() == "Homestead" || v.ToString() == "InfinityHammer" ||
                Label(v).Any(c => c >= '가' && c <= '힣')), $"translated {modes.Length} enum choices including unchanged mod names");
            object previous = toggle.BoxedValue;
            var next = Enum.Parse(toggle.SettingType, previous.ToString() == "On" ? "Off" : "On");
            try
            {
                AccessTools.Method(rowType, "Set").Invoke(korean[toggle], new[] { next });
                Check(toggle.GetSerializedValue() == next.ToString() && File.ReadAllText(owner.Config.ConfigFilePath)
                    .Contains("Position Adjust = " + next), "Korean choice writes the original key and raw enum value");
            }
            finally { toggle.BoxedValue = previous; }
            Switch("German");
            Check((string)Read(Row(grid), "DispName") == "Raster" && Label(Enum.Parse(toggle.SettingType, "On")) == "Ein" &&
                  Equals(Read(Row(grid), "Description"), Read(english[grid], "Description")),
                "personal override, case-insensitive translation pack and English fallback coexist");
            Switch("English");
            Check(Label(Enum.Parse(toggle.SettingType, "On")) == "On" && entries.All(e =>
                original[e.Definition] == e.GetSerializedValue() && Equals(Read(Row(e), "DispName"), Read(english[e], "DispName"))),
                "English restored without altering config definitions or values");
        }
        finally { Switch(language); }
    }
}
