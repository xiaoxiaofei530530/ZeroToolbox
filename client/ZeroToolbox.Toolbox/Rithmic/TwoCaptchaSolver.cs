using System;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RithmicAutoRegister;

public class TwoCaptchaSolver
{
	private static readonly HttpClient _http = new HttpClient
	{
		Timeout = TimeSpan.FromSeconds(60.0)
	};

	public string ApiKey { get; set; } = "";

	public async Task<string> SolveBase64Async(string base64Png)
	{
		if (string.IsNullOrEmpty(ApiKey))
		{
			throw new Exception("2Captcha API key not set");
		}
		string content = "key=" + ApiKey + "&method=base64&body=" + Uri.EscapeDataString(base64Png) + "&json=1";
		using StringContent content2 = new StringContent(content, Encoding.UTF8, "application/x-www-form-urlencoded");
		string text = await (await _http.PostAsync("https://2captcha.com/in.php", content2)).Content.ReadAsStringAsync();
		Match match = Regex.Match(text, "\"status\":\\s*1.*?\"request\":\\s*\"([^\"]+)\"");
		if (!match.Success)
		{
			throw new Exception("submit failed: " + text);
		}
		string id = match.Groups[1].Value;
		for (int i = 0; i < 30; i++)
		{
			await Task.Delay(5000);
			string text2 = await _http.GetStringAsync("https://2captcha.com/res.php?key=" + ApiKey + "&action=get&id=" + id + "&json=1");
			if (text2.Contains("\"status\":1"))
			{
				Match match2 = Regex.Match(text2, "\"request\":\\s*\"([^\"]+)\"");
				if (match2.Success)
				{
					return match2.Groups[1].Value;
				}
			}
			if (!text2.Contains("CAPCHA_NOT_READY"))
			{
				throw new Exception("poll failed: " + text2);
			}
		}
		throw new Exception("2Captcha timeout");
	}
}
