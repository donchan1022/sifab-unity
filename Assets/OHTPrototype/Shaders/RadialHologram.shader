
Shader "OHTPrototype/RadialHologram"
{
    Properties
    {
        _BaseColor ("Cleanroom Color", Color) = (0.88, 0.93, 0.96, 1)
        _AlertColor ("Fault Color", Color) = (1, 0.10, 0.14, 1)
        _AlertStrength ("Fault Strength", Range(0, 1)) = 0

        // 0 = Equipment / Rail / OHT
        // 1 = Floor, 2 = Wall
        _HoloRole ("Hologram Role (0 Props, 1 Floor, 2 Wall)", Float) = 0

        _GridDensity ("Equipment Lines per Meter", Range(0.2, 2.0)) = 1.15
        _LineThickness ("Equipment Line Width", Range(0.002, 0.06)) = 0.011
        _GridBrightness ("Equipment Line Brightness", Range(0, 2)) = 0.85
        _EdgeWidth ("Equipment Edge Width", Range(0.001, 0.03)) = 0.007
        _EdgeBrightness ("Equipment Edge Brightness", Range(0, 2)) = 0.42
        _Emission ("Equipment Emission", Range(0.1, 5)) = 1.7

        _FloorGridDensity ("Floor Lines per Meter", Range(0.05, 1.0)) = 0.25
        _FloorBrightness ("Floor Hologram Brightness", Range(0, 1)) = 0.12

        [HideInInspector] _FabCleanroomSurface ("FAB cleanroom surface", Float) = 0
        [HideInInspector] _FabContactTexture ("Equipment contact shadows", 2D) = "black" {}
        [HideInInspector] _FabContactBounds ("Contact mask bounds", Vector) = (0,0,1,1)
        [HideInInspector] _FabContactStrength ("Contact shadow visibility", Float) = 1
        [HideInInspector] _FabEnvelope ("Cleanroom envelope", Vector) = (0,0,0,0)
        [HideInInspector] _FabSelected ("Selected outline", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "HoloThinWire"
            Tags { "LightMode" = "SRPDefaultUnlit" }

            Cull Back
            ZWrite On

            HLSLPROGRAM

            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _AlertColor;
                float _AlertStrength;
                float _HoloRole;
                float _GridDensity;
                float _LineThickness;
                float _GridBrightness;
                float _EdgeWidth;
                float _EdgeBrightness;
                float _Emission;
                float _FloorGridDensity;
                float _FloorBrightness;
                float _FabCleanroomSurface;
                float4 _FabContactBounds;
                float _FabContactStrength;
                float4 _FabEnvelope;
                float _FabSelected;
            CBUFFER_END

            TEXTURE2D(_FabContactTexture);
            SAMPLER(sampler_FabContactTexture);

            float _OHT_HoloMode;
            float _OHT_WaveActive;
            float _OHT_WaveToHolo;
            float _OHT_WaveRadius;
            float4 _OHT_WaveOrigin;
            float4 _FabFocus;
            // Preserve up to four frozen transition fronts when clicking again.
            // Globals are driven by FabBootstrap v0.5 (not serialized material properties).
            float _OHT_PriorWaveCount;
            float _OHT_PriorRadius0, _OHT_PriorRadius1, _OHT_PriorRadius2, _OHT_PriorRadius3;
            float _OHT_PriorTarget0, _OHT_PriorTarget1, _OHT_PriorTarget2, _OHT_PriorTarget3;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float2 lineStyle : TEXCOORD1;
                float4 tint : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 positionOS : TEXCOORD2;
                float3 normalOS : TEXCOORD3;
                float4 meshUV : TEXCOORD4;
                float4 tint : COLOR;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.positionOS = v.positionOS.xyz;
                o.normalOS = v.normalOS;
                o.meshUV = float4(v.uv, v.lineStyle);
                o.tint = v.tint;
                return o;
            }

            float ThinGrid(float2 coords, float density, float lineWidth)
            {
                float2 uv = coords * density;
                float2 fractional = frac(uv);
                float2 border = min(fractional, 1.0 - fractional);

                float distToLine = min(border.x, border.y);
                float footprint = max(fwidth(uv.x), fwidth(uv.y));
                float antialiasing = max(0.002, footprint * 0.35);

                // FIX: 'line' is a reserved HLSL identifier.
                float wireMask = 1.0 - smoothstep(
                    lineWidth,
                    lineWidth + antialiasing,
                    distToLine
                );

                // Reduce distant visual noise.
                return wireMask *
                    (1.0 - smoothstep(0.3, 0.85, footprint));
            }

            #include "Assets/OHTFab/Shaders/FabPresentation.hlsl"

            half4 Frag(Varyings i) : SV_Target
            {
                float3 worldN = normalize(i.normalWS);
                float3 localN = abs(normalize(i.normalOS));

                float3 toCamera = GetCameraPositionWS() - i.positionWS;
                float distanceToCamera = max(length(toCamera), 0.0001);
                float3 viewDir = toCamera / distanceToCamera;
                bool fabGeometry = _FabCleanroomSurface > 0.5;

                // White cleanroom appearance.
                float lit = lerp(
                    0.66,
                    1.0,
                    saturate(dot(
                        worldN,
                        normalize(float3(0.4, 0.85, -0.3))
                    ))
                );

                float3 cleanroomColor = _BaseColor.rgb * lit;
                if (fabGeometry && (_OHT_HoloMode < 0.5 || _OHT_WaveActive > 0.5))
                {
                    if (_FabCleanroomSurface < 1.5)
                        cleanroomColor = FabCleanFloor(i, worldN, viewDir);
                    else
                        cleanroomColor = FabCleanSurface(i, worldN, viewDir, distanceToCamera);
                }

                // Radial wave transition.
                float distanceFromCenter = distance(
                    i.positionWS.xz,
                    _OHT_WaveOrigin.xz
                );

                float blend = saturate(_OHT_HoloMode);
                if (_OHT_PriorWaveCount > 0.5)
                    blend = lerp(blend, saturate(_OHT_PriorTarget0),
                        1.0 - smoothstep(_OHT_PriorRadius0 - 0.55, _OHT_PriorRadius0 + 0.55, distanceFromCenter));
                if (_OHT_PriorWaveCount > 1.5)
                    blend = lerp(blend, saturate(_OHT_PriorTarget1),
                        1.0 - smoothstep(_OHT_PriorRadius1 - 0.55, _OHT_PriorRadius1 + 0.55, distanceFromCenter));
                if (_OHT_PriorWaveCount > 2.5)
                    blend = lerp(blend, saturate(_OHT_PriorTarget2),
                        1.0 - smoothstep(_OHT_PriorRadius2 - 0.55, _OHT_PriorRadius2 + 0.55, distanceFromCenter));
                if (_OHT_PriorWaveCount > 3.5)
                    blend = lerp(blend, saturate(_OHT_PriorTarget3),
                        1.0 - smoothstep(_OHT_PriorRadius3 - 0.55, _OHT_PriorRadius3 + 0.55, distanceFromCenter));
                float passed = 1.0 - smoothstep(_OHT_WaveRadius - 0.55,
                    _OHT_WaveRadius + 0.55, distanceFromCenter);
                blend = saturate(lerp(blend, saturate(_OHT_WaveToHolo),
                    passed * saturate(_OHT_WaveActive)));

                // WALL: disappear during the hologram transition.
                if (_HoloRole > 1.5)
                {
                    float2 pixel = floor(i.positionCS.xy);

                    float noise = frac(
                        sin(dot(
                            pixel,
                            float2(12.9898, 78.233)
                        )) * 43758.5453
                    );

                    clip((1.0 - blend) - noise - 0.00001);

                    return half4(cleanroomColor, 1.0);
                }

                // FLOOR: subtle blue grid, no strong emission.
                if (_HoloRole > 0.5)
                {
                    float floorWire = ThinGrid(
                        i.positionWS.xz,
                        _FloorGridDensity,
                        0.012
                    );

                    if (fabGeometry)
                    {
                        float focus = FabFocusRing(i.positionWS.xz) * blend;
                        float wave = FabWaveAccent(distanceFromCenter - _OHT_WaveRadius);
                        float sweep = FabSweep(i.positionWS);
                        float nearFab = 1.0 - smoothstep(0.0, 35.0, FabEnvelopeDistance(i.positionWS.xz));
                        float3 gridColor = float3(0.005, 0.036, 0.082) *
                            (0.67 + nearFab * 0.57 + sweep * 0.90 + floorWire * _FloorBrightness);
                        float3 focusColor = lerp(float3(0.025, 0.43, 0.86),
                                                 float3(0.94, 0.14, 0.14), step(1.5, _FabFocus.w));
                        float coverage = max(floorWire, max(focus, wave * 0.32));
                        clip(lerp(1.0, coverage, blend) - 0.075);
                        float3 floorColor = lerp(cleanroomColor, gridColor, blend)
                                          + focusColor * focus + float3(0.055, 0.66, 1.14) * wave;
                        return half4(floorColor, 1.0);
                    }

                    // 홀로그램 모드에서는 바닥 면 자체는 사라지고
                    // 격자 선만 아주 희미하게 남도록 처리
                    float floorCoverage = floorWire;

                    // normal mode에서는 바닥이 일반 클린룸처럼 보이고,
                    // hologram mode에서는 선만 남게 컷아웃
                    clip(lerp(1.0, floorCoverage, blend) - 0.05);

                    float3 floorLineColor =
                        float3(0.010, 0.11, 0.22) +
                        float3(0.05, 0.42, 0.82) * floorWire * _FloorBrightness;

                    float3 finalFloor = lerp(cleanroomColor, floorLineColor, blend);

                    return half4(finalFloor, 1.0);
                }

                if (fabGeometry)
                {
                    float3 holo = 0;
                    if (_OHT_HoloMode > 0.5 || _OHT_WaveActive > 0.5)
                        holo = FabHologramSurface(i, worldN, viewDir, distanceToCamera);
                    float wave = FabWaveAccent(distanceFromCenter - _OHT_WaveRadius);
                    float3 waveColor = lerp(float3(0.58, 0.81, 1.0),
                                            float3(0.13, 0.91, 1.49), _OHT_WaveToHolo);
                    return half4(lerp(cleanroomColor, holo, blend) + waveColor * wave, 1.0);
                }

                // EQUIPMENT / RAIL / OHT
                float2 planarUV;
                float2 faceUV;

                if (localN.y >= localN.x &&
                    localN.y >= localN.z)
                {
                    planarUV = i.positionWS.xz;
                    faceUV = i.positionOS.xz + 0.5;
                }
                else if (localN.x >= localN.z)
                {
                    planarUV = i.positionWS.zy;
                    faceUV = i.positionOS.zy + 0.5;
                }
                else
                {
                    planarUV = i.positionWS.xy;
                    faceUV = i.positionOS.xy + 0.5;
                }

                float wire = ThinGrid(
                    planarUV,
                    _GridDensity,
                    _LineThickness
                );

                // Thin and restrained edge highlight.
                float2 edgeUV = min(
                    faceUV,
                    1.0 - faceUV
                );

                float edgeDist = min(edgeUV.x, edgeUV.y);
                float edgeAA = max(
                    0.002,
                    fwidth(edgeDist) * 0.65
                );

                float edge = 1.0 - smoothstep(
                    _EdgeWidth,
                    _EdgeWidth + edgeAA,
                    edgeDist
                );

                float fresnel = pow(
                    1.0 - saturate(dot(worldN, viewDir)),
                    4.0
                );

                float3 wireBlue = float3(0.055, 0.66, 1.0);
                float3 edgeBlue = float3(0.16, 0.79, 1.0);

                float3 hologramColor =
                    float3(0.002, 0.010, 0.024)
                    + _Emission * (
                        wireBlue * wire * _GridBrightness
                        + edgeBlue * edge * _EdgeBrightness
                        + wireBlue * fresnel * 0.035
                    );

                // Alert coloring.
                hologramColor = lerp(
                    hologramColor,
                    _AlertColor.rgb * _Emission * 1.08,
                    saturate(_AlertStrength) * 0.93
                );

                // Transparent-looking cutout between wires.
                float coverage = max(
                    wire * 0.90,
                    edge * 0.80
                );

                clip(lerp(1.0, coverage, blend) - 0.16);

                float3 finalColor = lerp(
                    cleanroomColor,
                    hologramColor,
                    blend
                );

                float ring = (
                    1.0 - smoothstep(
                        0.07,
                        0.85,
                        abs(distanceFromCenter - _OHT_WaveRadius)
                    )
                ) * _OHT_WaveActive;

                finalColor += float3(
                    0.025, 0.40, 0.85
                ) * ring * 0.55;

                return half4(finalColor, 1.0);
            }

            ENDHLSL
        }
    }

    FallBack Off
}
