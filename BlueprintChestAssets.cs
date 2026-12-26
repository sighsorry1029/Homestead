using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Audio;
using Object = UnityEngine.Object;

namespace Homestead;

internal static class BlueprintChestAssets
{
    private static AssetBundle? _bundle;
    private static GameObject? _deposit;
    private static GameObject? _finish;
    private static AudioClip[]? _coins;
    private static bool _failed;
    private static AssetBundle Bundle => _bundle ??= HomesteadPrefabs.LoadBundle("BlueprintChest");

    internal static AudioClip LoadTradeSound()
    {
        _coins ??= Enumerable.Range(1, 4)
            .Select(i => Bundle.LoadAsset<AudioClip>($"assets/vanillasfx/pickup_coins{i:00}.ogg"))
            .ToArray();
        return _coins[UnityEngine.Random.Range(0, _coins.Length)];
    }

    internal static GameObject? Load()
    {
        if (_failed) return null;
        try
        {
            GameObject chest = Bundle.LoadAsset<GameObject>($"assets/chest/{ZoneBlueprintPlanChestPrefab.PrefabName}.prefab");
            if (!chest || !chest.GetComponent<ZNetView>() || !chest.GetComponent<Container>() ||
                !chest.GetComponent<Piece>() || !chest.GetComponent<WearNTear>())
                throw new InvalidOperationException("Missing networked chest components");
            return chest;
        }
        catch (Exception ex)
        {
            _failed = true;
            HomesteadPlugin.HomesteadLogger.LogError($"Unable to load the blueprint chest bundle: {ex}");
            return null;
        }
    }

    internal static void ConfigureEffects(Piece piece, Container box, WearNTear wear)
    {
        if (ZNet.instance && ZNet.instance.IsDedicated())
        {
            // Keep the piece and its colliders. Effect instances have no network state.
            piece.m_placeEffect = new EffectList();
            box.m_openEffects = new EffectList();
            box.m_closeEffects = new EffectList();
            wear.m_hitEffect = new EffectList();
            wear.m_destroyedEffect = new EffectList();
            return;
        }

        BlueprintChestSlide.Attach(box, wear.m_snow);
        try
        {
            _deposit = Bundle.LoadAsset<GameObject>("assets/chest/deposit.prefab");
            _finish = Bundle.LoadAsset<GameObject>("assets/chest/finish.prefab");
            AudioMixerGroup? group = AudioMan.instance?.m_masterMixer?.FindMatchingGroups("SFX")
                .FirstOrDefault(candidate => candidate.name == "SFX");
            if (!group) return;

            void Route(GameObject effect)
            {
                if (!effect) return;
                foreach (var source in effect.GetComponentsInChildren<AudioSource>(true))
                    source.outputAudioMixerGroup = group;
            }

            foreach (EffectList list in new[] { piece.m_placeEffect, box.m_openEffects, box.m_closeEffects,
                         wear.m_hitEffect, wear.m_destroyedEffect })
                foreach (var entry in list.m_effectPrefabs)
                    Route(entry.m_prefab);
            Route(_deposit);
            Route(_finish);
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning($"Could not configure blueprint chest effects: {ex.Message}");
        }
    }

    internal static void Play(Vector3 position, Quaternion rotation, bool finished)
    {
        GameObject? effect = finished ? _finish : _deposit;
        if (!effect || !Player.m_localPlayer) return;
        try
        {
            // Finish continues playing after the plan anchor is removed.
            Object.Instantiate(effect, position, rotation);
        }
        catch (Exception ex)
        {
            HomesteadPlugin.HomesteadLogger.LogWarning($"Could not play blueprint chest effect: {ex.Message}");
        }
    }

    internal static void Shutdown()
    {
        _deposit = _finish = null;
        _coins = null;
        if (_bundle) _bundle!.Unload(false);
        _bundle = null;
        _failed = false;
    }
}

// Container.UpdateUseVisual switches the same child for the local owner and remote observers.
// Keep the signal separate from the moving board so disabling it can drive the return stroke.
internal sealed class BlueprintChestOpenSignal : MonoBehaviour
{
    private void OnEnable() => transform.parent.GetComponent<BlueprintChestSlide>().enabled = true;

    private void OnDisable()
    {
        if (transform.parent && transform.parent.gameObject.activeInHierarchy &&
            transform.parent.TryGetComponent(out BlueprintChestSlide slide))
            slide.enabled = true;
    }
}

internal sealed class BlueprintChestSlide : MonoBehaviour
{
    private const float Duration = .46f;
    [SerializeField] private Transform _board = null!;
    [SerializeField] private Transform _stays = null!;
    [SerializeField] private Transform _closed = null!;
    [SerializeField] private Transform _open = null!;
    [SerializeField] private Renderer _snow = null!;
    private Vector3 _socket;
    private float _length;
    private float _progress;

    internal static void Attach(Container box, Renderer snow)
    {
        Transform bench = box.m_open.transform.parent;
        var slide = bench.gameObject.AddComponent<BlueprintChestSlide>();
        slide.enabled = false;
        slide._closed = box.m_closed.transform;
        slide._open = box.m_open.transform;
        slide._board = bench.Find("Board");
        slide._stays = bench.Find("Stays");
        slide._snow = snow;
        box.m_open.AddComponent<BlueprintChestOpenSignal>();
    }

    private void Awake()
    {
        _socket = _board.Find("Socket").localPosition;
        _length = (_closed.localPosition + _closed.localRotation * _socket - _stays.localPosition).magnitude;
    }

    private void Update()
    {
        float target = _open.gameObject.activeSelf ? 1f : 0f;
        _progress = Mathf.MoveTowards(_progress, target, Time.deltaTime / Duration);
        bool shut = _progress == 0f;
        if (_stays.gameObject.activeSelf == shut) _stays.gameObject.SetActive(!shut);
        if (_snow.enabled != shut) _snow.enabled = shut;
        if (shut)
        {
            _board.SetLocalPositionAndRotation(_closed.localPosition, _closed.localRotation);
        }
        else
        {
            // The front pin rides the sloped rail. The fixed-length stay and the underside
            // socket form a triangle with the pin, determining the pitch without a physics joint.
            float travel = Mathf.SmoothStep(0f, 1f, _progress * _progress);
            Vector3 pin = Vector3.Lerp(_closed.localPosition, _open.localPosition, travel);
            Vector3 span = _stays.localPosition - pin;
            float cos = (span.sqrMagnitude + _socket.sqrMagnitude - _length * _length) /
                        (2f * span.magnitude * _socket.magnitude);
            float tilt = Mathf.Atan2(span.y, span.z) + Mathf.Acos(Mathf.Clamp(cos, -1f, 1f))
                         - Mathf.Atan2(_socket.y, _socket.z);
            Quaternion pose = Quaternion.Euler(-tilt * Mathf.Rad2Deg, 0f, 0f);
            _board.SetLocalPositionAndRotation(pin, pose);
            _stays.localRotation = Quaternion.FromToRotation(Vector3.back, pose * _socket - span);
        }
        if (_progress == target) enabled = false;
    }
}
