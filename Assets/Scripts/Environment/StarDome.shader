Shader "Custom/StarDome"
{
    Properties
    {
        [MainColor] _StarColor ("Star Color", Color) = (1, 1, 1, 1)
        _Opacity ("Opacity", Range(0, 1)) = 1
        _HorizonFade ("Horizon Fade", Range(0.01, 0.6)) = 0.12
        _TwinkleAmount ("Twinkle Amount", Range(0, 1)) = 0.2
        _TwinkleSpeed ("Twinkle Speed", Float) = 1.2
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent-200"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "StarDome"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            BlendOp Add
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 color      : COLOR;
                float2 uv         : TEXCOORD0;
                float2 phase      : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv          : TEXCOORD0;
                float4 color       : COLOR;
                float2 phase       : TEXCOORD1;
                float3 dir         : TEXCOORD2;
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _StarColor;
                float  _Opacity;
                float  _HorizonFade;
                float  _TwinkleAmount;
                float  _TwinkleSpeed;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                OUT.color = IN.color;
                OUT.phase = IN.phase;
                OUT.dir = normalize(IN.positionOS.xyz);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                // Titik bulat lembut + core, biar kelihatan kayak bintang.
                // Falloff halus, ga terlalu agresif biar quad kecil pun tetap nyala.
                float dist = length(IN.uv - 0.5) * 2.0;
                float disc = saturate(1.0 - dist * dist);
                float core = saturate(1.0 - dist * 3.0);
                float shape = saturate(disc + core * 0.5);

                // Fade natural di horizon.
                float horizon = smoothstep(0.0, _HorizonFade, IN.dir.y);

                // Kedipan tipis, tiap bintang fase acak.
                float twinkle = 1.0 + _TwinkleAmount * sin(_Time.y * _TwinkleSpeed + IN.phase.x);
                twinkle = max(0.0, twinkle);

                float intensity = shape * horizon * twinkle * _Opacity;

                // Vertex color: rgb = tint, a = kecerahan per bintang. Additive.
                float3 rgb = _StarColor.rgb * IN.color.rgb * saturate(IN.color.a) * intensity;
                return half4(rgb, intensity);
            }
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
