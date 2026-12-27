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
	private volatile string _status = "尚未发送";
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
			_status = "队列繁忙，本条已跳过";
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
				_status = "正在发送…";
				string result;
				try
				{
					string? key = _read(_channel);
					result = key == null || !RemoteCredentials.Valid(_channel, key)
						? "请先保存当前渠道的有效密钥"
						: await SendAsync(key, message, token).ConfigureAwait(false);
				}
				catch (OperationCanceledException) { result = "请求超时或已取消"; }
				catch (JsonException) { result = "平台返回格式异常"; }
				// Server酱 embeds the SendKey in the URL. Never forward exception text or the response.
				catch { result = "发送失败，请检查网络和本机凭据"; }
				_status = $"{DateTime.Now:HH:mm:ss}  {message.Subject} · {result}";
			}
		}
		catch (OperationCanceledException) { }
		catch { _status = "远程推送已停止，请重新启用"; }
		finally { _client.Dispose(); }
	}

	private async Task<string> SendAsync(string key, RemoteMessage message, CancellationToken token)
	{
		bool push = _channel == RemoteChannel.PushPlus;
		string title = "深宫引路人 · " + message.Subject;
		using var request = new HttpRequestMessage(HttpMethod.Post, push
			? "https://www.pushplus.plus/send" : $"https://sctapi.ftqq.com/{key}.send");
		request.Content = push
			? new StringContent(JsonSerializer.Serialize(new { token = key, title, content = message.Text,
				template = "txt", channel = "wechat" }), Encoding.UTF8, "application/json")
			: new FormUrlEncodedContent(new Dictionary<string, string>
				{ ["title"] = title, ["desp"] = message.Text.Replace("\n", "\n\n") });
		using var response = await _client.SendAsync(request, token).ConfigureAwait(false);
		if (!response.IsSuccessStatusCode) return $"请求失败（HTTP {(int)response.StatusCode}）";
		using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
		var root = doc.RootElement;
		if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("code", out var code) ||
			code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out int value))
			return "平台返回格式异常";
		if (value == (push ? 200 : 0)) return "平台已受理，请在微信确认";
		return push && value == 905 ? "请先完成 PushPlus 实名认证" : $"平台拒绝（{value}），请检查密钥和额度";
	}

	public void Dispose()
	{
		_stop.Cancel();
		_queue.Writer.TryComplete();
		_ = Worker.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
	}
}
