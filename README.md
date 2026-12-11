# Level 2: Pipe Dreams

A first-person **Backrooms survival horror** game built in **Unity 6 (URP)** for *S9 — Conception Jeux Vidéo*.

Trapped inside an industrial concrete pipe-corridor labyrinth (`132.6m × 132.6m`), you must scavenge **11 books** scattered across dark, flickering maintenance tunnels to unlock the final airlock Exit Door—while evading the **Saw Runner**, an autonomous chaser who stalks the corridors and listens/watches for where you hide.

---

## Key Features

- **VHS Camcorder Presentation & Cutscenes:** Procedural VHS viewfinder overlay (`REC`, timecode, dynamic battery gauge), atmospheric fluorescent-lit 3D corridor title screen with looping theme music, and skippable intro & ending video cutscenes.
- **11-Book Escape Objective & Shrinking Patrol Pressure:** Collect `11/11` books to switch the Exit Door beacon from red to green. Each collected book auto-saves a checkpoint and tightens the Saw Runner's patrol/search radius around your area (`40m` down to `10m`).
- **Saw Runner Chaser AI & 3D Voice Lines:**
  - Autonomous `NavMeshAgent` patrolling (`2.1 m/s`), sprinting on sight (`4.5 m/s`, below the player's `5.2 m/s` sprint), and actively searching around your last known position for `10s` after losing line of sight.
  - **3-State Spatial Voice System:** Distinct voice lines when *searching/stalking* nearby, *spotting* the player, and *catching* the player, paired with 3D spatialized footsteps.
- **Granny-Style Hiding Cabinets:** Hide inside any of the 6 metal cabinets with the door closed to conceal yourself—**unless** the Saw Runner sees you enter, in which case he sprints to the cabinet, yanks the door open, and grabs you.
- **Flashlight & Dark Corridor Stretches:** Roughly a third of the fluorescent fixtures are dead; manage your flashlight battery (`[F]` drains while on and recharges while switched off) and stamina while navigating unlit tunnels.
- **3-Strike Checkpoint System:** Auto-saves on book pickups and manual saves via `[F5]`. Getting caught 3 times in a single run destroys all checkpoints and forces a fresh start.
- **Full-Level NavMesh Minimap:** Top-right HUD schema rasterized directly from the baked NavMesh showing corridor walls, your live position/heading, and the Exit Door beacon.

---

## Controls

| Action | Input |
|---|---|
| **Move** | `W` `A` `S` `D` / Arrow Keys |
| **Sprint** *(uses stamina)* | `Left Shift` / `Right Shift` |
| **Crouch** | `Left Ctrl` / `C` |
| **Jump** | `Space` |
| **Toggle Flashlight** | `F` |
| **Interact** *(Books, Cabinets, Exit Door)* | `E` |
| **Manual Save Checkpoint** | `F5` |
| **Pause / Settings** | `Esc` |
| **Skip Cutscene** | `Space` / `Enter` / `Esc` / `SKIP` button |

---

## Tech Stack

- **Engine:** Unity `6000.3.28f1`
- **Render Pipeline:** Universal Render Pipeline (`com.unity.render-pipelines.universal` `17.3.0`)
- **Key Packages:**
  - `com.unity.cloud.gltfast` (`6.6.0`) + `com.unity.modules.imageconversion` — `.glb` level & character import
  - `com.unity.ai.navigation` (`2.0.16`) — runtime/editor `NavMeshSurface` baking
  - `com.unity.inputsystem` (`1.20.1`) — dual input handling enabled
  - `com.unity.modules.video` & `com.unity.modules.audio`

---

## Project Structure

```text
PipeDreams/
├── Assets/
│   ├── Game/
│   │   ├── Animations/       # Generated SawRunner AnimatorController & in-place walk clip
│   │   ├── Audio/            # Menu theme, player/chaser footsteps, cabinet yank & 3 chaser voice lines
│   │   ├── Editor/           # BackroomsGameBuilder.cs (procedural scene & Windows player builder)
│   │   ├── Materials/        # Calibrated URP Level 2 & SawRunner materials
│   │   ├── Models/           # backrooms_level2_cutscene_edition.glb & SawRunner.glb
│   │   ├── Scenes/           # MainScene.unity & baked NavMesh_Level2.asset
│   │   ├── Scripts/          # Runtime C# gameplay scripts (GameManager, PlayerController, SawRunnerAI, etc.)
│   │   ├── UI/               # Baked MinimapSchema.png
│   │   └── Video/            # intro_cutscene.mp4 & ending_cutscene.mp4
│   └── Settings/             # URP pipeline & renderer assets
├── Packages/                 # Unity package manifest & lockfile
├── ProjectSettings/          # Unity project configuration
├── PROJECT_ARCHITECTURE.md   # Detailed architecture guide & build invariants
└── SCRIPTS_REPORT.tex        # LaTeX technical report documenting every script & function
```

---

## Building & Running

The playable scene (`Assets/Game/Scenes/MainScene.unity`) is procedurally assembled and verified by `BackroomsGameBuilder.cs`.

### Option 1 — Unity Editor
1. Open the repository folder in **Unity Hub** using editor **`6000.3.28f1`**.
2. Use the top menu bar:
   - **`Backrooms -> Build Game Scene`** — Rebuilds and verifies `Assets/Game/Scenes/MainScene.unity`.
   - **`Backrooms -> Build Windows Player`** — Compiles `builds/Level 2 Pipe Dreams.exe`.
3. Open `Assets/Game/Scenes/MainScene.unity` and press **Play**.

### Option 2 — Command Line (PowerShell Batchmode)
```powershell
# Rebuild MainScene.unity only
Start-Process -FilePath "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" `
  -ArgumentList @("-batchmode", "-nographics", "-projectPath", (Get-Location).Path, "-executeMethod", "BackroomsGameBuilder.BuildBatch", "-quit", "-logFile", "Logs\build_scene.log") -Wait -PassThru

# Rebuild MainScene.unity AND compile builds\Level 2 Pipe Dreams.exe
Start-Process -FilePath "C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe" `
  -ArgumentList @("-batchmode", "-nographics", "-projectPath", (Get-Location).Path, "-executeMethod", "BackroomsGameBuilder.BuildWindowsPlayerBatch", "-quit", "-logFile", "Logs\build_player.log") -Wait -PassThru
```

---

## Documentation

- **[PROJECT_ARCHITECTURE.md](PROJECT_ARCHITECTURE.md):** Architecture overview, runtime script map, and critical project invariants.
- **[SCRIPTS_REPORT.tex](SCRIPTS_REPORT.tex):** Complete LaTeX technical report detailing every C# script, property, and function in the project.
