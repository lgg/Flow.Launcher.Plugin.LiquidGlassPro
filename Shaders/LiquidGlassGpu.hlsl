// Fullscreen-triangle vertex shader + 2-pass bilinear-merged separable Gaussian blur + Apple Liquid Glass ps_5_0

Texture2D<float4> g_InputTex : register(t0);
SamplerState g_LinearClamp : register(s0);

cbuffer BlurParams : register(b0)
{
    float2 u_TexelSize;      // (1 / width, 1 / height)
    float2 u_Direction;      // (1, 0) for H, (0, 1) for V
    float  u_BlurRadiusPx;   // Desired Gaussian blur radius in physical pixels
    float3 _padBlur;
    float4 u_BlurInputUv;
    float2 u_BlurInputHalfTexel;
    float2 _padBlurInput;
};

cbuffer LiquidGlassParams : register(b0)
{
    float2 u_SizePx;          // Window size in physical pixels
    float2 u_PaddingPx;       // Capture padding around window in pixels
    float2 u_CaptureSizePx;   // Total cropped capture texture size in pixels
    float  u_CornerRadiusPx;  // Outer squircle corner radius in physical pixels
    float  u_BezelWidthPx;    // Curved rim band width B in physical pixels
    float  u_SlabBasePx;      // Base slab thickness T0 in physical pixels
    float  u_RefractiveIndex; // BK7 crown glass n_d = 1.5168
    float  u_DispersionGain;  // Exaggeration factor (0 = off, ~8 = hero)
    float  u_Saturation;      // Subtle vibrancy boost (1.20..1.45)
    float  u_LumaSlope;       // Control Center luminance slope (0.58)
    float  u_LumaIntercept;   // Control Center black floor lift (34/255 = 0.1333)
    float  u_RimIntensity;    // Multiplier for Fresnel rim + axis-aligned hairlines
    float  u_DimmingAlpha;    // Optional legibility dimming for Clear tier
    float4 u_VariantScrim;    // Regular Dark: (34,34,38)/255, alpha; Regular Light: (248,248,250)/255, alpha
    float  u_SweepPos;        // Normalized mirror sweep position (-0.4..1.4, < -5 = off)
    float  u_SweepIntensity;  // Mirror beam brightness (0..0.6)
    float  u_SweepWidth;      // Mirror beam half-width (e.g. 0.22)
    float  u_SurfaceGloss;    // Studio diagonal surface glass sheen (0..0.4)
    float4 u_GlassInputUv;
    float2 u_GlassInputHalfTexel;
    float2 _padGlassInput;
};

struct VSOut
{
    float4 Position : SV_POSITION;
    float2 UV       : TEXCOORD0;
};

VSOut FullscreenVS(uint vertexId : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    o.UV = uv;
    o.Position = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

// 13-tap Gaussian implemented with 7 hardware bilinear samples per pass
static const float g_Offsets[4] = { 0.0, 1.4404, 3.3636, 5.2932 };
static const float g_Weights[4] = { 0.1586, 0.2738, 0.1235, 0.0234 };

float2 MapCropUv(float2 uv, float4 map, float2 halfTexel)
{
    // Match clamping on a physically cropped texture, including bilinear edge taps.
    #ifdef LG_LEGACY_SAMPLING_TEST
    return saturate(uv);
    #else
    return map.xy + clamp(uv, halfTexel, 1.0 - halfTexel) * map.zw;
    #endif
}

float4 SeparableBlurPS(VSOut input) : SV_TARGET
{
    if (u_BlurRadiusPx <= 0.25)
    {
        return float4(g_InputTex.SampleLevel(g_LinearClamp, MapCropUv(input.UV, u_BlurInputUv, u_BlurInputHalfTexel), 0).rgb, 1.0);
    }

    float scale = u_BlurRadiusPx / 6.0;
    float2 stepUv = u_Direction * u_TexelSize * scale;

    float3 sum = g_InputTex.SampleLevel(g_LinearClamp, MapCropUv(input.UV, u_BlurInputUv, u_BlurInputHalfTexel), 0).rgb * g_Weights[0];
    [unroll]
    for (int i = 1; i < 4; i++)
    {
        float2 off = stepUv * g_Offsets[i];
        sum += g_InputTex.SampleLevel(g_LinearClamp, MapCropUv(input.UV + off, u_BlurInputUv, u_BlurInputHalfTexel), 0).rgb * g_Weights[i];
        sum += g_InputTex.SampleLevel(g_LinearClamp, MapCropUv(input.UV - off, u_BlurInputUv, u_BlurInputHalfTexel), 0).rgb * g_Weights[i];
    }
    return float4(sum, 1.0);
}

float sdRoundedBox(float2 p, float2 halfExtents, float r)
{
    float2 q = abs(p) - halfExtents + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

float2 sdRoundedBoxGrad(float2 p, float2 halfExtents, float r)
{
    const float eps = 0.5;
    float dx = sdRoundedBox(p + float2(eps, 0.0), halfExtents, r)
             - sdRoundedBox(p - float2(eps, 0.0), halfExtents, r);
    float dy = sdRoundedBox(p + float2(0.0, eps), halfExtents, r)
             - sdRoundedBox(p - float2(0.0, eps), halfExtents, r);
    return normalize(float2(dx, dy) + 1e-6);
}

// Apple convex quartic squircle height f(x) = (1 - (1 - x)^4)^(1/4) and derivative f'(x)
void EvaluateSquircle(float x, out float height, out float slope)
{
    float xc = clamp(x, 0.002, 0.999);
    float u = 1.0 - xc;
    float u3 = u * u * u;
    float u4 = u3 * u;
    float inner = max(1.0 - u4, 1e-5);
    height = pow(inner, 0.25);
    slope = u3 * pow(inner, -0.75);
}

float FresnelReflectance(float cosThetaI, float n)
{
    float sin2I = max(0.0, 1.0 - cosThetaI * cosThetaI);
    float sin2T = sin2I / (n * n);
    float cosThetaT = sqrt(max(0.0, 1.0 - sin2T));
    float rs = (cosThetaI - n * cosThetaT) / max(cosThetaI + n * cosThetaT, 1e-5);
    float rp = (n * cosThetaI - cosThetaT) / max(n * cosThetaI + cosThetaT, 1e-5);
    return 0.5 * (rs * rs + rp * rp);
}

float3 AdjustSaturation(float3 color, float sat)
{
    float luma = dot(color, float3(0.2126, 0.7152, 0.0722));
    return lerp(float3(luma, luma, luma), color, sat);
}

float4 LiquidGlassImpl(VSOut input, bool optimized)
{
    float2 px = input.UV * u_SizePx;
    float2 halfExtents = 0.5 * u_SizePx;
    float2 p = px - halfExtents;

    float radius = min(u_CornerRadiusPx, min(halfExtents.x, halfExtents.y) * 0.96);
    float dist = sdRoundedBox(p, halfExtents, radius);

    // Single-pass anti-aliased edge coverage (zero dark fringe)
    float aaWidth = max(fwidth(dist), 0.75);
    float coverage = 1.0 - smoothstep(-aaWidth, aaWidth, dist);
    if (coverage <= 0.001)
        return float4(0.0, 0.0, 0.0, 0.0);

    float distFromRim = max(0.0, -dist);
    float x = saturate(distFromRim / max(u_BezelWidthPx, 1.0));
    float2 gradOut;
    float2 q = abs(p) - halfExtents + radius;
    // Central differences are linear on an unambiguous flat edge.
    // Preserve the reference gradient in curved corners and at SDF transitions.
    if (optimized && q.x > q.y + 1.0 && q.y < -0.5 && abs(p.x) > 0.5)
        gradOut = normalize(float2(sign(p.x), 0.0) + 1e-6);
    else if (optimized && q.y > q.x + 1.0 && q.x < -0.5 && abs(p.y) > 0.5)
        gradOut = normalize(float2(0.0, sign(p.y)) + 1e-6);
    else
        gradOut = sdRoundedBoxGrad(p, halfExtents, radius);

    // 1. Snell Ray-Traced Refraction + Fresnel Transmittance Weighting
    float displacementPx = 0.0;
    float fresnel = 0.04;
    if (x < 1.0)
    {
        float h, slope;
        EvaluateSquircle(x, h, slope);
        float rayTangent;
        float cosThetaS;
        if (optimized)
        {
            // atan(slope) has positive cosine. Snell's angle is principal asin.
            cosThetaS = rsqrt(1.0 + slope * slope);
            float sinThetaS = slope * cosThetaS;
            float sinThetaR = clamp(sinThetaS / u_RefractiveIndex, -0.999, 0.999);
            float cosThetaR = sqrt(max(0.0, 1.0 - sinThetaR * sinThetaR));
            rayTangent = (sinThetaS * cosThetaR - cosThetaS * sinThetaR) /
                         (cosThetaS * cosThetaR + sinThetaS * sinThetaR);
        }
        else
        {
            float thetaS = atan(slope);
            float sinThetaS = sin(thetaS);
            cosThetaS = cos(thetaS);
            float thetaR = asin(clamp(sinThetaS / u_RefractiveIndex, -0.999, 0.999));
            rayTangent = tan(thetaS - thetaR);
        }
        fresnel = FresnelReflectance(cosThetaS, u_RefractiveIndex);
        float thickness = u_SlabBasePx + u_BezelWidthPx * h;
        displacementPx = (1.0 - fresnel) * thickness * rayTangent;
    }

    float2 inwardDir = -gradOut;
    float2 baseCapturePx = px + u_PaddingPx;

    // 2. Cauchy Chromatic Dispersion (BK7 Fraunhofer ratios)
    float rScale = 1.0 + (0.99516 - 1.0) * u_DispersionGain;
    float gScale = 1.0;
    float bScale = 1.0 + (1.01084 - 1.0) * u_DispersionGain;

    float2 uvR = (baseCapturePx + inwardDir * (displacementPx * rScale)) / u_CaptureSizePx;
    float2 uvG = (baseCapturePx + inwardDir * (displacementPx * gScale)) / u_CaptureSizePx;
    float2 uvB = (baseCapturePx + inwardDir * (displacementPx * bScale)) / u_CaptureSizePx;

    float3 refracted;
    if (optimized && (displacementPx == 0.0 || u_DispersionGain == 0.0))
        refracted = g_InputTex.SampleLevel(g_LinearClamp, MapCropUv(uvG, u_GlassInputUv, u_GlassInputHalfTexel), 0).rgb;
    else
    {
        refracted.r = g_InputTex.SampleLevel(g_LinearClamp, MapCropUv(uvR, u_GlassInputUv, u_GlassInputHalfTexel), 0).r;
        refracted.g = g_InputTex.SampleLevel(g_LinearClamp, MapCropUv(uvG, u_GlassInputUv, u_GlassInputHalfTexel), 0).g;
        refracted.b = g_InputTex.SampleLevel(g_LinearClamp, MapCropUv(uvB, u_GlassInputUv, u_GlassInputHalfTexel), 0).b;
    }

    // 3. Saturation Boost + Adaptive Luminance Compression
    refracted = AdjustSaturation(refracted, u_Saturation);
    float3 compressed = saturate(refracted * u_LumaSlope + u_LumaIntercept);
    compressed = lerp(compressed, float3(0.0, 0.0, 0.0), u_DimmingAlpha);

    // Blend neutral Regular/Clear variant scrim
    float3 glassColor = lerp(compressed, u_VariantScrim.rgb, u_VariantScrim.a);

    // 4. Studio Diagonal Surface Sheen (subtle pearlescent top-left to bottom-right reflection)
    float diagGloss = saturate(1.0 - (input.UV.x * 0.65 + input.UV.y * 0.85));
    float edgeGloss = saturate(0.35 + 0.65 * (input.UV.x * 0.4 + (1.0 - input.UV.y) * 0.6));
    float3 glossTint = lerp(float3(0.78, 0.86, 1.0), float3(1.0, 1.0, 1.0), diagGloss);
    glassColor += glossTint * (pow(diagGloss, 1.6) * edgeGloss * u_SurfaceGloss * 0.42);

    // 5. Sweeping Diagonal Mirror Beam (skewed -20 deg band gliding across the glass)
    float sweepMask = 0.0;
    if (u_SweepIntensity > 0.001 && u_SweepPos > -4.0)
    {
        float skewX = input.UV.x + (input.UV.y - 0.5) * 0.24;
        float distSweep = abs(skewX - u_SweepPos) / max(u_SweepWidth, 0.04);
        float broadBand = pow(saturate(1.0 - distSweep), 2.1);
        float crispCore = pow(saturate(1.0 - distSweep * 2.15), 3.6) * 0.55;
        sweepMask = broadBand + crispCore;

        float3 mirrorCol = lerp(float3(0.86, 0.95, 1.0), float3(1.0, 1.0, 1.0), saturate(crispCore));
        glassColor += mirrorCol * (sweepMask * u_SweepIntensity);
    }

    // 6. Fresnel Rim (0.18 : 0.25 top/bottom asymmetry) + Axis-Aligned Specular Hairlines
    //    Rim illuminates dynamically where the sweeping mirror beam crosses the glass border!
    float rimMask = exp(-distFromRim * 0.65);
    float hairlineMask = exp(-distFromRim * 1.45);
    float verticalBias = lerp(0.18, 0.25, saturate(input.UV.y));
    float rimSweepBoost = 1.0 + sweepMask * 1.35;
    float3 fresnelGlow = float3(1.0, 1.0, 1.0) * (fresnel * rimMask * verticalBias * 1.70 * u_RimIntensity * rimSweepBoost);

    float brightTopBottom = smoothstep(0.55, 0.85, abs(gradOut.y));
    float darkFlanks = smoothstep(0.65, 0.90, abs(gradOut.x));
    float3 specularHairline = float3(1.0, 1.0, 1.0) * (brightTopBottom * hairlineMask * 0.34 * u_RimIntensity * rimSweepBoost);
    float3 flankShade = float3(1.0, 1.0, 1.0) * (darkFlanks * hairlineMask * 0.11 * u_RimIntensity);

    float3 finalRGB = saturate(glassColor + fresnelGlow + specularHairline - flankShade);
    return float4(finalRGB * coverage, coverage);
}

float4 LiquidGlassPS(VSOut input) : SV_TARGET
{
    return LiquidGlassImpl(input, false);
}

float4 LiquidGlassOptimizedPS(VSOut input) : SV_TARGET
{
    return LiquidGlassImpl(input, true);
}
