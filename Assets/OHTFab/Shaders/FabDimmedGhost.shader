Shader "OHTFab/DimmedGhost"
{
    Properties
    {
        _GhostTint ("Low contrast context", Color) = (0.15, 0.47, 0.66, 0.085)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "GhostContext"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Back
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _GhostTint;
            CBUFFER_END
            struct Attributes {float4 positionOS : POSITION; float3 normalOS : NORMAL;};
            struct Varyings {float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1;};
            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.positionCS=TransformObjectToHClip(v.positionOS.xyz);
                o.positionWS=TransformObjectToWorld(v.positionOS.xyz);
                o.normalWS=TransformObjectToWorldNormal(v.normalOS);
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                float3 direction=normalize(GetCameraPositionWS()-i.positionWS);
                float edge=pow(1.0-saturate(dot(normalize(i.normalWS),direction)),2.0);
                return half4(_GhostTint.rgb*(0.75+edge*0.35),
                    saturate(_GhostTint.a+edge*0.045));
            }
            ENDHLSL
        }
    }
}
