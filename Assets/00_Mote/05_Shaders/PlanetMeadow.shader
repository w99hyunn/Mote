Shader "Mote/Planet Meadow"
{
    Properties
    {
        _Breeze ("Crown movement", Range(0,1)) = 0
        _WaterLayout ("Water layout", Float) = 0
        _Shore ("Meadow and lake", Range(0,1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float _Breeze, _Shore, _WaterLayout;
        CBUFFER_END
        struct Input { float3 pos:POSITION; float3 normal:NORMAL; half4 color:COLOR; float2 shore:TEXCOORD1; };
        float3 MeadowPosition(Input v)
        {
            float wave = sin(_Time.y*1.65 + dot(v.pos,float3(5,2,3)));
            return v.pos + float3(.006,0,.003)*wave*v.color.a*_Breeze;
        }
        ENDHLSL
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            struct Varyings { float4 pos:SV_POSITION; half3 normal:TEXCOORD0; half4 color:COLOR; float3 local:TEXCOORD1; float3 world:TEXCOORD2; half shore:TEXCOORD3; };
            float ShoreMask(float3 direction, float bakedShore)
            {
                float shore = bakedShore;
                if (_WaterLayout > .5)
                {
                    float3 n = direction;
                    float edge;
                    if (_WaterLayout < 1.5)
                    {
                        float3 bend = n + .055 * sin(5.0 * n.yzx + 2.0 * n.zxy);
                        float a = .41 - length((bend - normalize(float3(-.36,.13,-.92))) * float3(.88,1.15,1));
                        float b = .28 - length((bend - normalize(float3(.44,-.19,-.88))) * float3(.94,1.12,1));
                        float c = .34 - length(bend - normalize(float3(.06,.36,.94)));
                        edge = max(a, max(b,c));
                    }
                    else
                    {
                        float channel = n.y + .22*sin(3.8*n.x + 1.4*n.z) + .12*cos(4.6*n.z - 1.7*n.x);
                        float width = .115 + .05*sin(2.6*n.x - 1.9*n.z);
                        edge = width - abs(channel);
                    }
                    shore = smoothstep(-.018,.052,edge);

                }
                return shore;
            }
            float Grain(float3 p)
            {
                p = frac(p * .1031);
                p += dot(p, p.yzx + 33.33);
                return frac((p.x+p.y)*p.z);
            }
            Varyings Vert(Input v)
            {
                Varyings o;
                v.pos = MeadowPosition(v);
                float shore = ShoreMask(normalize(v.pos), v.shore.x);
                o.local=v.pos;
                o.shore=shore;
                o.world=TransformObjectToWorld(v.pos);
                o.pos=TransformWorldToHClip(o.world);
                o.normal=TransformObjectToWorldNormal(v.normal);
                o.color=v.color;
                return o;
            }
            half4 Frag(Varyings i):SV_Target
            {
                float4 shadowCoord=TransformWorldToShadowCoord(i.world);
                Light sun=GetMainLight(shadowCoord);
                float light=dot(normalize(i.normal),sun.direction);
                float3 paint=i.color.rgb;
                float3 p=i.local;
                float3 direction = normalize(p);
                float pigment = smoothstep(-.65,.78, dot(direction,float3(.32,.82,-.43)) + .35 * direction.x * direction.z);
                float shore = i.shore;
                float water=smoothstep(.24,.61,shore);
                float field = .5 + .5*sin(3.7*direction.x + 2.2*direction.z + 1.8*sin(direction.y*3.1));
                float3 grass = lerp(float3(.49,.72,.40),float3(.78,.88,.39), saturate(.48*field+.32*pigment+.2*sin(7.*direction.z+4.*direction.y+2.*sin(4.*direction.x))));
                float grain = Grain(floor(direction*650))-.5;
                grass += grain*.019 * saturate(1. - length(fwidth(direction*650)));
                float3 shallows = float3(.43,.76,.60);
                float3 lake = lerp(shallows,float3(.24,.57,.79),smoothstep(.38,.92,shore));
                float3 cell = floor(direction*132);
                float sparkle = smoothstep(.975,.997,Grain(cell)) * (1.-smoothstep(.14,.51,length(frac(direction*132)-.5)));
                lake += .032*(1.-smoothstep(.55,1.,shore))*float3(.30,1.,.81);
                lake += sparkle * saturate(1. - length(fwidth(direction*132))) * (.11+.06*sin(_Time.y*1.8+cell.z));
                paint = lerp(paint,lerp(grass,lake,water),_Shore);
                float wrap = smoothstep(-.52,.83,light);
                float3 tint = lerp(float3(.68,.74,.83),float3(1.045,1.035,.96),wrap);
                if (_Shore > .5)
                {
                    float groundLight = smoothstep(-.75,1.,light);
                    tint = lerp(float3(.68,.78,.79),float3(1.07,1.045,.96),groundLight);
                }
                float shadow = lerp(sun.shadowAttenuation, 1., GetMainLightShadowFade(i.world));
                paint=saturate(paint*tint*lerp(lerp(float3(.72,.77,.86),float3(.74,.80,.83),_Shore),float3(1,1,1),shadow));
                #ifndef UNITY_COLORSPACE_GAMMA
                    paint=SRGBToLinear(paint);
                #endif
                return half4(paint,1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On
            ColorMask 0
            HLSLPROGRAM
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            float3 _LightDirection, _LightPosition;
            float4 ShadowVert(Input v) : SV_POSITION
            {
                float3 world = TransformObjectToWorld(MeadowPosition(v));
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float3 direction = normalize(_LightPosition-world);
                #else
                    float3 direction = _LightDirection;
                #endif
                return ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(world, TransformObjectToWorldNormal(v.normal), direction)));
            }
            half4 ShadowFrag() : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
