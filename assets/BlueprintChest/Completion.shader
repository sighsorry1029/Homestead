Shader "Homestead/Completion"
{
    Properties { _Ring ("Expanding wave", Float) = 0 }
    SubShader {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend SrcAlpha One
        ColorMask RGB
        Cull Off ZWrite Off
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            half _Ring;
            struct v2f { float4 pos:SV_POSITION; half4 col:COLOR; float2 uv:TEXCOORD0; UNITY_FOG_COORDS(1) };
            v2f vert(appdata_full v) {
                v2f o;
                o.pos=UnityObjectToClipPos(v.vertex);
                o.col=v.color;
                o.uv=v.texcoord.xy*2-1;
                UNITY_TRANSFER_FOG(o,o.pos);
                return o;
            }
            half4 frag(v2f i):SV_Target {
                float2 p=abs(i.uv);
                half4 c=i.col;
                if (_Ring>.5) {
                    // A thin leading edge, a softer inner band and a fine second contour.
                    float r=length(p);
                    float d=abs(r-.93);
                    float rim=1-smoothstep(.008,.027,d);
                    float echo=1-smoothstep(.002,.012,abs(r-.82));
                    c.rgb*=1.35*rim+.55*echo+.36*saturate(1-d*6)*saturate((1-r)*15);
                } else {
                    // Taper the billboard above the floor even at peak size.
                    p.y*=2;
                    float r=length(p);
                    float core=1-smoothstep(.03,.35,r);
                    float glow=saturate(1-r);
                    float rays=saturate(1-abs(p.x*p.y)*64)*glow;
                    c.rgb*=core*1.45+glow*glow*.64+rays*rays*1.3;
                }
                UNITY_APPLY_FOG_COLOR(i.fogCoord,c,half4(0,0,0,0));
                return c;
            }
            ENDCG
        }
    }
}
