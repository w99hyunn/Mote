Shader "Mote/UI/Frosted Dock"
{
    Properties
    {
        [PerRendererData] _MainTex ("Rail sprite", 2D) = "white" {}
        _RailTint ("Rail tint", Color) = (1,1,1,1)
        _Ink ("Rail opacity", Range(0,1)) = 0.62
        _Radius ("Blur radius at 1080px", Range(0,140)) = 16
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" "CanUseSpriteAtlas"="True" }
        Cull Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            half _Ink;
            half4 _RailTint;
            float _Radius;
            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                half4 rail = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv) * i.color;
                float2 uv = i.positionCS.xy / _ScreenParams.xy;
                #if UNITY_UV_STARTS_AT_TOP
                    uv.y = 1.0 - uv.y;
                #endif
                float2 stepUV = _Radius * (_ScreenParams.x / 1080.0) / _ScreenParams.xy;
                half3 blur = SampleSceneColor(uv) * 4;
                const float2 offsets[4] = { float2(1,0),float2(0,1),float2(.707,.707),float2(.707,-.707) };
                [unroll] for (int k=0;k<4;k++)
                {
                    float2 offset = offsets[k] * stepUV;
                    blur += 2 * (SampleSceneColor(uv + offset * .55) + SampleSceneColor(uv - offset * .55));
                    blur += SampleSceneColor(uv + offset) + SampleSceneColor(uv - offset);
                }
                half grain = dot(rail.rgb, half3(.21,.72,.07));
                half3 paper = _RailTint.rgb * (.92 + .30 * grain);
                return half4(lerp(blur / 28, paper, _Ink), rail.a);
            }
            ENDHLSL
        }
    }
}