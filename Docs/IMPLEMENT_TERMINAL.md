# Implement terminals on a serial cable: section control, speed and rate

AgOpenWeb can switch the sections of an implement through the implement's own terminal in the cab (a fertiliser spreader's or a
sprayer's), give that terminal the GPS speed or the application rate, and show in a window of its own all that the
terminal says. The two talk over an ordinary RS232 cable. It works the same on Windows, on Linux and on AgOpenOS.

**Nothing here was tried on a working implement by us.** It was tested with a program that plays the terminal, and a real
QUANTRON-E2 on a bench took the same orders from a small trial program. What was seen working is marked below, and in the list in
AgOpenWeb.

| Terminal | Protocol | Seen working |
|---|---|---|
| Agromehanika AG-Tronik | AG-Tronik | not yet; [a bridge](https://github.com/gunicsba/AOG_AGTronik_bridge) was written from what was heard on its cable |
| Bogballe CALIBRATOR TOTZ | Bogballe | sections and speed by others: [a bridge](https://github.com/charlesquick/AOG-Bogballe-Bridge) was used in the field with one; the rest is from the maker's description |
| Bogballe CALIBRATOR ZURF, ADON, ICON, UNIQ | Bogballe | not yet; the maker describes them together with the TOTZ |
| Hardi HC 5500 | Hardi | by others: [a bridge](https://github.com/gunicsba/AOG_Hardi_SectionControl) switches its sections |
| Hardi HC 6500 | Hardi | not yet; a display maker's manual names both controllers together |
| Rauch QUANTRON-A | TUVR | by others, in a [video](https://www.youtube.com/shorts/zL7RpgMYk8s) |
| Rauch QUANTRON-E2 | TUVR | on a bench, without the spreader: sections, speed and rate |
| Rauch QUANTRON-E2 | GPS Control (ASD) | on a bench, without the spreader: sections and rate |
| Rauch QUANTRON-A | GPS Control (ASD) | not yet |
| Kuhn QUANTRON-A, QUANTRON-E2 | TUVR | not yet |
| Kuhn QUANTRON-A, QUANTRON-E2 | GPS Control (ASD) | not yet |
| Väderstad ControlStation (Rapid) | TUVR | not yet |

**What a real QUANTRON-E2 did** (on a bench, without the spreader, 2027-01-01 and 02):

- In both protocols it answers within a few milliseconds, says the rate that is set exactly as it was typed in there, and says that it has
  four sections; with GPS Control also how wide each of them is (3.8, 3.2, 3.2 and 3.8 m, together the 14 m that were set).
- **It opens sections only while spreading is started at the terminal** (Start/Stop). Before that it says that all are shut, whatever it is
  told. With TUVR it remembers what it was told and opens that when it is started.
- **An outer section opens only together with the one inside of it**, in both protocols: of its four sections it opened 1-2-3-4, 1-2-3,
  2-3-4, 1-2, 2-3, 3-4, 2 and 3. Told to open 1 or 4 alone, or 1 and 4, it opened none; told 1, 3 and 4 it opened 3 and 4.
- **The rate**: it took a new one and showed it on its screen, standing and while spreading was started, with GPS Control each time and with
  TUVR nearly each time. With TUVR it refused it right after a rate had been typed in at the terminal itself, and took it some seconds
  later; why is not known.
- **It does not shut by itself when nobody talks to it any more**: after four seconds without a word its sections were still open.
- The speed (TUVR): 8.0 km/h were sent, and it showed 8.0.
- Spreading cannot be started from outside: only its own Start/Stop key does that.
- Without the spreader plugged in it stops soon after each start, with the alarm of a fault at the metering unit. That is no fault of the cable.

**Not tried on it yet:** any of this with a spreader on it.

## Which of the two for a QUANTRON

| | TUVR | GPS Control |
|---|---|---|
| Sections switched by AgOpenWeb | yes | yes |
| GPS speed from AgOpenWeb | yes | **no**: the terminal takes the speed from its own wheel or radar signal |
| Application rate shown in AgOpenWeb | yes | yes |
| Application rate set in AgOpenWeb | yes; a QUANTRON-E2 not right after one was typed in there | yes |
| Number of sections checked | yes | yes; at most 16 |
| Back by themselves after Stop and Start at the terminal | yes | no: tap the sections on again |
| How sure | sections seen switched on a QUANTRON-A (by others); sections, rate and speed on a QUANTRON-E2 | sections and rate seen on a QUANTRON-E2 |

A rate counts as set only when the terminal itself says the new one; otherwise AgOpenWeb tells you, and you set it at the terminal.

Only one of them works at a time: what is chosen in AgOpenWeb and what is ticked at the terminal have to be the same. Take
**TUVR**: it does all that GPS Control does, gives the terminal the speed too, and says when spreading is started. Take **GPS Control** when
the terminal has no TUVR, or is to keep the speed of the tractor or of a sensor of its own. Some terminals have a line **GPS Control VRA** as well, which the
manual gives for a rate set from outside: tick that one where there is one (RAUCH names QUANTRON-A 3.40.00 and QUANTRON-E2 3.03.00
as the oldest versions for it). A QUANTRON-E2 without that line says and takes the rate with the plain **GPS Control** too.

## A Hardi HC 5500 or HC 6500

- It takes the sections and the rate in l/ha, and says how many sections and what width its boom has. It takes no speed: it has its own.
- It does not say what comes out of the boom. What AgOpenWeb shows as put out is reckoned from the rate that is set.
- **What it means by its word of the sections is not known for sure**: what is open, or what is switched on at its own box. The map
  paints a section only when AgOpenWeb has switched it on and the controller says it too.
- It is told its sections five times a second, as the display did that others listened to. What the sprayer does when that stops (cable
  pulled, computer off) nobody has written down: find it out with clean water, and keep the main switch within reach.
- The manual of that display asks for firmware 6.00 or newer on the controller and for the JobCom box on the sprayer.

## An Agromehanika AG-Tronik

- It takes the sections and the GPS speed, and says how many sections (5, 7 or 9) and what width its boom has. It takes no rate from outside:
  set that at its own box.
- It tells its switches. In automatic a section is open when its switch, the main switch and AgOpenWeb all have it on. With its box on
  **manual** its own switches decide, and the map paints what they have open.
- Without a GPS speed it is told that the sprayer stands: it has no mark for a speed that is not known.
- Should it not tell its switches by itself, the map paints nothing: move one of them once. What it does when the cable is pulled is not
  known: find it out with clean water, and keep the main switch within reach.

## A Bogballe CALIBRATOR

What is written here comes from the maker's own description of the serial port (Serial Protocol Specification CALIBRATOR ZURF/ADON/TOTZ,
version 1.47).

- It takes the sections, the GPS speed and the rate, and says which CALIBRATOR it is, how wide it spreads, the rate that is set, the rate of the
  moment, and whether it is started.
- **A ZURF, an ADON and a TOTZ have eight sections.** Give the implement in AgOpenWeb 8, 4 or 2 sections (or one): with fewer than eight each stands for
  several of the spreader's. A ZURF needs software 1.13 or newer for that.
- **A UNIQ and an ICON have no sections on this cable**: give the implement one section, and AgOpenWeb switches the whole spreader on and off
  (UNIQ 1.12 or newer, ICON 1.07 or newer).
- With sections shut it is told too how wide it still spreads, because the amount goes by that.
- **It spreads only while it is started at its own Start key.** Stopped there, AgOpenWeb's sections go off. After Start they come back if
  the CALIBRATOR says that it was started; if they do not, tap them on again.
- What it says of its sections is what it was ordered to do, not what its slides did.
- Without a GPS speed it is told that it stands: it has no mark for a speed that is not known.
- It takes up to 1999 kg/ha, in whole kilograms.
- What it does when the cable is pulled is not written there: find it out with an empty hopper, and keep its Stop key within reach.

## What you need

- A USB to RS232 adapter with a DB9 plug (real RS232 levels, not a 3.3 V or 5 V "TTL" one). An isolated one is the safer
  choice: the terminal and the tablet hang on the same tractor's ground over two ways.
- A cable with three wires to the terminal. For a QUANTRON's round 8-pin socket:

| Terminal, round socket | Adapter, DB9 |
|---|---|
| 8 (TXD) | 2 (RXD) |
| 7 (RXD) | 3 (TXD) |
| 3 (GND) | 5 (GND) |
| **2 (+12 V)** | **leave it unconnected, and insulate it** |

For a Hardi: its plug **COM 2**, a DB9 at the back. It needs a null-modem cable with three wires only: 2 to 3, 3 to 2 and 5 to 5.
**Its pin 4 carries +12 V: leave it unconnected.** An ordinary null-modem cable connects it, so make your own.

For a Bogballe CALIBRATOR: the DB9 at its left side, with an ordinary null-modem cable with sockets at both ends (2 to 3, 3 to 2 and 5 to 5; its other pins are
to be left alone, so three wires are best).

For an AG-Tronik: its DB9 plug for a GPS terminal, with the same kind of cable (2 to 3, 3 to 2 and 5 to 5, nothing else).

Connect nothing else. Check the pin numbers in your terminal's own manual, and with a meter, before you plug the adapter in:
+12 V on the wrong pin destroys it.

## At the implement's terminal

On a QUANTRON: in **System/Test > data transfer** tick **TUVR** and **GPS km/h**, or **GPS Control** (**GPS Control VRA** where there is one), whichever you chose. The
names may differ a little between versions. For GPS Control the kind of section control there has to be by distance or
length (DIST./LENGTH).

On a Hardi: menu **2.3 VRA/Remote: Enable**. In the extended menu (**E.4**, data exchange) COM 2 has to stand at VRA/remote and 9600 baud.

On an AG-Tronik: switch its section control to **automatic**.

On a Bogballe CALIBRATOR: choose RS232 as the source of its speed, and press Start before you drive into the field.

## In AgOpenWeb

1. Give the implement as many sections as the terminal has, with the same widths.
2. Open **AgIO > COM ports**.
3. Switch the line **Implement terminal** on. Leave both boxes at **Automatic**: AgOpenWeb then finds the port and the terminal
   itself. On each free port it asks in each protocol it knows whether anybody is there, and nothing else, until one answers; that takes a
   few seconds for each port. What it found stands in the line, and it begins there the next time. Plugged in at another socket it is found
   again.
4. You can also choose the port, or the terminal by its maker and name.
5. The dot at the line turns green when the terminal answers. Yellow: the port is open and nothing answers. Red: the port is
   not there.

Automatic finds the terminal, not the implement: a terminal does not always say what it drives. What the window draws is the kind
of implement set in AgOpenWeb (**Kind of tool** in the implement's settings).

The ports it looks on are the computer's own and those of USB adapters for a cable. It leaves alone the ports that are set for the receiver,
the modules, the radio or the CAN adapter, Bluetooth, and devices that speak USB themselves, such as a Teensy or a receiver. A few
adapters look like such a device (ttyACM under Linux): choose the port yourself then. **Is a radio or another device on a cable of
its own, which AgOpenWeb does not know of?** It is asked too; choose the port yourself to avoid that.

Once found, the port is used for nothing else. With a port that you chose, nothing is sent to any other one. Until the terminal answers it is only
asked whether it is there. After the cable was pulled, the connection comes back by itself.

## In the field

- **The implement may open by itself.** On a QUANTRON-E2 spreading begins once you have pressed Start/Stop at the terminal; from
  then on its slides open and shut by the position in the field, without a warning. Keep people away from it.
- Under the section buttons a row with the terminal's name shows which sections it says are open. The map paints those.
- A section that you shut at the terminal goes off in AgOpenWeb too. Open it at the terminal again and it comes back as it
  was, if the terminal says so; if it does not come back, tap its button in AgOpenWeb. Stop at the terminal does the same with all
  sections, and so does the main switch of a sprayer. After Start they come back by themselves with TUVR; with GPS Control, where the terminal does not tell that it was started,
  tap them on again.
- When the terminal stops answering, AgOpenWeb says so, the row turns red and the map paints nothing until it answers
  again. To work without the terminal, switch its line off under COM ports.
- AgOpenWeb tells you when the terminal has another number of sections than your implement.
- All sections are switched off when the connection starts, when you close the field, when the GPS is lost and when
  AgOpenWeb is closed. Without a GPS speed the terminal is told that the speed is not valid (TUVR), or that the implement stands (AG-Tronik, Bogballe).

### The implement's own screen

While the line is switched on there is the **VT** button at the left, as for an ISOBUS implement. It opens the virtual terminal with the
implement's screen in it, laid out like an ISOBUS implement's; a tap on the terminal's row under the section buttons opens it too. Drag
it by its header, change its size with ⤢. With an ISOBUS implement on the tractor as well, the box in the header chooses between them; an
alarm of the one that is not shown comes up over the other. Its colours go with the program's day and night mode.

An implement without a terminal, whose sections AgOpenWeb's own machine module switches, has the same screen as soon as the module
has answered (and in the simulator): the picture with the sections as they are ordered, speed, working width and worked area, and
**Auto**, **Manual** and **Stop**. Nobody says a rate there, so there is none. With an ISOBUS implement on the tractor it is not shown.

- The picture is the kind of implement you have set: a spreader, a sprayer, a seed drill, or a general one (a cultivator; with
  more than one section a row crop hoe, whose shut sections are lifted). Its boxes are the sections: green is open and grey is shut, as the terminal says; orange is open as ordered, because this terminal does not say
  it. The stripe under a box is what AgOpenWeb wants. Tap a box and it does what the section's button does.
- **+10**, **−10** and **123** change the rate. Taps one after the other go out as one rate. Without these keys the terminal takes no
  rate from outside.
- **Auto** and **Manual** are the two master switches; **Stop** switches all sections off.
- The rest is what the terminal says, as far as it says it:

| | TUVR | GPS Control | Hardi | AG-Tronik | Bogballe |
|---|---|---|---|---|---|
| Sections | yes | yes | yes | yes | as ordered, while it is started |
| Rate set | yes | yes | yes | no | yes |
| Rate coming out now | yes, where the terminal measures it | yes | no | no | yes |
| Working width | no | yes | the boom's | the boom's | the whole width |
| Speed that the terminal goes by | no | yes | no | no | yes |
| Area and distance of the terminal's own counters | no | yes | no | no | no |
| What is in the hopper | not seen yet | not seen yet | no | no | yes, where the spreader has a scale |

- **Put out since the field was opened** is reckoned here from the worked area and the rate. It is not weighed: take the
  terminal's own counter or a scale for the books.
- **In the hopper** (a sprayer: **In the tank**) is what is left, and for how much ground it is enough at the rate of the moment.
  A Bogballe CALIBRATOR on a spreader with a scale says it itself. Elsewhere tap that field after filling and type how much is in it:
  AgOpenWeb takes off what is spread (≈), also over several fields and after a restart. It turns orange at a tenth of
  the filling. Type nothing and tap **Set**, and it is forgotten.

### The rate

- The button beside that row shows the rate that is set at the terminal. Tap it, type another one and tap **Set**. It is one rate
  for the whole implement and the whole field.
- While the button shows two rates and is yellow, the terminal has not said the new one yet. A new rate counts only when the
  terminal says it itself. When it still says another one after ten seconds, AgOpenWeb tells you, and the terminal's is the one that is
  spread. Set it again then, or set it at the terminal. A rate that somebody sets at the terminal meanwhile stays.
- A rate more than twice or less than half of the one set is asked about first.
- AgOpenWeb sends a rate only when you set it: never by itself, not after the cable was out, not after a restart. What you change at
  the terminal is shown in AgOpenWeb.
- No button: the terminal says no rate.

**AgOpenWeb cannot switch anything off once the cable is pulled, the computer loses its power or the program crashes. A QUANTRON-E2 left
its sections open when nobody talked to it any more**: stop it at the terminal (Start/Stop). Find out with an empty hopper what yours does, and keep the terminal
within reach.

## First trial, with an empty hopper

1. Park with the implement's drive off and nobody near it.
2. Connect, switch the line on and wait until its dot is green.
3. Start spreading at the terminal: until then it keeps all sections shut. Switch each section on and off by its button in AgOpenWeb.
   Watch the terminal and the row under the buttons.
4. Shut a section at the terminal. Its button in AgOpenWeb has to go off.
5. Drive a little and compare the speed on the terminal with the speed on the screen. With GPS Control the terminal
   has its own speed. Then set another rate, and look at the terminal itself whether it has it.
6. Pull the cable with sections open and see what the implement does.
7. Only then try it with fertiliser or seed.

On a bench without GPS the simulator does for steps 2 to 4 and 6: it switches the implement and gives it the speed like a real
drive. Switch the line off under COM ports before you play with the simulator at any other time.

## What a spreader needs to know

- **Where it switches at the headland.** A QUANTRON reckons two distances from the field's edge for the fertiliser in it
  (Fertiliser settings > GPS Control Info: distance on, distance off) and expects you to enter them at the GPS terminal.
  AgOpenWeb has no place for them yet: it switches by the implement's position and the look-ahead times in the implement's
  settings. Check at the headland where it really opens and shuts.
- **Its sections are steps of its width**, from the outside in on each side. An outer one works only together with those inside of it: where
  the one inside is shut because its ground is worked already, the outer one is shut too, and comes back with it. The row under the section
  buttons and the map show what it says it has open; what is left out stays unpainted.

## When it does not work

| What you see | What to look at |
|---|---|
| The dot stays yellow | Another port, or another terminal chosen than is there; take Automatic for both; TXD and RXD swapped; the ticks at the terminal, which have to fit what is chosen here; the terminal is off |
| A Bogballe answers, and no section opens | Its Start key; the number of sections of the implement (8, 4, 2 or 1; for a UNIQ or an ICON 1); its software's version |
| A Hardi takes nothing | Menu 2.3 has to stand at Enable; the cable belongs in COM 2 |
| "The implement keeps section … shut" | Start at the terminal; section control not allowed there |
| "No free serial port", or the port is missing from the list | The adapter's driver (Windows); unplug the adapter and plug it in again |
| The wrong device after a restart | Two USB adapters can swap their names: take Automatic for the port, or choose it again |
