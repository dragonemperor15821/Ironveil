using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Combat Phase 1: per-renderer colour darkening through MaterialPropertyBlocks (no material is ever modified or
/// duplicated, so shared materials and prefabs stay untouched). Used by EnemyBaseConcealment (darkened base model) and
/// FlakHealth (destroyed Flak wreck). Each renderer's ORIGINAL colours are read from its shared materials, so applying a
/// factor is idempotent and clearing restores the exact original look.
/// </summary>
public static class CombatTint
{
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly List<Material> materials = new List<Material>(8);
    private static MaterialPropertyBlock block;

    /// <summary>Multiplies every material colour of <paramref name="r"/> by <paramref name="factor"/> (RGB; alpha kept).</summary>
    public static void Darken(Renderer r, float factor)
    {
        if (r == null) return;
        if (block == null) block = new MaterialPropertyBlock();
        r.GetSharedMaterials(materials);
        for (int i = 0; i < materials.Count; i++)
        {
            Material m = materials[i];
            if (m == null) continue;
            block.Clear();
            if (m.HasProperty(BaseColorId)) block.SetColor(BaseColorId, Scale(m.GetColor(BaseColorId), factor));
            if (m.HasProperty(ColorId)) block.SetColor(ColorId, Scale(m.GetColor(ColorId), factor));
            r.SetPropertyBlock(block, i);
        }

        materials.Clear();
    }

    /// <summary>Removes every override set by <see cref="Darken"/> (the renderer shows its materials as authored).</summary>
    public static void Clear(Renderer r)
    {
        if (r == null) return;
        int n = r.sharedMaterials.Length;
        for (int i = 0; i < n; i++) r.SetPropertyBlock(null, i);
    }

    /// <summary>True when the renderer currently carries a colour override on its first material.</summary>
    public static bool HasOverride(Renderer r) => r != null && r.HasPropertyBlock();

    private static Color Scale(Color c, float f) => new Color(c.r * f, c.g * f, c.b * f, c.a);
}
