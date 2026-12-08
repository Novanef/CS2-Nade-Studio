// @ts-check
// Lineup précédent/suivant depuis le menu radio en jeu : main.py appelle window.selectAdjacentLineup
// via evaluate_js puis téléporte vers le lineup renvoyé (voir menu_navigate).
// Ici, on vérifie le côté fenêtre principale : sélection affichée + valeur renvoyée.
// Ordre des pas pour la fixture (carte mirage, tous camps) : les 7 lineups standards
// dans l'ordre des puces, puis Instant window/spawn-1, puis Instant window/spawn-2.
const path = require("node:path");
const { test, expect } = require("@playwright/test");

const INDEX_URL = "file://" + path.join(__dirname, "..", "..", "index.html").replace(/\\/g, "/");
const API_STUB = path.join(__dirname, "..", "fixtures", "api-stub.js");

test.beforeEach(async ({ page }) => {
  await page.addInitScript({ path: API_STUB });
  await page.goto(INDEX_URL);
  await expect(page.locator("#detailSpotName")).toHaveText("Window smoke");
});

test("Lineup suivant sélectionne le lineup suivant et le renvoie à Python", async ({ page }) => {
  await page.evaluate(() => {
    window.__activeLineupCalls = [];
    window.pywebview.api.set_active_lineup = async (id) => window.__activeLineupCalls.push(id);
  });

  const picked = await page.evaluate(() => window.selectAdjacentLineup(1));

  expect(picked).toEqual({ id: "std-ramp", spotName: "Ramp flash" });
  await expect(page.locator("#detailSpotName")).toHaveText("Ramp flash");
  await expect(page.locator("#lineupStrip .chip.active")).toContainText("Ramp flash");
  await expect.poll(() => page.evaluate(() => window.__activeLineupCalls)).toContain("std-ramp");
});

test("Lineup précédent depuis le premier lineup boucle sur le dernier pas (dernier spawn du groupe instant)", async ({ page }) => {
  const picked = await page.evaluate(() => window.selectAdjacentLineup(-1));

  expect(picked).toEqual({ id: "instant-2", spotName: "Instant window" });
  await expect(page.locator("#instantGroupBar")).toBeVisible();
  await expect(page.locator("#instantGroupRadarWrap .instant-marker.selected")).toHaveText("2");
});

test("un spot instant : un pas par spawn capturé, puis retour à la puce suivante", async ({ page }) => {
  await page.getByText("Edge HE 2").click(); // dernier lineup standard
  await expect(page.locator("#detailSpotName")).toHaveText("Edge HE 2");

  const first = await page.evaluate(() => window.selectAdjacentLineup(1));
  expect(first).toEqual({ id: "instant-1", spotName: "Instant window" });
  await expect(page.locator("#instantGroupBar")).toBeVisible();
  await expect(page.locator("#instantGroupRadarWrap .instant-marker.selected")).toHaveText("1");

  const second = await page.evaluate(() => window.selectAdjacentLineup(1));
  expect(second).toEqual({ id: "instant-2", spotName: "Instant window" });
  await expect(page.locator("#instantGroupBar")).toBeVisible();
  await expect(page.locator("#instantGroupRadarWrap .instant-marker.selected")).toHaveText("2");

  const third = await page.evaluate(() => window.selectAdjacentLineup(1));
  expect(third).toEqual({ id: "std-window", spotName: "Window smoke" });
  await expect(page.locator("#instantGroupBar")).toBeHidden();
  await expect(page.locator("#detailSpotName")).toHaveText("Window smoke");
});

test("le radar affiche le point d'impact et le trait de trajectoire d'un lineup qui en a un", async ({ page }) => {
  // Window smoke (fixture) n'a pas d'impact enregistré.
  await expect(page.locator("#radarLanding")).toBeHidden();
  await expect(page.locator("#radarTrajectory")).toBeHidden();

  await page.getByText("Ramp flash").click();

  await expect(page.locator("#radarLanding")).toBeVisible();
  await expect(page.locator("#radarTrajectory")).toBeVisible();
});
