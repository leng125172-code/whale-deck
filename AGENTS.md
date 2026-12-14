# Repository instructions

- Target .NET 10 and keep nullable reference types enabled.
- Preserve the `Domain -> Application -> Infrastructure -> Api/Worker` dependency direction.
- Controllers handle transport only; do not put persistence or business rules in controllers.
- Use EF Core migrations for every schema change. Never call `EnsureCreated` in production code.
- Keep authentication in the ASP.NET Core BFF. Authentik is the source of truth for credentials and user profiles; do not add local password or duplicate profile tables. Never store OIDC tokens in browser local storage.
- Use Element Plus CSS variables and components before introducing custom equivalents.
- Preserve the sticky translucent top bar, its scroll transition, dark theme, responsive behavior, and reduced-motion support.
- Do not expose API, Worker, database, cache, or Authentik container ports directly on the host.
- Do not mount the Docker socket into WhaleDeck API or Worker containers.
- Log to stdout/stderr as structured JSON. Do not add unbounded file logs or high-frequency information logs.
- Keep secrets out of Git and use environment variables or mounted secret files.
- Pin application dependencies and container images; production images require immutable digests.
- Work on `dev` or a feature branch. `master` must remain deployable.
- Set `GIT_OPTIONAL_LOCKS=0` for read-only Git checks run as root during QA, so index refresh does not replace the user's Git index with a root-owned file. Keep repository index ownership with the repository user; do not recursively change ownership of private evidence or the repository.

## 写作与界面文案

- 写之前先确定读者和用途：用户需要知道怎么操作，开发者需要知道怎么维护，测试记录需要说明实际测到了什么。按这次任务选择内容，不把三类信息混写。
- 默认用自然、直接的中文。先说结果或用途，再补原因和下一步。一句话尽量只讲一件事，不写宣传口号或反复总结。不用“全面提升”“坚实基础”“确保万无一失”等没有具体事实支持的评价。
- 少用“赋能、打造、全链路、闭环、闭合、门槛、抓手、沉淀、对齐”等抽象说法。写清谁做了什么，例如“安装失败，已保留日志”，不要写“失败证据闭合”。必要的专业术语保留，不做机械替换。
- 页面文字围绕用户的操作：发生了什么、会有什么影响、下一步点哪里。按钮用明确动词。工程进度、测试过程、内部编号和实现细节放到开发文档，不塞进页面说明。
- README 和操作指南先给用途、步骤及限制。进度只写当前能用什么、实际测过什么、还缺什么。多个独立结果用列表或表格；提交号、摘要和原始日志集中放在可查阅的记录中，不在每段重复。
- 当前状态与历史记录分开。当前说明直接更新结论并链接详细记录；历史失败保留在原记录中。不要在同一段后面连续追加“随后、后续、本批、继续”，把进度页写成测试日志。
- 长文每段只讲一个主题。先让读者找到结论和操作，再提供需要查阅的细节；不要把多个阶段、版本、数字和限制连成一个长句。避免换着说法重复同一结论。
- 保留事实、权限要求、风险和失败条件。可以简化句子，不能把“尚未验证”改成“已完成”，也不能修改协议字段、错误码、命令或用户原始需求来凑文风。
- 写完后再单独编辑一次：删去不影响理解的开场、评价和总结；拆开多个主题的长句；把抽象名词改为具体动作。不要为了口语化增加语气词、拟人比喻或玩笑。按内容判断，不靠敏感词计数或所谓“AI 检测分数”验收。
- 以上规则用于开发回复、文档和产品文案。修改酒馆的提示词或角色预设时，保留用户已保存的内容及选用权；不为统一文风而追加隐藏系统指令。

改写时参考下面的语气和信息量，不照搬句式：

| 原写法                                       | 建议写法                                             |
| -------------------------------------------- | ---------------------------------------------------- |
| 本批完成安装证据闭合，剩余门槛继续推进。     | 在线安装、重复执行和重启都通过了。离线安装还在测试。 |
| 为用户提供安全可靠的应用全生命周期管理能力。 | 可以安装、更新和卸载本机应用。                       |
| 操作失败，建议您检查相关配置以确保正常运行。 | 安装失败：存储目录不可写。请检查目录权限后重试。     |
| 长期运行与异常恢复能力仍待进一步验证。       | 尚未测试连续运行和断电恢复。                         |

示例中的原因和测试结果必须有实际依据；不知道原因时直接写“原因尚未查明”，不要补猜测。

收到文案任务时，按这个顺序处理：先核对不能改动的事实、命令和限制，再按读者需要重写，最后检查是否漏掉信息。页面说明只留操作所需的内容；长文的当前结论放在前面，历史记录单独保留。不要给酒馆角色或用户保存的提示词追加这套写作指令。

进度回复和进度页只保留本次核对后的状态：先说做到哪里，再说测过什么、还差什么。历史细节链接到原记录，不把旧进度段落继续堆在当前说明前面。报告百分比时写明分母与含义；没有子功能权重时，不把“已有部分实现的任务占比”称作总完成率。旧估算应注明日期，失去参考价值后移入历史记录。

写长文或成组页面文案时，先按下面的提示执行，再交付正文：

> 把这份内容写给实际使用它的人。先列清读者要解决的问题和已经确认的事实，再组织正文。进度说明回答“现在能做什么、最近做到了哪里、还缺什么”；操作说明按实际操作顺序写；页面提示说清结果、影响和下一步。不要把任务完成报告的语气带进产品页面。
>
> 初稿写完后，按编辑的方式读一遍：删掉没有增加信息的开场、评价、转折和总结；拆开同时讲几个主题的长句；用具体动作替换抽象名词；删去正文与表格重复的数字。版本与原始测试细节放到可查阅的记录里，正文只留影响判断的内容。必要事实、错误条件和未验证事项必须保留。
>
> 自然不等于随意。不要为了掩盖模板感，硬加口头禅、玩笑、比喻或情绪。需要用户操作时，检查读者能否直接找到动作；需要用户判断时，检查结论是否有事实支持。修订后核对有没有改变原意，再交付。

这段提示用于实际生成与编辑，不要在每份文档里复述规则。旧文档按用途和访问频率逐步修改，先处理 README、当前进度、安装指南和正在开发的页面；历史测试记录保留原始事实，不做全仓库关键词替换。

执行上述提示时，还要检查以下问题：

- 先在内部确定这段话要回答哪个具体问题，不把提纲、写作过程或检查清单写进交付正文。没有操作需要或事实依据的段落直接删去。
- 不按固定模板给每个小功能都写“背景、目标、方案、收益、风险、总结”。一个结果用一句话能说清，就用一句话；信息多时再分段或列表。
- 少把“当前、实际、完整、明确、持续、相关、能力”当修饰语。需要区分版本、测试方法或功能范围时才保留。避免连续几段使用相同开头、句式或收尾。
- 产品页面不讲开发过程。把“证书修订”“能力声明”等工程说法换成用户能据此操作的话，例如“证书版本已变化，请重新选择”；协议名和需要排查问题的技术信息照实保留。不得在原因未确认时套用示例。
- 限制放在影响用户判断或操作的位置。同一限制不在开头、表格后和结尾各重复一遍。长文先给结论，需要复查的提交号、计数和日志留在测试记录中。
- 最后通读整篇，检查是否像有人在向读者说明这件事，而不是在向审查者汇报自己遵守了哪些要求。编辑时直接改正文，不附“已优化措辞”等自评。

文风修改不等于全项目已处理。交付时说清本次改了哪些文件或页面；没有读过和改过的内容，不称为“统一完成”。仅改提示词也不算已有文案已修好。
