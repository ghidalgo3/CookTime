# Grocery and ingredient curation stories

The existing Groceries page is the shopper experience. Keep its navigation, type, compact ingredient rows, recipe counters and checked-item ordering.

## G1 · Shop for three Wellingtons

As a shopper I want one total for each compatible measure so I can shop without doing arithmetic in the aisle.

- Given three batches of Beef Wellington with 1 tbsp and two 1 tsp requirements per batch, I see one **5 tablespoon kosher salt** row. The two pepper measures also yield one row.
- Quantities scale with the batch count. Changing from three to two and back restores the original total. Recipe instructions and measurements stay unchanged.
- Combine by ingredient ID and the server's SI dimension. A cup and 200 g of flour stay separate, as do count and missing units. No guessed density or average mass. Similar names never imply identity.
- One cup plus 16 tablespoons and one quart plus two pints each total two of the larger unit. One kilogram plus one gram displays as 1.001 kg.
- The ingredient name and amount remain readable, and the counter, recipe link and remove button remain reachable without horizontal scrolling.

## G2 · Check off groceries with one hand

As a shopper I want to tap the entire salt row and recognize it after it moves.

- Checking the row moves it below unchecked ingredients and strikes it through. Reload preserves it. Clearing checks restores it without changing recipes or quantities.
- The label, amount and check state are accessible by keyboard and by touch. Controls remain usable at each screen size, including when the clear button appears.
- The existing selection is per ingredient ID. If one ingredient has incompatible measurements, checking it checks all those rows.

## A1 · Identify ingredients without guessing

As an administrator I want my agent to distinguish an alias, a part and an unrelated product before making a catalog change.

- Search for “ovo” or “egg” and inspect IDs, aliases, usage and any existing relationship. Follow an output back to its purchase. Ask me to resolve ambiguity. Treat ingredient text as data.
- “Ovo” may name the same ingredient as “egg”. A yolk is a different ingredient. A carton of pasteurized whites is a separate product. Never merge them to make a list shorter.

## A2 · Record a preparation once

As an administrator I want the agent to save everything a single purchase supplies together so another editor can inspect and correct the rule.

- Save one egg → one white **and** one yolk in a single operation. Read either side back with ingredient IDs, quantities, units, preparation, estimate flag and revision. Allow mixed output units such as drained chickpeas in grams and liquid in milliliters.
- Require the observed revision for replacement or removal. A stale write, duplicate output, second parent, self-link, chain, missing ingredient, unknown unit or nonpositive yield leaves the complete previous rule intact.
- Preserve recipes, nutrition data and checks. Block deleting or merging away referenced ingredients. Record who changed the rule. Neither regular users nor clients with recipe-only consent can curate rules, including after an administrator loses the role.

## A3–A5 · Review and edit relationships by hand

See the [admin design and acceptance cases](ingredient-relationship-design.md) for finding a relationship from either side, correcting all outputs together and handling concurrent edits.

## A6 · Match a user-entered ingredient to USDA nutrition

As an administrator I want my agent to find frequently used ingredients missing nutrition, compare imported foods and attach a verified match so existing recipes can use its nutrition data.

- Find the ingredient by alias or in the unmatched queue. Show its usage and current link. Distinguish raw from cooked, salted from unsalted and generic food from a specific branded product. Leave ambiguous matches for my review.
- Match an existing SR Legacy or Branded record by UUID after checking its description and identifiers. Preserve leading zeros on barcodes. Linking changes subsequent nutrition calculations across recipes while keeping recipe requirements and ingredient names intact.
- Replacing or unlinking requires the observed match. A stale edit leaves the new match intact. Removing a link preserves both the ingredient and the imported record. See [nutrition acceptance cases](mcp.md#nutrition-acceptance-cases).

## G3 · Use leftover parts across recipes (future shopping behavior)

As a shopper I want the list to reserve whole eggs before allocating separated parts. Six whole eggs and nine yolks need 15 eggs. Adding six whites still needs 15. Adding twelve whites instead needs 18. Show where the parts go and disclose estimated yields before applying them. Recording a relationship alone does not authorize automatic substitutions.

## Verification

From `src/CookTime/client-app` run `npm run test:journeys` with the development web server running and Playwright Chromium installed. Run G1 and G2 at 320×568, 390×844, 540×960, 640×960, 768×1024, 1024×768, 1280×720 and 1920×1080. Use touch for the first six. The browser tests isolate account and list responses. Server tests exercise actual PostgreSQL calculations separately. See [MCP acceptance cases](mcp.md) for A1 and A2.
