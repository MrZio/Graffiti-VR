# Graffiti VR

A virtual-reality graffiti sandbox for **Meta Quest**, built with **Unity 6**, URP and the XR Interaction Toolkit.
Grab a spray can, marker, eraser or paint roller and paint directly onto the textures of a city rooftop: pick colours from a floating palette, teleport around the scene, and grab, throw and scale crates with your hands.

![Gameplay demo](Docs/media/demo.gif)

> Captured on a Meta Quest headset.

## Features

- **Spray can**: soft brush with droplets and overspray. The spray widens with distance from the wall and its strength follows how hard the trigger is pressed. Includes a particle mist effect.
- **Marker and eraser**: continuous strokes with interpolation between frames, so fast movements still leave a solid line. The eraser restores the original texture underneath.
- **Paint roller**: rolls a wide band of colour that builds up coat by coat.
- **Floating colour palette**: a world-space UI with a laser pointer. The chosen colour goes to whichever tool is in your hand, and the tool model is tinted to match.
- **Paint on any surface**: painting is done on the GPU with render textures (double buffering, one pair per material slot). All tools share the same paint targets, so you can spray, draw, roll and erase on the same wall.
- **Locomotion**: continuous movement and snap turning on the thumbsticks, plus a teleport arc that checks the slope of the target surface. Step-up physics lets you climb onto low crates.
- **Grab, throw and scale**: grab crates up close or from a distance (telekinesis with a Bézier laser). Throw them using the hand's velocity, or scale them with two hands.
- **Loading screen**: a head-locked screen hides shader compilation and texture uploads on device. It fades out once frame times are stable.

## Screenshots

| Spray can | Marker | Paint roller |
| :---: | :---: | :---: |
| ![Spray can](Docs/media/spray.jpg) | ![Marker](Docs/media/marker.jpg) | ![Paint roller](Docs/media/roller.jpg) |
| **Colour palette** | **Grab & scale** | **Teleport** |
| ![Colour palette](Docs/media/color-palette.jpg) | ![Grab and scale crates](Docs/media/grab-scale.jpg) | ![Teleport](Docs/media/teleport.jpg) |

## Controls (Meta Quest Touch controllers)

| Action | Input |
| --- | --- |
| Paint (spray / marker / roller / eraser) | Right **index trigger** (spray strength follows trigger pressure) |
| Cycle the tool in your hand | Right **B** button |
| Pick a colour on the palette | Point with the laser + **index trigger** |
| Move / snap turn | Left thumbstick / right thumbstick (left-right) |
| Teleport | Push the right thumbstick forward to aim, release to jump, pull back to cancel |
| Grab, throw a crate or tool | **Grip** button (works from a distance on crates) |
| Scale a crate | Grab it with **both** hands and pull them apart |
| Push / pull a held crate | Right thumbstick up/down (right hand), **Y / X** (left hand) |

## How the painting works

Each paintable surface gets two `RenderTexture`s that act as a *ping-pong* (double) buffer. Every frame the tool:

1. casts a ray from the nozzle or tip and gets the hit's **UV coordinates** and material slot,
2. runs a small brush shader (`SimpleSprayBrush.shader`) that blends a soft circular brush, droplets and mist into the *back* buffer, reading the *front* buffer,
3. swaps the buffers and assigns the result to the material's base texture.

The brush radius in pixels grows with distance (`radius = base + distance × radiusPerMeter`). The amount of paint is `flow × triggerPressure × deltaTime`, so it does not depend on the frame rate. The marker interpolates between the previous and the current UV hit, so fast strokes stay continuous.

There are two painting pipelines:

| Pipeline | Scripts | Paints into | Notes |
| --- | --- | --- | --- |
| **UV0** | `SimpleSprayPainter`, `VRStrokePainter`, `VRPhysicalPainterTool` | The object's own texture | Needs non-overlapping UV0 inside 0–1. Targets are listed by hand in *Paintable Surfaces*. |
| **UV2** | `Assets/UV2Spray/*` (spray, stroke, roller) | A separate overlay texture | Finds targets automatically on hit. Works on low-poly *atlas* models whose UV0 is collapsed onto a colour palette, by painting through the lightmap-style UV2 channel. |

Documentation for each pipeline is in [`Assets/SimpleSprayPainter.md`](Assets/SimpleSprayPainter.md) and [`Assets/UV2Spray/README.md`](Assets/UV2Spray/README.md).

## Project structure

```
Assets/
├── Scenes/Main.unity            # main scene (rooftop, billboard, crates, palette)
├── Painting_test_scene.unity    # small scene to test painting
├── SimpleSprayPainter.cs        # UV0 spray can + shared paint targets
├── SimpleSprayBrush.shader      # brush blending shader (soft brush, droplets, eraser)
├── SprayRay.shader              # debug ray drawn on top of the scene
├── VRStrokePainter.cs           # marker / eraser
├── VRPhysicalPainterTool.cs     # grabbable spray / marker / eraser that paints on contact
├── UV2Spray/                    # UV2 painting pipeline (spray, stroke, roller, tint)
├── VRToolManager.cs             # cycles the active tool (B button)
├── VRGrabbableTool.cs           # grab tools with the grip button
├── VRUIManager.cs / VRColorButton.cs / VRUIPointer.cs   # colour palette + laser pointer
├── VRSimpleLocomotion.cs        # thumbstick movement, snap turn, step-up
├── VRLinearTeleporter.cs        # teleport with slope validation
├── VR Grabbable Scalable Cube.cs  # distance grab, throw, two-hand scale
├── VRLoadingScreen.cs           # head-locked loading screen
├── Prefabs/ , Prefabs Interactions/   # tools, camera rig, UI, crates
└── DokoDemoPainter-master/      # third-party texture painter (MIT), used as a reference
```

## Tech stack

- Unity **6000.5.0f1** · Universal Render Pipeline 17.5
- Meta XR SDK (`com.meta.xr.sdk.interaction.ovr` 207) · OpenXR / Meta OpenXR
- XR Interaction Toolkit 3.5 · XR Hands · TextMesh Pro
- Target: Android (Meta Quest), Vulkan

## Getting started

1. Clone the repository and open the folder with **Unity Hub** using Unity **6000.5.0f1** (or a later 6000.5 version). Unity rebuilds the `Library/` folder the first time, so this takes a while.
2. **Import the paid assets** (see below). Without them the scene opens with missing meshes for the city, the UI buttons and the crates, but the scripts and painting system still compile and work.
3. Open `Assets/Scenes/Main.unity`.
4. To run on device, go to *File → Build Profiles*, switch to **Android**, connect your Quest (developer mode enabled) and press *Build And Run*.

### Third-party assets not included

These packages are licensed through the Unity Asset Store and **cannot be redistributed**, so they are excluded from this repository. Buy or download them and import them into the folders shown:

| Package | Publisher | Folder |
| --- | --- | --- |
| POLYGON City, Construction, Generic, Palm City, Street Racer | Synty Studios | `Assets/Synty/` |
| GUI Basic Button Pack | Layer Lab | `Assets/Layer Lab/` |
| Worn wooden crate | Hocker | `Assets/Hocker/` |

## Credits

- **DokoDemoPainter** by Emiliana, MIT License (see `Assets/DokoDemoPainter-master/LICENSE.txt`).
- Environment art: Synty Studios, Layer Lab, Hocker (Unity Asset Store, not included).
- Starter rig and samples: Unity VR template / XR Interaction Toolkit samples.

Developed by **Alessandro Fazio**, Master in Computer Graphics and Virtual Reality (MIRI), Universitat Politècnica de Catalunya.
