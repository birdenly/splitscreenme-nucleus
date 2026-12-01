import type { LanBroadcastState, LanCheckRequest, LanCheckResult, LanDiscoverySnapshot } from '../generated/contract.ts';
import type { MockContext } from '../transports/mock.ts';

export function createLanSessionMock(_context: MockContext): {
  get: () => LanDiscoverySnapshot;
  discover: () => LanDiscoverySnapshot;
  startBroadcast: () => LanBroadcastState;
  stopBroadcast: () => LanBroadcastState;
  check: (request: LanCheckRequest) => LanCheckResult;
  startJoin: (request: LanCheckRequest) => LanDiscoverySnapshot;
  stopJoin: () => LanDiscoverySnapshot;
} {
  const state: LanDiscoverySnapshot = { broadcast: { enabled: false }, sessions: [] };
  return {
    get: () => state,
    discover: () => state,
    startBroadcast: () => {
      state.broadcast = { enabled: true };
      return state.broadcast;
    },
    stopBroadcast: () => {
      state.broadcast = { enabled: false };
      return state.broadcast;
    },
    check: () => ({
      handlerInstalled: false,
      localHandlerVersion: undefined,
      handlerVersionMatch: undefined,
      nucleusVersionMatch: false,
      localNucleusVersion: 'mock',
      identityConflict: false,
      conflictingIdentityCount: 0,
      conflicts: [],
      canContinue: false,
    }),
    startJoin: ({ session }) => {
      state.joiningSession = session;
      return state;
    },
    stopJoin: () => {
      state.joiningSession = undefined;
      return state;
    },
  };
}
