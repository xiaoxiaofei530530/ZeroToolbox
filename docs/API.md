# 授权与升级 API

正式地址：`https://zero-toolbox-auth.xiaoxiaofei530.workers.dev`

除 `GET /api/health` 外，路由均为 `POST`，请求头为 `Content-Type: application/json`，请求体是 JSON 对象，原始大小上限 64 KiB。时间字段是 UTC ISO-8601；管理端许可证列表中直接取自数据库的毫秒时间戳除外。响应禁止缓存。

设备端接口使用激活时下发的随机令牌：`Authorization: Bearer <设备令牌>`。管理接口使用：`Authorization: Bearer <ADMIN_TOKEN>`。两类令牌不可混用。

错误统一为：

```json
{"ok":false,"error":{"code":"错误代码","message":"说明"},"server_time":"2026-10-30T12:00:00.000Z"}
```

## 1. 公开与设备接口

| 方法与路径 | 鉴权 | 请求参数 | 成功响应 |
|---|---|---|---|
| `GET /api/health` | 无 | 无 | `ok`, `service`, `server_time` |
| `POST /api/activate` | 卡密 | `card_code`：字符串，最长 128，服务端去除首尾空白并转大写；`install_id`：16–96 位，匹配 `^[A-Za-z0-9][A-Za-z0-9_-]{15,95}$`；`app_version`：可选字符串，只保留前 32 位用于审计 | `ok`, `license_id`, `token`, `activated_at`, `expires_at`（有限期为 UTC 字符串，永久许可为 `null`）, `permanent`, `server_time` |
| `POST /api/check` | 设备令牌 | `install_id`（同上）；令牌与设备和安装实例同时绑定 | `ok`, `valid:true`, `license_id`, `activated_at`, `expires_at`（永久许可为 `null`）, `permanent`, `server_time` |
| `POST /api/update` | 设备令牌 | `install_id`（同上）；`current_version`：`major.minor.patch`；`platform`：可选，默认且目前只支持 `win-x64` | 无更新：`ok`, `update_available:false`, `current_version`, `server_time`；有更新：另含 `update_available:true`, `mandatory`, `min_version`, `manifest`, `signature`, `server_time` |

激活只接受未绑定或已解绑且未撤销、未过期的卡密。第一次成功激活才写入 `activated_at`。有限卡密写入 `expires_at = activated_at + duration_seconds × 1000`，使用服务端 UTC 时间；永久卡密写入 `is_permanent=1` 且到期时间始终为 `null`，不依赖系统时间或遥远日期。重复激活已绑定卡密返回 `409 already_bound`；撤销或有限期到期返回 `403`。并发激活由 D1 条件更新保证只有一个请求成功。返回的 `token` 为 256 位随机值的 base64url 文本，仅此次响应出现，数据库只存 `HMAC-SHA256(TOKEN_HASH_PEPPER, token)`。

`check` 依次验证令牌对应记录、状态、`install_id` 和到期时间，并更新 `last_seen_at`；永久许可跳过到期判断，但仍检查设备绑定与撤销状态。有限许可的到期时间缺失或已到达均拒绝。错误码包括 `401 invalid_token`、`403 device_mismatch`、`403 license_revoked`、`403 license_expired`。

`permanent` 是显式布尔值，不能仅凭 `expires_at: null` 判断永久：尚未激活的有限卡密也没有到期时间。旧版 1.1.1 客户端不支持永久响应，因此永久卡密需要 1.2.0 或更新客户端；普通有限卡密的请求、响应与行为保持兼容。

`update` 先执行与 `check` 相同的设备、撤销和到期验证。服务端按语义版本从高到低选择 `status='active'` 的最新发行版；仅当它高于 `current_version` 时返回更新。`mandatory` 实际值是 `release.mandatory || current_version < release.min_version`。`manifest` 与 `signature` 原样来自签名登记记录，由客户端用内置公钥验签；服务端不返回私钥，也不代替客户端验签。

## 2. 管理接口

下列接口全部要求管理员 Bearer 令牌。除 `GET /api/admin/licenses` 外，其余为 `POST` JSON。

| 方法与路径 | 请求参数 | 成功响应及行为 |
|---|---|---|
| `POST /api/admin/cards` | `count`：可选整数，默认 1，范围 1–500；有效期三种互斥写法：`permanent:true`；`duration_days` 整数 1–36500；或仅供受控测试的 `duration_seconds` 整数 1–3153600000。`permanent` 必须为 JSON 布尔值；`permanent:false` 等同于未指定，仍须提供有限时长。不传时长或混用永久与时长返回 `400 invalid_duration`，非法布尔值返回 `400 invalid_permanent` | `201`；`ok`, `cards:[{id,code,duration_seconds,permanent}]`, `duration_seconds`, `permanent`, `policy`, `notice`, `server_time`。永久卡密响应中的 `duration_seconds` 为 `null`、`permanent` 为 `true`；有限卡密 `permanent` 为 `false`、时长为正整数。明文 `code` 只在生成响应出现；数据库保存带 pepper 的 HMAC |
| `GET /api/admin/licenses` | 查询参数 `limit`：正整数，默认 100，最大 500；非正整数回退为 100 | `ok`, `licenses`, `server_time`。每条含 `id`, `duration_seconds`, `is_permanent`, `permanent`, `status`, `bound`, `activated_at`, `expires_at`, `created_at`, `last_seen_at`, `revoked_at`, `unbind_count`；不返回卡密、令牌或摘要 |
| `POST /api/admin/unbind` | `license_id`：必填字符串，最长 64；`install_id`：可选，非空时校验与激活相同的格式，但解绑按 `license_id` 定位 | `ok`, `license_id`, `status`, `changed`, `server_time`。已激活记录变为 `unbound` 并清空绑定和令牌，保留原到期时间（永久卡密保留无到期与永久标记）；返回 `expiry_preserved:true`。从未激活的记录为 `unused`、`changed:false`。已撤销返回 `409 license_revoked` |
| `POST /api/admin/revoke` | `license_id`：必填字符串，最长 64 | `ok`, `license_id`, `status:"revoked"`, `changed`, `server_time`。重复撤销幂等，`changed:false`；不存在返回 `404 license_not_found`。没有恢复接口 |
| `POST /api/admin/releases/register` | `manifest`：见下；`signature`：标准 base64，解码后必须为 64 字节 ECDSA P-256 签名 | `201`；`ok`, `release`（规范化后的清单）, `status:"active"`, `registered_at`。同一平台同一版本只能登记一次，重复或并发冲突为 `409 release_exists` |
| `POST /api/admin/releases/withdraw` | `version`：必填语义版本；`platform`：可选，默认 `win-x64` | `ok`, `version`, `platform`, `status:"withdrawn"`, `withdrawn_at`。仅撤回 active 记录；不存在或已撤回返回 `404 release_not_found_or_withdrawn`。已安装客户端不会被远程卸载，撤回只停止推荐该版本 |

有效期的实现使用独立的 `is_permanent` 数据库列，旧记录默认 `0`。`duration_seconds` 的既有 `NOT NULL CHECK (> 0)` 约束为永久记录保留内部占位值，但永久路径从不读取它计算到期时间，也不把它作为响应或交付 CSV 的有效期。撤销不可恢复，永久卡密同样立即拒绝校验与重绑。管理员列表和 Ops 的交付 CSV 以显式 `permanent`／`is_permanent` 标记为准；CSV 沿用三列表头，永久记录的有效期列写 `永久`。

### 升级清单

`manifest` 必须且只能含以下九个字段：

| 字段 | 类型与限制 |
|---|---|
| `version` | `major.minor.patch` 语义版本，最长 32；不得低于 `min_version` |
| `platform` | 字符串，最长 32；必须等于 Worker 的 `RELEASE_PLATFORM`（`win-x64`） |
| `url` | 最长 1024，无空白；必须以 Worker 的 `RELEASE_URL_PREFIX` 开头，当前为 `https://github.com/xiaoxiaofei530530/ZeroToolbox/releases/download/` |
| `size` | 正整数，单位为字节，最大 8 GiB |
| `sha256` | 64 位十六进制 SHA-256；校验前规范化为小写 |
| `min_version` | 语义版本，最长 32 |
| `mandatory` | JSON 布尔值 |
| `published_at` | 规范 UTC ISO-8601，例如 `2026-12-22T11:33:35.000Z` |
| `key_id` | 16–64 位小写十六进制；必须等于服务端固定公钥的 SHA-256 十六进制前 16 位，当前为 `1bf4db9489efe840` |

签名输入是以下十行以 LF 连接的 UTF-8 字节，末尾无换行：

```text
ZT-MANIFEST-V1
<version>
<platform>
<url>
<size>
<sha256>
<min_version>
<true 或 false>
<published_at>
<key_id>
```

算法为 ECDSA P-256 + SHA-256，签名格式为 IEEE P1363 的 64 字节 `r || s`，请求中以标准 base64 传递。Worker 只持有公钥；离线私钥留在发布机。

## 3. 本地发布命令

部署此版本前，先给远端 D1 应用增量迁移 `0002_perpetual_licenses.sql`，再发布 Worker；新 Worker 依赖新增列。不要为了升级而重建或清空生产库。旧 Worker 会忽略新列，有限许可在升级前后保持兼容。

```powershell
cd server\worker
node_modules\.bin\wrangler.cmd d1 migrations apply zero-toolbox-db --remote
npm run check
npm run deploy
```

在仓库根目录执行发布，示例使用正式版参数：

```powershell
powershell -File ops\scripts\build-release.ps1 -Version 1.2.0 -ApiBaseUrl https://zero-toolbox-auth.xiaoxiaofei530.workers.dev -ReleaseRepo xiaoxiaofei530530/ZeroToolbox
powershell -File ops\scripts\publish-release.ps1 -Version 1.2.0 -ApiBaseUrl https://zero-toolbox-auth.xiaoxiaofei530.workers.dev -ReleaseRepo xiaoxiaofei530530/ZeroToolbox -PrivateKeyFile ..\.secrets\keys\release-signing-private.pem -AdminTokenFile ..\.secrets\prod\admin-token.txt -TargetCommit <已推送提交SHA> -MinVersion 1.1.1
```

`build-release.ps1` 生成正式合并包并验证内嵌生产元数据。`publish-release.ps1` 构建候选、创建 draft Release、上传主包和独立启动器包、确认公开附件可下载且摘要一致，再调用签名与登记接口。登记失败时只重跑登记步骤，不重复上传资产。开发联调使用 `-AllowLoopbackDevelopment` 的包不能作为公网发行物。
