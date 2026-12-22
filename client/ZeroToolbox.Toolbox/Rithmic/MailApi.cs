using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RithmicAutoRegister;

public sealed class MailApi
{
	public sealed class MailItem
	{
		public string Id = "";

		public string From = "";

		public string Subject = "";

		public string Html = "";

		public string Text = "";

		public string Raw = "";
	}

	public sealed class RateLimitedException : Exception
	{
		public int RetryAfterMs { get; }

		public RateLimitedException(string body, int retryAfterMs)
			: base("rate limited: " + Trim(body))
		{
			RetryAfterMs = retryAfterMs;
		}

		private static string Trim(string s)
		{
			if (!string.IsNullOrEmpty(s))
			{
				if (s.Length <= 160)
				{
					return s;
				}
				return s.Substring(0, 160);
			}
			return "";
		}
	}

	private static readonly HttpClient Http;

	private static readonly Regex ActivationRegex;

	public string Provider { get; private set; } = "mail.tm";

	public string Address { get; private set; } = "";

	public string Password { get; private set; } = "";

	public string Token { get; private set; } = "";

	public string LogCreateBody { get; private set; } = "";

	public bool Ready => !string.IsNullOrEmpty(Address);

	static MailApi()
	{
		Http = new HttpClient(new HttpClientHandler
		{
			UseProxy = false
		})
		{
			Timeout = TimeSpan.FromSeconds(25.0)
		};
		ActivationRegex = new Regex("https://signup\\.rithmic\\.com/activate\\.html[^\"'\\s<>\\\\]+", RegexOptions.IgnoreCase);
		Http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
		Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
	}

	public async Task CreateAsync(string provider)
	{
		Provider = provider ?? "mail.tm";
		if (Provider.IndexOf("tempmail", StringComparison.OrdinalIgnoreCase) >= 0)
		{
			CreateTempmailPlus();
		}
		else
		{
			await CreateMailTmAsync();
		}
	}

	private void CreateTempmailPlus()
	{
		string text = "rt" + Rand(10);
		// tempmail.plus 的旧地址域 @tempmail.plus 已停止收信（其 MX 拒收 RCPT），
		// 站内当前在用的域名是 @mailto.plus（MX=mx.fex.plus，网页/API 仍是 tempmail.plus）。
		Address = text + "@mailto.plus";
		Password = text;
		Token = "";
	}

	private async Task CreateMailTmAsync()
	{
		Token = "";
		string domain = "";
		using (JsonDocument jsonDocument = JsonDocument.Parse(await Http.GetStringAsync("https://api.mail.tm/domains")))
		{
			JsonElement jsonElement = jsonDocument.RootElement;
			if (jsonElement.ValueKind == JsonValueKind.Object && jsonElement.TryGetProperty("hydra:member", out var value))
			{
				jsonElement = value;
			}
			if (jsonElement.ValueKind == JsonValueKind.Array)
			{
				foreach (JsonElement item in jsonElement.EnumerateArray())
				{
					if (!item.TryGetProperty("isActive", out var value2) || value2.ValueKind != JsonValueKind.False)
					{
						domain = (item.TryGetProperty("domain", out var value3) ? (value3.GetString() ?? "") : "");
						if (domain.Length > 0)
						{
							break;
						}
					}
				}
			}
		}
		if (string.IsNullOrEmpty(domain))
		{
			throw new Exception("mail.tm 没有可用域名");
		}
		string tag = Rand(12);
		Address = "rt" + tag + "@" + domain;
		Password = "Pw" + tag;
		LogCreateBody = "{\"address\":\"" + Address + "\",\"password\":\"" + Password + "\"}";
		string body = LogCreateBody;
		using (StringContent content = new StringContent(body, Encoding.UTF8, "application/json"))
		{
			using HttpResponseMessage r = await Http.PostAsync("https://api.mail.tm/accounts", content);
			if (!r.IsSuccessStatusCode)
			{
				string text = ((int)r.StatusCode).ToString();
				throw new Exception("mail.tm 建号失败 HTTP " + text + " " + await r.Content.ReadAsStringAsync());
			}
		}
		using (StringContent content = new StringContent(body, Encoding.UTF8, "application/json"))
		{
			using HttpResponseMessage r = await Http.PostAsync("https://api.mail.tm/token", content);
			string text2 = await r.Content.ReadAsStringAsync();
			if (!r.IsSuccessStatusCode)
			{
				throw new Exception("mail.tm 取 token 失败 HTTP " + (int)r.StatusCode + " " + text2);
			}
			using JsonDocument jsonDocument2 = JsonDocument.Parse(text2);
			Token = jsonDocument2.RootElement.GetProperty("token").GetString() ?? "";
		}
		if (string.IsNullOrEmpty(Token))
		{
			throw new Exception("mail.tm token 为空");
		}
	}

	private static async Task<HttpResponseMessage> SendRetryAsync(Func<HttpRequestMessage> factory, int attempts = 6)
	{
		int delay = 2000;
		for (int i = 1; i <= attempts; i++)
		{
			using HttpRequestMessage req = factory();
			HttpResponseMessage resp;
			try
			{
				resp = await Http.SendAsync(req);
			}
			catch (Exception) when (i < attempts)
			{
				await Task.Delay(delay);
				delay = Math.Min(delay + 1500, 9000);
				goto end_IL_0046;
			}
			if (resp.StatusCode != HttpStatusCode.TooManyRequests || i == attempts)
			{
				return resp;
			}
			resp.Dispose();
			await Task.Delay(delay);
			delay = Math.Min(delay + 1500, 9000);
			end_IL_0046:;
		}
		throw new Exception("mail.tm 请求持续被限流");
	}

	public async Task<List<MailItem>> ListAsync()
	{
		List<MailItem> items = new List<MailItem>();
		if (Provider.IndexOf("tempmail", StringComparison.OrdinalIgnoreCase) >= 0)
		{
			string requestUri = "https://tempmail.plus/api/mails?email=" + Uri.EscapeDataString(Address) + "&limit=30";
			using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, requestUri);
			// tempmail.plus 的 API 现在要求带 Referer（否则回 {err:1022 Captcha not valid}）
			req.Headers.Referrer = new Uri("https://tempmail.plus/");
			using HttpResponseMessage tr = await Http.SendAsync(req);
			string text = await tr.Content.ReadAsStringAsync();
			if (tr.StatusCode == HttpStatusCode.TooManyRequests)
			{
				throw RateLimited(tr, text);
			}
			if (!tr.IsSuccessStatusCode)
			{
				throw new Exception("tempmail.plus HTTP " + (int)tr.StatusCode);
			}
			using JsonDocument jsonDocument = JsonDocument.Parse(text);
			if (jsonDocument.RootElement.TryGetProperty("mail_list", out var value) && value.ValueKind == JsonValueKind.Array)
			{
				foreach (JsonElement item in value.EnumerateArray())
				{
					// tempmail.plus 实际字段名是 mail_id（没有 id）；原来只读 id 会得到空串，
					// 导致 ListAsync 返回后 WaitActivationLinkAsync 全部跳过 → “未收到激活邮件”。
					string idStr = "";
					if (item.TryGetProperty("mail_id", out var valueMid))
					{
						idStr = ((valueMid.ValueKind == JsonValueKind.Number) ? valueMid.GetInt64().ToString() : (valueMid.ToString() ?? ""));
					}
					else if (item.TryGetProperty("id", out var value2))
					{
						idStr = value2.ToString();
					}
					items.Add(new MailItem
					{
						Id = idStr,
						From = (item.TryGetProperty("from_mail", out var value3) ? (value3.GetString() ?? "") : ""),
						Subject = (item.TryGetProperty("subject", out var value4) ? (value4.GetString() ?? "") : ""),
						Raw = item.GetRawText()
					});
				}
			}
			return items;
		}
		using HttpResponseMessage resp = await SendRetryAsync(() =>
		{
			HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://api.mail.tm/messages");
			httpRequestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
			return httpRequestMessage;
		});
		string text2 = await resp.Content.ReadAsStringAsync();
		if (resp.StatusCode == HttpStatusCode.TooManyRequests)
		{
			throw RateLimited(resp, text2);
		}
		if (!resp.IsSuccessStatusCode)
		{
			throw new Exception("mail.tm HTTP " + (int)resp.StatusCode);
		}
		using JsonDocument jsonDocument2 = JsonDocument.Parse(text2);
		JsonElement jsonElement = jsonDocument2.RootElement;
		if (jsonElement.ValueKind == JsonValueKind.Object && jsonElement.TryGetProperty("hydra:member", out var value5))
		{
			jsonElement = value5;
		}
		if (jsonElement.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item2 in jsonElement.EnumerateArray())
			{
				string text3 = "";
				if (item2.TryGetProperty("from", out var value6) && value6.ValueKind == JsonValueKind.Object)
				{
					text3 = (value6.TryGetProperty("address", out var value7) ? value7.GetString() : "") ?? "";
					if (value6.TryGetProperty("name", out var value8))
					{
						text3 = text3 + " " + value8.GetString();
					}
				}
				items.Add(new MailItem
				{
					Id = (item2.TryGetProperty("id", out var value9) ? (value9.GetString() ?? "") : ""),
					From = text3,
					Subject = (item2.TryGetProperty("subject", out var value10) ? (value10.GetString() ?? "") : ""),
					Raw = item2.GetRawText()
				});
			}
		}
		return items;
	}

	public async Task<MailItem> GetAsync(string id, string fromHtml = "")
	{
		if (Provider.IndexOf("tempmail", StringComparison.OrdinalIgnoreCase) >= 0)
		{
			string requestUri = "https://tempmail.plus/api/mails/" + Uri.EscapeDataString(id) + "?email=" + Uri.EscapeDataString(Address);
			using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, requestUri);
			req.Headers.Referrer = new Uri("https://tempmail.plus/");
			using HttpResponseMessage gm = await Http.SendAsync(req);
			string text = await gm.Content.ReadAsStringAsync();
			if (gm.StatusCode == HttpStatusCode.TooManyRequests)
			{
				throw RateLimited(gm, text);
			}
			// 只要 HTTP 200 但业务失败（如 Captcha not valid），不能把错误 JSON 当成邮件内容
			if (text.IndexOf("\"err\"", StringComparison.Ordinal) >= 0 && text.IndexOf("\"result\":false", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				throw new Exception("tempmail.plus 拒绝: " + text);
			}
			MailItem mailItem = new MailItem
			{
				Id = id,
				Html = text
			};
			using (JsonDocument jsonDocument = JsonDocument.Parse(text))
			{
				if (jsonDocument.RootElement.TryGetProperty("text", out var value))
				{
					mailItem.Text = value.GetString() ?? "";
				}
				if (jsonDocument.RootElement.TryGetProperty("html", out var value2))
				{
					mailItem.Html = value2.GetString() ?? text;
				}
			}
			return mailItem;
		}
		using HttpResponseMessage resp = await SendRetryAsync(() =>
		{
			HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://api.mail.tm/messages/" + id);
			httpRequestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
			return httpRequestMessage;
		});
		string text2 = await resp.Content.ReadAsStringAsync();
		if (resp.StatusCode == HttpStatusCode.TooManyRequests)
		{
			throw RateLimited(resp, text2);
		}
		if (!resp.IsSuccessStatusCode)
		{
			throw new Exception("mail.tm 取信 HTTP " + (int)resp.StatusCode);
		}
		using JsonDocument jsonDocument2 = JsonDocument.Parse(text2);
		MailItem mailItem2 = new MailItem
		{
			Id = id
		};
		if (jsonDocument2.RootElement.TryGetProperty("subject", out var value3))
		{
			mailItem2.Subject = value3.GetString() ?? "";
		}
		if (jsonDocument2.RootElement.TryGetProperty("text", out var value4))
		{
			mailItem2.Text = value4.GetString() ?? "";
		}
		JsonElement value6;
		if (jsonDocument2.RootElement.TryGetProperty("html", out var value5) && value5.ValueKind == JsonValueKind.Array)
		{
			StringBuilder stringBuilder = new StringBuilder();
			foreach (JsonElement item in value5.EnumerateArray())
			{
				stringBuilder.Append(item.GetString() ?? "");
			}
			mailItem2.Html = stringBuilder.ToString();
		}
		else if (jsonDocument2.RootElement.TryGetProperty("html", out value6) && value6.ValueKind == JsonValueKind.String)
		{
			mailItem2.Html = value6.GetString() ?? "";
		}
		return mailItem2;
	}

	public static string ExtractActivationLink(MailItem item)
	{
		if (item == null)
		{
			return "";
		}
		string value = item.Html + "\n" + item.Text;
		if (string.IsNullOrEmpty(value))
		{
			return "";
		}
		string input = WebUtility.HtmlDecode(value);
		Match match = ActivationRegex.Match(input);
		if (!match.Success)
		{
			return "";
		}
		return match.Value;
	}

	public static bool LooksLikeRithmic(MailItem item)
	{
		if (item == null)
		{
			return false;
		}
		if ((item.From ?? "").IndexOf("rithmic", StringComparison.OrdinalIgnoreCase) < 0 && (item.Subject ?? "").IndexOf("Activation", StringComparison.OrdinalIgnoreCase) < 0)
		{
			return (item.Subject ?? "").IndexOf("Rithmic", StringComparison.OrdinalIgnoreCase) >= 0;
		}
		return true;
	}

	private static string Rand(int len)
	{
		StringBuilder stringBuilder = new StringBuilder(len);
		Random random = new Random(Guid.NewGuid().GetHashCode());
		for (int i = 0; i < len; i++)
		{
			stringBuilder.Append("abcdefghijklmnopqrstuvwxyz0123456789"[random.Next("abcdefghijklmnopqrstuvwxyz0123456789".Length)]);
		}
		return stringBuilder.ToString();
	}

	private static RateLimitedException RateLimited(HttpResponseMessage resp, string body)
	{
		int retryAfterMs = 6000;
		try
		{
			RetryConditionHeaderValue? retryAfter = resp.Headers.RetryAfter;
			IEnumerable<string> values;
			if (retryAfter != null && retryAfter.Delta.HasValue)
			{
				retryAfterMs = (int)Math.Max(2000.0, resp.Headers.RetryAfter.Delta.Value.TotalMilliseconds);
			}
			else if (resp.Headers.TryGetValues("X-RateLimit-Reset", out values))
			{
				foreach (string item in values)
				{
					if (int.TryParse(item, out var result))
					{
						retryAfterMs = Math.Max(2000, result * 1000);
					}
				}
			}
		}
		catch
		{
		}
		return new RateLimitedException(body, retryAfterMs);
	}
}
