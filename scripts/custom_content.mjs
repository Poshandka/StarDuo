// Both new files and indexed replacements must decode as real textures.
// Maps also contains xTile levels, Characters contains dialogue, and Fonts contains XML.
import { readFileSync, lstatSync } from 'node:fs';
import { join } from 'node:path';
import { bufferToXnb, setReaders } from './xnb/dist/core/xnb-core.module.js';
import { Texture2DReader as StockTextureReader } from './xnb/dist/readers/xnb-readers.module.js';

const mapSheets = new Set([
    'CarolineGreenhouseTiles', 'CarolineGreenhouseTiles_rainy', 'DesertTiles', 'DesertTiles_Extended',
    'ElliottHouseTiles', 'ElliottSeaTiles', 'EmilyDreamscapeTiles', 'Farm Obelisk', 'Festivals',
    'FishingDerbyTiles', 'FishingDerbyTiles_international', 'HarveyBalloonTiles', 'Island_FieldOffice_Tilesheet',
    'Island_Hut_tilesheet', 'JojaRuins_TileSheet', 'LeoTreeHouse_Tilesheet', 'MenuTiles', 'MenuTilesUncolored',
    'MovieTheaterJoja_TileSheet', 'MovieTheaterJoja_TileSheet_international', 'MovieTheaterScreen_TileSheet',
    'MovieTheater_TileSheet', 'SewerTiles', 'WitchHutTiles', 'bathhouse_tiles', 'boatTunnelTiles',
    'bugLandTiles', 'busPeople', 'cave', 'characterSheet', 'coopTiles', 'darkroom_tiles',
    'desert_festival_tilesheet', 'desert_festival_tilesheet_text', 'desert_festival_tilesheet_text_international',
    'farmhouse_tiles', 'floors_2', 'island_tilesheet_1', 'island_tilesheet_2', 'masteryCaveTilesheet',
    'mermaid_house_tiles', 'nightSceneMaru', 'nightSceneMaruTrees', 'night_market_tilesheet_objects',
    'paths', 'pirates_tilesheet', 'qiNutRoom_tilesheet', 'samshowtiles', 'sebastianMountainTiles',
    'sebastianRideTiles', 'springobjects', 'stadium_tiles', 'submarine_tilesheet', 'townInterior',
    'townInterior_2', 'wallpapers_2', 'walls_and_floors', 'witchSwampTiles',
]);

function texturePath(name, added) {
    if (!name.endsWith('.xnb') || name.split('/').some(part => !part || part.startsWith('.')) ||
        /[\\:*?"<>|\x00-\x1f]/.test(name)) return false;
    if (added && /\.(bak|backup|old|orig|tmp|xnb)\.xnb$/i.test(name)) return false;
    if (/^(Animals|Buildings|Characters(?:\/(Farmer|Monsters))?|LooseSprites(?:\/Lighting)?|Minigames|Portraits|TerrainFeatures|TileSheets)\/[^/]+$/.test(name))
        return true;
    if (/^Fonts\/(Chinese_round\/)?(Chinese|Japanese|Korean|Russian)_\d+\.xnb$/.test(name)) return true;
    if (!/^Maps\/(Mines\/)?[^/]+$/.test(name)) return false;
    // Allow new tile sheets, but never reinterpret a stock level or its
    // localized variants as a sheet. Indexed maps still use the original list.
    if (added && /^Maps\/(Mines\/)?[^/.]+\.xnb$/.test(name)) return true;
    const sheet = name.slice(5).split('.')[0];
    return mapSheets.has(sheet) || /^Mines\/(mine(_[a-z_]+)?|volcano_caldera|volcano_dungeon)$/.test(sheet)
        || /^(spring|summer|fall|winter)_(Shadows|Waterfalls|beach|island_tilesheet_1|monsterGraveTiles|outdoorTileSheet_extra|outdoorsTileSheet2?|town)$/.test(sheet);
}

// Use the same pinned offline decoder as the icon generator, with only the
// texture reader enabled. Never load a game assembly or run a user script.
console.info = console.log = console.debug = console.warn = () => {};
const limit = 128 * 1024 * 1024;
class Texture2DReader extends StockTextureReader {
    read(buffer) {
        // Bound the RGBA allocation before the decoder expands compressed pixels.
        const header = new DataView(buffer.buffer, buffer.bytePosition);
        const width = header.getUint32(4, true), height = header.getUint32(8, true);
        if (!width || !height || width * height * 4 > limit || !header.getUint32(12, true) ||
            header.getUint32(16, true) > header.byteLength - 20) throw Error('Invalid texture size');
        return super.read(buffer);
    }
}
setReaders({ Texture2DReader });
function validTexture(path) {
    const info = lstatSync(path);
    if (!info.isFile() || info.size > limit) return false;
    const file = readFileSync(path);
    if (file.length < 14 || file.toString('latin1', 0, 3) !== 'XNB' ||
        ![4, 5].includes(file[4]) || file.readUInt32LE(6) !== file.length ||
        (file[5] & 0xc0) && file.readUInt32LE(10) > limit) return false;
    const raw = file.buffer.slice(file.byteOffset, file.byteOffset + file.byteLength);
    const { readers, content } = bufferToXnb(raw);
    const tex = content.export;
    return readers.length === 1 && tex?.type === 'Texture2D' && tex.width > 0 && tex.height > 0
        && tex.data.length === 4 * tex.width * tex.height;
}

// Return only successfully decoded names. The caller rejects everything else.
for (const request of readFileSync(0, 'utf8').split(/\r?\n/)) {
    const added = request.startsWith('+');
    const name = added ? request.slice(1) : request;
    if (!texturePath(name, added)) continue;
    try {
        if (validTexture(join(process.env.STARDUO_CONTENT_ROOT, name))) process.stdout.write(name + '\n');
    } catch { /* A corrupt or unsupported file remains a diagnostic. */ }
}
