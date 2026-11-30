HORSE - Unity package
=====================

Contents
  Models/Horse_Rigged.fbx      Rigged horse (676 bones, 57k verts) + 5 animation clips
  Textures/Default/            Original white horse, brown saddle
  Textures/Bay/                Bay horse, black points, black + silver saddle, burgundy seat
  Textures/Black/              Black horse, white blaze + socks, tan saddle, cream seat
  Textures/Palomino/           Golden horse, flaxen mane, oxblood saddle, turquoise tooling, striped panels
  Editor/HorseSetup.cs         Builds materials, Animator Controller and prefabs

Animation clips (24 fps, all in place, no root motion)
  Idle         1-336
  Walk         1-36
  Run          1-19   (canter-style)
  Gallop       1-13
  GrassEating  1-216  (head down, graze, chew, head back up - starts/ends on the Idle pose)

How to use
  1. Copy this whole "Horse" folder into your project's Assets folder.
  2. Wait for the import to finish.
  3. Menu:  Tools > Horse > Build Variant Prefabs
     - detects Built-in / URP / HDRP and creates matching Lit materials
     - mane uses alpha cutout (double sided on URP/HDRP)
     - creates Animation/Horse.controller with all 5 states (Idle is the default)
     - creates Prefabs/Horse_Default, Horse_Bay, Horse_Black, Horse_Palomino
  4. Drag a prefab into the scene.

Switching animations from code
  animator.CrossFade("Gallop", 0.2f);   // "Idle", "Walk", "Run", "Gallop", "GrassEating"

Notes
  - The clips are in place: move the horse with your own code and match the speed
    to the stride so the hooves don't slide.
  - The model faces +Z (Unity forward) and stands on its pivot.
  - HDRP: if a material looks wrong after the build, select it once in the Inspector
    so HDRP refreshes its keywords.
  - Built-in pipeline: the Standard shader is single sided, so the mane cards
    can disappear from some angles. URP / HDRP are double sided.
