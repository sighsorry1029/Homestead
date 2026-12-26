Shader "Homestead/DraftingChest"
{
    Properties {
        _MainTex ("Timber and plan", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        [HDR] _EmissionColor ("Highlight", Color) = (0,0,0,0)
        _Ready ("Illuminate the drafting lines", Float) = 0
    }
    SubShader {
        Tags {"RenderType"="Opaque" "Queue"="Geometry"}
        LOD 200
        CGPROGRAM
        #pragma target 3.0
        #pragma surface surf Standard fullforwardshadows addshadow
        sampler2D _MainTex;
        half4 _Color, _EmissionColor;
        half _Ready;
        struct Input { float2 uv_MainTex; float4 color : COLOR; };
        void surf(Input IN, inout SurfaceOutputStandard o) {
            half4 paint = tex2D(_MainTex, IN.uv_MainTex);
            o.Albedo = paint.rgb * IN.color.rgb * _Color.rgb;
            o.Metallic = IN.color.a * .55;
            o.Smoothness = .09 + IN.color.a * .32;
            o.Occlusion = 1;
            o.Alpha = _Color.a;
            o.Emission = _EmissionColor.rgb + _Ready * paint.a * half3(.085, .51, .61);
        }
        ENDCG
    }
    FallBack "Diffuse"
}
