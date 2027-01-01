# AgOpenWeb Screen &amp; Buttons Guide

This guide explains every icon and button on the AgOpenWeb screen and what it does. It's organized
by **where each control lives on screen**. Each picture has numbered markers; the list beneath it
tells you what each number does.

Some buttons are **greyed out / locked** unless this device is the one in control of the machine
(the "operator"). A tablet connected only to watch will see them disabled — this is a safety
feature, covered at the [end](#a-note-on-locked-greyed-out-buttons).

## Two looks

The layout button at the right of the top bar, beside Fullscreen, changes how the screen is laid out, and
**Screen &amp; Alerts → Look** does the same; every device keeps its own choice, and
the buttons do the same in both.

- **AgOpenGPS** (the usual): a solid frame round the map in AgOpenGPS's colours, with large buttons where
  AgOpenGPS has them: the menus down the left, contour, sections, U-turn and AutoSteer down the right with
  AutoSteer at the bottom, the field tools along the bottom, the GPS fix and the field at the top left and
  the speed at the top right. The menus and windows follow it: one list of large buttons with pictures, the
  configuration pages chosen from a column of pictures at the left, green for what is on, and the set and
  actual steer angle on the steering button. So do the question boxes, the cards, the steer wizard, the
  simulator bar and the on-screen keyboard and number pad: pale buttons with AgOpenGPS's tick and cross,
  salmon for what deletes.
- **AgOpenWeb**: floating bars over the map. The pictures below show this one.

## The whole screen

![Annotated overview of the AgOpenWeb screen](images/ui-overview.png)

**Top status bar:** ① Control role · ② Modules status · ③ Speed · ④ Heading · ⑤ Pause info line ·
⑥ GPS fix · ⑦ Fullscreen
**Left navigation bar:** ⑧ File menu · ⑨ Screen &amp; Alerts · ⑩ Tools · ⑪ Vehicle &amp; Tool ·
⑫ AutoSteer · ⑬ Field operations · ⑭ Field tools · ⑮ Network IO
**Map overlays:** ⑯ Roll gauge · ⑰ Camera pad · ⑱ Simulator bar

The **right navigation bar** and the **bottom field-operations bar** only appear once a field is
open — they're shown in their own sections below.

Jump to: [Status bar](#top-status-bar) · [Left nav](#left-navigation-bar) ·
[Right nav](#right-navigation-bar) · [Camera pad](#camera-pad) · [Bottom bar](#bottom-navigation-bar) ·
[Simulator bar](#simulator-bar) · [Configuration](#configuration-screens) ·
[Field building](#field-building-tools)

---

## Top status bar

Live readouts across the top of the screen. Most items are also buttons that open a detail popup.

![Top status bar](images/ui-status-bar.png)

1. **Control role** — whether this device is the **Operator** (in control), a **Follower**
   (watching), or **Read-Only**.
2. **Modules status** — a colored dot + label. Tap to see the connection status of your **GPS,
   IMU, AutoSteer, and Machine** modules.
3. **Speed** — current ground speed (km/h or mph, per your units).
4. **Heading** — current travel direction in degrees.
5. **Pause info line** — the line beside it cycles through field name, work stats, and AB-line
   info; this freezes it on the current item.
6. **GPS fix** — colored dot + label showing fix quality (RTK fixed, float, single…). Tap for full
   GPS detail.
7. **Fullscreen** — hides the browser bars for a clean, full-screen display. Tap again to restore.

---

## Left navigation bar

A vertical stack down the left edge. Each button opens a **flyout panel** for setup and
configuration — none of these steer the machine.

![Left navigation bar](images/ui-left-nav.png)

8. **File menu** — open/close fields and jobs, resume last job, AgShare upload/download, app
   settings, language, hotkeys, simulator, log viewer, help, about.
9. **Screen &amp; Alerts** — turn map features on/off (grid, field texture, guide lines, headland
   distance) and switch alert sounds on/off. Day/night theme lives here too.
10. **Tools** — Steer Wizard, roll correction, and the live charts (steer, heading, cross-track
    error).
11. **Vehicle &amp; Tool** — choose, create, rename, and configure your vehicle and tool/implement
    profiles. *USB stick…* (also in the File menu and under Field operations) copies fields, vehicles and implements
    to a stick plugged into the computer AgOpenWeb runs on, and from one: an earlier copy, an AgOpenOS export or a copied
    AgOpenGPS folder. Nothing that is here is written over: a field that exists is skipped, and a vehicle or implement
    with other settings comes beside it as *Name (2)*. A vehicle takes its AutoSteer settings along.
12. **AutoSteer** — steering gains and settings, free-drive toggle, send/save to the steering
    module.
13. **Field operations** — start/resume a session on an existing field, manage the active job.
14. **Field tools** — Field Builder, boundary tools, import tracks, recorded path, delete applied
    area, GPS offset fix.
15. **Network IO** — NTRIP (RTK corrections) settings and module network/IP status.
    The card keeps to the first lines: whether NTRIP is fine, the bytes received, where the corrections
    go and the receiver's correction age, and two buttons, *NTRIP Settings* and, for a profile with a
    fallback, *Switch to fallback* / *Switch to main*. Everything else is in **NTRIP Settings**: a plain
    headline and what to do about it, the service in use, a list of checks (connected, logged in, mount
    point, corrections, base position, age), the RTCM messages, the profile mode, the *NTRIP active* / *NTRIP disabled* button, *Broadcast
    corrections* and the profiles. NTRIP Settings, the profiles and the profile editor stay open when you
    tap beside them. In a profile, *Find mount points* reads the caster's list (nearest first) to pick from.
    The card and NTRIP Settings name the profile and the service in use (`MOUNT@host:port`). In the profile
    list, *Use* connects with the selected profile now (it asks first when a session is running); with one
    profile and a fallback it also becomes the default, and the list marks the one in use.
    A profile can have a **fallback service**: the switch is there at any
    time and always asks first, because RTK may be lost. With *Switch to the fallback by itself* on in the
    profile, the fallback takes over after the set number of failed attempts, or at once for a wrong
    login or mount point; going back is always your choice, and the app asks when the main service
    answers again. *One profile + fallback* (the default) uses the profile marked as default and ignores
    which field is open; *Profile per field* switches the profile when a field loads and does not use
    the fallback. Changing the mode deletes nothing.

### Inside the Screen &amp; Alerts panel

Each row is an on/off switch:

- **Grid** — show the ground grid.
- **Make of the machine**, **Kind of tool** — how the machines look on the tilted (3D) map. *Auto* reads it from the
  names of the vehicle and implement profiles ("Fendt 724", "Sprayer 24 m"); a choice is kept with the profile.
- **Field Texture** / **Texture Moves** — show a textured ground, and whether it scrolls with you.
- **Svenn Arrow** — the large direction arrow on the vehicle.
- **Next Boundary Distance** — show distance to the upcoming boundary/headland.
- **Smoothing** — smooth line rendering.
- **Auto Day/Night** — switch theme automatically by time of day.
- **AiO Board Messages** — show status messages coming from the hardware board.
- **Extra Guides** — draw additional parallel guide lines either side of the active one.
- **U-Turn Buttons / Lateral Buttons** — show or hide the on-map U-turn and nudge buttons.
- **Quality / Resolution** — cycle render quality for slower or faster devices.

…plus the sound switches: **AutoSteer**, **U-Turn**, **Hydraulic**, and **Sections** sounds.

---

## Right navigation bar

The vertical stack down the **right** edge holds the main guidance switches. It appears once a field
is open, and each icon changes appearance to show its on/off state. **These are locked unless this
device is the operator.**

![Right navigation bar](images/ui-right-nav.png)

1. **Contour** — toggle contour (follow-the-coverage) guidance.
2. **Manual sections** — toggle manual control of the implement sections.
3. **Auto sections** — toggle automatic section on/off based on coverage and boundaries.
4. **U-Turn** — arm automatic U-turns at the headland.
5. **AutoSteer** — the master engage/disengage for automatic steering.

### On-map overlay buttons

When enabled in **Screen &amp; Alerts**, two pairs of buttons float over the map near the upper-left:

- **U-Turn left / right** (yellow chevrons) — trigger a manual U-turn to that side.
- **Nudge left / right** (cyan arrows) — shift the active guidance track one tool-width to that
  side.

While you're **drawing an AB line**, a small toolbar appears at the top center: **Set Point** (drop
a point), **Undo** / **Finish** (curves only), and **Cancel**.

---

## Camera pad

A cluster at the bottom-right that controls the view only — it does not affect the machine. The
**roll gauge** above it shows vehicle tilt (display only).

![Camera pad and roll gauge](images/ui-camera-pad.png)

1. **Roll gauge** — vehicle roll/tilt readout (display only).
2. **Tilt (▲ / ▼)** — tilt the camera between flat top-down and a 3D perspective.
3. **Zoom out (−)**.
4. **View mode (M)** — cycle the view: **Heading-Up → North-Up → Map → Center**.
5. **Zoom in (+)**.

---

## Bottom navigation bar

Appears when a field is open — your field-operations toolbar. Some buttons open flyout menus; the
rest are direct actions. Many are operator-only.

![Bottom navigation bar](images/ui-bottom-bar.png)

1. **U-Turn skip count** — cycle how many rows a U-turn skips (0–9).
2. **U-Turn skip on/off** — enable/disable row skipping.
3. **Section mapping color** — cycle the color used to paint worked area.
4. **Reset tool heading** — re-align the implement heading.
5. **Section control in headland** — allow/deny sections turning on inside the headland.
6. **Headland on/off** — toggle headland mode.
7. **Flags** — opens a menu to place a flag at the vehicle, place one on the map, or open the flag
   list.
8. **Snap to left track**.
9. **Snap to right track**.
10. **Snap to pivot** — jump guidance to the pivot point.
11. **Tram lines** — cycle tramline display modes.
12. **AB line menu** — opens the flyout for everything to do with guidance lines (below).

### Inside the AB line menu

- **Tracks Manager** — list of saved tracks: activate, rename, delete, swap A/B, or import.
- **Auto Track Select** — while AutoSteer is off, change to the track the tractor is driving along as it turns onto another one. Tracks hidden in the Tracks list are left out.
- **Quick AB Creator** — make a new AB line by driving (A+ from current heading, drive A-to-B, or
  record a curve).
- **Boundary Edge / Draw AB** — create a line from a field boundary edge, or draw one on the map.
- **Cycle / Smooth / Delete Contours** — step through saved lines, smooth a curve, clear contour
  data.
- **Nudge rows (A+, A−, half-width, reset)** — fine-tune the active track's sideways position.

---

## Simulator bar

A toggleable bar that lets you drive a **virtual tractor** to test guidance without real hardware.
(Hide it with button 13; reopen it from the small **SIM** pill, or from File menu → Simulator.)

![Simulator bar](images/ui-sim-bar.png)

1. **SIM** — master on/off for the simulator.
2. **GPS** — type in a starting latitude/longitude.
3. **RST** — reset position to the origin.
4. **Steer left (L)**.
5. **Steering angle** — drag to set the steering angle.
6. **Steer right (R)**.
7. **Center steering (&gt;0&lt;)** — return steering to zero.
8. **Slower** — decrease speed.
9. **Faster** — increase speed.
10. **STOP** — set speed to zero.
11. **10×** — ten-times speed for fast testing.
12. **Reverse** — flip direction 180°.
13. **Close** — hide the simulator bar.

Below it, the **section bar** shows one colored button per implement section; tapping a section
cycles it **Off → Auto → On**.

---

## Configuration screens

These open from the **Vehicle &amp; Tool** and **AutoSteer** items on the left bar, using picture
buttons to pick types and options.

### Vehicle configuration

- **Vehicle type:** Tractor · Harvester · Articulated.
- **Antenna position:** Left · Center · Right.
- Plus numeric fields for wheelbase, antenna height/offset, and so on. The antenna's and the hitches' distances are
  measured from the rear axle, a combine's from its front axle, an articulated tractor's from the joint between its
  two halves; the window says which.

### Tool / implement configuration

- **Tool type:** Front-fixed · Rear-fixed · TBT (trailed-behind-trailed) · Trailing.
- **Offset direction:** Left · Zero · Right.
- **Overlap mode:** Overlap · Zero · Gap.
- **Trailing pivot:** Behind · Zero · Ahead.
- **Sections layout:** Individual sections · Zones.
- **Tram mode:** Wheel Track · Edge, with direction Left · Both · Right.
- **U-Turn style:** Sagitta (single smooth arc) · K-turn.
- **On while half inside:** a section partly outside the boundary stays on while at least half of it
  is inside, so no unworked strip is left along the boundary. Off by default.

- **Implement inside in turns** — a U-turn starts earlier, so that the implement too keeps the set
  distance from the boundary. (Beside a hard boundary it always does.) Where no such turn fits, the
  usual turn is made; with the U-turn planner on, none. Off by default.
- **Show the implement's way** — along the planned turn the map shows where the implement's two ends
  will go, in red when they leave the field. Off by default. Both are not for K-turns.

### AutoSteer configuration

Tabs of sliders and toggles for steering response, with a **Free Drive** toggle for bench-testing
the motor, and **Send + Save** to write the settings to the steering module.

- **Gain above 12 km/h** — a second proportional gain for road-like speeds. Up to 8 km/h the normal
  gain steers, from 12 km/h on this one, in between a mix of the two. 0 switches it off.
- **Trailed implement on the line** (only with a trailed tool) — the tractor runs wider in curves so
  that the implement, not the tractor, follows the line. With **Slide on slopes** set, it also runs
  uphill by as much as the implement slides down: measure that once on a slope you know. Off by
  default.

The **Smart steering** tab starts with **Automatic tuning**, on for a new vehicle: while you work with AutoSteer it
measures the tractor and sets the steering itself, a small step at a time, the zeros of the steer angle sensor and the
IMU included; a change that steers worse is undone. **Restore starting values** puts back what was there before it. A
vehicle from before, or one brought from AgOpenGPS, keeps its own values until you switch it on.

More switches there, all off by default; off, the steering is as without them:

- **Calm on rough ground** — for a moment after a jolt the roll compensation could not take out, the
  wheels turn only slowly instead of chasing the jump.
- **Learn the field** — where the tractor ran off the line before (a slope, a rut) is remembered in the
  field's folder, for each driving direction, and steered against in advance the next time. Learnt only
  on RTK while holding the line. **Forget this field** starts it again. Easy Drive keeps nothing.
- **Steering values per implement** — the steering values are kept for each implement and come back when
  it is loaded. The values of the steer angle sensor and the IMU belong to the tractor and stay.
- **Filtered position** — position, IMU and steer angle are put together in a filter. It is used only
  once it has learnt enough and while it agrees with the receiver, and it is blended in slowly.
- **RTK bridge** — with the RTK fix lost, the position is carried on from the last RTK position by the
  heading and the speed, up to the time and the error set. It examines itself in the background while
  RTK is good and takes its error estimate from that. A receiver that sends raw observations (RTCM 3
  MSM or u-blox RAWX) through the module helps it: their movement is used once it proves better. The
  "RTK lost" alarm comes when the bridge ends.
- **Roll compensation and sensor** — how early the roll is applied, how much of the antenna height
  counts, and how the steer angle sensor reads at middle and big angles. The automatic tuner measures
  these; 0 and 1 change nothing.

---

## Quick start without a field

**Easy Drive** (in **Field Operations**) gives guidance at once from a working width and a distance.
Nothing of it is kept.

---

## Road navigation

**Road navigation** (in **Field Operations**, with no field open) shows the way to a field by road.

- **Where to** — an address, a typed latitude and longitude, a saved field, or a point tapped on the map.
- **The road map** — kept on the device, so a trip it covers needs no internet. Where it does not cover the trip,
  AgOpenWeb asks before downloading one; the area of the trip then goes to the OpenStreetMap server. An address
  search sends the text typed, not where the tractor is.
- **On the way** — the bar at the top shows the next turn, the road, what is left and the time of arrival. Off the
  route, another is planned from where the tractor is. The street or aerial map under it needs internet.
- **AutoSteer on the route (experimental)** — off until allowed, for one trip at a time; then the AutoSteer button
  switches it on. It keeps to the right-hand lane (both distances can be set), up to 15 km/h and only on RTK, and lets
  go 40 m before the destination, off the route, in reverse or without RTK, saying why. It only steers: speed, brakes
  and the traffic stay with the driver. Check that your country's law allows it on the road.

---

## Field building tools

Opened from **Field Tools** on the left bar.

- **Field Builder** — on-map editor with tabs for **Tracks**, **Headland**, and **Tram** lines.
  Each tab lets you add, edit (draw on the map), rename, and delete items. Headland can be drawn as
  a line, a curve, or set to the whole boundary; Tram offers Wheel-Track / Edge modes and
  Left / Both / Right direction.
- **Boundary** — build a field boundary by driving around it, importing a KML, drawing on satellite
  imagery, or building from driven tracks. While recording you can add/remove points, switch
  left/right side, and record at the antenna or the tool.
  A recording cut short, by a power cut for example, is kept with the field: start the same recording
  again and it asks whether to go on with it.
- **Recorded Path** — record a path by driving it, then play it back (including reverse).
- **GPS Offset Fix** — a compass D-pad (N/E/S/W with a center zero) to nudge your position a
  centimeter at a time to correct GPS drift.
- **Delete Applied Area** / **Import Tracks** — clear worked-area paint, or import tracks from
  another field.

---

## A note on locked (greyed-out) buttons

Buttons that command the machine — AutoSteer, sections, U-turns, track nudging, boundary recording —
only work on the device that currently **holds control** (the operator). On a phone or tablet that's
just watching, they appear disabled. This prevents two devices from fighting over the machine.
