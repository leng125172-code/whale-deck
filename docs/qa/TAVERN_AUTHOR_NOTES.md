# 作者注释：固定规则与接入验收

## 2026-12-11：C#规则组件

本批仅交付有界、尝试内的规则组件，不把它记为作者注释完整功能。私有默认配置、聊天及角色配置的持久保存、真实一致快照、HTTP/Vue、模型请求和安装态仍待接入；ST-PROMPT-10保持实现中。

参考固定[SillyTavern 7e8663cd 的 authors-note.js](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/scripts/authors-note.js)与[public/script.js](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/script.js)。文件SHA256分别为`6a7bf7bd185a4881a847350acf25861a44df24c528e746652bdb8a7150e5144b`和`955c603d0bad84bac5a716f0818d85c2543e44d4c43878e0d63ef1e55ca91855`；另核对作者注释文件Git blob `0ef3d03d783d3452f1a2d288fac10ebf9178cbad`与固定提交API一致。

`TavernAuthorNoteRules`以明确类型解析逐字段null默认值，空字符串及数字0不回退。位置采用固定参考的场景后0、聊天深度1、场景前2，消息角色system/user/assistant为0/1/2；默认频率1、聊天深度4、system。频率基于完整未删除用户消息数量，包含被排除及system标记的用户消息，不能误用已经裁剪的提示词历史。频率1在零用户消息时仍到期；频率0或其余频率下没有用户消息时禁用。其余频率分别按尚未达到的差值或余数计算下次注入，未到期保留空注入。没有聊天时返回不更新指令，不复用旧注入。

角色作者注释支持禁用、替换、前置和后置，群聊无选定角色时不采用该覆盖；换行、显式空值和宏原文均保留。Persona顶部/底部描述只在频率到期时拼接，包括主体为空的情况。世界书可添加作者注释的资格与扫描开关、文本是否为空分开表达，避免空主体误禁用后续世界书/Persona注入。本组件不求值宏、不读取新时钟、不修改输入、配置、历史或时效状态。后续调用方必须从已授权、同一事务的完整历史提供计数，并在实际派发/提交时重新核权。

类型配置限制频率/深度0–10000、位置/角色0–2；单段64KiB UTF-8、组合128KiB，拼接前计算字节。非法控制字符、破损代理项、非法计数及取消明确拒绝，不用截断、默认替代或放宽预算消除错误。此限制是产品有界输入契约，不声称支持任意畸形JavaScript配置值。

独立脚本`deploy/validation/verify_author_note_upstream.mjs`先核对上述两个完整源码摘要，再实际执行`loadSettings`、`setFloatingPrompt`和`addPersonaDescriptionExtensionPrompt`。1513条固定样本覆盖null/空/零逐字段默认、频率与余数、位置/深度/角色、角色覆盖、Persona组合、群聊/无聊天、Unicode和保留宏；生成fixture后重新执行三原函数核对全部结果，再由C#逐条对照。上游JS仅用于离线QA，不作为产品Node后端。

专项C#测试13通过、零跳过，含1513条对照及非法输入、取消、原对象保持、组合边界和超限前拒绝；实际TRX SHA256为`fecfce1b849507cba303204f362bed62b1e2e2a64de0f896fa4c74cbdcc53543`。脚本语法及no-undef检查通过。首次lint因Node全局process/console未声明产生3项错误，改为显式导入Node内置模块后通过；原结果保留于执行记录，没有关闭规则。SillyTavern AGPL完整许可与NOTICE已包含本次来源及修改说明。

本批尚无准确提交CI、六组件包或实装证明。正在运行的396f3e2e安装/业务来宾不包含本规则组件，不能转记为作者注释已安装。下一步接私有版本化配置、聊天导入/新建/分支的默认冻结与原字段保留、完整用户计数的一致读取、C#上下文/世界书/正则和模板顺序、Vue及真实权限/并发/撤权/恢复验收，最后接入持久生成链。全部59/272/6PET/16目标及实体工作站/master保持。


## 2026-12-11：3af9a434准确CI

[3af9a434的CI首次运行](https://github.com/leng125172-code/whale-deck/actions/runs/48648731447)13项全部成功。独立核对GitHub终态与各项相同提交/运行号，六份原始浏览器日志927通过；后端1186集成通过/23依赖跳过、6321单测通过。它证明已提交的规则组件和回归，尚不证明持久配置、HTTP/Vue、生成或作者注释安装态。396f3e2e来宾不含本规则；其时间宏QA卡片遗漏字段导致的前置失败另行保留和修复，[详见实装记录](TAVERN_TIME_FORMATTING.md#12月11日时间宏实装在导入前置失败及qa卡片修正)。


## 2026-12-11：私有默认值、聊天归档和BFF保存

新增TavernAuthorNotes应用服务、单账号默认配置表及版本化聊天注释读写。默认配置按Authentik Subject隔离，不创建本地身份/密码表；保存文本、频率、位置、深度、角色及独立世界书扫描开关。新建聊天在其创建事务内读取并冻结当时默认值；新导入聊天逐字段只补缺失/null，保留显式空串/0及未知根/metadata字段。既有未配置聊天按原空默认读取，后续修改默认值不会追改已有聊天；分支沿用父档案，删除沿用既有归档清理。私有角色覆盖仍只有前一节的规则组件，尚无持久配置入口。

新增EF迁移20261210215919_TavernAuthorNoteSettings及相应Designer/ModelSnapshot，使用真实MigrateAsync应用，模型无待迁移差异。没有EnsureCreated替代迁移。聊天配置保存在既有HeaderJson的note_prompt/note_interval/note_position/note_depth/note_role五字段；默认值写单独私有表，频率/位置/深度/角色及文本仍使用已验规则验证。原宏、旧消息与不相关档案元数据不重写、不求值。

默认GET/PUT入口为/api/v1/tavern/author-note-defaults；聊天GET/PUT为/api/v1/ai/conversations/{id}/author-note，GET要求expectedVersion，PUT携带ExpectedVersion与Draft。Controller仅做身份与传输，规则和持久化在Application/Infrastructure。配置编辑使用自身版本，聊天编辑使用聊天版本，跨连接并发只允许一个成功；聊天注释编辑不更新发言活动时间。读取归档先在SQL中检查JSONB文本字节，越过16MiB时不传输整段HeaderJson；注释单段64KiB，HTTP请求上限512KiB以容纳合法JSON转义。未知字段保持，已识别但类型错误的注释字段明确拒绝；显式保存可修复这五字段，不抹掉其他数据。

每次读取前后核权，写入在配置/聊天版本及无正文审计写入同一事务后、提交前再次调用当前权限检查。回调拒绝时配置、聊天版本和审计全部回滚；过期版本409，非法配置400，有界读取/输出越界413，其他账号资源404。继承现有BFF Cookie、CSRF和Origin保护，响应no-store，不以看板导航缓存代替实际使用权限。

本轮实际结果：元数据/规则24项零跳过通过；真实PostgreSQL及真实Kestrel/BFF专项4项通过，含默认值跨连接保留、导入/分支、私有读取与写入、真正并发写入、提交拒绝回滚、SQL越界读取及恢复、401/403/404/409、CSRF/Origin、组撤销和无正文审计。这里的人类目录和会话注册是测试夹具，不是新版本真实Authentik来宾证明。首次生成migration的block namespace被IDE0161拒绝，按仓库样式改为file-scoped；首次原生4项中2通过、2因新测试的分支Title/Kind顺序及跨账号写入缺Origin/CSRF失败，原日志/TRX保留，修正测试输入后4项全部通过，未放宽产品拒绝规则。专项最终TRX SHA256 `15810f54a6801ba69aff42eb271eb651a69b869c21bb957cd0e68f5610edf37d`。

由于新建/导入路径改变，另外执行完整双CPU Tavern真实原生回归，最终365/365、零跳过、约67.5秒；1799个源码/资源在运行期间摘要保持，临时固定digest PostgreSQL/network-none/tmpfs/Unix socket及残留socket在确认容器停止后独立清理。完整TRX SHA256 `363eb5ad3a9d4b00b035af95dbd1d3fe943a528b4a26315bf1fd996896b80eb0`。补齐NOTICE的正式增量构建0警告/0错误，五个受测托管程序集与通过365检查时逐字节相同，四个构建输出的NOTICE与源码一致。

这批后端已可实际保存/读取，尚未接Vue作者注释编辑器、上下文/世界书/正则的同一权威快照及完整模型生成，不签收ST-PROMPT-10。尚无本批自己的准确CI、发布包或实装。正在运行的产品396f3e2e/QA4b367b5d来宾不包含本批代码；原在线/无VNIC离线安装矩阵六阶段已完整独立通过，失败业务盘133文件与通过安装盘52文件均已逐文件校验归档后，新业务来宾才在原70GiB门槛之上实际启动。
