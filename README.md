<div align="center">

<img src="docs/brand/modexa-logo-192.png" width="96" height="96" alt="Modexa logo">

# MODEXA

**Universal mod installer and game preparer for Rockstar games and more**

Prepare your exact game version for mods in one click, install OpenIV packages without OpenIV,
and remove any mod again just as cleanly.

[Download](https://github.com/farshad-zamani/modexa/releases/latest) · [English](README.md) · [فارسی](docs/README.fa.md)

</div>

---

> **Special thanks to [Pouria S Modding](https://www.youtube.com/@PouriaSModding)** on YouTube — the specialist consultant on the mod installation process. His experience and guidance helped this project enormously. Please visit his [channel](https://www.youtube.com/@PouriaSModding) and watch his work.

> **Modexa is not a new modding method.** It automates what the GTA modding community already does
> (the OpenIV `mods` folder, ScriptHook, version-matched `gameconfig.xml`, `dlclist.xml`
> registration, OIV packages…) and wraps it in one friendly app. The tools and projects this work
> stands on are credited [below](#thanks).

## Download & install

1. Download **`Modexa-Setup-<version>.exe`** from the
   [latest release](https://github.com/farshad-zamani/modexa/releases/latest).
2. Run it. Modexa installs per user (no administrator rights) to `%LocalAppData%\Programs\Modexa`.
3. Start Modexa, pick your language (English / فارسی), then choose a game on the home screen.

Windows 10/11 x64. The installer is not code-signed yet, so Windows SmartScreen may show
"Windows protected your PC": choose **More info → Run anyway**.

## What's new in 1.11.0

- **Works with [GTA V Backup Manager Pro](https://rockstargame.ir/shop/games/virtual-products/applications/gta-v-backup-manager-pro/):** restore any backup you made with it and Modexa still manages the mods in that game.
- Modexa notices a restored backup by itself and refreshes the list.
- A clearer Persian subtitle mod card for Red Dead Redemption 2, and text-only suggested mods.
- The app's version is shown at the bottom of the window.

## What it does

### Prepare a game for mods
Modexa detects the game folder, the edition (GTA V **Legacy** or **Enhanced**) and the exact
version/build, then downloads and installs the matching prerequisites, showing the progress. A pack is
downloaded once and only again when it changes on the server:

Cyberpunk 2077 preparation copies the matching pack's files into the game folder byte for byte,
including password-protected RAR downloads. Patch 2.50 matches a pack folder named v2.5.

| Game | What gets installed |
|---|---|
| GTA V Legacy / Enhanced | Mod Runner (ASI loader, ScriptHookV, ScriptHookVDotNet, Lua, OpenIV.asi / OpenRPF), GameConfig for add-on mods picked for your exact build (normal traffic by default, busier or quieter streets as an advanced option; + heap and packfile adjusters on Legacy), Menyoo trainer |
| GTA IV (Complete Edition **1.2.0.59** only) | Two parts, in this order: **Script Hook .NET**, then **FusionFix** — copied straight into the game folder |
| Red Dead Redemption 2, Cyberpunk 2077 | The Mod Runner pack made for your game version (RDR2: Lenny's Mod Loader, Script Hook RDR2 and the ASI loader) |

GTA V, GTA IV, Cyberpunk 2077 and Red Dead Redemption 2 are offered; the other titles are listed as *coming soon*.

Once a step is installed its button turns into **Remove mod**, and it also appears in the game's **Installed** list (and in My Mods); the originals it replaced are restored exactly. After installing the GameConfig, Modexa tells you which config of the pack was chosen for your build (e.g. *Gta Config v34 for v 1.0.3407*). If your game build is older than every GameConfig in the pack, nothing is installed and Modexa asks you to update the game first (e.g. from [gameever.ir](https://gameever.ir)) — a config made for another build would stop the game from starting. **Revert** removes everything Modexa did in one go.

Modexa also notices when a Mod Runner pack changed on the server even though your game version didn't — the step's
button then becomes **Update**. After a game update it checks whether the pack has the runner for the new version and
whether the GTA V pack holds a GameConfig for the new build (a GameConfig is only ever updated when the game build changed). Menyoo and the Addon Spawner are checked every 30 days, and updating them keeps your saves.
Steps that are already in the game folder but were installed by another tool are marked *Found — not by Modexa*.

### Editable `update.rpf`, created automatically
`gameconfig.xml`, add-on mods and most OIV packages need an editable copy of the game's
`update\update.rpf` in the `mods` folder. Modexa makes it itself, exactly like OpenIV's
"Copy to mods folder": the archive is copied to `mods\update\` and converted to the OPEN format.
The decryption keys come from **your own** `GTA5.exe` / `GTA5_Enhanced.exe`; the original game
files are never modified.

### Install OpenIV packages (`.oiv`, `.oivs`) — free
On a GTA V page, under **Install mods**, drag an `.oiv` onto the drop zone or choose the file.
Modexa shows the package's icon, name, version, author and the disk space it needs, asks for
confirmation, and installs it with a single progress bar (copying game archives, then installing
files), the time left and the file being worked on:

- the package is read straight from the `.oiv` — nothing is extracted first, so even multi-GB packages
  start instantly;
- a mod split into parts (`Package.1.oiv`, `PART ONE`, `p2`, `(3 of 4)`…) can be chosen or dropped
  together: the parts install in order and show as one entry ("Mod · 3 parts") that opens to its parts;
  each part can be removed on its own, or all parts at once;
- files for `update\`, `x64\` or any `.rpf` always go to the `mods` folder (never into the original
  game files);
- archive operations at any nesting depth: add / replace / delete files (binary, resource and nested
  `.rpf`), XML edits (add *First / Last / Before / After*, replace, remove) and text edits (add,
  insert, replace, delete), and deleting files or whole folders on disk (put back on removal);
- several packages at once open a tick list: choose which to install (optional files, or alternatives that
  must not be installed together); parts always install in their order;
- a mod's own OpenIV *uninstaller* package is recognised and never installed (in Modexa a mod is removed
  with **Remove mod**);
- `.oivs` "super" packages install with their default selection;
- if something fails part-way, everything already done is rolled back.

### Remove any mod — free
Every install is recorded precisely: the original of each file it changed, a fingerprint of what it
wrote, every individual XML/text edit, and the folders it created. **Remove mod** plays this back in
reverse:

- a file nobody changed since is restored exactly (byte for byte);
- a shared file such as `dlclist.xml` only loses *this* mod's edits — other mods' entries stay;
- if a mod installed later replaced the same file, it inherits the original, so removing mods in
  **any order** always ends at the true original;
- archive copies in `mods\` that were made for the mod and that nothing else uses are deleted as a
  whole, giving the space back; the game reads its own originals again. A copy someone changed with
  another tool (e.g. OpenIV) is never deleted silently — Modexa offers it for clean-up instead;
- for copies made from the game, no backup copies are stored: the original files are read back from
  the game's own (encrypted) archives when needed;
- folders the mod created are removed when empty; if the game is running (files locked), Modexa says
  so, and pressing Remove mod again finishes the job.

The **Installed mods** list on each game page shows what is installed there — mods and prepare steps —
each with its own **Remove mod** button. **My Mods** shows everything installed on every game in one place,
with the same buttons. Tick several mods (or **Select all**) to disable, enable or remove them together.
Filter chips (OIV Setup, Add-on, Script, ASI, Core Mods…) and a search box find a mod quickly in a long list; a small note
can be added to any mod. A mod whose files are no longer in the game (another tool, a restored backup) is shown dimmed
and can be taken off the list with one click.

The list stays with the game: a copy or a restored backup of the game folder shows its own mods — for example
after restoring with [GTA V Backup Manager Pro](https://rockstargame.ir/shop/games/virtual-products/applications/gta-v-backup-manager-pro/).

### Cyberpunk 2077 — free
Install a Cyberpunk 2077 mod straight from its `.zip` / `.rar` / `.7z` or folder: Modexa recognises the game's own
folders inside it (`archive`, `bin`, `r6`, `red4ext`…), picks the version made for your game's patch when a mod
comes in several, shows what goes where, and copies it in. The Mod Runner is matched to your patch too — and nothing
is installed when your patch isn't one Modexa knows. Anything Modexa can't be sure about is never installed.

### GTA IV — free (Complete Edition 1.2.0.59)
Modexa works with GTA IV Complete Edition **1.2.0.59** only (the page says so, and nothing is prepared or installed on another
build). Mods are read by their structure and by how their files belong together: a picture of the game folder (FusionFix,
Script Hook .NET) goes in as it is; an ASI plugin with its settings and side folders stays together — in `plugins` when
FusionFix is installed, else next to the game; game data goes into `update` when FusionFix reads it. OpenIV packages that
change loose files install too. Anything uncertain gets its own row: choose where it goes, change the place of any part, or leave a part out. Files made for the game's archives (`.img`) can be installed too.

### Red Dead Redemption 2 — free
A mod folder of Lenny's Mod Loader (the one holding `install.xml`) goes into the game's `lml` folder as a whole, and what comes
with it — an ASI plugin and its settings, a data folder — goes into the game folder. A **Suggested mods** tab offers free mods
such as the Persian patch by FarsiSaz.

### Several mods at once
Give Modexa several mod files (or folders, or archives) together and it shows one list, everything ticked: untick what
you don't want and install all with one button. This works on every game that installs mods from files.

### Every game page: three tabs
**Prepare for mods**, **Installed mods** and **Suggested mods** (boxes with a short text and a one-click install or a
link to the mod's page). Under the game folder, **Don't have the game? Click here!** opens a web search for downloading it.
The latest articles of WTMod.com slide along the top, banners and the suggested mods are chosen on the site, and a wide
banner floats at the bottom — all of it managed from the site, per game, with sensible built-in defaults when the site has nothing to say.
**Buy Pro** (Free and Plus) shows what Pro gives.

### Free Modexa mods
Modexa packages (`.mxa`) published as free mods install in every edition, no license needed — on every
supported game.

### Turn mods off and on — free
**Disable** takes a mod out of the game without forgetting it: it is removed exactly like *Remove mod*
(the game is truly back to how it was without it), and Modexa keeps a link to the mod file. **Enable**
installs it again from that file. Nothing is hidden or renamed inside the game folder, so this is a
safe way to find which mod causes a problem: turn mods off, test the game, turn them back on.
If the mod file was moved or deleted in the meantime, Modexa asks for it.

### Also
- Every game has its own look: its artwork on the home card and, faintly, behind its page.
- **Open folder** next to every game path opens it in File Explorer.
- When the game is open (even in the background), Modexa says so and can close it with one click.
- A mod file opened from Explorer is never installed unseen: its name and details are shown first.
- Drag a mod file onto the window or double-click an `.mxa` in Explorer: Modexa opens the right
  game page and installs it there.
- English and Persian (Vazirmatn font), dark interface; Plus and Pro add gold themes with animated
  gold threads. Licensed users can pick their theme (Free cyan, Plus gold, Pro black and gold) from the
  title bar.

## Editions

| | Free | Plus | Pro |
|---|:-:|:-:|:-:|
| Prepare every supported game for mods | ✅ | ✅ | ✅ |
| Automatic editable `update.rpf` | ✅ | ✅ | ✅ |
| Install OpenIV packages (`.oiv`, `.oivs`) | ✅ | ✅ | ✅ |
| Remove mods (exact, any order) | ✅ | ✅ | ✅ |
| Disable / enable mods, bulk actions | ✅ | ✅ | ✅ |
| Cyberpunk 2077, GTA IV and Red Dead Redemption 2 mods from archives, folders and files | ✅ | ✅ | ✅ |
| Licensed Modexa mods (`.mxa`) from [WTMod.com](https://wtmod.com) | — | ✅ | ✅ |
| Clean launch (safe for GTA Online) and one-click revert | — | ✅ | ✅ |
| Install any other mod: `.zip` / `.rar` / `.7z` packs, folders, add-ons, script mods | — | — | ✅ |
| Theme | Dark / cyan | Choose: cyan or gold | Choose: cyan, gold or black + gold |

The download here is the **Free** edition. A license upgrades the *same* installation to Plus or Pro,
and updates always come through this build, so a license keeps working after updating.

## Building from source

Requirements: Windows, .NET SDK 8 (pinned in `global.json`).

```powershell
dotnet build Modexa.sln -c Release
dotnet test tests\Modexa.Core.Tests
```

The public source builds the Free application. The licensed engine, the `.mxa` packer and the
server components are not part of this repository. Third-party binaries that official builds embed
(OpenIV mods-folder loader, the archive key bundle) are not committed either; without them a source
build can't create the editable `update.rpf` by itself.

Settings and logs live in `%LocalAppData%\Modexa`; each game's installed-mods list stays with that game. Put an empty
`portable.txt` next to `Modexa.exe` to keep it next to the program instead.

## Thanks

Modexa would not exist without these projects and people. Thank you:

- **[Pouria S Modding](https://www.youtube.com/@PouriaSModding)** (YouTube) — specialist consultant on the mod installation process; his guidance and experience helped shape how Modexa installs mods.
- **[CodeWalker](https://github.com/dexyfex/CodeWalker)** by dexyfex — the reference for GTA V
  RPF7 archives; Modexa's archive conversion follows its approach and uses its key bundle.
  The NG/AES archive cryptography is by **Neodymium** (MIT).
- **[CodeWalkerProjects](https://github.com/crxhvrd/CodeWalkerProjects)** by crxhvrd — its standalone
  OIV installer and uninstaller were the guide for Modexa's OIV support: copying archives to the
  mods folder and converting them to OPEN, the `.oivs` format, smart XML/text reversal on uninstall.
- **OpenIV** (and **OpenIV.asi / OpenRPF**) — the `mods` folder convention, the OIV package format
  and the runtime hook that makes modding GTA V possible.
- **RPFXplorer** (lucienlmy, MIT) — a clean RPF7 format reference.
- **ScriptHookV** (Alexander Blade), **ScriptHookVDotNet**, **Menyoo** (MAFINS), the heap and packfile
  limit adjusters, and the community `gameconfig.xml` authors.
- **CLEO**, **Lenny's Mod Loader** and **Mod Loader** (thelink2012) for GTA San Andreas.
- **[SharpCompress](https://github.com/adamhathcock/sharpcompress)** (MIT) — RAR/ZIP/7z extraction.
- Fonts: **Vazirmatn** (Saber Rastikerdar), **Chakra Petch** (Cadson Demak), **Rajdhani** (Indian
  Type Foundry), all SIL OFL 1.1.
- **[WTMod.com](https://wtmod.com)** — the free prerequisite packs Modexa installs.

Full notices: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) and [docs/CREDITS.md](docs/CREDITS.md).

---

Modexa is a third-party tool and is **not affiliated with or endorsed by Rockstar Games or
Take-Two Interactive**. All trademarks belong to their respective owners. See [LICENSE](LICENSE).

Developed by [cloudtart.com](https://cloudtart.com) · Made for [wtmod.com](https://wtmod.com)
