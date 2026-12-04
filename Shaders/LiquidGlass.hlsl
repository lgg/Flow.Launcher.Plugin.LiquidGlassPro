sampler2D implicitInput : register(s0);

// c0: width, height, clampedRadius, invBezelWidth
float4 uSizeAndRadius : register(c0);
// c1: invWidth, invHeight, refractionStrength, dispersion
float4 uOptical : register(c1);
// c2: tintOpacity, rimHighlight, vibrancy, unused
float4 uLight : register(c2);
// c3: tintColor RGBA
float4 uTintColor : register(c3);
// c4: mouseU, mouseV, cursorGlowScale (precomputed), bezelWidthPx
float4 uMouse : register(c4);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 size = uSizeAndRadius.xy;
    float2 halfBox = size * 0.5 - uSizeAndRadius.z;
    float2 p = (uv - 0.5) * size;

    float2 q = abs(p) - halfBox;
    float2 qPos = max(q, 0.0);
    float qSq = dot(qPos, qPos);
    float sdf = qSq * rsqrt(max(qSq, 1e-5)) + min(max(q.x, q.y), 0.0) - uSizeAndRadius.z;
    float alpha = saturate(0.5 - sdf);

    // Branchless smooth outward normal along bezel & rounded corners
    float2 s = (p >= 0.0) ? 1.0 : -1.0;
    float2 qBezel = max(q + uMouse.w, 0.001);
    float2 n = qBezel * rsqrt(dot(qBezel, qBezel)) * s;

    float distInside = max(-sdf, 0.0);
    float edgeT = saturate(1.0 - distInside * uSizeAndRadius.w);

    // Curved bezel refraction
    float2 refractUv = n * (edgeT * edgeT * uOptical.z) * uOptical.xy;
    float2 uvBase = uv - refractUv;

    // Chromatic edge dispersion along the glass bezel
    float2 dispOff = refractUv * (uOptical.w * edgeT);
    float3 col;
    col.r = tex2D(implicitInput, saturate(uvBase - dispOff)).r;
    col.g = tex2D(implicitInput, saturate(uvBase)).g;
    col.b = tex2D(implicitInput, saturate(uvBase + dispOff)).b;

    // Vibrancy + glass tint
    float luma = dot(col, float3(0.299, 0.587, 0.114));
    col = lerp(luma.xxx, col, uLight.z);
    col = lerp(col, uTintColor.rgb, uLight.x);

    // Specular rim & cursor-reactive sheen
    float rimMask = saturate(1.0 - abs(distInside - 0.7) * 0.75);
    float dirTopLeft = saturate(dot(n, float2(-0.24, -0.30)) + 0.62);
    float rimSpec = dirTopLeft * rimMask * uLight.y;

    float2 mouseD = (uv - uMouse.xy) * float2(1.8, 1.0);
    float cursorFalloff = saturate(1.0 - dot(mouseD, mouseD) * 4.5);
    float cursorGlow = cursorFalloff * cursorFalloff * uMouse.z;

    col += float3(0.95, 0.98, 1.0) * (rimSpec + cursorGlow);

    return float4(saturate(col) * alpha, alpha);
}
