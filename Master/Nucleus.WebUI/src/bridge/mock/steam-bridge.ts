import type { BridgeHandlers } from '../generated/contract.ts';
import { conflict } from './failures.ts';
import type { MockState } from './state.ts';

export function createSteamBridgeMock(state: MockState): BridgeHandlers['steamBridge'] {
  let enabled = false;
  const steamRunning = true;

  const listGames = () =>
    state.games.map((g, idx) => ({
      gameId: g.summary.id,
      gameName: g.summary.name,
      steamAppId: String(400 + idx * 100),
      ownedInSteam: idx === 0,
      achievementCount: 2,
      unlockedCount: idx === 0 ? 1 : 0,
    }));

  return {
    get: () => ({
      enabled,
      steamRunning,
      games: listGames(),
    }),
    setEnabled: ({ enabled: next }) => {
      if (next && !steamRunning) {
        conflict('steamNotRunning', 'Steam must be open to enable Steam Bridge.');
      }
      enabled = next;
      return {
        enabled,
        steamRunning,
        games: listGames(),
      };
    },
    getAchievements: ({ gameId }) => {
      const game = state.games.find((g) => g.summary.id === gameId);
      return {
        gameId,
        gameName: game?.summary.name ?? gameId,
        steamAppId: '400',
        ownedInSteam: true,
        hasSchema: true,
        achievements: [
          { id: 'ACH_FIRST_WIN', name: 'First Victory', unlocked: true },
          { id: 'ACH_COOP_MASTER', name: 'Co-op Master', unlocked: false },
        ],
      };
    },
    syncAchievements: ({ gameId }) => {
      const game = state.games.find((g) => g.summary.id === gameId);
      return {
        gameId,
        gameName: game?.summary.name ?? gameId,
        steamAppId: '400',
        ownedInSteam: true,
        hasSchema: true,
        achievements: [
          { id: 'ACH_FIRST_WIN', name: 'First Victory', unlocked: true },
          { id: 'ACH_COOP_MASTER', name: 'Co-op Master', unlocked: false },
        ],
      };
    },
  };
}
