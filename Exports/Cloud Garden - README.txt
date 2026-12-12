CLOUD GARDEN - handover package
===============================

File: Cloud Garden.unitypackage (260 assets, ~49 MB)
Full file list: "Cloud Garden - contents.txt"

Built with Unity 6000.3.29f1, URP 17.3.0, Shader Graph 17.3.0, Linear colour space.


HOW TO IMPORT
-------------
Assets > Import Package > Custom Package... > Cloud Garden.unitypackage
Then open Assets/Scenes/Cloud Garden.unity.

The package keeps the original GUIDs. If your project already contains the same
asset packs (Stylized Nature Bundle, Idyllic Fantasy Nature, OmniShade, the
Azure Mosaic Bench), the importer matches them instead of duplicating them.
If you have locally MODIFIED any of those pack files, untick them in the import
dialog so your versions are not overwritten. Nothing in those packs was changed
for this scene; every recoloured material is a new asset under Assets/Art/Cloud Garden.


WHAT IS IN IT
-------------
Assets/Scenes/Cloud Garden.unity        the scene
Assets/Art/Cloud Garden/                generated meshes, materials, textures, prefabs,
                                        post-processing profile (CG_PostProfile)
Assets/Shaders/Environment/             Cloud Solid (clouds), Heavenly Sky, Sky Waterfall,
                                        Light Shaft, Sky Particle, Volumetric Cloud Bank
Assets/Shaders/SNB_Nature_URP.shader    tree/bush shader
Assets/Scripts/Environment/             CloudBank.cs (wisps), Butterflies.cs
Assets/Editor/CloudGardenBuilder.cs     the generator (see warning below)
Assets/Editor/CloudBankTools.cs         helper used by the generator
+ the tree, bush, flower, vine and bench assets the scene uses


PROJECT SETTINGS THE LOOK DEPENDS ON
------------------------------------
- URP with post-processing enabled on the renderer and on the camera
  (the scene camera already has "Post Processing" ticked). Without it you lose
  Neutral tonemapping and the scene looks too bright and washed out.
- Linear colour space.
- Main-light shadows on (the bridges and trees cast onto the clouds).


MERGING INTO ANOTHER SCENE
--------------------------
The objects can be copied across (roots: Lighting, Main Camera, Cloud Islands,
Cloud Sea, Wisps, Light Shafts, Atmosphere, Butterflies), but the following are
per-scene Lighting settings and do NOT travel with copied objects. Set them in
Window > Rendering > Lighting > Environment of the target scene:

  Skybox material     Assets/Art/Cloud Garden/Materials/CG_Sky.mat
  Sun source          Lighting/Sun
  Ambient             Gradient (Trilight)
                        Sky     (0.55, 0.68, 0.92)
                        Equator (0.72, 0.78, 0.88)
                        Ground  (0.66, 0.70, 0.82)
  Fog                 On, Linear, colour (0.70, 0.80, 0.93), start 140, end 950

The cloud shader uses the fog colour for its soft edges, so the fog colour matters
even where fog distance doesn't.


WARNING: THE GENERATOR
----------------------
Tools > Environment > Cloud Garden > Rebuild Scene regenerates everything from code.
It DELETES every root object in Assets/Scenes/Cloud Garden.unity and rewrites the
assets in Assets/Art/Cloud Garden. Do not run it on a scene you have hand-edited.
It is included only so the look can be re-tuned at the source later (takes ~25 s).
If you don't need it, you can delete Assets/Editor/CloudGardenBuilder.cs after import;
the scene does not depend on it.


NOTES
-----
- The cloud islands, bridges and sea are static meshes with MeshColliders
  (rope bridges: deck plus waist-high side walls), so they are walkable as-is.
- The scene is not in Build Settings; add it if it should ship.
- Approx. 1,170 renderers (mostly small plants, SRP-batched), ~160k cloud triangles.
