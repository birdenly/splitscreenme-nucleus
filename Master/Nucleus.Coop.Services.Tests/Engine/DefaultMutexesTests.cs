using Nucleus.Gaming.Util;
using Xunit;

namespace Nucleus.Coop.Services.Tests.Engine
{
    public sealed class DefaultMutexesTests
    {
        [Fact]
        public void BuildPatterns_IncludesDefaultEngineAndGameNames_Deduplicated()
        {
            string[] patterns = DefaultMutexes.BuildPatterns("My Game!", "MyGame.exe");

            Assert.Contains("unrealengine", patterns);
            Assert.Contains("unity", patterns);
            Assert.Contains("singleinstance", patterns);
            Assert.Contains("alreadyrunning", patterns);
            Assert.DoesNotContain("mutex", patterns);
            Assert.DoesNotContain("instance", patterns);
            Assert.Contains("MyGame", patterns);
            Assert.Contains("My Game!", patterns);
            Assert.Equal(patterns.Length, new System.Collections.Generic.HashSet<string>(patterns, System.StringComparer.OrdinalIgnoreCase).Count);
        }

        [Fact]
        public void BuildPatterns_IgnoresShortNames()
        {
            string[] patterns = DefaultMutexes.BuildPatterns("Go", "ab.exe");

            Assert.DoesNotContain("Go", patterns);
            Assert.DoesNotContain("ab", patterns);
        }

        [Theory]
        [InlineData(@"\Sessions\1\BaseNamedObjects\UnrealEngine4", true)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\UnityPlayerMutex", true)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\CrytekApplication", true)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\hl2_singleton_mutex", true)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\ValvePlatformWaitMutex", true)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\RainbowSixVegasIsRunning", true)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\SomeGameSingleInstance", true)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\NVIDIA_D3D_Mutex", false)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\CoolGame_Running", true)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\COOLGAME_LOCK", true)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\UnrelatedHandle", false)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\GameInputMutex", false)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\SteamClientMutex", false)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\EOS_Instance", false)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\DBWinMutex", false)]
        [InlineData(@"\Sessions\1\BaseNamedObjects\ShimCacheMutex", false)]
        public void MatchesAny_MatchesLeafNameCaseInsensitivelyAndSkipsSystemMutexes(string objectName, bool expected)
        {
            string[] patterns = DefaultMutexes.BuildPatterns("Cool Game", "CoolGame.exe");

            Assert.Equal(expected, DefaultMutexes.MatchesAny(objectName, patterns));
        }

        [Fact]
        public void MatchesAny_DoesNotMatchDirectoryPrefix()
        {
            string[] patterns = new[] { "BaseNamedObjects" };

            Assert.False(DefaultMutexes.MatchesAny(@"\Sessions\1\BaseNamedObjects\Unrelated", patterns));
        }

        [Fact]
        public void MatchesAny_MatchesNormalizedPunctuationAndHighConfidenceFuzzy()
        {
            string[] patterns = DefaultMutexes.BuildPatterns("Tom Clancy's H.A.W.X.", "HAWX.exe");

            Assert.True(DefaultMutexes.MatchesAny(@"\Sessions\1\BaseNamedObjects\TomClancysHAWX", patterns));
            Assert.True(DefaultMutexes.MatchesAny(@"\Sessions\1\BaseNamedObjects\TomClancysHAWX_App", patterns));

            string[] fuzzyPatterns = DefaultMutexes.BuildPatterns("Sledgehammer", "GearGrinder.exe");
            Assert.True(DefaultMutexes.MatchesAny(@"\Sessions\1\BaseNamedObjects\Sledgehamer1", fuzzyPatterns));
            Assert.False(DefaultMutexes.MatchesAny(@"\Sessions\1\BaseNamedObjects\CompletelyDifferent", fuzzyPatterns));
        }

        [Fact]
        public void MatchesAny_SkipsPidScopedMutexes()
        {
            string[] patterns = DefaultMutexes.BuildPatterns("Cool Game", "CoolGame.exe");

            Assert.False(DefaultMutexes.MatchesAny(@"\Sessions\1\BaseNamedObjects\CoolGame_7108_Lock", patterns, processId: 7108));
            Assert.True(DefaultMutexes.MatchesAny(@"\Sessions\1\BaseNamedObjects\CoolGame_7108_Lock", patterns, processId: 9999));
        }
    }
}
