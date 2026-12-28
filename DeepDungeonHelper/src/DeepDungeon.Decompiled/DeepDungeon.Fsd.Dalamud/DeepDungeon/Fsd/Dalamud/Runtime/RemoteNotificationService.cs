#nullable enable
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

// One worker per enabled channel. No SDK, callbacks, redirects, automatic retries or disk spool.
internal sealed class RemoteNotificationService : IDisposable
{
	private readonly RemoteChannel _channel;
	private readonly Func<RemoteChannel, string?> _read;
	private readonly HttpClient _client;
	private readonly CancellationTokenSource _stop = new();
	private readonly Channel<RemoteMessage> _queue = Channel.CreateBounded<RemoteMessage>(
		new BoundedChannelOptions(8) { SingleReader = true, SingleWriter = true });
	private volatile string _status = L10n.Text("尚未发送", "Not sent yet");
	private long _nextTest;
	internal string Status => _status;
	internal Task Worker { get; }

	internal RemoteNotificationService(RemoteChannel channel, Func<RemoteChannel, string?> read, HttpMessageHandler? handler = null)
	{
		_channel = channel;
		_read = read;
		_client = new HttpClient(handler ?? new SocketsHttpHandler
		{
			AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null,
			ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.FromMinutes(2)
		}) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 32768 };
		Worker = Task.Run(ProcessAsync);
	}

	internal bool Enqueue(RemoteMessage message, bool test = false)
	{
		long now = Environment.TickCount64;
		if (test && now < _nextTest) return false;
		if (!_queue.Writer.TryWrite(message))
		{
			_status = L10n.Text("队列繁忙，本条已跳过", "Queue busy. Message skipped.");
			return false;
		}
		if (test) _nextTest = now + 10000;
		return true;
	}

	private async Task ProcessAsync()
	{
		var token = _stop.Token;
		try
		{
			await foreach (var message in _queue.Reader.ReadAllAsync(token).ConfigureAwait(false))
			{
				if (token.IsCancellationRequested) break;
				_status = L10n.Text("正在发送…", "Sending…");
				string result;
				try
				{
					string? key = _read(_channel);
					result = key == null || !RemoteCredentials.Valid(_channel, key)
						? L10n.Text("请先保存当前渠道的有效密钥", "Save a valid key for this service first")
						: await SendAsync(key, message, token).ConfigureAwait(false);
				}
				catch (OperationCanceledException) { result = L10n.Text("请求超时或已取消", "Request canceled or timed out"); }
				catch (JsonException) { result = L10n.Text("平台返回格式异常", "Invalid service response"); }
				// Server酱 embeds the SendKey in the URL. Never forward exception text or the response.
				catch { result = L10n.Text("发送失败，请检查网络和本机凭据", "Send failed. Check connectivity and credentials"); }
				_status = $"{DateTime.Now:HH:mm:ss}  {message.Subject} · {result}";
			}
		}
		catch (OperationCanceledException) { }
		catch { _status = L10n.Text("远程推送已停止，请重新启用", "Notifications stopped. Re-enable to resume."); }
		finally { _client.Dispose(); }
	}

	private async Task<string> SendAsync(string key, RemoteMessage message, CancellationToken token)
	{
		bool discord = _channel == RemoteChannel.Discord;
		bool push = _channel == RemoteChannel.PushPlus;
		string title = L10n.Text("深宫引路人 · ", "Deep Dungeon Helper · ") + message.Subject;
		using var request = new HttpRequestMessage(HttpMethod.Post, discord ? key + "?wait=true" : push
			? "https://www.pushplus.plus/send" : $"https://sctapi.ftqq.com/{key}.send");
		request.Content = discord
			? new StringContent(JsonSerializer.Serialize(new { content = $"**{title}**\n{message.Text}",
				allowed_mentions = new { parse = Array.Empty<string>() } }), Encoding.UTF8, "application/json")
			: push
			? new StringContent(JsonSerializer.Serialize(new { token = key, title, content = message.Text,
				template = "txt", channel = "wechat" }), Encoding.UTF8, "application/json")
			: new FormUrlEncodedContent(new Dictionary<string, string>
				{ ["title"] = title, ["desp"] = message.Text.Replace("\n", "\n\n") });
		using var response = await _client.SendAsync(request, token).ConfigureAwait(false);
		if (!response.IsSuccessStatusCode) return (L10n.English ? $"Request failed (HTTP {(int)response.StatusCode})" : L10n.Chinese($"请求失败（HTTP {(int)response.StatusCode}）"));
		using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
		var root = doc.RootElement;
		if (discord) return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("id", out var id)
			&& id.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(id.GetString())
			? L10n.Text("Discord 已确认消息", "Discord acknowledged delivery") : L10n.Text("平台返回格式异常", "Invalid service response");
		if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("code", out var code) ||
			code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out int value))
			return L10n.Text("平台返回格式异常", "Invalid service response");
		if (value == (push ? 200 : 0)) return L10n.Text("平台已受理，请在微信确认", "Accepted. Check WeChat.");
		return push && value == 905 ? L10n.Text("请先完成 PushPlus 实名认证", "Verify your identity on PushPlus first") : (L10n.English ? $"Rejected ({value}). Check key and quota." : L10n.Chinese($"平台拒绝（{value}），请检查密钥和额度"));
	}

	public void Dispose()
	{
		_stop.Cancel();
		_queue.Writer.TryComplete();
		_ = Worker.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
	}
}
