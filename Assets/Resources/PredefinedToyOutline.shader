Shader "Study/PredefinedToyOutline"
{
    Properties
    {
        [HDR] _Color ("Outline Color", Color) = (0, 3.5, 3.5, 1)
        _Width ("Outline Width (Pixels)", Range(0, 16)) = 2.5
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull Mode", Float) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+10" }

        // Draw separate renderer shells for the halo and the crisp outline. A single
        // SRPDefaultUnlit pass also works with Width = 0 / Cull Back for a surface glow.
        Pass
        {
            Name "ToyOutline"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZTest LEqual
            ZWrite Off
            Cull [_Cull]
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _Width;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                // Generated on a mesh clone: normals averaged at coincident vertices.
                // Keep the source normals intact and fall back when this channel is absent.
                float3 smoothNormalOS : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                float4 positionCS = TransformObjectToHClip(input.positionOS.xyz);
                if (_Width > 0 && positionCS.w > 0.00001)
                {
                    float3 normalOS = dot(input.smoothNormalOS, input.smoothNormalOS) > 0.00001
                        ? input.smoothNormalOS : input.normalOS;
                    float3 normalWS = TransformObjectToWorldNormal(normalOS);
                    float3 normalVS = TransformWorldToViewDir(normalWS);
                    float4 normalCS = mul(UNITY_MATRIX_P, float4(normalVS, 0));

                    // Differentiate the perspective divide so off-centre objects and
                    // asymmetric XR eye projections expand along their own silhouette.
                    float2 normalNDC = normalCS.xy - positionCS.xy / positionCS.w * normalCS.w;
                    float2 screenSize = max(GetScaledScreenParams().xy, float2(1, 1));
                    float2 normalPixels = normalNDC * screenSize;
                    normalPixels *= rsqrt(max(dot(normalPixels, normalPixels), 0.000001));
                    positionCS.xy += normalPixels * (2 * _Width / screenSize) * positionCS.w;
                }

                output.positionCS = positionCS;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                return _Color;
            }
            ENDHLSL
        }
    }
    FallBack Off
}
