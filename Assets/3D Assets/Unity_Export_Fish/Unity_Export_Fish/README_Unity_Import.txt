POND FISH - Unity import notes (mobile)
=======================================

Files
-----
Goldfish.fbx          skinned mesh + skeleton (59 bones) + 1 swim clip
Clownfish.fbx         skinned mesh + skeleton (18 bones) + 1 swim clip
Blue_Tang.fbx         skinned mesh + skeleton (18 bones) + 1 swim clip
Moorish_Idol.fbx      skinned mesh + skeleton (19 bones) + 1 swim clip
Yellow_Tang.fbx       skinned mesh + skeleton (18 bones) + 1 swim clip
Textures/
  Goldfish BaseColor.png     512x512   (Goldfish)
  Tropical Fish Atlas.png    1024x1024 (shared by Clownfish, Blue Tang, Moorish Idol, Yellow Tang -
                                        one material for all four)

Models (each one mesh, one material, max 4 bone influences per vertex):
  Goldfish       3,439 tris   ~0.7 m long
  Clownfish        536 tris   ~0.3 m long
  Blue Tang        512 tris   ~0.43 m long
  Moorish Idol     468 tris   ~0.5 m long
  Yellow Tang      448 tris   ~0.42 m long
Facing: +Z in Unity (forward), upright, pivot at the centre of the fish. Real scale (metres).
(Optimized from the Sketchfab sources: goldfish was 15.9k tris + three 4096 maps; the tropical
fish came out of one 10-fish school rig and were split into single fish.)

Animation clips (24 fps, all loop seamlessly, all "in place" - the fish swims on the spot)
-------------------------------------------------------------------------------------------
Goldfish       frames 1-250  (10.4 s)  body + tail swim, fins
Tropical fish  frames 0-983  (41 s)    tail/fin swim with natural body bends (each species)
Move the fish around with a script (suggested speed 0.4-0.9 m/s, turn slowly, ~70-90 deg/s).
Start each fish's clip at a random time so they don't swim in sync
(animator.Play(0, 0, Random.value)).

Recommended import settings
---------------------------
Model tab
  - Scale Factor 1, Convert Units ON
  - Bake Axis Conversion ON
  - Read/Write Enabled OFF (saves memory on mobile)
  - Mesh Compression: Medium
  - Import BlendShapes / Cameras / Lights OFF
Rig tab
  - Animation Type: Generic
  - Avatar Definition: Create From This Model
  - Skin Weights: Standard (4 bones). 2 bones on the Skinned Mesh Renderer also looks fine.
  - Optimize Game Objects: ON (strips the bone transforms from the hierarchy -> cheaper on mobile)
Animation tab
  - Loop Time ON, Loop Pose OFF (the clips already loop exactly)
  - Anim. Compression: Optimal
Materials tab
  - Material Creation Mode: None, then make 2 materials yourself:
      Goldfish      -> Goldfish BaseColor.png
      Tropical Fish -> Tropical Fish Atlas.png (use it on all four tropical fish)
    URP Simple Lit is enough (no normal maps needed for fish this size).
Textures
  - Android: ASTC 6x6, Max Size 512; iOS: ASTC 6x6
Skinned Mesh Renderer / Animator (mobile)
  - Cast Shadows OFF, Receive Shadows OFF, Light/Reflection Probes OFF
  - Animator Culling Mode: Cull Completely

IMPORTANT - fish under the Jannah Garden lake
---------------------------------------------
The lake shader (Jannah/Environment/Lake Water) colours the water by BAKED depth and is almost
opaque over the deep part of the lake (deep band opacity ~0.78), so fish with a normal material are
nearly invisible there. In Zaman's project this is solved with a small fish shader that draws the
fish just after the water and tints/fades them by how deep they are:
  Assets/Shaders/Environment/PondFish.shader   (Jannah/Environment/Pond Fish, set Water Level = 3.94)
  Assets/Scripts/Environment/PondFish.cs        (wander script: stays 0.3-0.9 m under the surface,
                                                 avoids the lake floor by sampling the terrain)
Both are on branch zaman-environment-update, and the scene
Assets/Scenes/Zaman/Jannah Garden Zaman Update.unity has 19 fish already placed under
Environment/Water/Pond Fish as a reference.

Source file: All fished - Unity optimized.blend (collection "Individual Fish" + Goldfish).
Original download kept untouched: All fished.blend
