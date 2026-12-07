# Preview motions (Universal Animation Library)

Source: Quaternius, 「Universal Animation Library (Standard)」 v3.0 (2026-06-16), in-place FBX
(`UAL1_Standard.fbx`, no root motion baked in).
https://quaternius.itch.io/universal-animation-library — License: CC0 1.0
(https://creativecommons.org/publicdomain/zero/1.0/), "Models by @Quaternius".

The `.anim` files here are Humanoid AnimationClips extracted from the FBX by
`Editor/Verification/PreviewMotionImporter.cs` (menu `SHIKI/Development/Avatar Transmute/Import
Preview Motions (UAL)`). The FBX itself is not shipped with Avatar Transmute.

| File | Source take in the FBX | Why |
|---|---|---|
| idle.anim | Idle_Loop | Neutral idle breathing |
| walk.anim | Walk_Loop | Natural walk |
| jog.anim | Jog_Fwd_Loop | Faster run with arm swing |
| sprint.anim | Sprint_Loop | Full-speed stride |
| jump.anim | Jump_Start + Jump_Land (concatenated) | Vertical impulse and landing |
| crouch_walk.anim | Crouch_Fwd_Loop | Low posture walk |
| dance.anim | Dance_Loop | Large mixed motion |
| roll.anim | Roll | Forward tumble |
| punch.anim | Punch_Cross | Fast upper-body punch |
| sword.anim | Sword_Attack | Wide arm swing |
