Shader "Homestead/PlanPreviewDither"
{
    Properties
    {
        _Color ("Preview tint and coverage", Color) = (1,1,1,.25)
        _MainTex ("Albedo", 2D) = "white" {}
        [HideInInspector] _PieceDither ("Piece offset XY, use combined UV4 Z", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" }

        CGINCLUDE
        #include "UnityCG.cginc"
        sampler2D _MainTex;
        float4 _MainTex_ST;
        half4 _Color;
        float4 _PieceDither;

        struct PreviewVertex
        {
            float4 vertex : POSITION;
            float3 normal : NORMAL;
            float2 texcoord : TEXCOORD0;
            float2 pieceOffset : TEXCOORD3;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        float4 PreviewUV(PreviewVertex input)
        {
            float2 offset = _PieceDither.z > .5 ? input.pieceOffset : _PieceDither.xy;
            // At full preview opacity preserve the original alpha mask of the source texture.
            if (_Color.a >= 1) offset = 0;
            return float4(TRANSFORM_TEX(input.texcoord, _MainTex), offset);
        }

        float bayer2(float2 bit)
        {
            return 2.0 * bit.x + 3.0 * bit.y - 4.0 * bit.x * bit.y;
        }

        // Color, surface normals and camera depth must cover the same screen pixels.
        half4 SamplePreview(float4 uvAndOffset, float2 screenPosition)
        {
            float2 pixel = floor(screenPosition) + floor(uvAndOffset.zw + .5);
            float index = 4.0 * bayer2(fmod(pixel, 2.0)) + bayer2(fmod(floor(pixel * .5), 2.0));
            half4 texel = tex2D(_MainTex, uvAndOffset.xy);
            clip(texel.a * _Color.a - (index + .5) / 16.0);
            return texel;
        }

        struct PreviewVaryings
        {
            float4 position : SV_POSITION;
            float4 uvAndOffset : TEXCOORD0;
            half shade : TEXCOORD1;
            UNITY_FOG_COORDS(2)
            #if defined(UNITY_PASS_DEFERRED)
                half3 worldNormal : TEXCOORD3;
            #endif
        };

        PreviewVaryings vertPreview(PreviewVertex input)
        {
            PreviewVaryings output;
            output.position = UnityObjectToClipPos(input.vertex);
            output.uvAndOffset = PreviewUV(input);
            half3 normal = UnityObjectToWorldNormal(input.normal);
            output.shade = .65h + .35h * saturate(dot(normal, half3(.36h,.8h,.48h)));
            #if defined(UNITY_PASS_DEFERRED)
                output.worldNormal = normal;
            #endif
            UNITY_TRANSFER_FOG(output, output.position);
            return output;
        }

        half3 PreviewColor(PreviewVaryings input)
        {
            return SamplePreview(input.uvAndOffset, input.position.xy).rgb * _Color.rgb * input.shade;
        }
        ENDCG

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            ZWrite On
            Blend Off
            Cull Back

            CGPROGRAM
            #pragma vertex vertPreview
            #pragma fragment fragForward
            #pragma target 3.0
            #pragma multi_compile_fog

            half4 fragForward(PreviewVaryings input) : SV_Target
            {
                half4 color = half4(PreviewColor(input), 1);
                UNITY_APPLY_FOG(input.fogCoord, color);
                return color;
            }
            ENDCG
        }

        Pass
        {
            Tags { "LightMode"="Deferred" }
            ZWrite On
            Blend Off
            Cull Back

            CGPROGRAM
            #pragma vertex vertPreview
            #pragma fragment fragDeferred
            #pragma target 3.0
            #pragma exclude_renderers nomrt
            #pragma multi_compile ___ UNITY_HDR_ON
            #include "UnityGBuffer.cginc"

            void fragDeferred(PreviewVaryings input, out half4 diffuse : SV_Target0,
                              out half4 specular : SV_Target1, out half4 normal : SV_Target2,
                              out half4 emission : SV_Target3)
            {
                half3 color = PreviewColor(input);
                // Valheim's SSAO reads G-buffer normals. Keep the preview's own shading
                // in the emission target so scene lights do not shade it a second time.
                UnityStandardData surface = (UnityStandardData)0;
                surface.occlusion = 1;
                surface.normalWorld = normalize(input.worldNormal);
                UnityStandardDataToGbuffer(surface, diffuse, specular, normal);
                #ifndef UNITY_HDR_ON
                    color = exp2(-color);
                #endif
                emission = half4(color, 1);
            }
            ENDCG
        }

        Pass
        {
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On
            ZTest LEqual
            Cull Back

            CGPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #pragma target 3.0
            #pragma multi_compile_shadowcaster

            struct DepthFragment
            {
                V2F_SHADOW_CASTER;
                float4 uvAndOffset : TEXCOORD1;
            };

            DepthFragment vertDepth(PreviewVertex v)
            {
                DepthFragment output;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(output)
                output.uvAndOffset = PreviewUV(v);
                return output;
            }

            float4 fragDepth(DepthFragment input) : SV_Target
            {
                SamplePreview(input.uvAndOffset, input.pos.xy);
                SHADOW_CASTER_FRAGMENT(input)
            }
            ENDCG
        }
    }
    Fallback Off
}
