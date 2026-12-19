# Horror — Quest VR multiplayer horror game

Phase 1 establishes the Unity 6 XR foundation: Rigidbody hand locomotion, material-tagged local hand-impact audio, and a camera-locked async loading overlay.

- [Phase 1 setup, scene structure, layers/tags, and Inspector steps](Docs/Phase1-Setup.md)
- [`GorillaLocomotion.cs`](Assets/Scripts/Locomotion/GorillaLocomotion.cs)
- [`VRLoadingScreen.cs`](Assets/Scripts/Core/VRLoadingScreen.cs)
- [Requested related repository](https://github.com/padgetta64-ops/Horror-gtag.git)

The Photon Fusion/Voice server manager, room-code terminal, network avatar/audio sync, and Stalker AI are planned for Phase 2. No APK is included yet: this checkout does not contain a Unity-authored project/scenes or a completed game, and the current build environment has no Unity Editor or Android toolchain. See the Phase 1 guide for the valid APK build requirements once the project is assembled.
