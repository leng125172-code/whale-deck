# Story String：固定语法解析与 C# 渲染

## 2026-12-11：实现范围和来源

本批实现 Application 内 `TavernStoryTemplate`、`TavernStoryInterpreter` 及其 blocks/partials，Infrastructure 内 `TavernStorySyntaxParser`。这是供权威编排调用的组件；尚未接入私有配置保存、预设与自动匹配、Vue、完整 Text/Chat 请求或实际模型生成，不签收 ST-CTX-02 全项。既有安装态证据属于其固定提交，不能回填本批的 CI、安装包或实装。

固定参考 SillyTavern 提交 `7e8663cd9c184a550b37238218bdd32c6efc68e9` 的 [power-user.js](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/scripts/power-user.js) 中 `renderStoryString`/`validateStoryString`，以及 [macros.js](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/scripts/macros.js) 的 trim/helperMissing 注册。两份完整文件 SHA256 分别为 `bb62dd0116183cdc2a06a0cf98dd18496da1619c48254053bcf2c69ef97bcb7f`、`1926c394e22a35827f594a4c4bfb044ed4c80dcc911680875991a880f8e53f11`。C# 适配的 AGPL 完整许可及说明随 SillyTavern 许可证目录交付。

语法使用同一固定提交 package-lock 中的 Handlebars **4.7.9**，包地址为 `https://registry.npmjs.org/handlebars/-/handlebars-4.7.9.tgz`，SHA512 integrity 为 `sha512-4E71E0rpOaQuJR2A3xDZ+GM1HyWYv1clR58tC8emQNeQe3RH7MAzSbat+V0wG78LQBo6m6bzSG/L4pBuCsgnUQ==`。从已核对归档仅提取 dist/handlebars.js 与 LICENSE；嵌入库 SHA256 `b942e021f95685bc22345b93929849f28e2f95e2e6d0aba63c4651fefc26e185`，MIT 完整许可 SHA256 `e1955f622a2386195a4b67a1f30b9e88fde5cfb3fa95da46afdc4093bb9d0c5c`。单独 NOTICE 记录版本、来源、完整性与实际用途。

曾在私有探针中评估 Handlebars.Net 2.5.0；实际发现字符串 each、对象文本化、大小写属性及 missing helper 语义不一致，故未将该候选加入产品依赖。最终使用固定 Handlebars 的语法树，**全部字段查找、helper、局部模板、宏调用与输出渲染由 C# 执行**。Jint 不接收字段数据、不编译模板、不渲染数据，不暴露 CLR、模块、文件或网络；eval/Function 字符串编译保持禁用。初始化显式设置固定 `globalThis.self`，避免固定库的兼容层触发 Function 回退。

## 字段、顺序和边界

字段覆盖 description/personality/persona/scenario/system/char/user、wiBefore/wiAfter 及其 loreBefore/loreAfter 别名、anchorBefore/anchorAfter、mesExamples/mesExamplesRaw。默认模板保留原函数文本。C# 处理 if/unless/each/with/lookup、trim、missing helper、字面量/子表达式、块参数、当前/父级/数据作用域、动态与 inline partial、partial block、空白控制和逐行缩进。属性为大小写敏感的自有字段；不通过反射访问 CLR 成员。log helper 保持无输出，且不向日志写入私有提示词。

missing helper 在渲染过程中立即调用编排传入的宏展开，再对完整输出执行一次最终宏展开；对照检查调用字符串及顺序，不能仅比较最后文本。只移除开头 LF，其他前导空白保留；末尾补 LF 根据历史插入位置、Instruct 开关、wrap 和 suffix 决定。缺失字段诊断按原函数的字段顺序及原始占位文本检测，兼容旧世界书别名，不把诊断视为生成成功。

模板 64KiB、AST 8MiB、输入和输出各 16MiB、累计工作及同线程实际分配各 128MiB、250000 步、C# 语义深度 64、partial 深度 32、同次两秒及取消检查。解析器固定库仅预解析一次；每次执行使用独立 Jint 引擎，内存 128MiB、语句 200 万、递归 128、原生正则 25ms；解析树再限制 50000 节点、深度 128、保留字符串 4Mi 字符，删除位置等非执行字段后交给 C#。多个 Execute/Evaluate/Invoke 共享本次期限和实际分配窗口，不重置预算。

输出在追加前检查字节，不先构造完整缩进结果；支持跨写入的有效代理对，非法 Unicode 拒绝。重复字段、递归 partial、空输出二叉展开、深层语法、过期或取消的宏回调都不返回部分成功。组件不创建新身份、时钟或数据快照；调用方仍须提供同次已授权上下文及宏服务。

## 实际对照、失败与修复

离线 oracle `deploy/validation/verify_story_template_upstream.mjs` 先校验三份固定完整源码摘要，再执行原始 Story 两函数及实际 helper 注册。**402** 组样本覆盖字段/空字段、所有位置与 Instruct/wrap/suffix 组合、宏调用、条件/循环/作用域、partial/partial block/缩进、Unicode、错误语法和错误 helper。fixture SHA256 为 `0376838ec2ed87e7d0a5679cf31171c2d1f92c1f715cf54e50d284a88e75a8f5`；重新逐条执行原函数的独立核对通过。Node 只用于离线 QA，产品无 Node 渲染后端。

初始构建因 CA1716 参数名及 CA1822 实例规则失败，修正后 0 警告/0 错误，未用失败构建启动旧程序集测试。第一版 oracle 缺少 console.info/log/debug，使 log helper 产生错误预期；原 386 项无效 fixture 已单独保留，修正 QA 控制台再生成。未通过更改产品行为来适配错误 oracle。

第一轮实际专项 **1 通过/5 失败**：固定浏览器库的兼容层触发禁用的动态字符串编译。私有探针定位后仅补固定 self 初始化，仍保留 DisableStringCompilation。第二轮 **4 通过/2 失败**：386 对照中八行涉及 @ 元数据宏名、inline partial 的定义作用域、空行缩进和带 hash 字符串的数字属性顺序，输出和宏调用共有 16 处差异；另一项放大测试漏用 @root，因此没有产生预期大输出。原日志、TRX、源码和程序集摘要均保留。

修正 helper 名称与显式当前作用域、定义时深度链/块参数可见性、空行缩进、字符串自有数字索引及 hash 覆盖，补充八模板的非空/空两组共 16 项上游样本；放大测试改为实际引用 @root.description，预算和拒绝断言不变。第三轮六专项 **6/6、零跳过**，402 对照全部一致；包含缩进与重复字段的实际分配拒绝、递归/空展开/深层语法、无效 Unicode、取消和实际晚到回调。1850 份源码/资源与五程序集前后摘要一致。最终许可补齐后重新构建，完整真实依赖回归另行记录。

最终许可补齐后的构建 0 警告/0 错误；完整双 CPU、固定镜像且 network-none 的 PostgreSQL 原生酒馆回归 **392/392、零跳过**，TRX SHA256 `611a5f7b77d3c06f3863e030d584f0dc2e867b1630c235d6ed880afd2a77e1a3`。1851 份源码/资源、五程序集前后摘要保持；临时数据库容器及本次 Unix socket 已确认清理。Infrastructure、API、Worker、IntegrationTests 四处输出的 SillyTavern NOTICE 及 Handlebars 完整许可/NOTICE 与源码一致。10 项范围一致性检查通过；独立原函数再执行仍为同一 402 项 fixture。完整整集成继续，准确新 CI/包/实装尚待。

同一最终候选继续双 CPU 整套集成：**1251 项中 1218 通过、33 外部依赖跳过、零失败**，TRX SHA256 `589dda8ee5a360819cd38de194ae41c458d5aab553534ff1987adf92ae66410a`。1851 份源码/资源及五程序集再次核对保持。33 跳过不记为真实依赖验收；酒馆真实依赖另有前述 392/392 零跳过证据。oracle 语法、no-undef/no-unreachable/no-unused-vars 检查通过。本批无 UI 改动，不新增浏览器或页面完成声明；准确 CI、包、安装态与完整生成继续。

完整 59 主任务、272 ST、6 PET、16 子门槛、采购单、同版本在线/实际无 VNIC 离线首装与复跑/重启、实体工作站及最终可部署 master 目标保持。

## a29c13d2 准确 CI 终态

提交 `a29c13d21b06fc25cbf3ac5a984b757786adbae6` 的 CI `48694792961` 首次运行完成，13/13 作业成功。六个浏览器分片原始日志分别为 130、171、152、173、139、182，通过合计 947；backend 原始日志核对 1218 集成通过、33 依赖跳过、6321 单测通过，日志 SHA256 `bbd15b085c87ee4f8212af8bd01467569fd4068ba69f22bac00c857c4ec6ecfe`。独立核对报告保留，原 watcher 自然结束。此证据不覆盖后续私有模板配置、生成链路或安装态。
