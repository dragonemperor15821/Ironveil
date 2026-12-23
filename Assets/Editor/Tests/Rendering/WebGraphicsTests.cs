using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Ironveil.Rendering.Tests
{
    /// <summary>
    /// What the browser build renders with (2026-12-23). The Editor shows the PC quality level, so a poor WebGL level goes
    /// unnoticed there: WebGL used the Mobile level (render scale 0.8, no anti-aliasing) until its own level was added.
    /// </summary>
    public class WebGraphicsTests
    {
        private static UniversalRenderPipelineAsset Pipeline(string platform, out string level)
        {
            string text = File.ReadAllText("ProjectSettings/QualitySettings.asset");
            int index = int.Parse(Regex.Match(text, @"(?m)^    " + platform + @": (\d+)").Groups[1].Value);
            level = QualitySettings.names[index];
            return (UniversalRenderPipelineAsset)QualitySettings.GetRenderPipelineAssetAt(index);
        }

        [Test]
        public void WebGL_HasItsOwnLevel_FullResolution_AntiAliased()
        {
            UniversalRenderPipelineAsset web = Pipeline("WebGL", out string level);
            Assert.AreEqual("Web", level);
            Assert.AreEqual(1f, web.renderScale, "every canvas pixel is rendered, nothing is upscaled");
            Assert.AreEqual(4, web.msaaSampleCount);
            Assert.IsTrue(web.supportsMainLightShadows && web.supportsSoftShadows);
            Assert.IsTrue(web.useSRPBatcher);
        }

        [Test]
        public void MobileLevel_IsUnchanged()
        {
            UniversalRenderPipelineAsset mobile = Pipeline("Android", out string level);
            Assert.AreEqual("Mobile", level);
            Assert.AreEqual(0.8f, mobile.renderScale, 1e-4f);
            Assert.AreEqual(1, mobile.msaaSampleCount);
        }

        [Test]
        public void EveryModelMaterial_IsCalibrated_WithinTheLimits()
        {
            List<Material> all = AlbedoCalibration.Materials().ToList();
            Assert.Greater(all.Count, 90);
            foreach (Material m in all)
            {
                float gain = AlbedoCalibration.Gain((Texture2D)m.GetTexture("_BaseMap"), out _);
                Assert.That(gain, Is.InRange(1f, AlbedoCalibration.MaxGain), m.name);
                Color c = m.GetColor("_BaseColor");
                Assert.AreEqual(Mathf.LinearToGammaSpace(gain), c.r, 0.01f, m.name + ": run IRONVEIL/Graphics/Calibrate Model Albedo, then re-bake the stand-ins");
                Assert.IsTrue(c.r == c.g && c.g == c.b, m.name + ": the hue stays the map's own");
            }
        }
    }
}
