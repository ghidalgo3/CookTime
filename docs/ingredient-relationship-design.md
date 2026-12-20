# Ingredient Relationships

Design proposal for **Admin → Ingredient Relationships**, beside **Ingredients**. The examples use sample data. The page lets an administrator inspect and correct the same records an agent can edit. Review means inspecting a saved relationship. There is no separate approval state.

[Review list](media/ingredient-relationships-review.png) · [Desktop editor](media/ingredient-relationships-edit.png) · [Phone editor](media/ingredient-relationships-phone.png)

## A3 · Review a recent change

As an administrator, I want to scan the results of an agent's work and open the complete relationship for any ingredient I recognize.

![The review list with one row for each purchased item](media/ingredient-relationships-review.png)

- Start with the most recently changed purchases. Each row shows the purchase, everything obtained together from one item, and **Exact** or **Estimated**. Count each purchase once. Allow sorting by name or putting estimates first.
- Search by purchase, part or alias. Typing “Clara” finds Egg through Egg white. The row still shows both the yolk and the white. The site-wide recipe search keeps its usual purpose.
- Expand the row in place to see who last changed it, when, and how to prepare it. Show a person's name only when available. The history does not identify the client that made the change.
- If the catalog is empty, offer **New Relationship**. If the filter has no matches, offer to clear it. If loading fails, show the usual alert and a retry action.

## A4 · Correct or create a relationship

As an administrator, I want to correct a quantity while keeping all the other parts visible so I can verify the whole preparation before saving.

![The Egg relationship opened for editing](media/ingredient-relationships-edit.png)

- For example, open Lemon, change the juice quantity, keep the zest, check **Quantities are estimates** and save. The collapsed row must reflect both quantities. Reopening from Lemon juice shows the same preparation.
- **New Relationship** starts with a purchased ingredient picker and one empty output row. Choose existing catalog ingredients by ID, showing their names and aliases. Editing a selection's text clears its ID until the admin chooses a match. Lock the purchase on existing records.
- Enter a preparation of 1–120 trimmed characters. Add one or more outputs with independent quantities and units. For example, draining a can of chickpeas yields chickpeas in grams and aquafaba in milliliters. The estimate checkbox applies to the complete relationship.
- Require positive, finite quantities and a CookTime unit. Reject duplicate outputs, self-links, chains and an output already assigned to another purchase. Explain the conflict and identify the affected ingredient. Keep the draft available to correct.
- A trash button removes one row from the draft. **Save Changes** writes the entire relationship once. **Cancel** abandons the draft. Ask before discarding unsaved changes when switching rows, filtering or leaving the page.
- **Delete Relationship** is separated from Save. Confirm the named purchase and explain that all ingredients and recipes remain. Canceling leaves the relationship intact. Saving or deleting leaves grocery checks and recipe requirements untouched.

## A5 · Avoid overwriting another editor

As an administrator, I want to know if a person or agent changed a relationship while I had it open.

- Load the latest revision when expanding a row. Disable repeated submissions while a write is pending.
- If the revision is stale, preserve the draft, fetch the saved version and offer to compare or discard the draft. Require a fresh decision before saving or deleting. If the relationship disappeared, explain what happened and prevent automatic recreation.
- Hide the entry point for non-admins. Handle sign-in and access failures on direct visits and after a role change. The server enforces permissions for each operation.

## CookTime patterns and responsive checks

Use [IngredientsView](../src/CookTime/client-app/src/pages/IngredientsView.tsx) for the page shell, sort control, count and accordion. Follow [IngredientUnifiedRow](../src/CookTime/client-app/src/components/Ingredients/IngredientUnifiedRow.tsx) for inline fields, Save Changes and the separated destructive action. Reuse the [recipe ingredient editor](../src/CookTime/client-app/src/components/IngredientRequirements/IngredientRequirementEdit.tsx) for quantity, unit, ingredient and remove controls, including its display of `count` as “unit”.

Run A3–A5 at the [eight grocery journey sizes](grocery-stories.md#verification). Check touch on the first six sizes and keyboard operation throughout. At narrow widths, stack the summary, repeat field labels and give ingredient search a full line below quantity and unit. Long names and mixed units must wrap without horizontal scrolling. Keep focus visible, name each remove button, announce errors and return focus to the row after saving.

## Implementation dependencies

The [relationship service](../src/CookTime/Services/IngredientRelationships.cs) already supports opening either side, saving all outputs together and deleting by purchase ID. Send the observed `expectedRevision` for updates and deletion. Omit it on creation. The editor must map display units to lowercase API names.

The current search requires text and returns up to 30 matching ingredients. The review list needs a paginated admin query returning one summary per purchase, a filtered count, sorting and last-change details from history. Match aliases on both sides before pagination. Evaluate this read for [MCP parity](mcp.md) when implementing it. The mockup simulates browsing and edits locally. Authorization, persistence and conflicts remain implementation acceptance cases.
