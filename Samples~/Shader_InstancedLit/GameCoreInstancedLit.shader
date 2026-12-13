Shader "GameCore/InstancedLit"
{
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _EmissionColor ("Emission", Color) = (0,0,0,1)
        _RimColor ("Rim Color", Color) = (0.35,0.42,0.55,1)
        _RimPower ("Rim Power", Range(1.0, 6.0)) = 3.0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        LOD 150

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "UnityLightingCommon.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldNormal : TEXCOORD0;
                float3 viewDir : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(fixed4, _Color)
                UNITY_DEFINE_INSTANCED_PROP(fixed4, _EmissionColor)
            UNITY_INSTANCING_BUFFER_END(Props)

            fixed4 _RimColor;
            half _RimPower;

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                float3 worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.viewDir = normalize(_WorldSpaceCameraPos.xyz - worldPos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                fixed4 col = UNITY_ACCESS_INSTANCED_PROP(Props, _Color);
                fixed4 emis = UNITY_ACCESS_INSTANCED_PROP(Props, _EmissionColor);

                float3 n = normalize(i.worldNormal);
                float3 l = normalize(_WorldSpaceLightPos0.xyz);
                half ndotl = saturate(dot(n, l) * 0.65h + 0.35h);
                half3 ambient = UNITY_LIGHTMODEL_AMBIENT.rgb * 0.9h;
                half3 direct = _LightColor0.rgb * ndotl;

                half rim = pow(1.0h - saturate(dot(n, normalize(i.viewDir))), _RimPower) * 0.35h;
                fixed3 rgb = col.rgb * (ambient + direct) + emis.rgb + _RimColor.rgb * rim;
                return fixed4(rgb, col.a);
            }
            ENDCG
        }
    }
    Fallback "Diffuse"
}
