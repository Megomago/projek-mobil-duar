Shader "Hidden/C4/C4OutlineComposite"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "C4OutlineComposite"

            ZWrite Off
            ZTest Always
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float4 _OutlineColor;
            float _OutlineWidthPixels;
            float4 _C4OutlineTexelSize;

            half SampleMask(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, uv).a;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 uv = input.texcoord.xy;
                float2 offset = _C4OutlineTexelSize.xy * max(1.0, _OutlineWidthPixels);

                half center = SampleMask(uv);
                half ring = 0.0;

                ring = max(ring, SampleMask(uv + float2(offset.x, 0.0)));
                ring = max(ring, SampleMask(uv - float2(offset.x, 0.0)));
                ring = max(ring, SampleMask(uv + float2(0.0, offset.y)));
                ring = max(ring, SampleMask(uv - float2(0.0, offset.y)));
                ring = max(ring, SampleMask(uv + float2(offset.x, offset.y)));
                ring = max(ring, SampleMask(uv + float2(-offset.x, offset.y)));
                ring = max(ring, SampleMask(uv + float2(offset.x, -offset.y)));
                ring = max(ring, SampleMask(uv + float2(-offset.x, -offset.y)));

                // Gambar cuma di luar silhouette objek, biar bagian dalam objek tetap bersih.
                half edge = step(center, 0.5) * step(0.5, ring);

                return half4(_OutlineColor.rgb, _OutlineColor.a * edge);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
