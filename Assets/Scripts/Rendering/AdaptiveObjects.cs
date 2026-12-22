using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>How much detail an object should get. Phase 3A: a classification only, nothing is drawn differently.</summary>
public enum RenderTier
{
    /// <summary>Full: the original model.</summary>
    Lod0 = 0,
    /// <summary>Reduced mesh, small details removed.</summary>
    Lod1 = 1,
    /// <summary>Simplified mesh, small components removed.</summary>
    Lod2 = 2,
    /// <summary>Stand-in for distant bases and troops.</summary>
    Lod3 = 3,
}

public enum AdaptiveKind
{
    /// <summary>The base model itself (foundation, walls); its size is also the size a whole-base stand-in would have.</summary>
    Base = 0,
    /// <summary>The naval / rail hangar next to a base.</summary>
    Hangar = 1,
    Building = 2,
    Flak = 3,
    Troop = 4,
}

public enum AdaptiveVisibility
{
    /// <summary>Not looked at yet.</summary>
    Unknown = 0,
    /// <summary>In the camera's view and drawn by the game.</summary>
    Visible = 1,
    /// <summary>Outside the camera frustum. The tier is the last one it had in view.</summary>
    OutsideView = 2,
    /// <summary>In view, but another system does not draw it (concealed enemy buildings, removed wrecks).</summary>
    HiddenByGame = 3,
}

[Flags]
public enum AdaptivePriority
{
    None = 0,
    Selected = 1,
    Hovered = 2,
    HomeBase = 4,
    Combat = 8,
}

/// <summary>
/// One classified object: a base model, a hangar, a placed building or Flak, or a troop. Holds read-only references to
/// the game object; nothing here ever writes to it.
/// </summary>
public sealed class AdaptiveObject
{
    public const int KindCount = 5;

    private static readonly List<Renderer> rendererBuffer = new List<Renderer>(64);

    private Renderer sample;

    internal AdaptiveObject(AdaptiveKind kind, Transform root, AdaptiveBase owner)
    {
        Kind = kind;
        Root = root;
        Base = owner;
    }

    public AdaptiveKind Kind { get; }
    public Transform Root { get; }
    /// <summary>The base it belongs to (null for a troop).</summary>
    public AdaptiveBase Base { get; }
    /// <summary>The troop (null for anything else).</summary>
    public GroundUnit Unit { get; internal set; }

    /// <summary>Rendering bounds in the root's own frame, measured once at registration.</summary>
    public Bounds LocalBounds { get; private set; }
    /// <summary>Diameter of the bounding sphere in world units.</summary>
    public float Diameter { get; private set; }
    public Vector3 Centre { get; internal set; }

    public AdaptiveVisibility Visibility { get; internal set; }
    public RenderTier Tier { get; internal set; } = RenderTier.Lod3;
    /// <summary>The tier from size and focus alone, before any priority.</summary>
    public RenderTier SizeTier { get; internal set; } = RenderTier.Lod3;
    /// <summary>Height of the bounding sphere on screen, without the focus factor.</summary>
    public float Pixels { get; internal set; }
    /// <summary>Distance from the camera.</summary>
    public float Distance { get; internal set; }
    public bool InFocus { get; internal set; }
    public AdaptivePriority Priority { get; internal set; }
    /// <summary>True when a priority gives it more detail than its size would.</summary>
    public bool IsPromoted => Tier < SizeTier;
    public string Name => Root != null ? Root.name : "(destroyed)";

    /// <summary>
    /// Is the object drawn by the game right now? One renderer answers for all of them: concealment and wreck removal
    /// always switch every renderer of an object together.
    /// </summary>
    internal bool IsDrawnByGame => sample != null && sample.enabled && !sample.forceRenderingOff;

    /// <summary>Reads the bounds of the object's meshes. False when it has none.</summary>
    internal bool Measure(Func<Renderer, bool> include = null)
    {
        Root.GetComponentsInChildren(false, rendererBuffer);
        Matrix4x4 toRoot = Root.worldToLocalMatrix;
        Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
        sample = null;
        for (int i = 0; i < rendererBuffer.Count; i++)
        {
            Renderer r = rendererBuffer[i];
            if (!(r is MeshRenderer || r is SkinnedMeshRenderer) || r.sharedMaterial == null || (include != null && !include(r))) continue;
            Bounds b = r.localBounds;
            if (b.extents == Vector3.zero) continue;
            if (sample == null) sample = r;
            Matrix4x4 m = toRoot * r.transform.localToWorldMatrix;
            Vector3 e = b.extents;
            for (int c = 0; c < 8; c++)
            {
                Vector3 p = m.MultiplyPoint3x4(b.center + new Vector3((c & 1) == 0 ? -e.x : e.x, (c & 2) == 0 ? -e.y : e.y, (c & 4) == 0 ? -e.z : e.z));
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
        }

        rendererBuffer.Clear();
        if (sample == null) return false;
        var local = new Bounds();
        local.SetMinMax(min, max);
        LocalBounds = local;
        Diameter = Vector3.Scale(local.size, Root.lossyScale).magnitude;
        Centre = Root.TransformPoint(local.center);
        return true;
    }
}

/// <summary>A registered base: its model, its hangar and whatever currently stands in its building slots.</summary>
public sealed class AdaptiveBase
{
    internal readonly List<AdaptiveObject> objects = new List<AdaptiveObject>(8);
    internal BuildingSlot[] slots;
    internal BuildingInstance[] occupants;
    internal AdaptiveObject[] slotObjects;
    internal Vector3 centre;
    internal float radius;
    internal AdaptivePriority priority, nextPriority;
    internal bool wholeBaseOutside;
    internal int seen;

    public BaseController Controller { get; internal set; }
    public string BaseId { get; internal set; }
    public IReadOnlyList<AdaptiveObject> Objects => objects;
    public AdaptivePriority Priority => priority;
}

/// <summary>Result of one classification pass. The tiers count visible objects only.</summary>
public sealed class AdaptiveCounts
{
    private readonly int[] tiers = new int[AdaptiveObject.KindCount * 4];

    public int total, visible, outsideView, hiddenByGame, inFocus;
    /// <summary>Visible objects with more detail than their size gives, and how many of them have each reason.</summary>
    public int promoted, selected, hovered, homeBase, combat;

    public int Of(AdaptiveKind kind, RenderTier tier) => tiers[(int)kind * 4 + (int)tier];

    public int Of(RenderTier tier)
    {
        int n = 0;
        for (int k = 0; k < AdaptiveObject.KindCount; k++) n += tiers[k * 4 + (int)tier];
        return n;
    }

    internal void Clear()
    {
        total = visible = outsideView = hiddenByGame = inFocus = promoted = selected = hovered = homeBase = combat = 0;
        Array.Clear(tiers, 0, tiers.Length);
    }

    internal void Add(AdaptiveCounts o)
    {
        total += o.total;
        visible += o.visible;
        outsideView += o.outsideView;
        hiddenByGame += o.hiddenByGame;
        inFocus += o.inFocus;
        promoted += o.promoted;
        selected += o.selected;
        hovered += o.hovered;
        homeBase += o.homeBase;
        combat += o.combat;
        for (int i = 0; i < tiers.Length; i++) tiers[i] += o.tiers[i];
    }

    internal void CountVisible(AdaptiveObject o)
    {
        visible++;
        tiers[(int)o.Kind * 4 + (int)o.Tier]++;
        if (o.InFocus) inFocus++;
        if (!o.IsPromoted) return;
        promoted++;
        if ((o.Priority & AdaptivePriority.Selected) != 0) selected++;
        if ((o.Priority & AdaptivePriority.Hovered) != 0) hovered++;
        if ((o.Priority & AdaptivePriority.HomeBase) != 0) homeBase++;
        if ((o.Priority & AdaptivePriority.Combat) != 0) combat++;
    }
}

/// <summary>
/// The registered objects and the classification itself. Plain C# (no scene object), so it can be tested without Play
/// Mode. Reads transforms and renderer flags; writes only its own records.
/// </summary>
public sealed class AdaptiveObjectSet
{
    private readonly List<AdaptiveBase> bases = new List<AdaptiveBase>(400);
    private readonly Dictionary<BaseController, AdaptiveBase> byController = new Dictionary<BaseController, AdaptiveBase>(400);
    private readonly List<AdaptiveObject> troops = new List<AdaptiveObject>(64);
    private Dictionary<GroundUnit, AdaptiveObject> byUnit = new Dictionary<GroundUnit, AdaptiveObject>(64);
    private Dictionary<GroundUnit, AdaptiveObject> spare = new Dictionary<GroundUnit, AdaptiveObject>(64);

    public IReadOnlyList<AdaptiveBase> Bases => bases;
    public IReadOnlyList<AdaptiveObject> Troops => troops;
    public int ObjectCount { get; private set; }

    public bool TryGet(BaseController controller, out AdaptiveBase entry)
    {
        entry = null;
        return !ReferenceEquals(controller, null) && byController.TryGetValue(controller, out entry);
    }

    public bool TryGet(GroundUnit unit, out AdaptiveObject entry)
    {
        entry = null;
        return !ReferenceEquals(unit, null) && byUnit.TryGetValue(unit, out entry);
    }

    // ---- registration

    /// <summary>Registers a base with its hangar and everything standing on it (idempotent).</summary>
    public AdaptiveBase AddBase(BaseController controller)
    {
        if (controller == null) return null;
        if (byController.TryGetValue(controller, out AdaptiveBase existing)) return existing;
        var b = new AdaptiveBase { Controller = controller, BaseId = controller.BaseId };
        Transform baseRoot = controller.transform, generated = EnemyBaseConcealment.GeneratedRoot(baseRoot);

        var model = new AdaptiveObject(AdaptiveKind.Base, baseRoot, b);
        if (model.Measure(r => !EnemyBaseConcealment.IsInfrastructure(r.transform, baseRoot))) Attach(b, model);
        if (generated != baseRoot)
        {
            for (int i = 0; i < generated.childCount; i++)
            {
                Transform child = generated.GetChild(i);
                if (baseRoot.IsChildOf(child)) continue;
                var hangar = new AdaptiveObject(AdaptiveKind.Hangar, child, b);
                if (hangar.Measure()) Attach(b, hangar);
            }
        }

        b.slots = controller.GetComponentsInChildren<BuildingSlot>(true); // part of the base prefab: never added or removed
        b.occupants = new BuildingInstance[b.slots.Length];
        b.slotObjects = new AdaptiveObject[b.slots.Length];
        bases.Add(b);
        byController.Add(controller, b);
        SyncBuildings(b);
        UpdateSphere(b);
        return b;
    }

    public void RemoveBase(AdaptiveBase b)
    {
        if (!bases.Remove(b)) return;
        byController.Remove(b.Controller);
        ObjectCount -= b.objects.Count;
    }

    /// <summary>Follows constructions, upgrades and demolitions of one base; one reference comparison per slot. True when something changed.</summary>
    public bool SyncBuildings(AdaptiveBase b)
    {
        bool changed = false;
        for (int i = 0; i < b.slots.Length; i++)
        {
            BuildingInstance now = b.slots[i].Occupant;
            if (ReferenceEquals(now, b.occupants[i])) continue;
            changed = true;
            if (b.slotObjects[i] != null)
            {
                b.objects.Remove(b.slotObjects[i]);
                ObjectCount--;
            }

            b.occupants[i] = now;
            b.slotObjects[i] = null;
            if (now == null) continue;
            var o = new AdaptiveObject(now.Type == BuildingType.Flak ? AdaptiveKind.Flak : AdaptiveKind.Building, now.transform, b);
            if (!o.Measure()) continue;
            Attach(b, o);
            b.slotObjects[i] = o;
        }

        if (changed) UpdateSphere(b);
        return changed;
    }

    /// <summary>Makes the troop list match <paramref name="units"/>. Call when UnitRegistry.Version changed.</summary>
    public void SyncTroops(IReadOnlyList<GroundUnit> units)
    {
        ObjectCount -= troops.Count;
        troops.Clear();
        spare.Clear();
        for (int i = 0; i < units.Count; i++)
        {
            GroundUnit u = units[i];
            if (u == null || spare.ContainsKey(u)) continue;
            if (!byUnit.TryGetValue(u, out AdaptiveObject o))
            {
                o = new AdaptiveObject(AdaptiveKind.Troop, u.transform, null) { Unit = u };
                if (!o.Measure()) continue;
            }

            spare.Add(u, o);
            troops.Add(o);
        }

        (byUnit, spare) = (spare, byUnit);
        spare.Clear();
        ObjectCount += troops.Count;
    }

    private void Attach(AdaptiveBase b, AdaptiveObject o)
    {
        b.objects.Add(o);
        ObjectCount++;
    }

    /// <summary>One sphere round everything of the base, so a base out of view is rejected with a single test.</summary>
    private static void UpdateSphere(AdaptiveBase b)
    {
        b.wholeBaseOutside = false;
        if (b.objects.Count == 0) return;
        Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
        foreach (AdaptiveObject o in b.objects)
        {
            Vector3 r = Vector3.one * (o.Diameter * 0.5f);
            min = Vector3.Min(min, o.Centre - r);
            max = Vector3.Max(max, o.Centre + r);
        }

        b.centre = (min + max) * 0.5f;
        b.radius = 0f;
        foreach (AdaptiveObject o in b.objects) b.radius = Mathf.Max(b.radius, Vector3.Distance(b.centre, o.Centre) + o.Diameter * 0.5f);
    }

    // ---- classification

    /// <summary>Classifies every object of one base and adds it to <paramref name="counts"/>.</summary>
    public void Classify(AdaptiveBase b, in AdaptiveView view, AdaptiveRenderingSettings s, AdaptiveCounts counts)
    {
        counts.total += b.objects.Count;
        AdaptiveView.Overlap whole = view.Test(b.centre, b.radius);
        if (whole == AdaptiveView.Overlap.Outside)
        {
            counts.outsideView += b.objects.Count;
            if (b.wholeBaseOutside) return;
            foreach (AdaptiveObject o in b.objects) o.Visibility = AdaptiveVisibility.OutsideView;
            b.wholeBaseOutside = true;
            return;
        }

        b.wholeBaseOutside = false;
        foreach (AdaptiveObject o in b.objects)
        {
            o.Priority = b.priority;
            Classify(o, whole == AdaptiveView.Overlap.Inside, view, s, counts);
        }
    }

    /// <summary>Classifies one troop at its current position.</summary>
    public void ClassifyTroop(AdaptiveObject o, in AdaptiveView view, AdaptiveRenderingSettings s, AdaptiveCounts counts)
    {
        counts.total++;
        GroundUnit u = o.Unit;
        if (u == null)
        {
            o.Visibility = AdaptiveVisibility.HiddenByGame;
            counts.hiddenByGame++;
            return;
        }

        o.Centre = u.Flight != null ? u.Flight.Position : o.Root.TransformPoint(o.LocalBounds.center);
        AdaptivePriority p = u.IsSelected ? AdaptivePriority.Selected : AdaptivePriority.None;
        UnitWeapon w = u.Weapon;
        if (w != null && (w.Target != null || w.FlakTarget != null)) p |= AdaptivePriority.Combat;
        o.Priority = p;
        Classify(o, false, view, s, counts);
    }

    private static void Classify(AdaptiveObject o, bool surelyInView, in AdaptiveView view, AdaptiveRenderingSettings s, AdaptiveCounts counts)
    {
        if (!surelyInView && view.Test(o.Centre, o.Diameter * 0.5f) == AdaptiveView.Overlap.Outside)
        {
            o.Visibility = AdaptiveVisibility.OutsideView;
            counts.outsideView++;
            return;
        }

        o.Pixels = view.SizeInPixels(o.Centre, o.Diameter);
        o.Distance = Vector3.Distance(o.Centre, view.position);
        float focus = s.focusRadius * view.pixelHeight;
        o.InFocus = view.SqrPixelsFromCentre(o.Centre) <= focus * focus;
        float size = o.InFocus ? o.Pixels * s.focusSizeFactor : o.Pixels;
        // Hysteresis only while the object stays on screen; one that comes into view is classified afresh.
        o.SizeTier = o.Visibility == AdaptiveVisibility.Visible ? s.TierFor(size, o.SizeTier) : s.TierFor(size);
        o.Tier = o.Priority != AdaptivePriority.None && o.Pixels >= s.priorityMinPixels
            ? (RenderTier)Mathf.Max(0, (int)o.SizeTier - s.priorityPromotion)
            : o.SizeTier;

        if (o.IsDrawnByGame)
        {
            o.Visibility = AdaptiveVisibility.Visible;
            counts.CountVisible(o);
        }
        else
        {
            o.Visibility = AdaptiveVisibility.HiddenByGame;
            counts.hiddenByGame++;
        }
    }
}
