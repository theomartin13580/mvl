// Heat shimmer above the lava, like a mirage: the image wobbles with waves rising upward, strong right above the lava
// surface and fading out with the height. Lava areas are given in world space (see HeatHaze.cs).
Shader "Hidden/MvLO/HeatHaze"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off ZTest Always Blend Off Cull Off

        Pass
        {
            Name "HeatHaze"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float _HeatStrength;     // offset amplitude, in screen fraction
            float4 _HeatView;        // camera center x, y, half width, half height (world units)
            float4 _HeatLavas[8];    // per lava area: min x, max x, surface y (world)
            float _HeatLavaCount;
            float _HeatFalloff;      // height (world units) over which the shimmer fades out
            float _HeatWrap;         // level width on looping levels, 0 otherwise

            float LavaMask(float2 world)
            {
                float mask = 0;
                int count = (int) _HeatLavaCount;
                for (int i = 0; i < 8; i++)
                {
                    if (i >= count) break;
                    float4 lava = _HeatLavas[i];
                    float center = (lava.x + lava.y) * 0.5;
                    float dx = world.x - center;
                    if (_HeatWrap > 0)
                    {
                        dx -= round(dx / _HeatWrap) * _HeatWrap; // nearest copy of the lava on looping levels
                    }
                    // Outside the lava sideways: fades over 1 unit
                    float side = saturate(1.0 - (abs(dx) - (lava.y - lava.x) * 0.5));
                    // Above the surface: fades with the height. Just below it: full (the lava itself shimmers a bit)
                    float h = world.y - lava.z;
                    float vertical = h > 0 ? exp(-h / _HeatFalloff) : saturate(1.0 + h);
                    mask = max(mask, side * vertical);
                }
                return mask;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                float t = _Time.y;
                float2 world = _HeatView.xy + (uv - 0.5) * 2.0 * _HeatView.zw;

                float mask = LavaMask(world);
                if (mask < 0.003)
                {
                    return SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
                }

                // Two wave sets rising upward, in world space (they don't slide when the camera moves)
                float phase1 = world.y * 6.5 - t * 4.0 + sin(world.x * 2.1 + t * 1.3) * 1.8;
                float phase2 = world.y * 3.8 - t * 2.6 + sin(world.x * 3.4 - t * 0.9) * 2.4;
                float2 offset;
                offset.x = (sin(phase1) * 0.6 + sin(phase2) * 0.4) * _HeatStrength * mask;
                offset.y = cos(phase1 * 0.5) * _HeatStrength * 0.35 * mask;

                return SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv + offset);
            }
            ENDHLSL
        }
    }
}
