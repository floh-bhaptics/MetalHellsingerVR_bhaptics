# MetalHellsingerVR_bhaptics
bhaptics support for Metal: Hellsinger VR

## Installation
1. Get the [MelonLoader installer](https://melonwiki.xyz/#/?id=automated-installation) and install **version 0.7.4 or newer** on your game executable.
2. Download the [latest release](https://github.com/floh-bhaptics/MetalHellsingerVR_bhaptics/releases/latest/download/MetalHellsingerVR_bhaptics.zip) of the mod and unzip the contents into the "Mods" directory in your game folder.
3. Start the game. There should be a heartbeat on startup to show you that the mod is working.

## Effects
- Pulses on the beat of the music
- Weapon recoil and sword/fist hits on the correct hand, releasing the bow
- Getting hit (directional), low health heartbeat, healing
- Jumping, landing and dashing
- Finishers and weapon ultimates
- Fury power-ups
- Switching weapons and the weapon wheel
- Portals

## Settings
In `UserData/MetalHellsingerVR_bhaptics.ini` (created on the first start, changes also work while the game is running):
- `BeatIntensity`: strength of the pulses on the beat, from 0.0 (off) to 1.0 (strongest), default 0.5
- `LogHapticEvents`: log every played event and what triggered it, for debugging (default off)