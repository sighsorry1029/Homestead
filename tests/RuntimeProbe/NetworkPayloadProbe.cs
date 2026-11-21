using System;
using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;

public sealed partial class Probe
{
    private void CheckBlueprintPayloadLimits()
    {
        Type network = mod.GetType("Homestead.ZoneBlueprintNetworkPayload", true);
        var uploadKb = (ConfigEntry<int>)mod.GetType("Homestead.BlueprintConfig", true)
            .GetField("_maxUploadKb", Any).GetValue(null);
        int originalLimit = uploadKb.Value;
        const string blueprintText = "#Name:payload 경계\n#Pieces\nwood_floor;Building;0;0;0;0;0;0;1;;1;1;1\n";

        (bool Success, object Blueprint, string Reason) Read(string method, byte[] bytes, string encoding)
        {
            object[] args = { bytes, encoding, null, null };
            bool success = (bool)network.GetMethod(method, BindingFlags.Public | BindingFlags.Static).Invoke(null, args);
            return (success, args[2], (string)args[3]);
        }
        void Expect(string method, byte[] bytes, string encoding, bool success, string scenario, int entries = 1)
        {
            var result = Read(method, bytes, encoding);
            Check(result.Success == success && (success
                ? result.Blueprint != null && result.Reason == "" &&
                  ((IList)result.Blueprint.GetType().GetProperty("Entries").GetValue(result.Blueprint)).Count == entries
                : result.Blueprint == null && !string.IsNullOrEmpty(result.Reason)),
                method + " " + scenario);
        }
        byte[] Sized(int bytes)
        {
            string prefix = blueprintText + "# ";
            return CompressProbeText(prefix + new string('x', bytes - Encoding.UTF8.GetByteCount(prefix)));
        }
        try
        {
            uploadKb.Value = 64;
            byte[] valid = CompressProbeText(blueprintText);
            foreach (string method in new[] { "TryDeserializeBlueprintUpload", "TryDeserializeBlueprintPayload" })
            {
                Expect(method, valid, "gzip", true, "accepts a valid blueprint");
                Expect(method, valid, "GZIP", true, "keeps case-insensitive encoding");
                var parsed = Read(method, valid, "gzip");
                Check((string)parsed.Blueprint.GetType().GetProperty("Name").GetValue(parsed.Blueprint) == "payload 경계",
                    method + " preserves UTF-8 blueprint metadata");
                Expect(method, null, "gzip", false, "rejects null payload");
                Expect(method, new byte[0], "gzip", false, "rejects empty payload");
                Expect(method, valid, "plain", false, "rejects unsupported encoding");
                Expect(method, Encoding.UTF8.GetBytes(new string('x', 100)), "gzip", false, "rejects corrupt gzip");
                Expect(method, new byte[1024 * 1024 + 1], "gzip", false, "retains compressed byte limit");
                string oversizeReason = (string)Call("HomesteadLocalization", "Format",
                    "hs_blueprint_payload_too_large_compressed", new object[] {
                        Call("ZoneBlueprintNetworkPayload", "FormatBytes", 1024 * 1024 + 1),
                        Call("ZoneBlueprintNetworkPayload", "FormatBytes", 1024 * 1024) });
                Check(Read(method, new byte[1024 * 1024 + 1], "gzip").Reason == oversizeReason,
                    method + " rejects compressed size before trying to decode gzip");
                Expect(method, CompressProbeText("unrecognized blueprint line"), "gzip", true,
                    "preserves tolerant parser behavior for zero-entry text", entries: 0);
                Expect(method, Sized(64 * 1024), "gzip", true, "accepts exactly the upload byte limit");
            }
            byte[] overUpload = Sized(64 * 1024 + 1);
            Expect("TryDeserializeBlueprintUpload", overUpload, "gzip", false, "rejects one byte over the upload limit");
            Expect("TryDeserializeBlueprintPayload", overUpload, "gzip", true, "allows responses larger than the upload limit");
            uploadKb.Value = 128;
            Expect("TryDeserializeBlueprintUpload", overUpload, "gzip", true, "uses a live upload-limit change");
            Expect("TryDeserializeBlueprintPayload", Sized(16 * 1024 * 1024 + 1), "gzip", false,
                "retains the general decompressed byte limit");
        }
        finally { uploadKb.Value = originalLimit; }
    }

    private static byte[] CompressProbeText(string text)
    {
        byte[] input = Encoding.UTF8.GetBytes(text);
        using (var output = new MemoryStream())
        {
            using (var gzip = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
                gzip.Write(input, 0, input.Length);
            return output.ToArray();
        }
    }
}
