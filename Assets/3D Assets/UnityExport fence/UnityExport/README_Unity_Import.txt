Islamic Girih Metal Fence — Unity Export Guide
==============================================

1. INCLUDED ASSETS (UnityExport/)
   - SM_IslamicFence_Section.fbx   (1.50 m modular post + panel: LOD0, LOD1, LOD2)
   - SM_IslamicFence_EndPost.fbx   (Standalone closing post + finial cap: LOD0, LOD1)
   - SM_IslamicFence_PanelOnly.fbx (Center-pivoted 1.44 m panel: LOD0, LOD1)
   - Textures/
       T_IslamicFence_Albedo.png                      (2048x2048, sRGB)
       T_IslamicFence_Normal.png                      (2048x2048, Non-Color / Normal Map, OpenGL +Y)
       T_IslamicFence_MetallicSmoothness.png          (2048x2048, Non-Color RGBA: R=Metallic, A=Smoothness)
       T_IslamicFence_AO.png                          (2048x2048, Non-Color)
       T_IslamicFence_LODCard_AlbedoAlpha.png         (1024x1024, sRGB RGBA: Cutout Alpha in A)
       T_IslamicFence_LODCard_Normal.png              (1024x1024, Non-Color / Normal Map, OpenGL +Y)
       T_IslamicFence_LODCard_MetallicSmoothness.png  (1024x1024, Non-Color RGBA: R=Metallic, A=Smoothness)

2. DIMENSIONS & SNAP / COLLIDER SETUP
   - Modular Fence Pitch: 1.50 m along +X (place sections at X = 0.0, 1.5, 3.0, ..., cap with EndPost at final X)
   - Total Height: 1.032 m (to finial cap tip); top handrail at 0.950 m; ground contact at Y = 0.0
   - Recommended Unity Collider on SM_IslamicFence_Section prefab:
       Single BoxCollider: Center = (0.75, 0.50, 0.00), Size = (1.50, 1.00, 0.08)

3. UNITY IMPORT & LODGROUP
   - Scale Factor: 1.0 (1 Blender unit = 1 Unity meter; transforms already baked to +Y up, -Z forward).
   - Because meshes end with _LOD0, _LOD1, _LOD2, Unity automatically generates an LODGroup component on import!
   - Recommended LOD thresholds: LOD0 (100%-30%), LOD1 (30%-12%), LOD2 (12%-2%), Culled (<2%).

4. UNITY TEXTURE & MATERIAL SETUP (Built-in Standard / URP Lit)
   - Texture Import Settings:
       * T_IslamicFence_Normal & T_IslamicFence_LODCard_Normal: Texture Type = Normal map (sRGB OFF)
       * T_IslamicFence_MetallicSmoothness & LODCard_MetallicSmoothness: sRGB (Color Texture) = UNCHECKED
       * T_IslamicFence_AO: sRGB = UNCHECKED
       * T_IslamicFence_LODCard_AlbedoAlpha: Alpha Is Transparency = CHECKED
   - Material 1: M_IslamicFence (Opaque, Standard / URP Lit)
       * Base Map / Albedo -> T_IslamicFence_Albedo
       * Metallic Map -> T_IslamicFence_MetallicSmoothness (Smoothness Source: Metallic Alpha)
       * Normal Map -> T_IslamicFence_Normal
       * Occlusion -> T_IslamicFence_AO
   - Material 2: M_IslamicFence_LODCard (used on LOD1 & LOD2 lattice quads)
       * Built-in Standard: Rendering Mode = Cutout, Alpha Cutoff = 0.5
       * URP Lit: Surface Type = Opaque, Alpha Clipping = ON, Threshold = 0.5
       * Base Map / Albedo -> T_IslamicFence_LODCard_AlbedoAlpha
       * Metallic Map -> T_IslamicFence_LODCard_MetallicSmoothness
       * Normal Map -> T_IslamicFence_LODCard_Normal
       (Uses back-to-back quads so standard single-sided culling works without Cull Off.)
