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

> 动笔前，想一句读者会直接问的话。第一段就回答它。不要把这句自问、写作计划或修改过程写进正文。
>
> 长文先按读者找信息的顺序排。比如看开发进度的人，最想知道今天能装哪个版本、最近改了什么、还有哪些没测。把版本号放在对应结论旁边。几个月前某次构建为什么失败，留在测试记录里，给一个能找到它的链接。
>
> 更新旧文时，找到已经过时的那句话，改在原处。确有追溯价值的细节移到记录区。别在每段末尾接一串“已完成、已验证、仍待”。同一件事在开头、表格和结尾出现三遍，留下最方便查的一处。
>
> 页面上先看按钮和标题已经说了什么。提示只补用户还不知道的事。比如标题已经写了“发布已取消”，正文写“证书已被撤销。请在草稿中更换证书后重新发布。”
>
> 最后扫一遍标题和每段第一句。读不出发生了什么，就写清谁做了什么、结果如何。删掉没有事实的评价。保留原始需求、命令、协议字段、错误码、权限要求、失败记录和未验证的条件。

README 和安装指南先写使用条件和操作步骤，维护细节放到后面。页面按钮写动作，测试过程留在开发文档。报告进度时写明百分比的分母，区分部分实现和整项验收。

按实际含义改词。比如“支持安装和更新”比“赋能应用全生命周期”更准确。只有查清原因后才能写“存储目录不可写”。原因不明就说还没查到，给出可行的下一步。保留必要的专业术语，不做全仓库关键词替换，也不用关键词分数判断文风。

优先改 README、当前进度、安装指南和正在开发的页面。动笔前核对不能丢的信息，改后逐项复核。保留用户原始目标和历史结果。交付时说清实际改过的范围，改了提示词不代表旧文案已经全部改完。
