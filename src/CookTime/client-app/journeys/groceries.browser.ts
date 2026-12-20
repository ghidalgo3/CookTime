import { test, expect, type Page, type Locator } from "@playwright/test";

// Exercise CookTime's actual cart and client. The API tests own the calculation.
test.beforeEach(async ({ page }) => {
  await page.route("https://**/*", route => new URL(route.request().url()).hostname === "cdn.jsdelivr.net" ? route.continue() : route.abort());
  let quantity = 3,
    selected = false;
  const recipe = {
    name: "Beef Wellington",
    id: "6ff73491-aea1-4502-bfe8-64fd20b854ca",
  };
  const salt = "d7c00714-da70-4a00-8777-000000000004";
  const path = "/api/lists/Groceries";
  await page.route("**/api/**", (route) => {
    const request = route.request();
    const url = new URL(request.url());
    const json = (value: unknown) => route.fulfill({ json: value });
    if (url.pathname === "/api/account/profile")
      return json({ id: "shopper", name: "Cook", roles: ["User"] });
    if (url.pathname === path) return json({ recipes: [{ recipe, quantity }] });
    if (
      url.pathname === path + "/" + recipe.id &&
      request.method() === "PATCH"
    ) {
      quantity = Number(url.searchParams.get("quantity"));
      return json({});
    }
    if (
      url.pathname === path + "/ingredients/" + salt &&
      request.method() === "PUT"
    ) {
      selected = !selected;
      return json({ selected });
    }
    if (url.pathname === path + "/ingredients") {
      if (request.method() === "DELETE") {
        selected = false;
        return json({ clearedCount: 1 });
      }
      return json([
        { ingredient: { id: "flour", name: "Flour" }, quantity: 1.001, unit: "kilogram", selected: false },
        { ingredient: { id: "milk", name: "Milk" }, quantity: 2.0000006762811298, unit: "cup", selected: false },
        {
          ingredient: { id: salt, name: "Kosher salt" },
          quantity: (quantity * 5) / 3,
          unit: "tablespoon",
          selected,
        },
        {
          ingredient: { id: "pepper", name: "Ground black pepper" },
          quantity: quantity * 1.109,
          unit: "teaspoon",
          selected: false,
        },
      ]);
    }
    return json([]);
  });
  await page.goto("/Groceries", { waitUntil: "domcontentloaded" });
  await expect(
    page.getByRole("checkbox", { name: /kosher salt/ }),
  ).toBeVisible({ timeout: 15000 });
});

async function layout(page: Page) {
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - window.innerWidth,
  );
  expect(overflow).toBeLessThanOrEqual(1);
  const controls = page
    .locator("main form")
    .locator("a,button,input,[role=checkbox]");
  const issues = await controls.evaluateAll((elements) => {
    const boxes = elements.map((el) => el.getBoundingClientRect());
    return elements.flatMap((el, i) => {
      const a = boxes[i];
      const clipped =
        a.left < -1 ||
        a.right > innerWidth + 1 ||
        el.scrollWidth > el.clientWidth + 2;
      const overlap = boxes
        .slice(i + 1)
        .some(
          (b) =>
            Math.min(a.right, b.right) - Math.max(a.left, b.left) > 2 &&
            Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 2,
        );
      return clipped || overlap ? [el.outerHTML.slice(0, 140)] : [];
    });
  });
  expect(issues).toEqual([]);
}
async function press(control: Locator) {
  if (test.info().project.use.hasTouch) await control.tap();
  else await control.click();
}
test("G1 · A shopper can scale three Wellingtons and see one salt total", async ({
  page,
}) => {
  const salt = page.getByRole("checkbox", { name: /kosher salt/ });
  await expect(salt).toHaveCount(1);
  await expect(page.getByRole("checkbox", { name: /flour/ })).toHaveText("1.001 kilogram flour");
  await expect(page.getByRole("checkbox", { name: /milk/ })).toHaveText("2 cup milk");
  await expect(salt).toHaveText("5 tablespoon kosher salt");
  await expect(
    page.getByRole("checkbox", { name: /black pepper/ }),
  ).toHaveCount(1);
  await expect(
    page.getByRole("link", { name: "Beef Wellington" }),
  ).toBeVisible();
  await layout(page);
  await press(page.getByRole("button", { name: "Decrease Beef Wellington" }));
  await expect(salt).toHaveText(/^3\s+1⁄3/);
  await press(page.getByRole("button", { name: "Increase Beef Wellington" }));
  await expect(salt).toHaveText("5 tablespoon kosher salt");
  await layout(page);
});
test("G2 · A shopper can check salt, reload and clear checks", async ({
  page,
}) => {
  const salt = page.getByRole("checkbox", { name: /kosher salt/ });
  await press(salt);
  await expect(salt).toBeChecked();
  await expect(salt.locator("s")).toBeVisible();
  await expect(page.getByRole("checkbox").last()).toHaveText(/kosher salt/);
  await layout(page);
  await page.reload({ waitUntil: "domcontentloaded" });
  await expect(salt).toBeChecked();
  await press(page.getByRole("button", { name: "Clear checked" }));
  await expect(salt).not.toBeChecked();
  await salt.press("Space");
  await expect(salt).toBeChecked();
  await layout(page);
});
