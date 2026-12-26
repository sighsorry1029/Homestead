Shader "Homestead/PlanFlecks"
{
    SubShader {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off ZWrite Off
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            struct v2f { float4 pos:SV_POSITION; half4 col:COLOR; float2 uv:TEXCOORD0; UNITY_FOG_COORDS(1) };
            v2f vert(appdata_full v) {
                v2f o;
                o.pos=UnityObjectToClipPos(v.vertex);
                o.col=v.color;
                o.uv=v.texcoord.xy;
                UNITY_TRANSFER_FOG(o,o.pos);
                return o;
            }
            half4 frag(v2f i):SV_Target {
                half4 c = i.col;
                c.a *= saturate((.65 - dot(abs(i.uv - .5), float2(.9,1))) * 8);
                UNITY_APPLY_FOG(i.fogCoord, c);
                return c;
            }
            ENDCG
        }
    }
}
