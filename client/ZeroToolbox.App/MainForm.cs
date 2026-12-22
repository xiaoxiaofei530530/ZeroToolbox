using System.Net.Http;
using ZeroToolbox.Core;

namespace ZeroToolbox.App;

public sealed class MainForm : Form
{
    private readonly ApiClient _api;
    private readonly InstallLayout _layout;
    private readonly LocalStore _store;
    private readonly LicenseService _licenses;
    private readonly string _version;
    private readonly Label _status = new();
    private readonly Label _expiry = new();
    private readonly TextBox _card = new();
    private readonly Button _activate = new();
    private readonly Button _verify = new();
    private readonly Button _update = new();
    private readonly ProgressBar _progress = new();
    private bool _authorized;
    private bool _busy;
    private bool _restartPending;

    public MainForm(ApiClient api, InstallLayout layout, LocalStore store, string version)
    {
        _api = api; _layout = layout; _store = store; _version = version;
        _licenses = new LicenseService(api, store);
        Text = $"ZeroToolbox {version}";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(610, 330);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        BackColor = Color.FromArgb(248, 250, 252);

        var title = new Label
        {
            Text = "ZeroToolbox", AutoSize = true, Location = new Point(28, 22),
            Font = new Font("Microsoft YaHei UI", 19f, FontStyle.Bold), ForeColor = Color.FromArgb(15, 23, 42),
        };
        Controls.Add(title);
        var sub = new Label
        {
            Text = $"版本 {version}   ·   卡密激活与在线授权", AutoSize = true,
            Location = new Point(32, 68), ForeColor = Color.FromArgb(71, 85, 105),
        };
        Controls.Add(sub);

        _status.Text = "正在初始化…"; _status.AutoSize = true; _status.Location = new Point(32, 110);
        _status.ForeColor = Color.FromArgb(180, 83, 9); _status.Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
        _expiry.Text = ""; _expiry.AutoSize = true; _expiry.Location = new Point(32, 138); _expiry.ForeColor = Color.FromArgb(71, 85, 105);
        Controls.Add(_status); Controls.Add(_expiry);

        var label = new Label { Text = "卡密", AutoSize = true, Location = new Point(32, 180) };
        _card.Location = new Point(86, 176); _card.Size = new Size(486, 29);
        _card.PlaceholderText = "输入卡密（仅本次提交，不会保存明文）";
        _card.UseSystemPasswordChar = true;
        Controls.Add(label); Controls.Add(_card);

        _activate.Text = "激活"; _activate.Location = new Point(86, 220); _activate.Size = new Size(118, 36);
        _verify.Text = "在线校验"; _verify.Location = new Point(216, 220); _verify.Size = new Size(118, 36);
        _update.Text = "检查更新"; _update.Location = new Point(346, 220); _update.Size = new Size(140, 36);
        _activate.BackColor = Color.FromArgb(37, 99, 235); _activate.ForeColor = Color.White; _activate.FlatStyle = FlatStyle.Flat;
        _activate.FlatAppearance.BorderSize = 0;
        Controls.Add(_activate); Controls.Add(_verify); Controls.Add(_update);
        _activate.Click += async (_, _) => await ActivateAsync();
        _verify.Click += async (_, _) => await StartupValidateAsync();
        _update.Click += async (_, _) => await UpdateAsync();

        _progress.Location = new Point(86, 272); _progress.Size = new Size(400, 8);
        _progress.Style = ProgressBarStyle.Continuous; _progress.Visible = false;
        Controls.Add(_progress);
        var note = new Label
        {
            Text = "启动时由服务器校验许可证；更新包经 ECDSA 签名、大小及 SHA-256 校验，自检失败自动回滚。",
            AutoSize = false, Location = new Point(32, 292), Size = new Size(550, 24),
            Font = new Font("Microsoft YaHei UI", 8.5f), ForeColor = Color.FromArgb(100, 116, 139),
        };
        Controls.Add(note);
        _verify.Enabled = false; _update.Enabled = false; _card.Enabled = false; _activate.Enabled = false;
        Shown += async (_, _) => await InitializeAsync();
    }

    private void SetBusy(bool busy, string? action = null)
    {
        _busy = busy;
        _activate.Enabled = !busy && !_restartPending && !_card.Text.Trim().Equals("", StringComparison.Ordinal) && ValidServerConfigured();
        _verify.Enabled = !busy && !_restartPending && _store.HasToken && ValidServerConfigured();
        _update.Enabled = !busy && !_restartPending && _authorized && ValidServerConfigured();
        _card.Enabled = !busy && !_restartPending;
        if (action is not null) _status.Text = action;
        UseWaitCursor = busy;
    }

    private bool ValidServerConfigured() => !_api.BaseUri.Host.Contains("REPLACE_ME", StringComparison.Ordinal);

    private async Task InitializeAsync()
    {
        _card.TextChanged += (_, _) => SetBusy(_busy);
        if (!ValidServerConfigured())
        {
            SetBusy(false);
            _status.Text = "服务端地址尚未配置";
            return;
        }
        try
        {
            _store.LoadOrCreate();
            if (_store.HasToken) await StartupValidateAsync();
            else { SetBusy(false); _status.Text = "未激活 · 请输入卡密"; _expiry.Text = "设备已识别，等待绑定"; }
        }
        catch (Exception ex)
        {
            SetBusy(false);
            _status.Text = "初始化失败：" + ex.Message;
        }
    }

    private async Task ActivateAsync()
    {
        if (_busy) return;
        var code = _card.Text.Trim();
        if (code.Length == 0) return;
        SetBusy(true, "正在激活…");
        try
        {
            var license = await _licenses.ActivateAsync(code, _version);
            _card.Text = ""; _authorized = true;
            ShowLicense("已激活 · 正在确认版本要求…", license);
            await EvaluateMandatoryAsync();
        }
        catch (Exception ex) { _authorized = false; ShowError(ex, "激活未通过"); }
        finally { SetBusy(false); }
    }

    private async Task StartupValidateAsync()
    {
        if (_busy || _restartPending) return;
        SetBusy(true, "正在向服务器校验许可证…");
        _authorized = false;
        try
        {
            var license = await _licenses.CheckAsync(_version);
            _authorized = true;
            ShowLicense("许可证有效 · 正在确认版本要求…", license);
            await EvaluateMandatoryAsync();
        }
        catch (Exception ex) { _authorized = false; ShowError(ex, "启动校验未通过"); }
        finally { SetBusy(false); }
    }

    private async Task EvaluateMandatoryAsync()
    {
        try
        {
            var update = await CheckForUpdateAsync();
            if (update?.Mandatory == true)
            {
                _status.Text = $"发现强制更新 {update.Manifest.Version} · 请立即升级";
                _status.ForeColor = Color.FromArgb(185, 28, 28);
                _expiry.Text = $"当前版本 {_version} 已低于最低要求 {update.Manifest.MinVersion}";
                _verify.Enabled = false;
                return;
            }
            _status.Text = "许可证有效 · 可正常使用";
            _status.ForeColor = Color.FromArgb(21, 128, 61);
            if (update is not null) _update.Text = $"升级到 {update.Manifest.Version}";
            else _update.Text = "检查更新";
        }
        catch (Exception ex)
        {
            _authorized = false;
            _status.Text = "无法确认强制更新状态：" + Friendly(ex);
            _status.ForeColor = Color.FromArgb(185, 28, 28);
        }
    }

    private void ShowLicense(string prefix, LicenseInfo license)
    {
        _status.ForeColor = Color.FromArgb(21, 128, 61);
        _status.Text = prefix;
        _expiry.Text = license.Permanent
            ? $"许可证 {license.Id[..Math.Min(8, license.Id.Length)]}…  ·  永久有效"
            : $"许可证 {license.Id[..Math.Min(8, license.Id.Length)]}…  ·  到期 {license.ExpiresAt}";
        _verify.Enabled = true;
    }

    private void ShowError(Exception ex, string prefix)
    {
        _status.ForeColor = Color.FromArgb(185, 28, 28);
        _status.Text = prefix + "：" + Friendly(ex);
        _expiry.Text = "未通过校验时更新功能不可用";
        _update.Enabled = false;
    }

    private static string Friendly(Exception ex) => ex switch
    {
        LicenseRejectedException { Code: "not_activated" } => "本机尚未激活",
        LicenseRejectedException { Code: "license_revoked" } => "许可证已被撤销",
        LicenseRejectedException { Code: "license_expired" } => "许可证已到期",
        ApiException { Code: "invalid_token" } => "许可证凭据失效，请重新激活",
        ApiException ax => ax.Message,
        HttpRequestException => "无法连接授权服务器，请检查网络",
        TaskCanceledException => "请求超时",
        _ => ex.Message,
    };

    private async Task UpdateAsync()
    {
        if (_busy || !_authorized) return;
        SetBusy(true, "正在验证更新签名…");
        try
        {
            var update = await CheckForUpdateAsync();
            if (update is null) { _status.Text = "当前已是最新版本"; _status.ForeColor = Color.FromArgb(21, 128, 61); return; }
            if (!update.Mandatory)
            {
                var answer = MessageBox.Show(this, $"发现新版本 {update.Manifest.Version}，是否下载并升级？", "ZeroToolbox 更新",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) { _status.Text = "已暂缓可选更新"; return; }
            }
            _status.Text = "正在下载并校验更新包…"; _progress.Visible = true; _progress.Value = 0;
            var progress = new Progress<long>(n =>
            {
                _progress.Value = (int)Math.Clamp(n * 100 / update.Manifest.Size, 0, 100);
            });
            var archive = await UpdateInstaller.DownloadAsync(_layout, update, progress);
            _status.Text = "更新包校验通过，正在自检新版本…"; _progress.Value = 100;
            var result = await UpdateInstaller.ApplyAsync(_layout, update, archive);
            _restartPending = true; _authorized = false;
            _status.ForeColor = Color.FromArgb(21, 128, 61); _status.Text = $"已安装 {result.Version} · 请关闭并重新启动";
            _expiry.Text = result.Message;
            MessageBox.Show(this, result.Message, "升级完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (UpdateInstallException ex)
        {
            _status.ForeColor = Color.FromArgb(185, 28, 28);
            _status.Text = ex.Message;
            _expiry.Text = ex.RolledBack ? "旧版本保持可用；若已切换，启动器也会自动回滚" : "旧版本未受影响";
        }
        catch (Exception ex) { ShowError(ex, "更新失败"); }
        finally { _progress.Visible = false; SetBusy(false); }
    }

    private Task<VerifiedUpdate?> CheckForUpdateAsync()
    {
        var token = _store.LoadToken() ?? throw new LicenseRejectedException("not_activated", "本机尚未激活。");
        var installId = _store.LoadOrCreate().InstallId;
        return UpdateInstaller.CheckAsync(_api, token, installId, _version, BuildConfig.PinnedUpdatePublicKeySpkiBase64);
    }
}
