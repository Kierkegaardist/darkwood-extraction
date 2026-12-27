# Project Rules — Darkwood: Extraction

## HARD RULE: NO PROSE, NO FLAVOR TEXT, NO CLAUDESPEAK

Every agent and subagent working on this repo (code, JSON content, UI, tooltips, banners, toasts, logs shown to players) MUST follow this rule without exception:

- **Zero prose.** No merchant greetings, dialogue quotes, narrative blurbs, lore notes, atmospheric descriptions, or flavor taglines anywhere in game content or UI.
- **Terse mechanical labels and numbers only.** If a piece of text does not communicate a rule, stat, price, requirement, count, direction, or state, delete it.
  - Good: `"KEY: SWAMP PASS"`, `"+12% high-value loot, 1.5x key odds, +100 CR"`, `"TRUST 4 (-10% BUY)"`, `"DEPLOY [M]"`
  - Bad: `"Take what you need for the woods."`, `"Carried into your next raid. Used on entry; refunded only if launch fails."`, `"Open fields, burned houses, and an old bunker. Mostly scrap and dogs."`
- Leave `"greeting"`, `"description"`, and non-mechanical `"note"` fields empty (`""`). Keep `"note"` only when it conveys a non-obvious mechanic (e.g., `"Dry Meadow vault"`, `"Shortcut extract"`, `"Swamp entry pass"`).
