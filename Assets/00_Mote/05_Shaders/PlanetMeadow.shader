Shader "Mote/Planet Meadow"
{
    Properties
    {
        [HideInInspector] _SrcBlend ("Source blend", Float) = 1
        [HideInInspector] _DstBlend ("Destination blend", Float) = 0
        [HideInInspector] _ZWrite ("Write depth", Float) = 1
        [HideInInspector] _GroundCover ("Feather ground cover", Float) = 0
        _Breeze ("Crown movement", Range(0,1)) = 0
        _DeepWater ("Deep water (sRGB)", Vector) = (.13,.46,.70,1)
        _OpenWater ("Open water (sRGB)", Vector) = (.23,.61,.81,1)
        _Shallows ("Shallows (sRGB)", Vector) = (.36,.67,.67,1)
        _GrassScale ("Grass pigment scale", Vector) = (1,1,1,0)
        [Toggle] _SnowCover ("Snow cover and shore ice", Float) = 0
        _WaterLayout ("Water layout", Float) = 0
        _Shore ("Meadow and lake", Range(0,1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _GrassScale, _DeepWater, _OpenWater, _Shallows;
            float _Breeze, _Shore, _WaterLayout, _GroundCover, _SnowCover;
        CBUFFER_END
        struct Input { float3 pos:POSITION; float3 normal:NORMAL; half4 color:COLOR; float2 shore:TEXCOORD1; half3 shade:TEXCOORD2; };
        float3 MeadowPosition(Input v)
        {
            float wave = sin(_Time.y*1.65 + dot(v.pos,float3(5,2,3)));
            return v.pos + float3(.006,0,.003)*wave*v.color.a*_Breeze;
        }
        ENDHLSL
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            struct Varyings { float4 pos:SV_POSITION; half3 normal:TEXCOORD0; half4 color:COLOR; float3 local:TEXCOORD1; float3 world:TEXCOORD2; float2 surfaceMasks:TEXCOORD3; half3 shade:TEXCOORD4; };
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
                o.surfaceMasks=float2(shore,v.shore.y);
                o.world=TransformObjectToWorld(v.pos);
                o.pos=TransformWorldToHClip(o.world);
                o.normal=TransformObjectToWorldNormal(v.normal);
                o.color=v.color;
                o.shade=v.shade;
                return o;
            }
            half4 Frag(Varyings i):SV_Target
            {
                float4 shadowCoord=TransformWorldToShadowCoord(i.world);
                Light sun=GetMainLight(shadowCoord);
                float light=dot(normalize(i.normal),sun.direction);
                float3 paint=i.color.rgb;
                float3 shadowPigment = dot(i.shade,i.shade) > .0001 ? i.shade : paint*.72;
                float onWater = 0;
                if (_Shore > 0)
                {
                    paint *= _GrassScale.rgb;
                    shadowPigment *= _GrassScale.rgb;
                    float3 direction = normalize(i.local);
                    float shore = i.surfaceMasks.x;
                    float coastWidth = max(.009, .65*fwidth(shore));
                    onWater = _Shore*smoothstep(.35-coastWidth, .35+coastWidth, shore);

                    float grain = Grain(floor(direction*650))-.5;
                    paint += _Shore*grain*.019*saturate(1.-length(fwidth(direction*650)));
                    float depth = smoothstep(.32,.72,shore);
                    float pool = saturate(.52 + .38*sin(5.*direction.x + 3.*direction.z) + .22*direction.y);
                    float3 deepWater = lerp(_DeepWater.rgb,_OpenWater.rgb,pool);
                    float3 lake = lerp(deepWater,_Shallows.rgb,.38*(1.-depth));
                    float3 sparkleUV = direction * 132.;
                    float3 cell = floor(sparkleUV);
                    float sparkle = smoothstep(.975, .997, Grain(cell))
                                  * (1. - smoothstep(.14, .51, length(frac(sparkleUV) - .5)));
                    float footprint = saturate(1. - length(fwidth(sparkleUV)));
                    lake += sparkle * footprint * (.17 + .07 * sin(_Time.y * 1.8 + cell.z));
                    if (_SnowCover > .5)
                    {
                        // Local coordinates keep the snow banks fixed as the planet turns.
                        float drift = dot(direction, float3(3.4, 6.2, 2.1))
                                    + 1.25*sin(dot(direction, float3(-2.6, 1.9, 4.8)));
                        float bank = smoothstep(-.65, .72, sin(drift));
                        float tint = saturate(.28*bank + .48*i.color.g + .24*saturate(.5+.5*light));
                        paint = lerp(float3(.81,.86,.94),float3(.99,.98,.96),tint);
                        shadowPigment = lerp(float3(.60,.69,.82),float3(.80,.85,.91),tint);
                        float iceEdge = .68+.10*sin(drift*2.);
                        float ice = 1.-smoothstep(iceEdge-.08, iceEdge+.08, shore);
                        lake = lerp(lake, _Shallows.rgb, ice*.86);
                        deepWater = lerp(deepWater, _Shallows.rgb, ice*.72);
                    }
                    paint = lerp(paint,lake,onWater);
                    shadowPigment = lerp(shadowPigment,deepWater*float3(.63,.77,.91),onWater);
                }
                // One terminator per surface. Feather by a screen pixel to keep
                // the boundary legible as the planet rotates or zooms out.
                float halfWidth = max(.021, .75 * fwidth(light));
                float litFace = smoothstep(.035-halfWidth, .035+halfWidth, light);
                // Colour can turn gently within each cel, as on painted wood.
                litFace = .085 + .79*litFace + .125*saturate(.55+.67*light);
                // Preserve filtered shadow coverage as the globe turns across shadow texels.
                float sunlit = lerp(sun.shadowAttenuation, 1., GetMainLightShadowFade(i.world));
                // Keep the round globe luminous on its unlit hemisphere.
                // A cast shadow still picks up the local turf shade at noon.
                float form = lerp(litFace, .79+.21*saturate(light*.7+.46), _Shore);
                form = lerp(form, .92+.08*litFace, onWater);
                float cast = lerp(1., sunlit, lerp(1.,smoothstep(.0,.23,light),_Shore));
                float mossWidth = max(.026, .8*fwidth(i.surfaceMasks.y));
                float moss = smoothstep(.5-mossWidth, .5+mossWidth, i.surfaceMasks.y);
                paint = lerp(paint, float3(.66,.77,.31), moss);
                shadowPigment = lerp(shadowPigment, float3(.40,.50,.28), moss);
                float pigmentMix = min(form, cast);
                paint = lerp(shadowPigment, paint, pigmentMix);
                #ifndef UNITY_COLORSPACE_GAMMA
                    paint=SRGBToLinear(paint);
                #endif
                return half4(paint,lerp(1.,i.color.a,_GroundCover));
            }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite [_ZWrite]
            ColorMask R
            HLSLPROGRAM
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            float4 DepthVert(Input v) : SV_POSITION { return TransformObjectToHClip(MeadowPosition(v)); }
            half DepthFrag(float4 position : SV_POSITION) : SV_Target { return position.z; }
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
