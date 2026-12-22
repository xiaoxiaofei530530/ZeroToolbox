using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace RithmicAutoRegister;

public sealed class RithmicSignup : IDisposable
{
	public sealed class Profile
	{
		public string FirstName = "Mike";

		public string LastName = "Reno";

		public string Email = "";

		public string Password = "";

		public string Phone = "13900139000";

		public string Street = "Oak Street 88";

		public string City = "Shanghai";

		public string Zip = "200000";

		public string Country = "China";
	}

	public sealed class AgreementResult
	{
		public string Next = "";

		public int Agrees;

		public bool SelfCert;

		public string Submit = "";

		public bool Agreed;

		public bool Certified;

		public bool MailSent;

		public bool Ok
		{
			get
			{
				if (Agreed)
				{
					return Certified;
				}
				return false;
			}
		}
	}

	public sealed class ActivationResult
	{
		public bool Activated;

		public string Note = "";
	}

	public const string SignupUrl = "https://signup.rithmic.com/demo.html?#sign-up&customer=AMPGlobal";

	private readonly WebView2 _view;

	private readonly Action<string> _log;

	private bool _disposed;

	public string LastInjected { get { return _lastInjected; } }

	private string _lastInjected = "";

	private CoreWebView2 Core => _view.CoreWebView2;

	public RithmicSignup(WebView2 view, Action<string> log)
	{
		_view = view;
		_log = log ?? ((Action<string>)((string _) =>
		{
		}));
	}

	public async Task InitAsync(string cacheDir)
	{
		CoreWebView2Environment val = await CoreWebView2Environment.CreateAsync((string)null, cacheDir, (CoreWebView2EnvironmentOptions)null);
		await _view.EnsureCoreWebView2Async(val);
		try
		{
			CoreWebView2Settings settings = Core.Settings;
			settings.AreDefaultContextMenusEnabled = false;
			settings.IsStatusBarEnabled = false;
			settings.AreDevToolsEnabled = false;
			settings.IsZoomControlEnabled = false;
		}
		catch
		{
		}
	}

	public async Task<bool> OpenSignupAsync(int timeoutMs = 60000, string customer = "AMPGlobal")
	{
		// The reference selects Bulenox for the 14-day option and AMPGlobal for 30 days.
		// Carry that selection into the partner parameter instead of always opening AMPGlobal.
		string partner = Uri.EscapeDataString(String.IsNullOrWhiteSpace(customer) ? "AMPGlobal" : customer);
		Core.Navigate("https://signup.rithmic.com/demo.html?#sign-up&customer=" + partner);
		long deadline = Environment.TickCount64 + timeoutMs;
		while (Environment.TickCount64 < deadline)
		{
			await Task.Delay(800);
			try
			{
				if (int.TryParse((await Core.ExecuteScriptAsync("(function(){return document.querySelectorAll('.gwt-TextBox.slv-username-box').length;})();"))?.Trim('"'), out var result) && result >= 7)
				{
					return true;
				}
			}
			catch
			{
			}
		}
		return false;
	}

	public async Task TypeAsync(string selector, int index, string text)
	{
		string text2 = selector.Replace("'", "\\'");
		await Core.ExecuteScriptAsync("(function(){var a=document.querySelectorAll('" + text2 + "');if(a[" + index + "]){a[" + index + "].focus();a[" + index + "].select&&a[" + index + "].select();}return 'ok';})();");
		await Task.Delay(90);
		await Core.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new
		{
			text = (text ?? "")
		}));
		await Task.Delay(110);
	}

	public async Task ClearAsync(string selector, int index)
	{
		string text = selector.Replace("'", "\\'");
		await Core.ExecuteScriptAsync("(function(){var a=document.querySelectorAll('" + text + "');if(a[" + index + "]){a[" + index + "].focus();var d=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value');d.set.call(a[" + index + "],'');a[" + index + "].dispatchEvent(new Event('input',{bubbles:true}));}return 'ok';})();");
	}

	public async Task FillFormAsync(Profile p, string countryText = "China")
	{
		await TypeAsync(".gwt-TextBox.slv-username-box", 0, p.FirstName);
		await TypeAsync(".gwt-TextBox.slv-username-box", 1, p.LastName);
		await TypeAsync(".gwt-TextBox.slv-username-box", 2, p.Email);
		await TypeAsync(".gwt-TextBox.slv-username-box", 3, p.Phone);
		await TypeAsync(".gwt-TextBox.slv-username-box", 4, p.Street);
		await TypeAsync(".gwt-TextBox.slv-username-box", 5, p.City);
		await TypeAsync(".gwt-TextBox.slv-username-box", 6, p.Zip);
		await TypeAsync(".gwt-PasswordTextBox.slv-username-box", 0, p.Password);
		await TypeAsync(".gwt-PasswordTextBox.slv-username-box", 1, p.Password);
		string text = (countryText ?? "China").Replace("'", "\\'");
		await Core.ExecuteScriptAsync("(function(){var ls=document.querySelectorAll('.gwt-ListBox');if(!ls.length)return 'nolist';for(var j=0;j<ls[0].options.length;j++){if(ls[0].options[j].text.indexOf('" + text + "')===0){ls[0].selectedIndex=j;ls[0].dispatchEvent(new Event('change',{bubbles:true}));return 'ok';}}return 'nf';})();");
		await Task.Delay(900);
		try
		{
			await Core.ExecuteScriptAsync("(function(){var a=document.querySelectorAll('.gwt-TextBox.slv-username-box');if(a[6])a[6].focus();return 'ok';})();");
			await SendKeyAsync("Tab", "Tab", 9);
			await Task.Delay(700);
		}
		catch
		{
		}
	}

	public async Task SendKeyAsync(string key, string code, int vk)
	{
		string text = JsonSerializer.Serialize(new
		{
			type = "keyDown",
			key = key,
			code = code,
			windowsVirtualKeyCode = vk
		});
		await Core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", text);
		text = JsonSerializer.Serialize(new
		{
			type = "keyUp",
			key = key,
			code = code,
			windowsVirtualKeyCode = vk
		});
		await Core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", text);
	}

	public async Task<byte[]> CaptureCaptchaPngAsync()
	{
		try
		{
			string text = await Core.ExecuteScriptAsync("(function(){var i=document.querySelector('.slv-captcha-box img');if(!i||!i.src)return '';var k=i.src.indexOf('base64,');return k<0?'':i.src.substring(k+7);})();");
			if (string.IsNullOrEmpty(text) || text == "\"\"")
			{
				return null;
			}
			string text2 = text.Trim().Trim('"');
			if (text2.Length < 200)
			{
				return null;
			}
			return Convert.FromBase64String(text2);
		}
		catch
		{
			return null;
		}
	}

	public async Task ClickRefreshAsync()
	{
		try
		{
			await Core.ExecuteScriptAsync("(function(){var b=document.querySelector('.slv-blank-button');if(b){b.click();return 'ok';}return 'nf';})();");
		}
		catch
		{
		}
	}

	public async Task<bool> SubmitCaptchaAsync(string code, int waitMs = 9000)
	{
		try
		{
			string safe = (code ?? "").Replace("\\", "\\\\").Replace("'", "\\'");
			string r = await Core.ExecuteScriptAsync("(function(){var b=document.querySelector('.slv-captcha-box');if(!b)return 'nobox';var tr=b.closest('tr');if(!tr)return 'notr';var inp=tr.querySelector('input[type=text]');if(!inp)return 'noinput';inp.focus();var d=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value');d.set.call(inp,'" + safe + "');inp.dispatchEvent(new Event('input',{bubbles:true}));inp.dispatchEvent(new Event('change',{bubbles:true}));inp.dispatchEvent(new KeyboardEvent('keyup',{bubbles:true,key:'Enter'}));return inp.value;})();");
			_lastInjected = (r ?? "").Trim('"');
			await Task.Delay(250);
			await Core.ExecuteScriptAsync("(function(){var b=document.querySelector('.slv-login-btn');if(b){b.click();return 'ok';}var bs=Array.from(document.querySelectorAll('button,input[type=button],input[type=submit]'));for(var i=0;i<bs.length;i++){var s=(bs[i].innerText||bs[i].value||'').toLowerCase();if(s.indexOf('sign up')>=0||s.indexOf('submit')>=0){bs[i].click();return 'ok2';}}return 'nf';})();");
		}
		catch
		{
			return false;
		}
		long deadline = Environment.TickCount64 + waitMs;
		while (Environment.TickCount64 < deadline)
		{
			await Task.Delay(700);
			try
			{
				string text = await Core.ExecuteScriptAsync("(function(){return document.body?document.body.innerText:'';})();");
				if (text != null && text.IndexOf("Welcome to Rithmic", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					return true;
				}
			}
			catch
			{
			}
		}
		return false;
	}

	public async Task<string> GetErrorTextAsync()
	{
		try
		{
			return (await Core.ExecuteScriptAsync("(function(){var e=document.querySelector('.slv-error-lbl');return e?e.innerText:'';})();"))?.Trim('"') ?? "";
		}
		catch
		{
			return "";
		}
	}

	public async Task<string> ClickTextAsync(string text)
	{
		string text2 = (text ?? "").Replace("\\", "\\\\").Replace("'", "\\'").ToLowerInvariant();
		try
		{
			return (await Core.ExecuteScriptAsync("(function(){var want='" + text2 + "';var c=Array.from(document.querySelectorAll('button,input[type=button],input[type=submit],a'));for(var i=0;i<c.length;i++){var e=c[i];var box=e.getBoundingClientRect();if(box.width<5||box.height<5)continue;var s=((e.innerText||'')+(e.value?' '+e.value:'')).replace(/\\s+/g,' ').trim().toLowerCase();if(s===want){var o={bubbles:true,cancelable:true,view:window,clientX:box.left+box.width/2,clientY:box.top+box.height/2,button:0};e.dispatchEvent(new MouseEvent('mousedown',o));e.dispatchEvent(new MouseEvent('mouseup',o));e.dispatchEvent(new MouseEvent('click',o));try{e.click();}catch(x){}return 'ok';}}return 'nf';})();"))?.Trim('"') ?? "";
		}
		catch
		{
			return "";
		}
	}

	private async Task<bool> HasButtonAsync(string text)
	{
		string text2 = (text ?? "").Replace("\\", "\\\\").Replace("'", "\\'").ToLowerInvariant();
		try
		{
			string r = (await Core.ExecuteScriptAsync("(function(){var want='" + text2 + "';var c=Array.from(document.querySelectorAll('button,input[type=button],input[type=submit],a'));for(var i=0;i<c.length;i++){var e=c[i];var box=e.getBoundingClientRect();if(box.width<5||box.height<5)continue;var s=((e.innerText||'')+(e.value?' '+e.value:'')).replace(/\\s+/g,' ').trim().toLowerCase();if(s===want)return 'ok';}return 'nf';})();"))?.Trim('"') ?? "";
			return r == "ok";
		}
		catch
		{
			return false;
		}
	}

	private async Task<string> SignStateAsync()
	{
		try
		{
			return (await Core.ExecuteScriptAsync("(function(){var out=[];var c=Array.from(document.querySelectorAll('button,input[type=button],input[type=submit],a'));for(var i=0;i<c.length;i++){var e=c[i];var b=e.getBoundingClientRect();if(b.width<5||b.height<5)continue;var s=((e.innerText||'')+(e.value?' '+e.value:'')).replace(/\\s+/g,' ').trim().toLowerCase();if(s)out.push(s);}var radio=document.querySelectorAll('input[type=radio]').length;return location.href+'|'+radio+'|'+out.join(';');})();"))?.Trim('"') ?? "";
		}
		catch
		{
			return "";
		}
	}

	private async Task<bool> WaitSignStateAsync(Func<string, bool> pred, int timeoutMs, int pollMs = 200)
	{
		long deadline = Environment.TickCount64 + timeoutMs;
		string s = "";
		while (true)
		{
			s = await SignStateAsync();
			if (pred(s))
			{
				return true;
			}
			if (Environment.TickCount64 >= deadline)
			{
				break;
			}
			await Task.Delay(pollMs);
		}
		return false;
	}

	private async Task<bool> WaitBodyAsync(Func<string, bool> pred, int timeoutMs, int pollMs = 250)
	{
		long deadline = Environment.TickCount64 + timeoutMs;
		while (true)
		{
			string t = await BodyTextAsync();
			if (pred(t ?? ""))
			{
				return true;
			}
			if (Environment.TickCount64 >= deadline)
			{
				break;
			}
			await Task.Delay(pollMs);
		}
		return false;
	}

	public async Task<AgreementResult> SignAgreementsAsync()
	{
		AgreementResult result = new AgreementResult();
		AgreementResult agreementResult = result;
		agreementResult.Next = await ClickTextAsync("Next");
		// 等下一页出现 "I Agree"（原来是死等 5.5 秒）
		await WaitSignStateAsync((string s) => s.IndexOf("|i agree;", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf(";i agree;", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf(";i agree|", StringComparison.OrdinalIgnoreCase) >= 0, 9000);
		await Task.Delay(200);
		for (int i = 0; i < 8; i++)
		{
			if (!(await HasButtonAsync("I Agree")))
			{
				break;
			}
			string before = await SignStateAsync();
			if (await ClickTextAsync("I Agree") != "ok")
			{
				break;
			}
			result.Agrees++;
			_log("  已签署第 " + result.Agrees + " 份协议");
			// 等页面离开当前状态（换下一份协议或进入自证页），原来是死等 5 秒
			long deadline = Environment.TickCount64 + 8000;
			while (Environment.TickCount64 < deadline)
			{
				await Task.Delay(200);
				string after = await SignStateAsync();
				if (after != before)
				{
					break;
				}
			}
			if ((await CurrentUrlAsync()).IndexOf("agreement=3", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				break;
			}
		}
		// 等自证页 radio 出现再勾（原来固定等 2 秒）
		await WaitSignStateAsync((string s) => s.IndexOf("|1|", StringComparison.Ordinal) >= 0 || s.IndexOf("|2|", StringComparison.Ordinal) >= 0 || s.IndexOf("submit", StringComparison.OrdinalIgnoreCase) >= 0, 5000);
		result.SelfCert = (await Core.ExecuteScriptAsync("(function(){var rs=document.querySelectorAll('input[type=radio]');for(var i=0;i<rs.length;i++){var l=(rs[i].labels&&rs[i].labels.length)?rs[i].labels[0].innerText:(rs[i].parentElement?rs[i].parentElement.innerText:'');if(/non-?professional/i.test(l)){rs[i].click();rs[i].checked=true;rs[i].dispatchEvent(new Event('change',{bubbles:true}));return 'ok';}}return 'nf';})();"))?.Trim('"') == "ok";
		await WaitSignStateAsync((string s) => s.IndexOf("submit", StringComparison.OrdinalIgnoreCase) >= 0, 2500);
		await Task.Delay(250);
		agreementResult = result;
		agreementResult.Submit = await ClickTextAsync("Submit");
		// 等提交结果出现（原来是死等 8 秒）
		await WaitBodyAsync((string t) => t.IndexOf("Agreed on", StringComparison.OrdinalIgnoreCase) >= 0 || t.IndexOf("Self-certified on", StringComparison.OrdinalIgnoreCase) >= 0 || t.IndexOf("An email has been sent", StringComparison.OrdinalIgnoreCase) >= 0, 12000);
		await Task.Delay(400);
		string text = await BodyTextAsync();
		result.Agreed = text.IndexOf("Agreed on", StringComparison.OrdinalIgnoreCase) >= 0;
		result.Certified = text.IndexOf("Self-certified on", StringComparison.OrdinalIgnoreCase) >= 0;
		result.MailSent = text.IndexOf("An email has been sent", StringComparison.OrdinalIgnoreCase) >= 0;
		return result;
	}

	public async Task<string> CurrentUrlAsync()
	{
		try
		{
			return (await Core.ExecuteScriptAsync("location.href"))?.Trim('"') ?? "";
		}
		catch
		{
			return "";
		}
	}

	public async Task<string> BodyTextAsync()
	{
		try
		{
			return (await Core.ExecuteScriptAsync("(function(){return document.body?document.body.innerText:'';})();"))?.Trim('"') ?? "";
		}
		catch
		{
			return "";
		}
	}

	public async Task<ActivationResult> ActivateAsync(string link)
	{
		ActivationResult res = new ActivationResult();
		if (string.IsNullOrEmpty(link))
		{
			return res;
		}
		try
		{
			Core.Navigate(link);
		}
		catch
		{
			return res;
		}
		await Task.Delay(9000);
		for (int i = 0; i < 12; i++)
		{
			string text = await BodyTextAsync();
			if (text.IndexOf("has been activated", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				res.Activated = true;
				res.Note = "已激活";
				return res;
			}
			if (text.IndexOf("has already been activated", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				res.Activated = true;
				res.Note = "此前已激活";
				return res;
			}
			if (text.IndexOf("Activation failed", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				res.Note = "激活失败";
				return res;
			}
			await Task.Delay(1500);
		}
		res.Note = "未识别到激活结果";
		return res;
	}

	public async Task<bool> DetectAlreadyRegisteredAsync()
	{
		return (await BodyTextAsync()).IndexOf("already exists in our system", StringComparison.OrdinalIgnoreCase) >= 0;
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
		}
	}
}
