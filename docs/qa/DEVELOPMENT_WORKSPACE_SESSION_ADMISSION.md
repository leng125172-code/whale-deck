# 开发空间会话准入

P3-15 的会话服务按空间所有者和当前登录签发一次性票据。调用方提供已核验的目标，绑定工作空间、配置版本、生命周期版本、目标名称、实例、会话类型、可选运行和 Origin。兑换和续租复核实时授权。调试会话必须绑定同一空间内仍在执行且尚未被取消的运行。

`development_workspace_sessions` 保存票据摘要、状态及绑定字段。票据有效 30 秒，兑换后的租约为 20 秒，会话最长 10 分钟。并发签发的预算为每空间 4 个、每用户 8 个、整机 64 个。停用确认在同一事务里撤销该空间已签发或已兑换的会话。迁移拒绝删除已有会话历史。

## PostgreSQL 准入验收

- 产品提交 `c16700ac` 在独立 PostgreSQL 实例运行同一 EF 迁移和持久化服务。确认不同 Origin、另一登录、另一目标实例或另一工作空间无法使用原票据，目标字段单独变更也不能复用摘要。并发兑票只有一次成功，六路并发申请最多四路获准。
- 用可控身份源模拟组撤权和原登录删除，续租被拒绝。真实 SQL 验证绑定运行取消和租约超时后续租拒绝，工作空间停用原子撤销已签发及已兑换会话，带历史的迁移降级被阻止。6278 项后端单元测试通过，EF 模型无待迁移变更。
- `c16700ac` 和 `fd90b438` 的完整原生 CI 均在退役检查后报告会话表缺失。退役恢复内部的降级测试会先移除较新的空表，再被恢复历史保护阻止。`ef34c37a` 在内部降级检查结束后恢复架构。以实际 PostgreSQL 运行完整开发空间子链，23 个阶段通过，覆盖登记、运行、Git、合并、归档、退役恢复及会话准入，隔离数据库容器和网络均已清理。修正提交的原生 PostgreSQL CI 实际执行 1 项并通过，零跳过。[首次失败](https://github.com/leng125172-code/whale-deck/actions/runs/47791344177/job/146534067434) · [第二次失败](https://github.com/leng125172-code/whale-deck/actions/runs/47792739018/job/146538781121) · [原生 CI 通过](https://github.com/leng125172-code/whale-deck/actions/runs/47794156774/job/146543585342)
- 同一冻结提交在工作站上以隔离容器运行全量原生 PostgreSQL 调度套件，1 项实际执行并通过，记录了 121 个阶段，含会话准入终态标记，测试资源的清理回执通过。

## Web IDE 运行预检

- 选用 MIT 许可的 code-server `4.146.0` 做预检。GHCR 和 Docker Hub 的 Linux amd64 清单摘要同为 `sha256:d79d40986afbbfc859d9879536f3e22f03135b69886d378b54067ab3a5d50d1f`。GHCR 两次分层下载中断，Docker Hub 按同一摘要拉取成功。[版本](https://github.com/coder/code-server/releases/tag/v4.146.0) · [许可证](https://github.com/coder/code-server/blob/v4.146.0/LICENSE)
- 容器使用 UID/GID 10001、只读根文件系统、无网络、零有效 capability 和 `NoNewPrivs=1`。通过权限 `0600` 的 Unix Socket 得到健康响应和工作台 HTML。容器只挂临时文件系统，未开放端口，禁用内建端口代理和文件下载，测试容器已清理。[启动参数](https://github.com/coder/code-server/blob/v4.146.0/src/node/cli.ts)
- Chrome 经只绑定本机回环地址的测试桥进入真实工作台，打开并修改夹具，通过容器独立读取确认保存后的准确内容。观察到工作台 WebSocket 建立。在编辑器内选择信任本次生成的测试目录后，集成终端执行 `id -u` 并由容器独立读回 `10001`。早先的输入等待、容器夹具读取和终端信任提示失败均有记录。最终浏览器轮次使用 1 GiB 内存上限和 160 PID 上限。
- Chrome 158 的隔离测试确认，同一 IP 的不同端口仍会收到对应路径的面板 Cookie，独立 IP 不会收到测试中的 host-only Cookie。后续 Gateway 仍需验证面板 Cookie 与运行目标之间的隔离，并为需要 Service Worker 的 IDE WebView 提供受信任的安全上下文。[code-server WebView 要求](https://coder.com/docs/code-server/FAQ#why-do-web-views-not-work)
- 同一个回环 IP 上分别模拟 HTTP 面板域名和 HTTPS 工作空间域名。HTTP 域名按预期没有安全上下文。Chrome 仅信任本次测试证书的公钥，独立 HTTPS 域名未收到面板 Cookie，实际注册并激活了 Service Worker。测试证书与私钥在结束时清理。
- 镜像内置的 MIT 许可 `ms-vscode.js-debug` 1.140.1 在 Chrome 调试真实 Node.js 24.22.1 程序。断点在写入前停住，单步后高亮移到下一行且输出仍为空，继续执行后由容器独立读回结果 `42`。覆盖隔离工作台上的 Node.js 启动调试。首次测试的编辑器定位失败和修复后的执行记录均保留。[JavaScript 调试器](https://github.com/microsoft/vscode-js-debug)

仍须接入生产 Gateway、Authentik 和工作空间实际运行目标，验证浏览器与本地 IDE、WebSocket 续租及撤权断开、Node.js 附加调试、.NET/Python 多语言调试、私有预览和物理工作站部署。

本地私有证据保存在 `deploy/artifacts/development-workspace-session-admission-ef34c37aa44936a8517cdaa0a32569cc6c1b6b0a/`。44 个文件均通过 SHA-256 校验，清单摘要为 `c7b11087d6dded4cbc5244910537e7b13a3b10da9cc14c1f561ef6c177f0e75c`。
