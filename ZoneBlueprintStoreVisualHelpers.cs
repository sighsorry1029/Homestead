using System;
using System.Linq;
using BepInEx.Logging;
using UnityEngine;

namespace Homestead;

internal static class ZoneBlueprintStoreVisuals
{
    private static ManualLogSource? _logger;
    private static AudioSource? _tradeSound;

    public static void Initialize(ManualLogSource logger)
    {
        _logger = logger;
    }

    public static void Message(string message, MessageHud.MessageType type)
    {
        _logger?.LogInfo(message);
        Player.m_localPlayer?.Message(type, message);
    }

    internal static void PlayTradeSound()
    {
        var root = HomesteadUi.CustomGUIFront;
        if (!root || !Player.m_localPlayer || !ZNet.instance || ZNet.instance.IsDedicated()) return;
        try
        {
            if (!_tradeSound)
            {
                var mixer = AudioMan.instance?.m_masterMixer?.FindMatchingGroups("GUI")
                    .FirstOrDefault(group => group.name == "GUI");
                if (!mixer) return;
                // The UI root outlives individual store panels and owns the source until scene teardown.
                _tradeSound = root!.AddComponent<AudioSource>();
                _tradeSound.playOnAwake = false;
                _tradeSound.spatialBlend = 0f;
                _tradeSound.bypassReverbZones = true;
                _tradeSound.outputAudioMixerGroup = mixer;
                _tradeSound.volume = .5f;
            }
            AudioClip clip = BlueprintChestAssets.LoadTradeSound();
            if (!clip) throw new InvalidOperationException("Missing trade coin clip");
            _tradeSound!.clip = clip;
            _tradeSound.pitch = UnityEngine.Random.Range(.9f, 1f);
            _tradeSound.Play();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning($"Could not play store trade sound: {ex.Message}");
        }
    }

    public static GameObject? FindItemPrefab(string prefabName)
    {
        if (string.IsNullOrWhiteSpace(prefabName))
        {
            return null;
        }

        return ObjectDB.instance?.GetItemPrefab(prefabName) ?? ZNetScene.instance?.GetPrefab(prefabName);
    }

    public static GameObject? FindItemPrefabByDisplayName(string token)
    {
        if (ObjectDB.instance == null)
        {
            return null;
        }

        foreach (GameObject prefab in ObjectDB.instance.m_items)
        {
            if (!prefab)
            {
                continue;
            }

            ItemDrop drop = prefab.GetComponent<ItemDrop>();
            if (drop == null)
            {
                continue;
            }

            string prefabName = Utils.GetPrefabName(prefab);
            string sharedName = drop.m_itemData.m_shared.m_name;
            string localized = Localization.instance != null ? Localization.instance.Localize(sharedName) : sharedName;
            if (string.Equals(prefabName, token, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sharedName, token, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(localized, token, StringComparison.OrdinalIgnoreCase))
            {
                return prefab;
            }
        }

        return null;
    }
}
