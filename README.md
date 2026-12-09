# Atlas App Catalog

A standalone Windows "mini app store" that sits on top of the package managers you already have.
Browse a curated catalog, see every app installed on the PC that a package manager can act on,
find out what is outdated, and install / update / uninstall — with a scheduled background update
check and toast notifications.

Atlas is an Avalonia desktop app on .NET 8. One self-contained `Atlas.exe`, no runtime to install,
no service, no account, no telemetry. It drives **winget**, the **Microsoft Store**, **Chocolatey**,
**Homebrew** and **APT** — whichever are present — and never invents a package id.

![The grid](docs/screenshots/atlas-grid.png)

## Why

winget can upgrade everything on a machine, and that is exactly the problem: it is all or nothing,
on the command line, with no memory of the one app that must not move. Atlas adds the parts a
desktop actually needs — a list you can look at, a per-app decision, a *hold* that keeps badging an
update it will never apply on its own, and a scheduled check that tells you rather than surprises
you.

## Features

- **One catalog over many managers.** winget, Microsoft Store, Chocolatey, Homebrew and APT are
  queried together and merged; each action goes back to the manager that reported the app.
- **Knows what is already on the box.** Every installed app a manager can act on is shown beside
  the curated list, de-duplicated against it and categorised best-effort.
- **Real update detection.** Per-manager outdated commands, not version-string guesswork, with a
  one-click filter down to just what needs updating.
- **Hold an app at its version.** A held app keeps badging the update it is refusing — the point is
  to see the decision, not to hide it. Ships holding LightBurn and, on first sight, drivers and
  toolchains.
- **Scheduled checks.** Windows Scheduled Tasks that notify by toast, or install, on your cadence —
  including "run whether or not I'm logged on" and "catch up after a missed start".
- **Bulk uninstall.** Every installed app in one list with filter, sort, multi-select and the
  vendor's own uninstall semantics.
- **Close-apps / defer install UX.** `Atlas.Deploy.exe` is a PSADT-style runner that detects an app
  blocking its own upgrade via the Windows Restart Manager and offers to close it, or defer.
- **Your apps, not someone else's.** Atlas ships a deliberately small starter set; your own
  catalog lives in a customization file that Atlas never writes to, so it survives every upgrade.
  Add, rename, re-categorise, hold or remove any app — an edit, not a rebuild.

## Install

Grab the MSI from the [latest release](../../releases/latest) and run it:

```powershell
msiexec /i Atlas-1.6.0.msi /qn /norestart                            # Start menu + desktop icon
msiexec /i Atlas-1.6.0.msi /qn /norestart INSTALLDESKTOPSHORTCUT=0   # Start menu only
```

The desktop-shortcut choice is **remembered** — it is recorded under
`HKLM\Software\Atlas\AppCatalog\DesktopShortcut` and read back on the next install, so an upgrade
will not put the icon back on a machine that opted out. Pass the property again only to change the
answer. Because the package is per-machine the icon lands on the all-users desktop
(`C:\Users\Public\Desktop`).

Windows 10 1809 or later, x64. winget ships with Windows; Chocolatey and the rest are optional —
a manager that is absent simply contributes nothing.

## The two surfaces

**Explorer** — category rail, app list, detail pane. The rail leads with *All apps*, and each
category carries an amber badge for how many of its apps need updating beside the grey total.

![The explorer](docs/screenshots/atlas-explorer.png)

A row that needs an update gets an amber accent bar and an amber status; a *held* row gets the same
treatment in slate, so "will be updated" and "deliberately will not be" never look alike.

**Grid** — category-grouped tiles with the action right on the tile (the first screenshot above).

**Installed** — everything Windows reports as installed, not just the catalog: name, version,
publisher, size, install date and scope, with filter, four sort orders, a catalog-only switch, and
single or multi-select uninstall.

![Installed apps](docs/screenshots/atlas-installed.png)

**Settings** — schedule, notifications, tray, catalog, logging and exclusions.

![Settings](docs/screenshots/atlas-settings.png)

## Build

```powershell
dotnet build Atlas.sln -c Release           # all three projects
dotnet test tests\Atlas.Tests               # 306 unit tests
.\scripts\Build-Atlas.ps1                   # self-contained exe -> artifacts\Atlas\
.\scripts\package-atlas.ps1 -Version 1.6.0  # the MSI -> out\
```

Packaging additionally needs the WiX 5 CLI:

```powershell
dotnet tool install --global wix --version 5.0.2
```

WiX 6/7 refuse to build without the paid OSMF EULA (`WIX7015`), so do not install bare `wix`.

`Build-Atlas.ps1` also builds `Atlas.Deploy.exe` and copies it **beside** `Atlas.exe`. That
adjacency matters: with the deploy exe missing, Atlas silently falls back to calling the package
manager directly and you lose the close-apps / defer UX. Override the lookup with the
`ATLAS_DEPLOY_EXE` environment variable.

Atlas multi-targets `net8.0` and `net8.0-windows10.0.17763.0`. Windows-only code (toasts, tray)
sits behind `#if WINDOWS` and compiles to a documented no-op on the plain TFM, so check both
targets build after touching those paths.

| Path | What it is |
| --- | --- |
| `src/Atlas/` | The Avalonia app (`Atlas.exe`). MVVM via CommunityToolkit.Mvvm. |
| `src/Atlas.Deploy/` | The deploy runner (`Atlas.Deploy.exe`): close-blocking-apps, defer, progress, reboot prompt. |
| `src/Winstall.Core/` | The package-manager engine: search, install, upgrade, uninstall, installed-app detection, Restart Manager blocker detection, scheduled tasks. |
| `tests/Atlas.Tests/` | Unit tests for Atlas-owned logic (settings, schedule mapping, catalog, detection, pins). |
| `packaging/Atlas.wxs` | WiX 5 MSI definition. |
| `scripts/` | Build and packaging scripts. |

Tagging `vX.Y.Z` runs the release workflow, which tests, builds the MSI and attaches it to the
GitHub release. Version truth is the **git tag**, not the `<Version>` in the csproj.

## Command line

`Atlas.exe` runs headless — no window at all — for the scheduled task:

| Argument | Behaviour |
| --- | --- |
| `--check-updates` | Count available updates; toast if any (throttled to one per 6h). Installs them too when auto-install is on. |
| `--update-all` | Apply every available update regardless of the auto-install setting. Held and excluded apps are skipped. |

Both exit **0** when the run completed — including when updates were found — and **99** only on an
unhandled error. Finding updates is not a failure, so do not treat a non-zero exit as "updates
pending".

`Atlas.Deploy.exe` takes `--spec <file.json>` (a serialized `DeploymentSpec`), or the shorthands
`--winget <id>`, `--msi <path>`, `--exe <path>`, plus `--silent`. Bad usage exits `2`.

## The catalog

The catalog loads in two layers.

**The starter set** is compiled into the build: 25 common Windows apps, nothing held, no personal
picks. It is what a stranger sees on first run, and it keeps moving with each release.

**Your customization file** is `%APPDATA%\Atlas\catalog.custom.json`, layered on top. Atlas writes an
empty, commented template there the first time it runs and **never touches the file again**, so
your edits survive every upgrade while the list underneath stays current. **Catalog** in the
toolbar re-reads it without restarting; the folder button opens the directory.

Every row is matched on `wingetId`, case-insensitively, and does one of three things:

| In the file | What happens |
| --- | --- |
| An id Atlas does not ship | **Added** to the catalog. `displayName` is required; everything else is optional. |
| An id Atlas does ship | **Overridden** field by field - only the fields you list change, so renaming an app does not clear its icon. |
| `"remove": true` | **Dropped** from the catalog. Removing an id that isn't there is a no-op, not an error. |

```json
{
  "version": 1,
  "apps": [
    { "wingetId": "BlenderFoundation.Blender", "displayName": "Blender", "category": "Maker & creative" },
    { "wingetId": "LightBurnSoftware.LightBurn", "displayName": "LightBurn", "pinned": true },
    { "wingetId": "Spotify.Spotify", "category": "Media & music" },
    { "wingetId": "Syncthing.Syncthing", "remove": true }
  ]
}
```

A fuller, commented example is in [`docs/example-catalog.custom.json`](docs/example-catalog.custom.json)
- copy it to `%APPDATA%\Atlas\` and edit. Field reference:

| Field | Meaning |
| --- | --- |
| `wingetId` | The package id. Verify it with `winget show --id <id> --exact` before adding it - Atlas never guesses ids. Required. |
| `displayName` | The name on the tile. Required when adding a new app. |
| `category` | Any string; a new one becomes a new section, appended after the existing ones. Defaults to `Other`. |
| `glyph` | An emoji, used when there is no bundled icon. |
| `iconKey` | Names a PNG from the bundled pack in `src/Atlas/Assets/icons` - e.g. `"blender"`. |
| `source` | `winget` (default) or `msstore`. |
| `vendor`, `aboutUrl` | Shown in the detail pane. |
| `pinned` | `true` holds the app: it still badges, but no automatic path will update it. |
| `remove` | `true` drops an app Atlas ships. |

Comments and trailing commas are allowed, and unknown fields are ignored.

Atlas is deliberately hard to break here:

- A row with no id is skipped, as is a new app with no name, and the status line says how many.
- A file that is malformed, or whose `version` is newer than the build understands, is ignored
  entirely in favour of the layer below it - the status line says why.
- A customization file that would leave **no apps at all** is treated as a mistake and ignored, so
  a stray `remove` cannot empty the store.

The status line always names what is in use - `25 apps from the built-in catalog plus
catalog.custom.json (12 added, 1 changed)` - so a mistake shows up as a message rather than as apps
silently going missing.

### catalog.json, the older full-replacement file

A `%APPDATA%\Atlas\catalog.json` is still read if one exists, and **replaces** the starter set outright
rather than layering over it; the customization file is then applied on top of that. Earlier
versions of Atlas seeded this file from the built-in list on first run. That is no longer done,
because a seeded copy stops tracking the shipped catalog the moment it is written - which is
exactly what the customization file exists to fix. If you have one, you can keep it, or move its
apps into `catalog.custom.json` and delete it.

Written glyphs come out as escaped surrogate pairs (`"\ud83c\udfa5"`); that is just how
`System.Text.Json` writes astral-plane characters. Pasting a real emoji into the file works too.

## Apps detected on this PC

Beside the curated list Atlas shows the other half: everything installed on this machine that a
package manager can actually act on, so one list answers both "what could I install" and "what do
I already have".

They come from the same `winget list` / `choco list` calls update detection was already making, so
detection costs nothing extra — the names and sources were simply being thrown away before.

- **Only manageable apps.** A row with no source is an uninstall-registry entry no manager claims;
  it cannot be installed, upgraded or uninstalled through one, so it would get buttons that do
  nothing. On a typical box that is most of the registry. The **Installed** surface still lists
  everything.
- **The catalog wins on duplicates.** A detected app is dropped when it matches a catalog app by id
  or by name, compared in a normalised form — lower-cased, Chocolatey's `.install` / `.portable`
  suffix removed, separators dropped. That is what collapses the Store's `XPDM1ZW6815MQM` and
  Chocolatey's `vlc` into the catalog's `VideoLAN.VLC` instead of giving VLC three tiles. The same
  key collapses one app reported by two managers.
- **Categories are a best-effort guess.** `DetectedAppClassifier` maps an id to one of the existing
  categories; runtimes, redistributables and package-manager plumbing go to **Runtimes &
  components**; anything no rule places goes to **Detected on this PC**. That last category is
  deliberately visible rather than a quiet dump into Utilities — an unplaced app should look
  unplaced, and it shows which rules are worth adding.
- **Initials instead of an icon.** A detected app has no bundled art and no hand-picked glyph, so
  the icon chip shows its monogram — different per app, unlike the one package emoji they would
  otherwise share.
- **Drivers and toolchains ship held.** ViGEmBus, PhysX, VS Build Tools and WSL are held the first
  time they are seen: visible, badged, updatable by hand, but never changed by `Update all` or the
  scheduled task. Everything else detected is updated like any catalog app.
- **Held once, not every launch.** Each id is recorded in `DetectedSeen` the first time it is seen,
  so an app you deliberately unhold stays unheld — and an app installed next month still gets its
  default hold.
- **Uninstalling does not make the row vanish.** A detected app keeps its tile for the session,
  showing `Install`, so the thing you just clicked does not disappear under the cursor and a
  mistake is immediately undoable. It is gone at the next start.

## Update detection

Every package manager present on the box is asked what it has installed and what it has a newer
version for; the answers are merged and the tiles badge from that. Each manager has its own
outdated command, so nothing here guesses:

| Source | Installed | Outdated |
| --- | --- | --- |
| winget | `winget list` | `winget upgrade` |
| Microsoft Store | — | — (covered by `winget upgrade`) |
| Chocolatey | `choco list` | `choco outdated -r` |
| Homebrew | `brew list --versions` | `brew outdated --json=v2` |
| APT | `dpkg-query -W` | `apt list --upgradable` |

A manager that is absent, slow or erroring contributes nothing rather than failing the check, and
each update is performed by the manager that reported it. Pinned Chocolatey and Homebrew packages
are skipped — a pin exists to stop upgrades. APT's upgradable list is read, not refreshed:
`apt-get update` needs root and a network round trip, so refreshing is left to the user.

Chocolatey actions need an elevated process — an unprivileged run records those as failures and
carries on with the rest.

### Filtering to what needs updating

The **"N updates available"** chip in the toolbar is a button: click it and the catalog collapses to
just the outdated apps, with categories that have nothing outdated dropped rather than left as empty
headers. The chip inverts and grows an x while the filter is on; click it again to get everything
back. The category you were in and the app in the detail pane are kept where the filter still
contains them.

It is a **view filter only**. The badge counts and `Update all` are both selected from the full tile
list, so narrowing what you are looking at never changes what an update run would take. The filter
clears itself on a new search (the fresh tiles have not been checked yet) and when the last update
is applied — otherwise the chip would vanish with the filter still on, leaving an empty catalog and
nothing to click.

Where a version comparison is unavoidable, `Winstall.Services.VersionCompare` normalizes to the
leading numeric run padded to four components. It is deliberately conservative: an unknown version
on either side shows no update, and a beta never offers an upgrade to its own release.

## Installed apps

The **Installed** surface reads the four uninstall hives (`HKLM` and `HKCU`, native and
`WOW6432Node` views) and applies the same exclusions Add/Remove Programs does — no `DisplayName`,
`SystemComponent=1`, entries with a `ParentKeyName`/`ParentDisplayName`, and update/hotfix release
types — then de-duplicates on name+version, keeping the row that knows how to uninstall itself. The
scan runs the first time you open the surface, not at startup; **Rescan** repeats it.

Uninstall takes one of two paths:

- A row that matches a catalog app goes through its **package manager** on the shared install
  queue, so it gets the same deploy semantics as any other operation and the catalog tiles refresh
  afterwards. These rows carry a `catalog` badge.
- Anything else runs the command the installer registered. A `QuietUninstallString` is used
  verbatim; an `msiexec` line is rewritten to `/x <product code>` plus `/qn /norestart`. Other EXE
  uninstallers are run as registered, so the vendor's own UI appears — bolting guessed silent
  switches onto an arbitrary uninstaller is how you get one that hangs forever.

Entries that register no usable uninstall command at all (store stubs, `msiexec` lines with no
product code) show no button rather than one that cannot work. Exit code `3010` is reported as
"uninstalled, reboot needed"; `1602`/`1223` as cancelled.

## Scheduling

The Settings surface registers Windows Scheduled Tasks that run `Atlas.exe` headless.

| Task | Runs | Purpose |
| --- | --- | --- |
| `Atlas Update Check` | `--check-updates` | Detect and notify. Read-only. |
| `Atlas Update Install` | `--update-all` | Install everything outdated. Only when the check is split out and auto-install is on. |

By default one task does both on one cadence. Turning on **"Check often, install on the schedule
above"** splits them, because the two want opposite cadences: you want to be told promptly, but you
want installs confined to one quiet window, and a single task can only ever be a compromise. The
check is cheap, so it defaults to every 4 hours.

Two options cannot be expressed as `schtasks` flags at all, so a task that needs them is registered
from task XML instead:

- **Run whether or not I'm logged on** — an S4U principal, so still no stored password. A toast
  cannot appear with nobody signed in, so this mainly matters for the install task.
- **Run as soon as possible after a missed start** — on by default. Without it a machine that is
  never awake at the scheduled time never updates, and nothing tells you.

If XML registration fails, Atlas falls back to the flag form and says which options were lost: a
task with the wrong options beats no task.

A headless install stands down when an Atlas window is open — both would be driving the same
package managers at once, and the window's own queue has the better claim because someone is
watching it. The check still runs; it is read-only. The flag is a named kernel slot, not a lock
file, so a crash cannot leave it stuck.

## Holding an app at its version

Some apps must not move on their own. LightBurn is the standing example: its version is matched to
the laser controller's firmware, so an automatic upgrade can take the cutter out of service.

A **hold** is deliberately not the same thing as an exclusion:

| | Excluded | Held |
|---|---|---|
| Shows a badge when a newer version exists | no | **yes** |
| Counted in "N updates available" | no | **yes**, and also counted as "N held" |
| Taken by **Update all** | no | no |
| Taken by the **scheduled task** / `--update-all` | no | no |
| Its own **Update** button still works | yes | **yes** |

In short: an exclusion means *stop telling me about this app*; a hold means *keep telling me, just
never act on it without me*. A held app reads `Held · 1.4.03 → 2.2.02` on its tile instead of
`Update · …`, and the toolbar shows a `1 held` chip next to the update count so the two numbers
reconcile — otherwise "14 updates available" followed by an Update all that moves 13 looks like a
bug.

Hold or release an app from its detail pane in Explorer. Holds live in `settings.json` under
`pins`, as plain winget ids (no `@version` form — holding is version-independent by definition;
skipping one bad release is what an exclusion entry is for).

**A hold can travel as catalog data.** Put `"pinned": true` on an app in your customization file
and it ships held to every machine that reads it; a one-time, versioned migration seeds it into
`settings.json` on machines that already have one, otherwise it would only ever reach brand-new
installs. The migration only ever *adds*, never removes a hold you set, and never re-adds one you
deliberately released. Unholding sticks. The starter set holds nothing - a hold is a decision about
one machine, so it belongs in your file, not in everyone's build.

## Settings

Everything lives on the Settings surface, stored in `settings.json`:

- Schedule, and whether a scheduled run installs or only notifies.
- Notification throttle in hours; `0` means notify on every check that finds something.
- Tray behaviour: minimise-to-tray, close-to-tray and start-hidden, all off by default. No tray
  icon is created unless one of them is on. Close-to-tray switches the app to explicit shutdown, so
  **Exit** on the tray menu becomes the way to quit — that switch happens only when the setting is
  on, so by default close still means close. Tray settings are read when Atlas starts.
- Catalog: which file is in use, reload, open folder.
- Log level and location.
- **Excluded apps**, which never badge and never join an update run. An entry may pin a version —
  `Mozilla.Firefox@128.0` excludes only that release, so one bad version can be skipped without
  giving up on the app.

## Logging

One levelled, timestamped log at `%APPDATA%\Atlas\atlas.log`, rotated to a single `atlas.old.log`
at 5 MB. Every engine line shown in the in-app log pane also goes to the file, so the pane you are
watching and the log you send afterwards say the same thing. Multi-line output is folded onto one
line, so one log line is always one event and the file stays greppable.

Logging failures are swallowed by design — a log that cannot be written must never be the reason an
install fails.

## Files it writes

| Path | Contents |
| --- | --- |
| `%APPDATA%\Atlas\catalog.custom.json` | Your catalog customizations. Created empty on first run, never written to again. |
| `%APPDATA%\Atlas\catalog.json` | Optional full replacement for the built-in list. Not created by Atlas. |
| `%APPDATA%\Atlas\settings.json` | Schedule, auto-install, holds, exclusions, last-check state. |
| `%APPDATA%\Atlas\atlas.log` | The levelled log; rotated to `atlas.old.log` at 5 MB. |
| `%APPDATA%\Atlas\scheduled-update.log` | One line per scheduled run. |
| `%APPDATA%\Atlas\Deploy\deploy.log` | Every `Atlas.Deploy.exe` run. |

Nothing else is written, and nothing leaves the machine. Atlas has no server side.

## Licence

MIT — see [LICENSE](LICENSE).

The bundled app icons under `src/Atlas/Assets/icons` are the respective projects' own logos,
included for identification only; each remains the property of its owner.
