// Draws a renderer of the game into the voxel box: each triangle along its widest axis, colour and glow into the face it
// looks towards. Works on the graphics card alone, so meshes need not be readable.
Shader "Hidden/Radiance/Voxelize"
{
    SubShader
    {
        Pass
        {
            ZTest Always ZWrite Off Cull Off ColorMask 0
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma geometry Geo
            #pragma fragment Frag
            #pragma target 5.0
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "LabScene.hlsl"

            RWTexture3D<uint> _LabDraft : register(u1);
            Texture2D _LabMap; SamplerState sampler_LabMap;
            Texture2D _LabGlowMap; SamplerState sampler_LabGlowMap;
            float4 _LabMapSt, _LabColor, _LabGlow;
            float _LabCut, _LabFlat, _LabLayers;
            int _LabDrawLevel;

            struct A { float3 p : POSITION; float3 n : NORMAL; float2 uv : TEXCOORD0; };
            struct G { float3 p : TEXCOORD0; float3 n : TEXCOORD1; float2 uv : TEXCOORD2; };
            struct F { float4 pos : SV_Position; float3 p : TEXCOORD0; float3 n : TEXCOORD1; float2 uv : TEXCOORD2; };

            G Vert(A i)
            {
                G o;
                o.p = TransformObjectToWorld(i.p);
                o.n = TransformObjectToWorldNormal(i.n);
                o.uv = i.uv * _LabMapSt.xy + _LabMapSt.zw;
                return o;
            }

            [maxvertexcount(3)]
            void Geo(triangle G i[3], inout TriangleStream<F> s)
            {
                float4 box = _LabLevel[_LabDrawLevel];
                float3 plane = cross(i[1].p - i[0].p, i[2].p - i[0].p), a = abs(plane);
                float3 side = float3(SIDE, TALL, SIDE);
                [unroll] for (int k = 0; k < 3; k++)
                {
                    F o;
                    float3 v = (i[k].p / box.w - box.xyz) / SIDE * 2 - 1;
                    float2 xy = a.x >= a.y && a.x >= a.z ? v.yz : a.y >= a.z ? v.xz : v.xy;
                    o.pos = float4(xy, 0.5, 1);
                    o.p = i[k].p; o.n = i[k].n; o.uv = i[k].uv;
                    s.Append(o);
                }
            }

            float4 Frag(F i, bool front : SV_IsFrontFace) : SV_Target
            {
                float4 box = _LabLevel[_LabDrawLevel];
                float3 n = normalize(i.n);
                int3 v = (int3)floor((i.p - n * box.w * 0.02) / box.w), local = v - (int3)box.xyz;
                if (any(local < 0) || any(local >= int3(SIDE, TALL, SIDE))) discard;
                // Averaged colour: a voxel is far larger than a texel.
                float4 c = (_LabFlat > 0.5 ? _LabMap.SampleLevel(sampler_LabMap, i.uv, 9) : _LabMap.SampleBias(sampler_LabMap, i.uv, 2)) * _LabColor;
                if (c.a < _LabCut) discard;
                float3 glow = _LabGlow.rgb * _LabGlowMap.SampleBias(sampler_LabGlowMap, i.uv, 2).rgb;
                int3 cell = Wrap(v);
                _LabDraft[FaceCell(cell, FaceOf(n))] = PackSurface(c.rgb, glow, (uint)_LabLayers);
                return 0;
            }
            ENDHLSL
        }
    }
}
