# UV2 Painting Guide

This is a standalone painting system: `UV2SprayPainter.cs` (spray can), `UV2StrokePainter.cs` (marker/eraser), `UV2RollerPainter.cs` (paint roller), the shared `UV2PaintTargets.cs` and `UV2ToolTint.cs`, and the shaders under `Resources`. It does not modify or call `SimpleSprayPainter` / `VRStrokePainter`. You wire up the scene, tool prefabs and model import settings yourself, following the steps below. All tools write into the same UV2 textures, so any surface that can be sprayed can also be drawn on with the marker, rolled, and erased.

## Do I still need Paintable Surfaces?

No list is needed, and walls do not need a Paintable component. The scripts detect targets automatically when a ray hits them, and only create the paint texture and overlay the first time something is actually painted.

This comes from the scripts' auto-discovery; UV2 only provides the storage coordinates for the paint. Objects still need a collider and valid UV2. The default Paint Mask includes every layer, so any qualifying object that is hit receives paint. To limit the scope, put buildings on their own layer and tick only that layer in Paint Mask.

## Setting up the spray can

1. Exit Play Mode. Disable `SimpleSprayPainter` on the original spray can; if the marker/eraser also change the same target materials, disable them too while testing. Keep the old scripts and their settings so you can switch back.
2. Add the `UV2SprayPainter` component to the spray can.
3. Drag the actual nozzle Transform into Nozzle. By default it sprays along the nozzle's local blue +Z axis; if the nozzle faces +Y, set Local Spray Direction to `(0,1,0)`.
4. Controller defaults to RTouch, the right index trigger. Keep Read Quest Trigger on and External Input off.
5. Optional: drag the existing `FX_Graffiti_01` effect root into Spray Effect. When empty, all particle systems on the can and its children are used. The script drives the particles' continuous emission and colour from trigger pressure, and stops emitting on release.
6. Keep the `Resources` folder and its shaders in the project. There is no need to assign shaders by hand or to replace the buildings' original materials.
7. Tint Can (on by default): at runtime the can model gets a `UV2ToolTint` material whose colour follows Color (including colour-panel changes). Keep Can Pattern (on by default) keeps the original texture's pattern, mapping its light/dark values into the paint colour; Can Tint Strength blends with the original colours (0 = original, 1 = fully paint-coloured). With Keep Can Pattern off, the can is a plain colour. When Can Renderer is empty, the first mesh renderer under the can (outside Spray Effect) is used. If the can does not change colour in a build, add URP Lit to Project Settings → Graphics → Always Included Shaders.
8. Enter Play Mode and spray. Without a headset in the Editor, turn off Read Quest Trigger, keep Editor Space To Spray on, give the Game view keyboard focus and hold Space. Space only triggers spraying; it does not move or aim the can.

## Setting up the marker and eraser

1. On the marker (the object in the Camera Rig with `VRStrokePainter`) and on the eraser (Virtual Eraser), disable `VRStrokePainter`; keep it so you can switch back.
2. Add `UV2StrokePainter` and set Mode to Marker or Eraser. Drag into Nozzle a Transform located **exactly at the end of the marker tip / eraser contact face** (if there is none, create an empty child at the tip), with its blue +Z axis pointing in the drawing direction.
3. Fill in Controller, Paint Color and Stroke Radius with the old script's values. Contact Distance (default 1 cm) is how close the tip must be to a wall to start drawing; Penetration Depth (default 5 cm) keeps drawing on the wall surface while the tip is pushed into it. The tool's own colliders are ignored automatically.
4. Colour panel: drag the components into the new UV2 Spray Painter / UV2 Stroke Painter fields on `VRUIManager`.

Behaviour:

- No surface list is needed; surface requirements are exactly the same as for the spray can.
- Each frame draws a world-space capsule from the previous contact point to the current one, so fast movements still produce continuous lines, across UV seams and adjacent objects. A jump longer than Max Join Distance, or moving onto a differently facing surface, starts a new line.
- The marker's Paint Color alpha is per-frame opacity; holding still gradually builds up to full coverage.
- Tint Model (on by default, Marker only): the model's Tint Slots material slots switch to a plain colour at runtime that follows Paint Color. Virtual Marker 1000's slots are 0 Body, 1 Grip, 2 Tip; by default 0 and 2 (body and tip) are tinted and the grip keeps its look. Leave Tint Slots empty to tint every slot. Eraser mode is never tinted.
- The eraser only removes UV2 paint (spray and strokes) and never changes the original materials; it does not create textures on unpainted surfaces.
- Airbrush mode (for an air sprayer): paints from a distance instead of on contact. A ray from the Nozzle (blue +Z) reaches up to Air Max Distance (default 0.4 m) and paints a soft round spot: the spray-can cone without droplets or overspray, more concentrated (Air Spray Angle, default 2°; the visible spot is about 3x that angle, roughly 4 cm radius at 0.4 m). Air Flow and Air Reference Distance work like the spray can's Flow and Reference Distance: closer is denser and tighter, farther is fainter and wider. Between frames the nozzle pose is interpolated, so fast strokes stay continuous. Paint Color, Surface Depth, Max Join Distance and Tint Model also apply; Contact Distance, Penetration Depth, Stroke Radius and Edge Softness do not. When switching a marker to an airbrush model, check Tint Slots against the new model's material slots.
- A target's textures are created by the first tool that paints it, at that tool's Resolution, and are then shared by all tools.

## Setting up the paint roller (UV2RollerPainter)

1. Drag `Synty/PolygonConstruction/Prefabs/Tools/SM_Tool_Paint_Roller_01` under the Camera Rig's `RightControllerAnchor` (alongside the spray can and marker), and adjust position/rotation so the handle sits in the hand with the roller facing forward.
2. Add it to the Tools list on `VRToolManager`; press B to cycle to the roller.
3. Add `UV2RollerPainter` to the roller root. It finds `SM_Tool_Paint_Roller_01_Brush` automatically and fits the roller's axis, width and radius. With the object selected, the cyan line and end spheres in the Scene view show the fitted cylinder, which should match the model's roller.
4. Disable the root's convex MeshCollider (or add a Rigidbody with Is Kinematic), so it does not act as a moving static collider that blocks other rays. The roller's own detection ignores it anyway.
5. Colour panel: drag the component into the UV2 Roller Painter field on `VRUIManager`. Colour changes keep the roller's own opacity.

Behaviour:

- By default it works like a real roller: paint is applied as soon as the roller presses on a wall, with no trigger needed. Tick Require Trigger to also require the trigger.
- Surface lock (Snap To Surface, on by default): hold the trigger with the roller near a surface (gap within Snap Acquire Distance, default 10 cm, roughly flat) to lock onto that surface's plane. While locked, the hand only steers the roller along the plane: pushing in or drifting out does not matter, the roller stays on the wall and keeps painting. Each frame probes straight into the plane, so the lock follows adjacent wall pieces; past the surface edge it pauses painting but stays locked. Release the trigger, or pull more than Snap Release Distance (default 25 cm) off the plane, to unlock. With Snap Model on, the roller model is shown lying on the wall while locked and returns to the hand afterwards. Without a lock, painting works on contact as before.
- Each frame the roller axis is projected onto the wall, and the band between the previous and current lines is painted, so fast movements do not break the coat, and it continues across UV seams and adjacent wall pieces.
- Paint is applied only when the roller lies roughly flat on the wall (angle between axis and wall below Max Tilt); nothing is painted when only one end touches.
- Paint Color alpha is per-frame opacity, so a few passes build up a solid coat. Contact Patch is the thickness of the strip a stationary roller prints.
- Tint Roller (on by default): at runtime the roller cylinder gets a plain URP Lit material that follows Paint Color; the handle keeps its look.

## Building/wall requirements

- MeshRenderer, MeshFilter and an enabled, non-convex MeshCollider on the same GameObject.
- The MeshCollider's mesh must be the same as the MeshFilter's mesh, i.e. the full visible mesh. Simplified collision meshes do not work. Disable or remove extra old colliders so they do not block rays.
- Model Import Settings → Read/Write Enabled on.
- Model Import Settings → Generate Lightmap UVs on, then Apply. The second UV set must be within 0–1, non-overlapping, free of zero-area triangles, and have padding between UV islands. The scripts check the channel, range and zero-area triangles; they do not repair UVs or detect every overlap.
- Keep the original UV0; the Synty palette material still uses it for colour. The second UV set is `mesh.uv2` in C# and `TEXCOORD1` / UV1 in shaders.
- If Batching Static is enabled, untick it. Other static flags such as Contribute GI can stay. Static batching may repack UV2, and the runtime paint overlay needs the original mesh coordinates.
- Intended for opaque building surfaces on regular MeshRenderers. SkinnedMeshRenderer, Terrain, and carrying strokes across LOD switches are not supported. Transparent materials and models that rely on alpha clipping for holes are unsuitable, because the overlay does not copy the original material's clipping.

The saved import settings of `SM_Bld_Roof_Access_01` already have Read/Write and Generate Lightmap UVs enabled; use the full-mesh MeshCollider added in the Main scene.

## Masks and rays

Hit Mask decides what the ray can hit; it should include walls and blockers, and exclude the colliders of the spray can and the player/controllers. Paint Mask decides which of those objects may be painted.

Example: walls on a Building layer, a table on Default, the spray can on Tool. Tick Building and Default in Hit Mask and leave out Tool; tick only Building in Paint Mask. The table still blocks paint but is never painted itself.

Show Spray Ray displays the actual ray, with normal depth occlusion:

- Yellow: nothing hit within range.
- Red: blocked by an object, or the target does not meet the requirements.
- Green: hitting a paintable target; hold the trigger to apply paint.

Ray Status explains the exact reason, Trigger Pressure shows the trigger reading, and Initialized Targets shows how many targets this tool uses. Failures are cached to avoid re-checking every frame and flooding the Console; after changing settings at runtime, use the component menu Retry Failed Targets, or re-enter Play Mode.

## How it works and parameters

Each painted MeshRenderer uses one linear RGBA half-float RenderTexture (falling back to RGBA32 when the device cannot blend half floats). RGB stores premultiplied paint colour and A stores coverage. An 8-bit texture cannot accumulate the tiny per-frame mist increments: red and green round differently, so soft edges drift towards red, hence half floats by default. A second R8 coverage texture marks texels covered by UV2 triangles; the overlay filters only in-island texels, so the empty gutter between UV islands does not bleed a thin line into seams. The brush rasterizes the real mesh triangles into UV2, evaluates the spray cone and droplets in world space, and accumulates with GPU blending. It does not depend on UV0 area and does not bake the original texture into the new UVs.

At runtime each target gets a child object without a collider, `UV2 spray overlay (runtime)`, which uses the same mesh and UV2 to display the paint. It is lit by URP and reuses the target's static lightmap index/scale-offset; only the lightmap UV coordinates are reused, and baked lightmaps are not modified. The original material still shows the underlying building, and painted areas are covered by a separate plain PBR paint layer that does not replicate the original shader's normals, emission or special effects. Where overlapping coplanar meshes (e.g. floor tiles laid with overlap) are both painted, a stencil test lets only one paint layer show per pixel, so overlaps do not look brighter. The overlay uses stencil bit 8 (in URP's user range); change `_StencilBit` in the overlay shader if another effect uses it.

| Parameter | Purpose |
| --- | --- |
| Color | Paint colour; alpha controls extra coverage strength |
| Max Distance | Maximum spray distance, default 1.5 m |
| Spray Angle | Standard deviation of the spray cone, default 6°; soft edge with sparser outer droplets |
| Flow | Paint output per unit time, default 8, scaled by trigger pressure |
| Reference Distance | Distance at which Flow applies unchanged, default 0.25 m; farther is fainter |
| Grain | 0 = smooth mist, 1 = droplets only; 0 makes strokes easier to see when first testing |
| Droplet Spread | Droplet spread relative to the cone width, default 0.5 |
| Droplet Size / Opacity | Droplet world size and opacity. Each frame uses one size for every target being painted, at least twice the average texel of the coarsest of them, so the droplet grid matches across seams |
| Overspray | Sparse mist dots around the core |
| Surface Depth | Thickness either side of the hit plane that may receive paint, default 0.03 m each way |
| Paint Smoothness | Smoothness of the paint layer on newly created targets, default 0.25 |
| Resolution | Texture resolution for new targets, default 1024; independent of the original palette size |
| Max Targets | Maximum number of targets per tool, default 16 |

Resolution and Paint Smoothness are read when a target is first created. After changing them, use Release Paint Targets and paint again, or re-enter Play Mode.

A 1024² half-float paint texture plus coverage texture is about 9 MiB per target; 512² is about 2.3 MiB and 2048² about 36 MiB, excluding renderers, materials and other GPU overhead. Every painted target also costs a transparent overlay draw. On Quest, start with 512 and a few targets, then adjust based on measured performance. Multiple instances of the same building each have their own strokes; multiple UV2 tools painting the same Renderer share its target textures.

Component menu:

- Clear Paint: resets the paint on targets this tool has used to transparent, without releasing the textures.
- Release Paint Targets: stops this tool using its targets; when no other tool shares a target, its overlay is deleted and its textures released. Targets are re-created the next time they are painted.
- Retry Failed Targets: clears the target validation cache.

Disabling a component stops spraying and clears the particles; existing paint stays. Destroying the last tool using a target releases that target's resources. Strokes are not saved when exiting Play Mode.

## Current limitations

Strokes on adjacent surfaces of the same object are drawn across UV islands in world space, and islands that are adjacent in the UV layout but physically far apart are not mistaken for one plane. However, there is no full nozzle depth-map occlusion test: only the nearest hit of the centre ray is used, limited by normal orientation, distance and hit-plane thickness. Complex recesses and very close thin walls within one model may receive stray paint. Reducing Surface Depth limits bleed but also reduces coverage on curved surfaces and corners.

Once the centre ray hits a paintable target, adjacent paintable Renderers within the spray cone (in Paint Mask and meeting the same requirements) are painted too, so there are no hard edges between adjacent wall pieces; nothing is painted when the centre ray is blocked by a non-paintable object. Each object's texture resolution is independent, so when areas differ greatly, droplet detail may differ slightly across a boundary. The spray can has no continuous path interpolation, so very fast movement can leave gaps (the marker, eraser and roller do interpolate). There is no saving, undo or multiplayer sync.

## Validation

Run the Unity menu Tools → Lab VR → Validate UV2 Spray. The validation runs on temporary textures and a test mesh and does not modify the scene. It compiles the shaders, tests UV2 orientation, drawing across islands, alpha accumulation, world transforms and back-face/thickness rejection, and checks the roof model's imported UV2. The report is written to `Temp/UV2SprayValidation.txt`.
