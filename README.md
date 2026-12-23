# ZeroToolbox

Windows 桌面工具箱及其授权与自更新底座：保留原 WPF 工具箱的 Classic、ATASX 与 Rithmic 界面，先完成卡密激活、在线有效期校验和更新门槛，再创建业务界面。包含设备解绑/撤销、ECDSA P-256 签名更新与 Windows 启动器事务回滚。服务端按 **Cloudflare Workers Free + D1 Free** 设计，升级包放 GitHub 公共仓库 Releases，不依赖自定义域名、VPS、R2 或付费套餐。

> **当前发行状态（2026-12-23）**：推荐并正式公开的是 **ZeroToolbox 1.4.0 单文件自包含整合版**。客户只需取得一个 `ZeroToolbox-1.4.0-win-x64.exe`，双击即可进入原生授权界面；通过授权后加载保留的 Classic、ATASX 与 Rithmic 原 WPF 业务。.NET 10 Desktop Runtime、托管程序集、ONNX Runtime、WebView2 加载器及原业务嵌入资源均随单文件分发，无需客户机另装 .NET、解压文件夹或携带 `RithmicData`。正式下载、运行实测、签名登记与更新兼容记录见第 9 节。**1.3.1** 至 1.4.0 前的多文件整合包及其启动器保留为历史兼容/回退包，不再是新客户的首选交付形态。授权 API 仍部署在 Cloudflare Workers + D1，支持有限期与永久许可；该轮未改 Worker、D1、Ops 或发卡面板。独立自包含发卡面板 **1.1.0** 继续单独分发，不随客户端自动更新。**永久卡密必须由支持 `permanent` 的客户端激活**；不要把永久卡密发给旧版客户。生产地址为 `https://zero-toolbox-auth.xiaoxiaofei530.workers.dev`，升级清单的签名信任根固定在正式客户端构建中。源码默认仍是占位配置；自己部署时请换成自己的 D1、密钥与仓库。
>
> **1.3.0 已撤回，请使用 1.3.1。** 首次整合发行 1.3.0 在实机验收中发现激活卡密输入框仍为普通文本框，输入时明文可见；该版本已从推荐清单撤回，公开发布记录与附件不覆盖。1.3.1 将输入控件替换为原生 `PasswordBox`，始终以圆点遮蔽，不复刻、不记录输入内容。若设备仍运行 1.3.0，请启动或安装 1.3.1；管理员仍应遵循一卡一设备的发放规则，不将曾暴露的卡密继续分发。

完整的公开、设备端和管理端接口、字段限制、错误语义、签名规范及发布命令见 [API 参考](docs/API.md)。

## 1. 组成与边界

| 模块 | 位置 | 作用 |
| --- | --- | --- |
| Windows 主程序与业务界面 | `client/ZeroToolbox.Toolbox` | 1.4.0 的单文件自包含 WPF 整合入口（1.3.1 引入）；保留原 Classic / ATASX / Rithmic 业务界面，外层为蓝白激活门、更新窗口与在线心跳门禁 |
| 核心库 | `client/ZeroToolbox.Core` | API 客户端、DPAPI 凭据、许可证状态、清单验签、下载校验、事务安装 |
| 启动器与旧壳 | `client/ZeroToolbox.Launcher`、`client/ZeroToolbox.App` | 启动器负责首次自举、恢复中断事务与启动新整合版；`App` 是保留的 1.2.0 WinForms 授权壳源码，不再作为 1.3.1 发行程序的界面 |
| 授权服务 | `server/worker` | TypeScript Worker；`/api/activate`、`/api/check`、`/api/update` 与管理接口 |
| 运营工具 | `ops/ZeroToolbox.Ops` | 生成密钥、签名清单、注册版本、生成卡密、查询/解绑/撤销 |
| 管理员发卡面板 | `ops/ZeroToolbox.IssuerPanel` | 独立 WPF 入口；只生成新卡密并原子交付一次性明文 CSV，不保存历史 |
| 发布脚本 | `ops/scripts` | 构建 Windows 包、生成校验值、登记签名版本；可选 GitHub 发布 |

1.4.0 的发行入口是整合了授权、更新和原工具箱业务的单文件桌面程序，不再只启动一个激活窗口，也不需要客户自行拼装旁边的 DLL。它不包含 Web 管理后台、支付/自动发卡、离线宽限或绕过 Windows 原生依赖的“绝对防破解”。仓库内发布的整合是受保护的发行入口；用户原有的独立旧成品不是受管更新版本，管理员应引导他们改用整合版并停止分发旧独立入口。

## 2. 安全模型

- **卡密只存派生值**：卡密为 128-bit 随机数，服务端 D1 只保存 `HMAC-SHA256(CARD_HASH_PEPPER, 卡密)`；明文只在生成响应中出现一次，由 Ops 写入交付 CSV。交付后应把 CSV 放进加密存储并在发卡后删除。
- **设备令牌只存派生值**：激活返回随机设备令牌，服务端只保存 `HMAC-SHA256(TOKEN_HASH_PEPPER, 令牌)`。Windows 客户端用当前用户 DPAPI 加密令牌；元数据中不保存明文令牌。
- **有限期以服务器 UTC 为准，永久显式标记**：有限卡密首次成功激活写 `activated_at/expires_at`，以后校验只读该到期时间，解绑换机**不重置到期时间**。永久卡密存储 `is_permanent=1`，激活、解绑重绑和校验均保持 `expires_at:null`、`permanent:true`，不依赖遥远年份或本机时钟。两类卡密都可被管理员撤销且撤销不可恢复；重复用已绑定卡密激活返回 `already_bound`。
- **管理接口隔离**：所有 `/api/admin/*` 需 `Authorization: Bearer <ADMIN_TOKEN>`；管理令牌和 pepper 至少 32 随机字节，放本机密码管理器或 Cloudflare secrets，不写进源码、截图或 Git。
- **更新不可伪造**：发布清单用离线 ECDSA P-256 私钥签名；客户端与 Worker 两端验签。主客户端只信任构建时注入的公钥，不信任服务器临时换钥。清单签名绑定 version、URL、大小、SHA-256、最低版本、强制标记等全部字段。
- **下载失败即拒绝**：只允许 HTTPS 与批准的 GitHub Releases 前缀；校验实际大小与 SHA-256；中断/不匹配的临时包删除。ZIP 解压有路径穿越与体积限制。
- **事务更新与自检**：解压到新版本目录，运行新程序 `--self-test --expected-version`，通过后才切换 `current.json`；失败移除候选并保持旧版本。启动器会恢复上次未完成的切换。
- **更新门槛先于业务**：当 `current < min_version` 或发布清单 `mandatory=true` 时，1.3.1 整合入口在启动器校验凭据和更新信息之后只显示强制更新窗口，不创建原业务窗体；普通关闭被阻止，安装仍要验签、核对包大小/摘要、候选自检并事务切换。可选更新可稍后处理，不打断已授权业务。旧独立程序不在这层本地门禁内，若需停止某个外部旧版本的发行，应停用/撤回相应发布版本并仅分发新整合包。
- **运行期在线门禁**：整合入口启动时用 DPAPI 设备令牌向正式 `/api/check` 在线确认许可证，再确认更新。进入业务后按默认 30 秒间隔继续在线校验；收到撤销、到期或解绑等拒绝后立即关闭业务并返回激活窗口。短暂网络故障记录为延迟校验，不把已确认的本地令牌误删；应用退出后没有离线宽限。许可证到期或撤销由服务端决定，本地没有修改有效期的设置。
- **可以防御的成本边界**：它阻止共享卡密、手改本地到期时间、伪造升级包；不是硬件不可克隆。拥有管理员权限且能复制同一 Windows 用户 DPAPI 上下文与安装 ID 的攻击者仍可复制令牌；客户端为 .NET 程序，也可被熟练逆向。要提高成本可再加 Authenticode 代码签名、混淆、服务端关键功能与商业风控。

## 3. 本地验证（不消耗云资源）

前置：开发机为 Windows 10/11 x64、.NET 10 SDK、Node.js 22+ 和 npm。客户机运行正式 **1.4.0 单文件**不需要另装 .NET；它与下面用于本地联调的历史框架依赖多文件构建不同。历史 1.2.0／1.3.1 多文件包仍需要 .NET 10 Desktop Runtime。仓库根目录为 `ZeroToolbox`，脚本兼容 Windows PowerShell 5.1 与 PowerShell 7。

```powershell
# 1) 安装 Worker 依赖。已有 package-lock.json，用 npm ci 可复现。
cd server\worker
npm ci
Copy-Item .dev.vars.example .dev.vars
# 编辑 .dev.vars，把示例值换成随机 ADMIN_TOKEN / PEPPER 和你的公钥。

# 2) 本地 D1 建表并按文件名顺序应用全部迁移。删除 .wrangler\state 后也要重新执行。
node_modules\.bin\wrangler.cmd d1 migrations apply zero-toolbox-db --local

# 3) 启动本地 Worker（另开终端保持运行）
node_modules\.bin\wrangler.cmd dev --local --ip 127.0.0.1 --port 8787
```

另一终端，从 `ZeroToolbox` 目录构建并运行客户端自测（79 项）：

```powershell
dotnet run --project client\ZeroToolbox.Tests\ZeroToolbox.Tests.csproj -c Release
```

自测覆盖 semver、ECDSA 验签/篡改、DPAPI、下载摘要、自检切换、回滚、路径穿越，以及有限/永久许可的客户端解析、撤销拒绝、状态清理和兼容边界。它们是离线/隔离临时目录测试，不连接生产资源。Worker 用 `npm run check` 做 TypeScript 类型检查；接口行为另由本地 Wrangler/D1 和真实客户端联调验证。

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
dotnet run --project ops\ZeroToolbox.Ops\ZeroToolbox.Ops.csproj -- generate-cards --api http://127.0.0.1:8787 --admin-token-file ..\.secrets\admin-token.txt --count 1 --permanent --out ..\.secrets\cards-permanent.csv
dotnet run --project ops\ZeroToolbox.Ops\ZeroToolbox.Ops.csproj -- list-licenses --api http://127.0.0.1:8787 --admin-token-file ..\.secrets\admin-token.txt
```

`--permanent` 与 `--duration-days` 互斥；永久卡密不需要伪造天数。两种交付 CSV 都沿用 `id,card_code,duration_seconds` 三列表头，有限行第三列为整数秒，永久行写 UTF-8 文本 `永久`。管理端用显式布尔列识别永久，不通过解析这一文本列判断授权状态。

历史整合入口本地联调包运行示例（用 `build-release.ps1 -Version 1.3.1 -AllowLoopbackDevelopment` 构建，固定连接 `http://127.0.0.1:8787`，不能作为公网发行物；正式包默认连接生产 API）。1.4.0 的本地单文件可用同样开关加 `-SingleFile` 构建；正式发行只能连接 HTTPS 生产地址：

```powershell
Expand-Archive dist\releases\1.3.1\ZeroToolbox-1.3.1-win-x64.zip -DestinationPath C:\Temp\ZeroToolbox-demo
C:\Temp\ZeroToolbox-demo\ZeroToolbox.exe --cli activate --api http://127.0.0.1:8787 --data-dir C:\Temp\ZeroToolbox-data
```

卡密可用 `$env:ZEROTOOLBOX_CARD` 传给 `--cli activate`，避免落进 PowerShell 历史。GUI 双击 `ZeroToolbox.exe` 使用构建时注入的 API 地址；`--data-dir` 可隔离测试状态，默认路径为 `%LocalAppData%\ZeroToolbox`。整合入口支持 `activate`、`check`、`update-check`、`update-apply` 无界面 CLI，输出 JSON，失败退出码非 0；`--heartbeat-seconds` 仅用于隔离测试调整在线校验间隔。只从已核验的目录启动程序，`--api` 等诊断参数不会改变签名的来源信任根。

### 一级包为什么会自举

这是 **1.3.1 及更早的历史多文件布局**：公网 ZIP 是一个合并包，`ZeroToolbox.Launcher.exe` 与 `ZeroToolbox.exe` 及依赖位于同一层。第一次运行启动器时没有 `current.json`，启动器读取自身版本，把同目录的已发布文件复制到 `channels\win-x64\versions\<版本>`，再写 `current.json` 与健康标记并启动。之后更新只走事务目录，不在原解压目录原地覆盖。直接双击 app 也能运行，但只有经启动器自举或安装到受管目录后才能使用 `--cli update-apply`。

**1.4.0 单文件**不再需要旁边的 `ZeroToolbox.Launcher.exe`。直接运行唯一的正式 EXE 时，若尚无受管安装，它把自身复制到 `%LOCALAPPDATA%\ZeroToolbox\channels\win-x64\versions\<版本>\ZeroToolbox.exe`，再在该位置重启并完成受管自举；随后由 Core 的同一事务更新器下载、验签、下载校验、安装与切换。.NET 单文件宿主的原生解压由运行时自动缓存到当前用户临时目录，不是客户需要管理的产品依赖。旧的 `1.2.0` WinForms 壳或 `1.3.1` 多文件客户端仍可按原事务路径升级到这个单文件版本；它们各自的受管目录与启动器不被新产品原地覆盖。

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
3. 对远端库执行所有待应用迁移：`wrangler d1 migrations apply zero-toolbox-db --remote`。全新库会依次应用 `0001_init.sql` 和 `0002_perpetual_licenses.sql`；已有 1.1.1 的库只会补上永久许可字段。不要绕过迁移记录直接重复执行旧 SQL 来替代升级。
4. 生成并保管密钥：私钥只留本机受控备份；公钥可公开。至少生成 32 字节随机值的 `ADMIN_TOKEN`、`CARD_HASH_PEPPER`、`TOKEN_HASH_PEPPER`，分别设置：
   `wrangler secret put ADMIN_TOKEN`、`wrangler secret put CARD_HASH_PEPPER`、`wrangler secret put TOKEN_HASH_PEPPER`、`wrangler secret put RELEASE_PUBLIC_KEY_SPKI_B64`。
   将 `wrangler.jsonc` 的 `vars.RELEASE_URL_PREFIX` 改成真实 `https://github.com/OWNER/REPO/releases/download/`；`RELEASE_PLATFORM` 保持 `win-x64`。若把 URL 前缀设为 secret，则同时删掉示例 vars，避免混淆。
5. 在 `server/worker` 执行 `npm run check` 及 `npm run deploy`。Wrangler 返回的 `https://zero-toolbox-auth.<你的子域>.workers.dev` 才是 API 地址；检查 `GET /api/health` 返回 `ok:true`。免费额度、CPU 时间、D1 读写和休眠策略随 Cloudflare 条款变化，上线前以控制台为准。

### 4.2 GitHub 公共仓库 Releases

需要一个公开仓库；私有仓库的 Releases 不能让未登录客户免费下载。以本项目 `ZeroToolbox` 目录作为仓库根目录，把源码推到默认分支，并安装、登录 GitHub CLI（`gh auth login`）。脚本调用可访问的 `gh` 与 `dotnet`；若工具不在 PATH，先把其目录加入 PATH。

正式单文件构建（脚本默认拒绝非 HTTPS，不写死测试地址）：

```powershell
gh auth status
powershell -File ops\scripts\build-release.ps1 -Version 1.4.0 -SingleFile -ApiBaseUrl https://zero-toolbox-auth.<你的子域>.workers.dev -ReleaseRepo OWNER/REPO
powershell -File ops\scripts\publish-release.ps1 -Version 1.4.0 -SingleFile -ApiBaseUrl https://zero-toolbox-auth.<你的子域>.workers.dev -ReleaseRepo OWNER/REPO -PrivateKeyFile ..\.secrets\keys\release-signing-private.pem -AdminTokenFile ..\.secrets\admin-token.txt -TargetCommit <已推送提交SHA> -MinVersion 1.0.0
```

`publish-release.ps1 -SingleFile` 会：构建并自检候选 → 创建 GitHub draft release，上传独立 EXE 与由该 EXE 打包的 ZIP → 发布 → 下载公开附件验证实际大小与 SHA-256 → 调用 `sign-manifest` 和 `register-release.ps1` 将绑定 ZIP 的签名清单登记到 Worker。它拒绝覆盖已有 tag。若 GitHub 下载 CDN 尚在传播，脚本会重试；附件已发布但登记失败时，只重跑 `register-release.ps1`，不要重复上传。省略 `-SingleFile` 仍可生成历史多文件框架依赖布局，供开发或回退兼容，不是 1.4.0 的正式发行附件。

- **1.4.0 正式发行**同时提供 `ZeroToolbox-1.4.0-win-x64.exe`（客户可直接双击或另存后运行）与 `ZeroToolbox-1.4.0-win-x64.zip`（ZIP 内只有同名目录和这一个 EXE，便于校验与转交）。两者是同一份自包含产物，不是两个版本；更新清单签名和客户端下载校验针对 ZIP。
- `build-release.ps1 -AllowLoopbackDevelopment` 仅供本地联调，允许 `http://127.0.0.1:8787`；不要用该开关构建公网发行物。`-SingleFile` 使用 `win-x64`、`--self-contained true`、`PublishSingleFile`、`IncludeNativeLibrariesForSelfExtract` 与单文件压缩，要求发布目录最终只保留 `ZeroToolbox.exe`，并在隔离数据目录中实际通过自检；它不把文件大小是否超过某一阈值作为判定条件。`dist\releases\1.3.1` 及更早版本仍是历史多文件构建，不原地覆盖。
- `sign-manifest`、`verify-envelope`、`hash` 都是独立 Ops 命令。私钥丢失将无法再发布可信升级；请做离线备份。私钥泄漏应立即换钥并发布绑定新公钥的新主版本，旧客户端不能靠服务器临时换钥救回。
- 新版本必须使用更大的语义化版本号。发布前保持 `min_version` 不高于当前旧客户；`-Mandatory` 或提高最低版本会强制升级。撤回版本：Ops `withdraw --version <v> --platform win-x64 --api ... --admin-token-file ...`，已装该版本不会被远程卸载，只是不再被推荐。
- 1.4.0 正式 EXE 不需要客户安装 .NET；原生首次启动会解包到当前用户临时目录，后续复用缓存，因此比同机多文件布局首次冷启动慢一些、重启接近普通整合版。Windows 原生 WebView2 Runtime 是 Edge 的系统组件而非 .NET：ATASX 的内嵌浏览器功能需要它，当前 Windows 10/11 通常已有；若精简系统缺失，应由客户按微软说明安装 Evergreen WebView2 Runtime 后重试该页面。经典窗口不要求先启动浏览器。未购买 Authenticode 代码签名证书，因此首次下载可能出现 SmartScreen 提示。正式销售建议在可信构建机上加代码签名。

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

## 7. 管理员发卡面板 1.1.0

`ops\ZeroToolbox.IssuerPanel` 是按选定方案 3 实现的独立 WPF 桌面入口，仅管理员本人使用，固定调用现有正式 Worker 的 `/api/admin/cards`。它不增加 Worker 接口，不保存数据库或卡密历史，也没有客户注册、充值、版本回滚等无关按钮。

- 管理员凭据只通过文件选择器选路径；面板把路径、数量、有效期和随机暂存输出路径交给独立隐藏 Ops 子进程。面板不读取或显示凭据，不显示卡密、设备令牌或 Ops 原始输出。
- 数量 `1–500`；有效期可点 `7 / 30 / 90 / 365` 天预设、输入自定义整数 `1–36500` 天，或选“永久”。永久与天数互斥，选中永久时不发送天数；手工输入天数会取消固定预设和永久的选中状态。“永久”表示永不过期，但仍绑定设备并可由管理员撤销。
- CSV 必须是完整路径、`.csv` 扩展名、已有且可访问目录下的未占用名称，不能等于管理员凭据文件。同名文件或目录拒绝覆盖；预检失败不发网络请求，修改参数会清除旧的失败或成功态。
- 成功才显示本次数量、有效期、CSV 路径与“打开所在文件夹”。右侧只有等待、生成中、成功、错误四态；对话框、工具栏与活动栏沿用同一套蓝白、暖黄、绿色语义。
- 发卡沿用 Ops 的明文一次性返回语义。卡片明文先写到目标目录的 `.zerotoolbox-*.pending`，返回数量/有效期/路径核对一致且文件非空后，用不覆盖的原子改名放到所选 CSV；永久请求只接受带永久标记的回执，有限请求只接受匹配的整数秒。服务失败清理暂存，冲突时不覆盖原目标。若结果未知或目标被抢占，界面会提示先核实；已成功生成但未交付的卡密不会自动撤销。

运行源码版本（需 .NET 10 SDK）：

```powershell
dotnet run --project ops\ZeroToolbox.IssuerPanel\ZeroToolbox.IssuerPanel.csproj -c Release
```

验证发卡参数、暂存、错误映射、并发不覆盖及真实 Ops 子进程握手/超时：

```powershell
dotnet run --project ops\ZeroToolbox.IssuerPanel.Tests\ZeroToolbox.IssuerPanel.Tests.csproj -c Release
```

测试项目是普通控制台断言套件（无第三方测试框架）；永久选项后的实测结果为 `passed=22 failed=0`，覆盖永久/有限回执隔离、矛盾回执拒绝、原子不覆盖和真实 Ops 进程握手。另用 Release 实机 WPF/UIAutomation 验证了参数联动、错误自动清除、并发禁用控件、本地实际 Worker 进程发卡，以及最终自包含面板向正式 Worker 发放永久卡密。永久卡密需要配套 Worker/D1 迁移和 1.2.0 或更新客户端；旧 Worker 不认识永久请求，旧 1.1.1 客户端会把永久响应中的空到期时间判为无效，不能混用。

重新生成可分发版本：

```powershell
pwsh -File ops\scripts\build-issuer-panel.ps1
```

脚本发布两个 `win-x64`、自包含、单文件（启用压缩，首次启动解包到临时目录）的可执行程序，自动带上 .NET Runtime 的 `LICENSE.txt` 和 `ThirdPartyNotices.txt`，并生成校验文件。输出位于 `dist\issuer-panel\ZeroToolbox-IssuerPanel-1.1.0-win-x64\`；分发包为 `dist\deliverables\ZeroToolbox-IssuerPanel-1.1.0-win-x64.zip`，校验值在旁边的 `.sha256.txt`。用户解压后保留 `ops` 子目录，双击 `ZeroToolbox.IssuerPanel.exe`；面板在标准构建目录仍通过本项目 SDK 的 `dotnet.exe` 启动 Ops DLL，只有完整发布目录才直接启动自带运行时的 `ops\ZeroToolbox.Ops.exe`。发布包未做 Authenticode 代码签名，不应宣称已签名；管理员令牌、生产密钥与客户明文 CSV 均未打入包内。

### 永久许可上线实测（2026-12-22）

- 生产 D1 在导出备份后应用了 `0002_perpetual_licenses.sql`，Worker 新版本部署成功。没有修改已有域名、DNS、Zone 或付费配置。卡密摘要、设备令牌摘要、签名私钥、管理员令牌均未随源码或发卡面板交付。
- 最终自包含面板（包内 SHA-256 `445f3d7fd93a5103f07aa450a8fa510739ed7faa8fdad15240dba93f43af3a7d`）通过真实界面选择“永久”，一次生成 1 张永久卡密，交付 CSV 的 `duration_seconds` 为 `永久`，未产生天数后缀或任何明文预览。界面实测截图见 `dist\deliverables\IssuerPanel-1.1.0-permanent.png` 和 `IssuerPanel-1.1.0-production-success.png`。
- 正式公开发布前使用的 1.2.0 验证构建（ZIP 217567 字节，SHA-256 `c9ca0cf5991ba4dc4ec55618d49ff2200b8cf932abd1a922ac35708089bff2eb`，已被随后正式公开构建取代）嵌入正式 API 与更新公钥。无需覆盖 API 地址即可激活上述卡密：返回 `license.permanent:true`、`expires_at:null`；新进程重启校验仍为 `active`。同一卡密在第二设备激活被拒绝（`already_bound`），未写出设备令牌。
- 通过最终发布包内的自包含 Ops 解绑后，旧设备下一次校验立即返回 `invalid_token` 并清掉本地 DPAPI 令牌。原卡密重新绑定到新设备后，许可证 ID 与首次 `activated_at` 保持不变，`expires_at` 仍为 `null`、`permanent:true`，新进程校验通过。随后管理员撤销，已绑定设备校验立即返回 `license_revoked`、退出码非 0 并清理本地令牌。
- 兼容回归：升级后的 Worker 向公开的旧版正式 1.1.1 客户端发放一张 1 天有限期测试卡，旧客户端激活与新进程校验均成功，仍按固定 UTC 到期；管理员撤销后旧客户端正确拒绝。上述生产永久卡与有限期测试卡均已撤销，测试明文 CSV、DPAPI 状态与临时目录已清理。
- 以上是正式公开发布前的隔离验收记录；该轮使用的生产测试卡密均已撤销，验证构建不是交付物。正式公开包、运行实测及最终下载哈希见下节。

### 正式公开发行 1.2.0（2026-12-22）

- 源码提交 `adaf8efa6256252dbc73377d761ed03223f9117e` 已推送至 `xiaoxiaofei530530/ZeroToolbox` 的 `main`，公开标签与 Release `v1.2.0` 指向该提交。`publish-release.ps1` 从干净中间产物构建并自检，上传、发布、下载 GitHub 公开附件校验后签名登记；登记回执为 `status:active`、`key_id:1bf4db9489efe840`、`min_version:1.0.0`、`mandatory:false`。发布后的 GitHub Release 为 `draft:false`、`prerelease:false`。Worker 和 D1 配置未再次改动。
- 正式主附件 `ZeroToolbox-1.2.0-win-x64.zip` 为 **217562 字节**，SHA-256 `c360fbd6528a2ca7e38ed249293559ad8d48b8308cc336cd11863ee7c4e58908`；独立启动器诊断附件 `ZeroToolbox-Launcher-1.2.0-win-x64.zip` 为 **130180 字节**，SHA-256 `4529f661fdb34d555e265e99c249c56a20106181d9c98ce903b8ba722795514c`。GitHub 资产摘录、本地构建产物与签名清单三者一致。它们是 Windows x64 的 framework-dependent 单文件程序，需要 .NET 10 Desktop Runtime；未做 Authenticode 签名，升级清单另有离线 ECDSA P-256 签名。
- 兼容与升级：从 GitHub 公开下载旧正式 1.1.1 主包（217021 字节，实算 SHA-256 `8f76947bf2657ae975e80bee4c6df1a5d6082b364a7ad801e6821826d241db50`），由启动器自举到受管版本 1.1.1，用新的 1 天有限期测试卡在线激活，到期时间为 `2026-12-23T13:44:12.025Z`。该真实旧客户端执行 `update-check` 返回 `update_available:true`、`verified:true`、`version:1.2.0`；执行 `update-apply` 退出码 0，从公网下载的升级包实算 217562 字节及上述正式 SHA-256，与签名清单一致。受管 `current.json` 与 `healthy.json` 均指向 1.2.0、`previous` 为 1.1.1，两个版本目录保留，`pending.json` 已提交移除。经旧启动器再次选择版本后报告 `version:1.2.0`、`rolled_back:false`；新版的许可证校验仍为 `active`，许可证 ID、`activated_at` 与 `expires_at` 均未变化；再次检查更新得到 `update_available:false`。这验证了旧版到公开新版的签名、下载、安装、切换与许可保留；新增的 Windows 启动恢复单测覆盖异常退出回滚。
- 正式公开的 1.2.0 主包从 GitHub 附件重新下载并先核对 217562 字节和上述 SHA-256，再用独立隔离的数据目录直接激活新永久测试卡（不发 `--api` 覆盖，使用内嵌正式地址）：返回 `license.permanent:true`、`expires_at:null`、`status:active`，首次 `activated_at` 为 `2026-12-22T13:43:39.672Z`。新进程再次 `check` 退出码 0，许可 ID 与激活时间保持，`permanent:true` 且 `expires_at:null`；本地存在 DPAPI 设备令牌，不含明文卡密。同一卡在第二设备激活退出码 1（`already_bound`），未写出设备令牌。
- 正式公开的 1.2.0 还完成了永久许可生命周期实测：通过交付面板内的自包含 Ops 解绑，回执 `changed:true`、`expiry_preserved:true`；原设备 `check` 退出码 1（`invalid_token`）且本地 DPAPI 令牌被清除。同一张卡在全新设备重新激活成功，许可证 ID 和原首次 `activated_at` 不变，仍为 `permanent:true`、`expires_at:null`，新进程校验成功。随后撤销此永久测试许可及升级测试用有限许可，回执均为 `status:revoked`、`changed:true`；正式永久设备与升级后的正式有限设备重新校验均退出码 1（`license_revoked`）并清除本地令牌。
- 发布后的生产管理列表共 9 条许可记录（含本轮新的 1 张永久、1 张 1 天有限期测试卡，以及部署以来所有隔离验收记录），状态**全部为 `revoked`**，未留下可用的生产测试卡；验收明文 CSV、DPAPI 状态和临时解包目录已清理，不随源码、安装包或源码快照交付。最终回归：客户端 **79/79**、发卡面板 **22/22** 通过，Worker `tsc --noEmit` 通过。管理员仍应只为已安装 1.2.0 或更新正式客户端的客户发放永久卡密。

## 8. 整合原 WPF 工具箱（1.3.1）

1.2.0 的 `ZeroToolbox.App` 只是 WinForms 授权壳，不能进入原工具箱业务。1.3.1 将完整原 WPF 工程迁入 `client/ZeroToolbox.Toolbox`，沿用原 `ATAS工具箱` / `AtasToolbox` 标识、窗口图标、原 Classic、ATASX、Rithmic 视图与启动/注册资源，并将目标框架对齐仓库的 `net10.0-windows`，直接引用 `ZeroToolbox.Core`。相对原目录，保留的 44 个业务与资源文件中只有两个 `App` 启动文件为接入门禁而修改；原 `MainWindow`、业务视图与后端 XAML/代码保持原样，没有用空壳替代，也没有改动原 `成品\ATAS工具箱.exe` 或用户其它文件。

`App.OnStartup` 不再直接实例化原 `MainWindow`，而是创建 `Hosting.ToolboxSession`，按以下状态流转：

- **无有效凭据 → 蓝白授权门**：只有一个卡密输入框；使用原生 `PasswordBox` 以圆点始终遮蔽输入，只提交到固定正式 `/api/activate`，成功后清空输入，界面不提供显示明文按钮。支持粘贴、回车、进度与中文错误提示；空卡、无效卡、已绑定、网络错误不会进入业务。不增加服务器地址、测试秒数、绕过或注册入口。
- **已有 DPAPI 凭据 → 启动校验窗**：原业务尚未创建。先调用 Core `LicenseService.CheckAsync` 在线确认；永久/有限及撤销/解绑/过期沿用 Core 判定。被服务拒绝则清除本机无主令牌回授权门；网络或服务暂时不可用时保留凭据与授权状态，提示稍后重试，不把“暂时断网”误报为已激活。
- **授权通过 → 更新门槛**：显式检查 `/api/update` 的签名清单与当前版本；强制或低于 `min_version` 时关闭启动校验窗，仅保留蓝白强制更新窗，不创建原 `MainWindow`。可选更新在同一外观下允许“稍后更新”或立即升级，不阻止工具箱使用。验签失败或更新信息不可确认时不进入业务，可修复网络后重试。
- **更新通过 → 原工具箱**：此时才创建原 `MainWindow` 并交给 WPF 生命周期管理；因此关闭业务窗退出进程，不会残留隐藏的授权壳，也不需要原业务自己处理授权。
- **运行期间持续校验**：进入业务后启动后台在线 `/api/check`（默认每 30 秒，仅隔离测试可调）；串行执行避免重叠。若续检收到撤销、过期、解绑后的 `invalid_token` 等拒绝，立即停止定时器、关闭更新/业务窗、清除本地无主令牌并返回授权门显示对应中文原因。短暂 Http/网络异常只记入本地运行日志并延后重试，不误杀当前会话；程序退出后没有离线宽限。
- **更新安装**：使用 Core 已验证的 `UpdateInstaller.DownloadAsync` / `ApplyAsync`；显示下载、校验、安装、自检、切换阶段和进度，成功后重新进入受管版本。失败保留原版本并显示原因。发布包由启动器校验/切换，不修改或绕过原启动器的签名和回滚规则。

授权与更新窗口放在 `Hosting/AuthorizationWindow.xaml`、`StartupWindow.xaml`、`UpdateWindow.xaml`；纯矢量图标/圆角/淡蓝卡面，延续原工具箱的蓝白语言。`ToolboxOptions`、`ToolboxSession`、`HeadlessCommands` 提供嵌入正式 API、隔离数据目录与可选 `--heartbeat-seconds` 测试参数。`ZeroToolbox.exe --self-test --expected-version <版本> --data-dir <目录>` 供 `UpdateInstaller` 在切换前运行：验证版本、原 WPF 程序集存在、Core 可加载以及安装目录原子写入，不连接网络、不弹 UI、不接触真实用户目录。`--cli activate|check|update-check|update-apply` 保留给运维/自动验收，不出现于桌面上。

构建与验证：

```powershell
# 编译整合入口（需要 .NET 10 SDK）
dotnet build client\ZeroToolbox.Toolbox\ZeroToolbox.Toolbox.csproj -c Release

# 离线核心回归（79 项）与发卡面板回归（22 项）
dotnet run --project client\ZeroToolbox.Tests\ZeroToolbox.Tests.csproj -c Release
dotnet run --project ops\ZeroToolbox.IssuerPanel.Tests\ZeroToolbox.IssuerPanel.Tests.csproj -c Release

# 从仓库根构建 1.4.0 正式单文件自包含包；默认拒绝明文 HTTP
powershell -File ops\scripts\build-release.ps1 -Version 1.4.0 -SingleFile -ApiBaseUrl https://zero-toolbox-auth.xiaoxiaofei530.workers.dev -ReleaseRepo xiaoxiaofei530530/ZeroToolbox
```

原有 C# Core 的 79 项测试继续全通过；整合层另外用隔离 mock Worker、正式测试卡密、真实 DPAPI/受管目录及实机 WPF UIAutomation 验收：空/无效卡错误、永久激活后进入原工具箱、心跳在线撤销立即退出并回授权门、可选更新可稍后、强制更新无关闭/稍后路径且不实例化原业务、签名篡改拒绝并可重试恢复、临时断网不误删凭据。发布前验证记录只使用隔离数据根、模拟账户与可撤销测试卡；不记录或交付令牌/卡密明文。正式发布与线上验证见下节。

### 正式公开发行与线上验证：1.3.1

2026-12-22，正式源码提交 `2add085bf2945c75d9111a8940606ccfe9271e5a` 已推送至 `main`，并据此构建、签名、公开 [GitHub Release v1.3.1](https://github.com/xiaoxiaofei530530/ZeroToolbox/releases/tag/v1.3.1)、登记 Worker 签名发布清单。首次整合发行 `1.3.0` 曾在验收中发现卡密输入明文可见，已于 `2026-12-22T14:40:53.689Z` 撤回；其历史标签与附件不覆盖。`1.3.1` 的激活输入使用原生 `PasswordBox`，UIAutomation 实机确认 `IsPassword=true`、输入后的可访问值长度为零、画面只显示圆点；卡密不写入授权或安装日志，也不落盘保存明文，只在内存中用于本次激活。

| 正式产物（公开下载与 `dist\deliverables` 一致） | 字节数 | SHA-256 |
| --- | ---: | --- |
| `ZeroToolbox-1.3.1-win-x64.zip` | 13,365,217 | `0aaa116be6bfe27363ca3d15cd76eae0c99ba9e0a78a9f97df30d0135687ffef` |
| `ZeroToolbox-Launcher-1.3.1-win-x64.zip` | 130,201 | `2a86a73a0b363d08c953d3ee018e325f53211f3aee4bb5adde3d51b5ddd2a175` |

Worker 登记该发布为 `active`，`key_id=1bf4db9489efe840`、`min_version=1.0.0`、`mandatory=false`。正式 ZIP 是原 WPF 工具箱的整合包（框架依赖，需要 .NET 10 Desktop Runtime），未做 Authenticode 签名；其发行真实性与更新完整性依赖上述 SHA-256、更新清单 ECDSA P-256 签名及客户端内置信任根。

公网产物实测使用隔离数据目录与可撤销测试许可：

- 从公开地址重新下载 `1.3.1` 并核对大小与 SHA-256，由官方 Launcher 自举；向正式程序输入测试卡密后，原生 `PasswordBox` 只显示圆点，激活后实际进入原 Classic `ATAS工具箱` 主窗（完整顶栏、一键启动、日志等原业务），不是空壳。测试截图保存在 `dist\deliverables\ZeroToolbox-1.3.1-masked-activation.png` 与 `ZeroToolbox-1.3.1-integrated-main.png`。
- 使用公开的旧 `1.2.0` 有限测试许可与受管安装根：`1.2.0` 自举、激活后，调用 `update-check` 得到 `verified=true, mandatory=false, version=1.3.1`；`update-apply` 验签、下载、运行候选自检并切换成功，`current/healthy=1.3.1`、保留 `versions\1.2.0` 与 `versions\1.3.1`、无遗留 `pending`。升级后的正式程序 `check` 成功，原许可 ID、激活时间与到期时间不变，随后 `update-check` 返回 `update_available=false, version=null`。应用自身更新须由受管版本（官方 Launcher 自举）执行，直接运行单独解压的旧壳不代替更新器。
- 真实永久许可的正式激活、同卡二设备拒绝、解绑后旧设备凭据失效、新设备重绑保留许可证 ID 与激活时间、管理员撤销后在线校验拒绝并清除 DPAPI 令牌，以及有限期激活/到期/撤销边界均已实测。正式 `1.3.1` 使用生产心跳撤销测试许可后，业务主窗关闭并返回授权门，界面提示许可已被撤销，安装根状态转为 `signed_out` 且令牌文件已移除。心跳间隔测试参数只用于这次可撤销验收，默认正式程序不使用短间隔。
- 本轮生产签发的四张测试许可证（涵盖永久、有限、旧版升级和新版最终验收）均已 `revoked`。最终检查既有记录中其他许可未被操作。所有测试明文、CSV、DPAPI 状态、临时安装根与测试进程均已清理；管理员令牌和发行私钥只在本地受保护位置，不进入 Git、公开包或交付目录。

## 9. 单文件自包含发行（1.4.0）

2026-12-23，[GitHub Release v1.4.0](https://github.com/xiaoxiaofei530530/ZeroToolbox/releases/tag/v1.4.0) 正式公开，源码提交 `b3351bafa5e35e81d96c35036f12401697d2bea2` 指向该构建；Release 为 `draft:false`、`prerelease:false` 且为该仓库最新正式发行。发行脚本用空环境启动正式单文件候选并完成 `--self-test`，上传后从公开地址下载并核对字节数及摘要，再由发行私钥签名，Worker 登记为 `active`、`key_id=1bf4db9489efe840`、`min_version=1.0.0`、`mandatory=false`。清单继续使用 ECDSA P-256／SHA-256，签名字段未改；Worker、D1、Ops、发卡面板未改，既有有限/永久卡密与服务端接口保持兼容。

| 正式产物（`dist\releases\1.4.0`、GitHub Release 与 `dist\deliverables` 一致） | 字节数 | SHA-256 |
| --- | ---: | --- |
| `ZeroToolbox-1.4.0-win-x64.exe` | 82,944,262 | `606bcb268edd0f923d2c99086b3ceebd56c86fb2b293f453f026fdeba25d869d` |
| `ZeroToolbox-1.4.0-win-x64.zip` | 77,131,894 | `851bbd9b82b03b72d2187c18140cf225fc0c43d7c10ac8ba09785e9f9ee33b0e` |

**单文件形态与更新。** 1.4.0 宿主 `ZeroToolbox.Toolbox` 使用 `win-x64` 自包含单文件发布，打包 .NET 10 Desktop Runtime、Core、原生 ONNX Runtime、WebView2Loader 及原业务全部嵌入资源。ZIP 仅封装这一份 EXE，不含 `ZeroToolbox.Launcher.exe`、零散 DLL、PDB、用户数据或 `RithmicData` 目录。直接运行 EXE 且尚无受管目录时，单文件模式把运行中的自身复制到本机 `channels\win-x64\versions\<版本>\ZeroToolbox.exe`，校验落盘长度后从受管目录重新启动。已从受管目录运行时直接继续；以后双击原始下载位置也只路由到当前受管版本，不循环复制。原业务 `MainWindow` 的实例、嵌入资源和后端不因打包方式改变。详细启动、升级与故障排查见 [单文件文档](docs/SINGLE_FILE.md)。

**正式产物实测。** 用正式公开发布的 EXE 在隔离的新数据目录运行，旁边没有 DLL 或 `RithmicData`。测试进程将 `DOTNET_ROOT`／`DOTNET_ROOT_X64` 指向不存在的路径，`DOTNET_MULTILEVEL_LOOKUP=0`，PATH 只留 Windows 系统目录；在这个环境下应用仍能启动自举、进入原业务并在重启后自动授权。宿主系统当时仍装有全局 .NET，未卸载它，也没有在全新虚拟机中复测，因此这项证据证明的是正式 EXE 在隔离环境下不依赖 PATH 中的 `dotnet`、旁边发布文件或仓库工具链，而不是一台物理上从未安装过 .NET 的计算机。原生授权窗的卡密输入是 `PasswordBox`，UIAutomation 的 `IsPassword` 为真、可访问值不泄露输入，屏幕只显示圆点。最终公开 EXE 用生产真实永久测试证激活成功并立即进入实际 Classic `ATAS工具箱` 主窗；正常关闭后由新进程用本机 DPAPI 凭据在线校验直接进入原业务，不需再次输入。管理员撤销该卡后，下一次心跳拒绝使原业务主窗关闭、受管状态转为 `signed_out`、DPAPI 令牌文件删除、界面回到激活门并显示“许可证已被管理员撤销，请联系管理员。”同源代码的正式前候选构建还验证了主界面经典顶栏、ATASX、Rithmic 页切换、解绑回到激活门以及令牌清理；它没有作为正式文件发布。最终复原时只剩唯一正式 EXE，截图保存在 `dist\deliverables\SingleFile-1.4.0-*.png`，均不含卡密或令牌。

**更新与兼容。** 从官方 `1.3.1` 多文件包由旧启动器自举，使用新的真实永久测试证激活；旧受管 1.3.1 的 `update-check` 验签后指向 1.4.0，`update-apply` 从 GitHub 公开附件下载正式 1.4.0，核对实际大小与 SHA-256，候选单文件自检通过后事务切换。当前/健康版本均为 1.4.0，旧 1.3.1 目录保留，许可 ID 与激活日期保持不变。随后用旧解压目录的官方旧启动器重新进入，实际选择并启动新的单文件 1.4.0，自动在线授权进入原业务。内部保留、未公开发行的单文件前驱 `1.3.9` 也执行了同一真实签名下载与事务更新，从单文件旧版成功切到正式 1.4.0 并在新进程自动进入，证明单文件到单文件的自更新路径；`1.3.9` 仅用于测试，不作为交付物。公开的 `1.2.0` 官方包实际用测试永久证激活、在线 check，并看到已签名的 1.4.0 更新清单；其真实网络升级不是本轮已执行的路径（与 1.3.1 一样需要先由旧受管版本执行更新事务），旧包仍保留在历史 Release。所有新发测试证均已撤销，明文 CSV、本机凭据、临时受管目录、测试下载及本轮测试进程均已清理。

**保留关系与运行边界。** GitHub v1.3.1 的框架依赖多文件 ZIP、其独立 Launcher ZIP 和旧 Release 均保留，不覆盖、不撤回；`dist\deliverables` 也保留旧版文件。它们是历史兼容/回退形态，不作为 1.4.0 新客户的默认下载。1.4.0 Release 只有一个自包含 EXE 及同一内容的 ZIP，无独立 Launcher ZIP；旧 Launcher 不装入新 EXE，也不参与新单文件的日常自更新。更新仍需可访问正式的 HTTPS 服务及 GitHub 公开附件；客户端继续在线校验且没有离线宽限。Edge WebView2 Runtime 属 Windows 浏览器组件，无法随 .NET 单文件内嵌 Evergreen 引擎；精简客户机若缺失它，请从 Microsoft 官方安装 Evergreen WebView2 Runtime，经典业务和授权不依赖该浏览器安装。正式 EXE 仍未做 Authenticode 代码签名，发行真实性由公开 SHA-256 和独立 ECDSA 更新签名保证，首次下载可能出现 SmartScreen 提示。
