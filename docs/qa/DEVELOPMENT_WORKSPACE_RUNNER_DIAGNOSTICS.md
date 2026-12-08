# .NET Runner 并发预算与有界诊断

2026-11-10，修复提交 **ddc832df2e171a5ec3913d888a43b72e5f0d2c8e** 已完成标准 dev 覆盖部署和真实身份验收。准确 [CI 42792356973](https://github.com/leng125172-code/whale-deck/actions/runs/42792356973) 的 12 路全部成功；六组件实际来源、Agent/MaintenanceHost 运行进程及六个已安装宿主模块均核对。原失败任务、报告、审计和旧未提交源码合并预览保持；不计完整主任务或 master 完成。

处理器断言及本页验收记录已随 ac93987d 提交推送，其准确 [CI 42797100929](https://github.com/leng125172-code/whale-deck/actions/runs/42797100929) 同样 12/12 成功；该提交不包含新的产品逻辑部署。

## 已定位的故障路径

原 OCI 隔离只挂载 /proc、/dev、私有 /tmp 与 /work，不暴露宿主 cgroup 文件系统。实际固定 .NET SDK 10.0.402 在 CPU 1000 毫核、内存 2048 MiB、128 PID 限制下，Environment.ProcessorCount 返回 **32**。多进程的编译、测试平台和 CLR 会创建超过该预算适合数量的线程。

在与正式启动器相同的 systemd 属性、委派子组、能力边界及 OCI 限制下，首轮四次全新构建成功；故意制造的编译错误实际退出 1 并提取 CS0103；随后独立测试实际退出 1，内核 pids.events:max=1。这次失败及原件全部保留。

继续使用同一 SHA 锁定的公开验收源码、固定 SDK 和相同预算作对照。原配置三次全新 dotnet test 全部退出 1：分别记录 testhost 启动 Win32Exception (11)/Resource temporarily unavailable、Out of memory、Failed to create CoreCLR, HRESULT: 0x8007000E。前两次采到 PID 上限事件，采样内未发现 OOM/oom_kill，内存峰值约 304–333 MB。第三次未采到 PID 上限事件，因此不将它单独认定为内核 PID 拒绝；短任务末尾计数可能在采样间隔内消失。

仅向 .NET 进程环境增加 DOTNET_PROCESSOR_COUNT=1 后，三次全新测试均通过 **2/2、零跳过**，采到的 PID 上限/OOM 计数均为零；独立程序实测处理器数从 **32 变为 1**。生产配置现按批准 CPU 毫核预算向上取整生成该值，最小为 1；不扩大 PID、CPU、内存、网络或磁盘权限。Node 不注入该变量。环境提示用于避免运行时过度创建线程，内核配额仍是强制限制。

这定位并修复了可重复的 .NET 运行资源故障路径。此前真实构建 c0e64639-3b0a-45d0-be32-44d69d95ee91 没有保存输出，不能追溯证明该次退出 1 必然由同一原因引起；原记录保持失败，不改写历史。

## 诊断内容及边界

Runner 在内存中扫描最多 1 MiB 输出，持续排空后续输出以防管道堵塞，只保留最多 32 个固定格式错误码、固定枚举的故障类别、总字节数，以及该次固定 workload cgroup 的 PID/内存/CPU 数值。错误码和文本类别显式标为不可信摘要，不参与授权或任务成功判定。任意输出文本、路径、环境值、凭据和源码不进入产品诊断文件或服务日志。

diagnostics.json 为原运行私有目录中的 root 0600 文件，绑定原运行 ID 和完整请求摘要。它在执行资源清理、权威终态回执落盘后尝试写入；磁盘配额或其他文件写入故障不能把已经完成的任务改成宿主失败。诊断缺失或不完整表示不可用；资源数值只是采样期间观测到的最大值，缺失数据不作零。暂未新增 UI/API 下载诊断功能，不将 root 私有侧文件冒充用户报告完整功能。

公开固定夹具的隔离对照另外保留最多 64 KiB 原始输出，仅用于上述可复现取证，不是产品对任意用户输出的日志策略。候选原件：deploy/artifacts/development-runner-diagnostics-candidate-20261110-3d78d52a/，包括首轮真实失败、controlled/result.json、各轮配置与结果、公开夹具日志和原始/修正后的测试记录。

## 隔离验证

- Runner **16/16** 单元与真实子进程测试通过：3 MiB 输出排空、1 MiB 扫描上限、拆分错误码、32 码上限、真实超时杀停回收、原范围清理、私密文件权限/请求绑定、禁止覆盖及写入配额故障。
- 隔离配置 **3/3** 通过，包括真实私有挂载验证和不同 CPU 预算的处理器提示；Node 环境不变。
- 同款正式隔离内真实 runc 超时返回 TimedOut，容器状态目录为空、workload cgroup 已删除；未以 Python 子进程夹具替代该项验证。
- 上述固定 SDK 原配置与修正配置的真实 runc 对照通过，故障原件保留；不冒充签名 Agent、实际用户和标准部署验收。

## 标准部署与真实身份验收

标准入口 whaledeck-platform-maintenance update 的发布单元已实际结束，Result=success、ExecMainStatus=0，发布校验和 host validate 均退出 0；没有将启动过程中的默认成功值当作完成。账本 current=ddc832df、previous=4ad7669a、pending 为空。11 个核心健康，8 个数据库平台容器身份与私密配置、存储布局和已授权 sudoers 指纹保持。维护入口 98 次约 2 秒间隔采样全部 HTTP 200，其中 93 次 updating、5 次 healthy；这只是采样证据，不作零中断承诺。

真实 Authentik 管理员经 BFF 和已部署 Vue 登记 **bcaaa266-c9bb-46fc-83bc-1189cb5e82ad**，分配 8 GiB 硬配额，上传源码并显式确认发布。固定 Node 24.15.0 与 .NET SDK 10.0.402 在批准的 1 CPU/2048 MiB/128 PID 隔离内运行：

| 任务 | 原运行 ID | 实际结果 |
| --- | --- | --- |
| Node 测试 | 7baa2f20-1fc4-4af5-801c-745f76644e95 | 2/2，零跳过 |
| .NET 独立构建 | df6334f5-ec06-425e-9680-eed8fb15ab56 | exit 0；不算测试通过 |
| .NET 独立测试 | 9c602123-b590-41e3-8532-fa9b69d14f54 | 2/2，零跳过；源码内直接断言 Environment.ProcessorCount=1 |
| 恢复后新 Node 测试 | d2834714-546a-43cb-b449-6f46fada6d53 | 2/2，零跳过 |

JSON/Markdown 报告下载及响应摘要匹配，320px 暗色页面已实际查看且无横向溢出。新空间完成 Active1→Stopped2→Active3；两旧空间由当前管理员管理，按实际版本 3→4→5 推进，原所有者身份没有被冒用。停用时新运行和导入被拒绝，原请求可只读重放；普通用户资源边界、CSRF/Origin、正常退出及两个临时账号删除均通过。

4 个新运行的 diagnostics.json 均为 root 0600 的唯一普通文件，绑定原 runId 和完整请求摘要，扫描/码数有界且未保存任意文本。两次 .NET 运行分别取得 26/16 次资源采样和 292/498 字节输出计数；采到的 PID max、OOM、oom_kill 均为零。缺失采样仍不解释为零；CPU 节流存在且强制配额未放宽。

独立复核保留 3 个旧空间的物理树、inode、配额及原任务/导入，10 份原报告完整行摘要、8,309 条原审计完整行摘要保持；任务事件表只比较事件数量，不声称其内容逐行核验。新旧共 14 个运行均终态、报告阶段 Complete、无租约；新运行 bundle、原始测试工件和 workload cgroup 已收尾。空间及预算继续保留，等待受支持的产品退役，未用手工删除或 SQL 删除代替。

首轮证据复核脚本在汇总时因 runId 重复关键字而 TypeError，原脚本和失败记录保留；仅将展示字段改为 workspaceRunId，原诊断绑定检查不变，重跑通过。候选故障、首次无输出构建及一次 gh 观察超时证据均保留，不改写为成功。

私有证据：deploy/artifacts/development-runner-diagnostics-release-ddc832df-20261110/ 与 deploy/artifacts/development-installed-runtime-6216613214974cb09dde89bf24cc55e9/。前者包含准确 CI、标准发布 journal、维护采样、前后物理/数据库摘要、实际诊断和 accepted-final.json；后者保留真实 UI/API 验收脚本、源码归档、报告及截图。

两目录分别封存 41/32 个文件；SHA256-MANIFEST.json 的 SHA-256 分别为 64831c575ff06fd5b7851332032a2e38c966336d0655725ebee5b6e86861d0ab 和 9146231c230d8019acaea1884c337502a747bdc0e1868d1f446c66ddd2f4d739。旧候选证据未改动。

## 剩余边界

尚无用户 UI/API 诊断下载，不能将私密侧文件算作完整 P3-17。空间退役、HDD 留存及预算释放尚待实现；NVMe /dataNvme/DevSpace 的 120 GB 与 HDD /data/DevSpace 的 300 GB 强制限制保持。完整 59 项、ST272、PET6 及 16 个供应商/Live2D 子门槛继续按原目标执行，17 项移出任务不恢复、不计完成。


## 签名诊断摘要进入报告

2026-12-08，候选 `79f445b8` 的 Agent 1.87 在签名终态回执中携带采集摘要。Worker 绑定原运行及回执后持久化，沿用报告授权、撤权、审计和 JSON/Markdown 下载。旧运行留用原报告格式。诊断不可用时明确显示，缺失的资源采样留为未知。扫描最多 1 MiB，固定代码最多 32 个。来自工作负载输出的代码与短语标作线索，资源最大值来自该运行的 cgroup 采样。

| 真实签名来宾场景 | 收到输出字节 | 扫描字节 | cgroup 采样 | 结果 |
| --- | ---: | ---: | ---: | --- |
| .NET 构建成功 | 292 | 292 | 20 | 正常完成 |
| .NET 编译失败 | 3,562,044 | 1,048,576 | 18 | `CS1029`，扫描达上限 |
| Node 测试成功 | 0 | 0 | 4 | 正常完成，仍有资源数据 |
| Node 测试执行中取消 | 未知 | 未知 | 未知 | 取消后读回相同回执 |

来宾使用实际 Agent、Unix Socket、systemd、runc 和固定运行时。四个回执由另一个进程从关机后的隔离磁盘读回，核对资源字段、测试工件与输出边界。报告从未携带夹具输出中的私人标记。首轮编译成功，但代理的错误码正则因转义错误拒收失败构建的回执，原始日志与私有回执保留。修正后四个场景复验通过。

隔离 PostgreSQL 与实际 HTTP 流程通过 141 个阶段标记，核对诊断摘要的 JSON/Markdown、缺失观测、授权与撤权。Chrome 三个报告用例、6,283 项 .NET 单测、25 项宿主测试通过。主机标准打包的两个组件均指向 `79f445b8`，707 份文件摘要核对通过。验收脚本已兼容附带覆盖率的报告工件列表。

16 份私有证据位于 `deploy/artifacts/development-workspace-diagnostics-79f445b8.ILhepmcj`，清单 SHA256 为 `de5bcfab144b2802affb6e69da40bb1b00460db854ad659b38d4559aab146d45`。继续准确提交的 CI、工作站更新、安装态报告和 HTTPS IDE、文件行号及调用栈等诊断证据。

### 工作站实装诊断摘要

`79f445b8` 的同提交 CI 13 项全部通过。标准维护入口触发实际更新单元，观察到运行并正常退出，维护状态恢复 `healthy`。六个组件的来源一致，HTTP 返回匹配来源，11 个核心容器健康。8 个数据库平台依赖实例、已有数据核验、监听和私有配置边界保持。620 个观测样本无连接错误或超过 3 秒的响应，含 20 个维护期间的 HTTP 503。提交发布的临时管理员已清理。 [同提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47906440601)

7 份私有事实证据位于 `deploy/artifacts/development-workspace-diagnostics-release-79f445b8.JvWoOKFz`，清单 SHA256 为 `d3309deced2b663fbd37006cf0ba6c19043166bc5c8935a46164e6de24e8c96e`。

真实 Authentik 管理员通过浏览器在工作站分配独立 NVMe 工作空间，上传两个 .NET 测试项目与固定离线依赖后，通过产品运行入口执行正例和预置失败例。

| 实装运行 | TRX 结果 | 两份 Cobertura 行覆盖 | 两份分支覆盖 | 输出字节 | cgroup 采样 |
| --- | --- | --- | --- | --- | --- |
| 正例 | 2 通过，0 失败 | 4/4、3/4 | 1/2、1/2 | 1,289 | 80 |
| 预置失败 | 1 通过，1 失败 | 4/4、3/4 | 1/2、1/2 | 1,625 | 40 |

两次执行都验证网页报告及 JSON/Markdown 下载摘要。首次执行匹配已发布指纹，首轮测试放入的预置失败标记在第二次执行时使指纹不同。普通用户读取两份报告均返回 HTTP 403。空间经产品停用确认成功，两名临时验收用户均已清理。该验收使用现有 HTTP/IP 入口。

28 份私有证据位于 `deploy/artifacts/workspace-installed-dotnet-79f445b8.CHIyhoMV`，清单 SHA256 为 `ffd3b3e1b8c2d6b350c2b96b7c37c1dbf293cab4bb8b682b786fadb2907c601c`。

## 编译诊断文件与坐标

2026-12-08，`aa5da96b` 的 Agent 1.88 将编译错误的位置加入签名 .NET 执行回执。来自工作负载输出的位置是诊断线索。报告最多携带八个通过检查的位置，每个位置仅含工作树相对文件名、行、列和错误码。宿主排除受保护路径、凭据格式、符号链接、跨挂载路径和未经验证的文件。普通文本与宿主绝对路径不写入报告。

实际签名 KVM 使用 Agent、systemd、runc 和固定 .NET SDK 编译 14,000 行 `#error`。输出共 3,562,044 字节，扫描上限 1,048,576 字节，最终回执包含 `Invalid.cs` 第 1 至 8 行、第 8 列的 `CS1029`，并标明候选截断。成功 .NET 构建、零输出 Node 运行与在途取消一并复验。来宾关机后从 ext4 独立读回四个终态回执。

真实 PostgreSQL 与产品 HTTP 验证 142 个阶段标记，包含位置的授权报告下载与撤权。Chrome 三项报告用例、6,284 项 .NET 单测和 26 项宿主测试通过。标准宿主发布包的 Agent 与 MaintenanceHost 内置来源均为 `aa5da96bba4a01be0000ec545617927d29a1be84`，707 份文件校验通过。继续该提交的同源 CI、工作站安装态位置与异常栈验收。

13 份私有证据位于 `deploy/artifacts/development-workspace-diagnostic-locations-aa5da96b.g1GB7KX0`，清单 SHA256 为 `6814925ff671c5891d8a69a82965c87764428c650cdd9087d7c4e18927cd3e80`。

### 编译位置版的工作站更新

`aa5da96b` 的同提交 CI 13 项通过。工作站标准维护单元实际运行并正常退出，六个组件与 HTTP 回传来源均匹配，11 个核心容器健康，8 个数据库平台依赖实例和维护边界保持。600 个维护采样无连接错误及超过 3 秒的响应，其中 20 个样本为维护期间的 HTTP 503。 [同提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47910981580)

首轮安装态编译验收在注册阶段被容量检查拒绝。API 日志记录 `WORKSPACE_REGISTRATION_CAPACITY`，只读总量核对确认 8,000 毫核登记预算已满。两个临时验收身份已清理，保留失败记录。

通过产品流程确认上一个已完成的合成 .NET 验收空间的 HDD 归档。捕获和独立校验的摘要一致后，按该空间和归档 ID 核对退役计划、显式确认退役。只读 PostgreSQL 确认退役账本存在。退役释放 1,000 毫核、2,048 MiB 内存和 4,096 MiB 存储登记预算。两次旧测试的 JSON/Markdown 下载在退役前后字节一致。13 份退役证据位于 `deploy/artifacts/workspace-retirement-diagnostics-fixture.QZN6MF1j`，清单 SHA256 为 `85274ea46d03e3c30e4ea5ef5c00a70efbca99ac646541c4a107f53e2098fa6c`。

用腾出的额度新建独立 QA 空间。真实 Authentik 管理员跑进预置 `.NET` 编译失败，退出码为 1。网页与 JSON/Markdown 显示 `Invalid.cs` 第 1 至 8 行、第 8 列的八处 `CS1029`，带截断标记。两份下载摘要和发布指纹核对通过，普通账号返回 HTTP 403，新空间已停用，两名临时验收用户均已清理。24 份验收和失败证据位于 `deploy/artifacts/workspace-installed-locations-aa5da96b.90vPNlv8`，清单 SHA256 为 `2d1967d6b6bdaad051b0001ac11b98eb40166f0e7bdf22c44418450b3ad834b6`。

7 份部署证据位于 `deploy/artifacts/development-workspace-diagnostic-locations-release-aa5da96b.tZT2GtVE`，清单 SHA256 为 `d5904c5ff880894437580192aa89a3b6817a26f80843adad55c35c82aa2bf13d`。

## .NET 异常栈中的源码位置

`ded5d1cd` 的 Agent 1.89 在签名请求授权后，从工作负载输出保留最多八处经工作树校验的相对文件和行号。报告按观察顺序显示位置并单独标记截断，输出正文、方法名和参数留在采集范围之外。工作树位置继续使用现有报告访问权限。

实际签名 KVM 通过固定 .NET 运行时、工作树和两个测试项目验收。正例 TRX 为 2 通过，回执的栈位置为空。预置失败 TRX 为 1 通过、1 失败，回执返回 `TestTwo/Case.cs:10`。两次都复读同一签名运行并读取、校验及退役 TRX。关机后从来宾磁盘独立读回两个终态回执。首轮正例的实际运行和回执成功，验收脚本把合并覆盖率工件当作单独 TRX 解析而提前停止，已保留失败日志与原回执。调整夹具使用正式多项目 TRX 工件后，两种运行均通过。

真实 PostgreSQL/HTTP 验证 143 个阶段标记，覆盖栈位置的网页报告数据、JSON/Markdown 权限和撤权路径。Chrome 三项报告用例、6,285 项 .NET 单测和 27 项宿主测试通过。Agent 与 MaintenanceHost 的标准发布包同源，707 份文件校验通过。继续此版本的同源 CI 和工作站安装态验收，以及其他运行时与诊断包。

13 份私有证据位于 `deploy/artifacts/development-workspace-stack-frames-ded5d1cd.OxuPmsH7`，清单 SHA256 为 `bc00d395f826818626f4ab97977cd6c3136d0e884ef95d0b625d8e77ec47033f`。

`ded5d1cd` 的后端、原生 PostgreSQL、Valkey、安装和维护 Socket 检查通过。`DevelopmentWorkspaceReportView.vue` 的 Prettier 检查失败，浏览器分片未运行，该提交未安装。`19541b08` 修正模板格式，标准宿主包同源且 707 个文件通过摘要校验，同提交前端预检已成功。 [首次 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47917149028) [修正提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47919081751)

`aa5da96b` 的合成编译验收空间经 HDD 归档捕获和独立校验后退役。退役前后 JSON 与 Markdown 下载字节一致，PostgreSQL 确认退役账本，登记用量回到 7,000 毫核。13 份退役证据位于 `deploy/artifacts/workspace-retirement-compiler-fixture.L39kGlFf`，清单 SHA256 为 `3daefe8a0d97634d87e9fa7aba720da360eee5585be986118c067d72b8d54ed7`。

### 异常栈版的工作站更新

`19541b08` 同提交 CI 的 13 项检查通过。已安装的维护入口完成标准更新并正常退出。六个组件和 HTTP 回传来源一致，11 个核心容器健康。608 个维护期 HTTP 样本中有 20 个维护响应 `503`，连接错误和超过 3 秒的响应均为零。7 份部署证据位于 `deploy/artifacts/development-workspace-stack-release-19541b08.TbGZT9kS`，清单 SHA256 为 `140d47d12fc203c2bb984b73003a28b0da6ed7221dd322a63327013fedba25cc`。[同提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47919081751)

真实 Authentik 管理员在独立合成工作空间运行两个 .NET 测试项目。正例为 2 通过、零失败，异常栈为空。预置失败为 1 通过、1 失败，在网页、JSON 和 Markdown 读回 `TestTwo/Case.cs:10`。两次各有两份 Cobertura，报告下载摘要核对一致。普通用户被拒绝，空间已停用，两名临时 Authentik 用户均已清理。19 份安装态证据位于 `deploy/artifacts/workspace-installed-stack-19541b08.JT5lVVck`，清单 SHA256 为 `e2fc664123cf20a4c4e29ea88661adbdf6719f42f6918bd1afff6867e66d587d`。

## Node.js 异常栈中的源码位置

`269d5881` 的 Agent 1.90 在授权的 Node.js 固定测试命令加入 `spec` 报告器，由宿主沿用有界扫描与工作树校验。CommonJS 位置和 ESM 文件 URL 统一写为相对文件、行、列。路径解码拒绝编码的分隔符，旧版 Agent 继续使用原测试参数。

固定 Node.js 24.15.0 的签名 KVM 实跑后，正例 JUnit 为 2 通过，异常栈为空。预置失败 JUnit 为 2 失败，宿主验证了 `Caller.test.cjs:4:39`、`Caller.test.cjs:10:3`、`示例 case.test.mjs:4:39`、`示例 case.test.mjs:10:3`，并校验了含 1 行的 LCOV。两种运行均验证回执复读、工件摘要和退役。来宾关机后从磁盘独立读回回执。首轮夹具把零次短任务资源采样误判为失败，第二轮只含测试文件，Node.js 实际生成零覆盖记录。补入业务模块并按真实采样语义复验后，两种运行通过。前两轮的原回执和日志保留。

真实 PostgreSQL/HTTP 验证 144 个阶段标记，覆盖报告的 JSON/Markdown 位置、授权与撤权。Chrome 三项报告用例、6,287 项 .NET 单测和 28 项宿主测试通过。两个标准发布包均绑定 `269d5881`，707 份文件摘要核对通过。继续同提交 CI、工作站实装报告、其他运行时及受控诊断包。

17 份私有证据位于 `deploy/artifacts/development-workspace-node-stack-269d5881.4N1bNK3G`，清单 SHA256 为 `33416b3e36c7a5d8f08ce591c4bfac3798cf688b17f1adb03084ee4a02828bbe`。

### Node.js 异常栈版的工作站更新

`269d5881` 的 13 项同提交 CI 全部通过。首次读到 CI 终态时，前端汇总任务的结论仍未返回，发布等待退出。复核同一工作流的 13 项终态后执行标准更新，维护单元正常退出，六个组件与 HTTP 回传来源一致，11 个核心容器健康。维护窗口 632 个样本中有 20 个维护页响应 `503`，连接错误为零。一次 `/health/live` 用时 5.023 秒返回维护页，三秒门槛未通过。[同提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47925816663)

8 份部署证据位于 `deploy/artifacts/development-workspace-node-release-269d5881.qx7ahoD2`，清单 SHA256 为 `0070c5434d4357b3a7bdf021c912c20448bb36f8749274082fa21287b7980f49`。前一版合成 .NET 空间已独立核对 HDD 归档、退役和预算释放，四份报告退役前后摘要一致。首轮在登出阶段失败，随后以新临时管理员从已退役空间复读四份报告并完成双端退出，临时身份均已清理。首轮及复读证据分别封存于 `deploy/artifacts/workspace-retirement-dotnet-stack-fixture.pBdDvDy5` 与 `deploy/artifacts/workspace-retirement-dotnet-stack-fixture.recheck.lTeOpPYW`。

新合成空间使用真实 Authentik 权限复验安装态报告。正例 2 项通过，预置反例为 1 项通过、1 项失败，均包含真实 LCOV。失败报告在网页、JSON 与 Markdown 返回 `logic.cjs:2:25` 和 `示例 case.test.mjs:10:52`，正例的位置列表为空。两类下载摘要一致，普通用户被拒绝，空间已停用，两名临时验收身份均清理。22 份安装态证据位于 `deploy/artifacts/workspace-installed-node-stack-269d5881.TM6W52Ll`，清单 SHA256 为 `14e15b361e3bbb146b844d8c40c57073127212e3a5880c3e14aec3951bfb52db`。

## 受控诊断 ZIP 下载

`6a6c4fa4` 增加运行报告的诊断 ZIP。服务端在同一次工作空间和运行查询中读取两份存档，核对各自 SHA-256，生成包含 `report.json`、`report.md` 和 `manifest.json` 的 ZIP。清单记录文件大小与 SHA-256、空间和运行关联、报告版本、结算时间、保留期限和结构化报告范围。浏览器核验整个 ZIP 的 SHA-256 后保存。重复下载可生成相同字节。下载沿用当前用户、工作空间授权、授权撤销、到期拒绝和审计。

真实 PostgreSQL/HTTP 验收包含 145 个阶段标记。管理员与受委托开发者读回同一 ZIP，独立核对两份报告与单独下载字节一致、清单中文件摘要及整体响应摘要。普通访问、错空间、移组、撤销授权和到期均经过验证。Chrome 三个报告场景覆盖二进制保存、超过单份报告上限的有效 ZIP 和撤权后的下载拒绝。6,287 项 .NET 单测通过，标准宿主包两组件同源且 707 个文件摘要一致。首轮集成构建被两处测试常量数组的 `CA1861` 拒绝，断言改为集合校验后复验通过。

8 份私有证据位于 `deploy/artifacts/development-workspace-diagnostics-bundle-6a6c4fa4.fxBrTTEu`，清单 SHA256 为 `cbc88f116d29c05b53f6246dd5e7215fe6ee84ca24625572f6ae96bed3f6ae33`。继续同提交 CI 与工作站的真实 Authentik ZIP 下载验收。

### 诊断 ZIP 的工作站验收

`6a6c4fa4` 同提交 13 项 CI 和工作站标准更新通过。维护单元正常退出，六个组件与 HTTP 回传来源一致，11 个核心容器健康。672 个维护采样包括 489 个 HTTP 200、163 个预期登录 302、20 个维护页 503，连接错误和超过 3 秒的响应均为零。7 份部署证据位于 `deploy/artifacts/development-workspace-diagnostics-bundle-release-6a6c4fa4.lGLJbM8e`，清单 SHA-256 为 `dccbda5b7f735f146d3f2da83e27b57417fffe4e4b1298fb4b8a7ad37e2ee260`。 [同提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47931413944)

真实 Authentik 管理员从已停用的 Node.js 验收空间下载 7,291 字节的诊断 ZIP。独立打开归档核对空间、运行、文件大小及摘要，JSON 与 Markdown 和原单独下载逐字节一致。浏览器下载摘要与响应及本地计算一致，普通账号被拒绝，两名临时身份清理。9 份安装态证据位于 `deploy/artifacts/workspace-installed-diagnostics-bundle-6a6c4fa4.i1Ulw2M6`，清单 SHA-256 为 `b36d21f3c3c1021b3933c554413a1728115979c4b27ed45d7e8917c7c0f3d4bd`。

## 报告内的空间复现命令

`225643eb` 从入队时的固定运行时、任务和参数生成复现脚本，和原任务 CPU、内存、超时一起写入 JSON、Markdown 和报告页。报告落库时将复现配置与同一运行快照核对。工作空间根目录执行，测试结果进入新建的临时目录。Node.js 脚本保留固定报告器，.NET 脚本保留覆盖率和并行限制参数，并使用原 CPU 预算换算出的处理器数量提示。

在真实 PostgreSQL/HTTP 的 146 个阶段验证中，从已持久化报告读回 Node.js 和 .NET 脚本。将导出字节核对后直接用 `sh` 在固定 Node.js 24.15.0 和 .NET SDK 的离线容器执行。每种语言正例均 2 通过，预置失败均 1 通过、1 失败。Node.js 保留 JUnit 和含 5 行源码的 LCOV，.NET 每次产生两个 TRX 和两个主 Cobertura 工件。首次只读核对错误保留。脚本均已成功执行，复核阶段修正了临时路径的引用、Node.js 夹具行数和 .NET 附件重复副本的计数。

Chrome 三项报告测试验证网页复制与剪贴板字节一致、旧报告显示、授权和下载。首轮浏览器夹具的旧 JSON 期望已更新并复验通过。6,290 项 .NET 单测通过，两个标准宿主包同源，707 份文件校验通过。31 份私有证据位于 `deploy/artifacts/development-workspace-reproduction-225643eb.3WbJhwKq`，清单 SHA256 为 `cc2dd1f0955dd6cddfc0ebf78ab296914640254bbcfc572276999d092ae27ce1`。继续同提交 CI、工作站报告和未完成的报告采集项。

### 复现命令的工作站验收

2026-12-08，`225643eb` 的同提交 CI 共 13 项成功。工作站经平台维护完成标准更新，维护单元正常退出，六个组件及 HTTP 构建信息同源，11 个核心容器健康。真实 Authentik 管理员通过页面执行两次 Node.js 测试并核对 JSON、Markdown、网页复制内容及下载摘要。正例两项通过，反例一项通过、一项失败，LCOV 分支计数分别为 2/3 和 3/3。普通用户下载被拒绝，隔离验收空间停用，两名临时验收账号及维护账号均已移除。 [同提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47936158744)

604 个维护窗口样本包含 438 个 200、146 个预期登录重定向和 20 个维护 503，零连接错误。一次 `/health/live` 在约 5.030 秒后返回维护页，三秒门槛未通过。该时序留作后续维护路由修复的实机对照。19 份私有证据位于 `deploy/artifacts/development-workspace-reproduction-installed-225643eb.kIxx9dag`，清单 SHA-256 为 `cd0ab1991bf21dc88bf3be9c07da9c4053455a452794ec41ceb4c4d6e90e01a0`。

## 报告中的锁定运行时镜像

`4e980ce3` 在 JSON、Markdown 和网页报告中显示入队时冻结的运行时版本和镜像 SHA-256。报告入库时核对导出的环境版本与镜像摘要，并锁定同一运行记录校验完整环境快照。导出保留镜像摘要，镜像仓库地址留在原环境配置中。历史报告仍可读，已保存报告的下载字节保留。

真实 PostgreSQL/HTTP 回归通过 147 个阶段标记，其中 134 个不同。两个运行时的真实持久化报告均与数据库登记的版本和摘要匹配，JSON 与 Markdown 未包含镜像的完整仓库引用。首次集成构建发现断言元组的可空类型不匹配，修正测试后复验通过。Chrome 三场景核对新旧报告、锁定摘要显示、下载和授权。6,290 项 .NET 单测、前端构建及格式检查通过，标准宿主两组件匹配同一提交，707 个文件摘要核对通过。

16 份证据位于 `deploy/artifacts/development-workspace-runtime-pins-4e980ce3.VPgwWtLu`，清单 SHA256 为 `d0b64212755d5686bab0d5fa85ed53666b3180082447de048d5b8d01af96ae07`。已准备安装态浏览器核对，等待前序 dev 候选逐项完成实装验收。

### 运行时镜像报告的工作站验收

2026-12-08，`4e980ce3` 的同提交 CI 13 项成功。工作站经标准更新核对六组件与 HTTP 构建信息同源、11 个核心容器健康。644 个维护样本为 469 个 200、157 个预期登录重定向和 18 个维护 503，零连接错误，零超过三秒。 [同提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47940247449)

真实 Authentik 首次登记遇到 8,000 毫核的 CPU 预留上限，失败请求未创建空间，临时账号已移除。通过产品流程对上一轮已验收的合成空间进行 HDD 归档、独立校验与退役，四份历史报告前后字节一致。重试通过镜像摘要、复现命令、JSON、Markdown、网页、下载摘要和普通账号拒绝。正例两项通过，反例一项通过、一项失败，LCOV 分支分别为 2/3 和 3/3。

本轮合成空间也已完成归档及退役，报告字节核对一致，CPU 预留回到 7,000 毫核。所有临时身份均已清理。37 份私有证据位于 `deploy/artifacts/development-workspace-runtime-pins-installed-4e980ce3.mCOX30nf`，清单 SHA-256 为 `4ffb720635003ffff03f04eb6e458fd07f33616bc9a74a91b26d341ced6d5162`。 [依赖锁文件候选 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47944761786)

## 报告中的依赖锁文件

Agent 1.91 在经签名请求授权后，从运行启动时的工作树清单保留受支持的依赖锁文件相对路径与 SHA-256。每次最多列八个，单路径不超过 128 个 UTF-8 字节，超出数量或路径范围时标记为部分收录。完整扫描且未发现支持的文件时显示空列表。采集沿用工作树的文件检查，无有效启动快照时保留既有未知状态。旧签名请求和旧报告可继续读取。报告落库时复核同一运行的采集选项和宿主回执。

`9685f33e` 的标准宿主两组件同源，含固定 unpack 工具的 708 个文件摘要全部匹配。隔离 KVM 使用真实 Agent 签名、systemd 与 runc 跑固定 Node.js，正例 2 项通过，预置反例准确失败 2 项。分别核对 `backend/packages.lock.json` 与 `前端/pnpm-lock.yaml` 的原始字节摘要、回执复读和工件退役。关机后独立读回两次启动快照、终态回执和工件退役记录，摘要吻合。

真实 PostgreSQL 与 HTTP 回归通过 148 个阶段标记，其中 135 个不同。验证两种运行的 JSON/Markdown 读回、授权及撤权。Chrome 三场景验证相对路径、摘要、部分收录及旧报告。6,291 项 .NET 单测通过；宿主测试 29 项中 19 项通过，10 项需要额外宿主权限的用例跳过，签名 KVM 单独验证本功能的宿主链。24 份私有证据位于 `deploy/artifacts/development-workspace-dependency-locks-9685f33e.qRv7Dqce`，清单 SHA256 为 `10156242d3bd69bee5fef1f83e61fff8e327c1ef39926b92b364c97e97f66b50`。

### 依赖锁报告的工作站验收

2026-12-08，`9685f33e` 同提交 CI 13 项成功，工作站维护更新正常退出。六组件与 HTTP 构建信息同源，11 个核心容器健康。680 个维护样本为 492 个 200、164 个预期登录重定向和 24 个维护 503，零连接错误、零超过三秒。 [同提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47944761786)

真实 Authentik 管理员导入合成 Node.js 工程并运行正反例，正例 2 项通过，反例 1 项通过、1 项失败。网页、结构化 JSON 和 Markdown 均核对 `backend/packages.lock.json` 与 `前端/pnpm-lock.yaml` 及两文件的精确摘要。普通用户下载被拒绝，临时身份清理完毕。首次验收从原始 JSON 字节查找中文文件名而中止，读回的结构化文件名和摘要本身正确。断言修正为比对解析后的 JSON 和 Markdown 中的文件名，整轮复验通过。

首次和复验用的两个合成空间分别完成 HDD 归档校验与退役。前后独立下载的报告字节一致，CPU 预留回到 7,000 毫核。42 份私有证据位于 `deploy/artifacts/development-workspace-locks-installed-9685f33e.ZkLWp7Hb`，清单 SHA-256 为 `73400e811991b43b006e7f87d672985df887cbbd4e89593b132d658bca5632c3`。 [维护路由候选 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47948938914)

## 任务资源时间序列

`9d8e5338` 通过 Agent 1.94 协商并签名绑定资源时序选项。采集任务专属 cgroup 的累计 CPU 时间与当前内存，用单调时钟标注经过时间。每次最多保存 64 个点，长任务降低采样密度并保留首尾。浏览器按实际采样时间绘图，用相邻 CPU 计数的差值计算区间平均毫核。JSON 与 Markdown 保留原始点，资源不可用时标明缺少时序数据。旧报告使用原结构。

同提交的 Agent 与宿主 helper 在隔离 KVM 中运行真实 pytest。正例 2 项通过，保留 20 个点和约 2.632 秒累计 CPU 增量。反例 1 项通过、1 项失败，保留 19 个点和约 2.399 秒累计 CPU 增量。约 30.486 秒的长任务保留 39 个点并标记降低采样密度。关机后读回三次签名终态、独立诊断文件及工件退役回执，重新核对原始 JUnit、Cobertura 与整包摘要。三次行覆盖为 16/16、分支为 2/2。另一次在 5 秒达到时限，独立读回超时终态和一致的诊断文件，保留 24 个真实采样点，末点为第 4.844 秒。

真实 PostgreSQL 和 HTTP 回归验证 JSON、Markdown 下载及权限，共 153 个阶段标记，其中 140 个不同。生产构建的两个 Chrome 场景验证时序图、采样明细、旧报告和窄屏权限，6,297 项 .NET 单测通过。本地宿主测试 21 项执行通过，另有 10 项依赖宿主权限而跳过。首次标准打包在计算摘要时终止，重跑后两组件同源、708 个文件摘要一致。

使用最大长度的 Unicode 诊断路径、依赖锁摘要及 64 个采样点构造回执，编码后为 20,672 字节，在 32,768 字节上限以内。42 份私有证据位于 `deploy/artifacts/development-workspace-resource-timeline-9d8e5338.4annNxIw`，清单 SHA-256 为 `83a7be4c52ede1aa7df330bdaef47be47438ac0f507e6f7694372187d3bd1367`。同提交 CI、工作站实装及运行期间的实时日志和监测继续。

## 运行中的资源采样

Agent 1.95 使用独立的签名读取接口。只为已有共享预算的任务发布临时快照，每秒至多替换一次，单次最多 64 点。读取校验当前工作空间和运行、请求摘要、cgroup 身份、任务进程存在以及五秒时效。API 在返回采样前复核当前所有者、授权和运行状态。Vue 在当前运行页绘图，取消、选中其他任务或失去访问权限时清除实时数据。终态报告继续使用签名终态回执。

`515e0c8d` 的正式 Agent 和 MaintenanceHost 包共核验 708 项文件摘要。隔离 KVM 运行实际非 root Agent、Unix Socket、固定 systemd helper、runc 和 Python 测试容器。成功和失败的 pytest 各读到 10 个实时点，最末点约在启动后 2.071 与 2.058 秒。不存在的运行被拒绝，结束后读取为空，两份临时快照及暂存文件确认已清除。实测通过案例为 2 通过，失败案例为 1 通过、1 预期失败。关机后从 ext4 独立读回 JUnit 和 Cobertura，两次均覆盖 17/17 行和 2/2 分支。

读取链原先要求工作空间挂载可写。改用只读挂载后，内核的 `Q_GETQUOTA` 在该挂载返回 EROFS。最终固定读取服务保持只读挂载并核对实际项目 ID、继承标志、配额启用和登记证明，启动任务时仍核对完整硬限额。限时子进程清理由现有有界执行器统一处理。前端实图发现两个样本只构成一个 CPU 区间，补上单个有效观测点的圆点并复验。保留早期读取失败、编译和 Node 26 测试环境的复跑记录。

6,298 项 .NET 单测、848 项普通集成测试、真实 PostgreSQL 专项的 154 个阶段标记、1,497 项前端单测和 Chrome 三个用例通过。普通集成套件按条件跳过 7 个原生测试，另行运行的 PostgreSQL 专项执行 1 项通过。浏览器案例复验等待首批采样、任务取消后移除实时数据和读取终态报告。37 份私有证据位于 `deploy/artifacts/development-workspace-live-resources-515e0c8d.ZnCvOZLO`，清单 SHA-256 为 `d66469d0a6a7b3629592e65658009933062d6a049690a71ce69e806c6053387d`，逐文件读回通过。后续工作站实装验证这一版实时端点与实际 Authentik 权限。

## 持久任务进度

运行详情复用任务事件表，展示入队、宿主派发登记、取消和终态。报告持久化和原工件清理分别随各自的事务写入事件。运行详情可通过 `afterEvent` 按序号续读，每次最多返回 32 个事件。事件与运行状态使用同一已提交版本，接口仅返回固定事件类型、序号和时间。报告生成后，页面会继续查询工件收尾状态。退出码来自已持久化的签名终态回执。

`348b45bd` 的真实 PostgreSQL 与 HTTP 测试核对入队重试、读取其他用户的运行被拒绝、撤权后禁止读取及无效游标。Worker 重启后保留原派发与中断顺序。报告写入失败时保留原阶段，恢复后只写一条报告生成事件。工件清理回执丢失后以同一任务重试，原件只清理一次，按报告事件序号续读只返回新清理事件。注入的合成内部事件详情没有出现在响应。

6,298 项 .NET 单测、848 项普通集成测试、真实 PostgreSQL 专项的 155 个阶段标记、1,497 项前端单测和 4 项 Chrome 场景通过。普通集成测试有 7 项依赖原生环境而跳过，单独启动原生 PostgreSQL 的专项实际执行 1 项通过。Chrome 的窄屏验证覆盖报告生成后继续刷新、完整时间线和页面重载。13 份私有证据位于 `deploy/artifacts/workspace-run-activity-348b45bd.QpzP7Smf`，清单 SHA-256 为 `0a696f392437932517636f47611888399a0002f0ce975db3993f27dddd0c94ce`，逐文件读回通过。本轮使用隔离服务验证，工作站实装继续。

## 开发流水线验收

`c968b0ae` 接入工作空间流水线提交、列表、详情和取消。步骤依赖在提交时校验并锁定，Worker 复用同一工作空间的受限任务槽、挂载规则、超时和签名运行机制。入队事务同时创建子运行并写入步骤关联。失败只跳过依赖该步骤的后继，独立步骤仍可执行；取消或当前空间不可用时收尾活动子运行并跳过剩余步骤。

真实 PostgreSQL 和 HTTP 校验循环及缺失依赖、并发同键提交、跨所有者读取、CSRF、Worker 重启后继续、一个失败步骤阻断后继且独立步骤继续、取消前置队列和撤权后将取消送到正在执行的子运行。Runner 状态由受控测试夹具提供。专项同时证明迁移可在空历史上应用，并且存在历史时降级被拒绝。首次集成复验发现测试宿主漏注册身份授权依赖，专项复验发现并发重试时 ORM 无法翻译详情投影。补齐依赖并将筛选移动到投影之前后，专项和完整原生套件通过。失败证据已保留。

后端 6,298 项单测、848 项普通集成测试、真实 PostgreSQL 专项的 156 个阶段标记、前端 1,497 项单测和 4 项 Chrome 场景通过。普通集成测试有 7 项依赖原生环境而跳过，独立起 PostgreSQL 的专项实际执行 1 项通过。Chrome 使用生产构建在 390 像素视口验证表单依赖、提交回执丢失后重试、重载和取消。25 份私有证据位于 `deploy/artifacts/workspace-pipelines-c968b0ae.Z40r8k1X`，清单 SHA-256 为 `c3f41f9178384ac0009374838199ca6c4c020a2999cdbe8fa7a134ff48ca4911`，逐文件复验通过。后续继续并行任务槽、项目级服务依赖、有界日志和工作站实装。

前两批 `a1195451` 与 `70b026c8` 均完成各自提交的全部 13 项 CI。对应工作站验收继续。 [实时资源 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47953983021) · [任务进度 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47955840103)

## 隔离并行流水线验收

`dacec0e0` 增加两个隔离任务槽，默认仍可使用串行流水线。Agent 1.96 把槽号绑定到签名请求和明确的 cgroup 作用域。各槽在工作空间配额内复制核准的源码，使用独立的可写目录。前置依赖控制执行顺序。共用中间文件的任务可继续使用串行模式。

使用固定摘要的标准宿主包在隔离 KVM 中启动非 root Agent，通过 Unix Socket 签名调用 systemd 和 runc。两次均在同一工作空间读到两个活跃任务的签名资源采样。两轮共同核对父 cgroup 的 2 核 CPU、4 GiB 内存、禁用 swap 及 256 进程与线程上限。

| 隔离 KVM 工作负载 | 同时活跃时的采样点 | 取消及兄弟任务 |
| --- | --- | --- |
| Python + Python | 槽 1 与槽 2 各 10 点 | 取消槽 1，槽 2 继续通过 pytest |
| Node.js + Python | 槽 1 有 5 点，槽 2 有 15 点 | 取消槽 2，槽 1 继续通过 Node.js 测试 |

两轮留下的任务都在各自源码副本写入同名文件，成功任务的终态确认运行期间源码有变化。签名读取的 JUnit 各有 1 项通过，并完成原工件退役。原工作目录无测试写入的文件，两个运行目录的 bundle 和实时采样记录均已清理。标准发布包 708 个文件通过清单校验。

真实 PostgreSQL/HTTP 专项验证能力不足时拒绝提交、模式参与幂等绑定、两个步骤可以一起入队、普通任务无法占用同一空间的槽、仍运行的前置步骤保持等待、空闲槽可给已满足依赖的后继，以及取消同时活跃的两个子运行。专项使用受控 Agent 状态。空历史升级以及串行和并行历史的降级保护均已检查。首次测试轮的调度夹具少执行一次观察，修正后通过。窄屏 Chrome 最初尝试点击组件隐藏的输入元素，改为点击可见标签并核对选中状态后通过。两项浏览器验收分别覆盖串行重试和取消、隔离并行提交和两个运行入口。

本轮 6,298 项后端单测、848 项普通集成测试、真实 PostgreSQL 的 157 个阶段标记和 1,497 项前端单测通过。普通集成套件的 7 个环境门槛测试仍按原条件跳过，独立运行的真实 PostgreSQL 专项实际通过 1 项。隔离 KVM 与 PostgreSQL/HTTP 分别验证宿主和调度链。工作站安装态、项目级服务依赖及有界日志继续验收。

28 份私有证据保存在 `deploy/artifacts/workspace-parallel-pipelines-dacec0e0.TEvlLfYA`，校验清单 SHA-256 为 `37d8a80d10b180f82225acedc778383d37db85c56dc33a974346ae13168166bf`。全部文件逐项复验通过。

并行流水线交付提交 `79136a16` 的 13 项 CI 全部通过。[并行流水线 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47962794949)

## 有界实时输出

`32b24d77` 在 Agent 1.97 签名请求启用运行输出采集。Runner 分别读取 stdout、stderr，最多扫描 1 MiB，并保留最近 48 条结构化记录。记录只含序号、相对时间、输出流和核准的阶段、编译码或计数。超长行、超出扫描上限和记录滚动都会标记。实时快照与原运行 ID、签名请求及活动 cgroup 绑定，任务收尾时清除。

隔离 KVM 从标准宿主包运行非 root Agent 和固定镜像 pytest，通过真实 Unix Socket、签名、systemd 和 runc 获取 4 条实时记录。pytest 的测试收集数来自实际运行。夹具分别向 stdout 和 stderr 写入已知构建阶段、编译警告格式以及任意正文，回执保留两路结构化内容，检查未出现注入的正文和源文件路径。实际 pytest 成功退出，终态实时读取为空，临时采样已删除。首次隔离运行的 pytest 输出标题和注入的阶段文本位于同一行，解析器未把它当作独立阶段。夹具补充分隔换行后复验通过，首次结果一并保留。

真实 PostgreSQL/HTTP 验证其它所有者无法读取，在 Agent 已返回数据后撤权仍丢弃资源点与输出，终态停止返回实时记录。Agent 状态由受控夹具提供。Chrome 使用生产构建验证 stdout、stderr 标签、记录顺序、截断提示、取消后保留本页已收快照和刷新后清空。本次仅提供活跃运行的实时输出；终态仍通过持久任务进度和既有诊断报告查看。

6,299 项后端单测、848 项普通集成测试、真实 PostgreSQL 专项的 157 个阶段标记、1,497 项前端单测及 4 项 Chrome 场景通过。普通集成套件按原条件跳过 7 项环境门槛，真实 PostgreSQL 专项单独执行 1 项且通过。标准宿主包 708 个文件通过清单校验。21 份私有证据保存在 `deploy/artifacts/workspace-live-output-32b24d77.Ei74SUPe`，校验清单 SHA-256 为 `d9a833e0a294aa6f81af76582bb5c306c72442571a76c2e43e4ba83099b55dff`。项目级多服务依赖、工作站实装、同提交 CI 和诊断保留继续。

实时输出交付提交 `65913c6a` 的 13 项 CI 全部通过。[实时输出 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47965803969)

## PostgreSQL 测试服务验收

`2dd96c4e` 与 `d747d1ed` 增加可选的 PostgreSQL 18 测试依赖。模板关联固定镜像，登记和每次运行引用相同的环境摘要。Runner 在已核验的工作空间配额和任务 cgroup 内初始化服务，完成 Unix 套接字上的数据库协议就绪检查后才运行构建或测试。任务接收只读绑定的套接字目录与固定的客户端环境变量。

隔离 KVM 使用 Agent 1.98、固定 PostgreSQL 18.6 和 pytest 镜像。在同一工作空间执行两次真实 SQL。每次测试经 Unix 套接字建表、插入数值 17 并读回，确认 TCP 连接失败。两份签名 JUnit 均实际通过 1 项并退役。每次运行之后服务 cgroup 与运行 bundle 已清理。缺少固定镜像的另一个隔离空间返回可重复观察的签名依赖失败，没有工作负载退出码、测试原件和残留 bundle。

首次 KVM 中，PostgreSQL 初始化因沙箱拒绝 `signalfd` 停止。诊断来宾定位后，将相关信号调用加入 PostgreSQL 服务专用规则，标准包复验通过。真实 PostgreSQL/HTTP 套件验证独立的服务镜像摘要变更会使模板摘要变化，原登记仍返回原固定摘要。Chrome 验证模板变更后的重新核对和登记详情显示服务版本。

本轮 6,300 项后端单测、848 项普通集成测试、真实 PostgreSQL 专项的 158 个阶段标记、1,497 项前端单测和 3 项 Chrome 浏览器场景通过。普通集成套件依环境跳过 7 项，独立 PostgreSQL 专项实际通过 1 项。前端首次全并发有 2 项会话测试因超时链失败，限制至 4 个测试进程后全部通过。标准宿主包 708 文件通过校验。

27 份私有证据保存在 `deploy/artifacts/workspace-postgres-dependency-d747d1ed.05Sx3u3n`，清单 SHA-256 为 `68e7d3dda3c94b25cd24054d9b8b8e6ff49e16d7ad32c23bec48b2f260eeedb9`。项目级多服务组合、故障矩阵、同提交 CI 和工作站实装继续。
