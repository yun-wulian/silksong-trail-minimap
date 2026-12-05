using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using GlobalEnums;
using UnityEngine;

namespace SilksongTrailMinimap;

internal readonly struct MinimapPin(Sprite sprite, Color color, Vector2 position, float size)
{
    public readonly Sprite Sprite = sprite;
    public readonly Color Color = color;
    public readonly Vector2 Position = position;
    public readonly float Size = size;
}

internal sealed class MinimapPins(ManualLogSource log)
{
    private static readonly FieldInfo mainQuests = NativeMap.RequireField(typeof(GameMap), "mainQuestPins");
    private static readonly FieldInfo fleaParents = NativeMap.RequireField(typeof(GameMap), "fleaPinParents");
    private static readonly FieldInfo placedTemplates = NativeMap.RequireField(typeof(GameMap), "spawnedMapMarkers");
    private static readonly FieldInfo shadeMarker = NativeMap.RequireField(typeof(GameMap), "shadeMarker");
    private static readonly FieldInfo arrowOrigin = NativeMap.RequireField(typeof(MapMarkerArrow), "initialPos");
    private static readonly FieldInfo arrowObject = NativeMap.RequireField(typeof(MapMarkerArrow), "arrow");
    private static readonly FieldInfo visibleCondition = NativeMap.RequireField(typeof(MapPinConditional), "visibleCondition");
    private static readonly Func<MapPin, bool> canShowPin = (Func<MapPin, bool>)typeof(MapPin)
        .GetMethod("CanBeActive", BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate(typeof(Func<MapPin, bool>));
    private static readonly Func<QuestMapMarker, bool, MapZone, bool> canShowQuest = (Func<QuestMapMarker, bool, MapZone, bool>)typeof(QuestMapMarker)
        .GetMethod("IsActive", BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate(typeof(Func<QuestMapMarker, bool, MapZone, bool>));

    private readonly List<MapPin> roomPins = new();
    private readonly List<QuestMapMarker> quests = new();
    private CollectionPins? collection = CollectionPins.Connect(log);

    public List<MinimapPin> Visible { get; } = new();

    public void Refresh(GameMap map, NativeMap native, PlayerData player, Vector2 center, float span)
    {
        Visible.Clear();
        var worldToMap = map.transform.worldToLocalMatrix;
        bool hidden = CollectableItemManager.IsInHiddenMode();
        if (MapPin.CurrentState != MapPin.PinVisibilityStates.None)
        {
            var nearby = new Rect(center - Vector2.one * span, Vector2.one * (2f * span));
            foreach (var room in native.OwnedRooms)
            {
                if (!room.Scene || !nearby.Overlaps(room.Bounds)) continue;
                room.Scene.GetComponentsInChildren(true, roomPins);
                foreach (var pin in roomPins)
                    if (pin && canShowPin(pin) && MeetsCondition(pin)) AddPin(pin.transform, worldToMap, Visible);
                room.Scene.GetComponentsInChildren(true, quests);
                AddQuests(quests, native.Zone, worldToMap);
            }
            if (mainQuests.GetValue(map) is GameObject root && root)
            {
                root.GetComponentsInChildren(true, quests);
                AddQuests(quests, native.Zone, worldToMap);
            }
            AddFleas(map, native, player, worldToMap);
            try
            {
                if (!hidden) collection?.Collect(map, native, center, span, worldToMap, Visible);
            }
            catch (TargetInvocationException error)
            {
                log.LogWarning($"CollectionPin icons could not be refreshed: {error.InnerException?.Message ?? error.Message}");
                collection = null;
            }
        }

        if (!hidden) AddPlacedMarkers(map, player, worldToMap);
        if (!string.IsNullOrEmpty(player.HeroCorpseScene) && native.VisibleZones.Contains(map.GetCorpseMapZone())
            && shadeMarker.GetValue(map) is ShadeMarkerArrow shade && shade)
            AddPin(shade.transform, worldToMap, Visible, map.GetCorpsePosition());
    }

    private static bool MeetsCondition(MapPin pin) =>
        !pin.TryGetComponent<MapPinConditional>(out var conditional)
        || visibleCondition.GetValue(conditional) is not MapPinConditional.Condition condition || condition.IsFulfilled;

    private void AddQuests(IEnumerable<QuestMapMarker> markers, MapZone zone, Matrix4x4 worldToMap)
    {
        foreach (var quest in markers)
        {
            if (!quest || !canShowQuest(quest, false, zone)) continue;
            var local = arrowObject.GetValue(quest) is GameObject arrow && arrow
                ? (Vector2)arrowOrigin.GetValue(quest) : (Vector2)quest.transform.localPosition;
            AddPin(quest.transform, worldToMap, Visible, worldToMap.MultiplyPoint3x4(quest.transform.parent.TransformPoint(local)));
        }
    }

    private void AddFleas(GameMap map, NativeMap native, PlayerData player, Matrix4x4 worldToMap)
    {
        if (fleaParents.GetValue(map) is not Transform[] parents || collection?.ShowsFleas == false) return;
        for (int index = 0; index < parents.Length; index++)
        {
            var group = parents[index];
            if (!group) continue;
            if (collection?.ShowsFleas != true && (!CaravanTroupeHunter.PdBools.TryGetValue((CaravanTroupeHunter.PinGroups)index, out var hint)
                || !player.GetBool(hint))) continue;
            foreach (Transform pin in group)
            {
                string scene = pin.name switch
                {
                    "CaravanLechSaved" => "Greymoor_24",
                    "tamedGiantFlea" => "Arborium_08",
                    var name when name.StartsWith("SavedFlea_", StringComparison.Ordinal) => name.Substring(10),
                    _ => string.Empty,
                };
                if (native.VisibleScenes.Contains(scene) && !player.GetBool(pin.name)
                    && (collection?.RequiresMap != true || native.OwnedScenes.Contains(scene)))
                    AddPin(pin, worldToMap, Visible);
            }
        }
    }

    private void AddPlacedMarkers(GameMap map, PlayerData player, Matrix4x4 worldToMap)
    {
        if (placedTemplates.GetValue(map) is not GameObject[,] templates || player.placedMarkers == null) return;
        for (int color = 0; color < Mathf.Min(templates.GetLength(0), player.placedMarkers.Length); color++)
        {
            var template = templates[color, 0];
            var markers = player.placedMarkers[color]?.List;
            if (!template || markers == null) continue;
            for (int index = 0; index < Mathf.Min(templates.GetLength(1), markers.Count); index++)
            {
                Vector2 position = worldToMap.MultiplyPoint3x4(template.transform.parent.TransformPoint(markers[index]));
                AddPin(template.transform, worldToMap, Visible, position);
            }
        }
    }

    internal static void AddPin(Transform anchor, Matrix4x4 worldToMap, List<MinimapPin> icons, Vector2? position = null)
    {
        if (anchor.TryGetComponent<SpriteRenderer>(out var sprite) && sprite.enabled && sprite.sprite && sprite.drawMode == SpriteDrawMode.Simple)
        {
            AddSprite(sprite);
            return;
        }
        foreach (Transform child in anchor)
        {
            if (child.gameObject.activeSelf && child.TryGetComponent<SpriteRenderer>(out sprite)
                && sprite.enabled && sprite.sprite && sprite.drawMode == SpriteDrawMode.Simple)
            {
                AddSprite(sprite);
                return;
            }
        }

        void AddSprite(SpriteRenderer renderer)
        {
            var local = worldToMap * renderer.transform.localToWorldMatrix;
            Vector2 size = renderer.sprite.bounds.size;
            float extent = Mathf.Max(local.MultiplyVector(new Vector3(size.x, 0f)).magnitude,
                local.MultiplyVector(new Vector3(0f, size.y)).magnitude);
            icons.Add(new MinimapPin(renderer.sprite, renderer.color,
                position ?? (Vector2)local.MultiplyPoint3x4(renderer.sprite.bounds.center), extent));
        }
    }
}
