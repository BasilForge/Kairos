// Kairos's game filters (written for Kairos, not taken from another effect pack).
// "Kairos" is the look: sharpness (contrast adaptive, AMD CAS's published idea), clarity (detail against a wide blur of the
// picture's brightness), dehaze, contrast, a filmic curve, brightness, colour vibrance, warmth, split tone, glow, fade,
// vignette and grain. "KairosEdges" smooths jagged
// edges (the long-known FXAA-style blend along an edge) and runs before the look, so sharpening never brings the jaggies back.
// Kairos writes every value into the preset when a look or its strength is picked; 0 everywhere leaves the picture as
// the game drew it. Engine\Filters\FilterPreview.cs draws the same steps on a picture of the game: change both together.

uniform float Sharpness < ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 0.0;
uniform float Clarity < ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 0.0;
uniform float Contrast < ui_type = "slider"; ui_min = -1.0; ui_max = 1.0; > = 0.0;
uniform float Brightness < ui_type = "slider"; ui_min = -1.0; ui_max = 1.0; > = 0.0;
uniform float Vibrance < ui_type = "slider"; ui_min = -1.0; ui_max = 1.0; > = 0.0;
uniform float Warmth < ui_type = "slider"; ui_min = -1.0; ui_max = 1.0; > = 0.0;
uniform float Fade < ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 0.0;
uniform float Vignette < ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 0.0;
uniform float Filmic < ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 0.0;
uniform float Glow < ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 0.0;
uniform float Dehaze < ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 0.0;
uniform float Tone < ui_type = "slider"; ui_min = -1.0; ui_max = 1.0; > = 0.0;
uniform float Grain < ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 0.0;
uniform float KairosTimer < source = "timer"; >; // milliseconds: the grain moves with it

texture KairosColorTex : COLOR;
sampler KairosColor { Texture = KairosColorTex; };
sampler KairosColorPoint { Texture = KairosColorTex; MagFilter = POINT; MinFilter = POINT; MipFilter = POINT; };

// The grids FilterPreview builds, each from the game's own picture, then blurred (Gauss, sigma a share of the grid's height):
// dehaze's eighth-size brightness, glow's quarter-size bright parts (the near halo) and their sixteenth (the far halo).
static const float2 HazeSize = float2(BUFFER_WIDTH / 8, BUFFER_HEIGHT / 8);
static const float2 GlowSize = float2(BUFFER_WIDTH / 4, BUFFER_HEIGHT / 4);
static const float2 FarSize = float2(BUFFER_WIDTH / 16, BUFFER_HEIGHT / 16);
texture KairosHazeTex { Width = BUFFER_WIDTH / 8; Height = BUFFER_HEIGHT / 8; Format = R16F; };
texture KairosHaze2Tex { Width = BUFFER_WIDTH / 8; Height = BUFFER_HEIGHT / 8; Format = R16F; };
texture KairosGlowTex { Width = BUFFER_WIDTH / 4; Height = BUFFER_HEIGHT / 4; Format = RGBA16F; };
texture KairosGlow2Tex { Width = BUFFER_WIDTH / 4; Height = BUFFER_HEIGHT / 4; Format = RGBA16F; };
texture KairosFarTex { Width = BUFFER_WIDTH / 16; Height = BUFFER_HEIGHT / 16; Format = RGBA16F; };
texture KairosFar2Tex { Width = BUFFER_WIDTH / 16; Height = BUFFER_HEIGHT / 16; Format = RGBA16F; };
sampler KairosHaze { Texture = KairosHazeTex; };
sampler KairosHaze2 { Texture = KairosHaze2Tex; };
sampler KairosGlow { Texture = KairosGlowTex; };
sampler KairosGlow2 { Texture = KairosGlow2Tex; };
sampler KairosFar { Texture = KairosFarTex; };
sampler KairosFar2 { Texture = KairosFar2Tex; };

// A quarter-size copy of the picture's brightness, blurred across then down: what clarity measures detail against.
texture KairosWideTex { Width = BUFFER_WIDTH / 4; Height = BUFFER_HEIGHT / 4; Format = R16F; };
texture KairosWide2Tex { Width = BUFFER_WIDTH / 4; Height = BUFFER_HEIGHT / 4; Format = R16F; };
sampler KairosWide { Texture = KairosWideTex; };
sampler KairosWide2 { Texture = KairosWide2Tex; };

static const float3 LumaWeights = float3(0.2126, 0.7152, 0.0722);
// Nine taps of a Gaussian (sigma near 2 taps), each a quarter-size texel apart.
static const float BlurWeights[5] = { 0.2042, 0.1802, 0.1238, 0.0663, 0.0276 };

float Luma(float3 c) { return dot(c, LumaWeights); }

static const float2 Px = float2(BUFFER_RCP_WIDTH, BUFFER_RCP_HEIGHT);

// A Gaussian blur one way along a grid (step: one of its texels), as FilterPreview's Gauss: sigma at least half a texel,
// three sigmas each side, the grid's edge repeating.
float4 Gauss(sampler grid, float2 uv, float2 step, float sigma)
{
	sigma = max(0.5, sigma);
	int reach = int(ceil(sigma * 3.0));
	float4 sum = 0.0;
	float total = 0.0;
	[loop] for (int d = -reach; d <= reach; d++)
	{
		float weight = exp(-float(d * d) / (2.0 * sigma * sigma));
		sum += tex2Dlod(grid, float4(uv + step * d, 0.0, 0.0)) * weight;
		total += weight;
	}
	return sum / total;
}

// 0..1 per pixel, with no integer maths (Direct3D 9 has none).
float Hash(float2 p)
{
	float3 p3 = frac(p.xyx * 0.1031);
	p3 += dot(p3, p3.yzx + 33.33);
	return frac((p3.x + p3.y) * p3.z);
}

// Dehaze's grid: each tap reads between four pixels (their mean), so 16 taps are an 8×8 block's mean.
float HazeDownPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	[branch] if (Dehaze <= 0.0)
		return 0.0;
	float sum = 0.0;
	[unroll] for (int y = 0; y < 4; y++)
		[unroll] for (int x = 0; x < 4; x++)
			sum += Luma(tex2Dlod(KairosColor, float4(uv + (float2(x, y) * 2.0 - 3.0) * Px, 0.0, 0.0)).rgb);
	return sum / 16.0;
}

float HazeAcrossPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	[branch] if (Dehaze <= 0.0)
		return 0.0;
	return Gauss(KairosHaze, uv, float2(1.0 / HazeSize.x, 0.0), 0.06 * HazeSize.y).r;
}

float HazeBlurDownPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	[branch] if (Dehaze <= 0.0)
		return 0.0;
	return Gauss(KairosHaze2, uv, float2(0.0, 1.0 / HazeSize.y), 0.06 * HazeSize.y).r;
}

// Glow's grid: the bright parts only (each pixel by itself, so point taps), a 4×4 block's mean.
float4 GlowDownPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	[branch] if (Glow <= 0.0)
		return 0.0;
	float3 sum = 0.0;
	[unroll] for (int y = 0; y < 4; y++)
		[unroll] for (int x = 0; x < 4; x++)
		{
			float3 c = tex2Dlod(KairosColorPoint, float4(uv + (float2(x, y) - 1.5) * Px, 0.0, 0.0)).rgb;
			sum += c * smoothstep(0.55, 0.95, Luma(c));
		}
	return float4(sum / 16.0, 1.0);
}

// The far halo's grid: a 4×4 block of the glow grid (before its blur), read between texels as four means.
float4 FarDownPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	[branch] if (Glow <= 0.0)
		return 0.0;
	float2 texel = 1.0 / GlowSize;
	return 0.25 * (tex2Dlod(KairosGlow, float4(uv + float2(-1.0, -1.0) * texel, 0.0, 0.0)) + tex2Dlod(KairosGlow, float4(uv + float2(1.0, -1.0) * texel, 0.0, 0.0))
		+ tex2Dlod(KairosGlow, float4(uv + float2(-1.0, 1.0) * texel, 0.0, 0.0)) + tex2Dlod(KairosGlow, float4(uv + float2(1.0, 1.0) * texel, 0.0, 0.0)));
}

float4 GlowAcrossPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	[branch] if (Glow <= 0.0)
		return 0.0;
	return Gauss(KairosGlow, uv, float2(1.0 / GlowSize.x, 0.0), 0.025 * GlowSize.y);
}

float4 GlowBlurDownPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	[branch] if (Glow <= 0.0)
		return 0.0;
	return Gauss(KairosGlow2, uv, float2(0.0, 1.0 / GlowSize.y), 0.025 * GlowSize.y);
}

float4 FarAcrossPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	[branch] if (Glow <= 0.0)
		return 0.0;
	return Gauss(KairosFar, uv, float2(1.0 / FarSize.x, 0.0), 0.08 * FarSize.y);
}

float4 FarBlurDownPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	[branch] if (Glow <= 0.0)
		return 0.0;
	return Gauss(KairosFar2, uv, float2(0.0, 1.0 / FarSize.y), 0.08 * FarSize.y);
}

void KairosVS(in uint id : SV_VertexID, out float4 position : SV_Position, out float2 texcoord : TEXCOORD)
{
	texcoord.x = (id == 2) ? 2.0 : 0.0;
	texcoord.y = (id == 1) ? 2.0 : 0.0;
	position = float4(texcoord * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
}

float WideAcrossPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	float step = 4.0 * BUFFER_RCP_WIDTH;
	float sum = Luma(tex2D(KairosColor, uv).rgb) * BlurWeights[0];
	[unroll] for (int i = 1; i < 5; i++)
	{
		sum += Luma(tex2D(KairosColor, uv + float2(step * i, 0.0)).rgb) * BlurWeights[i];
		sum += Luma(tex2D(KairosColor, uv - float2(step * i, 0.0)).rgb) * BlurWeights[i];
	}
	return sum;
}

float WideDownPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	float step = 4.0 * BUFFER_RCP_HEIGHT;
	float sum = tex2D(KairosWide, uv).r * BlurWeights[0];
	[unroll] for (int i = 1; i < 5; i++)
	{
		sum += tex2D(KairosWide, uv + float2(0.0, step * i)).r * BlurWeights[i];
		sum += tex2D(KairosWide, uv - float2(0.0, step * i)).r * BlurWeights[i];
	}
	return sum;
}

// Sharpening that adapts to each spot: strong where the picture is soft, gentle where it is already contrasty, so
// edges sharpen without bright rims.
float3 Sharpen(float2 uv, float3 e, float amount)
{
	float3 a = tex2Doffset(KairosColor, uv, int2(-1, -1)).rgb;
	float3 b = tex2Doffset(KairosColor, uv, int2(0, -1)).rgb;
	float3 c = tex2Doffset(KairosColor, uv, int2(1, -1)).rgb;
	float3 d = tex2Doffset(KairosColor, uv, int2(-1, 0)).rgb;
	float3 f = tex2Doffset(KairosColor, uv, int2(1, 0)).rgb;
	float3 g = tex2Doffset(KairosColor, uv, int2(-1, 1)).rgb;
	float3 h = tex2Doffset(KairosColor, uv, int2(0, 1)).rgb;
	float3 i = tex2Doffset(KairosColor, uv, int2(1, 1)).rgb;

	float3 low = min(min(min(d, e), min(f, b)), h);
	low += min(low, min(min(a, c), min(g, i)));
	float3 high = max(max(max(d, e), max(f, b)), h);
	high += max(high, max(max(a, c), max(g, i)));

	float3 room = sqrt(saturate(min(low, 2.0 - high) / max(high, 1e-5)));
	float3 w = room * (-1.0 / lerp(8.0, 5.0, amount));
	float3 sharp = saturate((b * w + d * w + f * w + h * w + e) / (1.0 + 4.0 * w));
	return lerp(e, sharp, saturate(amount * 4.0));
}

float4 LookPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	float4 source = tex2D(KairosColor, uv);
#if BUFFER_COLOR_SPACE > 1
	return source; // an HDR picture (its values go past 1): left as the game drew it
#else
	float3 color = Sharpness > 0.0 ? Sharpen(uv, source.rgb, Sharpness) : source.rgb;

	// Clarity: the difference from the wide blur is the detail; more of it in the midtones, none at black or white. Big
	// differences (a white thing on a dark wall) are squeezed, so they get no dark halo around them.
	float luma = Luma(color);
	float detail = luma - tex2D(KairosWide2, uv).r;
	detail /= 1.0 + abs(detail) * 10.0;
	float midtones = 1.0 - pow(abs(luma * 2.0 - 1.0), 2.0);
	color += detail * Clarity * 1.5 * midtones;

	// Dehaze: the grey veil over bright flat areas taken off, then the wide shapes given back their depth; neither
	// takes a colour below half of itself, so a shadow in a bright place keeps its detail.
	[branch] if (Dehaze > 0.0)
	{
		float around = tex2Dlod(KairosHaze, float4(uv, 0.0, 0.0)).r;
		float veil = Dehaze * 0.18 * around;
		float3 clear = max((color - veil) / (1.0 - veil), color * 0.5);
		color = max(clear + (Luma(clear) - around) * Dehaze * 0.5, clear * 0.5);
	}

	// Contrast: towards an S-curve (positive) or away from it (negative), on brightness so colours keep their hue.
	luma = saturate(Luma(color));
	float curved = luma * luma * (3.0 - 2.0 * luma);
	color += (curved - luma) * Contrast;

	// Filmic: a film's curve on the brightness (deeper blacks, firmer middle, white kept), the colour carried along and
	// drawn back towards grey only where it would clip.
	[branch] if (Filmic > 0.0)
	{
		float before = saturate(Luma(color));
		float a = 1.0 + 0.5 * Filmic;
		float low = pow(before, a), high = pow(1.0 - before, a);
		float after = max(low / (low + high + 1e-6), before * 0.5);
		color *= after / max(before, 1e-4);
		float top = max(color.r, max(color.g, color.b));
		if (top > 1.0)
			color = after + (color - after) * ((1.0 - after) / max(top - after, 1e-4));
	}

	// Brightness: the midtones up or down, black and white stay.
	color = pow(saturate(color), exp2(-Brightness * 0.6));

	// Vibrance: the duller a colour, the more it gains (skin and the already bright stay natural).
	luma = Luma(color);
	float saturation = max(color.r, max(color.g, color.b)) - min(color.r, min(color.g, color.b));
	color = lerp(luma.xxx, color, 1.0 + Vibrance * (1.0 - saturation));

	// Warmth: towards amber (positive) or blue (negative), as a white balance does.
	color = saturate(color) * float3(1.0 + 0.12 * Warmth, 1.0 + 0.02 * Warmth, 1.0 - 0.12 * Warmth);

	// Tone: warm light and cool shade (or the other way round), too little to read as a tint.
	float t = saturate(Luma(color));
	float split = Tone * 0.07 * (t * t - (1.0 - t) * (1.0 - t)) * min(1.0, 8.0 * t * (1.0 - t));
	color.r += split;
	color.b -= split;

	// Glow: the near and far halos laid over as light (screen), so it never burns past white.
	[branch] if (Glow > 0.0)
	{
		float3 halo = min((0.6 * tex2Dlod(KairosGlow, float4(uv, 0.0, 0.0)).rgb + 0.4 * tex2Dlod(KairosFar, float4(uv, 0.0, 0.0)).rgb) * Glow * 1.2, 0.72);
		color = 1.0 - (1.0 - saturate(color)) * (1.0 - halo);
	}

	// Fade: black lifted and white lowered a little, as an old print.
	color = saturate(color) * (1.0 - 0.12 * Fade) + 0.10 * Fade;

	// Vignette: the corners darker, the middle untouched.
	float2 off = uv - 0.5;
	color *= 1.0 - Vignette * 0.55 * smoothstep(0.35, 1.0, length(off) * 1.4142);

	// Grain: fine and moving, most in the middle tones, its mean nothing.
	t = saturate(Luma(color));
	color += (Hash(pos.xy + frac(KairosTimer * 0.001) * 1000.0) - 0.5) * Grain * 0.07 * (0.4 + 0.6 * (1.0 - abs(2.0 * t - 1.0)));

	return float4(saturate(color), source.a);
#endif
}

float4 EdgesPS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
	float4 source = tex2D(KairosColor, uv);
#if BUFFER_COLOR_SPACE > 1
	return source;
#else
	float2 px = float2(BUFFER_RCP_WIDTH, BUFFER_RCP_HEIGHT);
	float nw = Luma(tex2Doffset(KairosColor, uv, int2(-1, -1)).rgb);
	float ne = Luma(tex2Doffset(KairosColor, uv, int2(1, -1)).rgb);
	float sw = Luma(tex2Doffset(KairosColor, uv, int2(-1, 1)).rgb);
	float se = Luma(tex2Doffset(KairosColor, uv, int2(1, 1)).rgb);
	float m = Luma(source.rgb);
	float low = min(m, min(min(nw, ne), min(sw, se)));
	float high = max(m, max(max(nw, ne), max(sw, se)));
	if (high - low < max(0.0312, high * 0.125))
		return source; // no edge here

	// Along the edge: across it the brightness changes most.
	float2 along = float2(-((nw + ne) - (sw + se)), (nw + sw) - (ne + se));
	float reduce = max((nw + ne + sw + se) * (0.25 / 8.0), 1.0 / 128.0);
	along = clamp(along / (min(abs(along.x), abs(along.y)) + reduce), -8.0, 8.0) * px;

	float3 near = 0.5 * (tex2D(KairosColor, uv - along / 6.0).rgb + tex2D(KairosColor, uv + along / 6.0).rgb);
	float3 far = near * 0.5 + 0.25 * (tex2D(KairosColor, uv - along * 0.5).rgb + tex2D(KairosColor, uv + along * 0.5).rgb);
	float farLuma = Luma(far);
	return float4(farLuma < low || farLuma > high ? near : far, source.a);
#endif
}

technique KairosEdges
{
	pass { VertexShader = KairosVS; PixelShader = EdgesPS; }
}

technique Kairos
{
	pass { VertexShader = KairosVS; PixelShader = WideAcrossPS; RenderTarget = KairosWideTex; }
	pass { VertexShader = KairosVS; PixelShader = WideDownPS; RenderTarget = KairosWide2Tex; }
#if BUFFER_COLOR_SPACE <= 1 // an HDR picture is left as drawn, so it needs none of the grids
	pass { VertexShader = KairosVS; PixelShader = HazeDownPS; RenderTarget = KairosHazeTex; }
	pass { VertexShader = KairosVS; PixelShader = HazeAcrossPS; RenderTarget = KairosHaze2Tex; }
	pass { VertexShader = KairosVS; PixelShader = HazeBlurDownPS; RenderTarget = KairosHazeTex; }
	pass { VertexShader = KairosVS; PixelShader = GlowDownPS; RenderTarget = KairosGlowTex; }
	pass { VertexShader = KairosVS; PixelShader = FarDownPS; RenderTarget = KairosFarTex; } // before the glow grid's blur
	pass { VertexShader = KairosVS; PixelShader = GlowAcrossPS; RenderTarget = KairosGlow2Tex; }
	pass { VertexShader = KairosVS; PixelShader = GlowBlurDownPS; RenderTarget = KairosGlowTex; }
	pass { VertexShader = KairosVS; PixelShader = FarAcrossPS; RenderTarget = KairosFar2Tex; }
	pass { VertexShader = KairosVS; PixelShader = FarBlurDownPS; RenderTarget = KairosFarTex; }
#endif
	pass { VertexShader = KairosVS; PixelShader = LookPS; }
}
