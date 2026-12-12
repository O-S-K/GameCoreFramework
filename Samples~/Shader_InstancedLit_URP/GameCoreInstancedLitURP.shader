// GameCore/InstancedLit URP
// Universal Render Pipeline counterpart of GameCore/InstancedLit: simple lit + rim shader whose colour and emission
// are GPU-instanced properties, so thousands of pooled entities tinted through a MaterialPropertyBlock
// (PooledEntityBase.SetTint) still draw in a handful of instanced batches.
//
// _BaseColor and _EmissionColor live in the instancing buffer instead of UnityPerMaterial. That makes the shader
// deliberately NOT SRP Batcher compatible, which is what lets URP fall back to GPU instancing for it.
// Tick "Enable GPU Instancing" on the material. There is no ShadowCaster pass: these entities do not cast shadows.
Shader "GameCore/InstancedLit URP"
{
    Properties
    {
        _BaseColor ("Color", Color) = (1,1,1,1)
        [HDR] _EmissionColor ("Emission", Color) = (0,0,0,1)
        _RimColor ("Rim Color", Color) = (0.35,0.42,0.55,1)
        _RimPower ("Rim Power", Range(1.0, 6.0)) = 3.0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" }
        LOD 150

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float3 viewDirWS : TEXCOORD1;
                half fogFactor : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(half4, _BaseColor)
                UNITY_DEFINE_INSTANCED_PROP(half4, _EmissionColor)
            UNITY_INSTANCING_BUFFER_END(Props)

            half4 _RimColor;
            half _RimPower;

            Varyings vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);

                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.viewDirWS = GetWorldSpaceViewDir(positionWS);
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                half4 col = UNITY_ACCESS_INSTANCED_PROP(Props, _BaseColor);
                half4 emis = UNITY_ACCESS_INSTANCED_PROP(Props, _EmissionColor);

                half3 n = normalize(input.normalWS);
                Light mainLight = GetMainLight();
                half ndotl = saturate(dot(n, mainLight.direction) * 0.65h + 0.35h); // wrapped diffuse, same look as the Built-in version
                half3 ambient = SampleSH(n) * 0.9h;
                half3 direct = mainLight.color * ndotl;

                half rim = pow(1.0h - saturate(dot(n, normalize(input.viewDirWS))), _RimPower) * 0.35h;
                half3 rgb = col.rgb * (ambient + direct) + emis.rgb + _RimColor.rgb * rim;
                rgb = MixFog(rgb, input.fogFactor);
                return half4(rgb, col.a);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }

            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }
    }
    Fallback Off
}
