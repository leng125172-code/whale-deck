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

开发回复、Markdown 文档和页面文案都使用下面的生成提示。它不适用于酒馆角色或用户保存的提示词，不向这些内容追加隐藏指令。

> 写给要使用这份内容的人。先想清楚他在问什么，再直接回答。只写能帮助他操作、判断或维护的信息，不汇报自己的写作过程。
>
> 用具体的人、事和动作说明问题。一句话能说清的，不扩成一段；几件不同的事分开说。不要为了显得完整，给每个小问题套上背景、目标、方案、收益和总结。
>
> 初稿完成后再读一遍：删掉空泛评价、重复说明和没有信息的过渡；拆开长句；检查相邻几段是否用了同一套句式。不要用口头禅、玩笑、比喻或情绪来遮掩模板感。
>
> 保留原意、事实和限制。原因不明就写原因不明，未测试就写未测试。命令、协议字段、错误码、权限要求及用户原始需求按原文保留，不能为了读着顺而改掉。

根据用途安排正文：

- **页面**：说清发生了什么、有什么影响、下一步怎么做。按钮写动作；工程进度和测试过程留在开发文档。
- **README 和指南**：先让读者找到用途、步骤和使用条件，再提供维护细节。
- **进度**：说清能用什么、测过什么、还缺什么。百分比注明分母；部分实现的任务占比不能称为总完成率。
- **测试记录**：保留版本、条件、失败和原始结果。当前结论更新到前面，旧过程另行保留并链接，不在原段落后反复追加进度。

用词按意思判断，不做全仓库替换。例如，“完成证据闭合”应写清哪项检查通过；“赋能应用全生命周期”应写清支持安装、更新还是卸载。必要的专业术语保留。没有依据的“全面提升”“安全可靠”“确保正常运行”直接删去，不换成另一句评价。

页面示例：知道原因时，写“安装失败：存储目录不可写。请检查目录权限后重试”；不知道原因时，不能套用这条原因。需要用户选择证书新版本时，写“证书版本已变化，请重新选择”，不要只说“修订绑定失效”。

修改旧内容时先核对不能丢的信息，再重写，最后逐项复核。优先处理 README、当前进度、安装指南和正在开发的页面；不重写用户原始目标，不改写历史结果。只改过哪些文件，就报告哪些文件；修改本段提示不算所有旧文案已经处理。文风没有可据此验收的关键词分数。
