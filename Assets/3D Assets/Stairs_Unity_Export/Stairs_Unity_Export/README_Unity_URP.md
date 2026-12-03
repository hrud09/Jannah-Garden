# Ornate Staircase — Unity URP Mobile-Optimized Asset Package

## Optimization Summary
- **Original Triangle Count:** 133,816 tris (17 meshes, 7 materials, procedural shaders, unnormalized UVs)
- **Optimized Triangle Count:** **6,062 tris** (**95.47% reduction**, single combined mesh `SM_OrnateStairs`)
  - Stairs & Handrails: 3,826 tris (baked high-to-low bevel normals + AO)
  - Top Marble Columns & Gold Onion Domes (×2): 1,240 tris (down from 37,376 tris, clean 20-sided lathes sharing UVs)
  - Front Geometric Lanterns (×2): 984 tris (down from 4,736 tris, sharing UVs)
  - Ornate Gold Railing Lattice Panels (×6): **12 tris** (down from 81,072 tris, baked onto 2K double-sided alpha-cutout cards with 3D beveled normal & AO maps and 40px edge dilation)
- **Collision Mesh:** `SM_OrnateStairs_Collider.fbx` — **116 tris** smooth stair ramp + handrail barrier walls for jitter-free `CharacterController` / `NavMesh` traversal
- **Draw Calls:** **3 materials** (`M_Stair_Opaque`, `M_Stair_GoldFiligree_Cutout`, `M_Stair_LanternGlass`)
- **Pivot & Scale:** World origin `(0, 0, 0)` at ground center, scale `(1, 1, 1)`, 2.26m (W) × 2.97m (D) × 2.02m (H)
- **UV Channels:**
  - `UV0 (UVMap)`: Shared/mirrored hero PBR atlas UVs
  - `UV1 (UVMap_Lightmap)`: 100% non-overlapping Lightmap UVs for Unity Progressive Lightmapper

---

## Quick One-Click Setup in Unity URP
1. Drag the entire `Stairs_Unity_Export` folder into your Unity project's `Assets/` folder.
2. In the Unity top menu, click: **`Tools → Ornate Stairs → Setup URP Materials & Prefab`**.
3. Drop the generated **`PF_OrnateStairs.prefab`** into your scene!

---

## Manual URP Material Wiring Reference
If you prefer setting up materials manually instead of running the Editor script:

### FBX Import Settings (`SM_OrnateStairs.fbx`)
- **Normals:** `Import`
- **Tangents:** `Import` (MikkTSpace tangents exported from Blender)
- **Generate Lightmap UVs:** `Off` (already included in `UV1`)

### Texture Import Settings
- `*_Normal.png` → **Texture Type:** `Normal map` (OpenGL `+Y`, Unity native)
- `*_MetallicSmoothness.png` & `*_AO.png` → **sRGB (Color Texture):** `Unchecked`
- `*_AlbedoAlpha.png` → **sRGB:** `Checked`, **Alpha Is Transparency:** `Checked`

### URP/Lit Materials
| Material | Surface Type | Render Face | Base Map | Metallic Map (`Metallic=1`, `Smoothness=1`, Source: `Metallic Alpha`) | Normal Map | Occlusion Map |
|---|---|---|---|---|---|---|
| `M_Stair_Opaque` | Opaque | Front | `T_Stair_Opaque_Albedo.png` | `T_Stair_Opaque_MetallicSmoothness.png` | `T_Stair_Opaque_Normal.png` | `T_Stair_Opaque_AO.png` (`0.75`) |
| `M_Stair_GoldFiligree_Cutout` | Opaque + **Alpha Clip (`0.45`)** | **Both** | `T_Stair_Cutout_AlbedoAlpha.png` | `T_Stair_Cutout_MetallicSmoothness.png` | `T_Stair_Cutout_Normal.png` | `T_Stair_Cutout_AO.png` (`0.65`) |
| `M_Stair_LanternGlass` | **Transparent** (Alpha) | **Both** | `T_Stair_Glass_AlbedoAlpha.png` | `T_Stair_Glass_MetallicSmoothness.png` | `T_Stair_Glass_Normal.png` | — |
