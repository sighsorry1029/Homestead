using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using UnityEngine;

namespace Homestead;

// Only the public material contract is used. Homestead owns its ledger and UI;
// CFC owns source selection, ownership proofs, exact debits and rollback.
internal static class CraftFromCompat
{
    internal const string PluginGuid = "sighsorry.CraftFrom";
    private delegate IDisposable RegisterPolicy(string provider, string[] prefabs, Func<Container, long, bool> access);
    private delegate IDisposable RequestDeposit(Player player, Container destination,
        Func<KeyValuePair<string, int>[]> missing, Func<ItemDrop.ItemData, bool> filter,
        Func<bool> validate, Func<KeyValuePair<string, int>[], bool> deposit, Action rollback,
        Action<int, string> completed);

    private sealed class Pending
    {
        internal IDisposable? Handle;
        internal bool Finished;
    }

    private static readonly Dictionary<Container, Pending> PendingRequests = new();
    private static RequestDeposit? _request;
    private static Func<Container, bool>? _blocked;
    private static Func<ItemDrop.ItemData, bool>? _plainItem;
    private static IDisposable? _policy;
    private static ManualLogSource? _logger;
    internal static bool IsInstalled { get; private set; }
    internal static bool IsAvailable => _request != null && _policy != null;
    internal static bool Succeeded(string status) => status == "committed" || status == "empty";

    internal static void Initialize(ManualLogSource logger)
    {
        _logger = logger;
        IsInstalled = Chainloader.PluginInfos.TryGetValue(PluginGuid, out var plugin);
        if (!IsInstalled) return;
        try
        {
            Type? api = plugin!.Instance.GetType().Assembly.GetType("CraftFrom.API", false);
            PropertyInfo? version = api?.GetProperty("MaterialContractVersion", BindingFlags.Public | BindingFlags.Static);
            if (version?.PropertyType != typeof(int) || (int)version.GetValue(null)! != 1)
                throw new InvalidOperationException("unsupported material contract");
            MethodInfo? registration = api!.GetMethod("RegisterContainerPolicy", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(string), typeof(string[]), typeof(Func<Container, long, bool>) }, null);
            MethodInfo? request = api.GetMethod("RequestMaterialDeposit", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(Player), typeof(Container), typeof(Func<KeyValuePair<string, int>[]>),
                    typeof(Func<ItemDrop.ItemData, bool>), typeof(Func<bool>),
                    typeof(Func<KeyValuePair<string, int>[], bool>), typeof(Action), typeof(Action<int, string>) }, null);
            if (registration?.ReturnType != typeof(IDisposable))
                throw new InvalidOperationException("material API signature mismatch");
            RegisterPolicy register = (RegisterPolicy)registration.CreateDelegate(typeof(RegisterPolicy));
            // Install escrow exclusions even if another required operation fails
            // to bind. An incompatible integration must not expose its ledger.
            _policy = register("sighsorry.Homestead", new[] {
                ZoneBlueprintPlanChestPrefab.PrefabName
            }, (container, player) => IsAvailable && CanDeposit(container, player));
            if (request?.ReturnType != typeof(IDisposable)) throw new InvalidOperationException("material request contract is missing");
            MethodInfo? blocked = api.GetMethod("IsMaterialTargetBlocked", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(Container) }, null);
            MethodInfo? plain = api.GetMethod("IsPlainDepositItem", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(ItemDrop.ItemData) }, null);
            if (blocked?.ReturnType != typeof(bool) || plain?.ReturnType != typeof(bool))
                throw new InvalidOperationException("material trust/item contract is missing");
            _blocked = (Func<Container, bool>)blocked.CreateDelegate(typeof(Func<Container, bool>));
            _plainItem = (Func<ItemDrop.ItemData, bool>)plain.CreateDelegate(typeof(Func<ItemDrop.ItemData, bool>));
            _request = (RequestDeposit)request.CreateDelegate(typeof(RequestDeposit));
            if (_policy == null) throw new InvalidOperationException("container policy registration rejected");
            logger.LogInfo("CraftFrom material integration enabled.");
        }
        catch (Exception ex)
        {
            _request = null;
            _policy?.Dispose();
            _policy = null;
            logger.LogWarning($"CraftFrom automatic deposits disabled: {ex.GetBaseException().Message}");
        }
    }

    // Called on the owning peer: never read Player.m_localPlayer here.
    internal static bool CanDeposit(Container destination, long playerId)
    {
        if (ZoneBlueprintConfirmation.IsSettling(destination)) return false;
        ZNetView? view = destination ? destination.GetComponent<ZNetView>() : null;
        ZDO? zdo = view && view.IsValid() ? view.GetZDO() : null;
        if (zdo == null || playerId == 0L) return false;
        return zdo.GetPrefab() == ZoneBlueprintPlanChestPrefab.PrefabHash &&
            !zdo.GetBool("hs_plan_confirmed", false) &&
            !string.IsNullOrWhiteSpace(zdo.GetString(ZoneBlueprintPlanAnchor.BlueprintNameKey, ""));
    }

    internal static bool IsBusy(Component? target)
    {
        Container? container = target ? target.GetComponent<Container>() : null;
        return container != null && (PendingRequests.ContainsKey(container) || ZoneBlueprintConfirmation.IsSettling(container));
    }

    internal static bool IsBlocked(Component? target)
    {
        Container? container = target ? target.GetComponent<Container>() : null;
        if (container == null || _blocked == null) return false;
        try { return _blocked(container); }
        catch { return true; }
    }

    internal static bool IsPlainItem(ItemDrop.ItemData item) => _plainItem?.Invoke(item) == true;

    internal static bool Begin(Component target, Player player, Func<List<ZoneBlueprintRequirement>> missing,
        Func<bool> validate, Func<KeyValuePair<string, int>[], bool> deposit, Action rollback,
        Action<int, string> completed)
    {
        Container? container = target ? target.GetComponent<Container>() : null;
        ZNetView? view = container ? container.GetComponent<ZNetView>() : null;
        if (!IsAvailable || !container || !view || !view.IsValid() || !player || IsBusy(container)) return false;
        ZDOID id = view.GetZDO().m_uid;
        Pending pending = new();
        PendingRequests.Add(container, pending);
        try
        {
            IDisposable handle = _request!(player, container,
                () => missing().Where(row => row.Amount > 0 && !string.IsNullOrWhiteSpace(row.PrefabName))
                    .Select(row => new KeyValuePair<string, int>(row.PrefabName, row.Amount)).ToArray(),
                item => item != null && !item.m_shared.m_questItem && !player.IsItemEquiped(item),
                () => !pending.Finished && target && player && Player.m_localPlayer == player && view && view.IsValid() &&
                    view.GetZDO().m_uid == id && CanDeposit(container, player.GetPlayerID()) && validate(),
                deposit, rollback,
                (amount, status) =>
                {
                    if (pending.Finished) return;
                    pending.Finished = true;
                    PendingRequests.Remove(container);
                    pending.Handle = null;
                    if (target && player) completed(amount, status);
                });
            if (pending.Finished) handle?.Dispose();
            else pending.Handle = handle;
            return true;
        }
        catch (Exception ex)
        {
            pending.Finished = true;
            PendingRequests.Remove(container);
            _logger?.LogWarning($"CraftFrom deposit request failed: {ex.GetBaseException().Message}");
            return false;
        }
    }

    internal static void Cancel(Component target)
    {
        Container? container = target ? target.GetComponent<Container>() : null;
        if (container == null || !PendingRequests.TryGetValue(container, out Pending pending)) return;
        PendingRequests.Remove(container);
        pending.Finished = true;
        pending.Handle?.Dispose();
        pending.Handle = null;
    }

    internal static void Reset()
    {
        foreach (Pending pending in PendingRequests.Values.ToArray())
        {
            pending.Finished = true;
            pending.Handle?.Dispose();
        }
        PendingRequests.Clear();
    }

    internal static void Shutdown()
    {
        Reset();
        _policy?.Dispose();
        _policy = null;
        _request = null;
        _blocked = null;
        _plainItem = null;
        IsInstalled = false;
    }
}
