using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Albedo calibration of the imported Tripo models (2026-12-23). Their colour maps are far darker than the materials they
/// show: many vehicles have a median reflectance of 0.03-0.05 (charcoal), painted steel has about 0.08-0.12. On snow (0.55)
/// such a model is a silhouette whatever the light. This lifts each material's Base Color, and only that, by a factor
/// measured from its own colour map: gain = sqrt(target / median), so darker models rise more but stay darker than lighter
/// ones; never below 1, never above <see cref="MaxGain"/>, and never so far that the map's brightest parts leave the
/// physical range. Hue, textures, light and exposure are untouched. Idempotent: computed from the map, not from the old value.
///
/// Run it again after a material builder (they reset Base Color to white), with the stand-in bake: the distance
/// stand-ins contain the Base Color, so without it a model would change brightness when it switches to its stand-in.
/// </summary>
public static class AlbedoCalibration
{
    public const float TargetMedian = 0.09f, MaxGain = 1.6f, BrightestAllowed = 0.9f;
    private const int Size = 256;

    [MenuItem("IRONVEIL/Graphics/Calibrate Model Albedo")]
    public static void Run() => Debug.Log(Apply());

    [MenuItem("IRONVEIL/Graphics/Calibrate Model Albedo and Re-bake Stand-ins")]
    public static void RunAndRebake()
    {
        Debug.Log(Apply());
        StandInBaker.Bake();
        StandInLod2.Bake();
        StandInAircraft.Bake();
    }

    public static string Apply()
    {
        var report = new StringBuilder("Albedo calibration\n");
        foreach (Material m in Materials())
        {
            float gain = Gain((Texture2D)m.GetTexture("_BaseMap"), out float median);
            Color c = m.GetColor("_BaseColor");
            float v = Mathf.LinearToGammaSpace(gain); // the shader receives the colour converted to linear
            var wanted = new Color(v, v, v, c.a);
            report.AppendLine($"{AssetDatabase.GetAssetPath(m)}|median {median:F3}|gain {gain:F2}");
            if (c == wanted) continue;
            m.SetColor("_BaseColor", wanted);
            EditorUtility.SetDirty(m);
        }

        AssetDatabase.SaveAssets();
        return report.ToString();
    }

    /// <summary>Every URP Lit material whose colour map belongs to a Tripo model.</summary>
    public static IEnumerable<Material> Materials()
    {
        foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { "Assets" }))
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
            if (m == null || m.shader == null || m.shader.name != "Universal Render Pipeline/Lit") continue;
            Texture map = m.GetTexture("_BaseMap");
            if (map != null && AssetDatabase.GetAssetPath(map).StartsWith("Assets/TripoModels/", StringComparison.Ordinal)) yield return m;
        }
    }

    /// <summary>The factor on linear reflectance for a colour map.</summary>
    public static float Gain(Texture2D map, out float median)
    {
        RenderTexture rt = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear), old = RenderTexture.active;
        Graphics.Blit(map, rt);
        RenderTexture.active = rt;
        var copy = new Texture2D(Size, Size, TextureFormat.RGBAFloat, false, true);
        copy.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
        RenderTexture.active = old;
        RenderTexture.ReleaseTemporary(rt);
        var values = new List<float>(Size * Size);
        foreach (Color p in copy.GetPixels())
        {
            float l = 0.2126f * p.r + 0.7152f * p.g + 0.0722f * p.b;
            if (l > 0.001f) values.Add(l); // black = outside the UV islands
        }

        UnityEngine.Object.DestroyImmediate(copy);
        median = 0f;
        if (values.Count == 0) return 1f;
        values.Sort();
        median = values[values.Count / 2];
        float brightest = values[(int)(values.Count * 0.99f)];
        return Mathf.Max(1f, Mathf.Min(Mathf.Sqrt(TargetMedian / median), MaxGain, BrightestAllowed / brightest));
    }
}
