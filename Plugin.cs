using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using GlobalEnums;
using HarmonyLib;
using UnityEngine;

namespace SilksongTrailMinimap;

[BepInPlugin(Id, "Silksong Trail Minimap", "1.1.3")]
public sealed class Plugin : BaseUnityPlugin
{
    private const string Id = "yunwulian.silksong.trail-minimap";
    private static Plugin? instance;

    private readonly RouteTrail trail = new();
    private readonly HashSet<InventoryPaneStandalone> openPanes = new();
    private ConfigEntry<bool> showMinimap = null!;
    private ConfigEntry<float> trailLifetime = null!;
    private ConfigEntry<float> mapHeight = null!;
    private ConfigEntry<float> minimapWidth = null!;
    private ConfigEntry<float> minimapOpacity = null!;
    private NativeMap nativeMap = null!;
    private NativeRoutes? nativeRoutes;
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

    private void Awake()
    {
        showMinimap = Config.Bind("Minimap", "Enabled", true, "Show the minimap while the gameplay HUD is visible.");
        trailLifetime = Config.Bind("Trail", "Lifetime", 80f,
            new ConfigDescription("Trail lifetime in gameplay seconds.", new AcceptableValueRange<float>(10f, 180f)));
        mapHeight = Config.Bind("Minimap", "MapHeight", 11f,
            new ConfigDescription("Visible height in native map units. Smaller values zoom in.", new AcceptableValueRange<float>(4f, 30f)));
        minimapWidth = Config.Bind("Minimap", "WidthPercent", 34f,
            new ConfigDescription("Minimap width as a percentage of the HUD width, limited to a 16:9 area on ultrawide screens.",
                new AcceptableValueRange<float>(18f, 45f)));
        minimapOpacity = Config.Bind("Minimap", "Opacity", 0.5f,
            new ConfigDescription("Opacity of the gameplay minimap, including its route and player marker.",
                new AcceptableValueRange<float>(0f, 1f)));

        harmony = new Harmony(Id);
        try
        {
            nativeMap = new NativeMap();
            nativeRoutes = new NativeRoutes(nativeMap, trail);
            instance = this;
            var clear = new HarmonyMethod(typeof(Plugin), nameof(ClearBeforeTravel));
            harmony.Patch(AccessTools.Method(typeof(FastTravelMapBase<FastTravelLocations>), "ConfirmLocation"), prefix: clear);
            harmony.Patch(AccessTools.Method(typeof(FastTravelMapBase<TubeTravelLocations>), "ConfirmLocation"), prefix: clear);
            harmony.Patch(AccessTools.Method(typeof(GameMap), nameof(GameMap.SetupMap)),
                postfix: new HarmonyMethod(typeof(Plugin), nameof(RefreshAfterMapSetup)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(InventoryPaneStandalone), nameof(InventoryPaneStandalone.PaneStart)),
                postfix: new HarmonyMethod(typeof(Plugin), nameof(TrackStandalonePane)));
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
        Suspend(clear: true);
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
            Suspend(clear: true);
            nativeRoutes?.Hide();
            BindMap(null);
            openPanes.Clear();
            player = null;
            return;
        }

        if (!ReferenceEquals(player, manager.playerData))
        {
            player = manager.playerData;
            Suspend(clear: true);
            nativeMapDirty = true;
        }

        BindMap(manager.gameMap);
        var hero = HeroController.SilentInstance;
        var cameras = GameCameras.SilentInstance;
        var ui = manager.ui;
        if (manager.RespawningHero || (hero && hero.cState.dead))
        {
            Suspend(clear: true);
            nativeRoutes?.Hide();
            return;
        }

        float lifetime = trailLifetime.Value;
        if (!hero || !hero.isHeroInPosition || !cameras || player == null
            || !manager.IsGameplayScene() || manager.IsInSceneTransition || manager.GameState != GameState.PLAYING
            || manager.isPaused || player.isInventoryOpen || quickMapOpen || cameras.IsInCinematic || InGameCutsceneInfo.IsInCutscene)
        {
            Suspend(clear: false);
            nativeRoutes?.Update(map, quickMapOpen, player?.isInventoryOpen == true, playTime, lifetime);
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
        trail.Add(position, space, playTime, mapped ? 0.035f : 0.45f);

        if (!showMinimap.Value || !ui || !ui.UICanvas || ui.uiState != UIState.PLAYING
            || !HudCanvas.IsVisible || HudGlobalHide.IsHidden || GenericMessageCanvas.IsActive
            || (cameras.hudCanvasSlideOut && !cameras.IsHudVisible) || IsOverlayOpen(ui, hero, player))
        {
            view?.Hide();
            return;
        }

        Canvas canvas = ui.UICanvas;
        if (view == null || !view.IsAlive || view.Canvas != canvas)
        {
            view?.Dispose();
            view = new MinimapView(canvas, trail);
            viewMapDirty = true;
        }

        if (viewMapDirty)
        {
            view.SetRooms(map != null ? nativeMap.Rooms : Array.Empty<NativeMap.Room>());
            viewMapDirty = false;
        }
        view.Show(position, space, mapped ? mapHeight.Value : 92f, minimapWidth.Value, minimapOpacity.Value, playTime, lifetime);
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

    private bool IsOverlayOpen(UIManager ui, HeroController hero, PlayerData data)
    {
        openPanes.RemoveWhere(static pane => !pane || !pane.gameObject.activeInHierarchy || !pane.IsPaneActive);
        return openPanes.Count != 0 || hero.IsInputBlocked()
            || (ui.modalDimmer && ui.modalDimmer.isActiveAndEnabled && ui.modalDimmer.alpha > 0.001f)
            || (!data.atBench && (InteractManager.BlockingInteractable || (data.disablePause && hero.controlReqlinquished)));
    }

    private void Suspend(bool clear)
    {
        view?.Hide(immediate: clear);
        if (clear)
        {
            trail.Clear();
            sceneName = null;
            playTime = 0f;
        }
        else
        {
            trail.EndSegment();
        }
        hasPreviousPosition = false;
    }

    private static void ClearBeforeTravel() => instance?.trail.Clear();

    private static void TrackStandalonePane(InventoryPaneStandalone __instance) => instance?.openPanes.Add(__instance);

    private static void RefreshAfterMapSetup(GameMap __instance)
    {
        if (instance != null && instance.map == __instance) instance.nativeMapDirty = true;
    }
}
