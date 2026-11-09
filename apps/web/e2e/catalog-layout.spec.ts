import { expect, test, type Page } from "@playwright/test";
import { expectAccessible, signInAs, users } from "./fixtures";

// UX-CAT-01: on desktop widths the catalog cards keep every amount inside its box and the price-list import table
// fits its container without horizontal scroll (the margin and status columns stay visible). Overflow is measured on
// the rendered text with a Range, since a nowrap amount can stick out while scrollWidth still equals clientWidth.

async function overflow(page: Page) {
  return page.evaluate(() => {
    const outside = (el: Element, box: Element) => {
      const range = document.createRange();
      range.selectNodeContents(el);
      const t = range.getBoundingClientRect();
      const b = box.getBoundingClientRect();
      const cs = getComputedStyle(box);
      return t.left < b.left + parseFloat(cs.paddingLeft) - 0.5 || t.right > b.right - parseFloat(cs.paddingRight) + 0.5;
    };
    // Text outside its box, or a box sticking out of its card (the grid track grew to the amount's width).
    const inCard = (box: Element) => {
      const card = box.closest(".admin-card");
      if (!card) return true;
      const b = box.getBoundingClientRect();
      const c = card.getBoundingClientRect();
      const cs = getComputedStyle(card);
      return b.left >= c.left + parseFloat(cs.borderLeftWidth) - 0.5 && b.right <= c.right - parseFloat(cs.paddingRight) + 0.5;
    };
    const money = [...document.querySelectorAll(".money dd, .money dt")]
      .filter((el) => el.parentElement && (outside(el, el.parentElement) || !inCard(el.parentElement))).map((el) => el.textContent);
    const wrap = document.querySelector("details.add-panel .table-wrap");
    const cells = [...document.querySelectorAll("details.add-panel table td, details.add-panel table th")]
      .filter((el) => el.textContent?.trim() && !el.querySelector(".sr-only") && outside(el, el)).map((el) => el.textContent);
    const tags = [...document.querySelectorAll("details.add-panel table .tag")].map((el) => el.getClientRects().length === 1 && el.getBoundingClientRect().height < 30);
    return { money, cells, tableScroll: wrap ? wrap.scrollWidth - wrap.clientWidth : null, tags };
  });
}

for (const width of [1280, 1440]) {
  test(`catálogo de la consola sin desbordes a ${width} px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1400 });
    await signInAs(page, users.partnerAdmin, "/portal/admin/catalog");
    await expect(page.locator(".admin-card").first()).toBeVisible();
    const builder = page.locator("details.add-panel").first();
    if (!(await builder.evaluate((d) => (d as HTMLDetailsElement).open))) await builder.locator("summary").click();
    // The import table only renders when a price list is loaded; without one the card checks still apply.
    await page.waitForLoadState("networkidle").catch(() => undefined);
    const result = await overflow(page);
    expect(result.money, "importes fuera de su caja").toEqual([]);
    if (result.tableScroll !== null) {
      expect(result.tableScroll, "scroll horizontal en la tabla de importación").toBeLessThanOrEqual(0);
      expect(result.cells, "celdas cortadas").toEqual([]);
      expect(result.tags.every(Boolean), "ADD-ON en una sola línea").toBe(true);
    }
    await expectAccessible(page, `catálogo ${width}`);
  });
}
