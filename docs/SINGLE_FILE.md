# ZeroToolbox 1.4.0 单文件运行与更新

1.4.0 的正式客户端是一个自包含的 Windows x64 GUI 可执行文件 `ZeroToolbox-1.4.0-win-x64.exe`。客户只需取得这一份文件，双击进入原生激活界面；不需要同目录的 DLL、`ZeroToolbox.Launcher.exe`、`RithmicData`、源码、.NET SDK 或单独安装 .NET 运行时。

ZIP 附件 `ZeroToolbox-1.4.0-win-x64.zip` 是同一份 EXE 的归档，只用于完整下载、转交和更新器校验，不是另一套程序。客户不必先解压再寻找依赖。具体字节数及 SHA-256 以仓库根目录 README 的正式发行表为准。

## 1. 包里有什么，运行时用什么

单文件发布使用 `win-x64`、自包含 .NET 10 Desktop Runtime、原生库自解包和单文件压缩。包内包含 WPF/WinForms 宿主、`ZeroToolbox.Core`、ONNX Runtime 的托管和原生组件、WebView2 的托管包装和本机加载器、原 Classic／ATASX 后端资源以及 Rithmic OCR 模型等嵌入资源。发布不再复制旁边的第三方 DLL；.csproj 中原有的嵌入式资源仍按原逻辑读取。

以下三个位置不属于「需要客户准备的文件」：

- **受管应用目录**：正式发行的默认根为 `%LOCALAPPDATA%\ZeroToolbox`。首次双击 EXE 时，程序把这一份正在运行的文件复制到 `channels\win-x64\versions\1.4.0\ZeroToolbox.exe`，从这里重新启动。这个受管副本使签名更新、候选自检、版本切换和恢复逻辑仍能按文件路径工作。原始下载位置的 EXE 可以保留或移走；之后再次运行它仍会回到同一受管安装。临时副本名为 `ZeroToolbox.exe.bootstrap-<guid>.tmp`，写入后校准长度并原子改名，正常结束不留下临时文件。
- **.NET 单文件宿主缓存**：压缩的原生组件在首次运行时由 .NET 宿主自动解到当前用户的临时目录（通常位于 `%TEMP%\.net\ZeroToolbox\` 下按包标识区分的目录），后续复用。是 Microsoft 运行时自行管理的缓存，不要删改活动进程正在使用的文件。它和上面的受管 EXE 是两份不同用途的数据，首次启动因此有一个约 80 MiB 文件的复制及解包开销。
- **系统 WebView2 Runtime**：项目随 EXE 打包的是 WebView2 的托管包装与 `WebView2Loader.dll`，不是完整的 Microsoft Edge 浏览器引擎。Evergreen WebView2 Runtime 是 Windows 独立浏览器组件，无法通过一个自行解包的 .NET 单文件变成离线内置浏览器。当前 Windows 10/11 通常已随 Edge 安装；若 Rithmic 的内嵌浏览器页面提示 Runtime 缺失，请从 Microsoft 官方 WebView2 下载页安装 Evergreen Runtime（客户机在线可用 Bootstrapper；离线可取得 x64 Standalone Installer），完成后重新打开应用。授权和原生经典主界面不要求客户自行准备该组件；缺少所选浏览器引擎时，相关 Rithmic 页面不可用，应按原业务提示处理，不要把此情形当作许可证失败。

ONNX Runtime 在本机解出后由自检实际初始化 OCR 引擎验证，不能只靠文件存在判断。原来的 Rithmic 失败日志位置在打包后不再依赖 `Assembly.Location`（单文件环境下该值不能用作目录），改为使用宿主 `ProcessPath` 所在目录；这不改变业务注册逻辑。

## 2. 双击后的自举

交互启动才执行单文件自举。`--self-test`、`--cli` 是无界面的更新/诊断入口，不复制自身、不更改版本指针。这保证事务更新运行候选 EXE 的自检时能验证真实二进制但不会提前篡改 `current.json`。

自举由 `ZeroToolbox.Core.SingleFileBootstrap.PrepareLaunch` 实现：

1. 每个数据根使用一个本机命名互斥量，串行化并发启动；等待上限 15 秒。先执行既有恢复流程，处理中断事务留下的 `pending`。
2. 第一次运行时没有 `current.json`。程序从 `Environment.ProcessPath` 读取自身，复制到目标版本目录，写 `current.json`、`healthy.json`，记录 `single_file_adopted`，然后启动受管副本并交回原命令行参数。父进程正常退出，受管进程继续显示授权界面。
3. 从受管版本路径运行时不再自举。若它是当前选中的版本，直接继续；若指针选择了另一个仍存在的版本，则启动那个版本。
4. 再次双击原始下载位置的旧/同版本 EXE，只路由到已有受管当前版本，不重复复制。若一个更新的单文件自行运行，它会采用自身为新的当前版本并保留旧版本目录；这是手工更新入口，正常用户更新仍推荐应用签名自更新。
5. 指针缺失而受管程序存在时修复指向；权限、空间或复制失败会显示中文宿主提示并退出，不能继续进入未经确认的安装状态。日志只记录动作、版本和布尔标志，不写凭据或卡密。

自举只把原始 EXE 纳入原有的版本化受管布局；真正的网络更新仍由 `UpdateInstaller` 负责，未引入第二套下载器。

## 3. 授权门槛没有被单文件绕过

自举完毕后仍先经过 `ToolboxSession`：没有本地有效 DPAPI 令牌时，仅显示授权门。卡密输入框是原生 `PasswordBox`，只显示遮蔽圆点，激活成功才创建原 WPF 业务主窗；在激活前不会先构造业务界面再盖一层遮罩。

授权仍由线上服务决定。登录后的运行期心跳收到过期、撤销、解绑、无效令牌等拒绝时，会话立即关闭业务主窗、去掉 DPAPI 令牌、把状态标为退出并返回授权门。网络暂时失败不冒充服务端的撤销。永久许可没有到期时间但有服务端撤销和设备绑定；有限期使用原服务器日期规则。单文件没有硬编码卡密、设备令牌或跳过门禁的分支。

## 4. 签名自更新与旧版升级

1.4.0 没有修改 Worker、D1、API 或签名格式。更新仍是正式 `/api/update` 返回清单，客户端用内置的 ECDSA P-256 信任根验签，再按签名绑定的 HTTPS GitHub 地址下载 ZIP，核对实际长度与 SHA-256。下载失败、摘要不符、路径逃逸、解包超限、候选自检失败都拒绝当前候选并保持原当前版本。

单文件更新仍把 ZIP 当成一个可替换的应用版本：事务下载到 `updates`，校验后安全解压到 `versions\<目标版本>`，启动其中的 `ZeroToolbox.exe --self-test`。自检在 `SINGLE_FILE_DISTRIBUTION` 构建里仍验证版本、授权程序集、全部嵌入资源、可实际初始化的 ONNX OCR 和受管目录写入，且不触发自举，不混入旧的 Launcher 启动链。成功后写 `pending/current/healthy`，清理事务并重启到目标版本目录的 EXE。

正式 1.4.0 的 `SINGLE_FILE_DISTRIBUTION` 重启分支直接启动 `layout.AppExe(installedVersion)`，不重新运行旁边可能残留的旧 `ZeroToolbox.Launcher.exe`。这支持从旧受管多文件安装升级：旧 1.3.1 先完成它已有的事务和重启，新安装的 1.4.0 此后自己掌握重启和版本选择。

兼容关系：

| 发行形态 | 入口与依赖 | 与 1.4.0 的关系 |
| --- | --- | --- |
| 1.2.0 | WinForms 独立授权/更新壳及 launcher，不含原业务 | 历史包保留；实际以测试永久卡激活、check，并观察到已签名的 1.4.0 更新。未把该旧壳的整个网络升级路径列为已实测。 |
| 1.3.1 | WPF 整合版，多文件、框架依赖 .NET 10，官方 Launcher 自举 | 历史包和回退用途保留；实际用真实永久测试证走正式下载、签名检查、`update-apply`、候选自检、事务切换，升级到 1.4.0 后原许可 ID/日期保持。 |
| 1.4.0 | 单文件自包含原生 WPF 整合版 | 当前正式发行；独立 EXE 及单成员 ZIP。没有新的独立 Launcher ZIP。 |

旧 v1.3.1 发布资产及旧启动器不删除、不覆盖、不撤回。它们不是新客户首选的第二份 1.4.0 包。1.4.0 采用新版本号，1.2.0 客户端看到更高版本不会将它视为降级；此前已登记更新的 1.2.0/旧整合版有相同验签信任根，不需要服务端替换密钥。

## 5. 正式发行与验证记录

正式公开在 GitHub `xiaoxiaofei530530/ZeroToolbox` 的 `v1.4.0`，源码提交 `b3351bafa5e35e81d96c35036f12401697d2bea2`；登记清单文件在 `dist\releases\1.4.0\envelope-v1.4.0.json`，只含公开清单与签名，不含私钥。Worker 登记为 `active`，不是强制更新，因而仍留在旧版且授权有效的客户可以自行选择升级；新客户应直接下载 1.4.0。

| 官方资产 | 字节数 | SHA-256 |
| --- | ---: | --- |
| `ZeroToolbox-1.4.0-win-x64.exe` | 82,944,262 | `606bcb268edd0f923d2c99086b3ceebd56c86fb2b293f453f026fdeba25d869d` |
| `ZeroToolbox-1.4.0-win-x64.zip` | 77,131,894 | `851bbd9b82b03b72d2187c18140cf225fc0c43d7c10ac8ba09785e9f9ee33b0e` |

发布后下载的公开 EXE/ZIP、本地发行输出、归档内成员和 `dist\deliverables` 副本按上述摘要一致。公开 Release 的状态、目标提交和两资产可从 GitHub API 查询；Workers 登记记录确认 1.4.0 为 `active`、`key_id=1bf4db9489efe840`、`mandatory=false`。历史版本保留公开标签和附件，受控撤销使用的是版本登记状态，不是删除历史资产。不要私改签好的 Release 资产来「重打」相同版本。

验证范围：Core 单测 95 项、发卡面板 22 项、Worker 类型检查、正式发布自检及生产端到端验收。单文件干净目录实验使用隔离 `--data-dir` 和独立进程环境：清空或指向不存在的 `DOTNET_ROOT`／`DOTNET_ROOT_X64`，关闭多级查找，PATH 只留 Windows 系统目录。正式 EXE 在不依赖旁边的发布文件或 PATH 中的工具链时成功显示原生激活窗、进入 Classic 主界面、正常关闭后由新进程自动在线校验进入，并在心跳撤销后关闭主窗清理令牌回到激活门。宿主系统实际仍安装着全局 .NET，本轮没有卸载它；所以这是隔离运行环境下的独立性实测，不是一台物理上从未安装运行时的全新操作系统验收，也未在可重启虚拟机镜像中复测。Rithmic 页在正式发布前的同源候选构建上已实机验证可初始化并切换；最终公开 EXE 的截图和数据目录来自正式构建。系统仍依赖 Microsoft Edge WebView2 Runtime 完成 Rithmic 浏览器功能，ONNX OCR、授权及 Classic 不受该浏览器缺失影响。

## 6. 故障排查

- **双击没有出现依赖缺失，而是显示无法准备本机运行环境**：检查 `%LOCALAPPDATA%`/所选数据根的写入权限及磁盘空间。首次需要保存约 80 MiB 受管副本，运行时还需要临时目录空间。关闭仍占用文件的旧测试进程后重试。
- **任务管理器出现多个同版本 ZeroToolbox 进程**：正常首次自举有一个短暂父进程和继任受管进程；持续多开或异常退出应检查日志中 `single_file_launch`／`single_file_bootstrap_error`，不要从调试器强行删除活动缓存。
- **提示许可证被撤销、已过期或需重新激活**：这是服务端判定，不是 DLL 或单文件缓存问题。重新激活须由管理员确认卡密状态并发出有效卡；客户端不会在本机伪造有效期或复用被清掉的令牌。
- **Rithmic 初始化提示 WebView2 Runtime 缺失**：只安装微软官方 WebView2 Evergreen Runtime x64 后重启；不要把完整浏览器装进业务资源目录，也不要降级授权客户端。自检会明确写出 `WebView2 Runtime not installed` 备注，但仍验证 .NET、ONNX 和受管存储。
- **首次下载被 SmartScreen 提示**：1.4.0 没有 Authenticode 证书。核对本文件及官方渠道公布的 SHA-256、ZIP 摘要和签名更新登记；不要关闭系统安全功能或向客户发送发卡 CSV、管理员凭据、签名私钥。
