Shader "Hidden/AvatarTransmute/TextureReadback"
{
    Properties { _MainTex("Texture", 2D) = "white" {} _NormalMap("Normal", Float) = 0 }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float _NormalMap;
            fixed4 frag(v2f_img i):SV_Target
            {
                fixed4 c=tex2D(_MainTex,i.uv);
                if(_NormalMap>0.5) return fixed4(UnpackNormal(c)*0.5+0.5,1);
                return c;
            }
            ENDCG
        }
    }
}
