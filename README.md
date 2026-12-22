# ZeroToolbox

Windows 客户端授权与自更新底座：卡密激活、服务器到期校验、设备解绑/撤销、ECDSA P-256 签名更新、Windows 启动器事务回滚。服务端按 **Cloudflare Workers Free + D1 Free** 设计，升级包放 GitHub 公共仓库 Releases，不依赖自定义域名、VPS、R2 或付费套餐。

> **当前发行状态（2026-12-22）**：授权 API 已部署在 Cloudflare Workers + D1，正式 Windows **1.1.1** 安装包与自更新资产发布在本仓库的公开 Releases。客户端生产地址为 `https://zero-toolbox-auth.xiaoxiaofei530.workers.dev`，升级清单的签名信任根固定在正式客户端构建中。源码默认仍是占位配置；自己部署时请换成自己的 D1、密钥与仓库。

完整的公开、设备端和管理端接口、字段限制、错误语义、签名规范及发布命令见 [API 参考](docs/API.md)。

## 1. 组成与边界

| 模块 | 位置 | 作用 |
| --- | --- | --- |
| Windows 主程序与界面 | `client/ZeroToolbox.App` | WinForms 激活/校验/更新窗口，另有 JSON CLI |
| 核心库 | `client/ZeroToolbox.Core` | API 客户端、DPAPI 凭据、许可证状态、清单验签、下载校验、事务安装 |
| 启动器 | `client/ZeroToolbox.Launcher` | 首次解压包自举；启动正常版本；上次更新中断时回滚 |
| 授权服务 | `server/worker` | TypeScript Worker；`/api/activate`、`/api/check`、`/api/update` 与管理接口 |
| 运营工具 | `ops/ZeroToolbox.Ops` | 生成密钥、签名清单、注册版本、生成卡密、查询/解绑/撤销 |
| 发布脚本 | `ops/scripts` | 构建 Windows 包、生成校验值、登记签名版本；可选 GitHub 发布 |

这是授权底座，不包含具体行业的业务功能、Web 管理后台、支付/自动发卡、离线宽限或绕过 Windows 原生依赖的“绝对防破解”。把业务窗体接到授权成功后即可复用整套卡密与更新链路。

## 2. 安全模型

- **卡密只存派生值**：卡密为 128-bit 随机数，服务端 D1 只保存 `HMAC-SHA256(CARD_HASH_PEPPER, 卡密)`；明文只在生成响应中出现一次，由 Ops 写入交付 CSV。交付后应把 CSV 放进加密存储并在发卡后删除。
- **设备令牌只存派生值**：激活返回随机设备令牌，服务端只保存 `HMAC-SHA256(TOKEN_HASH_PEPPER, 令牌)`。Windows 客户端用当前用户 DPAPI 加密令牌；元数据中不保存明文令牌。
- **到期以服务器 UTC 为准**：首次成功激活写 `activated_at/expires_at`；以后校验只读该到期时间。解绑换机**不重置到期时间**，撤销不可恢复。重复用已绑定卡密激活返回 `already_bound`。
- **管理接口隔离**：所有 `/api/admin/*` 需 `Authorization: Bearer <ADMIN_TOKEN>`；管理令牌和 pepper 至少 32 随机字节，放本机密码管理器或 Cloudflare secrets，不写进源码、截图或 Git。
- **更新不可伪造**：发布清单用离线 ECDSA P-256 私钥签名；客户端与 Worker 两端验签。主客户端只信任构建时注入的公钥，不信任服务器临时换钥。清单签名绑定 version、URL、大小、SHA-256、最低版本、强制标记等全部字段。
- **下载失败即拒绝**：只允许 HTTPS 与批准的 GitHub Releases 前缀；校验实际大小与 SHA-256；中断/不匹配的临时包删除。ZIP 解压有路径穿越与体积限制。
- **事务更新与自检**：解压到新版本目录，运行新程序 `--self-test --expected-version`，通过后才切换 `current.json`；失败移除候选并保持旧版本。启动器会恢复上次未完成的切换。
- **强制更新是服务端信号**：当 `current < min_version` 或发布清单 `mandatory=true` 时 `/api/update` 返回强制标记；界面阻止普通“在线校验”并引导升级。真正业务功能仍应调用统一的授权/版本门禁，不能只靠按钮颜色；如需阻止旧版本继续使用，需停用其版本或撤销对应许可证。
- **可以防御的成本边界**：它阻止共享卡密、手改本地到期时间、伪造升级包；不是硬件不可克隆。拥有管理员权限且能复制同一 Windows 用户 DPAPI 上下文与安装 ID 的攻击者仍可复制令牌；客户端为 .NET 程序，也可被熟练逆向。要提高成本可再加 Authenticode 代码签名、混淆、服务端关键功能与商业风控。

## 3. 本地验证（不消耗云资源）

前置：Windows 10/11 x64、.NET 10 SDK（客户机运行已发布包需要 .NET 10 Desktop Runtime）、Node.js 22+ 和 npm。仓库根目录为 `ZeroToolbox`，脚本兼容 Windows PowerShell 5.1 与 PowerShell 7。

```powershell
# 1) 安装 Worker 依赖。已有 package-lock.json，用 npm ci 可复现。
cd server\worker
npm ci
Copy-Item .dev.vars.example .dev.vars
# 编辑 .dev.vars，把示例值换成随机 ADMIN_TOKEN / PEPPER 和你的公钥。

# 2) 本地 D1 建表。删除 .wrangler\state 后也要重新执行本步。
node_modules\.bin\wrangler.cmd d1 execute zero-toolbox-db --local --file=migrations/0001_init.sql

# 3) 启动本地 Worker（另开终端保持运行）
node_modules\.bin\wrangler.cmd dev --local --ip 127.0.0.1 --port 8787
```

另一终端，从 `ZeroToolbox` 目录构建并运行 C# 自测（45 项）：

```powershell
dotnet run --project client\ZeroToolbox.Tests\ZeroToolbox.Tests.csproj -c Release
```

自测覆盖 semver、ECDSA 验签/篡改、DPAPI、下载摘要、自检切换、回滚、路径穿越等。它们是离线/隔离临时目录测试，不连接生产资源。

### 本地联调操作顺序

以下命令在 PowerShell 中执行；示例假设密钥在上级 `.secrets\keys`，不要把真实目录提交到 Git。

```powershell
# 生成离线签名密钥（已有密钥时命令会拒绝覆盖）
dotnet run --project ops\ZeroToolbox.Ops\ZeroToolbox.Ops.csproj -c Release -- keygen --out-dir ..\.secrets\keys

# 把公钥、卡密/令牌 pepper、管理令牌配置进 server\worker\.dev.vars
# 必需变量：ADMIN_TOKEN CARD_HASH_PEPPER TOKEN_HASH_PEPPER RELEASE_PUBLIC_KEY_SPKI_B64
#           RELEASE_URL_PREFIX RELEASE_PLATFORM
# RELEASE_URL_PREFIX 必须以 / 结尾，例如 https://github.com/OWNER/REPO/releases/download/
# RELEASE_PLATFORM=win-x64。修改 .dev.vars 后重启 wrangler dev。
```

生成卡密、激活与查询由 Ops 完成。`ADMIN_TOKEN` 从文件读，不要放命令行参数：

```powershell
$ops = 'dist\tools\ops\ZeroToolbox.Ops.dll' # register/build 后生成；也可 dotnet run 调同样命令
dotnet run --project ops\ZeroToolbox.Ops\ZeroToolbox.Ops.csproj -- generate-cards --api http://127.0.0.1:8787 --admin-token-file ..\.secrets\admin-token.txt --count 2 --duration-days 30 --out ..\.secrets\cards.csv
dotnet run --project ops\ZeroToolbox.Ops\ZeroToolbox.Ops.csproj -- list-licenses --api http://127.0.0.1:8787 --admin-token-file ..\.secrets\admin-token.txt
```

本地联调包运行示例（用 `build-release.ps1 -AllowLoopbackDevelopment` 构建，固定连接 `http://127.0.0.1:8787`，不能作为公网发行物；正式包默认连接生产 API）：

```powershell
Expand-Archive dist\releases\1.1.1\ZeroToolbox-1.1.1-win-x64.zip -DestinationPath C:\Temp\ZeroToolbox-demo
C:\Temp\ZeroToolbox-demo\ZeroToolbox.exe --cli activate --api http://127.0.0.1:8787 --data-dir C:\Temp\ZeroToolbox-data
```

卡密可用 `$env:ZEROTOOLBOX_CARD` 传给 `--cli activate`，避免落进 PowerShell 历史。GUI 双击 `ZeroToolbox.exe` 使用构建时注入的 API 地址；`--data-dir` 可隔离测试状态，默认路径为 `%LocalAppData%\ZeroToolbox`。CLI 支持 `activate`、`check`、`update-check`、`update-apply`，输出 JSON，失败退出码非 0。

### 一级包为什么会自举

公网 ZIP 是一个合并包：`ZeroToolbox.Launcher.exe` 与 `ZeroToolbox.exe` 及依赖位于同一层。第一次运行启动器时没有 `current.json`，启动器读取自身版本，把同目录的已发布文件复制到 `channels\win-x64\versions\<版本>`，再写 `current.json` 与健康标记并启动。之后更新只走事务目录，不在原解压目录原地覆盖。直接双击 app 也能运行，但只有经启动器自举或安装到受管目录后才能使用 `--cli update-apply`。

本地隔离联调已实际验证：ZIP 解到新目录首次启动输出 `bootstrapped:true`，受管版本通过自检；再次启动 `bootstrapped:false`。旧版本经本地 Worker 得到已验签的候选更新，已完成更新后再次查询得到 `update_available:false`。

### 公网发行实测（2026-12-22，正式 1.1.1）

- 公网 Worker + D1 已实测：卡密激活、重复绑定拒绝、设备令牌校验、到期拒绝、管理员撤销、解绑换机不重置到期、同卡解绑后换机继续使用原到期时间。
- 使用已嵌入正式 API 与下载白名单的 1.0.0 基线包（内部升级测试构建，不在 Releases 分发）做真实旧客户端。启动器自举后向公网激活，再查询更新得到 `update_available:true`、`verified:true`、`version:1.1.1`。
- `--cli update-apply` 从 GitHub Releases 公开附件下载 217021 字节的主包，实算 SHA-256 为 `8f76947bf2657ae975e80bee4c6df1a5d6082b364a7ad801e6821826d241db50`，与签名清单一致；候选自检通过，受管指针提交到 1.1.1，旧的 1.0.0 目录保留。升级后的正式包自检 `SELF_TEST_OK 1.1.1`，许可证在线校验为 `active`，再次检查更新为 `update_available:false`。
- 启动恢复实测：在隔离的受管目录模拟“指针已切到 1.1.1、事务尚未提交”的中断，运行启动器输出 `rolled_back:true`，指针与健康标记都恢复到 1.0.0，待处理标记被删除且写入回滚日志。回滚后的 1.0.0 自检通过、仍能查到 1.1.1；再次执行更新成功，最终恢复到 1.1.1。
- 发布脚本会从干净中间产物构建，并在归档前检查合并包中的 `ZeroToolbox.Core.dll` 确实嵌入本次 API 地址与下载白名单，不含 `REPLACE_ME`；避免启动器版本的同名 Core 覆盖主程序元数据。

## 4. 云端部署（只使用免费资源）

### 4.1 Cloudflare Worker + D1

1. 注册或登录 Cloudflare 免费账号，安装并登录 Wrangler：`npx wrangler login`。不要修改已有域名、DNS、Zone 或绑定自定义域名。
2. 创建 D1：`wrangler d1 create zero-toolbox-db`。把返回的真实 `database_id` 写入 `server/worker/wrangler.jsonc`；本地假 UUID 不能用于远端。
3. 对远端库执行迁移：`wrangler d1 migrations apply zero-toolbox-db --remote`，或 `wrangler d1 execute zero-toolbox-db --remote --file=migrations/0001_init.sql`。
4. 生成并保管密钥：私钥只留本机受控备份；公钥可公开。至少生成 32 字节随机值的 `ADMIN_TOKEN`、`CARD_HASH_PEPPER`、`TOKEN_HASH_PEPPER`，分别设置：
   `wrangler secret put ADMIN_TOKEN`、`wrangler secret put CARD_HASH_PEPPER`、`wrangler secret put TOKEN_HASH_PEPPER`、`wrangler secret put RELEASE_PUBLIC_KEY_SPKI_B64`。
   将 `wrangler.jsonc` 的 `vars.RELEASE_URL_PREFIX` 改成真实 `https://github.com/OWNER/REPO/releases/download/`；`RELEASE_PLATFORM` 保持 `win-x64`。若把 URL 前缀设为 secret，则同时删掉示例 vars，避免混淆。
5. 在 `server/worker` 执行 `npm run check` 及 `npm run deploy`。Wrangler 返回的 `https://zero-toolbox-auth.<你的子域>.workers.dev` 才是 API 地址；检查 `GET /api/health` 返回 `ok:true`。免费额度、CPU 时间、D1 读写和休眠策略随 Cloudflare 条款变化，上线前以控制台为准。

### 4.2 GitHub 公共仓库 Releases

需要一个公开仓库；私有仓库的 Releases 不能让未登录客户免费下载。以本项目 `ZeroToolbox` 目录作为仓库根目录，把源码推到默认分支，并安装、登录 GitHub CLI（`gh auth login`）。脚本调用可访问的 `gh` 与 `dotnet`；若工具不在 PATH，先把其目录加入 PATH。

正式构建（脚本默认拒绝非 HTTPS，不写死测试地址）：

```powershell
gh auth status
powershell -File ops\scripts\build-release.ps1 -Version 1.1.1 -ApiBaseUrl https://zero-toolbox-auth.<你的子域>.workers.dev -ReleaseRepo OWNER/REPO
powershell -File ops\scripts\publish-release.ps1 -Version 1.1.1 -ApiBaseUrl https://zero-toolbox-auth.<你的子域>.workers.dev -ReleaseRepo OWNER/REPO -PrivateKeyFile ..\.secrets\keys\release-signing-private.pem -AdminTokenFile ..\.secrets\admin-token.txt -TargetCommit <已推送提交SHA> -MinVersion 1.0.0
```

`publish-release.ps1` 会：构建并自检候选 → 创建 GitHub draft release 并上传两个 ZIP → 发布 → 下载公开附件验证实际大小与 SHA-256 → 调用 `sign-manifest` 和 `register-release.ps1` 将签名清单登记到 Worker。它拒绝覆盖已有 tag。若 GitHub 下载 CDN 尚在传播，脚本会重试；附件已发布但登记失败时，只重跑 `register-release.ps1`，不要重复上传。

- 正式发行主附件是 `ZeroToolbox-<版本>-win-x64.zip`，合并 app 与 launcher；本次构建也会生成单独 launcher ZIP 供诊断，但发行应让客户下载主附件。
- `build-release.ps1 -AllowLoopbackDevelopment` 仅供本地联调，允许 `http://127.0.0.1:8787`；不要用该开关构建公网发行物。当前 `dist\releases\1.1.1` 是连接生产 API 的正式构建，本地联调包只用于第 3 节的自测流程。
- `sign-manifest`、`verify-envelope`、`hash` 都是独立 Ops 命令。私钥丢失将无法再发布可信升级；请做离线备份。私钥泄漏应立即换钥并发布绑定新公钥的新主版本，旧客户端不能靠服务器临时换钥救回。
- 新版本必须使用更大的语义化版本号。发布前保持 `min_version` 不高于当前旧客户；`-Mandatory` 或提高最低版本会强制升级。撤回版本：Ops `withdraw --version <v> --platform win-x64 --api ... --admin-token-file ...`，已装该版本不会被远程卸载，只是不再被推荐。
- 当前 ZIP 为框架依赖发布，客户需要安装 .NET 10 Desktop Runtime；未购买 Authenticode 代码签名证书，因此首次下载可能出现 SmartScreen 提示。正式销售建议在可信构建机上加代码签名。

### 4.3 运营命令

```powershell
# 签发新版本给已有本地 envelope（或直接用 register-release.ps1 全流程）
dotnet run --project ops\ZeroToolbox.Ops -- hash --file <升级包>
dotnet run --project ops\ZeroToolbox.Ops -- sign-manifest --private-key <private.pem> --version 1.2.0 --min-version 1.0.0 --sha256 <hash> --size <bytes> --url https://github.com/OWNER/REPO/releases/download/v1.2.0/ZeroToolbox-1.2.0-win-x64.zip --out <envelope.json>
dotnet run --project ops\ZeroToolbox.Ops -- verify-envelope --public-key <public.b64> --envelope <envelope.json>
dotnet run --project ops\ZeroToolbox.Ops -- register --api https://...workers.dev --admin-token-file <admin-token.txt> --envelope <envelope.json>
dotnet run --project ops\ZeroToolbox.Ops -- unbind --api https://...workers.dev --admin-token-file <admin-token.txt> --license-id <id>
dotnet run --project ops\ZeroToolbox.Ops -- revoke --api https://...workers.dev --admin-token-file <admin-token.txt> --license-id <id>
dotnet run --project ops\ZeroToolbox.Ops -- withdraw --api https://...workers.dev --admin-token-file <admin-token.txt> --version 1.2.0 --platform win-x64
```

解绑保留原到期时间并让旧设备令牌立刻在下一次在线校验失效；撤销后该许可证不能解绑或重新激活。`list-licenses` 不返回明文卡密或明文设备令牌，因为服务器也不持有它们。丢失明文卡密只能查交付 CSV；丢失设备令牌由管理员解绑后用原卡密重新激活（到期不延长）。

## 5. 故障排查

- **本地注册 HTTP 500**：刚删除 `.wrangler\state` 后没有建表。执行上面的 `wrangler d1 execute ... --local`，重启不是必需的；若仍失败查看 Worker 终端确认绑定的是本地 D1。
- **激活报 `already_bound`**：卡密已首次使用；用管理员 `unbind` 解绑后再用同一卡密，不要重复发新卡。
- **`not_activated` / `invalid_token`**：本机凭据缺失或已被解绑/重置。检查 `--data-dir` 是否指向同一个测试目录；重新激活。
- **更新检查超时或验签失败**：先确认 `/api/health` 与 `/api/check`；再确认 Worker 的公钥与构建客户端注入的公钥一致、`RELEASE_URL_PREFIX` 等于清单 URL 前缀、GitHub 附件公开且可下载。
- **自检成功但界面重启仍显示旧版本**：更新写入的是 `%LocalAppData%\ZeroToolbox`，请关闭旧进程后从受管启动器入口启动；测试时保持 `--data-dir` 一致。
- **私钥、令牌或卡密疑似泄漏**：停止继续发放，轮换对应 pepper/管理令牌并评估成本；签名私钥不能直接在 Worker 侧替换，应换钥发新版。不要把真实密钥或客户卡密贴到工单。

## 6. 目录约定

`dist/`、`bin/`、`obj/`、Worker `node_modules`/`.wrangler`、`.dev.vars` 与证书/密钥/卡密 CSV 已被 `.gitignore` 排除。更详细的命令请运行 `ZeroToolbox.Ops --help`（无参数输出命令列表）或查看 `ops/scripts` 参数定义。
