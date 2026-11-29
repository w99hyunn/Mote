Shader "Hidden/Mote/Planet Travel Blur"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
        float _TravelRadius;
        half4 Filter(Varyings input, float2 axis)
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 stepUV = axis * _TravelRadius / 6.0;
            half4 color = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord) * 0.159674;
            const half weights[6] = { 0.14739, 0.11588, 0.07772, 0.04440, 0.02164, 0.00898 };
            [unroll] for (int i = 1; i <= 6; i++)
            {
                float2 offset = stepUV * i;
                color += weights[i-1] * (SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord + offset)
                    + SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord - offset));
            }
            return color / 0.991694;
        }
        half4 Horizontal(Varyings input) : SV_Target { return Filter(input, float2(1, 0)); }
        half4 Vertical(Varyings input) : SV_Target { return Filter(input, float2(0, _ScreenParams.x / _ScreenParams.y)); }
        ENDHLSL
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Horizontal
            ENDHLSL
        }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Vertical
            ENDHLSL
        }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Crossfade
            float _DepartureOpacity;
            half4 Crossfade(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                return half4(SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord).rgb, _DepartureOpacity);
            }
            ENDHLSL
        }
    }
}