// The scene around the player as nested voxel boxes. Every voxel keeps six faces, so the sunny outside of a wall never
// shows on its inside. Addresses wrap around (world voxel modulo size), so the light stays in place when a box moves.
#ifndef LAB_SCENE
#define LAB_SCENE

#define LEVELS 3
#define SIDE 128
#define TALL 64
#define BRICK 4

float4 _LabLevel[LEVELS];   // xyz = lowest voxel of the box in world voxels, w = metres of a voxel
float4 _LabSunDir;          // towards the sun, w = 1 when it shines
float4 _LabSunColor;
float4 _LabSkyTint;         // rgb multiplies the sky, w = 1 when there is a sky cube
float4 _LabAmbient[7];      // the game's ambient light as SH
float4 _LabSkyHdr;
float4 _LabFog;             // the game's fog colour, w = its strength per metre
float4 _LabFogShape;        // x = where it begins, y and z = heights between which it fades out, w = its share on the sky

static const float3 AxisOf[6] = { float3(1,0,0), float3(-1,0,0), float3(0,1,0), float3(0,-1,0), float3(0,0,1), float3(0,0,-1) };

int3 Wrap(int3 v) { return v & int3(SIDE - 1, TALL - 1, SIDE - 1); }
int3 CellOf(int3 worldVoxel, int level) { int3 w = Wrap(worldVoxel); w.y += level * TALL; return w; }
int3 FaceCell(int3 cell, int face) { return int3(cell.x + face * SIDE, cell.yz); }

uint FaceOf(float3 n)
{
    float3 a = abs(n);
    if (a.x >= a.y && a.x >= a.z) return n.x >= 0 ? 0 : 1;
    if (a.y >= a.z) return n.y >= 0 ? 2 : 3;
    return n.z >= 0 ? 4 : 5;
}

// Floors and walls share materials. The mod marks the ones it polishes with this smoothness: floors shine, walls do not.
float Polished(float smoothness, float3 n) { return abs(smoothness - 0.425) < 0.004 ? (n.y > 0.9 ? 0.84 : 0.15) : smoothness; }

// ---- rain ----
float _LabWet;              // how wet open ground is, 0 to 1
float Lattice(float2 c) { return frac(sin(dot(c, float2(127.1, 311.7))) * 43758.5453); }
float Clouds(float2 p)
{
    float2 b = floor(p), f = p - b; f = f * f * (3 - 2 * f);
    return lerp(lerp(Lattice(b), Lattice(b + float2(1, 0)), f.x), lerp(Lattice(b + float2(0, 1)), Lattice(b + 1), f.x), f.y);
}
// Rain fills the roughness of the ground with water: it gets smooth, and where it gathers in puddles it lies flat.
void Wet(float3 p, float wet, inout float3 n, inout float smoothness)
{
    if (wet <= 0.001) return;
    float puddle = smoothstep(0.5, 0.68, Clouds(p.xz * 0.45) * 0.65 + Clouds(p.xz * 1.7 + 17) * 0.35) * smoothstep(0.96, 0.995, n.y);
    smoothness = max(smoothness, lerp(smoothness, lerp(0.74, 0.96, puddle), wet));
    n = normalize(lerp(n, float3(0, 1, 0), puddle * wet));
}

// rgb plus the strength of a glow. Below 128 in the last byte the surface only reflects, and the byte holds the light
// layers of the renderer: the game lights rooms and streets with lamps of different layers.
uint PackSurface(float3 albedo, float3 glow, uint layers = 7)
{
    float g = max(glow.r, max(glow.g, glow.b));
    if (g > 0.05)
    {
        uint code = 128 + (uint)clamp(log2(g + 1) * 16, 1, 127);
        uint3 c = (uint3)(saturate(glow / g) * 255);
        return code << 24 | c.r << 16 | c.g << 8 | c.b;
    }
    uint3 c = (uint3)(saturate(sqrt(albedo)) * 255);
    return (1u | (layers & 7u) << 1) << 24 | c.r << 16 | c.g << 8 | c.b;
}

void UnpackSurface(uint v, out float3 albedo, out float3 glow)
{
    float3 c = float3(v >> 16 & 255, v >> 8 & 255, v & 255) / 255.0;
    uint code = v >> 24;
    if (code >= 128) { glow = c * (exp2((code - 128) / 16.0) - 1); albedo = c * 0.5; }
    else { glow = 0; albedo = c * c; }
}

uint LayersOf(uint v) { return v >> 31 ? 7u : v >> 25 & 7u; }

uint PackLight(float3 c)
{
    float m = max(c.r, max(c.g, c.b));
    if (!(m > 1e-5)) return 0;
    int e = clamp((int)ceil(log2(m)), -15, 15);
    uint3 q = (uint3)(saturate(c / exp2(e)) * 511 + 0.5);
    return (uint)(e + 16) << 27 | q.r << 18 | q.g << 9 | q.b;
}
float3 UnpackLight(uint v) { return float3(v >> 18 & 511, v >> 9 & 511, v & 511) / 511.0 * exp2((int)(v >> 27) - 16) * (v != 0); }

float3 AmbientSH(float3 n)
{
    float4 v = float4(n, 1);
    float3 r = float3(dot(_LabAmbient[0], v), dot(_LabAmbient[1], v), dot(_LabAmbient[2], v));
    float4 b = n.xyzz * n.yzzx;
    r += float3(dot(_LabAmbient[3], b), dot(_LabAmbient[4], b), dot(_LabAmbient[5], b));
    r += _LabAmbient[6].rgb * (n.x * n.x - n.y * n.y);
    return max(r, 0);
}

uint LabHash(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }
float Rnd(inout uint s) { s = LabHash(s + 0x9e3779b9u); return (s >> 8) / 16777216.0; }

float3 CosDir(float3 n, float2 u)
{
    float phi = 6.2831853 * u.x, z = 1 - 2 * u.y, r = sqrt(saturate(1 - z * z));
    return normalize(n + float3(r * cos(phi), r * sin(phi), z) * 0.999);
}

#ifdef LAB_TRACE
Texture3D<uint> _LabFull;       // 1 = something is in the voxel
Texture3D<uint> _LabBrick;      // the same for blocks of 4
Texture3D<uint> _LabSurface;
#ifdef LAB_LIGHT_RW
RWTexture3D<uint> _LabLight;    // light that leaves a face, rgb with a shared exponent
#else
Texture3D<uint> _LabLight;
#endif

// Hits closer than this do not count. Mirrors set it, or a car window would show the car it belongs to.
static float TraceFree = 0;
// lost = the steps ran out before the ray met anything or left the boxes: nobody knows what it would have seen.
struct VoxelHit { float t; int level; int3 voxel; bool hit, lost; };

bool Inside(float3 p, int level, float margin)
{
    float3 v = p / _LabLevel[level].w - _LabLevel[level].xyz;
    return all(v > margin) && all(v < float3(SIDE, TALL, SIDE) - margin);
}

// Walks the voxels from the finest box that holds the point outwards.
VoxelHit TraceVoxels(float3 o, float3 d, float tMax, int steps)
{
    VoxelHit h; h.t = tMax; h.level = 0; h.voxel = 0; h.hit = false; h.lost = false;
    d += (abs(d) < 1e-5) * 1e-5;
    float3 inv = 1 / d;
    float t = 0;
    int level = 0;
    [loop] while (level < LEVELS && !Inside(o, level, 0.01)) level++;
    [loop] for (int i = 0; i < steps && level < LEVELS && t < tMax; i++)
    {
        float size = _LabLevel[level].w;
        float3 p = (o + d * t) / size;
        int3 v = (int3)floor(p + sign(d) * 1e-3);
        int3 local = v - (int3)_LabLevel[level].xyz;
        if (any(local < 0) || any(local >= int3(SIDE, TALL, SIDE))) { level++; continue; }
        int3 c = CellOf(v, level);
        int span = 1;
        if (_LabBrick[c / BRICK] == 0) span = BRICK;
        else if (_LabFull[c] != 0 && t >= TraceFree) { h.t = t; h.level = level; h.voxel = v; h.hit = true; return h; }
        float3 low = span == 1 ? (float3)v : floor((float3)v / span) * span;
        float3 edge = (low + (d > 0) * span) * size;
        float3 far = (edge - o) * inv;
        t = max(t + size * 1e-3, min(far.x, min(far.y, far.z)) + size * 1e-3);
    }
    h.lost = level < LEVELS && t < tMax;
    return h;
}

// Light the hit voxel sends back along the ray.
float3 HitLight(VoxelHit h, float3 d)
{
    int3 c = CellOf(h.voxel, h.level);
    float3 w = d * d, sum = 0;
    float total = 1e-4;
    [unroll] for (int a = 0; a < 3; a++)
    {
        int3 f = FaceCell(c, a * 2 + (d[a] > 0 ? 1 : 0));
        if (_LabSurface[f] == 0) continue;
        sum += UnpackLight(_LabLight[f]) * w[a];
        total += w[a];
    }
    return total > 0.002 ? sum / total : 0;
}

// The same without visible cubes: the light of the voxels around the hit point, smoothly mixed. For mirrors.
float3 HitLightSmooth(VoxelHit h, float3 o, float3 d)
{
    float size = _LabLevel[h.level].w;
    float3 p = (o + d * h.t) / size - 0.5;
    int3 b = (int3)floor(p);
    float3 f = p - b, sum = 0;
    float total = 1e-4;
    [unroll] for (int i = 0; i < 8; i++)
    {
        int3 k = int3(i & 1, i >> 1 & 1, i >> 2), v = b + k;
        int3 local = v - (int3)_LabLevel[h.level].xyz;
        if (any(local < 0) || any(local >= int3(SIDE, TALL, SIDE))) continue;
        int3 c = CellOf(v, h.level);
        if (_LabFull[c] == 0) continue;
        float3 m = lerp(1 - f, f, k);
        float near = m.x * m.y * m.z + 1e-3;
        [unroll] for (int a = 0; a < 3; a++)
        {
            int3 cell = FaceCell(c, a * 2 + (d[a] > 0 ? 1 : 0));
            if (_LabSurface[cell] == 0) continue;
            sum += UnpackLight(_LabLight[cell]) * d[a] * d[a] * near;
            total += d[a] * d[a] * near;
        }
    }
    return sum / total * saturate(total * 50);
}

// ---- lamps on the move ----
// The light in the voxels follows with a delay. Lamps that move or flicker therefore throw a fan of rays every frame. Where
// a ray lands, a small patch of the surface shines on in its own colour.
Texture2D<float4> _LabSpark; // row 0: place, w = area of the patch; row 1: normal; row 2: its light times its area
int _LabSparks;
float _LabSparkSlack; // how much room the test for things in between leaves at both ends, 9 = no test
float3 FromSpark(int i, float3 p, float3 n, out float3 to, out float far)
{
    float4 at = _LabSpark.Load(int3(i, 0, 0));
    to = at.xyz - p;
    float d2 = max(dot(to, to), 1e-4);
    far = sqrt(d2); to /= far;
    // A disc of that area, so that a point close to the wall does not blow up.
    return _LabSpark.Load(int3(i, 2, 0)).rgb * saturate(dot(n, to)) * saturate(dot(_LabSpark.Load(int3(i, 1, 0)).xyz, -to)) / (3.14159 * d2 + at.w);
}
// All patches together. One of them, drawn by its share, tells whether something stands in between.
float3 FromSparks(float3 p, float3 n, float size, inout uint seed)
{
    float3 all = 0, dir = 0; float sum = 0, far = 0;
    for (int i = 0; i < _LabSparks; i++)
    {
        float3 to; float d; float3 c = FromSpark(i, p, n, to, d);
        float w = max(c.r, max(c.g, c.b));
        if (w <= 1e-6) continue;
        all += c; sum += w;
        if (Rnd(seed) * sum < w) { dir = to; far = d; }
    }
    if (sum <= 1e-5) return 0;
    float reach = far - size * (2.5 + _LabSparkSlack * 2);
    if (reach > size && _LabSparkSlack < 9)
    {
        float free = TraceFree;
        TraceFree = size * 0.6;
        bool shut = TraceVoxels(p + n * size * (1.1 + _LabSparkSlack * 0.5), dir, reach, 48).hit;
        TraceFree = free;
        if (shut) return 0;
    }
    return all;
}

TextureCube _LabSky;
SamplerState sampler_LabSky;
// The game lays its fog over the finished picture, so mirrors have to bring the fog along their own way.
float3 InFog(float3 c, float far) { return lerp(_LabFog.rgb, c, exp(-_LabFog.w * max(far - _LabFogShape.x, 0))); }

float3 SkyMirror(float3 d, float mip)
{
    if (_LabSkyTint.w < 0.5) return AmbientSH(d);
    float3 c = _LabSky.SampleLevel(sampler_LabSky, d, mip).rgb * _LabSkyTint.rgb;
    // The way through the fog towards the sky: full up to the first height, thinned to 5 % at the second.
    float way = (_LabFogShape.y + max(_LabFogShape.z - _LabFogShape.y, 1) / 3) / max(d.y, 0.01);
    c = lerp(c, InFog(c, way), _LabFogShape.w);
    // At night the sky picture is darker than the flat light the game gives to every surface, and puddles would be holes.
    c = max(c, AmbientSH(d));
    // The game draws the glint of the sun itself, a second sun in the mirror would be one too many.
    return c * min(1, 1.2 / max(dot(c, float3(0.3, 0.6, 0.1)), 1e-3));
}
#endif
#endif
