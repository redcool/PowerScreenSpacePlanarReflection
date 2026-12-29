Shader "Unlit/ShowReflectionTexture"
{
    Properties
    {
        _Smoothness("_Smoothness",range(0,1)) = 0.85
        _IBL("ibl",cube) = ""{}
        _ReflectionIntensity("_ReflectionIntensity",range(0,2)) = 1
        _FresnelWeight("_FresnelWeight",range(0,1)) = 0
        _FresnelPower("_FresnelPower",range(0.5,8)) = 3
        _NormalMap("_NormalMap (Optional Distortion)",2D) = "bump"{}
        _NormalDistortion("_NormalDistortion",range(0,0.1)) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "queue"="geometry+100"}
        LOD 100

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float3 normal : NORMAL;
                float4 tangent : TANGENT;
            };

            struct v2f
            {
                float2 uv : TEXCOORD0;
                float4 vertex : SV_POSITION;
                float3 normal : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                float3 tangent : TEXCOORD3;
                float3 binormal : TEXCOORD4;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _ReflectionTexture;
            sampler2D _NormalMap;
            float4 _NormalMap_ST;

            float4 _ScaledScreenParams;
            float _Smoothness;
            float _ReflectionIntensity;
            float _FresnelWeight;
            float _FresnelPower;
            float _NormalDistortion;
            
            samplerCUBE _IBL;
            float4 _IBL_HDR;

            v2f vert (appdata v)
            {
                v2f o = (v2f)0;
                o.vertex = UnityObjectToClipPos(v.vertex);
                float3 n = UnityObjectToWorldNormal(v.normal);
                float3 t = UnityObjectToWorldDir(v.tangent.xyz);
                float3 b = cross(n, t) * v.tangent.w;
                float3 worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.worldPos = worldPos;
                o.normal = n;
                o.tangent = t;
                o.binormal = b;
                o.uv = TRANSFORM_TEX(v.uv, _NormalMap);

                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float2 suv = i.vertex.xy / _ScaledScreenParams.xy;
                float3 n = normalize(i.normal);

                if (_NormalDistortion > 0.0001)
                {
                    float3 tn = UnpackNormal(tex2D(_NormalMap, i.uv));
                    // Perturb reflection UV using tangent-space normal XY (works on floor, ceiling, walls)
                    suv = saturate(suv + tn.xy * _NormalDistortion);
                    n = normalize(tn.x * normalize(i.tangent) + tn.y * normalize(i.binormal) + tn.z * n);
                }

                float4 sspr = tex2D(_ReflectionTexture, suv);

                float r = 1.0 - _Smoothness;
                float lod = (1.7 - 0.7 * r) * 6.0 * r;
                float3 viewDir = normalize(_WorldSpaceCameraPos - i.worldPos);
                float3 reflectDir = reflect(-viewDir, n);
                float3 cubeCol = DecodeHDR(texCUBElod(_IBL, float4(reflectDir, lod)), _IBL_HDR);

                float nv = saturate(dot(n, viewDir));
                float fresnel = lerp(1.0, lerp(0.15, 1.0, pow(1.0 - nv, _FresnelPower)), _FresnelWeight);
                float3 finalCol = lerp(cubeCol, sspr.rgb, saturate(sspr.a)) * (_ReflectionIntensity * fresnel);

                return float4(finalCol, 1.0);
            }
            ENDCG
        }
    }
}
