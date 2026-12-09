# C# 酒馆与 AI 看板娘：现有阶段扩展设计及验收

决策日期：2026-10-30。用户要求把酒馆完整前后端能力纳入现有计划，后端使用 C# 重构，Vue 前端集成 AI 调用与酒馆配置；看板娘参考 dsh-pet，必须具备动画、交互与物理、碎碎念与对话、余额展示和睡觉。

**状态：已纳入计划，待实现、待真实依赖及页面验收。** 本次是源码调研与设计登记，没有运行上游应用、调用模型、安装扩展、生成角色素材或部署新服务。59 个主任务 ID 保持；P4-08 的业务范围明确扩大，不能再用“仅 AI 容器模板”解释该项。17 个移出主任务不恢复，不以主任务数不变声称工作量不变。所有者/递归/ACL/删除等已有计划继续保留。

后续明确（同日）：看板娘所有AI功能统一走本项目酒馆；酒馆由参考Cindy配置机制的集中模型供应商层提供能力。**看板娘对话页必须使用Live2D，动作/表情由AI结构化决策，经C#校验后播放**，覆盖此前只需透明视频的对话页设计。详细[统一供应商与Live2D契约/验收](AI_PROVIDERS_LIVE2D.md)是本方案的当前补充，均未实现；不直接读取Cindy本机账户或密钥。

## 1. 事实、来源与覆盖口径

| 对象 | 固定基线与核实内容 | 尚未证明 |
| --- | --- | --- |
| 酒馆功能清单 | [完整清单](research/SILLYTAVERN_FEATURE_INVENTORY.md)：22 域、206 个核心/随包能力 ID，另有 66 个目录扩展 ID，共 272 个唯一 ID；14 个随包目录不重复计数 | 272 项均没有 Whale Deck 移植验收；66 个扩展未逐仓库源码/许可证/运行审计 |
| 酒馆核心 | [1.19.0 固定源码](https://github.com/SillyTavern/SillyTavern/tree/7e8663cd9c184a550b37238218bdd32c6efc68e9)：复核角色/聊天端点、浏览器 PromptManager/world-info、插件加载器和 14 个 manifest | 阅读文件及目录不能代替完整行为对照、数据迁移或实际模型验证 |
| 资源目录 | [固定 index.json](https://github.com/SillyTavern/SillyTavern-Content/blob/72acaca394237790106fa7b33e57ee50ea197127/index.json) 的 66 个 `type=extension` 条目再次核实 | 目录收录不代表兼容、可安全执行、官方作者或所有第三方扩展全集 |
| dsh-pet | [固定提交 3ec5f5f](https://github.com/PC2005-cloud/dsh-pet/tree/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4)，包清单版本 0.3.8；核实 README/FEATURES/CONFIG/API 和动画、物理、聊天、碎碎念、余额、睡眠源文件 | 固定 main 提交不等于 npm 发布物；未运行其 UI，不借用上游自报测试数作为本项目证据 |
| 本项目 | `web/src/layouts/AppShell.vue`、`web/src/router/index.ts`、`web/src/services/apiClient.ts`；`src/WhaleDeck.Api/Program.cs`、`Controllers/JobsController.cs`；`src/WhaleDeck.Infrastructure/DependencyInjection.cs`、`deploy/gateway/nginx.conf` | 当前没有这些 AI 路由、模型编排、宠物组件或相关 EF migration；现有登录/SSE不代表 AI 已接通 |

关键事实：酒馆不只是 Node 代理。世界书扫描和提示词管理等大量业务在原浏览器 JavaScript 中，因此“C# 重构后端”必须把这些权威编排也迁入 Application；前端只能提供编辑、预览和渲染，不能让两套上下文各自决定模型请求。[PromptManager](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/scripts/PromptManager.js)、[world-info](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/scripts/world-info.js)。

所有 ST ID 的逐项原文、实施批次和验收组见 [AI_TAVERN_ACCEPTANCE.md](AI_TAVERN_ACCEPTANCE.md)。核心/随包全部纳入；66 个可安装扩展全部建账并纳入功能迁移与兼容验收，不能只实现安装按钮、列出名字或静默删除难项。第三方生态为开放集合，“完整”以本次固定清单为可核验边界；新增上游条目走版本化变更，不冒称永久兼容所有插件。

## 2. 对现有范围的明确修订

| 主归属 | 新增子范围 | 联动要求 |
| --- | --- | --- |
| P4-08 | C# 酒馆编排、角色/Persona/聊天/群聊/世界书、模板/采样/连接、RAG/媒体/语音、脚本/扩展兼容、余额读取 | 见 DEV-AI-001..008 与完整 ST 账本；GPU 模板和设备保护继续保留 |
| P0-08 / P5-05 | 原生聊天/配置页与全局看板娘，含六类必需交互、明暗/移动/减少动画 | 使用[紧凑卡片规范](UI_STYLE_GUIDE.md)，不以 iframe 或外链替代原生功能 |
| P0-01/02/03/06/10 | Authentik/资源授权、持久生成/取消/事件续传、Secret 与证据账本 | 默认普通用户不自动得到 AI 资源/模型凭据或宿主管理权 |
| P2-07/08/10 | 聊天/角色/世界书/配置/附件/向量来源完整备份、隔离恢复和新机演练 | HDD 校验和实际还原，不能只导出缺媒体的 JSONL |
| P4-11/12 / P5-09/10/11/12 | 身份与审计、依赖安装升级、负载/安全/故障/真实页面和最终交付 | 每个 ST/PET 子项有版本与实际证据，不因主项部分实现而签收新增范围 |

P4-09 仍不恢复独立商业 AI 网关/计费/Skills 市场。此次允许为酒馆连接实际授权的本地或云模型、读取用户自己账户的余额/额度；这不要求建设收费路由、套餐或结算。P5-06 仍不恢复通用平台插件生态；此次增加**酒馆功能边界内**的扩展协议及隔离兼容层，不能将此范围例外变成任意平台插件/Agent 扩权入口。ST-ADMIN 原生密码/登录/资料功能按 Authentik/BFF 等效映射验收，保留用户隔离、停用/撤权、配置和备份语义，不复制本地密码体系。

## 3. 后端实施设计（.NET 10 / C#）

| 层 | 应承担职责 | 与现有工程衔接 |
| --- | --- | --- |
| Domain | 角色/版本、Persona、世界书/条目、会话/消息/候选/分支、连接配置、生成与宠物状态的规则 | 保持可空引用与实体不依赖 EF/HTTP/前端 |
| Application | 权威上下文管线：宏/正则→世界书扫描与预算→提示模块排序/深度→历史裁剪/分词→供应商能力适配；群聊调度、脚本解释、权限/幂等/取消 | 处理所有生成类型和固定版本的实际顺序；上述箭头是模块职责示意，精确执行先后由上游差分用例冻结，不凭概述硬编码 |
| Infrastructure | EF Repository、文件/角色卡解析、受控媒体、分词/向量实现、HTTP 模型/余额/TTS/STT/绘图适配、隔离扩展 runner 客户端 | 复用 PostgreSQL 与有界 Valkey；每次 schema 变更 migration，Secret 仅引用 |
| Api / BFF | Cookie/CSRF/Origin、输入校验、DTO、流式传输/续传、配置查询与确认 | 新设计路径 `/api/v1/ai/*`，不是当前已注册端点；Controller 不放编排或持久业务 |
| Worker | 生成调度/租约、RAG 索引/转换、导入/导出/备份、碎碎念/梦话/余额后台任务 | 独立限额/队列，不能阻塞已有文件/运维 Job；事件和终态持久，不把缓存当真相 |
| Agent / MaintenanceHost | 延用既有安装/容器资源生命周期与维护入口 | **聊天、动画和余额不新增 root RPC**；产品 Agent 最小授权，AI 不持有 Docker/Agent socket，维护入口独立于模型故障 |

看板娘的聊天/碎碎念/梦话/媒体/总结和动作决策均复用酒馆Application与统一供应商配置，按用途绑定模型引用，余额通过同一连接的真实查询适配器；pet前端/包不直连供应商、不持有密钥，不建立独立模型目录。[配置与调用链](AI_PROVIDERS_LIVE2D.md)。

优先在既有 C# 项目中建立明确 AI 模块和专用处理队列；需要分进程时沿用同一程序集分层与内部服务鉴权。最终服务端编排为 C#；不以反代原酒馆 Node 服务或仅包一层 API 作为重构完成。扩展兼容若需 JS/WASM runner，仅放在隔离进程/容器，不能承担酒馆核心权威编排。

生成先创建持久 `generationId` 与消息版本，再单独读取事件；POST 创建带 CSRF/幂等键，GET 续流按事件序号读取原生成，断线不重发模型请求。记录 `Queued/Preparing/Streaming/Completed/Canceled/Failed/Interrupted/Unknown`，区分未发出、部分输出、已取消与远端结果未知；客户端 Abort 不等于供应商停止。未确认远端状态时不自动重试有费用的生成，也不把失败后的模型切换当透明成功。配置/角色/提示词/模型版本随生成冻结，编辑中的草稿不改变在途生成。

现有 `apiClient.ts` 是 15 秒超时、JSON 返回；复用其 CSRF/401/Problem Details语义，新增独立流式客户端。不能为聊天取消全站超时，也不能把 Job 的一分钟 SSE 轮换复制成重新生成。Gateway 对 AI events 设置精确 location、关闭缓冲、心跳与有界读超时；实测首 token、断线续传、退出清空和旧事件隔离。

供应商按“文本/聊天、流式/取消、tokenizer、参数、reasoning/logprobs、工具、视觉、embedding、语音、绘图、余额/额度”建立能力矩阵。不支持参数必须明示并阻止误配置，不能接通文本就认定全部可用。保留此前Codex CLI/订阅接入方向，作为首批待验证模型适配之一；C#实现不被Subscriptions/Node宿主绑定。旧[桥接调研](research/AI_MASCOT_SILLYTAVERN_CODEX_DOCKER.md)保留为历史，模型桥接不能替代角色编排或其他后端；实际版本、授权登录、协议和额度需单独核实验收。

## 4. 原生前端与配置页面

| 页面 ID | 设计入口 | 用户应能完成的工作 |
| --- | --- | --- |
| PAGE-AI-001 | `/ai/chat/:conversationId?` | 完整聊天、swipe/继续/代写、编辑/排除/分支/检查点、群聊、真实生成状态及提示词检查 |
| PAGE-AI-002 | `/ai/characters` | 角色卡/Persona、头像与图库、标签、导入导出、角色/版本/看板娘绑定 |
| PAGE-AI-003 | `/ai/worlds` | 世界书/条目/绑定、递归/概率/预算/插槽、资料库/附件和索引状态 |
| PAGE-AI-004 | `/ai/configuration` | 选择统一供应商/模型引用，连接预设与用途绑定；采样/模板/tokenizer、作者注释、Regex/宏/STscript/快捷回复，不另存密钥或重复模型目录 |
| PAGE-AI-005 | `/ai/extensions` | 14 随包及 66 目录条目的实际迁移/依赖/审核/安装/启停/更新/删除/失败恢复，权限与版本可见 |
| PAGE-AI-006 | `/settings/ai`及`/settings/ai/providers` | 参考Cindy供应商列表/三步配置，连接/认证/模型发现与显式测试、模型能力/启停/授权/用途，出站/Secret安全录入/轮换与实际依赖；凭据不回显 |
| PAGE-PET-001 | AppShell 内全局组件 + `/ai/mascot` | 完整Live2D对话页与同一酒馆会话/AI动作；模型包/动作目录、六类能力/隐私/静音/睡眠、统一供应商的用途模型引用/频率/预算；终端和确认弹窗避让 |

普通用户的 AI 入口只在获得显式 `PERM-AI-USE` 及模型/资源授权后出现；无权路由服务端403。本人角色、聊天、Persona不是 Authentik 人类资料，可独立管理；管理员不默认能读所有人的聊天正文/余额。侧栏抽屉用于快捷聊天，完整配置与历史有可直达页面；不可把全部配置塞入气泡。各 ST 字段必须有编辑/导入/执行/显示证据，展示原酒馆配置 JSON 但忽略字段不算兼容。

## 5. dsh-pet 六类必需能力与改造验收

上游是 React/Cordis/DSH host + 可选 Electron 的桌宠，不能直接安装为 Vue 插件。取其状态与纯函数设计，浏览器渲染重写为 Vue composable/组件，后端人设/生成/配置/余额重写为 C#。浏览器动画与物理仍在 TypeScript 执行；它们不因“C# 后端”而移到服务器逐帧运行。对话页按最新决定采用Cubism Live2D；AI选择目录内动作/表情，C#授权/范围/期限校验、Vue播放及取消/去重，详见[动作契约](AI_PROVIDERS_LIVE2D.md)。dsh-pet的视频只保留为机制参考或其他素材/错误回退，正常对话页不能用其替代Live2D。此次要求的是 Whale Deck 页内看板娘，独立桌面窗/托盘/多显示器 OS 窗口控制不自动变成新交付范围。

| 验收 ID | 源码核实事实 | Whale Deck 实施与通过标准 |
| --- | --- | --- |
| PET-ANIM-01 | [README](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/README.md) 描述 100+透明视频动画；[next-animation](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/dsh-pet/src/client/pet/animation/next-animation.ts)决策下一动作 | 对话页必须加载真实Live2D模型/动作/表情/物理，AI经酒馆结构化选择动作并由C#校验后播放；保留待机/交互/说话/工作/余额/睡眠行为。包/资源失败明确可恢复，视频/静图只作诚实回退；完成PET-L2D-001..008 |
| PET-PHYS-01 | [physics](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/dsh-pet/src/shared/physics.ts)公开重力/抛掷/弹簧/挤压/碰撞；[throw](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/dsh-pet/src/shared/physics/throw.ts)有dt夹取与子步进 | 点击回应、拖拽、松手速度/甩抛、反弹/摩擦、弹弓、互撞及可调参数；Pointer capture、触摸取消/失焦/缩放/切页/手机旋转不丢失对象；不越过页面安全区域，不劫持滚动/正文选择和表单快捷键；减少动画可关闭物理 |
| PET-WHISPER-01 | [whisper](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/dsh-pet/src/host/whisper.ts)独立模型、30秒生成超时、结构化失败，梦话复用生成链 | 统一走酒馆的角色/世界书编排与供应商用途绑定，不直连pet模型；手动与周期独立开关；可见/活跃会话和后台租约去重，多标签不重复扣费；频率/并发/消耗上限、授权模型回退可见；离线/429/401失败有事实，预置台词标为本地台词 |
| PET-CHAT-01 | [chat](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/dsh-pet/src/host/chat.ts)用DSH llm聚合流式块后返回文本，历史窗口与持久历史不同，支持本轮图片与配图 | 本项目使用持久流式聊天和ST编排、统一供应商能力及Live2D舞台/AI动作；气泡与完整聊天引用同一会话，不复制两套记忆；停止/继续/断线/刷新/切角色/退出正确。图片/粘贴/拖入、语音与配图按能力开启，屏幕捕获每次由用户主动授权，不后台截屏 |
| PET-BALANCE-01 | [registry](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/dsh-pet/src/host/balance/registry.ts)内置opencode-go/commandcode/deepseek-official/deepseek-account四适配；[FEATURES](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/FEATURES.md)说明六档动画和不支持提示 | C#查询获授权账户，货币/点数/滚动额度分别建模；展示单位、账户别名、采样时间/额度窗口/重置、过期/未知/不支持。仅供应商给出分母时算百分比；无总额不估算档位，不从token推余额，不将订阅限制叫现金余额；本人可隐藏/手动刷新，轮询去重/退避，Secret不回浏览器 |
| PET-SLEEP-01 | [SleepStore](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/dsh-pet/src/host/sleep.ts)为内存态、重启即醒；[sleep-machine](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/dsh-pet/src/client/pet/card/sleep-machine.ts)管理三段；无素材套时接口明确拒绝 | 采用C#持久用户意图+前端三段状态机：入睡/循环/醒来、点击或菜单/聚焦快捷键唤醒；睡姿可拖动，拖动结束不误唤醒；睡眠停止随机动作、工作气泡、普通碎碎念和余额/待办打扰。可选梦话只弹气泡、不换动画/不朗读，也有独立请求预算；刷新/后端重启恢复睡眠，重复命令幂等，异步旧回复不唤醒 |

上游额外具备工作六档、待办、通知、多个pet pack/实例与两套对外API。[功能说明](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/FEATURES.md)、[配置说明](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/CONFIG.md)。本项目把已授权AI生成/Job状态映射为工作动画，状态来自真实事件，不能把播放成功动画当Job成功。待办/通知复用已有中心的授权事件，宠物睡觉不抑制真正的安全告警/维护入口。多实例通过同一角色包和独立实例ID管理，余额/聊天/素材跨用户隔离；没有已授权AI操控者，不复刻上游“取锁自动叫醒”的外部控制权限。

上游 README 的 HTTP 接口是本机无鉴权，不能复制到本面板。所有宠物状态/配置/生成/余额通过BFF认证和资源授权；页面内总线只接受受控事件，不接受扩展任意执行代码。

## 6. 数据、权限与安全契约

角色管理使用 `tavern_characters`。单角色聊天使用 `tavern_conversations` 和 `tavern_messages` 及各自的 EF 迁移。统一供应商、用途绑定、Live2D 动作目录及 cue 的完整字段、用例和权限见[后续契约](AI_PROVIDERS_LIVE2D.md)。

| 标识 | 关键持久事实与约束 |
| --- | --- |
| DM-AI-CHARACTER / PERSONA / WORLD / ENTRY / PROMPT / PROFILE | UUID、ownerSubject、版本、作用域/显式共享授权、关联资源；Persona只是角色扮演身份。连接profile只存Secret引用，模板/未知兼容字段保留并验证版本 |
| DM-AI-PROVIDER / CONNECTION / MODEL / CAPABILITY / PURPOSE-BINDING | 集中配置、真实wireModelId/协议/启停/能力与用途外键、owner/授权、Secret引用和版本；看板娘与全部酒馆用途共享解析，生成冻结实际来源 |
| DM-PET-ACTION-CATALOG / CUE / PLAYBACK-LEASE | 包版本/语义动作与资源摘要、原生成/消息/段/序号/期限/取消、客户端回报与多标签去重；不持久化逐帧骨骼参数 |
| DM-AI-CONVERSATION / MESSAGE / CANDIDATE / CHECKPOINT | owner、角色/群成员、父分支/检查点、稳定顺序、消息/候选版本与上下文排除；约束跨用户外键归属，消息内容是私有业务数据，不写审计 |
| DM-AI-GENERATION / EVENT / TOOL-CALL | 原登录/权限版本、幂等键、模型与提示快照哈希、供应商请求ID、状态/序号/租约/取消、用量事实；唯一owner+幂等键，事件序号唯一，正文分块有保留上限 |
| DM-AI-DOCUMENT / CHUNK / INDEX / MEDIA | owner、来源/许可、内容摘要/字节/格式、引用计数、向量模型/维数/索引版本、索引任务；NVMe私有对象，清理不误删仍被聊天引用素材 |
| DM-AI-EXTENSION / VERSION / GRANT | 固定源commit/摘要、许可与依赖、协议/能力、权限审核、安装启停/更新/失败；不能只保存任意manifest JSON当作已实现 |
| DM-PET-PACK / INSTANCE / PREFERENCE / STATE | 包版本/许可/素材摘要、owner/角色绑定、大小/安全位置/物理/模型开关；sleep intent及单调版本/事件，临时逐帧坐标不入库不产生日志风暴 |
| DM-AI-BALANCE-SNAPSHOT | owner、连接/账户引用、money/points/window-quota类型、精确数值/单位、可空总额、窗口/重置/采样时间、Supported/Unknown/Stale/Error；不存账户凭据 |

Valkey只存可重建快照、去重/租约/限流/连接心跳，锁丢失不代表生成或付费请求未发生。所有稳定模型用EF migration与真实PG约束，不能用缓存、前端localStorage或一个大JSONB取代关系与归属；聊天正文/提示词/附件/密钥不放localStorage。

角色列表和编辑器位于 `/ai/characters`，早期入口 `/tavern/characters` 跳转至该页面。配置项 `WHALEDECK_TAVERN_USE_GROUP_IDS` 接受以逗号分隔的 Authentik 组 UUID，空值时酒馆不开放。请求经现有 BFF 会话、实时身份和组授权检查，按照本人身份查找角色。创建和复制使用客户端固定 UUID，修改、复制及删除核对版本。删除清除正文，保留编号墓碑以拒绝迟到的创建。操作审计仅记录资源标识等操作事实。

酒馆聊天位于 `/ai/chat/:conversationId?`，角色编辑器可打开该角色的聊天档案。档案和消息均按 Authentik Subject 隔离，数据库以同时包含所有者与编号的外键核对归属。角色开场白在新建档案时保存为首条角色消息。用户可重开或改名单角色档案，保存发言，对消息编辑、复制、移动、删除和排除出上下文。档案删除会清除标题和消息，保留编号以拒绝迟到的重试。聊天写入核对档案版本，读取较早消息时也核对原版本。审计记录操作者、操作和档案编号。聊天页现在保存历史及排除标记，实际生成和群组后续接入。[上游聊天操作](https://docs.sillytavern.app/usage/chatting/)

在单角色聊天中从指定消息创建分支，会复制截至该消息的已保存历史并打开新档案。命名检查点使用同一复制规则，保存后仍留在父聊天。分支和检查点的父档案编号绑定同一账号，父聊天改名后仍可返回。派生档案拥有独立消息编号及排序，保留内容、时间和排除标记。删除父聊天后，派生档案仍可打开，页面显示父聊天已删除。创建操作会核对源版本，整个复制在同一事务内提交。[上游分支与检查点](https://docs.sillytavern.app/usage/core-concepts/chatfilemanagement/#checkpoints)

聊天页可下载 UTF-8 纯文本。服务端按完整消息顺序导出标题、发言者和正文，包含已排除出上下文的记录。导出会校验用户权限和档案版本，并在一致数据库快照内读取。单份导出上限为 16 MiB。该格式用于阅读和保存。

选定角色后，可导入以头记录开头、逐行存放消息的 JSONL 文件，每份最多 16 MiB 和 10000 条消息。已保存的聊天可按当前版本导出同一格式。消息的 `mes`、`is_user`、日期及 `extra.isSmallSys` 映射到私有记录，空消息也保留。原始头记录和消息附加字段用于再次导出，编辑后的正文和排除标记会覆盖相应字段。角色归属来自当前账号和显式所选角色，导入文件的分支等关联信息只作来源资料保存。重复提交同一文件及新档案编号返回已创建档案，损坏文件在写入前拒绝。媒体、候选选择及其他配置按对应功能继续接入。[上游聊天格式](https://github.com/SillyTavern/SillyTavern/blob/release/src/endpoints/chats.js) · [聊天导入导出](https://docs.sillytavern.app/usage/core-concepts/chatfilemanagement/)

JSON 角色卡支持 V1、V2 和 V3.0 导入。V1 和自建角色导出为 V2，V3.0 保留版本。角色编辑字段存入现有列，原卡其余字段单独保留，供复制和导出恢复。JSON 文件上限为 2 MiB，保留的卡片元数据上限为 512 KiB。替换需要确认并核对原角色版本，删除同时清除卡片元数据。配置项 `WHALEDECK_TAVERN_TRANSFER_GROUP_IDS` 授权导入和导出，调用者同时需要酒馆使用权限。保留的元数据在当前阶段用于往返传输，后续生成和世界书流程再按各自条目接入。[角色卡 V1 规范](https://github.com/malfoyslastname/character-card-spec-v2/blob/main/spec_v1.md) · [角色卡 V2 规范](https://github.com/malfoyslastname/character-card-spec-v2/blob/main/spec_v2.md) · [角色卡 V3 规范](https://github.com/kwaroran/character-card-spec-v3/blob/main/SPEC_V3.md)

PNG/APNG 卡片使用 `tEXt` 中的 `chara` 或 `ccv3`，两者同时存在时优先读取 `ccv3`。旧关键字中的 V3 对象按内部规范版本读入，导出使用标准 V3 关键字。服务验证图块校验和、尺寸、帧控制、解压结果与索引色，并以重新编码的像素和动画帧保存图像。文件上限为 12 MiB，保存图像上限为 8 MiB，解码扫描线总量上限为 64 MiB，动画上限为 120 帧。纯文字角色使用透明底图导出 PNG。旧版 V3 内嵌文件和 JSON 的 Base64 附件可以随角色卡导入。[上游 PNG 卡片读取实现](https://github.com/SillyTavern/SillyTavern/blob/release/src/character-card-parser.js) · [PNG/APNG 规范](https://www.w3.org/TR/png-3/)

CHARX 使用根目录的 `card.json` 和相对路径的附加文件。归档上限为 24 MiB，附件解包后最多 96 个文件、合计 16 MiB，单个文件上限 8 MiB。服务验证便携的 ASCII 路径、重名与目录冲突、可解压大小和 CRC，并把验证后的文件存进角色私有数据。附加文件随鉴权下载归档交付，主要 PNG/APNG 图标通过图像验证流程。角色字段、图像、附件和版本在同一数据库事务提交。复制保留附件，删除清除附件，普通字段编辑保留当前图像和文件。JSON 卡片替换保留原图像，提供可用的内嵌主图标时更新图像。超出 JSON 或 PNG 可表示范围的角色卡可用 CHARX 完整下载。[Character Card V3 格式](https://github.com/kwaroran/character-card-spec-v3/blob/main/SPEC_V3.md)

角色管理页提供从链接导入和显式替换。首批来源为 `raw.githubusercontent.com`、`files.catbox.moe` 和 `cdn.discordapp.com` 上的 HTTPS JSON、PNG、APNG 和 CHARX 卡片直链。服务器下载前检查当前授权和目标版本，逐跳校验域名及实际连接地址，等下载完成后再次核对当前授权。下载复用同一套格式验证和数据库保存流程，超时或文件无效时保留已保存角色。部署通过 API 专用出口连接批准的卡片来源，容器仍由 Gateway 访问。[上游直链来源配置](https://github.com/SillyTavern/SillyTavern/blob/release/default/config.yaml)

角色管理页也接受 Chub、RisuRealm、Pygmalion 与 AI Character Cards 的公开角色页，以及 Perchance 的角色分享链接。Chub 使用社区提供的带角色元数据的 PNG，RisuRealm 使用非商业下载入口，Pygmalion 从导出数据读取角色并从批准的头像主机获取 PNG，AI Character Cards 使用数字 ID 的 SillyTavern 下载入口。Perchance 的 gzip 数据在解压大小限制内转换为标准角色卡，保留公开开场、角色说明和头像引用。角色来源地址固定为各自的下载入口，跨来源的跳转受限。上游限流会在角色页提示，已保存版本继续可用。[SillyTavern 社区来源](https://github.com/SillyTavern/SillyTavern/blob/release/public/scripts/templates/importCharacters.html) · [AI Character Cards 角色页](https://aicharactercards.com/cards/147)

角色编辑页可预览、上传和移除私有 PNG/APNG 头像，文件上限为 8 MiB。只有酒馆使用权限的角色所有者可操作头像，完整角色卡导入导出仍要求传输授权。改名保留头像，复制产生独立头像。系统启用减少动态效果时，页面使用 APNG 的默认静帧。原角色卡的内嵌主图在替换或移除后保留为附加图像，CHARX 导出使用当前头像作为主图。

角色所有者可以编辑创作者、角色卡版本、创作者备注和内嵌标签。备注输入框保留原始换行和标记。按需预览通过 Marked 解析 Markdown，再以 DOMPurify 限定 HTML 元素和属性。预览支持常用文字格式、列表、表格、代码和 HTTP(S) 链接，外部图片与其他自动加载资源会在预览生成时移除。预览最多显示 32000 个字符，并提示已截短的长备注。普通保存只更新用户改动的资料字段，显式清空会覆盖原值。内嵌标签按原顺序导出，编辑时最多接受 64 个标签，每项最多 80 字符，比较时忽略大小写和首尾空格。JSON、PNG/APNG 和 CHARX 导出使用同一份资料。复制保留资料，替换使用新卡资料。角色卡格式版本与内容版本各自保留。[上游创作者资料说明](https://docs.sillytavern.app/usage/core-concepts/characterdesign/#creators-metadata) · [Marked](https://github.com/markedjs/marked/releases/tag/v18.3.0) · [DOMPurify](https://github.com/cure53/DOMPurify/releases/tag/3.5.1)

角色库支持私有收藏和标签，包含及排除筛选可与名称或标签搜索、仅收藏和排序同时使用。收藏和标签单独保存，保留编辑器中未提交的内容。角色所有者可主动把内嵌标签并入角色库，角色卡导出只携带内嵌标签。复制会独立保留分类，替换卡片内容会保留原有分类。新角色记录创建时间，历史角色的创建时间以迁移前最后编辑时间回填。分类和角色卡的访问均受角色所有权和酒馆权限控制。[上游角色库](https://docs.sillytavern.app/usage/characters/) · [上游标签说明](https://docs.sillytavern.app/usage/core-concepts/tags/)

角色列表的批量分类可跨页选中最多 100 个角色，统一收藏、取消收藏、添加或移除指定标签，也可清除全部或共有的库标签。采纳内嵌标签时，可以选择全部符合长度和格式要求的标签，或仅采纳自己角色库已有的同名标签。已有的分类、重复名称和交集均按忽略大小写的方式比较。服务器校验全部角色的所有权及版本，再一次保存。任一角色的版本冲突或标签超限都会取消整批操作。

标签管理可在自己的全部角色中重命名或移除标签，重命名到已存在的名称会合并重复标签。移除需要确认。重命名会更新当前筛选，移除会清除该标签的筛选条件。批量修改及标签管理均保留角色卡资料和编辑中的正文。

标签布局保存前景色、背景色、筛选器顺序和文件夹类型。开放文件夹的角色仍显示在首页，封闭文件夹的角色默认隐藏，可以从对应文件夹或显式标签筛选进入。文件夹与筛选均由服务端分页查询处理，标签中的通配符按原字符匹配。

开启「导入前选择内嵌标签」后，JSON、PNG/APNG、CHARX 和链接导入可在保存前查看合法的卡片标签。选择器按当前账号角色库已有和新增标签分组，支持逐项选择、选择已有、选择全部及清空。确认后，选中的标签合并到私有角色库，角色卡保留原始内嵌标签。取消会清除未提交的预览。预览绑定 Authentik 登录会话及目标角色，十分钟后到期。链接只在预览时下载一次，确认时沿用已校验的角色卡内容。替换会校验预览绑定的角色版本、重新核验传输权限，并保留原角色收藏及已分配的库标签。[上游角色卡导入标签行为](https://docs.sillytavern.app/usage/core-concepts/tags/#importing-tags-when-importing-character-cards)

角色编辑器可用 `cl100k_base` 或 `o200k_base` 统计已保存的卡片文本。常驻文本包括名称、描述、性格和场景。开场白、备选问候及示例对话各有小计，卡片总量是各文本字段分别计数后求和。库列表可按所选词表对匹配角色分页前做升降序排序。发布包内置词表，计数可离线完成。旧记录在首次需要排序时补计，原角色版本和编辑时间保留。运行时消息、模板、世界书和供应商用量属于聊天统计。[上游角色文本说明](https://docs.sillytavern.app/usage/core-concepts/characterdesign/) · [Microsoft 分词包](https://packages.nuget.org/packages/Microsoft.ML.Tokenizers/3.0.0)

角色库可按现存聊天档案数或最近聊天排序，角色编辑器可查看这两个值。创建档案和追加发言更新最近活动。删除档案后，统计按其余档案重新计算。所有统计使用当前账号的真实档案，服务端在应用角色筛选后排序分页。没有档案的角色显示零份聊天，在最近聊天排序中排在有活动的角色之后。

具备角色卡传输权限的用户可下载版本化 JSON 分类备份。文件携带布局及每个现有角色的编号、收藏和私有标签。恢复前确认，服务器按布局版本和角色所有权执行原子更新。已删除、缺失或无权访问的角色会跳过，页面显示更新与跳过数量。分类备份上限为 7 MiB 和 10000 个角色。角色正文、头像、内嵌资料和附件保持各自的角色卡导入导出流程。

工作站依赖出站代理时，在部署环境中设置 `WHALEDECK_TAVERN_CARD_EGRESS_PROXY` 为 API 容器可达的受信 HTTP CONNECT 代理地址。服务向代理提交已经校验的公网 IP，并以原卡片域名校验 TLS。该配置接受无凭据的代理地址。

两项原生验收在无网络 PostgreSQL 容器内应用了迁移。持久化用例涵盖跨用户拒绝、版本冲突、会话撤销、改名、复制、删除和审计脱敏。HTTP 用例接通真实 ASP.NET Core 控制器、BFF 服务端 Cookie、Origin、CSRF 与 PostgreSQL，身份目录由测试夹具提供。生产构建浏览器用例使用本地 API 夹具覆盖窄屏和桌面的编辑流程及拒绝态。

`64c95e15` 的角色管理随后通过隔离来宾中的真实 Authentik 组授权和安装态浏览器验收。隔离来宾验证了跨用户拒绝、组外拒绝和组撤销对原会话的影响。JSON 角色卡传输、新页面入口及生成流程仍按对应版本和任务继续验收。[离线升级与浏览器证据](qa/INSTALLATION_HEADLESS_VM.md#酒馆角色与-authentik-组授权)

权限设计：`PERM-AI-USE`为显式授权能力，`PERM-AI-READ-OWN/EDIT-OWN/GENERATE/IMPORT-EXPORT`验证资源与允许的模型；`PERM-AI-CONFIGURE-SERVICE/EXTENSION-MANAGE/SHARE`为独立管理动作；`PERM-PET-CONFIGURE-OWN/STATE-OWN`与`PERM-AI-BALANCE-READ-OWN`仅本人绑定资源。管理员通过独立已审计的恢复流程管理孤儿数据，不能冒充原用户继续调用其私有连接。授权/停用/撤权复用Authentik+BFF，流式期间和Worker发起前复核，过期/退出清空页内私有状态。

角色卡/世界书/脚本/模型输出都是不可信数据：安全Markdown/代码渲染、DOM消毒；自定义CSS限定聊天工作面，不能遮盖平台确认/身份。Regex有超时和输入预算，宏/脚本有步数/深度/时间/内存限制；恶意正则/递归/工具循环不能拖垮API。工具schema、被授权资源、每次调用及结果有审计；运维写操作仍走原Application计划/确认/Job/Agent保护，提示注入不能取得Secret或把角色台词当用户授权。

导入角色卡PNG/JSON、JSONL、ZIP、媒体/文档和Git扩展须限制大小/解压比/文件数/媒体解码/路径与符号链接，先完整验证再原子提交，失败保留有效旧版本。私有媒体的GET/HEAD/Range同样检查资源归属，签名链接短时且绑定对象/用途，不因静态资源缓存泄漏他人附件。网页抓取/链接导入/模型自定义URL/余额自定义适配均防SSRF与DNS重绑定；默认拒绝元数据/回环/未授权内网，管理员显式批准的内部模型地址单独允许；每跳重验、域名/协议/目的端受控，凭据不随重定向跨主机转发。

## 7. 完整扩展生态与依赖落地

14 随包模块按原功能在C#/Vue内置重构，覆盖Assets、Data Bank、Caption、Connection Profiles、Expressions、Gallery、Summarize、Quick Replies、Regex、Image Generation、Token Counter、Translation、TTS、Vectors。66目录扩展逐项确定固定提交/许可、前端DOM/事件/宏/命令、服务端API、外部服务与存储依赖，再实现**等效功能或受控兼容适配**并做原有数据导入验证；两种路线均在账本记录差异，不声称原包二进制/JS可直接兼容。

原浏览器扩展依赖jQuery/DOM或服务器插件依赖Express/Node，C#不能直接加载。前端扩展应迁为Vue受控组件或独立源沙箱页+显式消息协议，不能注入主页面全局；沙箱不共享BFF Cookie/存储，消息校验来源/实例/请求ID与能力，CSP和sandbox权限不能组合成同源逃逸。后台代码runner非root、只读根、无Docker/Agent/socket/宿主目录、限制出站、CPU/内存/进程数/时间和可写工作域。动态路由通过BFF注册的受控命名空间转发与授权，扩展不能覆盖登录/管理接口。安装/启停/更新/删除有版本、任务锁、依赖预检、失败恢复与审计；不在生产启动时拉取main或npm浮动依赖。

实际依赖计划：

| 能力 | 依赖与部署验收 |
| --- | --- |
| 核心 | .NET10/EF、现有PG/Valkey、同源Gateway；每个新库/镜像锁版本/摘要与SBOM，空环境和升级验证；不新增酒馆原生账号 |
| 文本与分词 | 至少实际授权的Chat与Text Completion后端；固定tokenizer词表/模板与模型能力。不能只依赖一个订阅CLI承诺全部采样/多模态功能 |
| RAG与转换 | 真实embedding、向量存储方案/索引迁移、PDF/ePUB/HTML/Office转换沙箱；实现前确定版本/许可，未装LibreOffice或服务端插件不能宣称Office可用 |
| 图片/语音 | 实际选定的视觉/绘图（含ComfyUI工作流）/TTS/STT，按条件单独部署、健康/认证、禁网/超时/取消；模型文件、GPU和音频设备不自动授予 |
| 动画/立绘 | 带许可/摘要的Live2D模型/Core/SDK/动作/表情/物理包及真实页面，AI结构化动作执行与恢复必须验收；视频/立绘/VRM仍按清单各自验证，不能替代正常对话页Live2D |
| 余额与可选桥接 | 实际供应商查询或额度协议、Secret引用、出站策略、缓存/退避；不支持查询则明确状态，支持适配仍须凭真实账户验证。Codex等登录仅在专用隔离工作域，不复制宿主开发配置 |

数据/媒体/运行缓存放NVMe，HDD保存一致性备份及校验清单；备份包含SQL、角色版本、世界书、预设、聊天与媒体引用、pet pack配置、Secret恢复引用说明和索引来源，向量可重建部分明确区分。隔离恢复后再切换，失败不覆盖有效数据；Secret恢复经专用受控通道，绝不把明文放普通导出包。内部服务不发布宿主端口，只有Gateway/BFF访问，出站代理和离线资源包单独测试。

许可事实：[酒馆LICENSE](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/LICENSE)为AGPLv3；[dsh-pet LICENSE](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/LICENSE)代码为MIT，但[README许可说明](https://github.com/PC2005-cloud/dsh-pet/blob/3ec5f5f20db0aac55d8bd616b7f634cfdb4b44e4/README.md#许可)对动画/提示词/源视频另列非商用，形象列CC BY-NC-SA 4.0。C#重写不自动消除复制/改编源码的许可义务；逐组件记录来源/修改/NOTICE/对应源码交付方式与实际分发要求。优先参考机制并使用已获授权的zilii自有角色包；本轮未复制上游形象/动画，素材取得及许可确认是待完成依赖。

## 8. 分批实施及真实验收门槛

| 子任务 | 依赖与交付内容 | 必须取得的验收证据 |
| --- | --- | --- |
| DEV-AI-001 | 固定272项/模型能力与扩展提交、参考Cindy的统一供应商/用途/Secret配置、Live2D动作契约、数据/权限/migration与许可 | 每项有固定输入/输出及验收组，真实PG/Valkey迁移/并发/隔离；设计登记不算功能通过 |
| DEV-AI-002 | C#统一供应商配置/模型发现测试/能力与用途绑定、酒馆生成/事件、角色/Persona/完整聊天与Vue页面 | 上游数据导入/双向导出、授权真实模型、流式停止/继续/断线/刷新/重启、两用户拒绝 |
| DEV-AI-003 | 世界书/提示模块/模板/tokenizer/采样/调试、宏/Regex/STscript/Quick Replies | 固定上游实例差分与黄金用例；最终提示、顺序/预算/边界、恶意输入与脚本限制；原生配置实际改变请求 |
| DEV-AI-004 | 资料/RAG/总结/翻译/图片/语音/立绘/Live2D/VRM及14随包模块 | 实际转换/embedding/检索、媒体生成/识别/播放、模型条件与失败；独立存储核验与相关Vue页面 |
| DEV-AI-005 | 66扩展逐项源码/许可/依赖审计、功能迁移/隔离适配、生命周期页面 | 每条ST-ADDON的固定版本、外部依赖、正常功能/权限/失败恢复/更新和卸载证据；未审核项保持待实现 |
| DEV-AI-006 | Vue Live2D看板娘对话页、统一酒馆AI与结构化动作/表情、模型包/物理/碎碎念/聊天/工作状态/睡眠 | PET-ANIM/PHYS/WHISPER/CHAT/SLEEP及PET-L2D-001..008真实模型/页面交互、跨页/多标签/退出/减少动画；资产解码及实际模型链路 |
| DEV-AI-007 | C#余额/额度适配、隐私/预算/刷新与动画 | PET-BALANCE：真实数值与供应商响应核对、unknown/不支持/过期/429、币种/窗口/无分母、不泄密与睡眠去重 |
| DEV-AI-008 | 全依赖安装升级、备份恢复/离线包、负载/故障/页面与master交付门禁 | 272 ST+6 PET及AI-PROVIDER/PET-L2D子门槛逐项签收、真实身份/实际依赖/SQL/文件/UI证据、部署来源一致、HDD恢复和新机；保留失败与修复记录 |

按当前P1/P2进度衔接安排，方案/契约先登记；功能按批次直接实现前后端，不先交原型或以最小聊天链路替代完整范围。每批可独立发布/修复；dev失败继续修复并覆盖，不自动回滚。上游孤立运行可用于对照测试，不作为最终产品依赖或“已完成C#重构”的证据。

统一验收组：

- **A-IDENTITY**：匿名401、未授权/跨用户403、CSRF/Origin、原登录退出/撤权/两小时期限、缓存与身份服务故障；普通用户只用本人授权AI，不读管理员运行数据。
- **A-SEMANTICS**：固定ST实例+输入/时钟/随机种子/模型响应的差分测试，覆盖每个ST ID及字段、导入导出/升级。概率和浮点/分词差异制定容差，不能“看起来差不多”即通过；保留真实外部请求验收。
- **A-RECOVERY**：请求前/远端发出后/部分流/落库前后取消、网络断开、API/Worker/runner重启、PG/Valkey/模型不可用、磁盘满与版本冲突；不重复扣费、不丢持久终态、未知结果诚实呈现。
- **A-DEPENDENCIES**：记录真实服务/模型/镜像摘要/原生库/素材版本、健康/认证/实际输出与清理；夹具和模拟服务只计协议测试。没有所需依赖/凭据的条目保持待条件，不作为最终通过。
- **A-UI**：真实Authentik→Vue配置/操作→C#→真实模型/文件/数据库/外部服务，全链请求ID和脱敏截图；320/1045/1440/1920px明暗/系统主题、触摸/键盘/焦点/读屏/减少动画/隐藏页/多标签，睡眠无骚扰、宠物不遮确认。
- **A-DELIVERY**：后端/前端必要检查、真实PG/Valkey、浏览器回归、供应商能力矩阵、负载/持续内存与解码预算、受控日志/审计、NVMe/HDD恢复/安装升级及源码版本一致。

验收记录必须逐条写明ST/PET ID、部署commit/镜像、配置/依赖、操作者与授权类别、输入/预期/实际、正常/拒绝/故障/恢复、UI证据及限制。每条缺一项仍未签收；不能把“已纳入计划”或上游CI通过记成Whale Deck实现完成。
