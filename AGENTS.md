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

- 默认用自然、直接的中文。先说结果或用途，再补原因和下一步。一句话尽量只讲一件事，不写宣传口号或反复总结。
- 少用“赋能、打造、全链路、闭环、闭合、门槛、抓手、沉淀、对齐”等抽象说法。写清谁做了什么，例如“安装失败，已保留日志”，不要写“失败证据闭合”。必要的专业术语保留，不做机械替换。
- 页面文字围绕用户的操作：发生了什么、会有什么影响、下一步点哪里。按钮用明确动词。工程进度、测试过程、内部编号和实现细节放到开发文档，不塞进页面说明。
- README 和操作指南先给用途、步骤及限制。进度只写本次改动、实际测试结果和剩余问题；提交号、摘要和原始日志集中放在可查阅的记录中，不在每段重复。
- 长文每段只讲一个主题。先让读者找到结论和操作，再提供需要查阅的细节；不要把多个阶段、版本、数字和限制连成一个长句。避免换着说法重复同一结论。
- 保留事实、权限要求、风险和失败条件。可以简化句子，不能把“尚未验证”改成“已完成”，也不能修改协议字段、错误码、命令或用户原始需求来凑文风。
- 提交前读一遍新文字：读者能否一遍看懂、是否需要这些信息、有没有同义重复。按内容判断，不靠敏感词计数或所谓“AI 检测分数”验收。
