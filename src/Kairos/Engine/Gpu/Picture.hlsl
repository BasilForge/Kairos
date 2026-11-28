// Kairos's picture on the graphics card: decoded video to RGB, the editor's looks and blur, and the size it is shown at.
// One entry point a step; each is built the first time it is needed. Shader model 4 so that every Direct3D 11 card runs them.

Texture2D<float> Y : register(t0);
Texture2D<float2> UV : register(t1);
Texture2D Source : register(t2);
Texture2D<float> Curve : register(t3);
Texture2D Other : register(t4);
SamplerState Near : register(s0);
SamplerState Lin : register(s1);
cbuffer Values : register(b0) { float4 A; float4 B; float4 C; float4 D; };

struct V { float4 P : SV_Position; float2 T : T; };

V Fullscreen(uint i : SV_VertexID)
{
    V o;
    o.T = float2((i << 1) & 2, i & 2);
    o.P = float4(o.T * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

// The half-size colour planes, Catmull-Rom (nine bilinear reads), sited left as video is. A player's bilinear is softer; swscale's
// default repeats them, which is what made coloured edges blocky.
float2 Chroma(float2 t)
{
    uint w, h;
    UV.GetDimensions(w, h);
    float2 size = float2(w, h);
    float2 p = t * size - 0.5 + float2(0.25, 0);
    float2 i = floor(p), f = p - i;
    float2 w0 = f * (-0.5 + f * (1 - 0.5 * f));
    float2 w1 = 1 + f * f * (-2.5 + 1.5 * f);
    float2 w2 = f * (0.5 + f * (2 - 1.5 * f));
    float2 w3 = f * f * (-0.5 + 0.5 * f);
    float2 w12 = w1 + w2;
    float2 t0 = (i - 0.5) / size, t3 = (i + 2.5) / size, t12 = (i + 0.5 + w2 / w12) / size;
    float2 r = UV.SampleLevel(Lin, float2(t0.x, t0.y), 0) * w0.x * w0.y;
    r += UV.SampleLevel(Lin, float2(t12.x, t0.y), 0) * w12.x * w0.y;
    r += UV.SampleLevel(Lin, float2(t3.x, t0.y), 0) * w3.x * w0.y;
    r += UV.SampleLevel(Lin, float2(t0.x, t12.y), 0) * w0.x * w12.y;
    r += UV.SampleLevel(Lin, float2(t12.x, t12.y), 0) * w12.x * w12.y;
    r += UV.SampleLevel(Lin, float2(t3.x, t12.y), 0) * w3.x * w12.y;
    r += UV.SampleLevel(Lin, float2(t0.x, t3.y), 0) * w0.x * w3.y;
    r += UV.SampleLevel(Lin, float2(t12.x, t3.y), 0) * w12.x * w3.y;
    r += UV.SampleLevel(Lin, float2(t3.x, t3.y), 0) * w3.x * w3.y;
    return r;
}

// An HDR10 colour (PQ, BT.2020) for an SDR screen: HdrVideo.ToSdr's steps (keep the two alike). To light (1 = the
// 203-nit reference white), into BT.709's colours, the shoulder on the brightest channel (knee 0.8, the 1000-nit peak
// at white), then coded as SDR (sRGB).
float3 PqToSdr(float3 e)
{
    float3 p = pow(saturate(e), 1 / 78.84375);
    float3 l = 10000.0 / 203 * pow(max(p - 0.8359375, 0) / (18.8515625 - 18.6875 * p), 1 / 0.1593017578125);
    l = max(float3(dot(l, float3(1.660491, -0.587641, -0.072850)), dot(l, float3(-0.124550, 1.132900, -0.008349)), dot(l, float3(-0.018151, -0.100579, 1.118730))), 0);
    float m = max(l.r, max(l.g, l.b));
    const float knee = 0.8, top = (1000.0 / 203 - knee) / (1 - knee);
    float e2 = (m - knee) / (1 - knee);
    float kept = m <= knee ? m : min(1, knee + (1 - knee) * e2 * (1 + e2 / (top * top)) / (1 + e2));
    l = saturate(l * (m > 0 ? kept / m : 0));
    return l <= 0.0031308 ? 12.92 * l : 1.055 * pow(l, 1 / 2.4) - 0.055;
}

// A = luma scale, luma offset, colour scale, colour offset; B = the matrix's Kr, Kb, and 1 for an HDR10 picture.
float4 ToRgb(V i) : SV_Target
{
    float y = (Y.SampleLevel(Near, i.T, 0) - A.y) * A.x;
    float2 c = (Chroma(i.T) - A.w) * A.z;
    float kr = B.x, kb = B.y, kg = 1 - kr - kb;
    float r = y + (2 - 2 * kr) * c.y;
    float b = y + (2 - 2 * kb) * c.x;
    float3 rgb = float3(r, (y - kr * r - kb * b) / kg, b);
    return float4(B.z > 0.5 ? PqToSdr(rgb) : rgb, 1);
}

float4 Copy(V i) : SV_Target
{
    return float4(saturate(Source.SampleLevel(Near, i.T, 0).rgb), 1);
}

// A flipped or turned clip: where a point of the shown picture is in the stored one. C = the matrix (x from the shown
// point's x and y, then y from them), D.xy = where the shown picture's top-left corner is (ClipTurn.ToStored's numbers).
float2 Stored(float2 t)
{
    return float2(dot(C.xy, t), dot(C.zw, t)) + D.xy;
}

// ToRgb and Copy reading the stored picture that way: the first step of a flipped or turned clip, in place of theirs.
float4 ToRgbTurned(V i) : SV_Target
{
    i.T = Stored(i.T);
    return ToRgb(i);
}

float4 CopyTurned(V i) : SV_Target
{
    i.T = Stored(i.T);
    return Copy(i);
}

float Sinc(float x)
{
    x *= 3.14159265;
    return abs(x) < 1e-5 ? 1 : sin(x) / x;
}

float Lanczos3(float x)
{
    return abs(x) >= 3 ? 0 : Sinc(x) * Sinc(x / 3);
}

// One direction of the size change. A = 1 along x / 0 along y, the part of the source used (start, length, 0..1).
float4 Resize(V i) : SV_Target
{
    uint w, h;
    Source.GetDimensions(w, h);
    bool wide = A.x > 0.5;
    float size = wide ? w : h;
    float scale = clamp(A.z * size / (wide ? D.x : D.y), 1, 16);
    float at = ((wide ? i.T.x : i.T.y) * A.z + A.y) * size - 0.5;
    int first = (int)floor(at - 3 * scale) + 1, taps = (int)ceil(6 * scale);
    int2 fixedAt = int2(i.P.xy);
    float4 sum = 0;
    float total = 0;
    int last = (int)size - 1;
    for (int k = 0; k < taps; k++)
    {
        int n = first + k;
        float weight = Lanczos3((n - at) / scale);
        int c = clamp(n, 0, last);
        sum += Source.Load(int3(wide ? int2(c, fixedAt.y) : int2(fixedAt.x, c), 0)) * weight;
        total += weight;
    }
    return float4(sum.rgb / total, 1);
}

// The matrix the picture came with (D.z = Kr, D.w = Kb): looks work on what the video holds, whichever that is.
float LumaOf(float3 rgb) { return rgb.r * D.z + rgb.b * D.w + rgb.g * (1 - D.z - D.w); }
float3 FromYuv(float y, float2 c)
{
    float r = y + (2 - 2 * D.z) * c.y, b = y + (2 - 2 * D.w) * c.x;
    return float3(r, (y - D.z * r - D.w * b) / (1 - D.z - D.w), b);
}
float2 ChromaOf(float3 rgb, float y) { return float2((rgb.b - y) / (2 - 2 * D.w), (rgb.r - y) / (2 - 2 * D.z)); }

// eq as FFmpeg does it: on the luma and colour planes, as the video holds them. A = brightness, contrast, saturation.
float4 Eq(V i) : SV_Target
{
    float3 rgb = Source.SampleLevel(Near, i.T, 0).rgb;
    float y = LumaOf(rgb);
    float2 c = ChromaOf(rgb, y) * A.z;
    float stored = 16.0 / 255 + y * 219.0 / 255;
    stored = saturate((stored - 0.5) * A.y + 0.5 + A.x); // FFmpeg's table stops at the ends of its 8 bits (a flash reaches them)
    return float4(FromYuv((stored - 16.0 / 255) * 255.0 / 219, c), 1);
}

float Component(float v, float l, float s, float m, float h)
{
    const float a = 4, b = 0.333, scale = 0.7;
    s *= saturate((b - l) * a + 0.5) * scale;
    m *= saturate((l - b) * a + 0.5) * saturate((1 - l - b) * a + 0.5) * scale;
    h *= saturate((l + b - 1) * a + 0.5) * scale;
    return saturate(v + s + m + h);
}

// colorbalance as FFmpeg does it. A = shadows, B = midtones, C = highlights (r, g, b).
float4 Balance(V i) : SV_Target
{
    float3 c = saturate(Source.SampleLevel(Near, i.T, 0).rgb);
    float l = max(c.r, max(c.g, c.b)) + min(c.r, min(c.g, c.b));
    return float4(Component(c.r, l, A.r, B.r, C.r), Component(c.g, l, A.g, B.g, C.g), Component(c.b, l, A.b, B.b, C.b), 1);
}

float4 Curves(V i) : SV_Target
{
    float3 c = saturate(Source.SampleLevel(Near, i.T, 0).rgb) * (255.0 / 256) + 0.5 / 256;
    return float4(Curve.SampleLevel(Lin, float2(c.r, 0.5), 0), Curve.SampleLevel(Lin, float2(c.g, 0.5), 0), Curve.SampleLevel(Lin, float2(c.b, 0.5), 0), 1);
}

// unsharp 5:5 on luma: FFmpeg's two 3-wide box passes make the weights 1 2 3 2 1. A.x = amount.
float4 Unsharp(V i) : SV_Target
{
    int2 p = int2(i.P.xy);
    uint w, h;
    Source.GetDimensions(w, h);
    static const float K[5] = { 1, 2, 3, 2, 1 };
    float blur = 0;
    for (int dy = -2; dy <= 2; dy++)
        for (int dx = -2; dx <= 2; dx++)
            blur += LumaOf(Source.Load(int3(clamp(p + int2(dx, dy), int2(0, 0), int2(w - 1, h - 1)), 0)).rgb) * K[dx + 2] * K[dy + 2];
    float3 rgb = Source.Load(int3(p, 0)).rgb;
    return float4(rgb + (LumaOf(rgb) - blur / 81) * A.x, 1);
}

float Hash(float2 p, float seed)
{
    float3 q = frac(float3(p.xyx) * 0.1031 + seed * 0.137);
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}

// noise: A.x = strength (0..1), A.y = the picture's number: uniform on the luma and colour planes, new each picture.
float4 Grain(V i) : SV_Target
{
    float3 rgb = Source.SampleLevel(Near, i.T, 0).rgb;
    float2 p = i.P.xy;
    float clean = LumaOf(rgb);
    float2 c = ChromaOf(rgb, clean) + (float2(Hash(p + 17, A.y), Hash(p + 41, A.y)) - 0.5) * A.x;
    return float4(FromYuv(clean + (Hash(p, A.y) - 0.5) * A.x, c), 1);
}

// A box blur run twice is a triangle: one pass each way, reading only inside the blurred box as the export does.
// A = step x, step y (one texel), radius; B = the box (0..1).
float4 Blur(V i) : SV_Target
{
    float radius = A.z * 2;
    int reach = (int)ceil(radius);
    int stride = max(1, reach / 24);
    float4 sum = 0;
    float total = 0;
    for (int k = -reach; k <= reach; k += stride)
    {
        float weight = 1 - abs(k) / (radius + 1);
        float2 at = clamp(i.T + A.xy * k, B.xy, B.zw);
        sum += Source.SampleLevel(Lin, at, 0) * weight;
        total += weight;
    }
    return float4(sum.rgb / total, 1);
}

// rgbashift: red and blue moved along the row, the edge's colour repeated. A = red's and blue's shift to the right, in pixels.
float4 Shift(V i) : SV_Target
{
    int2 p = int2(i.P.xy);
    uint w, h;
    Source.GetDimensions(w, h);
    int last = (int)w - 1;
    float r = Source.Load(int3(clamp(p.x - (int)A.x, 0, last), p.y, 0)).r;
    float b = Source.Load(int3(clamp(p.x - (int)A.y, 0, last), p.y, 0)).b;
    return float4(r, Source.Load(int3(p, 0)).g, b, 1);
}

// vignette as FFmpeg does it: cos^4 of the angle times how far from the middle a pixel is (1 at the corners). A.x = the angle.
float4 Vignette(V i) : SV_Target
{
    uint w, h;
    Source.GetDimensions(w, h);
    float2 half = float2(w, h) / 2;
    float far = length(floor(i.P.xy) - half) / length(half);
    float c = cos(A.x * min(far, 1));
    return float4(saturate(Source.SampleLevel(Near, i.T, 0).rgb) * (c * c) * (c * c), 1);
}

// colorchannelmixer: each colour out is a mix of the three in. A, B, C = red's, green's and blue's rows.
float4 Matrix(V i) : SV_Target
{
    float3 c = saturate(Source.SampleLevel(Near, i.T, 0).rgb);
    return float4(saturate(float3(dot(c, A.rgb), dot(c, B.rgb), dot(c, C.rgb))), 1);
}

// drawgrid's lines across: every A.x rows, A.y rows are darkened by A.z.
float4 Lines(V i) : SV_Target
{
    float3 c = Source.SampleLevel(Near, i.T, 0).rgb;
    return float4((int)i.P.y % (int)A.x < (int)A.y ? c * (1 - A.z) : c, 1);
}

// One direction of a Gaussian blur. A = step x, step y (one texel), sigma in texels.
float4 Gauss(V i) : SV_Target
{
    int reach = (int)ceil(A.z * 3);
    float4 sum = 0;
    float total = 0;
    for (int k = -reach; k <= reach; k++)
    {
        float weight = exp(-0.5 * k * k / (A.z * A.z));
        sum += Source.SampleLevel(Lin, i.T + A.xy * k, 0) * weight;
        total += weight;
    }
    return float4(sum.rgb / total, 1);
}

// blend=screen: the picture with a soft copy of itself (Other, any size) screened on. A.x = how much of it.
float4 Screen(V i) : SV_Target
{
    float3 c = saturate(Source.SampleLevel(Near, i.T, 0).rgb), soft = saturate(Other.SampleLevel(Lin, i.T, 0).rgb);
    return float4(lerp(c, 1 - (1 - c) * (1 - soft), A.x), 1);
}

// A blended item over the picture (Other: its drawing, colours times alpha), where it lies. A = its box before it is turned
// (left, top, width, height, 0..1 of the picture); B = the cosine and sine of its turn, how much of it shows, its blend
// (1 screen, 2 multiply, 3 add, 4 overlay, else it covers); D = the picture's size in pixels. The formulas are
// Blending.Mix's and the saved clip's blend filter's: keep the three alike.
float4 Layer(V i) : SV_Target
{
    float3 under = saturate(Source.SampleLevel(Near, i.T, 0).rgb);
    float2 d = (i.T - (A.xy + A.zw / 2)) * D.xy;
    float2 at = float2(d.x * B.x + d.y * B.y, d.y * B.x - d.x * B.y) / (A.zw * D.xy) + 0.5;
    if (any(at < 0) || any(at > 1))
        return float4(under, 1);
    float4 layer = Other.SampleLevel(Lin, at, 0);
    float3 over = layer.a > 0 ? saturate(layer.rgb / layer.a) : 0;
    int mode = (int)B.w;
    float3 mixed = over;
    if (mode == 1)
        mixed = 1 - (1 - under) * (1 - over);
    else if (mode == 2)
        mixed = under * over;
    else if (mode == 3)
        mixed = min(1, under + over);
    else if (mode == 4)
        mixed = under < 0.5 ? 2 * under * over : 1 - 2 * (1 - under) * (1 - over);
    return float4(lerp(under, mixed, saturate(layer.a * B.z)), 1);
}

// A motion blur's trail: the picture mixed with the last one drawn (Other). A.x = the new picture's share.
float4 Trail(V i) : SV_Target
{
    return float4(lerp(Other.SampleLevel(Near, i.T, 0).rgb, Source.SampleLevel(Near, i.T, 0).rgb, A.x), 1);
}

// Two parts meeting. A = the kind (1 fade, 2 through black, 3 wipe, 4 slide), how far.
float4 Mix(V i) : SV_Target
{
    float p = A.y;
    float2 t = i.T;
    int kind = (int)A.x;
    float3 first = Source.SampleLevel(Near, t, 0).rgb, next = Other.SampleLevel(Near, t, 0).rgb;
    if (kind == 2)
    {
        // As the saved clip has it: FFmpeg's xfade fadeblack (its progress runs 1 to 0), darkest a fifth of the way.
        float q = 1 - p;
        return float4(first * smoothstep(0.8, 1, q) * q + next * (1 - smoothstep(0.2, 1, q)) * (1 - q), 1);
    }
    if (kind == 3)
        return float4(t.x < 1 - p ? first : next, 1);
    if (kind == 4)
    {
        float3 pushed = Source.SampleLevel(Near, float2(t.x + p, t.y), 0).rgb, coming = Other.SampleLevel(Near, float2(t.x - (1 - p), t.y), 0).rgb;
        return float4(t.x < 1 - p ? pushed : coming, 1);
    }
    return float4(lerp(first, next, p), 1);
}
