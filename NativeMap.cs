using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using UnityEngine;

namespace SilksongTrailMinimap;

internal sealed class NativeMap
{
    internal readonly struct Room(SpriteRenderer renderer, Sprite sprite, Matrix4x4 localToMap, Color color)
    {
        public readonly Sprite Sprite = sprite;
        public readonly Color Color = color;
        public readonly Matrix4x4 LocalToMap = localToMap;
        public readonly bool FlipX = renderer.flipX;
        public readonly bool FlipY = renderer.flipY;
    }

    private delegate Vector2 GetMapPosition(GameMap map, Vector2 hero, GameMapScene scene,
        GameObject sceneObject, Vector2 scenePosition, Vector2 sceneSize);

    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private readonly FieldInfo zones = RequireField(typeof(GameMap), "mapZoneInfo");
    private readonly FieldInfo parents;
    private readonly FieldInfo parentObject;
    private readonly PropertyInfo isUnlocked;
    private readonly FieldInfo zoneBounds;
    private readonly FieldInfo currentScene = RequireField(typeof(GameMap), "currentScene");
    private readonly FieldInfo currentScenePosition = RequireField(typeof(GameMap), "currentScenePos");
    private readonly FieldInfo currentSceneSize = RequireField(typeof(GameMap), "currentSceneSize");
    private readonly FieldInfo initialSprite = RequireField(typeof(GameMapScene), "initialSprite");
    private readonly FieldInfo initialColor = RequireField(typeof(GameMapScene), "initialColor");
    private readonly GetMapPosition project;
    private readonly HashSet<GameMapScene> displayedScenes = new();

    public List<Room> Rooms { get; } = new();
    public MapZone Zone { get; private set; }

    public NativeMap()
    {
        parents = RequireField(zones.FieldType.GetElementType()!, "Parents");
        zoneBounds = RequireField(zones.FieldType.GetElementType()!, "LocalBounds");
        var parentType = parents.FieldType.GetElementType()!;
        parentObject = RequireField(parentType, "Parent");
        isUnlocked = parentType.GetProperty("IsUnlocked", InstanceMembers)
            ?? throw new MissingMemberException(parentType.FullName, "IsUnlocked");
        var method = typeof(GameMap).GetMethod("GetMapPosition", InstanceMembers, null,
            new[] { typeof(Vector2), typeof(GameMapScene), typeof(GameObject), typeof(Vector2), typeof(Vector2) }, null)
            ?? throw new MissingMethodException(nameof(GameMap), "GetMapPosition");
        project = (GetMapPosition)method.CreateDelegate(typeof(GetMapPosition));
    }

    public void Refresh(GameMap map, MapZone zone, PlayerData player)
    {
        Zone = zone;
        Rooms.Clear();
        displayedScenes.Clear();
        if (zone <= MapZone.NONE || map.IsLostInAbyssPreMap()) return;
        if (map.IsLostInAbyssPostMap() && zone != MapZone.ABYSS) return;
        if (CollectableItemManager.IsInHiddenMode() && zone != MapZone.THE_SLAB) return;

        var groups = GetParents(map, zone);
        if (groups == null) return;
        var worldToMap = map.transform.worldToLocalMatrix;
        var activeRoom = (GameMapScene)currentScene.GetValue(map);
        foreach (var parent in groups)
        {
            if ((GameObject)parentObject.GetValue(parent) is not { } group || !group) continue;
            bool owned = (bool)isUnlocked.GetValue(parent);
            foreach (Transform node in group.transform)
            {
                if (!node.TryGetComponent<GameMapScene>(out var scene)) continue;
                if (!node.TryGetComponent<SpriteRenderer>(out var renderer) || !renderer.enabled) continue;
                bool visited = scene == activeRoom || player.scenesVisited.Contains(scene.Name)
                    || player.scenesMapped.Contains(scene.Name);
                if (!visited && (!owned || scene.InitialState == GameMapScene.States.Hidden)) continue;

                var nativeSprite = renderer.sprite;
                var image = nativeSprite ? nativeSprite : scene.BoundsSprite;
                Color tint = renderer.color;
                if (!owned || !visited || !nativeSprite) tint.a *= visited ? 0.55f : 0.29f;

                if (!visited && scene.InitialState == GameMapScene.States.Rough
                    && initialSprite.GetValue(scene) is Sprite sketch && sketch)
                {
                    image = sketch;
                    tint = (Color)initialColor.GetValue(scene);
                }

                if (!image) continue;
                displayedScenes.Add(scene);
                Rooms.Add(new Room(renderer, image, worldToMap * node.localToWorldMatrix, tint));
            }
        }
    }

    public bool IsZoneVisible(GameMap map, MapZone zone)
    {
        var groups = GetParents(map, zone);
        if (groups == null) return false;
        foreach (var parent in groups)
        {
            if (parentObject.GetValue(parent) is GameObject group && group && group.activeInHierarchy) return true;
        }
        return false;
    }

    public Rect GetZoneBounds(GameMap map, MapZone zone)
    {
        var data = GetZone(map, zone);
        return data == null ? default : (Rect)zoneBounds.GetValue(data);
    }

    private Array? GetParents(GameMap map, MapZone zone)
    {
        var data = GetZone(map, zone);
        return data == null ? null : (Array)parents.GetValue(data);
    }

    private object? GetZone(GameMap map, MapZone zone)
    {
        var allZones = (Array)zones.GetValue(map);
        return zone > MapZone.NONE && (int)zone < allZones.Length ? allZones.GetValue((int)zone) : null;
    }

    public bool TryProject(GameMap map, Vector2 hero, out Vector2 position)
    {
        position = default;
        var scene = (GameMapScene)currentScene.GetValue(map);
        if (!scene || !displayedScenes.Contains(scene) || !scene.BoundsSprite) return false;
        var size = (Vector2)currentSceneSize.GetValue(map);
        if (size.x <= 0f || size.y <= 0f || size.x == float.MaxValue || size.y == float.MaxValue) return false;
        position = project(map, hero, scene, scene.gameObject, (Vector2)currentScenePosition.GetValue(map), size);
        return !float.IsNaN(position.x) && !float.IsInfinity(position.x)
            && !float.IsNaN(position.y) && !float.IsInfinity(position.y);
    }

    private static FieldInfo RequireField(Type type, string name) =>
        type.GetField(name, InstanceMembers) ?? throw new MissingFieldException(type.FullName, name);
}
