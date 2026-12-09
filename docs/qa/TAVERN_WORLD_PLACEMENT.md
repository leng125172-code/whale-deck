# 世界书位置、历史插入、示例块与命名插槽

对应`ST-WI-10/11`的C#组成部分。`TavernWorldPlacement`消费同次激活结果，产生八类位置文本、作者注释、深度/角色组及命名插槽；`TavernWorldExamples`组合示例块。它们尚未接完整生成服务、配置HTTP/Vue或供应商派发，不能据此签收两项完整功能。激活结果仍保持`PromptApplied=false`，不将尝试内结果冒充已发出的模型输入。

## 固定源码与对照范围

参考固定SillyTavern `7e8663cd9c184a550b37238218bdd32c6efc68e9`，使用既有已核对的world-info.js、script.js、macros.js，另加入同提交constants.js。SHA-256分别为：

| 文件 | SHA-256 |
| --- | --- |
| world-info.js | `111c7f47945839e75b021e09bdbb112a54f0a9b7857d2b95435f573efc7cd9a5` |
| script.js | `955c603d0bad84bac5a716f0818d85c2543e44d4c43878e0d63ef1e55ca91855` |
| macros.js | `1926c394e22a35827f594a4c4bfb044ed4c80dcc911680875991a880f8e53f11` |
| constants.js | `953a09a8cea181f6d82e2aafbb021e7bc3649a41a144d0e798d8e19b99cf4066` |

[位置构建源码](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/scripts/world-info.js)、[历史及示例源码](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/script.js)、[宏源码](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/scripts/macros.js)、[注入标识源码](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/scripts/constants.js)。

`verify_world_placement_upstream.mjs`校验四份完整文件哈希，执行未改写的位置汇总片段、getExtensionPromptMaxDepth/getExtensionPrompt/setExtensionPrompt/doChatInject、parseMesExamples/baseChatReplace、getOutletPrompt及真实outlet宏注册。getExtensionPromptMaxDepth仍返回参考10000，未改写成只扫描夹具实际深度。QA以显式映射模拟后置正则输出、以固定回调提供替换值；仅放置静态世界书扩展提示词，不加载动态扩展过滤/事件。夹具生成后独立不写入复验通过。

共442组位置/作者注释、144组历史、72组示例和15组插槽宏，合计673组普通对照；另有1组明确审查的差异。C#比较完整文本、稳定顺序、回调参数、插入角色/名字及保存记录对象，而非只检查非空或条目数量。真实产品运行不依赖该JavaScript验证器。

## 实现行为

- 先按Order稳定降序处理、每条调用一次明确提供的后置文本变换，只有深度位置4携带Depth；placement为world-info、isMarkdown=false、isPrompt=true。空变换结果不插入，返回empty-content决策。无默认正则替代实现；本批未完成完整正则管线。
- Before/After、作者注释上下和深度组按固定参考前插；相同Order保持处理稳定性、前插后同分次序相反。示例前/后也前插收集；命名插槽则追加，保留高Order在前及同分处理次序。深度组按depth+role分开。
- 作者注释只在可信shouldAddWorldInfo开关开启时合并，恰好去掉一个开头/结尾换行，保留其他空白。关闭时原文不变，未擅自实现动态作者注释策略。
- 历史插入对应固定通用文本生成doChatInject路径：逆序副本、深度递增、system/user/assistant组次序、continue的depth0移至1、跨深度累计插入偏移及最终逆序。同深度的最终时间顺序为assistant/user/system。组合前trim、替换后只trimStart；插入内容用实际分词器计数。已有保存消息不再次执行宏，保留同一对象和MessageId。
- 示例块按实际parseMesExamples的大小写、前缀、空块、Chat/Instruct标题及替换后分隔符处理；Apply按收集顺序前插/后插。完整示例speaker解析、供应商协议序列化及OpenAI PromptManager未由本批覆盖，不能把块文本对照等同最终请求对照。
- outlet宏名称前缀不区分ASCII大小写，插槽键保留大小写并按ECMAScript空白trim查找；不存在则为空。空参数宏、跨行参数和单次替换中的嵌套结果均按固定注册行为处理，插入值不再次扫描为新outlet宏。其他宏不在此函数中执行。没有outletName的条目返回missing-outlet决策。

参考位置汇总用普通JavaScript对象保存插槽，`__proto__`写入触发原型setter而未产生普通自有键。独立差异夹具保留参考结果，C#使用Ordinal字典，将该名称当作用户数据，验证内容和宏读取都不丢失；没有将此差异宣称为逐字相同，也没有复制原型变更问题。

## 原子性与边界

输入来自已经授权的一次激活结果，不能用纯组件代替BFF/CSRF、私有资源核权或派发前复核。位置/深度/角色、书ID/版本/UID、启用状态和重复身份在文本变换前验证。没有数据库、会话或外部模型写入，失败不发布部分计划。

选中条目、深度组/内容和示例块最多8192；原历史最多10000，深度0–1000，角色0–2，单个插槽名最多4096字符，单次宏最多4096处。每次操作2秒、单输入/合并/保留结果16MiB、累计工作128MiB；输入先于外部回调检查，输出及取消在回调后复核。拼接前核对字节，历史合计和注入合计同时受限；畸形插槽前缀的重复搜索也计入工作量。没有截断后返回“完整”结果。

## 实际验证与未完成项

专项15/15通过2.1298秒，包含673组、特殊名称差异、Cl100k/O200k真实中文分词、保存历史不展开、回调取消、非法元数据/重复身份先拒绝、输入/输出/累计历史和示例块超限、畸形宏工作量及缺插槽决策。首次构建CA1822拒绝常量实例getter，改成只读上下文属性；第二次构建CS8620拒绝黄金测试可空元组，补明确非空的夹具字符串引用。两次均为编译失败，未执行测试，原日志保留；没有关闭分析器或Nullable。

完整无网络PostgreSQL17/Kestrel/BFF原生回归230/230通过39.2601秒，保留先前214项并增加15专项和1数据库组合。新增组合317毫秒，以正式迁移和真实持久化快照串接Activation、八类位置、作者注释、示例、Outlet和实际分词；验证本人/他人同UUID书和聊天互不读取、公开当前核权拒绝、书版本/原始字段/历史及审计不被编排改写。该组合的身份目录为合成夹具，不冒充Authentik实装。私有证据根为`/data/GitRepos/.whaledeck-vm-qa/install.OICvIppH/`，本批前缀world-placement。原KVM产品仍冻结7d1e0057，不包含本批位置或先前组/递归组件，不混记为当前实现的安装态。

下一步接完整权威生成、时效持久化、正则/宏全管线、上下文/提示词模板及配置Vue，再验证请求、取消、幂等、即时核权和准确包实装。全部59主任务、272ST、6PET/16供应商和Live2D门槛、采购单托管、同版本在线/无网卡离线首装、真实工作站与可部署master范围保持。

## 准确CI终态

4c1aec9f05f4d204b0a4cd661f7a68e7fc04e266 的[准确CI 48416979723](https://github.com/leng125172-code/whale-deck/actions/runs/48416979723)全13项成功。六份独立下载并核对SHA的原始浏览器作业日志实际通过数为157、166、138、151、152、139，合计903；元数据、每份完整原始日志和汇总保存在私有4c1aec9f-ci-前缀。此证据只覆盖该准确提交，后续全局配置/新增浏览器和当前包实装分别验证。
