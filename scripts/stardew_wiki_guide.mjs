// SPDX-License-Identifier: GPL-3.0-or-later
// Build links from versioned game tables. Unknown dynamic queries are not
// treated as guaranteed sources or accepted quest items.

const ingredientCategories = {
    "-4": "任意鱼类", "-5": "任意鸡蛋类", "-6": "任意奶类", "-777": "任意季节野生种子",
};
const seasonSeeds = new Set(["495", "496", "497", "498"]);
const categoryTags = {
    "-4": "category_fish", "-5": "category_egg", "-6": "category_milk", "-7": "category_cooking",
    "-12": "category_minerals", "-16": "category_building_resources", "-20": "category_junk",
    "-74": "category_seeds", "-75": "category_vegetable", "-79": "category_fruits",
    "-80": "category_flowers", "-81": "category_greens",
};
const skills = { Farming: "耕种", Fishing: "钓鱼", Foraging: "采集", Mining: "采矿", Combat: "战斗" };
const shops = {
    SeedShop: "皮埃尔的杂货店", Joja: "Joja 超市", Blacksmith: "铁匠铺", ClintUpgrade: "铁匠铺",
    FishShop: "鱼店", AnimalShop: "玛妮的牧场", Carpenter: "木匠商店", Saloon: "星之果实餐吧",
    AdventureShop: "探险家公会", DesertTrade: "沙漠商人", IslandTrade: "姜岛商人", Sandy: "绿洲",
    ShadowShop: "科罗布斯", Traveler: "旅行货车", Dwarf: "矿井矮人", VolcanoShop: "火山商店",
    Bookseller: "书商", BooksellerTrade: "书商交换", QiGemShop: "齐先生的核桃房", HatMouse: "帽子老鼠",
    Casino: "赌场", Hospital: "诊所", IceCreamStand: "冰淇淋摊", ResortBar: "姜岛度假村酒吧",
    BoxOffice: "电影院售票处", Raccoon: "浣熊商店", Catalogue: "目录",
    "Furniture Catalogue": "家具目录", JojaFurnitureCatalogue: "Joja 家具目录",
    JunimoFurnitureCatalogue: "祝尼魔家具目录", RetroFurnitureCatalogue: "复古家具目录",
    TrashFurnitureCatalogue: "垃圾家具目录", WizardFurnitureCatalogue: "法师家具目录",
};
const festivals = {
    DanceOfTheMoonlightJellies: "月光水母之舞", EggFestival: "复活节", FeastOfTheWinterStar: "冬日星盛宴",
    FestivalOfIce: "冰雪节", FlowerDance: "花舞节", Luau: "夏威夷宴会",
    NightMarket: "夜市", SpiritsEve: "万灵节", StardewValleyFair: "星露谷展览会",
};
const trees = {
    1: "橡树", 2: "枫树", 3: "松树", 6: "棕榈树", 7: "蘑菇树", 8: "桃花心木",
    9: "姜岛棕榈树", 10: "绿雨树", 11: "绿雨树", 12: "绿雨树", 13: "神秘树",
};
const weekdays = {
    Monday: "周一", Tuesday: "周二", Wednesday: "周三", Thursday: "周四",
    Friday: "周五", Saturday: "周六", Sunday: "周日",
};
const objectOutputs = {
    Juice: "350", Wine: "348", Pickle: "342", Jelly: "344", Honey: "340", AgedRoe: "447",
    Roe: "812", SmokedFish: "SmokedFish", DriedFruit: "DriedFruit", DriedMushroom: "DriedMushrooms",
};

function words(value) {
    return (value ?? "").trim().split(/\s+/).filter(Boolean);
}

function clean(value) {
    return value?.replace(/\^[\^ ]*/g, " ").trim();
}

function link(entry, section, title, detail, target) {
    if (!entry || !title) return;
    const row = { title, detail: detail || undefined, target: target?.id };
    const rows = entry[section] ??= [];
    if (!rows.some(value => value.title === row.title && value.detail === row.detail && value.target === row.target)) {
        rows.push(row);
    }
}

export function buildGuide(data, localized, { entries, add, fact, localize, seasons, seasonIDs }) {
    const entryFor = (id, type = "O") => {
        if (!id || typeof id !== "string") return undefined;
        return entries.get(id.startsWith("(") ? id : "(" + type + ")" + id);
    };
    const villager = (id) => entries.get("npc:" + id);
    const villagerName = (id) => villager(id)?.name || localized.NPCNames[id] || ({ Qi: "齐先生", Gunther: "冈瑟",
        Marlon: "马龙", Henchman: "守卫", Birdie: "贝啼",
    })[id] || id;
    const locationName = (id) => localize(data.Locations[id]?.DisplayName) || ({
        Default: "多个区域", Farm: "农场", FarmCave: "农场洞穴", UndergroundMine: "矿井",
        Farm_Forest: "森林农场", Farm_Beach: "海滩农场", Farm_Hilltop: "山顶农场",
    })[id] || id;
    const objects = Object.entries(data.Objects).map(([id, definition]) => {
        const tags = new Set(definition.ContextTags ?? []);
        tags.add("id_o_" + id.toLowerCase());
        tags.add("item_" + definition.Name.toLowerCase().replaceAll(" ", "_"));
        if (categoryTags[definition.Category]) tags.add(categoryTags[definition.Category]);
        if (definition.Type) tags.add("item_type_" + definition.Type.toLowerCase());
        return { id, definition, entry: entryFor(id), tags };
    }).filter(({ entry }) => entry);
    const objectByName = new Map();
    for (const { definition, entry } of objects) {
        if (!objectByName.has(definition.Name) || definition.Price > 0) objectByName.set(definition.Name, entry);
    }

    function seasonName(season) {
        return typeof season === "number" ? seasons[season] : seasons[seasonIDs.get(season?.toLowerCase())];
    }

    function conditions(value) {
        const result = [];
        for (const clause of (value ?? "").split(",").map(part => part.trim()).filter(Boolean)) {
            const [key, ...args] = words(clause);
            let detail;
            if (key === "SEASON" || (key === "LOCATION_SEASON" && args[0] === "Here")) {
                detail = args.slice(key === "SEASON" ? 0 : 1).map(seasonName).filter(Boolean).join("、");
            } else if (key === "!YEAR" && args[0] === "2") {
                detail = "第 1 年";
            } else if (key === "YEAR" && Number(args[0]) > 0) {
                detail = "第 " + args[0] + " 年起";
            } else if (key === "DAY_OF_WEEK") {
                detail = args.map(day => weekdays[day]).filter(Boolean).join("、");
            } else if (key === "DAY_OF_MONTH") {
                detail = args.join("、") + " 日";
            } else if (key === "PLAYER_HEARTS" && args.length >= 3) {
                detail = villagerName(args[1]) + " " + args[2] + " 心起";
            } else if (key === "MINE_LOWEST_LEVEL_REACHED" && Number(args[0]) > 0) {
                detail = "到达矿井 " + args[0] + " 层后";
            } else if (key === "PLAYER_FISHING_LEVEL" && Number(args.at(-1)) > 0) {
                detail = "钓鱼 " + args.at(-1) + " 级起";
            } else if (["RANDOM", "SYNCED_RANDOM", "SYNCED_CHOICE"].includes(key)) {
                detail = "随机出现";
            }
            result.push(detail || "随进度或条件出现");
        }
        return [...new Set(result)].join(" · ");
    }

    function addEquipment(table, type, label, nameOf) {
        for (const [id, value] of Object.entries(table)) {
            const name = nameOf(value);
            if (!name || name === "Error Item") continue;
            const rawName = typeof value === "string" ? value.split("/")[0] : value.Name;
            const entry = add("(" + type + ")" + id, "item", name, [rawName]);
            fact(entry, "类别", label);
            if (type === "F") link(entry, "uses", "摆放家具", "可用于房间布置");
            else link(entry, "uses", "穿戴", "可装备到对应栏位");
        }
    }
    addEquipment(data.Furniture, "F", "家具", value => {
        const fields = value.split("/");
        return localize(fields[7], fields[0]);
    });
    addEquipment(data["hats.zh-CN"], "H", "帽子", value => value.split("/").at(-1) || value.split("/")[0]);
    addEquipment(data["Boots.zh-CN"], "B", "鞋靴", value => value.split("/").at(-1) || value.split("/")[0]);
    addEquipment(data.Shirts, "S", "上衣", value => localize(value.DisplayName, value.Name));
    addEquipment(data.Pants, "P", "裤子", value => localize(value.DisplayName, value.Name));

    const recipes = [];
    const recipesByKey = new Map();
    const recipesByProduct = new Map();
    for (const [kind, table] of [["craft", data.CraftingRecipes], ["cook", data.CookingRecipes]]) {
        for (const [name, value] of Object.entries(table)) {
            const fields = value.split("/");
            const [result, amount = "1"] = words(fields[2]);
            const product = entryFor(result, kind === "craft" && fields[3] === "true" ? "BC" : "O");
            if (!product) throw new Error("Recipe has no product: " + name);
            const unlocks = [];
            const [mode, subject, level] = words(fields[kind === "craft" ? 4 : 3]);
            if (mode === "default") unlocks.push("初始配方");
            if (mode === "s" && skills[subject]) unlocks.push(skills[subject] + " " + level + " 级");
            if (mode === "f") unlocks.push(villagerName(subject) + " " + level + " 心后的信件");
            if (name === "Cask") unlocks.push("升级农舍并解锁地窖");
            const ingredients = [];
            const materials = words(fields[0]);
            for (let i = 0; i < materials.length; i += 2) {
                const id = materials[i], count = Number(materials[i + 1]);
                const ingredient = entryFor(id);
                const label = ingredient?.name ?? ingredientCategories[id];
                if (!label || !Number.isInteger(count) || count < 1) throw new Error("Invalid ingredient: " + name + " " + id);
                ingredients.push({ target: ingredient?.id, label, amount: count });
                const members = ingredient ? [ingredient] : objects.filter(object =>
                    id === "-777" ? seasonSeeds.has(object.id) : object.definition.Category === Number(id)
                ).map(object => object.entry);
                for (const member of members) {
                    (member.ingredientIn ??= []).push(kind + ":" + name);
                }
            }
            const recipe = { id: kind + ":" + name, kind, product: product.id, amount: Number(amount), ingredients, unlocks };
            recipes.push(recipe);
            recipesByKey.set(recipe.id, recipe);
            (recipesByProduct.get(product.id) ?? recipesByProduct.set(product.id, []).get(product.id)).push(recipe);
            link(product, "sources", kind === "craft" ? "制作" : "烹饪", "材料和解锁条件见配方");
        }
    }
    // This profession changes the native crab pot recipe without changing
    // its ID in Data/CraftingRecipes.
    const crabPot = recipesByKey.get("craft:Crab Pot");
    if (crabPot) {
        const materials = [entryFor("388"), entryFor("334")];
        const variant = {
            ...crabPot, id: "craft:Crab Pot:Trapper", unlocks: ["捕猎者职业"],
            ingredients: materials.map((item, i) => ({ target: item.id, label: item.name, amount: [25, 2][i] })),
        };
        recipes.push(variant);
        for (const item of materials) (item.ingredientIn ??= []).push(variant.id);
    }
    for (const episode of Object.values(data["TV/CookingChannel"])) {
        const recipe = recipesByKey.get("cook:" + episode.split("/")[0]);
        if (recipe) recipe.unlocks.push("电视《酱料女皇》");
    }

    function shopName(id, shop) {
        if (shops[id]) return shops[id];
        if (id.startsWith("DesertFestival_")) {
            const owner = id.slice("DesertFestival_".length);
            return "沙漠节" + (owner === "EggShop" ? "兑换摊" : " · " + villagerName(owner));
        }
        if (id.startsWith("Festival_")) {
            const [, festival, booth] = id.split("_");
            const seller = booth === "Pierre" ? "皮埃尔摊位" : booth === "TravelingMerchant" ? "旅行货车" :
                booth === "MagicBoat" ? "魔法船" : booth === "DecorationBoat" ? "装饰船" : "兑换摊";
            return (festivals[festival] || festival) + " · " + seller;
        }
        const owner = shop.Owners?.find(value => value.Name && value.Name !== "None")?.Name;
        return owner ? villagerName(owner) + "的商店" : undefined;
    }
    for (const [id, shop] of Object.entries(data.Shops)) {
        if (["AdventureGuildRecovery", "LostItems"].includes(id)) continue;
        const name = shopName(id, shop);
        if (!name) continue;
        for (const stock of shop.Items ?? []) {
            const products = [...new Set([stock.ItemId, ...(stock.RandomItemId ?? [])])]
                .map(id => entryFor(id)).filter(Boolean);
            const trade = entryFor(stock.TradeItemId);
            for (const product of products) {
                const price = stock.Price > 0 ? stock.Price + " 金" : "";
                const cost = [price, trade ? (stock.TradeItemAmount || 1) + " × " + trade.name : ""].filter(Boolean).join(" + ");
                const night = /^Festival_NightMarket_MagicBoat_Day([1-3])$/.exec(id);
                const detail = [cost || (stock.TradeItemId ? "用指定物品兑换" : "出售"),
                    night ? "冬季 " + (14 + Number(night[1])) + " 日" : "",
                    conditions(stock.Condition), conditions(stock.PerItemCondition),
                    stock.RandomItemId?.length ? "随机库存" : ""].filter(Boolean).join(" · ");
                if (stock.IsRecipe) {
                    for (const recipe of recipesByProduct.get(product.id) ?? []) {
                        recipe.unlocks.push(name + " · " + detail);
                    }
                } else {
                    link(product, "sources", name, detail, trade);
                    link(trade, "uses", name + "兑换", "可换 " + product.name + (cost ? " · " + cost : ""), product);
                }
            }
        }
    }

    function matchesTags(object, text, conditionalTags = new Set()) {
        return text.split(",").every(group => group.split("/").some(part => {
            const tag = part.trim();
            return !tag || (tag.startsWith("!") ? !object.tags.has(tag.slice(1)) :
                object.tags.has(tag) || conditionalTags.has(tag));
        }));
    }

    for (const [id, crop] of Object.entries(data.Crops)) {
        const seed = entryFor(id), produce = entryFor(crop.HarvestItemId);
        const growth = crop.Seasons.map(seasonName).join("、") + " · " +
            crop.DaysInPhase.reduce((sum, days) => sum + days, 0) + " 天首次成熟";
        link(seed, "uses", "播种后收获 " + produce.name, growth, produce);
        link(produce, "sources", "种植 " + seed.name, growth, seed);
    }
    link(entryFor("472"), "sources", "农舍起步礼盒", "标准开局可领取 15 粒");
    for (const [id, tree] of Object.entries(data.FruitTrees)) {
        const sapling = entryFor(id);
        for (const fruit of tree.Fruit ?? []) {
            const produce = entryFor(fruit.ItemId);
            const timing = tree.Seasons.map(seasonName).join("、") + "结果";
            if (produce && sapling) {
                link(produce, "sources", "种植 " + sapling.name, timing, sapling);
                link(sapling, "uses", "长成后产出 " + produce.name, timing, produce);
            }
        }
    }
    for (const [id, tree] of Object.entries(data.WildTrees)) {
        const name = trees[id];
        if (!name) continue;
        const seed = entryFor(tree.SeedItemId);
        if (tree.SeedOnChopChance > 0 || tree.SeedOnShakeChance > 0) {
            link(seed, "sources", name, "摇树或砍树时有机会获得");
        }
        if (tree.SeedPlantable) link(seed, "uses", "种植" + name, "长成后可砍伐或采集产物");
        for (const [table, action] of [[tree.ChopItems, "砍伐"], [tree.SeedDropItems, "摇树或砍树"], [tree.TapItems, "树液采集器"]]) {
            for (const drop of table ?? []) {
                const timing = [drop.Season == null ? "" : seasonName(drop.Season),
                    drop.DaysUntilReady > 0 ? drop.DaysUntilReady + " 天" : "", conditions(drop.Condition),
                    drop.ForStump ? "树桩" : ""].filter(Boolean).join(" · ");
                link(entryFor(drop.ItemId), "sources", name + " · " + action, timing, seed);
            }
        }
    }
    if (Object.values(data.WildTrees).some(tree => tree.DropWoodOnChop)) {
        link(entryFor("388"), "sources", "砍伐树木", "用斧头砍树或劈小树枝");
    }
    link(entryFor("390"), "sources", "凿石和采矿", "用镐敲碎农场或矿井里的石块");
    link(entryFor("771"), "sources", "清除杂草", "用镰刀割杂草时有机会获得");
    link(entryFor("330"), "sources", "翻耕土地", "用锄头翻地时有机会获得");
    link(entryFor("709"), "sources", "砍伐硬木", "砍大树桩、圆木或桃花心木");
    const tea = entryFor("815"), teaSapling = entryFor("251");
    if (tea && teaSapling) {
        const timing = "每季 22–28 日可采收，冬季仅限室内";
        link(tea, "sources", "栽种 " + teaSapling.name, timing, teaSapling);
        link(teaSapling, "uses", "长成后产出 " + tea.name, timing, tea);
    }
    if (Object.values(data.WildTrees).some(tree => tree.GrowsMoss)) {
        link(entryFor("Moss"), "sources", "有苔藓的树", "用工具从树干上刮下");
    }
    link(entryFor("399"), "sources", "煤矿森林 · 地面采集", "春季可在森林东南侧发现");
    link(entryFor("393"), "sources", "海滩潮汐池 · 地面采集", "修复海滩木桥后可前往");
    link(entryFor("296"), "sources", "浆果灌木", "春季 15–18 日摇晃灌木");
    for (const [ore, label] of [["378", "铜矿石"], ["380", "铁矿石"], ["384", "金矿石"],
        ["386", "铱矿石"], ["909", "放射性矿石"]]) {
        link(entryFor(ore), "sources", "采矿", "敲碎对应的" + label + "矿点");
    }

    for (const [location, definition] of Object.entries(data.Locations)) {
        if (location === "Default") continue;
        const name = locationName(location);
        for (const [spawns, label] of [[definition.Forage, "地面采集"], [definition.ArtifactSpots, "挖掘点"]]) {
            for (const spawn of spawns ?? []) {
                if (!(spawn.Chance > 0)) continue;
                const detail = [spawn.Season == null ? "" : seasonName(spawn.Season), conditions(spawn.Condition),
                    label === "挖掘点" ? "有机会挖到" : "可在地面发现"].filter(Boolean).join(" · ");
                link(entryFor(spawn.ItemId), "sources", name + " · " + label, detail);
            }
        }
        for (const spawn of definition.Fish ?? []) {
            const item = entryFor(spawn.ItemId);
            if (!item || item.category === "fish" || !(spawn.Chance > 0)) continue;
            const detail = [spawn.Season == null ? "" : seasonName(spawn.Season),
                conditions(spawn.Condition), "钓鱼时有机会获得"].filter(Boolean).join(" · ");
            link(item, "sources", name + " · 钓鱼", detail);
        }
    }
    for (const [id, animal] of Object.entries(data.FarmAnimals)) {
        for (const [produces, deluxe] of [[animal.ProduceItemIds, false], [animal.DeluxeProduceItemIds, true]]) {
            for (const produce of produces ?? []) {
                const name = localize(animal.DisplayName, id);
                link(entryFor(produce.ItemId), "sources", name + "产出", deluxe ? "高品质照料下可能产出" :
                    ["成熟后产出", conditions(produce.Condition)].filter(Boolean).join(" · "));
            }
        }
    }
    for (const [name, value] of Object.entries(data["Monsters.zh-CN"])) {
        const fields = value.split("/");
        const drops = words(fields[6]);
        for (let i = 0; i < drops.length; i += 2) {
            if (Number(drops[i + 1]) > 0) link(entryFor(drops[i]), "sources",
                (fields[14] || name) + "掉落", "击败后有机会获得");
        }
    }
    for (const { definition, entry } of objects) {
        for (const [location, chance] of Object.entries(definition.ArtifactSpotChances ?? {})) {
            if (chance > 0) link(entry, "sources", locationName(location) + " · 挖掘点", "有机会挖到");
        }
        for (const drop of definition.GeodeDrops ?? []) {
            link(entryFor(drop.ItemId), "sources", "打开 " + entry.name, "有机会获得", entry);
        }
        if (definition.GeodeDrops?.length || definition.GeodeDropsDefaultItems) {
            link(entry, "uses", "开凿", definition.GeodeDropsDefaultItems ?
                "可在铁匠铺或用晶球破开机打开" : "带到铁匠铺打开");
        }
        const mineralID = Number(entry.id.slice(3));
        if (definition.Type === "Minerals" && mineralID >= 538 && mineralID <= 578) {
            const geode = entryFor("749");
            link(entry, "sources", "打开 " + geode.name, "有机会开出此矿物", geode);
        }
    }
    for (const drops of [data.GarbageCans.BeforeAll, data.GarbageCans.AfterAll,
        ...Object.values(data.GarbageCans.GarbageCans ?? {}).map(can => can.Items)]) {
        for (const drop of drops ?? []) {
            link(entryFor(drop.ItemId), "sources", "翻找垃圾桶", "满足条件时有机会获得");
        }
    }

    addMachines(data, { entryFor, objects, matchesTags, conditions });
    addTasks(data, localized, {
        add, fact, entryFor, villager, villagerName, locationName, objects, objectByName, matchesTags,
        recipesByKey, localize,
    });

    // Add broad uses only for entries that are already useful in the index.
    for (const { definition, entry } of objects) {
        if (!entry.facts.length && !entry.sources?.length && !entry.uses?.length &&
            !entry.quests?.length && !entry.ingredientIn?.length) continue;
        if (definition.CanBeGivenAsGift) link(entry, "uses", "送礼", "村民的喜好各不相同");
        if (definition.Edibility > -300) link(entry, "uses", "食用",
            definition.Edibility < 0 ? "可能降低体力" : undefined);
        if (["Arch", "Minerals"].includes(definition.Type)) {
            link(entry, "uses", "博物馆捐赠", "馆藏未收录时可以捐赠");
        }
    }
    for (const [id, tool] of Object.entries(data.Tools)) {
        const previous = entryFor(tool.ConventionalUpgradeFrom);
        const next = entryFor(id, "T");
        if (previous && next) {
            link(next, "sources", "铁匠铺升级", tool.SalePrice > 0 ? tool.SalePrice + " 金并提供升级材料" : undefined, previous);
            link(previous, "uses", "升级为 " + next.name, "在铁匠铺办理", next);
        }
    }
    for (const entry of entries.values()) {
        if (entry.category === "fish" && entry.catches?.length) {
            link(entry, "sources", "水域捕捞", "地点、季节、天气和时段见钓点");
        }
        if (entry.ingredientIn) entry.ingredientIn = [...new Set(entry.ingredientIn)];
        entry.sources?.sort((a, b) => sourceRank(a.title) - sourceRank(b.title));
    }
    for (const recipe of recipes) recipe.unlocks = [...new Set(recipe.unlocks)];
    return recipes;
}

function sourceRank(title) {
    if (/^(制作|烹饪|水域捕捞|农舍起步礼盒|种植 |砍伐|凿石|清除杂草|采矿|铁匠铺升级)/.test(title)) return 0;
    if (/加工$|产出$|地面采集$/.test(title)) return 1;
    if (/^(皮埃尔的杂货店|木匠商店|Joja 超市|铁匠铺|鱼店|玛妮的牧场)$/.test(title)) return 2;
    if (/掉落$|挖掘点$|^信件/.test(title)) return 4;
    return 3;
}

function addMachines(data, { entryFor, objects, matchesTags, conditions }) {
    const cropSeeds = new Map(Object.entries(data.Crops).map(([id, crop]) => [crop.HarvestItemId, id]));
    for (const [id, definition] of Object.entries(data.Machines)) {
        const machine = entryFor(id);
        if (!machine) continue;
        const fuel = (definition.AdditionalConsumedItems ?? []).map(item => {
            const entry = entryFor(item.ItemId);
            return entry && (item.RequiredCount ?? 1) + " × " + entry.name;
        }).filter(Boolean);
        for (const rule of definition.OutputRules ?? []) {
            for (const trigger of rule.Triggers ?? []) {
                const consumes = (trigger.Trigger & 1) !== 0;
                const tags = trigger.RequiredTags ?? [];
                const item = entryFor(trigger.RequiredItemId);
                let inputs;
                if (!consumes) {
                    inputs = [undefined];
                } else if (item) {
                    inputs = [item];
                } else if (trigger.RequiredItemId) {
                    continue;
                } else if (tags.some(tag => !tag.startsWith("!"))) {
                    inputs = objects.filter(object => matchesTags(object, tags.join(",")) &&
                        (!trigger.Condition?.includes("ITEM_EDIBILITY Input 1") || object.definition.Edibility >= 1)
                    ).map(object => object.entry);
                } else if (rule.OutputItem?.some(output => output.OutputMethod?.endsWith(": OutputSeedMaker"))) {
                    inputs = objects.filter(object => cropSeeds.has(object.id) &&
                        matchesTags(object, tags.join(","))).map(object => object.entry);
                } else {
                    continue;
                }
                for (const input of inputs) {
                    for (const output of rule.OutputItem ?? []) {
                        const [operation, flavor] = words(output.ItemId);
                        let product = entryFor(output.ItemId);
                        if (operation === "FLAVORED_ITEM" && objectOutputs[flavor]) product = entryFor(objectOutputs[flavor]);
                        if (output.OutputMethod?.endsWith(": OutputSeedMaker") && input) {
                            product = entryFor(cropSeeds.get(input.id.slice(3)));
                        }
                        if (!product || product === input) continue;
                        const quantity = trigger.RequiredCount || 1;
                        const time = rule.DaysUntilReady > 0 ? rule.DaysUntilReady + " 天" :
                            rule.MinutesUntilReady > 0 ? rule.MinutesUntilReady + " 游戏分钟" : "";
                        const possible = rule.OutputItem.length > 1 || output.Condition || trigger.Condition || tags.length;
                        const timing = [time, conditions(trigger.Condition), fuel.length ? "另需 " + fuel.join("、") : ""]
                            .filter(Boolean).join(" · ");
                        const action = input ? "放入 " + quantity + " × " + input.name : "机器运转后收取";
                        link(product, "sources", machine.name + "加工", [action, timing,
                            possible ? "符合条件时可产出" : ""].filter(Boolean).join(" · "), input || machine);
                        if (input) {
                            link(input, "uses", machine.name + "加工", [
                                quantity + " × " + input.name + " → " + product.name, timing,
                            ].filter(Boolean).join(" · "), product);
                        }
                        link(machine, "uses", "产出 " + product.name, input ? "可用 " + input.name : timing, product);
                    }
                }
            }
        }
    }
    const cloth = entryFor("428");
    link(cloth, "uses", "缝纫", "在缝纫机和另一种材料搭配制作衣帽");
    for (const recipe of Object.values(data.TailoringRecipes)) {
        const product = entryFor(recipe.CraftedItemID);
        if (!product || !recipe.FirstItemTags?.includes("item_cloth") || !recipe.SecondItemTags?.length) continue;
        for (const { entry } of objects.filter(object => matchesTags(object, recipe.SecondItemTags.join(",")))) {
            if (entry === cloth) continue;
            link(product, "sources", "缝纫机", "布料 + " + entry.name, entry);
            link(entry, "uses", "缝纫", "搭配布料可制作 " + product.name, product);
        }
    }
}

function addTasks(data, localized, guide) {
    const { add, fact, entryFor, villager, villagerName, locationName, objects, objectByName, matchesTags,
        recipesByKey, localize } = guide;
    const types = {
        ItemDelivery: "交付", ItemHarvest: "收获", Crafting: "制作", LostItem: "找回", SecretLostItem: "归还",
        Collect: "收集", Donate: "投放", Deliver: "交付", Ship: "出货", Fish: "钓到",
    };
    const storyItems = {
        2: [["394", 1, "放入火车站站台的箱子"]],
        3: [["284", 10, "放进刘易斯的冰箱"]],
        4: [["768", 1, "交给沙之巨龙"]],
        10: [["378", 1, "带到克林特的铁匠铺"]],
        21: [["78", 1, "带到玛妮的店铺"]],
        22: [["136", 1, "晚上 7 点带去乔迪家"]],
        27: [["308", 1, "交给女巫沼泽的守卫"]],
        29: [["724", 1, "带到秘密森林"]],
        127: [["220", 1, "晴天早上带到鹈鹕镇"]],
        130: ["864", "865", "866", "867", "868", "869", "870"].map((id, i) =>
            [id, 1, ["贝啼交给你的第一件物品", "交易物品", "交易物品", "交易物品", "交易物品", "交易物品", "带回给贝啼"][i]]),
        134: [["709", 100, "修复农场南边的大树桩"]],
    };
    const questByKey = new Map();
    const ordersByLetter = new Map();
    const orderText = (value) => (value ?? "").replace(/\[([^\]]+)\]/g, (_, key) =>
        localized.SpecialOrderStrings[key] ?? "").replace(/\{[^}]+\}/g, "指定目标").trim();

    function addTask(id, name, type, aliases = []) {
        const task = add("quest:" + id, "quest", name, aliases);
        fact(task, "类别", type);
        return task;
    }

    function attachItem(task, item, action, amount, note, reward = false, listItem = true) {
        if (!item) return;
        const detail = [action + (amount > 0 ? " × " + amount : ""), note].filter(Boolean).join(" · ");
        if (listItem) link(task, "uses", item.name, detail, item);
        const related = item.quests?.find(row => row.target === task.id);
        if (related) {
            const lines = related.detail.split("\n");
            if (!lines.includes(detail)) related.detail += "\n" + detail;
        } else {
            link(item, "quests", task.name, detail, task);
        }
        if (reward) link(item, "sources", "完成「" + task.name + "」", detail, task);
    }

    for (const [id, value] of Object.entries(data["Quests.zh-CN"])) {
        const [type, title, , goal, requirement, next, gold] = value.split("/");
        if (!title || type === "SecretLostItem") continue;
        const suffix = Number(id) >= 2 && Number(id) <= 5 ? " " + (Number(id) - 1) : "";
        const task = addTask(id, title + suffix, "固定任务", [title]);
        questByKey.set(id, { task, next });
        if (goal) fact(task, "目标", clean(goal));
        if (Number(gold) > 0) fact(task, "报酬", gold + " 金");
        const args = words(requirement);
        if (type === "ItemDelivery" || type === "LostItem") {
            const [recipient, item, quantity] = args;
            const note = type === "LostItem" ? [locationName(args[2]), "交给 " + villagerName(recipient)].join(" · ") :
                "交给 " + villagerName(recipient);
            attachItem(task, entryFor(item), types[type], type === "LostItem" ? 1 : Number(quantity) || 1, note);
            link(villager(recipient), "quests", task.name, "委托或接收物品", task);
        } else if (type === "Crafting" || type === "ItemHarvest") {
            const [item, quantity] = args;
            const product = entryFor(item, type === "Crafting" && quantity === "true" ? "BC" : "O");
            attachItem(task, product, types[type], Number(quantity) || 1);
            if (type === "ItemHarvest" && product) {
                for (const [seed, crop] of Object.entries(data.Crops)) {
                    if (entryFor(crop.HarvestItemId) === product) {
                        attachItem(task, entryFor(seed), "播种后收获 " + product.name, 0, undefined, false, false);
                    }
                }
            }
        }
        for (const [item, amount, detail] of storyItems[id] ?? []) {
            const entry = entryFor(item);
            attachItem(task, entry, id === "130" ? "任务物品" : "需要", amount, detail);
            if (id === "130") link(entry, "sources", "「" + task.name + "」任务流程", detail, task);
        }
    }
    for (const [id, { task, next }] of questByKey) {
        const follow = words(next).map(key => key.replace(/^h/, ""));
        if (["2", "3", "4"].includes(id)) follow.push(String(Number(id) + 1));
        for (const key of follow) {
            const target = questByKey.get(key)?.task;
            if (target) link(task, "quests", target.name, "后续任务", target);
        }
    }

    const durations = ["一周", "一月", "两周", "一天", "三天", "节日期间"];
    for (const [id, order] of Object.entries(data.SpecialOrders)) {
        const task = addTask("order:" + id, orderText(order.Name), "特别订单");
        const requester = villager(order.Requester);
        fact(task, "委托人", villagerName(order.Requester));
        fact(task, "限时", durations[order.Duration]);
        fact(task, "接取地点", order.OrderType === "Qi" ? "姜岛的核桃房" :
            id.startsWith("DesertFestival") ? "沙漠节" : "镇长家外的特别订单公告板");
        link(requester, "quests", task.name, "特别订单", task);
        for (const objective of order.Objectives) {
            fact(task, "目标", orderText(objective.Text));
            const accepted = objective.Data?.AcceptedContextTags;
            if (!accepted || !types[objective.Type]) continue;
            const random = /^\{([^:]+):([^}]+)\}$/.exec(accepted);
            const rule = accepted.includes("preserve_sheet_index_192") ? "id_o_350" : accepted;
            const gold = accepted.includes("quality_gold");
            const quality = gold ? new Set(["quality_gold"]) : new Set();
            const targets = new Map();
            if (random) {
                const [, name, field] = random;
                const choices = order.RandomizedElements?.find(element => element.Name === name)?.Values ?? [];
                for (const { Value: value } of choices) {
                    if (value.startsWith("PICK_ITEM ")) {
                        for (const name of value.slice("PICK_ITEM ".length).split(",").map(name => name.trim())) {
                            const item = objectByName.get(name);
                            if (item) targets.set(item, Number(objective.RequiredCount));
                        }
                    } else {
                        const parts = value.split("|");
                        const selector = parts[parts.indexOf(field) + 1];
                        const count = parts.includes("Count") ? Number(parts[parts.indexOf("Count") + 1]) :
                            Number(objective.RequiredCount);
                        if (parts.includes(field)) for (const object of objects) {
                            if (matchesTags(object, selector)) targets.set(object.entry, count);
                        }
                    }
                }
            } else {
                for (const object of objects) if (matchesTags(object, rule, quality)) {
                    targets.set(object.entry, Number(objective.RequiredCount));
                }
            }
            // The goal carries the complete rule. Large alternative sets
            // remain searchable from each item without a long list on the task.
            for (const [item, count] of targets) {
                const note = [random ? "以当期订单为准" : "", gold ? "金星品质" : "",
                    accepted.includes("preserve_sheet_index_192") ? "仅限土豆汁" : "",
                    accepted.includes("/") && targets.size > 1 ? "同类材料可凑数" : ""].filter(Boolean).join(" · ");
                attachItem(task, item, types[objective.Type], count, note, false, targets.size <= 24);
            }
        }
        for (const reward of order.Rewards ?? []) {
            if (reward.Type === "Money" && Number(reward.Data.Amount) > 0) fact(task, "报酬", reward.Data.Amount + " 金");
            if (reward.Type === "Gems" && Number(reward.Data.Amount) > 0) fact(task, "报酬", reward.Data.Amount + " 齐钻");
            if (reward.Type === "Mail" && reward.Data.MailReceived) {
                (ordersByLetter.get(reward.Data.MailReceived) ??
                    ordersByLetter.set(reward.Data.MailReceived, []).get(reward.Data.MailReceived)).push(task);
            }
        }
    }

    for (const [key, bundle] of Object.entries(data["Bundles.zh-CN"])) {
        const [raw, prize, material, , choice] = bundle.split("/");
        const name = bundle.split("/").at(-1) || raw;
        const task = addTask("bundle:" + key, name + "收集包", "标准收集包", [name, raw]);
        if (Number(choice) > 0) fact(task, "提交要求", "任选 " + choice + " 个格子");
        const args = words(material);
        for (let i = 0; i < args.length; i += 3) {
            const [id, quantity, quality] = args.slice(i, i + 3);
            if (id === "-1") fact(task, "捐献", quantity + " 金");
            attachItem(task, entryFor(id), "提交", Number(quantity), {
                1: "至少银星", 2: "至少金星", 4: "铱星",
            }[quality]);
        }
        const [type, item, count] = words(prize);
        const qualified = { O: "O", BO: "BC", F: "F", H: "H", W: "W", B: "B" }[type];
        if (qualified) attachItem(task, entryFor(item, qualified), "奖励", Number(count) || 1, undefined, true);
    }

    for (const [key, definition] of Object.entries(data.MonsterSlayerQuests)) {
        const task = addTask("guild:" + key, localize(definition.DisplayName, key), "公会讨伐");
        fact(task, "目标", "击败 " + definition.Count + " 只指定怪物");
        attachItem(task, entryFor(definition.RewardItemId ?? definition.RewardItmeId), "奖励", 1, undefined, true);
    }
    for (const definition of Object.values(data.MuseumRewards)) {
        const reward = entryFor(definition.RewardItemId);
        const tags = definition.TargetContextTags ?? [];
        const names = tags.map(rule => /^id_o_(.+)$/.exec(rule.Tag)?.[1]).filter(Boolean)
            .map(id => entryFor(id)?.name).filter(Boolean);
        const summary = names.length ? "需捐赠 " + names.join("、") +
            (names.length < tags.length ? " 等藏品" : "") : "满足馆藏条件后领取";
        link(reward, "sources", "博物馆奖励", summary);
    }

    for (const [key, letter] of Object.entries(data["mail.zh-CN"])) {
        const title = clean(letter.split("[#]")[1]) || "游戏信件";
        const orders = ordersByLetter.get(key) ?? [];
        for (const match of letter.matchAll(/%item\s+([^%]+)%%/g)) {
            const [type, ...args] = words(match[1]);
            if (type === "quest") {
                for (const id of args) {
                    link(questByKey.get(id)?.task, "sources", "信件", title);
                }
            } else if (type === "craftingRecipe" || type === "cookingRecipe") {
                const kind = type === "craftingRecipe" ? "craft" : "cook";
                const recipe = recipesByKey.get(kind + ":" + args.join(" ").replaceAll("_", " "));
                if (recipe) {
                    const product = entryFor(recipe.product);
                    recipe.unlocks.push("信件「" + title + "」");
                    for (const task of orders) attachItem(task, product, "奖励配方", 0, title, false);
                }
            } else if (type === "id") {
                for (let i = 0; i < args.length;) {
                    const item = entryFor(args[i++]);
                    const quantity = /^\d+$/.test(args[i] ?? "") ? Number(args[i++]) : 1;
                    if (!item) continue;
                    link(item, "sources", "信件「" + title + "」", quantity + " × " + item.name, orders[0]);
                    for (const task of orders) attachItem(task, item, "奖励", quantity, title, true);
                }
            }
        }
    }
}
