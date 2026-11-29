Shader "Mote/UI/Welcome Sky"
{
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off ZWrite Off ZTest [unity_GUIZTestMode] Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct Varyings { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; fixed4 color:COLOR; };
            Varyings vert(appdata_full v) {
                Varyings o; o.pos=UnityObjectToClipPos(v.vertex); o.uv=v.texcoord.xy; o.color=v.color; return o;
            }
            fixed4 frag(Varyings i):SV_Target {
                float t=_Time.y*0.18;
                float2 uv=i.uv;
                float mint=smoothstep(0.05,1.1,uv.y+.15*sin(t+uv.x*3));
                float blush=1-smoothstep(0,1,length((uv-float2(.12+.12*cos(t),.28+.08*sin(t)))*float2(1.1,1.6)));
                float3 col=lerp(float3(.98,.95,.85),float3(.72,.86,.80),mint);
                col=lerp(col,float3(.98,.86,.81),blush*.66);
                #ifndef UNITY_COLORSPACE_GAMMA
                col=GammaToLinearSpace(col);
                #endif
                return fixed4(col,i.color.a);
            }
            ENDCG
        }
    }
}