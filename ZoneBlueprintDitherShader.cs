using System;
using System.IO;
using UnityEngine;

namespace Homestead;

internal static class ZoneBlueprintDitherShader
{
    private static AssetBundle? _bundle;
    private static Shader? _shader;
    private static bool _attempted;

    internal static Shader? Get()
    {
        if (_attempted) return _shader;
        _attempted = true;
        try
        {
            string target = Application.platform switch
            {
                RuntimePlatform.WindowsPlayer or RuntimePlatform.WindowsEditor => "StandaloneWindows64",
                RuntimePlatform.OSXPlayer or RuntimePlatform.OSXEditor => "StandaloneOSX",
                RuntimePlatform.LinuxPlayer or RuntimePlatform.LinuxEditor => "StandaloneLinux64",
                _ => throw new NotSupportedException(Application.platform.ToString())
            };
            using Stream stream = typeof(ZoneBlueprintDitherShader).Assembly.GetManifestResourceStream(
                $"Homestead.PlanPreview.{target}.bundle") ?? throw new FileNotFoundException(target);
            using MemoryStream bytes = new();
            stream.CopyTo(bytes);
            _bundle = AssetBundle.LoadFromMemory(bytes.ToArray());
            Shader? shader = _bundle ? _bundle!.LoadAsset<Shader>("assets/planpreviewdither.shader") : null;
            if (!shader || !shader!.isSupported)
                throw new NotSupportedException($"Shader unavailable on {SystemInfo.graphicsDeviceType}");
            _shader = shader;
        }
        catch (Exception ex)
        {
            if (_bundle) _bundle!.Unload(true);
            _bundle = null;
            HomesteadPlugin.HomesteadLogger.LogWarning($"Using transparent blueprint ghosts: {ex.Message}");
        }
        return _shader;
    }

    internal static void Shutdown()
    {
        // Already displayed ghosts may still reference the shader during teardown.
        if (_bundle) _bundle!.Unload(false);
        _bundle = null;
        _shader = null;
        _attempted = false;
    }
}
