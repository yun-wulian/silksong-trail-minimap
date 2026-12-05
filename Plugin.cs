using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using GlobalEnums;
using HarmonyLib;
using UnityEngine;

namespace SilksongTrailMinimap;

[BepInPlugin(Id, "Silksong Trail Minimap", "1.2.7")]
[BepInDependency(CollectionPins.PluginId, BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Plugin : BaseUnityPlugin
{
    private const string Id = "yunwulian.silksong.trail-minimap";
    private static Plugin? instance;

    private readonly RouteTrail trail = new();
    private PlayMakerFSM? healthHud;
    private Renderer? healthMask;
    private ConfigEntry<bool> showMinimap = null!;
    private ConfigEntry<float> trailLifetime = null!;
    private ConfigEntry<float> mapHeight = null!;
    private ConfigEntry<float> minimapWidth = null!;
    private ConfigEntry<float> minimapOpacity = null!;
    private ConfigEntry<float> trailOpacity = null!;
    private ConfigEntry<float> playerMarkerOpacity = null!;
    private NativeMap nativeMap = null!;
    private NativeRoutes? nativeRoutes;
    private MinimapPins pins = null!;
    private Harmony? harmony;
    private MinimapView? view;
    private GameMap? map;
    private PlayerData? player;
    private string? sceneName;
    private Vector2 previousWorldPosition;
    private bool hasPreviousPosition;
    private bool nativeMapDirty = true;
    private bool viewMapDirty = true;
    private bool quickMapOpen;
    private float playTime;
    private int roomsVisited = -1;
    private int roomsMapped = -1;
    private float refreshPinsAt;

    private void Awake()
    {
        showMinimap = Config.Bind("Minimap", "Enabled", true, "Show the minimap while the gameplay HUD is visible.");
        trailLifetime = Config.Bind("Trail", "Lifetime", 80f,
            new ConfigDescription("Trail lifetime in gameplay seconds.", new AcceptableValueRange<float>(10f, 180f)));
        mapHeight = Config.Bind("Minimap", "MapHeight", 7f,
            new ConfigDescription("Visible diameter in native map units. Smaller values zoom in.", new AcceptableValueRange<float>(4f, 30f)));
        minimapWidth = Config.Bind("Minimap", "WidthPercent", 24f,
            new ConfigDescription("Frame diameter as a percentage of the HUD width, limited to a 16:9 area on ultrawide screens.",
                new AcceptableValueRange<float>(14f, 45f)));
        minimapOpacity = Config.Bind("Minimap", "Opacity", 0.5f,
            new ConfigDescription("Opacity of the minimap background, rooms, map icons and frame.",
                new AcceptableValueRange<float>(0f, 1f)));
        trailOpacity = Config.Bind("Minimap", "TrailOpacity", 1f,
            new ConfigDescription("Opacity of the movement trail on the gameplay minimap.",
                new AcceptableValueRange<float>(0f, 1f)));
        playerMarkerOpacity = Config.Bind("Minimap", "PlayerMarkerOpacity", 1f,
            new ConfigDescription("Opacity of the player marker at the center of the gameplay minimap.",
                new AcceptableValueRange<float>(0f, 1f)));

        harmony = new Harmony(Id);
        try
        {
            nativeMap = new NativeMap();
            nativeRoutes = new NativeRoutes(nativeMap, trail);
            pins = new MinimapPins(Logger);
            instance = this;
            var clear = new HarmonyMethod(typeof(Plugin), nameof(ClearBeforeTravel));
            harmony.Patch(AccessTools.Method(typeof(FastTravelMapBase<FastTravelLocations>), "ConfirmLocation"), prefix: clear);
            harmony.Patch(AccessTools.Method(typeof(FastTravelMapBase<TubeTravelLocations>), "ConfirmLocation"), prefix: clear);
            harmony.Patch(AccessTools.Method(typeof(GameMap), nameof(GameMap.SetupMap)),
                postfix: new HarmonyMethod(typeof(Plugin), nameof(RefreshAfterMapSetup)));
        }
        catch
        {
            harmony.UnpatchSelf();
            instance = null;
            enabled = false;
            throw;
        }
        Logger.LogInfo("Trail Minimap ready.");
    }

    private void OnDisable()
    {
        ResetView();
        nativeRoutes?.Hide();
    }

    private void OnDestroy()
    {
        BindMap(null);
        view?.Dispose();
        nativeRoutes?.Dispose();
        harmony?.UnpatchSelf();
        if (instance == this) instance = null;
    }

    private void LateUpdate()
    {
        var manager = GameManager.UnsafeInstance;
        if (!manager || !PlayerData.HasInstance || manager.GameState == GameState.MAIN_MENU)
        {
            ResetView();
            nativeRoutes?.Hide();
            BindMap(null);
            player = null;
            return;
        }

        if (!ReferenceEquals(player, manager.playerData))
        {
            player = manager.playerData;
            ResetView();
            nativeMapDirty = true;
        }

        BindMap(manager.gameMap);
        var hero = HeroController.SilentInstance;
        var cameras = GameCameras.SilentInstance;
        var ui = manager.ui;
        Canvas? canvas = ui ? ui.UICanvas : null;
        Renderer? health = showMinimap.Value && canvas ? VisibleHealth(cameras) : null;
        bool respawning = manager.RespawningHero || (hero && hero.cState.dead);

        float lifetime = trailLifetime.Value;
        if (respawning || !hero || !hero.isHeroInPosition || !cameras || player == null
            || !manager.IsGameplayScene() || manager.IsInSceneTransition || manager.GameState != GameState.PLAYING
            || manager.isPaused || player.isInventoryOpen || quickMapOpen || cameras.IsInCinematic || InGameCutsceneInfo.IsInCutscene)
        {
            // A pause or a room transition stops recording, but the native health HUD still owns visibility.
            hasPreviousPosition = false;
            if (respawning)
            {
                if (trail.Count > 0) view?.InvalidateTrail();
                trail.Clear();
                sceneName = null;
                playTime = 0f;
                nativeRoutes?.Hide();
            }
            else
            {
                trail.EndSegment();
                nativeRoutes?.Update(map, quickMapOpen, player?.isInventoryOpen == true, playTime, lifetime);
            }
            if (health && view != null && view.IsAlive && view.Canvas == canvas)
            {
                view.ShowLastFrame(minimapOpacity.Value, trailOpacity.Value, playerMarkerOpacity.Value);
                view.SortBehind(health!);
            }
            else view?.Hide();
            return;
        }
        nativeRoutes?.Hide();

        string scene = manager.sceneName;
        Vector2 worldPosition = hero.transform.position;
        if (sceneName != scene)
        {
            trail.EndSegment();
            hasPreviousPosition = false;
            sceneName = scene;
            nativeMapDirty = true;
        }

        float teleportThreshold = Mathf.Max(22f, Time.deltaTime * 85f);
        if (hasPreviousPosition && (worldPosition - previousWorldPosition).sqrMagnitude > teleportThreshold * teleportThreshold)
            trail.Clear();
        previousWorldPosition = worldPosition;
        hasPreviousPosition = true;

        Vector2 position = worldPosition;
        var space = new TrailSpace(MapZone.NONE, scene);
        if (map != null)
        {
            if (roomsVisited != player.scenesVisited.Count || roomsMapped != player.scenesMapped.Count)
            {
                roomsVisited = player.scenesVisited.Count;
                roomsMapped = player.scenesMapped.Count;
                nativeMapDirty = true;
            }
            if (nativeMapDirty) map.UpdateCurrentScene();
            MapZone zone = map.GetCurrentMapZone();
            if (nativeMapDirty || nativeMap.Zone != zone)
            {
                nativeMap.Refresh(map, zone, player);
                nativeMapDirty = false;
                viewMapDirty = true;
            }
            if (nativeMap.TryProject(map, worldPosition, out Vector2 mappedPosition))
            {
                position = mappedPosition;
                space = new TrailSpace(zone);
            }
        }

        playTime += Time.deltaTime;
        trail.Expire(playTime - lifetime);
        bool mapped = space.UnmappedScene == null;
        trail.Add(position, space, playTime, mapped ? 0.035f : 0.45f, resumeNearby: mapped);

        if (!health)
        {
            view?.Hide();
            return;
        }

        if (view == null || !view.IsAlive || view.Canvas != canvas)
        {
            view?.Dispose();
            view = new MinimapView(canvas!, trail);
            viewMapDirty = true;
        }
        if (viewMapDirty)
        {
            view.SetMap(map != null ? nativeMap : null);
            viewMapDirty = false;
            refreshPinsAt = 0f;
        }

        float visibleDiameter = mapped ? mapHeight.Value : 65f;
        IReadOnlyList<MinimapPin> icons = Array.Empty<MinimapPin>();
        if (mapped && map != null)
        {
            if (Time.unscaledTime >= refreshPinsAt)
            {
                pins.Refresh(map, nativeMap, player, position, visibleDiameter);
                refreshPinsAt = Time.unscaledTime + 0.25f;
            }
            icons = pins.Visible;
        }
        view.Show(position, space, visibleDiameter, minimapWidth.Value, minimapOpacity.Value,
            trailOpacity.Value, playerMarkerOpacity.Value, playTime, lifetime, icons);
        view.SortBehind(health!);
    }

    private void BindMap(GameMap? nextMap)
    {
        if (ReferenceEquals(map, nextMap)) return;
        if (map != null) map.UpdateQuickMapDisplay -= OnQuickMapChanged;
        map = nextMap;
        if (map != null) map.UpdateQuickMapDisplay += OnQuickMapChanged;
        quickMapOpen = false;
        nativeMapDirty = viewMapDirty = true;
    }

    private void OnQuickMapChanged(bool isOpen, MapZone _) => quickMapOpen = isOpen;

    private Renderer? VisibleHealth(GameCameras? cameras)
    {
        if (!cameras || !cameras!.hudCamera || !cameras.hudCamera.isActiveAndEnabled || HudGlobalHide.IsHidden) return null;
        var slide = cameras.hudCanvasSlideOut;
        if (!slide || !slide.gameObject.activeInHierarchy || !cameras.IsHudVisible) return null;
        if (healthHud != slide || !healthMask)
        {
            healthHud = slide;
            var firstMask = slide.transform.Find("Health/Health 1");
            healthMask = firstMask ? firstMask.GetComponent<Renderer>() : null;
        }
        // Individual mask renderers can blink. Follow the container that holds the whole row.
        return healthMask && healthMask!.transform.parent.gameObject.activeInHierarchy ? healthMask : null;
    }

    private void ResetView()
    {
        view?.Hide(immediate: true);
        trail.Clear();
        sceneName = null;
        playTime = 0f;
        hasPreviousPosition = false;
    }

    private static void ClearBeforeTravel() => instance?.trail.Clear();

    private static void RefreshAfterMapSetup(GameMap __instance)
    {
        if (instance != null && instance.map == __instance) instance.nativeMapDirty = true;
    }
}
