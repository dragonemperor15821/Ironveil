using System;
using UnityEngine;

/// <summary>Vehicle production families that share the hangar menu. Values are serialized; append only.</summary>
public enum VehicleMenuCategory
{
    Aircraft = 0,
    Helicopter = 1,
    Naval = 2,
    Rail = 3
}

/// <summary>
/// Vehicle production menu (phase 1, 2026-12-20): the data behind the hangar menu. One entry per category (its menu
/// artwork) and one entry per world model that contains hangars of a category. A category without a facility model
/// never opens a menu, so helicopters, ships and trains are added here as data, without new menu code.
/// Built by VehicleMenuAssetBuilder; loaded from Resources, so no scene references it.
/// </summary>
public sealed class VehicleMenuConfig : ScriptableObject
{
    public const string ResourcePath = "IronveilVehicleMenuConfig";

    [Serializable]
    public sealed class CategoryEntry
    {
        public VehicleMenuCategory category;
        [Tooltip("Menu background for this category (the supplied artwork, unmodified).")]
        public Sprite artwork;
    }

    /// <summary>The hangars inside one imported model.</summary>
    [Serializable]
    public sealed class FacilityModel
    {
        public VehicleMenuCategory category;
        [Tooltip("The rendered mesh that contains the hangars; a base gets hangar colliders where it draws this mesh.")]
        public Mesh sourceMesh;
        [Tooltip("Position-only copy of the source mesh: submesh i = hangar i, last submesh = everything else.")]
        public Mesh surface;
        [Tooltip("Collision mesh of each hangar (its own vertices only).")]
        public Mesh[] hulls = new Mesh[0];
    }

    public CategoryEntry[] categories = new CategoryEntry[0];
    public FacilityModel[] models = new FacilityModel[0];

    [Header("Size on screen")]
    [Tooltip("Panel height as a fraction of the screen height (aspect always kept).")]
    [Range(0.1f, 1f)] public float screenHeightFraction = 0.45f;
    [Tooltip("The panel never exceeds this fraction of the screen width or height.")]
    [Range(0.2f, 1f)] public float maxScreenFraction = 0.94f;
    [Min(0f)] public float minHeightPixels = 320f;
    [Min(0f)] public float screenMarginPixels = 12f;

    [Header("Behaviour")]
    [Tooltip("Seconds the pointer may be over neither the hangar nor the menu (crossing between them) before it closes.")]
    [Min(0f)] public float exitGrace = 0.15f;
    [Tooltip("Overlay sorting order: the base menu's, below the World Explorer controls (100).")]
    public int sortingOrder = 90;

    public Sprite ArtworkFor(VehicleMenuCategory category)
    {
        foreach (CategoryEntry e in categories)
            if (e != null && e.category == category) return e.artwork;
        return null;
    }
}
