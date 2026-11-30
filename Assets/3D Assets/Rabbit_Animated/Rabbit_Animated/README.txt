ANIMATED RABBIT - Unity ready
============================

Contents
--------
Rabbit.fbx            Model + rig + 5 animations (texture embedded)
Rabbit_diffuse.jpg    Texture (separate copy, in case Unity doesn't extract the embedded one)
Blender_Source/       Original .blend with the clean rig and all 5 actions, plus the scripts that generate them

Animations (24 fps, in place)
-----------------------------
Rabbit_Idle    96 frames   loop   breathing, nose twitch, head looks, ear swivels
Rabbit_Walk    24 frames   loop   slow hop / lope
Rabbit_Run     12 frames   loop   gallop
Rabbit_Graze   96 frames   loop   head down eating, chewing, looks up mid-loop
Rabbit_Jump    40 frames   once   crouch, jump, land, settle (starts and ends in idle pose)

Unity setup
-----------
1. Drag Rabbit.fbx into Assets.
2. Rig tab:        Animation Type = Generic, Root node = Root
3. Animation tab:  tick "Loop Time" on Idle, Walk, Run, Graze (not Jump).
                   Clips import as "Rabbit_Armature|Rabbit_Idle" etc. You can rename them here.
4. Materials tab:  if the texture is missing, click "Extract Textures", or assign Rabbit_diffuse.jpg
                   to the material's Albedo/Base Map.
5. The animations are in place, so move the rabbit from script
   (e.g. CharacterController / Rigidbody). Use Walk for slow movement and Run for fast.

Scale: 1 unit = 1 m (rabbit is ~0.6 m long, ~0.32 m tall). Faces +Z in Unity.
