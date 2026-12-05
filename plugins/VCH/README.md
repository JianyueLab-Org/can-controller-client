# VCH for vatSys

Virtual Controller Helper, ported to [vatSys](https://virtualairtrafficsystem.com/) from the EuroScope plugin [DrFreas/VCH](https://github.com/DrFreas/VCH) (v0.8.6, Jan Fries, GPL v3).

It adds label items that remind you of pending requests, hold-short instructions, landing clearances and anything else you want to remember about a flight. You put the items in your profile's `Labels.xml` (ASD and Ground/ASMGCS labels) and, display only, in `Strips.xml`.

## Features

The features follow the original:

- **Pending requests**: Clearance (green), Startup (yellow), Pushback (yellow), Taxi (orange), Departure (red).
  - Shown as `R1C` (or `C1` for the short item). The number is the order in which requests of that type came in.
  - The request time item shows the minutes since the request: grey, then yellow after 2 min, red after 5 min.
  - Blinks in its colour about every 5 seconds. Blinking can be switched off.
  - Removed automatically when the clearance flag is set, when the ground state reaches the requested one, when the aircraft moves (GS > 20 kt, or > 50 kt for a departure request), when someone else tracks it, or 30 minutes after the aircraft was last seen.
- **Hold short**: up to 5 characters. The menu has a text box and one-click entries for the runways of the departure and destination airports. The original only planned this feature.
- **CTL** (cleared to land): shown within 40 NM of the destination at 40 kt or more, for aircraft you track. Red until you click it, then green. Blinks inside the CTL blink distance. Cleared automatically after landing.
- **CFT** (cleared for takeoff): shown while the aircraft is in state DEPA, within 2 NM of its origin and slower than 30 kt.
- **Reminder**: a personal on/off flag with configurable texts (`@` / `_`).
- **Ground list** (new in this port): a EuroScope-style list window, see below.
- **Saved state** (new in this port): everything is kept in `%APPDATA%\VCH\state.txt` and restored after a disconnect or a vatSys restart (see below).
- **Ground state** (new in this port): EuroScope has ground states (STUP/PUSH/TAXI/DEPA) and a clearance flag built in. vatSys has neither, so VCH keeps its own, set from the request menu. They drive the automatic request clean-up and the CFT flag the same way the EuroScope ones did.

## Installation

vatSys loads plugins from two places, and VCH works from either:

| Location | Loaded for |
|---|---|
| `<vatSys>\bin\Plugins\VCH\VCH.dll` | every profile |
| `<profile>\Plugins\VCH\VCH.dll` | that profile only |

Download `VCH-<version>.zip` from [Releases](https://github.com/Jurinas-vatsys-plugins/VCH/releases) and extract its `VCH` folder into one of them.

Installing in both places is safe, because only one copy runs. Restart vatSys afterwards.

## Label items

Add the items to any `<Label>` in `Labels.xml`:

| Type | Original EuroScope item | Click |
|---|---|---|
| `VCH_REQ` | Pending request | Left: request menu. Right: ground state menu |
| `VCH_REQ_SHORT` | Pending request (short) | same |
| `VCH_REQ_TIME` | Pending request time | same |
| `VCH_HOS` | Active Hold Short | Left: hold short menu |
| `VCH_CTL` | Pending Landing Clearence | Left: switch CTL |
| `VCH_CTL_ACTIVE` | CTL flag only when active | Left: switch CTL |
| `VCH_CFT` | Cleared For Takeoff | |
| `VCH_REM` | Reminder | Left: switch reminder |
| `VCH_REM_ACTIVE` | Reminder only when active | Left: switch reminder |
| `VCH_STATE` | *(new)* ground state: `CLR`, `STUP`, `PUSH`, `TAXI`, `DEPA` | Left/Right: ground state menu |

VCH only handles a mouse button that the item leaves unassigned. Leave `LeftClick` / `RightClick` empty for the VCH functions. A button you set yourself, for example `LeftClick="Label_Move"`, keeps its vatSys function.

Example for a ground label line:

```xml
<Item Type="LABEL_ITEM_ACID" LeftClick="Label_Move" MiddleClick="Label_Extend_Toggle" RightClick="Label_ACID_Menu"/>
<Item Type="VCH_REQ" LeftClick="" MiddleClick="" RightClick="" LeftPadding="1"/>
<Item Type="VCH_REQ_TIME" LeftClick="" MiddleClick="" RightClick="" LeftPadding="1"/>
<Item Type="VCH_HOS" LeftClick="" MiddleClick="" RightClick="" LeftPadding="1"/>
```

Example for an arrival/tower label:

```xml
<Item Type="VCH_CTL" LeftClick="" MiddleClick="" RightClick="" LeftPadding="1"/>
<Item Type="VCH_REM_ACTIVE" LeftClick="" MiddleClick="" RightClick="" LeftPadding="1"/>
```

In `Strips.xml` the same types work as `<StripItem Type="VCH_REQ"/>`, but display only: vatSys does not pass clicks on plugin strip items to plugins.

## Request menu

- **Clearance / Startup / Pushback / Taxi / Departure** set the request, replacing any earlier one. An option is greyed out when the aircraft is already there (original: "Aircraft already cleared!" etc.). The current request is ticked.
- **No request** removes it.
- **Sequence** (new in this port): with a request pending, the menu shows its place in the queue, e.g. *Sequence C2 of 4*. Type a new place and press Enter to move the request there (the requests from that place on move down one), or use Move to first / up / down / to last. Only the queue number changes. The request time item still shows the real waiting time.
- **Ground state ▸**: *Cleared (CLR)*, *No state / STUP / PUSH / TAXI / DEPA*, *Reset all VCH data* for this flight. Choosing a state also sets the clearance flag.
- For an aircraft tracked by someone else, the menu only says so (original behaviour).

## Ground list

**Windows > VCH Ground List** (main window or ASMGCS window) opens a list of every aircraft on the ground, in a vatSys-style window frame (border, title bar and buttons like vatSys' own windows) with a solid background, or see-through over the radar like the EuroScope departure list. It reopens by itself at start-up if it was open.

| Column | Shows | Click |
|---|---|---|
| `#` | Place in the list | **Insert**: type a number and press Enter to move the aircraft there (the others move down one), or Move to top / up / down / to bottom |
| `C/S` | Callsign | Same as `#` |
| `TYP` `ADEP` `ADES` `RWY` `SID` | From the flight plan | |
| `STS` | `CLR`, `STUP`, `PUSH`, `TAXI`, `DEPA` | Ground state menu |
| `REQ` `T` | Pending request and its age | Left: request menu. Right: ground state menu |
| `HS` | Hold short | Hold short menu |

- New aircraft join at the bottom. An aircraft that takes off leaves the list after 20 seconds. One that disconnects keeps its place for 30 minutes and comes back where it was.
- Drag the title bar to move the list. Right-click the title bar to set the background (100 % by default, down to transparent), or to close it. `X` closes it too.
- `F` at the left of the title bar sets the airport mode and the columns. An aircraft counts as at an airport within 6 NM of it.
  - AUTO: logged in as DEL, GND (or RMP) or TWR, the airport is the first four letters of your callsign (`ZBAA_GND` → ZBAA). As APP, CTR (or not connected), every airport that has a DEL / GND / RMP / TWR sector in the profile.
  - Manual: the airports made active in the airport window (none active = every airport).
  - Columns: untick one to hide it (e.g. ADEP). The menu stays open while you tick. C/S is always shown. The choice is saved in `GroundListColumns.txt` in the plugin folder, next to `VCH.dll`; delete it to show every column again.
- The airport button (a ring with a runway through it) right of `F` opens the airport window: the same airports AUTO uses for APP / CTR, each with an *Active* toggle. Toggling one switches to Manual. The window stays above vatSys while vatSys is in front, and minimises or drops behind another program together with vatSys.
- The list stays on top of the vatSys windows while vatSys is in front; when you switch to another program it goes behind that program with vatSys. Switch this off with *Always on top* in the title bar menu.
- Colours are set in Settings > VCH > *Ground list colours* (also from the title bar menu). Background, title bar, title text, column headers, text, departure / arrival callsigns and each state (CLR, STUP, PUSH, TAXI, DEPA) can be a colour of your choice, a vatSys colour, or the plugin default. By default the list text and callsigns are dark blue (0,40,150) and the column headers blue (0,64,128); background, title bar and title text follow the vatSys colours. REQ and HS use the request and hold short colours.
- Setting STS ends the matching request at once: CLR ends a C request, STUP / PUSH / TAXI / DEPA end the request of that stage and of every earlier one (e.g. TAXI also ends a pending C, S or P). Request menu options that are already done are greyed out.
- STS, REQ and HS are the same data as the label items, so the list and the labels always agree.

## Saved state

Requests, ground states, CLR, hold short, CTL, reminders and the ground list order are saved to `%APPDATA%\VCH\state.txt` every 5 seconds when something changed, and loaded when vatSys starts. A record is dropped once its aircraft has not been seen for 30 minutes, both while running and when loading, so old sessions clean themselves up. The file can be deleted at any time; Settings > VCH > Clear All empties it as well.

## Settings

**Settings > VCH** in the main window. Every option of the original `.vch` commands is a setting here. Changes apply immediately and are saved to `%APPDATA%\VCH\settings.txt`.

| Original command | Setting |
|---|---|
| `.vch blink [on/off]` | Blinking |
| `.vch option rqX on/off` | Request menu options |
| `.vch leadzero rqX 1/2/3` | Leading zero: Never / Always / From 10 |
| `.vch ctldist`, `.vch ctlblinkdist`, `.vch ctlspeed` | CTL distance / blink distance / speed |
| `.vch ctltrack` | CTL needs tracking |
| `.vch cftdist` | CFT distance |
| `.vch reminderon` / `reminderoff` | Reminder on / off text (max 20) |
| `.vch color X RRRGGGBBB` (`001001001`, `002002002`) | Colours: Choose Colour / vatSys Colour / Plugin Default |

"Clear All" removes every request and flag.

## Differences from the EuroScope version

- No `.vch` chat commands, because vatSys has no plugin command line. The Settings window replaces them. The debug commands (`debug`, `data`, `track`, `ctlcrit`, `stats`) and `.vch release` were dropped. Use vatSys' own track release.
- No online version check. The plugin makes no network requests.
- Requests, hold short, CTL and reminders are kept locally in VCH, not in EuroScope strip annotations, so they are not shared with other controllers. In the original, request sync was also disabled.
- Ground state and clearance flag are VCH's own (see above).
- Distances to and from airports are direct (great circle) from the airport reference point in the profile.

## Troubleshooting

VCH writes a short trace of list and menu clicks to `%APPDATA%\VCH\debug.log` (restarted at 512 KB). If vatSys closes unexpectedly, the last lines of that file show what VCH was doing.

## Building

```powershell
dotnet build -c Release                      # bin\Release\net472\VCH.dll + dist\VCH-<version>.zip
dotnet build -c Release -p:VatSysBin="C:\Program Files (x86)\vatSys\bin"
```

Targets .NET Framework 4.7.2 and references `vatSys.exe` from `VatSysBin`, by default `G:\vatSys\vatSys\bin`. The result is a single DLL with no extra dependencies.

## License

GPL v3, like the original. See `LICENSE`.
