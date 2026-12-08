# Whale Deck 开发空间与开发环境

对应完整目标 P3-13–P3-18。当前实现覆盖空间登记、运行时锁定、预算、签名存储分配，以及 Node/.NET 固定任务和 Python 测试的持久运行、历史分页与取消。报告 Worker 采集 JUnit/TRX、持久化脱敏 JSON/Markdown 后退役原件。Vue 已提供上述工作流的操作与报告查看下载。Agent 1.85 起可自动采集 Cobertura 与 LCOV，报告展示已测行和分支。Agent 1.86 起采集运行启动时的工作树指纹与结束观测。Agent 1.92 支持固定 pytest 任务，已通过隔离签名 KVM，继续工作站运行时登记与真实身份验收。[完整目标](GOAL_P0_P5.md) · [Vue 验证](qa/DEVELOPMENT_WORKSPACE_VUE.md) · [报告委派验证](qa/DEVELOPMENT_WORKSPACE_REPORT_GRANTS.md)

2026-10-21修订：六项开发空间需求完整保留，按[单工作站实用版](SCOPE_SINGLE_WORKSTATION.md)实施。不依赖tenant/node/套餐/VM；保留资源上限、空间所有者和显式开发授权。以下“配额”仅指主机安全预算，不是商业订阅。

## 1. 产品范围

开发空间是代码调试、远程开发测试的隔离工作区，不是生产网站或应用。一个空间可以同时包含多种语言、SDK、调试适配器、前后端服务与独立测试数据库。用户可通过 Git 或上传导入源码，在浏览器/本地 IDE 编辑、构建、测试、调试和访问私有预览；平台自动保存运行证据，输出可用的报告。

- 开发空间：资源所有者、源码工作区、环境版本、运行历史、预览/会话、配额与存储策略的集合。
- 开发环境：可重复的环境模板，声明多个 runtime 的版本、锁定镜像、扩展、任务、依赖服务、资源上限；一个空间可切换环境版本，而不是一个语言一个空间。
- 调试报告：由实际执行证据生成，不把“应用启动成功”当成测试通过，不把未知异常自动判为确定根因。
- 生产发布：另走 P3 网站/P1 应用的导出、预检、确认和发布流程。本模块不自动升级生产、不挂载生产数据卷、不直接复制生产 Secret。

首批内置语言模板为.NET/C#、Node.js/TypeScript/JavaScript（含Vue）、Python，版本由模板锁定；Go/Java/C/C++等可用受控环境模板扩展，不纳入本次全语言自研管理与调试矩阵。第一条端到端验收是同一空间的C# API + Vue/Node前端，再验证Python；已有支持的构建、测试和调试能力必须分别真实验收。SDK与调试器/扩展许可分别核对，不假设所有VS Code扩展均可用于第三方Web IDE；没有真实断点证据不能标“支持调试”。

登记目录按已批准的镜像、预算发布内置模板和管理员配置的组合。每个模板版本的 SHA-256 对应模板标识、按键排序的固定运行时版本及镜像摘要和资源预算。登记请求带上版本摘要，策略变化时重新确认。已登记空间保留原环境、预算和模板版本，重复发送同一次成功的请求会读回原登记。 [工作站模板配置](../deploy/install/README.md)

## 2. 使用流程

1. 管理员或已获创建权限的开发者选择模板，组合语言/SDK 与测试依赖，设置资源预算并创建空间。
2. 从 Git 仓库/分支/指定 ref 导入，或上传文件、目录、ZIP/tar 归档。展示来源、提交/清单、冲突与预计占用。
3. 安装锁定依赖，在空间内打开 IDE；定义/选择构建、测试、运行、调试任务及依赖顺序。
4. 启动一个或多个服务，通过身份校验后的私有预览访问；断点、单步、异常定位和终端仅作用于空间。
5. 每次执行产生 run，自动关联源码版本、环境版本、步骤、日志、测试结果、资源指标及错误，支持取消、超时和断线后查看。
6. 查看/下载 Markdown 与 JSON 报告和有界诊断包；停止空闲环境保留源码，重建环境不静默删除工作树。

## 3. 环境、源码与调试能力

### 3.1 多语言与可重复环境

- 共享项目源码工作区，多 runtime 服务按需组合，不把全部 SDK 强制塞入一个巨型镜像。
- 记录镜像 digest、SDK/工具版本、依赖锁文件摘要和配置版本；环境重建使用原版本，升级是独立变更，不在活动调试期间自动换镜像。
- 与 Development Containers 配置采用受控兼容子集：可导入认可的 runtime/task 配置；原始 `devcontainer.json`/Compose 的 privileged、host namespace、宿主挂载和任意宿主命令不能照单执行。
- 工作区内依赖安装/构建脚本视为不可信代码，允许在隔离工作负载运行，而非扩展宿主 helper 权限。
- 测试数据库/缓存独立创建并记为该空间资源。可申请管理员批准的测试库和凭据，默认不使用现有生产数据库账户。

### 3.2 Git 与其他导入

Vue 支持直接选择文件、目录及 ZIP、tar、tar.gz，核对原摘要并续传。直接选择的内容使用可重现 TAR 封装。BFF 分块、数据库密文暂存、Worker 接管和显式确认首次发布共用同一流程。已接入受控 Git 仓库的分支/ref 导入、工作树差异、选择性合并、旧树下载及交换中断恢复。Worker 复核在途合并授权，宿主接受 Git 原样归档开头的提交备注。安装态和运行期间编辑的指纹继续验收。见[文件与目录验收](qa/DEVELOPMENT_WORKSPACE_SOURCE_FILES.md)、[归档流程和接口](qa/DEVELOPMENT_WORKSPACE_SOURCE_WORKFLOW.md)、[选择性合并](qa/DEVELOPMENT_WORKSPACE_SELECTIVE_PUBLICATION.md)与[Git 原样归档和在途撤权](qa/DEVELOPMENT_WORKSPACE_SOURCE_INGRESS_REVOCATION.md)。

- Git 支持公开/私有仓库、分支/ref 选择、浅克隆、手动拉取及差异；凭据来自 Secret 引用，不出现在 URL、命令日志或报告。
- Git 请求的 URL/重定向/子模块/协议/下载网络受控，拒绝本地文件协议、越界路径及未批准内部地址；项目脚本不能借导入阶段在宿主执行。
- 上传支持文件/目录及 ZIP/tar，分块与续传仅写该空间暂存区；校验单文件/总大小、文件数、解压后大小、压缩比、路径、硬链接/符号链接和设备文件。
- 导入先验证暂存内容再提交到工作区；记录 commit/ref 或文件清单内容摘要。失败/取消不覆盖有效源码；脏工作树和同名文件冲突必须选择保留、差异合并或确认替换。
- 所有导入和工作树修改形成可追溯 revision。启动固定 Node/.NET 测试或 .NET 构建时，签名 Runner 在执行前后读取同一登记工作树。报告记录启动时的内容指纹，并在两次观测都有效时标明 `sourceChangedDuringRun`。此字段反映工作树变化，包含构建输出或改写后恢复的文件。只有启动内容与入队时绑定的已发布 Git 导入一致时才标出提交。没有可比较的导入、扫描到受保护内容或只有一次观测时，相应字段显示未知。

### 3.3 IDE、调试和预览

- 优先复用锁定版本的开源 Web IDE（code-server 等）和成熟语言调试器，不自研完整编辑器/调试器；选型及许可在实现前验证。
- 本地 IDE 接入使用目标绑定短时会话/受控隧道；不要求把宿主 `user` 或长期 SSH/面板 Cookie 交给项目容器。
- 调试器按语言协商 DAP 能力，支持 launch/attach、断点/单步/调用栈；只可 attach 本空间任务，不能发现或附加宿主/其他空间进程。
- 预览由 Gateway 校验用户、空间和服务归属，IDE/调试端口不直接对 LAN 发布。用户代码与 IDE 使用独立浏览器 origin，不能与 Whale Deck 管理 UI 共用同源 Cookie/存储；使用受控独立域名或 IP+独立端口映射，面板 Cookie Path 收窄并避免转发给预览服务。方案必须验证跨端口 Cookie 行为，不能把“不同端口”当 Cookie 隔离。
- 终端/IDE/调试连接必须验证 Origin、短时票据和角色；会话到期、撤权、空间停止时断开并收尾子进程，不只隐藏按钮。

## 4. 页面清单

| ID | 建议路由 | 关键内容与状态 |
| --- | --- | --- |
| PAGE-DEV-001 | `/development/workspaces` | 本人/授权空间，语言、状态、资源、最近 run；搜索/筛选、创建、空/错误/离线/权限状态 |
| PAGE-DEV-002 | `/development/workspaces/new`、`/:id/environment` | 模板、多语言版本/服务/依赖、CPU/内存/存储、预检差异与环境重建确认 |
| PAGE-DEV-003 | `/:id/source` | Git 分支/ref/状态、上传进度/清单、未提交修改、冲突与导入历史 |
| PAGE-DEV-004 | `/:id/develop` | IDE 入口、服务预览、任务/调试配置、运行与终端会话；撤权立即退出 |
| PAGE-DEV-005 | `/:id/runs`、`/:id/runs/:runId` | 步骤时间线、实时脱敏日志、退出码、测试/覆盖率、资源趋势、取消与失败原因 |
| PAGE-DEV-006 | `/:id/reports/:reportId` | 结论、复现信息、诊断证据、来源/完整性/截断标记、Markdown/JSON/诊断包下载 |

布局与字体/主题/响应式沿用现有规范；开发界面显示明确“开发/测试空间”。报告缺失、工具未支持或解析失败必须展示，不能用演示成功填补。

## 5. 后端用例与接口

REST 前缀为 `/api/v1/development/workspaces`，资源、会话和报告 ID 均使用 UUID。Controller 映射 HTTP，Application 处理授权、计划、配额、编排和报告。当前固定任务用同一个 UUID 关联运行意图、OperationJob 和 Agent 回执。入队返回 `202`、`runId` 和状态查询地址。配置版本使用并发校验。

运行列表中的「开发流水线」允许组合空间已登记的 .NET 构建和测试、Node.js 测试及 Python 测试，并为步骤选择前置依赖。工作空间的 `POST /{workspaceId}/pipelines` 以 `Idempotency-Key` 绑定本次提交，接受最多 16 个带唯一键的步骤。每个步骤包含 `key`、`runtime`、`task` 和 `dependsOn`。依赖按无环图校验，入队后保存固定顺序、能力和环境版本。读取列表与单条流水线使用对应的 GET 路由，取消使用 `POST /{workspaceId}/pipelines/{pipelineId}/cancel`。

Worker 默认在工作空间的普通任务槽内按依赖串行推进，把步骤与子运行一起入库。开启「并行运行独立步骤」时，提交增加 `isolatedParallel: true`，需要 Agent 1.96 和共享预算能力。最多同时运行两个已满足前置依赖的步骤。普通任务占用两个任务槽，IDE 可在同一工作空间预算内继续使用单独的槽。

隔离并行时，每个步骤在其配额内复制启动时通过校验的源码，获得独立可写的 `/work`。前置依赖控制开始顺序，步骤生成的文件留在各自运行目录，随运行目录清理。需要共用构建输出时，使用默认串行模式。复制采用源码导入的凭据和路径检查，源目录变化、受保护文件、链接和配额不足会中止启动。

前置步骤失败时跳过依赖它的步骤，独立步骤仍可执行。取消或工作空间授权、生命周期版本发生变化时，收尾各活动运行并跳过待执行步骤。每个子运行有自己的退出码、运行详情、源码观测和报告。

管理员可在环境模板中启用 PostgreSQL 18 测试服务。登记快照固定该服务镜像摘要，Agent 1.98 在各次构建和测试的任务槽内初始化一份临时数据库，确认可接受请求后再启动任务。客户端在 `/tmp/whaledeck-postgres` 使用 Unix 套接字，环境变量提供 `PGHOST`、`PGPORT`、`PGUSER` 和 `PGDATABASE`。服务参数关闭 TCP 监听，数据和进程均归属单次运行及其配额。依赖启动失败时记录依赖失败，任务没有执行，也没有工作负载退出码。取消和回收通过原运行的 cgroup 收尾。

| ID | 用例 | 输出/失败要求 |
| --- | --- | --- |
| UC-DEV-001 | 查询空间/模板/环境能力 | 按拥有/授权范围裁剪，包含配置版本、语言能力和限制 |
| UC-DEV-002 | 创建空间、环境变更计划与执行 | 配额/磁盘/镜像/端口/依赖预检，短时计划、幂等、异步进度 |
| UC-DEV-003 | Git 导入/更新 | 指定来源/版本、Secret 引用、冲突选择；失败不替换现有工作树 |
| UC-DEV-004 | 上传/暂存/验证/提交导入 | 所有者绑定上传票据、预算/路径检查、清单、过期暂存清理 |
| UC-DEV-005 | 创建/关闭 IDE、终端和调试会话 | 一次性票据、主体/空间/环境/目标绑定、连接预算、撤权断开 |
| UC-DEV-006 | 执行构建/测试/运行任务 | 不可变步骤配置、依赖图、资源锁、run/job、事件续传与退出结果 |
| UC-DEV-007 | 启动/附加调试与预览授权 | 语言能力及本空间进程验证；私有预览无授权返回拒绝 |
| UC-DEV-008 | 取消 run、收尾与断线恢复 | 可取消边界、杀本任务进程树、不重复执行、不遗漏终态报告 |
| UC-DEV-009 | 查询/生成/下载报告与诊断包 | 校验空间/run/工件归属、大小/保留预算、内容脱敏、下载审计 |
| UC-DEV-010 | 启停/重建/快照/删除空间 | 停机保留源码；删除/替换计划+确认，活动会话收尾、共享资源保护 |

Webhook 引入时沿用签名/防重放/固定仓库约束；本功能可先手动 Git 导入，不依赖 GitLab 服务部署。

桌面 VS Code 配对后可在命令面板查看工作空间的测试运行。桌面域名的 `test-runs` 接口返回本工作空间测试历史及游标，`test-report` 返回所选测试的脱敏 JSON、SHA-256 和保留时间。BFF 在读取前后复核所绑定的活动 IDE、登录、工作空间授权和配对会话。报告读取纳入原下载审计。在桌面直接发起测试之前，需要在保持 IDE 会话时为工作空间内的运行共享 CPU、内存和进程预算，并保持停用、源码发布和回收的宿主互斥。

## 6. Agent/Worker 契约

专用能力命名 `development.*`，gRPC 保持 `whaledeck.agent.v1` 并按次版本协商新增方法。

| ID | 拟新增 RPC/职责 | 输入边界 |
| --- | --- | --- |
| RPC-DEV-001 | BFF 存储计划、确认与 Runner 预检，Agent 1.62 `development.storage.allocate` 和 1.63 `development.storage.attest` | 绑定登记所有者、批准根、空间 ID、环境摘要和预算。预检复核已发布目录与硬配额，返回锁定环境与预算。执行时重新核对 |
| RPC-DEV-002 | ImportWorkspaceSource | 源码来源引用、上传工件 ID、冲突策略；Secret 私有渠道与已批准网络 |
| RPC-DEV-003 | Agent 1.64 `development.run` 的 Start / Observe | 绑定空间、运行 ID、环境摘要、受控 argv 和预算。Worker 使用快照中的固定命令，要求 Agent 同时支持签名运行控制 |
| RPC-DEV-004 | Agent 1.65 `development.run.control` 的 Cancel / Reclaim | 绑定原运行请求和目标 cgroup 身份，只结束或回收对应运行 |
| RPC-DEV-005 | OpenWorkspaceSession / CloseWorkspaceSession | 类型 IDE/terminal/debug/preview、主体/空间/目标、一次性 capability 和过期 |
| RPC-DEV-006 | 1.66 支持宿主采集与回执清单，1.67 增加 `development.run.test-artifact.transfer`，1.84 增加 `development.run.trx-bundle`，1.85 增加 `development.run.test-coverage` | 从固定输出槽封存 JUnit/TRX 与 Cobertura/LCOV，多项目 .NET 运行封存最多 64 份 TRX，封装计入 16 MiB 总上限。读取及退役绑定原运行、摘要和字节数。Worker 提交脱敏报告后才退役摘要匹配的原件 |
| RPC-DEV-007 | ManageWorkspaceLifecycle | 登记空间/计划、start/stop/rebuild/snapshot/delete 枚举及数据保留策略 |
| RPC-DEV-008 | Agent 1.77内部归档 Start/Observe/Cancel；持久 Plan/确认/Capture/Verify | 原task/archive、完整storage/停机epoch/phase/plan和服务端原capture摘要绑定；单次nonce签名。本地真实PG、准确CI及b46f1bbc标准部署后的真实身份Plan取消/确认/Capture/独立Verify/恢复通过；当前授权、重授权和旧Resume围栏已实现，真实故障/撤权矩阵继续，不能删除源码/释放配额。见[实盘协议](qa/DEVELOPMENT_ARCHIVE_RPC.md)及[持久业务实机证据](qa/DEVELOPMENT_WORKSPACE_ARCHIVE_WORKFLOW.md) |

Agent 1.85 会在 Node.js 内置测试进程中同时启用 JUnit 和 LCOV。使用 VSTest 的 .NET 项目在已有 `coverlet.collector` 时生成 Cobertura。没有采集器时仍记录 TRX 与测试退出码，覆盖率标为缺失。每次最多采集七份 Cobertura，逐份展示行和分支计数，避免同一源文件跨测试项目重复统计。测试和覆盖率共用一个签名采集包，报告保存包的摘要与各工件摘要，导出只包含有界脱敏数据。

Agent 1.87 在签名终态回执携带有界诊断摘要。报告显示合并输出与已扫描的字节数、固定错误码、输出中的线索、资源采样次数和已观测的 cgroup 最大值。错误线索来自工作负载输出。没有样本或缺少终态观测时，相应诊断项显示未知。超时可以保留截至超时前的观测。

Agent 1.88 可在签名的 .NET 执行请求中启用诊断位置。Runner 从扫描范围内识别编译器错误格式，最多检查 8 个不同的位置。通过检查的位置携带工作树内相对文件名、行、列和错误码，显示在网页、JSON 和 Markdown 报告中。宿主核对普通源文件及其所有者，排除受保护路径、符号链接、跨挂载路径和可识别的凭据格式。候选超过上限时报告显示截断标记。原始输出、绝对路径、进程环境与调试变量均留在报告范围之外。

Agent 1.89 可在同一签名 .NET 请求中另行启用异常栈位置。Runner 从同一个 1 MiB 扫描范围内按首次出现的顺序检查至多 8 处不同的文件和行号，沿用编译位置的工作树校验，单独标记截断。报告中的位置来自工作负载输出，方法名、方法参数和异常正文留在采集范围之外。旧版本签名请求仍按原格式结算和复读。

Agent 1.90 的签名 Node.js 测试也可启用异常栈位置。固定测试命令保留 JUnit 与已启用的 LCOV 收集，并将内置 `spec` 报告器输出接入同一有界扫描。Runner 校验工作树内的 JavaScript 或 TypeScript 文件并保存相对文件名、行、列。CommonJS 绝对位置与 ESM 文件 URL 均在宿主统一转换，百分号编码的路径分隔符会被拒绝。Agent 1.89 及更早版本仍按原 Node.js 命令执行与复读。

Agent 1.97 的签名实时采样可同时返回运行输出。获授权的工作空间所有者在运行页分别查看 stdout、stderr 的编译错误码、警告码、固定构建阶段及测试计数。每次保留最近 48 条结构化记录，扫描限于最先读到的 1 MiB 合并字节数，超长行和截断会标注。任意输出文本只在内存中扫描。实时采样记录随任务收尾清理。当前页面可保留最后收到的快照，重新打开运行详情时使用现有的持久任务进度与诊断报告。

Agent 只管理登记工作负载与只读白名单路径。空间容器没有宿主 Agent/Docker Socket；run 的代码执行由空间内 runner/debug adapter 执行。Worker 协调任务、会话过期/孤儿回收、指标/工件持久化、报告生成与保留清理。跨重启凭原 run/operation 恢复观察，不重复启动测试；不可恢复的交互会话明确终态为中断，保留可用报告。

## 7. 权限与隔离

默认User保持仪表盘/门户。Developer仅表示Authentik显式组映射/空间授权结果，不建立本地密码、企业租户或团队角色体系；管理员控制模板、允许语言/网络和资源预算。P3直接实现本人/指定空间动作授权，不等待P5；不能对所有登录用户默认开放开发功能。

| 权限 | 默认 User | 授权 Developer | Administrator |
| --- | --- | --- | --- |
| PERM-DEV-CREATE | 否 | 被授予且配额内 | 是，配额/核心保护仍生效 |
| PERM-DEV-READ | 否 | 本人/被授权空间 | 获授权资源范围 |
| PERM-DEV-SOURCE-WRITE | 否 | 对应空间写权限 | 是，修改/导入审计 |
| PERM-DEV-RUN | 否 | 对应空间执行权限 | 是 |
| PERM-DEV-SESSION | 否 | 对应空间会话权限 | 是，打开本人会话并审计 |
| PERM-DEV-REPORT-READ | 否 | 对应空间报告权限 | 是，下载审计 |
| PERM-DEV-LIFECYCLE | 否 | 本人空间的批准动作 | 是，替换/删除二次确认 |
| PERM-DEV-TEMPLATE-MANAGE | 否 | 否 | 是 |
| PERM-DEV-GRANT | 否 | 否 | 是，授予/撤销显式开发权限 |

- 管理员的“是”不代表可隐身接管他人的现有交互会话；仅新建自己有权访问的会话，有可查审计。
- API 入队、Worker 签发、Agent 执行/会话建立分别校验目标与权限；2 小时权限复核继续适用，紧急撤权主动断开。
- 非特权、非 root 用户运行，capabilities 最小化、no-new-privileges、资源/pids/磁盘/网络预算；禁止 host PID/network、设备直通、宿主敏感挂载和生产网络。
- IDE 与任务共享核准的工作空间 CPU 和内存上限，禁止 swap。工作空间进程与线程总上限为 192，核准内存预算达到 4 GiB 时为 256。宿主在每次启动前核对实际 cgroup 限制。
- 默认仅工作负载私网；依赖下载按批准源/代理开通，私有预览经授权网关。不能以一般 Docker bridge 存在声称已经阻止全部横向访问，须验证实际 egress/跨网络策略。
- 项目空间不获得宿主`user`的NOPASSWD:ALL；所有脚本/断点/变量访问按不可信代码处理，共享内核容器不是绝对沙箱。VM平台已移出，不声称具有VM隔离；不满足安全边界的高风险任务明确拒绝，不能靠扩大宿主权限执行。
- 空间资源使用独立 `whaledeck-dev-*` 命名及稳定 workspace/run ID 标签，并同时登记资源注册表；不放入 `database-platform-*` 基础依赖或普通生产应用目录。通用容器页不能绕过空间权限/活动会话锁来修改空间；标签本身不能赋权。
- 禁止 Secret/OIDC Token/API Key 进入 PostgreSQL 业务列、审计、报告或镜像层；日志过滤已知凭据并对敏感模式脱敏。无法证明任意用户代码不会打印未知 Secret，界面应提醒不要把生产凭据带入空间。

## 8. 数据库与存储模型

模型为待实现设计；稳定字段建表，EF migration、外键/唯一/索引及用户/空间归属约束随实现生成，不使用生产EnsureCreated，不新增tenant/node/订阅模型。

| ID / 实体 | 关键字段、关系与约束 |
| --- | --- |
| DM-DEV-WORKSPACE | UUID、ownerSubject、slug、state、environmentVersion、storageRootId、resourceLimits、Version；本机slug唯一、所有者+状态索引，无tenant/node/套餐外键 |
| DM-DEV-ENVIRONMENT | 模板/版本、manifestDigest、immutable/创建时间、依赖/任务规范；模板版本唯一，不存凭据值 |
| DM-DEV-RUNTIME | environmentId、serviceName、language、SDK/toolchainVersion、imageDigest、debugCapabilities、预算；环境/服务唯一、多行支持多语言 |
| DM-DEV-SOURCE | workspaceId、revision、Git URL（无凭据）/ref/commit 或导入清单 hash、originKind、worktreeFingerprint、dirty；空间/revision 唯一 |
| DM-DEV-RUN | workspace/source/environmentVersion、jobId、actorSubject、state、started/ended UTC、exitSummary、sourceChangedDuringRun、traceId；空间/开始时间索引 |
| DM-DEV-STEP | runId、stepKey、依赖、state、exitCode、start/end、timeout/truncated、artifactRefs；run/stepKey 唯一，步骤可多个语言并行 |
| DM-DEV-REPORT | runId、schemaVersion、state、summary、redaction/truncation、evidenceRefs、integrityHash、retentionUntil；run/报告版本唯一 |
| DM-DEV-SESSION | workspace/run/目标、actorSubject、sessionType、issued/expiry/revoked、state；只存票据摘要，不存可重用票据或终端内容全文 |
| DM-DEV-GRANT | workspace/主体或组稳定 ID、动作集、版本与授予者；资源/主体唯一、不复制身份资料 |
| DM-DEV-ARTIFACT | workspace/run、类别、approvedStorageId/相对定位、bytes/hash、state/expiry；归属/大小/校验和约束，下载查权限 |

空间源码/可重复 SDK 缓存与运行数据放批准 NVMe 根，报告/归档可按容量策略写 HDD。根由管理员登记存储 ID 并检查真实设备/权限，不能把目前 HDD `/data` 自动认作 NVMe。空间之间目录/UID/共享卷隔离，备份写 HDD 后再可选异地；root registry 保护生产资源。

Valkey 保存有 TTL 的上传/会话一次性票据、运行进度与缓存，可从 PostgreSQL/Agent 重建；长期日志与工件不放缓存。默认诊断/报告保留 14 天（可配置、有配额）；源码保留至显式删除/快照策略，不按报告保留期删除。工件到期先记录过期再有界精确清理，不因空间停止自动删代码。

## 9. 任务依赖与验收

| 任务 | 实施包 | 完成证据 |
| --- | --- | --- |
| P3-13 | PAGE-DEV-001/002 + 环境/空间模型 + UC-001/002 + RPC-001 | 同空间 C# 与 Node 组合、镜像/版本可重复、创建权限/配额、失败清理 |
| P3-14 | PAGE-DEV-003 + SOURCE/ARTIFACT + UC-003/004 + RPC-002 | 公私 Git/ref 与上传原生导入、冲突与取消、恶意归档拒绝、凭据扫描 |
| P3-15 | PAGE-DEV-004 + SESSION + UC-005/007 + RPC-005 | Web IDE + 本地接入；真实断点/单步；权限/票据/跨 origin/过期/WS 测试 |
| P3-16 | PAGE-DEV-005 + RUN/STEP + UC-006/008 + RPC-003/004 | 多服务运行、编译失败/测试失败/超时/取消/崩溃、Agent/Worker 重启、不重复执行 |
| P3-17 | PAGE-DEV-006 + REPORT + UC-009 + RPC-006 | 自动收集并下载 Markdown/JSON；实际测试解析/指标关联/脱敏/有界，失败也有报告 |
| P3-18 | UC-010 + RPC-007 + QA/文档 | 空闲停机/重建保留源码、删除确认、NVMe/HDD/备份、跨用户/越权/核心保护和精确清理 |

先完成P0权限/任务/指标、P1创建容器及P2受控文件/备份；P3内并行准备模板但不跳过安全边界。通用Git导入不等P4 GitLab；不再接P5团队/多节点，直接完成本机多语言调试和真实报告。范围修订不暂停活动目标。

### 报告必须包含

- workspace/run/job/trace 标识，UTC 时间、作者、源码 commit/文件清单/dirty 与执行期间变化、环境 digest 和工具版本（不是环境变量全文）。
- 执行步骤、耗时、退出码、失败/取消/超时/崩溃状态；构建诊断含文件/行号（若工具提供）与可复制的空间内复现步骤。
- 测试数量、通过/失败/跳过、失败案例；支持实际 TRX/JUnit 等解析，覆盖率仅在实际采集时展示。格式不支持/结果缺失不得算全部通过。
- 有界 stdout/stderr、异常栈、服务启动/健康探测及资源摘要；日志/采集不完整、过期或截断须标注。
- 区分确认事实、规则建议和待查原因，允许跳转原证据；默认不向第三方模型发送源码/日志。敏感变量、Cookie、Token、完整进程环境和调试变量转储默认不采集。
- Markdown/JSON 下载及受控诊断包，文件归属校验、内容摘要/校验和、脱敏标记、保留期限；不执行不可信报告 HTML/脚本。

报告页使用同一空间与运行的下载权限导出诊断 ZIP。包内 `report.json` 和 `report.md` 与单独下载的报告字节一致，`manifest.json` 标识工作空间、运行、报告版本、保留期限及每份文件的大小和 SHA-256，并标明内容只取自结构化报告。服务端校验两份存档摘要和当前读取权限，记录一次诊断包下载审计。浏览器先核验整体 SHA-256 再保存。单份报告上限为 512 KiB，整个 ZIP 上限为 1 MiB 加 4 KiB。报告到期后，单份报告与诊断包均停止提供下载。

Node.js 测试、.NET 构建及测试的报告可从入队时冻结的固定参数生成空间内复现命令。网页可直接复制，JSON 和 Markdown 包含同一份脚本及原任务 CPU、内存和超时预算。执行前核对源码指纹与环境摘要，再从开发空间根目录运行。复现测试使用新建的临时目录收集结果，打印其位置，并保留原任务选择的测试报告器和覆盖率选项。.NET 命令使用原预算对应的处理器数量提示。

最终真实验收：在一个隔离空间导入 C# + Vue 项目，分别断点调试，执行成功测试及预设失败测试，观察前后端私有预览，自动生成与下载两份事实一致报告；断线后找回 run，停止/重建后代码保留，撤权后会话断开，清理只移除该测试空间。其余模板分别验收，不用一条组合示例代替所有语言支持。

### 开发空间模板登记验收

`cbd96df6` 在独立真实 PostgreSQL 中验证管理员配置的 C# 与 Node.js 组合。两次独立登记冻结相同的环境和预算，两个并发原请求只产生一次登记审计。运行时镜像变化后，旧版本的新请求被拒绝，已登记空间依然返回原版本和原镜像。用原提交键重试成功登记时读回原空间。普通账号无模板目录权限，缺少 CSRF 的登记也被拒绝。

迁移保留旧登记，拒绝不完整的模板字段，并阻止删除已有模板历史的数据库降级。两轮全量复验分别发现旧退役和共享预算测试在预期降级被拦截后需要重新执行迁移，补齐夹具后 152 个阶段标记均通过，其中 139 个不同。生产构建的 3 个 Chrome 场景验证 C# 与 Vue 模板确认、旧版本冲突后的重新选择及既有手动登记和下载权限。6,296 项 .NET 单测通过，标准宿主包两组件同源，708 个文件摘要一致。

24 份私有证据位于 `deploy/artifacts/development-workspace-templates-cbd96df6.KFUIKNPM`，清单 SHA-256 为 `a87fbec860a9fe60e3d16e5cdaf986a3a35df2d48886c31fe5e961e5e7ad15c5`。同提交 CI、工作站真实身份登记、环境切换和独立测试依赖仍待验收。

## 10. 实现参照（不等同已实施）

- [Development Container Specification](https://containers.dev/implementors/spec/)：可重复环境配置的兼容参照，Whale Deck 的允许子集及隔离要求是本项目设计。
- [Debug Adapter Protocol](https://microsoft.github.io/debug-adapter-protocol/overview.html)：复用语言调试适配器的协议参照；授权、进程启动与隔离由平台另行实现。
- [code-server 官方 FAQ](https://coder.com/docs/code-server/FAQ)：Web IDE 与扩展可用性的选型核对入口；最终版本/扩展许可、访问方案和原生调试能力在实施时验收。
