// Combat Visuals Stage 3 (2026-12-09): battlefield fog of war, two states (visible / dark).
// Full-screen pass drawn after the opaque geometry and the skybox, before transparents: every opaque surface (terrain and
// its rock / vegetation layers, foundations, buildings, rivers, rails, troops) is darkened where the fog texture says the
// player has no vision. Transparent combat effects (muzzle flashes, projectiles, impacts, smoke) are drawn afterwards,
// so they stay visible inside the fog. Multiplicative blend: no colour copy is needed.
// The fog texture is a top-down visibility map (R8, 1 = visible) written by FogOfWar.cs; bilinear filtering plus the
// soft edge stamped on the CPU give smooth vision edges. The world position of each pixel is rebuilt from the depth
// texture (requested per camera by the pass, so no pipeline asset changes).
Shader "Hidden/Ironveil/FogOfWar"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "IronveilFogOfWar"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend DstColor Zero

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            TEXTURE2D(_IronveilFogTex);
            SAMPLER(sampler_IronveilFogTex);
            float4 _IronveilFogRect;   // xy = world XZ of the map's minimum corner, zw = 1 / map size (X, Z)
            half4 _IronveilFogColour;  // colour factor of a dark (unseen) surface

            struct Attributes { uint vertexID : SV_VertexID; };
            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionCS = GetFullScreenTriangleVertexPosition(input.vertexID);
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 uv = input.positionCS.xy / _ScaledScreenParams.xy;
                float raw = SampleSceneDepth(uv);
            #if UNITY_REVERSED_Z
                if (raw <= 0.0000001) return half4(1, 1, 1, 1); // nothing drawn (sky): untouched
                float depth = raw;
            #else
                if (raw >= 0.9999999) return half4(1, 1, 1, 1);
                float depth = lerp(UNITY_NEAR_CLIP_VALUE, 1, raw);
            #endif
                float3 positionWS = ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP);
                float2 fogUV = (positionWS.xz - _IronveilFogRect.xy) * _IronveilFogRect.zw;
                half visible = SAMPLE_TEXTURE2D_LOD(_IronveilFogTex, sampler_IronveilFogTex, fogUV, 0).r;
                // Outside the mapped world: dark.
                visible *= (half)(all(fogUV >= 0.0) && all(fogUV <= 1.0));
                return half4(lerp(_IronveilFogColour.rgb, half3(1, 1, 1), visible), 1);
            }
            ENDHLSL
        }
    }
}
