import assert from "node:assert/strict";
import { test } from "node:test";
import { mount } from "./sql-workspace.mjs";

const orders = `SELECT c.NAME, o.ORDER_ID,
       l.QUANTITY * l.UNIT_PRICE AS LINE_TOTAL -- before tax
FROM ORDERS o
JOIN CUSTOMERS c ON c.CUSTOMER_ID = o.CUSTOMER_ID
JOIN ORDER_LINES l ON l.ORDER_ID = o.ORDER_ID
WHERE o.STATUS <> 'CANCELLED'
ORDER BY o.ORDER_DATE DESC`;

/** The builder on some SQL, and what a person does with it. */
async function build(sql, options) {
    const site = await mount(undefined, options), { page, editor, show } = site;
    await editor.fill(sql);
    await show("Builder");
    const builder = page.locator("appblocks-sql-builder"), stage = builder.locator(".stage");
    await stage.waitFor();
    await builder.getByRole("list", { name: "Tables" }).getByText("PRODUCTS").waitFor();
    if (sql) await builder.locator(".card, .problem").first().waitFor();
    const table = name => builder.getByRole("group", { name, exact: true });
    return {
        ...site, builder, stage, table,
        text: () => page.locator("umb-code-editor textarea").inputValue(),
        join: text => builder.getByRole("button", { name: text }),
        column: (name, column) => builder.locator(`.column[data-table="${name}"][data-column="${column}"]`),
        menu: async (on, item) => {
            await on.click({ button: "right" });
            if (item) await builder.getByRole("menu").getByText(item).click();
        },
        /** The tables a join's arrows touch. */
        arrows: async index => {
            const places = async locator => (await locator.all()).reduce(async (all, one) => [...await all, await one.boundingBox()], []);
            const tips = await places(builder.locator(".join").nth(index).locator(".tip")), cards = builder.locator(".card"), found = [];
            for (const tip of tips) for (const card of await cards.all()) {
                const box = await card.boundingBox();
                if (Math.abs(tip.x + tip.width - box.x) < 3 || Math.abs(tip.x - box.x - box.width) < 3) if (tip.y > box.y && tip.y < box.y + box.height) found.push(await card.getByRole("group").getAttribute("aria-label"));
            }
            return found.sort();
        },
    };
}

test("the SQL is drawn, and a join's type is chosen on its right-click menu", async () => {
    const { page, errors, runs, builder, join, menu, arrows, text, editor, show } = await build(orders);
    assert.equal(await builder.locator(".card").count(), 3);
    assert.deepEqual([await arrows(0), await builder.locator(".join .line").first().getAttribute("stroke-dasharray")], [[], null]);
    await menu(join("Inner join, c.CUSTOMER_ID = o.CUSTOMER_ID"));
    assert.deepEqual(await builder.getByRole("menu").getByRole("menuitemradio").allInnerTexts(), ["Inner", "Left, all ORDERS", "Right, all CUSTOMERS", "Full"]);
    assert.equal(await builder.getByRole("menuitemradio", { checked: true }).innerText(), "Inner");
    await builder.getByText("Left, all ORDERS").click();
    assert.equal(await text(), orders.replace("JOIN CUSTOMERS", "LEFT JOIN CUSTOMERS"));
    assert.deepEqual(await arrows(0), ["c"]);
    assert.equal(await builder.locator(".join .line").first().getAttribute("stroke-dasharray"), "7 4");
    await menu(join("Left join"), "Right, all CUSTOMERS");
    assert.deepEqual(await arrows(0), ["o"]);
    await menu(join("Right join"), "Full");
    assert.deepEqual(await arrows(0), ["c", "o"]);
    await page.getByRole("button", { name: "Run" }).click();
    await page.getByRole("cell", { name: "Bolt" }).waitFor();
    assert.deepEqual([runs[0].sql, runs[0].from, runs[0].to], [orders.replace("JOIN CUSTOMERS", "FULL JOIN CUSTOMERS"), 0, 0]);
    for (let i = 0; i < 3; i++) await builder.getByRole("button", { name: "Undo" }).click();
    assert.equal(await text(), orders, "Undo gives back the same text");
    await builder.getByRole("button", { name: "Redo" }).click();
    assert.match(await text(), /\nLEFT JOIN CUSTOMERS/);
    await show("SQL");
    await editor.fill("SELECT 1;\nSELECT NAME FROM STAFF;\nDELETE FROM STAFF");
    await editor.evaluate(area => area.setSelectionRange(20, 20));
    await show("Builder");
    await builder.getByRole("group", { name: "STAFF" }).waitFor();
    await builder.getByLabel("FULL_NAME").check();
    assert.equal(await text(), "SELECT 1;\nSELECT NAME, FULL_NAME FROM STAFF;\nDELETE FROM STAFF", "Only the statement at the cursor changes");
    await page.getByRole("button", { name: "Run" }).click();
    await page.waitForTimeout(100);
    assert.equal(runs[1].from, 10);
    assert.deepEqual(errors, []);
});

test("a query is made with the mouse alone", async () => {
    const { page, errors, builder, stage, table, column, text, show, editor } = await build("");
    const listed = name => builder.getByRole("list", { name: "Tables" }).getByRole("button", { name, exact: true });
    const middle = async locator => { const { x, y, width, height } = await locator.boundingBox(); return [x + width / 2, y + height / 2]; };
    const pull = async (from, to) => { await page.mouse.move(...from); await page.mouse.down(); await page.mouse.move(...to, { steps: 6 }); };
    await listed("ORDERS").dragTo(stage, { targetPosition: { x: 120, y: 60 } });
    await table("ORDERS").waitFor();
    assert.equal(await text(), "SELECT *\nFROM ORDERS");
    await listed("CUSTOMERS").click();
    await table("CUSTOMERS").waitFor();
    assert.equal(await text(), "SELECT *\nFROM ORDERS\nJOIN CUSTOMERS ON CUSTOMERS.CUSTOMER_ID = ORDERS.CUSTOMER_ID", "The one foreign key between them joins them");
    await column("CUSTOMERS", "NAME").getByRole("checkbox").check();
    await column("CUSTOMERS", "NAME").getByRole("checkbox").waitFor();
    await column("ORDERS", "STATUS").getByRole("checkbox").check();
    assert.match(await text(), /^SELECT CUSTOMERS\.NAME, ORDERS\.STATUS\n/);
    // Two keys lead to STAFF, so the builder asks which.
    await listed("STAFF").click();
    await builder.getByText("Join STAFF on").waitFor();
    await builder.getByRole("button", { name: "STAFF_ID = ORDERS.TAKEN_BY" }).click();
    assert.match(await text(), /JOIN STAFF ON STAFF\.STAFF_ID = ORDERS\.TAKEN_BY$/);
    // No key leads to the category, but the name of a column does.
    await listed("PRODUCTS").click();
    await table("PRODUCTS").waitFor();
    await builder.getByRole("img", { name: "Not joined" }).waitFor();
    await listed("PRODUCT_CATEGORY").click();
    await builder.getByRole("button", { name: "KEY = PRODUCTS.CATEGORY_KEY" }).click();
    assert.match(await text(), /CROSS JOIN PRODUCTS\nJOIN PRODUCT_CATEGORY ON PRODUCT_CATEGORY\."KEY" = PRODUCTS\.CATEGORY_KEY$/);
    await table("PRODUCT_CATEGORY").getByRole("button", { name: "Remove PRODUCT_CATEGORY" }).click();
    // A line pulled from one column to another joins their tables, and the column under it shows where it would go.
    const grip = (name, of) => column(name, of).locator(".grip");
    await grip("PRODUCTS", "PRODUCT_ID").scrollIntoViewIfNeeded();
    await pull(await middle(grip("STAFF", "STAFF_ID")), await middle(column("PRODUCTS", "PRODUCT_ID")));
    await builder.locator(".column.over").waitFor();
    await builder.locator(".pull").waitFor({ state: "attached" });
    await page.mouse.up();
    assert.match(await text(), /\nJOIN PRODUCTS ON PRODUCTS\.PRODUCT_ID = STAFF\.STAFF_ID$/);
    assert.equal(await builder.locator(".pull").count(), 0);
    await stage.evaluate(element => element.scrollTo(0, 0));
    const before = await table("ORDERS").boundingBox(), line = await builder.locator(".join .line").first().getAttribute("d");
    await pull(await middle(table("ORDERS").locator("span").first()), [before.x + 60, before.y + 90]);
    await page.mouse.up();
    const after = await table("ORDERS").boundingBox();
    assert.ok(after.y > before.y + 30, "A table moves with the pointer");
    assert.notEqual(await builder.locator(".join .line").first().getAttribute("d"), line, "and its lines with it");
    await show("SQL");
    await editor.press("End");
    await show("Builder");
    assert.deepEqual(await table("ORDERS").boundingBox(), after, "Tables stay where they were put");
    assert.deepEqual(errors, []);
});

test("the grid and the conditions change the text", async () => {
    const { builder, text, menu, column } = await build(orders);
    await builder.getByLabel("Name of column 2").fill("Order no");
    await builder.getByLabel("Name of column 2").press("Enter");
    assert.match(await text(), /o\.ORDER_ID AS "Order no",/);
    await builder.getByLabel("Function of column 3").selectOption("SUM");
    assert.match(await text(), /SUM\(l\.QUANTITY \* l\.UNIT_PRICE\) AS LINE_TOTAL -- before tax\n[^]*\nGROUP BY c\.NAME, o\.ORDER_ID$/);
    await builder.getByLabel("Sort of column 3").selectOption("DESC");
    await builder.getByLabel("Column", { exact: true }).selectOption("SUM(l.QUANTITY * l.UNIT_PRICE)");
    await builder.getByLabel("Test").fill("> 100");
    await builder.getByLabel("Test").press("Enter");
    assert.match(await text(), /\nHAVING SUM\(l\.QUANTITY \* l\.UNIT_PRICE\) > 100\nORDER BY SUM\(l\.QUANTITY \* l\.UNIT_PRICE\) DESC$/);
    await menu(column("c", "REGION"), "Add condition");
    await builder.getByLabel("Test").pressSequentially("IS NULL");
    await builder.getByLabel("Test").press("Enter");
    assert.match(await text(), /WHERE o\.STATUS <> 'CANCELLED' AND c\.REGION IS NULL\n/);
    await builder.getByLabel("Condition 1").fill("o.STATUS = (");
    await builder.getByLabel("Condition 1").press("Enter");
    await builder.getByText("( is not closed").waitFor();
    assert.equal(await builder.getByLabel("Condition 1").inputValue(), "o.STATUS <> 'CANCELLED'", "What cannot be read is not taken");
    await builder.getByRole("button", { name: "Remove c.REGION IS NULL" }).click();
    await builder.getByRole("row").nth(1).getByRole("button", { name: "Move down" }).click();
    assert.match(await text(), /^SELECT o\.ORDER_ID AS "Order no", c\.NAME,\n/);
    await builder.getByRole("row").nth(1).getByRole("button", { name: /^Remove/ }).click();
    assert.match(await text(), /^SELECT c\.NAME,\n/);
});

test("properties are reached from the menus", async () => {
    const { builder, text, menu, join, table, column, stage, page } = await build(orders);
    const sheet = builder.getByRole("dialog");
    await menu(join("l.ORDER_ID = o.ORDER_ID"), "Properties");
    await sheet.getByText("ORDER_LINES and ORDERS").waitFor();
    await sheet.getByLabel("Type").selectOption("Left");
    await sheet.getByLabel("On").fill("l.ORDER_ID >= o.ORDER_ID");
    await sheet.getByRole("button", { name: "OK" }).click();
    assert.match(await text(), /\nLEFT JOIN ORDER_LINES l ON l\.ORDER_ID >= o\.ORDER_ID\n/);
    await builder.locator(".join text").waitFor();
    await menu(table("c"), "Properties");
    assert.deepEqual(await sheet.getByRole("row").allInnerTexts(), ["Column\tType\tKey", "CUSTOMER_ID\tINTEGER\tPrimary", "NAME\tTEXT\t", "REGION\tTEXT\t", "ACCOUNT_REP\tINTEGER\tSTAFF.STAFF_ID"]);
    await sheet.getByLabel("Alias").fill("o");
    await sheet.getByLabel("Alias").press("Enter");
    await sheet.getByText("o is already used").waitFor();
    await sheet.getByLabel("Alias").fill("buyer");
    await sheet.getByLabel("Alias").press("Enter");
    assert.match(await text(), /^SELECT buyer\.NAME,[^]*\nJOIN CUSTOMERS buyer ON buyer\.CUSTOMER_ID = o\.CUSTOMER_ID/);
    assert.equal(await table("buyer").evaluate(element => element === element.getRootNode().activeElement), true, "The focus goes back to where the menu was opened");
    await menu(column("o", "TAKEN_BY"), "Properties");
    assert.equal(await sheet.getByRole("definition").last().innerText(), "STAFF.STAFF_ID");
    await page.keyboard.press("Escape");
    await sheet.waitFor({ state: "detached" });
    await stage.click({ button: "right", position: { x: 8, y: 8 } });
    await builder.getByRole("menuitem", { name: "Properties" }).click();
    await sheet.getByLabel("Distinct").check();
    await sheet.getByRole("button", { name: "OK" }).click();
    assert.match(await text(), /^SELECT DISTINCT buyer/);
});

test("the keyboard reaches joins, tables and their menus", async () => {
    const { page, builder, join, table, text } = await build(orders);
    const focused = () => builder.evaluate(element => element.shadowRoot.activeElement?.dataset.key ?? element.shadowRoot.activeElement?.textContent.trim());
    await join("Inner join, c.").focus();
    await page.keyboard.press("Shift+F10");
    assert.equal(await focused(), "Inner");
    await page.keyboard.press("ArrowDown");
    await page.keyboard.press("Enter");
    assert.match(await text(), /\nLEFT JOIN CUSTOMERS/);
    assert.equal(await focused(), "j:1.0");
    await page.keyboard.press("Enter");
    await page.keyboard.press("Escape");
    assert.equal(await builder.getByRole("menu").count(), 0);
    assert.equal(await focused(), "j:1.0");
    await page.keyboard.press("Delete");
    assert.match(await text(), /\nCROSS JOIN CUSTOMERS c\n/);
    await page.keyboard.press("Control+z");
    assert.match(await text(), /\nLEFT JOIN CUSTOMERS/);
    const before = await table("c").boundingBox();
    await table("c").focus();
    await page.keyboard.press("ArrowRight");
    assert.equal((await table("c").boundingBox()).x, before.x + 10);
    await page.keyboard.press("Delete");
    assert.equal(await builder.locator(".card").count(), 2);
    assert.doesNotMatch(await text(), /CUSTOMERS|c\.NAME/);
});

test("SQL that cannot be read stays as it is, and the builder leads to the place", async () => {
    const { page, builder, show, editor, stage, text } = await build(orders);
    await show("SQL");
    await editor.fill("SELECT NAME,\n  REGION,\nFROM CUSTOMERS");
    await show("Builder");
    const problem = builder.getByRole("alert");
    assert.equal(await problem.innerText(), "Line 3: Something is missing before FROM");
    assert.equal(await builder.locator(".card").count(), 3, "The last diagram stays");
    assert.equal(await stage.evaluate(element => element.inert), true);
    await page.locator("uui-tab .wrong").waitFor();
    await problem.getByRole("button").click();
    assert.equal(await editor.evaluate(area => area.selectionStart), 23);
    await editor.fill("SELECT NAME,\n  REGION\nFROM CUSTOMERS");
    await page.locator("uui-tab .wrong").waitFor({ state: "detached" });
    await show("Builder");
    await builder.getByRole("group", { name: "CUSTOMERS" }).waitFor();
    await show("SQL");
    await editor.fill("DELETE FROM CUSTOMERS");
    await show("Builder");
    assert.equal(await problem.innerText(), "DELETE has no diagram");
    assert.equal(await page.locator("uui-tab .wrong").count(), 0, "Nothing is wrong with it");
    assert.equal(await text(), "DELETE FROM CUSTOMERS");
});

test("each part of a WITH query has its diagram", async () => {
    const { builder, text } = await build("WITH totals AS (SELECT CUSTOMER_ID, COUNT(*) AS N FROM ORDERS GROUP BY CUSTOMER_ID)\nSELECT c.NAME, t.N FROM CUSTOMERS c JOIN totals t ON t.CUSTOMER_ID = c.CUSTOMER_ID");
    assert.deepEqual(await builder.locator(".column[data-table=t]").allInnerTexts(), ["CUSTOMER_ID", "N"]);
    await builder.getByRole("button", { name: "totals" }).click();
    await builder.getByLabel("TAKEN_BY").check();
    assert.match(await text(), /^WITH totals AS \(SELECT CUSTOMER_ID, COUNT\(\*\) AS N, TAKEN_BY FROM ORDERS GROUP BY CUSTOMER_ID, TAKEN_BY\)\n/);
    await builder.getByRole("button", { name: "Query" }).click();
    assert.deepEqual(await builder.locator(".column[data-table=t]").allInnerTexts(), ["CUSTOMER_ID", "N", "TAKEN_BY"]);
});

test("a long press opens the menu on a touch screen", async () => {
    const { page, builder, join, table, text } = await build(orders, { hasTouch: true });
    const touch = await page.context().newCDPSession(page);
    const hold = async (locator, milliseconds) => {
        const { x, y, width, height } = await locator.boundingBox(), points = [{ x: x + width / 2, y: y + height / 2 }];
        await touch.send("Input.dispatchTouchEvent", { type: "touchStart", touchPoints: points });
        await page.waitForTimeout(milliseconds);
        await touch.send("Input.dispatchTouchEvent", { type: "touchEnd", touchPoints: [] });
    };
    await hold(table("o").locator("span").first(), 150);
    assert.equal(await builder.getByRole("menu").count(), 0);
    await hold(table("o").locator("span").first(), 700);
    await builder.getByRole("menuitem", { name: "Select all" }).tap();
    assert.match(await text(), /o\.STATUS,\s*o\.ORDER_DATE,\s*o\.TAKEN_BY/);
    await hold(join("Inner join, c."), 700);
    await builder.getByText("Left, all ORDERS").tap();
    assert.match(await text(), /\nLEFT JOIN CUSTOMERS/);
});
