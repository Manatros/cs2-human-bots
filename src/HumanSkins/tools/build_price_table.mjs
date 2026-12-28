// Development tool, not needed at runtime. Writes skin_prices.json and skin_names.json.
// node build_price_table.mjs <folder of the npm package @ianlucas/cs2-lib> <price snapshot.json> <date>
// The snapshot maps market names to { price, doppler? } in USD, e.g. the public CSFloat list of the CSGO Trader extension.
// The plugin never reads a price from the network.
import { readFileSync, writeFileSync } from "node:fs";
import { join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const [lib, snapshot, date] = process.argv.slice(2);
if (!date) throw new Error("usage: build_price_table.mjs <cs2-lib folder> <snapshot.json> <yyyy-mm-dd>");
const load = file => import(pathToFileURL(resolve(lib, "dist", file)));
const { CS2_ITEMS, CS2RarityColorOrder } = await load("index.mjs");
const { english } = await load("translations/english.mjs");
const market = JSON.parse(readFileSync(snapshot, "utf8"));
const here = fileURLToPath(new URL("../", import.meta.url));
const catalog = JSON.parse(readFileSync(join(here, "cosmetic_catalog.json"), "utf8"));

const WEARS = [["Factory New", 0, 0.07], ["Minimal Wear", 0.07, 0.15], ["Field-Tested", 0.15, 0.38], ["Well-Worn", 0.38, 0.45], ["Battle-Scarred", 0.45, 1.01]];
const RARITIES = [null, "consumer", "industrial", "milSpec", "restricted", "classified", "covert", "contraband"];
const CORE = [7, 16, 60, 9, 61, 32, 4, 1];
const CLASSES = [2, 10, 50, 200, 1000];
const median = values => { const a = [...values].sort((x, y) => x - y); return a.length ? (a[(a.length - 1) >> 1] + a[a.length >> 1]) / 2 : 0; };
// Two significant digits: the table is a price class, not a quote.
const round = v => v == null ? null : v < 0.1 ? Math.max(0.03, +v.toFixed(2)) : +v.toPrecision(2);
const classOf = v => CLASSES.filter(limit => v >= limit).length;
const marketPrice = (name, phase) => {
  const entry = market[name];
  if (!entry) return null;
  return (phase ? (entry.doppler ?? entry.starting_at?.doppler)?.[phase] : entry.price) ?? null;
};

const known = { weapon: new Set(), melee: new Set(), glove: new Set() };
for (const w of catalog.weapons) for (const p of w.paints) known.weapon.add(`${w.defIndex}/${p.paintKit}`);
for (const k of catalog.knives) for (const p of k.paints) known.melee.add(`${k.defIndex}/${p.paintKit}`);
for (const g of catalog.gloves) known.glove.add(`${g.defIndex}/${g.paintKit}`);

const items = [];
for (const item of CS2_ITEMS) {
  if (!known[item.type]?.has(`${item.definitionIndex}/${item.variantIndex}`)) continue;
  const name = english[item.id].name;
  const star = item.type === "weapon" ? "" : "★ ";
  const [model, finish] = name.split(" | ");
  const row = { type: item.type, def: item.definitionIndex, paint: item.variantIndex, model,
    finish: finish + (item.alternateName ? ` (${item.alternateName})` : ""), rarity: RARITIES[CS2RarityColorOrder[item.rarityColor]],
    usd: [null, null, null, null, null], stRatio: [], statTrak: false };
  WEARS.forEach(([wear, from, to], i) => {
    if (item.wearMax <= from || item.wearMin >= to) return;
    row.usd[i] = marketPrice(`${star}${name} (${wear})`, item.alternateName);
    const stName = `${star}StatTrak™ ${name} (${wear})`;
    if (item.type === "glove" || !(stName in market)) return;
    row.statTrak = true;
    const st = marketPrice(stName, item.alternateName);
    if (st && row.usd[i]) row.stRatio.push(st / row.usd[i]);
  });
  items.push(row);
}

// Weapons: median per rarity and wear, separately for the weapons everybody buys. Exceptions get their own line.
const weapons = items.filter(i => i.type === "weapon");
const group = i => CORE.includes(i.def) ? "core" : "other";
const weaponRules = {};
for (const g of ["core", "other"]) {
  weaponRules[g] = {};
  for (const r of RARITIES.slice(1)) {
    const rows = weapons.filter(i => group(i) === g && i.rarity === r);
    if (rows.length) weaponRules[g][r] = WEARS.map((_, w) => round(median(rows.map(i => i.usd[w]).filter(v => v != null)) || median(rows.flatMap(i => i.usd).filter(v => v != null))));
  }
}
// Only errors somebody can see get a line: two classes, or one class where one side is worth 20 USD or more.
const off = (usd, rule) => usd.some((v, w) => {
  if (v == null) return false;
  const gap = Math.abs(classOf(v) - classOf(rule[w]));
  return gap > 1 || gap === 1 && Math.max(v, rule[w]) >= 20 && Math.abs(Math.log(v / rule[w])) > Math.log(1.6);
});
const weaponOverrides = weapons.filter(i => off(i.usd, weaponRules[group(i)][i.rarity]));

// Knives: model factor times finish price. Robust fit in the logarithm.
const knives = items.filter(i => i.type === "melee");
const factor = {}, finishUsd = {};
const observed = knives.flatMap(i => i.usd.map((v, w) => ({ def: i.def, key: `${i.finish}#${w}`, v })).filter(o => o.v));
for (let round = 0; round < 40; round++) {
  for (const def of new Set(knives.map(i => i.def))) factor[def] = Math.exp(median(observed.filter(o => o.def === def).map(o => Math.log(o.v / (finishUsd[o.key] ?? 1)))));
  for (const key of new Set(observed.map(o => o.key))) finishUsd[key] = Math.exp(median(observed.filter(o => o.key === key).map(o => Math.log(o.v / factor[o.def]))));
}
const scale = median(Object.values(factor));
const knifeModels = Object.keys(factor).map(def => ({ def: +def, name: knives.find(i => i.def === +def).model, factor: +(factor[def] / scale).toFixed(2) }));
const knifeFinishes = [...new Set(knives.map(i => i.finish))].sort().map(finish => ({ finish,
  paints: [...new Set(knives.filter(i => i.finish === finish).map(i => i.paint))].sort((a, b) => a - b),
  usd: WEARS.map((_, w) => finishUsd[`${finish}#${w}`] ? round(finishUsd[`${finish}#${w}`] * scale) : null) }));
const knifeRule = i => WEARS.map((_, w) => (knifeFinishes.find(f => f.finish === i.finish).usd[w] ?? 0) * knifeModels.find(m => m.def === i.def).factor);
const knifeOverrides = knives.filter(i => i.usd.some((v, w) => v != null && Math.abs(Math.log(v / knifeRule(i)[w])) > Math.log(1.6)));

// Stickers: median per finish; collections in another price range get their own line.
const stickerFinish = name => /\((Glitter|Holo|Foil|Gold|Lenticular)(?:,|\))/.exec(name)?.[1].toLowerCase() ?? "paper";
const stickers = CS2_ITEMS.filter(i => i.type === "sticker" && i.variantIndex > 0)
  .map(i => ({ finish: stickerFinish(english[i.id].name), collection: english[i.id].categoryName, v: marketPrice(english[i.id].name) })).filter(s => s.v);
const stickerRules = Object.fromEntries(["paper", "glitter", "holo", "foil", "gold", "lenticular"].map(f => [f, round(median(stickers.filter(s => s.finish === f).map(s => s.v)))]));
const TIERS = [1, 10, 100];
const tier = v => TIERS.filter(t => v >= t).length;
const stickerCollections = [];
for (const key of [...new Set(stickers.map(s => `${s.collection}#${s.finish}`))].sort()) {
  const [collection, finish] = [key.slice(0, key.lastIndexOf("#")), key.slice(key.lastIndexOf("#") + 1)];
  const v = median(stickers.filter(s => s.collection === collection && s.finish === finish).map(s => s.v));
  if (tier(v) !== tier(stickerRules[finish]) && catalog.stickerCategories.includes(collection)) stickerCollections.push({ collection, finish, usd: round(v) });
}
const agents = CS2_ITEMS.filter(i => i.type === "agent" && !i.isBase).map(i => ({ def: i.definitionIndex, name: english[i.id].name.replace("Agent | ", ""), usd: round(marketPrice(english[i.id].name.replace("Agent | ", ""))) })).filter(a => a.usd);
const ratio = rows => +median(rows.flatMap(i => i.stRatio)).toFixed(2);

const line = value => JSON.stringify(value).replace(/([,:])(?=["\d[{ntf-])/g, "$1 ");
const list = rows => `[\n${rows.map(r => "    " + line(r)).join(",\n")}\n  ]`;
const named = i => ({ item: `${i.model} | ${i.finish}`, def: i.def, paint: i.paint, usd: i.usd.map(round) });
const out = `{
  "about": "Price classes for the bots, USD, rounded to two digits. Order of every usd list: Factory New, Minimal Wear, Field-Tested, Well-Worn, Battle-Scarred; null = does not exist. A skin takes its line in weaponOverrides, otherwise the rule of its rarity. Edit freely, then: bot_skins_reload",
  "source": "Lowest ask on CSFloat, public list of the CSGO Trader extension, ${date}. Rules are medians. Generator: tools/build_price_table.mjs",
  "coreWeapons": ${line(CORE)},
  "weaponRules": {
    "core": {\n${Object.entries(weaponRules.core).map(([r, v]) => `      "${r}": ${line(v)}`).join(",\n")}\n    },
    "other": {\n${Object.entries(weaponRules.other).map(([r, v]) => `      "${r}": ${line(v)}`).join(",\n")}\n    }
  },
  "statTrakFactor": ${line({ milSpec: ratio(weapons.filter(i => i.rarity === "milSpec")), restricted: ratio(weapons.filter(i => i.rarity === "restricted")), classified: ratio(weapons.filter(i => i.rarity === "classified")), covert: ratio(weapons.filter(i => i.rarity === "covert")), knife: ratio(knives) })},
  "knifeModels": ${list(knifeModels)},
  "knifeFinishes": ${list(knifeFinishes)},
  "gloves": ${list(items.filter(i => i.type === "glove").map(named))},
  "agents": ${list(agents)},
  "stickerFinishes": ${line(stickerRules)},
  "stickerCollections": ${list(stickerCollections)},
  "knifeOverrides": ${list(knifeOverrides.map(named))},
  "weaponOverrides": ${list(weaponOverrides.map(named))}
}
`;
JSON.parse(out);
writeFileSync(join(here, "skin_prices.json"), out);

const names = {};
for (const i of items) (names[i.def] ??= { name: i.model, finishes: {}, statTrak: [] }, names[i.def].finishes[i.paint] = i.finish, i.statTrak && names[i.def].statTrak.push(i.paint));
writeFileSync(join(here, "skin_names.json"), `{\n${Object.entries(names).map(([def, n]) => `  "${def}": ${JSON.stringify(n)}`).join(",\n")}\n}\n`);
console.log(`${weapons.length} weapon finishes, ${weaponOverrides.length} overrides; ${knives.length} knives, ${knifeOverrides.length} overrides; StatTrak ${weapons.filter(i => i.statTrak).length} weapon finishes; ${agents.length} agents; ${stickerCollections.length} sticker lines`);
const missing = [...known.weapon].filter(k => !weapons.some(i => `${i.def}/${i.paint}` === k)).length; if (missing) console.log("unnamed weapon paints:", missing);
