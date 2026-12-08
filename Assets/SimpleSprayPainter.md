# Simple Spray Painter

`SimpleSprayPainter.cs` paints onto a surface using the UV0 coordinates returned by a raycast from the nozzle. `SimpleSprayBrush.shader` blends a soft brush into a pair of render textures. The painted object continues to use its URP Lit or Unlit material.

The component handles controller input, target setup, distance-based spray spread and texture cleanup. It performs one raycast per frame and a full-texture blit when applying paint.

## Setup

1. Add `SimpleSprayPainter` to the spray can or nozzle. Assign the nozzle Transform to **Nozzle**. Its local +Z axis is the default spray direction.
2. Assign `SimpleSprayBrush.shader` to **Brush Shader**. An explicit reference helps ensure that the shader is included in the build.
3. Add the target MeshColliders to **Paintable Surfaces**. Each target must have a MeshRenderer, MeshFilter and non-convex MeshCollider on the same GameObject. The MeshFilter and MeshCollider must use the same mesh. Enable **Read/Write** in the model's import settings.
4. For meshes with multiple submeshes, provide one material slot per submesh. The hit triangle determines which slot receives paint. Each supported slot gets its own paint material and two render textures; unsupported slots are skipped. Within each material slot, UV0 coordinates must lie within 0-1 without overlapping. Set texture tiling to `(1, 1)` and offset to `(0, 0)`. Only one `SimpleSprayPainter` should manage a given target.
5. Disable other painting components that write to the same target materials, including `VRSprayController`, `VRAerosolCan`, `DokoDemoPainterPen` and `DokoDemoPainterPaintable`, where present.
6. Enter Play Mode and press the right index trigger to spray. Use **Clear Paint** in the component's context menu to restore the initial textures. The original materials are restored when Play Mode ends.

**Hit Mask** should include both paintable surfaces and objects that can block the spray. The raycast stops at the nearest collider, even if that collider is not in Paintable Surfaces. Exclude the spray can's own colliders using layers.

## Spray Direction and Debug Display

**Show Spray Ray** is enabled by default. It displays the ray in the Game, VR and Scene views without requiring a trigger press. A ring marks the hit position:

- Yellow: no surface was hit within range.
- Red: the ray hit a non-paintable collider, an unsupported material or a surface with invalid UV coordinates.
- Green: the ray hit a valid paintable surface. This does not indicate whether the trigger is pressed.

The debug display and painting use the same physics query. **Ray Status** in the Inspector shows the hit object, material slot, distance, UV coordinates or reason the spray was blocked. **Trigger Pressure** shows the current trigger input.

In Edit Mode, enable Scene Gizmos to see the cyan direction arrow. **Local Spray Direction** defaults to `(0, 0, 1)`, along the nozzle's blue +Z axis. For a model whose nozzle points along local +Y, use `(0, 1, 0)`. This setting controls both the displayed ray and the actual spray direction. Check the assigned nozzle Transform before adjusting its rotation or direction setting.

`SprayRay.shader` renders the debug line in URP/XR using the Overlay queue and `ZTest Always`, so the line remains visible through scene geometry. This affects its appearance only; colliders still block the physical raycast. The runtime arrow follows the spray direction. Its end ring marks the hit position, or the maximum range when nothing is hit. Debug objects have no colliders, are hidden when the component is disabled and are released when it is destroyed. Turn off **Show Spray Ray** when the display is no longer needed.

## Shared Paint Targets

`SimpleSprayPainter.SharedTargets` exposes the mapping from MeshColliders to targets and material surfaces. Other compatible tools can use the same front/back render textures, swap the buffers after drawing and update the material texture.

The spray component releases only the target resources it creates. Keep the resource owner alive for as long as other tools use those resources. **Clear Paint** resets all shared targets. Components that independently replace the same target materials or textures should not run alongside this system.

The brush shader supports `_IsEraser = 1`, which restores RGB from `_OriginalTex` according to brush coverage while preserving alpha. The spray component sets `_IsEraser = 0`. `_DropletSpread` defaults to `1` in the material for tools that do not set it explicitly.

## Settings

| Setting | Behaviour |
| --- | --- |
| `dropletSpread` / **Droplet Spread** | Controls the spread of droplets and their surrounding mist without changing the soft circular brush's size or intensity calculation. `1` uses the original distribution, `0.5` halves its width and `0.25` reduces it to a quarter. Individual droplet size and centre probability are unchanged, and reduced paint coverage is not compensated. The script default is `1`; the Virtual Spray Can prefab uses `0.5`. |
| **Spray Angle** | Controls the base spread of both the soft brush and droplets. |
| **Overspray** | Controls mist intensity around droplets. |
| `maxDistance` | Maximum spray distance in world space. Default: 1.5 metres. |
| `baseRadiusPixels` and `radiusPixelsPerMeter` | Brush radius in texture pixels: `baseRadiusPixels + hit.distance * radiusPixelsPerMeter`. Defaults: `5 + distance * 25`. |
| `flow` | Paint application rate, multiplied by trigger pressure and elapsed time. Default: `8`. |
| `hardness` | Higher values produce a harder brush edge. |
| `color` | Paint colour. Alpha scales application strength while preserving the original texture's alpha. |
| `matchOriginalTextureSize` | Enabled by default. Matches each target's original texture dimensions at runtime, including non-square textures. Uses the dimensions after Unity import and platform limits, scaling down proportionally if necessary to fit device limits. |
| `resolution` | Square texture size used when the target has no original texture or automatic size matching is disabled. Read during initialization; restart Play Mode after changing it. |

Droplets are distributed probabilistically, so their spread does not form a fixed visible boundary. Very small spread values are limited by texel size and individual droplet size.

Each paintable material slot uses two RGBA32 render textures. Their combined base storage is approximately 2 MiB at 512 x 512, 8 MiB at 1024 x 1024 and 32 MiB at 2048 x 2048, excluding the original texture and materials. Brush radius is measured in pixels, so higher resolutions may require larger radius settings.

## Spray Particle Effect

Assign the `FX_Graffiti_01` root Transform beneath the nozzle to **Spray Effect**. The component manages all child particle systems and disables automatic playback and prewarming. **Enable Spray Effect** controls the visual effect independently of surface painting.

Once the trigger exceeds **Trigger Threshold**, continuous emission scales linearly with the same trigger value used for painting:

`emission rate = original rate * trigger pressure`

This applies to both Rate over Time and Rate over Distance, including child systems. Half pressure produces approximately half the original rate; full pressure restores the original rate. Particle speed, size and cone angle are unchanged, and emission curves are preserved. Emission baselines are cached in `Awake`; restart Play Mode after changing them. This scaling applies to continuous emission, not bursts.

Particles emit when the trigger exceeds the threshold, the brush is initialized, and both **Flow** and colour alpha are greater than zero. The effect can run while spraying into empty space. Releasing the trigger stops new particles and lets existing particles expire. Disabling the component or switching tools clears them immediately.

New particles use the component's current **Color**. Changing colour affects newly emitted particles; particles already in flight keep their previous colour. Material transparency and existing fade behaviour remain active.

The component supports successive colour changes and multiple independent targets. Paint textures are allocated when each target is initialized.

## Limitations

- The brush is circular in UV space. Its world-space size depends on UV density, and an angled spray does not produce a physically projected ellipse.
- UV seams, overlapping UVs and bleeding between UV islands are not corrected. Unity's default Cube has overlapping UVs and cannot store independent paint on every face with this approach.
- The component applies one brush sample per frame without stroke interpolation. Fast movement, a small brush or a low frame rate can leave gaps. Long frames do not reconstruct the path between samples.
- Saving, undo, skinned meshes and multiplayer synchronization are not implemented by this component. An eraser requires a separate compatible tool using the shader's eraser mode.
