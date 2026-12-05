using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using GlobalEnums;
using UnityEngine;

namespace SilksongTrailMinimap;

internal sealed class CollectionPins
{
    public const string PluginId = "Reits.CollectionPin";

    private readonly FieldInfo instance;
    private readonly FieldInfo owningMap;
    private readonly FieldInfo root;
    private readonly FieldInfo zoneAliases;
    private readonly HashSet<string> visibleAliases = new(StringComparer.Ordinal);
    private readonly Type controllerType;
    private readonly PropertyInfo mapUnlock;
    private readonly MethodInfo shouldShow;
    private readonly ConfigEntry<bool>? fleas;
    private readonly ConfigEntry<bool>? mapLock;

    public bool? ShowsFleas => fleas?.Value;
    public bool RequiresMap => mapLock?.Value == true;

    private CollectionPins(Assembly assembly, ConfigFile config)
    {
        var manager = assembly.GetType("CollectionPin.Scripts.CollectionPinManager", throwOnError: true)!;
        controllerType = assembly.GetType("CollectionPin.CollectionPinController", throwOnError: true)!;
        instance = manager.GetField("Ins", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(manager.FullName, "Ins");
        owningMap = NativeMap.RequireField(manager, "_gameMap");
        root = NativeMap.RequireField(manager, "collectionTransform");
        zoneAliases = NativeMap.RequireField(manager, "zoneToMap");
        mapUnlock = controllerType.GetProperty("MapUnlock") ?? throw new MissingMemberException(controllerType.FullName, "MapUnlock");
        shouldShow = controllerType.GetMethod("ShouldShow") ?? throw new MissingMethodException(controllerType.FullName, "ShouldShow");
        if (config.TryGetEntry<bool>("PinsFilter", "Flea", out var setting)) fleas = setting;
        if (config.TryGetEntry<bool>("Lock", "Map", out var lockSetting)) mapLock = lockSetting;
    }

    public static CollectionPins? Connect(ManualLogSource log)
    {
        if (!Chainloader.PluginInfos.TryGetValue(PluginId, out var plugin) || !plugin.Instance) return null;
        try
        {
            return new CollectionPins(plugin.Instance.GetType().Assembly, plugin.Instance.Config);
        }
        catch (Exception error) when (error is TypeLoadException or MissingMemberException)
        {
            log.LogWarning($"CollectionPin icon interface is unavailable: {error.Message}");
            return null;
        }
    }

    public void Collect(GameMap map, NativeMap native, Vector2 center, float span, Matrix4x4 worldToMap, List<MinimapPin> icons)
    {
        var manager = instance.GetValue(null);
        if (manager == null || !ReferenceEquals(owningMap.GetValue(manager), map)
            || root.GetValue(manager) is not Transform container || !container) return;

        visibleAliases.Clear();
        if (zoneAliases.GetValue(manager) is Dictionary<MapZone, string> names)
        {
            foreach (var zone in native.VisibleZones)
                if (names.TryGetValue(zone, out string alias) && alias.Length != 0) visibleAliases.Add(alias);
        }
        foreach (Transform child in container)
        {
            Vector2 position = worldToMap.MultiplyPoint3x4(child.position);
            if ((position - center).sqrMagnitude > span * span) continue;
            var controller = child.GetComponent(controllerType);
            if (!controller || mapUnlock.GetValue(controller) is not string unlock || unlock.Length == 0
                || (!native.VisibleMaps.Contains(unlock) && !visibleAliases.Contains(unlock))) continue;

            if (shouldShow.Invoke(controller, null) is true) MinimapPins.AddPin(child, worldToMap, icons);
        }
    }
}
