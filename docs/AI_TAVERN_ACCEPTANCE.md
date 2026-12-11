# 酒馆完整功能逐项移植与验收账本

日期：2026-10-30。用户本次明确纳入范围；**以下全部待实现/验收**，不是功能完成证据。实施方案、权限/数据/失败恢复/真实依赖与页面要求见 [AI_TAVERN_MASCOT.md](AI_TAVERN_MASCOT.md)；原功能与来源见 [完整清单](research/SILLYTAVERN_FEATURE_INVENTORY.md)。

主任务编号保持59项，主要扩大P4-08、P0-08/P5-05和关联交付要求。272个ST ID=206个核心/随包能力+66个可安装扩展目录条目；14个随包目录是能力归属，不再加14项。不能用主任务数量掩盖新增范围。

同日后续细化：[统一供应商与AI驱动Live2D](AI_PROVIDERS_LIVE2D.md)要求看板娘全部AI调用经酒馆与集中供应商配置；正常对话页必须Live2D，动作/表情由AI选择、C#校验后播放。下方272个ST和6个PET父级ID保持，新增16个子验收条件，不计作额外已完成功能。

## 逐项签收方式

每一行均须有：固定源版本与精确行为、C#用例/数据与Vue入口、权限/安全、故障恢复、真实依赖、部署版本和真实页面证据。统一执行主设计的A-IDENTITY/SEMANTICS/RECOVERY/DEPENDENCIES/UI/DELIVERY六组门禁，并补下表的领域用例；C-*只标记用例归属，不代表用例已编写或执行。每个ST ID要单独填实际结果/证据链接，不允许整域批量打勾。

跨批次能力共同完成后才签收：图库/附件/向量/自动化/语音等不能因主要批次先完成就提前通过。ST-ADMIN-01..04采用Authentik/BFF等效语义而非复制本地密码与用户资料，记录差异和身份故障结果。66扩展当前只核实目录存在，逐仓库固定版本/源码/许可/依赖和功能定义仍待；全部纳入DEV-AI-005与008最终验收，不能将“未审核”改成“已兼容”。

## 领域与特定验收

| 领域 | 条目数 | 主要批次 | 领域用例组 | 特定验证内容 |
| --- | ---: | --- | --- | --- |
| CHAR | 14 | DEV-AI-002 | C-CHAR | 角色版本/PNG及JSON卡片/绑定/图库；完整字段及边界依每条原文逐项验证 |
| PER | 8 | DEV-AI-002 | C-PER | 扮演身份/默认绑定/描述注入与导出；完整字段及边界依每条原文逐项验证 |
| CHAT | 13 | DEV-AI-002 | C-CHAT | 消息/候选/继续/代写/流式/上下文排除；完整字段及边界依每条原文逐项验证 |
| HIST | 8 | DEV-AI-002 | C-HIST | 会话/分支/检查点/JSONL及媒体引用；完整字段及边界依每条原文逐项验证 |
| GROUP | 10 | DEV-AI-002 | C-GROUP | 成员/静音/轮次/发言策略与上下文；完整字段及边界依每条原文逐项验证 |
| WI | 18 | DEV-AI-003 | C-WI | 关键词/递归/概率/时效/预算/插槽与向量激活；完整字段及边界依每条原文逐项验证 |
| PROMPT | 10 | DEV-AI-003 | C-PROMPT | 提示模块/作者注释/角色/深度/生成类型；完整字段及边界依每条原文逐项验证 |
| CTX | 10 | DEV-AI-003 | C-CTX | Text及Chat模板/分词/裁剪/停止符/预算；完整字段及边界依每条原文逐项验证 |
| SAMPLE | 8 | DEV-AI-003 | C-SAMPLE | 采样字段及后端支持/拒绝/请求映射；完整字段及边界依每条原文逐项验证 |
| DEBUG | 6 | DEV-AI-003 | C-DEBUG | 真实可返回推理/概率/提示组成/计时；完整字段及边界依每条原文逐项验证 |
| API | 9 | DEV-AI-002 | C-API | 连接/模型发现/能力矩阵/Secret及请求适配；完整字段及边界依每条原文逐项验证 |
| RAG | 9 | DEV-AI-004 | C-RAG | 转换/切块/embedding/检索/注入/作用域；完整字段及边界依每条原文逐项验证 |
| MEM | 5 | DEV-AI-004 | C-MEM | 总结/更新频率/注入/翻译及实际服务；完整字段及边界依每条原文逐项验证 |
| REGEX | 6 | DEV-AI-003 | C-REGEX | 位置/顺序/显示与提示分离/超时及输入输出；完整字段及边界依每条原文逐项验证 |
| MACRO | 7 | DEV-AI-003 | C-MACRO | 宏/变量作用域/转义/命令与补全；完整字段及边界依每条原文逐项验证 |
| SCRIPT | 11 | DEV-AI-003 | C-SCRIPT | 管道/闭包/循环/快捷回复/工具与资源限制；完整字段及边界依每条原文逐项验证 |
| EXT | 10 | DEV-AI-005 | C-EXT | 事件/API/工具/schema/生命周期/隔离及差异；完整字段及边界依每条原文逐项验证 |
| IMG | 8 | DEV-AI-004 | C-IMG | 实际视觉/绘图/工作流/参数/图库；完整字段及边界依每条原文逐项验证 |
| AVATAR | 8 | DEV-AI-004 | C-AVATAR | 表情/视觉小说/Live2D/VRM实际素材与渲染；完整字段及边界依每条原文逐项验证 |
| VOICE | 6 | DEV-AI-004 | C-VOICE | TTS/STT/声音映射/播放/转换和音频依赖；完整字段及边界依每条原文逐项验证 |
| UI | 10 | DEV-AI-006 | C-UI | 原生配置/主题/移动/可访问性/快捷键与安全CSS；完整字段及边界依每条原文逐项验证 |
| ADMIN | 12 | DEV-AI-008 | C-ADMIN | Authentik等效账户/隔离/配置/数据管理/部署恢复；完整字段及边界依每条原文逐项验证 |
| ADDON | 66 | DEV-AI-005 | C-ADDON | 逐扩展固定源码/许可/依赖审计及等效功能/隔离适配；完整字段及边界依每条原文逐项验证 |

## 206个核心/随包能力

逐项“待实现；无验收”意味着C#实现、真实依赖和Vue证据均未签收。来源能力解释以固定清单及原链接为准；未知原始字段必须补源码/上游实例对照，不在移植时静默忽略。

| ST ID | 原清单能力 | 主要批次 / 用例组 | 当前结果 / 证据 |
| --- | --- | --- | --- |
| ST-CHAR-01 | 创建、编辑、删除、复制、重命名角色。 | DEV-AI-002 / C-CHAR | `64c95e15` 已通过隔离来宾安装态验收，覆盖真实 Authentik、两用户私有角色隔离、组外拒绝和现有会话的授权撤销。物理工作站复验仍待进行。[来宾证据](qa/INSTALLATION_HEADLESS_VM.md#酒馆角色与-authentik-组授权) |
| ST-CHAR-02 | 角色卡文件导入、导出、替换更新，以及支持来源的链接导入。 | DEV-AI-002 / C-CHAR | JSON V1/V2/V3.0、PNG/APNG 与 CHARX 已接通导入、明确替换及下载。原生 HTTP/PostgreSQL 验证双帧 APNG、交错 PNG、内嵌文件往返、换卡失败保留旧版本、复制和删除后的私有访问。GitHub Raw、Catbox 和 Discord CDN 直链使用同一流程，原生 HTTP 验证了下载中撤权，实际 GitHub Raw 官方样例经出站代理通过格式校验。原生产品实测从 Chub、RisuRealm、Pygmalion 和 Perchance 下载并重导出角色。AI Character Cards 的实际 PNG 样例通过解析和重导出，应用出站请求收到 429。`032f68ec` 的真实 Authentik 来宾通过约 13 MiB CHARX 上传、附件摘要、损坏替换拒绝和撤权。`5b581470` 的首条安装态下载失败，后续 `4504e17f` 的真实 Authentik 来宾验证五个社区来源均可下载、导入并重新导出，覆盖账号隔离和已登录会话撤权。原生 HTTP 验证可选标签预览、选定导入、取消及按会话隔离，链接确认使用一次下载。该改动的安装态及物理工作站验收继续进行。[CHARX 回执](qa/INSTALLATION_HEADLESS_VM.md#charx-大文件与角色卡权限) · [社区来宾记录](qa/INSTALLATION_HEADLESS_VM.md#角色社区来源导入) |
| ST-CHAR-03 | 角色头像与名称管理。 | DEV-AI-002 / C-CHAR | 私有角色支持改名、复制和 PNG/APNG 头像预览、上传及移除。头像使用独立于角色卡传输的使用权限和同一角色版本。原生测试覆盖减弱动态效果的静帧。`f96f8d15` 的真实 Authentik 来宾通过大头像上传、损坏拒绝与原版本保留、复制和移除、账号隔离及会话撤权。物理工作站安装态待验收。[来宾记录](qa/INSTALLATION_HEADLESS_VM.md#私有角色头像上传) |
| ST-CHAR-04 | 人物描述、性格摘要、场景设定。 | DEV-AI-002 / C-CHAR | 字段编辑及持久化已实现。生成上下文和安装态待验收。 |
| ST-CHAR-05 | 开场白及多条备选开场白。 | DEV-AI-002 / C-CHAR | 字段编辑、有序持久化和复制已验证。新聊天快照主开场白及全部备选，支持有序切换，改卡后旧聊天保留原快照，新聊天读取最新卡片。原生 HTTP/PostgreSQL 验证空主开场白、选择及改卡隔离。安装态复验待完成，详见 [候选记录](qa/CHAT_SWIPE_CANDIDATES.md)。 |
| ST-CHAR-06 | 示例对话。 | DEV-AI-002 / C-CHAR | 字段编辑及持久化已实现。提示构造和安装态待验收。 |
| ST-CHAR-07 | 角色备注及其插入深度、消息角色。 | DEV-AI-002 / C-CHAR | 待实现；无验收 |
| ST-CHAR-08 | 角色级主提示词、历史后指令覆盖。 | DEV-AI-002 / C-CHAR | C# 与 Vue 已接通角色卡两字段、独立私有偏好、默认回退和有界 original 嵌入。原生 HTTP/PostgreSQL 验证选择、原文导出与复制、清空、版本及超限拒绝，Chromium 验证编辑及偏好。e4f49f2e 真实 Authentik 来宾通过覆盖、原模板导出和独立回退；异常矩阵、物理工作站及实际生成继续验收。见[角色提示词覆盖](qa/TAVERN_CHARACTER_PROMPT_OVERRIDES.md)。 |
| ST-CHAR-09 | 创作者、版本、备注等卡片元数据。 | DEV-AI-002 / C-CHAR | Vue 和私有角色 API 已接通创作者、卡片版本、创作者备注和内嵌标签。原生 HTTP/PostgreSQL 验证旧客户端编辑保留资料、显式清空、标签校验、复制及 JSON/PNG/CHARX 导出。生产构建浏览器验证编辑、重开、复制和按需格式化预览，并确认外部图片发起的请求为 0。`b963cf47` 的真实 Authentik 来宾已验证格式化预览、原始备注持久化、复制和 JSON 导出。物理工作站复验待完成。[来宾记录](qa/INSTALLATION_HEADLESS_VM.md#创作者备注格式预览) |
| ST-CHAR-10 | 角色收藏、标签、筛选、搜索与排序。 | DEV-AI-002 / C-CHAR | 私有角色库已支持收藏、标签、按名称或标签搜索、组合筛选和十一种排序。卡片 token、聊天档案数和最近聊天均在服务端先对筛选结果排序，再分页。批量分类支持跨页选择、清除全部或共有标签、采纳全部或已存在的内嵌标签。标签支持全库重命名、合并、移除、自定义颜色、顺序和两种文件夹。获传输权限的用户可备份并恢复分类。原生 HTTP/PostgreSQL 验证账号隔离、并发、批量超限整批拒绝、文件夹符号匹配、过期恢复拒绝、异主角色跳过，以及两种词表使用不同排序结果。浏览器验证跨页选择、草稿保留、筛选更新、备份往返和切换排序词表。`69f1f183` 的真实 Authentik 来宾验证收藏、标签、筛选、排序和便携 JSON 导出。角色卡导入时的标签选择已通过真实 PostgreSQL/HTTP 和浏览器测试。`bccf9bdd` 的真实 Authentik 来宾也通过批量分类、标签管理和撤权。跨页标签动作、布局、备份、标签导入、卡片 token 和聊天排序的安装态复验继续进行。物理工作站验收待完成。[来宾记录](qa/INSTALLATION_HEADLESS_VM.md#私有角色库分类) |
| ST-CHAR-11 | 角色与世界书绑定、角色卡内嵌主世界书。 | DEV-AI-002 / C-CHAR | C#/Vue已接主书/有序附加连接、明确提取、JSON/PNG/CHARX当前主书内嵌及原子复制连接；未知字段、双版本、并发一致读取、解除/删除不复活和提交拒绝回滚。125真实原生、67完整生产浏览器通过；准确CI/包/实装及扫描应用和完整矩阵继续，未签收。[绑定](qa/TAVERN_WORLDBOOK_BINDINGS.md)、[内嵌与复制](qa/TAVERN_CHARACTER_WORLDBOOKS.md) |
| ST-CHAR-12 | 角色 token 占用和使用统计查看。 | DEV-AI-002 / C-CHAR | 角色编辑器可查看已保存卡片的常驻文本、开场白、备选问候及示例对话的 token，小计由 `cl100k_base` 或 `o200k_base` 本地词表计算。原生 HTTP/PostgreSQL 验证文字更新后重新计数、历史记录回填不改变内容版本、异主访问及无效词表拒绝。浏览器验证词表切换和统计查看保留草稿。隔离网络容器中的两种词表计数与独立 tiktoken 对照结果一致。角色编辑器可查询该角色现存聊天档案数和最近活动，档案删除后从统计移除。实际生成的消息 token 用量、供应商计量和此改动的安装态验收待完成。 |
| ST-CHAR-13 | 角色转换为用户 Persona。 | DEV-AI-002 / C-CHAR | C#/Vue 已接已保存名称/描述/图片转换；新建或明确选择同名覆盖，宏交换/保留需明确决定，保留源角色和编辑草稿，双版本及同事务提交核权。84 项真实 PostgreSQL/Kestrel Tavern 回归、生产构建 Chrome 专项和完整角色/聊天32场景通过；准确 CI、包、安装态与物理工作站继续，未签收。[记录](qa/TAVERN_PERSONA_CONVERSION.md) |
| ST-CHAR-14 | 角色关联图库与媒体资源【随包 Gallery】。 | DEV-AI-002 + DEV-AI-004 / C-CHAR | 待实现；无验收 |
| ST-PER-01 | 多 Persona 创建、切换、编辑与删除。 | DEV-AI-002 / C-PER | 已接通私有多项创建/编辑/移除、当前选择和历史快照。1b738eb7 的真实 Authentik 来宾通过基础管理；后续聊天/角色绑定已另接 C#/Vue，原生及窄屏复验继续，完整安装矩阵待闭合。见[核心](qa/TAVERN_PERSONA_CORE.md)和[绑定](qa/TAVERN_PERSONA_BINDINGS.md)。 |
| ST-PER-02 | 各自的名称、头像、描述与管理标题。 | DEV-AI-002 / C-PER | 名称、描述、管理标题与私有 PNG/APNG 头像已持久化。原生验证规范化、同 UUID 隔离、并发和删除；1b738eb7 实装通过上传、消息显示、刷新及移除。其余安装故障矩阵与物理工作站继续。见[头像记录](qa/TAVERN_PERSONA_AVATARS.md)。 |
| ST-PER-03 | 指定描述注入位置、深度及消息角色。 | DEV-AI-002 / C-PER | 已接通设定区、历史深度及消息角色、禁用位置的一致快照组合；作者注不存在时不注入其顶部/底部描述。作者注本体、宏、最终模型协议和安装态仍待完成。见[Persona 核心](qa/TAVERN_PERSONA_CORE.md)。 |
| ST-PER-04 | 默认 Persona。 | DEV-AI-002 / C-PER | C# 已按聊天绑定、角色连接、默认、当前项自动选择；多连接先选择，自动绑定后再进入保持。原生验证优先级与版本，窄屏验证刷新及临时选择恢复；准确版本安装态待完成。见[绑定记录](qa/TAVERN_PERSONA_BINDINGS.md)。 |
| ST-PER-05 | 绑定当前聊天或指定角色。 | DEV-AI-002 / C-PER | 聊天版本化绑定、角色连接、多个候选选择和自动绑定已接通，分支/检查点携带绑定，删除 Persona 清理并防止同 UUID 复活。原生及窄屏验证，准确版本 CI/实装和完整故障矩阵继续。见[绑定记录](qa/TAVERN_PERSONA_BINDINGS.md)。 |
| ST-PER-06 | Persona 专属世界书。 | DEV-AI-002 / C-PER | 私有Persona可连接/解除一本世界书，随配置版本核对并在移除身份时清理，重建不恢复旧连接。原生和Vue专项通过；配置备份v2已接引用/明确空连接、双版本和原子核权，v1保留旧连接，异主/已删书跳过；126原生及2生产浏览器专项通过，恢复/普通连接竞争及完整23生产浏览器通过；实际扫描/激活和准确安装态继续，未签收。[记录](qa/TAVERN_WORLDBOOK_BINDINGS.md) |
| ST-PER-07 | 历史消息身份保留，以及同步重新归属。 | DEV-AI-002 / C-PER | 已保存身份快照，复制/分支保留，支持版本化显式同步；1b738eb7 实装通过改名、切换、取消/确认同步、导出、头像与删除后名称保留。后续绑定携带和清理已另接原生，安装态及完整矩阵继续。见[核心](qa/TAVERN_PERSONA_CORE.md)和[绑定](qa/TAVERN_PERSONA_BINDINGS.md)。 |
| ST-PER-08 | Persona 配置备份与恢复；图片和聊天绑定并非全部包含在该配置备份中。 | DEV-AI-002 / C-PER | C#/Vue 已接版本化 JSON 下载、明确确认后替换、默认/偏好/角色连接往返。图片和聊天绑定不导出；同 ID 保留现有图片/引用，移除时原子清理，恢复不复活。不可用或异主角色连接跳过，配置版本防覆盖、大小/深度/字段/重复属性限制、提交前核权和无正文审计。早期83原生/14聊天场景通过；新增v2专属世界书引用、配置/连接双版本、异主/已删跳过及原子回滚，126原生（含恢复/连接竞争）及2专项/完整23生产浏览器通过，准确CI/包/安装态继续，未签收。[记录](qa/TAVERN_PERSONA_BACKUPS.md) |
| ST-CHAT-01 | 发送文本与接收回复。 | DEV-AI-002 / C-CHAT | 待实现；无验收 |
| ST-CHAT-02 | 流式显示、停止生成【外部：后端支持】。 | DEV-AI-002 / C-CHAT | 待实现；无验收 |
| ST-CHAT-03 | 重新生成与多候选答案 swipe 切换。 | DEV-AI-002 / C-CHAT | 已保存/导入的字符串候选支持 C# 权威切换、选中候选编辑及 JSONL 往返。原生 HTTP/PostgreSQL 验证版本并发、账号隔离、复制/分支快照及元数据保留；生产构建 Chromium 验证手机页面选择、刷新和空候选。重新生成管线及安装态复验待完成，详见 [候选记录](qa/CHAT_SWIPE_CANDIDATES.md)。 2026-12-11补会话提交前当前核权、整批事务回滚及读取/幂等返回复核，六专项与完整423真实原生通过，整集成1231通过/51外部依赖跳过；准确CI与新版安装态待验。[原子写入](qa/TAVERN_CONVERSATION_ATOMIC_WRITES.md)。 |
| ST-CHAT-04 | 继续未完成的回复。 | DEV-AI-002 / C-CHAT | 待实现；无验收 |
| ST-CHAT-05 | 让模型代写用户发言（Impersonate）。 | DEV-AI-002 / C-CHAT | 待实现；无验收 |
| ST-CHAT-06 | 编辑、复制、删除、移动消息。 | DEV-AI-002 / C-CHAT | 单角色聊天页已接通四种消息操作。原生 HTTP/PostgreSQL 验证复制插入原消息之后、移动后顺序持久化、旧版本拒绝和重试只写一次。安装态复验待完成。 2026-12-11补会话提交前当前核权、整批事务回滚及读取/幂等返回复核，六专项与完整423真实原生通过，整集成1231通过/51外部依赖跳过；准确CI与新版安装态待验。[原子写入](qa/TAVERN_CONVERSATION_ATOMIC_WRITES.md)。 |
| ST-CHAT-07 | 批量删除消息。 | DEV-AI-002 / C-CHAT | 可选中最多 100 条消息确认删除。原生 HTTP/PostgreSQL 验证混入其他档案消息时整批拒绝、删除后的正文不可读及旧消息 ID 不可复用。安装态复验待完成。 2026-12-11补会话提交前当前核权、整批事务回滚及读取/幂等返回复核，六专项与完整423真实原生通过，整集成1231通过/51外部依赖跳过；准确CI与新版安装态待验。[原子写入](qa/TAVERN_CONVERSATION_ATOMIC_WRITES.md)。 |
| ST-CHAT-08 | 消息排除出上下文及重新纳入。 | DEV-AI-002 / C-CHAT | 聊天页已接通排除及重新纳入，原生 HTTP/PostgreSQL 验证保存后的标记。基础上下文准备从实际历史中排除对应正文，并保留空的已纳入消息；跨页、候选变化及权限拒绝已验证。基础排除及重新纳入已在 cfea1de7 真实 Authentik 来宾复验，实际生成管线仍待完成。 2026-12-11补会话提交前当前核权、整批事务回滚及读取/幂等返回复核，六专项与完整423真实原生通过，整集成1231通过/51外部依赖跳过；准确CI与新版安装态待验。[原子写入](qa/TAVERN_CONVERSATION_ATOMIC_WRITES.md)。 |
| ST-CHAT-09 | 消息附件、图片及媒体显示【含随包扩展】。 | DEV-AI-002 + DEV-AI-004 / C-CHAT | 待实现；无验收 |
| ST-CHAT-10 | Markdown、代码块与引用等消息格式。 | DEV-AI-002 / C-CHAT | 已保存的聊天正文复用角色备注的受限 Markdown 渲染。页面支持格式化文本、代码块和引用。生产构建 Chromium 验证格式化文本、代码块和外部图片请求为零。真实来宾浏览器复验待完成。 |
| ST-CHAT-11 | 回复耗时、token 等消息信息显示。 | DEV-AI-002 / C-CHAT | 待实现；无验收 |
| ST-CHAT-12 | 自动继续、自动 swipe 等生成辅助设置【后端条件】。 | DEV-AI-002 / C-CHAT | 待实现；无验收 |
| ST-CHAT-13 | 输入快捷键、自动补全、消息显示与滚动设置。 | DEV-AI-002 / C-CHAT | 待实现；无验收 |
| ST-HIST-01 | 每个角色或群组的多个聊天档案。 | DEV-AI-002 / C-HIST | 单角色支持多个私有聊天，角色删除后保留旧档案。原生 HTTP/PostgreSQL 验证相同角色的多个档案、账号隔离和数据库的归属约束。群组档案及安装态复验待完成。 |
| ST-HIST-02 | 新建、选择、重命名、删除聊天。 | DEV-AI-002 / C-HIST | 角色库可进入该角色的档案列表。原生 HTTP/PostgreSQL 验证创建重试、重开、改名和版本约束。删除清理消息正文及标题，保留档案编号以拒绝迟到的创建。安装态复验待完成。 |
| ST-HIST-03 | 从某条消息创建分支并切换。 | DEV-AI-002 / C-HIST | 单角色聊天可从所选消息创建并打开新分支。原生 HTTP/PostgreSQL 验证复制范围、消息顺序、排除标记、编辑隔离和并发修改。生产构建 Chromium 验证创建后切换和独立编辑。安装态复验待完成。 |
| ST-HIST-04 | 创建命名检查点，保留父聊天关联。 | DEV-AI-002 / C-HIST | 生产构建 Chromium 验证保存命名检查点后留在当前聊天，可以从列表打开且刷新后依然可用。原生 HTTP/PostgreSQL 验证检查点记录父聊天编号和源版本、重试不重复创建，跨账号关联被数据库拒绝。安装态复验待完成。 |
| ST-HIST-05 | 从检查点返回父聊天。 | DEV-AI-002 / C-HIST | 分支及检查点都可按父档案编号返回。原生 HTTP/PostgreSQL 和生产构建 Chromium 复验父档案改名后能返回，删除父档案后仍可读取派生聊天。安装态复验待完成。 |
| ST-HIST-06 | JSONL 导出与重新导入，保留聊天元数据；不包含所有图片和附件。 | DEV-AI-002 / C-HIST | 单角色聊天支持上游头记录及逐行消息的 JSONL 导入和导出，16 MiB、10000 条消息上限。归属与消息顺序保存到关系表，原有聊天元数据和附加字段用于往返。原生 HTTP/PostgreSQL 验证重复提交、未知字段、空消息、旧时间文本、排除标记、编辑后导出、坏尾行整批拒绝及跨账号拒绝。生产构建 Chromium 验证选择文件、重开及下载。媒体附件、候选切换、群组与安装态复验继续按对应条目完成。 |
| ST-HIST-07 | 纯文本导出；该格式不能完整还原聊天。 | DEV-AI-002 / C-HIST | 聊天页可下载 UTF-8 纯文本，包含标题、发言者和全部已保存消息，包含被排除出上下文的消息。读取使用一致快照，校验档案版本，导出上限为 16 MiB。原生 HTTP/PostgreSQL 验证跨页消息、内容及权限、删除后的拒绝。生产构建 Chromium 验证实际下载内容。安装态复验待完成。 |
| ST-HIST-08 | 导入若干其他聊天工具的记录；Character.AI 导入另需 CAI Tools。 | DEV-AI-002 / C-HIST | C# 服务端支持 Oobabooga、Agnai、RisuAI、KoboldAI Lite 和 CAI Tools JSON。页面选择格式及 CAI 历史序号，每次导入一段。原生 HTTP/PostgreSQL 验证五类消息持久化、顺序、账号隔离、原字段导出、重试及坏记录整批拒绝；生产构建 Chromium 验证选定历史和重试保留原请求。大小/条数/非法字段测试通过。安装态复验待完成，详见 [验证记录](qa/CHAT_FOREIGN_IMPORTS.md)。 |
| ST-GROUP-01 | 建立群聊、添加/移除/排序成员。 | DEV-AI-002 / C-GROUP | 待实现；无验收 |
| ST-GROUP-02 | 成员静音及强制指定发言。 | DEV-AI-002 / C-GROUP | 待实现；无验收 |
| ST-GROUP-03 | 手动选择发言者。 | DEV-AI-002 / C-GROUP | 待实现；无验收 |
| ST-GROUP-04 | 自然顺序：名字提及、健谈程度与随机选择。 | DEV-AI-002 / C-GROUP | 待实现；无验收 |
| ST-GROUP-05 | 按成员列表顺序发言。 | DEV-AI-002 / C-GROUP | 待实现；无验收 |
| ST-GROUP-06 | 池化顺序，优先选择本轮未发言成员。 | DEV-AI-002 / C-GROUP | 待实现；无验收 |
| ST-GROUP-07 | 自动对话及允许角色回应自身。 | DEV-AI-002 / C-GROUP | 待实现；无验收 |
| ST-GROUP-08 | 群组场景覆盖。 | DEV-AI-002 / C-GROUP | 待实现；无验收 |
| ST-GROUP-09 | 轮换注入当前发言者卡片，或拼接成员卡片。 | DEV-AI-002 / C-GROUP | 待实现；无验收 |
| ST-GROUP-10 | 拼接时配置静音成员参与、前后缀；共享群聊历史。 | DEV-AI-002 / C-GROUP | 待实现；无验收 |
| ST-WI-01 | 世界书与条目创建、编辑、排序、导入、导出。 | DEV-AI-003 / C-WI | C#/Vue已接私有世界书及条目创建、编辑、复制/排序、标准entries对象JSON导入导出、未知字段保留；版本/预算/墓碑、明确替换及草稿恢复。真实PostgreSQL/Kestrel Tavern103项、生产构建世界书/布局28场景及最终世界书5场景通过；准确CI/包/实装、其他导入格式和完整矩阵继续，未签收。[记录](qa/TAVERN_WORLDBOOK_MANAGEMENT.md)  追加长书名最大120字符的320/390/1440修复及条目共享双标签页版本冲突、旧值保留和清理，五专项及完整关联51/51通过5.9分钟；本批准确实装仍待。[共享QA](qa/TAVERN_WORLD_ENTRY_INSTALLED_QA.md) |
| ST-WI-02 | 全局、角色、Persona、单次聊天四类绑定范围。 | DEV-AI-003 / C-WI | C#/Vue已接全局、角色、Persona和聊天私有连接、双版本、主书独立选择、删除清理、Persona重建不恢复旧引用及分支/检查点/JSONL保留。四类来源及主书已进入同一RepeatableRead上下文快照，去重、摘要和16MiB组合预算已接；111真实原生及3生产浏览器专项通过。扫描/激活、准确CI/包/实装及完整矩阵继续，未签收。[绑定](qa/TAVERN_WORLDBOOK_BINDINGS.md)、[来源快照](qa/TAVERN_WORLDBOOK_CONTEXT.md) |
| ST-WI-03 | 条目内容、标题/备注、启用开关。 | DEV-AI-003 / C-WI | C#/Vue已保存条目内容、标题、启用开关，真实数据库与生产构建浏览器验证持久化、编辑/导出和冲突草稿。扫描应用与准确安装态继续，未签收。[记录](qa/TAVERN_WORLDBOOK_MANAGEMENT.md) |
| ST-WI-04 | 多个关键词、正则表达式关键词。 | DEV-AI-003 / C-WI | C#初始多关键词/ECMAScript正则检查已接同一私有快照及Vue单独检查；39关键词+10缓冲固定上游黄金结果、135原生及73生产浏览器通过。宏展开、完整激活/注入和准确CI/包/实装继续，未签收。[记录](qa/TAVERN_WORLD_KEYWORD_SCAN.md) |
| ST-WI-05 | 辅助过滤词及 AND/ALL/NOT 等匹配逻辑。 | DEV-AI-003 / C-WI | C#初始扫描已区分AND ANY、NOT ALL、NOT ANY、AND ALL，并在真实HTTP/生产UI显示命中与辅助条件未满足。135原生/73浏览器通过；完整激活与实装继续，未签收。[记录](qa/TAVERN_WORLD_KEYWORD_SCAN.md) |
| ST-WI-06 | 常驻条目、关键词激活及概率触发。 | DEV-AI-003 / C-WI | 实现中；初始检查区分禁用、常驻与关键词。另新增C#单次尝试概率/预算组件，826固定源逐轮对照，真实分词/宏/导入往返及失败边界已验证；已串递归与最少激活协调器；最终注入及模型请求尚待，不算完整生成。[初始检查](qa/TAVERN_WORLD_KEYWORD_SCAN.md)、[选择组件](qa/TAVERN_WORLD_SELECTION.md) 概率开关/小数已接原生条目Vue和真实HTTP保存、导出及C#同快照消费，235原生通过；完整生成仍待。 [条目配置](qa/TAVERN_WORLD_ENTRY_OPTIONS.md) |
| ST-WI-07 | 大小写与完整词匹配。 | DEV-AI-003 / C-WI | 全局私有配置与条目继承/覆盖已接C#/Vue，ECMAScript大小写及完整词经固定上游黄金结果、135原生及73生产浏览器通过；完整管线与准确实装继续，未签收。[记录](qa/TAVERN_WORLD_KEYWORD_SCAN.md) |
| ST-WI-08 | 扫描消息深度、是否包含名字、附加匹配来源。 | DEV-AI-003 / C-WI | 消息深度0–1000、名称和六类附加来源已接私有配置、条目覆盖及同一RR快照。135原生含设置/书并发一致读取及扫描租约、73浏览器通过；递归/完整生成与准确实装继续，未签收。[记录](qa/TAVERN_WORLD_KEYWORD_SCAN.md) |
| ST-WI-09 | 递归激活、最大递归步骤。 | DEV-AI-003 / C-WI | 实现中；C#已串来源/过滤/关键词/组/概率/预算与递归、最少激活、延迟层级，581固定源逐轮对照、16专项及最终214原生通过；全局递归/步数/最少激活已接私有保存与Vue及同快照消费，最终235原生通过；完整时效、最终模板/模型请求与准确实装未完成，未签收。[递归编排](qa/TAVERN_WORLD_ACTIVATION.md)、[全局配置](qa/TAVERN_WORLD_ACTIVATION_SETTINGS.md) 条目递归开关及延迟层级已接Vue/私有持久化，保留旧布尔值，235原生通过；完整生成及权威时效仍待。 [条目配置](qa/TAVERN_WORLD_ENTRY_OPTIONS.md) |
| ST-WI-10 | 插入顺序、位置、深度及 system/user/assistant 角色。 | DEV-AI-003 / C-WI | 实现中：八类位置、通用历史注入与示例块已对照；完整模板/生成/配置/准确实装仍待，见[位置组件](qa/TAVERN_WORLD_PLACEMENT.md) |
| ST-WI-11 | Outlet 命名插槽注入。 | DEV-AI-003 / C-WI | 实现中：命名汇总/单次宏替换及特殊名数据保留已对照；完整宏/请求及实装仍待，见[位置组件](qa/TAVERN_WORLD_PLACEMENT.md) 命名插槽名称已接Vue，真实HTTP配置及C#大小写/位置覆盖/原文保持组合通过；完整宏、请求及准确实装仍待。 [条目配置](qa/TAVERN_WORLD_ENTRY_OPTIONS.md) |
| ST-WI-12 | 多来源世界书的合并优先策略。 | DEV-AI-003 / C-WI | 实现中；三种私有优先策略已接C#初始扫描与Vue，按固定上游去重、来源优先及稳定顺序。480固定源黄金、161原生及54生产浏览器通过；7d1e0057准确CI全13项、原始899浏览器和732文件包通过，实装与最终激活管线继续。[来源排序](qa/TAVERN_WORLD_SOURCE_ORDER.md) |
| ST-WI-13 | token/百分比预算、最少激活数、溢出提示。 | DEV-AI-003 / C-WI | 实现中；C#单次尝试组件已实现百分比/cap、严格token边界、溢出和绕过及跨轮状态，826固定源逐轮对照与真实分词通过；递归/最少激活组件另有581固定源及214原生通过；百分比/cap/最少激活与溢出提示偏好已接私有HTTP/Vue，235原生通过；生成期提示、完整模板/请求及准确实装仍未完成，未签收。[选择组件](qa/TAVERN_WORLD_SELECTION.md)、[全局配置](qa/TAVERN_WORLD_ACTIVATION_SETTINGS.md) 条目ignoreBudget已接Vue，真实HTTP与实际分词验证明确绕过cap；生成期提示、完整请求及准确实装仍待。 [条目配置](qa/TAVERN_WORLD_ENTRY_OPTIONS.md) |
| ST-WI-14 | 包含组、优先级、权重与组评分。 | DEV-AI-003 / C-WI | 实现中；C#已接单次尝试的概率/预算之前，389组规则及144评分固定源对照、两组重复移除差异和197原生回归通过；全局评分开关已接私有配置/Vue及协调器，权威时效、完整生成与准确实装未完成，未签收。[包含组](qa/TAVERN_WORLD_GROUPS.md)、[全局配置](qa/TAVERN_WORLD_ACTIVATION_SETTINGS.md) 条目组、优先项、权重和评分继承已接Vue及私有元数据，保留精细小数和未知字段；权威时效及完整生成仍待。 [条目配置](qa/TAVERN_WORLD_ENTRY_OPTIONS.md) |
| ST-WI-15 | 角色/标签过滤、生成类型限制。 | DEV-AI-003 / C-WI | 实现中；C#/Vue 初始扫描过滤、稳定引用与原子标签变更已接入，648固定源黄金、154原生及221生产浏览器通过；7e9d27cd准确CI全13项、原始六分片899场景及732文件包通过。独立安装脚本共用操作54项及最终五专项通过，准确实装与完整激活管线继续。[过滤证据](qa/TAVERN_WORLD_FILTERS.md) |
| ST-WI-16 | 持续、冷却、延迟等时效规则。 | DEV-AI-003 / C-WI | 实现中；条目配置已接Vue，另新增C#消息计数引擎、强指纹、RR可信快照及独立私有时效表/正式迁移，Serializable提交核对聊天/时效版本和完整上下文，预提交撤权回滚、分支复制及删除清理。119组819固定参考步骤，补取消/聊天和书籍变更拒绝后最终256真实原生通过39.0456秒。完整生成、旧档案显式迁移及准确包/实装仍待，未签收。[条目配置](qa/TAVERN_WORLD_ENTRY_OPTIONS.md)、[时效状态](qa/TAVERN_WORLD_TIMED_EFFECTS.md) |
| ST-WI-17 | 向量相似度激活【随包 Vector Storage + 外部 embedding】。 | DEV-AI-003 + DEV-AI-004 / C-WI | 待实现；无验收 |
| ST-WI-18 | Automation ID 触发 Quick Reply 脚本【随包联动】。 | DEV-AI-003 + DEV-AI-004 / C-WI | 待实现；无验收 |
| ST-PROMPT-01 | 主提示词、辅助提示词、历史后指令。 | DEV-AI-003 / C-PROMPT | C# 与 Vue 已实现账号私有配置、版本保存及上下文组合，原生 HTTP/PostgreSQL 与 Chromium 已验证。e4f49f2e 真实 Authentik 来宾通过三段设置、刷新读回和角色覆盖。完整模型请求、其余故障矩阵和物理工作站待验收。见[提示词设置](qa/TAVERN_PROMPT_SETTINGS.md)和[角色覆盖](qa/TAVERN_CHARACTER_PROMPT_OVERRIDES.md)。 2026-12-11新增Chat提示词提交前核权/原子回滚、有界读取及数组冻结，原撤权失败保留；最终417真实原生零跳过、1231整集成/45依赖跳过通过，准确CI/包/实装继续。[原子写入](qa/TAVERN_PROMPT_ATOMIC_WRITES.md)。 |
| ST-PROMPT-02 | 角色、Persona、世界书、示例对话、历史的组合。 | DEV-AI-003 / C-PROMPT | C# 已实现当前角色设定、示例对话、提示词模块及已纳入历史的一致快照，支持版本、归属、有界读取和源指纹。原生 HTTP/PostgreSQL 验证跨页、排除、选中候选及角色版本变化。基础上下文在 cfea1de7 来宾通过，模块和角色覆盖在 e4f49f2e 来宾通过；Persona 描述已接入原生一致快照，完整绑定/安装态、世界书及最终生成请求仍待完成。详见[基础上下文记录](qa/CHAT_CONTEXT_INSPECTION.md)和[提示词设置](qa/TAVERN_PROMPT_SETTINGS.md)。 |
| ST-PROMPT-03 | 提示词模块添加、编辑、启停和排序。 | DEV-AI-003 / C-PROMPT | 已接通私有持久配置与网页增删改、启停和排序，原生验证版本冲突与同时保存，Chromium 验证草稿保留和权限清理。e4f49f2e 实装通过三模块保存、停用、重排和刷新；删除、并发及恢复等安装态矩阵和最终生成接入继续完成。见[提示词设置](qa/TAVERN_PROMPT_SETTINGS.md)。 2026-12-11新增Chat提示词提交前核权/原子回滚、有界读取及数组冻结，原撤权失败保留；最终417真实原生零跳过、1231整集成/45依赖跳过通过，准确CI/包/实装继续。[原子写入](qa/TAVERN_PROMPT_ATOMIC_WRITES.md)。 |
| ST-PROMPT-04 | 模块消息角色、插入深度与相同深度排序。 | DEV-AI-003 / C-PROMPT | C# 一致快照按 system/user/assistant、深度和列表顺序组合，原生 HTTP/PostgreSQL 验证末尾、同深度、超出历史长度和重排。e4f49f2e 实装通过角色/深度配置与独立场景组合；完整同深度活跃排序等矩阵、物理及模型请求待验收。见[提示词设置](qa/TAVERN_PROMPT_SETTINGS.md)。 |
| ST-PROMPT-05 | 按普通生成、继续、代写、swipe、重生成等场景配置触发。 | DEV-AI-003 / C-PROMPT | 已实现六种场景配置与上下文模块过滤，原生 HTTP 逐场景验证，Chromium 验证触发项保存。e4f49f2e 实装通过 normal/continue/quiet 过滤；其他场景安装态及实际各生成流程仍待接入验收。见[提示词设置](qa/TAVERN_PROMPT_SETTINGS.md)。 |
| ST-PROMPT-06 | 场景、性格、世界书等内容的格式包装。 | DEV-AI-003 / C-PROMPT | 实现中；C# Instruct Story前后缀/历史位置跳过包装已按固定函数实现，1502实际原函数对照、7专项及最终386完整真实原生零跳过通过；Story String/场景/性格/世界书的完整模板渲染、保存与模型请求仍待，未签收。[Instruct格式](qa/TAVERN_INSTRUCT_FORMATTING.md) |
| ST-PROMPT-07 | 新聊天、群聊、示例对话的分隔提示。 | DEV-AI-003 / C-PROMPT | 实现中；C#示例分隔、无可解析消息回退/跳过、群名及说话者类别切换已对照，停止字符串消费Chat Start/Example Separator；1502固定源对照及386完整原生通过。新聊天/群聊分隔进入完整Text/Chat请求、配置及安装态仍待，未签收。[Instruct格式](qa/TAVERN_INSTRUCT_FORMATTING.md) |
| ST-PROMPT-08 | 群聊发言者引导、继续提示与后缀。 | DEV-AI-003 / C-PROMPT | 实现中；C#群聊名字引导、首末序列、静默/quiet-to-loud/代写预填与后缀按固定函数对照，1502样本及386完整原生通过。继续/群聊实际流程、配置与完整生成请求仍待，未签收。[Instruct格式](qa/TAVERN_INSTRUCT_FORMATTING.md) |
| ST-PROMPT-09 | 空消息替代与角色名字处理策略。 | DEV-AI-003 / C-PROMPT | 实现中；C# Instruct none/force/always名字策略、空名字/空序列/Unicode空白及群聊示例差别已按实际函数对照，1502样本及386完整原生通过。空消息替代、Chat模式名字策略、配置及完整生成仍待，未签收。[Instruct格式](qa/TAVERN_INSTRUCT_FORMATTING.md) |
| ST-PROMPT-10 | 聊天专属与默认作者注释，配置位置、深度、注入频率。 | DEV-AI-003 / C-PROMPT | 实现中；C#尝试内规则组件与1513条实际固定三函数对照一致，专项13通过/零跳过，涵盖null/空/零默认、完整用户计数频率、角色覆盖、Persona组合、扫描资格、Unicode/字节/取消。3af9a434准确CI首次全13/六原始927通过，1186集成/23依赖跳过及6321单测独立核对；私有默认/聊天持久保存、EF迁移和BFF API已接，新建/导入冻结、分支保留、版本及提交前核权；24规则/元数据、4实际PG/BFF及最终完整双CPU365原生零跳过通过。4a9077f9准确CI首次13作业/六原始927、1198集成/26依赖跳过及6321单测独立通过；Vue私有默认/当前聊天编辑、双范围草稿、409显式恢复、撤权清空与版本刷新已接，8专项及完整39生产聊天浏览器、1502前端单测/类型/构建/lint通过，731源码/测试/dist保持。8aab7539及9d585285准确CI首次各全13/六原始935、1198集成/26依赖跳过和6321单测独立通过。新增权威RR注释/完整用户计数、SQL头长度预算、三位置/角色/继续、Persona后置及到期扫描、正则后世界书组合；摘要v12/v9/v6、真实BFF旧分页409及39专项、完整双CPU375原生零跳过通过。Vue新计数/撤权与11专项、完整42生产聊天、1502单测/类型/构建/lint通过，1829后端源码/资源及731前端文件保持。252ceb3e准确CI为12/13，六原始938通过但后端1正则超时失败，原记录保留。新增角色专属私有配置、正式迁移、双版本/锁/预算/提交核权、稳定ID改名/复制默认关/删除清空及同RR注释快照v13/v10/v7；18专项及完整379原生零跳过、51生产聊天浏览器（9新增）、1502前端单测/类型/构建/lint通过。高并发整集成5时间宏超时保留，正则/时间运行时集合调度隔离后同宿主整集成1205通过/33依赖跳过/零失败；最终模板/派发/持久生成、新准确CI/包/实装仍待，未签收。[规则与接入](qa/TAVERN_AUTHOR_NOTES.md) |
| ST-CTX-01 | Text Completion 与 Chat Completion 两种提示词组织方式。 | DEV-AI-003 / C-CTX | 实现中；Text专属系统/角色覆盖及Story准备组件与独立私有配置已接，576固定源码准备块对照、最终412真实原生零跳过及1231整集成/40依赖跳过通过；Chat现有主提示词配置保持。完整Text/Chat历史组织、裁剪、最终请求及实际生成仍未完成。[Text系统与Story](qa/TAVERN_SYSTEM_PROMPTS.md) |
| ST-CTX-02 | Context Template / Story String。 | DEV-AI-003 / C-CTX | 实现中；固定语法解析与C#渲染402实际原函数/helper对照通过；新增按用户持久化Context/Instruct、稳定ID预设、版本/核权/事务、同RR快照及v14/v11/v8摘要，最终398真实PG原生零跳过、整集成1220通过/37依赖跳过；新增两尺寸浏览器2/2通过，完整53浏览器及两尺寸扩展操作2/2通过。新增上游预设迁移/原文元数据及BFF/Vue互操作，120实际原函数对照、404真实PG零跳过、整集成1225通过/38依赖跳过和两尺寸浏览器2/2通过，完整53浏览器通过；后续固定上游完整34+38目录已接授权BFF/Vue，407真实原生零跳过、1227整集成/39依赖跳过与55完整浏览器本地通过；匹配/完整请求及本批准确CI/包/实装仍待，未签收。[完整目录](qa/TAVERN_TEMPLATE_CATALOG.md)。[Story](qa/TAVERN_STORY_TEMPLATE.md)、[私有配置](qa/TAVERN_TEMPLATE_SETTINGS.md)、[预设互操作](qa/TAVERN_TEMPLATE_PRESET_TRANSFER.md) 后续系统第三分类及完整85目录、Text准备/保存/恢复另见[系统提示词](qa/TAVERN_SYSTEM_PROMPTS.md)；本批412真实原生/1231整集成及40依赖跳过、55完整浏览器已本地通过，完整请求和自动匹配继续。 |
| ST-CTX-03 | Instruct 模板、输入/输出序列和分隔符。 | DEV-AI-003 / C-CTX | 实现中；1502实际原函数对照的C#格式组件已有独立证据；新增全部序列/开关的私有保存、稳定ID分类预设与Vue编辑/草稿导入导出，最终398真实PG原生零跳过、整集成1220通过/37依赖跳过，1504前端单测与两尺寸新增浏览器2/2通过。完整53浏览器及两尺寸扩展操作2/2通过，预设互操作已有120实际原函数对照及404真实原生、1225整集成/38依赖跳过和两尺寸浏览器2/2；后续固定上游完整72份分类目录已接，407真实原生、1227整集成/39依赖跳过和55完整浏览器本地通过；自动匹配、完整请求及本批准确CI/包/实装未完成。[完整目录](qa/TAVERN_TEMPLATE_CATALOG.md)。[Instruct](qa/TAVERN_INSTRUCT_FORMATTING.md)、[私有配置](qa/TAVERN_TEMPLATE_SETTINGS.md)、[预设互操作](qa/TAVERN_TEMPLATE_PRESET_TRANSFER.md) 后续系统第三分类及完整85目录、Text准备/保存/恢复另见[系统提示词](qa/TAVERN_SYSTEM_PROMPTS.md)；本批412真实原生/1231整集成及40依赖跳过、55完整浏览器已本地通过，完整请求和自动匹配继续。 |
| ST-CTX-04 | 系统提示词模板及自动匹配相关设置。 | DEV-AI-003 / C-CTX | 实现中；Text系统正文/历史后/启停、稳定ID私有预设、授权BFF/事务及Vue第三分类已接，13固定系统预设加入85完整目录；576实际准备块与回调顺序对照、最终412真实原生零跳过、1231整集成/40依赖跳过、1506前端单测和完整55浏览器通过。统一授权模型目录/自动匹配、完整生成及准确CI/包/实装仍待；5b3162a4准确CI12/13失败原证保留，调度修订需新CI另证。[系统提示词](qa/TAVERN_SYSTEM_PROMPTS.md) 后续旧Instruct私有预设显式迁移已接C#/Vue与事务核权，原Source/活动模板保持；428完整真实原生零跳过、1234整集成/53外部依赖跳过、两尺寸迁移浏览器2/2通过，完整57生产聊天浏览器已通过，准确CI/包/实装另证。先行c2417b0e准确CI首次13/13、原始951浏览器独立核对。[迁移与差异](qa/TAVERN_LEGACY_SYSTEM_PROMPT_MIGRATION.md)。 |
| ST-CTX-05 | 回复预填前缀、自定义停止字符串。 | DEV-AI-003 / C-CTX | 实现中；C# Instruct预填及停止字符串按换行/去重/宏展开的实际顺序组合，保留展开后重复和Context分隔串；1502固定原函数样本及386完整原生通过。自定义停止配置/持久化、模型能力约束及实际派发仍待，未签收。[Instruct格式](qa/TAVERN_INSTRUCT_FORMATTING.md) |
| ST-CTX-06 | 上下文与回复 token 预算。 | DEV-AI-003 / C-CTX | 待实现；无验收 |
| ST-CTX-07 | 历史裁剪、示例对话保留策略及可见上下文范围。 | DEV-AI-003 / C-CTX | 待实现；无验收 |
| ST-CTX-08 | tokenizer 自动匹配和手动选择。 | DEV-AI-003 / C-CTX | 待实现；无验收 |
| ST-CTX-09 | 本地/API 分词与 token padding【按后端可用性】。 | DEV-AI-003 / C-CTX | 待实现；无验收 |
| ST-CTX-10 | 角色、消息、完整提示词 token 统计与组成查看。 | DEV-AI-003 / C-CTX | 待实现；无验收 |
| ST-SAMPLE-01 | Temperature 与动态温度。 | DEV-AI-003 / C-SAMPLE | 待实现；无验收 |
| ST-SAMPLE-02 | Top-K、Top-P、Min-P、Typical-P、Top-A。 | DEV-AI-003 / C-SAMPLE | 待实现；无验收 |
| ST-SAMPLE-03 | 重复惩罚及范围/斜率、DRY。 | DEV-AI-003 / C-SAMPLE | 待实现；无验收 |
| ST-SAMPLE-04 | Tail Free、平滑采样、Epsilon/Eta Cutoff。 | DEV-AI-003 / C-SAMPLE | 待实现；无验收 |
| ST-SAMPLE-05 | XTC、Mirostat、Beam Search、Top-nsigma。 | DEV-AI-003 / C-SAMPLE | 待实现；无验收 |
| ST-SAMPLE-06 | Logit Bias 及其他提供商支持的参数。 | DEV-AI-003 / C-SAMPLE | 待实现；无验收 |
| ST-SAMPLE-07 | 采样顺序与生成参数预设【后端条件】。 | DEV-AI-003 / C-SAMPLE | 待实现；无验收 |
| ST-SAMPLE-08 | CFG 正/负提示及混合设置【仅部分后端】。 | DEV-AI-003 / C-SAMPLE | 待实现；无验收 |
| ST-DEBUG-01 | 后端返回的推理内容或摘要显示、折叠和计时；不保证能取得隐藏推理。 | DEV-AI-003 / C-DEBUG | 待实现；无验收 |
| ST-DEBUG-02 | 推理格式解析、手动添加、编辑与上下文处理设置。 | DEV-AI-003 / C-DEBUG | 待实现；无验收 |
| ST-DEBUG-03 | Reasoning effort 等提供商特定选项。 | DEV-AI-003 / C-DEBUG | 待实现；无验收 |
| ST-DEBUG-04 | Prompt Itemization，检查最终提示词组成和 token。 | DEV-AI-003 / C-DEBUG | 已提供基础上下文检查，逐项显示角色设定、示例对话、模块和已纳入历史的原文及真实文本 token，保留草稿。原生 HTTP/PostgreSQL 验证两种词表及预算，Chromium 验证查看、切换、分页与权限清理。e4f49f2e 通过模块、角色覆盖及 token 合计的真实来宾检查；完整模型协议组成后的最终提示词和物理复验仍待完成。 |
| ST-DEBUG-05 | Logprobs/候选 token 概率及受支持的局部续写操作。 | DEV-AI-003 / C-DEBUG | 待实现；无验收 |
| ST-DEBUG-06 | 生成与扩展的调试工具、缓存和统计检查。 | DEV-AI-003 / C-DEBUG | 待实现；无验收 |
| ST-API-01 | 本地模型服务器、云模型服务及聚合服务适配。 | DEV-AI-002 / C-API | 待实现；无验收 |
| ST-API-02 | Chat Completion 与 Text Completion 连接。 | DEV-AI-002 / C-API | 待实现；无验收 |
| ST-API-03 | 服务器地址、密钥选择、模型发现或手动模型 ID。 | DEV-AI-002 / C-API | 部分实现：本人地址/加密凭据/手填模型/稳定ID与Vue持久配置已接，真实PG/Kestrel已验；发现/实际调用及完整选择仍待，[证据](qa/AI_PROVIDER_PRIVATE_REGISTRY.md) |
| ST-API-04 | 连接状态检测与测试消息。 | DEV-AI-002 / C-API | 待实现；无验收 |
| ST-API-05 | 自定义 OpenAI-compatible 请求头、请求字段及后处理。 | DEV-AI-002 / C-API | 待实现；无验收 |
| ST-API-06 | 消息角色合并、严格格式、单用户消息等转换。 | DEV-AI-002 / C-API | 待实现；无验收 |
| ST-API-07 | 连接配置保存、更新、重载、删除和快速切换。 | DEV-AI-002 / C-API | 部分实现：本人配置增改/启停/重载/明确删除、CAS/单项版本和Vue已验；快速切换与实际派发仍待，[证据](qa/AI_PROVIDER_PRIVATE_REGISTRY.md) |
| ST-API-08 | 配置关联模型、密钥选择、预设、模板、分词器、停止字符串与推理格式；不等于复制所有预设内部值。 | DEV-AI-002 / C-API | 待实现；无验收 |
| ST-API-09 | 支持的多模态输入/输出和模型工具功能选项【具体依提供商】。 | DEV-AI-002 / C-API | 待实现；无验收 |
| ST-RAG-01 | 全局、角色、聊天三个资料作用域。 | DEV-AI-004 / C-RAG | 待实现；无验收 |
| ST-RAG-02 | 单条消息附件。 | DEV-AI-004 / C-RAG | 待实现；无验收 |
| ST-RAG-03 | 手动编写/编辑文本资料。 | DEV-AI-004 / C-RAG | 待实现；无验收 |
| ST-RAG-04 | TXT、Markdown、HTML、ePUB、文本 PDF 等文件转换。 | DEV-AI-004 / C-RAG | 待实现；无验收 |
| ST-RAG-05 | 网页正文提取、YouTube 字幕来源；可用性受来源限制。 | DEV-AI-004 / C-RAG | 待实现；无验收 |
| ST-RAG-06 | 文档分块、向量化、相似度检索及检索内容注入。 | DEV-AI-004 / C-RAG | 待实现；无验收 |
| ST-RAG-07 | 从聊天历史召回相关消息。 | DEV-AI-004 / C-RAG | 待实现；无验收 |
| ST-RAG-08 | embedding 来源选择【外部模型或本地模型运行能力】。 | DEV-AI-004 / C-RAG | 待实现；无验收 |
| ST-RAG-09 | Office/LibreOffice 文档转换【另需服务器插件】。 | DEV-AI-004 / C-RAG | 待实现；无验收 |
| ST-MEM-01 | 聊天自动/手动总结。 | DEV-AI-004 / C-MEM | 待实现；无验收 |
| ST-MEM-02 | 总结提示词、更新频率、摘要注入与编辑。 | DEV-AI-004 / C-MEM | 待实现；无验收 |
| ST-MEM-03 | 使用主模型等支持的总结后端。 | DEV-AI-004 / C-MEM | 待实现；无验收 |
| ST-MEM-04 | 用户输入与 AI 回复的手动/自动翻译。 | DEV-AI-004 / C-MEM | 待实现；无验收 |
| ST-MEM-05 | 聊天文本翻译与多翻译服务配置。 | DEV-AI-004 / C-MEM | 待实现；无验收 |
| ST-REGEX-01 | 正则脚本创建、编辑、导入、导出和删除。 | DEV-AI-003 / C-REGEX | 实现中；私有CRUD/文件导入导出/Vue和卡同步已实现；52393c69同源21helper来宾整轮通过，包含实际CRUD/双标签页/卡导出与多账号读取，3132.230322秒正常关机。7b80c53c同源21helper业务整轮亦通过，七项历史宏与原始配置/历史保持；完整权限故障与最终生成仍待。[卡规则实装](qa/TAVERN_CARD_REGEX.md) |
| ST-REGEX-02 | 全局规则与角色卡作用域规则互转。 | DEV-AI-003 / C-REGEX | 实现中；全局/角色双版本移动同步真实卡，导入替换复制默认关闭执行、旧卡稳定ID和三格式HTTP往返通过原生；523来宾实际卡导出/旧版本409/清空及读取隔离/撤权通过整轮终验。7b同源业务整轮亦通过；原生HTTP补46次授权/CSRF/Origin/撤权拒绝及双作用域/卡/聊天/审计不变核对，真实安装态完整写入故障矩阵继续。[HTTP权限](qa/TAVERN_REGEX_PERMISSION_MATRIX.md)[卡规则实装](qa/TAVERN_CARD_REGEX.md) |
| ST-REGEX-03 | 规则排序与启停。 | DEV-AI-003 / C-REGEX | 实现中；排序、逐条/范围启停同步卡并推进角色版本、移动不改变目标同意；523整轮实际创建/复制/排序/移动/删除与空范围恢复通过。7b同源业务整轮亦通过；完整故障与实际生成继续，未签收。[卡规则实装](qa/TAVERN_CARD_REGEX.md) |
| ST-REGEX-04 | 输入、AI 输出、命令、世界书、推理等应用位置。 | DEV-AI-003 / C-REGEX | 实现中；六类位置及世界书选择后八位置组合、规则持久化和Vue通过323固定源对照、294原生及关联UI；空位置列表合法且不生效。实际输入/输出/命令/推理调用与新准确安装态继续，未签收。[卡与规则一致性](qa/TAVERN_CARD_REGEX.md) |
| ST-REGEX-05 | 深度限制、宏替换及仅显示/出站提示词等作用方式。 | DEV-AI-003 / C-REGEX | 实现中；深度/编辑/显示与出站、捕获/trim/宏值转义及卡内嵌字段往返通过323固定源对照、294原生及UI，保留两项越界回调差异。完整动态宏、生成请求及新准确安装态继续，未签收。[卡与规则一致性](qa/TAVERN_CARD_REGEX.md) |
| ST-REGEX-06 | 输入/输出对照测试与 STscript 联动。 | DEV-AI-003 / C-REGEX | 实现中；只读输入/输出对照API与Vue使用真实自有聊天快照及服务端身份宏，版本/权限复核、纯文本输出、不写历史/时效/模型；原生HTTP及UI通过。STscript联动、本批准确安装态和完整生成继续，未签收。[私有规则](qa/TAVERN_REGEX_SETTINGS.md) |
| ST-MACRO-01 | 用户名、角色名、角色字段与 Persona 字段替换。 | DEV-AI-003 / C-MACRO | C#基础身份/字段宏已接同一RR上下文和世界书主/辅助词及附加来源，保持原始配置与历史正文；20组固定上游黄金结果、140真实原生及73生产浏览器通过。未处理宏明确报告，大小/次数/工作量受限；格式化示例、群聊/实验引擎及完整生成、准确CI/包/实装继续，未签收。[基础字段宏](qa/TAVERN_IDENTITY_MACROS.md) |
| ST-MACRO-02 | 历史消息、运行状态等上下文宏。 | DEV-AI-003 / C-MACRO | 实现中；七项已保存历史/候选宏接同一RR快照、身份字段后有序展开，跨页/排除/删除后稠密编号和真实HTTP权限通过最终297完整原生及68固定源对照。7b准确CI全13/原始924、732文件包/六组件及同源业务来宾七宏读回、原配置/历史保留通过；生成/视口/额度/空闲等状态宏仍待，未签收。[历史宏](qa/TAVERN_HISTORY_MACROS.md) |
| ST-MACRO-03 | 时间、日期、随机选择等宏。 | DEV-AI-003 / C-MACRO | 实现中；random/pick按固定参考顺序接统一C#链，474组实际13函数/seedrandom对照、最终310真实原生及28生产构建聊天检查通过；正式根标识迁移、改名/分支/导出重导入保持与随机关键词分页、400/413恢复验证。30a1fe2a同源业务整轮29回执/三选择样例通过；后续c1935e63准确CI全13/原始924及739文件包核对通过，其干净矩阵实际启动，原30离线失败保留。时间格式依赖与C#组件通过1148条固定六函数对照及9项实际运行/许可检查；另新增C# idle历史选择/旧时间戳组件并通过372条实际六函数对照；扩充转换负例的首次失败保留，修后与并发/权限合并50项通过。持久化idle时间已由RR仓储按owner/版本及SQL字节预算读取，32组往返和真实并发复制/分支/超限恢复等专项14及最终完整324原生零跳过通过；来源时效摘要升v4，先行6e7006cf准确CI全13/原始924通过。统一C#链新增显式冻结时间遍，1000条实际17函数组合及最终完整327原生通过，68处日期反例修复并保留；三个新双CPU进程12引擎/96检查通过。836886f7/96d44bfb准确CI后端冷编译超时失败保留，候选固定库有界初始化修复不扩25ms预算，本批准确CI待。正式服务/HTTP/Vue已接单次操作时间与分页复用，来源/偏好/过期/owner拒绝等真实BFF/PG、完整333及双CPU333零跳过、1502前端单测和31生产聊天浏览器通过；三宽度显示/撤权通过，安装态仍待。e90b032c准确CI初始化排队超时失败保留，候选只串行首次物化；前批9条日期探针的8处差异已修；固定V8 C#扫描器/固定NodaTime3.3.6与TZDB2026e通过6150逐毫秒及165实际六函数精确对照，另空TZDIR下165及三别名99通过；真实双CPU337原生零跳过通过，1832源码/资源保持。原433时区差异、idle分钟补零与Date构造夏令时误差及包装原型失败保留。3148dce2准确CI后端4失败、五浏览器770通过/第1分片APT失败保持；a06c0987准确CI六原始927通过，后端唯一大文本正则预算用例失败保留；候选仅隔离资源测试组，真实运行时/数据/断言及产品预算保持，整集成1173通过/23依赖跳过。新时间宏实装QA含34条分页及三宽度，尚仅静态检查；后续372a3924准确CI全13/原始927独立通过。a06精确发布下载失败退出1保持，缓存候选两宿主/三构建阶段和21许可通过，但新准确包/实装与完整生成继续，未签收。396f3e2e准确CI全13/原始927、1173集成/23依赖跳过及6321单测独立通过；同版739文件包、六实际组件和39许可核对，两台无桌面来宾已真实启动；在线首次、重放及独立重启已独立核验通过，18次OIDC最长600ms，实际无VNIC离线首装与业务整轮仍继续。396同源业务整轮在时间宏卡片导入前置400失败，driver退出1/正常关机，25份部分回执保留；QA漏personality/scenario/mes_example已补，准确396实际解析程序集前拒绝/后接受34条目，源码嵌入专项1通过，修正后真实整轮与权限仍待，不签收。4b367b5d准确CI首次13作业/六原始927及1187集成/23依赖跳过、6321单测独立通过；396在线/实际无VNIC离线六阶段终验通过，52/133文件校验归档后新396产品/4bQA来宾已真实启动，时间宏及权限整轮继续。修正后同一来宾已真实通过11时间值/34条目/两页冻结及owner读取与匿名拒绝，三宽度截图实际查看；后续同一来宾正常关机2945.621637秒/驱动0、30回执/22冻结helper独立终验通过，时间五路径的匿名/peer/组外/即时撤权及UI清空全部通过，四截图实际查看，客户端异常0；完整生成与其他子门槛仍待，不签收整个条目。[随机与固定选择](qa/TAVERN_CHOICE_MACROS.md)[新准确包及首装](qa/AUTHENTIK_PRESENTATION_DIAGNOSTICS.md)[时间格式组件](qa/TAVERN_TIME_FORMATTING.md) |
| ST-MACRO-04 | 聊天局部变量、全局变量与读写操作。 | DEV-AI-003 / C-MACRO | 待实现；无验收 |
| ST-MACRO-05 | 参数、嵌套、注释与转义等宏语法；新宏引擎细项按固定版本验证。 | DEV-AI-003 / C-MACRO | 实现中；默认引擎newline/trim/noop/单冒号reverse/跨行注释已接统一C#链，72组固定九函数对照、最终305真实原生通过，Unicode/顺序/共享限额及原配置/历史保持验证。通用参数、完整嵌套/转义与实验引擎、准确CI/包/安装态及生成继续，未签收。[文本语法](qa/TAVERN_TEXT_MACROS.md) |
| ST-MACRO-06 | 命令和宏自动补全、帮助查询。 | DEV-AI-003 / C-MACRO | 待实现；无验收 |
| ST-MACRO-07 | 通过斜杠命令操作聊天、角色、世界书、模型连接、媒体和扩展。 | DEV-AI-003 / C-MACRO | 待实现；无验收 |
| ST-SCRIPT-01 | 命令批处理与管道传值。 | DEV-AI-003 / C-SCRIPT | 待实现；无验收 |
| ST-SCRIPT-02 | 命名/位置参数、变量、数组和对象。 | DEV-AI-003 / C-SCRIPT | 待实现；无验收 |
| ST-SCRIPT-03 | 条件判断、循环及中断。 | DEV-AI-003 / C-SCRIPT | 待实现；无验收 |
| ST-SCRIPT-04 | 闭包、作用域、参数及过程调用。 | DEV-AI-003 / C-SCRIPT | 待实现；无验收 |
| ST-SCRIPT-05 | 数学、文本处理和 token 裁剪。 | DEV-AI-003 / C-SCRIPT | 待实现；无验收 |
| ST-SCRIPT-06 | 输入框、弹窗、选择按钮与提示消息。 | DEV-AI-003 / C-SCRIPT | 待实现；无验收 |
| ST-SCRIPT-07 | 调用模型、临时角色、提示词注入。 | DEV-AI-003 / C-SCRIPT | 待实现；无验收 |
| ST-SCRIPT-08 | 读写聊天消息、角色与世界书内容。 | DEV-AI-003 / C-SCRIPT | 待实现；无验收 |
| ST-SCRIPT-09 | 快捷回复按钮和预设管理。 | DEV-AI-003 / C-SCRIPT | 待实现；无验收 |
| ST-SCRIPT-10 | 快捷回复执行文本、命令或脚本，支持上下文菜单与自动执行场景。 | DEV-AI-003 / C-SCRIPT | 待实现；无验收 |
| ST-SCRIPT-11 | 脚本调试及扩展命令调用。 | DEV-AI-003 / C-SCRIPT | 待实现；无验收 |
| ST-EXT-01 | 扩展注册函数工具与参数 schema。 | DEV-AI-005 / C-EXT | 待实现；无验收 |
| ST-EXT-02 | 模型请求工具、执行扩展逻辑、回传结果【支持的模型/API】。 | DEV-AI-005 / C-EXT | 待实现；无验收 |
| ST-EXT-03 | 工具调用递归轮数限制与相关推理上下文设置。 | DEV-AI-005 / C-EXT | 待实现；无验收 |
| ST-EXT-04 | 扩展事件、上下文 API、聊天元数据及设置持久化。 | DEV-AI-005 / C-EXT | 待实现；无验收 |
| ST-EXT-05 | 注册宏、斜杠命令和 UI。 | DEV-AI-005 / C-EXT | 待实现；无验收 |
| ST-EXT-06 | 消息格式化阶段钩子。 | DEV-AI-005 / C-EXT | 待实现；无验收 |
| ST-EXT-07 | 扩展安装、启停、更新、删除与更新通知。 | DEV-AI-005 / C-EXT | 待实现；无验收 |
| ST-EXT-08 | 从资源目录或 Git URL 安装扩展，支持用户级/全局安装条件。 | DEV-AI-005 / C-EXT | 待实现；无验收 |
| ST-EXT-09 | 服务器插件加载、增加 HTTP 路由及退出清理。 | DEV-AI-005 / C-EXT | 待实现；无验收 |
| ST-EXT-10 | 从资源目录下载角色卡、背景、声音等素材【随包 Assets】。 | DEV-AI-005 / C-EXT | 待实现；无验收 |
| ST-IMG-01 | 图片上传、图像描述与描述模板。 | DEV-AI-004 / C-IMG | 待实现；无验收 |
| ST-IMG-02 | 调用支持的视觉模型理解图片；具体多模态输入能力取决于连接。 | DEV-AI-004 / C-IMG | 待实现；无验收 |
| ST-IMG-03 | 本地/云端绘图服务连接。 | DEV-AI-004 / C-IMG | 待实现；无验收 |
| ST-IMG-04 | 按角色、用户、故事、最近消息、背景或自由提示绘图。 | DEV-AI-004 / C-IMG | 待实现；无验收 |
| ST-IMG-05 | 绘图提示词生成与编辑、负面提示、角色前缀及风格预设。 | DEV-AI-004 / C-IMG | 待实现；无验收 |
| ST-IMG-06 | 命令/交互/函数工具触发绘图【相应条件】。 | DEV-AI-004 / C-IMG | 待实现；无验收 |
| ST-IMG-07 | 图片候选切换、聊天内显示及图库浏览。 | DEV-AI-004 / C-IMG | 待实现；无验收 |
| ST-IMG-08 | ComfyUI 工作流、参数占位符和自定义工作流配置【外部 ComfyUI】。 | DEV-AI-004 / C-IMG | 待实现；无验收 |
| ST-AVATAR-01 | 聊天背景图片与视觉小说显示模式【核心】。 | DEV-AI-004 / C-AVATAR | 待实现；无验收 |
| ST-AVATAR-02 | 角色表情立绘、上传和 ZIP 导入【随包】。 | DEV-AI-004 / C-AVATAR | 待实现；无验收 |
| ST-AVATAR-03 | 手动表情与基于分类/模型的自动表情【随包；外部模型条件】。 | DEV-AI-004 / C-AVATAR | 待实现；无验收 |
| ST-AVATAR-04 | 自定义情绪、默认回退、同表情多图与素材文件夹覆盖。 | DEV-AI-004 / C-AVATAR | 待实现；无验收 |
| ST-AVATAR-05 | Live2D 模型绑定、缩放、位置和拖动【可安装 + 模型资源】。 | DEV-AI-004 / C-AVATAR | 待实现；无验收 |
| ST-AVATAR-06 | Live2D 视线、口型、动作/表情映射及点击交互【模型条件】。 | DEV-AI-004 / C-AVATAR | 待实现；无验收 |
| ST-AVATAR-07 | VRM 模型、动作、视线、眨眼、口型与命中区域交互【可安装 + 模型资源】。 | DEV-AI-004 / C-AVATAR | 待实现；无验收 |
| ST-AVATAR-08 | 视觉小说增强、动态音乐与文字音效【可安装扩展】。 | DEV-AI-004 / C-AVATAR | 待实现；无验收 |
| ST-VOICE-01 | 文本朗读、多 TTS 服务与系统语音选择【随包】。 | DEV-AI-004 / C-VOICE | 待实现；无验收 |
| ST-VOICE-02 | 按角色分配声音与回退声音。 | DEV-AI-004 / C-VOICE | 待实现；无验收 |
| ST-VOICE-03 | 自动朗读/手动播放、播放控制及文本处理设置。 | DEV-AI-004 / C-VOICE | 待实现；无验收 |
| ST-VOICE-04 | 麦克风语音识别与文本输入【可安装；浏览器或外部 STT】。 | DEV-AI-004 / C-VOICE | 待实现；无验收 |
| ST-VOICE-05 | RVC 声音转换【可安装；另需适用服务，注意旧 Extras 依赖】。 | DEV-AI-004 / C-VOICE | 待实现；无验收 |
| ST-VOICE-06 | 背景音乐、环境音与文字音效【可安装】。 | DEV-AI-004 / C-VOICE | 待实现；无验收 |
| ST-UI-01 | 主题保存、复制、切换、导入和导出。 | DEV-AI-006 / C-UI | 待实现；无验收 |
| ST-UI-02 | 颜色、字体比例、聊天宽度、模糊、阴影与自定义 CSS。 | DEV-AI-006 / C-UI | 待实现；无验收 |
| ST-UI-03 | 头像形状、平铺/气泡/文档聊天样式。 | DEV-AI-006 / C-UI | 待实现；无验收 |
| ST-UI-04 | 媒体列表/图库显示方式。 | DEV-AI-006 / C-UI | 待实现；无验收 |
| ST-UI-05 | 移动端布局、面板位置及输入体验设置。 | DEV-AI-006 / C-UI | 待实现；无验收 |
| ST-UI-06 | 减少动画、关闭模糊与阴影等选项。 | DEV-AI-006 / C-UI | 待实现；无验收 |
| ST-UI-07 | 界面语言、设置搜索、提示位置和消息通知音。 | DEV-AI-006 / C-UI | 待实现；无验收 |
| ST-UI-08 | 键盘快捷键、输入格式辅助与自动补全。 | DEV-AI-006 / C-UI | 待实现；无验收 |
| ST-UI-09 | 消息序号、时间、生成耗时、操作按钮等显示控制。 | DEV-AI-006 / C-UI | 待实现；无验收 |
| ST-UI-10 | 调试菜单、缓存/存储清理及用户数据统计。 | DEV-AI-006 / C-UI | 待实现；无验收 |
| ST-ADMIN-01 | 可选多用户账户与每用户数据、设置和扩展。 | DEV-AI-001 + DEV-AI-008 / C-ADMIN | 待实现；无验收 |
| ST-ADMIN-02 | 管理员/普通用户、账号创建/停用等管理；不是细粒度企业 RBAC。 | DEV-AI-001 + DEV-AI-008 / C-ADMIN | 待实现；无验收 |
| ST-ADMIN-03 | 登录界面、隐藏用户列表、账户密码及基本个人资料。 | DEV-AI-001 + DEV-AI-008 / C-ADMIN | 待实现；无验收 |
| ST-ADMIN-04 | 可信反向代理条件下的 Authelia/Authentik SSO 自动登录。 | DEV-AI-001 + DEV-AI-008 / C-ADMIN | 待实现；无验收 |
| ST-ADMIN-05 | 用户数据备份下载、设置快照/恢复及设置重置。 | DEV-AI-008 / C-ADMIN | 待实现；无验收 |
| ST-ADMIN-06 | 聊天/设置备份、缩略图和遗留数据清理。 | DEV-AI-008 / C-ADMIN | 待实现；无验收 |
| ST-ADMIN-07 | 数据根目录、用户内容初始化与资源管理。 | DEV-AI-008 / C-ADMIN | 待实现；无验收 |
| ST-ADMIN-08 | config.yaml、命令行参数与环境变量配置。 | DEV-AI-008 / C-ADMIN | 待实现；无验收 |
| ST-ADMIN-09 | 监听、TLS、白名单、可信代理、CORS、速率限制等设置。 | DEV-AI-008 / C-ADMIN | 待实现；无验收 |
| ST-ADMIN-10 | 请求代理、缓存、性能、日志和缩略图设置。 | DEV-AI-008 / C-ADMIN | 待实现；无验收 |
| ST-ADMIN-11 | 扩展和服务器插件开关与安装策略。 | DEV-AI-008 / C-ADMIN | 待实现；无验收 |
| ST-ADMIN-12 | Docker、远程访问、反向代理和更新渠道支持。 | DEV-AI-008 / C-ADMIN | 待实现；无验收 |

## 66个可安装扩展：全部纳入逐项核实、迁移和兼容验收

每个原仓库都要补：固定提交、许可、原API/DOM/事件依赖、功能/数据语义、外部服务、C#/Vue迁移或隔离适配路线、已知差异、权限/失败恢复/更新/卸载及真实页面。只有固定目录证据，不能说已阅读或运行这66个扩展。原扩展名是范围锚点，现阶段不凭名字编造实现能力。

| ST ID | 扩展及原仓库 | 主要批次 / 用例组 | 当前结果 / 证据 |
| --- | --- | --- | --- |
| ST-ADDON-01 | Prome Visual Novel Extension；[仓库](https://github.com/Bronya-Rand/Prome-VN-Extension) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-02 | Guinevere UI Extension；[仓库](https://github.com/Bronya-Rand/Guinevere-UI-Extension) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-03 | ProbablyTooManyTabs；[仓库](https://github.com/IceFog72/SillyTavern-ProbablyTooManyTabs) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-04 | Group Greetings；[仓库](https://github.com/SillyTavern/Extension-GroupGreetings) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-05 | Duplicate Finder；[仓库](https://github.com/SillyTavern/Extension-DupeFinder) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-06 | Group SendAs；[仓库](https://github.com/SillyTavern/SillyTavern-GroupSendAs) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-07 | Dynamic Audio；[仓库](https://github.com/SillyTavern/Extension-Audio) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-08 | Blip；[仓库](https://github.com/SillyTavern/Extension-Blip) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-09 | Idle；[仓库](https://github.com/SillyTavern/Extension-Idle) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-10 | Speech Recognition；[仓库](https://github.com/SillyTavern/Extension-Speech-Recognition) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-11 | Timelines；[仓库](https://github.com/SillyTavern/SillyTavern-Timelines) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-12 | RVC；[仓库](https://github.com/SillyTavern/Extension-RVC) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-13 | Live2d；[仓库](https://github.com/SillyTavern/Extension-Live2d) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-14 | Objective；[仓库](https://github.com/SillyTavern/Extension-Objective) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-15 | D&D Dice；[仓库](https://github.com/SillyTavern/Extension-Dice) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-16 | HypeBot；[仓库](https://github.com/SillyTavern/Extension-HypeBot) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-17 | Parameter Randomizer；[仓库](https://github.com/SillyTavern/Extension-Randomizer) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-18 | Web Search；[仓库](https://github.com/SillyTavern/Extension-WebSearch) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-19 | EmulatorJS；[仓库](https://github.com/SillyTavern/SillyTavern-EmulatorJS) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-20 | Variable Viewer；[仓库](https://github.com/LenAnderson/SillyTavern-Variable-Viewer) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-21 | VRM；[仓库](https://github.com/SillyTavern/Extension-VRM) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-22 | Quick Persona；[仓库](https://github.com/SillyTavern/Extension-QuickPersona) | DEV-AI-005 / C-ADDON | 已固定 `5509fb6b`（manifest 1.0.0），核对五文件摘要、AGPL-3.0 与 Persona/头像、事件和浮层依赖。未执行或分发上游脚本；核心 Persona、Vue/C# 原生迁移、生命周期及真实安装态仍待实现验收。见[固定源码审计](qa/TAVERN_EXTENSION_QUICK_PERSONA_AUDIT.md)。 |
| ST-ADDON-23 | Silence Player；[仓库](https://github.com/SillyTavern/Extension-Silence) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-24 | Code Runner；[仓库](https://github.com/SillyTavern/Extension-CodeRunner) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-25 | Push Notifications；[仓库](https://github.com/SillyTavern/SillyTavern-PushNotifications) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-26 | Chat Top Bar；[仓库](https://github.com/SillyTavern/Extension-TopInfoBar) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-27 | Emoji Picker；[仓库](https://github.com/SillyTavern/Extension-EmojiPicker) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-28 | Notebook；[仓库](https://github.com/SillyTavern/Extension-Notebook) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-29 | Chess；[仓库](https://github.com/SillyTavern/SillyTavern-Chess) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-30 | Screen Share；[仓库](https://github.com/SillyTavern/Extension-ScreenShare) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-31 | Prompt Inspector；[仓库](https://github.com/SillyTavern/Extension-PromptInspector) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-32 | Image Metadata Viewer；[仓库](https://github.com/SillyTavern/Extension-ImageMetadataViewer) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-33 | WebLLM；[仓库](https://github.com/SillyTavern/Extension-WebLLM) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-34 | Mermaid；[仓库](https://github.com/SillyTavern/Extension-Mermaid) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-35 | Weather；[仓库](https://github.com/SillyTavern/Extension-Weather) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-36 | RSS；[仓库](https://github.com/SillyTavern/Extension-RSS) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-37 | LaTeX；[仓库](https://github.com/SillyTavern/Extension-LaTeX) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-38 | Inject Manager；[仓库](https://github.com/SillyTavern/Extension-InjectManager) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-39 | CodeMirror；[仓库](https://github.com/SillyTavern/Extension-CodeMirror) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-40 | Sampler Commands；[仓库](https://github.com/SillyTavern/Extension-SamplerCommands) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-41 | Message Limit；[仓库](https://github.com/SillyTavern/Extension-MessageLimit) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-42 | Lorem Ipsum；[仓库](https://github.com/SillyTavern/Extension-LoremIpsum) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-43 | Typing Indicator；[仓库](https://github.com/SillyTavern/Extension-TypingIndicator) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-44 | Custom Scenario；[仓库](https://github.com/bmen25124/SillyTavern-Custom-Scenario) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-45 | Script Events；[仓库](https://github.com/SillyTavern/Extension-ScriptEvents) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-46 | Message Summarize；[仓库](https://github.com/qvink/SillyTavern-MessageSummarize) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-47 | Magic Translation；[仓库](https://github.com/bmen25124/SillyTavern-Magic-Translation) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-48 | Character Creator；[仓库](https://github.com/bmen25124/SillyTavern-Character-Creator) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-49 | World Info Recommender；[仓库](https://github.com/bmen25124/SillyTavern-WorldInfo-Recommender) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-50 | Roadway；[仓库](https://github.com/bmen25124/SillyTavern-Roadway) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-51 | Flowchart；[仓库](https://github.com/bmen25124/SillyTavern-Flowchart) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-52 | WTracker；[仓库](https://github.com/bmen25124/SillyTavern-WTracker) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-53 | Custom Sliders；[仓库](https://github.com/SillyTavern/Extension-CustomSliders) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-54 | Quick Context Buttons；[仓库](https://github.com/SillyTavern/Extension-QuickContextSize) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-55 | Spotify；[仓库](https://github.com/SillyTavern/Extension-Spotify) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-56 | Guided Generations；[仓库](https://github.com/Samueras/GuidedGenerations-Extension) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-57 | World Info Bulk Mover；[仓库](https://github.com/leandrojofre/SillyTavern-WI-Bulk-Mover) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-58 | Pronouns；[仓库](https://github.com/Wolfsblvt/SillyTavern-Pronouns) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-59 | Message Collapser；[仓库](https://github.com/Crystaria/SillyTavern-MessageCollapser) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-60 | World Info Function Call；[仓库](https://github.com/Culpeo/SillyTavern-WI-FunctionCall) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-61 | Memory Books；[仓库](https://github.com/aikohanasaki/SillyTavern-MemoryBooks) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-62 | World Info Info；[仓库](https://github.com/aikohanasaki/SillyTavern-WorldInfoInfo) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-63 | Character Locks；[仓库](https://github.com/aikohanasaki/SillyTavern-CharacterLocks) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-64 | World Info Locks；[仓库](https://github.com/aikohanasaki/SillyTavern-WorldInfoLocks) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-65 | Lorebook Ordering；[仓库](https://github.com/aikohanasaki/SillyTavern-LorebookOrdering) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |
| ST-ADDON-66 | Model Injection；[仓库](https://github.com/aikohanasaki/SillyTavern-ModelInjection) | DEV-AI-005 / C-ADDON | 待源码审计/迁移；无验收 |

## 看板娘附加验收（不与ST条目重复计数）

| PET ID | 批次 | 必须验证 | 当前结果 / 证据 |
| --- | --- | --- | --- |
| PET-ANIM-01 | DEV-AI-006 | 真实Live2D对话页/模型/动作表情/物理、AI结构化决策及C#校验、加载恢复/无障碍；详见PET-L2D子门槛 | 待实现；无验收 |
| PET-PHYS-01 | DEV-AI-006 | 点击/拖拽/抛掷/弹簧挤压/弹弓/碰撞/手机/边界 | 待实现；无验收 |
| PET-WHISPER-01 | DEV-AI-006 | 经酒馆及统一供应商的真实模型/人设/周期与手动/去重/权限/预算/失败 | 待实现；无验收 |
| PET-CHAT-01 | DEV-AI-006 | 同一ST会话/统一供应商/Live2D及AI动作、流式/停止/恢复/附件/真实页面 | 待实现；无验收 |
| PET-BALANCE-01 | DEV-AI-007 | 实际余额/额度及单位窗口/未知不支持/隐私/失败 | 待实现；无验收 |
| PET-SLEEP-01 | DEV-AI-006 | 三段睡眠/醒来/拖动不误醒/静音/梦话/持久恢复 | 待实现；无验收 |

DEV-AI-008必须逐行确认上述272+6项及以下16个子门槛证据，外部依赖未提供或未启用的行继续待条件；不能将它们计为通过或据此签收完整移植。

## 供应商与Live2D子验收（上述父项的细化，不新增主任务）

完整事实、调用链/页面、模型与动作schema、权限/数据、失败恢复见[AI_PROVIDERS_LIVE2D.md](AI_PROVIDERS_LIVE2D.md)。8个供应商子门槛关联ST-API-01..09、ST-EXT及PET-WHISPER/CHAT/BALANCE；8个Live2D子门槛关联ST-AVATAR-05/06、ST-EXT及PET-ANIM/PHYS/CHAT/SLEEP。映射为共同依赖，不能因为一个父项通过就自动勾选其余父项。

| 子验收 ID | 当前验收要求 | 当前结果 / 证据 |
| --- | --- | --- |
| AI-PROVIDER-001 | 真实供应商增改/启停/删除、模型发现/手填/测试/过滤和用途绑定；配置保存本身零推理，引用冲突可审阅 | 部分实现：本人供应商/连接/手填模型/用途配置及引用删除已接C#/Vue并验；实例共享/发现/实际测试/过滤仍待，[证据](qa/AI_PROVIDER_PRIVATE_REGISTRY.md) |
| AI-PROVIDER-002 | API/本地/首批CLI等实际启用类型分别验证；协议、wire ID与能力/来源正确，不能因目录列出即记已支持 | 待实现；无验收 |
| AI-PROVIDER-003 | 对话/碎碎念/梦话/总结/翻译/视觉/embedding/语音/绘图/动作决策按实际用途经过同一酒馆与配置解析；没有pet直连或重复模型目录 | 待实现；无验收 |
| AI-PROVIDER-004 | 匿名/未授权/跨用户/被撤权与配置管理拒绝；UI/日志/SQL/导出不含Secret和敏感头，未知凭据状态与轮换失败可恢复 | 部分实现：本人独立当前授权、跨用户/会话撤销/提交前回滚、真实加密/unknown/轮换故障已验；实例共享、完整使用链及实装继续，[证据](qa/AI_PROVIDER_PRIVATE_REGISTRY.md) |
| AI-PROVIDER-005 | 目的端/模型路由/发现/余额/重定向SSRF与凭据隔离；恶意角色卡/脚本不能改变连接地址或读取密钥 | 部分实现：本人连接地址/协议/认证绑定加密、有限头与语法拒绝已验；真实出站/DNS/重定向/路由/余额SSRF及恶意脚本隔离完整链仍待，[证据](qa/AI_PROVIDER_PRIVATE_REGISTRY.md) |
| AI-PROVIDER-006 | 超时/429/认证过期/停用/删除/模型下架/断线/重启/轮换及部分输出；原生成/用量/实际来源可追溯，不重复收费、不静默回退 | 待实现；无验收 |
| AI-PROVIDER-007 | 真实余额/额度/单位/窗口/未知和启停模型历史一致，多个用途共享轮询限额但不会越权共享个人余额 | 待实现；无验收 |
| AI-PROVIDER-008 | 真实Authentik→Vue配置→C#酒馆→实际模型链路，安装/升级/依赖锁/隔离恢复与来源版本一致 | 待实现；无验收 |
| PET-L2D-001 | 真正Live2D模型/Core/SDK/纹理/动作/表情/物理加载与版本/许可，缺依赖明确；正常对话页不以视频/静图替代 | 待实现；无验收 |
| PET-L2D-002 | 实际模型返回合法结构化动作，服务端校验后真实页面播放；根据不同对话有不同动作/表情，保留决策/cue/播放证据，不用固定夹具代替 | 待实现；无验收 |
| PET-L2D-003 | 工具及结构化输出能力分别测试，未支持路径诚实拒绝；恶意JSON/未知目录/任意脚本URL/越界数值/工具循环被阻止，文字聊天可继续 | 待实现；无验收 |
| PET-L2D-004 | 文本/动作/TTS按原generation/message/segment同步、真实音频驱动口型，停止/静音/自动播放拒绝/音频失败不残留旧口型或假已播 | 待实现；无验收 |
| PET-L2D-005 | 拖拽/视线/眨眼/角色物理/整宠抛掷、睡眠/梦话/唤醒、用户优先级与减少动画真实交互，无AI强制唤醒 | 待实现；无验收 |
| PET-L2D-006 | 刷新/重连/历史回放/多标签/切页/切角色/退出/撤权及后端重启不重播过期cue/朗读或重发模型；原cue与租约/终态可追溯 | 待实现；无验收 |
| PET-L2D-007 | WebGL上下文丢失/恢复、404/坏包/包版本变化/资源越界、隐藏页/手机旋转与持续运行；文字/停止入口保留，资源可恢复且无持续泄漏 | 待实现；无验收 |
| PET-L2D-008 | 320/1045/1440/1920px明暗/系统主题、键盘/触摸/焦点/读屏/减少动画，真实身份+模型+Live2D对话页全链截图/操作与独立状态证据 | 待实现；无验收 |
