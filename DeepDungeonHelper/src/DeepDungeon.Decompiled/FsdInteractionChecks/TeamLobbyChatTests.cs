using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using Xunit;

namespace FsdInteractionChecks;

public class TeamLobbyChatTests
{
	private const string Prefix = "[DDHT:4:0:31:481D055B9A:";
	private const string Nonce = "9c1b3c1712";
	private static readonly LobbyMember[] Duo = [
		new(11, "队长", 10, "甲服"), new(22, "队员", 20, "乙服")
	];

	[Theory]
	[InlineData("自定义昵称", "队员", 20, true, "player-link")]
	[InlineData("②队员@乙服", null, 0, false, "sender-name")]
	[InlineData("", null, 0, true, "duo-party-member")]
	public void Pilgrim31HandshakeCreditsOnePeerOnce(string sender, string linkedName, uint world, bool isMember, string expected)
	{
		var now = DateTime.UtcNow;
		var ready = new Dictionary<ulong, DateTime>();
		string ping = TeamLobbyChat.ReadPayload(Prefix + "P:" + Nonce + "]", Prefix);
		Assert.Equal("P:" + Nonce, ping);
		string reply = TeamLobbyChat.ReadPayload("\uE090" + Prefix + "R:" + ping[2..] + "]\u200B", Prefix);
		ulong id = TeamLobbyChat.ResolveSender(Duo, 11, isMember, sender, linkedName, world, out var source);
		Assert.Equal(expected, source);
		Assert.Equal(22UL, id);
		Assert.True(TeamLobby.RegisterReply(ready, reply, id, 11, Nonce, now));
		Assert.True(TeamLobby.RegisterReply(ready, reply, id, 11, Nonce, now.AddSeconds(8)));
		Assert.Equal(1, TeamLobby.ReadyCount(ready, now.AddSeconds(9)));
		Assert.Equal(0, TeamLobby.ReadyCount(ready, now.AddSeconds(26)));
	}

	[Fact]
	public void AmbiguousNamesRequireNativePlayerIdentityInLargerParties()
	{
		LobbyMember[] party = [.. Duo, new(33, "队员", 30, "丙服"), new(44, "第四人", 10, "甲服")];
		Assert.Equal(0UL, TeamLobbyChat.ResolveSender(party, 11, true, "队员", null, 0, out _));
		Assert.Equal(0UL, TeamLobbyChat.ResolveSender(party, 11, true, "", null, 0, out _));
		Assert.Equal(33UL, TeamLobbyChat.ResolveSender(party, 11, true, "昵称", "队员", 30, out _));
		Assert.Equal(22UL, TeamLobbyChat.ResolveSender(party, 11, true, "队员乙服", null, 0, out _));
	}

	[Fact]
	public void NoCreditForInvalidMarkerSenderOrStaleReply()
	{
		Assert.Null(TeamLobbyChat.ReadPayload(Prefix + "R:" + Nonce + "]", Prefix.Replace(":31:", ":21:")));
		Assert.Null(TeamLobbyChat.ReadPayload(Prefix + "R:abcdefghiX]", Prefix));
		Assert.Null(TeamLobbyChat.ReadPayload(Prefix + "R:" + Nonce + "] extra", Prefix));
		Assert.Equal(0UL, TeamLobbyChat.ResolveSender(Duo, 11, false, "陌生人", null, 0, out _));
		Assert.Equal(0UL, TeamLobbyChat.ResolveSender(Duo, 11, true, "队员", "队员", 30, out _));
		var ready = new Dictionary<ulong, DateTime>();
		Assert.False(TeamLobby.RegisterReply(ready, "R:" + Nonce, 11, 11, Nonce, DateTime.UtcNow));
		Assert.False(TeamLobby.RegisterReply(ready, "R:" + Nonce, 0, 11, Nonce, DateTime.UtcNow));
		Assert.False(TeamLobby.RegisterReply(ready, "R:0000000000", 22, 11, Nonce, DateTime.UtcNow));
		Assert.False(TeamLobby.RegisterReply(ready, "P:" + Nonce, 22, 11, Nonce, DateTime.UtcNow));
		Assert.Empty(ready);
	}
    [Fact]
    public void Masked_round_trip_requires_identity_freshness_and_visible_digits()
    {
        const string nonce = "23e8509ab4";
        string prefix = Prefix.Replace("481D","48＊＊");
        var ping = TeamLobbyChat.ReadPayload(prefix+"*:23e8509**4]",Prefix,'P');
        Assert.Equal("P:23e8509**4",ping);
        var reply = TeamLobbyChat.ReadPayload(prefix+"＊:"+ping[2..]+"]",Prefix,'R');
        var ready = new Dictionary<ulong,DateTime>();
        var now = DateTime.UtcNow;
        Assert.True(TeamLobby.RegisterReply(ready,reply,22,11,nonce,now));
        Assert.True(TeamLobby.RegisterReply(ready,reply,22,11,nonce,now.AddSeconds(3)));
        Assert.Equal(1,TeamLobby.ReadyCount(ready,now.AddSeconds(4)));
        Assert.False(TeamLobby.Fresh(now,now.AddSeconds(18)));
        Assert.False(TeamLobby.MatchesReply(reply,22,11,"33e8509ab4"));
        Assert.False(TeamLobby.MatchesReply(reply,11,11,nonce));
        Assert.Null(TeamLobbyChat.ReadPayload(prefix+"P:23e850****]",Prefix));
        Assert.Null(TeamLobbyChat.ReadPayload(prefix+"P:23e85094]",Prefix));
        Assert.Null(TeamLobbyChat.ReadPayload(prefix+"P:"+nonce+"]",Prefix.Replace(":4:",":3:")));
        Assert.Null(TeamLobbyChat.ReadPayload(prefix+"P:"+nonce+"]",Prefix.Replace(":0:",":1:")));
    }
}
