// "Found on this PC": games installed through stores, matched with the hub catalogue exclusively by executable name.
import type { GameSummary, InstalledGame, InstalledHandler, ScannedExecutable } from '@/bridge';
import type { HubHandler } from '@/hub';
import { steamArt } from '@/lib/art';
import { normalizeName } from '@/lib/library';
import type { InputSupportFlags } from '@/ui';

/** An installed game with the hub handler (or local installed handler) that runs it and the matched executable path. */
export interface FoundCandidate {
  /** Stable key (store + store id, or exe path + handler/game id). */
  key: string;
  game?: InstalledGame;
  /** Display name (store name, or handler gameName). */
  displayName?: string;
  /** Source label (store name, or folder name for folder scans). */
  sourceLabel?: string;
  /** Hub handler (present when matched against the Hub catalogue). */
  handler?: HubHandler;
  /** Local installed handler GUID (present when matched against an already-installed handler). */
  installedGameId?: string;
  /** Maximum players supported (from Hub or local handler). */
  maxPlayers?: number;
  /** Input types supported by the handler. */
  inputs?: InputSupportFlags;
  executablePath: string;
}

/** Verified handlers first, then the most downloaded. */
const better = (a: HubHandler, b: HubHandler) => Number(b.verified) - Number(a.verified) || b.downloads - a.downloads;

const fileNameOf = (path: string) => path.slice(Math.max(path.lastIndexOf('\\'), path.lastIndexOf('/')) + 1);

const SUFFIXES = [
  /\s*[:\-–—]?\s*game of the year(?: edition)?$/i,
  /\s*[:\-–—]?\s*goty(?: edition)?$/i,
  /\s*[:\-–—]?\s*(?:definitive|complete|enhanced|special|deluxe|ultimate|gold|legendary|standard|digital deluxe|director'?s cut|remastered|anniversary)(?: edition)?$/i,
  /\s*[:\-–—]?\s*(?:pc|windows)(?: edition| version)?$/i,
  /\s*\((?:\d{4}|pc|windows|classic)\)$/i,
];

/** Normalized names a game can be known by: as written, then without its edition suffix. */
export function nameKeys(name: string): string[] {
  const clean = name.replace(/[®™©]/g, '').trim();
  const keys = [normalizeName(clean)];
  let stripped = clean;
  for (let pass = 0; pass < 2; pass++) {
    for (const suffix of SUFFIXES) stripped = stripped.replace(suffix, '').trim();
  }
  const short = normalizeName(stripped);
  if (short && !keys.includes(short)) keys.push(short);
  return keys.filter(Boolean);
}

/**
 * Installed games whose folder contains an executable matching a hub handler's `executableName` (case-insensitive)
 * and that are not in the library yet. Games already in the library (by hub handler id or normalized name) and
 * handlers already installed for a library game are left out.
 */
export function matchInstalledGames(
  installed: readonly InstalledGame[],
  hub: readonly HubHandler[],
  library: readonly GameSummary[],
  installedHandlers: readonly InstalledHandler[],
): FoundCandidate[] {
  const byExe = new Map<string, HubHandler[]>();
  for (const handler of hub) {
    const exe = handler.executableName?.trim().toLowerCase();
    if (!exe) continue;
    const list = byExe.get(exe);
    if (list) list.push(handler);
    else byExe.set(exe, [handler]);
  }

  const ownedIds = new Set<string>([
    ...library.flatMap((g) => (g.handlerId ? [g.handlerId] : [])),
    ...installedHandlers.flatMap((h) => (h.inLibrary && h.handlerId ? [h.handlerId] : [])),
  ]);
  const ownedNames = new Set(library.map((g) => normalizeName(g.name)).filter(Boolean));

  const found: FoundCandidate[] = [];
  const seen = new Set<string>();
  for (const game of installed) {
    if (!game.executables?.length) continue;
    for (const executablePath of game.executables) {
      const exeKey = fileNameOf(executablePath).trim().toLowerCase();
      if (!exeKey) continue;
      const pool = (byExe.get(exeKey) ?? []).filter((h) => !ownedIds.has(h.id));
      const handler = [...pool].sort(better)[0];
      if (!handler || seen.has(handler.id)) continue;
      if (ownedNames.has(normalizeName(handler.gameName))) continue;
      seen.add(handler.id);
      found.push({ key: `${game.store}:${game.storeId}:${handler.id}`, game, handler, executablePath });
      break;
    }
  }
  return found.sort((a, b) => (a.game?.name ?? a.handler?.gameName ?? '').localeCompare(b.game?.name ?? b.handler?.gameName ?? '', 'en'));
}

/**
 * Matches already-installed local handlers (not yet in the library) against executables found in store libraries
 * and configured game folders, by executable file name. Works even when the Hub is offline.
 */
export function matchLocalHandlers(
  installed: readonly InstalledGame[],
  folderExes: readonly ScannedExecutable[],
  installedHandlers: readonly InstalledHandler[],
  hub: readonly HubHandler[],
  library: readonly GameSummary[],
  folderNameOf: (path: string) => string,
): FoundCandidate[] {
  const byExe = new Map<string, InstalledHandler>();
  for (const h of installedHandlers) {
    if (h.inLibrary) continue;
    for (const exe of h.executableNames ?? []) {
      const key = exe.trim().toLowerCase();
      if (key && !byExe.has(key)) byExe.set(key, h);
    }
  }
  if (byExe.size === 0) return [];

  const hubById = new Map(hub.map((h) => [h.id, h]));
  const ownedNames = new Set(library.flatMap((g) => nameKeys(g.name)));
  const found: FoundCandidate[] = [];
  const seenGames = new Set<string>();

  for (const game of installed) {
    for (const executablePath of game.executables ?? []) {
      const local = byExe.get(fileNameOf(executablePath).trim().toLowerCase());
      if (!local || seenGames.has(local.gameId) || ownedNames.has(normalizeName(local.gameName))) continue;
      seenGames.add(local.gameId);
      const hubHandler = local.handlerId ? hubById.get(local.handlerId) : undefined;
      const inputs: InputSupportFlags = hubHandler?.inputs ?? {
        controllers: local.inputs.xInput || local.inputs.dInput,
        keyboardMouse: local.inputs.keyboard,
        multiKeyboardMouse: local.inputs.multipleKeyboards,
      };
      found.push({
        key: `local:${game.store}:${game.storeId}:${local.gameId}`,
        game,
        displayName: game.name,
        handler: hubHandler,
        installedGameId: local.gameId,
        maxPlayers: local.maxPlayers > 0 ? local.maxPlayers : hubHandler?.maxPlayers,
        inputs,
        executablePath,
      });
      break;
    }
  }

  for (const executable of folderExes) {
    const local = byExe.get(executable.executableName.trim().toLowerCase());
    if (!local || seenGames.has(local.gameId) || ownedNames.has(normalizeName(local.gameName))) continue;
    seenGames.add(local.gameId);
    const hubHandler = local.handlerId ? hubById.get(local.handlerId) : undefined;
    const inputs: InputSupportFlags = hubHandler?.inputs ?? {
      controllers: local.inputs.xInput || local.inputs.dInput,
      keyboardMouse: local.inputs.keyboard,
      multiKeyboardMouse: local.inputs.multipleKeyboards,
    };
    found.push({
      key: `local:${executable.executablePath}:${local.gameId}`,
      displayName: local.gameName,
      sourceLabel: folderNameOf(executable.installFolder),
      handler: hubHandler,
      installedGameId: local.gameId,
      maxPlayers: local.maxPlayers > 0 ? local.maxPlayers : hubHandler?.maxPlayers,
      inputs,
      executablePath: executable.executablePath,
    });
  }

  return found;
}

/** Store art of an installed game (Steam header), when the store has a public one. */
export function storeArt(game: InstalledGame): string | undefined {
  return game.store === 'steam' && /^\d+$/.test(game.storeId) ? steamArt(Number(game.storeId), 'header') : undefined;
}

export const STORE_NAMES: Record<InstalledGame['store'], string> = {
  steam: 'Steam',
  epic: 'Epic',
  gog: 'GOG',
  ubisoft: 'Ubisoft',
  ea: 'EA',
};

/** A folder-scanned executable matched against a hub handler by `executableName`. */
export interface FoundExeCandidate {
  key: string;
  executable: ScannedExecutable;
  handler: HubHandler;
}

/**
 * Matches folder executables against hub handlers that declare `executableName` (case-insensitive),
 * excluding games already in the library or handlers already installed for a library game.
 */
export function matchExecutablesToCatalog(
  executables: readonly ScannedExecutable[],
  hub: readonly HubHandler[],
  library: readonly GameSummary[],
  installedHandlers: readonly InstalledHandler[],
): FoundExeCandidate[] {
  const byExe = new Map<string, HubHandler[]>();
  for (const handler of hub) {
    const exe = handler.executableName?.trim().toLowerCase();
    if (!exe) continue;
    const list = byExe.get(exe);
    if (list) list.push(handler);
    else byExe.set(exe, [handler]);
  }

  const ownedIds = new Set<string>([
    ...library.flatMap((g) => (g.handlerId ? [g.handlerId] : [])),
    ...installedHandlers.flatMap((h) => (h.inLibrary && h.handlerId ? [h.handlerId] : [])),
  ]);
  const ownedNames = new Set(library.map((g) => normalizeName(g.name)).filter(Boolean));

  const found: FoundExeCandidate[] = [];
  const seen = new Set<string>();
  for (const executable of executables) {
    const exeKey = executable.executableName.trim().toLowerCase();
    if (!exeKey) continue;
    const pool = (byExe.get(exeKey) ?? []).filter((h) => !ownedIds.has(h.id));
    const handler = [...pool].sort(better)[0];
    if (!handler || seen.has(handler.id)) continue;
    if (ownedNames.has(normalizeName(handler.gameName))) continue;
    seen.add(handler.id);
    found.push({ key: `${executable.executablePath}:${handler.id}`, executable, handler });
  }
  return found.sort((a, b) => a.handler.gameName.localeCompare(b.handler.gameName, 'en'));
}
