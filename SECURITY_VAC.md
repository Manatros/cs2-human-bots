# Anti-Cheat & VAC Safety Policy

**Scope:** this document describes the technical isolation of the Windows offline setup and the safeguards provided for operators. Unofficial community project — **not approved by Valve**. Use at your own risk. Never use on VAC-secured matchmaking or third-party anti-cheat platforms (such as FACEIT). This document does not guarantee a zero-risk account outcome.

---

## 1. How Offline Sandbox Isolation Protects Your Steam Account

Modifying `gameinfo.gi` or dropping Metamod/CounterStrikeSharp DLLs directly into your main Steam `Counter-Strike Global Offensive` directory is the #1 way players accidentally trigger VAC authentication kicks or worse if they later launch CS2 normally and queue for Premier/Matchmaking.

The `~500 MB` copy footprint contains non-`.vpk/.dll/.exe` files such as `.webm`, `.vtex_c`, `.ttf`, `cfg`, and mods. An **NTFS volume is required** for the **VAC-isolated** hardlink sandbox; hardlinks fail safely if unsupported, and the installer does not modify Steam.

**`installer/install_sandbox.ps1` and `installer/launch_offline.ps1` reduce this risk by design:**

1. **Hardlinks and copies:**
   - Only `.vpk`, `.dll`, and `.exe` files are hardlinked to save disk space. A hardlink is not a read-only file and does not change the OS attribute of the original Steam file. The installer never modifies hardlinked files in place.
   - The installer always deletes a target hardlink before copying overlay files such as BotImprover content into the sandbox.
   - `gameinfo.gi`, `cfg/*`, `addons/*`, `overrides/*`, and other mutable areas are copied or created as independent sandbox files. They are never hardlinked by the installer.
   - Deleting the sandbox removes the sandbox copies and links without deleting the source Steam files.
2. **Hard `-insecure` Enforcement:**
   - `launch_offline.ps1` **always** passes `-insecure +sv_lan 1` to `cs2.exe`.
   - `-insecure` disables VAC authentication for that process, and VAC-secured matchmaking rejects insecure clients.
   - The launcher validates the sandbox location, requires `cs2.exe` to exist, rejects a running `cs2.exe`, and rejects Steam-library paths. It does not accept a custom executable path.
   - The offline launch arguments are fixed so the launcher cannot omit `-insecure` or `+sv_lan 1`.
3. **Server-Side Plugin Boundary (and Native Upstream Stack Disclosure):**
   - `HumanBots.dll` itself is a standard managed CounterStrikeSharp plugin (`.NET 10`) that performs no external process memory reading/writing and no client-side hooks of its own, communicating only through `CounterStrikeSharp.API` and `BotControllerApi`.
   - **Important transparency note:** inside the offline Windows sandbox, the upstream server plugin stack (Metamod:Source, CounterStrikeSharp, and BotController) **does load native server modules into the offline `cs2.exe` listen-server process**. Keeping the sandbox completely separate from Steam and strictly enforcing `-insecure +sv_lan 1` is therefore mandatory.

---

## 2. Guidelines for Dedicated Server Operators

If you run `HumanBots` on a dedicated CS2 server:

- **LAN / Offline / Bot-Testing Farms:** Always start `cs2` with `-dedicated -insecure +sv_lan 1`.
- **Public Community Servers:** Metamod:Source + CounterStrikeSharp are standard community-server plugins. Never install server plugins into a player's Steam client directory; keep them strictly on the dedicated server instance, and follow [Valve's CS2 Server Guidelines](https://help.steampowered.com/en/faqs/view/07AF-502E-A104-BD4B) (HumanBots does not falsify displayed profile or scoreboard ranks).
- **Do Not Distribute Modified Valve Binaries:** This repository never ships Valve binaries or modified game executables.

---

## 3. Path and Reparse-Point Safeguards

- The installer resolves source paths and normalizes separators before comparing paths.
- It rejects any sandbox target path containing `\steamapps\` or resolving inside the Steam CS2 library (checked both before and after cross-drive redirection).
- Reparse points and symbolic links are rejected as install targets rather than followed into the real Steam tree.
- Cross-drive sandboxes are moved to the Steam CS2 drive when needed, but the Steam source remains read-through rather than overwritten.

These checks reduce a common misuse path. They do not make third-party server plugins safe to use on VAC-secured matchmaking; no plugin is run inside the real Steam client by this installer.

## 4. Quick Self-Check Before Playing Online Matchmaking

1. Close every offline sandbox `cs2.exe` process completely.
2. Confirm the real Steam CS2 folder has no `game\csgo\addons\` directory.
3. Open `game\csgo\gameinfo.gi` and confirm it contains no HumanBots, BotImprover, or Metamod addon entry.
4. Use Steam to launch Counter-Strike 2 normally, without `-insecure`, `+sv_lan 1`, or offline sandbox arguments.
5. Verify the Steam client, not the sandbox executable, is connected to your VAC-secured server.
