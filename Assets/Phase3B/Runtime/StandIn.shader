// SCRATCH PROTOTYPE (Phase 3B): one shader for every LOD 3 stand-in. No textures: colour, metallic, smoothness and
// occlusion are baked into the vertices from the original model's own textures; lit by URP's own PBR function, so light,
// ambient, reflections and distance fog match URP/Lit. _Tint is per batch (1 = normal, lower = concealed enemy base; linear).
Shader "Hidden/Ironveil/Phase3B/StandIn"
{
    Properties { _Tint ("Tint", Float) = 1 }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }
        Cull Off
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float _Tint;
        CBUFFER_END
        ENDHLSL
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma instancing_options forcemaxcount:120 // one size: the flexible size recompiles whenever a batch grows (WebGL: up to 600 ms)
            #pragma multi_compile_fog
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP // Forward+ (the PC renderer): without it the sun is lost and stand-ins turn black
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING // off in the WebGL pipeline: nothing changes there
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            struct A { float4 p : POSITION; float3 n : NORMAL; half4 c : COLOR; float2 so : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 cs : SV_POSITION; float3 ws : TEXCOORD0; half3 n : TEXCOORD1; half4 c : TEXCOORD2; half3 sof : TEXCOORD3; };
            V Vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                o.ws = TransformObjectToWorld(i.p.xyz);
                o.cs = TransformWorldToHClip(o.ws);
                o.n = (half3)TransformObjectToWorldNormal(i.n);
                o.c = half4(SRGBToLinear(i.c.rgb) * (half)_Tint, i.c.a);
                o.sof = half3(i.so, ComputeFogFactor(o.cs.z));
                return o;
            }
            half4 Frag(V i) : SV_Target
            {
                InputData d = (InputData)0;
                d.positionWS = i.ws;
                d.normalWS = normalize(i.n);
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.ws);
                d.bakedGI = SampleSH(d.normalWS);
                d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.cs);
                d.shadowMask = half4(1, 1, 1, 1);
                SurfaceData s = (SurfaceData)0;
                s.albedo = i.c.rgb; s.metallic = i.c.a; s.smoothness = i.sof.x; s.occlusion = i.sof.y; s.alpha = 1;
                half4 col = UniversalFragmentPBR(d, s);
                col.rgb = MixFog(col.rgb, InitializeInputDataFog(float4(i.ws, 1), i.sof.z));
                return half4(col.rgb, 1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma instancing_options forcemaxcount:120 // one size: the flexible size recompiles whenever a batch grows (WebGL: up to 600 ms)
            struct A { float4 p : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            float4 Vert(A i) : SV_POSITION { UNITY_SETUP_INSTANCE_ID(i); return TransformObjectToHClip(i.p.xyz); }
            half4 Frag(float4 p : SV_POSITION) : SV_Target { return p.z; }
            ENDHLSL
        }
    }
}
