# Phase 1 — XR foundation, hand locomotion, and loading transitions

This repository started as a README-only checkout. Phase 1 adds the two working Unity 6 scripts below and the setup contract for the first three scenes. The scripts do not depend on Photon, so they can be tested before the networking phase.

## 1. Unity folder and scene structure

Use a Unity 6 URP project and keep project content under `Assets/`. The scene names are exact because `VRLoadingScreen` uses them by name.

```text
Horror/
├── Assets/
│   ├── Art/
│   │   ├── Materials/
│   │   ├── Models/
│   │   ├── Lighting/
│   │   └── VFX/
│   ├── Audio/
│   │   ├── Ambience/
│   │   ├── Monster/
│   │   └── Surfaces/
│   │       ├── Concrete/
│   │       ├── Metal/
│   │       └── Wood/
│   ├── Prefabs/
│   │   ├── Player/PersistentXRPlayer.prefab
│   │   ├── Hub/
│   │   └── Environment/
│   ├── Scenes/
│   │   ├── 00_Loading.unity
│   │   ├── 01_Hub.unity
│   │   └── 02_Facility.unity
│   ├── Scripts/
│   │   ├── Core/VRLoadingScreen.cs
│   │   ├── Locomotion/GorillaLocomotion.cs
│   │   ├── Audio/                 # later phase
│   │   ├── Networking/            # Phase 2
│   │   ├── AI/                   # Phase 2
│   │   └── UI/                   # Phase 2 room terminal
│   └── Settings/                 # URP assets and renderer settings
├── Packages/
├── ProjectSettings/
└── Docs/Phase1-Setup.md
```

### Scene responsibilities

| Scene | Purpose | Important rule |
|---|---|---|
| `00_Loading` | Build entry point. Contains the one persistent XR player root and `VRLoadingScreen`. It automatically loads the hub. | Put this first in the active Build Profile scene list. Do not add a second XR Origin to the other scenes. |
| `01_Hub` | Safe starting room; Phase 2 adds the physical room-code terminal here. | Environment only. The XR player survives from `00_Loading`. |
| `02_Facility` | Main horror map; later phases add spawn points, networked players, and the Stalker. | Environment only. The XR player survives scene loads. |

Create those scenes with **File → New Scene**, save them with the exact names above, and add them to **File → Build Profiles → Scene List** in that order (older Unity 6 patch versions may label this **Build Settings**). The async loader validates that a scene is in the active list before trying to load it.

The overlay is built in code at runtime, so there is no loading-screen prefab or shader dependency. Save `PersistentXRPlayer.prefab` from the player root in `00_Loading` if you want to reuse the rig in editor test scenes; only one instance should be present at runtime.

## 2. Phase 1 scripts

The complete scripts are in this repository:

- [`GorillaLocomotion.cs`](../Assets/Scripts/Locomotion/GorillaLocomotion.cs)
- [`VRLoadingScreen.cs`](../Assets/Scripts/Core/VRLoadingScreen.cs)

Copy them into the same paths in your Unity project. `GorillaLocomotion` is written for Unity 6 and uses `Rigidbody.linearVelocity`. It converts hand motion into rigidbody velocity, supports planted-hand sliding/climbing, and raises a `SurfaceImpactDetected` event so Phase 2 can relay the same impact through Fusion. The current phase plays local impact audio only.

`VRLoadingScreen` creates a camera-parented world-space black canvas with a rotating diegetic spinner and status label. It persists the XR root, fades with unscaled time, and uses `SceneManager.LoadSceneAsync`. Phase 2 can cover Photon transitions with `ShowAndWait`, call `SetStatus`, then reveal the world with `HideAndWait`.

## 3. Unity project and XR setup

1. Create a **Unity 6 URP** project. Install/enable the Unity **Input System**, **XR Interaction Toolkit**, **XR Plug-in Management**, **OpenXR**, and **Unity UI (UGUI)** packages. Import the XRI starter assets or create an equivalent action-based rig.
2. In **Project Settings → XR Plug-in Management**, enable **OpenXR** for Android. Enable the Meta Quest support feature group and the Oculus Touch controller interaction profile. Set **Active Input Handling** to **Input System Package** (or **Both** if another asset requires the legacy input manager).
3. Create `00_Loading`, `01_Hub`, and `02_Facility`; add them to the active Build Profile scene list in that order. Test by entering Play Mode from `00_Loading`, not by opening the hub directly.
4. In `00_Loading`, create one root called `Persistent XR Player`. Add the XRI `XR Origin`, `Rigidbody`, `CapsuleCollider`, `GorillaLocomotion`, and `VRLoadingScreen` to that root. Add the `XR Interaction Manager` and any XRI `Input Action Manager` to this same persistent root (or as its children).
5. Use the XRI tracked camera and left/right controller transforms as the two hand anchors. Remove/disable the rig's `CharacterController`, `CharacterControllerDriver`, and all continuous/dynamic move providers; they compete with the Rigidbody locomotion. Do not bind a thumbstick move action. Keep the headset camera's `MainCamera` tag and one active `AudioListener`.
6. Assign `VRLoadingScreen.xrCamera` to the XR Main Camera. Set `Bootstrap Scene Name` to `00_Loading`, `Startup Scene Name` to `01_Hub`, and leave `Auto Load Startup Scene` on. The loader keeps the root alive and loads the hub on startup.

### Player Rigidbody and capsule

On `Persistent XR Player`:

- `Rigidbody`: **Is Kinematic off**, **Use Gravity on**, **Interpolate**, **Continuous Dynamic** collision detection, mass `1`, linear damping around `0.05`, and freeze all rotation axes. The script also freezes rotation at runtime.
- `CapsuleCollider`: direction `Y`, radius about `0.25`, height about `1.8`, center `(0, 0.9, 0)` when the XR Origin's root is at floor height. Adjust to the player's avatar/comfort needs.
- Assign these two components to `Player Body` and `Player Capsule` on `GorillaLocomotion` (the script can auto-find them on the same root).
- Do **not** add a second Rigidbody or CharacterController to the same player body.

## 4. Exact Physics Layers and Tags

Create these three **Layers** in **Project Settings → Tags and Layers → Layers** (use the first free User Layer slots):

| Layer name | Put it on | Purpose |
|---|---|---|
| `Player` | `Persistent XR Player` and its ordinary rig objects | Capsule collision with the environment. |
| `LocomotionSurface` | Every solid floor, wall, ledge, and climbable collider | The only layer queried by hand locomotion. |
| `HandProbe` | Both hand-probe objects | Query/trigger spheres; not solid player geometry. |

Create these **Tags** in the Tags section:

- `SurfaceMetal`
- `SurfaceConcrete`
- `SurfaceWood`

For each environment surface, set its collider GameObject to **Layer `LocomotionSurface`** and the appropriate surface tag. The collider GameObject itself must carry the tag; tagging only a parent does not classify a child collider. Untagged surfaces use the default audio bank.

Recommended collision matrix:

- `Player` ↔ `LocomotionSurface`: **enabled** (the capsule still needs normal world collision).
- `HandProbe` ↔ `LocomotionSurface`: **disabled** for physical contacts; locomotion uses explicit sphere queries, so this avoids trigger-event overhead.
- `Player` ↔ `HandProbe`: **disabled**.

In the `GorillaLocomotion` Inspector set **Locomotion Surface Mask** to only `LocomotionSurface`.

## 5. Hand probes and audio components

Create two empty children of `Persistent XR Player` named `LeftHandProbe` and `RightHandProbe`:

- Set each GameObject to Layer `HandProbe`.
- Add a `SphereCollider`, radius `0.09` metres, center `(0, 0, 0)`, and **Is Trigger on**. Do not add a separate Rigidbody.
- Add an `AudioSource`: **Play On Awake off**, **Loop off**, **Spatial Blend 1 (3D)**, **Doppler Level 0**, and a suitable max distance (roughly 8–12 m). Keep the source on the probe object so impacts sound like they came from the hand.
- Assign each probe and its AudioSource to the matching fields on `GorillaLocomotion`.

Assign the action-tracked left and right controller transforms to `Left Hand Anchor` and `Right Hand Anchor`. These must be tracking transforms, not the probe objects. Set each probe's `SphereCollider` radius to about `0.09` m; the script reads the collider's scaled radius directly.

For local sound, populate `Metal Slap Clips`, `Concrete Slap Clips`, `Wood Slap Clips`, and optionally `Default Slap Clips`. Set impact speed/cooldown to taste (`Minimum Slap Speed` defaults to `1.15 m/s`). Each impact plays locally and raises `SurfaceImpactDetected`; it is not network-synchronized until the Phase 2 Fusion adapter is added.

## 6. First play test

1. Put a plane/cube with a non-trigger collider on Layer `LocomotionSurface`, Tag `SurfaceConcrete`; make sure there is a floor under the player spawn.
2. Put the XR Origin root at floor level, with its camera/controllers tracking normally.
3. Enter Play Mode from `00_Loading`. Confirm the loading overlay fades away into the hub.
4. Reach a wall with a hand and push the controller into it. The player should move opposite the hand motion; sliding a planted hand along a surface can move/climb the body. Throwing a hand away retains rigidbody momentum.
5. Check the Console for missing anchors, probes, or layer setup. Select the player to see the hand probe gizmos.

## 7. APK status

There is no APK in this checkout: it currently contains Phase 1 scripts and setup documentation, not a Unity-authored project/scenes or a completed networked game. This environment also has no Unity Editor or Android build toolchain, so a real Quest APK cannot be built here; an empty or renamed file would not be a valid game. Once the Unity project and gameplay phases are assembled, build an Android **APK** from Unity's Build Profile with **IL2CPP**, **ARM64**, and the Quest OpenXR profile enabled, then smoke-test it on-device before distributing it.
