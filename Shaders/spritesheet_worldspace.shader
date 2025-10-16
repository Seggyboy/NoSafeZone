FEATURES
{
    #include "common/features.hlsl"
    Feature( F_ALPHA_TEST, 0..1, "Alpha Test" );
    Feature( F_TRANSLUCENT, 0..1, "Translucent" );
}

MODES
{
    Forward();
    Depth();
}

COMMON
{
    #include "common/shared.hlsl"
}

struct VertexInput
{
    #include "common/vertexinput.hlsl"
};

struct PixelInput
{
    #include "common/pixelinput.hlsl"
    float2 vSpriteUv : TEXCOORD14;
};

VS
{
    #include "common/vertex.hlsl"
    
    // Frame info passed from material
    float4 g_vFrameInfo < Default4( 13, 8, 0, 104 ); >; // x: columns, y: rows, z: currentFrame, w: totalFrames
    
    PixelInput MainVs( VertexInput i )
    {
        PixelInput o = ProcessVertex( i );
        
        // Billboard effect - make quad face camera
        float3 worldPos = o.vPositionWs.xyz;
        float3 cameraPos = g_vCameraPositionWs.xyz;
        float3 toCamera = normalize(cameraPos - worldPos);
        
        // Create billboard matrix
        float3 up = float3(0, 0, 1);
        float3 right = normalize(cross(toCamera, up));
        up = cross(right, toCamera);
        
        // Transform vertex position to face camera
        float3 localPos = i.vPositionOs.xyz;
        float3 billboardPos = worldPos + right * localPos.x + up * localPos.y;
        o.vPositionWs.xyz = billboardPos;
        
        // Calculate UV coordinates for the current frame
        float columns = g_vFrameInfo.x;
        float rows = g_vFrameInfo.y;
        float currentFrame = g_vFrameInfo.z;

        float frameWidth = 1.0 / columns;
        float frameHeight = 1.0 / rows;

        int column = int(currentFrame) % int(columns);
        int row = int(currentFrame) / int(columns);

        // Offset the UV coordinates to the correct frame
        o.vSpriteUv.x = o.vTextureCoords.x * frameWidth + column * frameWidth;
        o.vSpriteUv.y = (1.0 - o.vTextureCoords.y) * frameHeight + row * frameHeight;
        
        return FinalizeVertex( o );
    }
}

PS
{
    #include "common/pixel.hlsl"
    
    float4 g_vTint < Default4( 1, 1, 1, 1 ); >;
    float4 g_vFrameInfo < Default4( 13, 8, 0, 104 ); >; // x: columns, y: rows, z: currentFrame, w: totalFrames
    float g_flBaseLighting < Default( 0.2 ); >; // Base/indirect lighting amount

    float4 MainPs( PixelInput i ) : SV_Target0
    {
        Material m = Material::From( i );
        
        // Sample the spritesheet texture using our calculated UV coordinates
        float4 spriteColor = Tex2DS( g_tColor, TextureFiltering, i.vSpriteUv );
        
        // Apply tint first
        spriteColor *= g_vTint;
        
        // Discard pixels with zero alpha
        if (spriteColor.a == 0.0)
        {
            discard;
        }
        
        // Set the material properties for proper lighting
        m.Albedo = spriteColor.rgb;
        m.Opacity = spriteColor.a;
        m.Normal = float3(0, 0, 1); // Flat normal for sprites
        m.Roughness = 1.0; // Full roughness for pixel art
        m.Metalness = 0.0; // Not metallic
        
        // Get lighting brightness only, ignore light color
        float4 litColor = ShadingModelStandard::Shade( i, m );
        float brightness = dot(litColor.rgb, float3(0.299, 0.587, 0.114));
        
        // Add base lighting to prevent complete darkness
        float finalBrightness = max(brightness, g_flBaseLighting);
        
        // Apply brightness to original sprite color
        return float4(spriteColor.rgb * finalBrightness, spriteColor.a);
    }
}