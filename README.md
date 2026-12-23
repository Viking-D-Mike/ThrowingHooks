# VDM Throwing Hooks

Adds four throwing tools with a rope to Sailwind. Throw them at a crate, barrel or anything floating, let them bite and pull it to you. No more jumping into the sea for every floating crate.

## The tools

| Tool | Where to buy it | Region | How it flies |
|---|---|---|---|
| Viking grappling axe | Mount Malefic (tavern wall) | Aestrin | Spins and bites with the blade |
| Harpoon | Fort Aestrin | Aestrin | Flies point first. Sometimes catches a fish! |
| Mikhtaf (grapnel) | Gold Rock City (market stall) | Al'Ankh | Spins and hooks with a prong |
| Kaginawa (grappling hook) | Dragon Cliffs | Emerald Archipelago | Spins and hooks with a prong |

The price is shown in the local currency. A new one is put on sale a couple of minutes after you buy one.

## How to use them

1. Take the tool in your hand.
2. **Hold R** (or the game's throw key) to charge the throw. An arc shows where the tool will fly: it turns green when the throw will hook something. The longer you hold, the farther it goes (the rope is about 40 m long).
3. **Release** to throw. The tool flies in an arc and keeps the speed of your boat, so it lands where the arc shows even while you sail.
4. If it hooks something, the rope pulls the item towards you with normal physics. It bumps into your hull and climbs over the side.
5. When it is close, press **F** to grab it. The tool goes into a free inventory slot (or drops at your feet if your inventory is full) and the item ends up in your hands.

If you miss, the tool falls and stays where it lands. **Hold R** to drag it back with the rope; it can still hook loose items on the way.

To let go of what you caught, use the key you normally drop items with: the item stays where it is, but you keep the rope, so the tool lies there and you can drag it back by holding R. When the item (or the tool) is already next to you, that key works as usual: the tool goes to your inventory and the item to your hands.

All the tools float, so if one falls overboard you can still fish it out. They can also hook items that have sunk a little (up to about 1 m).

**Fishing with the harpoon:** if you throw the harpoon into the water without hitting anything, there is a small chance (3%) that it comes back with a fish. The fish is the one that lives in that part of the sea, the same as with a fishing rod.

You cannot pull items that are for sale in a shop, items fixed in place, or items that are already inside a boat.

All the tools can be left on tables and boats and are saved with your game. If you have [HooksHangMore](https://thunderstore.io/c/sailwind/p/RadDude/HooksHangMore/) installed, they can be hung on hooks. HooksHangMore is optional.

## Installation

- **With a mod manager** (Gale, r2modman, Thunderstore Mod Manager): install VDM Throwing Hooks and you are done. BepInEx is installed automatically.
- **Manually**: install [BepInExPack](https://thunderstore.io/c/sailwind/p/BepInEx/BepInExPack/), then copy `GarfioMod.dll` and `garfio_bundle` together into a folder inside `BepInEx/plugins` (for example `BepInEx/plugins/ThrowingHooks/`). Both files must be in the same folder.

## Options

In game, open the ConfigurationManager mod (F1) and look for **VDM Throwing Hooks**.

**Aiming**

- **Trajectory** (Arc by default): what you see while you charge a throw. **Arc**: the whole flight and a circle where the tool lands. **Landing spot**: only a small circle where it lands. **Off**: throw by eye. It turns green when the throw will hook something.
- **Crosshair** (off by default): a small crosshair while holding a tool. It turns green when a throw would hook something.

**Hand position**
- **Left / right**, **Down / up**, **Closer / farther**: sliders to move the tool in your hand (up to 1 m each way).

The settings file is `BepInEx/config/vikingdmike.grapplinghook.cfg`.

## Compatibility

- The tools use fixed slots in the game's prefab list (24601, 24602, 24603 and 24604). If another mod uses the same slot, that tool will not be registered and a message is written to the BepInEx log.
- Works together with my other mods.

## Uninstalling

**Important:** if you remove the mod, any save that contains one of these tools will get stuck on the loading screen.

To remove the mod safely, install **Save Cleaner** before loading those saves. It removes the missing items when the save loads. Always keep a backup copy of your saves before installing or removing mods.

## Credits

Made by Viking D. Mike. The harpoon, mikhtaf and kaginawa models were made by the author.

The code was written with the help of Claude (an AI assistant by Anthropic), guided and tested by the author.

The grappling axe uses two models from [Printables](https://www.printables.com/), modified and combined by the author (fitted together, gaps filled, a metal wedge, ring and rope added):

- Axe head: ["Viking Axe Head"](https://www.printables.com/model/1644867-viking-axe-head) by **bush.tj86**, licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
- Handle: [Printables model 589882](https://www.printables.com/model/589882), released into the public domain.
