# 开发工作空间桌面 IDE

`27d1c995` 接通桌面 VS Code 与受管 Web IDE 运行中的工作树。安装扩展，在工作空间的 Web IDE 终端启动 `whaledeck-local-ide`。从桌面 VS Code 运行 **Whale Deck: Connect to workspace**，将扩展复制的挑战粘贴到同一工作空间运行记录的“配对 VS Code”对话框，再将面板的一次性配对信息粘贴回 VS Code。扩展使用 VS Code 的文件系统接口打开实际文件。[扩展与离线打包](../../deploy/local-ide/vscode/README.md) · [VS Code 文件系统接口](https://code.visualstudio.com/api/references/vscode-api#FileSystemProvider)

面板通过原 BFF、CSRF 和空间所有者权限签发 30 秒配对。桌面扩展必须持有与挑战匹配的校验值。兑换沿用 PostgreSQL 的单次事务，绑定当前登录、空间、运行及文件桥实例。桌面连接凭据保存在扩展进程内存，最长 10 分钟，空闲由既有租约回收。浏览器的 Origin、Cookie 和 Fetch Metadata 请求会被桌面入口拒绝。文件桥只接收绑定到当前工作负载 UID 和 cgroup 的 Unix Socket 请求。每次文件操作都重新核对有效登录和运行状态。

支持浏览目录、打开和保存普通文件及新建目录。文件大小上限为 512 KiB。保存比较读取时的版本，拒绝检测到的并发修改，再通过同目录暂存和原子替换发布内容。运行器复验文件仍受项目配额，桥不跟随符号链接，普通权限位随现有文件保留。桌面扩展的重命名与删除可在 Web IDE 完成。受控的桌面 DAP、远程测试及源文件调试联测继续实现。

## 隔离验收

- 真实 Chrome 在 HTTPS Gateway、当前生产 Vue、Kestrel 产品组件和 PostgreSQL 中申请连接。实际桌面 VS Code 使用临时 Xvfb 用户配置，从扩展打开原文件、编辑文本、调用编辑器保存，再从工作负载独立读回，执行权限位保持 `0751`。错误校验值、配对重放、越界符号链接和旧版本保存均被拒绝。另一端已保存的内容保留。数据库记录运行取消后，现有桌面连接的下一次文件读取被拒。
- KVM 中真实签名 Agent 与 systemd/runc 从 Web IDE 私有终端启动桥。独立来宾进程通过登记的 Socket 列目录并写入项目配额原树，越出工作树和改写 `0400` 文件的请求被拒绝。签名取消及停用撤下文件桥和运行登记，原工作树保留。两个正式宿主文件与验收来宾逐字节匹配。
- 离线打包两次得到字节一致、SHA-256 为 `6496afd5a1dc06637d49961eb2cf907e2eff1a88f91465903d503d40dead5480` 的 `workspace-desktop-0.1.0.vsix`。真实 VS Code 在隔离扩展目录安装并列出 `whaledeck.workspace-desktop@0.1.0`。11 项 IDE 授权测试、848 项普通 .NET 集成测试、18 项 Runner 测试与 4 项 Chrome 回归通过。普通集成与 Runner 套件分别跳过 7 项专用依赖测试和 5 项宿主权限测试。上一批私有预览的 13 项 CI 均通过。[桌面 IDE 提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47840078910) · [私有预览 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47835539689)

桌面夹具早期未能完成 Xvfb 下的启动和 TLS。使用独立 X11 配置、关闭夹具的代理设置，并只信任本次生成的测试证书后通过。验收使用隔离 BFF 登录身份，物理工作站、真实 Authentik，以及同一 C# 和 Vue 项目的端到端联测仍待完成。

23 份私有测试证据位于 `deploy/artifacts/development-workspace-desktop-ide-27d1c99520109530eafcf4555e4a53aef569599f/`。SHA-256 清单摘要为 `20e22a998b78bcd9b51ea40df944298be00e03dda66fe966a53b50520ed6b11b`，逐文件校验通过。

## 桌面 .NET 调试

`121a8afa` 复用固定 .NET IDE 运行镜像中的 NetCoreDbg。扩展连接原工作空间，在原工作树的源文件上设置断点。启动调试接受工作树内已构建的 DLL，附加调试核对工作负载内的 .NET 可执行文件、用户和工作目录。BFF 在每次 DAP 请求上复核当前登录和运行，工作负载通过私有 Unix Socket 承接已经授权的会话。一条通道绑定一次桌面配对，8 秒没有消息轮询或调试请求会关闭。撤销运行后会停止已附加的调试会话，并回收由调试器启动的程序。[扩展配置](../../deploy/local-ide/vscode/README.md#debug-net-from-the-desktop) · [DAP 规范](https://microsoft.github.io/debug-adapter-protocol/overview.html)

真实 Chrome 从测试 BFF 发起配对，桌面 VS Code 通过独立 HTTPS Gateway、Kestrel 和 PostgreSQL 调试已经构建的 .NET 10 程序。启动和附加均命中工作树内 `Program.cs` 第 12 行，查询调用栈并实际单步，继续后由工作负载读回 `42`。正常退出附加会话后，预先启动的目标进程仍在。另一场景在断点暂停时从数据库取消 IDE 运行，桌面 Session 收到结束事件，独立进程检查确认调试器启动的目标已回收。文件编辑、旧版本保存拒绝和配对重放防护同时复验。

真实签名 Agent、systemd 和 runc 在隔离 KVM 启动同一固定镜像。从 Chrome 的 Web IDE 终端构建含 Portable PDB 的实际项目，再通过已登记的 Unix Socket 验证启动与附加的断点、单步、调用栈、输出和跨会话拒绝。最后签名取消并核对 Socket 清除，宿主停用后原工作树仍可读。来宾桥脚本与 Git 提交逐字节匹配。

848 项普通 .NET 集成测试和 18 项 Runner 测试通过，分别跳过 7 项专用依赖测试和 5 项需宿主权限的用例。`workspace-desktop-0.2.0.vsix` 两次离线打包字节一致，在隔离 VS Code 扩展目录安装后核实版本。VSIX SHA-256 为 `7d4a905a903477dbb6b9c509fcf3318c26da2dd2896ca5eeb9570cf3635ac921`。20 份私有证据位于 `deploy/artifacts/development-workspace-desktop-dotnet-121a8afaadd49e85f3bc51ded8ad5ae0e2e5bd4b/`，清单 SHA-256 为 `1c05443e0315b939b8e3235e778b06a549bfcfe7eb653c8e4de85c85a8d7fc85`。桌面 Node.js、Python、远程测试、C# 与 Vue 组合联测及目标工作站与真实 Authentik 安装态验收继续。[本批 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47842473911)

## 桌面 Python 调试

2026-12-07，`3f26534e` 新增桌面 Python 启动与附加。启动使用工作空间内的固定 Python 和 debugpy，附加连接工作负载网络命名空间的 IPv4 回环端口。桌面继续使用既有 HTTPS 配对。服务仅转发受限 DAP 请求、响应和事件，附加会话只允许分离。

真实桌面 VS Code 1.149.0 经 Chrome、HTTPS Gateway、Kestrel 和独立 PostgreSQL 完成配对。Python 3.13.18 与 debugpy 1.8.20 的启动及附加均命中原工作树断点，调用栈回到桌面编辑器的工作树源文件，单步后继续生成结果 `42`。分离后原附加进程仍存活，取消 IDE 运行后服务端拒绝文件和调试请求，先前停在断点的启动进程被回收。同一版本完整复验 .NET 启动、附加、分离和撤权回收。隔离测试使用合成认证身份，目标工作站与真实 Authentik 仍需验收。

848 项 .NET 集成测试及 15 项 Runner 测试通过，分别跳过 7 项专用依赖和 4 项需宿主权限的测试。`workspace-desktop-0.3.0.vsix` 两次离线打包字节一致，隔离安装确认扩展版本。VSIX SHA-256 为 `d88e3a686ee47cf62125962c6a8dedb0ed0e98bac58d7aaf471b7b73f867d561`。[扩展使用说明](../../deploy/local-ide/vscode/README.md)

在独立 KVM 使用真实 Agent 签名启动、systemd、runc 和 NVMe 项目配额复验。测试夹具以签名工作负载的原进程配置启动桌面桥和附加目标，核对 UID 10001、无 capability、`NoNewPrivs=1`、共有的工作负载 cgroup 以及网络中仅有回环。通过注册的 Unix Socket 分别执行 Python 启动与附加，验证断点、栈帧、单步及两次输出 `42`。错误语言、低位端口及其他会话的调试通道返回拒绝。签名取消完成后移除 cgroup、Socket 和运行登记，宿主停用后原工作树保留。另在固定 .NET 容器中以旧版请求格式启动真实 NetCoreDbg，确认兼容性。

测试首轮修复了夹具目录读取权限及扩展启动请求被 JavaScript 自动分号插入规则跳过的问题。KVM 浏览器的工作区信任流程未启动测试终端，独立 Runner 复验由来宾夹具按原工作负载配置启动桥接进程。19 份私有证据位于 `deploy/artifacts/development-workspace-desktop-python-3f26534e3a96baf949427d4d206b1a73806590b5/`，清单 SHA-256 为 `351993f075c6c5c9c2d2fd152921b73ed5e29e0c469c98c67f27cff8ba77ce66`。上一批 .NET 改动的 CI 13 项任务全部通过。[上一批 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47842473911)

## 桌面 Node.js 调试

2026-12-07，`5961c326` 在固定摘要的 Node.js Web IDE 镜像中加入 Microsoft JavaScript Debugger 1.140.1，使用 Node.js 24.22.1。桥接进程在工作负载内的私有 Unix Socket 建立调试连接，在本地处理适配器的子会话握手，并等待其完成断点和异常配置。桌面仍使用 HTTPS 配对。附加通过工作负载的 IPv4 回环 Inspector 端口，禁止向桌面转发反向请求。

真实桌面 VS Code 1.149.0 经 Chrome、HTTPS Gateway、Kestrel 和独立 PostgreSQL 验证配对、Node.js 启动及附加、源码断点、调用栈、单步和继续，两次输出均为 `42`。分离保留原附加进程，取消 IDE 运行后拒绝文件与调试请求，回收停在断点的启动进程。Python 与 .NET 的桌面启动、附加、分离和撤权回收也通过回归。隔离调试协议复验了 Node.js 直接运行 TypeScript，以及 TypeScript 编译为 JavaScript 后用 Source Map 命中原文件断点和调用栈。

独立 KVM 使用真实签名 Agent、systemd、runc 和 NVMe 项目配额工作树复验。来宾夹具使用相同的工作负载配置启动桥接和附加目标，核对 UID 10001、空 capability 集和 `NoNewPrivs=1`。启动及附加均命中断点、调用栈和单步，并读回两次 `42`。签名取消后撤下 Socket 和运行登记，回收 cgroup，停用后保留原工作树。

首轮定位并修复了调试器的内置模块事件挤满队列、会话结束后适配器仍占用通道，以及子会话未就绪就返回成功的问题。短时 TypeScript 编译产物通过在入口处等待 Source Map 完成来绑定断点。上一批 Python 改动的 CI 13 项任务全部通过。本轮通过 848 项 .NET 集成测试和 15 项 Runner 测试，分别跳过 7 项专用依赖和 4 项需宿主权限的用例。两份独立 OCI 产物及两份 VSIX 各自字节一致。目标工作站与真实 Authentik、桌面远程测试和 C# 与 Vue 组合验收仍需继续。[上一批 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47847117982) · [镜像与导入说明](../../deploy/runtime-images/code-server-node/README.md)

33 份私有证据位于 `deploy/artifacts/development-workspace-desktop-node-5961c326d1034f04e87022cf4c2f4edd2f6ed090/`，清单 SHA-256 为 `7a128ba796236167551cafaf33f17f6a58b3a7c84e452bc5540ef0014253d237`。`workspace-desktop-0.4.0.vsix` 的 SHA-256 为 `563e60a1bcd6760b4dbea905eb38d085b0edb2dedb110e75b1552073dd66d211`，已在隔离的 VS Code 配置中安装并核实版本。OCI 归档的 SHA-256 为 `aff82cd011a686a484ca6f5735769d9afd21f821dd5825dbf077666e6ccb65c6`，镜像清单摘要为 `sha256:b983699e50e3dfb70a9a69202a257f9729c13c45d1fadeb790b4f5da99796b17`。

## 桌面测试历史与报告

2026-12-07，`21e9eb16` 增加 **Whale Deck: View workspace test runs**。真实桌面 VS Code 1.149.0 通过 HTTPS Gateway、Kestrel 和独立 PostgreSQL 列出当前配对工作空间的测试运行，支持历史分页并用只读编辑器打开报告。打开前核验 JSON 内容的 SHA-256。实际测得相邻页无重复，IDE 与构建记录未进入测试列表，其他空间、非测试运行、缺少报告的运行、浏览器请求头及 IDE 撤权后的访问均被拒绝。三次有效报告读取各有一条审计记录。

在无网络隔离容器内实际执行一项通过、一项失败的 Node.js 测试并生成 JUnit。另执行 22 项现有 .NET 测试并生成 TRX。验收夹具把真实工件交给产品报告处理链入库，配对使用合成身份。读取验证成功和失败计数、失败用例序号、工件完整性及输出摘要，报告保留结构化结果。桌面发起及取消测试仍需保留原 IDE 会话的并行 Runner，当前数据库与宿主锁实行每空间单活动运行。

848 项 .NET 集成测试通过，7 项专用依赖测试跳过。两次构建的 `workspace-desktop-0.5.0.vsix` 字节一致并在隔离 VS Code 中安装成功，SHA-256 为 `d5c026fef9185af4c98899f16673efda3816d99019dda02d307442dd0fa8de0d`。16 份私有证据位于 `deploy/artifacts/development-workspace-desktop-test-reports-21e9eb169265cfcf986c0c1e95fe8334bcd05f4c/`，清单 SHA-256 为 `ebfb8f45b6e85bc3444d3d4601542a45a0904eb81f5df9d323d587c87beb593e`。[安装与使用](../../deploy/local-ide/vscode/README.md)

## IDE 与测试共享宿主预算

2026-12-08，`17250307` 的 Runner 在无网络 KVM 运行真实签名 Unix Socket Agent、systemd 259、runc、固定摘要 code-server 与 Node.js 镜像。一个工作空间同时占用一个 IDE 运行槽和一个构建或测试运行槽。两个宿主单元共享同一工作空间 cgroup，子单元各自保留回收边界。启动前核对签名工作空间、运行类型和内核预算。源码发布仍要求工作树独占，旧启动路径继续使用原单运行锁。

- **并行和预算。** 同一 ext4 项目配额工作树中，IDE 的健康端点持续返回 200，Node.js 测试以 UID 10001 写入可核对的准备标记。实际 cgroup 值为 2 核 CPU、2 GiB 内存、零 swap 与 192 个任务的工作空间合计上限。IDE 和测试的两个额外同类启动均被拒绝，未创建运行目录。
- **取消与回执。** 签名取消首个 Node.js 测试，原运行回执可重放，原测试 cgroup 和 bundle 消失，IDE 及其 Socket 继续可用。第二个 Node.js 测试复用同一运行槽，内核 cgroup inode 与首个测试不同。重放旧取消回执时，新测试继续执行并生成通过的 JUnit 报告。最后签名取消 IDE，登记、独立 cgroup 和工作空间 slice 清理，原文件内容保持。
- **失败与复验。** 直接创建无活动依赖的 slice 会被 systemd 立即回收。正式启动用同一事务创建短时保留服务和有上限的 slice。首轮完整来宾的验收脚本遗漏存储根内的 `guest-qa` 子目录，错过了实际 Node.js 运行标记并等待至测试超时。保留首轮日志和离线标记，修正路径后重新完整运行，验收通过。 [systemd 单元回收机制](https://www.freedesktop.org/software/systemd/man/259/systemd.unit.html#StopWhenUnneeded=)
- **自动化。** Agent Release 构建零警告、零错误。后端定向 23 项通过。Python Runner 相关 24 项中 19 项通过，5 项本机权限相关跳过。安装器 CLI 5 项通过，真实并行与回收由隔离来宾验证。

私有证据位于 `deploy/artifacts/development-workspace-parallel-runner-17250307958934e8d3c42e076f0b393ea5ea6503/`，10 个文件逐项复核通过。清单 SHA-256 为 `1fc5263a1810c797445dab945224a72d5bba9b45d8010113656f34ddee571fdc`。

下一步是 PostgreSQL 持久队列的双槽准入、Agent 能力协商，以及桌面 VS Code 发起和取消远程测试。物理工作站与真实 Authentik 的安装态继续验收。

## PostgreSQL 并行准入和 Agent 能力

2026-12-08，`cb4f3e36` 将宿主并行预算接入持久队列。Agent 使用协议 1.83 和 `development.run.shared-budget` 报告能力。入队按当次能力决定是否使用共享预算，派发前重新检查。已经保存的旧运行仍采用独占准入，历史回执的绑定规则继续适用。

- **持久约束。** PostgreSQL 的两个部分唯一索引分别限制 IDE 和构建或测试。旧运行以及能力不可用时创建的运行同时占用两个索引。这样即使请求并发，每个工作空间也只会有一个 IDE 和一个任务处于活动状态。
- **兼容和回退。** 同一请求重放仍取原运行。Agent 在排队后降级时，已选共享预算的运行在调用宿主启动前返回 `WORKSPACE_RUN_AGENT_SHARED_BUDGET_REQUIRED`，取消和查询仍走原有控制入口。数据库在同一空间还有两个活动运行时拒绝降级。清空活动运行后可降级并升级，运行快照重新填充共享预算标记。
- **隔离实测。** 真实 PostgreSQL 18.6 和 HTTP 产品入口验证四个并发请求只接收一个 IDE 和一个 Node.js 测试，旧运行阻止并行，同类请求冲突，取消测试只处理对应测试，IDE 保持活动。双运行期间拒绝停用，原本的停用撤权和宿主回执检查继续通过。签名 Unix Socket 回归另外验证版本或能力字段任一缺失就拒绝共享启动。

- **完整原生回归。** 原套件第一次在会话降级检查后留下先前的队列结构，下一笔 HTTP 入队因此失败。修复 `110ec1f3` 在确认旧会话保护后重新应用当前迁移。完整套件复跑通过 1/1，包含 136 个阶段标记，临时数据库、容器和网络均清理。定向 .NET 测试另通过 23 项。
- **实际宿主联测。** 用相同的产品 Agent 在 KVM 经真实 Unix Socket 取得协议 1.83 的共享预算能力，再发出签名请求。IDE 与 Node.js 测试同时运行，取消测试后原 IDE 仍可访问，新测试产出 JUnit，并复验旧回执重放和资源清理。

私有证据位于 `deploy/artifacts/development-workspace-shared-budget-cb4f3e363b09643fd206fd6934b9232ac6e3ff26/`。14 个文件逐项复核通过，清单 SHA-256 为 `a3966c5f2a5b38594e1953d04ffc3f3290ecef80212765c01d348a97cded1b12`。

## 桌面发起及取消测试

2026-12-08，`547fcc7c` 和桌面扩展 `0.6.0` 增加 **Whale Deck: Run workspace tests** 和 **Whale Deck: Cancel a workspace test**。扩展从当前空间读取已配置的 Node.js 与 .NET 运行时。产品 API 绑定固定测试命令、活跃的 IDE 运行、当前配对和登录，并在提交入队或取消的数据库事务中再次核验。启动与 IDE 共用工作空间资源预算。桌面取消入口只接收本空间的测试运行。

- **桌面验收。** 在独立配置中安装 VSIX，使用桌面 VS Code 1.149.0、Chrome 面板、实际 HTTPS Gateway、Kestrel、产品 Worker、PostgreSQL 和 code-server。选择 Node.js 测试后中断已提交任务的首个回执，再从命令面板重试。请求使用同一个幂等键，队列中只有一条任务。通过取消命令等待 Worker 接收宿主回执，任务进入 `CanceledAtHost`，原 IDE 连接继续可用。随后从面板撤销 IDE，测试列表、报告、发起、取消和运行时列表均返回 403。
- **权限和并发。** 实测旧 Agent 返回 409，夹带命令参数返回 400，浏览器跨域请求头返回 403，取消 IDE、构建或其他工作空间的测试均返回 404。真实 PostgreSQL 在请求查询 Agent 能力期间另开事务关闭配对，恢复请求后拒绝入队且任务数保持不变。已撤销的配对也无法请求取消。
- **回归与范围。** 普通 .NET 集成测试 848 项通过、7 项独立依赖入口跳过。完整原生 PostgreSQL 回归 1 项通过，含 137 个验收标记。桌面读取通过和失败的真实 Node.js JUnit 及 .NET TRX、摘要校验和三条下载审计继续通过。本次桌面联测使用隔离身份与 Agent 传输夹具，实际签名 Agent 1.83 并行执行、取消和 JUnit 证据见上节。C# 与 Vue 同工作空间全流程及物理工作站与真实 Authentik 验收继续。

两次使用仓库打包命令生成的 VSIX 字节相同，且安装文件与包内代码一致。VSIX SHA-256 为 `06532afd300fba6995c4f6b81cc44ea1842c2c73a773a0631fb18afd46e54c55`。12 份私有验收文件逐项通过 SHA-256 核对，清单摘要为 `8400b4b8b850422037c29a4a92ec2ae996b98c2791c7767a602ed58c3d4b75a6`，路径为 `deploy/artifacts/development-workspace-desktop-test-control-547fcc7c34ac0e6d482f84b6909913a58ada3621/`。[桌面命令](../../deploy/local-ide/vscode/README.md) · [提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47872513981)

## C# 与 Vue 组合运行时

2026-12-08，`cc14179e` 增加可选组合 IDE 镜像，`ee52c558` 为宿主登记精确 OCI 摘要并启用既有 .NET 线程及调试共享内存配置。一个 IDE 可同时使用 .NET SDK 10.0.402、Node.js 24.22.1、npm 11.19.1、NetCoreDbg 及 js-debug。两次构建的组合 OCI 归档字节相同，原 .NET 归档与此前正式归档逐字节一致。篡改 JavaScript 调试器输入时，构建在打包前拒绝并且不生成输出。定向宿主测试 19 项通过，5 项受权限条件限制跳过。[组合镜像构建和导入](../../deploy/runtime-images/code-server-dotnet/README.md#use-net-and-nodejs-in-the-same-ide)

将同一个 C# API 与 Vue 项目放入 UID 10001 的隔离容器。根文件系统只读，网络隔离，依赖从固定的 NuGet 和 npm 缓存恢复。两端真实构建成功。Chrome 通过测试转接访问产品预览 Unix Socket，Vue 页面显示 Kestrel 返回的 `42`。分别执行平台固定的 `dotnet test` 和 `node --test` 命令，用通过与预置失败各一项生成四份 TRX/JUnit，逐一核对原始结果。首轮夹具的 `/work` tmpfs 默认禁止执行，调整夹具为与产品工作树一致后复验通过。

四份实际报告通过产品报告处理链写入 PostgreSQL，再通过 HTTPS Gateway 和 BFF 由已安装的 VS Code 扩展读回。有界报告中的通过及失败计数、内容摘要、四条读取审计和撤权均已核对。这段联测使用隔离身份和 Agent 传输夹具。

组合镜像导入独立 KVM 后，真实签名 Agent 1.83、systemd 和 runc 在带项目配额的工作树启动 IDE。核对只读根文件系统、私有 PTY、受限 `/dev/shm`、仅回环网络以及实际工作负载所属 cgroup。首轮宿主拒绝未登记摘要，加入精确摘要后通过启动和签名取消回执重放。在活动 IDE 内，并行和串行 .NET 构建两轮均观察到 `pids.events` 触顶及 SDK 报告 `Out of memory`。继续通过同一工作树的签名构建任务验证两端预览、断点、现场报告与恢复。[宿主变更 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47875945904)

组合 OCI manifest 摘要为 `sha256:9569d0f664e3f897efea29c4cf90ee41fdbc514016939d0ed5515a06603eadef`，归档 SHA-256 为 `d48d59b99f9e363cef58f3e9044c9b14b393218fd477259158e947811d471837`。22 份私有文件位于 `deploy/artifacts/development-workspace-fullstack-ide-ee52c558f7c09fba86f1319937a5a5583324d599/`，均通过 SHA-256 核对，清单摘要 `4247ab4fa68a8f15801a8f57e9b495f664fbc358f2c3ffc7ccf0ecd53a46e322`。

### 组合项目的签名任务与实机身份基线

2026-12-08，在同一个带项目配额的 KVM 工作空间，签名 `.NET build` 先生成实际 C# API。Chrome 在受管 IDE 中启动 Kestrel 与 Vue，两路原生私有预览均已登记。Chrome 命中 Vue 前端调用的 `quote.mjs` 源码断点，继续后渲染 Kestrel 返回的 `42`。另在同一固定组合镜像的隔离容器里，经产品桌面调试桥启动该项目的 NetCoreDbg，命中 C# API 源码，继续后实际请求返回 `42`。两段证据分别保存。

独立固定摘要 Node.js 任务镜像在 2 GiB 工作空间共享预算内通过签名成功及预置失败测试，均生成 JUnit，前后端预览持续可读。独立 .NET SDK 的首个并行测试请求返回宿主不可用。记录的内存峰值为 2 GiB，`pids.events` 达上限 11 次，`oom` 和 `oom_kill` 为 0。4 GiB 对照中，在 C# 附加调试和两服务同时运行时仍观测到进程数触顶，继续核对文件监视排除配置、同空间 .NET 测试与生命周期恢复。两轮均保留签名取消证据。

物理工作站现有 `db2c67c7` 以实际 Authentik 用户验证管理员与普通用户。管理员读取运行时与存储根目录返回 200，普通用户返回 403，普通用户列表无自身未授权记录。两种角色均退出登录，测试未提交业务写请求，两只临时账号均删除。11 个核心容器与可读运行配置的摘要在测试前后相同。此验收覆盖安装态身份和页面访问，继续新候选及工作站 IDE 运行。

12 份证据位于 `deploy/artifacts/combined-runtime-followup-f19b1d81.A1kza6Sa/`，逐一通过 SHA-256 核对，清单摘要为 `53e08990f309d02c3ac7ebd5ce0e810cb4ca0ecc9118872a46e4573eb611640e`。

### 工作站更新与组合工作空间恢复

2026-12-08，`f19b1d81` 的同提交 CI 共 13 项，全部通过。用管理员的标准平台维护入口提交更新，随后等待维护进程成功退出及平台重新进入 Ready。Gateway、API、Worker、Migrator、Agent 和 MaintenanceHost 同源，11 个核心容器均健康，Worker 心跳继续推进。8 个数据库及身份依赖实例与前置快照一致，原业务记录和受保护配置摘要保持。数据库新增 `20261207162435_DevelopmentWorkspaceSharedBudget`；原 `AttentionRequired` 任务按原状态保留。[发布提交的 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47877993657)

更新期间的 612 个 HTTP 样本包含 444 个 200、148 个 302 和 20 个维护 503，无连接错误或超过 3 秒的响应。更新后，实际 Authentik 管理员通过 Chrome 读取两个配置运行时和一个存储根，普通用户返回 403。两种角色都在 320 和 1440 像素下打开开发空间页面，并执行正常退出。退出后受保护 BFF 返回 401。浏览器复验期间业务写请求为 0，更新及复验使用的临时身份均已删除。物理工作站的可选 HTTPS IDE 配置仍待启用并验收。

同一 C# 和 Vue 项目的第二轮签名 KVM 测试采用 4 GiB 工作空间预算及针对构建目录的文件监视排除。Chrome 再次验证两路预览、Vue 源码断点和实际 API 数据；Node.js 成功及预置失败均产出 JUnit。签名取消撤下两个预览，停用后恢复到 epoch 3，再启动新 IDE 实例，C# 源码、Vue 源码与已构建程序集的 inode 和内容均保持。

同轮两次并行 .NET 测试均在测试进程启动前返回 `WORKSPACE_UNPACK_FAILED`，C# 附加也未在该轮命中断点。两个 .NET 测试失败前后的共享内存峰值约为 2.75 GiB，`oom` 和 `oom_kill` 为 0，进程数限制事件存在。相同 SDK 归档可以在独立的 768 MiB 解包环境完整解包。并行故障的具体触发条件继续核查。

工作站证据包 `deploy/artifacts/development-workspace-installed-f19b1d81.jun9eqml/` 含 17 个文件，清单 SHA-256 为 `43570d7a7d1198c92311fbc6a4a5057bc1deca18399ef4441a316e6c33c4974f`。组合空间及重启证据位于上节的证据包。

### 组合 IDE 预算复验

2026-12-08，`82c6a747` 在确认 rootfs 封存和 inode 后释放校验过的 OCI 输入副本，源镜像保留。固定组合镜像的 17 个压缩层合计 686,930,888 字节。真实签名 IDE 运行中确认暂存目录已消失，工作树仍可读写。第一次复验只启用该改动时，前端预览未登记，另一预览进程日志记录线程创建失败。随后 `92d17499` 将组合镜像的 IDE 子上限从 128 调为 144，工作空间总上限 192 保持，真实来宾在两路预览就绪时采样到 IDE 使用 131 个任务，子级触顶事件为 0。

Chrome 通过真实登记的两路 Unix Socket 命中 Vue 源码断点并读到 Kestrel 返回的 `42`。同一签名工作负载内使用 NetCoreDbg 附加到 Kestrel，命中 `Program.cs` 的实际断点，继续和分离后 API 仍可读。Node.js 正例和预置失败测试都生成 JUnit；重启其中一路预览时另一路保持在线。签名取消撤下两路预览，再停用、恢复至 epoch 3 并启动新 IDE，C#、Vue 源码和 C# 构建产物的 inode 与字节均保持。

两次 .NET 测试均越过解包。正例实际退出 1 且报告缺失，预置失败测试超时且报告不可用。产品记录两次 `MSB4018`，工作空间任务数上限累计触发 3 次，内存峰值约 2.28 GiB，OOM 计数为 0。用相同版本的 .NET SDK 在独立容器中设置 80 个任务上限，复现 MSBuild Copy 创建线程失败，同时内存 OOM 计数为 0。继续验证 Copy 并行度设置及签名 .NET 的正负 TRX。工作站已部署版本仍为 `f19b1d81`。 [MSBuild Copy 实现](https://github.com/dotnet/msbuild/blob/main/src/Tasks/Copy.cs)

11 个私有证据文件位于 `deploy/artifacts/combined-ide-budget-92d17499.wb406_qs/`，清单 SHA-256 为 `fea949791f54d95439e843282d8134a31e4fe2e245c2c0e12616491d289d86b9`。

### 共享任务预算下的签名组合验收

2026-12-08，`0a3dd353` 将 .NET 开发运行时的 MSBuild 文件复制并行度设为 1。`e211fafb` 按核准内存预算设置工作空间进程与线程总上限，低于 4 GiB 时为 192，达到 4 GiB 时为 256。固定组合 IDE 的子上限为 144。来宾用真实 systemd、runc 和签名 Agent 验证 4 GiB、2 核、无 swap 的预算和实际 `pids.max`。同一项目的 192 对照使用相同 MSBuild 设置，两次 .NET 任务仍以缺失 TRX 结束。

256 组保留同一个 C# 和 Vue 项目、固定 SDK、离线依赖、IDE 和两路预览。签名 C# 构建、Chrome 中的 Vue 源码断点、Kestrel 上的 C# 附加断点和分离、两种语言的正例与预置失败测试、预览轮换和撤下、签名停用恢复以及新 IDE 保持原源码与编译输出的 inode 和字节均通过。实际共享内存峰值约 2.80 GiB。测试检查点的工作空间任务上限事件和 OOM 计数均为 0。

在来宾正常关机后，只读提取四份原始工件和对应宿主回执。用产品的 C# 解析器核对两份 JUnit 和两份 TRX，均与已封存摘要一致。两个正例各有一个通过用例，两个预置失败各有一个失败用例。签名 KVM 与 Chrome 联测的 13 项检查通过，另有 32 项 Runner 专项通过。工作站 HTTPS IDE、同提交覆盖发布与多项目报告仍待验收。

18 个私有证据文件位于 `deploy/artifacts/development-combined-ide-e211fafb.v5q13uaf/`，清单 SHA-256 为 `b306399ee9e85dcd9f34db84acb1a14e5d03fa86a5447c0a650544c6362a85f5`。

### 共享预算版本的工作站覆盖更新

2026-12-08，`e211fafb` 的 13 项同提交 CI 全部通过。通过管理员的标准平台维护入口提交一次更新，等待维护单元成功退出后，复核六个实装组件同源、11 个核心容器健康、Worker 心跳推进。8 个数据库及身份依赖实例和原有数据保留，本批数据库迁移清单无变化。688 个 HTTP 观察样本包括 501 个 200、167 个 302 及 20 个维护 503，无连接错误或超过 3 秒的响应。 [发布提交的 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47890505692)

覆盖更新后继续用真实 Authentik 管理员与普通用户验证开发空间页面与运行目录。管理员读目录 200，普通用户 403。两种角色通过正常退出流程，退出后的受保护 BFF 返回 401。浏览器复验的业务写请求为 0，三只临时身份均已删除。工作站 HTTPS IDE 仍待配置并完成实际调试和报告闭环。

16 个私有证据文件位于 `deploy/artifacts/development-workspace-installed-e211fafb.2dne47y8/`，清单 SHA-256 为 `5bb6024f06fe43e3948b107eb546dbc894033ad62df8a0f9844e3b5b4dd22e00`。
