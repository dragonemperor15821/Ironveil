using System;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Combat Visuals Stage 2: builds the combat effect assets (re-runnable; owns only these files). The project had no
/// particle textures or effect materials, so they are generated here (user approval 2026-12-09, recommendation 9):
///   Assets/Data/Combat/Effects/Effect Soft Dot.png     64x64 soft round sprite (white, radial alpha falloff)
///   Assets/Data/Combat/Effects/Effect Additive.mat     URP Particles/Unlit, transparent ADDITIVE, soft dot
///   Assets/Data/Combat/Effects/Effect Smoke.mat        URP Particles/Unlit, transparent ALPHA, soft dot
///   Assets/Data/Combat/Effects/Projectile Streak.mat   URP Particles/Unlit, transparent ADDITIVE, untextured
///   Assets/Data/Combat/Effects/Effect Ash.png          128x128 ash / scorch patch (charcoal core, grey ash, ragged edge)
///   Assets/Data/Combat/Effects/Effect Ash.mat          URP Particles/Unlit, transparent ALPHA, ash patch (CombatRemains)
///   Assets/Data/Combat/Resources/IronveilCombatEffects.asset   CombatEffectsSettings referencing the materials
/// Menu: Tools/IRONVEIL/Combat/Build Combat Effect Assets. Batch: -executeMethod CombatEffectsAssetBuilder.BuildBatch
/// </summary>
public static class CombatEffectsAssetBuilder
{
    public const string Folder = "Assets/Data/Combat/Effects";
    public const string ResourcesFolder = "Assets/Data/Combat/Resources";
    public const string TexturePath = Folder + "/Effect Soft Dot.png";
    public const string AdditivePath = Folder + "/Effect Additive.mat";
    public const string SmokePath = Folder + "/Effect Smoke.mat";
    public const string StreakPath = Folder + "/Projectile Streak.mat";
    public const string AshTexturePath = Folder + "/Effect Ash.png";
    public const string AshPath = Folder + "/Effect Ash.mat";
    public const string SettingsPath = ResourcesFolder + "/" + CombatEffectsSettings.ResourceName + ".asset";
    private const string ParticleShader = "Universal Render Pipeline/Particles/Unlit";

    [MenuItem("Tools/IRONVEIL/Combat/Build Combat Effect Assets")]
    public static void Build()
    {
        EnsureFolder(Folder);
        EnsureFolder(ResourcesFolder);
        Texture2D dot = BuildTexture();
        Material additive = ParticleMaterial(AdditivePath, dot, true);
        Material smoke = ParticleMaterial(SmokePath, dot, false);
        Material streak = ParticleMaterial(StreakPath, null, true);
        Material ash = ParticleMaterial(AshPath, BuildAshTexture(), false);

        var settings = AssetDatabase.LoadAssetAtPath<CombatEffectsSettings>(SettingsPath);
        if (settings == null)
        {
            settings = ScriptableObject.CreateInstance<CombatEffectsSettings>();
            AssetDatabase.CreateAsset(settings, SettingsPath);
        }

        settings.additive = additive;
        settings.smoke = smoke;
        settings.streak = streak;
        settings.ash = ash;
        EditorUtility.SetDirty(settings);
        AssetDatabase.SaveAssets();
        Debug.Log("CombatEffectsAssetBuilder: built " + SettingsPath);
    }

    public static void BuildBatch()
    {
        try
        {
            Build();
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    private static Texture2D BuildTexture()
    {
        const int n = 64;
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
        for (int y = 0; y < n; y++)
        {
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(1f - r);
                a = a * a * (3f - 2f * a); // smooth falloff, zero at the edge
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        }

        tex.Apply();
        File.WriteAllBytes(TexturePath, tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(TexturePath, ImportAssetOptions.ForceUpdate);
        var importer = (TextureImporter)AssetImporter.GetAtPath(TexturePath);
        importer.textureType = TextureImporterType.Default;
        importer.alphaSource = TextureImporterAlphaSource.FromInput;
        importer.alphaIsTransparency = true;
        importer.mipmapEnabled = true;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(TexturePath);
    }

    /// <summary>
    /// Ash / scorch patch: a charcoal-black core, a band of light-grey ash flecks and soot around it, and a ragged,
    /// noise-broken outer edge fading to transparent. Deterministic (fixed hash noise), so rebuilds are identical.
    /// </summary>
    private static Texture2D BuildAshTexture()
    {
        const int n = 128;
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
        for (int y = 0; y < n; y++)
        {
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float angle = Mathf.Atan2(dy, dx);
                // Ragged rim: the radius limit varies with angle (low-frequency lobes + fine jitter).
                float rim = 0.78f + 0.10f * Noise(angle * 2.2f, 3.1f) + 0.07f * Noise(angle * 6.5f, 7.7f) + 0.04f * Noise(angle * 17f, 1.3f) - 0.1f;
                float edge = Mathf.Clamp01((rim - r) / 0.18f);
                edge = edge * edge * (3f - 2f * edge);
                float speck = Noise(x * 0.35f, y * 0.35f);
                float fine = Noise(x * 1.3f + 11f, y * 1.3f - 5f);
                float holes = Mathf.Clamp01((Noise(x * 0.12f + 40f, y * 0.12f) - 0.18f) * 3f); // patchy coverage near the rim
                float coverage = Mathf.Lerp(holes, 1f, Mathf.Clamp01(1.4f - r * 1.6f));
                float a = edge * coverage * (0.86f + 0.14f * fine);
                // Colour (readability pass 2026-12-11): a near-black charcoal centre that reads on light ground, and a ragged
                // band of pale grey ash just inside the rim that reads on dark ground - same charcoal-and-ash look, more
                // contrast on every terrain. Mid-grey, never white, so it is not a bright spot.
                float core = Mathf.Clamp01(1f - r / 0.5f);
                float g = Mathf.Lerp(0.15f, 0.035f, core);
                float band = Mathf.Clamp01(1f - Mathf.Abs(r - (rim - 0.14f)) / 0.12f);
                band = band * band * (3f - 2f * band) * (0.6f + 0.4f * fine);
                g = Mathf.Lerp(g, 0.44f + 0.10f * speck, band);
                if (speck > 0.78f && r > 0.2f) g = Mathf.Lerp(g, 0.52f, (speck - 0.78f) / 0.22f); // a few ash flecks
                g *= 0.88f + 0.24f * fine;
                tex.SetPixel(x, y, new Color(g * 1.03f, g, g * 0.95f, Mathf.Clamp01(a)));
            }
        }

        tex.Apply();
        File.WriteAllBytes(AshTexturePath, tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(AshTexturePath, ImportAssetOptions.ForceUpdate);
        var importer = (TextureImporter)AssetImporter.GetAtPath(AshTexturePath);
        importer.textureType = TextureImporterType.Default;
        importer.alphaSource = TextureImporterAlphaSource.FromInput;
        importer.alphaIsTransparency = true;
        importer.mipmapEnabled = true;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(AshTexturePath);
    }

    /// <summary>Smooth 2D value noise in [0, 1] from a fixed integer hash.</summary>
    private static float Noise(float x, float y)
    {
        int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y);
        float fx = x - xi, fy = y - yi;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        float a = Hash(xi, yi), b = Hash(xi + 1, yi), c = Hash(xi, yi + 1), d = Hash(xi + 1, yi + 1);
        return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
    }

    private static float Hash(int x, int y)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFFFF) / 16777215f;
        }
    }

    private static Material ParticleMaterial(string path, Texture2D texture, bool additive)
    {
        Shader shader = Shader.Find(ParticleShader);
        if (shader == null) throw new InvalidOperationException(ParticleShader + " not found.");
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(shader) { name = Path.GetFileNameWithoutExtension(path) };
            AssetDatabase.CreateAsset(mat, path);
        }

        mat.shader = shader;
        mat.SetFloat("_Surface", 1f);                 // transparent
        mat.SetFloat("_Blend", additive ? 2f : 0f);   // URP BlendMode: 0 Alpha, 2 Additive
        mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        mat.SetFloat("_DstBlend", (float)(additive ? UnityEngine.Rendering.BlendMode.One : UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha));
        mat.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
        mat.SetFloat("_DstBlendAlpha", (float)(additive ? UnityEngine.Rendering.BlendMode.One : UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha));
        mat.SetFloat("_ZWrite", 0f);
        mat.SetFloat("_Cull", 0f);
        mat.SetFloat("_SoftParticlesEnabled", 0f);
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        mat.DisableKeyword("_ALPHAMODULATE_ON");
        mat.SetColor("_BaseColor", Color.white);
        mat.SetTexture("_BaseMap", texture);
        mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        mat.SetOverrideTag("RenderType", "Transparent");
        EditorUtility.SetDirty(mat);
        return mat;
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
