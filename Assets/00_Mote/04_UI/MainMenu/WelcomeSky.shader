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
                float2 uv = i.uv;
                float t = _Time.y * 0.19;
                float skyPhase = 0.5 + 0.5 * sin(t);
                float lightPhase = 0.5 + 0.5 * sin(t - 1.6);
                float3 sky = lerp(float3(.70, .86, .80), float3(.80, .79, .90), skyPhase);
                float3 light = lerp(float3(.99, .86, .79), float3(.99, .93, .79), lightPhase);

                float horizon = smoothstep(.05, 1.12, uv.y + .12 * (uv.x - .5));
                float3 col = lerp(float3(.98, .95, .86), sky, horizon);
                float2 center = float2(.24 + .24 * sin(t), .36 + .10 * cos(t));
                float2 distanceToLight = (uv - center) * float2(.90, 1.28);
                float glow = 1.0 - smoothstep(.02, .82, dot(distanceToLight, distanceToLight));
                col = lerp(col, light, .72 * glow);
                #ifndef UNITY_COLORSPACE_GAMMA
                col=GammaToLinearSpace(col);
                #endif
                return fixed4(col,i.color.a);
            }
            ENDCG
        }
    }
}