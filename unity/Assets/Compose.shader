// Puts the traced light onto the game's picture. 0 adds, 1 puts the game's sea among glass and ponds, 2 adds the mirror
// image of glass and water, 3 draws one of the parts alone, 4 writes glass and water into their own small G-buffer,
// 5 darkens the light of lamps close to other surfaces, 6 is the film look: exposure, bloom and curve,
// 7 lets the eye get used to how bright the picture is, 8 is the soft light around bright things, in a small picture.
Shader "Hidden/Radiance/Compose"
{
    HLSLINCLUDE
    #pragma target 5.0
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "LabScene.hlsl"
    Texture2D _GBuffer0, _GBuffer1, _GBuffer2, _CameraDepthTexture;
    Texture2D _LabGi, _LabGiGuide, _LabMirror, _LabMirrorGuide, _LabPane, _LabPaneGuide, _PaneNormal, _PaneDepth;
    float4 _LabGiSize, _LabMirrorSize, _LabFullSize, _LabDepth, _LabCamAt;
    float4x4 _LabFromClip;
    float _LabGiGain, _LabMirrorGain, _LabPaneGain, _LabMinSmooth, _LabShow, _LabHasGi, _LabHasMirror, _LabWater, _LabTime, _LabEven, _LabCoat, _LabRough, _LabGloss;
    Texture2D<float> _LabMeter;
    Texture2D _LabNow; // the picture with the light of sun and lamps only
    Texture2D _OceanSceneDepth;
    Texture3D<uint> _LabFull;
    float _LabFill, _LabContact, _LabHasHot, _LabGiCap, _LabGiKnee, _LabInside;
    Texture2D _LabHot, _LabHotGuide;
    float4 _LabHotSize;
    Texture2D<float> _LabRainMap;
    Texture2D _LabCars; // cars that bring a mirror image of their own, see CarMirrors.cs
    float _LabHasCars;
    SamplerState sampler_LinearClamp_Rain;

    float Lum(float3 c) { return dot(c, float3(0.3, 0.6, 0.1)); }
    // The strength of the game's flat light without its blue.
    float3 Grey(float3 n) { return Lum(AmbientSH(n)); }

    // How full the finest voxels are around a point, smoothly mixed. 0 outside the box.
    float Filled(float3 p)
    {
        float3 v = p / _LabLevel[0].w - 0.5; int3 b = (int3)floor(v); float3 f = v - b;
        float sum = 0;
        [unroll] for (int i = 0; i < 8; i++)
        {
            int3 k = int3(i & 1, i >> 1 & 1, i >> 2), at = b + k, local = at - (int3)_LabLevel[0].xyz;
            if (any(local < 0) || any(local >= int3(SIDE, TALL, SIDE))) continue;
            float3 m = lerp(1 - f, f, k);
            sum += (_LabFull.Load(int4(CellOf(at, 0), 0)) != 0) * m.x * m.y * m.z;
        }
        return sum;
    }

    float4 Full(uint id : SV_VertexID) : SV_Position { return GetFullScreenTriangleVertexPosition(id); }
    float Eye(float raw) { return 1 / (_LabDepth.z * raw + _LabDepth.w); }
    float3 WorldAt(float2 px, float raw)
    {
        float4 p = mul(_LabFromClip, float4(px * _LabFullSize.zw * 2 - 1, raw, 1));
        return p.xyz / p.w;
    }

    // The small traced picture, taken from those of the four closest texels that lie on the same surface.
    // trust = 0 where none of them does.
    float4 Upscale(Texture2D from, Texture2D guide, float4 size, float2 px, float3 n, float eye, out float trust)
    {
        float2 at = px * _LabFullSize.zw * size.xy - 0.5; int2 b = (int2)floor(at); float2 f = at - b;
        float4 sum = 0; float total = 0;
        [unroll] for (int i = 0; i < 4; i++)
        {
            int2 k = int2(i & 1, i >> 1), q = clamp(b + k, 0, (int2)size.xy - 1);
            float4 g = guide.Load(int3(q, 0));
            if (g.w <= 0) continue;
            float2 m = lerp(1 - f, f, k);
            float w = (m.x * m.y + 0.01) * (pow(saturate(dot(g.xyz, n)), 8) + 1e-3) * exp(-abs(g.w - eye) / (0.02 * eye + 0.02)) + 1e-7; // on an edge without a partner any neighbour is better than black
            sum += from.Load(int3(q, 0)) * w; total += w;
        }
        trust = saturate(total * 20);
        return total > 0 ? float4((sum / total).rgb, 1) : 0;
    }
    float4 Upscale(Texture2D from, Texture2D guide, float4 size, float2 px, float3 n, float eye) { float trust; return Upscale(from, guide, size, px, n, eye, trust); }

    struct Surface { float3 diffuse, specular, n; float reflectivity, smoothness, occlusion, eye, raw, wet; float3 p, v; };
    Surface Read(float2 px)
    {
        int3 q = int3(px, 0);
        float4 a = _GBuffer0.Load(q), b = _GBuffer1.Load(q), c = _GBuffer2.Load(q);
        Surface s;
        s.raw = _CameraDepthTexture.Load(q).r; s.eye = Eye(s.raw);
        s.reflectivity = b.r; s.occlusion = b.a; s.smoothness = c.a;
        float metallic = saturate((b.r - 0.04) / 0.96);
        s.diffuse = a.rgb * (1 - max(b.r, 0.04)); s.specular = lerp(0.04, a.rgb, metallic);
        s.n = normalize(c.xyz + 1e-5);
        s.smoothness = Polished(s.smoothness, s.n);
        s.p = WorldAt(px, s.raw); s.v = normalize(_LabCamAt.xyz - s.p);
        s.wet = _LabWet > 0 ? _LabWet * _LabRainMap.SampleLevel(sampler_LinearClamp_Rain, px * _LabFullSize.zw, 0) : 0;
        return s;
    }
    // The strength URP gives to its own reflections.
    float3 Shine(Surface s)
    {
        float rough = (1 - s.smoothness) * (1 - s.smoothness), f = pow(1 - saturate(dot(s.n, s.v)), 4);
        return 1 / (rough * rough + 1) * lerp(s.specular, saturate(s.smoothness + s.reflectivity), f) * s.occlusion;
    }
    ENDHLSL

    SubShader
    {
        ZTest Always ZWrite Off Cull Off
        Pass
        {
            Blend One One
            HLSLPROGRAM
            #pragma vertex Full
            #pragma fragment Frag
            float4 Frag(float4 pos : SV_Position) : SV_Target
            {
                Surface s = Read(pos.xy);
                if (s.raw <= 0) return 0;
                float3 light = 0, gi = AmbientSH(s.n), dry = s.n;
                Wet(s.p, s.wet, s.n, s.smoothness);
                s.diffuse *= 1 - 0.45 * s.wet;
                if (_LabHasGi > 0.5)
                {
                    float trust;
                    gi = Upscale(_LabGi, _LabGiGuide, _LabGiSize, pos.xy, dry, s.eye, trust).rgb;
                    gi *= lerp(1, max(_LabMeter.Load(int3(0, 0, 0)), 1), _LabEven);
                    // Rims thinner than a traced texel have no light of their own.
                    gi = lerp(Grey(dry), gi, trust);
                    // A little light always stays, so that nobody stands in the dark in a room without a lamp. It is as strong as
                    // the flat light of the game and has the colour of what the lamps really throw back here. It gets less the
                    // more traced light there is, but never by as much: filled up to a fixed level, stronger lamps change nothing.
                    float flat = Lum(AmbientSH(dry)), traced = Lum(gi) * _LabGiGain;
                    float3 hue = (gi * _LabGiGain + flat * 0.25) / max(traced + flat * 0.25, 1e-5);
                    gi += hue * flat * _LabFill / (1 + traced / max(flat * 2, 1e-5)) / max(_LabGiGain, 0.01);
                    // In a small bright room the light is thrown back again and again until the walls are white. Indoors it bends
                    // off above the knee. Streets and nights outside stay as they are, and so does the flashlight, added after.
                    float bright = Lum(gi) * _LabGiGain;
                    if (_LabGiKnee > 0 && bright > _LabGiKnee)
                    {
                        float kept = _LabGiKnee * (2 - exp(1 - bright / _LabGiKnee));
                        gi *= lerp(1, kept / bright, _LabInside);
                    }
                    if (_LabHasHot > 0) gi += Upscale(_LabHot, _LabHotGuide, _LabHotSize, pos.xy, dry, s.eye).rgb * _LabHasHot;
                    if (_LabGiCap > 0) gi *= min(1, _LabGiCap / max(Lum(gi) * _LabGiGain, 1e-4));
                    light += s.diffuse * gi * s.occlusion * _LabGiGain;
                }
                if (_LabHasMirror > 0.5)
                {
                    // Rough surfaces see so wide a part of the scene that the diffuse light answers it.
                    float sharp = smoothstep(_LabMinSmooth, _LabMinSmooth + 0.15, s.smoothness);
                    float3 m = gi * _LabRough;
                    if (sharp > 0) { float whole; float4 t = Upscale(_LabMirror, _LabMirrorGuide, _LabMirrorSize, pos.xy, s.n, s.eye, whole); m = lerp(m, t.rgb, sharp * t.a * whole); }
                    if (_LabHasCars > 0.5) { float4 own = _LabCars.Load(int3(pos.xy, 0)); m = lerp(m, own.rgb, own.a * sharp); }
                    light += m * Shine(s) * _LabMirrorGain;
                }
                return float4(light, 0);
            }
            ENDHLSL
        }
        Pass
        {
            // The sea is where the depth is nearer than in the copy the game made just before drawing it. Glass in front of
            // it stays, by the depth test.
            ZTest LEqual ZWrite On
            HLSLPROGRAM
            #pragma vertex Full
            #pragma fragment Frag
            struct Out { float4 n : SV_Target0; float d : SV_Target1; float z : SV_Depth; };
            Out Frag(float4 pos : SV_Position)
            {
                int3 q = int3(pos.xy, 0);
                Out o;
                o.d = o.z = _CameraDepthTexture.Load(q).r;
                clip(o.d > _OceanSceneDepth.Load(q).r ? 1 : -1);
                o.n = float4(normalize(_GBuffer2.Load(q).xyz + float3(0, 1e-4, 0)), 0.985);
                return o;
            }
            ENDHLSL
        }
        Pass
        {
            // What a surface mirrors is missing from what one sees through it.
            Blend One OneMinusSrcAlpha, Zero One
            HLSLPROGRAM
            #pragma vertex Full
            #pragma fragment Frag
            float4 Frag(float4 pos : SV_Position) : SV_Target
            {
                float4 g = _PaneNormal.Load(int3(pos.xy, 0));
                float raw = _PaneDepth.Load(int3(pos.xy, 0)).r;
                if (raw <= 0 || g.a <= 0 || _CameraDepthTexture.Load(int3(pos.xy, 0)).r > raw * 1.002) return 0;
                float3 p = WorldAt(pos.xy, raw), v = normalize(_LabCamAt.xyz - p);
                float c = saturate(abs(dot(g.xyz, v)));
                float f = 0.04 + 0.96 * pow(1 - c, 5);
                // A rough sea mirrors less than a flat pane: many waves face the eye. After Bruneton 2010, slope about 0.2.
                if (g.a > 0.98) f = 0.02 + 0.98 * pow(1 - c, 3.4) / 3;
                float4 m = Upscale(_LabPane, _LabPaneGuide, _LabMirrorSize, pos.xy, g.xyz, Eye(raw));
                f *= saturate(_LabPaneGain) * m.a;
                if (g.a < 0.93) f *= _LabCoat; // car paint, see Pass 4
                return float4(m.rgb * f, f);
            }
            ENDHLSL
        }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Full
            #pragma fragment Frag
            float4 Frag(float4 pos : SV_Position) : SV_Target
            {
                Surface s = Read(pos.xy);
                if (_LabShow < 1.5) return float4(s.raw <= 0 ? 0 : Upscale(_LabGi, _LabGiGuide, _LabGiSize, pos.xy, s.n, s.eye).rgb, 1);
                if (_LabShow < 2.5) return float4(Upscale(_LabMirror, _LabMirrorGuide, _LabMirrorSize, pos.xy, s.n, s.eye).rgb, 1);
                if (_LabShow > 6.5) return float4(_GBuffer0.Load(int3(pos.xy, 0)).rgb, 1);
                if (_LabShow > 5.5) return float4(Upscale(_LabHot, _LabHotGuide, _LabHotSize, pos.xy, s.n, s.eye).rgb, 1);
                if (_LabShow > 4.5) return float4(_GBuffer2.Load(int3(pos.xy, 0)).a, s.smoothness, s.wet, 1);
                if (_LabShow < 3.5) return float4(Upscale(_LabPane, _LabPaneGuide, _LabMirrorSize, pos.xy, _PaneNormal.Load(int3(pos.xy, 0)).xyz, Eye(_PaneDepth.Load(int3(pos.xy, 0)).r)).rgb, 1);
                return float4(AmbientSH(s.n), 1);
            }
            ENDHLSL
        }
        Pass
        {
            ZTest LEqual ZWrite On Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            struct A { float3 p : POSITION; float3 n : NORMAL; };
            struct V { float4 pos : SV_Position; float3 n : TEXCOORD0; float3 p : TEXCOORD1; };
            V Vert(A i) { V o; o.p = TransformObjectToWorld(i.p); o.pos = TransformWorldToHClip(o.p); o.n = TransformObjectToWorldNormal(i.n); return o; }
            struct Out { float4 n : SV_Target0; float d : SV_Target1; };
            float4 _LabEyeAt;
            float2 Wave(float2 p, float2 dir, float k, float speed) { return dir * cos(dot(p, dir) * k + _LabTime * speed); }
            Out Frag(V i)
            {
                Out o;
                float3 n = normalize(i.n);
                if (_LabWater > 0.5)
                {
                    float2 w = Wave(i.p.xz, float2(0.8, 0.6), 1.7, 1.1) + Wave(i.p.xz, float2(-0.5, 0.86), 2.9, 1.6) * 0.7 + Wave(i.p.xz, float2(0.2, -0.98), 6.1, 2.3) * 0.4;
                    n = normalize(float3(w.x * 0.022, 1, w.y * 0.022));
                    o.n = float4(n, 0.985); o.d = i.pos.z;
                    return o;
                }
                // Car bodies have an inner and an outer skin in the same place. Either may win, so both must look at the eye.
                if (dot(n, _LabEyeAt.xyz - i.p) < 0) n = -n;
                o.n = float4(n, _LabGloss); o.d = i.pos.z;
                return o;
            }
            ENDHLSL
        }
        Pass
        {
            // Lamps of the game cast no shadows, so cars and furniture would float over a floor lit by them. What stands
            // close above a surface takes part of that light away. Sunlit and glowing spots are bright and stay.
            Blend Zero SrcColor, Zero One
            HLSLPROGRAM
            #pragma vertex Full
            #pragma fragment Frag
            float4 Frag(float4 pos : SV_Position) : SV_Target
            {
                Surface s = Read(pos.xy);
                if (s.raw <= 0) return 1;
                float size = _LabLevel[0].w;
                float3 up = abs(s.n.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0), t = normalize(cross(up, s.n)), b = cross(s.n, t);
                // The surface's own voxels reach 1.5 sizes above it, so the first look starts beyond them.
                float near = Filled(s.p + s.n * size * 1.7) * 2, wide = 0;
                [unroll] for (int i = 0; i < 4; i++)
                {
                    float3 side = (i & 1 ? t : b) * (i & 2 ? 1 : -1);
                    near += Filled(s.p + s.n * size * 1.7 + side * size * 1.2);
                    wide += Filled(s.p + s.n * size * 3 + side * size * 2.4);
                }
                float dark = saturate(near / 6 * 0.75 + wide / 4 * 0.35);
                float lit = Lum(_LabNow.Load(int3(pos.xy, 0)).rgb) / max(Lum(s.diffuse), 0.03);
                return float4(((1 - dark * _LabContact * (1 - smoothstep(0.5, 1, lit))) * (1 - 0.45 * s.wet)).xxx, 1);
            }
            ENDHLSL
        }
        Pass
        {
            Blend Off ColorMask RGB
            HLSLPROGRAM
            #pragma vertex Full
            #pragma fragment Frag
            Texture2D _LabShot; // the finished picture with all its smaller versions
            SamplerState sampler_LinearClamp_LabShot;
            float4 _LabGrade; // strength, exposure, bloom
            float4 _LabAuto;  // strength, least and most gain, exposure of the game that follows
            float _LabVivid, _LabHue;
            Texture2D _LabWide;
            Texture2D<float> _LabEye;
            // Everything a screen can show stays as it is, the game's own exposure, contrast and bloom come after this. Only glare far
            // above white is held down. Bent any earlier, lamps and the spot of the flashlight turn dull.
            float3 Curve(float3 c)
            {
                const float knee = 1, most = 5;
                return c < knee ? c : knee + (most - knee) * (1 - exp((knee - c) / (most - knee)));
            }
            // Channel by channel the curve turns a bright orange into pink. Partly it works on the brightest channel alone,
            // which keeps the hue.
            float3 Film(float3 c)
            {
                float peak = max(c.r, max(c.g, c.b));
                float3 kept = c / max(peak, 1e-4) * Curve(peak.xxx).r;
                float3 f = lerp(Curve(c), kept, _LabHue);
                return max(lerp(Lum(f).xxx, f, _LabVivid), 0);
            }
            float4 Frag(float4 pos : SV_Position) : SV_Target
            {
                float3 c = _LabShot.Load(int3(pos.xy, 0)).rgb, wide = _LabWide.SampleLevel(sampler_LinearClamp_LabShot, pos.xy * _LabFullSize.zw, 0).rgb;
                wide = any(isnan(wide)) || any(isinf(wide)) ? c : wide;
                // Only a part of the difference is made up for: a night stays a night.
                float gain = _LabAuto.x > 0 ? clamp(pow(0.12 / max(exp2(_LabEye.Load(int3(0, 0, 0))), 1e-4), _LabAuto.x), _LabAuto.y, _LabAuto.z) : 1;
                // What counts as bright is decided by what reaches the screen: a lamp at night has to come through the game's
                // low exposure as bright as without us.
                float after = max(_LabAuto.w, 0.05);
                float3 film = Film(max(lerp(c, wide, _LabGrade.z), 0) * _LabGrade.y * gain * after) / after;
                return float4(lerp(c, film, _LabGrade.x), 1);
            }
            ENDHLSL
        }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex Full
            #pragma fragment Frag
            Texture2D _LabShot;
            SamplerState sampler_LinearClamp_LabShot;
            float _LabAdapt;
            float4 Frag(float4 pos : SV_Position) : SV_Target
            {
                float sum = 0, total = 0;
                [unroll] for (int y = 0; y < 9; y++) [unroll] for (int x = 0; x < 16; x++)
                {
                    float2 uv = (float2(x, y) + 0.5) / float2(16, 9), off = uv * 2 - 1;
                    float weight = 1.2 - 0.5 * dot(off, off), l = Lum(_LabShot.SampleLevel(sampler_LinearClamp_LabShot, uv, 5).rgb);
                    if (isnan(l) || isinf(l)) continue;
                    // A lamp in view must not make the room around it dark.
                    sum += log2(clamp(l, 0.002, 1)) * weight; total += weight;
                }
                return float4((total > 0 ? sum / total : -3).xxx, _LabAdapt);
            }
            ENDHLSL
        }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Full
            #pragma fragment Frag
            Texture2D _LabShot;
            SamplerState sampler_LinearClamp_LabShot;
            float4 _LabWideSize;
            float3 Soft(float2 uv, float level)
            {
                float2 e = exp2(level) * _LabFullSize.zw;
                float3 c = 0;
                [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++)
                    c += _LabShot.SampleLevel(sampler_LinearClamp_LabShot, uv + float2(x, y) * e, level).rgb * (2 - abs(x)) * (2 - abs(y));
                return c / 16;
            }
            float4 Frag(float4 pos : SV_Position) : SV_Target
            {
                float3 wide = 0;
                [unroll] for (int i = 2; i < 8; i++) wide += Soft(pos.xy * _LabWideSize.zw, i);
                return float4(wide / 6, 1);
            }
            ENDHLSL
        }
        Pass // 9: a car with its own reflection probe, seen through that probe
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            TextureCube _LabCarCube;
            SamplerState sampler_TrilinearClamp_LabCarCube;
            float4 _LabCarDecode;
            float4 Vert(float3 p : POSITION) : SV_Position { return TransformWorldToHClip(TransformObjectToWorld(p)); }
            float4 Frag(float4 pos : SV_Position) : SV_Target
            {
                Surface s = Read(pos.xy);
                // Only what the picture really shows here: glass and hidden parts lie elsewhere.
                if (s.raw <= 0 || abs(Eye(pos.z) - s.eye) > 0.005 * s.eye + 0.01) discard;
                float rough = 1 - s.smoothness;
                float4 c = _LabCarCube.SampleLevel(sampler_TrilinearClamp_LabCarCube, reflect(-s.v, s.n), rough * (1.7 - 0.7 * rough) * 6);
                // The factor holds the strength of the probe as well.
                return float4(c.rgb * _LabCarDecode.x * pow(max(_LabCarDecode.w * (c.a - 1) + 1, 0), _LabCarDecode.y), 1);
            }
            ENDHLSL
        }
    }
}
