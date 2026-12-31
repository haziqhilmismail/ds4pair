# DS4Pair

My DualShock 4 forgets which PC it's paired with a few minutes after it switches off. Windows still remembers the controller, so pressing PS just makes the light blink and go dark, and the usual answer is to remove it and pair it again. Every time.

DS4Pair does that part for you. Plug the controller in by USB for about five seconds, unplug it, press PS, and it connects over Bluetooth with the pairing Windows already has.

It can't stop the controller from forgetting. If yours loses the pairing every time it's off, you'll plug it in every time.

## Is this your problem?

Probably, if the controller works fine right after you pair it, but a few minutes after you turn it off the PS button only gives you a short blink. If it also drops out while you're playing, that's something else and this won't help.

You need 64-bit Windows 10 or 11 and the second DualShock 4 model (CUH-ZCT2, USB ID `054C:09CC`). I've only tested it on one Windows 11 PC with one controller. The older DualShock 4 and the DualSense aren't supported.

## Install

Pair the controller over Bluetooth once, if you haven't already: hold Share and PS until the light flashes quickly, then add it in Windows.

Download the source zip from the [latest release](https://github.com/haziqhilmismail/ds4pair/releases/latest) and extract it. Open PowerShell in that folder, not as administrator, and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Windows asks for admin rights once. There's no ready-made `.exe` to trust: the script compiles `DS4Pair.cs` on your PC with the compiler that comes with Windows.

If UAC is turned off, or you use the built-in Administrator account, the installer refuses to run.

To remove everything:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall
```

## The tray icon

![Green gamepad, orange arrows, red cross](icons.png)

Green means it's waiting for a controller, orange means it's writing to one, and red means the write failed or you need to pair again. Windows 11 likes to hide new icons behind the `^` arrow, so you may want to drag it out.

Right-click it to open the log or quit. You can also kill `DS4Pair.exe` in Task Manager. Nothing else stays running, though a write that has already started will finish. DS4Pair starts again when you sign in, or from the Start menu.

## What it does with admin rights

Only the SYSTEM account can read the Bluetooth keys that Windows stores, so part of this has to run with full rights. I kept that part small. The tray icon runs as you, and when a controller is plugged in it starts a scheduled task that runs `DS4Pair.exe write` for a few seconds and exits. Your account can start that task but can't change it, and the program sits in `C:\Program Files\DS4Pair`, where normal programs can't replace it.

It sends the controller two things: the address of your Bluetooth adapter, and the key from the existing pairing. The key is never logged or shown, and DS4Pair doesn't use the network.

A few things it won't do:

- It leaves a controller alone if it's paired with another device, so charging from your PC won't take it away from your PS4.
- It only reads a key if Windows knows that address as a DualShock 4. A fake USB device can't ask for your keyboard's key.

The fake device could still pretend to be your DualShock 4, if someone knows its Bluetooth address and can plug things into your PC. They'd get the key for that one controller.

Only one Windows user per PC can use it. If a second user installs it, the first one's icon stops working.

## When it doesn't work

Open the log from the tray icon. The last few lines usually say why. `report 0x12 failed` on the first try is normal, because the controller often isn't ready yet, and DS4Pair retries for 20 seconds.

If the log says the controller is paired with another device and you want it on this PC, pair it here once with Share and PS.

If the icon says `re-pair needed`, Windows saved the pairing but never set up the part that reads the buttons. Writing the address again won't help. Remove the controller in Bluetooth settings, wait 15 seconds, and pair it again with Share and PS.

This isn't a Sony product and Sony has nothing to do with it.
