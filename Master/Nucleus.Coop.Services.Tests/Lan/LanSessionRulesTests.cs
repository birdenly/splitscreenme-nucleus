using System.Collections.Generic;
using System.Runtime.Serialization;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Lan;
using Xunit;

namespace Nucleus.Coop.Services.Tests.Lan
{
    public sealed class LanSessionRulesTests
    {
        [Fact]
        public void MissingHandlerBlocksContinuation()
        {
            LanCheckResult result = LanSessionRules.Check(Session("game-a", 3, "3.0"), null, new string[0], "3.0");

            Assert.False(result.HandlerInstalled);
            Assert.False(result.CanContinue);
        }

        [Fact]
        public void VersionMismatchIsAdvisoryWhenHandlerExists()
        {
            var local = EmptyHandler();
            local.Hub.Handler.Version = 2;

            LanCheckResult result = LanSessionRules.Check(Session("game-a", 3, "2.9"), local, new string[0], "3.0");

            Assert.True(result.HandlerInstalled);
            Assert.False(result.HandlerVersionMatch);
            Assert.False(result.NucleusVersionMatch);
            Assert.True(result.CanContinue);
        }

        [Fact]
        public void IdentityFingerprintsAreComparedWithoutRawValues()
        {
            SetupSnapshot snapshot = new SetupSnapshot
            {
                Players = new List<SetupPlayer> { new SetupPlayer { Nickname = "Player One", SteamId = "76561198000000001" } },
            };
            List<string> keys = LanSessionRules.IdentityKeys(snapshot);
            LanSessionInfo remote = Session("game-a", 1, "3.0");
            remote.IdentityKeys.Add(keys[0]);

            LanCheckResult result = LanSessionRules.Check(remote, EmptyHandler(), keys, "3.0");

            Assert.True(result.IdentityConflict);
            Assert.Equal(1, result.ConflictingIdentityCount);
            Assert.DoesNotContain("Player One", remote.IdentityKeys);
        }

        private static LanSessionInfo Session(string gameId, int handlerVersion, string nucleusVersion) => new LanSessionInfo
        {
            SessionId = "session-1",
            GameId = gameId,
            GameName = "Test game",
            HandlerVersion = handlerVersion,
            NucleusVersion = nucleusVersion,
            IdentityKeys = new List<string>(),
        };

        private static Nucleus.Gaming.GenericGameInfo EmptyHandler()
        {
            var handler = (Nucleus.Gaming.GenericGameInfo)FormatterServices.GetUninitializedObject(typeof(Nucleus.Gaming.GenericGameInfo));
            handler.Hub = new Nucleus.Gaming.Coop.Generic.Hub();
            return handler;
        }
    }
}
