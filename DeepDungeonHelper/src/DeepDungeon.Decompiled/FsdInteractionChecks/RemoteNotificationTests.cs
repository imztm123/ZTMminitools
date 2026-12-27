#nullable enable
using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class RemoteNotificationTests
{
	private const string Push = "mockpushplus0123456789";
	private const string Sct = "SCTmocktest0123456789";
	private static RemoteNotificationSettings Enabled() => new() { Enabled = true };

	[Fact]
	public async Task DiscordUsesFixedHostAndDisablesMentions()
	{
		string url = "https://discord.com/api/webhooks/123456789012345678/" + new string('a', 64);
		Assert.True(RemoteCredentials.Valid(RemoteChannel.Discord, url));
		Assert.False(RemoteCredentials.Valid(RemoteChannel.Discord, url.Replace("discord.com", "discord.com.invalid")));
		Assert.False(RemoteCredentials.Valid(RemoteChannel.Discord, url + "?other=1"));
		Assert.False(RemoteCredentials.Valid(RemoteChannel.Discord, url.Replace("https:", "http:")));
		var fake = new FakeHandler("{\"id\":\"1234\"}");
		using var service = new RemoteNotificationService(RemoteChannel.Discord, _ => url, fake);
		service.Enqueue(RemoteMessage.Test);
		await WaitForResult(service);
		Assert.Equal(url + "?wait=true", fake.Url);
		using var json = JsonDocument.Parse(fake.Body);
		Assert.Equal(0, json.RootElement.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength());
		Assert.DoesNotContain(url, service.Status);
		Assert.Contains("Discord", service.Status);
	}

	[Fact]
	public void LegacySettingsAreOptInAndPreferencesRoundTripWithoutCredentials()
	{
		var s = JsonSerializer.Deserialize<FsdNotificationSettings>("{}")!.Remote;
		Assert.False(s.Enabled || s.Death || s.EachLoop || s.Periodic);
		Assert.True(s.ErrorStop && s.Completed);
		Assert.Equal(60, s.Minutes);
		var run = new RemoteRun(0);
		Assert.Null(run.Stop(s, RunNotificationKind.ErrorStopped));
		s.Channel = RemoteChannel.ServerChan;
		s.Minutes = 30;
		string json = JsonSerializer.Serialize(s);
		Assert.DoesNotContain("token", json.ToLowerInvariant());
		Assert.DoesNotContain("sendkey", json.ToLowerInvariant());
		var copy = JsonSerializer.Deserialize<RemoteNotificationSettings>(json)!;
		Assert.Equal(30, copy.Minutes);
		var old = JsonSerializer.Deserialize<RemoteNotificationSettings>("{\"TestKey\":555,\"TestModifiers\":1}")!;
		Assert.DoesNotContain("TestKey", JsonSerializer.Serialize(old));
		Assert.DoesNotContain("TestModifiers", JsonSerializer.Serialize(old));
		Assert.Equal(s.Channel, copy.Channel);
	}

	[Fact]
	public void WindowsCredentialsArePerChannelAndRemovable()
	{
		if (!OperatingSystem.IsWindows()) return;
		var vault = new RemoteCredentials("DDH-test/" + Guid.NewGuid().ToString("N") + "/");
		try
		{
			Assert.False(vault.Exists(RemoteChannel.ServerChan));
			Assert.True(vault.Save(RemoteChannel.ServerChan, Sct));
			Assert.True(vault.Save(RemoteChannel.PushPlus, Push));
			Assert.Equal(Push, vault.Read(RemoteChannel.PushPlus));
			Assert.True(vault.Exists(RemoteChannel.ServerChan));
			Assert.False(vault.Save(RemoteChannel.ServerChan, "SCTuntrusted?arg=1"));
			Assert.False(vault.Save(RemoteChannel.ServerChan, Push));
			Assert.False(vault.Save(RemoteChannel.PushPlus, Sct));
			Assert.True(vault.Delete(RemoteChannel.PushPlus));
			Assert.Null(vault.Read(RemoteChannel.PushPlus));
			Assert.Equal(Sct, vault.Read(RemoteChannel.ServerChan));
		}
		finally
		{
			vault.Delete(RemoteChannel.ServerChan);
			vault.Delete(RemoteChannel.PushPlus);
		}
		Assert.False(vault.Exists(RemoteChannel.ServerChan));
	}

	[Fact]
	public void LoopsIgnoreResumeBaselineAndDoNotDuplicateFinalNotification()
	{
		var run = new RemoteRun(5);
		var s = Enabled();
		s.EachLoop = true;
		Assert.Null(run.Tick(s, 5, default));
		Assert.Equal(RemoteEvent.Loop, run.Tick(s, 6, default));
		Assert.Null(run.Tick(s, 6, default));
		Assert.Null(run.Stop(s, RunNotificationKind.None));
		Assert.Equal(RemoteEvent.Complete, run.Stop(s, RunNotificationKind.AllLoopsCompleted));
		Assert.Null(run.Stop(s, RunNotificationKind.AllLoopsCompleted));
		Assert.Null(run.Tick(s, 7, default));
		s.Completed = false;
		Assert.Equal(RemoteEvent.Loop, new RemoteRun(0).Stop(s, RunNotificationKind.AllLoopsCompleted));
	}

	[Fact]
	public void ReportUsesEffectiveTimeAndCoalescesMissedIntervalsAndLoops()
	{
		var run = new RemoteRun(0);
		var s = Enabled();
		s.Periodic = s.EachLoop = true;
		RemoteEvent? Tick(int mins, int loops = 0) => run.Tick(s, loops, TimeSpan.FromMinutes(mins));
		Assert.Null(Tick(0));
		Assert.Null(Tick(59));
		Assert.Equal(RemoteEvent.Report, Tick(60));
		Assert.Null(Tick(60));
		Assert.Equal(RemoteEvent.Report, Tick(600));
		Assert.Null(Tick(601));
		Assert.Equal(RemoteEvent.Loop, Tick(660, 1));
		Assert.Null(Tick(661, 1));
		s.Enabled = false;
		Assert.Null(Tick(721, 1));
		s.Enabled = true;
		Assert.Null(Tick(722, 1));
	}

	[Fact]
	public void DeathEdgeAndFatalStopCoalesce()
	{
		var s = Enabled();
		s.Death = true;
		var run = new RemoteRun(0);
		run.Death(s, 1);
		Assert.Equal(RemoteEvent.Death, run.Tick(s, 0, default));
		run.Death(s, 1);
		Assert.Null(run.Tick(s, 0, default));
		run.Death(s, 2);
		Assert.Equal(RemoteEvent.Error, run.Stop(s, RunNotificationKind.ErrorStopped));
		Assert.Null(run.Tick(s, 0, default));
		s.ErrorStop = false;
		run = new RemoteRun(0);
		run.Death(s, 3);
		Assert.Equal(RemoteEvent.Death, run.Stop(s, RunNotificationKind.ErrorStopped));
	}

	[Fact]
	public void BodyUsesKnownFieldsOnly()
	{
		var record = new HarvestRecord(default, Sct, 4, Sct, 21, 30, 6,
			TimeSpan.FromMinutes(156).Ticks, 45, 2, 0, Sct);
		var activity = new FsdActivitySnapshot(1, true, true, Sct, 23, true, FsdActivityKind.SearchingHoard, Sct, null, null, null, Sct);
		foreach (var kind in Enum.GetValues<RemoteEvent>())
		{
			var msg = RemoteMessage.Create(kind, record, activity, 4, Sct, Sct + "连续 60 秒无目标");
			Assert.DoesNotContain(Sct, msg.ToString());
			Assert.Contains("朝圣交错路", msg.Text);
			Assert.Contains("45 个", msg.Text);
			Assert.Contains("17.3", msg.Text);
			if (kind == RemoteEvent.Complete) Assert.Contains("21–30", msg.Text);
			if (kind == RemoteEvent.Error) Assert.Contains("60 秒", msg.Text);
			if (kind == RemoteEvent.Report) Assert.Contains("寻找宝藏", msg.Text);
		}
	}

	private sealed class FakeHandler(string result) : HttpMessageHandler
	{
		internal int Count;
		internal string Url = "", Body = "", Method = "";
		internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
		{
			Count++;
			Url = request.RequestUri!.AbsoluteUri;
			Body = await request.Content!.ReadAsStringAsync(token);
			Method = request.Method.Method;
			Started.TrySetResult();
			if (result == "wait") await Task.Delay(Timeout.Infinite, token);
			if (result == "fail") throw new HttpRequestException(Url);
			if (result == "timeout") throw new TaskCanceledException(Url);
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(result) };
		}
	}

	private static async Task WaitForResult(RemoteNotificationService service)
	{
		using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
		while (!service.Status.Contains(" · ")) await Task.Delay(5, limit.Token);
	}

	[Theory]
	[InlineData(RemoteChannel.PushPlus, Push, 200)]
	[InlineData(RemoteChannel.ServerChan, Sct, 0)]
	public async Task ProvidersUseCorrectHttpsRequestsAndRateLimitTest(RemoteChannel channel, string key, int code)
	{
		var fake = new FakeHandler("{\"code\":" + code + "}");
		using var service = new RemoteNotificationService(channel, _ => key, fake);
		Assert.True(service.Enqueue(RemoteMessage.Test, true));
		Assert.False(service.Enqueue(RemoteMessage.Test, true));
		await WaitForResult(service);
		Assert.Equal(1, fake.Count);
		Assert.Equal("POST", fake.Method);
		Assert.Contains("已受理", service.Status);
		Assert.DoesNotContain(key, service.Status);
		if (channel == RemoteChannel.PushPlus)
		{
			Assert.Equal("https://www.pushplus.plus/send", fake.Url);
			using var json = JsonDocument.Parse(fake.Body);
			Assert.Equal(key, json.RootElement.GetProperty("token").GetString());
			Assert.Equal("wechat", json.RootElement.GetProperty("channel").GetString());
			Assert.Equal(RemoteMessage.Test.Text, json.RootElement.GetProperty("content").GetString());
		}
		else
		{
			Assert.Equal("https://sctapi.ftqq.com/" + Sct + ".send", fake.Url);
			Assert.Contains("title=", fake.Body);
			Assert.Contains("desp=", fake.Body);
		}
	}

	[Theory]
	[InlineData("fail")]
	[InlineData("timeout")]
	[InlineData("{\"code\":200,\"message\":\"" + Sct + "\"}")]
	[InlineData("invalid")]
	public async Task FailuresNeverEchoOrRetry(string result)
	{
		var fake = new FakeHandler(result);
		var service = new RemoteNotificationService(RemoteChannel.ServerChan, _ => Sct, fake);
		using (service)
		{
			service.Enqueue(RemoteMessage.Test);
			await WaitForResult(service);
			Assert.DoesNotContain("受理", service.Status);
			Assert.DoesNotContain(Sct, service.Status);
		}
		await service.Worker.WaitAsync(TimeSpan.FromSeconds(3));
		Assert.Equal(1, fake.Count);
	}

	[Fact]
	public async Task NoKeyNoRequestAndUnloadingCancelsQueuedMessages()
	{
		var fake = new FakeHandler("wait");
		using (var missing = new RemoteNotificationService(RemoteChannel.PushPlus, _ => null, fake))
		{
			missing.Enqueue(RemoteMessage.Test);
			await WaitForResult(missing);
			Assert.Equal(0, fake.Count);
		}
		var service = new RemoteNotificationService(RemoteChannel.PushPlus, _ => Push, fake);
		using (service)
		{
			service.Enqueue(RemoteMessage.Test);
			await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
			for (int i = 0; i < 8; i++) Assert.True(service.Enqueue(RemoteMessage.Test));
			Assert.False(service.Enqueue(RemoteMessage.Test));
		}
		await service.Worker.WaitAsync(TimeSpan.FromSeconds(3));
		Assert.Equal(1, fake.Count);
	}
}
