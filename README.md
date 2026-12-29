# sirhroflstomp-GrenadeAlert

Shows an icon on live grenades so you can see them coming, for SPT 5.0.

- A different icon for frag, flash and smoke grenades, each with its own colour and on/off switch
- Flashes while you are inside the grenade's injury range, faster as the fuze runs down
- Stays steady outside that range, and fades with distance
- An arrow around the middle of the screen points to grenades you can't see
- Hidden while a wall or other large cover is between you and the grenade

Fragments can still hit you outside the injury range, so a steady icon does not mean you are safe.
The icon shows on every live grenade, including your own.

## Options

Press F12 in the game and open `sirhroflstomp-GrenadeAlert`. Changes apply straight away.

General:

- **Enable mod**
- **Distance fade strength**: higher fades the icon sooner once you are out of injury range
- **Fade time**: seconds an icon takes to appear and disappear
- **Pointer radius**: how far from the middle of the screen the offscreen arrows sit

Icons:

- **Icon size**
- **Show icons for** frag, flash and smoke grenades: on or off for each
- **Colour for** frag, flash and smoke grenades: red, white and green by default

## Install

1. Close the game.
2. Extract the release zip into your SPT folder, the one with `EscapeFromTarkov.exe` in it. It adds
   `BepInEx\plugins\sirhroflstomp-GrenadeAlert`.
3. Start the server, then the game.

It needs no other mods and has no server part. To uninstall, delete that folder.

## Build

Needs the .NET 10 SDK and SPT 5.0 run at least once. Close the game, then:

    powershell -ExecutionPolicy Bypass -File .\build.ps1

The script expects this folder in `ModSource` inside your SPT folder. If it is somewhere else, add `-SptRoot "X:\path"`.
It also installs the mod and makes the release zip in `dist`.
