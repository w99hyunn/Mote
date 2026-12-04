Shader "Mote/UI/Starsea Sky"
{
    Properties { _Clock ("Travel time", Float) = 0
                 _Fill ("Golden front", Range(0,1)) = 0
                 _Clear ("Reveal front", Range(0,1)) = 0 }
    SubShader {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off ZWrite Off ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float _Clock, _Fill, _Clear;
            struct Varyings { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; fixed4 color:COLOR; };
            Varyings vert(appdata_full v) {
                Varyings o; o.pos=UnityObjectToClipPos(v.vertex); o.uv=v.texcoord.xy; o.color=v.color; return o;
            }
            float3 ink(float3 c) {
                #ifndef UNITY_COLORSPACE_GAMMA
                    return GammaToLinearSpace(c);
                #else
                    return c;
                #endif
            }
            void comet(float2 uv,float aspect,float delay,float lane,float size,float duration,inout float2 marks) {
                float age=_Clock-delay;
                if(age<0.) return;
                float t=fmod(age,1.73)/duration;
                float2 start=float2(-.18+max(lane,0.),-.12+max(-lane,0.)*.84);
                float2 direction=float2(1.17,1.07+.09*lane);
                float2 offset=(uv-start-direction*t)*float2(aspect,1.);
                float2 axis=normalize(direction*float2(aspect,1.));
                float along=dot(offset,axis), crossTrack=abs(dot(offset,float2(-axis.y,axis.x)));
                float lengthTail=.19*size;
                if(along < -lengthTail || along>.021*size || crossTrack>.024*size) return;
                float tail=saturate(-along/lengthTail);
                float plume=exp2(-crossTrack/(size*(.0032-.0022*tail)))*(1.-tail)*(1.-tail)*step(along,0.);
                marks.x=max(marks.x,plume);
                float2 p=offset/(float2(.0126,.0132)*size);
                float lobes=cos(5.*(atan2(p.y,p.x+.00001)+1.37));
                float shape=length(p)-(.85+.13*lobes-.016*(2.*lobes*lobes-1.));
                float feather=clamp(100./(_ScreenParams.y*size),.025,.22);
                marks.y=max(marks.y,1.-smoothstep(-feather,feather,shape));
            }
            fixed4 frag(Varyings i):SV_Target {
                float2 uv=i.uv;
                float diagonal=.40*uv.x+.60*uv.y+.022*sin(7.*uv.x-4.*uv.y);
                float fill=1.-smoothstep(-.08,.08,diagonal-lerp(-.10,1.10,_Fill));
                float remain=smoothstep(-.08,.08,diagonal-lerp(-.10,1.10,_Clear));
                float2 marks=0.; float aspect=_ScreenParams.x/_ScreenParams.y;
                comet(uv,aspect,0.,.07,1.16,.86,marks);
                comet(uv,aspect,.065,-.16,.64,.77,marks);
                comet(uv,aspect,.14,.38,.80,.97,marks);
                comet(uv,aspect,.22,-.42,1.03,.88,marks);
                comet(uv,aspect,.34,.19,.57,.74,marks);
                comet(uv,aspect,.48,-.04,.88,1.01,marks);
                comet(uv,aspect,.68,.49,.50,.83,marks);
                // Shift the original gradient vertically, pinning its top and bottom colors.
                float interior = 4. * uv.y * (1. - uv.y);
                float phase = _Clock * 2.5 + .85 * uv.x;
                float drift = .20 * sin(phase - .85);
                float height = saturate(uv.y + interior * drift);
                float light = .16 + .77 * smoothstep(.12, .88, height) + .11 * sin(4. * uv.x + 3. * height);
                float3 gold = lerp(ink(float3(.99,.77,.35)), ink(float3(1.,.95,.68)), saturate(light));
                float alpha=fill;
                float3 col=gold*fill;
                float trail=marks.x*.76;
                col=lerp(col,ink(float3(1.,.84,.42)),trail);
                alpha=lerp(alpha,1.,trail);
                col=lerp(col,ink(float3(1.,.98,.67)),marks.y);
                alpha=lerp(alpha,1.,marks.y);
                return fixed4(col,alpha)*remain*i.color.a;
            }
            ENDCG
        }
    }
}
