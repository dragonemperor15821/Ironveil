// Ground shadows of aircraft (2026-12-20): one instanced quad per aircraft, shaped by a baked silhouette (a distance field, so
// its edge can be as soft as the altitude asks for). No shadow map, no shadow-casting light: the same picture at every level of
// detail, camera and distance, in the PC and the WebGL pipeline. Darkens what is there; never writes depth.
// _Gain (2026-12-21): the silhouette's coverage is raised before the strength is applied, never above it, so thin parts
// (wings, tails) that the soft edge used to wash out reach the shadow's full strength. That is what makes shadows show on
// detailed rock; the darkest a shadow can be, its fading with altitude and its soft edge stay as they were.
// The quad is flat, so the matrix' second column carries this instance's data: x = atlas cell + depth lift
// (0..0.5 world units), y = edge softness, z = strength.
Shader "Ironveil/AircraftShadows"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Silhouettes", 2D) = "black" {}
        _Colour ("Shadow colour", Color) = (0.16, 0.19, 0.27, 1)
        _Columns ("Columns", Float) = 4
        _Rows ("Rows", Float) = 4
        _Gain ("Coverage gain", Range(1, 2)) = 1.6
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent-10" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend DstColor Zero, Zero One
            ZWrite Off
            ZTest LEqual
            Cull Off
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nolightprobe nolightmap forcemaxcount:120
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                half4 _Colour;
                float _Columns, _Rows, _Gain;
            CBUFFER_END
            struct A { float4 p : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 cs : SV_POSITION; float2 uv : TEXCOORD0; half2 data : TEXCOORD1; };
            V Vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                float4x4 m = UNITY_MATRIX_M;
                float3 ws = float3(m._m00, m._m10, m._m20) * i.p.x + float3(m._m02, m._m12, m._m22) * i.p.z + float3(m._m03, m._m13, m._m23);
                float3 data = float3(m._m01, m._m11, m._m21);
                o.cs = TransformWorldToHClip(ws);
                float cell = floor(data.x), lift = data.x - cell;
                // Compared as if it lay a little nearer to the camera: uneven ground and base floors do not cut holes into it.
                float4 lifted = TransformWorldToHClip(ws + GetWorldSpaceNormalizeViewDir(ws) * lift);
                o.cs.z = lifted.z / lifted.w * o.cs.w;
                float2 at = float2(fmod(cell, _Columns), floor(cell / _Columns));
                o.uv = (at + i.p.xz + 0.5) / float2(_Columns, _Rows);
                o.data = half2(data.yz);
                return o;
            }
            half4 Frag(V i) : SV_Target
            {
                half d = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv).r;
                half w = max(i.data.x, fwidth(d) * 0.75);
                half a = saturate(smoothstep(0.5 - w, 0.5 + w, d) * _Gain) * i.data.y;
                return half4(lerp(half3(1, 1, 1), _Colour.rgb, a), 1);
            }
            ENDHLSL
        }
    }
}
