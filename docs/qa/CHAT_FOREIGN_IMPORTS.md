# 其他聊天工具的记录导入

对应 `ST-HIST-08`，本批实现单角色私有聊天的五类 JSON 导入。服务端通过 C# 转换为现有聊天档案，沿用 Authentik/BFF 身份、资源归属、CSRF、请求编号和数据库事务。没有新增外部服务、网络抓取或凭据。

## 来源与格式

字段对照 [SillyTavern chats.js 固定版本](https://github.com/SillyTavern/SillyTavern/blob/82b64a45c34facbc98ff4b9f33c067d3ccab6a17/src/endpoints/chats.js)，独立实现 C# 读取与校验。没有启动上游 Node 服务。上游兼容说明见[聊天文件管理](https://docs.sillytavern.app/usage/core-concepts/chatfilemanagement/)。

| 页面选择 | API sourceFormat | 读取的记录 | 发言归属 |
| --- | --- | --- | --- |
| Oobabooga JSON | ooba | data_visible 中的二元组，按组及单元顺序 | 第一个单元为用户，第二个为角色；空字符串或 null 不生成消息 |
| Agnai JSON | agnai | messages 中的 msg | 非空 userId 为用户，其余为角色 |
| RisuAI JSON | risu | type 为 risuChat，data.message 中的 data | user 为用户，char/assistant 为角色；其他角色拒绝，避免错误改写归属 |
| KoboldAI Lite JSON | kobold | 非空 prompt，然后依序读取 actions | 含 INPUT 标记为用户，其余为角色；移除 INPUT/OUTPUT 标记并去除首尾空白 |
| Character.AI · CAI Tools JSON | cai | histories.histories 中选定历史的 msgs | src.is_human 决定归属，text 为正文 |

CAI Tools 文件包含多段历史时，API 必须显式提供从 0 开始的 `historyIndex`。页面显示从 1 开始的历史序号，每次导入一段，并提示其余历史可以再次选择。未选择多段历史、越界、负数或给其他格式传递历史序号时拒绝，不默默取第一段。单段文件可省略 API 序号。

RisuAI 的毫秒时间戳转换为 UTC，原始值同时保留。缺少时间的格式使用导入时间。重试摘要只依据原文件、格式及历史选择，重试时间变化不会再次创建档案。Agnai、RisuAI、CAI Tools 的空正文保留。导入不插入目标角色的开场白。

## 原始字段与边界

头记录的 `chat_metadata.whaledeck_source` 保存来源格式和原根对象的非消息字段。RisuAI 仅从 data 中移除已转换的 message，保留其他 data 字段。CAI Tools 移除完整历史数组，另在 selection 保存选中历史的非消息字段、序号和总数；其他历史不属于此次操作，不能声称已导入。Agnai、RisuAI、CAI Tools 的每条原始消息保存至 `extra.whaledeck_source`。Kobold 保存转换前文本。来源配置、脚本或提示词均为私有档案数据，此过程不执行或自动启用它们。

原文件和转换后档案各限制为 16 MiB，消息最多 10000 条，正文最多 16000 字符。严格校验 UTF-8、JSON 深度、消息类型、发言归属和正文控制字符。转换后因保留字段或转义超过上限时整批拒绝，不截断数据。全部校验完成后才进入数据库事务，坏尾记录不会留下半个聊天。

页面重试保存原文件对象、来源格式、历史序号和请求 UUID。失败后改变下拉框不会改变原请求的重试内容。同一编号改文件或改历史返回冲突；删除后迟到的导入不能复活已删除档案。

## 本地验证

- 40 项酒馆原生测试通过，原生 HTTP/PostgreSQL 测试启用 `EnableRetryOnFailure(3)`。五种格式验证持久化、顺序、归属、无自动开场白、跨账号读取拒绝、源字段导出、重复提交、内容冲突和删除后拒绝；坏消息整批拒绝，CAI 多历史选择及同编号换历史冲突。
- 解析测试覆盖五种格式、毫秒时间、未知字段、摘要重试、空消息、损坏类型、非法角色、越界日期、错误历史序号、非法 UTF-8、消息条数、原文件及转换后大小上限。
- 生产构建 Chromium 的五个聊天场景通过。新增场景验证选择 CAI 第二段历史，故障后改变当前下拉框，重试仍提交同一文件、原格式、原序号及 UUID，页面显示第二段消息。页面接口在此测试中使用夹具；解析与持久化证据来自上一条真实 HTTP/PostgreSQL 测试。
- `pnpm run build`、`pnpm run lint`、`pnpm run format:check` 及修改的 C# 文件格式检查通过。

首次新增页面测试点击了 Element Plus 被选中文字覆盖的只读输入，未触发导入而超时。追踪确认后，测试改用键盘聚焦和方向键展开，五个场景通过。保留此失败事实，避免将选择器超时解释为服务端导入失败。

上述证据不代表真实 Authentik 安装态验收。`3f51502a` 来宾完成安装、迁移及 11 容器/宿主 Agent 就绪检查后，在真实 Authentik 的 owner 登录阶段失败，未执行角色库或聊天业务断言。旧脚本只保留通用登录阶段错误，无法由现有记录判断是识别、密码还是响应异常，不猜测根因。失败日志保留在 `deploy/artifacts/install-authentik-permission.SvxAoHuk/failed-3f51502a-owner-login.log`。

本批 `ef670490` 已推送 dev，对应发布包的独立校验通过 732 个文件，含五类导入的下一轮来宾已经启动。浏览器运行前补充不含账号、密码及令牌的阶段和 HTTP 状态诊断；仅观察到 503 才允许一次新的登录重试，失败仍拒绝验收。P4-08 和完整目标均保持进行中。

该来宾随后完成真实 owner 登录及角色库前置操作，分类备份下载和字段校验通过。分类恢复确认前的脚本等待不足导致这一轮停止，未执行五类聊天导入。下一轮使用包含候选功能的 `36bbba39` 发布包，保留五类导入全部断言，并在恢复文件选择前等待按钮可用。

## 安装态通过记录

2026-12-09，`cfea1de7` 的新 KVM 来宾在准确提交的离线升级后，通过真实 Authentik owner 的五类外部 JSON 聊天导入、刷新读回和导出。Ooba、Agnai、Risu、Kobold 和 CAI Tools 的既定断言全部执行，来源元数据和 CAI 的显式历史选择核验通过。`foreign-chat-receipt.json` 的 SHA-256 为 `4a16d17efadff513c8bc0d1d91d704bfa978d9a5ef0e084c91d57b10317ab23c`。同轮继续完成 peer/denied 和即时撤权，完整脚本 PASS、正常关机。旧失败保留，见[代理预算复验](TAVERN_PROXY_BUDGETS.md#修复版本的安装态复验)。
