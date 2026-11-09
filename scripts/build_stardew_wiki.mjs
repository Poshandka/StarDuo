// SPDX-License-Identifier: GPL-3.0-or-later
// Generate the offline catalog from an owned Switch game's extracted Content.
// The development-only XNB reader is lybell-art/xnb-js (2e533ab).
import { readFile, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { buildGuide } from "./stardew_wiki_guide.mjs";

const [content, xnbCheckout, output] = process.argv.slice(2);
if (!content || !xnbCheckout || !output) {
    process.exitCode = 1;
    throw new Error("Usage: node build_stardew_wiki.mjs CONTENT XNB_JS_CHECKOUT OUTPUT.json");
}

const moduleAt = (file) => import(pathToFileURL(resolve(xnbCheckout, "dist", file)));
const [xnb, readers, stardew] = await Promise.all([
    moduleAt("core/xnb-core.module.js"),
    moduleAt("readers/xnb-readers.module.js"),
    moduleAt("plugins/stardewvalley/index.module.js"),
]);
xnb.setReaders({ ...readers, ...stardew.readers });
xnb.setSchemes(stardew.schemes);
xnb.setEnum(stardew.enums);

async function asset(path) {
    return (await xnb.unpackToXnbData(await readFile(join(content, path + ".xnb")))).content;
}

const assets = [
    "Objects", "BigCraftables", "Tools", "Weapons", "Crops", "Characters", "NPCGiftTastes",
    "Fish", "Locations", "CraftingRecipes", "CookingRecipes", "Bundles.zh-CN",
    "Quests.zh-CN", "SpecialOrders", "Shops", "Machines", "FarmAnimals", "WildTrees", "FruitTrees",
    "Monsters.zh-CN", "mail.zh-CN", "Furniture", "hats.zh-CN", "Boots.zh-CN", "Shirts", "Pants",
    "TailoringRecipes", "MuseumRewards", "MonsterSlayerQuests", "GarbageCans", "TV/CookingChannel",
];
const data = Object.fromEntries(await Promise.all(assets.map(async name => [name, await asset("Data/" + name)])));
const textAssets = [
    "Objects", "BigCraftables", "Tools", "Weapons", "NPCNames", "StringsFromCSFiles",
    "SpecialOrderStrings", "Furniture", "FarmAnimals", "Shirts", "Pants", "Locations", "1_6_Strings",
];
const localized = Object.fromEntries(await Promise.all(textAssets.map(async name => [
    name, await asset("Strings/" + name + ".zh-CN"),
])));

function localize(value, fallback) {
    const match = /^\[LocalizedText Strings[\\/]+([^:]+):([^\]]+)\]$/.exec(value ?? "");
    return match ? localized[match[1]]?.[match[2]] ?? fallback : value || fallback;
}

const entries = new Map();
function add(id, category, name, aliases = []) {
    const entry = { id, category, name, aliases: [...new Set(aliases.filter(text => text && text !== name))], facts: [] };
    entries.set(id, entry);
    return entry;
}
function fact(entry, label, value) {
    if (value !== undefined && value !== null && value !== "") entry.facts.push({ label, value: String(value) });
}
const item = (id) => entries.get(id?.startsWith("(") ? id : "(O)" + id);
const seasons = ["春季", "夏季", "秋季", "冬季"];
const seasonIDs = new Map(["spring", "summer", "fall", "winter"].map((value, index) => [value, index]));
const processedNames = { SmokedFish: "熏鱼", DriedFruit: "果干", DriedMushrooms: "蘑菇干" };

for (const [type, items] of [["O", data.Objects], ["BC", data.BigCraftables]]) {
    for (const [id, definition] of Object.entries(items)) {
        const { Name, DisplayName, Price, SpriteIndex, Texture } = definition;
        const name = (type === "O" && processedNames[id]) || localize(DisplayName, Name);
        if (!name) continue;
        const entry = add(`(${type})${id}`, "item", name, [Name]);
        entry.summary = localize(definition.Description);
        if (type === "O" && !Texture && SpriteIndex >= 0) entry.icon = SpriteIndex;
        if (type === "BC") fact(entry, "类别", "可放置物品");
        if (Price > 0) fact(entry, "基础售价", Price + " 金");
    }
}

const toolUses = {
    Axe: "砍树和劈木头", Pickaxe: "凿石和采矿", Hoe: "翻耕土地和挖掘地点",
    WateringCan: "给作物浇水", FishingRod: "钓鱼", Pan: "淘矿",
};
for (const [id, tool] of Object.entries(data.Tools)) {
    if (!tool.Name) continue;
    const entry = add("(T)" + id, "item", localize(tool.DisplayName, tool.Name), [tool.Name]);
    fact(entry, "类别", "工具");
    const base = id.replace(/^(Copper|Steel|Gold|Iridium)/, "");
    fact(entry, "用途", toolUses[base]);
    entry.summary = localize(tool.Description);
}
for (const [id, weapon] of Object.entries(data.Weapons)) {
    if (!weapon.Name) continue;
    const entry = add("(W)" + id, "item", localize(weapon.DisplayName, weapon.Name), [weapon.Name]);
    entry.summary = localize(weapon.Description);
    if (weapon.Name.endsWith("Scythe")) fact(entry, "用途", "割草和收割可用镰刀采收的作物");
    else fact(entry, "伤害", `${weapon.MinDamage}–${weapon.MaxDamage}`);
}

for (const [seedID, crop] of Object.entries(data.Crops)) {
    const seed = item(seedID), produce = item(crop.HarvestItemId);
    if (!seed || !produce) throw new Error("Missing crop or seed " + seedID);
    fact(seed, "收获", produce.name);
    fact(produce, "种子", seed.name);
    for (const entry of [seed, produce]) {
        if (!entry.aliases.includes("作物")) entry.aliases.push("作物");
        fact(entry, "种植季节", crop.Seasons.map(index => seasons[index]).join("、"));
        fact(entry, "首次成熟", crop.DaysInPhase.reduce((sum, days) => sum + days, 0) + " 天");
        if (crop.RegrowDays > 0) fact(entry, "再次收获", `每 ${crop.RegrowDays} 天`);
    }
}

const byTag = new Map();
for (const [id, definition] of Object.entries(data.Objects)) {
    if (definition.CanBeGivenAsGift === false) continue;
    for (const tag of definition.ContextTags ?? []) {
        if (!byTag.has(tag)) byTag.set(tag, []);
        byTag.get(tag).push(id);
    }
}
function giftNames(tokens) {
    const names = new Set();
    for (const token of tokens.trim().split(/ +/)) {
        for (const id of byTag.get(token) ?? [token.replace(/^\(O\)/, "")]) {
            if (data.Objects[id]?.CanBeGivenAsGift !== false && item(id)) names.add(item(id).name);
        }
    }
    return [...names];
}
for (const [id, character] of Object.entries(data.Characters)) {
    const gifts = data.NPCGiftTastes[id]?.split("/");
    if (!gifts) continue;
    const entry = add("npc:" + id, "villager", localize(character.DisplayName, id), [id]);
    if (character.BirthSeason != null && character.BirthDay > 0) {
        fact(entry, "生日", `${seasons[character.BirthSeason]} ${character.BirthDay} 日`);
    }
    for (const [field, label] of [[1, "个人最爱"], [3, "个人喜欢的物品"], [7, "个人讨厌的物品"]]) {
        const names = giftNames(gifts[field] ?? "");
        if (names.length) fact(entry, label, names.join("、"));
    }
    fact(entry, "送礼", "这里只列出个人偏好中能对应到具体物品的礼物。");
}

const waters = {
    Town: "鹈鹕镇河流", Beach: "海滩海域", Mountain: "山间湖泊",
    Forest: "煤矿森林", Sewer: "下水道", BugLand: "突变虫穴", Desert: "沙漠",
    Woods: "秘密森林", WitchSwamp: "女巫沼泽",
    Submarine: "夜市潜水艇", IslandSouth: "姜岛南部", IslandSouthEast: "海盗湾",
    IslandSouthEastCave: "海盗湾洞穴", IslandWest: "姜岛西部", IslandNorth: "姜岛北部",
    Caldera: "火山口", UndergroundMine: "矿井",
};
const areas = { Lake: "池塘", River: "河流", Ocean: "海水", Freshwater: "淡水", TopPond: "北侧池塘", BottomPond: "南侧池塘" };
function intervals(value) {
    const numbers = value.trim().split(/ +/).map(Number);
    if (numbers.length % 2 || numbers.some(time => !Number.isInteger(time))) throw new Error("Invalid fish hours");
    return numbers.filter((_, i) => i % 2 === 0).map((time, i) => [time, numbers[i * 2 + 1]]);
}

function catchRule(map, spawn, fish) {
    const ordinary = fish && !spawn.IgnoreFishDataRequirements;
    const conditions = (spawn.Condition ?? "").split(",").map(value => value.trim()).filter(Boolean);
    const rule = {
        place: waters[map] + (areas[spawn.FishAreaId] ? " · " + areas[spawn.FishAreaId] : ""),
        seasons: spawn.Season == null ? [] : [spawn.Season],
        weather: ordinary ? ({ sunny: "sun", rainy: "rain", both: "any" })[fish[7]] : "any",
        hours: ordinary ? intervals(fish[5]) : [],
    };
    const notes = [];
    for (const condition of conditions) {
        const fields = condition.split(/ +/);
        if (condition.startsWith("LOCATION_SEASON Here ") || fields[0] === "SEASON") {
            const allowed = fields.slice(fields[0] === "SEASON" ? 1 : 2).map(name => seasonIDs.get(name));
            rule.seasons = rule.seasons.length ? rule.seasons.filter(value => allowed.includes(value)) : allowed;
        } else if (fields[0] === "TIME") {
            rule.hours = intervals(fields.slice(1).join(" "));
        } else if (condition === "WEATHER Here Rain Storm GreenRain") {
            rule.weather = "rain";
        } else if (!condition.startsWith("!PLAYER_SPECIAL_ORDER_RULE_ACTIVE ")) {
            rule.special = true;
        }
    }
    if (map === "Submarine") {
        rule.seasons = [3];
        rule.hours = [[1730, 2600]];
        rule.special = true;
        notes.push("冬季 15–17 日，17:00–23:00 可登船");
    }
    if (spawn.RequireMagicBait) { rule.special = true; notes.push("需要魔法鱼饵"); }
    if (spawn.MinFishingLevel > 0) notes.push("钓鱼等级至少 " + spawn.MinFishingLevel);
    if (spawn.BobberPosition || spawn.PlayerPosition) notes.push("站位或落点有限制");
    if (rule.weather === "rain" && (!rule.seasons.length || rule.seasons.includes(3))) {
        notes.push("冬季需用雨水图腾");
    }
    if (map === "UndergroundMine") notes.push("鱼种随矿井楼层变化");
    if (rule.special && !notes.length) notes.push("需满足对应活动或任务条件");
    if (notes.length) rule.note = notes.join(" · ");
    return rule;
}

const jellies = new Set(["SeaJelly", "RiverJelly", "CaveJelly"]);
for (const [id, text] of Object.entries(data.Fish)) {
    const entry = item(id);
    if (!entry) throw new Error("Missing fish item " + id);
    entry.category = "fish";
    const fields = text.split("/");
    if (fields[1] === "trap") {
        const place = { ocean: "海水", freshwater: "淡水" }[fields[4]];
        fact(entry, "捕捞方式", "蟹笼");
        entry.catches = [{ place, seasons: [], weather: "any", hours: [] }];
    } else {
        fact(entry, "捕捞方式", "鱼竿");
    }
}
for (const id of jellies) {
    const entry = item(id);
    entry.category = "fish";
    fact(entry, "获取方式", "钓鱼时有机会获得");
}
for (const map of Object.keys(waters)) {
    for (const spawn of data.Locations[map].Fish ?? []) {
        if (spawn.Chance <= 0 || !spawn.ItemId?.startsWith("(O)")) continue;
        const id = spawn.ItemId.slice(3), entry = item(id);
        if (entry?.category !== "fish") continue;
        const raw = data.Fish[id]?.split("/");
        if (raw?.[1] === "trap") continue;
        const rule = catchRule(map, spawn, raw);
        entry.catches ??= [];
        if (!entry.catches.some(existing => JSON.stringify(existing) === JSON.stringify(rule))) entry.catches.push(rule);
    }
}
for (const [id, level] of [["158", 20], ["161", 60], ["162", 100]]) {
    const entry = item(id);
    entry.catches ??= [];
    entry.catches.push({ place: `矿井 ${level} 层`, seasons: [], weather: "any", hours: [] });
}
for (const entry of entries.values()) {
    if (entry.category === "fish" && !entry.catches?.length) {
        fact(entry, "钓点", "游戏的通用水域表未列出此鱼的钓点。");
    }
}

const recipes = buildGuide(data, localized, { entries, add, fact, localize, seasons, seasonIDs });
const catalog = [...entries.values()].filter(entry =>
    entry.facts.length || entry.sources?.length || entry.uses?.length || entry.quests?.length || entry.ingredientIn?.length
).sort((a, b) =>
    a.category.localeCompare(b.category) || a.name.localeCompare(b.name, "zh-Hans") || a.id.localeCompare(b.id));
const included = new Set(catalog.map(entry => entry.id));
for (const entry of catalog) {
    for (const relation of [...entry.sources ?? [], ...entry.uses ?? [], ...entry.quests ?? []]) {
        if (relation.target && !included.has(relation.target)) throw new Error("Missing article: " + relation.target);
    }
}
await writeFile(output, JSON.stringify({
    format: "stardew-duo-wiki", schema: 2, revision: 2, gameVersion: "1.6.15",
    source: "Stardew Valley Switch 1.6.15.13, original game data",
    entries: catalog,
    recipes,
}) + "\n");
console.log(`Wrote ${catalog.length} offline entries and ${recipes.length} recipes to ${output}`);
