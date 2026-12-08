# Level 2: Pipe Dreams — Game Overview, Architecture & Context Guide

> **Purpose:** Read this file first in any new conversation. It documents the game design, runtime/editor architecture, build commands, critical constraints, and a fast-lookup plan so future sessions do not need to scan all project files.

---

## 1. Game Description

**Title:** `Level 2: Pipe Dreams` (`S9 Conception Jeux Video`)  
**Genre:** First-person Backrooms survival horror (Unity 3D, URP)  
**Setting:** An industrial concrete pipe-corridor labyrinth (`132.6m × 132.6m` footprint, `3.1m` ceiling height) based on `backrooms_level2_cutscene_edition.glb`, lit by fluorescent tubes, red emergency lights, and the player's flashlight.

### Gameplay Loop & Controls
1. **VHS Main Menu (`MainMenu`):** Framed by a procedural VHS overlay (`REC`, timecode, battery indicator) with `MENU CAMERA` facing the corridor and the Saw Runner staged ahead under a red light. Options: `NEW GAME`, `CONTINUE` (if `checkpoint.json` exists), `SETTINGS`, `QUIT`.
2. **Intro Cutscene (`IntroCutscene`):** Plays `Assets/Game/Video/intro_cutscene.mp4` (`1280×720`, 24 fps, `~34s`, H.264 + AAC 44.1 kHz stereo) full-screen with `[SPACE]` / `[ESC]` / `[ENTER]` / `SKIP` button to skip.
3. **Exploration & Objective (`Playing`):**
   - **Collect 11 Books (`BOOK 01`..`BOOK 11`):** Placed on crates/tables throughout the level. Aiming/standing within `3.2m` and pressing `[E]` collects the book and auto-saves a checkpoint.
   - **Hide in Cabinets (`HIDING CABINET 01`..`06`):** Press `[E]` to open/close the door. Standing inside with the door closed sets `PlayerController.IsHidden = true`, preventing `SawRunnerAI` from seeing or catching the player.
   - **Escape (`EXIT DOOR`):** Locked until all `11/11` books are collected (red status light turns green). Pressing `[E]` when unlocked swings the door open and triggers `Victory`.
   - **Chaser Pressure:** Every book pickup recenters the Saw Runner's patrol/search area on the NavMesh zone closest to the player and shrinks its radius (`40m` -> `10m` across `11/11` books, clamped at the minimum). Before the first book it patrols the whole level.
   - **Minimap:** Top-right VHS HUD panel during gameplay/pause. Shows a top-down wall/corridor schema of the **whole** level (baked from the NavMesh at scene build), the Exit Door marker (red, turns green when unlocked) and the player's position/heading. No book or cabinet markers.
4. **Controls:**
   - Move: `WASD` / Arrows | Sprint: `Shift` (uses stamina) | Crouch: `Ctrl` / `C` | Jump: `Space`
   - Flashlight: `[F]` (drains while on, recharges while off)
   - Interact (Books, Cabinets, Exit Door): `[E]`
   - Manual Checkpoint Save: `[F5]` (saved to `Application.persistentDataPath/checkpoint.json`)
   - Pause / Settings: `[Esc]` (Mouse Sensitivity, FOV, Master Volume, Invert Y stored in `PlayerPrefs`)

---

## 2. Tech Stack & Project Configuration

- **Unity Version:** `6000.3.28f1`
- **Render Pipeline:** Universal Render Pipeline (`com.unity.render-pipelines.universal` `17.3.0`)
  - URP Asset: `Assets/Settings/HollowWardURP.asset`
  - Renderer: `Assets/Settings/HollowWardRenderer.asset`
  - Color Space: **Gamma** (`m_ActiveColorSpace: 0` in `ProjectSettings/ProjectSettings.asset`)
- **Key Packages (`Packages/manifest.json`):**
  - `com.unity.cloud.gltfast` (`6.6.0`) — imports `.glb` models and ShaderGraph materials (`Shader Graphs/glTF-pbrMetallicRoughness`)
  - `com.unity.modules.imageconversion` (`1.0.0`) — **REQUIRED** by `glTFast` (`UNITY_IMAGECONVERSION`) to decode embedded PNG/JPG textures from `.glb` files
  - `com.unity.modules.unitywebrequesttexture` (`1.0.0`)
  - `com.unity.ai.navigation` (`2.0.16`) — `NavMeshSurface` baking (`NavMesh_Level2.asset`)
  - `com.unity.inputsystem` (`1.20.1`) — `activeInputHandler: 2` (Both Old + New input enabled; scripts use `UnityEngine.Input`)
  - `com.unity.modules.video` & `com.unity.modules.audio`

---

## 3. Architecture & File Map

Everything is procedurally assembled into a single scene (`Assets/Game/Scenes/MainScene.unity`) by `BackroomsGameBuilder.cs`. UI is rendered via `OnGUI()` in `GameManager.cs` (no Canvas prefabs).

### Runtime Scripts (`Assets/Game/Scripts/` — 8 files)
| File | Responsibility |
|---|---|
| `GameManager.cs` | Singleton state machine (`MainMenu`, `IntroCutscene`, `Playing`, `Paused`, `GameOver`, `Victory`), `VideoPlayer` + `AudioSource` cutscene playback, `AudioListener` toggling, JSON checkpoint save/load, `PlayerPrefs` settings, IMGUI minimap (top-right, full-map baked NavMesh wall schema + exit door marker and player heading, no book markers), and full IMGUI HUD/menus. |
| `PlayerController.cs` | `CharacterController` movement (walk/sprint/crouch/jump/stamina), mouse look, flashlight battery/flicker, raycast + `SphereCastAll` + proximity-cone `[E]` interaction, hiding state, and jumpscare death camera sequence. |
| `Interactable.cs` | Abstract `MonoBehaviour` base class (`Prompt`, `Interact(PlayerController)`). |
| `BookPickup.cs` | Collectible book (`bookIndex` `0..10`), vertical bobbing, disables visual + collider on pickup and notifies `GameManager.CollectBook`. |
| `ExitDoor.cs` | Hinged exit door; locked until `11/11` books, switches red/green status light & emissive indicator, triggers `GameManager.TriggerVictory()` when opened. |
| `CabinetController.cs` | Hinged hiding cabinet; smoothly opens/closes on `[E]`, checks local trigger bounds + closed door (`|angle| < 15°`) to toggle `player.SetHidden()`. |
| `SawRunnerAI.cs` | `NavMeshAgent` chaser (`Patrol` at `2.1 m/s` vs `Chase` at `4.5 m/s`, below the player's `5.2 m/s` sprint so escaping is possible; `10s` memory/search after losing line of sight, `1.45m` catch range). `ApplyBookPressure()` recenters the patrol area near the player and shrinks its radius per collected book (`40m` -> `10m`), leaving map-wide patrol unchanged at 0 books. Drives Animator `Speed` and `Cycle` parameters. |
| `MonsterArmSwing.cs` | `LateUpdate` procedural upper-arm swing (`Bip01 L Arm_`, `Bip01 R Arm_`) scaled by ground speed because `SawRunner.glb`'s walk clip has static upper-arm channels. |

### Editor Builder & Assets
| Path | Purpose |
|---|---|
| `Assets/Game/Editor/BackroomsGameBuilder.cs` | Single source of truth that builds `MainScene.unity` from GLBs, repairs materials for cutscene color parity, removes the GLB's translucent `SteamPlumes` mesh (it rendered as fake lamp light shafts), extracts `CollectibleBook_01..11` & `ExitDoor_End`, adds `MeshCollider`s, bakes `NavMesh_Level2.asset`, bakes `Assets/Game/UI/MinimapSchema.png` from the NavMesh triangulation, spawns lights/player/Saw Runner/cabinets/menu camera, verifies scene integrity (`VerifyBuild`), and builds the Windows player. |
| `Assets/Game/Models/backrooms_level2_cutscene_edition.glb` | Full level geometry, fixtures, crates, doors, and 11 embedded collectible books (`CollectibleBook_01..11_*`). |
| `Assets/Game/Models/SawRunner.glb` | Chaser character mesh + `|idle` and `|walk` animation clips. |
| `Assets/Game/Animations/SawRunner.controller` & `SawRunnerWalkInPlace.anim` | Generated by `BackroomsGameBuilder` (strips root linear drift from `|walk` so `NavMeshAgent` drives motion cleanly). |
| `Assets/Game/Materials/Level2_*.mat` & cabinet/door `.mat` | Generated/calibrated URP & glTFast materials stored under `Assets/Game/Materials/`. |
| `Assets/Game/Video/intro_cutscene.mp4` | Intro cutscene video with stereo AAC voice/audio track. |
| `Assets/Game/UI/MinimapSchema.png` | Build-generated 1024×1024 walkable/wall schema rasterized from the baked NavMesh; sampled by the in-game minimap. |
| `Assets/Game/Scenes/MainScene.unity` & `NavMesh_Level2.asset` | Generated playable scene and baked NavMesh. |
| `builds/Level 2 Pipe Dreams.exe` | Standalone Windows x64 player output directory. |

---

## 4. Scene & Windows Player Build Commands

The scene is built from code (`BackroomsGameBuilder`), so edits to level setup/materials/lights belong in `BackroomsGameBuilder.cs`, followed by a rebuild:

- **Unity Editor Menu:**
  - `Backrooms -> Build Game Scene` (`BackroomsGameBuilder.Build`)
  - `Backrooms -> Build Windows Player` (`BackroomsGameBuilder.BuildWindowsPlayer`)
- **Unity CLI (Batchmode, PowerShell):**
  ```powershell
  # Rebuild MainScene.unity only
  Start-Process -FilePath "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" `
    -ArgumentList @("-batchmode", "-nographics", "-projectPath", "C:\Users\ShiftTech\Desktop\S9\conception-jeux-video\PipeDreams", "-executeMethod", "BackroomsGameBuilder.BuildBatch", "-quit", "-logFile", "Logs\build_scene.log") -Wait -PassThru

  # Rebuild MainScene.unity AND compile builds\Level 2 Pipe Dreams.exe
  Start-Process -FilePath "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" `
    -ArgumentList @("-batchmode", "-nographics", "-projectPath", "C:\Users\ShiftTech\Desktop\S9\conception-jeux-video\PipeDreams", "-executeMethod", "BackroomsGameBuilder.BuildWindowsPlayerBatch", "-quit", "-logFile", "Logs\build_player.log") -Wait -PassThru
  ```

---

## 5. Critical Invariants & Past Root Causes (Do Not Regress)

1. **One `MonoBehaviour` Per `.cs` File Matching Class Name:**  
   Never combine multiple `MonoBehaviour` classes into a single `.cs` file with an unrelated name (previously caused `BookPickup` and `ExitDoor` to serialize as scene-local scripts that broke in builds).
2. **File Count Budget (`<= 12`):**  
   `BackroomsGameBuilder.VerifyBuild()` throws if `*.cs + *.glb > 12`. Current count is **`9 .cs + 2 .glb = 11`**. Do not add extra `.cs` or `.glb` files unless you consolidate or adjust the budget intentionally.
3. **Keep `com.unity.modules.imageconversion` in `Packages/manifest.json`:**  
   Without it, `glTFast` compiles without `UNITY_IMAGECONVERSION` and leaves all embedded GLB textures as `4×4` blank placeholders.
4. **AudioListener Ownership:**  
   `MENU CAMERA` and `PlayerCamera` each have an `AudioListener`, and `GameManager.EnsureActiveAudioListener(bool gameplayActive)` ensures exactly one is enabled at all times (so `IntroCutscene` and `MainMenu` have audio without duplicate-listener warnings during gameplay).
5. **Cutscene Video Audio Preparation:**  
   `VideoPlayer` uses `VideoAudioOutputMode.AudioSource` with `controlledAudioTrackCount = 1`, `EnableAudioTrack(0, true)`, `SetTargetAudioSource(0, videoAudio)`, and `Prepare()` -> `Play()` on `prepareCompleted`. `StartIntroCutscene()` must call `videoPlayer.Stop()` **before** `Prepare()` (and fall back to `OnCutscenePrepared` if `isPrepared` is already true): after a first playthrough the player stays prepared/finished, so a second `Prepare()` is a no-op, `prepareCompleted` never fires and the replay shows a black screen.
6. **Gamma Color Space Calibration:**  
   Because `m_ActiveColorSpace` is `0` (Gamma), `glTFast` imports untextured GLB `baseColorFactor` values converted to sRGB; `BackroomsGameBuilder.CreateCutsceneAdjustedMaterial()` converts untextured `baseColorFactor` back via `.linear` and applies calibrated tints/ambient/fog/point-light intensities to match `intro_cutscene.mp4`.
7. **Minimap Schema Alignment:**  
   `MinimapSchema.png` is regenerated by `BackroomsGameBuilder.BakeMinimapSchema()` on every scene build: it rasterizes `NavMesh.CalculateTriangulation()` into a `1024×1024` texture over the scene's `mapBounds`, which is also assigned to `GameManager.mapBounds`. Runtime marker positions rely on that exact same bounds — never hand-edit or replace the PNG without re-running the builder, or the player/exit markers will drift off the schema.
8. **Chaser Speed Ceiling:**  
   `SawRunnerAI.chaseSpeed` must stay below `PlayerController.sprintSpeed` (`5.2 m/s`); equal or higher makes escape impossible once stamina drains. Animation cadence is speed-scaled (`Cycle = actualSpeed / clipGroundSpeed`), so lowering chase speed does not produce slow-motion playback.

---

## 6. Fast-Lookup Plan for Future Conversations

Instead of scanning `Assets/`, `Library/`, or `MainScene.unity`, jump straight to the relevant file by task type:

| Request Type | Open Only These Files |
|---|---|
| **Cutscene / Menu / HUD / Pause / Settings / Checkpoints** | `Assets/Game/Scripts/GameManager.cs` |
| **Minimap (drawing, markers, schema usage)** | `Assets/Game/Scripts/GameManager.cs` (`DrawMinimap`) + `Assets/Game/Editor/BackroomsGameBuilder.cs` (`BakeMinimapSchema`), then rebuild |
| **Movement / Flashlight / `[E]` Raycast Interaction / Death** | `Assets/Game/Scripts/PlayerController.cs` |
| **Books / Exit Door / Cabinets / Interactables** | `Assets/Game/Scripts/BookPickup.cs`, `ExitDoor.cs`, `CabinetController.cs` |
| **Monster AI / Speed / Search Area / Pathfinding / Animations** | `Assets/Game/Scripts/SawRunnerAI.cs`, `MonsterArmSwing.cs` |
| **Map Colors / Lighting / Fog / Spawns / NavMesh / Player Build** | `Assets/Game/Editor/BackroomsGameBuilder.cs` (then run `BuildBatch` or `BuildWindowsPlayerBatch`) |
| **Runtime Crashes / Missing Scripts / Build Issues** | Check `%LOCALAPPDATA%\Unity\Editor\Editor.log` and `%USERPROFILE%\AppData\LocalLow\S9 Conception Jeux Video\Level 2 Pipe Dreams\Player.log` |
