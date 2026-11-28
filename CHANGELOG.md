# Changelog (Recent Additions & Improvements)

This document summarizes every feature, improvement, and policy added during recent development, written in plain English with its practical use case.

---

## 1. Catalog Executable Name Matching (`splitscreenme-hub` & `splitscreenme-nucleus`)
- **What changed:** Game catalog entries now carry their `.exe` executable name, and the desktop app's auto-search matches local game executables directly against the catalog.
- **What it's used for:** Lets Nucleus automatically recognize installed games on your PC even before you manually browse for them or install a handler one by one.

---

## 2. Easy Logs UI ("Logs Always On")
- **What changed:** Added a dedicated Logs panel in the sidebar, kept logging always enabled while rotating/deleting old logs on the next handler run so files do not accumulate, and added a button to open the folder containing the debug log.
- **What it's used for:** Makes troubleshooting failed launches or handler bugs effortless—users and handler authors always have a fresh, clean log ready to inspect or share on Discord/GitHub without digging through folders or enabling hidden settings first.

---

## 3. Initial Setup Checks (First-Run Environment Wizard)
- **What changed:** Added a first-launch environment check screen right after the language picker, showing pass (`✓`), warning (`!`), or problem (`✗`) status for:
  - **Install Location:** Flags protected or overly long paths (`Program Files`, `Windows`, OneDrive, etc.).
  - **Folder Write Access:** Verifies Nucleus can write configs and logs in its folder.
  - **OneDrive Documents:** Reads `HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders` (`Personal`) and warns if `Documents` is synced to OneDrive.
  - **Antivirus Exclusions:** Checks Windows Defender exclusions and shows a warning with the official Malware FAQ link (`https://www.splitscreen.me/docs/faq/#8--does-nucleus-co-op-have-any-malware`) so users know to exclude the Nucleus folder in Defender or third-party antivirus software.
  - **Visual C++ & DirectX Runtimes:** Verifies VC++ 2015–2022 (x86/x64) and legacy DirectX DLLs (`xinput1_3.dll`, `d3dx9_43.dll`) with direct download links if missing.
  - **Overlays & DirectX Hooks:** Scans for running overlay/hook tools (`RivaTuner / MSI Afterburner`, `Overwolf`, `Medal`, `OBS Studio`, `Xbox Game Bar`, `NVIDIA Overlay`) and warns if any are active.
- **What it's used for:** Catches the most common "game won't launch / black screen / files deleted by antivirus" issues on day one before the user ever hits Play.

---

## 4. AI Usage Policy (`AI_POLICY.md`)
- **What changed:** Added `AI_POLICY.md` to both `splitscreenme-nucleus` and `splitscreenme-hub` covering the desktop app, WebUI, Hub, and game handlers.
- **What it's used for:** Sets clear expectations for contributors and AI tools: AI assistance is welcome, but all AI usage must be disclosed, AI "slop" is rejected, and contributors must fully understand any code, handler, or proposal they submit.

---

## 5. CLI Launch with Profiles, Default Presets & Desktop Shortcuts
- **What changed:**
  - Extended `NucleusCoop.exe` CLI parsing (`--game`, `--profile` by ID or title, `--preset`, `--players`, `--layout`, `--autoplay`).
  - Added `CliPresetResolver` supporting `auto`, `default`, `1p`/`fullscreen`, `2p-horizontal`, `2p-vertical`, `3p`, `4p-grid`, `6p`, `8p`, `16p` without needing a pre-saved profile.
  - Added a compact themed `CliLaunchPrompt` that keeps the main WebUI hidden during shortcut/CLI launches, shows live status, and closes Nucleus automatically when the game session ends.
  - Added one-click **Create desktop shortcut** (`.lnk` with the game's icon) on every saved profile in the Profiles Manager.
- **What it's used for:**
  - **Desktop Shortcuts:** Players can launch a favorite customized couch co-op setup directly from their Windows Desktop with a single double-click.
  - **3rd-Party Launchers (Playnite, LaunchBox, Steam, scripts):** External launchers can start any game with sensible split-screen defaults (`--game "<GUID>" --preset 2p-horizontal`) even if the user has never created a saved profile beforehand.

---

## 6. Handler API & Engine Enhancements (`GenericContext` & `GenericGameHandler`)
- **Wildcard Hex Editor (`??`):**
  - `PatchFileFindPattern`, `PatchFileFindAll`, and `PatchFileHexPattern` now support space-separated hex patterns with `??` wildcards (match any byte in search; preserve original byte in replacement), validate offsets/lengths, and fix the `patchall = false` bug so all bytes of the first match are patched cleanly.
  - *What it's used for:* Game updates often shift a few bytes around a binary patch; `??` lets handlers stay working across patches without breaking.
- **Append to Text Files:**
  - Added `Context.AppendTextFile`, `Context.AppendLineToTextFile`, and `Context.AppendLinesToTextFile`.
  - *What it's used for:* Handlers can append lines to `.ini`/`.cfg`/`.txt` files without deleting and rewriting the whole file.
- **INI-Style JSON Helpers:**
  - Added `Context.GetJsonValue`, `Context.SetJsonValue`, and `Context.RemoveJsonValue` with nested key-path arrays, type preservation (`bool`, number, string, `null`), and atomic UTF-8 writes.
  - *What it's used for:* Modern games store settings in `.json` files; handlers can now update nested JSON settings cleanly without fragile regex/string replacements.
- **Dynamic / Wildcard `DirSymlinkExclusions` & `DirExclusions`:**
  - Exclusion lists now support `*` / `?` wildcards and partial folder matches.
  - *What it's used for:* Prevents handlers from breaking when game updates randomize subfolder names (e.g., `SteamIntea*`).
- **Early `Alt+Enter` Between Instances (`Game.AltEnterBetweenInstances`):**
  - Opt-in handler flag that sends a window-targeted `Alt+Enter` sequence to each instance once its main window handle appears, before launching the next instance.
  - *What it's used for:* Automates the `Alt+Enter` window-mode toggle needed by some Unity and borderless-quirky games without requiring the user to press it manually for every player.

---

## 7. Backup & PC Transfer Tool (Settings UI)
- **What changed:** Added a **Backup & PC transfer** section in Settings with **Export backup** and **Import backup** buttons. Exports `Settings.ini`, `handlers/`, `game profiles/`, `gui/` covers, `userprofile.json`, `userGameDirectories.json`, and player saves (`%USERPROFILE%\NucleusCoop`) to a `.zip` file, and checks for missing game `.exe` paths after importing on a new PC.
- **What it's used for:** Lets players move their entire Nucleus setup, handlers, custom covers, saved split-screen profiles, and player save data to a new PC (or back them up before reinstalling Windows) in two clicks.

---

## 8. Locked Folder Inspector & Unlocker (LockHunter-style)
- **What changed:** When deleting a game's content folder fails because files are in use (`filesLocked`), Nucleus uses the Windows Restart Manager API (`rstrtmgr.dll`) to list the processes holding open handles and opens an Unlocker dialog with **Kill Process**, **Retry Delete**, and **Delete on Reboot** (`MoveFileEx`) actions.
- **What it's used for:** Helps players clean up stuck game instance folders without needing third-party tools or guessing which background process is locking the files.

---

## 10. Live SplitCalculator (Hardware & Virtual Memory Cap)
- **What changed:** Captures idle physical and virtual memory before launch, samples the first running game instance's real RAM usage, projects `1.7x` spike headroom, and displays the safe physical instance cap (plus a less-reliable virtual memory / pagefile cap warning if exceeded) in the Session UI.
- **What it's used for:** Shows players in real time how many split-screen instances their PC can safely run (for example, 2 instances at 6 GB each on 16 GB RAM, or 3 with virtual memory warning).

---

## 11. CPU Affinity Core Allocation in Profile Settings
- **What changed:** Added **Auto-split cores** and **All cores** quick actions (plus logical core count display) to the Advanced table in Profile Settings (`ProfileSettingsDialog`).
- **What it's used for:** Lets players evenly distribute CPU cores across split-screen instances with one click instead of calculating processor masks manually.
