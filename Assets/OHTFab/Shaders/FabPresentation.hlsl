#ifndef OHT_FAB_PRESENTATION_INCLUDED
#define OHT_FAB_PRESENTATION_INCLUDED

float FabOutline(Varyings i)
{
    float2 uv = i.meshUV.xy;
    float2 pixel = max(fwidth(uv), float2(0.0001, 0.0001));
    float2 distanceInPixels = min(uv, 1.0 - uv) / pixel;
    // Rail profiles use their long edges so the joins between source chords stay quiet.
    float mode = i.meshUV.w;
    float distanceToEdge = mode < 0.5 ? min(distanceInPixels.x, distanceInPixels.y) :
                           (mode < 1.5 ? distanceInPixels.x : distanceInPixels.y);
    float pixelWidth = 0.82 + _FabSelected * 0.32;
    float reducedDetail = 1.0 - smoothstep(0.38, 0.95, min(pixel.x, pixel.y));
    return (1.0 - smoothstep(pixelWidth * 0.25, pixelWidth, distanceToEdge))
           * i.meshUV.z * reducedDetail;
}

float FabSweep(float3 positionWS)
{
    // One diagonal scan moves across the hall. The trailing edge is wider and dimmer.
    float position = dot(positionWS, float3(0.00315, 0.0025, 0.00205));
    float phase = frac(position - _Time.y * 0.056 + 0.5) - 0.5;
    float core = 1.0 - smoothstep(0.0015, 0.009, abs(phase));
    float tail = (1.0 - smoothstep(0.0, 0.049, abs(phase))) * (phase < 0.0 ? 0.58 : 0.13);
    return saturate(core * 0.82 + tail);
}

float FabEnvelopeDistance(float2 xz)
{
    float2 outside = max(_FabEnvelope.xy - xz, xz - _FabEnvelope.zw);
    return max(outside.x, outside.y);
}

float3 FabCleanFloor(Varyings i, float3 normal, float3 view)
{
    float2 xz = i.positionWS.xz;
    float boundary = FabEnvelopeDistance(xz);
    float interior = 1.0 - smoothstep(-0.5, 1.0, boundary);
    float3 outside = float3(0.105, 0.152, 0.19);
    float3 resin = lerp(outside, _BaseColor.rgb * 1.14, interior);
    float tiles = ThinGrid(xz, 0.42, 0.011);
    float joints = ThinGrid(xz, 0.104, 0.006);
    float aa = max(fwidth(boundary), 0.018);
    float paint = 1.0 - smoothstep(0.056, 0.117 + aa * 0.6, abs(boundary + 1.65));
    paint *= 1.0 - smoothstep(0.32, 1.65, aa);
    resin = lerp(resin, float3(0.59, 0.40, 0.105), paint * 0.69);
    float2 contactUV = (xz - _FabContactBounds.xy) * _FabContactBounds.zw;
    float2 contact = SAMPLE_TEXTURE2D(_FabContactTexture, sampler_FabContactTexture, contactUV).rg;
    float shadow = dot(contact, float2(0.45, 0.23));
    float strips = saturate(0.5 + 0.5 * cos(xz.y * 0.47 + xz.x * 0.025));
    float sheen = strips * strips * (0.028 + 0.048 * (1.0 - saturate(dot(normal, view))));
    return resin * (1.0 - max(tiles * 0.075, joints * 0.12))
                 * (1.0 - shadow * _FabContactStrength)
                 + float3(0.78, 0.89, 1.0) * sheen * interior;
}

float3 FabCleanSurface(Varyings i, float3 normal, float3 view, float distanceToCamera)
{
    const float3 key = float3(-0.48, 0.79, -0.38);
    const float3 fill = float3(0.57, 0.73, 0.37);
    float facing = saturate(dot(normal, view));
    float sky = saturate(normal.y * 0.5 + 0.5);
    float3 lighting = float3(0.29, 0.34, 0.40)
                    + saturate(dot(normal, key)) * float3(0.72, 0.67, 0.60)
                    + saturate(dot(normal, fill)) * float3(0.12, 0.18, 0.25)
                    + sky * 0.11;
    float finish = i.tint.a;
    float glass = smoothstep(0.48, 0.54, finish) * (1.0 - smoothstep(0.65, 0.72, finish));
    float metal = smoothstep(0.24, 0.29, finish) * (1.0 - smoothstep(0.40, 0.48, finish));
    float signal = step(0.96, finish);
    float lamp = step(0.73, finish) * (1.0 - signal);
    float reflection = saturate(dot(normal, normalize(key + view)));
    float specular = pow(reflection, lerp(28.0, 64.0, glass));
    float rim = (1.0 - facing) * (1.0 - facing);
    float3 color = i.tint.rgb * lighting
                 + specular * (0.05 + metal * 0.11 + glass * 0.15) * float3(0.86, 0.94, 1.0)
                 + float3(0.07, 0.15, 0.22) * rim * glass;
    float vehicle = step(3.5, _FabCleanroomSurface) * (1.0 - step(4.5, _FabCleanroomSurface));
    float equipmentAlert = _AlertStrength * (1.0 - vehicle);
    float3 signalTint = lerp(i.tint.rgb, _AlertColor.rgb, saturate(vehicle + equipmentAlert));
    color = lerp(color, signalTint * (0.92 + _AlertStrength * 0.64), signal);
    color += i.tint.rgb * lamp * 0.26;
    // A maintenance alarm tints the chassis subtly at map scale, while the status light remains the brightest part.
    color = lerp(color, _AlertColor.rgb * lighting * 0.68, equipmentAlert * (0.31 + signal * 0.16));
    float emphasis = max(_FabSelected * 0.36, equipmentAlert * 0.31);
    if (emphasis > 0.0)
        color += lerp(float3(0.06, 0.65, 0.87), _AlertColor.rgb, equipmentAlert) * FabOutline(i) * emphasis;
    float haze = smoothstep(45.0, 275.0, distanceToCamera) * 0.14;
    return lerp(color, float3(0.25, 0.33, 0.40), haze);
}

float3 FabHologramSurface(Varyings i, float3 normal, float3 view, float distanceToCamera)
{
    float rail = step(2.5, _FabCleanroomSurface) * (1.0 - step(3.5, _FabCleanroomSurface));
    float vehicle = step(3.5, _FabCleanroomSurface);
    float equipmentAlert = _AlertStrength * (1.0 - vehicle);
    float3 network = lerp(float3(0.034, 0.45, 0.88), float3(0.035, 0.58, 0.78), rail);
    float3 hue = lerp(network, _AlertColor.rgb, saturate(equipmentAlert + vehicle * 0.82));
    float3 absNormal = abs(normal);
    float2 plane = absNormal.y > 0.67 ? i.positionWS.xz :
                   (absNormal.x > absNormal.z ? i.positionWS.zy : i.positionWS.xy);
    float detail = 1.0 - smoothstep(12.0, 85.0, distanceToCamera);
    float grid = ThinGrid(plane, 1.35, 0.008) * detail * (1.0 - rail);
    float scan = FabSweep(i.positionWS);
    float silhouette = 1.0 - saturate(dot(normal, view));
    float rim = silhouette * silhouette * silhouette;
    float edges = FabOutline(i);
    float signal = step(0.96, i.tint.a);
    float finish = dot(i.tint.rgb, float3(0.2126, 0.7152, 0.0722));
    float3 color = float3(0.003, 0.010, 0.021)
                 + hue * (0.016 + 0.048 * finish + rim * 0.039);
    float carrierEdge = vehicle * _AlertStrength * 0.24;
    float alarmPulse = equipmentAlert * (0.76 + 0.24 * cos(_Time.y * 3.4));
    color += hue * (edges * (0.48 + rail * 0.31 + carrierEdge + alarmPulse * 0.77)
                    + grid * 0.14 + signal * (0.18 + _AlertStrength * 0.90)
                    + scan * (0.052 + edges * 0.36 + grid * 0.19));
    float3 selectedHue = lerp(float3(0.20, 0.83, 1.0), hue, equipmentAlert);
    color += selectedHue * _FabSelected * (rim * 0.10 + edges * (0.62 + scan * 0.43));
    return color;
}

float FabFocusRing(float2 xz)
{
    if (_FabFocus.w < 0.5) return 0.0;
    float2 offset = xz - _FabFocus.xy;
    float radius = length(offset);
    float aa = max(fwidth(radius), 0.012);
    float border = abs(radius - _FabFocus.z);
    float orbit = 1.0 - smoothstep(0.039, 0.072 + aa, border);
    float angle = atan2(offset.y, offset.x) - _Time.y * 0.92;
    float segments = smoothstep(-0.32, -0.02, cos(angle * 2.0));
    float cycle = frac(_Time.y * 0.58);
    float echo = 1.0 - smoothstep(0.028, 0.065 + aa, abs(radius - _FabFocus.z * (1.0 + cycle * 0.28)));
    return saturate(orbit * (0.30 + segments * 0.70) + echo * (1.0 - cycle) * 0.49);
}

float FabWaveAccent(float signedDistance)
{
    if (_OHT_WaveActive < 0.5) return 0.0;
    float aa = min(0.36, fwidth(signedDistance));
    float edge = 1.0 - smoothstep(0.15, 0.48 + aa, abs(signedDistance));
    float spill = (1.0 - smoothstep(0.3, 4.6, abs(signedDistance))) * 0.13;
    return edge + spill;
}

#endif
