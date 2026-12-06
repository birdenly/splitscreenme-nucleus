import type { BridgeHandlers, SavesSnapshot } from '../generated/contract.ts';
import type { MockState } from './state.ts';

export function createSavesMock(state: MockState): BridgeHandlers['saves'] {
  const snapshot = (): SavesSnapshot => ({
    savesRoot: 'C:\\Users\\Player\\NucleusCoop',
    knownPlayers: ['Player1', 'Player2', 'Player3', 'Player4'],
    games: state.games.slice(0, 3).map((g) => ({
      gameId: g.summary.id,
      gameName: g.summary.name,
      steamAppId: undefined,
      userSavePath: `AppData\\Roaming\\${g.summary.id}\\Saves`,
      documentsSavePath: undefined,
      slots: [
        {
          id: `C:\\Users\\Player\\AppData\\Roaming\\${g.summary.id}\\Saves`,
          playerName: '',
          isSystemProfile: true,
          kind: 'userProfile',
          path: `C:\\Users\\Player\\AppData\\Roaming\\${g.summary.id}\\Saves`,
          fileCount: 4,
          sizeBytes: 245760,
          lastModifiedUtc: new Date().toISOString(),
          recycleBin: true,
        },
        {
          id: `C:\\Users\\Player\\NucleusCoop\\Player1\\AppData\\Roaming\\${g.summary.id}\\Saves`,
          playerName: 'Player1',
          isSystemProfile: false,
          kind: 'userProfile',
          path: `C:\\Users\\Player\\NucleusCoop\\Player1\\AppData\\Roaming\\${g.summary.id}\\Saves`,
          fileCount: 3,
          sizeBytes: 184320,
          lastModifiedUtc: new Date().toISOString(),
          recycleBin: true,
        },
      ],
    })),
  });

  return {
    list: () => snapshot(),
    openFolder: () => {},
    deleteFolderAsync: () => snapshot(),
    transferSave: () => snapshot(),
  };
}
