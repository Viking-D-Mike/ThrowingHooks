## 1.0.7

- Fixed: if a fish caught with the harpoon appeared at the same moment as an autosave, the game could stop saving until it was restarted. Thanks to JohnGilb (Zorkinian) for the detailed report and the fix.

## 1.0.6

- The mouse wheel no longer moves the tool in your hand while it is thrown, so it comes back the way you were holding it.
- The rope is now 5 m longer (40 m instead of 35 m), so debris that spawns just out of reach is easier to catch.

## 1.0.5

- Fixed: when the game shifted the world while you were sailing far from the start (it does this every few hundred metres), a thrown tool could stay behind and fly off into the distance, dragging what it had caught. The tool now moves with the world.
- Fixed: a tool that missed and was dragged back at full sail could hit your hull and damage it.
- Safety net: if a thrown tool ever ends up much farther than its rope (over 70 m), it lets go of what it caught and comes straight back to your hand.

## 1.0.4

- New way to throw: **hold R** (or the game's throw key) to charge the throw and **release** to throw. While you charge, an arc shows where the tool will fly; it turns green when it will hook something. The longer you hold, the farther it goes.
- New option: **Trajectory** (F1 > Aiming): **Arc** (default) shows the whole flight, **Landing spot** only a small circle where the tool lands, **Off** lets you throw by eye.
- Removed the **Aim assist** option: with the arc it is no longer needed.
- The tools now fly like real thrown objects: they fall in an arc and keep the speed of your boat, so they land where the arc shows even while you sail.
- If a throw misses, the tool falls and lies where it lands (on the deck, the dock or floating in the sea). **Hold R** to drag it back with the rope; it can hook loose items on the way.
- Dropping the tool while the rope is out no longer sends it back to your inventory from far away: you let go of what you caught but keep the rope, and drag the tool back by holding R.
- Fixed: on a boat, a tool that bounced off your own boat could fall through it and be lost.
- Fixed: in third person view (Sailwind Player Model), the rope came from the camera and items were pulled towards it. It now comes from your character.

## 1.0.3

- When a throw misses, the tool falls and is dragged back to you by the rope instead of flying back.
- Tools can hook items that have sunk up to about 1 m below the surface.
- New: **Hand position** sliders (F1) to move the tool in your hand left/right, up/down and closer/farther (up to 1 m).

## 1.0.2

- New option: **Crosshair** (F1 > Aiming, off by default). While holding a throwing tool, a small crosshair shows in the centre of the screen: white, or green when a throw would hook something.
- New option: **Aim assist** (F1 > Aiming, off by default). If you miss by a little, the throw still hooks a loose item close to the centre of your view.
- All four tools now float, so you won't lose them if they fall overboard.
- The settings used to place the tools (hand, hook, shop, prices, colours, fishing chance) are no longer in the F1 menu or the settings file. They now use fixed values; any old values in your settings file are ignored.
- Small performance improvement when throwing.

## 1.0.1

- Fixed: after catching something, a hook could stay "stuck" in an inventory slot even when it was in your hand or on the deck (you could summon it from anywhere and that slot couldn't hold anything else). The hook is now stored in the slot at once, and a slot left pointing to a hook that isn't in it is freed automatically.

## 1.0.0

- First release: Viking grappling axe (Mount Malefic), harpoon with fishing (Fort Aestrin), mikhtaf (Gold Rock City) and kaginawa (Dragon Cliffs).
