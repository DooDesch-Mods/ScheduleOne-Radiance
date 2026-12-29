// Shows that a pass sees G-buffer and depth of the frame: 1 albedo, 2 normal, 3 smoothness, 4 distance, 5 opaque colour.
Shader "Hidden/Radiance/Proof"
{
    SubShader
    {
        Pass
        {
            ZTest Always ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 5.0
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            Texture2D _GBuffer0, _GBuffer1, _GBuffer2, _CameraDepthTexture, _CameraOpaqueTexture;
            float _LabMode;
            float4 Vert(uint id : SV_VertexID) : SV_Position { return GetFullScreenTriangleVertexPosition(id); }
            float4 Frag(float4 pos : SV_Position) : SV_Target
            {
                int3 p = int3(pos.xy, 0);
                if (_LabMode < 1.5) return float4(_GBuffer0.Load(p).rgb, 1);
                if (_LabMode < 2.5) return float4(_GBuffer2.Load(p).rgb * 0.5 + 0.5, 1);
                if (_LabMode < 3.5) return float4(_GBuffer2.Load(p).aaa, 1);
                if (_LabMode < 4.5) return float4(frac(LinearEyeDepth(_CameraDepthTexture.Load(p).r, _ZBufferParams) * 0.1).xxx, 1);
                return float4(_CameraOpaqueTexture.Load(int3(pos.xy * 0.5, 0)).rgb, 1);
            }
            ENDHLSL
        }
    }
}
